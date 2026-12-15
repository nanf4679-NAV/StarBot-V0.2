using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Channels;
using System.Windows;
using System.Windows.Media;

namespace AgyWorkbench;

/// <summary>当前原生语音通话连接的真实助手档案（默认总管，或当前打开的任意 Bot）。</summary>
public sealed record VoiceCallerProfile(
    string Room,
    string RoleId,
    string DisplayName,
    string AvatarId,
    string ModelLabel,
    string SessionId,
    bool Local = false,
    int? SourceGeneration = null,
    int? Epoch = null);

/// <summary>向主聊天窗口提交一轮原生语音对话后返回的真实运行句柄。</summary>
public sealed record VoiceTurnLaunchResult(
    string RunId,
    string RoleId,
    string DisplayName);

/// <summary>
/// 纯原生 Windows 低延迟音频播放器（WinMM waveOut WAV + WPF MediaPlayer MP3 + SAPI 离线兜底）。
/// 支持 80ms 分片实时音量包络回调与 10ms 级即时打断（Barge-In）。
/// </summary>
public sealed class NativeAudioPlayback : IDisposable
{
    private const uint WAVE_MAPPER = 0xFFFFFFFF;
    private const uint CALLBACK_EVENT = 0x00050000;
    private const uint WHDR_DONE = 0x00000001;
    private const ushort WAVE_FORMAT_PCM = 1;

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
    private static extern uint waveOutOpen(out IntPtr phwo, uint uDeviceID, ref WAVEFORMATEX pwfx, IntPtr dwCallback, IntPtr dwInstance, uint fdwOpen);
    [DllImport("winmm.dll")]
    private static extern uint waveOutPrepareHeader(IntPtr hwo, IntPtr pwh, uint cbwh);
    [DllImport("winmm.dll")]
    private static extern uint waveOutWrite(IntPtr hwo, IntPtr pwh, uint cbwh);
    [DllImport("winmm.dll")]
    private static extern uint waveOutUnprepareHeader(IntPtr hwo, IntPtr pwh, uint cbwh);
    [DllImport("winmm.dll")]
    private static extern uint waveOutReset(IntPtr hwo);
    [DllImport("winmm.dll")]
    private static extern uint waveOutClose(IntPtr hwo);

    private readonly object _activeLock = new();
    private IntPtr _activeWaveOut = IntPtr.Zero;
    private MediaPlayer? _activeMp3Player;
    private dynamic? _activeSapi;
    private volatile bool _interrupted;

    public event Action<double>? OutputLevelChanged;

    public void StopImmediate()
    {
        _interrupted = true;
        IntPtr hwo;
        MediaPlayer? mp;
        dynamic? sapi;
        lock (_activeLock)
        {
            hwo = _activeWaveOut;
            mp = _activeMp3Player;
            sapi = _activeSapi;
        }
        if (hwo != IntPtr.Zero)
        {
            try { waveOutReset(hwo); } catch { }
        }
        if (mp != null)
        {
            try
            {
                Application.Current?.Dispatcher.BeginInvoke(() =>
                {
                    try { mp.Stop(); mp.Close(); } catch { }
                });
            }
            catch { }
        }
        if (sapi != null)
        {
            try { sapi.Speak("", 3); } catch { } // SVSFlagsAsync | SVSFPurgeBeforeSpeak
        }
        try { OutputLevelChanged?.Invoke(0.0); } catch { }
    }

    public Task PlayConnectChimeAsync(CancellationToken ct)
    {
        // 生成清脆温和的双音接通提示音（D5 -> A5，24kHz 16-bit mono WAV）
        byte[] wav = SynthesizeChimeWav(new[] { (587.33, 0.095, 0.16), (880.0, 0.145, 0.14) }, 24000);
        return PlayWavAsync(wav, ct);
    }

    private static byte[] SynthesizeChimeWav((double Freq, double Sec, double Amp)[] notes, int sampleRate)
    {
        using var pcm = new MemoryStream();
        using var bw = new BinaryWriter(pcm);
        foreach (var (freq, sec, amp) in notes)
        {
            int count = (int)(sampleRate * sec);
            for (int i = 0; i < count; i++)
            {
                double t = i / (double)sampleRate;
                double env = Math.Min(1.0, i / (sampleRate * 0.012)) * Math.Pow(1.0 - (i / (double)count), 1.6);
                double val = Math.Sin(2.0 * Math.PI * freq * t) * amp * env;
                short s = (short)Math.Clamp(val * 32767.0, -32767, 32767);
                bw.Write(s);
            }
        }
        byte[] raw = pcm.ToArray();
        using var outMs = new MemoryStream(44 + raw.Length);
        using var w = new BinaryWriter(outMs);
        w.Write("RIFF".ToCharArray());
        w.Write(36 + raw.Length);
        w.Write("WAVE".ToCharArray());
        w.Write("fmt ".ToCharArray());
        w.Write(16);
        w.Write((ushort)1);
        w.Write((ushort)1);
        w.Write(sampleRate);
        w.Write(sampleRate * 2);
        w.Write((ushort)2);
        w.Write((ushort)16);
        w.Write("data".ToCharArray());
        w.Write(raw.Length);
        w.Write(raw);
        return outMs.ToArray();
    }

    public Task PlayWavAsync(byte[] wavBytes, CancellationToken ct)
    {
        return Task.Run(() => PlayWavBlocking(wavBytes, ct), ct);
    }

    private void PlayWavBlocking(byte[] wavBytes, CancellationToken ct)
    {
        _interrupted = false;
        if (!TryParseWav(wavBytes, out ushort channels, out uint sampleRate, out ushort bitsPerSample, out int dataOffset, out int dataLen))
        {
            return;
        }
        if (dataLen <= 0 || ct.IsCancellationRequested) return;

        var fmt = new WAVEFORMATEX
        {
            wFormatTag = WAVE_FORMAT_PCM,
            nChannels = channels,
            nSamplesPerSec = sampleRate,
            wBitsPerSample = bitsPerSample,
            nBlockAlign = (ushort)(channels * (bitsPerSample / 8)),
            nAvgBytesPerSec = sampleRate * channels * (uint)(bitsPerSample / 8),
            cbSize = 0,
        };

        using var evt = new AutoResetEvent(false);
        uint mm = waveOutOpen(out IntPtr hwo, WAVE_MAPPER, ref fmt, evt.SafeWaitHandle.DangerousGetHandle(), IntPtr.Zero, CALLBACK_EVENT);
        if (mm != 0 || hwo == IntPtr.Zero) return;

        lock (_activeLock) _activeWaveOut = hwo;
        uint hdrSize = (uint)Marshal.SizeOf<WAVEHDR>();
        // 每 80ms 分一片提交，双缓冲衔接零卡顿，同时实现 80ms 声浪同步与 10ms 秒停
        int blockAlign = Math.Max(2, (int)fmt.nBlockAlign);
        int chunkBytes = Math.Max(blockAlign * 256, ((int)(fmt.nAvgBytesPerSec * 80 / 1000) / blockAlign) * blockAlign);
        int pos = dataOffset;
        int end = Math.Min(wavBytes.Length, dataOffset + dataLen);

        try
        {
            while (pos < end && !ct.IsCancellationRequested && !_interrupted)
            {
                int len = Math.Min(chunkBytes, end - pos);
                byte[] slice = new byte[len];
                Buffer.BlockCopy(wavBytes, pos, slice, 0, len);
                pos += len;

                double rms = ComputePcm16Rms(slice, len);
                try { OutputLevelChanged?.Invoke(rms); } catch { }

                var pin = GCHandle.Alloc(slice, GCHandleType.Pinned);
                IntPtr hdrPtr = Marshal.AllocHGlobal((int)hdrSize);
                bool prepared = false;
                try
                {
                    var hdr = new WAVEHDR
                    {
                        lpData = pin.AddrOfPinnedObject(),
                        dwBufferLength = (uint)len,
                        dwFlags = 0,
                    };
                    Marshal.StructureToPtr(hdr, hdrPtr, false);
                    if (waveOutPrepareHeader(hwo, hdrPtr, hdrSize) != 0) break;
                    prepared = true;
                    evt.Reset();
                    if (waveOutWrite(hwo, hdrPtr, hdrSize) != 0) break;

                    while (!ct.IsCancellationRequested && !_interrupted)
                    {
                        var cur = Marshal.PtrToStructure<WAVEHDR>(hdrPtr);
                        if ((cur.dwFlags & WHDR_DONE) != 0) break;
                        evt.WaitOne(25);
                    }
                    if (ct.IsCancellationRequested || _interrupted)
                    {
                        try { waveOutReset(hwo); } catch { }
                    }
                }
                finally
                {
                    if (prepared) { try { waveOutUnprepareHeader(hwo, hdrPtr, hdrSize); } catch { } }
                    Marshal.FreeHGlobal(hdrPtr);
                    if (pin.IsAllocated) pin.Free();
                }
            }
        }
        finally
        {
            lock (_activeLock)
            {
                if (_activeWaveOut == hwo) _activeWaveOut = IntPtr.Zero;
            }
            try { waveOutReset(hwo); } catch { }
            try { waveOutClose(hwo); } catch { }
            try { OutputLevelChanged?.Invoke(0.0); } catch { }
        }
    }

