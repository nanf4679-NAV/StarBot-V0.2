using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;

namespace AgyWorkbench;

/// <summary>
/// 统一实时语音通话引擎门面：
/// 1) 默认「原生主管直连（native_agent）」：纯原生 WinMM VAD/Barge-In + 前置极速快答模型秒回路由 + 深度总管工具链与流式逐句并发 TTS；
/// 2) 可选「百炼 Omni 极速专线（omni_realtime）」：0x0 离屏 WebRTC 端到端全双工纯语音模式。
/// </summary>
public sealed class HeadlessVoiceEngine : IDisposable
{
    private readonly EngineClient _engine;
    private NativeAgentVoiceSession? _nativeSession;
    private Func<VoiceCallerProfile>? _getCaller;
    private Func<VoiceCallerProfile, string, bool, CancellationToken, Task<VoiceTurnLaunchResult>>? _submitTurn;
    private Action? _onHistoryUpdated;

    // 百炼 WebRTC 离屏传输层（仅在切换到 omni_realtime 模式时按需初始化）
    private HwndSource? _offscreenHwnd;
    private CoreWebView2Controller? _controller;
    private TaskCompletionSource<bool>? _readyTcs;
    private bool _transportReady;
    private readonly List<(string Speaker, string Text)> _activeTranscript = new();
    private DateTime _callStartedAtUtc;

    public string ActiveEngineMode { get; private set; } = "native_agent";
    public bool ShouldPersistCallSummary => ActiveEngineMode == "omni_realtime";
    public bool IsCallActive { get; private set; }
    public bool IsMuted { get; private set; }
    public bool IsPttMode { get; private set; }
    public bool IsTransportReady => _transportReady;
    public string CurrentPhase { get; private set; } = "idle";
    public string StatusMessage { get; private set; } = "轻点下方拨号，直接与总管对话";
    public double CurrentAudioLevel => _nativeSession?.CurrentAudioLevel ?? 0.0;
    public VoiceCallerProfile CurrentCaller =>
        (_nativeSession != null && _nativeSession.IsCallActive)
            ? _nativeSession.CurrentCaller
            : (_getCaller != null ? _getCaller() : new VoiceCallerProfile("role:lead", "lead", "总管", "lead", "", "main"));

    public event Action<string, string>? PhaseChanged;
    public event Action<string, string>? TranscriptLine;
    public event Action<JsonObject>? JobUpdated;
    public event Action<int>? UsageReported;
    public event Action<string>? CallEnded;

    public HeadlessVoiceEngine(EngineClient engine)
    {
        _engine = engine;
    }

    public void BindNativeAgentHooks(
        Func<VoiceCallerProfile> getCaller,
        Func<VoiceCallerProfile, string, bool, CancellationToken, Task<VoiceTurnLaunchResult>> submitTurn,
        Action? onHistoryUpdated = null)
    {
        _getCaller = getCaller;
        _submitTurn = submitTurn;
        _onHistoryUpdated = onHistoryUpdated;
        _nativeSession?.Dispose();
        _nativeSession = new NativeAgentVoiceSession(_engine, getCaller, submitTurn, onHistoryUpdated);
        _nativeSession.PhaseChanged += (phase, msg) =>
        {
            if (ActiveEngineMode != "native_agent") return;
            IsCallActive = _nativeSession.IsCallActive;
            IsMuted = _nativeSession.IsMuted;
            CurrentPhase = phase;
            StatusMessage = msg;
            PhaseChanged?.Invoke(phase, msg);
        };
        _nativeSession.TranscriptLine += (spk, txt) =>
        {
            if (ActiveEngineMode != "native_agent") return;
            TranscriptLine?.Invoke(spk, txt);
        };
        _nativeSession.ActivityUpdated += obj =>
        {
            if (ActiveEngineMode != "native_agent") return;
            JobUpdated?.Invoke(obj);
        };
        _nativeSession.UsageReported += tokens =>
        {
            if (ActiveEngineMode != "native_agent") return;
            UsageReported?.Invoke(tokens);
        };
        _nativeSession.CallEnded += msg =>
        {
            if (ActiveEngineMode != "native_agent") return;
            IsCallActive = false;
            IsMuted = false;
            CurrentPhase = "idle";
            StatusMessage = msg;
            CallEnded?.Invoke(msg);
        };
    }

    public void UpdateFastBrainConfig(bool enabled, string label)
    {
        _nativeSession?.UpdateFastBrainConfig(enabled, label);
    }

    public VoiceCallerProfile PeekTargetCaller()
    {
        return _getCaller != null
            ? _getCaller()
            : new VoiceCallerProfile("role:lead", "lead", "总管", "lead", "", "main");
    }

    private async Task EnsureTransportAsync()
    {
        if (_controller != null && _transportReady) return;

        if (_offscreenHwnd == null)
        {
            var p = new HwndSourceParameters("StarryHeadlessRtcAudio")
            {
                PositionX = -32000,
                PositionY = -32000,
                Width = 1,
                Height = 1,
                WindowStyle = unchecked((int)0x80000000),
            };
            _offscreenHwnd = new HwndSource(p);
        }

        _readyTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (_controller == null)
        {
            string userData = System.IO.Path.Combine(_engine.DataDir, "rtc-media-cache");
            Directory.CreateDirectory(userData);
            var opts = new CoreWebView2EnvironmentOptions("--autoplay-policy=no-user-gesture-required");
            var env = await CoreWebView2Environment.CreateAsync(null, userData, opts);
            _controller = await env.CreateCoreWebView2ControllerAsync(_offscreenHwnd.Handle);
            _controller.Bounds = new System.Drawing.Rectangle(0, 0, 1, 1);
            _controller.IsVisible = true;

            var core = _controller.CoreWebView2;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsStatusBarEnabled = false;

            core.PermissionRequested += (_, e) =>
            {
                e.State = e.PermissionKind == CoreWebView2PermissionKind.Microphone
                    ? CoreWebView2PermissionState.Allow
                    : CoreWebView2PermissionState.Deny;
                e.Handled = true;
            };

            core.WebMessageReceived += (_, e) =>
            {
                if (ActiveEngineMode != "omni_realtime") return;
                try
                {
                    var msg = JsonNode.Parse(e.TryGetWebMessageAsString())?.AsObject();
                    if (msg == null) return;
                    string type = msg["type"]?.GetValue<string>() ?? "";
                    switch (type)
                    {
                        case "ready":
                            _transportReady = true;
                            _readyTcs?.TrySetResult(true);
                            break;
                        case "phase":
                            CurrentPhase = msg["phase"]?.GetValue<string>() ?? "connected";
                            StatusMessage = msg["message"]?.GetValue<string>() ?? "";
                            PhaseChanged?.Invoke(CurrentPhase, StatusMessage);
                            break;
                        case "line":
                        {
                            string spk = msg["speaker"]?.GetValue<string>() ?? "小伴";
                            string txt = msg["text"]?.GetValue<string>() ?? "";
                            if (!string.IsNullOrWhiteSpace(txt) && spk != "工作台")
                            {
                                lock (_activeTranscript) _activeTranscript.Add((spk, txt.Trim()));
                            }
                            TranscriptLine?.Invoke(spk, txt);
                            break;
                        }
                        case "job":
                            if (msg["job"] is JsonObject jobObj) JobUpdated?.Invoke(jobObj);
                            break;
                        case "usage":
                            if (msg["tokens"] != null) UsageReported?.Invoke(msg["tokens"]!.GetValue<int>());
                            break;
                        case "ended":
                            IsCallActive = false;
                            IsMuted = false;
                            CurrentPhase = "idle";
                            StatusMessage = msg["message"]?.GetValue<string>() ?? "通话已结束";
                            CallEnded?.Invoke(StatusMessage);
                            break;
                    }
                }
                catch { }
            };
        }

        _transportReady = false;
        _controller.CoreWebView2.Navigate($"http://127.0.0.1:{_engine.Port}/webrtc-transport");
        await Task.WhenAny(_readyTcs.Task, Task.Delay(4000));
        if (!_transportReady)
        {
            throw new InvalidOperationException("实时语音传输层未能就绪，请重试。");
        }
    }

    public async Task StartCallAsync(JsonArray members, JsonObject? options = null)
    {
        if (IsCallActive) return;

        string requestedMode = options?["engine_mode"]?.GetValue<string>() ?? "";
        string voiceName = options?["voice"]?.GetValue<string>() ?? "Tina";
        bool pttMode = options?["ptt_mode"]?.GetValue<bool>() ?? false;
        bool fastEnabled = true;
        string fastLabel = "";
        JsonObject? statusSnap = null;
        try
        {
            statusSnap = await _engine.GetAsync("/api/voice/status");
            if (string.IsNullOrWhiteSpace(requestedMode))
                requestedMode = statusSnap["engine_mode"]?.GetValue<string>() ?? "native_agent";
            if (options?["voice"] == null && statusSnap["voice_name"] != null)
                voiceName = statusSnap["voice_name"]!.GetValue<string>();
            if (options?["ptt_mode"] == null && statusSnap["ptt_mode"] != null)
                pttMode = statusSnap["ptt_mode"]!.GetValue<bool>();
            if (statusSnap["fast_llm_enabled"] != null)
                fastEnabled = statusSnap["fast_llm_enabled"]!.GetValue<bool>();
            fastLabel = statusSnap["fast_llm_resolved"]?.GetValue<string>() ?? "";
        }
        catch { }

        ActiveEngineMode = (requestedMode == "omni_realtime") ? "omni_realtime" : "native_agent";
        IsPttMode = pttMode;
        IsMuted = false;
        lock (_activeTranscript) _activeTranscript.Clear();
        _callStartedAtUtc = DateTime.UtcNow;

        if (ActiveEngineMode == "native_agent" && _nativeSession != null)
        {
            IsCallActive = true;
            await _nativeSession.StartCallAsync(voiceName, pttMode, fastEnabled, fastLabel);
            IsCallActive = _nativeSession.IsCallActive;
            return;
        }

        ActiveEngineMode = "omni_realtime";
        IsCallActive = true;
        CurrentPhase = "connecting";
        StatusMessage = "正在接入百炼语音专线…";
        PhaseChanged?.Invoke(CurrentPhase, StatusMessage);

        try
        {
            await EnsureTransportAsync();
            if (_controller == null) throw new InvalidOperationException("未能初始化实时音频传输层。");
            var callOpts = options != null ? JsonNode.Parse(options.ToJsonString())?.AsObject() ?? new JsonObject() : new JsonObject();
            callOpts["voice"] = voiceName;
            callOpts["ptt_mode"] = pttMode;
            if (statusSnap?["memory_prompt"] != null) callOpts["memory_prompt"] = statusSnap["memory_prompt"]!.GetValue<string>();

            string tokenJson = JsonSerializer.Serialize(_engine.Token);
            string membersJson = members.ToJsonString();
            string optsJson = callOpts.ToJsonString();
            await _controller.CoreWebView2.ExecuteScriptAsync("window.setNativeVoiceMute && window.setNativeVoiceMute(false);");
            await _controller.CoreWebView2.ExecuteScriptAsync($"window.startNativeVoice({tokenJson}, {membersJson}, {optsJson});");
        }
        catch (Exception ex)
        {
            IsCallActive = false;
            CurrentPhase = "idle";
            StatusMessage = ex.Message;
            CallEnded?.Invoke(StatusMessage);
        }
    }

    public async Task SetPttPressedAsync(bool pressed)
    {
        if (!IsPttMode) return;
        if (ActiveEngineMode == "native_agent" && _nativeSession != null)
        {
            await _nativeSession.SetPttPressedAsync(pressed);
            return;
        }
        if (_controller?.CoreWebView2 == null) return;
        try
        {
            string flag = pressed ? "true" : "false";
            await _controller.CoreWebView2.ExecuteScriptAsync($"window.setNativeVoicePtt && window.setNativeVoicePtt({flag});");
        }
        catch { }
    }

