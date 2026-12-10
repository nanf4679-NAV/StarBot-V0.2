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
/// 1) 默认「原生主管直连（native_agent）」：纯原生 WinMM VAD/Barge-In + 直接驱动当前真实主管/助手大脑与全部工具链 + 流式逐句并发 TTS，无传话筒、无会议记录中转；
/// 2) 可选「百炼 Omni 极速专线（omni_realtime）」：0x0 离屏 WebRTC 端到端全双工纯语音模式。
/// </summary>
public sealed class HeadlessVoiceEngine : IDisposable
{
    private readonly EngineClient _engine;
    private NativeAgentVoiceSession? _nativeSession;
    private Func<VoiceCallerProfile>? _getCaller;
    private Func<VoiceCallerProfile, string, bool, Task<VoiceTurnLaunchResult>>? _submitTurn;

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
        Func<VoiceCallerProfile, string, bool, Task<VoiceTurnLaunchResult>> submitTurn)
    {
        _getCaller = getCaller;
        _submitTurn = submitTurn;
        _nativeSession?.Dispose();
        _nativeSession = new NativeAgentVoiceSession(_engine, getCaller, submitTurn);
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
        }
        catch { }

        ActiveEngineMode = (requestedMode == "omni_realtime") ? "omni_realtime" : "native_agent";
        IsPttMode = pttMode;
        IsMuted = false;
        lock (_activeTranscript) _activeTranscript.Clear();
        _callStartedAtUtc = DateTime.UtcNow;

        // 默认走「原生主管直连」模式：直接与当前真实助手对话并实时调工具，无需 WebView2，无会议记录中转！
        if (ActiveEngineMode == "native_agent" && _nativeSession != null)
        {
            IsCallActive = true;
            await _nativeSession.StartCallAsync(voiceName, pttMode);
            IsCallActive = _nativeSession.IsCallActive;
            return;
        }

        // 可选百炼 Omni WebRTC 极速专线模式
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
/// 沉浸式原生主管实时语音通话界面（直接与总管/当前助手实时语音对话，边说边执行工具、云电脑与代码任务）。
/// </summary>
public sealed class VoiceStudioWindow : Window
{
    private readonly EngineClient _engine;
    private readonly HeadlessVoiceEngine _voice;
    private readonly Func<JsonArray> _getMembers;
    private readonly Action _collapseToPet;

    // 顶部通话状态栏
    private readonly Ellipse _timerLiveDot;
    private readonly TextBlock _timerText;

    // 中心通话对象头像与状态（动态跟随总管或当前激活助手）
    private readonly TranslateTransform _portraitParallax = new();
    private readonly Border _avatarFrame;
    private readonly TextBlock _callerNameText;
    private readonly Border _callerModelBadge;
    private readonly TextBlock _callerModelText;
    private readonly Ellipse _ringOuter;
    private readonly Ellipse _ringMid;
    private readonly Ellipse _ringInner;
    private readonly TextBlock _callerStateText;
    private readonly TextBlock _usagePillText;
    private readonly Border _usagePill;
    private readonly List<Border> _waveBars = new();

    // 悬浮实时字幕与工具动态层
    private readonly Border _captionsOverlay;
    private readonly ScrollViewer _captionsScroll;
    private readonly StackPanel _captionsStack;
    private readonly StackPanel _jobsStack;

    // 抽屉式语音引擎与声线设置页
    private readonly Border _settingsSheet;
    private Border _modeNativeCard = null!;
    private Border _modeOmniCard = null!;
    private TextBlock _modeEngineSummary = null!;
    private ComboBox _voiceNameCombo = null!;
    private CheckBox _pttModeCheck = null!;
    private StackPanel _omniFieldsPanel = null!;
    private TextBox _workspaceInput = null!;
    private ComboBox _regionCombo = null!;
    private PasswordBox _keyInput = null!;
    private TextBlock _keyHint = null!;
    private Expander _customOssExpander = null!;
    private TextBox _customSttUrlInput = null!;
    private TextBox _customSttModelInput = null!;
    private PasswordBox _customSttKeyInput = null!;
    private TextBox _customTtsUrlInput = null!;
    private TextBox _customTtsModelInput = null!;
    private TextBox _customTtsVoiceInput = null!;
    private PasswordBox _customTtsKeyInput = null!;

    // 快捷交互条（按住说话 / 一键插话打断）
    private Border _pttHoldBar = null!;
    private TextBlock _pttHoldText = null!;
    private Border _bargeInBar = null!;

    private string _engineMode = "native_agent";
    private string _selectedVoiceName = "Tina";
    private string _sttEngineHint = "";
    private string _ttsEngineHint = "";
    private bool _pttMode;
    private bool _pttSpaceDown;
    private bool _nativeReady;
    private bool _omniReady;

    // 底部经典三圆钮电话操控坞
    private readonly Border _muteCircle;
    private readonly System.Windows.Shapes.Path _muteIconPath;
    private readonly TextBlock _muteLabel;

    private readonly Border _callCircle;
    private readonly System.Windows.Shapes.Path _callIconPath;
    private readonly RotateTransform _callIconRotate;
    private readonly TextBlock _callLabel;

    private readonly Border _captionToggleCircle;
    private readonly TextBlock _captionToggleLabel;

    private readonly DispatcherTimer _animTimer;
    private readonly DispatcherTimer _clockTimer;
    private DateTime? _connectedSince;
    private double _tick;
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
        Width = 368;
        Height = 626;
        WindowStartupLocation = WindowStartupLocation.Manual;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        FontFamily = UiTheme.BodyFont;

        var phoneFrame = new Border
        {
            Margin = new Thickness(14),
            Background = new LinearGradientBrush(
                new GradientStopCollection
                {
                    new(Color.FromRgb(8, 12, 28), 0.0),
                    new(Color.FromRgb(15, 22, 52), 0.55),
                    new(Color.FromRgb(22, 19, 56), 1.0),
                },
                90),
            BorderBrush = SpatialGlass.GlassRimBrush(86, 22),
            BorderThickness = new Thickness(1.2),
            CornerRadius = new CornerRadius(32),
            Effect = new DropShadowEffect { BlurRadius = 30, ShadowDepth = 6, Opacity = 0.65, Color = Color.FromRgb(4, 7, 20) },
            ClipToBounds = true,
        };

        var screenRoot = new Grid();
        screenRoot.Children.Add(new StarfieldBackdrop(34));