    public async Task PlayMp3Async(byte[] mp3Bytes, CancellationToken ct)
    {
        _interrupted = false;
        if (mp3Bytes.Length == 0 || ct.IsCancellationRequested) return;
        string tempFile = Path.Combine(Path.GetTempPath(), $"starbot_tts_{Guid.NewGuid():N}.mp3");
        await File.WriteAllBytesAsync(tempFile, mp3Bytes, ct);
        var doneTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        MediaPlayer? player = null;

        try
        {
            var disp = Application.Current?.Dispatcher;
            if (disp == null) return;
            await disp.InvokeAsync(() =>
            {
                player = new MediaPlayer();
                lock (_activeLock) _activeMp3Player = player;
                player.MediaEnded += (_, _) => doneTcs.TrySetResult(true);
                player.MediaFailed += (_, _) => doneTcs.TrySetResult(false);
                player.Open(new Uri(tempFile));
                player.Play();
            });

            using var reg = ct.Register(() =>
            {
                doneTcs.TrySetResult(false);
                try { disp.BeginInvoke(() => { try { player?.Stop(); player?.Close(); } catch { } }); } catch { }
            });

            // 播放期间输出平滑模拟声浪包络
            var rngTick = 0;
            while (!doneTcs.Task.IsCompleted && !ct.IsCancellationRequested && !_interrupted)
            {
                rngTick++;
                double env = 0.35 + 0.38 * Math.Abs(Math.Sin(rngTick * 0.65));
                try { OutputLevelChanged?.Invoke(env); } catch { }
                await Task.WhenAny(doneTcs.Task, Task.Delay(75, ct));
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            try
            {
                var disp = Application.Current?.Dispatcher;
                if (disp != null && player != null)
                {
                    await disp.InvokeAsync(() =>
                    {
                        try { player.Stop(); player.Close(); } catch { }
                    });
                }
            }
            catch { }
            lock (_activeLock)
            {
                if (_activeMp3Player == player) _activeMp3Player = null;
            }
            try { OutputLevelChanged?.Invoke(0.0); } catch { }
            try { if (File.Exists(tempFile)) File.Delete(tempFile); } catch { }
        }
    }

    public Task PlaySapiFallbackAsync(string text, CancellationToken ct)
    {
        return Task.Run(() =>
        {
            _interrupted = false;
            if (string.IsNullOrWhiteSpace(text) || ct.IsCancellationRequested) return;
            try
            {
                var sapiType = Type.GetTypeFromProgID("SAPI.SpVoice");
                if (sapiType == null) return;
                dynamic? voice = Activator.CreateInstance(sapiType);
                if (voice == null) return;
                lock (_activeLock) _activeSapi = voice;
                try
                {
                    voice.Rate = 1;
                    voice.Volume = 100;
                    voice.Speak(text, 1); // SVSFlagsAsync
                    int tick = 0;
                    while (!ct.IsCancellationRequested && !_interrupted)
                    {
                        int state = (int)voice.Status.RunningState;
                        if (state == 1) break; // SRSEDone
                        tick++;
                        try { OutputLevelChanged?.Invoke(0.32 + 0.35 * Math.Abs(Math.Sin(tick * 0.7))); } catch { }
                        Thread.Sleep(70);
                    }
                    if (ct.IsCancellationRequested || _interrupted)
                    {
                        try { voice.Speak("", 3); } catch { }
                    }
                }
                finally
                {
                    lock (_activeLock)
                    {
                        if (ReferenceEquals(_activeSapi, voice)) _activeSapi = null;
                    }
                    try { Marshal.ReleaseComObject(voice); } catch { }
                }
            }
            catch { }
            finally
            {
                try { OutputLevelChanged?.Invoke(0.0); } catch { }
            }
        }, ct);
    }

    private static bool TryParseWav(byte[] wav, out ushort channels, out uint sampleRate, out ushort bitsPerSample, out int dataOffset, out int dataLen)
    {
        channels = 1;
        sampleRate = 24000;
        bitsPerSample = 16;
        dataOffset = 44;
        dataLen = 0;
        if (wav == null || wav.Length < 44) return false;
        if (wav[0] != 'R' || wav[1] != 'I' || wav[2] != 'F' || wav[3] != 'F') return false;
        if (wav[8] != 'W' || wav[9] != 'A' || wav[10] != 'V' || wav[11] != 'E') return false;

        int pos = 12;
        bool gotFmt = false;
        while (pos + 8 <= wav.Length)
        {
            string id = Encoding.ASCII.GetString(wav, pos, 4);
            int size = BitConverter.ToInt32(wav, pos + 4);
            int body = pos + 8;
            if (id == "fmt " && body + 16 <= wav.Length)
            {
                channels = BitConverter.ToUInt16(wav, body + 2);
                sampleRate = BitConverter.ToUInt32(wav, body + 4);
                bitsPerSample = BitConverter.ToUInt16(wav, body + 14);
                gotFmt = true;
            }
            else if (id == "data")
            {
                dataOffset = body;
                dataLen = size <= 0 || body + size > wav.Length ? Math.Max(0, wav.Length - body) : size;
                return gotFmt;
            }
            if (size < 0) break;
            pos = body + size + (size % 2);
        }
        return false;
    }

    private static double ComputePcm16Rms(byte[] pcm, int count)
    {
        int samples = count / 2;
        if (samples <= 0) return 0;
        double sum = 0;
        for (int i = 0; i + 1 < count; i += 2)
        {
            short s = (short)(pcm[i] | (pcm[i + 1] << 8));
            double n = s / 32768.0;
            sum += n * n;
        }
        return Math.Clamp(Math.Pow(Math.Sqrt(sum / samples) * 4.8, 0.72), 0.0, 1.0);
    }

    public void Dispose()
    {
        StopImmediate();
    }
}

/// <summary>
/// 连续 16kHz PCM 麦克风采集与智能 VAD / Barge-In 切句器（基于 WinMM CALLBACK_EVENT 零死锁架构）。
/// 支持 360ms 环形预缓冲（开口不吞字）、防扬声器外放回声的双门限插话检测，以及按住说话（PTT）模式。
/// </summary>
public sealed class ContinuousVadMic : IDisposable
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
    private const int BufferBytes = 1920; // 60ms 一帧
    private const int PreRollFrames = 6;  // 360ms 预缓冲
    private const int SilenceTailFrames = 14; // ~840ms 静默判定一句话说完
    private const int MaxUtteranceBytes = BytesPerSecond * 45;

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
    private static extern uint waveInOpen(out IntPtr phwi, uint uDeviceID, ref WAVEFORMATEX pwfx, IntPtr dwCallback, IntPtr dwInstance, uint fdwOpen);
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
    private BufferSlot[]? _slots;
    private volatile bool _running;
    private volatile bool _stopping;