    public void CancelPttCapture()
    {
        if (!IsPttMode) return;
        if (ActiveEngineMode == "native_agent") _nativeSession?.CancelPttCapture();
        else if (IsCallActive) _ = CancelWebPttAsync();
    }

    private async Task CancelWebPttAsync()
    {
        // 普通松手会提交音频。旧传输层没有丢弃接口时，结束通话以停止收音。
        var call = _callStartedAtUtc;
        try
        {
            if (_controller?.CoreWebView2 is { } web)
                await web.ExecuteScriptAsync("window.cancelNativeVoicePtt ? window.cancelNativeVoicePtt() : window.stopNativeVoice()");
        }
        catch
        {
            if (IsCallActive && call == _callStartedAtUtc) await HangUpAsync();
        }
    }

    public async Task InterruptAsync()
    {
        if (!IsCallActive) return;
        if (ActiveEngineMode == "native_agent" && _nativeSession != null)
        {
            await _nativeSession.InterruptCurrentTurnAsync();
        }
    }

    public (int DurationSec, List<(string Speaker, string Text)> Lines) ConsumeCallRecord()
    {
        List<(string Speaker, string Text)> copy;
        lock (_activeTranscript)
        {
            copy = new List<(string Speaker, string Text)>(_activeTranscript);
            _activeTranscript.Clear();
        }
        int dur = _callStartedAtUtc == default ? 0 : Math.Max(0, (int)(DateTime.UtcNow - _callStartedAtUtc).TotalSeconds);
        return (dur, copy);
    }

    public async Task SetMutedAsync(bool muted)
    {
        IsMuted = muted;
        if (ActiveEngineMode == "native_agent" && _nativeSession != null)
        {
            _nativeSession.SetMuted(muted);
            return;
        }
        if (_controller?.CoreWebView2 != null)
        {
            try
            {
                string flag = muted ? "true" : "false";
                await _controller.CoreWebView2.ExecuteScriptAsync($"window.setNativeVoiceMute && window.setNativeVoiceMute({flag});");
            }
            catch { }
        }
    }

    public async Task HangUpAsync()
    {
        if (ActiveEngineMode == "native_agent" && _nativeSession != null && _nativeSession.IsCallActive)
        {
            await _nativeSession.HangUpAsync();
            IsCallActive = false;
            IsMuted = false;
            CurrentPhase = "idle";
            return;
        }
        IsCallActive = false;
        IsMuted = false;
        CurrentPhase = "idle";
        StatusMessage = "通话已结束";
        if (_controller?.CoreWebView2 != null)
        {
            try { await _controller.CoreWebView2.ExecuteScriptAsync("window.stopNativeVoice && window.stopNativeVoice();"); }
            catch { }
        }
        CallEnded?.Invoke(StatusMessage);
    }

    internal void SetPreviewStateForTest(bool active, bool muted, string phase, string status)
    {
        IsCallActive = active;
        IsMuted = muted;
        CurrentPhase = phase;
        StatusMessage = status;
        if (active) PhaseChanged?.Invoke(phase, status);
        else CallEnded?.Invoke(status);
    }

    public void Dispose()
    {
        try { _nativeSession?.Dispose(); } catch { }
        try { CloseWebViewControllerSafe(); } catch { }
        try { _offscreenHwnd?.Dispose(); } catch { }
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private void CloseWebViewControllerSafe()
    {
        _controller?.Close();
    }
}

/// <summary>
/// 2026 Apple / Linear 极简无彩双脑语音通话浮窗：
/// 与主窗体纯黑/浅白视觉语言完全统一，支持实时深浅主题联动、前置快答模型配置与 60fps 声场动效。
/// </summary>
public sealed class VoiceStudioWindow : Window
{
    private readonly EngineClient _engine;
    private readonly HeadlessVoiceEngine _voice;
    private readonly Func<JsonArray> _getMembers;
    private readonly Action _collapseToPet;

    // 外壳与全局容器（实时跟随深浅模式切换）
    private readonly Border _shellFrame;
    private readonly Grid _screenRoot;
    private readonly Ellipse _ambientGlow;
    private readonly Border _centerTimerPill;
    private readonly Button _gearBtn;
    private readonly Button _petBtn;
    private readonly Button _minBtn;

    // 顶部通话状态栏
    private readonly Ellipse _timerLiveDot;
    private readonly TextBlock _timerText;

    // 中心通话对象头像与状态
    private readonly TranslateTransform _portraitParallax = new();
    private readonly Border _avatarFrame;
    private readonly TextBlock _callerNameText;
    private readonly Border _callerModelBadge;
    private readonly Ellipse _callerModelDot;
    private readonly TextBlock _callerModelText;
    private readonly Ellipse _ringOuter;
    private readonly Ellipse _ringMid;
    private readonly Ellipse _ringInner;
    private readonly TextBlock _callerStateText;
    private readonly TextBlock _usagePillText;
    private readonly Border _usagePill;
    private readonly List<Border> _waveBars = new();
    private readonly double[] _barHeights = new double[9];

    // 悬浮实时字幕与工具动态层
    private readonly Border _captionsOverlay;
    private readonly ScrollViewer _captionsScroll;
    private readonly StackPanel _captionsStack;
    private readonly StackPanel _jobsStack;

    // 语音与前置快答设置页
    private Border _settingsSheet = null!;
    private Border _modeNativeCard = null!;
    private Border _modeOmniCard = null!;
    private TextBlock _modeEngineSummary = null!;
    private CheckBox _fastLlmEnabledCheck = null!;
    private ComboBox _fastLlmModeCombo = null!;
    private TextBlock _fastLlmStatusText = null!;
    private Ellipse _fastLlmStatusDot = null!;
    private StackPanel _fastLlmCustomPanel = null!;
    private ComboBox _fastLlmProviderCombo = null!;
    private TextBox _fastLlmModelInput = null!;
    private TextBox _fastLlmEndpointInput = null!;
    private PasswordBox _fastLlmKeyInput = null!;
    private ComboBox _voiceNameCombo = null!;
    private CheckBox _pttModeCheck = null!;
    private StackPanel _omniFieldsPanel = null!;
    private TextBox _workspaceInput = null!;
    private ComboBox _regionCombo = null!;
    private PasswordBox _keyInput = null!;
    private TextBlock _keyHint = null!;
    private TextBlock _settingsFeedback = null!;
    private Expander _bailianOptions = null!;
    private Expander _customOssExpander = null!;
    private TextBox _customSttUrlInput = null!;
    private TextBox _customSttModelInput = null!;
    private PasswordBox _customSttKeyInput = null!;
    private TextBox _customTtsUrlInput = null!;
    private TextBox _customTtsModelInput = null!;
    private TextBox _customTtsVoiceInput = null!;
    private PasswordBox _customTtsKeyInput = null!;

    // 快捷交互条（按住说话 / 一键插话打断）
    private readonly Border _pttHoldBar;
    private readonly TextBlock _pttHoldText;
    private readonly Border _bargeInBar;
    private readonly TextBlock _bargeInText;

    // 已保存的语音状态
    private string _engineMode = "native_agent";
    private string _selectedVoiceName = "Tina";
    private string _sttEngineHint = "";
    private string _ttsEngineHint = "";
    private bool _fastLlmEnabled = true;
    private string _fastLlmMode = "auto";
    private string _fastLlmProvider = "opencode";
    private string _fastLlmEndpoint = "";
    private string _fastLlmModel = "";
    private bool _fastLlmReady;
    private string _fastLlmResolved = "";
    private string _fastLlmSource = "";
    private bool _hasFastLlmKey;
    private string _workspaceSaved = "";
    private string _regionSaved = "cn-beijing";
    private bool _hasBailianKey;
    private string _customSttUrl = "";
    private string _customSttModel = "whisper-1";
    private string _customTtsUrl = "";
    private string _customTtsModel = "kokoro";
    private string _customTtsVoice = "zf_xiaoxiao";
    private bool _pttMode;
    private enum PttSource { None, Keyboard, Mouse }
    private PttSource _pttSource;
    private bool _nativeReady;
    private bool _omniReady;

    // 底部三圆钮操控坞
    private readonly Border _muteCircle;
    private readonly System.Windows.Shapes.Path _muteIconPath;
    private readonly TextBlock _muteLabel;

    private readonly Border _callCircle;
    private readonly System.Windows.Shapes.Path _callIconPath;
    private readonly RotateTransform _callIconRotate;
    private readonly TextBlock _callLabel;

    private readonly Border _captionToggleCircle;
    private readonly TextBlock _captionToggleGlyph;
    private readonly TextBlock _captionToggleLabel;

    private readonly DispatcherTimer _animTimer;
    private readonly DispatcherTimer _clockTimer;
    private DateTime? _connectedSince;
    private double _tick;
    private bool _dialing;
    private bool _savingVoiceSettings;
    private bool _resumeFailedSave;
    private int _settingsRevision;
    private readonly Grid _callSurface;
    private string _selectedMode = "native_agent";
    private string _renderedAvatarId = "";
    private bool _captionsEnabled = true;

    private const string PhoneHandsetPathData =
        "M6.62,10.79 C8.06,13.62 10.38,15.94 13.21,17.38 L15.41,15.18 C15.69,14.9 16.08,14.82 16.43,14.93 " +
        "C17.55,15.3 18.75,15.5 20,15.5 C20.55,15.5 21,15.95 21,16.5 L21,20 C21,20.55 20.55,21 20,21 " +
        "C10.61,21 3,13.39 3,4 C3,3.45 3.45,3 4,3 L7.5,3 C8.05,3 8.5,3.45 8.5,4 C8.5,5.25 8.7,6.45 9.07,7.57 " +
        "C9.18,7.92 9.1,8.31 8.82,8.59 L6.62,10.79 Z";

    private const string MicOnPathData =
        "M12,14 C13.66,14 15,12.66 15,11 L15,5 C15,3.34 13.66,2 12,2 C10.34,2 9,3.34 9,5 L9,11 C9,12.66 10.34,14 12,14 Z " +
        "M17,11 C17,14.01 14.76,16.5 12,16.5 C9.24,16.5 7,14.01 7,11 L5,11 C5,14.53 7.61,17.43 11,17.92 L11,21 L13,21 L13,17.92 " +
        "C16.39,17.43 19,14.53 19,11 L17,11 Z";

    private const string MicOffPathData =
        "M19,11 L17.3,11 C17.3,11.74 17.14,12.43 16.87,13.05 L18.1,14.28 C18.66,13.3 19,12.19 19,11 Z " +
        "M14.98,11.17 C14.98,11.11 15,11.06 15,11 L15,5 C15,3.34 13.66,2 12,2 C10.34,2 9,3.34 9,5 L9,5.18 L14.98,11.17 Z " +
        "M4.27,3 L3,4.27 L9.01,10.28 L9.01,11 C9.01,12.66 10.34,14 12,14 C12.22,14 12.44,13.97 12.65,13.92 L14.31,15.58 " +
        "C13.6,15.91 12.81,16.1 12,16.1 C9.24,16.1 6.7,14 6.7,11 L5,11 C5,14.41 7.72,17.23 11,17.72 L11,21 L13,21 L13,17.72 " +
        "C13.91,17.59 14.77,17.27 15.54,16.82 L19.73,21 L21,19.73 L4.27,3 Z";

    public VoiceStudioWindow(EngineClient engine, HeadlessVoiceEngine voice, Func<JsonArray> getMembers, Action collapseToPet)
    {
        _engine = engine;
        _voice = voice;
        _getMembers = getMembers;
        _collapseToPet = collapseToPet;

        Title = "实时语音通话";
        Width = 354;
        Height = 594;
        WindowStartupLocation = WindowStartupLocation.Manual;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        FontFamily = UiTheme.BodyFont;

        _shellFrame = new Border
        {
            Margin = new Thickness(14),
            Background = UiTheme.PopupBg,
            BorderBrush = UiTheme.PopupBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(22),
            ClipToBounds = true,
        };

        _screenRoot = new Grid();
        _ambientGlow = new Ellipse
        {
            Width = 240,
            Height = 240,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 32, 0, 0),
            IsHitTestVisible = false,
        };
        _screenRoot.Children.Add(_ambientGlow);

