using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace AgyWorkbench;

/// <summary>
/// 纯原生 Windows WinMM (winmm.dll) 16kHz 单声道 PCM 麦克风录音引擎。
/// 采用 CALLBACK_EVENT 异步事件循环，彻底杜绝 WinMM 回调死锁与 GC 委托悬挂，
/// 零第三方 NuGet 依赖，实时输出 0.0~1.0 音量包络用于驱动星海动态声浪动画。
/// </summary>
public sealed class NativeMicRecorder : IDisposable
{
    private const uint WAVE_MAPPER = 0xFFFFFFFF;
    private const uint CALLBACK_EVENT = 0x00050000;
    private const uint WHDR_DONE = 0x00000001;
    private const ushort WAVE_FORMAT_PCM = 1;

    private const int SampleRate = 16000;
    private const ushort Channels = 1;
    private const ushort BitsPerSample = 16;
    private const int BytesPerSecond = SampleRate * Channels * (BitsPerSample / 8); // 32000 B/s
    private const int BufferCount = 6;
    private const int BufferBytes = 1920; // 60ms 一帧，声浪响应丝滑细腻
    private const double MaxDurationSeconds = 60.0;

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct WAVEFORMATEX
    {
        public ushort wFormatTag;
        public ushort nChannels;
        public uint nSamplesPerSec;
        public uint nAvgBytesPerSec;
        public ushort nBlockAlign;
        public ushort wBitsPerSample;
        public ushort cbSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WAVEHDR
    {
        public IntPtr lpData;
        public uint dwBufferLength;
        public uint dwBytesRecorded;
        public IntPtr dwUser;
        public uint dwFlags;
        public uint dwLoops;
        public IntPtr lpNext;
        public IntPtr reserved;
    }

    [DllImport("winmm.dll")]
    private static extern uint waveInGetNumDevs();

    [DllImport("winmm.dll")]
    private static extern uint waveInOpen(
        out IntPtr phwi,
        uint uDeviceID,
        ref WAVEFORMATEX pwfx,
        IntPtr dwCallback,
        IntPtr dwInstance,
        uint fdwOpen);

    [DllImport("winmm.dll")]
    private static extern uint waveInPrepareHeader(IntPtr hwi, IntPtr pwh, uint cbwh);

    [DllImport("winmm.dll")]
    private static extern uint waveInUnprepareHeader(IntPtr hwi, IntPtr pwh, uint cbwh);

    [DllImport("winmm.dll")]
    private static extern uint waveInAddBuffer(IntPtr hwi, IntPtr pwh, uint cbwh);

    [DllImport("winmm.dll")]
    private static extern uint waveInStart(IntPtr hwi);

    [DllImport("winmm.dll")]
    private static extern uint waveInStop(IntPtr hwi);

    [DllImport("winmm.dll")]
    private static extern uint waveInReset(IntPtr hwi);

    [DllImport("winmm.dll")]
    private static extern uint waveInClose(IntPtr hwi);

    private sealed class BufferSlot
    {
        public byte[] Data = Array.Empty<byte>();
        public GCHandle DataPin;
        public IntPtr HeaderPtr;
        public bool Prepared;
    }

    private readonly object _sync = new();
    private IntPtr _hWaveIn = IntPtr.Zero;
    private AutoResetEvent? _event;
    private Thread? _worker;
    private MemoryStream? _pcm;
    private BufferSlot[]? _slots;
    private volatile bool _recording;
    private volatile bool _stopping;
    private double _peakLevel;
    private DateTime _startedUtc;

    public bool IsRecording => _recording;

    /// <summary>实时音量包络回调（0.0 ~ 1.0，每 60ms 触发一次）。</summary>
    public event Action<double>? LevelChanged;

    /// <summary>已录制时长变化回调（秒）。</summary>
    public event Action<double>? ElapsedChanged;

    /// <summary>到达 60 秒自动上限时触发。</summary>
    public event Action? MaxDurationReached;

    public static bool HasMicrophone()
    {
        try { return waveInGetNumDevs() > 0; }
        catch { return false; }
    }

    public void Start()
    {
        lock (_sync)
        {
            if (_recording) return;
            if (!HasMicrophone())
            {
                throw new InvalidOperationException("未检测到可用的麦克风设备，请先检查电脑麦克风连接与 Windows 隐私权限。");
            }

            var fmt = new WAVEFORMATEX
            {
                wFormatTag = WAVE_FORMAT_PCM,
                nChannels = Channels,
                nSamplesPerSec = SampleRate,
                wBitsPerSample = BitsPerSample,
                nBlockAlign = (ushort)(Channels * (BitsPerSample / 8)),
                nAvgBytesPerSec = BytesPerSecond,
                cbSize = 0,
            };

            _event = new AutoResetEvent(false);
            uint mm = waveInOpen(out _hWaveIn, WAVE_MAPPER, ref fmt, _event.SafeWaitHandle.DangerousGetHandle(), IntPtr.Zero, CALLBACK_EVENT);
            if (mm != 0 || _hWaveIn == IntPtr.Zero)
            {
                CleanupNativeLocked();
                throw new InvalidOperationException($"无法打开本机麦克风（错误码 {mm}），请检查是否被其他程序独占或关闭了麦克风权限。");
            }

            _pcm = new MemoryStream(BytesPerSecond * 8);
            _peakLevel = 0;
            _stopping = false;
            _startedUtc = DateTime.UtcNow;

            uint hdrSize = (uint)Marshal.SizeOf<WAVEHDR>();
            _slots = new BufferSlot[BufferCount];
            try
            {
                for (int i = 0; i < BufferCount; i++)
                {
                    var data = new byte[BufferBytes];
                    var pin = GCHandle.Alloc(data, GCHandleType.Pinned);
                    IntPtr hdrPtr = Marshal.AllocHGlobal((int)hdrSize);
                    var hdr = new WAVEHDR
                    {
                        lpData = pin.AddrOfPinnedObject(),
                        dwBufferLength = (uint)BufferBytes,
                        dwBytesRecorded = 0,
                        dwFlags = 0,
                    };
                    Marshal.StructureToPtr(hdr, hdrPtr, false);
                    var slot = new BufferSlot { Data = data, DataPin = pin, HeaderPtr = hdrPtr };
                    _slots[i] = slot;

                    if (waveInPrepareHeader(_hWaveIn, hdrPtr, hdrSize) != 0)
                    {
                        throw new InvalidOperationException("麦克风缓冲区初始化失败。");
                    }
                    slot.Prepared = true;
                    if (waveInAddBuffer(_hWaveIn, hdrPtr, hdrSize) != 0)
                    {
                        throw new InvalidOperationException("无法向麦克风投递采样缓冲区。");
                    }
                }

                if (waveInStart(_hWaveIn) != 0)
                {
                    throw new InvalidOperationException("麦克风启动录音失败。");
                }
            }
            catch
            {
                CleanupNativeLocked();
                throw;
            }

            _recording = true;
            _worker = new Thread(CaptureLoop) { IsBackground = true, Name = "StarryNativeMicLoop" };
            _worker.Start();
        }
    }

    private void CaptureLoop()
    {
        uint hdrSize = (uint)Marshal.SizeOf<WAVEHDR>();
        bool hitLimit = false;
        while (!_stopping)
        {
            _event?.WaitOne(75);
            if (_slots == null || _hWaveIn == IntPtr.Zero) break;

            bool anyData = false;
            double maxRms = 0;
            foreach (var slot in _slots)
            {
                if (slot == null || slot.HeaderPtr == IntPtr.Zero) continue;
                var hdr = Marshal.PtrToStructure<WAVEHDR>(slot.HeaderPtr);
                if ((hdr.dwFlags & WHDR_DONE) == 0) continue;

                int recorded = (int)Math.Min(hdr.dwBytesRecorded, (uint)slot.Data.Length);
                if (recorded >= 2)
                {
                    anyData = true;
                    lock (_sync)
                    {
                        _pcm?.Write(slot.Data, 0, recorded);
                    }
                    double rms = ComputeRmsLevel(slot.Data, recorded);
                    if (rms > maxRms) maxRms = rms;
                    if (rms > _peakLevel) _peakLevel = rms;
                }

                if (!_stopping)
                {
                    hdr.dwBytesRecorded = 0;
                    hdr.dwFlags &= ~WHDR_DONE;
                    Marshal.StructureToPtr(hdr, slot.HeaderPtr, false);
                    waveInAddBuffer(_hWaveIn, slot.HeaderPtr, hdrSize);
                }
            }

            double elapsed = (DateTime.UtcNow - _startedUtc).TotalSeconds;
            if (anyData)
            {
                try { LevelChanged?.Invoke(maxRms); } catch { }
            }
            try { ElapsedChanged?.Invoke(elapsed); } catch { }

            if (!_stopping && elapsed >= MaxDurationSeconds)
            {
                hitLimit = true;
                break;
            }
        }

        if (hitLimit)
        {
            try { MaxDurationReached?.Invoke(); } catch { }
        }
    }

    private static double ComputeRmsLevel(byte[] pcm16, int count)
    {
        int samples = count / 2;
        if (samples <= 0) return 0;
        double sumSq = 0;
        for (int i = 0; i + 1 < count; i += 2)
        {
            short sample = (short)(pcm16[i] | (pcm16[i + 1] << 8));
            double norm = sample / 32768.0;
            sumSq += norm * norm;
        }
        double rms = Math.Sqrt(sumSq / samples);
        // 对常见人声说话响度做温和非线性增益映射，让声浪条既灵敏又不容易爆顶
        return Math.Clamp(Math.Pow(rms * 5.2, 0.72), 0.0, 1.0);
    }

    public (byte[] WavBytes, double DurationSeconds, double PeakLevel) StopAndBuildWav()
    {
        Thread? workerToJoin;
        lock (_sync)
        {
            if (!_recording && _hWaveIn == IntPtr.Zero)
            {
                return (Array.Empty<byte>(), 0, 0);
            }
            _stopping = true;
            if (_hWaveIn != IntPtr.Zero)
            {
                try { waveInStop(_hWaveIn); } catch { }
                try { waveInReset(_hWaveIn); } catch { }
            }
            _event?.Set();
            workerToJoin = _worker;
        }

        if (workerToJoin != null && workerToJoin != Thread.CurrentThread)
        {
            try { workerToJoin.Join(900); } catch { }
        }

        lock (_sync)
        {
            // 回收 waveInReset 返回的尾帧数据
            if (_slots != null && _pcm != null)
            {
                foreach (var slot in _slots)
                {
                    if (slot == null || slot.HeaderPtr == IntPtr.Zero) continue;
                    var hdr = Marshal.PtrToStructure<WAVEHDR>(slot.HeaderPtr);
                    if ((hdr.dwFlags & WHDR_DONE) != 0 && hdr.dwBytesRecorded >= 2)
                    {
                        int rec = (int)Math.Min(hdr.dwBytesRecorded, (uint)slot.Data.Length);
                        _pcm.Write(slot.Data, 0, rec);
                        double rms = ComputeRmsLevel(slot.Data, rec);
                        if (rms > _peakLevel) _peakLevel = rms;
                    }
                }
            }

            byte[] pcmBytes = _pcm?.ToArray() ?? Array.Empty<byte>();
            double dur = pcmBytes.Length / (double)BytesPerSecond;
            double peak = _peakLevel;
            CleanupNativeLocked();
            byte[] wav = pcmBytes.Length > 0 ? BuildWav(pcmBytes) : Array.Empty<byte>();
            return (wav, dur, peak);
        }
    }

    public void Cancel()
    {
        _ = StopAndBuildWav();
    }

    private void CleanupNativeLocked()
    {
        _recording = false;
        _stopping = true;
        uint hdrSize = (uint)Marshal.SizeOf<WAVEHDR>();
        if (_slots != null)
        {
            foreach (var slot in _slots)
            {
                if (slot == null) continue;
                if (slot.Prepared && _hWaveIn != IntPtr.Zero && slot.HeaderPtr != IntPtr.Zero)
                {
                    try { waveInUnprepareHeader(_hWaveIn, slot.HeaderPtr, hdrSize); } catch { }
                }
                if (slot.HeaderPtr != IntPtr.Zero)
                {
                    Marshal.FreeHGlobal(slot.HeaderPtr);
                    slot.HeaderPtr = IntPtr.Zero;
                }
                if (slot.DataPin.IsAllocated)
                {
                    slot.DataPin.Free();
                }
            }
            _slots = null;
        }

        if (_hWaveIn != IntPtr.Zero)
        {
            try { waveInClose(_hWaveIn); } catch { }
            _hWaveIn = IntPtr.Zero;
        }

        _pcm?.Dispose();
        _pcm = null;
        _event?.Dispose();
        _event = null;
        _worker = null;
    }

    public static byte[] BuildWav(byte[] pcmBytes)
    {
        using var ms = new MemoryStream(44 + pcmBytes.Length);
        using var bw = new BinaryWriter(ms);
        bw.Write("RIFF".ToCharArray());
        bw.Write(36 + pcmBytes.Length);
        bw.Write("WAVE".ToCharArray());
        bw.Write("fmt ".ToCharArray());
        bw.Write(16); // PCM chunk size
        bw.Write(WAVE_FORMAT_PCM);
        bw.Write(Channels);
        bw.Write(SampleRate);
        bw.Write(BytesPerSecond);
        bw.Write((ushort)(Channels * (BitsPerSample / 8)));
        bw.Write(BitsPerSample);
        bw.Write("data".ToCharArray());
        bw.Write(pcmBytes.Length);
        bw.Write(pcmBytes);
        bw.Flush();
        return ms.ToArray();
    }

    public void Dispose()
    {
        Cancel();
    }
}