    private volatile bool _muted;
    private volatile bool _pttMode;
    private volatile bool _pttPressed;
    private volatile bool _assistantSpeaking;
    private volatile bool _listeningPaused;

    private readonly Queue<byte[]> _preRoll = new();
    private MemoryStream? _utterancePcm;
    private bool _inSpeech;
    private int _speechFrames;
    private int _silenceFrames;
    private int _bargeInFrames;
    private double _noiseFloor = 0.04;
    private double _utterancePeak;

    public event Action<double>? InputLevelChanged;
    public event Action? SpeechStarted;
    public event Action? BargeInDetected;
    public event Action<byte[], double>? UtteranceReady;

    public bool IsRunning => _running;

    public void Configure(bool muted, bool pttMode)
    {
        _muted = muted;
        _pttMode = pttMode;
        if (muted)
        {
            ResetSpeechBuffer();
        }
    }

    public void SetAssistantSpeaking(bool speaking)
    {
        _assistantSpeaking = speaking;
        if (speaking)
        {
            _bargeInFrames = 0;
        }
    }

    public void SetListeningPaused(bool paused)
    {
        _listeningPaused = paused;
        if (paused) ResetSpeechBuffer();
    }

    public void SetPttPressed(bool pressed)
    {
        if (!_pttMode) return;
        if (pressed)
        {
            lock (_sync)
            {
                if (_pttPressed || _muted) return;
                _utterancePcm = new MemoryStream(BytesPerSecond * 6);
                _utterancePeak = 0;
                _inSpeech = true;
                _pttPressed = true;
            }
            try { SpeechStarted?.Invoke(); } catch { }
        }
        else
        {
            byte[]? wav = null;
            double dur = 0;
            lock (_sync)
            {
                if (!_pttPressed) return;
                _pttPressed = false;
                if (_utterancePcm != null)
                {
                    byte[] pcm = _utterancePcm.ToArray();
                    dur = pcm.Length / (double)BytesPerSecond;
                    if (dur >= 0.25 && _utterancePeak >= 0.04)
                    {
                        wav = NativeMicRecorder.BuildWav(pcm);
                    }
                    _utterancePcm.Dispose();
                    _utterancePcm = null;
                }
                _inSpeech = false;
            }
            if (wav != null)
            {
                try { UtteranceReady?.Invoke(wav, dur); } catch { }
            }
        }
    }

    public void ResetSpeechBuffer()
    {
        lock (_sync)
        {
            _pttPressed = false;
            _utterancePcm?.Dispose();
            _utterancePcm = null;
            _preRoll.Clear();
            _inSpeech = false;
            _speechFrames = 0;
            _silenceFrames = 0;
            _bargeInFrames = 0;
            _utterancePeak = 0;
        }
    }

    public void Start()
    {
        lock (_sync)
        {
            if (_running) return;
            if (!NativeMicRecorder.HasMicrophone())
            {
                throw new InvalidOperationException("未检测到可用的麦克风设备，请检查电脑麦克风连接与 Windows 隐私权限。");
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
                CleanupLocked();
                throw new InvalidOperationException($"无法打开本机麦克风（错误码 {mm}），请检查是否被其他程序占用。");
            }

            _stopping = false;
            _noiseFloor = 0.04;
            uint hdrSize = (uint)Marshal.SizeOf<WAVEHDR>();
            _slots = new BufferSlot[BufferCount];
            try
            {
                for (int i = 0; i < BufferCount; i++)
                {
                    var data = new byte[BufferBytes];
                    var pin = GCHandle.Alloc(data, GCHandleType.Pinned);
                    IntPtr hdrPtr = Marshal.AllocHGlobal((int)hdrSize);
                    var hdr = new WAVEHDR { lpData = pin.AddrOfPinnedObject(), dwBufferLength = (uint)BufferBytes };
                    Marshal.StructureToPtr(hdr, hdrPtr, false);
                    var slot = new BufferSlot { Data = data, DataPin = pin, HeaderPtr = hdrPtr };
                    _slots[i] = slot;
                    if (waveInPrepareHeader(_hWaveIn, hdrPtr, hdrSize) != 0) throw new InvalidOperationException("麦克风缓冲区准备失败。");
                    slot.Prepared = true;
                    if (waveInAddBuffer(_hWaveIn, hdrPtr, hdrSize) != 0) throw new InvalidOperationException("麦克风采样投递失败。");
                }
                if (waveInStart(_hWaveIn) != 0) throw new InvalidOperationException("启动麦克风失败。");
            }
            catch
            {
                CleanupLocked();
                throw;
            }
            _running = true;
            _worker = new Thread(Loop) { IsBackground = true, Name = "StarBotContinuousVadMic" };
            _worker.Start();
        }
    }

    private void Loop()
    {
        uint hdrSize = (uint)Marshal.SizeOf<WAVEHDR>();
        while (!_stopping)
        {
            _event?.WaitOne(75);
            if (_slots == null || _hWaveIn == IntPtr.Zero) break;

            foreach (var slot in _slots)
            {
                if (slot == null || slot.HeaderPtr == IntPtr.Zero) continue;
                var hdr = Marshal.PtrToStructure<WAVEHDR>(slot.HeaderPtr);
                if ((hdr.dwFlags & WHDR_DONE) == 0) continue;

                int recorded = (int)Math.Min(hdr.dwBytesRecorded, (uint)slot.Data.Length);
                if (recorded >= 2)
                {
                    byte[] frame = new byte[recorded];
                    Buffer.BlockCopy(slot.Data, 0, frame, 0, recorded);
                    ProcessFrame(frame);
                }

                if (!_stopping)
                {
                    hdr.dwBytesRecorded = 0;
                    hdr.dwFlags &= ~WHDR_DONE;
                    Marshal.StructureToPtr(hdr, slot.HeaderPtr, false);
                    waveInAddBuffer(_hWaveIn, slot.HeaderPtr, hdrSize);
                }
            }
        }
    }

    private void ProcessFrame(byte[] frame)
    {
        if (_muted)
        {
            try { InputLevelChanged?.Invoke(0.0); } catch { }
            return;
        }
        double rms = ComputeRms(frame);
        try { InputLevelChanged?.Invoke(rms); } catch { }

        if (_pttMode)
        {
            if (_pttPressed)
            {
                lock (_sync)
                {
                    if (_utterancePcm != null && _utterancePcm.Length < MaxUtteranceBytes)
                    {
                        _utterancePcm.Write(frame, 0, frame.Length);
                        if (rms > _utterancePeak) _utterancePeak = rms;
                    }
                }
            }
            return;
        }

        // 免提 VAD 模式：如果主管正在播报，抬高门限检测真实插话打断（Barge-In），避免回声自打断
        if (_assistantSpeaking)
        {
            double bargeThresh = Math.Clamp(Math.Max(0.46, _noiseFloor * 4.0), 0.44, 0.78);
            if (rms >= bargeThresh)
            {
                _bargeInFrames++;
                lock (_sync)
                {
                    _preRoll.Enqueue(frame);
                    while (_preRoll.Count > PreRollFrames) _preRoll.Dequeue();
                }
                if (_bargeInFrames >= 4) // 约 240ms 持续清晰人声
                {
                    _bargeInFrames = 0;
                    _assistantSpeaking = false;
                    try { BargeInDetected?.Invoke(); } catch { }
                    BeginUtteranceFromPreRoll(rms);
                }
            }
            else
            {
                _bargeInFrames = Math.Max(0, _bargeInFrames - 1);
            }
            return;
        }

        if (_listeningPaused) return;

        // 常规免提监听：动态更新静音底噪（上限 0.12，避免喧闹环境彻底失灵）
        if (!_inSpeech)
        {
            _noiseFloor = _noiseFloor * 0.94 + Math.Min(rms, 0.14) * 0.06;
            lock (_sync)
            {
                _preRoll.Enqueue(frame);
                while (_preRoll.Count > PreRollFrames) _preRoll.Dequeue();
            }
            double startThresh = Math.Clamp(Math.Max(0.14, _noiseFloor * 2.4), 0.14, 0.34);
            if (rms >= startThresh)
            {
                _speechFrames++;
                if (_speechFrames >= 2) // 120ms 确认开口
                {
                    BeginUtteranceFromPreRoll(rms);
                }
            }
            else
            {
                _speechFrames = 0;
            }
            return;
        }

        // 正在说一句：持续收集帧，直到连续静默 ~840ms 或达到时长上限
        byte[]? readyWav = null;
        double readyDur = 0;
        double keepThresh = Math.Clamp(Math.Max(0.10, _noiseFloor * 1.85), 0.10, 0.26);
        lock (_sync)
        {
            if (_utterancePcm != null)
            {
                _utterancePcm.Write(frame, 0, frame.Length);
                if (rms > _utterancePeak) _utterancePeak = rms;
                if (rms >= keepThresh)
                {
                    _silenceFrames = 0;
                }
                else
                {
                    _silenceFrames++;
                }

                if (_silenceFrames >= SilenceTailFrames || _utterancePcm.Length >= MaxUtteranceBytes)
                {
                    byte[] pcm = _utterancePcm.ToArray();
                    // 裁掉尾端约 500ms 纯静音，让转写更快更准
                    int trimBytes = Math.Min(pcm.Length / 3, (int)(BytesPerSecond * 0.45));
                    trimBytes -= trimBytes % 2;
                    int usable = Math.Max(0, pcm.Length - trimBytes);
                    readyDur = usable / (double)BytesPerSecond;
                    if (readyDur >= 0.32 && _utterancePeak >= 0.14)
                    {
                        byte[] trimmed = new byte[usable];
                        Buffer.BlockCopy(pcm, 0, trimmed, 0, usable);
                        readyWav = NativeMicRecorder.BuildWav(trimmed);
                    }
                    _utterancePcm.Dispose();
                    _utterancePcm = null;
                    _inSpeech = false;
                    _speechFrames = 0;
                    _silenceFrames = 0;
                    _utterancePeak = 0;
                }
            }
        }
        if (readyWav != null)
        {
            try { UtteranceReady?.Invoke(readyWav, readyDur); } catch { }
        }
    }