        var ambientGlow = new Ellipse
        {
            Width = 280,
            Height = 280,
            Fill = new RadialGradientBrush(Color.FromArgb(64, 91, 76, 245), Colors.Transparent),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 36, 0, 0),
            IsHitTestVisible = false,
        };
        screenRoot.Children.Add(ambientGlow);

        var mainGrid = new Grid { Margin = new Thickness(20, 16, 20, 20) };
        mainGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        mainGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        mainGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        mainGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // =====================================================================
        // 第 0 行：顶栏（语音引擎设置 · 状态/计时胶囊 · 桌宠/收起）
        // =====================================================================
        var topBar = new Grid { Background = Brushes.Transparent };
        topBar.MouseLeftButtonDown += (_, e) =>
        {
            if (e.LeftButton == MouseButtonState.Pressed) DragMove();
        };

        var gearBtn = CreateMiniTopIconButton("⚙", "语音模式、声线与开源服务设置");
        gearBtn.HorizontalAlignment = HorizontalAlignment.Left;
        gearBtn.Click += (_, _) =>
        {
            _settingsSheet.Visibility = _settingsSheet.Visibility == Visibility.Visible
                ? Visibility.Collapsed
                : Visibility.Visible;
        };
        topBar.Children.Add(gearBtn);

        var centerTimerPill = new Border
        {
            Background = UiTheme.BrushHex("#151821"),
            BorderBrush = UiTheme.BrushHex("#292E3D"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(11, 4, 11, 4),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var timerRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        _timerLiveDot = new Ellipse
        {
            Width = 7,
            Height = 7,
            Fill = UiTheme.Lagoon,
            Margin = new Thickness(0, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Visible,
        };
        _timerText = new TextBlock
        {
            Text = "原生直连",
            FontFamily = UiTheme.MonoFont,
            FontSize = 11.8,
            FontWeight = FontWeights.SemiBold,
            Foreground = UiTheme.Lagoon,
            VerticalAlignment = VerticalAlignment.Center,
        };
        timerRow.Children.Add(_timerLiveDot);
        timerRow.Children.Add(_timerText);
        centerTimerPill.Child = timerRow;
        topBar.Children.Add(centerTimerPill);

        var topRightGroup = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        var petBtn = CreateMiniTopIconButton("✦", "收为桌面悬浮小宠");
        petBtn.Margin = new Thickness(0, 0, 6, 0);
        petBtn.Click += (_, _) =>
        {
            Hide();
            _collapseToPet();
        };
        var minBtn = CreateMiniTopIconButton("—", "收起窗口后台继续通话（不挂断）");
        minBtn.Click += (_, _) => Hide();
        topRightGroup.Children.Add(petBtn);
        topRightGroup.Children.Add(minBtn);
        topBar.Children.Add(topRightGroup);

        Grid.SetRow(topBar, 0);
        mainGrid.Children.Add(topBar);

        // =====================================================================
        // 第 1 行：中心动态头像（默认总管或当前助手）+ 呼吸声波环 + 真实音量音浪条
        // =====================================================================
        var callerStage = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 14, 0, 4),
        };
        callerStage.MouseLeftButtonDown += (_, e) =>
        {
            if (e.LeftButton == MouseButtonState.Pressed) DragMove();
        };

        var orbGrid = new Grid { Width = 172, Height = 172, HorizontalAlignment = HorizontalAlignment.Center };
        _ringOuter = new Ellipse
        {
            Width = 158,
            Height = 158,
            Stroke = new SolidColorBrush(Color.FromArgb(65, 56, 189, 248)),
            StrokeThickness = 1.2,
            Fill = new RadialGradientBrush(Color.FromArgb(34, 91, 76, 245), Colors.Transparent),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new ScaleTransform(1, 1),
        };
        _ringMid = new Ellipse
        {
            Width = 128,
            Height = 128,
            Stroke = new SolidColorBrush(Color.FromArgb(95, 134, 93, 255)),
            StrokeThickness = 1.4,
            Fill = new RadialGradientBrush(Color.FromArgb(50, 56, 189, 248), Colors.Transparent),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new ScaleTransform(1, 1),
        };
        _ringInner = new Ellipse
        {
            Width = 102,
            Height = 102,
            Fill = new RadialGradientBrush(Color.FromArgb(110, 91, 76, 245), Color.FromArgb(18, 56, 189, 248)),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new ScaleTransform(1, 1),
        };

        _avatarFrame = new Border
        {
            Width = 88,
            Height = 88,
            CornerRadius = new CornerRadius(44),
            Background = UiTheme.BrushHex("#141D2A"),
            BorderBrush = UiTheme.BrushHex("#67E8F9"),
            BorderThickness = new Thickness(2),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            ClipToBounds = true,
            Effect = new DropShadowEffect { BlurRadius = 18, ShadowDepth = 0, Opacity = 0.45, Color = Color.FromRgb(56, 189, 248) },
            Child = new AvatarControl("lead", 78)
            {
                CornerRadius = new CornerRadius(39),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        _renderedAvatarId = "lead";
        _avatarFrame.RenderTransform = _portraitParallax;
        orbGrid.MouseMove += (_, e) =>
        {
            var pt = e.GetPosition(orbGrid);
            double nx = Math.Clamp((pt.X / 172.0 - 0.5) * 2.0, -1, 1);
            double ny = Math.Clamp((pt.Y / 172.0 - 0.5) * 2.0, -1, 1);
            _portraitParallax.X = nx * 6.5;
            _portraitParallax.Y = ny * 5.0;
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
            FontSize = 22,
            FontWeight = FontWeights.Bold,
            Foreground = UiTheme.InkPrimary,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 4, 0, 3),
        };
        callerStage.Children.Add(_callerNameText);

        _callerModelText = new TextBlock
        {
            Text = "原生直连 · 完整工具与云电脑",
            FontSize = 10.8,
            FontWeight = FontWeights.Medium,
            Foreground = UiTheme.BrushHex("#A5F3FC"),
        };
        _callerModelBadge = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(110, 22, 42, 68)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(110, 56, 189, 248)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(9, 2.5, 9, 2.5),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 6),
            Child = _callerModelText,
        };
        callerStage.Children.Add(_callerModelBadge);

        _callerStateText = new TextBlock
        {
            Text = "轻点下方拨号，直接与总管实时语音对话",
            FontSize = 12.6,
            Foreground = UiTheme.Lagoon,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 286,
        };
        callerStage.Children.Add(_callerStateText);

        var waveRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Height = 26,
            Margin = new Thickness(0, 8, 0, 2),
        };
        for (int i = 0; i < 9; i++)
        {
            var bar = new Border
            {
                Width = 3.6,
                Height = 5,
                CornerRadius = new CornerRadius(2),
                Margin = new Thickness(2.5, 0, 2.5, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Background = i % 2 == 0 ? UiTheme.Lagoon : UiTheme.BrushHex("#9F7AEA"),
                Opacity = 0.82,
            };
            _waveBars.Add(bar);
            waveRow.Children.Add(bar);
        }
        callerStage.Children.Add(waveRow);

        _usagePillText = new TextBlock { FontSize = 10.5, Foreground = UiTheme.InkMuted };
        _usagePill = new Border
        {
            Background = UiTheme.BrushHex("#12141B"),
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
        // 第 2 行：轻盈半透明悬浮实时字幕与工具执行动态
        // =====================================================================
        var middleArea = new Grid { Margin = new Thickness(0, 4, 0, 8) };

        _captionsStack = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom };
        _jobsStack = new StackPanel { Margin = new Thickness(0, 0, 0, 6) };
        var captionsContent = new StackPanel();
        captionsContent.Children.Add(_jobsStack);
        captionsContent.Children.Add(_captionsStack);

        _captionsScroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
            MaxHeight = 148,
            Content = captionsContent,
        };
        _captionsOverlay = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(128, 12, 18, 42)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(75, 68, 92, 168)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(18),
            Padding = new Thickness(12, 9, 12, 9),
            VerticalAlignment = VerticalAlignment.Bottom,
            Visibility = Visibility.Collapsed,
            Child = _captionsScroll,
        };
        middleArea.Children.Add(_captionsOverlay);
        Grid.SetRow(middleArea, 2);
        mainGrid.Children.Add(middleArea);

        // =====================================================================
        // 第 3 行：通话快捷条（插话打断 / 按住说话）+ 底部三圆钮操控坞
        // =====================================================================
        var callDock = new Grid { Margin = new Thickness(6, 4, 6, 0) };
        callDock.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        callDock.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.2, GridUnitType.Star) });
        callDock.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        // 1) 左圆钮：麦克风静音
        var muteCol = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        _muteIconPath = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse(MicOnPathData),
            Fill = UiTheme.InkPrimary,
            Stretch = Stretch.Uniform,
            Width = 20,
            Height = 20,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _muteCircle = new Border
        {
            Width = 52,
            Height = 52,
            CornerRadius = new CornerRadius(26),
            Background = UiTheme.BrushHex("#171A23"),
            BorderBrush = UiTheme.BrushHex("#2E3344"),
            BorderThickness = new Thickness(1),
            Cursor = Cursors.Hand,
            Child = _muteIconPath,
        };
        UiMotion.AttachSpring(_muteCircle, 1.06, 0.93);
        _muteCircle.MouseLeftButtonUp += async (_, _) =>
        {
            if (!_voice.IsCallActive) return;
            await _voice.SetMutedAsync(!_voice.IsMuted);
            SyncCallUi();
        };
        _muteLabel = new TextBlock
        {
            Text = "静音",
            FontSize = 11.5,
            Foreground = UiTheme.InkSecondary,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 6, 0, 0),
        };
        muteCol.Children.Add(_muteCircle);
        muteCol.Children.Add(_muteLabel);
        Grid.SetColumn(muteCol, 0);
        callDock.Children.Add(muteCol);

        // 2) 中央主圆钮：拨打 / 挂断
        var centerCol = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        _callIconRotate = new RotateTransform(0);
        _callIconPath = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse(PhoneHandsetPathData),
            Fill = Brushes.White,
            Stretch = Stretch.Uniform,
            Width = 28,
            Height = 28,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = _callIconRotate,
        };
        _callCircle = new Border
        {
            Width = 68,
            Height = 68,
            CornerRadius = new CornerRadius(34),
            Background = UiTheme.NebulaGradient,
            BorderBrush = UiTheme.BrushHex("#9D8CFF"),
            BorderThickness = new Thickness(1.2),
            Cursor = Cursors.Hand,
            Effect = new DropShadowEffect { BlurRadius = 20, ShadowDepth = 2, Opacity = 0.55, Color = Color.FromRgb(91, 76, 245) },
            Child = _callIconPath,
        };
        UiMotion.AttachSpring(_callCircle, 1.06, 0.92);
        _callCircle.MouseLeftButtonUp += async (_, _) =>
        {
            if (_voice.IsCallActive)
            {
                await _voice.HangUpAsync();
                return;
            }
            bool canStart = _engineMode == "native_agent" ? _nativeReady : _omniReady;
            if (!canStart)
            {
                _settingsSheet.Visibility = Visibility.Visible;
                _callerStateText.Text = _engineMode == "native_agent"
                    ? "请先配置任一语音识别服务（百炼 / OpenCode / Gemini / OpenAI / 开源 STT）"
                    : "百炼专线模式请先填入百炼业务空间与 API Key";
                return;
            }
            _captionsStack.Children.Clear();
            _jobsStack.Children.Clear();
            _captionsOverlay.Visibility = Visibility.Collapsed;
            _usagePill.Visibility = Visibility.Collapsed;
            _connectedSince = null;
            SyncCallerIdentity();
            await _voice.StartCallAsync(_getMembers(), new JsonObject
            {
                ["engine_mode"] = _engineMode,
                ["voice"] = _selectedVoiceName,
                ["ptt_mode"] = _pttMode,
            });
            SyncCallUi();
        };
        _callLabel = new TextBlock
        {
            Text = "拨打",
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = UiTheme.InkPrimary,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 6, 0, 0),
        };
        centerCol.Children.Add(_callCircle);
        centerCol.Children.Add(_callLabel);
        Grid.SetColumn(centerCol, 1);
        callDock.Children.Add(centerCol);

        // 3) 右圆钮：实时字幕开关
        var capCol = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        _captionToggleCircle = new Border
        {
            Width = 52,
            Height = 52,
            CornerRadius = new CornerRadius(26),
            Background = UiTheme.BrushHex("#16202E"),
            BorderBrush = UiTheme.Lagoon,
            BorderThickness = new Thickness(1),
            Cursor = Cursors.Hand,
            Child = new TextBlock
            {
                Text = "字",
                FontSize = 16,
                FontWeight = FontWeights.Bold,
                Foreground = UiTheme.Lagoon,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        UiMotion.AttachSpring(_captionToggleCircle, 1.06, 0.93);
        _captionToggleCircle.MouseLeftButtonUp += (_, _) =>
        {
            _captionsEnabled = !_captionsEnabled;
            SyncCallUi();
        };
        _captionToggleLabel = new TextBlock
        {
            Text = "字幕开",
            FontSize = 11.5,
            Foreground = UiTheme.Lagoon,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 6, 0, 0),
        };
        capCol.Children.Add(_captionToggleCircle);
        capCol.Children.Add(_captionToggleLabel);
        Grid.SetColumn(capCol, 2);
        callDock.Children.Add(capCol);

        // 一键插话打断胶囊（原生主管思考或回复时浮现，随时点一下秒停播并接管下一句）
        _bargeInBar = new Border
        {
            Background = UiTheme.MakeLinear("#281938", "#1E223A", 20),
            BorderBrush = UiTheme.BrushHex("#A78BFA"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(14, 7, 14, 7),
            Margin = new Thickness(16, 0, 16, 8),
            Cursor = Cursors.Hand,
            Visibility = Visibility.Collapsed,
            Child = new TextBlock
            {
                Text = "点此插话打断 · 或直接开口",
                FontSize = 11.8,
                FontWeight = FontWeights.Medium,
                Foreground = UiTheme.BrushHex("#E9D5FF"),
                HorizontalAlignment = HorizontalAlignment.Center,
            },
        };
        UiMotion.AttachSpring(_bargeInBar, 1.03, 0.96);
        _bargeInBar.MouseLeftButtonUp += async (_, _) => await _voice.InterruptAsync();

        // 按住说话大胶囊
        _pttHoldText = new TextBlock
        {
            Text = "🎙 按住说话（或按住空格键）",
            FontSize = 12.6,
            FontWeight = FontWeights.SemiBold,
            Foreground = Brushes.White,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _pttHoldBar = new Border
        {
            Background = UiTheme.MakeLinear("#1D202B", "#252938", 25),
            BorderBrush = UiTheme.Lagoon,
            BorderThickness = new Thickness(1.2),
            CornerRadius = new CornerRadius(16),
            Padding = new Thickness(14, 9, 14, 9),
            Margin = new Thickness(6, 0, 6, 10),
            Cursor = Cursors.Hand,
            Visibility = Visibility.Collapsed,
            Child = _pttHoldText,
        };
        _pttHoldBar.PreviewMouseLeftButtonDown += async (_, e) =>
        {
            e.Handled = true;
            _pttHoldBar.CaptureMouse();
            _pttHoldBar.Background = UiTheme.NebulaGradient;
            _pttHoldText.Text = "🎙 正在收音…松开发送";
            await _voice.SetPttPressedAsync(true);
        };
        _pttHoldBar.PreviewMouseLeftButtonUp += async (_, e) =>
        {
            e.Handled = true;
            if (_pttHoldBar.IsMouseCaptured) _pttHoldBar.ReleaseMouseCapture();
            _pttHoldBar.Background = UiTheme.MakeLinear("#1D202B", "#252938", 25);
            _pttHoldText.Text = "🎙 按住说话（或按住空格键）";
            await _voice.SetPttPressedAsync(false);
        };

        var dockStack = new StackPanel();
        dockStack.Children.Add(_bargeInBar);
        dockStack.Children.Add(_pttHoldBar);
        dockStack.Children.Add(callDock);
        Grid.SetRow(dockStack, 3);
        mainGrid.Children.Add(dockStack);
        screenRoot.Children.Add(mainGrid);

        PreviewKeyDown += async (_, e) =>
        {
            if (e.Key == Key.Space && !e.IsRepeat && _pttMode && _voice.IsCallActive && _settingsSheet.Visibility != Visibility.Visible)
            {
                e.Handled = true;
                _pttSpaceDown = true;
                _pttHoldBar.Background = UiTheme.NebulaGradient;
                _pttHoldText.Text = "🎙 正在收音…松开空格发送";
                await _voice.SetPttPressedAsync(true);
            }
        };
        PreviewKeyUp += async (_, e) =>
        {
            if (e.Key == Key.Space && _pttSpaceDown)
            {
                e.Handled = true;
                _pttSpaceDown = false;
                _pttHoldBar.Background = UiTheme.MakeLinear("#1D202B", "#252938", 25);
                _pttHoldText.Text = "🎙 按住说话（或按住空格键）";
                await _voice.SetPttPressedAsync(false);
            }
        };

        _settingsSheet = BuildSettingsOverlayCard();
        screenRoot.Children.Add(_settingsSheet);

        phoneFrame.Child = screenRoot;
        Content = phoneFrame;
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible)
            {
                SyncCallerIdentity();
                UiMotion.PopOpen(phoneFrame);
            }
        };

        // 订阅底层语音事件
        _voice.PhaseChanged += (phase, msg) => Dispatcher.Invoke(() =>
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
        _voice.TranscriptLine += (speaker, text) => Dispatcher.Invoke(() => AppendCaption(speaker, text));
        _voice.JobUpdated += job => Dispatcher.Invoke(() => RenderJobPill(job));
        _voice.UsageReported += tokens => Dispatcher.Invoke(() =>
        {
            _usagePillText.Text = $"本轮消耗 {tokens} Token";
            _usagePill.Visibility = Visibility.Visible;
        });
        _voice.CallEnded += msg => Dispatcher.Invoke(() =>
        {
            _connectedSince = null;
            _callerStateText.Text = string.IsNullOrWhiteSpace(msg) ? "通话已结束" : msg;
            SyncCallUi();
        });

        _animTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        _animTimer.Tick += (_, _) => AnimateSonicWaves();
        _animTimer.Start();

        _clockTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _clockTimer.Tick += (_, _) => UpdateCallClock();
        _clockTimer.Start();
    }

    private static Button CreateMiniTopIconButton(string glyph, string tooltip)
    {
        var btn = UiTheme.CreatePillButton(glyph, quiet: false);
        btn.Width = 30;
        btn.Height = 28;
        btn.Padding = new Thickness(0);
        btn.FontSize = 12.5;
        btn.ToolTip = tooltip;
        return btn;
    }

    public void RefreshCallerIdentity()
    {
        SyncCallerIdentity();
    }

    internal void OpenSettingsSheetForTest()
    {
        _settingsSheet.Visibility = Visibility.Visible;
    }

    private void SyncCallerIdentity()
    {
        if (_engineMode == "omni_realtime")
        {
            _callerNameText.Text = "小伴 · 极速专线";
            _callerModelText.Text = "百炼 Omni WebRTC · 端到端语音";
            Title = "百炼语音专线";
            UpdateAvatarControl("pal");
            return;
        }
        var caller = _voice.IsCallActive ? _voice.CurrentCaller : _voice.PeekTargetCaller();
        _callerNameText.Text = string.IsNullOrWhiteSpace(caller.DisplayName) ? "总管" : caller.DisplayName;
        string modelShort = string.IsNullOrWhiteSpace(caller.ModelLabel) ? "完整工具链与云电脑" : caller.ModelLabel;
        _callerModelText.Text = $"原生直连 · {modelShort}";
        Title = $"与「{_callerNameText.Text}」语音通话";
        UpdateAvatarControl(string.IsNullOrWhiteSpace(caller.AvatarId) ? "lead" : caller.AvatarId);
    }

    private void UpdateAvatarControl(string avatarId)
    {
        if (_renderedAvatarId == avatarId) return;
        _renderedAvatarId = avatarId;
        _avatarFrame.Child = new AvatarControl(avatarId, 78)
        {
            CornerRadius = new CornerRadius(39),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
    }

    private Border BuildSettingsOverlayCard()
    {
        var overlay = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(245, 10, 15, 36)),
            Padding = new Thickness(18, 16, 18, 18),
            Visibility = Visibility.Collapsed,
        };
        var st = new StackPanel();

        var head = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 0, 0, 10) };
        var closeCfg = CreateMiniTopIconButton("✕", "返回拨号界面");
        DockPanel.SetDock(closeCfg, Dock.Right);
        head.Children.Add(closeCfg);
        head.Children.Add(new TextBlock
        {
            Text = "语音通话设置",
            FontSize = 16,
            FontWeight = FontWeights.Bold,
            Foreground = UiTheme.InkPrimary,
            VerticalAlignment = VerticalAlignment.Center,
        });
        st.Children.Add(head);

        st.Children.Add(new TextBlock
        {
            Text = "通话大脑模式",
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = UiTheme.InkSecondary,
            Margin = new Thickness(0, 0, 0, 6),
        });

        _modeNativeCard = CreateModeOptionCard(
            "原生主管直连（推荐）",
            "直接与当前主管/助手的真实模型对话，边说边调工具、云电脑、子智能体，无会议记录中转。",
            "native_agent");
        _modeNativeCard.Margin = new Thickness(0, 0, 0, 6);
        _modeOmniCard = CreateModeOptionCard(
            "百炼 Omni 极速专线",
            "端到端全双工 WebRTC 纯语音模式，适合超低延迟日常闲聊（挂断后保存纪要）。",
            "omni_realtime");
        _modeOmniCard.Margin = new Thickness(0, 0, 0, 8);
        st.Children.Add(_modeNativeCard);
        st.Children.Add(_modeOmniCard);

        _modeEngineSummary = new TextBlock
        {
            Text = "",
            FontSize = 11,
            Foreground = UiTheme.Lagoon,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(2, 0, 2, 10),
        };
        st.Children.Add(_modeEngineSummary);

        st.Children.Add(new TextBlock { Text = "播报声线（音色）", FontSize = 11.5, Foreground = UiTheme.InkSecondary });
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
            Content = "嘈杂环境「按住说话」模式（防误触发）",
            Foreground = UiTheme.InkPrimary,
            FontSize = 11.8,
            Margin = new Thickness(0, 2, 0, 10),
        };
        st.Children.Add(_pttModeCheck);

        // 开源自托管 STT / TTS 折叠区（Faster-Whisper / SenseVoice / Kokoro / CosyVoice2）
        var ossPanel = new StackPanel { Margin = new Thickness(0, 6, 0, 4) };
        ossPanel.Children.Add(new TextBlock
        {
            Text = "可选接入本地或私有 OpenAI 兼容语音服务（如 Faster-Whisper / SenseVoice / Kokoro / CosyVoice2），留空则自动使用内置级联。",
            FontSize = 10.8,
            Foreground = UiTheme.InkMuted,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 6),
        });
        ossPanel.Children.Add(new TextBlock { Text = "自定义 STT 地址（如 http://127.0.0.1:8000/v1）", FontSize = 11, Foreground = UiTheme.InkSecondary });
        _customSttUrlInput = UiTheme.CreateInputBox();
        _customSttUrlInput.Margin = new Thickness(0, 3, 0, 6);
        ossPanel.Children.Add(_customSttUrlInput);

        ossPanel.Children.Add(new TextBlock { Text = "STT 模型名（如 whisper-1 / SenseVoiceSmall）", FontSize = 11, Foreground = UiTheme.InkSecondary });
        _customSttModelInput = UiTheme.CreateInputBox();
        _customSttModelInput.Margin = new Thickness(0, 3, 0, 6);
        ossPanel.Children.Add(_customSttModelInput);

        ossPanel.Children.Add(new TextBlock { Text = "STT API Key（本地服务可留空）", FontSize = 11, Foreground = UiTheme.InkSecondary });
        _customSttKeyInput = CreateSecretBox();
        _customSttKeyInput.Margin = new Thickness(0, 3, 0, 8);
        ossPanel.Children.Add(_customSttKeyInput);

        ossPanel.Children.Add(new TextBlock { Text = "自定义 TTS 地址（如 http://127.0.0.1:8880/v1）", FontSize = 11, Foreground = UiTheme.InkSecondary });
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

        ossPanel.Children.Add(new TextBlock { Text = "TTS API Key（本地服务可留空）", FontSize = 11, Foreground = UiTheme.InkSecondary });
        _customTtsKeyInput = CreateSecretBox();
        _customTtsKeyInput.Margin = new Thickness(0, 3, 0, 4);
        ossPanel.Children.Add(_customTtsKeyInput);

        _customOssExpander = new Expander
        {
            Header = new TextBlock { Text = "开源自托管 STT / TTS 服务（可选）", FontSize = 11.8, Foreground = UiTheme.InkPrimary },
            Foreground = UiTheme.InkPrimary,
            Margin = new Thickness(0, 0, 0, 10),
            Content = ossPanel,
        };
        st.Children.Add(_customOssExpander);

        // 百炼语音密钥区（百炼专线必填；原生直连模式填写后可优先启用百炼 Qwen3-ASR + Qwen3-TTS 极速合成）
        _omniFieldsPanel = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
        _omniFieldsPanel.Children.Add(new TextBlock
        {
            Text = "阿里云百炼语音密钥（DPAPI 加密；直连模式下可加速中文识别与合成，百炼专线必填）",
            FontSize = 10.8,
            Foreground = UiTheme.InkMuted,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 6),
        });
        _omniFieldsPanel.Children.Add(new TextBlock { Text = "业务空间 ID 或 API Host（如 ws-xxxx）", FontSize = 11.2, Foreground = UiTheme.InkSecondary });
        _workspaceInput = UiTheme.CreateInputBox();
        _workspaceInput.Margin = new Thickness(0, 3, 0, 6);
        _omniFieldsPanel.Children.Add(_workspaceInput);

        _omniFieldsPanel.Children.Add(new TextBlock { Text = "接入地域", FontSize = 11.2, Foreground = UiTheme.InkSecondary });
        _regionCombo = new ComboBox { Margin = new Thickness(0, 3, 0, 6), Padding = new Thickness(8, 5, 8, 5) };
        _regionCombo.Items.Add("cn-beijing");
        _regionCombo.Items.Add("ap-southeast-1");
        _regionCombo.SelectedIndex = 0;
        _omniFieldsPanel.Children.Add(_regionCombo);

        _omniFieldsPanel.Children.Add(new TextBlock { Text = "百炼 API Key", FontSize = 11.2, Foreground = UiTheme.InkSecondary });
        _keyInput = CreateSecretBox();
        _keyInput.Margin = new Thickness(0, 3, 0, 3);
        _keyHint = new TextBlock { Text = "", FontSize = 10.8, Foreground = UiTheme.InkMuted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 4) };
        _omniFieldsPanel.Children.Add(_keyInput);
        _omniFieldsPanel.Children.Add(_keyHint);
        st.Children.Add(_omniFieldsPanel);

        var saveBtn = UiTheme.CreatePillButton("保存并返回通话", primary: true);
        saveBtn.HorizontalAlignment = HorizontalAlignment.Stretch;
        saveBtn.Padding = new Thickness(14, 9, 14, 9);
        saveBtn.Margin = new Thickness(0, 10, 0, 0);
        saveBtn.Click += async (_, _) => await SaveVoiceSettingsAsync();

        closeCfg.Click += (_, _) => overlay.Visibility = Visibility.Collapsed;
        var sheetLayout = new Grid();
        sheetLayout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        sheetLayout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(0, 0, 6, 0), Content = st };
        Grid.SetRow(scroll, 0);
        Grid.SetRow(saveBtn, 1);
        sheetLayout.Children.Add(scroll);
        sheetLayout.Children.Add(saveBtn);
        overlay.Child = sheetLayout;
        return overlay;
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
            FontSize = 12.2,
            FontWeight = FontWeights.SemiBold,
            Foreground = UiTheme.InkPrimary,
        });
        st.Children.Add(new TextBlock
        {
            Text = desc,
            FontSize = 10.8,
            Foreground = UiTheme.InkSecondary,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 3, 0, 0),
        });
        var card = new Border
        {
            Background = UiTheme.BrushHex("#131829"),
            BorderBrush = UiTheme.BrushHex("#2B3452"),
            BorderThickness = new Thickness(1.2),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(10, 8, 10, 8),
            Cursor = Cursors.Hand,
            Tag = modeKey,
            Child = st,
        };
        card.MouseLeftButtonUp += (_, _) =>
        {
            _engineMode = modeKey;
            RefreshModeCardsStyle();
            SyncCallerIdentity();
        };
        return card;
    }

    private void RefreshModeCardsStyle()
    {
        void StyleCard(Border card, bool selected)
        {
            card.Background = selected
                ? new SolidColorBrush(Color.FromArgb(200, 26, 40, 82))
                : UiTheme.BrushHex("#121728");
            card.BorderBrush = selected ? UiTheme.Lagoon : UiTheme.BrushHex("#29314A");
            card.BorderThickness = new Thickness(selected ? 1.5 : 1.0);
        }
        if (_modeNativeCard != null) StyleCard(_modeNativeCard, _engineMode == "native_agent");
        if (_modeOmniCard != null) StyleCard(_modeOmniCard, _engineMode == "omni_realtime");
    }

    public async Task RefreshStatusAsync()
    {
        try
        {
            var st = await _engine.GetAsync("/api/voice/status");
            _omniReady = st["omni_ready"]?.GetValue<bool>() ?? (st["ready"]?.GetValue<bool>() ?? false);
            _nativeReady = st["native_ready"]?.GetValue<bool>() ?? _omniReady;
            _engineMode = st["engine_mode"]?.GetValue<string>() ?? "native_agent";
            _sttEngineHint = st["stt_engine"]?.GetValue<string>() ?? "";
            _ttsEngineHint = st["tts_engine"]?.GetValue<string>() ?? "";

            _workspaceInput.Text = st["workspace"]?.GetValue<string>() ?? "";
            string reg = st["region"]?.GetValue<string>() ?? "cn-beijing";
            _regionCombo.SelectedItem = reg;
            _selectedVoiceName = st["voice_name"]?.GetValue<string>() ?? "Tina";
            _pttMode = st["ptt_mode"]?.GetValue<bool>() ?? false;
            _pttModeCheck.IsChecked = _pttMode;

            _customSttUrlInput.Text = st["custom_stt_url"]?.GetValue<string>() ?? "";
            _customSttModelInput.Text = st["custom_stt_model"]?.GetValue<string>() ?? "whisper-1";
            _customTtsUrlInput.Text = st["custom_tts_url"]?.GetValue<string>() ?? "";
            _customTtsModelInput.Text = st["custom_tts_model"]?.GetValue<string>() ?? "kokoro";
            _customTtsVoiceInput.Text = st["custom_tts_voice"]?.GetValue<string>() ?? "zf_xiaoxiao";

            foreach (ComboBoxItem item in _voiceNameCombo.Items)
            {
                if (item.Tag?.ToString() == _selectedVoiceName) { _voiceNameCombo.SelectedItem = item; break; }
            }
            bool hasKey = st["has_key"]?.GetValue<bool>() ?? false;
            _keyHint.Text = hasKey ? "已加密保存百炼密钥（留空沿用）" : "未填百炼密钥（原生直连仍可复用 OpenCode / Gemini / OpenAI / 开源语音）";
            _modeEngineSummary.Text = string.IsNullOrEmpty(_sttEngineHint)
                ? "暂未检测到语音识别服务，请在下方填百炼/开源 STT 或在设置中配 API。"
                : $"当前直连链路：{_sttEngineHint} 识别 · {_ttsEngineHint} 合成";

            RefreshModeCardsStyle();
            SyncCallerIdentity();

            bool modeReady = _engineMode == "native_agent" ? _nativeReady : _omniReady;
            _settingsSheet.Visibility = (!modeReady && !_voice.IsCallActive) ? Visibility.Visible : Visibility.Collapsed;

            if (!_voice.IsCallActive)
            {
                string targetName = _engineMode == "native_agent" ? _voice.PeekTargetCaller().DisplayName : "小伴";
                _callerStateText.Text = modeReady
                    ? (_pttMode
                        ? $"已就绪 · 按住说话直连「{targetName}」"
                        : $"已就绪 · 轻点下方拨号直接和「{targetName}」通话")
                    : "首次使用请先确认语音识别配置";
            }
            SyncCallUi();
        }
        catch (Exception ex)
        {
            _callerStateText.Text = ex.Message;
        }
    }

    private async Task SaveVoiceSettingsAsync()
    {
        try
        {
            string voiceName = (_voiceNameCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "Tina";
            bool ptt = _pttModeCheck.IsChecked == true;
            var payload = new JsonObject
            {
                ["engine_mode"] = _engineMode,
                ["voice_name"] = voiceName,
                ["ptt_mode"] = ptt,
                ["custom_stt_url"] = _customSttUrlInput.Text.Trim(),
                ["custom_stt_model"] = _customSttModelInput.Text.Trim(),
                ["custom_tts_url"] = _customTtsUrlInput.Text.Trim(),
                ["custom_tts_model"] = _customTtsModelInput.Text.Trim(),
                ["custom_tts_voice"] = _customTtsVoiceInput.Text.Trim(),
            };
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
            _customSttKeyInput.Password = "";
            _customTtsKeyInput.Password = "";
            _omniReady = saved["omni_ready"]?.GetValue<bool>() ?? (saved["ready"]?.GetValue<bool>() ?? false);
            _nativeReady = saved["native_ready"]?.GetValue<bool>() ?? _omniReady;
            _engineMode = saved["engine_mode"]?.GetValue<string>() ?? _engineMode;
            _selectedVoiceName = saved["voice_name"]?.GetValue<string>() ?? voiceName;
            _pttMode = saved["ptt_mode"]?.GetValue<bool>() ?? ptt;
            _sttEngineHint = saved["stt_engine"]?.GetValue<string>() ?? "";
            _ttsEngineHint = saved["tts_engine"]?.GetValue<string>() ?? "";
            _keyHint.Text = (saved["has_key"]?.GetValue<bool>() ?? false) ? "已加密保存百炼密钥（留空沿用）" : "";
            _modeEngineSummary.Text = string.IsNullOrEmpty(_sttEngineHint)
                ? "请配置任一语音识别服务（百炼 / 开源 STT / OpenCode / Gemini / OpenAI）"
                : $"当前直连链路：{_sttEngineHint} 识别 · {_ttsEngineHint} 合成";

            RefreshModeCardsStyle();
            SyncCallerIdentity();

            bool modeReady = _engineMode == "native_agent" ? _nativeReady : _omniReady;
            if (modeReady)
            {
                _settingsSheet.Visibility = Visibility.Collapsed;
                string targetName = _engineMode == "native_agent" ? _voice.PeekTargetCaller().DisplayName : "小伴";
                if (!_voice.IsCallActive)
                    _callerStateText.Text = $"已就绪 · 轻点下方拨号直接和「{targetName}」通话";
            }
            else
            {
                _keyHint.Text = _engineMode == "omni_realtime"
                    ? "百炼专线需填写业务空间 ID 与 API Key"
                    : "偏好已保存；请先填入百炼/开源 STT 或在主设置配置任一 API Key";
                _keyHint.Foreground = UiTheme.AmberText;
            }
            SyncCallUi();
        }
        catch (Exception ex)
        {
            _keyHint.Text = ex.Message;
            _keyHint.Foreground = UiTheme.DangerText;
        }
    }

    internal void ApplyPreviewForTest(bool active, bool muted, string phase, string status, int elapsedSeconds, JsonArray? captions)
    {
        _settingsSheet.Visibility = Visibility.Collapsed;
        _captionsStack.Children.Clear();
        _jobsStack.Children.Clear();
        _connectedSince = (active && elapsedSeconds >= 0) ? DateTime.UtcNow.AddSeconds(-elapsedSeconds) : null;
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
        for (int k = 0; k < 6; k++) AnimateSonicWaves();
        SyncCallUi();
    }

    private void SyncCallUi()
    {
        bool active = _voice.IsCallActive;
        bool muted = active && _voice.IsMuted;
        if (_pttHoldBar != null)
        {
            _pttHoldBar.Visibility = (active && _pttMode) ? Visibility.Visible : Visibility.Collapsed;
        }
        if (_bargeInBar != null)
        {
            bool showBargeIn = active
                && _voice.ActiveEngineMode == "native_agent"
                && !_pttMode
                && (_voice.CurrentPhase is "speaking" or "thinking");
            _bargeInBar.Visibility = showBargeIn ? Visibility.Visible : Visibility.Collapsed;
        }

        if (active)
        {
            _callCircle.Background = UiTheme.MakeLinear("#E11D48", "#F43F5E", 35);
            _callCircle.BorderBrush = UiTheme.BrushHex("#FDA4AF");
            _callCircle.Effect = new DropShadowEffect { BlurRadius = 22, ShadowDepth = 2, Opacity = 0.6, Color = Color.FromRgb(225, 29, 72) };
            _callIconRotate.Angle = 135;
            _callLabel.Text = "挂断";
            _callLabel.Foreground = UiTheme.DangerText;
        }
        else
        {
            _callCircle.Background = UiTheme.NebulaGradient;
            _callCircle.BorderBrush = UiTheme.BrushHex("#9D8CFF");
            _callCircle.Effect = new DropShadowEffect { BlurRadius = 20, ShadowDepth = 2, Opacity = 0.55, Color = Color.FromRgb(91, 76, 245) };
            _callIconRotate.Angle = 0;
            _callLabel.Text = "拨打";
            _callLabel.Foreground = UiTheme.InkPrimary;
        }

        _muteCircle.Opacity = active ? 1.0 : 0.42;
        _muteCircle.Background = muted ? Brushes.White : UiTheme.BrushHex("#171A23");
        _muteCircle.BorderBrush = muted ? Brushes.White : UiTheme.BrushHex("#2E3344");
        _muteIconPath.Data = Geometry.Parse(muted ? MicOffPathData : MicOnPathData);
        _muteIconPath.Fill = muted ? UiTheme.BrushHex("#0F172A") : UiTheme.InkPrimary;
        _muteLabel.Text = muted ? "已静音" : "静音";
        _muteLabel.Foreground = muted ? Brushes.White : UiTheme.InkSecondary;

        if (muted && _voice.CurrentPhase is "connected" or "listening")
        {
            _callerStateText.Text = "麦克风已静音 · 点左下角恢复";
        }

        _captionToggleCircle.Background = _captionsEnabled ? UiTheme.BrushHex("#16202E") : UiTheme.BrushHex("#13151D");
        _captionToggleCircle.BorderBrush = _captionsEnabled ? UiTheme.Lagoon : UiTheme.BrushHex("#2A2E3D");
        if (_captionToggleCircle.Child is TextBlock capGlyph)
            capGlyph.Foreground = _captionsEnabled ? UiTheme.Lagoon : UiTheme.InkMuted;
        _captionToggleLabel.Text = _captionsEnabled ? "字幕开" : "字幕关";
        _captionToggleLabel.Foreground = _captionsEnabled ? UiTheme.Lagoon : UiTheme.InkMuted;

        bool hasContent = _captionsStack.Children.Count > 0 || _jobsStack.Children.Count > 0;
        _captionsOverlay.Visibility = (_captionsEnabled && hasContent) ? Visibility.Visible : Visibility.Collapsed;

        UpdateCallClock();
    }

    private void UpdateCallClock()
    {
        if (!_voice.IsCallActive)
        {
            _timerLiveDot.Visibility = Visibility.Visible;
            _timerLiveDot.Fill = _engineMode == "native_agent" ? UiTheme.Lagoon : UiTheme.BrushHex("#A78BFA");
            _timerText.Text = _engineMode == "native_agent" ? "原生直连" : "百炼专线";
            _timerText.Foreground = _engineMode == "native_agent" ? UiTheme.Lagoon : UiTheme.InkSecondary;
            return;
        }
        _timerLiveDot.Visibility = Visibility.Visible;
        if (_connectedSince == null)
        {
            _timerLiveDot.Fill = UiTheme.AmberText;
            _timerText.Text = "直连中…";
            _timerText.Foreground = UiTheme.AmberText;
        }
        else
        {
            var elapsed = DateTime.UtcNow - _connectedSince.Value;
            _timerLiveDot.Fill = UiTheme.Lagoon;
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
            FontSize = 12.6,
            Foreground = isUser ? UiTheme.BrushHex("#B8C4F0") : UiTheme.InkPrimary,
            FontWeight = isUser ? FontWeights.Normal : FontWeights.Medium,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(2, 2, 2, 4),
        };
        _captionsStack.Children.Add(lineTb);
        if (_captionsEnabled)
        {
            _captionsOverlay.Visibility = Visibility.Visible;
            _captionsScroll.ScrollToEnd();
        }
    }

    private void RenderJobPill(JsonObject job)
    {
        string assignee = job["assignee"]?.GetValue<string>() ?? _callerNameText.Text;
        string status = job["status"]?.GetValue<string>() ?? "running";
        string task = job["task"]?.GetValue<string>() ?? "";
        string stateWord = status == "done" ? "已完成" : status == "failed" ? "未完成" : "实时执行中";

        string display = _voice.ActiveEngineMode == "native_agent"
            ? $"✦ {task}（{stateWord}）"
            : $"✦ 已交办 {assignee}（{stateWord}）：{task}";

        var pill = new Border
        {
            Background = UiTheme.BrushHex("#1A1924"),
            BorderBrush = status == "done" ? UiTheme.Lagoon : UiTheme.Spruce,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(9, 4, 9, 4),
            Margin = new Thickness(0, 0, 0, 5),
            Child = new TextBlock
            {
                Text = display,
                FontSize = 11.4,
                Foreground = status == "done" ? UiTheme.BrushHex("#A5F3FC") : UiTheme.BrushHex("#D8B4FE"),
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center,
            },
        };
        _jobsStack.Children.Clear();
        _jobsStack.Children.Add(pill);
        if (_captionsEnabled) _captionsOverlay.Visibility = Visibility.Visible;
    }

    private void AnimateSonicWaves()
    {
        _tick += 0.22;
        bool active = _voice.IsCallActive;
        bool muted = active && _voice.IsMuted;
        string phase = _voice.CurrentPhase;
        double liveLvl = _voice.CurrentAudioLevel;

        double ringAmp = !active ? 0.015 : muted ? 0.025 : phase switch
        {
            "speaking" => 0.11 + liveLvl * 0.08,
            "listening" => 0.05 + liveLvl * 0.11,
            "thinking" => 0.075,
            "connecting" => 0.07,
            _ => 0.045,
        };

        double sOuter = 1.0 + ringAmp * Math.Sin(_tick * 0.85);
        double sMid = 1.0 + (ringAmp * 0.8) * Math.Sin(_tick * 1.1 + 1.1);
        double sInner = 1.0 + (ringAmp * 0.6) * Math.Cos(_tick * 1.35);

        ((ScaleTransform)_ringOuter.RenderTransform).ScaleX = sOuter;
        ((ScaleTransform)_ringOuter.RenderTransform).ScaleY = sOuter;
        ((ScaleTransform)_ringMid.RenderTransform).ScaleX = sMid;
        ((ScaleTransform)_ringMid.RenderTransform).ScaleY = sMid;
        ((ScaleTransform)_ringInner.RenderTransform).ScaleX = sInner;
        ((ScaleTransform)_ringInner.RenderTransform).ScaleY = sInner;

        double baseEnergy = !active ? 0.0 : muted ? 0.06 : phase switch
        {
            "speaking" => Math.Max(0.45, liveLvl),
            "listening" => Math.Max(0.18, liveLvl),
            "thinking" => 0.42,
            "connecting" => 0.35,
            _ => 0.22,
        };

        for (int i = 0; i < _waveBars.Count; i++)
        {
            double centerWeight = 1.0 - Math.Abs(i - 4) * 0.14;
            double osc = 0.45 + 0.55 * Math.Sin(_tick * 1.9 + i * 0.85);
            double h = 4.5 + 19.5 * baseEnergy * centerWeight * osc;
            _waveBars[i].Height = h;
        }
    }
}