        var mainGrid = _callSurface = new Grid { Margin = new Thickness(18, 14, 18, 18) };
        mainGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        mainGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        mainGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        mainGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // =====================================================================
        // 第 0 行：极简无框矢量顶栏（设置 · 双脑状态/计时胶囊 · 收为小伴/收起）
        // =====================================================================
        var topBar = new Grid { Background = Brushes.Transparent, Height = 30 };
        topBar.MouseLeftButtonDown += (_, e) =>
        {
            if (e.LeftButton == MouseButtonState.Pressed) DragMove();
        };

        _gearBtn = CreateGhostVectorButton("settings", "前置快答模型、声线与语音设置");
        _gearBtn.HorizontalAlignment = HorizontalAlignment.Left;
        _gearBtn.Click += (_, _) =>
        {
            if (_settingsSheet.Visibility == Visibility.Visible)
                _settingsSheet.Visibility = Visibility.Collapsed;
            else OpenVoiceSettings();
        };
        topBar.Children.Add(_gearBtn);

        _centerTimerPill = new Border
        {
            Background = UiTheme.CardSoft,
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(10, 3.5, 10, 3.5),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var timerRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        _timerLiveDot = new Ellipse
        {
            Width = 6,
            Height = 6,
            Fill = UiTheme.Emerald,
            Margin = new Thickness(0, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        _timerText = new TextBlock
        {
            Text = "双脑语音",
            FontFamily = UiTheme.MonoFont,
            FontSize = 11.2,
            FontWeight = FontWeights.Medium,
            Foreground = UiTheme.InkSecondary,
            VerticalAlignment = VerticalAlignment.Center,
        };
        timerRow.Children.Add(_timerLiveDot);
        timerRow.Children.Add(_timerText);
        _centerTimerPill.Child = timerRow;
        topBar.Children.Add(_centerTimerPill);

        var topRightGroup = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        _petBtn = CreateGhostVectorButton("tuck", "收为桌面灵动小伴");
        _petBtn.Margin = new Thickness(0, 0, 4, 0);
        _petBtn.Click += (_, _) =>
        {
            Hide();
            _collapseToPet();
        };
        _minBtn = CreateGhostCustomPathButton("M3.2,8 L12.8,8", "收起窗口后台保持通话（不挂断）");
        _minBtn.Click += (_, _) => Hide();
        topRightGroup.Children.Add(_petBtn);
        topRightGroup.Children.Add(_minBtn);
        topBar.Children.Add(topRightGroup);

        Grid.SetRow(topBar, 0);
        mainGrid.Children.Add(topBar);

        // =====================================================================
        // 第 1 行：中心 60fps 陶瓷雕塑头像 + 无彩极细声波环 + 双脑标识 + 60fps 音浪条
        // =====================================================================
        var callerStage = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 6, 0, 2),
        };
        callerStage.MouseLeftButtonDown += (_, e) =>
        {
            if (e.LeftButton == MouseButtonState.Pressed) DragMove();
        };

        var orbGrid = new Grid { Width = 148, Height = 148, HorizontalAlignment = HorizontalAlignment.Center };
        _ringOuter = new Ellipse
        {
            Width = 140,
            Height = 140,
            StrokeThickness = 1.0,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new ScaleTransform(1, 1),
        };
        _ringMid = new Ellipse
        {
            Width = 116,
            Height = 116,
            StrokeThickness = 1.0,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new ScaleTransform(1, 1),
        };
        _ringInner = new Ellipse
        {
            Width = 94,
            Height = 94,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new ScaleTransform(1, 1),
        };

        _avatarFrame = new Border
        {
            Width = 86,
            Height = 86,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Child = new AvatarControl("lead", 78, roleId: "lead")
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        _renderedAvatarId = "lead";
        _avatarFrame.RenderTransform = _portraitParallax;
        orbGrid.MouseMove += (_, e) =>
        {
            if (!UiMotion.Enabled) return;
            var pt = e.GetPosition(orbGrid);
            double nx = Math.Clamp((pt.X / 148.0 - 0.5) * 2.0, -1, 1);
            double ny = Math.Clamp((pt.Y / 148.0 - 0.5) * 2.0, -1, 1);
            _portraitParallax.X = nx * 5.0;
            _portraitParallax.Y = ny * 4.0;
        };
        orbGrid.MouseLeave += (_, _) => { _portraitParallax.X = 0; _portraitParallax.Y = 0; };

        orbGrid.Children.Add(_ringOuter);
        orbGrid.Children.Add(_ringMid);
        orbGrid.Children.Add(_ringInner);
        orbGrid.Children.Add(_avatarFrame);
        callerStage.Children.Add(orbGrid);

        _callerNameText = new TextBlock
        {
            Text = "总管",
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 272,
            FontSize = 20,
            FontWeight = FontWeights.Bold,
            Foreground = UiTheme.InkPrimary,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 2, 0, 4),
        };
        callerStage.Children.Add(_callerNameText);

        var badgeRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        _callerModelDot = new Ellipse
        {
            Width = 6,
            Height = 6,
            Fill = UiTheme.Emerald,
            Margin = new Thickness(0, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        _callerModelText = new TextBlock
        {
            Text = "自动快答 · 总管",
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 245,
            FontSize = 11,
            FontWeight = FontWeights.Medium,
            Foreground = UiTheme.InkSecondary,
            VerticalAlignment = VerticalAlignment.Center,
        };
        badgeRow.Children.Add(_callerModelDot);
        badgeRow.Children.Add(_callerModelText);

        _callerModelBadge = new Border
        {
            Background = UiTheme.CardSoft,
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(11),
            Padding = new Thickness(10, 3.5, 10, 3.5),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 8),
            Cursor = Cursors.Hand,
            ToolTip = "点击配置前置极速快答模型与声线",
            Child = badgeRow,
        };
        BindAction(_callerModelBadge, "语音设置", OpenVoiceSettings);
        callerStage.Children.Add(_callerModelBadge);

        _callerStateText = new TextBlock
        {
            Text = "准备好后，点拨打开始通话",
            FontSize = 12,
            Foreground = UiTheme.InkSecondary,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 282,
        };
        callerStage.Children.Add(_callerStateText);

        var waveRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Height = 20,
            Margin = new Thickness(0, 6, 0, 2),
        };
        for (int i = 0; i < 9; i++)
        {
            _barHeights[i] = 4.0;
            var bar = new Border
            {
                Width = 3.0,
                Height = 4.0,
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = new ScaleTransform(),
                CornerRadius = new CornerRadius(1.5),
                Margin = new Thickness(2.8, 0, 2.8, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Background = UiTheme.InkPrimary,
                Opacity = i % 2 == 0 ? 0.62 : 0.34,
            };
            _waveBars.Add(bar);
            waveRow.Children.Add(bar);
        }
        callerStage.Children.Add(waveRow);

        _usagePillText = new TextBlock { FontSize = 10.5, Foreground = UiTheme.InkMuted };
        _usagePill = new Border
        {
            Background = UiTheme.CardSoft,
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(8, 2, 8, 2),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 4, 0, 0),
            Visibility = Visibility.Collapsed,
            Child = _usagePillText,
        };
        callerStage.Children.Add(_usagePill);

        Grid.SetRow(callerStage, 1);
        mainGrid.Children.Add(callerStage);

        // =====================================================================
        // 第 2 行：极简无彩悬浮实时字幕与工具动态区
        // =====================================================================
        var middleArea = new Grid { Margin = new Thickness(0, 6, 0, 8) };
        _captionsStack = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom };
        _jobsStack = new StackPanel { Margin = new Thickness(0, 0, 0, 6) };
        var captionsContent = new StackPanel();
        captionsContent.Children.Add(_jobsStack);
        captionsContent.Children.Add(_captionsStack);

        _captionsScroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
            MaxHeight = 124,
            Content = captionsContent,
        };
        UiMotion.AttachSmoothScroll(_captionsScroll);

        _captionsOverlay = new Border
        {
            Background = UiTheme.CardSoft,
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(12, 8, 12, 8),
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
            Child = _captionsScroll,
        };
        middleArea.Children.Add(_captionsOverlay);
        Grid.SetRow(middleArea, 2);
        mainGrid.Children.Add(middleArea);