    private void BeginUtteranceFromPreRoll(double initRms)
    {
        lock (_sync)
        {
            _utterancePcm?.Dispose();
            _utterancePcm = new MemoryStream(BytesPerSecond * 8);
            while (_preRoll.Count > 0)
            {
                var pre = _preRoll.Dequeue();
                _utterancePcm.Write(pre, 0, pre.Length);
            }
            _inSpeech = true;
            _silenceFrames = 0;
            _speechFrames = 0;
            _utterancePeak = initRms;
        }
        try { SpeechStarted?.Invoke(); } catch { }
    }

    private static double ComputeRms(byte[] pcm16)
    {
        int samples = pcm16.Length / 2;
        if (samples <= 0) return 0;
        double sum = 0;
        for (int i = 0; i + 1 < pcm16.Length; i += 2)
        {
            short s = (short)(pcm16[i] | (pcm16[i + 1] << 8));
            double norm = s / 32768.0;
            sum += norm * norm;
        }
        return Math.Clamp(Math.Pow(Math.Sqrt(sum / samples) * 5.2, 0.72), 0.0, 1.0);
    }

    public void Stop()
    {
        Thread? joinWorker;
        lock (_sync)
        {
            if (!_running && _hWaveIn == IntPtr.Zero) return;
            _stopping = true;
            if (_hWaveIn != IntPtr.Zero)
            {
                try { waveInStop(_hWaveIn); } catch { }
                try { waveInReset(_hWaveIn); } catch { }
            }
            _event?.Set();
            joinWorker = _worker;
        }
        if (joinWorker != null && joinWorker != Thread.CurrentThread)
        {
            try { joinWorker.Join(900); } catch { }
        }
        lock (_sync)
        {
            CleanupLocked();
        }
    }

    private void CleanupLocked()
    {
        _running = false;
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
                if (slot.DataPin.IsAllocated) slot.DataPin.Free();
            }
            _slots = null;
        }
        if (_hWaveIn != IntPtr.Zero)
        {
            try { waveInClose(_hWaveIn); } catch { }
            _hWaveIn = IntPtr.Zero;
        }
        _utterancePcm?.Dispose();
        _utterancePcm = null;
        _pttPressed = false;
        _preRoll.Clear();
        _event?.Dispose();
        _event = null;
        _worker = null;
    }

    public void Dispose() => Stop();
}

/// <summary>
/// 流式增量分句器：将实时增长的回复正文切分为适合低延迟播报的自然子句，自动跳过代码块与思考标签。
/// </summary>
public sealed class SentenceStreamChunker
{
    private int _cursor;
    private int _emittedCount;
    private string _lastRaw = "";

    public List<string> Feed(string fullText, bool isFinal)
    {
        var results = new List<string>();
        if (string.IsNullOrEmpty(fullText)) return results;

        // 剔除未闭合的 <think>...</think> 区间，避免提前把思考过程念出来
        string visible = StripThinkBlocks(fullText);
        if (visible.Length < _cursor)
        {
            // 如果内容被重写变短，重置游标
            _cursor = 0;
        }
        _lastRaw = visible;

        while (_cursor < visible.Length)
        {
            string rest = visible[_cursor..];
            // 如果当前正好处于未闭合围栏代码块内，等待代码块闭合
            int fenceOpen = rest.IndexOf("```", StringComparison.Ordinal);
            if (fenceOpen == 0)
            {
                int fenceClose = rest.IndexOf("```", 3, StringComparison.Ordinal);
                if (fenceClose < 0)
                {
                    if (!isFinal) break;
                    _cursor = visible.Length;
                    break;
                }
                _cursor += fenceClose + 3;
                continue;
            }
            if (fenceOpen > 0)
            {
                // 把代码块之前的完整句子先吐出去
                string beforeFence = rest[..fenceOpen];
                string clean = CleanForCaption(beforeFence);
                if (clean.Length >= 2)
                {
                    results.Add(clean);
                    _emittedCount++;
                }
                _cursor += fenceOpen;
                continue;
            }

            // 寻找句末标点
            int cut = FindSentenceBoundary(rest, firstSentence: _emittedCount == 0);
            if (cut > 0)
            {
                string seg = rest[..cut];
                _cursor += cut;
                string clean = CleanForCaption(seg);
                if (clean.Length >= 2)
                {
                    results.Add(clean);
                    _emittedCount++;
                }
                continue;
            }

            if (isFinal)
            {
                string tail = CleanForCaption(rest);
                _cursor = visible.Length;
                if (tail.Length >= 1)
                {
                    results.Add(tail);
                    _emittedCount++;
                }
            }
            break;
        }
        return results;
    }

    private static int FindSentenceBoundary(string s, bool firstSentence)
    {
        int minLen = firstSentence ? 6 : 10;
        int softCommaLimit = firstSentence ? 26 : 48;
        int hardLimit = 120;

        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (i + 1 >= minLen && (c is '。' or '！' or '？' or '!' or '?' or '\n'))
            {
                // 避免把小数点或英文字母后的句点当句末
                if (c == '.' && i + 1 < s.Length && char.IsDigit(s[i + 1])) continue;
                return i + 1;
            }
            if (i + 1 >= softCommaLimit && (c is '，' or '；' or '：' or ',' or ';'))
            {
                return i + 1;
            }
            if (i + 1 >= hardLimit && char.IsWhiteSpace(c))
            {
                return i + 1;
            }
        }
        return s.Length >= hardLimit + 30 ? hardLimit : -1;
    }

    private static string StripThinkBlocks(string text)
    {
        string s = Regex.Replace(text, @"<think>[\s\S]*?</think>", "", RegexOptions.IgnoreCase);
        int openThink = s.IndexOf("<think>", StringComparison.OrdinalIgnoreCase);
        if (openThink >= 0) s = s[..openThink];
        return s;
    }

    private static string CleanForCaption(string seg)
    {
        string s = seg.Replace("\r", "").Replace("\n", " ").Trim();
        s = Regex.Replace(s, @"^\s{0,3}#{1,6}\s+", "");
        s = Regex.Replace(s, @"^\s*[-*+]\s+", "");
        s = Regex.Replace(s, @"(\*\*|__|~~)", "");
        s = Regex.Replace(s, @"`([^`]+)`", "$1");
        s = Regex.Replace(s, @"https?://\S+", "");
        s = s.Trim(' ', '\t', '|', '-', '#');
        return s;
    }
}

