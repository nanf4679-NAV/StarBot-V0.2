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
/// 0x0 离屏纯音频 WebRTC 传输引擎：在 C# 层自动静默授予麦克风权限，杜绝任何浏览器弹窗。
/// </summary>
public sealed class HeadlessVoiceEngine : IDisposable
{
    private readonly EngineClient _engine;
    private HwndSource? _offscreenHwnd;
    private CoreWebView2Controller? _controller;
    private TaskCompletionSource<bool>? _readyTcs;
    private bool _transportReady;
    private readonly List<(string Speaker, string Text)> _activeTranscript = new();
    private DateTime _callStartedAtUtc;

    public bool IsCallActive { get; private set; }
    public bool IsMuted { get; private set; }
    public bool IsPttMode { get; private set; }
    public bool IsTransportReady => _transportReady;
    public string CurrentPhase { get; private set; } = "idle";
    public string StatusMessage { get; private set; } = "想聊什么？";

    public event Action<string, string>? PhaseChanged;
    public event Action<string, string>? TranscriptLine;
    public event Action<JsonObject>? JobUpdated;
    public event Action<int>? UsageReported;
    public event Action<string>? CallEnded;

    public HeadlessVoiceEngine(EngineClient engine)
    {
        _engine = engine;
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
                WindowStyle = unchecked((int)0x80000000), // WS_POPUP 离屏隐藏窗口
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
        IsCallActive = true;
        IsMuted = false;
        IsPttMode = options?["ptt_mode"]?.GetValue<bool>() ?? false;
        lock (_activeTranscript) _activeTranscript.Clear();
        _callStartedAtUtc = DateTime.UtcNow;
        CurrentPhase = "connecting";
        StatusMessage = "正在呼叫小伴…";
        PhaseChanged?.Invoke(CurrentPhase, StatusMessage);

        try
        {
            await EnsureTransportAsync();
            if (_controller == null) throw new InvalidOperationException("未能初始化实时音频传输层。");
            var callOpts = options != null ? JsonNode.Parse(options.ToJsonString())?.AsObject() ?? new JsonObject() : new JsonObject();
            try
            {
                var st = await _engine.GetAsync("/api/voice/status");
                if (st["voice_name"] != null && callOpts["voice"] == null) callOpts["voice"] = st["voice_name"]!.GetValue<string>();
                if (st["ptt_mode"] != null && callOpts["ptt_mode"] == null)
                {
                    bool ptt = st["ptt_mode"]!.GetValue<bool>();
                    callOpts["ptt_mode"] = ptt;
                    IsPttMode = ptt;
                }
                if (st["memory_prompt"] != null) callOpts["memory_prompt"] = st["memory_prompt"]!.GetValue<string>();
            }
            catch { }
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
        if (!IsPttMode || _controller?.CoreWebView2 == null) return;
        try
        {
            string flag = pressed ? "true" : "false";
            await _controller.CoreWebView2.ExecuteScriptAsync($"window.setNativeVoicePtt && window.setNativeVoicePtt({flag});");
        }
        catch { }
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
/// 沉浸式星穹手机语音通话界面（「和小伴打电话」）。
/// 竖屏手机听筒比例、顶部实时通话计时器、中心头像多层呼吸声波环 + 9 柱动态音浪条、
/// 无空黑框悬浮实时字幕，以及底部经典三圆钮电话坞：[静音] — [拨打 / 红色135°挂断听筒] — [字幕]。
/// </summary>
public sealed class VoiceStudioWindow : Window
{
    private readonly EngineClient _engine;
    private readonly HeadlessVoiceEngine _voice;
    private readonly Func<JsonArray> _getMembers;
    private readonly Action _collapseToPet;

    // 顶部手机通话状态栏
    private readonly Ellipse _timerLiveDot;
    private readonly TextBlock _timerText;

    // 声波同心环与动态音浪条（极简空间玻璃光环 + 2.5D 轻柔视差悬浮头像）
    private readonly TranslateTransform _portraitParallax = new();
    private readonly Ellipse _ringOuter;
    private readonly Ellipse _ringMid;
    private readonly Ellipse _ringInner;
    private readonly TextBlock _callerStateText;
    private readonly TextBlock _usagePillText;
    private readonly Border _usagePill;
    private readonly List<Border> _waveBars = new();

    // 悬浮实时字幕层（无内容时完全隐藏，彻底告别大块黑框！）
    private readonly Border _captionsOverlay;
    private readonly ScrollViewer _captionsScroll;
    private readonly StackPanel _captionsStack;
    private readonly StackPanel _jobsStack;

    // 抽屉式百炼语音密钥与音色配置页（仅在点击左上角齿轮或首次未配置时滑出）
    private readonly Border _settingsSheet;
    private TextBox _workspaceInput = null!;
    private ComboBox _regionCombo = null!;
    private ComboBox _voiceNameCombo = null!;
    private CheckBox _pttModeCheck = null!;
    private PasswordBox _keyInput = null!;
    private TextBlock _keyHint = null!;
    private Border _pttHoldBar = null!;
    private TextBlock _pttHoldText = null!;
    private string _selectedVoiceName = "Tina";
    private bool _pttMode;
    private bool _pttSpaceDown;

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
    private bool _configured;
    private bool _captionsEnabled = true;

    // 矢量电话听筒路径（24x24 视图框，旋转 135° 即为标准向下挂断听筒）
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

        Title = "小伴语音通话";
        Width = 356;
        Height = 604;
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

        // 来电头像背后的柔和星云径向氛围光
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

        var mainGrid = new Grid { Margin = new Thickness(20, 16, 20, 22) };
        mainGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 0: 顶部状态与计时栏
        mainGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 1: 中心头像 + 呼吸声波环 + 音浪条
        mainGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // 2: 悬浮字幕留白区
        mainGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 3: 底部三圆钮电话坞

        // =====================================================================
        // 第 0 行：手机顶栏（设置按钮 · 实时通话计时胶囊 · 小宠/后台收起）
        // =====================================================================
        var topBar = new Grid { Background = Brushes.Transparent };
        topBar.MouseLeftButtonDown += (_, e) =>
        {
            if (e.LeftButton == MouseButtonState.Pressed) DragMove();
        };

        var gearBtn = CreateMiniTopIconButton("⚙", "语音专线密钥设置");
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
            Visibility = Visibility.Collapsed,
        };
        _timerText = new TextBlock
        {
            Text = "语音专线",
            FontFamily = UiTheme.MonoFont,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = UiTheme.InkSecondary,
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
        // 第 1 行：来电中心人物头像 + 三层声波涟漪环 + 9 柱对称动态音浪
        // =====================================================================
        var callerStage = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 20, 0, 6),
        };
        callerStage.MouseLeftButtonDown += (_, e) =>
        {
            if (e.LeftButton == MouseButtonState.Pressed) DragMove();
        };

        var orbGrid = new Grid { Width = 176, Height = 176, HorizontalAlignment = HorizontalAlignment.Center };
        _ringOuter = new Ellipse
        {
            Width = 162,
            Height = 162,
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
            Width = 132,
            Height = 132,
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
            Width = 104,
            Height = 104,
            Fill = new RadialGradientBrush(Color.FromArgb(110, 91, 76, 245), Color.FromArgb(18, 56, 189, 248)),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new ScaleTransform(1, 1),
        };

        var avatarFrame = new Border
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
            Child = new AvatarControl("pal", 78)
            {
                CornerRadius = new CornerRadius(39),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };

        avatarFrame.RenderTransform = _portraitParallax;
        orbGrid.MouseMove += (_, e) =>
        {
            var pt = e.GetPosition(orbGrid);
            double nx = Math.Clamp((pt.X / 176.0 - 0.5) * 2.0, -1, 1);
            double ny = Math.Clamp((pt.Y / 176.0 - 0.5) * 2.0, -1, 1);
            _portraitParallax.X = nx * 6.5;
            _portraitParallax.Y = ny * 5.0;
        };
        orbGrid.MouseLeave += (_, _) => { _portraitParallax.X = 0; _portraitParallax.Y = 0; };

        orbGrid.Children.Add(_ringOuter);
        orbGrid.Children.Add(_ringMid);
        orbGrid.Children.Add(_ringInner);
        orbGrid.Children.Add(avatarFrame);
        callerStage.Children.Add(orbGrid);

        callerStage.Children.Add(new TextBlock
        {
            Text = "小伴",
            FontSize = 23,
            FontWeight = FontWeights.Bold,
            Foreground = UiTheme.InkPrimary,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 6, 0, 4),
        });