        // =====================================================================
        // 第 3 行：极简快捷条（打断/按住说话）+ 底部 Apple 三圆钮操控坞
        // =====================================================================
        var callDock = new Grid { Margin = new Thickness(8, 4, 8, 0) };
        callDock.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        callDock.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.2, GridUnitType.Star) });
        callDock.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        // 1) 左圆钮：静音
        var muteCol = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        _muteIconPath = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse(MicOnPathData),
            Fill = UiTheme.InkPrimary,
            Stretch = Stretch.Uniform,
            Width = 18,
            Height = 18,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _muteCircle = new Border
        {
            Width = 48,
            Height = 48,
            CornerRadius = new CornerRadius(24),
            Background = UiTheme.CardSoft,
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1),
            Cursor = Cursors.Hand,
            Child = _muteIconPath,
        };
        UiMotion.AttachSpring(_muteCircle, 1.06, 0.93);
        BindAction(_muteCircle, "静音或取消静音", async () =>
        {
            if (!_voice.IsCallActive) return;
            CancelPttCapture();
            await _voice.SetMutedAsync(!_voice.IsMuted);
            SyncCallUi();
        });
        _muteLabel = new TextBlock
        {
            Text = "静音",
            FontSize = 11.2,
            Foreground = UiTheme.InkSecondary,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 6, 0, 0),
        };
        muteCol.Children.Add(_muteCircle);
        muteCol.Children.Add(_muteLabel);
        Grid.SetColumn(muteCol, 0);
        callDock.Children.Add(muteCol);

        // 2) 中央主圆钮：极简高反差拨打 / 猩红挂断
        var centerCol = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        _callIconRotate = new RotateTransform(0);
        _callIconPath = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse(PhoneHandsetPathData),
            Fill = UiTheme.PrimaryBtnFg,
            Stretch = Stretch.Uniform,
            Width = 24,
            Height = 24,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = _callIconRotate,
        };
        _callCircle = new Border
        {
            Width = 60,
            Height = 60,
            CornerRadius = new CornerRadius(30),
            Background = UiTheme.PrimaryBtnBg,
            BorderBrush = UiTheme.PrimaryBtnBg,
            BorderThickness = new Thickness(1),
            Cursor = Cursors.Hand,
            Child = _callIconPath,
        };
        UiMotion.AttachSpring(_callCircle, 1.06, 0.92);
        _callLabel = new TextBlock
        {
            Text = "拨打",
            FontSize = 11.8,
            FontWeight = FontWeights.SemiBold,
            Foreground = UiTheme.InkPrimary,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 6, 0, 0),
        };
        BindAction(_callCircle, "拨打或挂断", async () =>
        {
            if (_voice.IsCallActive)
            {
                CancelPttCapture();
                await _voice.HangUpAsync();
                return;
            }
            if (_dialing) return;
            if (_savingVoiceSettings)
            {
                _callerStateText.Text = "正在保存语音设置，请稍后再拨打";
                return;
            }
            bool canStart = _engineMode == "native_agent" ? _nativeReady : _omniReady;
            if (!canStart)
            {
                OpenVoiceSettings();
                _callerStateText.Text = _engineMode == "native_agent"
                    ? "请先在设置中配置语音识别服务（百炼 / OpenCode / Gemini / OpenAI / 开源 STT）"
                    : "百炼专线模式请先填入百炼业务空间与 API Key";
                return;
            }
            _captionsStack.Children.Clear();
            _jobsStack.Children.Clear();
            _captionsOverlay.Visibility = Visibility.Collapsed;
            _usagePill.Visibility = Visibility.Collapsed;
            _connectedSince = null;
            SyncCallerIdentity();
            _dialing = true;
            _callLabel.Text = "连接中…";
            try
            {
                await _voice.StartCallAsync(_getMembers(), new JsonObject
                {
                    ["engine_mode"] = _engineMode,
                    ["voice"] = _selectedVoiceName,
                    ["ptt_mode"] = _pttMode,
                });
            }
            catch (Exception ex) { _callerStateText.Text = ex.Message; }
            finally
            {
                _dialing = false;
                SyncCallUi();
            }
        });
        centerCol.Children.Add(_callCircle);
        centerCol.Children.Add(_callLabel);
        Grid.SetColumn(centerCol, 1);
        callDock.Children.Add(centerCol);

        // 3) 右圆钮：字幕开关
        var capCol = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        _captionToggleGlyph = new TextBlock
        {
            Text = "字",
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Foreground = UiTheme.InkPrimary,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _captionToggleCircle = new Border
        {
            Width = 48,
            Height = 48,
            CornerRadius = new CornerRadius(24),
            Background = UiTheme.CardHover,
            BorderBrush = UiTheme.LineStrong,
            BorderThickness = new Thickness(1),
            Cursor = Cursors.Hand,
            Child = _captionToggleGlyph,
        };
        UiMotion.AttachSpring(_captionToggleCircle, 1.06, 0.93);
        BindAction(_captionToggleCircle, "显示或隐藏字幕", () =>
        {
            _captionsEnabled = !_captionsEnabled;
            if (_captionsEnabled) _captionsScroll.ScrollToEnd();
            SyncCallUi();
        });
        _captionToggleLabel = new TextBlock
        {
            Text = "字幕开",
            FontSize = 11.2,
            Foreground = UiTheme.InkSecondary,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 6, 0, 0),
        };
        capCol.Children.Add(_captionToggleCircle);
        capCol.Children.Add(_captionToggleLabel);
        Grid.SetColumn(capCol, 2);
        callDock.Children.Add(capCol);

        // 极简插话打断胶囊
        _bargeInText = new TextBlock
        {
            Text = "点此打断 · 或直接开口",
            FontSize = 11.6,
            FontWeight = FontWeights.Medium,
            Foreground = UiTheme.InkPrimary,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        _bargeInBar = new Border
        {
            Background = UiTheme.CardHover,
            BorderBrush = UiTheme.LineStrong,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(13),
            Padding = new Thickness(12, 6, 12, 6),
            Margin = new Thickness(20, 0, 20, 8),
            Cursor = Cursors.Hand,
            Visibility = Visibility.Collapsed,
            Child = _bargeInText,
        };
        UiMotion.AttachSpring(_bargeInBar, 1.03, 0.96);
        BindAction(_bargeInBar, "打断回复", async () => await _voice.InterruptAsync());

        // 按住说话大胶囊
        _pttHoldText = new TextBlock
        {
            Text = "按住说话（或按住空格键）",
            FontSize = 12.2,
            FontWeight = FontWeights.SemiBold,
            Foreground = UiTheme.InkPrimary,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _pttHoldBar = new Border
        {
            Background = UiTheme.CardSoft,
            BorderBrush = UiTheme.LineStrong,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(14, 8, 14, 8),
            Margin = new Thickness(6, 0, 6, 10),
            Cursor = Cursors.Hand,
            Visibility = Visibility.Collapsed,
            Child = _pttHoldText,
        };
        _pttHoldBar.PreviewMouseLeftButtonDown += async (_, e) =>
        {
            e.Handled = true;
            await BeginPttAsync(PttSource.Mouse);
        };
        _pttHoldBar.PreviewMouseLeftButtonUp += async (_, e) =>
        {
            e.Handled = true;
            await ReleasePttAsync(PttSource.Mouse);
        };
        _pttHoldBar.LostMouseCapture += (_, _) =>
        {
            if (_pttSource == PttSource.Mouse) CancelPttCapture();
        };

        var dockStack = new StackPanel();
        dockStack.Children.Add(_bargeInBar);
        dockStack.Children.Add(_pttHoldBar);
        dockStack.Children.Add(callDock);
        Grid.SetRow(dockStack, 3);
        mainGrid.Children.Add(dockStack);
        _screenRoot.Children.Add(mainGrid);

        PreviewKeyDown += async (_, e) =>
        {
            if (e.Key == Key.Escape && _settingsSheet.Visibility == Visibility.Visible)
            {
                if (Keyboard.FocusedElement is ComboBox { IsDropDownOpen: true }) return;
                e.Handled = true;
                _settingsSheet.Visibility = Visibility.Collapsed;
                return;
            }
            if (e.Key != Key.Space || Keyboard.Modifiers != ModifierKeys.None || !_voice.IsCallActive || !_voice.IsPttMode ||
                _settingsSheet.Visibility == Visibility.Visible) return;
            e.Handled = true;
            if (!e.IsRepeat) await BeginPttAsync(PttSource.Keyboard);
        };
        PreviewKeyUp += async (_, e) =>
        {
            if ((e.Key == Key.System ? e.SystemKey : e.Key) != Key.Space || _pttSource != PttSource.Keyboard) return;
            e.Handled = true;
            await ReleasePttAsync(PttSource.Keyboard);
        };
        Deactivated += (_, _) => CancelPttCapture();
        StateChanged += (_, _) =>
        {
            if (WindowState == WindowState.Minimized) CancelPttCapture();
            SyncVoiceTimers();
        };

        _settingsSheet = BuildSettingsOverlayCard();
        _screenRoot.Children.Add(_settingsSheet);

        _shellFrame.Child = _screenRoot;
        Content = _shellFrame;

        ApplyTheme();
        UiTheme.ThemeChanged += OnThemeChanged;
        AvatarAppearanceStore.AppearanceChanged += OnAvatarAppearanceChanged;
        Closed += (_, _) =>
        {
            CancelPttCapture();
            UiTheme.ThemeChanged -= OnThemeChanged;
            AvatarAppearanceStore.AppearanceChanged -= OnAvatarAppearanceChanged;
            _animTimer?.Stop();
            _voice.PhaseChanged -= HandlePhaseChanged;
            _voice.TranscriptLine -= HandleTranscriptLine;
            _voice.JobUpdated -= HandleJobUpdated;
            _voice.UsageReported -= HandleUsageReported;
            _voice.CallEnded -= HandleCallEnded;
            _clockTimer?.Stop();
        };

        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible)
            {
                ApplyTheme();
                SyncCallerIdentity();
                if (_captionsEnabled) _captionsScroll.ScrollToEnd();
                UiMotion.PopOpen(_shellFrame);
            }
            else CancelPttCapture();
            SyncVoiceTimers();
        };

        // 订阅底层语音事件
        void HandlePhaseChanged(string phase, string msg) => Dispatcher.Invoke(() =>
        {
            if (phase is "connected" or "listening" or "speaking" or "thinking" && _connectedSince == null)
            {
                _connectedSince = DateTime.UtcNow;
            }
            if (!string.IsNullOrWhiteSpace(msg))
            {
                _callerStateText.Text = msg;
            }
            SyncCallerIdentity();
            SyncCallUi();
        });
        void HandleTranscriptLine(string speaker, string text) => Dispatcher.Invoke(() => AppendCaption(speaker, text));
        void HandleJobUpdated(JsonObject job) => Dispatcher.Invoke(() => RenderJobPill(job));
        void HandleUsageReported(int tokens) => Dispatcher.Invoke(() =>
        {
            _usagePillText.Text = $"本轮消耗 {tokens} Token";
            _usagePill.Visibility = Visibility.Visible;
        });
        void HandleCallEnded(string msg) => Dispatcher.Invoke(() =>
        {
            _connectedSince = null;
            _callerStateText.Text = string.IsNullOrWhiteSpace(msg) ? "通话已结束" : msg;
            SyncCallUi();
        });

        _voice.PhaseChanged += HandlePhaseChanged;
        _voice.TranscriptLine += HandleTranscriptLine;
        _voice.JobUpdated += HandleJobUpdated;
        _voice.UsageReported += HandleUsageReported;
        _voice.CallEnded += HandleCallEnded;
        // Only animate the visible live call. The elapsed time is derived from UTC
        // so hiding the panel also stops the clock without losing call duration.
        _animTimer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
        _animTimer.Tick += (_, _) => AnimateSonicWaves();
        _clockTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _clockTimer.Tick += (_, _) => SyncVoiceTimers();
    }

    private void SyncVoiceTimers()
    {
        if (_animTimer == null || _clockTimer == null) return;
        bool live = IsVisible && WindowState != WindowState.Minimized &&
            _settingsSheet.Visibility != Visibility.Visible && _voice.IsCallActive;
        _clockTimer.IsEnabled = live;
        if (live) UpdateCallClock();
        bool animate = live && UiMotion.Enabled && !_voice.IsMuted;
        if (animate == _animTimer.IsEnabled) return;
        _animTimer.IsEnabled = animate;
        if (animate) return;
        foreach (var ring in new[] { _ringOuter, _ringMid, _ringInner })
        {
            var scale = (ScaleTransform)ring.RenderTransform;
            scale.ScaleX = scale.ScaleY = 1;
        }
        for (int i = 0; i < _waveBars.Count; i++)
        {
            _barHeights[i] = 4;
            ((ScaleTransform)_waveBars[i].RenderTransform).ScaleY = 1;
        }
    }

    // Space belongs to push-to-talk. Enter activates a focused control once.
    private static void BindAction(Border target, string name, Action action)
    {
        target.Focusable = true;
        System.Windows.Automation.AutomationProperties.SetName(target, name);
        target.MouseLeftButtonUp += (_, e) => { e.Handled = true; action(); };
        target.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || Keyboard.Modifiers != ModifierKeys.None) return;
            e.Handled = true;
            if (!e.IsRepeat) action();
        };
    }

    private bool PttReady => _voice.IsCallActive && _voice.IsPttMode && !_voice.IsMuted &&
        _voice.CurrentPhase is not ("idle" or "connecting");
    private bool CanCapturePtt => PttReady && IsActive && IsVisible && _settingsSheet.Visibility != Visibility.Visible;

    private async Task BeginPttAsync(PttSource source)
    {
        if (_pttSource != PttSource.None || !CanCapturePtt) return;
        if (source == PttSource.Mouse && !_pttHoldBar.CaptureMouse()) return;
        _pttSource = source;
        RefreshPttBar();
        await _voice.SetPttPressedAsync(true);
    }

    private async Task ReleasePttAsync(PttSource source)
    {
        if (_pttSource != source) return;
        if (!CanCapturePtt) { CancelPttCapture(); return; }
        ResetPtt();
        await _voice.SetPttPressedAsync(false);
    }

    private void CancelPttCapture()
    {
        if (_pttSource == PttSource.None) return;
        ResetPtt();
        _voice.CancelPttCapture();
    }

    private void ResetPtt()
    {
        // ReleaseMouseCapture 会同步触发 LostMouseCapture，先清除来源，避免重复结束。
        _pttSource = PttSource.None;
        if (_pttHoldBar.IsMouseCaptured) _pttHoldBar.ReleaseMouseCapture();
        RefreshPttBar();
    }

    private void RefreshPttBar()
    {
        bool held = _pttSource != PttSource.None;
        _pttHoldBar.Background = held ? UiTheme.PrimaryBtnBg : UiTheme.CardSoft;
        _pttHoldBar.BorderBrush = held ? UiTheme.PrimaryBtnBg : UiTheme.LineStrong;
        _pttHoldText.Foreground = held ? UiTheme.PrimaryBtnFg : UiTheme.InkPrimary;
        _pttHoldText.Text = held ? "正在收音…松开发送" : "按住说话（或按住空格键）";
    }

    private void OnThemeChanged(bool _)
    {
        Dispatcher.Invoke(() =>
        {
            // Shared brushes recolor the existing controls. Rebuilding them here
            // would discard unsaved voice choices, scroll position and focus.
            ApplyTheme();
            RefreshModeCardsStyle();
        });
    }

    private void OnAvatarAppearanceChanged()
    {
        Dispatcher.Invoke(() =>
        {
            _renderedAvatarId = "";
            SyncCallerIdentity();
        });
    }

    private void ApplyTheme()
    {
        bool light = UiTheme.IsLightTheme;
        _shellFrame.Background = UiTheme.PopupBg;
        _shellFrame.BorderBrush = UiTheme.PopupBorder;
        _shellFrame.Effect = new DropShadowEffect
        {
            BlurRadius = light ? 24 : 28,
            ShadowDepth = light ? 4 : 6,
            Opacity = light ? 0.14 : 0.48,
            Color = Colors.Black,
        };

        Color ringRgb = light ? Color.FromRgb(24, 24, 27) : Color.FromRgb(244, 244, 245);
        _ambientGlow.Fill = new RadialGradientBrush(
            Color.FromArgb(light ? (byte)14 : (byte)18, ringRgb.R, ringRgb.G, ringRgb.B),
            Colors.Transparent);

        _ringOuter.Stroke = new SolidColorBrush(Color.FromArgb(light ? (byte)22 : (byte)24, ringRgb.R, ringRgb.G, ringRgb.B));
        _ringOuter.Fill = new RadialGradientBrush(Color.FromArgb(light ? (byte)8 : (byte)10, ringRgb.R, ringRgb.G, ringRgb.B), Colors.Transparent);
        _ringMid.Stroke = new SolidColorBrush(Color.FromArgb(light ? (byte)34 : (byte)38, ringRgb.R, ringRgb.G, ringRgb.B));
        _ringMid.Fill = new RadialGradientBrush(Color.FromArgb(light ? (byte)12 : (byte)14, ringRgb.R, ringRgb.G, ringRgb.B), Colors.Transparent);
        _ringInner.Fill = new RadialGradientBrush(Color.FromArgb(light ? (byte)16 : (byte)20, ringRgb.R, ringRgb.G, ringRgb.B), Colors.Transparent);

        _gearBtn.Content = UiTheme.CreateVectorIcon("settings", UiTheme.InkSecondary, 14);
        _petBtn.Content = UiTheme.CreateVectorIcon("tuck", UiTheme.InkSecondary, 14);
        _minBtn.Content = CreateCustomStrokeIcon("M3.2,8 L12.8,8", UiTheme.InkSecondary, 13);

        _centerTimerPill.Background = UiTheme.CardSoft;
        _centerTimerPill.BorderBrush = Brushes.Transparent;
        _callerNameText.Foreground = UiTheme.InkPrimary;
        _callerModelBadge.Background = Brushes.Transparent;
        _callerModelBadge.BorderBrush = Brushes.Transparent;
        _callerModelText.Foreground = UiTheme.InkSecondary;
        _callerStateText.Foreground = UiTheme.InkSecondary;

        foreach (var bar in _waveBars) bar.Background = UiTheme.InkPrimary;

        _usagePill.Background = Brushes.Transparent;
        _usagePill.BorderBrush = Brushes.Transparent;
        _usagePillText.Foreground = UiTheme.InkMuted;

        _captionsOverlay.Background = UiTheme.CardSoft;
        _captionsOverlay.BorderBrush = Brushes.Transparent;

        _bargeInBar.Background = UiTheme.CardHover;
        _bargeInBar.BorderBrush = UiTheme.LineStrong;
        _bargeInText.Foreground = UiTheme.InkPrimary;

        // 重染已有字幕文字颜色
        foreach (UIElement child in _captionsStack.Children)
        {
            if (child is TextBlock tb)
            {
                bool isUser = tb.Text.StartsWith("你：", StringComparison.Ordinal);
                tb.Foreground = isUser ? UiTheme.InkSecondary : UiTheme.InkPrimary;
            }
        }

        SyncCallUi();
    }

    private static Button CreateGhostVectorButton(string iconKey, string tooltip)
    {
        var btn = UiTheme.CreatePillButton("", quiet: true);
        btn.Width = 28;
        btn.Height = 28;
        btn.Padding = new Thickness(0);
        btn.BorderThickness = new Thickness(0);
        btn.Background = Brushes.Transparent;
        btn.ToolTip = tooltip;
        btn.Content = UiTheme.CreateVectorIcon(iconKey, UiTheme.InkSecondary, 14);
        return btn;
    }

    private static Button CreateGhostCustomPathButton(string pathData, string tooltip)
    {
        var btn = UiTheme.CreatePillButton("", quiet: true);
        btn.Width = 28;
        btn.Height = 28;
        btn.Padding = new Thickness(0);
        btn.BorderThickness = new Thickness(0);
        btn.Background = Brushes.Transparent;
        btn.ToolTip = tooltip;
        btn.Content = CreateCustomStrokeIcon(pathData, UiTheme.InkSecondary, 13);
        return btn;
    }

    private static FrameworkElement CreateCustomStrokeIcon(string pathData, Brush brush, double size)
    {
        return new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse(pathData),
            Stroke = brush,
            StrokeThickness = 1.6,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            Stretch = Stretch.Uniform,
            Width = size,
            Height = size,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
    }

    public void RefreshCallerIdentity()
    {
        SyncCallerIdentity();
    }

    private void OpenVoiceSettings()
    {
        _settingsRevision++;
        if (!_savingVoiceSettings && !_resumeFailedSave) SyncSettingsControlsFromState();
        _resumeFailedSave = false;
        _settingsSheet.Visibility = Visibility.Visible;
    }

    internal void OpenSettingsSheetForTest() => OpenVoiceSettings();

    internal void CloseSettingsSheetForTest()
    {
        _settingsSheet.Visibility = Visibility.Collapsed;
    }

    private void SyncCallerIdentity()
    {
        if (_engineMode == "omni_realtime")
        {
            _callerNameText.Text = "小伴 · 极速专线";
            _callerModelDot.Fill = UiTheme.Emerald;
            _callerModelText.Text = "百炼 Omni WebRTC · 端到端语音";
            Title = "百炼语音专线";
            UpdateAvatarControl("pal");
            return;
        }
        var caller = _voice.IsCallActive ? _voice.CurrentCaller : _voice.PeekTargetCaller();
        _callerNameText.Text = string.IsNullOrWhiteSpace(caller.DisplayName) ? "总管" : caller.DisplayName;
        string leadShort = ShortenModelName(string.IsNullOrWhiteSpace(caller.ModelLabel) ? "主脑" : caller.ModelLabel);
        if (_fastLlmEnabled && !string.IsNullOrWhiteSpace(_fastLlmResolved))
        {
            string fastShort = ShortenModelName(_fastLlmResolved);
            _callerModelDot.Fill = UiTheme.Emerald;
            _callerModelText.Text = $"双脑 · {fastShort} → {leadShort}";
        }
        else if (_fastLlmEnabled)
        {
            _callerModelDot.Fill = UiTheme.Emerald;
            _callerModelText.Text = $"双脑快答 · 自动前置 → {leadShort}";
        }
        else
        {
            _callerModelDot.Fill = UiTheme.InkMuted;
            _callerModelText.Text = $"单脑直连 · {leadShort}";
        }
        Title = $"与「{_callerNameText.Text}」语音通话";
        UpdateAvatarControl(string.IsNullOrWhiteSpace(caller.AvatarId) ? "lead" : caller.AvatarId);
    }

    private static string ShortenModelName(string raw)
    {
        string s = (raw ?? "").Trim();
        int slash = s.LastIndexOf('/');
        if (slash >= 0 && slash + 1 < s.Length) s = s[(slash + 1)..];
        return s.Length > 20 ? s[..19] + "…" : s;
    }

    private void UpdateAvatarControl(string avatarId)
    {
        if (_renderedAvatarId == avatarId) return;
        _renderedAvatarId = avatarId;
        _avatarFrame.Child = new AvatarControl(avatarId, 78, roleId: avatarId)
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
    }

    private Border BuildSettingsOverlayCard()
    {
        var overlay = new Border
        {
            Background = UiTheme.WarmPaper,
            CornerRadius = new CornerRadius(21),
            Padding = new Thickness(18, 14, 18, 16),
            Visibility = Visibility.Collapsed,
        };
        var st = new StackPanel();

        // 顶栏
        var head = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 0, 0, 12) };
        var closeCfg = CreateGhostCustomPathButton("M4,4 L12,12 M12,4 L4,12", "返回语音面板");
        DockPanel.SetDock(closeCfg, Dock.Right);
        head.Children.Add(closeCfg);
        head.Children.Add(new TextBlock
        {
            Text = "语音设置",
            FontSize = 15.5,
            FontWeight = FontWeights.Bold,
            Foreground = UiTheme.InkPrimary,
            VerticalAlignment = VerticalAlignment.Center,
        });
        // =====================================================================
        // 卡片 1：前置极速快答语言模型（核心低延迟方案）
        // =====================================================================
        var fastCard = new Border
        {
            Background = UiTheme.CardSoft,
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(12, 10, 12, 10),
            Margin = new Thickness(0, 0, 0, 10),
        };
        var fastStack = new StackPanel();

        var fastHeader = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 0, 0, 4) };
        fastHeader.Children.Add(new TextBlock
        {
            Text = "前置快答",
            FontSize = 12.6,
            FontWeight = FontWeights.SemiBold,
            Foreground = UiTheme.InkPrimary,
            VerticalAlignment = VerticalAlignment.Center,
        });
        var fastStatusRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        _fastLlmStatusDot = new Ellipse
        {
            Width = 6,
            Height = 6,
            Fill = UiTheme.Emerald,
            Margin = new Thickness(0, 0, 5, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        _fastLlmStatusText = new TextBlock
        {
            Text = "自动选择",
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 154,
            FontSize = 10.8,
            Foreground = UiTheme.InkSecondary,
            VerticalAlignment = VerticalAlignment.Center,
        };
        fastStatusRow.Children.Add(_fastLlmStatusDot);
        fastStatusRow.Children.Add(_fastLlmStatusText);
        DockPanel.SetDock(fastStatusRow, Dock.Right);
        fastHeader.Children.Add(fastStatusRow);
        fastStack.Children.Add(fastHeader);

        fastStack.Children.Add(new TextBlock
        {
            Text = "简单问题先回答，文件和代码任务交给总管。",
            FontSize = 10.8,
            Foreground = UiTheme.InkMuted,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 8),
        });

        _fastLlmEnabledCheck = new CheckBox
        {
            Content = "启用快答",
            Foreground = UiTheme.InkPrimary,
            FontSize = 11.6,
            IsChecked = _fastLlmEnabled,
            Margin = new Thickness(0, 0, 0, 8),
        };
        fastStack.Children.Add(_fastLlmEnabledCheck);

        fastStack.Children.Add(new TextBlock { Text = "快答模型来源", FontSize = 11, Foreground = UiTheme.InkSecondary });
        _fastLlmModeCombo = new ComboBox { Margin = new Thickness(0, 4, 0, 6), Padding = new Thickness(8, 5, 8, 5) };
        _fastLlmModeCombo.Items.Add(new ComboBoxItem { Content = "自动选择（优先 Flash）", Tag = "auto" });
        _fastLlmModeCombo.Items.Add(new ComboBoxItem { Content = "自定义前置快答模型", Tag = "custom" });
        _fastLlmModeCombo.SelectedIndex = 0;
        fastStack.Children.Add(_fastLlmModeCombo);

        _fastLlmCustomPanel = new StackPanel { Margin = new Thickness(0, 2, 0, 0), Visibility = Visibility.Collapsed };
        _fastLlmCustomPanel.Children.Add(new TextBlock { Text = "接口平台", FontSize = 11, Foreground = UiTheme.InkSecondary });
        _fastLlmProviderCombo = new ComboBox { Margin = new Thickness(0, 3, 0, 6), Padding = new Thickness(8, 5, 8, 5) };
        foreach (var (pid, plbl) in new (string, string)[]
        {
            ("opencode", "OpenCode Go（deepseek-v4.1-flash）"),
            ("openai", "OpenAI 兼容（百炼 / DeepSeek / Gemini）"),
            ("grok", "xAI Grok（grok-3-mini）"),
            ("ollama", "本地 Ollama（127.0.0.1:11434）"),
            ("lmstudio", "本地 LM Studio（127.0.0.1:1234）"),
        })
        {
            _fastLlmProviderCombo.Items.Add(new ComboBoxItem { Content = plbl, Tag = pid });
        }
        _fastLlmProviderCombo.SelectedIndex = 0;
        _fastLlmCustomPanel.Children.Add(_fastLlmProviderCombo);

        _fastLlmCustomPanel.Children.Add(new TextBlock { Text = "快答模型名", FontSize = 11, Foreground = UiTheme.InkSecondary });
        _fastLlmModelInput = UiTheme.CreateInputBox();
        _fastLlmModelInput.Margin = new Thickness(0, 3, 0, 6);
        _fastLlmCustomPanel.Children.Add(_fastLlmModelInput);

        _fastLlmCustomPanel.Children.Add(new TextBlock { Text = "Base URL（留空使用平台默认地址）", FontSize = 11, Foreground = UiTheme.InkSecondary });
        _fastLlmEndpointInput = UiTheme.CreateInputBox();
        _fastLlmEndpointInput.Margin = new Thickness(0, 3, 0, 6);
        _fastLlmCustomPanel.Children.Add(_fastLlmEndpointInput);

        _fastLlmCustomPanel.Children.Add(new TextBlock { Text = "专属 API Key（留空自动复用已导入密钥）", FontSize = 11, Foreground = UiTheme.InkSecondary });
        _fastLlmKeyInput = CreateSecretBox();
        _fastLlmKeyInput.Margin = new Thickness(0, 3, 0, 2);
        _fastLlmCustomPanel.Children.Add(_fastLlmKeyInput);

        fastStack.Children.Add(_fastLlmCustomPanel);

        void UpdateFastCustomVisibility()
        {
            bool enabled = _fastLlmEnabledCheck.IsChecked == true;
            _fastLlmModeCombo.IsEnabled = enabled;
            string modeTag = (_fastLlmModeCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "auto";
            _fastLlmCustomPanel.Visibility = (enabled && modeTag == "custom") ? Visibility.Visible : Visibility.Collapsed;
        }
        _fastLlmEnabledCheck.Checked += (_, _) => UpdateFastCustomVisibility();
        _fastLlmEnabledCheck.Unchecked += (_, _) => UpdateFastCustomVisibility();
        _fastLlmModeCombo.SelectionChanged += (_, _) => UpdateFastCustomVisibility();

        fastCard.Child = fastStack;


        // =====================================================================
        // 卡片 2：通话模式与声线
        // =====================================================================
        st.Children.Add(new TextBlock
        {
            Text = "通话模式",
            FontSize = 11.4,
            FontWeight = FontWeights.SemiBold,
            Foreground = UiTheme.InkSecondary,
            Margin = new Thickness(2, 0, 0, 6),
        });

        _modeNativeCard = CreateModeOptionCard(
            "与当前助手通话",
            "可用工具和云电脑，记录保存在当前对话。",
            "native_agent");
        _modeNativeCard.Margin = new Thickness(0, 0, 0, 6);
        _modeOmniCard = CreateModeOptionCard(
            "百炼 Omni 专线",
            "适合日常聊天，挂断后保存纪要。",
            "omni_realtime");
        _modeOmniCard.Margin = new Thickness(0, 0, 0, 8);
        st.Children.Add(_modeNativeCard);
        st.Children.Add(_modeOmniCard);

        _modeEngineSummary = new TextBlock
        {
            Text = "",
            FontSize = 11,
            Foreground = UiTheme.InkSecondary,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(2, 0, 2, 10),
        };
        st.Children.Add(_modeEngineSummary);

        st.Children.Add(new TextBlock { Text = "播报声线", FontSize = 11.4, Foreground = UiTheme.InkSecondary, Margin = new Thickness(2, 0, 0, 0) });
        _voiceNameCombo = new ComboBox { Margin = new Thickness(0, 4, 0, 8), Padding = new Thickness(8, 5, 8, 5) };
        foreach (var (vid, lbl) in new (string, string)[]
        {
            ("Tina", "Tina · 温柔自然女声"),
            ("Chelsie", "Chelsie · 活力甜美女声"),
            ("Cherry", "Cherry · 清甜元气女声"),
            ("Serena", "Serena · 知性温和女声"),
            ("Ethan", "Ethan · 阳光清爽少年"),
            ("Dylan", "Dylan · 沉稳温暖男声"),
        })
        {
            _voiceNameCombo.Items.Add(new ComboBoxItem { Content = lbl, Tag = vid });
        }
        _voiceNameCombo.SelectedIndex = 0;
        st.Children.Add(_voiceNameCombo);

        _pttModeCheck = new CheckBox
        {
            Content = "按住说话，松开发送",
            Foreground = UiTheme.InkPrimary,
            FontSize = 11.6,
            Margin = new Thickness(0, 2, 0, 10),
        };
        st.Children.Add(_pttModeCheck);

        st.Children.Add(fastCard);

        // 开源自托管 STT / TTS 折叠区
        var ossPanel = new StackPanel { Margin = new Thickness(0, 6, 0, 4) };
        ossPanel.Children.Add(new TextBlock
        {
            Text = "填写兼容 OpenAI 的语音服务地址，留空沿用内置服务。",
            FontSize = 10.6,
            Foreground = UiTheme.InkMuted,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 6),
        });
        ossPanel.Children.Add(new TextBlock { Text = "自定义 STT 地址", FontSize = 11, Foreground = UiTheme.InkSecondary });
        _customSttUrlInput = UiTheme.CreateInputBox();
        _customSttUrlInput.Margin = new Thickness(0, 3, 0, 6);
        ossPanel.Children.Add(_customSttUrlInput);

        ossPanel.Children.Add(new TextBlock { Text = "STT 模型名", FontSize = 11, Foreground = UiTheme.InkSecondary });
        _customSttModelInput = UiTheme.CreateInputBox();
        _customSttModelInput.Margin = new Thickness(0, 3, 0, 6);
        ossPanel.Children.Add(_customSttModelInput);

        ossPanel.Children.Add(new TextBlock { Text = "STT API Key（本地留空）", FontSize = 11, Foreground = UiTheme.InkSecondary });
        _customSttKeyInput = CreateSecretBox();
        _customSttKeyInput.Margin = new Thickness(0, 3, 0, 8);
        ossPanel.Children.Add(_customSttKeyInput);

        ossPanel.Children.Add(new TextBlock { Text = "自定义 TTS 地址", FontSize = 11, Foreground = UiTheme.InkSecondary });
        _customTtsUrlInput = UiTheme.CreateInputBox();
        _customTtsUrlInput.Margin = new Thickness(0, 3, 0, 6);
        ossPanel.Children.Add(_customTtsUrlInput);

        var ttsRow = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        ttsRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        ttsRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        ttsRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var mCol = new StackPanel();
        mCol.Children.Add(new TextBlock { Text = "TTS 模型", FontSize = 11, Foreground = UiTheme.InkSecondary });
        _customTtsModelInput = UiTheme.CreateInputBox();
        _customTtsModelInput.Margin = new Thickness(0, 3, 0, 0);
        mCol.Children.Add(_customTtsModelInput);
        var vCol = new StackPanel();
        vCol.Children.Add(new TextBlock { Text = "TTS 音色 ID", FontSize = 11, Foreground = UiTheme.InkSecondary });
        _customTtsVoiceInput = UiTheme.CreateInputBox();
        _customTtsVoiceInput.Margin = new Thickness(0, 3, 0, 0);
        vCol.Children.Add(_customTtsVoiceInput);
        Grid.SetColumn(mCol, 0);
        Grid.SetColumn(vCol, 2);
        ttsRow.Children.Add(mCol);
        ttsRow.Children.Add(vCol);
        ossPanel.Children.Add(ttsRow);

        ossPanel.Children.Add(new TextBlock { Text = "TTS API Key（本地留空）", FontSize = 11, Foreground = UiTheme.InkSecondary });
        _customTtsKeyInput = CreateSecretBox();
        _customTtsKeyInput.Margin = new Thickness(0, 3, 0, 4);
        ossPanel.Children.Add(_customTtsKeyInput);

        _customOssExpander = new Expander
        {
            Header = new TextBlock { Text = "自托管语音识别与合成", FontSize = 11.6, Foreground = UiTheme.InkPrimary },
            Foreground = UiTheme.InkPrimary,
            Margin = new Thickness(0, 0, 0, 8),
            Content = ossPanel,
        };
        st.Children.Add(_customOssExpander);

        // 百炼语音密钥折叠区
        _omniFieldsPanel = new StackPanel { Margin = new Thickness(0, 6, 0, 4) };
        _omniFieldsPanel.Children.Add(new TextBlock
        {
            Text = "密钥由 Windows 加密保存在本机。",
            FontSize = 10.6,
            Foreground = UiTheme.InkMuted,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 6),
        });
        _omniFieldsPanel.Children.Add(new TextBlock { Text = "业务空间 ID 或 API Host", FontSize = 11, Foreground = UiTheme.InkSecondary });
        _workspaceInput = UiTheme.CreateInputBox();
        _workspaceInput.Margin = new Thickness(0, 3, 0, 6);
        _omniFieldsPanel.Children.Add(_workspaceInput);

        _omniFieldsPanel.Children.Add(new TextBlock { Text = "接入地域", FontSize = 11, Foreground = UiTheme.InkSecondary });
        _regionCombo = new ComboBox { Margin = new Thickness(0, 3, 0, 6), Padding = new Thickness(8, 5, 8, 5) };
        _regionCombo.Items.Add("cn-beijing");
        _regionCombo.Items.Add("ap-southeast-1");
        _regionCombo.SelectedIndex = 0;
        _omniFieldsPanel.Children.Add(_regionCombo);

        _omniFieldsPanel.Children.Add(new TextBlock { Text = "百炼 API Key", FontSize = 11, Foreground = UiTheme.InkSecondary });
        _keyInput = CreateSecretBox();
        _keyInput.Margin = new Thickness(0, 3, 0, 3);
        _keyHint = new TextBlock { Text = "", FontSize = 10.6, Foreground = UiTheme.InkMuted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 4) };
        _omniFieldsPanel.Children.Add(_keyInput);
        _omniFieldsPanel.Children.Add(_keyHint);

        var bailianExpander = _bailianOptions = new Expander
        {
            Header = new TextBlock { Text = "百炼语音密钥（专线必填）", FontSize = 11.6, Foreground = UiTheme.InkPrimary },
            Foreground = UiTheme.InkPrimary,
            Margin = new Thickness(0, 0, 0, 6),
            IsExpanded = _engineMode == "omni_realtime",
            Content = _omniFieldsPanel,
        };
        st.Children.Add(bailianExpander);

        var saveBtn = UiTheme.CreatePillButton("保存并返回通话", primary: true);
        saveBtn.HorizontalAlignment = HorizontalAlignment.Stretch;
        saveBtn.Padding = new Thickness(14, 9, 14, 9);
        saveBtn.Margin = new Thickness(0, 10, 0, 0);
        saveBtn.Click += async (_, _) =>
        {
            if (_savingVoiceSettings) return;
            _savingVoiceSettings = true;
            _settingsFeedback.Text = "";
            // A slow save must never block returning to mute or end a live call.
            st.IsEnabled = saveBtn.IsEnabled = false;
            saveBtn.Content = "保存中…";
            try { await SaveVoiceSettingsAsync(); }
            finally
            {
                _savingVoiceSettings = false;
                st.IsEnabled = saveBtn.IsEnabled = true;
                saveBtn.Content = "保存并返回通话";
            }
        };

        closeCfg.Click += (_, _) => overlay.Visibility = Visibility.Collapsed;
        _settingsFeedback = new TextBlock
        {
            FontSize = 11.5, Foreground = UiTheme.DangerText, TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.CharacterEllipsis, MaxHeight = 52,
        };
        // Keep both navigation and submission visible while the options scroll.
        var sheetLayout = new DockPanel();
        DockPanel.SetDock(head, Dock.Top);
        DockPanel.SetDock(saveBtn, Dock.Bottom);
        DockPanel.SetDock(_settingsFeedback, Dock.Bottom);
        sheetLayout.Children.Add(head);
        sheetLayout.Children.Add(saveBtn);
        sheetLayout.Children.Add(_settingsFeedback);
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(0, 0, 4, 0), Content = st };
        UiMotion.AttachSmoothScroll(scroll);
        sheetLayout.Children.Add(scroll);
        overlay.Child = sheetLayout;
        KeyboardNavigation.SetTabNavigation(overlay, KeyboardNavigationMode.Cycle);
        overlay.IsVisibleChanged += (_, _) =>
        {
            if (overlay.IsVisible)
            {
                CancelPttCapture();
                _callSurface.Visibility = Visibility.Hidden;
                if (UiMotion.Enabled) UiMotion.SlideFadeIn(overlay, 6, 0, 145);
                if (IsActive) closeCfg.Focus();
            }
            else
            {
                _callSurface.Visibility = Visibility.Visible;
                if (overlay.Visibility == Visibility.Collapsed)
                {
                    _keyInput.Clear();
                    _fastLlmKeyInput.Clear();
                    _customSttKeyInput.Clear();
                    _customTtsKeyInput.Clear();
                }
                if (IsActive && IsVisible) _gearBtn.Focus();
            }
            SyncVoiceTimers();
        };
        return overlay;
    }

    private void SyncSettingsControlsFromState()
    {
        if (_fastLlmEnabledCheck == null) return;
        _selectedMode = _engineMode;
        _settingsFeedback.Text = "";
        _bailianOptions.IsExpanded = _selectedMode == "omni_realtime";
        _fastLlmEnabledCheck.IsChecked = _fastLlmEnabled;
        SelectComboByTag(_fastLlmModeCombo, _fastLlmMode);
        SelectComboByTag(_fastLlmProviderCombo, _fastLlmProvider);
        _fastLlmModelInput.Text = _fastLlmModel;
        _fastLlmEndpointInput.Text = _fastLlmEndpoint;
        _fastLlmModeCombo.IsEnabled = _fastLlmEnabled;
        _fastLlmCustomPanel.Visibility = (_fastLlmEnabled && _fastLlmMode == "custom") ? Visibility.Visible : Visibility.Collapsed;

        if (!_fastLlmEnabled)
        {
            _fastLlmStatusDot.Fill = UiTheme.InkMuted;
            _fastLlmStatusText.Text = "已关闭";
        }
        else if (_fastLlmReady && !string.IsNullOrWhiteSpace(_fastLlmResolved))
        {
            _fastLlmStatusDot.Fill = UiTheme.Emerald;
            _fastLlmStatusText.Text = ShortenModelName(_fastLlmResolved);
        }
        else
        {
            _fastLlmStatusDot.Fill = UiTheme.AmberText;
            _fastLlmStatusText.Text = "自动探测中";
        }

        _workspaceInput.Text = _workspaceSaved;
        _regionCombo.SelectedItem = _regionSaved;
        _pttModeCheck.IsChecked = _pttMode;
        SelectComboByTag(_voiceNameCombo, _selectedVoiceName);

        _customSttUrlInput.Text = _customSttUrl;
        _customSttModelInput.Text = _customSttModel;
        _customTtsUrlInput.Text = _customTtsUrl;
        _customTtsModelInput.Text = _customTtsModel;
        _customTtsVoiceInput.Text = _customTtsVoice;

        _keyHint.Text = _hasBailianKey
            ? "已加密保存百炼密钥（留空沿用）"
            : "未填百炼密钥（原生直连仍可复用 OpenCode / Gemini / OpenAI / 开源语音）";
        _keyHint.Foreground = UiTheme.InkMuted;

        _modeEngineSummary.Text = string.IsNullOrEmpty(_sttEngineHint)
            ? "暂未检测到语音识别服务，请在下方填百炼/开源 STT 或在主设置配 API。"
            : $"语音链路：{_sttEngineHint} 识别 · {_ttsEngineHint} 合成";

        RefreshModeCardsStyle();
    }

    private static void SelectComboByTag(ComboBox combo, string tagValue)
    {
        foreach (ComboBoxItem item in combo.Items)
        {
            if (string.Equals(item.Tag?.ToString(), tagValue, StringComparison.OrdinalIgnoreCase))
            {
                combo.SelectedItem = item;
                return;
            }
        }
        if (combo.Items.Count > 0) combo.SelectedIndex = 0;
    }

    private static PasswordBox CreateSecretBox() => new()
    {
        Padding = new Thickness(8, 5, 8, 5),
        Background = UiTheme.InputBg,
        Foreground = UiTheme.InkPrimary,
        BorderBrush = UiTheme.LineBorder,
        BorderThickness = new Thickness(1),
    };

    private Border CreateModeOptionCard(string title, string desc, string modeKey)
    {
        var st = new StackPanel();
        st.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = UiTheme.InkPrimary,
        });
        st.Children.Add(new TextBlock
        {
            Text = desc,
            FontSize = 10.6,
            Foreground = UiTheme.InkSecondary,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 3, 0, 0),
        });
        var card = new Border
        {
            Background = UiTheme.CardSoft,
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(10, 8, 10, 8),
            Cursor = Cursors.Hand,
            Tag = modeKey,
            Child = st,
        };
        BindAction(card, title, () =>
        {
            _selectedMode = modeKey;
            _bailianOptions.IsExpanded = modeKey == "omni_realtime";
            RefreshModeCardsStyle();
        });
        return card;
    }

    private void RefreshModeCardsStyle()
    {
        void StyleCard(Border card, bool selected)
        {
            card.Background = selected ? UiTheme.CardHover : Brushes.Transparent;
            card.BorderBrush = selected ? UiTheme.InkSecondary : Brushes.Transparent;
            card.BorderThickness = new Thickness(1);
        }
        if (_modeNativeCard != null) StyleCard(_modeNativeCard, _selectedMode == "native_agent");
        if (_modeOmniCard != null) StyleCard(_modeOmniCard, _selectedMode == "omni_realtime");
    }

    public async Task RefreshStatusAsync()
    {
        if (_savingVoiceSettings || _resumeFailedSave || _settingsSheet.IsVisible) return;
        int revision = ++_settingsRevision;
        try
        {
            var st = await _engine.GetAsync("/api/voice/status");
            if (revision != _settingsRevision) return;
            ApplyStatusSnapshot(st);
            SyncSettingsControlsFromState();
            SyncCallerIdentity();

            bool modeReady = _engineMode == "native_agent" ? _nativeReady : _omniReady;
            _settingsSheet.Visibility = (!modeReady && !_voice.IsCallActive) ? Visibility.Visible : Visibility.Collapsed;

            if (!_voice.IsCallActive)
            {
                _callerStateText.Text = modeReady
                    ? (_pttMode ? "拨打后，按住空格说话" : "点拨打开始通话")
                    : "请先配置语音识别服务";
            }
            SyncCallUi();
        }
        catch (Exception ex)
        {
            if (revision == _settingsRevision) _callerStateText.Text = ex.Message;
        }
    }

    private void ApplyStatusSnapshot(JsonObject st)
    {
        _omniReady = st["omni_ready"]?.GetValue<bool>() ?? (st["ready"]?.GetValue<bool>() ?? false);
        _nativeReady = st["native_ready"]?.GetValue<bool>() ?? _omniReady;
        _engineMode = st["engine_mode"]?.GetValue<string>() ?? "native_agent";
        _sttEngineHint = st["stt_engine"]?.GetValue<string>() ?? "";
        _ttsEngineHint = st["tts_engine"]?.GetValue<string>() ?? "";
        _workspaceSaved = st["workspace"]?.GetValue<string>() ?? "";
        _regionSaved = st["region"]?.GetValue<string>() ?? "cn-beijing";
        _hasBailianKey = st["has_key"]?.GetValue<bool>() ?? false;
        _selectedVoiceName = st["voice_name"]?.GetValue<string>() ?? "Tina";
        _pttMode = st["ptt_mode"]?.GetValue<bool>() ?? false;

        _customSttUrl = st["custom_stt_url"]?.GetValue<string>() ?? "";
        _customSttModel = st["custom_stt_model"]?.GetValue<string>() ?? "whisper-1";
        _customTtsUrl = st["custom_tts_url"]?.GetValue<string>() ?? "";
        _customTtsModel = st["custom_tts_model"]?.GetValue<string>() ?? "kokoro";
        _customTtsVoice = st["custom_tts_voice"]?.GetValue<string>() ?? "zf_xiaoxiao";

        _fastLlmEnabled = st["fast_llm_enabled"]?.GetValue<bool>() ?? true;
        _fastLlmMode = st["fast_llm_mode"]?.GetValue<string>() ?? "auto";
        _fastLlmProvider = st["fast_llm_provider"]?.GetValue<string>() ?? "opencode";
        _fastLlmEndpoint = st["fast_llm_endpoint"]?.GetValue<string>() ?? "";
        _fastLlmModel = st["fast_llm_model"]?.GetValue<string>() ?? "";
        _fastLlmReady = st["fast_llm_ready"]?.GetValue<bool>() ?? false;
        _fastLlmResolved = st["fast_llm_resolved"]?.GetValue<string>() ?? "";
        _fastLlmSource = st["fast_llm_source"]?.GetValue<string>() ?? "";
        _hasFastLlmKey = st["has_fast_llm_key"]?.GetValue<bool>() ?? false;

        _voice.UpdateFastBrainConfig(_fastLlmEnabled, _fastLlmResolved);
    }

    private async Task SaveVoiceSettingsAsync()
    {
        try
        {
            string voiceName = (_voiceNameCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "Tina";
            bool ptt = _pttModeCheck.IsChecked == true;
            bool fastEnabled = _fastLlmEnabledCheck.IsChecked == true;
            string fastMode = (_fastLlmModeCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "auto";
            string fastProv = (_fastLlmProviderCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "opencode";

            var payload = new JsonObject
            {
                ["engine_mode"] = _selectedMode,
                ["voice_name"] = voiceName,
                ["ptt_mode"] = ptt,
                ["fast_llm_enabled"] = fastEnabled,
                ["fast_llm_mode"] = fastMode,
                ["fast_llm_provider"] = fastProv,
                ["fast_llm_model"] = _fastLlmModelInput.Text.Trim(),
                ["fast_llm_endpoint"] = _fastLlmEndpointInput.Text.Trim(),
                ["custom_stt_url"] = _customSttUrlInput.Text.Trim(),
                ["custom_stt_model"] = _customSttModelInput.Text.Trim(),
                ["custom_tts_url"] = _customTtsUrlInput.Text.Trim(),
                ["custom_tts_model"] = _customTtsModelInput.Text.Trim(),
                ["custom_tts_voice"] = _customTtsVoiceInput.Text.Trim(),
            };
            if (!string.IsNullOrWhiteSpace(_fastLlmKeyInput.Password))
                payload["fast_llm_key"] = _fastLlmKeyInput.Password.Trim();
            if (!string.IsNullOrWhiteSpace(_customSttKeyInput.Password))
                payload["custom_stt_key"] = _customSttKeyInput.Password.Trim();
            if (!string.IsNullOrWhiteSpace(_customTtsKeyInput.Password))
                payload["custom_tts_key"] = _customTtsKeyInput.Password.Trim();

            string ws = _workspaceInput.Text.Trim();
            string key = _keyInput.Password.Trim();
            if (!string.IsNullOrEmpty(ws) || !string.IsNullOrEmpty(key))
            {
                payload["workspace"] = ws;
                payload["region"] = _regionCombo.SelectedItem?.ToString() ?? "cn-beijing";
                payload["key"] = key;
            }

            var saved = await _engine.PostAsync("/api/voice/settings", payload);
            _keyInput.Password = "";
            _fastLlmKeyInput.Password = "";
            _customSttKeyInput.Password = "";
            _customTtsKeyInput.Password = "";

            ApplyStatusSnapshot(saved);
            SyncSettingsControlsFromState();
            SyncCallerIdentity();

            bool modeReady = _engineMode == "native_agent" ? _nativeReady : _omniReady;
            if (modeReady)
            {
                _settingsSheet.Visibility = Visibility.Collapsed;
                if (!_voice.IsCallActive)
                    _callerStateText.Text = _pttMode ? "拨打后，按住空格说话" : "点拨打开始通话";
            }
            else
            {
                _settingsFeedback.Text = _engineMode == "omni_realtime"
                    ? "百炼专线需填写业务空间 ID 与 API Key"
                    : "设置已保存，请再配置语音识别服务。";
                _settingsFeedback.Foreground = UiTheme.AmberText;
                if (!_voice.IsCallActive && _settingsSheet.Visibility != Visibility.Visible)
                    _callerStateText.Text = "请打开语音设置，完成服务配置";
            }
            SyncCallUi();
        }
        catch (Exception ex)
        {
            _settingsFeedback.Text = ex.Message;
            _settingsFeedback.Foreground = UiTheme.DangerText;
            if (_settingsSheet.Visibility != Visibility.Visible)
            {
                _resumeFailedSave = true;
                _callerStateText.Text = "保存失败，请打开语音设置重试";
            }
        }
    }

    internal void ApplyPreviewForTest(bool active, bool muted, string phase, string status, int elapsedSeconds, JsonArray? captions)
    {
        _settingsSheet.Visibility = Visibility.Collapsed;
        _captionsStack.Children.Clear();
        _jobsStack.Children.Clear();
        _connectedSince = (active && elapsedSeconds >= 0) ? DateTime.UtcNow.AddSeconds(-elapsedSeconds) : null;
        if (string.IsNullOrWhiteSpace(_fastLlmResolved))
        {
            _fastLlmEnabled = true;
            _fastLlmReady = true;
            _fastLlmResolved = "deepseek-v4.1-flash";
        }
        SyncCallerIdentity();
        _voice.SetPreviewStateForTest(active, muted, phase, status);
        if (captions != null)
        {
            foreach (var item in captions)
            {
                if (item is JsonObject obj)
                {
                    AppendCaption(
                        obj["speaker"]?.GetValue<string>() ?? _callerNameText.Text,
                        obj["text"]?.GetValue<string>() ?? "");
                }
            }
        }
        if (active && !muted && UiMotion.Enabled)
            for (int k = 0; k < 12; k++) AnimateSonicWaves();
        SyncCallUi();
    }

    private void SyncCallUi()
    {
        bool active = _voice.IsCallActive;
        bool muted = active && _voice.IsMuted;
        if (_pttHoldBar != null)
        {
            if (_pttSource != PttSource.None && !CanCapturePtt) CancelPttCapture();
            _pttHoldBar.Visibility = PttReady ? Visibility.Visible : Visibility.Collapsed;
            if (PttReady) RefreshPttBar();
        }
        if (_bargeInBar != null)
        {
            bool showBargeIn = active
                && _voice.ActiveEngineMode == "native_agent"
                && !_voice.IsPttMode
                && (_voice.CurrentPhase is "speaking" or "thinking");
            _bargeInBar.Visibility = showBargeIn ? Visibility.Visible : Visibility.Collapsed;
        }

        if (active)
        {
            _callCircle.Background = UiTheme.BrushHex("#DC2626");
            _callCircle.BorderBrush = UiTheme.BrushHex("#EF4444");
            _callCircle.Effect = null;
            _callIconPath.Fill = Brushes.White;
            _callIconRotate.Angle = 135;
            _callLabel.Text = "挂断";
            _callLabel.Foreground = UiTheme.DangerText;
        }
        else
        {
            _callCircle.Background = UiTheme.PrimaryBtnBg;
            _callCircle.BorderBrush = UiTheme.PrimaryBtnBg;
            _callCircle.Effect = null;
            _callIconPath.Fill = UiTheme.PrimaryBtnFg;
            _callIconRotate.Angle = 0;
            _callLabel.Text = "拨打";
            _callLabel.Foreground = UiTheme.InkPrimary;
        }

        _muteCircle.IsEnabled = active;
        _muteCircle.Opacity = active ? 1.0 : 0.48;
        _muteCircle.Background = muted ? UiTheme.PrimaryBtnBg : UiTheme.CardSoft;
        _muteCircle.BorderBrush = muted ? UiTheme.PrimaryBtnBg : UiTheme.LineBorder;
        _muteIconPath.Data = Geometry.Parse(muted ? MicOffPathData : MicOnPathData);
        _muteIconPath.Fill = muted ? UiTheme.PrimaryBtnFg : UiTheme.InkPrimary;
        _muteLabel.Text = muted ? "已静音" : "静音";
        _muteLabel.Foreground = muted ? UiTheme.InkPrimary : UiTheme.InkSecondary;

        if (muted && _voice.CurrentPhase is "connected" or "listening")
        {
            _callerStateText.Text = "已静音，点麦克风恢复";
        }
        else if (_callerStateText.Text == "已静音，点麦克风恢复")
        {
            _callerStateText.Text = active ? (_voice.IsPttMode ? "按住空格说话" : "正在聆听") : "通话已结束";
        }

        _captionToggleCircle.Background = _captionsEnabled ? UiTheme.CardHover : UiTheme.CardSoft;
        _captionToggleCircle.BorderBrush = _captionsEnabled ? UiTheme.InkPrimary : UiTheme.LineBorder;
        _captionToggleGlyph.Foreground = _captionsEnabled ? UiTheme.InkPrimary : UiTheme.InkMuted;
        _captionToggleLabel.Text = _captionsEnabled ? "字幕开" : "字幕关";
        _captionToggleLabel.Foreground = _captionsEnabled ? UiTheme.InkPrimary : UiTheme.InkMuted;

        bool hasContent = _captionsStack.Children.Count > 0 || _jobsStack.Children.Count > 0;
        _captionsOverlay.Visibility = (_captionsEnabled && hasContent) ? Visibility.Visible : Visibility.Collapsed;

        if (!active || !IsVisible) UpdateCallClock();
        SyncVoiceTimers();
    }

    private void UpdateCallClock()
    {
        _timerLiveDot.Visibility = Visibility.Visible;
        if (!_voice.IsCallActive)
        {
            _timerLiveDot.Fill = (_engineMode == "native_agent" && _fastLlmEnabled) ? UiTheme.Emerald : UiTheme.InkMuted;
            _timerText.Text = _engineMode == "omni_realtime"
                ? "百炼专线"
                : (_fastLlmEnabled ? "双脑语音" : "原生直连");
            _timerText.Foreground = UiTheme.InkSecondary;
            return;
        }
        if (_connectedSince == null)
        {
            _timerLiveDot.Fill = UiTheme.AmberText;
            _timerText.Text = "连接中…";
            _timerText.Foreground = UiTheme.InkSecondary;
        }
        else
        {
            var elapsed = DateTime.UtcNow - _connectedSince.Value;
            _timerLiveDot.Fill = UiTheme.Emerald;
            _timerText.Text = elapsed.TotalHours >= 1
                ? elapsed.ToString(@"hh\:mm\:ss")
                : elapsed.ToString(@"mm\:ss");
            _timerText.Foreground = UiTheme.InkPrimary;
        }
    }

    private void AppendCaption(string speaker, string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        bool isUser = speaker == "你";
        while (_captionsStack.Children.Count >= 18)
        {
            _captionsStack.Children.RemoveAt(0);
        }

        var lineTb = new TextBlock
        {
            Text = isUser ? $"你：{text.Trim()}" : text.Trim(),
            FontSize = 12.2,
            Foreground = isUser ? UiTheme.InkSecondary : UiTheme.InkPrimary,
            FontWeight = isUser ? FontWeights.Normal : FontWeights.Medium,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(2, 2, 2, 4),
        };
        bool follow = _captionsScroll.ScrollableHeight - _captionsScroll.VerticalOffset < 24;
        _captionsStack.Children.Add(lineTb);
        if (_captionsEnabled)
        {
            _captionsOverlay.Visibility = Visibility.Visible;
            if (follow && IsVisible) _captionsScroll.ScrollToEnd();
        }
    }

    private void RenderJobPill(JsonObject job)
    {
        string assignee = job["assignee"]?.GetValue<string>() ?? _callerNameText.Text;
        string status = job["status"]?.GetValue<string>() ?? "running";
        string task = job["task"]?.GetValue<string>() ?? "";
        string stateWord = status == "done" ? "已完成" : status == "failed" ? "未完成" : "执行中";

        string display = _voice.ActiveEngineMode == "native_agent"
            ? $"{task} · {stateWord}"
            : $"已交办 {assignee} · {task}（{stateWord}）";

        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        row.Children.Add(new Ellipse
        {
            Width = 6,
            Height = 6,
            Fill = status == "done" ? UiTheme.Emerald : status == "failed" ? UiTheme.DangerText : UiTheme.AmberText,
            Margin = new Thickness(0, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center,
        });
        row.Children.Add(new TextBlock
        {
            Text = display,
            MaxWidth = 216,
            FontSize = 11.2,
            Foreground = UiTheme.InkPrimary,
            TextWrapping = TextWrapping.Wrap,
        });

        var pill = new Border
        {
            Background = UiTheme.PopupBg,
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(10, 4.5, 10, 4.5),
            Margin = new Thickness(0, 0, 0, 5),
            Child = row,
        };
        _jobsStack.Children.Clear();
        _jobsStack.Children.Add(pill);
        if (_captionsEnabled) _captionsOverlay.Visibility = Visibility.Visible;
    }

    private void AnimateSonicWaves()
    {
        _tick += 0.085;
        bool active = _voice.IsCallActive;
        bool muted = active && _voice.IsMuted;
        string phase = _voice.CurrentPhase;
        double liveLvl = _voice.CurrentAudioLevel;

        double ringAmp = !active ? 0.012 : muted ? 0.02 : phase switch
        {
            "speaking" => 0.095 + liveLvl * 0.075,
            "listening" => 0.045 + liveLvl * 0.10,
            "thinking" => 0.06,
            "connecting" => 0.055,
            _ => 0.035,
        };

        double sOuter = 1.0 + ringAmp * Math.Sin(_tick * 0.85);
        double sMid = 1.0 + (ringAmp * 0.78) * Math.Sin(_tick * 1.1 + 1.1);
        double sInner = 1.0 + (ringAmp * 0.58) * Math.Cos(_tick * 1.35);

        ((ScaleTransform)_ringOuter.RenderTransform).ScaleX = sOuter;
        ((ScaleTransform)_ringOuter.RenderTransform).ScaleY = sOuter;
        ((ScaleTransform)_ringMid.RenderTransform).ScaleX = sMid;
        ((ScaleTransform)_ringMid.RenderTransform).ScaleY = sMid;
        ((ScaleTransform)_ringInner.RenderTransform).ScaleX = sInner;
        ((ScaleTransform)_ringInner.RenderTransform).ScaleY = sInner;

        double baseEnergy = !active ? 0.0 : muted ? 0.05 : phase switch
        {
            "speaking" => Math.Max(0.45, liveLvl),
            "listening" => Math.Max(0.16, liveLvl),
            "thinking" => 0.36,
            "connecting" => 0.28,
            _ => 0.18,
        };

        for (int i = 0; i < _waveBars.Count; i++)
        {
            double centerWeight = 1.0 - Math.Abs(i - 4) * 0.15;
            double osc = 0.45 + 0.55 * Math.Sin(_tick * 2.1 + i * 0.85);
            double targetH = 4.0 + 18.0 * baseEnergy * centerWeight * osc;
            _barHeights[i] += (targetH - _barHeights[i]) * 0.28;
            ((ScaleTransform)_waveBars[i].RenderTransform).ScaleY = _barHeights[i] / 4.0;
        }
    }
}