/// <summary>
/// 原生主管/当前助手实时直连通话会话引擎。
/// 彻底取代「小伴传话筒 + 挂断后写会议记录」，直接让真实主管听你说、现场调工具/云电脑/写代码，并边生成边流式开口回应！
/// </summary>
public sealed class NativeAgentVoiceSession : IDisposable
{
    private sealed record QueuedSpeech(string Sentence, Task<JsonObject?> SynthTask, bool IsAck = false);

    private readonly EngineClient _engine;
    private readonly ContinuousVadMic _mic = new();
    private readonly NativeAudioPlayback _player = new();

    private readonly Func<VoiceCallerProfile> _getCaller;
    private readonly Func<VoiceCallerProfile, string, bool, CancellationToken, Task<VoiceTurnLaunchResult>> _submitTurn;
    private readonly Action? _onHistoryUpdated;

    private readonly object _turnLock = new();
    private CancellationTokenSource? _callCts;
    private CancellationTokenSource? _turnCts;
    private string _activeRunId = "";
    private string _voiceName = "Tina";
    private VoiceCallerProfile _caller = new("role:lead", "lead", "总管", "lead", "", "main");
    private volatile bool _active;
    private volatile bool _muted;
    private volatile bool _pttMode;
    private volatile bool _fastBrainEnabled = true;
    private string _fastBrainLabel = "";
    private int _processingUtterance;

    public bool IsCallActive => _active;
    public bool IsMuted => _muted;
    public bool IsPttMode => _pttMode;
    public bool FastBrainEnabled => _fastBrainEnabled;
    public string FastBrainLabel => _fastBrainLabel;
    public VoiceCallerProfile CurrentCaller => _caller;
    public string CurrentPhase { get; private set; } = "idle";
    public string StatusMessage { get; private set; } = "轻点拨号，直接与总管实时对话";
    public double CurrentAudioLevel { get; private set; }

    public event Action<string, string>? PhaseChanged;
    public event Action<string, string>? TranscriptLine;
    public event Action<JsonObject>? ActivityUpdated;
    public event Action<int>? UsageReported;
    public event Action<string>? CallEnded;

    public NativeAgentVoiceSession(
        EngineClient engine,
        Func<VoiceCallerProfile> getCaller,
        Func<VoiceCallerProfile, string, bool, CancellationToken, Task<VoiceTurnLaunchResult>> submitTurn,
        Action? onHistoryUpdated = null)
    {
        _engine = engine;
        _getCaller = getCaller;
        _submitTurn = submitTurn;
        _onHistoryUpdated = onHistoryUpdated;

        _mic.InputLevelChanged += lvl =>
        {
            if (CurrentPhase is "listening" or "connected") CurrentAudioLevel = lvl;
        };
        _player.OutputLevelChanged += lvl =>
        {
            if (CurrentPhase == "speaking") CurrentAudioLevel = lvl;
        };
        _mic.SpeechStarted += () =>
        {
            if (!_active || _muted) return;
            SetPhase("listening", _pttMode ? "正在收音…松开发送" : "正在听你说话…");
        };
        _mic.BargeInDetected += () =>
        {
            if (!_active) return;
            _ = InterruptCurrentTurnAsync("已插话，继续说…");
        };
        _mic.UtteranceReady += (wav, dur) =>
        {
            if (!_active) return;
            _ = HandleUtteranceAsync(wav, dur);
        };
    }

    public void UpdateFastBrainConfig(bool enabled, string label)
    {
        _fastBrainEnabled = enabled;
        _fastBrainLabel = label ?? "";
    }

    public async Task StartCallAsync(string voiceName, bool pttMode, bool fastBrainEnabled = true, string fastBrainLabel = "")
    {
        if (_active) return;
        _caller = _getCaller();
        _voiceName = string.IsNullOrWhiteSpace(voiceName) ? "Tina" : voiceName;
        _pttMode = pttMode;
        _fastBrainEnabled = fastBrainEnabled;
        _fastBrainLabel = fastBrainLabel ?? "";
        _muted = false;
        _activeRunId = "";
        _callCts?.Cancel();
        _callCts = new CancellationTokenSource();
        _active = true;

        SetPhase("connecting", $"正在连接「{_caller.DisplayName}」…");
        try
        {
            _mic.Configure(muted: false, pttMode: pttMode);
            _mic.SetAssistantSpeaking(false);
            _mic.SetListeningPaused(true);
            _mic.Start();

            // 播放清脆柔和的原生接通提示音，同时防止提示音被自己录进去
            try { await _player.PlayConnectChimeAsync(_callCts.Token); } catch { }
            if (!_active) return;

            _mic.SetListeningPaused(false);
            string brainPrefix = (_fastBrainEnabled && !string.IsNullOrWhiteSpace(_fastBrainLabel))
                ? $"双脑就绪（{_fastBrainLabel} + {_caller.DisplayName}）"
                : $"已接通「{_caller.DisplayName}」";
            string readyMsg = _pttMode
                ? $"{brainPrefix} · 按住说话或按住空格"
                : $"{brainPrefix} · 请直接说话";
            SetPhase("listening", readyMsg);
        }
        catch (Exception ex)
        {
            _active = false;
            _mic.Stop();
            SetPhase("idle", ex.Message);
            CallEnded?.Invoke(ex.Message);
        }
    }

    public void SetMuted(bool muted)
    {
        _muted = muted;
        _mic.Configure(muted: muted, pttMode: _pttMode);
        if (muted && CurrentPhase == "listening")
        {
            CurrentAudioLevel = 0;
            SetPhase("listening", "麦克风已静音 · 点左下角恢复");
        }
        else if (!muted && _active && CurrentPhase == "listening")
        {
            SetPhase("listening", _pttMode ? "按住说话或按住空格" : $"正在听你对「{_caller.DisplayName}」说话…");
        }
    }

    public void CancelPttCapture()
    {
        if (!_pttMode) return;
        _mic.ResetSpeechBuffer();
        if (_active && !_muted && CurrentPhase == "listening")
            SetPhase("listening", "已取消本次录音 · 按住说话或按住空格");
    }

    public async Task SetPttPressedAsync(bool pressed)
    {
        if (!_active || !_pttMode || _muted) return;
        if (pressed)
        {
            await InterruptCurrentTurnAsync("正在收音…松开发送");
        }
        _mic.SetPttPressed(pressed);
    }

    private async Task CancelVoiceRunAsync(string runId)
    {
        try { await _engine.PostAsync("/api/cancel", new JsonObject { ["run"] = runId }); }
        catch { if (_active) SetPhase("listening", "未确认任务已停止，请在任务列表中核对。"); }
    }

    public async Task InterruptCurrentTurnAsync(string? nextStatus = null)
    {
        if (!_active) return;
        string runToCancel;
        lock (_turnLock)
        {
            _turnCts?.Cancel();
            runToCancel = _activeRunId;
            _activeRunId = "";
        }
        _player.StopImmediate();
        _mic.SetAssistantSpeaking(false);
        _mic.SetListeningPaused(false);
        CurrentAudioLevel = 0;

        if (!string.IsNullOrEmpty(runToCancel)) _ = CancelVoiceRunAsync(runToCancel);

        SetPhase("listening", nextStatus ?? $"已打断 · 请继续对「{_caller.DisplayName}」说");
        await Task.CompletedTask;
    }

    public async Task HangUpAsync()
    {
        if (!_active) return;
        _active = false;
        string runToCancel;
        lock (_turnLock)
        {
            _turnCts?.Cancel();
            _callCts?.Cancel();
            runToCancel = _activeRunId;
            _activeRunId = "";
        }
        _player.StopImmediate();
        _mic.Stop();
        CurrentAudioLevel = 0;
        if (!string.IsNullOrEmpty(runToCancel)) _ = CancelVoiceRunAsync(runToCancel);
        CurrentPhase = "idle";
        StatusMessage = $"与「{_caller.DisplayName}」的通话已结束";
        CallEnded?.Invoke(StatusMessage);
        await Task.CompletedTask;
    }

