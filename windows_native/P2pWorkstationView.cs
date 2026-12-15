using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;

namespace AgyWorkbench;

/// <summary>
/// 原生融入 StarBot 主舞台的零账号 P2P 加密多人群聊工作台：
/// - 100% 沿用主窗体极简画布、无框顶栏、居中小气泡流与 20px 圆角悬浮底栏，消除割裂感；
/// - 配对码 / 6 位一次性 PIN / 双模式 Docker 沙箱 / CLI 白名单收敛进极简顶部浮层与右侧可折叠抽屉；
/// - 完整支持人类双向发送与接收图片、视频（最高 100MB 分块 + SHA-256）及任意文件，支持拖拽、Ctrl+V 贴图、
///   图片内联缩略图（点击调用内置 ImagePreviewDialog 缩放查看）与视频卡片（点击调用内置 VideoPreviewDialog 播放与拖动进度条）；
/// - 保留 HTML/SVG 代码块「实时预览」（SandboxHtmlPreviewDialog）与新设备人工放行条。
/// </summary>
public sealed class P2pWorkstationView : Grid
{
    private readonly EngineClient _engine;
    private readonly Action<string, string> _notify;
    private readonly Func<Window> _ownerProvider;
    private readonly Action _toggleSidebar;

    private CancellationTokenSource? _sseCts;
    private bool _started;
    private bool _isActive;
    private readonly DispatcherTimer _pinTimer;

    // 顶栏与状态引用
    private readonly Border _headerBorder;
    private readonly TextBlock _roomTitleText;
    private readonly Ellipse _statusDot;
    private readonly TextBlock _statusSubText;
    private readonly Button _pairBtn;
    private readonly Button _sandboxBtn;
    private readonly Button _membersBtn;

    // 顶部浮层与右侧抽屉
    private readonly Popup _pairPopup;
    private readonly Border _pairPopupCard;
    private readonly Popup _sandboxPopup;
    private readonly Border _sandboxPopupCard;
    private readonly Popup _mentionPopup;
    private readonly StackPanel _mentionList;
    private readonly ColumnDefinition _rightDrawerCol;
    private readonly Border _rightDrawerBorder;
    private bool _rightDrawerOpen;

    // 配对浮层控件
    private readonly TextBlock _pinDigitsText;
    private readonly TextBlock _pinCountdownText;
    private readonly TextBlock _ticketPreviewText;
    private readonly TextBox _joinTicketInput;
    private readonly TextBox _joinPinInput;
    private readonly TextBox _nickInput;
    private readonly TextBlock _pairFeedbackText;
    private string _currentTicket = "";
    private long _pinExpiresAtMs;
    private bool _pinUsed;

    // 沙箱浮层控件
    private readonly Ellipse _sbxDot;
    private readonly TextBlock _sbxModeTitle;
    private readonly TextBlock _sbxModeDesc;
    private readonly StackPanel _cliWhitelistStack;
    private readonly TextBox _proxyInput;
    private readonly TextBox _dockerImgInput;
    private readonly TextBox _maxFileMbInput;
    private readonly TextBox _remoteArgsInput;
    private readonly ComboBox _remoteArgsCliCombo;
    private readonly Dictionary<string, string> _remoteArgsDraft = new(StringComparer.OrdinalIgnoreCase);
    private bool _suppressCliCheckEvents;

    // 右侧成员与信任抽屉控件
    private readonly TextBlock _selfFingerprintText;
    private readonly StackPanel _peersListStack;
    private readonly StackPanel _trustedListStack;

    // 人工审批条与传输进度条
    private readonly StackPanel _approvalHost;
    private readonly Border _progressStrip;
    private readonly TextBlock _progressLabel;
    private readonly Border _progressFill;

    // 中心画布：空态 Hero + 消息流 + 拖放提示蒙层
    private readonly Grid _centerStage;
    private readonly Border _heroEmptyPane;
    private readonly TextBlock _heroSandboxHint;
    private readonly TextBlock _emptyTitle;
    private readonly TextBlock _emptyHint;
    private readonly Button _inviteButton;
    private readonly Button _jumpToLast;
    private bool _compactHeader;
    private readonly ScrollViewer _messagesScroll;
    private readonly StackPanel _messagesStack;
    private readonly Border _dropOverlay;

    // 悬浮输入底栏（与主页面完全同源）
    private readonly Border _composerCard;
    private readonly DropShadowEffect _composerShadow;
    private readonly WrapPanel _stagedBar;
    private readonly TextBox _msgInput;
    private readonly TextBlock _msgPlaceholder;
    private readonly Button _attachBtn;
    private readonly Button _mentionBtn;
    private readonly Button _humanOnlyBtn;
    private readonly Button _sendBtn;

    private sealed class RoomDraft
    {
        public string Text = "";
        public bool HumanOnly;
        public List<StagedMediaItem> Files { get; } = new();
    }

    private readonly Dictionary<string, RoomDraft> _roomDrafts = new(StringComparer.Ordinal);
    private RoomDraft _draft = new();
    private RoomDraft? _sending;
    private bool _sendingText;
    private bool _changingRoom;
    private Control[] _roomActions = Array.Empty<Control>();
    private bool _roomUnconfirmed;
    private bool _awaitingFirstRoom = true;
    private string _roomId = "";
    private long? _roomVersion;
    private long _roomRevision;
    private long _messageRevision;

    // 缓存与待发媒体列表
    private sealed class StagedMediaItem
    {
        public string FilePath { get; init; } = "";
        public string FileName { get; init; } = "";
        public string MimeType { get; init; } = "";
        public string Kind { get; init; } = "file";
        public byte[]? RawBytes { get; init; }
        public long SizeBytes { get; init; }
        public BitmapSource? Thumbnail { get; init; }
    }

    private sealed class MessageViewHandle
    {
        public Border Container { get; init; } = null!;
        public StackPanel BodyStack { get; init; } = null!;
        public TextBlock? StatusLabel { get; set; }
        public string Content { get; set; } = "";
        public string Status { get; set; } = "";
        public string Role { get; init; } = "";
    }

    private List<StagedMediaItem> _stagedItems => _draft.Files;
    private readonly Dictionary<string, MessageViewHandle> _msgHandles = new(StringComparer.Ordinal);
    private readonly Dictionary<string, BitmapSource> _imageCache = new(StringComparer.Ordinal);
    private readonly Dictionary<string, byte[]> _imageBytesCache = new(StringComparer.Ordinal);
    private readonly HashSet<string> _promptedApprovals = new(StringComparer.Ordinal);
    private JsonArray _availableAis = new();
    private string _selfNodeId = "";
    private string _selfNickname = "我";
    private string _activeSandboxMode = "lightweight";
    private int _onlinePeerCount = 1;

    /// <summary>向主窗体侧栏同步在线人数与加密房间连接状态。</summary>
    public event Action<bool, int, string>? ConnectionSummaryChanged;

    private static readonly Regex CodeFenceRx = new(@"```([a-zA-Z0-9_+-]*)\r?\n([\s\S]*?)```", RegexOptions.Compiled);

    public P2pWorkstationView(
        EngineClient engine,
        Action<string, string> notify,
        Func<Window> ownerProvider,
        Action toggleSidebar)
    {
        _engine = engine;
        _notify = notify;
        _ownerProvider = ownerProvider;
        _toggleSidebar = toggleSidebar;

        Background = Brushes.Transparent;
        AllowDrop = true;
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;

        // 主布局：左侧聊天主舞台 + 右侧可折叠成员与信任抽屉
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _rightDrawerCol = new ColumnDefinition { Width = new GridLength(0) };
        ColumnDefinitions.Add(_rightDrawerCol);

        var leftGrid = new Grid();
        leftGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 52px 无框顶栏
        leftGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 审批条 / 传输进度条
        leftGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // Hero / 消息流
        leftGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 20px 悬浮底栏

        // ==================== 1. 极简无框顶栏（与 MainWindow._roomHeaderBorder 1:1 统一） ====================
        _headerBorder = new Border
        {
            Background = Brushes.Transparent,
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(14, 10, 16, 8),
        };
        var topDock = new DockPanel { LastChildFill = true };

        var rightPills = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        };

        _pairBtn = UiTheme.CreatePillButton("", quiet: true);
        _pairBtn.Content = UiTheme.CreateIconText("link", "配对码", UiTheme.InkMuted, UiTheme.InkMuted, 12.2, 11.6);
        _pairBtn.Padding = new Thickness(9, 4, 9, 4);
        _pairBtn.Margin = new Thickness(0, 0, 2, 0);
        _pairBtn.ToolTip = "创建/复制匹配码、查看 6 位一次性 PIN 码或加入好友房间";

        _sandboxBtn = UiTheme.CreatePillButton("", quiet: true);
        _sandboxBtn.Content = UiTheme.CreateIconText("shield", "沙箱与共享", UiTheme.InkMuted, UiTheme.InkMuted, 12.2, 11.6);
        _sandboxBtn.Padding = new Thickness(9, 4, 9, 4);
        _sandboxBtn.Margin = new Thickness(0, 0, 2, 0);
        _sandboxBtn.ToolTip = "查看 Docker / 轻量沙箱状态并管理开放给好友的 CLI 白名单";

        _membersBtn = UiTheme.CreatePillButton("", quiet: true);
        _membersBtn.Content = UiTheme.CreateIconText("users", "成员", UiTheme.InkMuted, UiTheme.InkMuted, 12.2, 11.6);
        _membersBtn.Padding = new Thickness(9, 4, 9, 4);
        _membersBtn.ToolTip = "展开或收起在线成员、可呼唤 AI 与已信任设备抽屉";
        _membersBtn.Click += (_, _) => ToggleRightDrawer();

        rightPills.Children.Add(_pairBtn);
        rightPills.Children.Add(_sandboxBtn);
        rightPills.Children.Add(_membersBtn);
        DockPanel.SetDock(rightPills, Dock.Right);
        topDock.Children.Add(rightPills);

        var leftIdentity = new DockPanel { VerticalAlignment = VerticalAlignment.Center };
        var sideToggleBtn = UiTheme.CreatePillButton("", quiet: true);
        sideToggleBtn.Content = UiTheme.CreateVectorIcon("panel", UiTheme.InkMuted, 14);
        sideToggleBtn.Width = 28;
        sideToggleBtn.Height = 28;
        sideToggleBtn.Padding = new Thickness(0);
        sideToggleBtn.Margin = new Thickness(0, 0, 8, 0);
        sideToggleBtn.ToolTip = "收起或展开左侧导航栏";
        sideToggleBtn.Click += (_, _) => _toggleSidebar();
        leftIdentity.Children.Add(sideToggleBtn);

        var roomAvatar = new Border
        {
            Width = 32,
            Height = 32,
            CornerRadius = new CornerRadius(10),
            Background = UiTheme.CardSoft,
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 9, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = UiTheme.CreateVectorIcon("lock", UiTheme.InkPrimary, 15),
        };
        leftIdentity.Children.Add(roomAvatar);