        _callerStateText = new TextBlock
        {
            Text = "轻点下方拨号，像打电话一样聊聊",
            FontSize = 13,
            Foreground = UiTheme.Lagoon,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 270,
        };
        callerStage.Children.Add(_callerStateText);

        var waveRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Height = 26,
            Margin = new Thickness(0, 10, 0, 2),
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
                Opacity = 0.78,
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
        // 第 2 行：轻盈半透明悬浮实时字幕（无对话时彻底隐形，无大黑框）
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
        // 第 3 行：经典手机通话三圆钮操控坞 ([静音] — [拨打/挂断] — [字幕])
        // =====================================================================
        var callDock = new Grid { Margin = new Thickness(6, 4, 6, 0) };
        callDock.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        callDock.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.2, GridUnitType.Star) });
        callDock.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        // 1) 左圆钮：麦克风静音 / 取消静音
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

        // 2) 中央主圆钮：拨打（星云蓝紫正听筒） / 挂断（绯红旋转 135° 向下听筒）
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
            }
            else
            {
                if (!_configured)
                {
                    _settingsSheet.Visibility = Visibility.Visible;
                    _callerStateText.Text = "请先填入百炼语音密钥后再拨打";
                    return;
                }
                _captionsStack.Children.Clear();
                _jobsStack.Children.Clear();
                _captionsOverlay.Visibility = Visibility.Collapsed;
                _usagePill.Visibility = Visibility.Collapsed;
                _connectedSince = null;
                await _voice.StartCallAsync(_getMembers(), new JsonObject
                {
                    ["voice"] = _selectedVoiceName,
                    ["ptt_mode"] = _pttMode,
                });
                SyncCallUi();
            }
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

        // 3) 右圆钮：实时字幕开关（「字」）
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

        // 按住说话大胶囊（仅在开启「按住说话模式」且通话中时显示，也支持按住空格键）
        _pttHoldText = new TextBlock
        {
            Text = "🎙 按住说话（或按住空格键）",
            FontSize = 12.8,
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

        // =====================================================================
        // 语音专线密钥覆层（正常通话期间隐藏，不破坏手机拨号沉浸感）
        // =====================================================================
        _settingsSheet = BuildSettingsOverlayCard();
        screenRoot.Children.Add(_settingsSheet);

        phoneFrame.Child = screenRoot;
        Content = phoneFrame;
        IsVisibleChanged += (_, _) => { if (IsVisible) UiMotion.PopOpen(phoneFrame); };

        // 订阅底层音频引擎事件
        _voice.PhaseChanged += (phase, msg) => Dispatcher.Invoke(() =>
        {
            if (phase is "connected" or "listening" or "speaking" && _connectedSince == null)
            {
                _connectedSince = DateTime.UtcNow;
            }
            if (!string.IsNullOrWhiteSpace(msg))
            {
                _callerStateText.Text = msg;
            }
            SyncCallUi();
        });
        _voice.TranscriptLine += (speaker, text) => Dispatcher.Invoke(() => AppendCaption(speaker, text));
        _voice.JobUpdated += job => Dispatcher.Invoke(() => RenderJobPill(job));
        _voice.UsageReported += tokens => Dispatcher.Invoke(() =>
        {
            _usagePillText.Text = $"本通消耗 {tokens} Token";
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

    private Border BuildSettingsOverlayCard()
    {
        var overlay = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(242, 10, 15, 36)),
            Padding = new Thickness(20, 18, 20, 20),
            Visibility = Visibility.Collapsed,
        };
        var st = new StackPanel { VerticalAlignment = VerticalAlignment.Center };

        var head = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 0, 0, 12) };
        var closeCfg = CreateMiniTopIconButton("✕", "返回拨号界面");
        DockPanel.SetDock(closeCfg, Dock.Right);
        head.Children.Add(closeCfg);
        head.Children.Add(new TextBlock
        {
            Text = "语音专线设置",
            FontSize = 16,
            FontWeight = FontWeights.Bold,
            Foreground = UiTheme.InkPrimary,
            VerticalAlignment = VerticalAlignment.Center,
        });
        st.Children.Add(head);

        st.Children.Add(new TextBlock
        {
            Text = "阿里云百炼实时语音（Windows DPAPI 本机加密保存）",
            FontSize = 11.8,
            Foreground = UiTheme.InkSecondary,
            Margin = new Thickness(0, 0, 0, 12),
        });

        st.Children.Add(new TextBlock { Text = "百炼业务空间 ID 或 API Host（必填，如 ws-xxxx）", FontSize = 11.5, Foreground = UiTheme.InkSecondary });
        _workspaceInput = UiTheme.CreateInputBox();
        _workspaceInput.Margin = new Thickness(0, 4, 0, 10);
        st.Children.Add(_workspaceInput);

        st.Children.Add(new TextBlock { Text = "接入地域", FontSize = 11.5, Foreground = UiTheme.InkSecondary });
        _regionCombo = new ComboBox { Margin = new Thickness(0, 4, 0, 10), Padding = new Thickness(8, 5, 8, 5) };
        _regionCombo.Items.Add("cn-beijing");
        _regionCombo.Items.Add("ap-southeast-1");
        _regionCombo.SelectedIndex = 0;
        st.Children.Add(_regionCombo);

        st.Children.Add(new TextBlock { Text = "小伴声线（音色选择）", FontSize = 11.5, Foreground = UiTheme.InkSecondary });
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
            Content = "🎙 嘈杂环境「按住说话」模式（防误触发）",
            Foreground = UiTheme.InkPrimary,
            FontSize = 11.8,
            Margin = new Thickness(0, 0, 0, 12),
        };
        st.Children.Add(_pttModeCheck);

        st.Children.Add(new TextBlock { Text = "百炼 API Key", FontSize = 11.5, Foreground = UiTheme.InkSecondary });
        _keyInput = new PasswordBox
        {
            Margin = new Thickness(0, 4, 0, 4),
            Padding = new Thickness(8, 6, 8, 6),
            Background = UiTheme.InputBg,
            Foreground = UiTheme.InkPrimary,
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1),
        };
        _keyHint = new TextBlock { Text = "", FontSize = 11, Foreground = UiTheme.InkMuted, Margin = new Thickness(0, 0, 0, 12) };
        st.Children.Add(_keyInput);
        st.Children.Add(_keyHint);

        var saveBtn = UiTheme.CreatePillButton("保存并返回通话", primary: true);
        saveBtn.HorizontalAlignment = HorizontalAlignment.Stretch;
        saveBtn.Padding = new Thickness(14, 8, 14, 8);
        saveBtn.Click += async (_, _) => await SaveVoiceSettingsAsync();
        st.Children.Add(saveBtn);

        closeCfg.Click += (_, _) => overlay.Visibility = Visibility.Collapsed;
        overlay.Child = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = st };
        return overlay;
    }

    public async Task RefreshStatusAsync()
    {
        try
        {
            var st = await _engine.GetAsync("/api/voice/status");
            _configured = st["ready"]?.GetValue<bool>() ?? false;
            _workspaceInput.Text = st["workspace"]?.GetValue<string>() ?? "";
            string reg = st["region"]?.GetValue<string>() ?? "cn-beijing";
            _regionCombo.SelectedItem = reg;
            _selectedVoiceName = st["voice_name"]?.GetValue<string>() ?? "Tina";
            _pttMode = st["ptt_mode"]?.GetValue<bool>() ?? false;
            _pttModeCheck.IsChecked = _pttMode;
            foreach (ComboBoxItem item in _voiceNameCombo.Items)
            {
                if (item.Tag?.ToString() == _selectedVoiceName) { _voiceNameCombo.SelectedItem = item; break; }
            }
            bool hasKey = st["has_key"]?.GetValue<bool>() ?? false;
            _keyHint.Text = hasKey ? "已加密保存密钥（留空沿用）" : "首次拨打请填入百炼 API Key";
            _settingsSheet.Visibility = (!_configured && !_voice.IsCallActive) ? Visibility.Visible : Visibility.Collapsed;

            if (!_voice.IsCallActive)
            {
                _callerStateText.Text = _configured
                    ? (_pttMode ? $"已选声线 {_selectedVoiceName} · 按住说话模式" : $"已选声线 {_selectedVoiceName} · 轻点下方拨号")
                    : "首次使用请先配置语音密钥";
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
                ["voice_name"] = voiceName,
                ["ptt_mode"] = ptt,
            };
            string ws = _workspaceInput.Text.Trim();
            string key = _keyInput.Password.Trim();
            if (!string.IsNullOrEmpty(ws) || !string.IsNullOrEmpty(key) || _configured)
            {
                payload["workspace"] = ws;
                payload["region"] = _regionCombo.SelectedItem?.ToString() ?? "cn-beijing";
                payload["key"] = key;
            }
            var saved = await _engine.PostAsync("/api/voice/settings", payload);
            _keyInput.Password = "";
            _configured = saved["ready"]?.GetValue<bool>() ?? false;
            _selectedVoiceName = saved["voice_name"]?.GetValue<string>() ?? voiceName;
            _pttMode = saved["ptt_mode"]?.GetValue<bool>() ?? ptt;
            _keyHint.Text = (saved["has_key"]?.GetValue<bool>() ?? false) ? "已加密保存密钥（留空沿用）" : "";
            if (_configured)
            {
                _settingsSheet.Visibility = Visibility.Collapsed;
                if (!_voice.IsCallActive) _callerStateText.Text = $"已选声线 {_selectedVoiceName} · 轻点下方拨号开始通话";
            }
            else
            {
                _keyHint.Text = "音色偏好已保存；请填写业务空间 ID 与 API Key 后拨打";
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
        _voice.SetPreviewStateForTest(active, muted, phase, status);
        if (captions != null)
        {
            foreach (var item in captions)
            {
                if (item is JsonObject obj)
                {
                    AppendCaption(
                        obj["speaker"]?.GetValue<string>() ?? "小伴",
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

        // 中央拨打 / 红色向下听筒挂断圆钮
        if (active)
        {
            _callCircle.Background = UiTheme.MakeLinear("#E11D48", "#F43F5E", 35);
            _callCircle.BorderBrush = UiTheme.BrushHex("#FDA4AF");
            _callCircle.Effect = new DropShadowEffect { BlurRadius = 22, ShadowDepth = 2, Opacity = 0.6, Color = Color.FromRgb(225, 29, 72) };
            _callIconRotate.Angle = 135; // 135° 标准手机挂断向下听筒角度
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

        // 左下角静音圆钮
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

        // 右下角实时字幕圆钮
        _captionToggleCircle.Background = _captionsEnabled ? UiTheme.BrushHex("#16202E") : UiTheme.BrushHex("#13151D");
        _captionToggleCircle.BorderBrush = _captionsEnabled ? UiTheme.Lagoon : UiTheme.BrushHex("#2A2E3D");
        ((TextBlock)_captionToggleCircle.Child).Foreground = _captionsEnabled ? UiTheme.Lagoon : UiTheme.InkMuted;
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
            _timerLiveDot.Visibility = Visibility.Collapsed;
            _timerText.Text = "语音专线";
            _timerText.Foreground = UiTheme.InkSecondary;
            return;
        }
        _timerLiveDot.Visibility = Visibility.Visible;
        if (_connectedSince == null)
        {
            _timerLiveDot.Fill = UiTheme.AmberText;
            _timerText.Text = "呼叫中…";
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
        string assignee = job["assignee"]?.GetValue<string>() ?? "小队";
        string status = job["status"]?.GetValue<string>() ?? "running";
        string task = job["task"]?.GetValue<string>() ?? "";
        string stateWord = status == "done" ? "已完成" : status == "failed" ? "未完成" : "处理中";

        var pill = new Border
        {
            Background = UiTheme.BrushHex("#1A1924"),
            BorderBrush = UiTheme.Spruce,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(9, 4, 9, 4),
            Margin = new Thickness(0, 0, 0, 5),
            Child = new TextBlock
            {
                Text = $"✦ 已交办 {assignee}（{stateWord}）：{task}",
                FontSize = 11.5,
                Foreground = UiTheme.BrushHex("#D8B4FE"),
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center,
            }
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

        double ringAmp = !active ? 0.015 : muted ? 0.025 : phase switch
        {
            "speaking" => 0.13,
            "listening" => 0.09,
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

        double waveEnergy = !active ? 0.0 : muted ? 0.08 : phase switch
        {
            "speaking" => 1.0,
            "listening" => 0.68,
            "connecting" => 0.35,
            _ => 0.22,
        };

        for (int i = 0; i < _waveBars.Count; i++)
        {
            double centerWeight = 1.0 - Math.Abs(i - 4) * 0.14;
            double osc = 0.5 + 0.5 * Math.Sin(_tick * 1.8 + i * 0.85);
            double h = 4.5 + 19.0 * waveEnergy * centerWeight * osc;
            _waveBars[i].Height = h;
        }
    }
}