    private async Task HandleUtteranceAsync(byte[] wavBytes, double durationSec)
    {
        if (!_active) return;
        // 如果上一轮还在执行/播报，先无缝打断
        await InterruptCurrentTurnAsync($"正在听写你的话…");

        if (Interlocked.Exchange(ref _processingUtterance, 1) == 1) return;
        CancellationTokenSource turnCts;
        lock (_turnLock)
        {
            _turnCts?.Dispose();
            _turnCts = CancellationTokenSource.CreateLinkedTokenSource(_callCts?.Token ?? CancellationToken.None);
            turnCts = _turnCts;
        }
        var ct = turnCts.Token;

        try
        {
            _mic.SetListeningPaused(true);
            SetPhase("thinking", "正在识别语音…");

            _caller = _getCaller();
            // 1. 语音转文字
            var tr = await _engine.PostAsync("/api/voice/transcribe", new JsonObject
            {
                ["audio_b64"] = Convert.ToBase64String(wavBytes),
                ["lang"] = "zh",
            });
            ct.ThrowIfCancellationRequested();

            string userText = (tr["text"]?.GetValue<string>() ?? "").Trim();
            if (string.IsNullOrWhiteSpace(userText) || IsNoiseOnly(userText))
            {
                _mic.SetListeningPaused(false);
                if (_active) SetPhase("listening", _pttMode ? "按住说话或按住空格" : $"我在听，请对「{_caller.DisplayName}」说…");
                return;
            }

            TranscriptLine?.Invoke("你", userText);

            // 2. 刷新当前通话对象，优先通过「前置极速快答模型」做 1 秒级路由决策：
            //    - 简单闲聊/短问答：直接由快答模型第一人称秒回并同步落盘到聊天历史；
            //    - 需工具/文件/深度推理：快答模型 0.5 秒内开口应答防冷场，同时并行拉起深度总管处理！
            if (_getCaller() != _caller)
                throw new InvalidOperationException("当前话题已切换，刚才的语音未发送。");
            string ackSentence = "";
            Task<JsonObject?>? ackSynthTask = null;

            if (_fastBrainEnabled && !_caller.Local && _caller.Epoch.HasValue)
            {
                SetPhase("thinking", "正在极速应答…");
                JsonObject? fastRes = null;
                try
                {
                    fastRes = await _engine.PostAsync("/api/voice/fast-turn", new JsonObject
                    {
                        ["room"] = _caller.Room,
                        ["role"] = _caller.RoleId,
                        ["session"] = _caller.SessionId,
                        ["epoch"] = _caller.Epoch,
                        ["role_name"] = _caller.DisplayName,
                        ["text"] = userText,
                        ["save_to_history"] = true,
                    });
                }
                catch
                {
                    fastRes = null;
                }
                ct.ThrowIfCancellationRequested();

                if (fastRes?["reason"]?.ToString() == "stale_context" || _getCaller() != _caller)
                    throw new InvalidOperationException("对话已更换，请在当前话题重新提问。");

                bool fastOk = fastRes?["ok"]?.GetValue<bool>() == true && fastRes["available"]?.GetValue<bool>() == true;
                string fastRoute = fastRes?["route"]?.GetValue<string>() ?? "escalate";
                string fastReply = (fastRes?["reply"]?.GetValue<string>() ?? "").Trim();
                string fastModel = fastRes?["model"]?.GetValue<string>() ?? _fastBrainLabel;
                if (!string.IsNullOrWhiteSpace(fastModel)) _fastBrainLabel = fastModel;

                if (fastOk && fastRoute == "direct" && !string.IsNullOrWhiteSpace(fastReply))
                {
                    _onHistoryUpdated?.Invoke();
                    await SpeakSentencesDirectlyAsync(fastReply, _caller.DisplayName, fastModel, ct);
                    if (_active && !ct.IsCancellationRequested)
                    {
                        _mic.SetAssistantSpeaking(false);
                        _mic.SetListeningPaused(false);
                        SetPhase("listening", _pttMode ? "按住说话或按住空格" : "请继续说…");
                    }
                    return;
                }

                if (fastOk && fastRoute == "escalate" && !string.IsNullOrWhiteSpace(fastReply))
                {
                    ackSentence = fastReply;
                    // 立即在后台并发合成过渡应答语，不等深思总管启动完成！
                    ackSynthTask = SynthesizeSentenceAsync(ackSentence, ct);
                }
            }

            // 3. 并行拉起真实深度总管回合 + 单消费者无缝流式播报流水线（先播过渡应答，再无衔接延迟播报总管正文）
            if (string.IsNullOrEmpty(ackSentence))
            {
                SetPhase("thinking", $"「{_caller.DisplayName}」正在深度处理…");
            }
            ct.ThrowIfCancellationRequested();
            var launchTask = _submitTurn(_caller, userText, true, ct);
            await StreamRunAndSpeakAsync(launchTask, _caller.DisplayName, _caller.RoleId, ct, ackSentence, ackSynthTask);

            if (_active && !ct.IsCancellationRequested)
            {
                _mic.SetAssistantSpeaking(false);
                _mic.SetListeningPaused(false);
                SetPhase("listening", _pttMode ? "按住说话或按住空格" : "请继续说…");
            }
        }
        catch (OperationCanceledException)
        {
            // 用户主动插话或挂断，静默收敛
        }
        catch (Exception ex)
        {
            if (_active)
            {
                _mic.SetAssistantSpeaking(false);
                _mic.SetListeningPaused(false);
                SetPhase("listening", ex.Message);
            }
        }
        finally
        {
            lock (_turnLock)
            {
                if (_turnCts == turnCts) _activeRunId = "";
            }
            Interlocked.Exchange(ref _processingUtterance, 0);
        }
    }