        var titleCol = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        _roomTitleText = new TextBlock
        {
            Text = "P2P 加密群聊",
            FontFamily = UiTheme.BodyFont,
            FontSize = 14.4,
            FontWeight = FontWeights.SemiBold,
            Foreground = UiTheme.InkPrimary,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var subRow = new DockPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 1, 0, 0) };
        _statusDot = new Ellipse
        {
            Width = 5.5,
            Height = 5.5,
            Fill = UiTheme.InkMuted,
            Margin = new Thickness(0, 0, 5.5, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        _statusSubText = new TextBlock
        {
            Text = "端到端加密",
            FontFamily = UiTheme.BodyFont,
            FontSize = 11.2,
            Foreground = UiTheme.InkMuted,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        subRow.Children.Add(_statusDot);
        subRow.Children.Add(_statusSubText);
        titleCol.Children.Add(_roomTitleText);
        titleCol.Children.Add(subRow);
        leftIdentity.Children.Add(titleCol);
        topDock.Children.Add(leftIdentity);
        _headerBorder.Child = topDock;
        _headerBorder.SizeChanged += (_, _) =>
        {
            bool compact = _headerBorder.ActualWidth < 526;
            if (compact == _compactHeader) return;
            _compactHeader = compact;
            roomAvatar.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
            _sandboxBtn.Content = compact
                ? UiTheme.CreateVectorIcon("shield", UiTheme.InkSecondary, 14)
                : UiTheme.CreateIconText("shield", "沙箱与共享", UiTheme.InkMuted, UiTheme.InkMuted, 12.2, 11.6);
            _sandboxBtn.ToolTip = "沙箱与共享 · 管理好友可用的本机 AI";
        };
        Grid.SetRow(_headerBorder, 0);
        leftGrid.Children.Add(_headerBorder);

        // ==================== 2. 人工放行条 + 百兆文件传输进度条 ====================
        var bannersStack = new StackPanel { MaxWidth = 780, HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(20, 0, 20, 0) };
        _approvalHost = new StackPanel();
        bannersStack.Children.Add(new ScrollViewer
        {
            Content = _approvalHost,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            MaxHeight = 118,
        });

        _progressLabel = new TextBlock
        {
            Text = "",
            TextTrimming = TextTrimming.CharacterEllipsis,
            FontSize = 11.4,
            Foreground = UiTheme.InkSecondary,
            Margin = new Thickness(0, 0, 0, 5),
        };
        _progressFill = new Border
        {
            Height = 3,
            HorizontalAlignment = HorizontalAlignment.Left,
            Width = 0,
            CornerRadius = new CornerRadius(1.5),
            Background = UiTheme.InkPrimary,
        };
        var progTrack = new Border
        {
            Height = 3,
            CornerRadius = new CornerRadius(1.5),
            Background = UiTheme.LineBorder,
            Child = _progressFill,
        };
        var progInner = new StackPanel();
        progInner.Children.Add(_progressLabel);
        progInner.Children.Add(progTrack);
        _progressStrip = new Border
        {
            Background = UiTheme.CardSoft,
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12, 7, 12, 8),
            Margin = new Thickness(0, 2, 0, 6),
            Visibility = Visibility.Collapsed,
            Child = progInner,
        };
        bannersStack.Children.Add(_progressStrip);
        Grid.SetRow(bannersStack, 1);
        leftGrid.Children.Add(bannersStack);

        // ==================== 3. 中心画布（Hero 空态 + 居中无框消息流 + 拖放层） ====================
        _centerStage = new Grid();

        // 3a. 极简 Hero 空态（与 StarBot 主页「下午好，今天想做什么？」同款居中呼吸感）
        var heroStack = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            MaxWidth = 540,
            Margin = new Thickness(24, 0, 24, 24),
        };
        var heroEmblem = new Border
        {
            Width = 56,
            Height = 56,
            CornerRadius = new CornerRadius(17),
            Background = UiTheme.CardSoft,
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 18),
            Child = UiTheme.CreateVectorIcon("lock", UiTheme.InkPrimary, 24),
        };
        heroStack.Children.Add(heroEmblem);
        heroStack.Children.Add(_emptyTitle = new TextBlock
        {
            Text = "和好友开个群聊",
            FontFamily = UiTheme.BodyFont,
            FontSize = 21,
            FontWeight = FontWeights.Bold,
            Foreground = UiTheme.InkPrimary,
            HorizontalAlignment = HorizontalAlignment.Center,
        });
        heroStack.Children.Add(_emptyHint = new TextBlock
        {
            Text = "创建房间邀请好友，或用对方发来的匹配码加入。",
            FontFamily = UiTheme.BodyFont,
            FontSize = 13,
            Foreground = UiTheme.InkMuted,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 8, 0, 14),
        });
        _heroSandboxHint = new TextBlock
        {
            Text = "正在连接…",
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            FontSize = 11.4,
            Foreground = UiTheme.InkSecondary,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 20),
        };
        heroStack.Children.Add(_heroSandboxHint);

        var heroBtns = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center };
        var heroCreateBtn = _inviteButton = UiTheme.CreatePillButton("", primary: true);
        heroCreateBtn.Content = UiTheme.CreateIconText("link", "创建房间", UiTheme.PrimaryBtnFg, UiTheme.PrimaryBtnFg, 12.5, 12.2, FontWeights.SemiBold);
        heroCreateBtn.Padding = new Thickness(15, 7.5, 15, 7.5);
        heroCreateBtn.Margin = new Thickness(4);
        heroCreateBtn.Click += async (_, _) =>
        {
            if (!string.IsNullOrEmpty(_currentTicket)) OpenPairingPopover();
            else await CreateTicketAsync(resetRoom: false, openPopover: true);
        };

        var heroJoinBtn = UiTheme.CreatePillButton("");
        heroJoinBtn.Content = UiTheme.CreateIconText("key", "加入房间", UiTheme.InkPrimary, UiTheme.InkPrimary, 12.5, 12.2);
        heroJoinBtn.Padding = new Thickness(14, 7.5, 14, 7.5);
        heroJoinBtn.Margin = new Thickness(4);
        heroJoinBtn.Click += (_, _) => OpenPairingPopover(focusJoin: true);

        var heroMediaBtn = UiTheme.CreatePillButton("", quiet: true);
        heroMediaBtn.Content = UiTheme.CreateIconText("image", "发图片 / 视频", UiTheme.InkSecondary, UiTheme.InkSecondary, 12.2, 12);
        heroMediaBtn.Padding = new Thickness(12, 7.5, 12, 7.5);
        heroMediaBtn.Margin = new Thickness(4);
        heroMediaBtn.Click += (_, _) => PickMediaFiles();

        heroBtns.Children.Add(heroCreateBtn);
        heroBtns.Children.Add(heroJoinBtn);
        heroBtns.Children.Add(heroMediaBtn);
        heroStack.Children.Add(heroBtns);

        _heroEmptyPane = new Border
        {
            Child = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalContentAlignment = VerticalAlignment.Center,
                Content = heroStack,
            },
        };
        _centerStage.Children.Add(_heroEmptyPane);

        // 3b. 无框居中消息流（MaxWidth 760，零外边框）
        _messagesStack = new StackPanel
        {
            MaxWidth = 760,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Margin = new Thickness(24, 8, 24, 20),
        };
        _messagesScroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = _messagesStack,
            Visibility = Visibility.Collapsed,
        };
        UiMotion.AttachSmoothScroll(_messagesScroll);
        _centerStage.Children.Add(_messagesScroll);
        _jumpToLast = UiTheme.CreatePillButton("回到最新 ↓");
        _jumpToLast.HorizontalAlignment = HorizontalAlignment.Center;
        _jumpToLast.VerticalAlignment = VerticalAlignment.Bottom;
        _jumpToLast.Margin = new Thickness(0, 0, 0, 8);
        _jumpToLast.Visibility = Visibility.Collapsed;
        _jumpToLast.Click += (_, _) => _messagesScroll.ScrollToEnd();
        _messagesScroll.ScrollChanged += (_, e) =>
        {
            if (e.OriginalSource == _messagesScroll)
                _jumpToLast.Visibility = _messagesScroll.IsVisible && !AtLatestMessage ? Visibility.Visible : Visibility.Collapsed;
        };
        _centerStage.Children.Add(_jumpToLast);

        // 3c. 拖放文件悬浮提示层
        var dropInner = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        dropInner.Children.Add(UiTheme.CreateVectorIcon("image", UiTheme.InkPrimary, 28));
        dropInner.Children.Add(new TextBlock
        {
            Text = "松开添加到草稿，确认后再发送",
            FontSize = 13.4,
            FontWeight = FontWeights.SemiBold,
            Foreground = UiTheme.InkPrimary,
            Margin = new Thickness(0, 10, 0, 0),
        });
        _dropOverlay = new Border
        {
            Background = UiTheme.SurfaceHeaderGlass,
            BorderBrush = UiTheme.InkPrimary,
            BorderThickness = new Thickness(1.5),
            CornerRadius = new CornerRadius(18),
            Margin = new Thickness(24, 12, 24, 12),
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false,
            Child = dropInner,
        };
        _centerStage.Children.Add(_dropOverlay);

        Grid.SetRow(_centerStage, 2);
        leftGrid.Children.Add(_centerStage);

        // ==================== 4. 悬浮输入底栏（与 MainWindow 20px 胶囊 1:1 复刻） ====================
        var composeOuter = new StackPanel
        {
            MaxWidth = 780,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Margin = new Thickness(20, 4, 20, 14),
        };

        _composerShadow = new DropShadowEffect
        {
            BlurRadius = 22,
            ShadowDepth = 6,
            Opacity = UiTheme.IsLightTheme ? 0.08 : 0.28,
            Color = UiTheme.IsLightTheme ? Color.FromRgb(0x17, 0x17, 0x17) : Color.FromRgb(0, 0, 0),
        };
        _composerCard = new Border
        {
            Background = UiTheme.SurfaceComposer,
            BorderBrush = UiTheme.SurfaceComposerBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(20),
            Padding = new Thickness(18, 13, 14, 10),
            Effect = _composerShadow,
        };
        var compStack = new StackPanel();

        // 待发送图片/视频/文件预览条
        _stagedBar = new WrapPanel { Margin = new Thickness(0, 0, 0, 8), Visibility = Visibility.Collapsed };
        compStack.Children.Add(new ScrollViewer
        {
            Content = _stagedBar,
            MaxHeight = 116,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        });

        var inputGrid = new Grid { Margin = new Thickness(0, 0, 0, 7) };
        _msgInput = new TextBox
        {
            FontFamily = UiTheme.BodyFont,
            FontSize = 13.8,
            Foreground = UiTheme.InkPrimary,
            CaretBrush = UiTheme.InkPrimary,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 40,
            MaxHeight = 140,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        _msgPlaceholder = new TextBlock
        {
            Text = "发消息，拖入文件或 @ AI",
            FontFamily = UiTheme.BodyFont,
            FontSize = 13.8,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = UiTheme.InkMuted,
            IsHitTestVisible = false,
            Margin = new Thickness(3, 2, 0, 0),
        };
        _msgInput.TextChanged += (_, _) =>
        {
            _draft.Text = _msgInput.Text;
            _msgPlaceholder.Visibility = string.IsNullOrEmpty(_msgInput.Text) ? Visibility.Visible : Visibility.Collapsed;
            UpdateSendEnabled();
        };
        _msgInput.PreviewKeyDown += async (_, e) =>
        {
            if (e.Key == Key.V && Keyboard.Modifiers == ModifierKeys.Control)
            {
                if (Clipboard.ContainsImage())
                {
                    e.Handled = true;
                    StageClipboardImage();
                    return;
                }
                if (Clipboard.ContainsFileDropList())
                {
                    var dropped = Clipboard.GetFileDropList();
                    if (dropped.Count > 0)
                    {
                        e.Handled = true;
                        var paths = new List<string>();
                        foreach (string? p in dropped)
                            if (!string.IsNullOrWhiteSpace(p)) paths.Add(p);
                        StageFilePaths(paths);
                        return;
                    }
                }
            }
            if (e.Key == Key.Enter && !Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) && !Keyboard.Modifiers.HasFlag(ModifierKeys.Alt))
            {
                e.Handled = true;
                if (!e.IsRepeat) await SendCurrentAsync();
            }
        };
        inputGrid.Children.Add(_msgPlaceholder);
        inputGrid.Children.Add(_msgInput);
        compStack.Children.Add(inputGrid);
        UiMotion.AttachComposerFocusGlow(_composerCard, _msgInput, _composerShadow);

        var toolsDock = new DockPanel();

        // 右侧主发送圆钮
        _sendBtn = UiTheme.CreatePillButton("", primary: true);
        _sendBtn.Content = UiTheme.CreateVectorIcon("send", UiTheme.PrimaryBtnFg, 14);
        _sendBtn.Width = 31;
        _sendBtn.Height = 31;
        _sendBtn.Padding = new Thickness(0);
        _sendBtn.IsEnabled = false;
        _sendBtn.ToolTip = "发送消息与媒体（Enter，Shift+Enter 换行）";
        _sendBtn.Click += async (_, _) => await SendCurrentAsync();
        DockPanel.SetDock(_sendBtn, Dock.Right);
        toolsDock.Children.Add(_sendBtn);

        // 左侧工具行：＋ 传图/视频/文件 | @ 呼唤 AI | 仅人类可见
        var leftTools = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

        _attachBtn = UiTheme.CreatePillButton("", quiet: true);
        _attachBtn.Content = UiTheme.CreateVectorIcon("plus", UiTheme.InkSecondary, 14);
        _attachBtn.Width = 30;
        _attachBtn.Height = 30;
        _attachBtn.Padding = new Thickness(0);
        _attachBtn.Margin = new Thickness(0, 0, 4, 0);
        _attachBtn.ToolTip = "添加图片、视频或文件（可拖入或按 Ctrl+V 粘贴）";
        _attachBtn.Click += (_, _) => PickMediaFiles();

        _mentionBtn = UiTheme.CreatePillButton("", quiet: true);
        _mentionBtn.Content = UiTheme.CreateIconText("sparkles", "@ AI", UiTheme.InkSecondary, UiTheme.InkSecondary, 12, 11.6);
        _mentionBtn.Padding = new Thickness(9, 4.5, 9, 4.5);
        _mentionBtn.Margin = new Thickness(0, 0, 4, 0);
        _mentionBtn.ToolTip = "插入群内可用的本机或远端好友 AI";

        _humanOnlyBtn = UiTheme.CreatePillButton("", quiet: true);
        _humanOnlyBtn.Padding = new Thickness(9, 4.5, 9, 4.5);
        _humanOnlyBtn.ToolTip = "开启后，消息和附件只发给群成员，不加入 AI 上下文";
        _humanOnlyBtn.Click += (_, _) =>
        {
            _draft.HumanOnly = !_draft.HumanOnly;
            RefreshHumanOnlyVisual();
        };
        RefreshHumanOnlyVisual();

        leftTools.Children.Add(_attachBtn);
        leftTools.Children.Add(_mentionBtn);
        leftTools.Children.Add(_humanOnlyBtn);
        toolsDock.Children.Add(leftTools);
        compStack.Children.Add(toolsDock);

        _composerCard.Child = compStack;
        composeOuter.Children.Add(_composerCard);
        Grid.SetRow(composeOuter, 3);
        leftGrid.Children.Add(composeOuter);

        Grid.SetColumn(leftGrid, 0);
        Children.Add(leftGrid);

        // ==================== 5. 可折叠右侧抽屉（在线成员 · 可调用 AI · 已信任设备） ====================
        _selfFingerprintText = new TextBlock
        {
            Text = "指纹加载中…",
            FontFamily = UiTheme.MonoFont,
            FontSize = 11.2,
            Foreground = UiTheme.InkSecondary,
            Cursor = Cursors.Hand,
            ToolTip = "点击复制本机设备指纹",
        };
        _selfFingerprintText.MouseLeftButtonUp += (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(_selfFingerprintText.Text))
            {
                Clipboard.SetText(_selfFingerprintText.Text);
                _notify("已复制本机设备指纹。", "success");
            }
        };
        _peersListStack = new StackPanel();
        _trustedListStack = new StackPanel();

        var drawerStack = new StackPanel { Margin = new Thickness(14, 14, 14, 16) };
        var drawerHead = new DockPanel { Margin = new Thickness(0, 0, 0, 14) };
        var closeDrawerBtn = UiTheme.CreatePillButton("×", quiet: true);
        closeDrawerBtn.Padding = new Thickness(7, 2, 7, 2);
        closeDrawerBtn.Click += (_, _) => ToggleRightDrawer(force: false);
        DockPanel.SetDock(closeDrawerBtn, Dock.Right);
        drawerHead.Children.Add(closeDrawerBtn);
        drawerHead.Children.Add(new TextBlock
        {
            Text = "房间与成员",
            FontSize = 13.6,
            FontWeight = FontWeights.SemiBold,
            Foreground = UiTheme.InkPrimary,
            VerticalAlignment = VerticalAlignment.Center,
        });
        drawerStack.Children.Add(drawerHead);

        drawerStack.Children.Add(BuildSectionLabel("本机设备指纹"));
        var fpBox = new Border
        {
            Background = UiTheme.CardSoft,
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(10, 7, 10, 7),
            Margin = new Thickness(0, 4, 0, 14),
            Child = _selfFingerprintText,
        };
        drawerStack.Children.Add(fpBox);

        drawerStack.Children.Add(BuildSectionLabel("在线成员与可呼唤 AI"));
        _peersListStack.Margin = new Thickness(0, 6, 0, 14);
        drawerStack.Children.Add(_peersListStack);

        drawerStack.Children.Add(BuildSectionLabel("已信任设备（重连免 PIN）"));
        _trustedListStack.Margin = new Thickness(0, 6, 0, 12);
        drawerStack.Children.Add(_trustedListStack);

        var drawerScroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = drawerStack,
        };
        UiMotion.AttachSmoothScroll(drawerScroll);
        _rightDrawerBorder = new Border
        {
            Background = UiTheme.LinenSidebar,
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1, 0, 0, 0),
            Visibility = Visibility.Collapsed,
            Child = drawerScroll,
        };
        Grid.SetColumn(_rightDrawerBorder, 1);
        Children.Add(_rightDrawerBorder);
        SizeChanged += (_, _) => { if (_rightDrawerOpen) ArrangeDrawer(); };

        // ==================== 6. 构建 3 枚优雅顶部浮层（零杂乱主画布） ====================
        (_pairPopup, _pairPopupCard, _pinDigitsText, _pinCountdownText, _ticketPreviewText, _joinTicketInput, _joinPinInput, _nickInput, _pairFeedbackText) = BuildPairingPopup();
        (_sandboxPopup, _sandboxPopupCard, _sbxDot, _sbxModeTitle, _sbxModeDesc, _cliWhitelistStack, _proxyInput, _dockerImgInput, _maxFileMbInput, _remoteArgsCliCombo, _remoteArgsInput) = BuildSandboxPopup();

        _pairBtn.Click += (_, _) =>
        {
            _sandboxPopup.IsOpen = false;
            _pairPopup.IsOpen = !_pairPopup.IsOpen;
        };
        _sandboxBtn.Click += (_, _) =>
        {
            _pairPopup.IsOpen = false;
            _sandboxPopup.IsOpen = !_sandboxPopup.IsOpen;
        };

        _mentionList = new StackPanel();
        _mentionPopup = new Popup
        {
            Placement = PlacementMode.Top,
            PlacementTarget = _mentionBtn,
            AllowsTransparency = true,
            StaysOpen = false,
            Child = WrapPopupCard(_mentionList, width: 280),
        };
        _mentionBtn.Click += (_, _) =>
        {
            RebuildMentionList();
            _mentionPopup.IsOpen = !_mentionPopup.IsOpen;
        };

        // ==================== 7. 拖放与主题切换绑定 ====================
        DragEnter += OnDragEnterOver;
        DragOver += OnDragEnterOver;
        DragLeave += (_, _) => _dropOverlay.Visibility = Visibility.Collapsed;
        Drop += OnStageDrop;

        _pinTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _pinTimer.Tick += (_, _) => SyncPinCountdown();
        _pairPopup.Opened += (_, _) => SyncPinCountdown();
        _pairPopup.Closed += (_, _) => _pinTimer.Stop();
        foreach (var popup in new[] { _pairPopup, _sandboxPopup, _mentionPopup })
        {
            popup.Child.PreviewKeyDown += (_, e) =>
            {
                if (e.Key != Key.Escape || Keyboard.FocusedElement is ComboBox { IsDropDownOpen: true }) return;
                e.Handled = true;
                popup.IsOpen = false;
                if (_isActive) _msgInput.Focus();
            };
        }
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            if (_mentionPopup.IsOpen) _mentionPopup.IsOpen = false;
            else if (_sandboxPopup.IsOpen) _sandboxPopup.IsOpen = false;
            else if (_pairPopup.IsOpen) _pairPopup.IsOpen = false;
            else if (_rightDrawerOpen) ToggleRightDrawer(false);
            else return;
            e.Handled = true;
            if (_isActive) _msgInput.Focus();
        };

        UiTheme.ThemeChanged += OnThemeChanged;
        Unloaded += (_, _) =>
        {
            // 注意：切换普通对话时不关闭后台连接，仅在宿主窗口真正关闭时由 Dispose() 清理
        };
    }

    /// <summary>进入 P2P 舞台时按需启动 SSE 与状态拉取。</summary>
    public async Task ActivateAsync()
    {
        _isActive = true;
        if (!_started)
        {
            _started = true;
            await RefreshStatusAsync(refreshDocker: false);
            StartSseLoop();
        }
        else
        {
            await RefreshStatusAsync(refreshDocker: false);
        }
        if (_isActive && IsVisible && !_pairPopup.IsOpen && !_sandboxPopup.IsOpen && !IsKeyboardFocusWithin)
            _msgInput.Focus();
    }

    public void Deactivate()
    {
        _isActive = false;
        _pairPopup.IsOpen = false;
        _sandboxPopup.IsOpen = false;
        _mentionPopup.IsOpen = false;
    }

    public void DisposeResources()
    {
        UiTheme.ThemeChanged -= OnThemeChanged;
        _pinTimer.Stop();
        try { _sseCts?.Cancel(); } catch { }
        _sseCts?.Dispose();
    }

    private void OnThemeChanged(bool isLight)
    {
        Dispatcher.Invoke(() =>
        {
            _composerShadow.Opacity = isLight ? 0.08 : 0.28;
            _composerShadow.Color = isLight ? Color.FromRgb(0x17, 0x17, 0x17) : Color.FromRgb(0, 0, 0);
            RefreshHumanOnlyVisual();
        });
    }

    private static TextBlock BuildSectionLabel(string text) => new()
    {
        Text = text,
        FontFamily = UiTheme.BodyFont,
        FontSize = 11.2,
        FontWeight = FontWeights.SemiBold,
        Foreground = UiTheme.InkMuted,
    };

    private static Border WrapPopupCard(UIElement child, double width)
    {
        return new Border
        {
            Width = width,
            Background = UiTheme.PopupBg,
            BorderBrush = UiTheme.PopupBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(14, 12, 14, 12),
            Margin = new Thickness(10),
            Effect = new DropShadowEffect
            {
                BlurRadius = 24,
                ShadowDepth = 6,
                Opacity = UiTheme.IsLightTheme ? 0.12 : 0.42,
                Color = Colors.Black,
            },
            Child = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                MaxHeight = Math.Clamp(SystemParameters.WorkArea.Height - 135, 220, 580),
                Content = child,
            },
        };
    }

    // ==================== 配对与 6 位 PIN 浮层 ====================
    private (Popup, Border, TextBlock, TextBlock, TextBlock, TextBox, TextBox, TextBox, TextBlock) BuildPairingPopup()
    {
        var stack = new StackPanel();
        stack.Children.Add(new TextBlock
        {
            Text = "邀请好友",
            FontSize = 13.6,
            FontWeight = FontWeights.SemiBold,
            Foreground = UiTheme.InkPrimary,
            Margin = new Thickness(0, 0, 0, 2),
        });
        stack.Children.Add(new TextBlock
        {
            Text = "请分开发送匹配码和 6 位 PIN。好友加入前，需要你确认。",
            FontSize = 11.2,
            Foreground = UiTheme.InkMuted,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 10),
        });

        // 6 位一次性 PIN 卡片
        var pinDigits = new TextBlock
        {
            Text = "— — —  — — —",
            FontFamily = UiTheme.MonoFont,
            FontSize = 21,
            FontWeight = FontWeights.Bold,
            Foreground = UiTheme.InkPrimary,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var pinCountdown = new TextBlock
        {
            Text = "未签发",
            FontSize = 10.8,
            Foreground = UiTheme.InkMuted,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0),
        };
        var refreshPinBtn = UiTheme.CreatePillButton("刷新 PIN", quiet: true);
        refreshPinBtn.Padding = new Thickness(8, 3, 8, 3);
        refreshPinBtn.FontSize = 11;
        refreshPinBtn.Click += async (_, _) => await RefreshPinAsync();

        var pinDock = new DockPanel();
        DockPanel.SetDock(refreshPinBtn, Dock.Right);
        pinDock.Children.Add(refreshPinBtn);
        var pinLeft = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        pinLeft.Children.Add(pinDigits);
        pinLeft.Children.Add(pinCountdown);
        pinDock.Children.Add(pinLeft);

        var pinCard = new Border
        {
            Background = UiTheme.CardSoft,
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(11, 8, 9, 8),
            Margin = new Thickness(0, 0, 0, 8),
            Child = pinDock,
        };
        stack.Children.Add(pinCard);

        var ticketPreview = new TextBlock
        {
            Text = "尚未生成房间匹配码",
            FontFamily = UiTheme.MonoFont,
            FontSize = 10.8,
            Foreground = UiTheme.InkMuted,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(2, 0, 2, 7),
        };
        stack.Children.Add(ticketPreview);

        var hostBtns = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        var createCopyBtn = UiTheme.CreatePillButton("生成并复制匹配码", primary: true);
        createCopyBtn.Padding = new Thickness(12, 6, 12, 6);
        createCopyBtn.Click += async (_, _) => await CreateTicketAsync(resetRoom: false, openPopover: false);

        var newRoomBtn = UiTheme.CreatePillButton("新建房间", quiet: true);
        newRoomBtn.Padding = new Thickness(9, 6, 9, 6);
        newRoomBtn.Margin = new Thickness(6, 0, 0, 0);
        newRoomBtn.Click += async (_, _) => await CreateTicketAsync(resetRoom: true, openPopover: false);
        DockPanel.SetDock(newRoomBtn, Dock.Right);
        hostBtns.Children.Add(newRoomBtn);
        hostBtns.Children.Add(createCopyBtn);
        stack.Children.Add(hostBtns);

        stack.Children.Add(new Border { Height = 1, Background = UiTheme.LineBorder, Margin = new Thickness(0, 0, 0, 10) });
        stack.Children.Add(BuildSectionLabel("加入好友的加密房间"));

        var joinTicket = UiTheme.CreateInputBox("粘贴 starbot-p2p:... 匹配码");
        joinTicket.Margin = new Thickness(0, 6, 0, 6);
        stack.Children.Add(joinTicket);

        var joinRow = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var joinBtn = UiTheme.CreatePillButton("验证并加入", primary: true);
        joinBtn.Padding = new Thickness(12, 6, 12, 6);
        joinBtn.Margin = new Thickness(6, 0, 0, 0);
        joinBtn.Click += async (_, _) => await JoinRoomAsync();
        DockPanel.SetDock(joinBtn, Dock.Right);
        joinRow.Children.Add(joinBtn);

        var joinPin = UiTheme.CreateInputBox("6 位 PIN（已信任设备可留空）");
        joinTicket.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || Keyboard.Modifiers != ModifierKeys.None) return;
            e.Handled = true;
            if (!e.IsRepeat) joinPin.Focus();
        };
        joinPin.PreviewKeyDown += async (_, e) =>
        {
            if (e.Key != Key.Enter || Keyboard.Modifiers != ModifierKeys.None) return;
            e.Handled = true;
            if (!e.IsRepeat) await JoinRoomAsync();
        };
        joinRow.Children.Add(joinPin);
        stack.Children.Add(joinRow);

        var feedback = new TextBlock
        {
            Text = "",
            FontSize = 11.2,
            Foreground = UiTheme.InkSecondary,
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed,
            Margin = new Thickness(0, 0, 0, 8),
        };
        stack.Children.Add(feedback);

        stack.Children.Add(new Border { Height = 1, Background = UiTheme.LineBorder, Margin = new Thickness(0, 2, 0, 10) });

        // 昵称 + 快捷收口操作
        var nickDock = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var saveNickBtn = UiTheme.CreatePillButton("改昵称");
        saveNickBtn.Padding = new Thickness(10, 5, 10, 5);
        saveNickBtn.Margin = new Thickness(6, 0, 0, 0);
        saveNickBtn.Click += async (_, _) => await SaveNicknameAsync();
        DockPanel.SetDock(saveNickBtn, Dock.Right);
        nickDock.Children.Add(saveNickBtn);
        var nickInput = UiTheme.CreateInputBox("本机群聊昵称");
        nickDock.Children.Add(nickInput);
        stack.Children.Add(nickDock);

        var footRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var clearBtn = UiTheme.CreatePillButton("清屏", quiet: true);
        clearBtn.Padding = new Thickness(9, 4, 9, 4);
        clearBtn.FontSize = 11.2;
        clearBtn.Click += async (_, _) =>
        {
            if (_changingRoom || _sending != null) return;
            long room = _roomRevision;
            clearBtn.IsEnabled = false;
            try
            {
                await _engine.PostAsync("/api/p2p/clear", new JsonObject());
                if (room != _roomRevision) return;
                ClearMessagesUi();
                _pairPopup.IsOpen = false;
            }
            catch (Exception ex) { ShowPairFeedback(ex.Message, isError: true); }
            finally { clearBtn.IsEnabled = true; }
        };
        var leaveBtn = UiTheme.CreatePillButton("离开房间", danger: true);
        leaveBtn.Padding = new Thickness(9, 4, 9, 4);
        leaveBtn.FontSize = 11.2;
        leaveBtn.Margin = new Thickness(6, 0, 0, 0);
        leaveBtn.Click += async (_, _) =>
        {
            try
            {
                await PostRoomChangeAsync("/api/p2p/leave", new JsonObject());
                ClearMessagesUi();
                _pairPopup.IsOpen = false;
                await RefreshStatusAsync(refreshDocker: false);
                _notify("已安全断开当前 P2P 加密房间。", "info");
            }
            catch (Exception ex)
            {
                ShowPairFeedback(ex.Message, isError: true);
            }
        };
        footRow.Children.Add(clearBtn);
        footRow.Children.Add(leaveBtn);
        stack.Children.Add(footRow);

        var card = WrapPopupCard(stack, width: 356);
        var pop = new Popup
        {
            Placement = PlacementMode.Bottom,
            PlacementTarget = _pairBtn,
            AllowsTransparency = true,
            StaysOpen = false,
            Child = card,
        };
        _roomActions = new Control[] { createCopyBtn, newRoomBtn, refreshPinBtn, leaveBtn, joinBtn, clearBtn, joinTicket, joinPin };
        return (pop, card, pinDigits, pinCountdown, ticketPreview, joinTicket, joinPin, nickInput, feedback);
    }

    // ==================== 沙箱模式与 CLI 共享白名单浮层 ====================
    private (Popup, Border, Ellipse, TextBlock, TextBlock, StackPanel, TextBox, TextBox, TextBox, ComboBox, TextBox) BuildSandboxPopup()
    {
        var stack = new StackPanel();
        stack.Children.Add(new TextBlock
        {
            Text = "沙箱与共享",
            FontSize = 13.6,
            FontWeight = FontWeights.SemiBold,
            Foreground = UiTheme.InkPrimary,
            Margin = new Thickness(0, 0, 0, 8),
        });

        var sbxDot = new Ellipse { Width = 7, Height = 7, Fill = UiTheme.InkMuted, Margin = new Thickness(0, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center };
        var sbxTitle = new TextBlock { Text = "正在检测沙箱模式…", FontSize = 12.2, FontWeight = FontWeights.SemiBold, Foreground = UiTheme.InkPrimary };
        var sbxHeadRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        sbxHeadRow.Children.Add(sbxDot);
        sbxHeadRow.Children.Add(sbxTitle);

        var sbxDesc = new TextBlock
        {
            Text = "",
            FontSize = 11,
            Foreground = UiTheme.InkMuted,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 7),
        };
        var sbxBtns = new StackPanel { Orientation = Orientation.Horizontal };
        var recheckBtn = UiTheme.CreatePillButton("重检 Docker", quiet: false);
        recheckBtn.Padding = new Thickness(9, 4, 9, 4);
        recheckBtn.FontSize = 11;
        recheckBtn.Click += async (_, _) =>
        {
            await RefreshStatusAsync(refreshDocker: true);
            _notify("已完成宿主机 Docker 沙箱重检。", "info");
        };
        var copyBuildBtn = UiTheme.CreatePillButton("复制镜像构建命令", quiet: true);
        copyBuildBtn.Padding = new Thickness(9, 4, 9, 4);
        copyBuildBtn.FontSize = 11;
        copyBuildBtn.Margin = new Thickness(6, 0, 0, 0);
        copyBuildBtn.Click += (_, _) =>
        {
            Clipboard.SetText("docker build -f Dockerfile.sandbox -t starbot-sandbox:latest .");
            _notify("已复制 Docker 沙箱构建命令，启动 Docker Desktop 后在项目目录执行即可启用完整沙箱。", "success");
        };
        sbxBtns.Children.Add(recheckBtn);
        sbxBtns.Children.Add(copyBuildBtn);

        var sbxInner = new StackPanel();
        sbxInner.Children.Add(sbxHeadRow);
        sbxInner.Children.Add(sbxDesc);
        sbxInner.Children.Add(sbxBtns);
        stack.Children.Add(new Border
        {
            Background = UiTheme.CardSoft,
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(11, 9, 11, 9),
            Margin = new Thickness(0, 0, 0, 12),
            Child = sbxInner,
        });

        stack.Children.Add(BuildSectionLabel("允许好友调用的本机 AI（默认关闭）"));
        stack.Children.Add(new TextBlock
        {
            Text = "只向可信成员开放。Docker 模式可能读写该工具的登录目录，建议使用独立账号。",
            FontSize = 11.4, Foreground = UiTheme.InkSecondary,
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 2),
        });
        var cliStack = new StackPanel { Margin = new Thickness(0, 6, 0, 10) };
        stack.Children.Add(cliStack);

        // 高级配置收纳在极简折叠项内
        var advStack = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
        var proxyInput = UiTheme.CreateInputBox("代理透传（如 http://host.docker.internal:7890）");
        proxyInput.Margin = new Thickness(0, 0, 0, 6);
        var dockerImgInput = UiTheme.CreateInputBox("Docker 镜像（默认 starbot-sandbox:latest）");
        dockerImgInput.Margin = new Thickness(0, 0, 0, 6);
        var maxMbInput = UiTheme.CreateInputBox("单文件传输上限 MB（默认 100，最大 200）");
        maxMbInput.Margin = new Thickness(0, 0, 0, 6);

        var rargsCliCombo = new ComboBox { Margin = new Thickness(0, 0, 0, 5), Padding = new Thickness(8, 4, 8, 4) };
        foreach (string cid in new[] { "gemini", "claude", "codex", "dsh" })
            rargsCliCombo.Items.Add(new ComboBoxItem { Content = cid, Tag = cid });
        rargsCliCombo.SelectedIndex = 0;
        var rargsInput = UiTheme.CreateInputBox("只读 remoteArgs 覆盖参数");
        rargsInput.Margin = new Thickness(0, 0, 0, 8);
        rargsCliCombo.SelectionChanged += (_, _) =>
        {
            if (rargsCliCombo.SelectedItem is ComboBoxItem { Tag: string cid })
                rargsInput.Text = _remoteArgsDraft.TryGetValue(cid, out var v) ? v : "";
        };
        rargsInput.TextChanged += (_, _) =>
        {
            if (rargsCliCombo.SelectedItem is ComboBoxItem { Tag: string cid })
                _remoteArgsDraft[cid] = rargsInput.Text;
        };

        var saveAdvBtn = UiTheme.CreatePillButton("保存高级沙箱参数", primary: true);
        saveAdvBtn.Padding = new Thickness(11, 5, 11, 5);
        saveAdvBtn.HorizontalAlignment = HorizontalAlignment.Right;
        saveAdvBtn.Click += async (_, _) => await SaveSandboxAdvancedAsync();

        advStack.Children.Add(proxyInput);
        advStack.Children.Add(dockerImgInput);
        advStack.Children.Add(maxMbInput);
        advStack.Children.Add(rargsCliCombo);
        advStack.Children.Add(rargsInput);
        advStack.Children.Add(saveAdvBtn);

        var advExp = new Expander
        {
            Header = new TextBlock { Text = "高级沙箱与代理配置", FontSize = 11.4, Foreground = UiTheme.InkSecondary },
            IsExpanded = false,
            Foreground = UiTheme.InkSecondary,
            Content = advStack,
        };
        stack.Children.Add(advExp);

        var card = WrapPopupCard(stack, width: 368);
        var pop = new Popup
        {
            Placement = PlacementMode.Bottom,
            PlacementTarget = _sandboxBtn,
            AllowsTransparency = true,
            StaysOpen = false,
            Child = card,
        };
        return (pop, card, sbxDot, sbxTitle, sbxDesc, cliStack, proxyInput, dockerImgInput, maxMbInput, rargsCliCombo, rargsInput);
    }

    private void OpenPairingPopover(bool focusJoin = false)
    {
        _sandboxPopup.IsOpen = false;
        _pairPopup.IsOpen = true;
        if (focusJoin)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Input, () => _joinTicketInput.Focus());
        }
    }

    private void ToggleRightDrawer(bool? force = null)
    {
        bool next = force ?? !_rightDrawerOpen;
        if (_rightDrawerOpen == next) return;
        _rightDrawerOpen = next;
        _rightDrawerBorder.Visibility = _rightDrawerOpen ? Visibility.Visible : Visibility.Collapsed;
        ArrangeDrawer();
        _membersBtn.Background = next ? UiTheme.CardHover : Brushes.Transparent;
        if (next && UiMotion.Enabled) UiMotion.SlideFadeIn(_rightDrawerBorder, 0, 9, 145);
    }

    private void ArrangeDrawer()
    {
        // Reserve chat space without forcing the whole grid wider than a shrinking window.
        double free = ActualWidth - 420;
        bool overlay = free < 200;
        _rightDrawerCol.Width = new GridLength(_rightDrawerOpen && !overlay ? Math.Min(free, 264) : 0);
        Grid.SetColumn(_rightDrawerBorder, overlay ? 0 : 1);
        _rightDrawerBorder.HorizontalAlignment = overlay ? HorizontalAlignment.Right : HorizontalAlignment.Stretch;
        _rightDrawerBorder.Width = overlay ? 252 : double.NaN;
    }

    // ==================== SSE 实时事件流 ====================
    private void StartSseLoop()
    {
        _sseCts?.Cancel();
        _sseCts = new CancellationTokenSource();
        var ct = _sseCts.Token;
        _ = Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    await _engine.StreamSseAsync("/api/p2p/events", (evt) =>
                    {
                        try
                        {
                            Dispatcher.Invoke(() => HandleSseEvent(evt));
                        }
                        catch { }
                    }, ct);
                }
                catch (OperationCanceledException) { return; }
                catch
                {
                    try { await Task.Delay(1800, ct); } catch { return; }
                }
            }
        }, ct);
    }

    private void HandleSseEvent(JsonObject evt)
    {
        string type = evt["type"]?.GetValue<string>() ?? "";
        var data = evt["data"] as JsonObject;
        if (data == null) return;
        long? version = RoomVersion(evt);
        if (version < _roomVersion) return;
        if (type != "status" && (version > _roomVersion ||
            (evt["room_id"]?.GetValue<string>() is string sourceRoom && sourceRoom != _roomId))) return;

        switch (type)
        {
            case "status":
                // Older engines do not version SSE events. Confirm room changes against the current state.
                var announcedVersion = RoomVersion(data) ?? version;
                if (announcedVersion < _roomVersion) return;
                if (data["room_id"]?.GetValue<string>() is string room && room != _roomId &&
                    (announcedVersion == null || announcedVersion == _roomVersion))
                {
                    _ = RefreshStatusAsync(refreshDocker: false);
                    return;
                }
                ApplyStatusSnapshot(data);
                break;
            case "peers":
                if (data["peers"] is JsonArray peers) RenderPeers(peers);
                if (data["available_ais"] is JsonArray ais) _availableAis = ais;
                UpdateHeaderSummary();
                break;
            case "message":
                AppendOrUpdateMessage(data, scrollToEnd: true);
                break;
            case "ai_chunk":
                UpdateStreamingMessage(
                    data["messageId"]?.GetValue<string>() ?? "",
                    data["content"]?.GetValue<string>() ?? "",
                    status: "streaming");
                break;
            case "ai_done":
                UpdateStreamingMessage(
                    data["messageId"]?.GetValue<string>() ?? "",
                    data["content"]?.GetValue<string>() ?? "",
                    status: "done");
                break;
            case "ai_error":
                UpdateStreamingMessage(
                    data["messageId"]?.GetValue<string>() ?? "",
                    data["content"]?.GetValue<string>() ?? "",
                    status: "error");
                break;
            case "file_progress":
                UpdateTransferProgress(data);
                break;
            case "approval_request":
                RenderPendingApprovals(new JsonArray { JsonNode.Parse(data.ToJsonString())! });
                if (_isActive)
                    _notify($"新设备「{data["nickname"]?.GetValue<string>()}」已通过 PIN 验证，请在顶部确认放行。", "info");
                break;
            case "cleared":
                ClearMessagesUi();
                break;
            case "approval_resolved":
                _ = RefreshStatusAsync(refreshDocker: false);
                break;
        }
    }

    // ==================== 状态同步 ====================
    private static long? RoomVersion(JsonObject source) =>
        long.TryParse(source["room_version"]?.ToString(), NumberStyles.None, CultureInfo.InvariantCulture,
            out var version) ? version : null;

    public async Task RefreshStatusAsync(bool refreshDocker)
    {
        try
        {
            string url = refreshDocker ? "/api/p2p/status?refresh_docker=1" : "/api/p2p/status";
            long revision = _roomRevision;
            long messagesAtRequest = _messageRevision;
            string roomId = _roomId;
            var st = await _engine.GetAsync(url);
            if (revision != _roomRevision || roomId != _roomId) return;
            // A message, stream update or clear may have arrived after this snapshot was taken.
            if (messagesAtRequest != _messageRevision && (st["room_id"]?.GetValue<string>() ?? roomId) == roomId
                && !(RoomVersion(st) > _roomVersion))
                st.Remove("messages");
            ApplyStatusSnapshot(st);
        }
        catch (Exception ex)
        {
            _statusSubText.Text = "连接暂不可用";
            _statusSubText.ToolTip = ex.Message;
            _heroSandboxHint.Text = "连接暂不可用，请稍后重试";
            _heroSandboxHint.Visibility = Visibility.Visible;
        }
    }

    private void ApplyStatusSnapshot(JsonObject st)
    {
        if (st["room_id"]?.GetValue<string>() is string roomId) SelectDraftRoom(roomId, RoomVersion(st));
        _selfNodeId = st["node_id"]?.GetValue<string>() ?? "";
        string roomName = st["room_name"]?.GetValue<string>() ?? "P2P 加密群聊";
        _roomTitleText.Text = string.IsNullOrWhiteSpace(roomName) ? "P2P 加密群聊" : roomName;
        _roomTitleText.ToolTip = _roomTitleText.Text;
        _selfFingerprintText.Text = st["fingerprint"]?.GetValue<string>() ?? "尚未启动";

        _currentTicket = st["current_ticket"]?.GetValue<string>() ?? "";
        _ticketPreviewText.Text = string.IsNullOrEmpty(_currentTicket)
            ? "尚未生成房间匹配码"
            : (_currentTicket.Length > 44 ? _currentTicket[..44] + "…" : _currentTicket);

        string pin = st["pairing_pin"]?.GetValue<string>() ?? "";
        _pinExpiresAtMs = st["pin_expires_at"]?.GetValue<long>() ?? 0;
        _pinUsed = st["pin_used"]?.GetValue<bool>() ?? false;
        _pinDigitsText.Text = pin.Length == 6
            ? $"{pin[0]} {pin[1]} {pin[2]}   {pin[3]} {pin[4]} {pin[5]}"
            : "— — —  — — —";
        SyncPinCountdown();

        if (st["config"] is JsonObject cfg)
        {
            _selfNickname = cfg["nickname"]?.GetValue<string>() ?? "我";
            if (!_nickInput.IsKeyboardFocused) _nickInput.Text = _selfNickname;
            if (!_proxyInput.IsKeyboardFocused) _proxyInput.Text = cfg["sandbox_proxy_url"]?.GetValue<string>() ?? "";
            if (!_dockerImgInput.IsKeyboardFocused) _dockerImgInput.Text = cfg["docker_image"]?.GetValue<string>() ?? "starbot-sandbox:latest";
            if (!_maxFileMbInput.IsKeyboardFocused) _maxFileMbInput.Text = (cfg["max_file_mb"]?.GetValue<int>() ?? 100).ToString(CultureInfo.InvariantCulture);
            if (cfg["remote_args"] is JsonObject ra)
            {
                foreach (var kv in ra)
                    _remoteArgsDraft[kv.Key] = kv.Value?.GetValue<string>() ?? "";
                if (_remoteArgsCliCombo.SelectedItem is ComboBoxItem { Tag: string curCid } && !_remoteArgsInput.IsKeyboardFocused)
                    _remoteArgsInput.Text = _remoteArgsDraft.TryGetValue(curCid, out var rv) ? rv : "";
            }
        }

        // 双模式沙箱状态
        if (st["sandbox"] is JsonObject sbx)
        {
            _activeSandboxMode = sbx["active_mode"]?.GetValue<string>() ?? "lightweight";
            bool isDocker = _activeSandboxMode == "docker";
            string reason = sbx["reason"]?.GetValue<string>() ?? "";
            string dockerVer = sbx["docker_version"]?.GetValue<string>() ?? "";
            _sbxDot.Fill = isDocker ? UiTheme.Emerald : UiTheme.AmberText;
            _sbxModeTitle.Text = isDocker
                ? $"Docker 沙箱已启用 ({dockerVer})"
                : "轻量沙箱";
            _sbxModeDesc.Text = isDocker
                ? "远端任务在临时容器中运行，生成的文件会发到群里。"
                : (string.IsNullOrWhiteSpace(reason) ? "未检测到可用的 Docker 镜像，使用轻量模式。" : reason);
        }

        if (st["clis"] is JsonArray clis) RenderCliWhitelist(clis);
        if (st["peers"] is JsonArray peers) RenderPeers(peers);
        if (st["trusted_peers"] is JsonArray trusted) RenderTrustedPeers(trusted);
        if (st["available_ais"] is JsonArray ais) _availableAis = ais;
        if (st["pending_approvals"] is JsonArray pending) RenderPendingApprovals(pending);

        if (st["messages"] is JsonArray msgs)
        {
            if (msgs.Count == 0 && _messagesStack.Children.Count > 0)
            {
                ClearMessagesUi();
            }
            else
            {
                foreach (var node in msgs)
                {
                    if (node is JsonObject m)
                        AppendOrUpdateMessage(m, scrollToEnd: false);
                }
                UpdateEmptyState();
            }
        }
        UpdateHeaderSummary();
    }

    private void UpdateHeaderSummary()
    {
        bool hasRoom = _roomId.Length > 0 || !string.IsNullOrEmpty(_currentTicket) || _onlinePeerCount > 1;
        string sbxTag = _activeSandboxMode == "docker" ? "Docker 沙箱" : "轻量沙箱";
        _statusDot.Fill = _onlinePeerCount > 1 ? UiTheme.Emerald : (hasRoom ? UiTheme.InkPrimary : UiTheme.InkMuted);
        _statusSubText.Text = _onlinePeerCount > 1
            ? $"{_onlinePeerCount} 人在线 · 端到端加密"
            : (hasRoom ? "等待好友加入" : "端到端加密");
        _statusSubText.ToolTip = $"{_statusSubText.Text} · {sbxTag}";
        _emptyTitle.Text = !hasRoom ? "和好友开个群聊" : _onlinePeerCount > 1 ? "发条消息吧" : "邀请好友加入";
        _emptyHint.Text = !hasRoom ? "创建房间邀请好友，或用对方发来的匹配码加入。"
            : _onlinePeerCount > 1 ? PromptHint() : "把匹配码和一次性 PIN 分开发给好友，再确认加入请求。";
        _heroSandboxHint.Visibility = Visibility.Collapsed;
        _inviteButton.Content = UiTheme.CreateIconText("link", hasRoom ? "邀请好友" : "创建房间",
            UiTheme.PrimaryBtnFg, UiTheme.PrimaryBtnFg, 12.5, 12.2, FontWeights.SemiBold);
        _membersBtn.Content = UiTheme.CreateIconText("users", _onlinePeerCount > 1 ? $"成员 ({_onlinePeerCount})" : "成员", UiTheme.InkMuted, UiTheme.InkMuted, 12.2, 11.6);
        ConnectionSummaryChanged?.Invoke(hasRoom, _onlinePeerCount, sbxTag);
    }

    private void SyncPinCountdown()
    {
        _pinTimer.IsEnabled = _pairPopup.IsOpen && !_pinUsed &&
            _pinExpiresAtMs > DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (_pinExpiresAtMs <= 0)
        {
            _pinCountdownText.Text = "未签发";
            return;
        }
        if (_pinUsed)
        {
            _pinCountdownText.Text = "已核销";
            _pinCountdownText.Foreground = UiTheme.InkMuted;
            return;
        }
        long remSec = (_pinExpiresAtMs - DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 999) / 1000;
        if (remSec <= 0)
        {
            _pinCountdownText.Text = "已过期";
            _pinCountdownText.Foreground = UiTheme.DangerText;
        }
        else
        {
            _pinCountdownText.Text = $"{remSec / 60:00}:{remSec % 60:00}";
            _pinCountdownText.Foreground = UiTheme.Emerald;
        }
    }

    // ==================== CLI 白名单、成员与信任设备渲染 ====================
    private void RenderCliWhitelist(JsonArray clis)
    {
        _suppressCliCheckEvents = true;
        _cliWhitelistStack.Children.Clear();
        foreach (var node in clis)
        {
            if (node is not JsonObject c) continue;
            string cid = c["id"]?.GetValue<string>() ?? "";
            string name = c["name"]?.GetValue<string>() ?? cid;
            bool installed = c["installed"]?.GetValue<bool>() ?? false;
            bool shared = c["shared"]?.GetValue<bool>() ?? false;

            var cb = new CheckBox
            {
                IsChecked = shared,
                IsEnabled = installed || shared,
                Tag = cid,
                VerticalAlignment = VerticalAlignment.Center,
                Content = new StackPanel
                {
                    Margin = new Thickness(4, 0, 0, 0),
                    Children =
                    {
                        new TextBlock
                        {
                            Text = installed ? name : $"{name}（本机未安装）",
                            FontSize = 12,
                            FontWeight = FontWeights.Medium,
                            Foreground = installed ? UiTheme.InkPrimary : UiTheme.InkMuted,
                        },
                    },
                },
            };
            cb.Checked += async (_, _) => { if (!_suppressCliCheckEvents) await SaveWhitelistAsync(); };
            cb.Unchecked += async (_, _) => { if (!_suppressCliCheckEvents) await SaveWhitelistAsync(); };
            var row = new Border
            {
                Background = UiTheme.CardSoft,
                BorderBrush = UiTheme.LineBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(10, 7, 10, 7),
                Margin = new Thickness(0, 0, 0, 5),
                Child = cb,
            };
            _cliWhitelistStack.Children.Add(row);
        }
        _suppressCliCheckEvents = false;
    }

    private void RenderPeers(JsonArray peers)
    {
        _peersListStack.Children.Clear();
        int onlineCount = 0;
        foreach (var node in peers)
        {
            if (node is not JsonObject p) continue;
            bool online = p["online"]?.GetValue<bool>() ?? false;
            if (online) onlineCount++;
            bool isSelf = p["is_self"]?.GetValue<bool>() ?? false;
            string nick = p["nickname"]?.GetValue<string>() ?? "节点";
            string fp = p["fingerprint"]?.GetValue<string>() ?? "";
            string sbxMode = p["sandbox_mode"]?.GetValue<string>() ?? "lightweight";
            int? rtt = p["rtt_ms"]?.GetValue<int?>();

            var cardStack = new StackPanel();
            var head = new DockPanel();
            var dot = new Ellipse
            {
                Width = 6,
                Height = 6,
                Fill = online ? UiTheme.Emerald : UiTheme.InkMuted,
                Margin = new Thickness(0, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            DockPanel.SetDock(dot, Dock.Left);
            head.Children.Add(dot);

            if (!isSelf && rtt.HasValue && rtt.Value > 0)
            {
                var rttTb = new TextBlock
                {
                    Text = $"{rtt.Value}ms",
                    FontFamily = UiTheme.MonoFont,
                    FontSize = 10.4,
                    Foreground = UiTheme.InkMuted,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                DockPanel.SetDock(rttTb, Dock.Right);
                head.Children.Add(rttTb);
            }

            head.Children.Add(new TextBlock
            {
                Text = isSelf ? $"{nick}（本机）" : nick,
                FontSize = 12.2,
                FontWeight = FontWeights.SemiBold,
                Foreground = UiTheme.InkPrimary,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            cardStack.Children.Add(head);

            cardStack.Children.Add(new TextBlock
            {
                Text = $"{(sbxMode == "docker" ? "Docker 沙箱" : "轻量沙箱")}" + (string.IsNullOrEmpty(fp) ? "" : $" · {fp[..Math.Min(9, fp.Length)]}"),
                FontSize = 10.4,
                Foreground = UiTheme.InkMuted,
                Margin = new Thickness(12, 2, 0, 0),
            });

            if (p["shared_clis"] is JsonArray shared && shared.Count > 0)
            {
                var chips = new WrapPanel { Margin = new Thickness(12, 6, 0, 0) };
                foreach (var c in shared)
                {
                    string cid = c?.GetValue<string>() ?? "";
                    if (string.IsNullOrEmpty(cid)) continue;
                    string mention = $"@{nick}/{cid} ";
                    var chip = UiTheme.CreatePillButton($"@{cid}", quiet: false);
                    chip.Padding = new Thickness(7, 2, 7, 2);
                    chip.FontSize = 10.6;
                    chip.Margin = new Thickness(0, 0, 4, 4);
                    chip.ToolTip = $"点击在输入框插入 {mention}";
                    chip.Click += (_, _) => InsertMention(mention);
                    chips.Children.Add(chip);
                }
                cardStack.Children.Add(chips);
            }

            _peersListStack.Children.Add(new Border
            {
                Background = UiTheme.CardSoft,
                BorderBrush = UiTheme.LineBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(10, 8, 10, 8),
                Margin = new Thickness(0, 0, 0, 6),
                Child = cardStack,
            });
        }
        _onlinePeerCount = Math.Max(1, onlineCount);
    }

    private void RenderTrustedPeers(JsonArray trusted)
    {
        _trustedListStack.Children.Clear();
        if (trusted.Count == 0)
        {
            _trustedListStack.Children.Add(new TextBlock
            {
                Text = "暂无已信任设备，好友通过 PIN 验证并由您放行后会记录在此。",
                FontSize = 11,
                Foreground = UiTheme.InkMuted,
                TextWrapping = TextWrapping.Wrap,
            });
            return;
        }
        foreach (var node in trusted)
        {
            if (node is not JsonObject tp) continue;
            string nid = tp["node_id"]?.GetValue<string>() ?? "";
            string nick = tp["nickname"]?.GetValue<string>() ?? "设备";
            string fp = tp["fingerprint"]?.GetValue<string>() ?? "";

            var dock = new DockPanel();
            var revokeBtn = UiTheme.CreatePillButton("撤销", danger: true);
            revokeBtn.Padding = new Thickness(7, 2.5, 7, 2.5);
            revokeBtn.FontSize = 10.6;
            revokeBtn.Click += async (_, _) =>
            {
                await _engine.PostAsync("/api/p2p/trusted/revoke", new JsonObject { ["node_id"] = nid });
                await RefreshStatusAsync(refreshDocker: false);
                _notify($"已撤销「{nick}」的信任授权。", "info");
            };
            DockPanel.SetDock(revokeBtn, Dock.Right);
            dock.Children.Add(revokeBtn);

            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            info.Children.Add(new TextBlock { Text = nick, ToolTip = nick, TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 12, FontWeight = FontWeights.Medium, Foreground = UiTheme.InkPrimary });
            info.Children.Add(new TextBlock { Text = fp, ToolTip = fp, TextTrimming = TextTrimming.CharacterEllipsis, FontFamily = UiTheme.MonoFont, FontSize = 10.2, Foreground = UiTheme.InkMuted });
            dock.Children.Add(info);

            _trustedListStack.Children.Add(new Border
            {
                Background = UiTheme.CardSoft,
                BorderBrush = UiTheme.LineBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(9, 7, 9, 7),
                Margin = new Thickness(0, 0, 0, 5),
                Child = dock,
            });
        }
    }

    private void RenderPendingApprovals(JsonArray pending)
    {
        _approvalHost.Children.Clear();
        foreach (var node in pending)
        {
            if (node is not JsonObject pa) continue;
            string aid = pa["approval_id"]?.GetValue<string>() ?? "";
            string nick = pa["nickname"]?.GetValue<string>() ?? "好友设备";
            string fp = pa["fingerprint"]?.GetValue<string>() ?? "";
            if (string.IsNullOrEmpty(aid)) continue;

            var dock = new DockPanel { LastChildFill = true };
            var btns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var allowBtn = UiTheme.CreatePillButton("允许并信任", primary: true);
            allowBtn.Padding = new Thickness(11, 4.5, 11, 4.5);
            allowBtn.FontSize = 11.4;
            allowBtn.Click += async (_, _) => await RespondAsync(true);

            var denyBtn = UiTheme.CreatePillButton("拒绝", danger: true);
            denyBtn.Padding = new Thickness(9, 4.5, 9, 4.5);
            denyBtn.FontSize = 11.4;
            denyBtn.Margin = new Thickness(6, 0, 0, 0);
            denyBtn.Click += async (_, _) => await RespondAsync(false);
            async Task RespondAsync(bool allow)
            {
                if (!btns.IsEnabled) return;
                btns.IsEnabled = false;
                try { await DecideApprovalAsync(aid, allow); }
                finally { btns.IsEnabled = true; }
            }

            btns.Children.Add(allowBtn);
            btns.Children.Add(denyBtn);
            DockPanel.SetDock(btns, Dock.Right);
            dock.Children.Add(btns);

            var left = new DockPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
            left.Children.Add(UiTheme.CreateVectorIcon("shield", UiTheme.InkSecondary, 15));
            var details = new StackPanel { Margin = new Thickness(8, 0, 0, 0) };
            details.Children.Add(new TextBlock
            {
                Text = $"申请加入 · {nick}", ToolTip = nick,
                FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = UiTheme.InkPrimary,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            details.Children.Add(new TextBlock
            {
                Text = $"核对指纹  {fp}", FontSize = 11.5,
                Foreground = UiTheme.InkSecondary, TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 2, 0, 0),
            });
            left.Children.Add(details);
            dock.Children.Add(left);

            _approvalHost.Children.Add(new Border
            {
                Background = UiTheme.CardSoft,
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(12, 8, 10, 8),
                Margin = new Thickness(0, 2, 0, 6),
                Child = dock,
            });
        }
    }

    private async Task DecideApprovalAsync(string approvalId, bool allow)
    {
        try
        {
            await _engine.PostAsync("/api/p2p/approvals/decide", new JsonObject
            {
                ["approval_id"] = approvalId,
                ["allow"] = allow,
            });
            _approvalHost.Children.Clear();
            await RefreshStatusAsync(refreshDocker: false);
            _notify(allow ? "已放行并写入信任设备列表。" : "已拒绝该连接请求。", allow ? "success" : "info");
        }
        catch (Exception ex)
        {
            _notify("审批操作失败：" + ex.Message, "warning");
        }
    }

    // ==================== 业务动作：配对、白名单、传输、发消息 ====================
    private void SelectDraftRoom(string roomId, long? version = null)
    {
        _roomUnconfirmed = false;
        if (roomId == _roomId)
        {
            if (version != null && _roomVersion != null && version != _roomVersion)
            {
                _roomRevision++;
                ClearMessagesUi();
            }
            _roomVersion = version ?? _roomVersion;
            return;
        }
        _roomVersion = version;
        // The engine may create a room before validating a file. Its status can arrive after the error.
        if (_roomId.Length == 0 && _awaitingFirstRoom)
        {
            _roomId = roomId;
            _awaitingFirstRoom = false;
            return;
        }
        if (_draft.Text.Length > 0 || _draft.Files.Count > 0)
            _roomDrafts[_roomId] = _draft;
        _roomId = roomId;
        _roomRevision++;
        _draft = _roomDrafts.Remove(roomId, out var saved) ? saved : new RoomDraft { HumanOnly = _draft.HumanOnly };
        _mentionPopup.IsOpen = false;
        _msgInput.IsUndoEnabled = false;
        _msgInput.Text = _draft.Text;
        _msgInput.CaretIndex = _draft.Text.Length;
        _msgInput.IsUndoEnabled = true;
        RefreshHumanOnlyVisual();
        RefreshSendingState();
        RenderStagedAttachments();
        ClearMessagesUi();
    }

    private async Task<JsonObject> PostRoomChangeAsync(string path, JsonObject body)
    {
        if (_sending != null || _changingRoom)
            throw new InvalidOperationException("请等当前发送或房间切换完成后再操作。");
        _awaitingFirstRoom = _roomId.Length == 0 && path != "/api/p2p/join" && path != "/api/p2p/leave";
        _changingRoom = true;
        RefreshSendingState();
        try
        {
            var response = await _engine.PostAsync(path, body);
            if (response["room_id"]?.GetValue<string>() is string roomId && !(RoomVersion(response) < _roomVersion))
                SelectDraftRoom(roomId, RoomVersion(response));
            return response;
        }
        catch
        {
            // A failed join may already have changed the engine's active room.
            _roomUnconfirmed = true;
            await RefreshStatusAsync(refreshDocker: false);
            throw;
        }
        finally
        {
            _changingRoom = false;
            RefreshSendingState();
        }
    }

    private async Task CreateTicketAsync(bool resetRoom, bool openPopover)
    {
        try
        {
            var res = await PostRoomChangeAsync("/api/p2p/ticket", new JsonObject { ["reset_room"] = resetRoom });
            string tk = res["ticket"]?.GetValue<string>() ?? "";
            bool copied = false;
            if (!string.IsNullOrEmpty(tk))
            {
                try { Clipboard.SetText(tk); copied = true; }
                catch (System.Runtime.InteropServices.ExternalException) { }
            }
            await RefreshStatusAsync(refreshDocker: false);
            if (openPopover && _isActive) OpenPairingPopover(focusJoin: false);
            _notify(copied ? "已复制匹配码。请单独发送配对面板中的 PIN。" : "未能复制匹配码，请在配对面板重试。",
                copied ? "success" : "warning");
        }
        catch (Exception ex)
        {
            _notify("生成匹配码失败：" + ex.Message, "warning");
        }
    }

    private async Task RefreshPinAsync()
    {
        try
        {
            await PostRoomChangeAsync("/api/p2p/pin/refresh", new JsonObject());
            await RefreshStatusAsync(refreshDocker: false);
            _notify("已签发全新 6 位一次性 PIN 码（3 分钟内有效）。", "success");
        }
        catch (Exception ex)
        {
            _notify("刷新 PIN 失败：" + ex.Message, "warning");
        }
    }

    private async Task JoinRoomAsync()
    {
        if (_changingRoom || _sending != null) return;
        string tk = _joinTicketInput.Text.Trim();
        string pin = _joinPinInput.Text.Trim();
        if (string.IsNullOrEmpty(tk))
        {
            _joinTicketInput.Focus();
            ShowPairFeedback("请先粘贴好友发来的匹配码。", isError: true);
            return;
        }
        if (pin.Length > 0 && (pin.Length != 6 || !pin.All(char.IsAsciiDigit)))
        {
            ShowPairFeedback("请输入 6 位数字。已信任的设备可留空。", isError: true);
            _joinPinInput.Focus();
            return;
        }
        ShowPairFeedback("正在连接，等待房主确认…", isError: false);
        try
        {
            await PostRoomChangeAsync("/api/p2p/join", new JsonObject
            {
                ["ticket"] = tk,
                ["pin"] = pin,
            });
            _joinTicketInput.Text = "";
            _joinPinInput.Text = "";
            ShowPairFeedback("", isError: false);
            _pairPopup.IsOpen = false;
            await RefreshStatusAsync(refreshDocker: false);
            _notify("已加入房间", "success");
            if (_isActive && IsVisible && !_sandboxPopup.IsOpen) _msgInput.Focus();
        }
        catch (Exception ex)
        {
            ShowPairFeedback(ex.Message, isError: true);
        }
    }

    private void ShowPairFeedback(string text, bool isError)
    {
        _pairFeedbackText.Text = text;
        _pairFeedbackText.Foreground = isError ? UiTheme.DangerText : UiTheme.InkSecondary;
        _pairFeedbackText.Visibility = string.IsNullOrWhiteSpace(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    private async Task SaveNicknameAsync()
    {
        string nick = _nickInput.Text.Trim();
        if (string.IsNullOrEmpty(nick)) return;
        try
        {
            await _engine.PostAsync("/api/p2p/config", new JsonObject { ["nickname"] = nick });
            await RefreshStatusAsync(refreshDocker: false);
            _notify($"已更新本机昵称为「{nick}」。", "success");
        }
        catch (Exception ex)
        {
            _notify("更新昵称失败：" + ex.Message, "warning");
        }
    }

    private async Task SaveWhitelistAsync()
    {
        var arr = new JsonArray();
        foreach (var child in _cliWhitelistStack.Children)
        {
            if (child is Border { Child: CheckBox cb } && cb.IsChecked == true && cb.Tag is string cid)
                arr.Add(cid);
        }
        try
        {
            await _engine.PostAsync("/api/p2p/config", new JsonObject { ["shared_clis"] = arr });
            await RefreshStatusAsync(refreshDocker: false);
        }
        catch (Exception ex)
        {
            _notify("保存共享白名单失败：" + ex.Message, "warning");
        }
    }

    private async Task SaveSandboxAdvancedAsync()
    {
        var raObj = new JsonObject();
        foreach (var kv in _remoteArgsDraft)
            raObj[kv.Key] = kv.Value;
        var patch = new JsonObject
        {
            ["sandbox_proxy_url"] = _proxyInput.Text.Trim(),
            ["docker_image"] = _dockerImgInput.Text.Trim(),
            ["remote_args"] = raObj,
        };
        if (int.TryParse(_maxFileMbInput.Text.Trim(), out int mb) && mb >= 1 && mb <= 200)
            patch["max_file_mb"] = mb;
        try
        {
            await _engine.PostAsync("/api/p2p/config", patch);
            await RefreshStatusAsync(refreshDocker: true);
            _notify("已保存沙箱与传输参数。", "success");
        }
        catch (Exception ex)
        {
            _notify("保存沙箱参数失败：" + ex.Message, "warning");
        }
    }

    // ==================== 媒体选择、贴图、拖放与发送 ====================
    private void PickMediaFiles()
    {
        var ofd = new OpenFileDialog
        {
            Title = "选择要加密发送的图片、视频或文件（单文件最高 100 MB）",
            Multiselect = true,
            Filter = "图片与视频 (*.png;*.jpg;*.jpeg;*.webp;*.gif;*.mp4;*.mov;*.webm;*.mkv)|*.png;*.jpg;*.jpeg;*.webp;*.gif;*.bmp;*.mp4;*.mov;*.webm;*.mkv;*.avi;*.m4v|所有文件 (*.*)|*.*",
        };
        if (ofd.ShowDialog(_ownerProvider()) == true && ofd.FileNames.Length > 0)
            StageFilePaths(ofd.FileNames);
    }

    private void OnDragEnterOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.Copy;
            _dropOverlay.Visibility = Visibility.Visible;
        }
        else
        {
            e.Effects = DragDropEffects.None;
        }
        e.Handled = true;
    }

    private void OnStageDrop(object sender, DragEventArgs e)
    {
        _dropOverlay.Visibility = Visibility.Collapsed;
        if (e.Data.GetDataPresent(DataFormats.FileDrop) && e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
        {
            StageFilePaths(files);
        }
        e.Handled = true;
    }

    private void StageClipboardImage()
    {
        try
        {
            var src = Clipboard.GetImage();
            if (src == null) return;
            using var ms = new MemoryStream();
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(src));
            enc.Save(ms);
            byte[] raw = ms.ToArray();
            var bmp = DecodeFrozenBitmap(raw);
            string fname = $"截图_{DateTime.Now:HHmmss}.png";
            _stagedItems.Add(new StagedMediaItem
            {
                FileName = fname,
                MimeType = "image/png",
                Kind = "image",
                RawBytes = raw,
                SizeBytes = raw.Length,
                Thumbnail = bmp,
            });
            RenderStagedAttachments();
        }
        catch (Exception ex)
        {
            _notify("读取剪贴板图片失败：" + ex.Message, "warning");
        }
    }

    private void StageFilePaths(IEnumerable<string> paths)
    {
        foreach (string rawPath in paths)
        {
            if (string.IsNullOrWhiteSpace(rawPath) || !File.Exists(rawPath)) continue;
            var fi = new FileInfo(rawPath);
            if (fi.Length <= 0) continue;
            if (fi.Length > 200L * 1024 * 1024)
            {
                _notify($"文件「{fi.Name}」超过 200 MB 硬上限，已跳过。", "warning");
                continue;
            }
            string ext = fi.Extension.ToLowerInvariant();
            string kind = IsImageExt(ext) ? "image" : IsVideoExt(ext) ? "video" : "file";
            BitmapSource? thumb = null;
            if (kind == "image" && fi.Length <= 25 * 1024 * 1024)
            {
                try { thumb = DecodeFrozenBitmap(File.ReadAllBytes(rawPath)); } catch { }
            }
            _stagedItems.Add(new StagedMediaItem
            {
                FilePath = rawPath,
                FileName = fi.Name,
                Kind = kind,
                SizeBytes = fi.Length,
                Thumbnail = thumb,
            });
        }
        RenderStagedAttachments();
    }

    private void RenderStagedAttachments()
    {
        _stagedBar.Children.Clear();
        _stagedBar.Visibility = _stagedItems.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var item in _stagedItems.ToList())
        {
            var captured = item;
            var chipGrid = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            if (item.Kind == "image" && item.Thumbnail != null)
            {
                chipGrid.Children.Add(new Border
                {
                    Width = 36,
                    Height = 36,
                    CornerRadius = new CornerRadius(7),
                    ClipToBounds = true,
                    Margin = new Thickness(0, 0, 8, 0),
                    Child = new Image { Source = item.Thumbnail, Stretch = Stretch.UniformToFill },
                });
            }
            else
            {
                chipGrid.Children.Add(new Border
                {
                    Width = 30,
                    Height = 30,
                    CornerRadius = new CornerRadius(7),
                    Background = UiTheme.CardHover,
                    Margin = new Thickness(0, 0, 7, 0),
                    Child = UiTheme.CreateVectorIcon(item.Kind == "video" ? "video" : "file", UiTheme.InkPrimary, 14),
                });
            }

            var meta = new StackPanel { VerticalAlignment = VerticalAlignment.Center, MaxWidth = 150 };
            meta.Children.Add(new TextBlock
            {
                Text = item.FileName,
                FontSize = 11.4,
                FontWeight = FontWeights.Medium,
                Foreground = UiTheme.InkPrimary,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            meta.Children.Add(new TextBlock
            {
                Text = $"{(item.Kind == "image" ? "图片" : item.Kind == "video" ? "视频" : "文件")} · {FormatBytes(item.SizeBytes)}",
                FontSize = 10.2,
                Foreground = UiTheme.InkMuted,
            });
            chipGrid.Children.Add(meta);

            var rmBtn = new TextBlock
            {
                Text = "×",
                FontSize = 13.5,
                Foreground = UiTheme.InkMuted,
                Margin = new Thickness(8, 0, 2, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Cursor = Cursors.Hand,
                ToolTip = "移除附件",
            };
            rmBtn.MouseLeftButtonUp += (_, _) =>
            {
                _stagedItems.Remove(captured);
                RenderStagedAttachments();
            };
            chipGrid.Children.Add(rmBtn);

            _stagedBar.Children.Add(new Border
            {
                Background = UiTheme.CardSoft,
                BorderBrush = UiTheme.LineBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(7, 5, 8, 5),
                Margin = new Thickness(0, 0, 6, 6),
                Child = chipGrid,
            });
        }
        UpdateSendEnabled();
    }

    private void UpdateSendEnabled()
    {
        _sendBtn.IsEnabled = !_changingRoom && _sending == null &&
            (!string.IsNullOrWhiteSpace(_draft.Text) || _stagedItems.Count > 0);
    }

    private void RefreshSendingState()
    {
        bool pending = _sending == _draft;
        _msgInput.IsReadOnly = pending && _sendingText;
        _mentionBtn.IsEnabled = !_msgInput.IsReadOnly;
        _humanOnlyBtn.IsEnabled = _stagedBar.IsEnabled = !pending;
        _sendBtn.ToolTip = pending ? "正在发送…" : "发送消息与媒体（Enter，Shift+Enter 换行）";
        _sendBtn.Content = pending ? "…" : UiTheme.CreateVectorIcon("send", UiTheme.PrimaryBtnFg, 14);
        bool allowChange = !_changingRoom && _sending == null;
        foreach (var control in _roomActions) control.IsEnabled = allowChange;
        _inviteButton.IsEnabled = allowChange;
        UpdateSendEnabled();
    }

    private string PromptHint() => _draft.HumanOnly
        ? "已开启仅人类可见，消息不会加入 AI 上下文。"
        : "拖入文件就能分享，也可以 @ 群里的 AI。";

    private void RefreshHumanOnlyVisual()
    {
        bool humanOnly = _draft.HumanOnly;
        _humanOnlyBtn.Content = UiTheme.CreateIconText(
            "eye-off",
            humanOnly ? "仅人类可见 · 开" : "仅人类可见",
            humanOnly ? UiTheme.InkPrimary : UiTheme.InkMuted,
            humanOnly ? UiTheme.InkPrimary : UiTheme.InkMuted,
            12,
            11.4,
            humanOnly ? FontWeights.SemiBold : FontWeights.Normal);
        if (_onlinePeerCount > 1) _emptyHint.Text = PromptHint();
        _msgPlaceholder.Text = humanOnly ? "仅发给群成员，不加入 AI 上下文" : "发消息，拖入文件或 @ AI";
        _humanOnlyBtn.Background = humanOnly ? UiTheme.CardHover : Brushes.Transparent;
        _humanOnlyBtn.BorderBrush = humanOnly ? UiTheme.LineBorder : Brushes.Transparent;
    }

    private void RebuildMentionList()
    {
        _mentionList.Children.Clear();
        _mentionList.Children.Add(new TextBlock
        {
            Text = _draft.HumanOnly ? "仅人类可见时，@ 不会唤起 AI" : "选择群内 AI",
            TextWrapping = TextWrapping.Wrap,
            FontSize = 11.2,
            FontWeight = FontWeights.SemiBold,
            Foreground = UiTheme.InkMuted,
            Margin = new Thickness(4, 2, 4, 6),
        });
        if (_availableAis.Count == 0)
        {
            _mentionList.Children.Add(new TextBlock
            {
                Text = "当前暂无可用 AI，请在本机或好友的「沙箱与共享」中开启白名单。",
                FontSize = 11.2,
                Foreground = UiTheme.InkMuted,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(4, 2, 4, 4),
            });
            return;
        }
        foreach (var node in _availableAis)
        {
            if (node is not JsonObject ai) continue;
            string mention = ai["mention"]?.GetValue<string>() ?? "";
            string label = ai["label"]?.GetValue<string>() ?? mention;
            var btn = UiTheme.RowButton(label);
            btn.MinHeight = 32;
            btn.Padding = new Thickness(8, 5, 8, 5);
            btn.HorizontalContentAlignment = HorizontalAlignment.Left;
            btn.Content = new TextBlock { Text = label, FontSize = 12, Foreground = UiTheme.InkPrimary, TextTrimming = TextTrimming.CharacterEllipsis };
            btn.Click += (_, _) =>
            {
                _mentionPopup.IsOpen = false;
                InsertMention(mention + " ");
            };
            _mentionList.Children.Add(btn);
        }
    }

    private void InsertMention(string text)
    {
        if (_msgInput.IsReadOnly) return;
        int pos = _msgInput.CaretIndex;
        string cur = _msgInput.Text ?? "";
        _msgInput.Text = cur.Insert(Math.Clamp(pos, 0, cur.Length), text);
        _msgInput.CaretIndex = Math.Min(_msgInput.Text.Length, pos + text.Length);
        _msgInput.Focus();
    }

    private async Task SendCurrentAsync()
    {
        if (_sending != null || _changingRoom) return;
        if (_roomUnconfirmed)
        {
            await RefreshStatusAsync(refreshDocker: false);
            _notify(_roomUnconfirmed ? "暂时无法确认房间，消息尚未发送。" : "房间已重新连接，请确认后再发送。", "warning");
            return;
        }
        var draft = _draft;
        long revision = _roomRevision;
        string targetRoom = _roomId;
        long? targetVersion = _roomVersion;
        string original = draft.Text;
        string text = original.Trim();
        var batch = _stagedItems.ToList();
        if (string.IsNullOrEmpty(text) && batch.Count == 0) return;
        bool humanOnlyNow = draft.HumanOnly;
        bool asCaption = batch.Count == 1 && text.Length > 0 && !text.Contains('@');
        _awaitingFirstRoom = _roomId.Length == 0;
        _sending = draft;
        _sendingText = text.Length > 0;
        RefreshSendingState();

        async Task PostItemAsync(string path, JsonObject body)
        {
            if (_draft != draft || _roomRevision != revision)
                throw new InvalidOperationException("房间已切换，已停止发送。");
            body["room_id"] = targetRoom;
            if (targetVersion.HasValue) body["room_version"] = targetVersion.Value;
            var result = await _engine.PostAsync(path, body);
            if (result["ok"]?.GetValue<bool>() != true)
                throw new InvalidOperationException("未收到发送确认。");
            // The first item can create a room. Pin the remaining batch to its acknowledgement.
            if (targetRoom.Length == 0 && _draft == draft && _roomRevision == revision)
            {
                string? created = result["room_id"]?.GetValue<string>() ?? result["message"]?["roomId"]?.GetValue<string>();
                if (!string.IsNullOrEmpty(created))
                {
                    targetRoom = created;
                    targetVersion = RoomVersion(result) ?? (_roomId == created ? _roomVersion : null);
                    if (_roomId.Length == 0 || _roomId == created) SelectDraftRoom(created, targetVersion);
                }
            }
        }

        try
        {
            foreach (var item in batch)
            {
                var body = new JsonObject
                {
                    ["name"] = item.FileName,
                    ["mime"] = item.MimeType,
                    ["caption"] = asCaption ? text : "",
                    ["human_only"] = humanOnlyNow,
                };
                if (!string.IsNullOrEmpty(item.FilePath))
                    body["path"] = item.FilePath;
                else if (item.RawBytes != null)
                    body["data_b64"] = Convert.ToBase64String(item.RawBytes);
                await PostItemAsync("/api/p2p/upload", body);
                draft.Files.Remove(item);
                if (_draft == draft) RenderStagedAttachments();
            }
            if (text.Length > 0 && !asCaption)
            {
                await PostItemAsync("/api/p2p/send", new JsonObject
                {
                    ["content"] = text,
                    ["human_only"] = humanOnlyNow,
                });
            }
            if (draft.Text == original)
            {
                draft.Text = "";
                if (_draft == draft) _msgInput.Text = "";
            }
        }
        catch (Exception ex)
        {
            _notify($"未确认的内容已保留在原房间。重试前请核对聊天记录。{ex.Message}", "warning");
        }
        finally
        {
            _sending = null;
            RefreshSendingState();
        }
    }

    private void UpdateTransferProgress(JsonObject data)
    {
        string fname = data["fileName"]?.GetValue<string>() ?? "文件";
        string dir = data["direction"]?.GetValue<string>() == "upload" ? "加密发送中" : "加密接收中";
        int pct = Math.Clamp(data["percent"]?.GetValue<int>() ?? 0, 0, 100);
        if (pct >= 100)
        {
            _progressStrip.Visibility = Visibility.Collapsed;
            return;
        }
        _progressStrip.Visibility = Visibility.Visible;
        _progressLabel.Text = $"{dir} {pct}% · {fname}";
        double trackW = Math.Max(200, _progressStrip.ActualWidth - 28);
        _progressFill.Width = trackW * (pct / 100.0);
    }

    // ==================== 居中极简消息流渲染（图文/视频内联 + 代码预览） ====================
    private bool AtLatestMessage => _messagesScroll.ScrollableHeight - _messagesScroll.VerticalOffset < 64;

    private void ClearMessagesUi()
    {
        _messageRevision++;
        _messagesStack.Children.Clear();
        _msgHandles.Clear();
        _jumpToLast.Visibility = Visibility.Collapsed;
        UpdateEmptyState();
    }

    private void UpdateEmptyState()
    {
        bool empty = _messagesStack.Children.Count == 0;
        _heroEmptyPane.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        _messagesScroll.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
    }

    private void AppendOrUpdateMessage(JsonObject msg, bool scrollToEnd)
    {
        if (msg["roomId"]?.GetValue<string>() is string roomId && roomId != _roomId) return;
        string mid = msg["messageId"]?.GetValue<string>() ?? "";
        if (string.IsNullOrEmpty(mid)) return;
        _messageRevision++;
        string role = msg["role"]?.GetValue<string>() ?? "human";
        string senderId = msg["senderId"]?.GetValue<string>() ?? "";
        string senderNick = msg["senderNickname"]?.GetValue<string>() ?? "成员";
        string content = msg["content"]?.GetValue<string>() ?? "";
        bool humanOnly = msg["humanOnly"]?.GetValue<bool>() ?? false;
        string status = msg["status"]?.GetValue<string>() ?? "done";
        long createdAt = msg["createdAt"]?.GetValue<long>() ?? 0;
        string timeStr = createdAt > 0
            ? DateTimeOffset.FromUnixTimeMilliseconds(createdAt).ToLocalTime().ToString("HH:mm")
            : "";

        if (_msgHandles.TryGetValue(mid, out var existing))
        {
            if (role == "assistant")
                UpdateStreamingMessage(mid, content, status);
            return;
        }

        bool isSelf = !string.IsNullOrEmpty(_selfNodeId) && senderId == _selfNodeId && role != "assistant";

        var rowContainer = new Border
        {
            Margin = new Thickness(0, 6, 0, 10),
            HorizontalAlignment = isSelf ? HorizontalAlignment.Right : HorizontalAlignment.Left,
            MaxWidth = role == "assistant" ? 720 : 540,
        };

        var outerStack = new StackPanel
        {
            HorizontalAlignment = isSelf ? HorizontalAlignment.Right : HorizontalAlignment.Left,
        };

        // 轻量元信息头（发送者、时间、沙箱/隐私标）
        var metaRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = isSelf ? HorizontalAlignment.Right : HorizontalAlignment.Left,
            Margin = new Thickness(2, 0, 2, 5),
        };
        if (role == "assistant")
        {
            metaRow.Children.Add(new Border
            {
                Width = 18,
                Height = 18,
                CornerRadius = new CornerRadius(6),
                Background = UiTheme.CardSoft,
                BorderBrush = UiTheme.LineBorder,
                BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 0, 6, 0),
                Child = UiTheme.CreateVectorIcon("sparkles", UiTheme.InkPrimary, 10),
            });
        }
        metaRow.Children.Add(new TextBlock
        {
            Text = isSelf ? "我" : senderNick,
            FontSize = 11.4,
            FontWeight = FontWeights.SemiBold,
            Foreground = UiTheme.InkSecondary,
            VerticalAlignment = VerticalAlignment.Center,
        });
        if (!string.IsNullOrEmpty(timeStr))
        {
            metaRow.Children.Add(new TextBlock
            {
                Text = " · " + timeStr,
                FontSize = 10.6,
                Foreground = UiTheme.InkMuted,
                VerticalAlignment = VerticalAlignment.Center,
            });
        }
        if (humanOnly)
        {
            metaRow.Children.Add(new TextBlock
            {
                Text = " · 仅人类可见",
                FontSize = 10.6,
                Foreground = UiTheme.InkMuted,
                VerticalAlignment = VerticalAlignment.Center,
            });
        }

        TextBlock? statusTb = null;
        if (role == "assistant")
        {
            string sbxMode = msg["sandboxMode"]?.GetValue<string>() ?? "";
            string sbxTag = sbxMode == "docker" ? "Docker 沙箱" : sbxMode == "local" ? "本机" : sbxMode == "lightweight" ? "轻量只读" : "";
            if (!string.IsNullOrEmpty(sbxTag))
            {
                metaRow.Children.Add(new TextBlock
                {
                    Text = " · " + sbxTag,
                    FontSize = 10.6,
                    Foreground = UiTheme.InkMuted,
                    VerticalAlignment = VerticalAlignment.Center,
                });
            }
            statusTb = new TextBlock
            {
                Text = status == "streaming" ? " · 正在输出…" : status == "error" ? " · 执行受阻" : "",
                FontSize = 10.6,
                Foreground = status == "error" ? UiTheme.DangerText : UiTheme.InkMuted,
                VerticalAlignment = VerticalAlignment.Center,
            };
            metaRow.Children.Add(statusTb);
        }
        outerStack.Children.Add(metaRow);

        var bodyStack = new StackPanel();

        if (role == "file" && msg["file"] is JsonObject fileObj)
        {
            bodyStack.Children.Add(BuildMediaOrFileCard(fileObj, content, isSelf));
        }
        else if (role == "assistant")
        {
            RenderRichMarkdownInto(bodyStack, string.IsNullOrEmpty(content) && status == "streaming" ? "正在响应…" : content);
        }
        else
        {
            var bubble = new Border
            {
                Background = isSelf ? UiTheme.SurfaceUserBubble : UiTheme.CardSoft,
                BorderBrush = isSelf ? Brushes.Transparent : UiTheme.LineBorder,
                BorderThickness = isSelf ? new Thickness(0) : new Thickness(1),
                CornerRadius = isSelf ? new CornerRadius(16, 16, 4, 16) : new CornerRadius(16, 16, 16, 4),
                Padding = new Thickness(14, 9.5, 14, 9.5),
                Child = CreateSelectableText(content, UiTheme.InkPrimary, 13.4),
            };
            bodyStack.Children.Add(bubble);
        }

        outerStack.Children.Add(bodyStack);
        rowContainer.Child = outerStack;
        _messagesStack.Children.Add(rowContainer);
        _msgHandles[mid] = new MessageViewHandle
        {
            Container = rowContainer,
            BodyStack = bodyStack,
            StatusLabel = statusTb,
            Role = role,
            Content = content,
            Status = status,
        };

        UpdateEmptyState();
        if (scrollToEnd && (isSelf || AtLatestMessage))
        {
            _messagesScroll.ScrollToEnd();
            if (IsVisible && UiMotion.Enabled) UiMotion.SlideFadeIn(rowContainer, 4, 0, 120);
        }
    }

    private void UpdateStreamingMessage(string messageId, string fullContent, string status)
    {
        if (!_msgHandles.TryGetValue(messageId, out var h)) return;
        if (h.Content == fullContent && h.Status == status) return;
        _messageRevision++;
        if (h.Content != fullContent || fullContent.Length == 0)
        {
            h.BodyStack.Children.Clear();
            RenderRichMarkdownInto(h.BodyStack, fullContent);
        }
        h.Content = fullContent;
        h.Status = status;
        if (h.StatusLabel != null)
        {
            h.StatusLabel.Text = status == "streaming" ? " · 正在输出…" : status == "error" ? " · 执行受阻" : "";
            h.StatusLabel.Foreground = status == "error" ? UiTheme.DangerText : UiTheme.InkMuted;
        }
        if (AtLatestMessage)
            _messagesScroll.ScrollToEnd();
    }

    // ==================== 内联原图 / 视频播放器卡片 / 文件卡片 ====================
    private UIElement BuildMediaOrFileCard(JsonObject fileObj, string caption, bool isSelf)
    {
        string fid = fileObj["fileId"]?.GetValue<string>() ?? "";
        string fileName = fileObj["fileName"]?.GetValue<string>() ?? "attachment";
        string kind = fileObj["kind"]?.GetValue<string>() ?? "";
        string mime = fileObj["mimeType"]?.GetValue<string>() ?? "";
        string localPath = fileObj["localPath"]?.GetValue<string>() ?? "";
        string downloadUrl = fileObj["downloadUrl"]?.GetValue<string>() ?? $"/api/p2p/files/{fid}";
        long sizeBytes = fileObj["sizeBytes"]?.GetValue<long>() ?? 0;
        string sizeLabel = FormatBytes(sizeBytes);

        if (string.IsNullOrEmpty(kind))
        {
            string ext = System.IO.Path.GetExtension(fileName).ToLowerInvariant();
            kind = IsImageExt(ext) || mime.StartsWith("image/") ? "image"
                : IsVideoExt(ext) || mime.StartsWith("video/") ? "video"
                : "file";
        }

        var wrap = new StackPanel { HorizontalAlignment = isSelf ? HorizontalAlignment.Right : HorizontalAlignment.Left };

        if (kind == "image")
        {
            var imgCtrl = new Image
            {
                MaxWidth = 340,
                MaxHeight = 260,
                Stretch = Stretch.Uniform,
                Cursor = Cursors.Hand,
                ToolTip = "点击放大、旋转或保存原图",
            };
            var imgClip = new Border
            {
                CornerRadius = new CornerRadius(12),
                ClipToBounds = true,
                MinWidth = 170,
                MinHeight = 110,
                HorizontalAlignment = isSelf ? HorizontalAlignment.Right : HorizontalAlignment.Left,
                Background = UiTheme.CardSoft,
                BorderBrush = UiTheme.LineBorder,
                BorderThickness = new Thickness(1),
                Child = imgCtrl,
            };
            imgClip.SizeChanged += (_, _) =>
            {
                if (imgClip.ActualWidth > 0 && imgClip.ActualHeight > 0)
                    imgClip.Clip = new RectangleGeometry(new Rect(0, 0, imgClip.ActualWidth, imgClip.ActualHeight), 12, 12);
            };

            imgClip.MouseLeftButtonUp += async (_, _) =>
            {
                try
                {
                    BitmapSource? bmp = null;
                    byte[]? raw = null;
                    if (_imageCache.TryGetValue(fid, out var cb))
                    {
                        bmp = cb;
                        _imageBytesCache.TryGetValue(fid, out raw);
                    }
                    else
                    {
                        raw = !string.IsNullOrEmpty(localPath) && File.Exists(localPath)
                            ? await File.ReadAllBytesAsync(localPath)
                            : await _engine.GetBytesAsync(downloadUrl);
                        bmp = DecodeFrozenBitmap(raw);
                        if (bmp != null)
                        {
                            _imageCache[fid] = bmp;
                            _imageBytesCache[fid] = raw;
                        }
                    }
                    if (bmp != null)
                    {
                        var dlg = new ImagePreviewDialog(_ownerProvider(), fileName, sizeLabel, bmp, raw);
                        dlg.ShowDialog();
                    }
                }
                catch (Exception ex)
                {
                    _notify("打开图片预览失败：" + ex.Message, "warning");
                }
            };

            // 异步解码渲染内联原图缩略图
            if (_imageCache.TryGetValue(fid, out var ready))
            {
                imgCtrl.Source = ready;
                imgClip.MinWidth = 0;
                imgClip.MinHeight = 0;
            }
            else
            {
                _ = Task.Run(async () =>
                {
                    try
                    {
                        byte[] raw = !string.IsNullOrEmpty(localPath) && File.Exists(localPath)
                            ? await File.ReadAllBytesAsync(localPath)
                            : await _engine.GetBytesAsync(downloadUrl);
                        var bmp = DecodeFrozenBitmap(raw);
                        if (bmp != null)
                        {
                            Dispatcher.Invoke(() =>
                            {
                                _imageCache[fid] = bmp;
                                _imageBytesCache[fid] = raw;
                                imgCtrl.Source = bmp;
                                imgClip.MinWidth = 0;
                                imgClip.MinHeight = 0;
                            });
                        }
                    }
                    catch { }
                });
            }

            wrap.Children.Add(imgClip);

            var footDock = new DockPanel { Margin = new Thickness(2, 5, 2, 0), MaxWidth = 340 };
            var saveBtn = UiTheme.CreatePillButton("保存", quiet: true);
            saveBtn.Padding = new Thickness(7, 2, 7, 2);
            saveBtn.FontSize = 10.6;
            saveBtn.Click += async (_, _) => await SaveAttachmentAsync(fileName, localPath, downloadUrl);
            DockPanel.SetDock(saveBtn, Dock.Right);
            footDock.Children.Add(saveBtn);
            footDock.Children.Add(new TextBlock
            {
                Text = $"{fileName} · {sizeLabel}",
                FontSize = 10.8,
                Foreground = UiTheme.InkMuted,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            wrap.Children.Add(footDock);
        }
        else if (kind == "video")
        {
            // 电影级极简深色视频预览卡（点击直接弹出内置可缩放 + 可拖进度条的 VideoPreviewDialog）
            var videoGrid = new Grid { Width = 328, Height = 178 };

            // 深色电影质感底板
            videoGrid.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(13),
                Background = new LinearGradientBrush(
                    Color.FromRgb(0x16, 0x18, 0x1E),
                    Color.FromRgb(0x0D, 0x0F, 0x14),
                    new Point(0, 0),
                    new Point(1, 1)),
            });

            // 左上角格式与体积轻标
            string extTag = System.IO.Path.GetExtension(fileName).TrimStart('.').ToUpperInvariant();
            if (string.IsNullOrEmpty(extTag)) extTag = "VIDEO";
            var topBadge = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(0x88, 0x00, 0x00, 0x00)),
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(8, 3, 8, 3),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(11, 10, 0, 0),
                Child = new TextBlock
                {
                    Text = $"{extTag} · {sizeLabel}",
                    FontFamily = UiTheme.MonoFont,
                    FontSize = 10.4,
                    Foreground = Brushes.White,
                },
            };
            videoGrid.Children.Add(topBadge);

            // 居中圆形播放按钮
            var playScale = new ScaleTransform(1.0, 1.0);
            var playCircle = new Border
            {
                Width = 48,
                Height = 48,
                CornerRadius = new CornerRadius(24),
                Background = new SolidColorBrush(Color.FromArgb(0xDD, 0xFF, 0xFF, 0xFF)),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = playScale,
                Effect = new DropShadowEffect { BlurRadius = 16, ShadowDepth = 3, Opacity = 0.35, Color = Colors.Black },
                Child = new Border
                {
                    Margin = new Thickness(3, 0, 0, 0),
                    Child = UiTheme.CreateVectorIcon("play", UiTheme.BrushHex("#111318"), 18),
                },
            };
            videoGrid.Children.Add(playCircle);

            // 底部渐变信息条
            var bottomInfo = new Border
            {
                VerticalAlignment = VerticalAlignment.Bottom,
                Padding = new Thickness(12, 18, 10, 9),
                CornerRadius = new CornerRadius(0, 0, 13, 13),
                Background = new LinearGradientBrush(
                    Color.FromArgb(0x00, 0x00, 0x00, 0x00),
                    Color.FromArgb(0xCC, 0x00, 0x00, 0x00),
                    new Point(0, 0),
                    new Point(0, 1)),
            };
            var bDock = new DockPanel();
            var saveVidBtn = UiTheme.CreatePillButton("保存", quiet: true);
            saveVidBtn.Foreground = Brushes.White;
            saveVidBtn.Padding = new Thickness(8, 2.5, 8, 2.5);
            saveVidBtn.FontSize = 10.6;
            saveVidBtn.Click += async (_, e) =>
            {
                e.Handled = true;
                await SaveAttachmentAsync(fileName, localPath, downloadUrl);
            };
            DockPanel.SetDock(saveVidBtn, Dock.Right);
            bDock.Children.Add(saveVidBtn);
            var vTitles = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            vTitles.Children.Add(new TextBlock
            {
                Text = fileName,
                FontSize = 12.2,
                FontWeight = FontWeights.SemiBold,
                Foreground = Brushes.White,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            vTitles.Children.Add(new TextBlock
            {
                Text = "点击播放 · 支持缩放与拖动进度条",
                FontSize = 10.4,
                Foreground = new SolidColorBrush(Color.FromArgb(0xB8, 0xFF, 0xFF, 0xFF)),
            });
            bDock.Children.Add(vTitles);
            bottomInfo.Child = bDock;
            videoGrid.Children.Add(bottomInfo);

            var vCard = new Border
            {
                Width = 328,
                Height = 178,
                HorizontalAlignment = isSelf ? HorizontalAlignment.Right : HorizontalAlignment.Left,
                CornerRadius = new CornerRadius(13),
                BorderBrush = UiTheme.LineBorder,
                BorderThickness = new Thickness(1),
                ClipToBounds = true,
                Clip = new RectangleGeometry(new Rect(0, 0, 328, 178), 13, 13),
                Cursor = Cursors.Hand,
                ToolTip = "点击打开星穹视频播放器（支持画面放大缩放、拖拽进度条与全屏）",
                Child = videoGrid,
            };
            vCard.MouseEnter += (_, _) => UiMotion.AnimateScale(playScale, 1.08, 140);
            vCard.MouseLeave += (_, _) => UiMotion.AnimateScale(playScale, 1.0, 140);
            vCard.MouseLeftButtonUp += async (_, _) =>
            {
                try
                {
                    string playPath = localPath;
                    if (string.IsNullOrEmpty(playPath) || !File.Exists(playPath))
                    {
                        byte[] raw = await _engine.GetBytesAsync(downloadUrl);
                        string tmpDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "starbot_p2p_media");
                        Directory.CreateDirectory(tmpDir);
                        playPath = System.IO.Path.Combine(tmpDir, $"{fid}_{fileName}");
                        await File.WriteAllBytesAsync(playPath, raw);
                    }
                    var dlg = new VideoPreviewDialog(_ownerProvider(), fileName, sizeLabel, playPath);
                    dlg.ShowDialog();
                }
                catch (Exception ex)
                {
                    _notify("打开视频播放器失败：" + ex.Message, "warning");
                }
            };
            wrap.Children.Add(vCard);
        }
        else
        {
            // 通用交付文件卡（如 .pptx / .pdf / .zip）
            var dock = new DockPanel();
            var dlBtn = UiTheme.CreatePillButton("下载保存");
            dlBtn.Padding = new Thickness(10, 4.5, 10, 4.5);
            dlBtn.FontSize = 11.2;
            dlBtn.Margin = new Thickness(10, 0, 0, 0);
            dlBtn.Click += async (_, _) => await SaveAttachmentAsync(fileName, localPath, downloadUrl);
            DockPanel.SetDock(dlBtn, Dock.Right);
            dock.Children.Add(dlBtn);

            var iconBox = new Border
            {
                Width = 34,
                Height = 34,
                CornerRadius = new CornerRadius(9),
                Background = UiTheme.CardHover,
                Margin = new Thickness(0, 0, 10, 0),
                Child = UiTheme.CreateVectorIcon("file", UiTheme.InkPrimary, 15),
            };
            DockPanel.SetDock(iconBox, Dock.Left);
            dock.Children.Add(iconBox);

            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            info.Children.Add(new TextBlock
            {
                Text = fileName,
                FontSize = 12.6,
                FontWeight = FontWeights.SemiBold,
                Foreground = UiTheme.InkPrimary,
                MaxWidth = 220,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            info.Children.Add(new TextBlock
            {
                Text = $"{sizeLabel} · SHA-256 已校验",
                FontSize = 10.8,
                Foreground = UiTheme.InkMuted,
            });
            dock.Children.Add(info);

            wrap.Children.Add(new Border
            {
                Background = UiTheme.CardSoft,
                BorderBrush = UiTheme.LineBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(11, 9, 11, 9),
                Child = dock,
            });
        }

        if (!string.IsNullOrWhiteSpace(caption))
        {
            wrap.Children.Add(new Border
            {
                Background = isSelf ? UiTheme.SurfaceUserBubble : UiTheme.CardSoft,
                BorderBrush = isSelf ? Brushes.Transparent : UiTheme.LineBorder,
                BorderThickness = isSelf ? new Thickness(0) : new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(12, 7, 12, 7),
                Margin = new Thickness(0, 6, 0, 0),
                HorizontalAlignment = isSelf ? HorizontalAlignment.Right : HorizontalAlignment.Left,
                Child = CreateSelectableText(caption, UiTheme.InkPrimary, 13.2),
            });
        }
        return wrap;
    }

    private async Task SaveAttachmentAsync(string fileName, string localPath, string downloadUrl)
    {
        var sfd = new SaveFileDialog
        {
            Title = "保存 P2P 加密传输文件",
            FileName = fileName,
        };
        if (sfd.ShowDialog(_ownerProvider()) != true) return;
        try
        {
            if (!string.IsNullOrEmpty(localPath) && File.Exists(localPath))
            {
                File.Copy(localPath, sfd.FileName, overwrite: true);
            }
            else
            {
                byte[] raw = await _engine.GetBytesAsync(downloadUrl);
                await File.WriteAllBytesAsync(sfd.FileName, raw);
            }
            _notify($"已保存到 {sfd.FileName}", "success");
        }
        catch (Exception ex)
        {
            _notify("保存失败：" + ex.Message, "warning");
        }
    }

    // ==================== Markdown 与 HTML/SVG 动画实时预览渲染 ====================
    private void RenderRichMarkdownInto(StackPanel target, string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        int cursor = 0;
        foreach (Match m in CodeFenceRx.Matches(text))
        {
            if (m.Index > cursor)
            {
                string before = text[cursor..m.Index].Trim();
                if (!string.IsNullOrEmpty(before))
                    target.Children.Add(CreateSelectableText(before, UiTheme.InkPrimary, 13.5, margin: new Thickness(0, 0, 0, 6)));
            }
            string lang = m.Groups[1].Value.Trim().ToLowerInvariant();
            string code = m.Groups[2].Value.TrimEnd('\r', '\n');
            target.Children.Add(BuildCodeBlockCard(lang, code));
            cursor = m.Index + m.Length;
        }
        if (cursor < text.Length)
        {
            string rest = text[cursor..].Trim();
            if (!string.IsNullOrEmpty(rest))
                target.Children.Add(CreateSelectableText(rest, UiTheme.InkPrimary, 13.5));
        }
    }

    private Border BuildCodeBlockCard(string lang, string code)
    {
        bool canPreview = lang is "html" or "htm" or "svg"
            || (string.IsNullOrEmpty(lang) && (code.TrimStart().StartsWith("<svg", StringComparison.OrdinalIgnoreCase)
                || code.TrimStart().StartsWith("<!DOCTYPE html", StringComparison.OrdinalIgnoreCase)
                || code.TrimStart().StartsWith("<html", StringComparison.OrdinalIgnoreCase)));

        var header = new DockPanel { Margin = new Thickness(12, 7, 10, 6) };
        var btns = new StackPanel { Orientation = Orientation.Horizontal };
        if (canPreview)
        {
            var prevBtn = UiTheme.CreatePillButton("▶ 实时预览", primary: true);
            prevBtn.Padding = new Thickness(9, 2.5, 9, 2.5);
            prevBtn.FontSize = 11;
            prevBtn.Margin = new Thickness(0, 0, 6, 0);
            prevBtn.Click += (_, _) =>
            {
                string mode = (lang == "svg" || code.TrimStart().StartsWith("<svg", StringComparison.OrdinalIgnoreCase)) ? "svg" : "html";
                var dlg = new SandboxHtmlPreviewDialog(lang: mode, sourceCode: code) { Owner = _ownerProvider() };
                dlg.ShowDialog();
            };
            btns.Children.Add(prevBtn);
        }
        var copyBtn = UiTheme.CreatePillButton("复制代码", quiet: true);
        copyBtn.Padding = new Thickness(8, 2.5, 8, 2.5);
        copyBtn.FontSize = 11;
        copyBtn.Click += (_, _) =>
        {
            Clipboard.SetText(code);
            _notify("已复制代码块。", "success");
        };
        btns.Children.Add(copyBtn);
        DockPanel.SetDock(btns, Dock.Right);
        header.Children.Add(btns);

        header.Children.Add(new TextBlock
        {
            Text = string.IsNullOrEmpty(lang) ? "code" : lang,
            FontFamily = UiTheme.MonoFont,
            FontSize = 11,
            Foreground = UiTheme.InkMuted,
            VerticalAlignment = VerticalAlignment.Center,
        });

        var body = new TextBox
        {
            Text = code,
            IsReadOnly = true,
            FontFamily = UiTheme.MonoFont,
            FontSize = 12,
            Foreground = UiTheme.InkPrimary,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            TextWrapping = TextWrapping.NoWrap,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            MaxHeight = 320,
            Padding = new Thickness(12, 6, 12, 10),
        };

        var stack = new StackPanel();
        stack.Children.Add(header);
        stack.Children.Add(new Border { Height = 1, Background = UiTheme.LineBorder });
        stack.Children.Add(body);
        return new Border
        {
            Background = UiTheme.CardSoft,
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(11),
            Margin = new Thickness(0, 4, 0, 8),
            Child = stack,
        };
    }

    private static TextBox CreateSelectableText(string text, Brush fg, double fontSize, Thickness? margin = null) => new()
    {
        Text = text,
        IsReadOnly = true,
        FontFamily = UiTheme.BodyFont,
        FontSize = fontSize,
        Foreground = fg,
        Background = Brushes.Transparent,
        BorderThickness = new Thickness(0),
        TextWrapping = TextWrapping.Wrap,
        Margin = margin ?? new Thickness(0),
        Padding = new Thickness(0),
        Cursor = Cursors.IBeam,
    };

    private static BitmapSource? DecodeFrozenBitmap(byte[] raw)
    {
        try
        {
            using var ms = new MemoryStream(raw);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    private static bool IsImageExt(string ext) => ext is ".png" or ".jpg" or ".jpeg" or ".webp" or ".gif" or ".bmp" or ".ico" or ".tif" or ".tiff";
    private static bool IsVideoExt(string ext) => ext is ".mp4" or ".mov" or ".webm" or ".mkv" or ".avi" or ".m4v" or ".wmv";

    private static string FormatBytes(long bytes)
    {
        if (bytes >= 1024L * 1024) return $"{bytes / 1024.0 / 1024.0:F1} MB";
        if (bytes >= 1024L) return $"{bytes / 1024.0:F1} KB";
        return $"{bytes} B";
    }

    internal void SetDrawerForTest(bool open) => ToggleRightDrawer(open);
    internal void OpenPopoverForTest(string which)
    {
        _pairPopup.IsOpen = which == "pair";
        _sandboxPopup.IsOpen = which == "sandbox";
    }
}