    private async Task SpeakSentencesDirectlyAsync(string replyText, string displayName, string fastModel, CancellationToken ct)
    {
        var chunker = new SentenceStreamChunker();
        var sentences = chunker.Feed(replyText, isFinal: true);
        if (sentences.Count == 0 && !string.IsNullOrWhiteSpace(replyText))
        {
            sentences.Add(replyText.Trim());
        }
        if (sentences.Count == 0) return;

        var queue = new List<QueuedSpeech>(sentences.Count);
        foreach (string s in sentences)
        {
            if (ct.IsCancellationRequested || string.IsNullOrWhiteSpace(s)) continue;
            TranscriptLine?.Invoke(displayName, s);
            queue.Add(new QueuedSpeech(s, SynthesizeSentenceAsync(s, ct)));
        }

        bool startedSpeaking = false;
        try
        {
            foreach (var item in queue)
            {
                ct.ThrowIfCancellationRequested();
                JsonObject? ttsRes = null;
                try { ttsRes = await item.SynthTask; } catch { continue; }
                ct.ThrowIfCancellationRequested();
                if (ttsRes == null || ttsRes["empty"]?.GetValue<bool>() == true) continue;

                if (!startedSpeaking)
                {
                    startedSpeaking = true;
                    _mic.SetListeningPaused(false);
                    _mic.SetAssistantSpeaking(true);
                    string tag = string.IsNullOrWhiteSpace(fastModel) ? "极速快答" : $"极速快答 · {fastModel}";
                    SetPhase("speaking", $"「{displayName}」{tag}（随时可插话）");
                }

                string format = ttsRes["format"]?.GetValue<string>() ?? "";
                string b64 = ttsRes["audio_b64"]?.GetValue<string>() ?? "";
                string spokenText = ttsRes["text"]?.GetValue<string>() ?? item.Sentence;

                if (!string.IsNullOrEmpty(b64))
                {
                    byte[] bytes = Convert.FromBase64String(b64);
                    if (format == "mp3")
                        await _player.PlayMp3Async(bytes, ct);
                    else
                        await _player.PlayWavAsync(bytes, ct);
                }
                else if (format == "sapi" || ttsRes["fallback"]?.GetValue<string>() == "sapi")
                {
                    await _player.PlaySapiFallbackAsync(spokenText, ct);
                }
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            _mic.SetAssistantSpeaking(false);
            CurrentAudioLevel = 0;
        }
    }

    private async Task StreamRunAndSpeakAsync(
        Task<VoiceTurnLaunchResult> launchTask,
        string fallbackDisplayName,
        string fallbackRoleId,
        CancellationToken ct,
        string ackSentence = "",
        Task<JsonObject?>? ackSynthTask = null)
    {
        var channel = Channel.CreateUnbounded<QueuedSpeech>();
        var chunker = new SentenceStreamChunker();
        bool startedRealSpeech = false;
        string displayName = fallbackDisplayName;
        string lastActivityText = "";

        // 如果前置快答模型给出了秒回过渡句，先入队立即开口，避免深度总管冷场！
        if (!string.IsNullOrWhiteSpace(ackSentence) && ackSynthTask != null)
        {
            TranscriptLine?.Invoke(displayName, ackSentence);
            channel.Writer.TryWrite(new QueuedSpeech(ackSentence, ackSynthTask, IsAck: true));
        }

        // 后台单消费者顺序播放器：先播过渡应答，再无缝衔接总管流式正文，零音轨冲突
        var playbackTask = Task.Run(async () =>
        {
            try
            {
                await foreach (var item in channel.Reader.ReadAllAsync(ct))
                {
                    JsonObject? ttsRes = null;
                    try { ttsRes = await item.SynthTask; } catch { continue; }
                    ct.ThrowIfCancellationRequested();
                    if (ttsRes == null || ttsRes["empty"]?.GetValue<bool>() == true) continue;

                    _mic.SetListeningPaused(false);
                    _mic.SetAssistantSpeaking(true);
                    if (item.IsAck)
                    {
                        SetPhase("speaking", $"「{displayName}」先应答 · 深度大脑同步处理中…");
                    }
                    else if (!startedRealSpeech)
                    {
                        startedRealSpeech = true;
                        SetPhase("speaking", $"「{displayName}」正在回答…（随时可插话）");
                    }

                    string format = ttsRes["format"]?.GetValue<string>() ?? "";
                    string b64 = ttsRes["audio_b64"]?.GetValue<string>() ?? "";
                    string spokenText = ttsRes["text"]?.GetValue<string>() ?? item.Sentence;

                    if (!string.IsNullOrEmpty(b64))
                    {
                        byte[] bytes = Convert.FromBase64String(b64);
                        if (format == "mp3")
                            await _player.PlayMp3Async(bytes, ct);
                        else
                            await _player.PlayWavAsync(bytes, ct);
                    }
                    else if (format == "sapi" || ttsRes["fallback"]?.GetValue<string>() == "sapi")
                    {
                        await _player.PlaySapiFallbackAsync(spokenText, ct);
                    }

                    // 过渡应答播完后，如果总管正文尚未产出，恢复思考提示态（不把麦克风误锁成正在播报）
                    if (item.IsAck && !startedRealSpeech && !channel.Reader.TryPeek(out _))
                    {
                        _mic.SetAssistantSpeaking(false);
                        CurrentAudioLevel = 0;
                        if (_active && !ct.IsCancellationRequested)
                        {
                            string waitHint = string.IsNullOrWhiteSpace(lastActivityText)
                                ? $"「{displayName}」正在深度思考并处理…"
                                : lastActivityText;
                            SetPhase("thinking", waitHint);
                        }
                    }
                }
            }
            catch (OperationCanceledException) { }
            finally
            {
                _mic.SetAssistantSpeaking(false);
                CurrentAudioLevel = 0;
            }
        }, ct);

        void EnqueueSentences(List<string> sentences)
        {
            foreach (string s in sentences)
            {
                if (ct.IsCancellationRequested || string.IsNullOrWhiteSpace(s)) continue;
                TranscriptLine?.Invoke(displayName, s);
                // 立即并发触发后端 TTS 合成，不等上一句播完！
                var synthTask = SynthesizeSentenceAsync(s, ct);
                channel.Writer.TryWrite(new QueuedSpeech(s, synthTask));
            }
        }

        try
        {
            var launch = await launchTask;
            bool cancelLateRun;
            lock (_turnLock)
            {
                cancelLateRun = ct.IsCancellationRequested || !_active;
                if (!cancelLateRun) _activeRunId = launch.RunId;
            }
            if (cancelLateRun)
            {
                if (!string.IsNullOrEmpty(launch.RunId)) await CancelVoiceRunAsync(launch.RunId);
                throw new OperationCanceledException(ct);
            }
            if (string.IsNullOrEmpty(launch.RunId))
            {
                throw new InvalidOperationException("未能向主会话发起语音回合。");
            }
            displayName = string.IsNullOrWhiteSpace(launch.DisplayName) ? fallbackDisplayName : launch.DisplayName;
            string roleId = string.IsNullOrWhiteSpace(launch.RoleId) ? fallbackRoleId : launch.RoleId;

            string latestText = "";
            string lastApprovalId = "";
            while (!ct.IsCancellationRequested && _active)
            {
                JsonObject runObj;
                try
                {
                    runObj = await _engine.GetAsync($"/api/run?id={Uri.EscapeDataString(launch.RunId)}");
                }
                catch
                {
                    await Task.Delay(180, ct);
                    continue;
                }

                string status = runObj["status"]?.GetValue<string>() ?? "running";

                // 如果主管请求了需要用户亲自确认的敏感本机操作，立刻在通话窗和语音里提醒用户去主窗口点允许或拒绝
                if (runObj["approval"] is JsonObject appObj)
                {
                    string aid = appObj["id"]?.GetValue<string>() ?? "pending";
                    if (aid != lastApprovalId)
                    {
                        lastApprovalId = aid;
                        string targetLbl = appObj["preview"]?["target"]?.GetValue<string>()
                            ?? appObj["preview"]?["label"]?.GetValue<string>()
                            ?? "本机操作";
                        string notice = $"等待你在主窗口确认操作：{targetLbl}";
                        SetPhase("thinking", notice);
                        ActivityUpdated?.Invoke(new JsonObject
                        {
                            ["assignee"] = displayName,
                            ["status"] = "running",
                            ["task"] = notice,
                        });
                        EnqueueSentences(new List<string> { $"需要你在主窗口点一下确认，是否允许我执行{targetLbl}。" });
                    }
                }
                else if (!string.IsNullOrEmpty(lastApprovalId))
                {
                    lastApprovalId = "";
                    SetPhase("thinking", $"「{displayName}」正在继续执行…");
                }

                // 实时读取工具执行进度，在通话界面呈现「正在查看云电脑 / 正在调用子智能体…」
                string actHint = ExtractLatestActivityHint(runObj, displayName);
                if (!string.IsNullOrEmpty(actHint) && actHint != lastActivityText)
                {
                    lastActivityText = actHint;
                    ActivityUpdated?.Invoke(new JsonObject
                    {
                        ["assignee"] = displayName,
                        ["status"] = status is "done" or "partial" ? "done" : status == "failed" ? "failed" : "running",
                        ["task"] = actHint,
                    });
                    if (!startedRealSpeech && status == "running" && CurrentPhase != "speaking")
                    {
                        SetPhase("thinking", actHint);
                    }
                }

                // 实时抽取流式正文（优先 live_output[roleId].text，其次结束后的 reply 事件）
                string currentText = ExtractStreamingReplyText(runObj, roleId);
                if (currentText.Length > latestText.Length)
                {
                    latestText = currentText;
                    EnqueueSentences(chunker.Feed(latestText, isFinal: false));
                }
                else if (!startedRealSpeech && CurrentPhase != "speaking" && HasThinkingStream(runObj, roleId) && string.IsNullOrEmpty(lastActivityText))
                {
                    SetPhase("thinking", $"「{displayName}」正在深度思考…");
                }

                if (status is "done" or "partial" or "failed" or "cancelled")
                {
                    // 结束时再拉取完整最终回复（防止流式末尾漏字或非流式模型一次性返回）
                    string finalText = ExtractFinalReplyText(runObj, roleId);
                    if (finalText.Length >= latestText.Length) latestText = finalText;
                    if (status == "failed" && string.IsNullOrWhiteSpace(latestText))
                    {
                        string err = runObj["error"]?.GetValue<string>() ?? "这一轮执行遇到了一点问题。";
                        latestText = err;
                    }
                    EnqueueSentences(chunker.Feed(latestText, isFinal: true));

                    int totalTokens = ExtractTotalTokens(runObj);
                    if (totalTokens > 0) UsageReported?.Invoke(totalTokens);

                    if (!string.IsNullOrEmpty(lastActivityText))
                    {
                        ActivityUpdated?.Invoke(new JsonObject
                        {
                            ["assignee"] = displayName,
                            ["status"] = status == "failed" ? "failed" : "done",
                            ["task"] = lastActivityText,
                        });
                    }
                    break;
                }

                await Task.Delay(110, ct);
            }
        }
        finally
        {
            channel.Writer.TryComplete();
        }

        await playbackTask;
    }

    private async Task<JsonObject?> SynthesizeSentenceAsync(string sentence, CancellationToken ct)
    {
        if (ct.IsCancellationRequested) return null;
        try
        {
            return await _engine.PostAsync("/api/voice/tts", new JsonObject
            {
                ["text"] = sentence,
                ["voice"] = _voiceName,
            });
        }
        catch
        {
            return new JsonObject { ["fallback"] = "sapi", ["format"] = "sapi", ["text"] = sentence };
        }
    }

    private static string ExtractStreamingReplyText(JsonObject runObj, string roleId)
    {
        // /api/run 返回 live: [{role, kind: "reply"|"thought"|"subagent"|"command", text}]
        if (runObj["live"] is JsonArray liveArr)
        {
            string fallback = "";
            foreach (var item in liveArr)
            {
                if (item is not JsonObject lo) continue;
                string kind = lo["kind"]?.GetValue<string>() ?? "";
                if (kind != "reply") continue;
                string role = lo["role"]?.GetValue<string>() ?? "";
                string text = lo["text"]?.GetValue<string>() ?? "";
                if (string.IsNullOrEmpty(text)) continue;
                if (role == roleId) return text;
                fallback = text;
            }
            if (!string.IsNullOrEmpty(fallback)) return fallback;
        }
        return ExtractFinalReplyText(runObj, roleId);
    }

    private static bool HasThinkingStream(JsonObject runObj, string roleId)
    {
        if (runObj["live"] is JsonArray liveArr)
        {
            foreach (var item in liveArr)
            {
                if (item is not JsonObject lo) continue;
                string kind = lo["kind"]?.GetValue<string>() ?? "";
                if (kind == "thought" && !string.IsNullOrWhiteSpace(lo["text"]?.GetValue<string>()))
                {
                    return true;
                }
            }
        }
        return false;
    }

    private static string ExtractFinalReplyText(JsonObject runObj, string roleId)
    {
        string resultText = (runObj["result"]?.GetValue<string>() ?? "").Trim();
        if (runObj["events"] is JsonArray events)
        {
            string best = "";
            foreach (var node in events)
            {
                if (node is not JsonObject ev) continue;
                string phase = ev["phase"]?.GetValue<string>() ?? "";
                string role = ev["role"]?.GetValue<string>() ?? "";
                if (phase is "reply" or "answer" or "finish" or "conversation" or "chat" or "work")
                {
                    string txt = ev["text"]?.GetValue<string>() ?? "";
                    if (!string.IsNullOrWhiteSpace(txt) && (role == roleId || string.IsNullOrEmpty(best)))
                    {
                        best = txt;
                    }
                }
            }
            if (!string.IsNullOrWhiteSpace(best)) return best;
        }
        return resultText;
    }

    private static string ExtractLatestActivityHint(JsonObject runObj, string displayName)
    {
        // 1) 优先检查子智能体实时并发状态
        if (runObj["live"] is JsonArray liveArr)
        {
            foreach (var item in liveArr)
            {
                if (item is not JsonObject lo) continue;
                string kind = lo["kind"]?.GetValue<string>() ?? "";
                string raw = lo["text"]?.GetValue<string>() ?? "";
                if (kind == "subagent" && !string.IsNullOrWhiteSpace(raw))
                {
                    try
                    {
                        var snap = JsonNode.Parse(raw)?.AsObject();
                        int running = snap?["running"]?.GetValue<int>() ?? 0;
                        int done = snap?["completed"]?.GetValue<int>() ?? 0;
                        int total = snap?["total"]?.GetValue<int>() ?? 0;
                        if (total > 0)
                            return $"{displayName}正在调度子智能体（{done}/{total}，运行中 {running}）…";
                    }
                    catch { }
                    return $"{displayName}正在并行调度子智能体…";
                }
                if (kind == "command" && !string.IsNullOrWhiteSpace(raw))
                {
                    return $"{displayName}正在执行本机命令…";
                }
            }
        }

        // 2) 检查最新工具事件
        if (runObj["events"] is not JsonArray events) return "";
        for (int i = events.Count - 1; i >= 0; i--)
        {
            if (events[i] is not JsonObject ev) continue;
            string phase = ev["phase"]?.GetValue<string>() ?? "";
            string txt = (ev["text"]?.GetValue<string>() ?? "").Trim();
            if (string.IsNullOrEmpty(txt)) continue;
            if (phase is "tool_call" or "tool" or "subagent" or "active" or "delegate")
            {
                if (txt.Contains("cloud_pc", StringComparison.OrdinalIgnoreCase) || txt.Contains("云电脑"))
                    return $"{displayName}正在操作云电脑…";
                if (txt.Contains("spawn_subagent", StringComparison.OrdinalIgnoreCase) || txt.Contains("子智能体"))
                    return $"{displayName}正在并行调度子智能体…";
                if (txt.Contains("web_search", StringComparison.OrdinalIgnoreCase) || txt.Contains("联网"))
                    return $"{displayName}正在联网检索资料…";
                if (txt.Contains("generate_image", StringComparison.OrdinalIgnoreCase) || txt.Contains("生图"))
                    return $"{displayName}正在绘制图片…";
                if (txt.Contains("browser", StringComparison.OrdinalIgnoreCase) || txt.Contains("浏览器"))
                    return $"{displayName}正在操作浏览器…";
                if (txt.Length > 42) txt = txt[..42] + "…";
                return txt;
            }
        }
        return "";
    }

    private static int ExtractTotalTokens(JsonObject runObj)
    {
        if (runObj["usage"] is JsonObject u)
        {
            if (u["metrics"] is JsonObject m)
            {
                if (m["total"]?["value"] != null) return m["total"]!["value"]!.GetValue<int>();
                int inp = m["input"]?["value"]?.GetValue<int>() ?? 0;
                int outp = m["output"]?["value"]?.GetValue<int>() ?? 0;
                if (inp + outp > 0) return inp + outp;
            }
            if (u["total_tokens"] != null) return u["total_tokens"]!.GetValue<int>();
            int i2 = u["input_tokens"]?.GetValue<int>() ?? 0;
            int o2 = u["output_tokens"]?.GetValue<int>() ?? 0;
            return i2 + o2;
        }
        return 0;
    }

    private static bool IsNoiseOnly(string s)
    {
        string stripped = Regex.Replace(s, @"[\s\p{P}\p{S}]", "");
        if (stripped.Length == 0) return true;
        return stripped is "嗯" or "啊" or "哦" or "呃" or "哼" or "啧";
    }

    private void SetPhase(string phase, string msg)
    {
        CurrentPhase = phase;
        StatusMessage = msg;
        PhaseChanged?.Invoke(phase, msg);
    }

    public void Dispose()
    {
        _active = false;
        try { _turnCts?.Cancel(); } catch { }
        try { _callCts?.Cancel(); } catch { }
        _player.Dispose();
        _mic.Dispose();
    }
}
