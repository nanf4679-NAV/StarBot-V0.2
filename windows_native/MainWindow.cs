using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Shell;
using System.Windows.Threading;
using Microsoft.Win32;

namespace AgyWorkbench;

public sealed partial class MainWindow : Window
{
    public EngineClient Engine { get; }
    public HeadlessVoiceEngine VoiceEngine { get; }
    public PetWindow Pet { get; }
    public TrayAndHotkeyService TrayService { get; }
    public VoiceStudioWindow? VoiceWindow { get; private set; }
    private readonly bool _isAutoTest;

    public string ShellMode { get; private set; } = "main";
    public string CurrentView { get; private set; } = "role:lead";
    public string CurrentSession { get; private set; } = "main";
    public int CurrentEpoch { get; private set; }
    public string ActiveMode { get; private set; } = "chat";

    private JsonArray _roles = new();
    private JsonArray _groups = new();
    private JsonArray _recentRuns = new();
    private JsonArray _activeRuns = new();
    private JsonObject _providers = new();
    private JsonArray _apiPresets = new();
    private JsonObject _hostState = new();
    private JsonObject _subagentConfig = new();
    private JsonObject _turboState = new();
    private readonly List<JsonObject> _conversationRuns = new();
    private JsonObject? _currentRun;
    private JsonObject? _detailRun;

    private string _directoryTab = "private"; // "private" | "groups"
    private string _workspacePath = "";
    private string _dispatchTargetRole = "writer";
    private readonly HashSet<string> _selectedMentions = new();
    private readonly Dictionary<string, string[]> _mentionDrafts = new();
    private readonly Dictionary<string, string> _drafts = new();
    private CancellationTokenSource? _openRequest;
    private bool _hasMoreHistory;
    private bool _loadingMoreHistory;
    private int _openConversationGen;
    private JsonArray _currentSessionsList = new();
    private Rect _savedMainBounds = new(120, 80, 1260, 850);

    // Layout Containers
    private readonly ColumnDefinition _railCol;
    private readonly ColumnDefinition _sidebarCol;
    private readonly ColumnDefinition _drawerCol;
    private Border _outerFrame = null!;
    private RowDefinition _topBarRowDef = null!;
    private Border _compactTopBar = null!;
    private Border _compactAvatarHost = null!;
    private TextBlock _compactTitle = null!;
    private Button _minWinBtn = null!;
    private Button _maxWinBtn = null!;
    private Button _sidebarToggleBtn = null!;
    private readonly Border _inboxBadge;
    private readonly TextBlock _inboxCountText;

    // Sidebar Controls
    private readonly TextBox _searchBox;
    private readonly DockPanel _sidebarTabsDock;
    private readonly Button _tabPrivateBtn;
    private readonly Button _tabGroupsBtn;
    private readonly TranslateTransform _directorySlider = new();
    private bool _caretUpdatePending;
    private readonly StackPanel _contactsList;
    private readonly StackPanel _recentList;
    private readonly Ellipse _liveStatusDot;
    private readonly TextBlock _liveStatusText;

    // Stage Header
    private readonly Border _roomHeaderBorder;
    private readonly DockPanel _headerIdentityGroup;
    private readonly Border _headerAvatarHost;
    private readonly StackPanel _stageRightActions;
    private readonly Button _cloudPcTopBtn;
    private readonly Button _voiceTopBtn;
    private readonly Border _liveVoiceBar;
    private readonly TextBlock _liveVoiceText;
    private readonly TextBlock _stageTitle;
    private readonly TextBlock _stageSubtitle;
    private readonly Button _sessionPickerBtn;
    private readonly TextBlock _sessionPickerText;
    private readonly Popup _sessionPopup;
    private readonly StackPanel _sessionListStack;
    private readonly Button _teamGroupBtn;
    private readonly Button _deleteSessionBtn;
    private readonly Button _resetCtxBtn;

    // Stage Messages & Spatial Glass Containers
    private readonly Grid _rootGrid;
    private readonly Grid _stageHost;
    private readonly Grid _splitStageGrid;
    private readonly ColumnDefinition _cloudPcDockCol;
    private readonly GridSplitter _cloudPcSplitter;
    private readonly Grid _stageGrid;
    private readonly P2pWorkstationView _p2pView;
    private bool _p2pViewActive;
    private bool _p2pHasRoom;
    private int _p2pOnlineCount = 1;
    private string _p2pSandboxTag = "轻量沙箱";
    private readonly CloudPcWorkstationView _cloudPcView;
    private bool _cloudPcMode;
    private bool _cloudPcOnline;
    private bool _cloudPcConfigured;
    private readonly HashSet<string> _autoOpenedCloudPcRuns = new();
    private readonly ScrollViewer _messagesScroll;
    private readonly StackPanel _messagesPanel;
    private readonly Border _toastCard;
    private readonly Border _toastIconHost;
    private readonly TextBlock _toastText;
    private readonly DispatcherTimer _toastTimer;
    private readonly StackPanel _inChatMagicBar;
    private readonly StackPanel _composeOuter;
    private readonly Grid _heroQuickChipsRow;
    private readonly Dictionary<string, HashSet<string>> _quickPrefixes = new();
    private readonly Border _openingRoom = new()
    {
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top,
        IsHitTestVisible = false, Margin = new Thickness(0, 10, 0, 0),
        Background = UiTheme.PopupBg, BorderBrush = UiTheme.LineBorder, BorderThickness = new Thickness(1),
        Padding = new Thickness(12, 5, 12, 5), CornerRadius = new CornerRadius(8),
        Visibility = Visibility.Collapsed,
        Child = new TextBlock { Text = "正在打开会话…", FontSize = 12, Foreground = UiTheme.InkSecondary },
    };
    private readonly TextBlock _heroTipText;
    private readonly Border _heroTipHost;
    private readonly RowDefinition _heroBottomSpacerRow;
    private readonly Border _sidebarFrostOverlay;
    private readonly Button _themeToggleBtn;
    private AvatarControl? _heroMascotAvatar;
    private readonly DispatcherTimer _typingIdleTimer;
    private int _heroTipIndex;
    private int _lastPointerMarkerSeq;
    private Border? _composerCard;
    private const double SidebarWidth = 232;
    private readonly Border _sidebarSurface;
    private readonly TranslateTransform _sidebarSlide = new();
    private readonly Button _taskShortcut;

    // Right Slide-in Drawer (Details / Deliverable / Inbox)
    private readonly Border _rightDrawer;
    private readonly TextBlock _drawerTitle;
    private readonly StackPanel _drawerTabsRow;
    private readonly Button _drawerMembersTab;
    private readonly Button _drawerResultTab;
    private readonly ScrollViewer _drawerScroll;
    private readonly StackPanel _drawerContent;
    private string _drawerKind = ""; // "" | "details" | "inbox"
    private bool _drawerShowResult = true;

    // Composer Controls
    private readonly Border _machinePanel;
    private readonly ComboBox _machineToolCombo;
    private readonly TextBox _machinePathInput;
    private readonly CheckBox _machineOverwriteCheck;
    private readonly Button _workspaceBtn;

    private readonly TextBox _promptInput;
    private readonly TextBlock _promptPlaceholder;
    private readonly Border _predictBar;
    private readonly TextBlock _predictText;
    private string _predictedPrompt = "";
    private string _predictedRunId = "";
    private int _predictGen;
    private bool _usageFetchingForHud;
    private readonly WrapPanel _attachmentsBar;
    private readonly Button _attachBtn;
    private readonly Button _contextRefBtn;
    private readonly Button _autoRouterBtn;
    private readonly Button _autoVerifyBtn;
    private bool _webSearchEnabled;
    private bool _computerUseEnabled;
    private readonly Button _stopRunBtn;
    private readonly Button _interruptSendBtn;
    private readonly Border _dropOverlay;
    private readonly Button _modeMenuBtn;
    private readonly Popup _modePopup;
    private readonly ComboBox _dispatchRoleCombo;
    private readonly WrapPanel _mentionsBar;
    private readonly Button _accessMenuBtn;
    private readonly Popup _accessPopup;
    private readonly CheckBox _sessionLocalCheck;
    private readonly CheckBox _localModelCheck;
    private readonly CheckBox _cloudToolsCheck;
    private readonly CheckBox _allowEditsCheck;
    private readonly Button _sendBtn;
    private readonly Button _voiceInputBtn;
    private readonly Border _voiceBar;
    private readonly Ellipse _voicePulseDot;
    private readonly Rectangle[] _voiceWaveBars;
    private readonly TextBlock _voiceStatusText;
    private readonly Button _voiceCancelBtn;
    private readonly Button _voiceDoneBtn;
    private readonly Button _voiceSendBtn;
    private readonly NativeMicRecorder _micRecorder = new();
    private bool _voiceTranscribing;
    private string _voiceDraftKey = "";
    private int _voiceDraftGeneration;
    private List<PendingAttachment>? _voiceDraftFiles;
    private double _voiceSmoothLevel;
    private readonly TextBlock _scopeFootText;

    private sealed record PendingAttachment(
        string Id,
        string Name,
        string Kind,
        string Mime,
        string SizeLabel,
        string Note,
        BitmapSource? Thumbnail,
        byte[]? RawBytes,
        string LocalPath = "");

    private readonly Dictionary<string, List<PendingAttachment>> _attachmentsByConversation = new();
    private List<PendingAttachment> PendingAttachments
    {
        get
        {
            string key = CurrentConvKey();
            if (!_attachmentsByConversation.TryGetValue(key, out var items))
                _attachmentsByConversation[key] = items = new();
            return items;
        }
    }
    public int PendingAttachmentCountForTest => PendingAttachments.Count;
    private readonly Dictionary<string, BitmapImage> _attachmentImageCache = new();
    private readonly Dictionary<string, byte[]> _attachmentBytesCache = new();

    // Per-Conversation Message Queue (支持回复进行中连续排队发送，上一条结束后自动衔接上下文续发)
    private sealed record QueuedMessage(
        string Id,
        string Room,
        string Session,
        int Epoch,
        string Mode,
        string RoleId,
        string Prompt,
        string DisplayText,
        bool Local,
        bool AllowCloudTools,
        bool AllowWorkspaceEdits,
        bool WebSearch,
        bool ComputerUse,
        bool LeadRouting,
        List<PendingAttachment> Attachments,
        string? PauseReason = null,
        bool ReceiptUncertain = false,
        string? Workspace = null);

    private readonly Dictionary<string, List<QueuedMessage>> _queuedByConv = new();
    private readonly HashSet<string> _flushingConvKeys = new();
    private readonly Border _queueBar;
    private readonly TextBlock _queueTitleText;
    private readonly StackPanel _queueItemsStack;
    private string _sendBtnVisualTag = "send";

    // Floating Starlight Meter HUD
    private readonly Border _meterHandle;
    private readonly Popup _meterPopup;
    private readonly Border _meterCard;
    private readonly Button _meterUsageTabBtn;
    private readonly Button _meterModelTabBtn;
    private readonly StackPanel _meterUsagePane;
    private readonly StackPanel _meterModelPane;
    private bool _meterShowModel = true;
    private int _meterModelRenderGen;
    private readonly Dictionary<string, JsonObject> _modelChoicesCache = new();

    // Brand Crest Starry Command Hub (左上角星穹中枢浮层 · 点击或 Ctrl+K 呼出)
    private Border? _brandCrest;
    private Popup? _starryHubPopup;
    private Border? _starryHubCard;
    private TextBlock? _hubStatusText;
    private TextBlock? _hubWsSubText;

    private readonly DispatcherTimer _pollTimer;
    private readonly DispatcherTimer _searchDebounceTimer;
    private readonly DispatcherTimer _typewriterTimer;
    private JsonArray _searchHistoryHits = new();
    private string _searchLastQuery = "";
    private bool _pollInFlight;

    // 零闪烁增量渲染状态与 25ms 匀速打字机句柄
    private readonly Dictionary<string, FrameworkElement> _renderedTurnNodes = new();
    private readonly Dictionary<string, JsonObject> _renderedTurns = new();
    private readonly List<string> _renderedTurnOrder = new();
    private readonly HashSet<string> _animatedTurnIds = new();
    private string _renderedStageHeaderSig = "";
    private UIElement? _trailingEpochDivider;
    private string? _justSentRunId;

    private string? _streamRunId;
    private string _streamMode = ""; // "single" | "group"
    private string? _streamGroupRoleId;
    private int _streamGroupSpokenCount;
    private StackPanel? _streamCardStack;
    private StackPanel? _streamBodyHost;
    private TextBox? _streamTextBlock;
    private Border? _streamLiveBadge;
    private Border? _streamProvenanceHost;
    private string _streamPrimaryRoleId = "lead";
    private string _streamTargetText = "";
    private int _streamShownLen;
    private double _streamCharBudget;
    private long _lastTickMs;
    private long _finishDeadlineMs;
    private bool _streamFinalizing;
    private JsonObject? _streamPendingFinalRun;
    private StackPanel? _streamThoughtHost;
    private Border? _streamThoughtBody;
    private ScrollViewer? _streamThoughtScroll;
    private TextBox? _streamThoughtText;
    private TextBlock? _streamThoughtLabel;
    private Ellipse? _streamThoughtDot;
    private bool _streamThoughtUserToggled;
    private bool _streamThoughtAutoCollapsed;
    private DateTime _streamThoughtStartUtc;
    private string _streamLastThought = "";
    private StackPanel? _streamSubagentHost;
    private string _streamSubagentLastSig = "";
    private readonly Dictionary<string, BitmapImage> _artifactImageCache = new(StringComparer.Ordinal);
    private readonly Dictionary<string, byte[]> _artifactBytesCache = new(StringComparer.Ordinal);
    private Border _recentBox = null!;
    private Button _toolsHubBtn = null!;
    private Popup _toolsHubPopup = null!;
    private WrapPanel _activeCapsRow = null!;
    private bool _showSidebarDescriptions = false;
    private bool _showFollowupSuggestions = false;
    private bool _teamSectionExpanded = false; // 专业团队抽屉默认收起，突出「总管」主角叙事

    // 自动化验收诊断计数（验证流式吐字期间零全量重建、零闪烁）
    public int SidebarRendersForTest { get; private set; }
    internal int RenderedTurnCountForTest => _renderedTurnNodes.Count;
    internal int LoadedTurnCountForTest => _conversationRuns.Count;
    internal bool IsInboxReadyForTest => _drawerKind == "inbox" && !_inboxBusy && _lastInboxPage != null;
    public int FullMessageRebuildCountForTest { get; private set; }
    public int InPlaceStreamUpdateCountForTest { get; private set; }
    public int TypewriterTickAdvanceCountForTest { get; private set; }
    public string ActiveStreamDisplayedTextForTest => _streamTextBlock?.Text ?? "";
    public bool IsTypewriterRunningForTest => _typewriterTimer.IsEnabled;

    public MainWindow(EngineClient engine, bool isAutoTest = false)
    {
        Engine = engine;
        _isAutoTest = isAutoTest;
        UiTheme.LoadSavedTheme(engine.DataDir);
        AvatarAppearanceStore.Load(engine.DataDir);
        _typingIdleTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1100) };
        _typingIdleTimer.Tick += (_, _) =>
        {
            _typingIdleTimer.Stop();
            _heroMascotAvatar?.SetTypingActive(false);
        };
        VoiceEngine = new HeadlessVoiceEngine(engine);
        VoiceEngine.BindNativeAgentHooks(
            ResolveVoiceCallerProfile,
            SubmitNativeVoiceTurnAsync,
            onHistoryUpdated: () => Dispatcher.BeginInvoke(async () =>
            {
                try { await OpenConversationAsync(CurrentView, CurrentSession); } catch { }
            }));
        Pet = new PetWindow();
        Pet.WakeRequested += () => BringToFrontAndFocus(preferCompact: true);
        TrayService = new TrayAndHotkeyService(this, engine.DataDir, disableForAutomatedTest: isAutoTest);
        _showSidebarDescriptions = TrayService.ShowDescriptions;
        _showFollowupSuggestions = TrayService.ShowFollowups;
        TrayService.OpenMainRequested += () => Dispatcher.Invoke(() => BringToFrontAndFocus(preferCompact: false));
        TrayService.ToggleQuickWakeRequested += () => Dispatcher.Invoke(() =>
        {
            if (IsVisible && IsActive && WindowState != WindowState.Minimized)
            {
                Hide();
            }
            else
            {
                BringToFrontAndFocus(preferCompact: false);
            }
        });
        TrayService.OpenVoiceRequested += () => Dispatcher.Invoke(async () =>
        {
            BringToFrontAndFocus(preferCompact: false);
            await OpenVoiceStudioAsync();
        });
        TrayService.OpenModeRequested += mode => Dispatcher.Invoke(() =>
        {
            SetShellMode(mode);
            if (mode != "pet") BringToFrontAndFocus(preferCompact: mode == "compact");
        });
        TrayService.ExitRequested += () => Dispatcher.Invoke(ForceRealExit);

        Title = "StarBot · 星穹小伴";
        Width = 1260;
        Height = 850;
        MinWidth = 860;
        MinHeight = 600;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = UiTheme.WarmPaper;
        FontFamily = UiTheme.BodyFont;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        TextOptions.SetTextRenderingMode(this, TextRenderingMode.ClearType);
        UseLayoutRounding = true;

        // Custom borderless native WindowChrome (zero white system titlebar!)
        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = 34,
            CornerRadius = new CornerRadius(14),
            GlassFrameThickness = new Thickness(0),
            ResizeBorderThickness = new Thickness(6),
            UseAeroCaptionButtons = false,
        });

        var outerFrame = new Border
        {
            Background = UiTheme.WarmPaper,
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1),
            ClipToBounds = true,
        };
        _outerFrame = outerFrame;

        var outerHost = new Grid { ClipToBounds = true };
        var rootGrid = new Grid();
        _rootGrid = rootGrid;
        // 主页面默认隐藏杂乱的左侧 9 图标工具栏，全部优雅收拢至顶部简体中文菜单栏（工作区 / 视图 / 窗口）与设置中心
        _railCol = new ColumnDefinition { Width = new GridLength(0) };
        _sidebarCol = new ColumnDefinition { Width = new GridLength(SidebarWidth) };
        var stageCol = new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) };
        _drawerCol = new ColumnDefinition { Width = new GridLength(0) };
        rootGrid.ColumnDefinitions.Add(_railCol);
        rootGrid.ColumnDefinitions.Add(_sidebarCol);
        rootGrid.ColumnDefinitions.Add(stageCol);
        rootGrid.ColumnDefinitions.Add(_drawerCol);

        // =====================================================================
        // COLUMN 0: Architectural Obsidian Icon Rail (Linear / Cursor Style)
        // =====================================================================
        var railBorder = new Border
        {
            Background = UiTheme.PineRail,
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(0, 0, 1, 0),
            Padding = new Thickness(5, 12, 5, 10),
        };
        var railDock = new DockPanel();

        // Brand Star Emblem at Top（极简无彩徽标 · 点击呼出 Ctrl+K 极速指令面板）
        var crest = new Border
        {
            Width = 34,
            Height = 34,
            CornerRadius = new CornerRadius(9),
            Background = UiTheme.CardSoft,
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 2, 0, 14),
            Cursor = Cursors.Hand,
            ToolTip = "StarBot 极速指令面板（Ctrl+K）",
            Child = UiTheme.CreateVectorIcon("sparkles", UiTheme.InkPrimary, 16),
        };
        WindowChrome.SetIsHitTestVisibleInChrome(crest, true);
        UiMotion.AttachSpring(crest, 1.05, 0.95);
        crest.MouseEnter += (_, _) => { crest.Background = UiTheme.CardHover; crest.BorderBrush = UiTheme.LineStrong; };
        crest.MouseLeave += (_, _) => { crest.Background = UiTheme.CardSoft; crest.BorderBrush = UiTheme.LineBorder; };
        crest.MouseLeftButtonUp += async (_, e) =>
        {
            e.Handled = true;
            await OpenCommandPaletteAsync();
        };
        _brandCrest = crest;
        DockPanel.SetDock(crest, Dock.Top);
        railDock.Children.Add(crest);

        var railBottom = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom };
        Button? moreNavBtn = null;
        moreNavBtn = CreateRailButton("settings", "更多", () =>
        {
            var cm = new ContextMenu
            {
                Background = UiTheme.CardWhite,
                Foreground = UiTheme.InkPrimary,
                BorderBrush = UiTheme.LineStrong,
            };
            var mApi = new MenuItem { Header = "🔑 配置官方 API 与模型（选厂商填 Key 即用）", Foreground = UiTheme.Lagoon };
            mApi.Click += (_, _) => OpenRoleEditor(createNew: false, preferApiMode: true);
            var mExt = new MenuItem { Header = "🔌 扩展中心（外部 MCP · Skills · 本地知识库）", Foreground = UiTheme.InkPrimary };
            mExt.Click += (_, _) => OpenExtensionsCenter("mcp");
            var mAutoJobs = new MenuItem { Header = "⏰ 定时自动化与文件夹监听值守", Foreground = UiTheme.InkPrimary };
            mAutoJobs.Click += (_, _) => OpenAutomationCenter();
            var mSafety = new MenuItem { Header = "🛡️ 文件 Diff 回滚 · 权限白名单 · 审计日志", Foreground = UiTheme.InkPrimary };
            mSafety.Click += (_, _) => OpenSafetyCenter("diff");
            var mRelay = new MenuItem { Header = "📡 平板与云端关机接力设置", Foreground = UiTheme.InkPrimary };
            mRelay.Click += (_, _) => OpenRelayDialog();
            var mGuide = new MenuItem { Header = "🧭 30 秒新手玩法指南", Foreground = UiTheme.InkPrimary };
            mGuide.Click += (_, _) => OpenQuickGuide();
            var mMem = new MenuItem { Header = "🧠 小伴记忆本（查看与管理）", Foreground = UiTheme.InkPrimary };
            mMem.Click += (_, _) => OpenMemoryBook();
            var mRole = new MenuItem { Header = "编辑助手人设与模型连接", Foreground = UiTheme.InkPrimary };
            mRole.Click += (_, _) => OpenRoleEditor(createNew: false, preferApiMode: false);
            var mTray = new MenuItem
            {
                Header = "📌 点关闭时收进右下角托盘",
                IsCheckable = true,
                IsChecked = TrayService.MinimizeToTray,
                Foreground = UiTheme.InkPrimary,
            };
            mTray.Click += (_, _) => TrayService.SetMinimizeToTray(mTray.IsChecked);
            string hkLabel = string.IsNullOrEmpty(TrayService.ActiveHotkeyLabel) ? "Alt+Space" : TrayService.ActiveHotkeyLabel;
            var mHk = new MenuItem
            {
                Header = $"⚡ 全局随时唤起快捷键（{hkLabel}）",
                IsCheckable = true,
                IsChecked = TrayService.GlobalHotkeyEnabled,
                Foreground = UiTheme.InkPrimary,
            };
            mHk.Click += (_, _) => TrayService.SetGlobalHotkeyEnabled(mHk.IsChecked);
            var mAuto = new MenuItem
            {
                Header = "🚀 开机自动启动星穹小伴",
                IsCheckable = true,
                IsChecked = TrayService.IsAutoStartEnabled(),
                Foreground = UiTheme.InkPrimary,
            };
            mAuto.Click += (_, _) =>
            {
                if (!TrayService.SetAutoStart(mAuto.IsChecked))
                {
                    ShowNotice("暂时未能修改开机自启设置。");
                }
            };
            var mMach = new MenuItem { Header = "🧰 电脑文件夹工具（进阶）", Foreground = UiTheme.InkSecondary };
            mMach.Click += async (_, _) => await OpenConversationAsync("machine");
            var mExit = new MenuItem { Header = "✖ 彻底退出星穹小伴", Foreground = UiTheme.DangerText };
            mExit.Click += (_, _) => ForceRealExit();
            cm.Items.Add(mApi);
            cm.Items.Add(mExt);
            cm.Items.Add(mAutoJobs);
            cm.Items.Add(mSafety);
            cm.Items.Add(mRelay);
            cm.Items.Add(mGuide);
            cm.Items.Add(mMem);
            cm.Items.Add(mRole);
            cm.Items.Add(new Separator());
            cm.Items.Add(mTray);
            cm.Items.Add(mHk);
            cm.Items.Add(mAuto);
            cm.Items.Add(new Separator());
            cm.Items.Add(mMach);
            cm.Items.Add(mExit);
            cm.PlacementTarget = moreNavBtn;
            cm.IsOpen = true;
        });
        railBottom.Children.Add(moreNavBtn);
        DockPanel.SetDock(railBottom, Dock.Bottom);
        railDock.Children.Add(railBottom);

        var railTopStack = new StackPanel();
        railTopStack.Children.Add(CreateRailButton("message", "主台", async () =>
        {
            if (CurrentView == "machine") await OpenConversationAsync("role:lead");
            SetDrawer("");
        }));

        railTopStack.Children.Add(CreateRailButton("bolt", "批量", () => OpenBatchMapReduceCenter()));
        railTopStack.Children.Add(CreateRailButton("plug", "扩展", () => OpenExtensionsCenter("mcp")));
        railTopStack.Children.Add(CreateRailButton("clock", "自动", OpenAutomationCenter));
        railTopStack.Children.Add(CreateRailButton("shield", "变更", () => OpenSafetyCenter("diff")));
        railTopStack.Children.Add(CreateRailButton("globe", "浏览", OpenBrowserCenter));
        railTopStack.Children.Add(CreateRailButton("brain", "记忆", OpenMemoryBook));

        var inboxGrid = new Grid();
        inboxGrid.Children.Add(CreateRailButton("list", "进度", () => SetDrawer(_drawerKind == "inbox" ? "" : "inbox")));
        _inboxCountText = new TextBlock { Text = "0", FontSize = 9.5, FontWeight = FontWeights.Bold, Foreground = UiTheme.BrushHex("#09090B") };
        _inboxBadge = new Border
        {
            Background = UiTheme.InkPrimary,
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(4.5, 0.5, 4.5, 0.5),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 2, 3, 0),
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false,
            Child = _inboxCountText,
        };
        inboxGrid.Children.Add(_inboxBadge);
        railTopStack.Children.Add(inboxGrid);
        railDock.Children.Add(railTopStack);

        railBorder.Child = railDock;
        Grid.SetColumn(railBorder, 0);
        rootGrid.Children.Add(railBorder);

        // =====================================================================
        // COLUMN 1: 极致减法纯中性灰侧栏（克制窄栏 · 底部磨砂羽化 · 无硬边界）
        // =====================================================================
        var sidebarBorder = _sidebarSurface = new Border
        {
            Width = SidebarWidth, HorizontalAlignment = HorizontalAlignment.Left,
            ClipToBounds = true, RenderTransform = _sidebarSlide,
            Background = UiTheme.LinenSidebar,
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(0, 0, 1, 0),
        };
        var sideGrid = new Grid();
        sideGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Title + Search Icon + Add
        sideGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Optional Groups Tabs (only when groups exist)
        sideGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // Contacts
        sideGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Minimal Footer

        var sideHead = new DockPanel { Margin = new Thickness(14, 14, 10, 10) };
        var sideHeadActions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

        var quickSearchIconBtn = SidebarShortcut("search", "搜索", "Ctrl K");
        quickSearchIconBtn.ToolTip = "搜索助手、聊天记录或快捷指令 (Ctrl+K)";
        quickSearchIconBtn.Click += async (_, _) => await OpenCommandPaletteAsync();
        WindowChrome.SetIsHitTestVisibleInChrome(quickSearchIconBtn, true);

        var addMenuBtn = UiTheme.CreatePillButton("", quiet: true);
        addMenuBtn.Content = UiTheme.CreateVectorIcon("plus", UiTheme.InkMuted, 13);
        addMenuBtn.Width = 26;
        addMenuBtn.Height = 26;
        addMenuBtn.Padding = new Thickness(0);
        addMenuBtn.ToolTip = "新建对话、专员助手或协作群聊";
        addMenuBtn.Click += (_, _) =>
        {
            var cm = new ContextMenu
            {
                Background = UiTheme.CardWhite,
                Foreground = UiTheme.InkPrimary,
                BorderBrush = UiTheme.LineStrong,
            };
            var m0 = new MenuItem { Header = "＋ 开启新话题", Foreground = UiTheme.InkPrimary };
            m0.Click += async (_, _) => await ChangeSessionAsync("new");
            var m1 = new MenuItem { Header = "＋ 新建助手", Foreground = UiTheme.InkPrimary };
            m1.Click += (_, _) => OpenQuickCreateBot();
            var m2 = new MenuItem { Header = "＋ 新建群聊", Foreground = UiTheme.InkPrimary };
            m2.Click += (_, _) => OpenGroupEditor(null);
            var mP2p = new MenuItem { Header = "＋ P2P 加密群聊（匹配码直连）", Foreground = UiTheme.InkPrimary };
            mP2p.Click += (_, _) => OpenP2pChatDialog();
            var m3 = new MenuItem { Header = "设置…", Foreground = UiTheme.InkSecondary };
            m3.Click += (_, _) => OpenUnifiedSettings("general");
            cm.Items.Add(m0);
            cm.Items.Add(m1);
            cm.Items.Add(m2);
            cm.Items.Add(mP2p);
            cm.Items.Add(new Separator());
            cm.Items.Add(m3);
            cm.PlacementTarget = addMenuBtn;
            cm.IsOpen = true;
        };
        WindowChrome.SetIsHitTestVisibleInChrome(addMenuBtn, true);
        var progressBtn = _taskShortcut = SidebarShortcut("list", "任务进度", "Ctrl J");
        progressBtn.ToolTip = "任务进度 (Ctrl+J)";
        System.Windows.Automation.AutomationProperties.SetName(progressBtn, "任务进度");
        progressBtn.Click += (_, _) => SetDrawer(_drawerKind == "inbox" ? "" : "inbox");
        WindowChrome.SetIsHitTestVisibleInChrome(progressBtn, true);
        System.Windows.Automation.AutomationProperties.SetName(addMenuBtn, "新建话题、助手或群聊");
        sideHeadActions.Children.Add(addMenuBtn);
        DockPanel.SetDock(sideHeadActions, Dock.Right);
        sideHead.Children.Add(sideHeadActions);

        var brandRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        brandRow.Children.Add(new Border
        {
            Width = 24, Height = 24, Background = UiTheme.PrimaryBtnBg,
            CornerRadius = new CornerRadius(7), Margin = new Thickness(0, 0, 9, 0),
            Child = UiTheme.CreateVectorIcon("sparkles", UiTheme.PrimaryBtnFg, 14),
        });
        brandRow.Children.Add(new TextBlock
        {
            Text = "StarBot",
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            Foreground = UiTheme.InkPrimary,
            VerticalAlignment = VerticalAlignment.Center,
        });
        sideHead.Children.Add(brandRow);
        Grid.SetRow(sideHead, 0);
        sideGrid.Children.Add(sideHead);

        // 保留隐藏的搜索框引用兼容历史搜索逻辑；侧栏视觉上不再常驻大块方框，由顶部放大镜 / Ctrl+K 统一承接
        var filterStack = new StackPanel { Margin = new Thickness(10, 0, 10, 8) };
        filterStack.Children.Add(quickSearchIconBtn);
        filterStack.Children.Add(progressBtn);
        _searchBox = UiTheme.CreateInputBox("");
        _searchBox.Visibility = Visibility.Collapsed;
        _searchBox.TextChanged += (_, _) =>
        {
            string rawQ = _searchBox.Text.Trim();
            if (string.IsNullOrEmpty(rawQ))
            {
                _searchDebounceTimer?.Stop();
                _searchHistoryHits = new JsonArray();
                _searchLastQuery = "";
            }
            else if (_searchDebounceTimer != null)
            {
                _searchDebounceTimer.Stop();
                _searchDebounceTimer.Start();
            }
            RenderContacts();
        };
        filterStack.Children.Add(_searchBox);

        // 仅当存在群聊时按需显示轻量「助手 / 群聊」切换条，零群聊时自动隐身保持侧栏纯净
        var tabsDock = new DockPanel { Margin = new Thickness(0, 10, 0, 0), Visibility = Visibility.Collapsed };
        _sidebarTabsDock = tabsDock;
        var selector = new Grid { HorizontalAlignment = HorizontalAlignment.Left };
        var segRow = new StackPanel { Orientation = Orientation.Horizontal };
        _tabPrivateBtn = DirectoryButton("助手", "private");
        _tabGroupsBtn = DirectoryButton("群聊", "groups");
        segRow.Children.Add(_tabPrivateBtn);
        segRow.Children.Add(_tabGroupsBtn);
        selector.Children.Add(new Border
        {
            Width = DirectoryTabWidth,
            Background = UiTheme.CardWhite, BorderThickness = new Thickness(1), BorderBrush = UiTheme.LineBorder,
            CornerRadius = new CornerRadius(7),
            HorizontalAlignment = HorizontalAlignment.Left,
            RenderTransform = _directorySlider,
            IsHitTestVisible = false,
        });
        selector.Children.Add(segRow);
        tabsDock.Children.Add(new Border
        {
            Background = UiTheme.SurfaceChipHover, Padding = new Thickness(3),
            CornerRadius = new CornerRadius(9), Child = selector,
        });
        UpdateDirectoryTabs();
        filterStack.Children.Add(tabsDock);
        Grid.SetRow(filterStack, 1);
        sideGrid.Children.Add(filterStack);

        _contactsList = new StackPanel { Margin = new Thickness(9, 0, 9, 0) };
        var railItems = new StackPanel { Margin = new Thickness(0, 0, 0, 22) };
        railItems.Children.Add(_contactsList);
        var contactsScroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = railItems,
        };
        UiMotion.AttachSmoothScroll(contactsScroll);
        var contactsLayer = new Grid();
        contactsLayer.Children.Add(contactsScroll);
        // Croli 同款侧栏底部柔光羽化遮罩（sidebar-footer-frost）：滚过底部的列表自然融入底部栏，告别生硬横线
        _sidebarFrostOverlay = new Border
        {
            Height = 28,
            VerticalAlignment = VerticalAlignment.Bottom,
            IsHitTestVisible = false,
            Background = BuildSidebarFrostBrush(),
        };
        contactsLayer.Children.Add(_sidebarFrostOverlay);
        Grid.SetRow(contactsLayer, 2);
        sideGrid.Children.Add(contactsLayer);

        var recentBox = new Border
        {
            BorderThickness = new Thickness(0, 1, 0, 0), BorderBrush = UiTheme.LineBorder,
            Margin = new Thickness(9, 12, 9, 0), Padding = new Thickness(0, 9, 0, 0),
            Visibility = Visibility.Collapsed,
        };
        _recentBox = recentBox;
        var recentOuter = new StackPanel();
        var recentHead = new DockPanel { Margin = new Thickness(9, 0, 0, 4) };
        var importSessMiniBtn = UiTheme.CreatePillButton("导入", quiet: true);
        importSessMiniBtn.Padding = new Thickness(6, 1.5, 6, 1.5);
        importSessMiniBtn.FontSize = 11.6;
        importSessMiniBtn.Foreground = UiTheme.InkMuted;
        importSessMiniBtn.ToolTip = "从本机 Codex / Claude Code / DeepSeek / Antigravity 导入历史会话";
        importSessMiniBtn.Click += (_, _) => OpenSessionImportDialog();
        DockPanel.SetDock(importSessMiniBtn, Dock.Right);
        recentHead.Children.Add(importSessMiniBtn);
        recentHead.Children.Add(new TextBlock
        {
            Text = "最近会话",
            FontSize = 11.8,
            FontWeight = FontWeights.Medium,
            Foreground = UiTheme.InkMuted,
            VerticalAlignment = VerticalAlignment.Center,
        });
        recentOuter.Children.Add(recentHead);
        _recentList = new StackPanel();
        recentOuter.Children.Add(_recentList);
        recentBox.Child = recentOuter;
        railItems.Children.Add(recentBox);

        var sideFooter = new Border
        {
            BorderThickness = new Thickness(0, 1, 0, 0), BorderBrush = UiTheme.LineBorder,
            Padding = new Thickness(10, 10, 10, 10),
        };
        var footerDock = new DockPanel();
        var quickGuideBtn = UiTheme.CreatePillButton("", quiet: true);
        quickGuideBtn.Content = UiTheme.CreateIconText("sparkles", "引导", UiTheme.InkSecondary, UiTheme.InkSecondary, 13, 12.3);
        quickGuideBtn.Padding = new Thickness(7, 3.5, 7, 3.5);
        quickGuideBtn.ToolTip = "查看新手引导与模型连接";
        quickGuideBtn.Click += (_, _) => OpenOnboardingWizard(0);
        DockPanel.SetDock(quickGuideBtn, Dock.Left);
        footerDock.Children.Add(quickGuideBtn);

        var footerRightOps = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        _themeToggleBtn = UiTheme.CreatePillButton("", quiet: true);
        _themeToggleBtn.Width = 26;
        _themeToggleBtn.Height = 26;
        _themeToggleBtn.Padding = new Thickness(0);
        _themeToggleBtn.Margin = new Thickness(0, 0, 2, 0);
        RefreshThemeToggleIcon();
        _themeToggleBtn.Click += (_, _) => ApplyThemeMode(!UiTheme.IsLightTheme);

        var quickSettingsBtn = UiTheme.CreatePillButton("", quiet: true);
        quickSettingsBtn.Content = UiTheme.CreateIconText("settings", "设置", UiTheme.InkSecondary, UiTheme.InkSecondary, 13, 12.3);
        quickSettingsBtn.Padding = new Thickness(7, 3.5, 7, 3.5);
        quickSettingsBtn.ToolTip = "设置    Ctrl+,";
        quickSettingsBtn.Click += (_, _) => OpenUnifiedSettings("general");
        footerRightOps.Children.Add(_themeToggleBtn);
        footerRightOps.Children.Add(quickSettingsBtn);
        DockPanel.SetDock(footerRightOps, Dock.Right);
        footerDock.Children.Add(footerRightOps);

        var envRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
        _liveStatusDot = new Ellipse { Width = 6, Height = 6, Fill = UiTheme.Emerald, Visibility = Visibility.Collapsed };
        _liveStatusText = new TextBlock { Text = "", FontSize = 10.6, Foreground = UiTheme.InkMuted, Visibility = Visibility.Collapsed };
        envRow.Children.Add(_liveStatusDot);
        envRow.Children.Add(_liveStatusText);
        footerDock.Children.Add(envRow);
        sideFooter.Child = footerDock;
        Grid.SetRow(sideFooter, 3);
        sideGrid.Children.Add(sideFooter);

        sidebarBorder.Child = sideGrid;
        Grid.SetColumn(sidebarBorder, 1);
        Grid.SetColumnSpan(sidebarBorder, 2);
        Panel.SetZIndex(sidebarBorder, 1);
        rootGrid.Children.Add(sidebarBorder);

        // =====================================================================
        // COLUMN 2: Open Spatial Starfield Conversation Stage
        // =====================================================================
        var stageHost = new Grid { ClipToBounds = true };
        _stageHost = stageHost;

        var stageGrid = new Grid();
        _stageGrid = stageGrid;
        stageGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Window Caption + Compact Bar
        stageGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Room Header
        stageGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // Messages / Empty Hero Top
        stageGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Floating Composer (+ Hero Chips)
        _heroBottomSpacerRow = new RowDefinition { Height = new GridLength(0) }; // Golden-ratio bottom breathing space when empty hero
        stageGrid.RowDefinitions.Add(_heroBottomSpacerRow);

        // 窗口最顶部通栏简体中文极简菜单栏（星穹小伴 / 工作区 / 视图 / 窗口 + 窗口最小化/最大化/关闭按钮）
        var topMenuBar = BuildTopMenuBar();

        // 极简高定单行顶栏：空对话时隐去边框与冗余身份卡，有对话时丝滑呈现
        var roomHeaderBorder = new Border
        {
            Background = Brushes.Transparent,
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(0),
            Margin = new Thickness(0),
            Padding = new Thickness(14, 10, 16, 8),
        };
        _roomHeaderBorder = roomHeaderBorder;
        var roomHeadStack = new StackPanel();
        var topIdentityDock = new DockPanel();

        var rightActions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        _stageRightActions = rightActions;

        _cloudPcTopBtn = UiTheme.CreatePillButton("", quiet: true);
        _cloudPcTopBtn.Content = UiTheme.CreateIconText("monitor", "Bot 的电脑", UiTheme.InkSecondary, UiTheme.InkSecondary, 13, 12.3);
        _cloudPcTopBtn.Padding = new Thickness(9, 4, 9, 4);
        _cloudPcTopBtn.Margin = new Thickness(0, 0, 2, 0);
        _cloudPcTopBtn.ToolTip = "展开或收起右侧 Bot 的电脑实时画面";
        _cloudPcTopBtn.Click += (_, _) => ToggleCloudPcView();

        var voiceTopBtn = UiTheme.CreatePillButton("", quiet: true);
        voiceTopBtn.Content = UiTheme.CreateIconText("phone", "语音", UiTheme.InkSecondary, UiTheme.InkSecondary, 13, 12.3);
        voiceTopBtn.Padding = new Thickness(9, 4, 9, 4);
        _voiceTopBtn = voiceTopBtn;
        voiceTopBtn.Margin = new Thickness(0, 0, 2, 0);
        voiceTopBtn.ToolTip = "打开实时语音通话";
        voiceTopBtn.Click += async (_, _) => await OpenVoiceStudioAsync();

        _teamGroupBtn = UiTheme.CreatePillButton("", quiet: true);
        _teamGroupBtn.Visibility = Visibility.Collapsed;

        var detailsTopBtn = UiTheme.CreatePillButton("", quiet: true);
        detailsTopBtn.Content = UiTheme.CreateIconText("layers", "产物", UiTheme.InkSecondary, UiTheme.InkSecondary, 13, 12.3);
        detailsTopBtn.Padding = new Thickness(9, 4, 9, 4);
        detailsTopBtn.ToolTip = "展开右侧面板查看任务执行日志与交付产物";
        detailsTopBtn.Click += (_, _) =>
        {
            _detailRun = _currentRun;
            _drawerShowResult = false;
            SetDrawer(_drawerKind == "details" ? "" : "details");
        };
        System.Windows.Automation.AutomationProperties.SetName(_cloudPcTopBtn, "Bot 的电脑");
        System.Windows.Automation.AutomationProperties.SetName(voiceTopBtn, "语音");
        System.Windows.Automation.AutomationProperties.SetName(detailsTopBtn, "产物");
        rightActions.Children.Add(_cloudPcTopBtn);
        rightActions.Children.Add(voiceTopBtn);
        rightActions.Children.Add(detailsTopBtn);
        DockPanel.SetDock(rightActions, Dock.Right);
        topIdentityDock.Children.Add(rightActions);

        // 极简无框会话标题选择钮（仅开聊态可见，悬停轻现微灰底，零编号零粗框）
        _sessionPickerText = new TextBlock
        {
            Text = "新会话 ▾",
            FontFamily = UiTheme.BodyFont,
            FontSize = 12.6,
            Foreground = UiTheme.InkSecondary,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _sessionPickerBtn = UiTheme.CreatePillButton("", quiet: true);
        _sessionPickerBtn.Content = _sessionPickerText;
        _sessionPickerBtn.Background = Brushes.Transparent;
        _sessionPickerBtn.BorderBrush = Brushes.Transparent;
        _sessionPickerBtn.Padding = new Thickness(7, 3, 7, 3);
        _sessionPickerBtn.Margin = new Thickness(6, 0, 0, 0);
        _sessionPickerBtn.MaxWidth = 220;
        _sessionPickerBtn.HorizontalAlignment = HorizontalAlignment.Left;
        _sessionPickerBtn.VerticalAlignment = VerticalAlignment.Center;
        _sessionPickerBtn.ToolTip = "切换会话、新建会话、压缩或清空当前上下文";

        _sessionPopup = new Popup
        {
            AllowsTransparency = true,
            Placement = PlacementMode.Bottom,
            PlacementTarget = _sessionPickerBtn,
            StaysOpen = false,
        };
        _sessionListStack = new StackPanel();
        var newSessionBtn = UiTheme.CreatePillButton("", lagoon: true);
        newSessionBtn.Content = UiTheme.CreateIconText("plus", "开启新话题", UiTheme.Lagoon, UiTheme.Lagoon, 12, 12, FontWeights.SemiBold);
        newSessionBtn.Padding = new Thickness(10, 6, 10, 6);
        newSessionBtn.Margin = new Thickness(2, 2, 2, 8);
        newSessionBtn.HorizontalAlignment = HorizontalAlignment.Stretch;
        newSessionBtn.Click += async (_, _) =>
        {
            _sessionPopup.IsOpen = false;
            await ChangeSessionAsync("new");
        };

        _resetCtxBtn = UiTheme.CreatePillButton("", quiet: true);
        _resetCtxBtn.Content = UiTheme.CreateIconText("broom", "忘掉上文", UiTheme.InkSecondary, UiTheme.InkSecondary, 12, 11.6);
        _resetCtxBtn.Padding = new Thickness(9, 5, 9, 5);
        _resetCtxBtn.ToolTip = "保留聊天记录，但让小伙伴从下面开始忘掉之前的话题重新聊";
        _resetCtxBtn.Click += async (_, _) =>
        {
            _sessionPopup.IsOpen = false;
            await ChangeSessionAsync("reset");
        };

        _deleteSessionBtn = UiTheme.CreatePillButton("", quiet: true);
        _deleteSessionBtn.Content = UiTheme.CreateIconText("trash", "删掉话题", UiTheme.DangerText, UiTheme.DangerText, 12, 11.6);
        _deleteSessionBtn.Padding = new Thickness(9, 5, 9, 5);
        _deleteSessionBtn.ToolTip = "把当前这个话题和里面的聊天记录删掉";
        _deleteSessionBtn.Click += async (_, _) =>
        {
            _sessionPopup.IsOpen = false;
            await DeleteSessionAsync(CurrentSession);
        };

        var compactCtxBtn = UiTheme.CreatePillButton("🗜 压缩", quiet: true);
        compactCtxBtn.Padding = new Thickness(7, 5, 7, 5);
        compactCtxBtn.FontSize = 11.4;
        compactCtxBtn.Foreground = UiTheme.Lagoon;
        compactCtxBtn.ToolTip = "把本会话长历史压缩为轻量纪要，释放上下文窗口继续干活";
        compactCtxBtn.Click += async (_, _) =>
        {
            _sessionPopup.IsOpen = false;
            try
            {
                var res = await Engine.PostAsync("/api/sessions", new JsonObject
                {
                    ["room"] = CurrentView,
                    ["session"] = CurrentSession,
                    ["action"] = "compact",
                });
                int n = res["archived_turns"]?.GetValue<int>() ?? 0;
                await OpenConversationAsync(CurrentView, CurrentSession);
                ShowNotice($"🗜 已将前 {n} 轮对话压缩为轻量上下文纪要，可继续无缝工作。", "info");
            }
            catch (Exception ex) { ShowNotice(ex.Message); }
        };

        var sessFooterGrid = new System.Windows.Controls.Primitives.UniformGrid { Columns = 3, Margin = new Thickness(2, 6, 2, 1) };
        sessFooterGrid.Children.Add(compactCtxBtn);
        sessFooterGrid.Children.Add(_resetCtxBtn);
        sessFooterGrid.Children.Add(_deleteSessionBtn);

        var sessPopBody = new StackPanel();
        sessPopBody.Children.Add(newSessionBtn);
        sessPopBody.Children.Add(new ScrollViewer
        {
            MaxHeight = 220,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = _sessionListStack,
        });
        sessPopBody.Children.Add(new Border
        {
            Height = 1,
            Background = UiTheme.LineBorder,
            Margin = new Thickness(6, 7, 6, 2),
        });
        sessPopBody.Children.Add(sessFooterGrid);

        var sessPopCard = new Border
        {
            Background = UiTheme.CardWhite,
            BorderBrush = UiTheme.LineStrong,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(8),
            MinWidth = 264,
            MaxWidth = 340,
            Margin = new Thickness(0, 6, 0, 0),
            Effect = new DropShadowEffect { BlurRadius = 24, ShadowDepth = 6, Opacity = 0.28, Color = Colors.Black },
            Child = sessPopBody,
        };
        _sessionPopup.Child = sessPopCard;
        _sessionPickerBtn.Click += (_, _) =>
        {
            _sessionPopup.IsOpen = !_sessionPopup.IsOpen;
            if (_sessionPopup.IsOpen) UiMotion.PopOpen(sessPopCard);
        };

        var leftIdentity = new DockPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0), LastChildFill = true };
        var sidebarToggleBtn = UiTheme.CreatePillButton("", quiet: true);
        _sidebarToggleBtn = sidebarToggleBtn;
        sidebarToggleBtn.Content = UiTheme.CreateVectorIcon("panel", UiTheme.InkMuted, 13.5);
        sidebarToggleBtn.Width = 28;
        sidebarToggleBtn.Height = 28;
        sidebarToggleBtn.Padding = new Thickness(0);
        sidebarToggleBtn.Margin = new Thickness(0, 0, 8, 0);
        sidebarToggleBtn.ToolTip = "展开 / 收起左侧助手栏（专注模式）";
        sidebarToggleBtn.Click += (_, _) => ToggleSidebar();
        DockPanel.SetDock(sidebarToggleBtn, Dock.Left);
        leftIdentity.Children.Add(sidebarToggleBtn);

        _headerAvatarHost = new Border { Margin = new Thickness(0, 0, 9, 0), VerticalAlignment = VerticalAlignment.Center, Child = new AvatarControl("lead", 32, roleId: "lead") };
        var titleStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var titleTopRow = new DockPanel { VerticalAlignment = VerticalAlignment.Center, LastChildFill = true };
        _stageTitle = new TextBlock
        {
            Text = "总管",
            FontSize = 14.4,
            FontWeight = FontWeights.SemiBold,
            Foreground = UiTheme.InkPrimary,
            VerticalAlignment = VerticalAlignment.Center,
            MaxWidth = 140,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        DockPanel.SetDock(_stageTitle, Dock.Left);
        titleTopRow.Children.Add(_stageTitle);
        titleTopRow.Children.Add(_sessionPickerBtn);
        _stageSubtitle = new TextBlock
        {
            Text = "",
            FontSize = 11.2,
            Foreground = UiTheme.InkMuted,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Visibility = Visibility.Collapsed,
        };
        titleStack.Children.Add(titleTopRow);
        titleStack.Children.Add(_stageSubtitle);
        _headerIdentityGroup = new DockPanel { VerticalAlignment = VerticalAlignment.Center };
        _headerIdentityGroup.Children.Add(_headerAvatarHost);
        _headerIdentityGroup.Children.Add(titleStack);
        leftIdentity.Children.Add(_headerIdentityGroup);
        topIdentityDock.Children.Add(leftIdentity);
        roomHeadStack.Children.Add(topIdentityDock);

        // Non-Blocking Live Background Voice Call Bar (allows chatting & working freely during voice calls!)
        _liveVoiceBar = new Border
        {
            Background = UiTheme.LagoonCardBg,
            BorderBrush = UiTheme.LagoonCardBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(12, 7, 12, 7),
            Margin = new Thickness(0, 8, 0, 0),
            Visibility = Visibility.Collapsed,
        };
        var liveVoiceDock = new DockPanel { LastChildFill = true };
        var liveVoiceActions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var expandVoiceBtn = UiTheme.CreatePillButton("展开语音窗", quiet: false);
        expandVoiceBtn.Padding = new Thickness(10, 3, 10, 3);
        expandVoiceBtn.Margin = new Thickness(8, 0, 6, 0);
        expandVoiceBtn.Click += async (_, _) => await OpenVoiceStudioAsync();

        var quickHangupBtn = UiTheme.CreatePillButton("挂断");
        quickHangupBtn.Padding = new Thickness(10, 3, 10, 3);
        quickHangupBtn.Foreground = UiTheme.DangerText;
        quickHangupBtn.Background = UiTheme.DangerSoft;
        quickHangupBtn.BorderBrush = UiTheme.BrushHex("#882947");
        quickHangupBtn.Click += async (_, _) => await VoiceEngine.HangUpAsync();

        liveVoiceActions.Children.Add(expandVoiceBtn);
        liveVoiceActions.Children.Add(quickHangupBtn);
        DockPanel.SetDock(liveVoiceActions, Dock.Right);
        liveVoiceDock.Children.Add(liveVoiceActions);

        var liveBadge = new Border
        {
            Background = UiTheme.CardSoft,
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(9, 3, 9, 3),
            Margin = new Thickness(0, 0, 10, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = UiTheme.CreateStatusDotLabel("语音通话中", UiTheme.Emerald, UiTheme.InkPrimary, 11.2),
        };
        DockPanel.SetDock(liveBadge, Dock.Left);
        liveVoiceDock.Children.Add(liveBadge);

        _liveVoiceText = new TextBlock
        {
            Text = "后台通话进行中 · 可自由切换会话、打字或处理其他工作",
            FontSize = 12,
            Foreground = UiTheme.InkPrimary,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        liveVoiceDock.Children.Add(_liveVoiceText);
        _liveVoiceBar.Child = liveVoiceDock;
        roomHeadStack.Children.Add(_liveVoiceBar);

        roomHeaderBorder.Child = roomHeadStack;
        Grid.SetRow(roomHeaderBorder, 1);
        stageGrid.Children.Add(roomHeaderBorder);

        // Messages Stream
        _messagesPanel = new StackPanel { MaxWidth = 860, Margin = new Thickness(20, 14, 20, 14) };
        _messagesScroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = _messagesPanel,
        };
        var stopScroll = UiMotion.AttachSmoothScroll(_messagesScroll, shift => _shiftScrollTarget = shift);
        Grid.SetRow(_messagesScroll, 2);
        stageGrid.Children.Add(_messagesScroll);
        var latest = UiTheme.CreatePillButton("↓  回到最新");
        latest.VerticalAlignment = VerticalAlignment.Bottom;
        latest.HorizontalAlignment = HorizontalAlignment.Center;
        latest.Margin = new Thickness(0,0,0,9);
        latest.BorderBrush = UiTheme.LineStrong;
        latest.Visibility = Visibility.Collapsed;
        latest.Click += (_, _) =>
        {
            stopScroll();
            _messagesScroll.ScrollToEnd();
            _promptInput?.Focus();
        };
        _messagesScroll.ScrollChanged += (_, e) =>
        {
            if (e.OriginalSource != _messagesScroll) return;
            if (_deferredTurns != 0 && e.VerticalChange < 0 && Math.Abs(e.ExtentHeightChange) < .5 &&
                e.VerticalOffset <= e.ViewportHeight * 2.5)
                _ = RevealHistoryOnScrollAsync();
            latest.Visibility = _conversationRuns.Count > 0 && !IsMessagesNearBottom() ? Visibility.Visible : Visibility.Collapsed;
        };
        Grid.SetRow(latest, 2);
        stageGrid.Children.Add(latest);

        // 极简高定悬浮输入台（Claude Desktop × Linear 质感：空会话时黄金居中，开聊后平滑沉底）
        var composeOuter = new StackPanel { MaxWidth = 702, Margin = new Thickness(24, 0, 24, 16) };
        _composeOuter = composeOuter;

        // 轻量化无边框跟进建议胶囊（仅在空闲且有对话时柔和出现）
        _inChatMagicBar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 6),
            Visibility = Visibility.Collapsed,
        };
        var magicPrompts = new[]
        {
            ("继续深入", "请接着刚才的结论继续深入拆解关键细节与边界情况。"),
            ("补充验证", "请针对刚才的方案补充可执行的验证步骤或单元测试。"),
            ("精简总结", "请将上面的内容压缩成 3 条高密度执行要点。"),
        };
        foreach (var (mLabel, mFill) in magicPrompts)
        {
            var mBtn = UiTheme.CreatePillButton(mLabel, quiet: true);
            mBtn.FontSize = 11.2;
            mBtn.Foreground = UiTheme.InkMuted;
            mBtn.Padding = new Thickness(10, 3, 10, 3);
            mBtn.Margin = new Thickness(3, 0, 3, 0);
            mBtn.Background = UiTheme.CardSoft;
            mBtn.BorderBrush = UiTheme.LineBorder;
            mBtn.Click += (_, _) => FillHeroQuickPrompt(mFill);
            _inChatMagicBar.Children.Add(mBtn);
        }
        composeOuter.Children.Add(_inChatMagicBar);

        var composerShadow = new DropShadowEffect
        {
            BlurRadius = 22,
            ShadowDepth = 6,
            Opacity = UiTheme.IsLightTheme ? 0.08 : 0.28,
            Color = UiTheme.IsLightTheme ? Color.FromRgb(0x17, 0x17, 0x17) : Color.FromRgb(0, 0, 0),
        };
        var composerCard = new Border
        {
            Background = UiTheme.SurfaceComposer,
            BorderBrush = UiTheme.SurfaceComposerBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(20),
            Padding = new Thickness(18, 14, 14, 11),
            Effect = composerShadow,
        };
        _composerCard = composerCard;
        var compStack = new StackPanel();

        // Machine Mode Toolbar
        _machinePanel = new Border
        {
            Background = UiTheme.CardSoft,
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(10, 6, 10, 6),
            Margin = new Thickness(0, 0, 0, 8),
            Visibility = Visibility.Collapsed,
        };
        var machWrap = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        _machineToolCombo = new ComboBox { Width = 135, Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(8, 4, 8, 4) };
        _machineToolCombo.Items.Add(new ComboBoxItem { Content = "查看目录 (list)", Tag = "list" });
        _machineToolCombo.Items.Add(new ComboBoxItem { Content = "读取文本 (read)", Tag = "read" });
        _machineToolCombo.Items.Add(new ComboBoxItem { Content = "写入文本 (write)", Tag = "write" });
        _machineToolCombo.Items.Add(new ComboBoxItem { Content = "打开文件 (open)", Tag = "open" });
        _machineToolCombo.Items.Add(new ComboBoxItem { Content = "PowerShell 命令", Tag = "powershell" });
        _machineToolCombo.SelectedIndex = 0;
        _machineToolCombo.SelectionChanged += (_, _) => UpdateScopeUi();

        _machinePathInput = UiTheme.CreateInputBox();
        _machinePathInput.Width = 210;
        _machinePathInput.Text = ".";
        _machinePathInput.Margin = new Thickness(0, 0, 8, 0);

        _machineOverwriteCheck = new CheckBox
        {
            Content = "允许覆盖",
            Foreground = UiTheme.InkSecondary,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 10, 0),
            Visibility = Visibility.Collapsed,
        };

        _workspaceBtn = UiTheme.CreatePillButton("选择工作目录");
        _workspaceBtn.Padding = new Thickness(10, 4, 10, 4);
        _workspaceBtn.Click += async (_, _) => await ChooseWorkspaceFolderAsync();

        machWrap.Children.Add(_machineToolCombo);
        machWrap.Children.Add(_machinePathInput);
        machWrap.Children.Add(_machineOverwriteCheck);
        machWrap.Children.Add(_workspaceBtn);
        _machinePanel.Child = machWrap;
        compStack.Children.Add(_machinePanel);

        // Mentions Bar (for Group Chat)
        _mentionsBar = new WrapPanel { Margin = new Thickness(0, 0, 0, 6), Visibility = Visibility.Collapsed };
        compStack.Children.Add(_mentionsBar);

        // Queued Messages Dock（对方回复期间可连续输入排队，支持撤回改字、单条移除与清空）
        _queueTitleText = new TextBlock
        {
            Text = "待发队列",
            FontSize = 11.4,
            FontWeight = FontWeights.SemiBold,
            Foreground = UiTheme.InkSecondary,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var clearQueueBtn = UiTheme.CreatePillButton("清空", quiet: true);
        clearQueueBtn.Padding = new Thickness(8, 1.5, 8, 1.5);
        clearQueueBtn.FontSize = 11;
        clearQueueBtn.Foreground = UiTheme.InkMuted;
        clearQueueBtn.Click += (_, _) => ClearCurrentQueue();
        var queueHead = new DockPanel { Margin = new Thickness(0, 0, 0, 5) };
        DockPanel.SetDock(clearQueueBtn, Dock.Right);
        queueHead.Children.Add(clearQueueBtn);
        queueHead.Children.Add(_queueTitleText);

        _queueItemsStack = new StackPanel();
        var queueScroll = new ScrollViewer
        {
            MaxHeight = 116,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = _queueItemsStack,
        };
        var queueInner = new StackPanel();
        queueInner.Children.Add(queueHead);
        queueInner.Children.Add(queueScroll);
        _queueBar = new Border
        {
            Background = UiTheme.CardSoft,
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(13),
            Padding = new Thickness(11, 7, 10, 6),
            Margin = new Thickness(0, 0, 0, 8),
            Visibility = Visibility.Collapsed,
            Child = queueInner,
        };
        compStack.Children.Add(_queueBar);

        // Pending Attachments Preview Strip (Screenshots, Images, Documents)
        _attachmentsBar = new WrapPanel { Margin = new Thickness(0, 0, 0, 8), Visibility = Visibility.Collapsed };
        compStack.Children.Add(_attachmentsBar);

        // Live Voice Dictation Waveform Strip（点击「语音」或按 Ctrl+M 展开，极简无彩 9 柱声浪 + 取消 / 转文字 / 转字并发送）
        _voicePulseDot = new Ellipse
        {
            Width = 7,
            Height = 7,
            Fill = UiTheme.DangerText,
            Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var waveRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Height = 20,
            Margin = new Thickness(0, 0, 10, 0),
        };
        _voiceWaveBars = new Rectangle[9];
        for (int wi = 0; wi < _voiceWaveBars.Length; wi++)
        {
            var bar = new Rectangle
            {
                Width = 2.8,
                Height = 5,
                RadiusX = 1.4,
                RadiusY = 1.4,
                Fill = UiTheme.InkPrimary,
                Opacity = wi % 2 == 0 ? 0.78 : 0.44,
                Margin = new Thickness(1.4, 0, 1.4, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            _voiceWaveBars[wi] = bar;
            waveRow.Children.Add(bar);
        }
        _voiceStatusText = new TextBlock
        {
            Text = "正在聆听 · 00:00 · 说完点右侧转文字或按 Ctrl+M",
            FontSize = 12,
            Foreground = UiTheme.InkPrimary,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var voiceRightBtns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        _voiceCancelBtn = UiTheme.CreatePillButton("取消", quiet: true);
        _voiceCancelBtn.Padding = new Thickness(9, 3, 9, 3);
        _voiceCancelBtn.FontSize = 11.4;
        _voiceCancelBtn.Margin = new Thickness(6, 0, 4, 0);
        _voiceCancelBtn.Click += (_, _) => CancelVoiceInput();

        _voiceDoneBtn = UiTheme.CreatePillButton("转文字");
        _voiceDoneBtn.Padding = new Thickness(10, 3, 10, 3);
        _voiceDoneBtn.FontSize = 11.4;
        _voiceDoneBtn.Margin = new Thickness(0, 0, 4, 0);
        _voiceDoneBtn.Click += async (_, _) => await StopAndTranscribeVoiceInputAsync(autoSend: false);

        _voiceSendBtn = UiTheme.CreatePillButton("转字并发送", primary: true);
        _voiceSendBtn.Padding = new Thickness(10, 3, 10, 3);
        _voiceSendBtn.FontSize = 11.4;
        _voiceSendBtn.Click += async (_, _) => await StopAndTranscribeVoiceInputAsync(autoSend: true);

        voiceRightBtns.Children.Add(_voiceCancelBtn);
        voiceRightBtns.Children.Add(_voiceDoneBtn);
        voiceRightBtns.Children.Add(_voiceSendBtn);

        var voiceDock = new DockPanel();
        DockPanel.SetDock(voiceRightBtns, Dock.Right);
        voiceDock.Children.Add(voiceRightBtns);
        var voiceLeft = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        voiceLeft.Children.Add(_voicePulseDot);
        voiceLeft.Children.Add(waveRow);
        voiceLeft.Children.Add(_voiceStatusText);
        voiceDock.Children.Add(voiceLeft);

        _voiceBar = new Border
        {
            Background = UiTheme.SpruceCardBg,
            BorderBrush = UiTheme.SpruceCardBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(13),
            Padding = new Thickness(11, 6, 9, 6),
            Margin = new Thickness(0, 0, 0, 8),
            Visibility = Visibility.Collapsed,
            Child = voiceDock,
        };
        compStack.Children.Add(_voiceBar);

        // 智能预测用户下一句话（按当前对话口吻与长短期偏好预测；任务收尾时自动隐藏，Tab 一键填入）
        var predictDock = new DockPanel { LastChildFill = true };
        var predictDismissBtn = UiTheme.CreatePillButton("×", quiet: true);
        predictDismissBtn.Padding = new Thickness(6, 1.5, 6, 1.5);
        predictDismissBtn.FontSize = 11;
        predictDismissBtn.ToolTip = "隐藏本次预测";
        predictDismissBtn.Click += (_, _) => HidePredictionBar();
        DockPanel.SetDock(predictDismissBtn, Dock.Right);
        predictDock.Children.Add(predictDismissBtn);

        var predictSendBtn = UiTheme.CreatePillButton("直接发", quiet: false, lagoon: true);
        predictSendBtn.Padding = new Thickness(8, 2, 8, 2);
        predictSendBtn.FontSize = 10.8;
        predictSendBtn.Margin = new Thickness(6, 0, 4, 0);
        predictSendBtn.ToolTip = "直接发送预测的下一句话";
        predictSendBtn.Click += async (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(_predictedPrompt)) return;
            AcceptPredictedPrompt();
            await SendCurrentAsync();
        };
        DockPanel.SetDock(predictSendBtn, Dock.Right);
        predictDock.Children.Add(predictSendBtn);

        var predictFillBtn = UiTheme.CreatePillButton("Tab 填入", quiet: true);
        predictFillBtn.Padding = new Thickness(7, 2, 7, 2);
        predictFillBtn.FontSize = 10.6;
        predictFillBtn.Margin = new Thickness(6, 0, 0, 0);
        predictFillBtn.ToolTip = "按 Tab 填入输入框，可修改后再发";
        predictFillBtn.Click += (_, _) => AcceptPredictedPrompt();
        DockPanel.SetDock(predictFillBtn, Dock.Right);
        predictDock.Children.Add(predictFillBtn);

        var predictBadge = new TextBlock
        {
            Text = "猜你想说",
            FontSize = 10.8,
            FontWeight = FontWeights.SemiBold,
            Foreground = UiTheme.InkMuted,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0),
        };
        DockPanel.SetDock(predictBadge, Dock.Left);
        predictDock.Children.Add(predictBadge);

        _predictText = new TextBlock
        {
            Text = "",
            FontSize = 12.1,
            Foreground = UiTheme.InkSecondary,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Cursor = Cursors.Hand,
            ToolTip = "点击或按 Tab 填入输入框",
        };
        _predictText.MouseLeftButtonUp += (_, _) => AcceptPredictedPrompt();
        predictDock.Children.Add(_predictText);

        _predictBar = new Border
        {
            Background = UiTheme.CardSoft,
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(10, 5, 8, 5),
            Margin = new Thickness(0, 0, 0, 7),
            Visibility = Visibility.Collapsed,
            Child = predictDock,
        };
        compStack.Children.Add(_predictBar);

        // Prompt Input with Starlight Placeholder
        var inputGrid = new Grid { Margin = new Thickness(0, 0, 0, 7) };
        _promptInput = new TextBox
        {
            FontFamily = UiTheme.BodyFont,
            FontSize = 14.5,
            Foreground = UiTheme.InkPrimary,
            CaretBrush = UiTheme.InkPrimary,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 40,
            MaxHeight = 150,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        _promptPlaceholder = new TextBlock
        {
            Text = "给总管发消息…",
            FontSize = 14.5,
            Foreground = UiTheme.InkMuted,
            IsHitTestVisible = false,
            Margin = new Thickness(3, 2, 0, 0),
        };
        _promptInput.SelectionChanged += (_, _) => { if (_typingIdleTimer.IsEnabled) FollowCaret(); };
        _promptInput.TextChanged += (_, _) =>
        {
            bool hasText = !string.IsNullOrEmpty(_promptInput.Text);
            _promptPlaceholder.Visibility = hasText ? Visibility.Collapsed : Visibility.Visible;
            if (hasText && _predictBar.Visibility == Visibility.Visible)
            {
                _predictBar.Visibility = Visibility.Collapsed;
            }
            if (hasText)
            {
                _heroMascotAvatar?.SetTypingActive(true);
                _typingIdleTimer.Stop();
                _typingIdleTimer.Start();
                FollowCaret();
            }
            else
            {
                _typingIdleTimer.Stop();
                _heroMascotAvatar?.SetTypingActive(false);
            }
            RememberDraft();
            UpdateSendEnabled();
            RefreshPetMood();
        };
        _promptInput.PreviewKeyDown += async (_, e) =>
        {
            if (e.Key == Key.Tab && Keyboard.Modifiers == ModifierKeys.None
                && string.IsNullOrEmpty(_promptInput.Text)
                && _predictBar.Visibility == Visibility.Visible
                && !string.IsNullOrWhiteSpace(_predictedPrompt))
            {
                e.Handled = true;
                AcceptPredictedPrompt();
                return;
            }
            if (e.Key == Key.V && Keyboard.Modifiers == ModifierKeys.Control && CurrentView != "machine")
            {
                if (Clipboard.ContainsImage())
                {
                    e.Handled = true;
                    await AttachClipboardImageAsync();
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
                        {
                            if (!string.IsNullOrWhiteSpace(p)) paths.Add(p);
                        }
                        await AttachFilesAsync(paths);
                        return;
                    }
                }
            }
            if (e.Key == Key.Enter && !Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) && !Keyboard.Modifiers.HasFlag(ModifierKeys.Alt))
            {
                bool manualMach = CurrentView == "machine";
                bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
                if (manualMach && !ctrl) return;
                e.Handled = true;
                await SendCurrentAsync(interrupt: !manualMach && ctrl && (IsCurrentRoomBusy() || CurrentQueueCount() > 0));
            }
        };
        inputGrid.Children.Add(_promptPlaceholder);
        inputGrid.Children.Add(_promptInput);
        compStack.Children.Add(inputGrid);
        UiMotion.AttachComposerFocusGlow(composerCard, _promptInput, composerShadow);

        // 极简悬浮底栏：左侧仅保留「＋ 附件」与「工具」收纳钮（激活项以轻胶囊随显），右侧仅保留「模型 · 语音 · 发送」
        var compToolsDock = new DockPanel();
        var rightSendStack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

        _meterHandle = new Border
        {
            CornerRadius = new CornerRadius(14),
            Background = Brushes.Transparent,
            BorderBrush = Brushes.Transparent,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(9, 4.5, 9, 4.5),
            Margin = new Thickness(0, 0, 4, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Cursor = Cursors.Hand,
            ToolTip = "切换当前对话模型、思考强度或查看 Token 用量",
            Child = UiTheme.CreateIconText("cpu", "模型 ▾", UiTheme.InkMuted, UiTheme.InkMuted, 11.8, 11.4),
        };
        _meterHandle.MouseEnter += (_, _) =>
        {
            _meterHandle.Background = UiTheme.CardHover;
            _meterHandle.BorderBrush = UiTheme.LineBorder;
        };
        _meterHandle.MouseLeave += (_, _) =>
        {
            _meterHandle.Background = Brushes.Transparent;
            _meterHandle.BorderBrush = Brushes.Transparent;
        };
        (_meterPopup, _meterCard, _meterUsageTabBtn, _meterModelTabBtn, _meterUsagePane, _meterModelPane) = BuildMeterPopup();
        _meterHandle.Focusable = true;
        System.Windows.Automation.AutomationProperties.SetName(_meterHandle,"模型与用量");
        _meterHandle.GotKeyboardFocus += (_,_) => _meterHandle.BorderBrush = UiTheme.InkMuted;
        _meterHandle.LostKeyboardFocus += (_,_) => _meterHandle.BorderBrush = Brushes.Transparent;
        _meterHandle.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { _meterPopup.IsOpen = false; e.Handled = true; }
            if (e.Key is not (Key.Enter or Key.Space)) return;
            e.Handled = true;
            if (_meterPopup.IsOpen) _meterPopup.IsOpen = false;
            else OpenMeterHudInstant();
        };
        _meterHandle.MouseLeftButtonUp += (_, _) =>
        {
            if (_meterPopup.IsOpen) _meterPopup.IsOpen = false;
            else OpenMeterHudInstant();
        };
        rightSendStack.Children.Add(_meterHandle);

        _stopRunBtn = UiTheme.CreatePillButton("", danger: true);
        _stopRunBtn.Content = UiTheme.CreateIconText("stop", "停止", UiTheme.DangerText, UiTheme.DangerText, 10, 11.4, FontWeights.SemiBold);
        _stopRunBtn.Padding = new Thickness(10, 4.5, 10, 4.5);
        _stopRunBtn.Margin = new Thickness(0, 0, 6, 0);
        _stopRunBtn.Visibility = Visibility.Collapsed;
        _stopRunBtn.ToolTip = "立即停止当前任务";
        _stopRunBtn.Click += async (_, _) => await CancelCurrentRunAsync();
        rightSendStack.Children.Add(_stopRunBtn);

        _interruptSendBtn = UiTheme.CreatePillButton("");
        _interruptSendBtn.Content = UiTheme.CreateIconText("bolt", "插队发", UiTheme.InkPrimary, UiTheme.InkPrimary, 11.2, 11.4, FontWeights.SemiBold);
        _interruptSendBtn.Padding = new Thickness(9.5, 4.5, 9.5, 4.5);
        _interruptSendBtn.Margin = new Thickness(0, 0, 6, 0);
        _interruptSendBtn.Visibility = Visibility.Collapsed;
        _interruptSendBtn.ToolTip = "立即打断当前回复并马上插队发送（快捷键 Ctrl+Enter）";
        _interruptSendBtn.Click += async (_, _) => await SendCurrentAsync(interrupt: true);
        rightSendStack.Children.Add(_interruptSendBtn);

        _voiceInputBtn = UiTheme.CreatePillButton("", quiet: true);
        _voiceInputBtn.Content = UiTheme.CreateVectorIcon("mic", UiTheme.InkSecondary, 14);
        _voiceInputBtn.Width = 31;
        _voiceInputBtn.Height = 31;
        _voiceInputBtn.Padding = new Thickness(0);
        _voiceInputBtn.Margin = new Thickness(0, 0, 6, 0);
        _voiceInputBtn.ToolTip = "语音输入转文字（点击开麦，快捷键 Ctrl+M）";
        _voiceInputBtn.Click += async (_, _) => await ToggleVoiceInputAsync();
        rightSendStack.Children.Add(_voiceInputBtn);

        _sendBtn = UiTheme.CreatePillButton("", primary: true);
        _sendBtn.Content = UiTheme.CreateVectorIcon("send", UiTheme.PrimaryBtnFg, 14);
        _sendBtn.Width = 31;
        _sendBtn.Height = 31;
        _sendBtn.Padding = new Thickness(0);
        _sendBtn.IsEnabled = false;
        _sendBtn.IsEnabledChanged += (_, _) =>
        {
            if (UiMotion.Enabled && _sendBtn.IsLoaded && _sendBtn.IsEnabled && _sendBtn.Content is UIElement icon)
                UiMotion.SlideFadeIn(icon, fromY: 4, durationMs: 140);
        };
        _sendBtn.ToolTip = "发送消息（Enter，Shift+Enter 换行）";
        _sendBtn.Click += async (_, _) => await SendCurrentAsync();
        rightSendStack.Children.Add(_sendBtn);
        DockPanel.SetDock(rightSendStack, Dock.Right);
        compToolsDock.Children.Add(rightSendStack);

        var leftTools = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        _attachBtn = UiTheme.CreatePillButton("", quiet: true);
        _attachBtn.Content = UiTheme.CreateVectorIcon("plus", UiTheme.InkSecondary, 14);
        _attachBtn.Width = 30;
        _attachBtn.Height = 30;
        _attachBtn.Padding = new Thickness(0);
        _attachBtn.Margin = new Thickness(0, 0, 4, 0);
        _attachBtn.ToolTip = "添加图片或文件（支持 Ctrl+V 贴图或拖入文件）";
        _attachBtn.Click += async (_, _) => await PickAndAttachFilesAsync();

        _modeMenuBtn = UiTheme.CreatePillButton("", quiet: true);
        _modeMenuBtn.Visibility = Visibility.Collapsed;
        _modePopup = BuildModePopup();
        _modeMenuBtn.Click += (_, _) => _modePopup.IsOpen = !_modePopup.IsOpen;

        _dispatchRoleCombo = new ComboBox
        {
            Width = 112,
            Margin = new Thickness(4, 0, 0, 0),
            Padding = new Thickness(6, 2.5, 6, 2.5),
            Visibility = Visibility.Collapsed,
        };
        _dispatchRoleCombo.SelectionChanged += (_, _) =>
        {
            if (_dispatchRoleCombo.SelectedItem is ComboBoxItem { Tag: string rid }) _dispatchTargetRole = rid;
            UpdateScopeUi();
        };

        _accessMenuBtn = UiTheme.CreatePillButton("", quiet: true);
        _accessMenuBtn.Visibility = Visibility.Collapsed;
        (_accessPopup, _sessionLocalCheck, _localModelCheck, _cloudToolsCheck, _allowEditsCheck) = BuildAccessPopup();
        _accessMenuBtn.Click += (_, _) => _accessPopup.IsOpen = !_accessPopup.IsOpen;

        // Only conversation modes and local workspace options belong in the composer.
        _toolsHubBtn = UiTheme.CreatePillButton("", quiet: true);
        _toolsHubBtn.Content = UiTheme.CreateIconText("sliders", "工具", UiTheme.InkSecondary, UiTheme.InkSecondary, 12.2, 11.6);
        _toolsHubBtn.Padding = new Thickness(9, 4.5, 9, 4.5);
        _toolsHubBtn.Margin = new Thickness(0, 0, 4, 0);
        _toolsHubBtn.ToolTip = "协作模式、离线模型和工作目录";
        _toolsHubPopup = BuildToolsHubPopup();
        _toolsHubBtn.Click += (_, _) =>
        {
            _toolsHubPopup.IsOpen = !_toolsHubPopup.IsOpen;
            if (_toolsHubPopup.IsOpen && _toolsHubBtn.IsKeyboardFocused && !_toolsHubBtn.IsMouseOver)
                _toolsHubPopup.Child.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
        };

        _activeCapsRow = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
        };

        // 进阶能力（引用 / 分流 / 自愈）已收纳至顶部「工作区」菜单与设置中心
        _contextRefBtn = UiTheme.CreatePillButton("@ 引用", quiet: true);
        _contextRefBtn.Visibility = Visibility.Collapsed;
        _contextRefBtn.Click += async (_, _) => await OpenContextRefMenuAsync(_contextRefBtn);

        _autoRouterBtn = UiTheme.CreatePillButton("", quiet: true);
        _autoRouterBtn.Visibility = Visibility.Collapsed;
        _autoRouterBtn.Click += async (_, _) => await ToggleAutoRouterAsync();

        _autoVerifyBtn = UiTheme.CreatePillButton("", quiet: true);
        _autoVerifyBtn.Visibility = Visibility.Collapsed;
        _autoVerifyBtn.Click += (_, _) => OpenAutoVerifyCenter();

        leftTools.Children.Add(_attachBtn);
        leftTools.Children.Add(_toolsHubBtn);
        _activeCapsRow.Margin = new Thickness(0, 2, 0, 3);
        compStack.Children.Add(_activeCapsRow);
        compToolsDock.Children.Add(leftTools);
        compStack.Children.Add(compToolsDock);

        composerCard.Child = compStack;
        composeOuter.Children.Add(composerCard);

        // 空对话居中态专属的 4 枚极轻细线快捷胶囊 + 1 枚「···」溢出收口菜单（使用 WrapPanel 窄窗自动优雅折行，绝不左右裁切遮挡）
        _heroQuickChipsRow = new Grid
        {
            MaxWidth = 508, Margin = new Thickness(0, 14, 0, 4),
            Visibility = Visibility.Collapsed,
        };
        var heroChips = new (string Icon, string Label, string Tip, Action Act)[]
        {
            ("code", "审查代码", "在输入框中补充要检查的文件或代码", () => FillHeroQuickPrompt("请检查以下代码，指出潜在的问题，并给出修复和验证建议：")),
            ("bolt", "批量处理", "一起处理文件、网页或清单", () => OpenBatchMapReduceCenter("files")),
            ("globe", "深度调研", "填入调研主题，比较不同方案和出处", () => FillHeroQuickPrompt("请并行调研以下主题，对比各方案的优缺点并附上来源：")),
            ("monitor", "操作网页", "在输入框中补充网址和操作要求", () => FillHeroQuickPrompt("请打开以下网页，按要求操作并整理结果：")),
        };
        var icons = new List<UIElement>();
        foreach (var (icon, label, tip, act) in heroChips)
        {
            var chip = UiTheme.CreatePillButton("");
            chip.Height = 35;
            chip.Padding = new Thickness(2, 0, 2, 0);
            chip.Margin = new Thickness(3, 0, 3, 0);
            chip.Background = UiTheme.CardSoft;
            chip.ToolTip = tip;
            var content = UiTheme.CreateIconText(icon, label, UiTheme.Spruce, UiTheme.InkSecondary, 13, 12.5);
            icons.Add(content.Children[0]);
            chip.Content = content;
            System.Windows.Automation.AutomationProperties.SetName(chip, label);
            chip.Click += (_, _) => act();
            Grid.SetColumn(chip, _heroQuickChipsRow.ColumnDefinitions.Count);
            _heroQuickChipsRow.ColumnDefinitions.Add(new ColumnDefinition());
            _heroQuickChipsRow.Children.Add(chip);
        }
        _heroQuickChipsRow.SizeChanged += (_, e) =>
        {
            if (!e.WidthChanged) return;
            foreach (var icon in icons)
                icon.Visibility = e.NewSize.Width < 416 ? Visibility.Collapsed : Visibility.Visible;
        };
        var moreChipsBtn = UiTheme.CreatePillButton("", quiet: true);
        moreChipsBtn.Width = moreChipsBtn.Height = 35;
        moreChipsBtn.Padding = new Thickness(0);
        moreChipsBtn.Margin = new Thickness(3, 0, 3, 0);
        moreChipsBtn.Content = UiTheme.CreateVectorIcon("dots", UiTheme.InkSecondary, 14);
        moreChipsBtn.ToolTip = "更多工具";
        System.Windows.Automation.AutomationProperties.SetName(moreChipsBtn, "更多工具");
        Grid.SetColumn(moreChipsBtn, heroChips.Length);
        _heroQuickChipsRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        moreChipsBtn.Click += (_, _) =>
        {
            var cm = new ContextMenu();
            MenuItem AddM(string hdr, Action act)
            {
                var mi = new MenuItem { Header = hdr, Foreground = UiTheme.InkPrimary };
                mi.Click += (_, _) => act();
                return mi;
            }
            cm.Items.Add(AddM("P2P 加密群聊…", OpenP2pChatDialog));
            cm.Items.Add(AddM("导入本地 CLI 会话…", OpenSessionImportDialog));
            cm.Items.Add(AddM("扩展工具、技能与本地知识库…", () => OpenExtensionsCenter("knowledge")));
            cm.Items.Add(AddM("定时自动化与文件夹值守…", OpenAutomationCenter));
            cm.Items.Add(AddM("文件修改 Diff 与一键回滚…", () => OpenSafetyCenter("diff")));
            cm.Items.Add(new Separator());
            cm.Items.Add(AddM("新手引导与模型连接…", () => OpenOnboardingWizard(0)));
            cm.PlacementTarget = moreChipsBtn;
            cm.Placement = PlacementMode.Bottom;
            cm.IsOpen = true;
        };
        _heroQuickChipsRow.Children.Add(moreChipsBtn);
        composeOuter.Children.Add(_heroQuickChipsRow);

        // 保持底部视觉纯净：隐藏冗余快捷键提示条，保留字段供状态追踪
        _scopeFootText = new TextBlock { Text = "", Visibility = Visibility.Collapsed };
        composeOuter.Children.Add(_scopeFootText);

        Grid.SetRow(composeOuter, 3);
        stageGrid.Children.Add(composeOuter);

        // 底部单行极淡动态微贴士（借鉴 Croli WelcomePanel Tips：零干扰教新用户发现神技，点击切换下一条，开聊后自动隐身）
        _heroTipText = new TextBlock
        {
            Text = HeroMicroTips[0],
            FontSize = 11.4,
            Foreground = UiTheme.InkMuted,
            Opacity = 0.76,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        _heroTipHost = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(24, 0, 24, 18),
            Padding = new Thickness(10, 4, 10, 4),
            CornerRadius = new CornerRadius(8),
            Cursor = Cursors.Hand,
            ToolTip = "点击查看下一条使用小贴士",
            Visibility = Visibility.Collapsed,
            Child = _heroTipText,
        };
        _heroTipHost.MouseEnter += (_, _) => _heroTipText.Opacity = 1.0;
        _heroTipHost.MouseLeave += (_, _) => _heroTipText.Opacity = 0.76;
        _heroTipHost.MouseLeftButtonUp += (_, _) =>
        {
            _heroTipIndex = (_heroTipIndex + 1) % HeroMicroTips.Length;
            _heroTipText.Text = HeroMicroTips[_heroTipIndex];
            UiMotion.SlideFadeIn(_heroTipText, fromY: 4, durationMs: 160);
        };
        Grid.SetRow(_heroTipHost, 4);
        stageGrid.Children.Add(_heroTipHost);

        // 一体化左右分屏主舞台：左侧永远是主页面 Bot 对话，右侧按需展开或自动联动展开 7×24 云电脑画布
        _splitStageGrid = new Grid();
        _splitStageGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 0 });
        _splitStageGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _cloudPcDockCol = new ColumnDefinition { Width = new GridLength(0), MinWidth = 0 };
        _splitStageGrid.ColumnDefinitions.Add(_cloudPcDockCol);

        Grid.SetColumn(stageGrid, 0);
        _splitStageGrid.Children.Add(stageGrid);

        _p2pView = new P2pWorkstationView(
            Engine,
            (msg, kind) => ShowNotice(msg, kind),
            () => this,
            ToggleSidebar)
        {
            Visibility = Visibility.Collapsed,
        };
        _p2pView.ConnectionSummaryChanged += (hasRoom, onlineCount, sbxTag) => Dispatcher.Invoke(() =>
        {
            bool changed = _p2pHasRoom != hasRoom || _p2pOnlineCount != onlineCount || _p2pSandboxTag != sbxTag;
            _p2pHasRoom = hasRoom;
            _p2pOnlineCount = onlineCount;
            _p2pSandboxTag = sbxTag;
            if (changed) RenderContacts();
        });
        Grid.SetColumn(_p2pView, 0);
        _splitStageGrid.Children.Add(_p2pView);

        // 1px 建筑级极细分隔线（保留 5px 易拖热区，彻底告别传统 5px 粗灰条）
        var splitterTpl = new ControlTemplate(typeof(GridSplitter));
        var spHit = new FrameworkElementFactory(typeof(Grid));
        spHit.SetValue(Panel.BackgroundProperty, Brushes.Transparent);
        var spLine = new FrameworkElementFactory(typeof(Border));
        spLine.Name = "line";
        spLine.SetValue(FrameworkElement.WidthProperty, 1.0);
        spLine.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        spLine.SetValue(Border.BackgroundProperty, UiTheme.Dyn("UiTheme.LineBorder"));
        spHit.AppendChild(spLine);
        splitterTpl.VisualTree = spHit;
        var spHover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        spHover.Setters.Add(new Setter(Border.BackgroundProperty, UiTheme.Dyn("UiTheme.LineStrong"), "line"));
        spHover.Setters.Add(new Setter(FrameworkElement.WidthProperty, 2.0, "line"));
        splitterTpl.Triggers.Add(spHover);

        _cloudPcSplitter = new GridSplitter
        {
            Width = 5,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Stretch,
            Background = Brushes.Transparent,
            Template = splitterTpl,
            Cursor = Cursors.SizeWE,
            Visibility = Visibility.Collapsed,
            ToolTip = "左右拖动调节聊天区与云电脑画布比例",
        };
        Grid.SetColumn(_cloudPcSplitter, 1);
        _splitStageGrid.Children.Add(_cloudPcSplitter);

        _cloudPcView = new CloudPcWorkstationView(Engine.DataDir, (msg, kind) => ShowNotice(msg, kind), () => this)
        {
            Visibility = Visibility.Collapsed,
        };
        _cloudPcConfigured = _cloudPcView.IsConfigured;
        _cloudPcView.RequestClose += ExitCloudPcView;
        _cloudPcView.ConfigChanged += () => _ = Engine.GetAsync("/api/cloud-pc/status?check_online=1");
        _cloudPcView.StatusChanged += (online, configured) => Dispatcher.Invoke(() =>
        {
            bool changed = _cloudPcOnline != online || _cloudPcConfigured != configured;
            _cloudPcOnline = online;
            _cloudPcConfigured = configured;
            if (changed)
            {
                UpdateCloudPcEntryVisuals();
            }
        });
        Grid.SetColumn(_cloudPcView, 2);
        _splitStageGrid.Children.Add(_cloudPcView);

        stageHost.Children.Add(_splitStageGrid);
        Loaded += (_, _) => _ = _cloudPcView.RefreshStatusBadgeAsync();

        // 悬浮星穹语义提示胶囊（Overlay 浮层，绝不顶乱排版、不把普通提示标成大红报错条，4.5 秒自动渐隐）
        _toastIconHost = new Border
        {
            Width = 22,
            Height = 22,
            CornerRadius = new CornerRadius(7),
            Margin = new Thickness(0, 0, 9, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        _toastText = new TextBlock
        {
            FontFamily = UiTheme.BodyFont,
            FontSize = 12.2,
            Foreground = UiTheme.InkPrimary,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
            MaxWidth = 460,
        };
        var toastCloseBtn = new TextBlock
        {
            Text = "×",
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Foreground = UiTheme.InkSecondary,
            Cursor = Cursors.Hand,
            Padding = new Thickness(8, 0, 2, 0),
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = "关闭提示",
        };
        toastCloseBtn.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            HideNoticeToast();
        };
        var toastDock = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(_toastIconHost, Dock.Left);
        DockPanel.SetDock(toastCloseBtn, Dock.Right);
        toastDock.Children.Add(_toastIconHost);
        toastDock.Children.Add(toastCloseBtn);
        toastDock.Children.Add(_toastText);

        _toastCard = new Border
        {
            Background = UiTheme.PopupBg,
            BorderBrush = UiTheme.PopupBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(12, 8, 12, 8),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(24, 96, 24, 0),
            Visibility = Visibility.Collapsed,
            Effect = new DropShadowEffect { BlurRadius = 22, ShadowDepth = 6, Opacity = 0.24, Color = Colors.Black },
            Child = toastDock,
        };
        Panel.SetZIndex(_toastCard, 90);
        stageHost.Children.Add(_openingRoom);
        stageHost.Children.Add(_toastCard);

        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(4600) };
        _toastTimer.Tick += (_, _) => HideNoticeToast();

        // Drag-and-Drop Overlay（统一中性浮层规范，深浅双模自适应）
        _dropOverlay = new Border
        {
            Background = UiTheme.PopupBg,
            BorderBrush = UiTheme.LineStrong,
            BorderThickness = new Thickness(1.5),
            CornerRadius = new CornerRadius(20),
            Margin = new Thickness(14),
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false,
            Child = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new TextBlock
                    {
                        Text = "松手即可添加图片或文档",
                        FontSize = 20,
                        FontWeight = FontWeights.Bold,
                        Foreground = Brushes.White,
                        HorizontalAlignment = HorizontalAlignment.Center,
                    },
                    new TextBlock
                    {
                        Text = "支持 PNG / JPG / WebP 截图，以及 Word、Excel、PPT、PDF、代码与文本文件",
                        FontSize = 12.8,
                        Foreground = UiTheme.InkSecondary,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        Margin = new Thickness(0, 8, 0, 0),
                    },
                },
            },
        };
        stageHost.Children.Add(_dropOverlay);

        AllowDrop = true;
        PreviewDragEnter += (_, e) =>
        {
            if (CurrentView != "machine" && e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                e.Effects = DragDropEffects.Copy;
                _dropOverlay.Visibility = Visibility.Visible;
                e.Handled = true;
            }
        };
        PreviewDragOver += (_, e) =>
        {
            if (CurrentView != "machine" && e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                e.Effects = DragDropEffects.Copy;
                _dropOverlay.Visibility = Visibility.Visible;
                e.Handled = true;
            }
        };
        PreviewDragLeave += (_, _) => _dropOverlay.Visibility = Visibility.Collapsed;
        Drop += async (_, e) =>
        {
            _dropOverlay.Visibility = Visibility.Collapsed;
            if (CurrentView == "machine" || !e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            if (e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
            {
                e.Handled = true;
                await AttachFilesAsync(files);
            }
        };

        Grid.SetColumn(stageHost, 2);
        rootGrid.Children.Add(stageHost);

        // =====================================================================
        // COLUMN 3: 极简统一右侧抽屉（与主工作区 100% 同一视觉体系）
        // =====================================================================
        _rightDrawer = new Border
        {
            Background = UiTheme.PopupBg,
            BorderBrush = UiTheme.PopupBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(16),
            Margin = new Thickness(0, 10, 10, 10),
            Effect = new DropShadowEffect { BlurRadius = 22, ShadowDepth = 4, Opacity = UiTheme.IsLightTheme ? 0.12 : 0.36, Color = Colors.Black },
            Visibility = Visibility.Collapsed,
        };
        var drawerDock = new DockPanel { Margin = new Thickness(16, 12, 16, 14) };
        var drawerHead = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var closeDrawerBtn = UiTheme.CreatePillButton("×", quiet: true);
        closeDrawerBtn.Padding = new Thickness(8, 2, 8, 2);
        closeDrawerBtn.Click += (_, _) => SetDrawer("");
        DockPanel.SetDock(closeDrawerBtn, Dock.Right);
        _drawerTitle = new TextBlock { Text = "会话详情", FontSize = 15.5, FontWeight = FontWeights.Bold, Foreground = UiTheme.InkPrimary, VerticalAlignment = VerticalAlignment.Center };
        drawerHead.Children.Add(closeDrawerBtn);
        drawerHead.Children.Add(_drawerTitle);
        DockPanel.SetDock(drawerHead, Dock.Top);
        drawerDock.Children.Add(drawerHead);

        _drawerTabsRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
        _drawerMembersTab = UiTheme.CreatePillButton("成员阵容", primary: true);
        _drawerMembersTab.Margin = new Thickness(0, 0, 6, 0);
        _drawerMembersTab.Click += (_, _) => { _drawerShowResult = false; RenderDrawer(); };
        _drawerResultTab = UiTheme.CreatePillButton("交付成稿");
        _drawerResultTab.Click += (_, _) => { _drawerShowResult = true; RenderDrawer(); };
        _drawerTabsRow.Children.Add(_drawerMembersTab);
        _drawerTabsRow.Children.Add(_drawerResultTab);
        DockPanel.SetDock(_drawerTabsRow, Dock.Top);
        drawerDock.Children.Add(_drawerTabsRow);

        _inboxFilter = OptionControls.ChoiceBar(new[] { "最近", "进行中", "需处理" }, 0, index =>
        {
            _inboxTab = index;
            RenderDrawer();
        }, out _);
        _inboxFilter.Visibility = Visibility.Collapsed;
        _inboxFilter.Margin = new Thickness(0, 0, 0, 8);
        DockPanel.SetDock(_inboxFilter, Dock.Top);
        drawerDock.Children.Add(_inboxFilter);
        _drawerContent = new StackPanel();
        _drawerScroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _drawerContent };
        drawerDock.Children.Add(_drawerScroll);
        _rightDrawer.Child = drawerDock;
        Grid.SetColumn(_rightDrawer, 3);
        rootGrid.Children.Add(_rightDrawer);
        SizeChanged += (_, _) =>
        {
            if (_cloudPcMode) FitCloudWorkspace();
            FitDrawer();
        };
        stageHost.PreviewMouseDown += (_, _) =>
        {
            if (_floatingSidebar && _sidebarSurface.IsHitTestVisible) PositionSidebar(0);
        };
        stageGrid.SizeChanged += (_, e) =>
        {
            if (!e.WidthChanged || e.NewSize.Width <= 0) return;
            bool narrow = e.NewSize.Width < 548;
            if (_shortHeader == narrow) return;
            _shortHeader = narrow;
            UpdateCloudPcEntryVisuals();
            voiceTopBtn.Content = narrow ? UiTheme.CreateVectorIcon("phone", UiTheme.InkSecondary, 14)
                : UiTheme.CreateIconText("phone", "语音", UiTheme.InkSecondary, UiTheme.InkSecondary, 13, 12.3);
            detailsTopBtn.Content = narrow ? UiTheme.CreateVectorIcon("layers", UiTheme.InkSecondary, 14)
                : UiTheme.CreateIconText("layers", "产物", UiTheme.InkSecondary, UiTheme.InkSecondary, 13, 12.3);
        };

        var appShellGrid = new Grid();
        _topBarRowDef = new RowDefinition { Height = new GridLength(30) };
        appShellGrid.RowDefinitions.Add(_topBarRowDef); // 顶栏：极轻菜单条 / 小窗精简栏 + 窗口按钮
        appShellGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // 主工作区
        Grid.SetRow(topMenuBar, 0);
        Grid.SetRow(rootGrid, 1);
        appShellGrid.Children.Add(topMenuBar);
        appShellGrid.Children.Add(rootGrid);

        outerHost.Children.Add(appShellGrid);
        outerFrame.Child = outerHost;
        Content = outerFrame;

        VoiceEngine.PhaseChanged += (phase, msg) => Dispatcher.Invoke(() =>
        {
            RefreshPetMood();
            UpdateLiveVoiceBar(VoiceEngine.IsCallActive, string.IsNullOrWhiteSpace(msg) ? "后台通话进行中 · 可自由切换聊天与工作" : msg);
        });
        VoiceEngine.TranscriptLine += (speaker, text) => Dispatcher.Invoke(() =>
        {
            if (VoiceEngine.IsCallActive && !string.IsNullOrWhiteSpace(text))
            {
                UpdateLiveVoiceBar(true, $"{speaker}：{text.Trim()}");
            }
        });
        VoiceEngine.CallEnded += _ => Dispatcher.Invoke(async () =>
        {
            RefreshPetMood();
            UpdateLiveVoiceBar(false, "");
            await PersistLastVoiceSummaryAsync();
        });

        _pollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1300) };
        _pollTimer.Tick += async (_, _) => await PollLiveUpdatesAsync();

        _typewriterTimer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(16),
        };
        _typewriterTimer.Tick += (_, _) => OnTypewriterTick();

        _searchDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(240) };
        _searchDebounceTimer.Tick += async (_, _) =>
        {
            _searchDebounceTimer.Stop();
            await RunGlobalHistorySearchAsync(_searchBox.Text.Trim());
        };

        _micRecorder.LevelChanged += lvl => Dispatcher.BeginInvoke(() => UpdateVoiceWaveform(lvl));
        _micRecorder.ElapsedChanged += sec => Dispatcher.BeginInvoke(() =>
        {
            if (!_micRecorder.IsRecording || _voiceTranscribing) return;
            var ts = TimeSpan.FromSeconds(sec);
            _voiceStatusText.Text = $"正在聆听 · {ts:mm\\:ss} · 说完点右侧转文字或按 Ctrl+M（Esc 取消）";
            _voicePulseDot.Opacity = ((int)(sec * 2.5) % 2 == 0) ? 1.0 : 0.35;
        });
        _micRecorder.MaxDurationReached += () => Dispatcher.BeginInvoke(async () =>
        {
            if (_micRecorder.IsRecording && !_voiceTranscribing)
            {
                ShowNotice("已达单段 60 秒语音上限，正在自动转文字…", "info");
                await StopAndTranscribeVoiceInputAsync(autoSend: false);
            }
        });

        SourceInitialized += (_, _) => TrayService.Attach();
        PreviewKeyDown += async (_, e) =>
        {
            if (e.IsRepeat && Keyboard.Modifiers == ModifierKeys.Control && e.Key is Key.N or Key.K or Key.J or Key.OemComma or Key.M)
            {
                e.Handled = true;
                return;
            }
            if (e.Key == Key.K && Keyboard.Modifiers == ModifierKeys.Control)
            {
                e.Handled = true;
                await OpenCommandPaletteAsync();
                return;
            }
            if (e.Key == Key.J && Keyboard.Modifiers == ModifierKeys.Control)
            {
                e.Handled = true;
                SetDrawer(_drawerKind == "inbox" ? "" : "inbox");
                return;
            }
            if (e.Key == Key.OemComma && Keyboard.Modifiers == ModifierKeys.Control)
            {
                e.Handled = true;
                OpenUnifiedSettings("general");
                return;
            }
            if (e.Key == Key.N && Keyboard.Modifiers == ModifierKeys.Control)
            {
                e.Handled = true;
                await ChangeSessionAsync("new");
                return;
            }
            else if (e.Key == Key.M && Keyboard.Modifiers == ModifierKeys.Control)
            {
                e.Handled = true;
                await ToggleVoiceInputAsync();
            }
            else if (e.Key == Key.Escape && _toolsHubPopup.IsOpen)
            {
                _toolsHubPopup.IsOpen = false;
                e.Handled = true;
                _promptInput.Focus();
            }
            else if (e.Key == Key.Escape && _micRecorder.IsRecording)
            {
                e.Handled = true;
                CancelVoiceInput();
            }
            else if (e.Key == Key.Escape && _floatingSidebar && _sidebarSurface.IsHitTestVisible)
            {
                e.Handled = true;
                PositionSidebar(0);
                _sidebarToggleBtn.Focus();
            }
            else if (e.Key == Key.Escape && !string.IsNullOrEmpty(_drawerKind))
            {
                e.Handled = true;
                SetDrawer("");
                _promptInput.Focus();
            }
        };
        Loaded += async (_, _) =>
        {
            await InitializeWorkbenchAsync();
            _pollTimer.Start();
            MaybeOpenFirstRunOnboarding();
        };
        Closing += (_, e) =>
        {
            if (!_isAutoTest && !TrayService.AllowRealClose && TrayService.MinimizeToTray)
            {
                e.Cancel = true;
                Hide();
                TrayService.ShowFirstHideBalloonIfNeeded();
                return;
            }
            if (!_isAutoTest && !ConfirmExitWithPendingMessages())
            {
                e.Cancel = true;
                TrayService.AllowRealClose = false;
            }
        };
        Closed += (_, _) =>
        {
            _openRequest?.Cancel();
            _typingIdleTimer.Stop();
            _pollTimer.Stop();
            _typewriterTimer.Stop();
            _searchDebounceTimer.Stop();
            _micRecorder.Dispose();
            _p2pView.DisposeResources();
            TrayService.Dispose();
            try { VoiceWindow?.Close(); } catch { }
            try { Pet.Close(); } catch { }
            VoiceEngine.Dispose();
        };
    }

    public void ForceRealExit()
    {
        TrayService.AllowRealClose = true;
        Close();
    }

    private void BringToFrontAndFocus(bool preferCompact)
    {
        if (ShellMode == "pet") SetShellMode(preferCompact ? "compact" : "main");
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        // 经典前置激活技巧，确保全局快捷键从任意窗口稳定唤回焦点
        bool prevTop = Topmost;
        Topmost = true;
        Activate();
        Topmost = prevTop || ShellMode == "compact";
        _promptInput.Focus();
    }

    private Button CreateRailButton(string iconKey, string tooltip, Action onClick)
    {
        var btn = new Button
        {
            ToolTip = tooltip,
            Cursor = Cursors.Hand,
            Margin = new Thickness(0, 0, 0, 5),
            Height = 42,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
        };
        var innerStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        var ico = UiTheme.CreateVectorIcon(iconKey, UiTheme.InkSecondary, 15.5);
        ico.Margin = new Thickness(0, 0, 0, 3);
        var lbl = new TextBlock
        {
            Text = tooltip[..Math.Min(2, tooltip.Length)],
            FontSize = 9.8,
            Foreground = UiTheme.InkMuted,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        innerStack.Children.Add(ico);
        innerStack.Children.Add(lbl);
        btn.Content = innerStack;

        var tpl = new ControlTemplate(typeof(Button));
        var bd = new FrameworkElementFactory(typeof(Border));
        bd.Name = "b";
        bd.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
        var cp = new FrameworkElementFactory(typeof(ContentPresenter));
        cp.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        cp.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        bd.AppendChild(cp);
        tpl.VisualTree = bd;

        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Border.BackgroundProperty, UiTheme.Dyn("UiTheme.PineActive"), "b"));
        tpl.Triggers.Add(hover);
        btn.Template = tpl;
        btn.Click += (_, _) => onClick();
        return btn;
    }

    private static Button CreateCaptionButton(string glyph, bool isClose, Action onClick)
    {
        var btn = new Button
        {
            Content = glyph,
            Width = 36,
            Height = 26,
            FontSize = 12,
            Foreground = UiTheme.InkSecondary,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Cursor = Cursors.Hand,
        };
        WindowChrome.SetIsHitTestVisibleInChrome(btn, true);
        var tpl = new ControlTemplate(typeof(Button));
        var bd = new FrameworkElementFactory(typeof(Border));
        bd.Name = "c";
        bd.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(7));
        var cp = new FrameworkElementFactory(typeof(ContentPresenter));
        cp.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        cp.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        bd.AppendChild(cp);
        tpl.VisualTree = bd;

        var hov = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hov.Setters.Add(new Setter(Border.BackgroundProperty, isClose ? UiTheme.BrushHex("#BE123C") : UiTheme.Dyn("UiTheme.CardHover"), "c"));
        if (isClose) hov.Setters.Add(new Setter(Control.ForegroundProperty, Brushes.White));
        tpl.Triggers.Add(hov);
        btn.Template = tpl;
        btn.Click += (_, _) => onClick();
        return btn;
    }

    private Border BuildStarryHubCard(Action closeAction)
    {
        var card = new Border
        {
            Width = 364,
            Margin = new Thickness(12),
            Background = UiTheme.PopupBg,
            BorderBrush = UiTheme.PopupBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(18),
            Padding = new Thickness(12),
            Effect = new DropShadowEffect
            {
                BlurRadius = 24,
                ShadowDepth = 6,
                Direction = 270,
                Opacity = UiTheme.IsLightTheme ? 0.14 : 0.46,
                Color = Colors.Black,
            },
        };

        var root = new StackPanel();

        // 1. 顶部星穹中枢标题头
        var headDock = new DockPanel { Margin = new Thickness(2, 0, 2, 10) };
        var headCrest = new Border
        {
            Width = 30,
            Height = 30,
            CornerRadius = new CornerRadius(9),
            Background = UiTheme.CardSoft,
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 10, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = UiTheme.CreateVectorIcon("sparkles", UiTheme.InkPrimary, 14.5),
        };
        DockPanel.SetDock(headCrest, Dock.Left);
        headDock.Children.Add(headCrest);

        var keycap = new Border
        {
            Background = UiTheme.CardSoft,
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(7, 2.5, 7, 2.5),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = "Ctrl+K",
                FontFamily = UiTheme.MonoFont,
                FontSize = 10.4,
                Foreground = UiTheme.InkSecondary,
            },
        };
        DockPanel.SetDock(keycap, Dock.Right);
        headDock.Children.Add(keycap);

        var titleStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        titleStack.Children.Add(new TextBlock
        {
            Text = "星穹控制中枢",
            FontSize = 13.8,
            FontWeight = FontWeights.Bold,
            Foreground = UiTheme.InkPrimary,
        });
        _hubStatusText = new TextBlock
        {
            Text = $"{_roles.Count} 位助手",
            FontSize = 10.8,
            Foreground = UiTheme.InkSecondary,
            Margin = new Thickness(0, 1, 0, 0),
        };
        titleStack.Children.Add(_hubStatusText);
        headDock.Children.Add(titleStack);
        root.Children.Add(headDock);

        // 2. 2×3 极简中性快捷指令磁贴
        var grid = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2 };

        Border MakeTile(string iconKey, string title, string sub, Action onTap, out TextBlock subTb)
        {
            var iconBox = new Border
            {
                Width = 26,
                Height = 26,
                CornerRadius = new CornerRadius(8),
                Background = UiTheme.CardWhite,
                BorderBrush = UiTheme.LineBorder,
                BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = UiTheme.CreateVectorIcon(iconKey, UiTheme.InkPrimary, 12.5),
            };
            var txtStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            txtStack.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 12.2,
                FontWeight = FontWeights.SemiBold,
                Foreground = UiTheme.InkPrimary,
            });
            subTb = new TextBlock
            {
                Text = sub,
                FontSize = 10.4,
                Foreground = UiTheme.InkMuted,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 1.5, 0, 0),
            };
            txtStack.Children.Add(subTb);

            var dock = new DockPanel { LastChildFill = true };
            DockPanel.SetDock(iconBox, Dock.Left);
            dock.Children.Add(iconBox);
            dock.Children.Add(txtStack);

            var tile = new Border
            {
                Background = UiTheme.CardSoft,
                BorderBrush = UiTheme.LineBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(9, 8, 9, 8),
                Margin = new Thickness(3),
                Cursor = Cursors.Hand,
                Child = dock,
            };
            tile.MouseEnter += (_, _) =>
            {
                tile.Background = UiTheme.CardHover;
                tile.BorderBrush = UiTheme.LineStrong;
            };
            tile.MouseLeave += (_, _) =>
            {
                tile.Background = UiTheme.CardSoft;
                tile.BorderBrush = UiTheme.LineBorder;
            };
            tile.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                onTap();
            };
            return tile;
        }

        grid.Children.Add(MakeTile(
            "plus",
            "开启新话题", "清空上下文另起新篇",
            async () =>
            {
                closeAction();
                await ChangeSessionAsync("new");
                _promptInput.Focus();
            }, out _));

        grid.Children.Add(MakeTile(
            "cpu",
            "配置官方 API", "选厂商填 Key 即用",
            () =>
            {
                closeAction();
                OpenRoleEditor(createNew: false, preferApiMode: true);
            }, out _));

        grid.Children.Add(MakeTile(
            "sparkles",
            "悬浮快问小窗", "置顶迷你窗随时发问",
            () =>
            {
                closeAction();
                SetShellMode("compact");
            }, out _));

        grid.Children.Add(MakeTile(
            "planet",
            "变身桌面小宠", "桌面灵动悬浮小伴",
            () =>
            {
                closeAction();
                SetShellMode("pet");
            }, out _));

        grid.Children.Add(MakeTile(
            "sliders", "对话与工具", "管理对话权限",
            () =>
            {
                closeAction();
                OpenUnifiedSettings("chat");
            }, out _));

        string wsLeaf = string.IsNullOrEmpty(_workspacePath) ? "默认工作目录" : System.IO.Path.GetFileName(_workspacePath.TrimEnd('\\', '/'));
        grid.Children.Add(MakeTile(
            "layers",
            "工作文件夹", wsLeaf,
            async () =>
            {
                closeAction();
                await ChooseWorkspaceFolderAsync();
            }, out _hubWsSubText));

        root.Children.Add(grid);

        // 3. 极细中性分割线
        root.Children.Add(new Border { Height = 1, Margin = new Thickness(4, 9, 4, 8), Background = UiTheme.LineBorder });

        // 4. 底部三合一常驻入口
        var footGrid = new System.Windows.Controls.Primitives.UniformGrid { Columns = 3 };

        Button MakeFootBtn(string iconKey, string label, Action onTap)
        {
            var b = UiTheme.CreatePillButton("", quiet: true);
            b.Content = UiTheme.CreateIconText(iconKey, label, UiTheme.InkSecondary, UiTheme.InkSecondary, 12, 11.4);
            b.Padding = new Thickness(6, 5.5, 6, 5.5);
            b.Margin = new Thickness(2, 0, 2, 0);
            b.Click += (_, _) => onTap();
            return b;
        }

        footGrid.Children.Add(MakeFootBtn("phone", "语音通话", async () =>
        {
            closeAction();
            await OpenVoiceStudioAsync();
        }));
        footGrid.Children.Add(MakeFootBtn("layers", "记忆本", () =>
        {
            closeAction();
            OpenMemoryBook();
        }));
        footGrid.Children.Add(MakeFootBtn("sparkles", "星海跃迁", () =>
        {
            closeAction();
            ShowNotice("服务已就绪。", "success");
        }));

        root.Children.Add(footGrid);
        card.Child = root;
        return card;
    }

    private void RefreshStarryHubState()
    {
        if (_hubStatusText != null)
            _hubStatusText.Text = $"{_roles.Count} 位助手";
        if (_hubWsSubText != null)
        {
            _hubWsSubText.Text = string.IsNullOrEmpty(_workspacePath)
                ? "默认工作目录"
                : System.IO.Path.GetFileName(_workspacePath.TrimEnd('\\', '/'));
        }
    }

    private void ToggleStarryHub()
    {
        if (_starryHubPopup == null)
        {
            _starryHubPopup = new Popup
            {
                PlacementTarget = _brandCrest,
                Placement = PlacementMode.Right,
                HorizontalOffset = 8,
                VerticalOffset = -4,
                StaysOpen = false,
                AllowsTransparency = true,
            };
            _starryHubCard = BuildStarryHubCard(() =>
            {
                if (_starryHubPopup != null) _starryHubPopup.IsOpen = false;
            });
            _starryHubPopup.Child = _starryHubCard;
        }

        if (_starryHubPopup.IsOpen)
        {
            _starryHubPopup.IsOpen = false;
            return;
        }

        RefreshStarryHubState();
        _starryHubPopup.IsOpen = true;
        if (_starryHubCard != null) UiMotion.PopOpen(_starryHubCard);
    }

    public void OpenStarryHubForTest() => ToggleStarryHub();

    public Window CreateStarryHubPreviewForTest()
    {
        var w = new Window
        {
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            ResizeMode = ResizeMode.NoResize,
            SizeToContent = SizeToContent.WidthAndHeight,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            FontFamily = UiTheme.BodyFont,
        };
        w.Content = BuildStarryHubCard(() => w.Close());
        RefreshStarryHubState();
        return w;
    }

    public Popup GetToolsHubPopupForTest() => _toolsHubPopup;

    private Popup BuildToolsHubPopup()
    {
        var pop = new Popup
        {
            PlacementTarget = _toolsHubBtn,
            Placement = PlacementMode.Top,
            StaysOpen = false,
            AllowsTransparency = true,
            VerticalOffset = -8,
        };

        var card = new Border
        {
            Background = UiTheme.CardWhite,
            BorderBrush = UiTheme.LineStrong,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(16),
            Padding = new Thickness(12, 11, 12, 10),
            Width = 316,
            Effect = new DropShadowEffect { BlurRadius = 16, ShadowDepth = 4, Opacity = 0.2, Color = Colors.Black },
        };
        var root = new StackPanel();

        var syncActions = new List<Action>();
        bool refreshing = false;
        void RefreshOptions()
        {
            refreshing = true;
            try { foreach (var sync in syncActions) sync(); }
            finally { refreshing = false; }
        }
        void Option(string name, string hint, Func<bool> read, Action<bool> write)
        {
            var item = OptionControls.Toggle(name, hint, read(), value =>
            {
                if (!refreshing)
                {
                    write(value);
                    UpdateScopeUi();
                    RefreshOptions();
                }
                return true;
            });
            syncActions.Add(() => item.IsChecked = read());
            root.Children.Add(item);
        }

        var heading = new TextBlock { Text = "协作模式", FontSize = 12, Foreground = UiTheme.InkSecondary, Margin = new Thickness(9,0,0,6) };
        root.Children.Add(heading);
        var ids = new[] { "chat", "fanout", "dispatch", "swarm" };
        void SetMode(int i)
        {
            ActiveMode = ids[i];
            UpdateScopeUi();
            RefreshOptions();
        }
        var lead = OptionControls.ChoiceBar(new[] { "标准", "并行", "指定", "协同" }, 0, SetMode, out var markLead);
        var other = OptionControls.ChoiceBar(new[] { "标准", "并行" }, 0, SetMode, out var markOther);
        root.Children.Add(lead);
        root.Children.Add(other);
        syncActions.Add(() =>
        {
            bool isLead = CurrentView == "role:lead";
            bool group = CurrentView.StartsWith("group:");
            lead.Visibility = isLead ? Visibility.Visible : Visibility.Collapsed;
            other.Visibility = !isLead && !group ? Visibility.Visible : Visibility.Collapsed;
            int idx = Array.IndexOf(ids, ActiveMode);
            markLead(idx);
            markOther(idx);
            heading.Text = group ? "群聊中可用 @ 点名成员" : "协作模式";
        });
        root.Children.Add(new Border { Height = 1, Background = UiTheme.LineBorder, Margin = new Thickness(8,12,8,5) });
        Option("离线本地模型", "仅使用本机模型，暂停在线功能。", () => _localModelCheck.IsChecked == true, v => _localModelCheck.IsChecked = v);
        Option("允许读写工作目录", "可修改文件、执行命令，并把工具结果发给当前模型。", () => _allowEditsCheck.IsChecked == true,
            v => _allowEditsCheck.IsChecked = v);
        // 4. 底部直达完整设置中心与工作目录
        root.Children.Add(new Border { Height = 1, Background = UiTheme.LineBorder, Margin = new Thickness(4, 6, 4, 6) });
        var footDock = new DockPanel { LastChildFill = false, Margin = new Thickness(4, 0, 4, 0) };
        var wsLink = UiTheme.CreatePillButton("切换工作目录…", quiet: true);
        wsLink.FontSize = 11.2;
        wsLink.Foreground = UiTheme.InkSecondary;
        wsLink.Padding = new Thickness(7, 3.5, 7, 3.5);
        wsLink.Click += async (_, _) => { pop.IsOpen = false; await ChooseWorkspaceFolderAsync(); };
        DockPanel.SetDock(wsLink, Dock.Left);

        var moreSettingsLink = UiTheme.CreatePillButton("更多设置 →", quiet: true);
        moreSettingsLink.FontSize = 11.2;
        moreSettingsLink.Foreground = UiTheme.InkSecondary;
        moreSettingsLink.Padding = new Thickness(7, 3.5, 7, 3.5);
        moreSettingsLink.Click += (_, _) => { pop.IsOpen = false; OpenUnifiedSettings("chat"); };
        DockPanel.SetDock(moreSettingsLink, Dock.Right);
        footDock.Children.Add(wsLink);
        footDock.Children.Add(moreSettingsLink);
        root.Children.Add(footDock);

        card.Child = root;
        pop.Child = card;
        RefreshOptions();
        pop.Opened += (_, _) =>
        {
            RefreshOptions();
            if (UiMotion.Enabled)
                card.BeginAnimation(OpacityProperty, new DoubleAnimation(0,1,TimeSpan.FromMilliseconds(95)) { FillBehavior = FillBehavior.Stop });
        };
        card.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            pop.IsOpen = false;
            _toolsHubBtn.Focus();
            e.Handled = true;
        };
        KeyboardNavigation.SetTabNavigation(card, KeyboardNavigationMode.Cycle);
        return pop;
    }

    private Popup BuildModePopup()
    {
        var pop = new Popup
        {
            PlacementTarget = _modeMenuBtn,
            Placement = PlacementMode.Top,
            StaysOpen = false,
            AllowsTransparency = true,
            VerticalOffset = -6,
        };
        var card = new Border
        {
            Background = UiTheme.CardWhite,
            BorderBrush = UiTheme.LineStrong,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(8),
            Width = 276,
            Effect = new DropShadowEffect { BlurRadius = 18, ShadowDepth = 4, Opacity = 0.45, Color = Colors.Black },
        };
        var st = new StackPanel();
        Border AddModeOpt(string m, string title, string sub)
        {
            var b = new Border
            {
                Background = Brushes.Transparent,
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(10, 7, 10, 7),
                Cursor = Cursors.Hand,
            };
            b.MouseEnter += (_, _) => b.Background = UiTheme.CardHover;
            b.MouseLeave += (_, _) => b.Background = Brushes.Transparent;
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = title, FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = UiTheme.InkPrimary });
            sp.Children.Add(new TextBlock { Text = sub, FontSize = 11, Foreground = UiTheme.InkSecondary, TextWrapping = TextWrapping.Wrap });
            b.Child = sp;
            b.MouseLeftButtonUp += (_, _) =>
            {
                ActiveMode = m;
                pop.IsOpen = false;
                UpdateScopeUi();
            };
            st.Children.Add(b);
            return b;
        }
        AddModeOpt("chat", "标准对话（推荐）", "直接作答，复杂任务自动调用合适工具");
        AddModeOpt("fanout", "多路并行加速", "将复杂任务拆分为多个子任务并行处理并汇总");
        var dispatchOpt = AddModeOpt("dispatch", "指定成员处理", "由你选中的专业助手单独处理本次任务");
        var swarmOpt = AddModeOpt("swarm", "多角色协同", "由调研、执行与核验角色分工协作并交付结果");
        card.Child = st;
        pop.Child = card;
        pop.Opened += (_, _) =>
        {
            bool isLead = CurrentView == "role:lead";
            dispatchOpt.Visibility = isLead ? Visibility.Visible : Visibility.Collapsed;
            swarmOpt.Visibility = isLead ? Visibility.Visible : Visibility.Collapsed;
            UiMotion.PopOpen(card);
        };
        return pop;
    }

    private static CheckBox CreateObsidianSwitchRow(string title, string subtitle)
    {
        const string switchTemplateXaml = """
            <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                             xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                             TargetType="CheckBox">
              <Border x:Name="rowBd"
                      Background="Transparent"
                      BorderBrush="Transparent"
                      BorderThickness="1"
                      CornerRadius="9"
                      Padding="9,7,9,7"
                      SnapsToDevicePixels="True">
                <DockPanel LastChildFill="True">
                  <Border x:Name="track"
                          DockPanel.Dock="Right"
                          Width="34"
                          Height="18"
                          CornerRadius="9"
                          Background="#1D212D"
                          BorderBrush="#32384A"
                          BorderThickness="1"
                          Margin="12,0,0,0"
                          VerticalAlignment="Center">
                    <Ellipse x:Name="thumb"
                             Width="12"
                             Height="12"
                             Fill="#858D9F"
                             HorizontalAlignment="Left"
                             VerticalAlignment="Center"
                             Margin="2,0,2,0"/>
                  </Border>
                  <ContentPresenter VerticalAlignment="Center"/>
                </DockPanel>
              </Border>
              <ControlTemplate.Triggers>
                <Trigger Property="IsMouseOver" Value="True">
                  <Setter TargetName="rowBd" Property="Background" Value="#171B26"/>
                  <Setter TargetName="rowBd" Property="BorderBrush" Value="#272D3E"/>
                </Trigger>
                <Trigger Property="IsChecked" Value="True">
                  <Setter TargetName="track" Property="Background" Value="#10B981"/>
                  <Setter TargetName="track" Property="BorderBrush" Value="#34D399"/>
                  <Setter TargetName="thumb" Property="Fill" Value="#FFFFFF"/>
                  <Setter TargetName="thumb" Property="HorizontalAlignment" Value="Right"/>
                </Trigger>
              </ControlTemplate.Triggers>
            </ControlTemplate>
            """;

        var textStack = new StackPanel();
        textStack.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 12.4,
            FontWeight = FontWeights.Medium,
            Foreground = UiTheme.InkPrimary,
            TextWrapping = TextWrapping.Wrap,
        });
        textStack.Children.Add(new TextBlock
        {
            Text = subtitle,
            FontSize = 10.8,
            Foreground = UiTheme.InkMuted,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 1.5, 0, 0),
        });

        return new CheckBox
        {
            Content = textStack,
            Cursor = Cursors.Hand,
            FocusVisualStyle = null,
            Margin = new Thickness(0, 0, 0, 3),
            Template = (ControlTemplate)System.Windows.Markup.XamlReader.Parse(switchTemplateXaml),
        };
    }

    private (Popup, CheckBox, CheckBox, CheckBox, CheckBox) BuildAccessPopup()
    {
        var pop = new Popup
        {
            PlacementTarget = _accessMenuBtn,
            Placement = PlacementMode.Top,
            StaysOpen = false,
            AllowsTransparency = true,
            VerticalOffset = -6,
        };
        var card = new Border
        {
            Background = UiTheme.PopupBg,
            BorderBrush = UiTheme.PopupBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(10, 10, 10, 10),
            Width = 326,
            Effect = new DropShadowEffect { BlurRadius = 22, ShadowDepth = 6, Opacity = 0.25, Color = Colors.Black },
        };
        var st = new StackPanel();

        var sessionLocal = CreateObsidianSwitchRow("仅本地保存", "本次对话不上传或同步到云端");
        sessionLocal.Click += async (_, _) => await ToggleSessionLocalOnlyAsync(sessionLocal.IsChecked == true);

        var localModel = CreateObsidianSwitchRow("仅使用本地模型", "离线运行，不调用外部云端接口");
        localModel.Click += (_, _) => UpdateScopeUi();

        var cloudTools = CreateObsidianSwitchRow("允许读取工作目录", "允许助手查看你指定的本地文件夹");
        cloudTools.Click += (_, _) => UpdateScopeUi();

        var allowEdits = CreateObsidianSwitchRow("允许修改文件与执行命令", "涉及敏感操作前仍会先征询确认");
        allowEdits.Click += (_, _) => UpdateScopeUi();

        var sep = new Border
        {
            Height = 1,
            Background = UiTheme.LineBorder,
            Margin = new Thickness(6, 5, 6, 8),
        };

        var btnGrid = new Grid { Margin = new Thickness(4, 0, 4, 2) };
        btnGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        btnGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        btnGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var chooseDirBtn = UiTheme.CreatePillButton("选择工作目录…");
        chooseDirBtn.FontSize = 11.6;
        chooseDirBtn.Padding = new Thickness(8, 5, 8, 5);
        chooseDirBtn.Click += async (_, _) =>
        {
            pop.IsOpen = false;
            await ChooseWorkspaceFolderAsync();
        };
        Grid.SetColumn(chooseDirBtn, 0);

        var policyBtn = UiTheme.CreatePillButton("权限与安全设置…", lagoon: true);
        policyBtn.FontSize = 11.6;
        policyBtn.Padding = new Thickness(8, 5, 8, 5);
        policyBtn.Click += (_, _) =>
        {
            pop.IsOpen = false;
            OpenSafetyCenter("perm");
        };
        Grid.SetColumn(policyBtn, 2);
        btnGrid.Children.Add(chooseDirBtn);
        btnGrid.Children.Add(policyBtn);

        st.Children.Add(sessionLocal);
        st.Children.Add(localModel);
        st.Children.Add(cloudTools);
        st.Children.Add(allowEdits);
        st.Children.Add(sep);
        st.Children.Add(btnGrid);
        card.Child = st;
        pop.Child = card;
        pop.Opened += (_, _) => UiMotion.PopOpen(card);
        return (pop, sessionLocal, localModel, cloudTools, allowEdits);
    }

    private (Popup, Border, Button, Button, StackPanel, StackPanel) BuildMeterPopup()
    {
        var pop = new Popup
        {
            PlacementTarget = _meterHandle,
            Placement = PlacementMode.Top,
            StaysOpen = false,
            AllowsTransparency = true,
            VerticalOffset = -8,
            HorizontalOffset = -170,
        };
        var card = new Border
        {
            Background = UiTheme.PopupBg,
            BorderBrush = UiTheme.PopupBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(14, 11, 14, 13),
            Width = 376,
            MaxHeight = 560,
            Effect = new DropShadowEffect { BlurRadius = 26, ShadowDepth = 8, Opacity = 0.26, Color = Colors.Black },
        };
        var rootGrid = new Grid();
        rootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        rootGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // 精密分段 Tab 槽：默认直接显示「模型与思考」，点击零延迟切换并同步高亮
        var segTrack = new Border
        {
            Background = UiTheme.CardSoft,
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(3),
            Margin = new Thickness(0, 0, 0, 10),
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        var tabs = new StackPanel { Orientation = Orientation.Horizontal };
        var modelBtn = UiTheme.CreatePillButton("模型与思考", primary: true);
        modelBtn.FontSize = 11.6;
        modelBtn.Padding = new Thickness(11, 4, 11, 4);
        modelBtn.Margin = new Thickness(0, 0, 3, 0);
        var usageBtn = UiTheme.CreatePillButton("本轮用量", quiet: true);
        usageBtn.FontSize = 11.6;
        usageBtn.Padding = new Thickness(11, 4, 11, 4);
        tabs.Children.Add(modelBtn);
        tabs.Children.Add(usageBtn);
        segTrack.Child = tabs;
        Grid.SetRow(segTrack, 0);
        rootGrid.Children.Add(segTrack);

        var bodyStack = new StackPanel();
        var modelPane = new StackPanel { Visibility = Visibility.Visible };
        var usagePane = new StackPanel { Visibility = Visibility.Collapsed };
        bodyStack.Children.Add(modelPane);
        bodyStack.Children.Add(usagePane);

        var bodyScroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = bodyStack,
        };
        Grid.SetRow(bodyScroll, 1);
        rootGrid.Children.Add(bodyScroll);

        modelBtn.Click += (_, _) => SelectMeterTab(showModel: true);
        usageBtn.Click += (_, _) => SelectMeterTab(showModel: false);

        card.Child = rootGrid;
        pop.Child = card;
        pop.Opened += (_, _) => UiMotion.PopOpen(card);
        return (pop, card, usageBtn, modelBtn, usagePane, modelPane);
    }

    private void SyncMeterTabVisuals()
    {
        void StyleTab(Button btn, bool active)
        {
            btn.Background = active ? UiTheme.PrimaryBtnBg : Brushes.Transparent;
            btn.Foreground = active ? UiTheme.PrimaryBtnFg : UiTheme.InkSecondary;
            btn.BorderBrush = active ? UiTheme.PrimaryBtnBg : Brushes.Transparent;
            btn.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
        }
        StyleTab(_meterModelTabBtn, _meterShowModel);
        StyleTab(_meterUsageTabBtn, !_meterShowModel);
        _meterModelPane.Visibility = _meterShowModel ? Visibility.Visible : Visibility.Collapsed;
        _meterUsagePane.Visibility = _meterShowModel ? Visibility.Collapsed : Visibility.Visible;
    }

    private void SelectMeterTab(bool showModel)
    {
        if (_meterShowModel == showModel && (showModel ? _meterModelPane.Children.Count > 0 : _meterUsagePane.Children.Count > 0))
        {
            SyncMeterTabVisuals();
            return;
        }
        _meterShowModel = showModel;
        SyncMeterTabVisuals();
        if (showModel)
        {
            RenderMeterModelInstantThenRefresh();
        }
        else
        {
            RenderMeterUsagePane();
        }
    }

    // =====================================================================
    // Three-Mode Native Window Switching (Main / Compact / Pet)
    // =====================================================================
    public void SetShellMode(string nextMode)
    {
        if (nextMode == ShellMode) return;
        if (ShellMode == "main" && WindowState == WindowState.Normal)
        {
            _savedMainBounds = new Rect(Left, Top, Width, Height);
        }

        ShellMode = nextMode;
        if (nextMode == "pet")
        {
            RefreshPetMood();
            Pet.Show();
            Pet.PlaySpringEntrance();
            Pet.Activate();
            Hide();
            return;
        }

        Pet.Hide();
        if (!IsVisible) Show();
        Activate();

        if (nextMode == "compact")
        {
            ExitCloudPcView();
            WindowState = WindowState.Normal;
            Topmost = true;
            MinWidth = 380;
            MinHeight = 500;
            Width = 424;
            Height = 610;
            var area = SystemParameters.WorkArea;
            Left = Math.Max(20, area.Right - Width - 26);
            Top = Math.Max(20, area.Bottom - Height - 30);

            _railCol.Width = new GridLength(0);
            PositionSidebar(0, false);
            SetDrawer("");
            _topBarRowDef.Height = new GridLength(42);
            _minWinBtn.Visibility = Visibility.Collapsed;
            _maxWinBtn.Visibility = Visibility.Collapsed;
            _sidebarToggleBtn.Visibility = Visibility.Collapsed;
            _stageRightActions.Visibility = Visibility.Collapsed;
            _compactTopBar.Visibility = Visibility.Visible;
            if (_topMenusPanel != null) _topMenusPanel.Visibility = Visibility.Collapsed;

            string curRoleId = CurrentView.StartsWith("role:") ? CurrentView[5..] : "lead";
            string curAvKey = CurrentView.StartsWith("group:") ? "group"
                : CurrentView.StartsWith("role:") ? (FindRole(curRoleId)?["avatar"]?.GetValue<string>() ?? curRoleId)
                : "lead";
            _compactAvatarHost.Child = new AvatarControl(curAvKey, 22, roleId: curRoleId);
            _compactTitle.Text = _stageTitle.Text;

            ApplyStageHeroMode(_conversationRuns.Count == 0);
            if (_conversationRuns.Count == 0) RenderMessages(animateStage: false, scrollToBottom: false);
            UiMotion.SpringPopIn(_outerFrame, fromScale: 0.975, fromY: 10.0, stiffness: 450.0, damping: 29.0);
        }
        else // "main"
        {
            Topmost = false;
            MinWidth = 860;
            MinHeight = 600;
            Left = _savedMainBounds.Left;
            Top = _savedMainBounds.Top;
            Width = _savedMainBounds.Width;
            Height = _savedMainBounds.Height;

            _railCol.Width = new GridLength(0);
            PositionSidebar(_sidebarVisible ? SidebarWidth : 0, false);
            _topBarRowDef.Height = new GridLength(30);
            _minWinBtn.Visibility = Visibility.Visible;
            _maxWinBtn.Visibility = Visibility.Visible;
            _sidebarToggleBtn.Visibility = Visibility.Visible;
            _stageRightActions.Visibility = Visibility.Visible;
            _compactTopBar.Visibility = Visibility.Collapsed;
            if (_topMenusPanel != null) _topMenusPanel.Visibility = Visibility.Visible;

            ApplyStageHeroMode(_conversationRuns.Count == 0);
            if (_conversationRuns.Count == 0) RenderMessages(animateStage: false, scrollToBottom: false);
            UiMotion.SpringPopIn(_outerFrame, fromScale: 0.985, fromY: 6.0, stiffness: 480.0, damping: 32.0);
        }
        _promptInput.Focus();
    }

    private void RefreshPetMood()
    {
        bool awaitingApproval = _currentRun?["approval"] is JsonObject
            || _activeRuns.Any(a => a?["awaiting_approval"]?.GetValue<bool>() == true);
        int runningCount = _activeRuns.Count;
        bool hasDraft = !string.IsNullOrWhiteSpace(_promptInput.Text);
        Pet.UpdateState(VoiceEngine.IsCallActive, awaitingApproval, runningCount, hasDraft);
    }

    // =====================================================================
    // Backend Initialization & Live Synchronization
    // =====================================================================
    private async Task InitializeWorkbenchAsync()
    {
        int gen = _openConversationGen;
        try
        {
            var settings = await Engine.GetAsync("/api/settings");
            _roles = settings["roles"]?.AsArray() ?? new JsonArray();
            _providers = settings["providers"]?.AsObject() ?? new JsonObject();
            _apiPresets = settings["api_presets"]?.AsArray() ?? new JsonArray();
            _workspacePath = settings["workspace"]?.GetValue<string>() ?? "";
            _hostState = settings["host_state"]?.AsObject() ?? new JsonObject();
            _subagentConfig = settings["subagent"]?.AsObject() ?? new JsonObject();
            _turboState = settings["turbo"]?.AsObject() ?? new JsonObject();

            PopulateDispatchRoleCombo();
            await RefreshSidebarAsync();
            if (gen == _openConversationGen) await OpenConversationAsync("role:lead");
        }
        catch (Exception ex)
        {
            ShowNotice("初始化失败：" + ex.Message);
        }
    }

    private void PopulateDispatchRoleCombo()
    {
        _dispatchRoleCombo.Items.Clear();
        foreach (var item in _roles)
        {
            if (item is not JsonObject r) continue;
            string rid = r["id"]?.GetValue<string>() ?? "";
            if (rid == "lead") continue;
            string name = r["name"]?.GetValue<string>() ?? rid;
            var opt = new ComboBoxItem { Content = $"派给 {name}", Tag = rid };
            _dispatchRoleCombo.Items.Add(opt);
            if (rid == _dispatchTargetRole) _dispatchRoleCombo.SelectedItem = opt;
        }
        if (_dispatchRoleCombo.SelectedItem == null && _dispatchRoleCombo.Items.Count > 0)
            _dispatchRoleCombo.SelectedIndex = 0;
    }

    public Task RefreshSidebarAsync() => RefreshSidebarAsync(force: true);

    private async Task RefreshSidebarAsync(bool force)
    {
        var recent = await Engine.GetAsync("/api/runs?detail=sidebar");
        bool directoryChanged = force || !JsonNode.DeepEquals(_groups, recent["groups"])
            || !JsonNode.DeepEquals(_recentRuns, recent["runs"]);
        bool activityChanged = force || !JsonNode.DeepEquals(_activeRuns, recent["active"]);
        bool hostChanged = force || !JsonNode.DeepEquals(_hostState, recent["host_state"]);
        _groups = recent["groups"]?.AsArray() ?? new JsonArray();
        _recentRuns = recent["runs"]?.AsArray() ?? new JsonArray();
        _activeRuns = recent["active"]?.AsArray() ?? new JsonArray();
        if (recent["host_state"] is JsonObject hs) _hostState = hs;
        if (recent["automation_notifications"] is JsonArray autoNotifs && autoNotifs.Count > 0)
        {
            var lastN = autoNotifs.OfType<JsonObject>().LastOrDefault();
            if (lastN != null)
            {
                string jName = lastN["name"]?.GetValue<string>() ?? "定时任务";
                string jSum = lastN["summary"]?.GetValue<string>() ?? "已完成";
                ShowNotice($"⏰ 后台自动化「{jName}」已执行完成：{jSum}", "info");
            }
        }

        if (hostChanged) UpdateLiveConnectionFooter();
        if (activityChanged) UpdateInboxBadge();
        if (directoryChanged || activityChanged) RenderContacts();
        if (directoryChanged) RenderRecentSessions();
        if (activityChanged) RefreshPetMood();
    }

    private void UpdateLiveConnectionFooter()
    {
        bool relayConnected = _hostState["relay_connected"]?.GetValue<bool>() ?? false;
        bool relayEnabled = _hostState["relay_enabled"]?.GetValue<bool>() ?? false;
        if (relayConnected)
        {
            _liveStatusDot.Fill = UiTheme.BrushHex("#10B981");
            _liveStatusText.Text = "远程已连";
            _liveStatusDot.Visibility = Visibility.Visible;
            _liveStatusText.Visibility = Visibility.Visible;
        }
        else if (relayEnabled)
        {
            _liveStatusDot.Fill = UiTheme.AmberText;
            _liveStatusText.Text = "远程重连中…";
            _liveStatusDot.Visibility = Visibility.Visible;
            _liveStatusText.Visibility = Visibility.Visible;
        }
        else
        {
            // 本机正常运行时保持极简留白，不堆砌「本地服务已就绪」等系统废话
            _liveStatusDot.Visibility = Visibility.Collapsed;
            _liveStatusText.Visibility = Visibility.Collapsed;
            _liveStatusText.Text = "";
        }
    }

    private void UpdateInboxBadge()
    {
        int n = _activeRuns.Count;
        _inboxCountText.Text = n.ToString();
        _inboxBadge.Visibility = n > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    public void ToggleCloudPcView()
    {
        if (_cloudPcMode) ExitCloudPcView();
        else OpenCloudPcView();
    }

    internal void PreviewCloudPcForTest(string? imagePath, string activeWindow, string[]? windows, bool takeover)
    {
        OpenCloudPcView();
        _cloudPcView.ApplyPreviewForTest(imagePath, activeWindow, windows, takeover);
    }

    public void OpenCloudPcView()
    {
        if (ShellMode != "main") SetShellMode("main");
        if (_cloudPcMode) return;
        _cloudPcMode = true;
        _splitStageGrid.ColumnDefinitions[0].MinWidth = 390;
        FitCloudWorkspace();
        FitDrawer();
        _cloudPcDockCol.MinWidth = 420;
        _cloudPcDockCol.Width = new GridLength(0.95, GridUnitType.Star);
        _cloudPcSplitter.Visibility = Visibility.Visible;
        _cloudPcView.Visibility = Visibility.Visible;
        _cloudPcView.SetActive(true);
        UiMotion.SlideFadeIn(_cloudPcView, fromY: 8, durationMs: 200);
        UpdateCloudPcEntryVisuals();
    }

    private void ExitCloudPcView()
    {
        if (!_cloudPcMode) return;
        _cloudPcMode = false;
        _cloudPcView.SetActive(false);
        _cloudPcView.Visibility = Visibility.Collapsed;
        _cloudPcSplitter.Visibility = Visibility.Collapsed;
        _cloudPcDockCol.MinWidth = 0;
        _cloudPcDockCol.Width = new GridLength(0);
        _splitStageGrid.ColumnDefinitions[0].MinWidth = 0;
        _splitStageGrid.ColumnDefinitions[0].Width = new GridLength(1, GridUnitType.Star);
        FitCloudWorkspace();
        FitDrawer();
        UpdateCloudPcEntryVisuals();
    }

    private bool _floatingSidebar, _shortHeader;
    private const double SplitMinWidth = 390 + 5 + 420;

    private void FitCloudWorkspace()
    {
        // Retain the user's sidebar preference across temporary split view layouts.
        bool overlay = _cloudPcMode && ActualWidth < SidebarWidth + SplitMinWidth + 4;
        if (overlay == _floatingSidebar) return;
        _floatingSidebar = overlay;
        PositionSidebar(!overlay && _sidebarVisible && ShellMode == "main" ? SidebarWidth : 0, false);
    }

    private void ToggleSidebar()
    {
        if (ShellMode != "main") return;
        if (_floatingSidebar)
        {
            PositionSidebar(_sidebarSurface.IsHitTestVisible ? 0 : SidebarWidth);
            return;
        }
        _sidebarVisible = !_sidebarVisible;
        PositionSidebar(_sidebarVisible ? SidebarWidth : 0);
    }

    private void UpdateCloudPcEntryVisuals()
    {
        if (_shortHeader)
        {
            _cloudPcTopBtn.Content = UiTheme.CreateVectorIcon("monitor",
                _cloudPcOnline ? UiTheme.Emerald : UiTheme.InkSecondary, 14);
            _cloudPcTopBtn.Background = _cloudPcMode ? UiTheme.SpruceSoft : Brushes.Transparent;
            return;
        }
        // 与「语音」「产物」保持完全统一的克制无框风格，在线时仅以 5px 精致状态圆点轻柔示意，彻底告别突兀大绿框
        if (_cloudPcMode)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            row.Children.Add(new Ellipse { Width = 5.5, Height = 5.5, Fill = UiTheme.Emerald, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(UiTheme.CreateIconText("monitor", "收起电脑", UiTheme.InkPrimary, UiTheme.InkPrimary, 12.2, 11.6, FontWeights.Medium));
            _cloudPcTopBtn.Content = row;
            _cloudPcTopBtn.Background = UiTheme.CardHover;
            _cloudPcTopBtn.BorderBrush = Brushes.Transparent;
        }
        else if (_cloudPcOnline)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            row.Children.Add(new Ellipse { Width = 5.5, Height = 5.5, Fill = UiTheme.Emerald, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(UiTheme.CreateIconText("monitor", "Bot 的电脑", UiTheme.InkSecondary, UiTheme.InkSecondary, 12.2, 11.6));
            _cloudPcTopBtn.Content = row;
            _cloudPcTopBtn.Background = Brushes.Transparent;
            _cloudPcTopBtn.BorderBrush = Brushes.Transparent;
        }
        else
        {
            _cloudPcTopBtn.Content = UiTheme.CreateIconText("monitor", "Bot 的电脑", UiTheme.InkSecondary, UiTheme.InkSecondary, 13, 12.3);
            _cloudPcTopBtn.Background = Brushes.Transparent;
            _cloudPcTopBtn.BorderBrush = Brushes.Transparent;
        }
    }

    private void MaybeAutoOpenCloudPcForLatestRun()
    {
        if (!_cloudPcConfigured || _cloudPcMode) return;
        var lastRun = _conversationRuns.LastOrDefault();
        if (lastRun == null) return;
        string rid = lastRun["id"]?.GetValue<string>() ?? "";
        if (string.IsNullOrEmpty(rid) || _autoOpenedCloudPcRuns.Contains(rid)) return;
        string status = lastRun["status"]?.GetValue<string>() ?? "";
        if (status is not ("running" or "done" or "partial")) return;
        if (lastRun["events"] is not JsonArray evs) return;
        bool hasCloudActivity = evs.OfType<JsonObject>().Any(e => e["phase"]?.GetValue<string>() == "cloud_pc_activity");
        if (hasCloudActivity)
        {
            _autoOpenedCloudPcRuns.Add(rid);
            OpenCloudPcView();
        }
    }

    public Task OpenConversationAsync(string roomOrView, string? sessionId = null) =>
        TryOpenConversationAsync(roomOrView, sessionId);

    private async Task<bool> TryOpenConversationAsync(string roomOrView, string? sessionId = null)
    {
        if (_floatingSidebar && _sidebarSurface.IsHitTestVisible) PositionSidebar(0);
        if (_p2pViewActive) ExitP2pView(renderSidebar: false);
        int gen = ++_openConversationGen;
        _openRequest?.Cancel();
        using var request = new CancellationTokenSource();
        _openRequest = request;
        var pending = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(190) };
        pending.Tick += (_, _) =>
        {
            pending.Stop();
            if (_openRequest != request || request.IsCancellationRequested) return;
            _openingRoom.Visibility = Visibility.Visible;
            UiMotion.SlideFadeIn(_openingRoom, fromY: -3, durationMs: 110);
        };
        pending.Start();
        try
        {
            ShowNotice("");
            bool machine = roomOrView == "machine";
            string url = machine ? "/api/runs?detail=machine"
                : $"/api/runs?detail=page&room={Uri.EscapeDataString(roomOrView)}&session={Uri.EscapeDataString(sessionId ?? "latest")}";
            JsonObject page;
            try { page = await Engine.GetAsync(url, request.Token); }
            catch (Exception ex) when (!request.IsCancellationRequested && ex is System.Net.Http.HttpRequestException or IOException)
            {
                // Only retry a failed transport read, never a message submission.
                await Task.Delay(80, request.Token);
                page = await Engine.GetAsync(url, request.Token);
            }
            if (gen != _openConversationGen) return false;
            var rows = page["runs"]!.AsArray();
            var loadedRuns = rows.OfType<JsonObject>().Reverse().ToList();

            // Commit the view, session and draft together. Stale requests never own a new room.
            _meterModelRenderGen++;
            if (_meterPopup.IsOpen) _meterPopup.IsOpen = false;
            CurrentView = roomOrView;
            string directory = roomOrView.StartsWith("group:") ? "groups" : "private";
            if (!machine && _directoryTab != directory)
            {
                _directoryTab = directory;
                UpdateDirectoryTabs(animate: true);
            }
            ActiveMode = machine ? "machine" : roomOrView.StartsWith("group:") ? "group" : "chat";
            _hasMoreHistory = !machine && rows.Count >= 30;
            if (!machine)
            {
                CurrentSession = page["session"]?.GetValue<string>() ?? "main";
                CurrentEpoch = page["epoch"]?.GetValue<int>() ?? 0;
                ApplySessionsDropdown(page["sessions"]?.AsArray() ?? new JsonArray());
            }
            ResetMessageStreamCache(clearAnimated: true);
            _conversationRuns.Clear();
            _conversationRuns.AddRange(loadedRuns);
            _currentRun = _conversationRuns.LastOrDefault();

            RestoreDraft();
            RenderPendingAttachments();
            RenderQueueBar();
            UpdateHeaderAndMentions();
            UpdateScopeUi();
            VoiceWindow?.RefreshCallerIdentity();
            HidePredictionBar();
            if (CurrentView != "machine" && !IsCurrentRoomBusy() && _currentRun?["status"]?.GetValue<string>() is "done" or "partial")
            {
                _ = RefreshNextPredictionAsync();
            }
            RenderMessages(animateStage: true);
            RenderContacts();
            if (!string.IsNullOrEmpty(_drawerKind)) RenderDrawer();
            return gen == _openConversationGen && CurrentView == roomOrView &&
                (sessionId is null or "latest" || CurrentSession == sessionId);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (gen == _openConversationGen) ShowNotice("切换会话失败：" + ex.Message);
        }
        finally
        {
            pending.Stop();
            if (_openRequest == request)
            {
                _openRequest = null;
                _openingRoom.Visibility = Visibility.Collapsed;
            }
        }
        return false;
    }

    private async Task LoadOlderMessagesAsync()
    {
        if (_loadingMoreHistory || !_hasMoreHistory || CurrentView == "machine" || _conversationRuns.Count == 0) return;
        string oldestId = _conversationRuns[0]["id"]?.GetValue<string>() ?? "";
        if (string.IsNullOrEmpty(oldestId)) return;

        int gen = _openConversationGen;
        _loadingMoreHistory = true;
        try
        {
            var page = await Engine.GetAsync(
                $"/api/runs?detail=page&room={Uri.EscapeDataString(CurrentView)}&session={Uri.EscapeDataString(CurrentSession)}&before={Uri.EscapeDataString(oldestId)}");
            if (gen != _openConversationGen || _conversationRuns.FirstOrDefault()?["id"]?.GetValue<string>() != oldestId) return;
            var rawOlder = page["runs"]?.AsArray() ?? new JsonArray();
            var fetched = rawOlder.OfType<JsonObject>().Reverse().ToList();
            AddEarlierPage(fetched, rawOlder.Count >= 30, keepAnchor: true);
        }
        catch (Exception ex) { if (gen == _openConversationGen) ShowNotice(ex.Message); }
        finally { _loadingMoreHistory = false; }
    }

    private void ApplySessionsDropdown(JsonArray sessions)
    {
        _currentSessionsList = sessions;
        _sessionListStack.Children.Clear();
        bool currentLocalOnly = false;
        string currentBtnLabel = "新会话 ▾";
        int total = sessions.Count;

        for (int i = 0; i < total; i++)
        {
            if (sessions[i] is not JsonObject s) continue;
            string sid = s["id"]?.GetValue<string>() ?? "main";
            string title = s["title"]?.GetValue<string>() ?? "新会话";
            bool loc = s["local_only"]?.GetValue<bool>() ?? false;
            bool selected = sid == CurrentSession;
            string cleanTitle = $"{(loc ? "仅本地 · " : "")}{title}";
            string itemLabel = cleanTitle;

            if (selected)
            {
                currentLocalOnly = loc;
                string shortLabel = cleanTitle.Length > 20 ? cleanTitle[..20] + "…" : cleanTitle;
                currentBtnLabel = $"{shortLabel} ▾";
            }

            var rowBorder = new Border
            {
                Background = selected ? UiTheme.SpruceSoft : Brushes.Transparent,
                BorderBrush = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10, 6.5, 6, 6.5),
                Margin = new Thickness(0, 1, 0, 1),
                Cursor = Cursors.Hand,
            };

            var rowDock = new DockPanel { LastChildFill = true };

            var delBtn = new Border
            {
                Width = 24,
                Height = 22,
                CornerRadius = new CornerRadius(7),
                Background = Brushes.Transparent,
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = "删除此会话",
                Child = new TextBlock
                {
                    Text = "✕",
                    FontSize = 11,
                    Foreground = UiTheme.InkMuted,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                }
            };
            delBtn.MouseEnter += (_, _) =>
            {
                delBtn.Background = UiTheme.DangerSoft;
                ((TextBlock)delBtn.Child).Foreground = UiTheme.DangerText;
            };
            delBtn.MouseLeave += (_, _) =>
            {
                delBtn.Background = Brushes.Transparent;
                ((TextBlock)delBtn.Child).Foreground = UiTheme.InkMuted;
            };
            string capturedSid = sid;
            delBtn.MouseLeftButtonUp += async (_, e) =>
            {
                e.Handled = true;
                await DeleteSessionAsync(capturedSid);
            };
            DockPanel.SetDock(delBtn, Dock.Right);
            rowDock.Children.Add(delBtn);

            var lbl = new TextBlock
            {
                Text = itemLabel,
                FontSize = 12.5,
                FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = UiTheme.InkPrimary,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            rowDock.Children.Add(lbl);
            rowBorder.Child = rowDock;

            rowBorder.MouseEnter += (_, _) =>
            {
                if (!selected) rowBorder.Background = UiTheme.CardHover;
            };
            rowBorder.MouseLeave += (_, _) =>
            {
                if (!selected) rowBorder.Background = Brushes.Transparent;
            };
            rowBorder.MouseLeftButtonUp += async (_, _) =>
            {
                _sessionPopup.IsOpen = false;
                if (capturedSid != CurrentSession)
                {
                    await OpenConversationAsync(CurrentView, capturedSid);
                }
            };

            _sessionListStack.Children.Add(rowBorder);
        }

        _sessionPickerText.Text = currentBtnLabel;
        _sessionPickerBtn.ToolTip = $"当前会话：{currentBtnLabel}（点击切换、新建、压缩或清空上下文）";
        _sessionLocalCheck.IsChecked = currentLocalOnly;
    }

    private void BuildMentions(JsonArray members)
    {
        _mentionsBar.Visibility = Visibility.Visible;
        var choose = UiTheme.CreatePillButton("@ 点名");
        choose.Padding = new Thickness(9,4,9,4);
        choose.Margin = new Thickness(0,0,8,4);
        choose.ToolTip = "选择一位或多位成员，也可以直接输入 @成员名";
        var open = false;
        var hint = new TextBlock
        {
            Foreground = UiTheme.InkSecondary, FontSize = 11.8,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0,0,8,4),
        };
        var clear = UiTheme.CreatePillButton("清除", quiet:true);
        clear.Foreground = UiTheme.InkSecondary;
        clear.Padding = new Thickness(6,4,6,4);
        clear.Margin = new Thickness(0,0,0,4);
        _mentionsBar.Children.Add(choose);
        _mentionsBar.Children.Add(hint);
        var options = new Dictionary<string, Button>();
        void Refresh()
        {
            choose.Content = open ? "完成" : "@ 点名";
            hint.Text = open ? "可多选" : "不点名时全员参与";
            hint.Visibility = open || _selectedMentions.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            clear.Visibility = _selectedMentions.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            foreach (var (id, button) in options)
            {
                bool on = _selectedMentions.Contains(id);
                button.Visibility = open || on ? Visibility.Visible : Visibility.Collapsed;
                button.Background = on ? UiTheme.LineStrong : Brushes.Transparent;
                button.Foreground = on ? UiTheme.InkPrimary : UiTheme.InkSecondary;
                var label = (TextBlock)button.Content;
                label.Text = (on && open ? "✓ " : "@") + FriendlyRoleName(id) + (on && !open ? "  ×" : "");
                System.Windows.Automation.AutomationProperties.SetItemStatus(button, on ? "已点名" : "未点名");
            }
        }
        choose.Click += (_, _) =>
        {
            open = !open;
            Refresh();
            if (!open) _promptInput.Focus();
        };
        foreach (var member in members)
        {
            string id = member?.ToString() ?? "";
            if (id.Length == 0 || options.ContainsKey(id)) continue;
            var item = UiTheme.RowButton("点名" + FriendlyRoleName(id));
            item.MinHeight = 27;
            item.Padding = new Thickness(7,3,7,3);
            item.Margin = new Thickness(0,0,4,4);
            item.Content = new TextBlock { FontSize = 12, MaxWidth = 146, TextTrimming = TextTrimming.CharacterEllipsis };
            item.ToolTip = FriendlyRoleName(id);
            item.Click += (_, _) =>
            {
                if (!_selectedMentions.Add(id)) _selectedMentions.Remove(id);
                Refresh();
                if (!open) _promptInput.Focus();
            };
            options[id] = item;
            _mentionsBar.Children.Add(item);
        }
        clear.Click += (_, _) => { _selectedMentions.Clear(); Refresh(); if (!open) _promptInput.Focus(); };
        _mentionsBar.Children.Add(clear);
        Refresh();
    }

    private void UpdateHeaderAndMentions()
    {
        string next = CurrentConvKey();
        if (!Equals(_mentionsBar.Tag, next))
        {
            if (_mentionsBar.Tag is string previous && _selectedMentions.Count != 0)
                _mentionDrafts[previous] = _selectedMentions.ToArray();
            _selectedMentions.Clear();
            if (_mentionDrafts.Remove(next, out var selected))
                _selectedMentions.UnionWith(selected);
            _mentionsBar.Tag = next;
        }
        _mentionsBar.Children.Clear();

        if (CurrentView == "machine")
        {
            _headerAvatarHost.Child = new AvatarControl("builder", 32);
            _stageTitle.Text = "本机工作目录操作";
            _stageSubtitle.Text = string.IsNullOrEmpty(_workspacePath) ? "未选择目录" : _workspacePath;
            _stageSubtitle.Visibility = Visibility.Visible;
            _mentionsBar.Visibility = Visibility.Collapsed;
            _teamGroupBtn.Visibility = Visibility.Collapsed;
            _sessionPickerBtn.Visibility = Visibility.Collapsed;
            _deleteSessionBtn.Visibility = Visibility.Collapsed;
            _resetCtxBtn.Visibility = Visibility.Collapsed;
            return;
        }

        _stageSubtitle.Visibility = Visibility.Collapsed;
        _sessionPickerBtn.Visibility = Visibility.Visible;
        _deleteSessionBtn.Visibility = Visibility.Visible;
        _resetCtxBtn.Visibility = Visibility.Visible;

        if (CurrentView.StartsWith("group:"))
        {
            var grp = FindGroup(CurrentView[6..]);
            _headerAvatarHost.Child = new AvatarControl("group", 32);
            _stageTitle.Text = grp?["name"]?.GetValue<string>() ?? "群聊";
            var memArr = grp?["members"]?.AsArray() ?? new JsonArray();
            _stageTitle.ToolTip = $"群聊 · {memArr.Count} 位成员";
            _stageSubtitle.Text = $"群聊 · {memArr.Count} 位成员";
            _teamGroupBtn.Visibility = Visibility.Collapsed;

            _meterHandle.Child = UiTheme.CreateIconText("cpu", "用量 ▾", UiTheme.InkSecondary, UiTheme.InkSecondary, 12, 11.8);
            _meterHandle.ToolTip = "查看用量或切换总管模型";
            _selectedMentions.IntersectWith(memArr.Select(x => x?.ToString() ?? ""));
            BuildMentions(memArr);
        }
        else
        {
            string rid = CurrentView.StartsWith("role:") ? CurrentView[5..] : "lead";
            var rObj = FindRole(rid);
            _headerAvatarHost.Child = new AvatarControl(rObj?["avatar"]?.GetValue<string>() ?? rid, 32, roleId: rid);
            _stageTitle.Text = rObj?["name"]?.GetValue<string>() ?? rid;
            string rawDesc = rObj?["description"]?.GetValue<string>() ?? "";
            _stageSubtitle.Text = FriendlyPartnerDesc(rid, rawDesc);
            _stageTitle.ToolTip = _stageSubtitle.Text;
            string activeModel = rObj?["model"]?.GetValue<string>() ?? rObj?["provider"]?.GetValue<string>() ?? "模型";
            _meterHandle.ToolTip = activeModel + "  ·  模型与用量";
            int maxChars = ShellMode == "compact" ? 11 : 20;
            if (activeModel.Length > maxChars) activeModel = activeModel[..maxChars] + "…";
            _meterHandle.Child = UiTheme.CreateIconText("cpu", activeModel + " ▾", UiTheme.InkSecondary, UiTheme.InkSecondary, 12, 11.8);
            _mentionsBar.Visibility = Visibility.Collapsed;
            _teamGroupBtn.Visibility = rid == "lead" ? Visibility.Visible : Visibility.Collapsed;
        }

        if (ShellMode == "compact")
        {
            string curRoleId = CurrentView.StartsWith("role:") ? CurrentView[5..] : "lead";
            string curAvKey = CurrentView.StartsWith("group:") ? "group"
                : CurrentView.StartsWith("role:") ? (FindRole(curRoleId)?["avatar"]?.GetValue<string>() ?? curRoleId)
                : "lead";
            _compactAvatarHost.Child = new AvatarControl(curAvKey, 22, roleId: curRoleId);
            _compactTitle.Text = _stageTitle.Text;
        }
    }

    private static string FriendlyPartnerDesc(string roleId, string fallback)
    {
        return roleId switch
        {
            "lead" => "任务规划、拆解与综合协作",
            "companion" => "日常交流、快速问答与思路整理",
            "companion2" => "头脑风暴、创意发散与方案构思",
            "writer" => "文案撰写、文档整理与内容润色",
            "planner" => "目标拆解、步骤规划与进度梳理",
            "research" => "资料检索、信息核查与方案对比",
            "builder" => "代码编写、问题排查与工具执行",
            "verifier" => "结果复核、质量检查与细节把关",
            _ => string.IsNullOrWhiteSpace(fallback) ? "专属 AI 助手" : fallback,
        };
    }

    private void UpdateScopeUi()
    {
        bool isMachine = CurrentView == "machine";
        _machinePanel.Visibility = isMachine ? Visibility.Visible : Visibility.Collapsed;
        string machOp = (_machineToolCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "list";
        _machinePathInput.Visibility = machOp == "powershell" ? Visibility.Collapsed : Visibility.Visible;
        _machineOverwriteCheck.Visibility = machOp == "write" ? Visibility.Visible : Visibility.Collapsed;
        string folderLeaf = string.IsNullOrEmpty(_workspacePath) ? "选择文件夹" : "目录 · " + System.IO.Path.GetFileName(_workspacePath.TrimEnd('\\', '/'));
        _workspaceBtn.Content = folderLeaf;
        _workspaceBtn.ToolTip = _workspacePath;

        bool isSingleRole = CurrentView.StartsWith("role:");
        bool isLeadRoom = CurrentView == "role:lead";
        _dispatchRoleCombo.Visibility = isLeadRoom && ActiveMode == "dispatch" ? Visibility.Visible : Visibility.Collapsed;

        bool locMod = _localModelCheck.IsChecked == true;
        bool cloudTool = _cloudToolsCheck.IsChecked == true;
        bool allowEdit = _allowEditsCheck.IsChecked == true;

        _attachBtn.Visibility = isMachine ? Visibility.Collapsed : Visibility.Visible;
        _toolsHubBtn.Visibility = isMachine ? Visibility.Collapsed : Visibility.Visible;
        _contextRefBtn.Visibility = Visibility.Collapsed;
        _autoRouterBtn.Visibility = Visibility.Collapsed;
        _autoVerifyBtn.Visibility = Visibility.Collapsed;
        _modeMenuBtn.Visibility = Visibility.Collapsed;
        _accessMenuBtn.Visibility = Visibility.Collapsed;

        // 仅在启用特定能力时展示轻盈、可一键关闭的状态胶囊，默认标准对话保持极简零干扰
        _activeCapsRow.Children.Clear();
        void AddActiveChip(string iconKey, string label, Brush bg, Brush fg, Action onClear)
        {
            var pill = UiTheme.RowButton($"关闭{label}");
            pill.Background = bg;
            pill.MinHeight = 27;
            pill.Padding = new Thickness(8,3,7,3);
            pill.Margin = new Thickness(0,0,5,3);
            pill.ToolTip = $"关闭{label}";
            var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            row.Children.Add(UiTheme.CreateVectorIcon(iconKey, fg, 11));
            row.Children.Add(new TextBlock { Text = label, FontSize = 11.2, FontWeight = FontWeights.Medium, Foreground = UiTheme.InkPrimary, Margin = new Thickness(4.5, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(new TextBlock { Text = "×", FontSize = 11.5, Foreground = UiTheme.InkMuted, VerticalAlignment = VerticalAlignment.Center });
            pill.Content = row;
            pill.Click += (_, _) => { onClear(); UpdateScopeUi(); _promptInput.Focus(); };
            _activeCapsRow.Children.Add(pill);
        }

        if (!isMachine)
        {
            if (isSingleRole && ActiveMode != "chat")
            {
                string mLbl = ActiveMode == "fanout" ? "并行" : (ActiveMode == "dispatch" ? "指定" : "协同");
                AddActiveChip("sparkles", mLbl, UiTheme.CardSoft, UiTheme.InkPrimary, () => ActiveMode = "chat");
            }
            if (locMod) AddActiveChip("shield", "离线本地", UiTheme.CardSoft, UiTheme.Emerald, () => _localModelCheck.IsChecked = false);
            if (allowEdit) AddActiveChip("folder", "可编辑目录", UiTheme.CardSoft, UiTheme.InkPrimary, () => _allowEditsCheck.IsChecked = false);
            else if (cloudTool) AddActiveChip("folder", "可读取目录", UiTheme.CardSoft, UiTheme.InkPrimary, () => _cloudToolsCheck.IsChecked = false);
        }

        if (_dispatchRoleCombo.Visibility == Visibility.Visible) _activeCapsRow.Children.Add(_dispatchRoleCombo);
        int activeCount = _activeCapsRow.Children.Count;
        _activeCapsRow.Visibility = activeCount == 0 ? Visibility.Collapsed : Visibility.Visible;
        _toolsHubBtn.Content = UiTheme.CreateIconText(
            "sliders",
            "工具",
            activeCount > 0 ? UiTheme.InkPrimary : UiTheme.InkSecondary,
            activeCount > 0 ? UiTheme.InkPrimary : UiTheme.InkSecondary,
            12.2,
            11.5);
        _attachmentsBar.Visibility = !isMachine && PendingAttachments.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        _promptPlaceholder.Text = isMachine
            ? (machOp == "powershell" ? "输入要运行的命令（Ctrl+Enter 执行）…" : machOp == "write" ? "输入要写入文件的内容（Ctrl+Enter 执行）…" : "点右侧直接查看文件夹…")
            : $"给{_stageTitle.Text}发消息…";

        _scopeFootText.Text = "";
        UpdateSendEnabled();
    }

    private bool IsCurrentRoomBusy()
    {
        return _conversationRuns.Any(r => r["status"]?.GetValue<string>() is "running" or "waiting_pc")
            || _currentRun?["status"]?.GetValue<string>() is "running" or "waiting_pc";
    }

    private string CurrentConvKey() => CurrentView + "::" + CurrentSession;

    private int CurrentQueueCount()
        => _queuedByConv.TryGetValue(CurrentConvKey(), out var list) ? list.Count : 0;

    private void UpdateSendEnabled()
    {
        bool busyInRoom = IsCurrentRoomBusy();
        _meterHandle.Visibility = busyInRoom && ShellMode == "compact" ? Visibility.Collapsed : Visibility.Visible;
        _stopRunBtn.Visibility = busyInRoom ? Visibility.Visible : Visibility.Collapsed;
        if (CurrentView == "machine")
        {
            _interruptSendBtn.Visibility = Visibility.Collapsed;
            string op = (_machineToolCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "list";
            bool needsText = op is "write" or "powershell";
            _sendBtn.IsEnabled = !busyInRoom && (!needsText || !string.IsNullOrWhiteSpace(_promptInput.Text));
            if (_sendBtnVisualTag != "machine")
            {
                _sendBtnVisualTag = "machine";
                _sendBtn.Width = double.NaN;
                _sendBtn.Padding = new Thickness(11, 4.5, 11, 4.5);
                _sendBtn.Content = UiTheme.CreateIconText("send", "发送", UiTheme.PrimaryBtnFg, UiTheme.PrimaryBtnFg, 12.5, 12.4, FontWeights.SemiBold);
                _sendBtn.ToolTip = "执行工具命令";
            }
        }
        else
        {
            bool hasContent = !string.IsNullOrWhiteSpace(_promptInput.Text) || PendingAttachments.Count > 0;
            int qCount = CurrentQueueCount();
            bool willQueue = busyInRoom || qCount > 0;
            _interruptSendBtn.Visibility = (willQueue && hasContent) ? Visibility.Visible : Visibility.Collapsed;
            bool ready = !_uploadsInFlight.ContainsKey(PendingAttachments) && !_submitting.Contains(CurrentConvKey());
            _sendBtn.IsEnabled = ready && hasContent;
            _interruptSendBtn.IsEnabled = ready;
            string desiredTag = willQueue ? $"queue:{qCount}" : "send";
            if (_sendBtnVisualTag != desiredTag)
            {
                _sendBtnVisualTag = desiredTag;
                if (willQueue)
                {
                    string lbl = qCount > 0 ? $"排队 ({qCount + 1})" : "排队";
                    _sendBtn.Width = double.NaN;
                    _sendBtn.Padding = new Thickness(11, 4.5, 11, 4.5);
                    _sendBtn.Content = UiTheme.CreateIconText("queue", lbl, UiTheme.PrimaryBtnFg, UiTheme.PrimaryBtnFg, 12, 11.6, FontWeights.SemiBold);
                    _sendBtn.ToolTip = "Enter 加入待发队列；点左侧「插队发」或按 Ctrl+Enter 立即打断当前回复并马上发送";
                }
                else
                {
                    _sendBtn.Width = 31;
                    _sendBtn.Padding = new Thickness(0);
                    _sendBtn.Content = UiTheme.CreateVectorIcon("send", UiTheme.PrimaryBtnFg, 14);
                    _sendBtn.ToolTip = "发送消息（Enter，Shift+Enter 换行）";
                }
            }
        }
    }

    // =====================================================================
    // Rendering Contacts, Recent List & Conversation Stream
    // =====================================================================
    private const double DirectoryTabWidth = (SidebarWidth - 1 - 20 - 6) / 2;

    private static Button SidebarShortcut(string icon, string name, string key)
    {
        var button = UiTheme.RowButton(name);
        button.MinHeight = 35;
        button.Padding = new Thickness(9, 4, 9, 4);
        var content = new DockPanel();
        var hint = new TextBlock
        {
            Text = key, FontSize = 11.3, Foreground = UiTheme.InkMuted,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DockPanel.SetDock(hint, Dock.Right);
        content.Children.Add(hint);
        var glyph = UiTheme.CreateVectorIcon(icon, UiTheme.InkSecondary, 14);
        glyph.Margin = new Thickness(0, 0, 10, 0);
        content.Children.Add(glyph);
        content.Children.Add(new TextBlock
        {
            Text = name, Foreground = UiTheme.InkPrimary, FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center,
        });
        button.Content = content;
        return button;
    }

    private Button DirectoryButton(string label, string tab)
    {
        var button = UiTheme.CreatePillButton(label, quiet: true);
        button.FontSize = 12.6;
        button.Height = 30;
        button.Padding = new Thickness(6, 2, 6, 2);
        button.Width = DirectoryTabWidth;
        button.Click += (_, _) => SelectDirectory(tab);
        return button;
    }

    internal void SelectDirectory(string tab)
    {
        if (_directoryTab == tab || (tab == "groups" && _groups.Count == 0)) return;
        _directoryTab = tab;
        UpdateDirectoryTabs(animate: true);
        RenderContacts();
        UiMotion.CrossfadeStage(_contactsList);
    }

    private void UpdateDirectoryTabs(bool animate = false)
    {
        bool groups = _directoryTab == "groups";
        _tabPrivateBtn.Foreground = groups ? UiTheme.InkMuted : UiTheme.InkPrimary;
        _tabGroupsBtn.Foreground = groups ? UiTheme.InkPrimary : UiTheme.InkMuted;
        _tabGroupsBtn.FontWeight = groups ? FontWeights.SemiBold : FontWeights.Normal;
        _tabPrivateBtn.FontWeight = groups ? FontWeights.Normal : FontWeights.SemiBold;
        double to = groups ? DirectoryTabWidth : 0;
        if (animate) UiMotion.AnimateX(_directorySlider, to, 180);
        else
        {
            _directorySlider.BeginAnimation(TranslateTransform.XProperty, null);
            _directorySlider.X = to;
        }
    }

    internal double DirectorySliderX => _directorySlider.X;

    private void RenderContacts()
    {
        SidebarRendersForTest++;
        if (_sidebarTabsDock != null)
        {
            _sidebarTabsDock.Visibility = _groups.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (_groups.Count == 0 && _directoryTab == "groups")
            {
                _directoryTab = "private";
                UpdateDirectoryTabs();
            }
        }
        string q = _searchBox.Text.Trim().ToLowerInvariant();
        _contactsList.Children.Clear();

        if (_directoryTab == "private")
        {
            // 主角叙事架构：顶部大骨架独立呈现「总管」主角卡；其余专业顾问统一收纳入可折叠「专业团队」抽屉，避免平铺喧宾夺主
            JsonObject? leadRole = null;
            var specialists = new List<JsonObject>();
            foreach (var item in _roles)
            {
                if (item is not JsonObject r) continue;
                string rid = r["id"]?.GetValue<string>() ?? "";
                if (string.Equals(rid, "lead", StringComparison.OrdinalIgnoreCase)) leadRole = r;
                else specialists.Add(r);
            }

            bool MatchesQuery(JsonObject r)
            {
                if (string.IsNullOrEmpty(q)) return true;
                string rid = r["id"]?.GetValue<string>() ?? "";
                string rName = r["name"]?.GetValue<string>() ?? rid;
                string desc = FriendlyPartnerDesc(rid, r["description"]?.GetValue<string>() ?? "");
                return rName.ToLowerInvariant().Contains(q) || desc.ToLowerInvariant().Contains(q);
            }

            if (leadRole != null && MatchesQuery(leadRole))
            {
                string leadName = leadRole["name"]?.GetValue<string>() ?? "总管";
                bool leadActive = !_p2pViewActive && CurrentView == "role:lead";
                bool leadRunning = _activeRuns.Any(a => a?["room"]?.GetValue<string>() == "role:lead");
                string leadSub = leadRunning ? "正在处理任务…" : "你的主理助手";
                _contactsList.Children.Add(CreateLeadHeroCard(
                    leadRole["avatar"]?.GetValue<string>() ?? "lead",
                    leadName,
                    leadSub,
                    leadActive,
                    leadRunning,
                    async () => await OpenConversationAsync("role:lead")));
            }

            var visibleSpecs = specialists.Where(MatchesQuery).ToList();
            if (visibleSpecs.Count > 0)
            {
                bool showAllSpecs = _teamSectionExpanded || !string.IsNullOrEmpty(q);

                // 可折叠「专业团队」抽屉头（收起时微缩陶瓷色点预告，展开时自带一键配色小钮）
                var drawerHead = new Border
                {
                    Background = Brushes.Transparent,
                    CornerRadius = new CornerRadius(9),
                    Padding = new Thickness(9, 7, 7, 7),
                    Margin = new Thickness(0, 4, 0, showAllSpecs ? 4 : 2),
                    Cursor = Cursors.Hand,
                    ToolTip = showAllSpecs ? "点击收起专业团队成员" : "点击展开全部专业团队成员",
                };
                drawerHead.MouseEnter += (_, _) => drawerHead.Background = UiTheme.CardHover;
                drawerHead.MouseLeave += (_, _) => drawerHead.Background = Brushes.Transparent;

                var dhDock = new DockPanel();
                var rightMeta = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

                if (!showAllSpecs && AvatarAppearanceStore.PaletteMode != "mono")
                {
                    // 收起态：3 颗极克制 5.5px 陶瓷色微缩圆点，一眼感知多彩专业团队
                    var previewDots = new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(0, 0, 6, 0),
                    };
                    foreach (string dotHex in new[] { "#4888D8", "#2BA283", "#E47C3E" })
                    {
                        previewDots.Children.Add(new Ellipse
                        {
                            Width = 5.5,
                            Height = 5.5,
                            Fill = UiTheme.BrushHex(dotHex),
                            Margin = new Thickness(0, 0, 2.5, 0),
                            Opacity = 0.88,
                        });
                    }
                    rightMeta.Children.Add(previewDots);
                }
                else if (showAllSpecs)
                {
                    // 展开态：一键配色按钮（切换陶瓷多彩 / 极简黑白 / 自定义当前助手颜色与造型）
                    var paletteBtn = new Border
                    {
                        Width = 22,
                        Height = 22,
                        CornerRadius = new CornerRadius(6),
                        Background = Brushes.Transparent,
                        Margin = new Thickness(0, 0, 4, 0),
                        VerticalAlignment = VerticalAlignment.Center,
                        Cursor = Cursors.Hand,
                        ToolTip = "自定义小伴颜色与全员配色风格",
                        Child = UiTheme.CreateVectorIcon("palette", UiTheme.InkMuted, 11.8),
                    };
                    paletteBtn.MouseEnter += (_, _) => paletteBtn.Background = UiTheme.CardSoft;
                    paletteBtn.MouseLeave += (_, _) => paletteBtn.Background = Brushes.Transparent;
                    paletteBtn.MouseLeftButtonUp += (_, pe) =>
                    {
                        pe.Handled = true;
                        var pcm = new ContextMenu
                        {
                            Background = UiTheme.PopupBg,
                            Foreground = UiTheme.InkPrimary,
                            BorderBrush = UiTheme.PopupBorder,
                        };
                        bool isMono = AvatarAppearanceStore.PaletteMode == "mono";
                        var miCeramic = new MenuItem
                        {
                            Header = (isMono ? "   " : "✓ ") + "陶瓷多彩（2026 默认）",
                            Foreground = UiTheme.InkPrimary,
                        };
                        miCeramic.Click += (_, _) => { AvatarAppearanceStore.SetPaletteMode("ceramic"); RenderContacts(); };
                        var miMono = new MenuItem
                        {
                            Header = (isMono ? "✓ " : "   ") + "极简黑白雕塑",
                            Foreground = UiTheme.InkPrimary,
                        };
                        miMono.Click += (_, _) => { AvatarAppearanceStore.SetPaletteMode("mono"); RenderContacts(); };
                        var miCustomCur = new MenuItem
                        {
                            Header = "自定义当前助手颜色与造型…",
                            Foreground = UiTheme.InkPrimary,
                        };
                        miCustomCur.Click += (_, _) =>
                        {
                            string curRid = CurrentView.StartsWith("role:") ? CurrentView[5..] : "lead";
                            OpenAvatarCustomizer(curRid);
                        };
                        var miResetAll = new MenuItem
                        {
                            Header = "全部恢复默认多彩",
                            Foreground = UiTheme.InkMuted,
                        };
                        miResetAll.Click += (_, _) => { AvatarAppearanceStore.ResetAllOverrides(); RenderContacts(); };
                        pcm.Items.Add(miCeramic);
                        pcm.Items.Add(miMono);
                        pcm.Items.Add(new Separator());
                        pcm.Items.Add(miCustomCur);
                        pcm.Items.Add(miResetAll);
                        pcm.PlacementTarget = paletteBtn;
                        pcm.IsOpen = true;
                    };
                    rightMeta.Children.Add(paletteBtn);
                }

                rightMeta.Children.Add(new TextBlock
                {
                    Text = $"{visibleSpecs.Count}",
                    FontSize = 10.6,
                    Foreground = UiTheme.InkMuted,
                    Margin = new Thickness(0, 0, 5, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                });
                rightMeta.Children.Add(new TextBlock
                {
                    Text = showAllSpecs ? "▾" : "▸",
                    FontSize = 11.2,
                    Foreground = UiTheme.InkMuted,
                    VerticalAlignment = VerticalAlignment.Center,
                });
                DockPanel.SetDock(rightMeta, Dock.Right);
                dhDock.Children.Add(rightMeta);

                dhDock.Children.Add(new TextBlock
                {
                    Text = "专业团队",
                    FontSize = 12.3,
                    FontWeight = FontWeights.Medium,
                    Foreground = showAllSpecs ? UiTheme.InkSecondary : UiTheme.InkMuted,
                    VerticalAlignment = VerticalAlignment.Center,
                });
                drawerHead.Child = dhDock;
                drawerHead.Focusable = true;
                drawerHead.BorderThickness = new Thickness(1);
                System.Windows.Automation.AutomationProperties.SetName(drawerHead, showAllSpecs ? "收起专业团队" : "展开专业团队");
                drawerHead.IsKeyboardFocusedChanged += (_, _) =>
                    drawerHead.BorderBrush = drawerHead.IsKeyboardFocused ? UiTheme.Spruce : Brushes.Transparent;
                void ToggleTeam()
                {
                    bool keyboard = drawerHead.IsKeyboardFocused;
                    int index = _contactsList.Children.IndexOf(drawerHead);
                    _teamSectionExpanded = !_teamSectionExpanded;
                    RenderContacts();
                    if (keyboard && index >= 0 && index < _contactsList.Children.Count)
                        _contactsList.Children[index].Focus();
                }
                drawerHead.MouseLeftButtonUp += (_, _) => ToggleTeam();
                drawerHead.KeyDown += (_, e) =>
                {
                    if (!drawerHead.IsKeyboardFocused || e.Key is not (Key.Enter or Key.Space)) return;
                    e.Handled = true;
                    if (!e.IsRepeat) ToggleTeam();
                };
                _contactsList.Children.Add(drawerHead);

                // 展开时使用极细竖向引导线缩进容器，与顶部 40px 总管拉开精致树形层级
                var specStack = new StackPanel();
                int addedSpecs = 0;
                foreach (var r in visibleSpecs)
                {
                    string rid = r["id"]?.GetValue<string>() ?? "";
                    string roomKey = "role:" + rid;
                    bool active = !_p2pViewActive && CurrentView == roomKey;
                    bool running = _activeRuns.Any(a => a?["room"]?.GetValue<string>() == roomKey);
                    if (!showAllSpecs && !active && !running) continue;

                    string rName = r["name"]?.GetValue<string>() ?? rid;
                    string desc = FriendlyPartnerDesc(rid, r["description"]?.GetValue<string>() ?? "");
                    string snippet = LatestSnippetForRoom(roomKey) ?? desc;
                    bool showSub = _showSidebarDescriptions || !string.IsNullOrEmpty(q);

                    var specCard = CreateContactCard(
                        r["avatar"]?.GetValue<string>() ?? rid,
                        rName,
                        snippet,
                        active,
                        running,
                        async () => await OpenConversationAsync(roomKey),
                        showSubtitle: showSub,
                        editRoleId: rid);
                    specCard.Margin = new Thickness(0, 0, 0, 1.5);
                    specStack.Children.Add(specCard);
                    addedSpecs++;
                }
                if (addedSpecs > 0)
                {
                    if (showAllSpecs)
                    {
                        var teamGroupBorder = new Border
                        {
                            BorderBrush = UiTheme.LineBorder,
                            BorderThickness = new Thickness(1, 0, 0, 0),
                            Margin = new Thickness(12, 0, 0, 4),
                            Padding = new Thickness(6, 1, 0, 2),
                            Child = specStack,
                        };
                        _contactsList.Children.Add(teamGroupBorder);
                    }
                    else
                    {
                        specStack.Margin = new Thickness(6, 0, 0, 2);
                        _contactsList.Children.Add(specStack);
                    }
                }
            }

            // 原生融入侧栏的「P2P 加密群」入口（与总管/专业团队同款极简设计，无割裂弹窗）
            if (string.IsNullOrEmpty(q) || "p2p 加密群聊 直连 共享".Contains(q, StringComparison.OrdinalIgnoreCase))
            {
                _contactsList.Children.Add(CreateP2pSidebarCard());
            }
        }
        else
        {
            foreach (var item in _groups)
            {
                if (item is not JsonObject g) continue;
                string gid = g["id"]?.GetValue<string>() ?? "";
                string gName = g["name"]?.GetValue<string>() ?? gid;
                int cnt = g["members"]?.AsArray().Count ?? 0;
                if (!string.IsNullOrEmpty(q) && !gName.ToLowerInvariant().Contains(q)) continue;

                string roomKey = "group:" + gid;
                string snippet = LatestSnippetForRoom(roomKey) ?? $"{cnt} 位成员协作群组";
                bool active = !_p2pViewActive && CurrentView == roomKey;
                bool running = _activeRuns.Any(a => a?["room"]?.GetValue<string>() == roomKey);

                var card = CreateContactCard("group", gName, snippet, active, running, async () => await OpenConversationAsync(roomKey));
                var editMenu = new ContextMenu { Background = UiTheme.CardWhite, Foreground = UiTheme.InkPrimary };
                var mi = new MenuItem { Header = "管理群聊成员…", Foreground = UiTheme.InkPrimary };
                mi.Click += (_, _) => OpenGroupEditor(g);
                editMenu.Items.Add(mi);
                card.ContextMenu = editMenu;
                _contactsList.Children.Add(card);
            }
        }

        // Global Chat History Search Results Section (when query is non-empty)
        if (!string.IsNullOrEmpty(q))
        {
            var hitsHeader = new TextBlock
            {
                Text = _searchHistoryHits.Count > 0 ? $"🔍 聊天记录匹配（{_searchHistoryHits.Count}）" : "🔍 聊天记录匹配",
                FontSize = 11.2,
                FontWeight = FontWeights.SemiBold,
                Foreground = UiTheme.Lagoon,
                Margin = new Thickness(4, 10, 4, 6),
            };
            _contactsList.Children.Add(hitsHeader);

            if (_searchHistoryHits.Count == 0)
            {
                _contactsList.Children.Add(new TextBlock
                {
                    Text = _searchLastQuery == _searchBox.Text.Trim() ? "未找到包含该关键词的历史聊天" : "正在检索历史聊天…",
                    FontSize = 11.5,
                    Foreground = UiTheme.InkMuted,
                    Margin = new Thickness(6, 0, 4, 6),
                });
            }
            else
            {
                foreach (var hit in _searchHistoryHits.OfType<JsonObject>())
                {
                    string hRoom = hit["room"]?.GetValue<string>() ?? "role:lead";
                    string hSess = hit["session"]?.GetValue<string>() ?? "main";
                    string hSrc = hit["source"]?.GetValue<string>() ?? "对话";
                    string hSnip = hit["snippet"]?.GetValue<string>() ?? "";
                    string hTitle = RoomDisplayName(hRoom);
                    var hitCard = new Border
                    {
                        Background = SpatialGlass.IslandSurface(168, 144),
                        BorderBrush = SpatialGlass.GlassRimBrush(46, 14),
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(11),
                        Padding = new Thickness(10, 7, 10, 7),
                        Margin = new Thickness(0, 0, 0, 5),
                        Cursor = Cursors.Hand,
                    };
                    hitCard.MouseEnter += (_, _) => hitCard.BorderBrush = UiTheme.Lagoon;
                    hitCard.MouseLeave += (_, _) => hitCard.BorderBrush = SpatialGlass.GlassRimBrush(46, 14);
                    var hs = new StackPanel();
                    var hTop = new DockPanel();
                    var srcTag = UiTheme.CreateBadge(hSrc, UiTheme.SpruceSoft, UiTheme.Lagoon);
                    DockPanel.SetDock(srcTag, Dock.Right);
                    hTop.Children.Add(srcTag);
                    hTop.Children.Add(new TextBlock
                    {
                        Text = hTitle,
                        FontSize = 12,
                        FontWeight = FontWeights.Bold,
                        Foreground = UiTheme.InkPrimary,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        VerticalAlignment = VerticalAlignment.Center,
                    });
                    hs.Children.Add(hTop);
                    hs.Children.Add(new TextBlock
                    {
                        Text = hSnip,
                        FontSize = 11.2,
                        Foreground = UiTheme.InkSecondary,
                        TextWrapping = TextWrapping.Wrap,
                        MaxHeight = 36,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        Margin = new Thickness(0, 3, 0, 0),
                    });
                    hitCard.Child = hs;
                    hitCard.MouseLeftButtonUp += async (_, _) =>
                    {
                        await OpenConversationAsync(hRoom, hSess);
                    };
                    _contactsList.Children.Add(hitCard);
                }
            }
        }
    }

    private async Task RunGlobalHistorySearchAsync(string query)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            _searchHistoryHits = new JsonArray();
            _searchLastQuery = "";
            RenderContacts();
            return;
        }
        try
        {
            var res = await Engine.GetAsync($"/api/search?q={Uri.EscapeDataString(query)}");
            if (_searchBox.Text.Trim() != query) return;
            _searchLastQuery = query;
            _searchHistoryHits = res["results"]?.AsArray() ?? new JsonArray();
            RenderContacts();
        }
        catch
        {
            // Keep UI smooth if search fails transiently
        }
    }

    private void WireContact(Border card, string name, Func<Task> select)
    {
        card.Focusable = true;
        card.FocusVisualStyle = null;
        card.BorderThickness = new Thickness(1);
        System.Windows.Automation.AutomationProperties.SetName(card, name);
        card.IsKeyboardFocusedChanged += (_, _) =>
            card.BorderBrush = card.IsKeyboardFocused ? UiTheme.Spruce : Brushes.Transparent;
        card.MouseLeftButtonUp += async (_, _) => await select();
        card.KeyDown += async (_, e) =>
        {
            if (!card.IsKeyboardFocused || e.Key is not (Key.Enter or Key.Space)) return;
            e.Handled = true;
            if (e.IsRepeat) return;
            var opened = select();
            int generation = _openConversationGen;
            await opened;
            if (generation == _openConversationGen && _openRequest == null && _promptInput.IsVisible &&
                (card.IsKeyboardFocused || IsKeyboardFocused || Keyboard.FocusedElement == null))
                _promptInput.Focus();
        };
    }

    private Border CreateContactCard(
        string avatarKey,
        string name,
        string snippet,
        bool selected,
        bool running,
        Func<Task> onSelect,
        bool showSubtitle = false,
        string? editRoleId = null)
    {
        var card = new Border
        {
            Background = selected ? UiTheme.SpruceSoft : Brushes.Transparent,
            BorderBrush = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(8, showSubtitle ? 6.5 : 5.5, 8, showSubtitle ? 6.5 : 5.5),
            Margin = new Thickness(0, 0, 0, 1.5),
            Cursor = Cursors.Hand,
            ToolTip = string.IsNullOrWhiteSpace(snippet) ? name : $"{name} · {snippet}",
        };
        var contentShift = new TranslateTransform(0, 0);
        if (!selected)
        {
            UiMotion.AttachSmoothHover(card, Colors.Transparent, UiTheme.CardHover.Color, contentShift, nudgePx: 1.5);
        }

        var dock = new DockPanel { RenderTransform = contentShift };

        var av = new AvatarControl(avatarKey, showSubtitle ? 30 : 28, roleId: editRoleId)
        {
            Margin = new Thickness(0, 0, 9, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        DockPanel.SetDock(av, Dock.Left);
        dock.Children.Add(av);

        // 悬停才轻柔浮现的快捷操作「···」钮 + 卡片右键菜单（支持随时自定义颜色与造型）
        if (!string.IsNullOrEmpty(editRoleId))
        {
            string capRid = editRoleId;
            ContextMenu BuildRoleMenu()
            {
                var cm = new ContextMenu { Background = UiTheme.PopupBg, Foreground = UiTheme.InkPrimary, BorderBrush = UiTheme.PopupBorder };
                var miColor = new MenuItem { Header = "自定义颜色与造型…", Foreground = UiTheme.InkPrimary };
                miColor.Click += (_, _) => OpenAvatarCustomizer(capRid);
                var miNew = new MenuItem { Header = "开启新话题", Foreground = UiTheme.InkPrimary };
                miNew.Click += async (_, _) => { if (await TryOpenConversationAsync("role:" + capRid)) await ChangeSessionAsync("new"); };
                var miEdit = new MenuItem { Header = "编辑助手人设与模型…", Foreground = UiTheme.InkPrimary };
                miEdit.Click += (_, _) => OpenRoleEditor(createNew: false, preferApiMode: false, overrideRoleId: capRid);
                cm.Items.Add(miColor);
                cm.Items.Add(new Separator());
                cm.Items.Add(miNew);
                cm.Items.Add(miEdit);
                return cm;
            }
            card.ContextMenu = BuildRoleMenu();

            var moreBtn = new Border
            {
                Width = 22,
                Height = 22,
                CornerRadius = new CornerRadius(6),
                Background = Brushes.Transparent,
                VerticalAlignment = VerticalAlignment.Center,
                Opacity = 0,
                Cursor = Cursors.Hand,
                ToolTip = "助手快捷菜单（可自定义颜色与造型）",
                Child = UiTheme.CreateVectorIcon("dots", UiTheme.InkMuted, 12),
            };
            moreBtn.MouseEnter += (_, _) => moreBtn.Background = UiTheme.CardHover;
            moreBtn.MouseLeave += (_, _) => moreBtn.Background = Brushes.Transparent;
            moreBtn.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                var cm = BuildRoleMenu();
                cm.PlacementTarget = moreBtn;
                cm.IsOpen = true;
            };
            card.MouseEnter += (_, _) => UiMotion.AnimateOpacity(moreBtn, 1.0, 120);
            card.MouseLeave += (_, _) => UiMotion.AnimateOpacity(moreBtn, 0.0, 140);
            DockPanel.SetDock(moreBtn, Dock.Right);
            dock.Children.Add(moreBtn);
        }

        if (running)
        {
            var pulseDot = new Ellipse
            {
                Width = 6.5,
                Height = 6.5,
                Fill = UiTheme.Emerald,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(4, 0, 4, 0),
            };
            DockPanel.SetDock(pulseDot, Dock.Right);
            dock.Children.Add(pulseDot);
        }

        var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        sp.Children.Add(new TextBlock
        {
            Text = name,
            FontSize = 12.6,
            FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = selected ? UiTheme.InkPrimary : UiTheme.InkSecondary,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        if (showSubtitle && !string.IsNullOrWhiteSpace(snippet))
        {
            sp.Children.Add(new TextBlock
            {
                Text = snippet.Replace("\r", " ").Replace("\n", " "),
                FontSize = 10.6,
                Foreground = selected ? UiTheme.InkSecondary : UiTheme.InkMuted,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 1.5, 0, 0),
            });
        }
        dock.Children.Add(sp);
        card.Child = dock;
        card.UseLayoutRounding = true;
        card.SnapsToDevicePixels = true;
        WireContact(card, name, onSelect);
        return card;
    }

    /// <summary>
    /// 左侧栏顶部「总管」主角卡：纯无彩色中性灰质感，深浅双模同步响应，去除多余徽章和重边框。
    /// </summary>
    private Border CreateLeadHeroCard(
        string avatarKey,
        string name,
        string subtitle,
        bool selected,
        bool running,
        Func<Task> onSelect)
    {
        Brush normalBg = selected ? UiTheme.SpruceSoft : Brushes.Transparent;
        Brush hoverBg = selected ? UiTheme.SpruceSoft : UiTheme.CardHover;

        var card = new Border
        {
            Background = normalBg,
            BorderBrush = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(8, 7.5, 8, 7.5),
            Margin = new Thickness(0, 2, 0, 6),
            Cursor = Cursors.Hand,
        };
        card.MouseEnter += (_, _) => card.Background = hoverBg;
        card.MouseLeave += (_, _) => card.Background = normalBg;

        var dock = new DockPanel();
        var av = new AvatarControl(avatarKey, 40, roleId: "lead")
        {
            Margin = new Thickness(0, 0, 10, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        DockPanel.SetDock(av, Dock.Left);
        dock.Children.Add(av);

        ContextMenu BuildLeadMenu()
        {
            var cm = new ContextMenu { Background = UiTheme.PopupBg, Foreground = UiTheme.InkPrimary, BorderBrush = UiTheme.PopupBorder };
            var miColor = new MenuItem { Header = "自定义总管颜色与造型…", Foreground = UiTheme.InkPrimary };
            miColor.Click += (_, _) => OpenAvatarCustomizer("lead");
            var miNew = new MenuItem { Header = "开启新话题", Foreground = UiTheme.InkPrimary };
            miNew.Click += async (_, _) => { if (await TryOpenConversationAsync("role:lead")) await ChangeSessionAsync("new"); };
            var miEdit = new MenuItem { Header = "自定义总管人设与模型…", Foreground = UiTheme.InkPrimary };
            miEdit.Click += (_, _) => OpenRoleEditor(createNew: false, preferApiMode: false, overrideRoleId: "lead");
            cm.Items.Add(miColor);
            cm.Items.Add(new Separator());
            cm.Items.Add(miNew);
            cm.Items.Add(miEdit);
            return cm;
        }
        card.ContextMenu = BuildLeadMenu();

        var moreBtn = new Border
        {
            Width = 24,
            Height = 24,
            CornerRadius = new CornerRadius(7),
            Background = Brushes.Transparent,
            VerticalAlignment = VerticalAlignment.Center,
            Opacity = 0,
            Cursor = Cursors.Hand,
            ToolTip = "总管快捷操作（可自定义颜色与造型）",
            Child = UiTheme.CreateVectorIcon("dots", UiTheme.InkMuted, 12.5),
        };
        moreBtn.MouseEnter += (_, _) => moreBtn.Background = UiTheme.CardHover;
        moreBtn.MouseLeave += (_, _) => moreBtn.Background = Brushes.Transparent;
        moreBtn.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            var cm = BuildLeadMenu();
            cm.PlacementTarget = moreBtn;
            cm.IsOpen = true;
        };
        card.MouseEnter += (_, _) => UiMotion.AnimateOpacity(moreBtn, 1.0, 120);
        card.MouseLeave += (_, _) => UiMotion.AnimateOpacity(moreBtn, 0.0, 140);
        DockPanel.SetDock(moreBtn, Dock.Right);
        dock.Children.Add(moreBtn);

        var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        info.Children.Add(new TextBlock
        {
            Text = name,
            FontSize = 13.8,
            FontWeight = FontWeights.SemiBold,
            Foreground = selected ? UiTheme.InkPrimary : UiTheme.InkSecondary,
            VerticalAlignment = VerticalAlignment.Center,
        });

        var subRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 2, 0, 0) };
        if (running)
        {
            subRow.Children.Add(new Ellipse
            {
                Width = 5.5,
                Height = 5.5,
                Fill = UiTheme.Emerald,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 5, 0),
            });
        }
        subRow.Children.Add(new TextBlock
        {
            Text = subtitle,
            FontSize = 10.8,
            Foreground = running ? UiTheme.Emerald : UiTheme.InkMuted,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        info.Children.Add(subRow);

        dock.Children.Add(info);
        card.Child = dock;
        card.UseLayoutRounding = true;
        card.SnapsToDevicePixels = true;
        WireContact(card, name, onSelect);
        return card;
    }

    private void RenderRecentSessions()
    {
        _recentList.Children.Clear();
        var seen = new HashSet<string>();
        int shown = 0;
        foreach (var item in _recentRuns)
        {
            if (shown >= 5) break;
            if (item is not JsonObject r) continue;
            string room = r["room"]?.GetValue<string>() ?? "";
            string sess = r["session"]?.GetValue<string>() ?? "main";
            if (string.IsNullOrEmpty(room)) continue;
            string key = $"{room}::{sess}";
            if (!seen.Add(key)) continue;
            shown++;

            string prompt = (r["prompt"]?.GetValue<string>() ?? "对话").Replace("\r", " ").Replace("\n", " ").Trim();
            string badgeName = RoomDisplayName(room);

            // 彻底移除杂乱的蓝紫胶囊标签，以清爽通栏单行标题呈现完整对话主题（悬停提示所属助手）
            var titleTb = new TextBlock
            {
                Text = prompt,
                FontSize = 12.4,
                Foreground = UiTheme.InkSecondary,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var row = UiTheme.RowButton($"{badgeName} · {prompt}");
            row.ToolTip = $"{badgeName} · {prompt}";
            row.MinHeight = 33;
            row.Padding = new Thickness(8, 4, 7, 4);
            var line = new DockPanel();
            var icon = UiTheme.CreateVectorIcon(room.StartsWith("group:") ? "users" : "message", UiTheme.InkMuted, 13);
            icon.Margin = new Thickness(0, 0, 9, 0);
            line.Children.Add(icon);
            line.Children.Add(titleTb);
            row.Content = line;
            row.Click += async (_, _) => await OpenConversationAsync(room, sess);
            _recentList.Children.Add(row);
        }
        _recentBox.Visibility = shown > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void StopActiveTypewriter()
    {
        _typewriterTimer.Stop();
        _streamRunId = null;
        _streamMode = "";
        _streamGroupRoleId = null;
        _streamGroupSpokenCount = 0;
        _streamCardStack = null;
        _streamBodyHost = null;
        _streamTextBlock = null;
        _streamLiveBadge = null;
        _streamProvenanceHost = null;
        _streamTargetText = "";
        _streamShownLen = 0;
        _streamCharBudget = 0;
        _streamFinalizing = false;
        _finishDeadlineMs = 0;
        _streamPendingFinalRun = null;
        _streamThoughtHost = null;
        _streamThoughtBody = null;
        _streamThoughtScroll = null;
        _streamThoughtText = null;
        _streamThoughtLabel = null;
        _streamThoughtDot = null;
        _streamThoughtUserToggled = false;
        _streamThoughtAutoCollapsed = false;
        _streamThoughtStartUtc = default;
        _streamLastThought = "";
        _streamSubagentHost = null;
        _streamSubagentLastSig = "";
    }

    private void ResetMessageStreamCache(bool clearAnimated)
    {
        StopActiveTypewriter();
        _renderedTurnNodes.Clear();
        _renderedTurns.Clear();
        _renderedTurnOrder.Clear();
        if (clearAnimated) _animatedTurnIds.Clear();
        ClearHistoryLayout();
        _renderedStageHeaderSig = "";
        _trailingEpochDivider = null;
    }

    private bool IsMessagesNearBottom()
    {
        if (_messagesScroll.ScrollableHeight <= 4) return true;
        return (_messagesScroll.ExtentHeight - _messagesScroll.VerticalOffset - _messagesScroll.ViewportHeight) < 96;
    }

    private static string ExtractSingleLiveText(JsonObject run)
    {
        var liveArr = run["live"]?.AsArray();
        if (liveArr == null || liveArr.Count == 0) return "";
        var sb = new StringBuilder();
        foreach (var item in liveArr.OfType<JsonObject>())
        {
            string kind = item["kind"]?.GetValue<string>() ?? "reply";
            if (kind is "command" or "thought") continue;
            string t = item["text"]?.GetValue<string>() ?? "";
            if (!string.IsNullOrEmpty(t))
            {
                sb.Append(t);
            }
        }
        return sb.ToString();
    }

    private static string ExtractSingleLiveThought(JsonObject run)
    {
        var liveArr = run["live"]?.AsArray();
        if (liveArr == null || liveArr.Count == 0) return "";
        var sb = new StringBuilder();
        foreach (var item in liveArr.OfType<JsonObject>())
        {
            string kind = item["kind"]?.GetValue<string>() ?? "";
            if (kind != "thought") continue;
            string t = item["text"]?.GetValue<string>() ?? "";
            if (!string.IsNullOrEmpty(t)) sb.Append(t);
        }
        return sb.ToString();
    }

    private static string ExtractGroupRoleLiveText(JsonObject run, string roleId)
    {
        var liveArr = run["live"]?.AsArray();
        if (liveArr == null || liveArr.Count == 0) return "";
        var sb = new StringBuilder();
        foreach (var item in liveArr.OfType<JsonObject>())
        {
            if (!string.Equals(item["role"]?.GetValue<string>(), roleId, StringComparison.OrdinalIgnoreCase)) continue;
            string kind = item["kind"]?.GetValue<string>() ?? "reply";
            if (kind is "command" or "thought") continue;
            string t = item["text"]?.GetValue<string>() ?? "";
            if (!string.IsNullOrEmpty(t)) sb.Append(t);
        }
        return sb.ToString();
    }

    private static string ExtractGroupRoleLiveThought(JsonObject run, string roleId)
    {
        var liveArr = run["live"]?.AsArray();
        if (liveArr == null || liveArr.Count == 0) return "";
        var sb = new StringBuilder();
        foreach (var item in liveArr.OfType<JsonObject>())
        {
            if (!string.Equals(item["role"]?.GetValue<string>(), roleId, StringComparison.OrdinalIgnoreCase)) continue;
            string kind = item["kind"]?.GetValue<string>() ?? "";
            if (kind != "thought") continue;
            string t = item["text"]?.GetValue<string>() ?? "";
            if (!string.IsNullOrEmpty(t)) sb.Append(t);
        }
        return sb.ToString();
    }

    private static (string Text, int DurationMs) ExtractPersistedThought(JsonArray events, string? roleId = null)
    {
        var parts = new List<string>();
        int totalMs = 0;
        foreach (var ev in events.OfType<JsonObject>())
        {
            if (ev["phase"]?.GetValue<string>() != "thought") continue;
            if (!string.IsNullOrEmpty(roleId) &&
                !string.Equals(ev["role"]?.GetValue<string>(), roleId, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            string raw = ev["text"]?.GetValue<string>() ?? "";
            if (string.IsNullOrWhiteSpace(raw)) continue;
            if (raw.TrimStart().StartsWith('{'))
            {
                try
                {
                    var obj = JsonNode.Parse(raw)?.AsObject();
                    string t = obj?["text"]?.GetValue<string>() ?? "";
                    int ms = obj?["ms"]?.GetValue<int>() ?? 0;
                    if (!string.IsNullOrWhiteSpace(t))
                    {
                        parts.Add(t.Trim());
                        totalMs += Math.Max(0, ms);
                    }
                    continue;
                }
                catch { }
            }
            parts.Add(raw.Trim());
        }
        return (string.Join("\n\n", parts), totalMs);
    }

    private static bool HasDisplayableStepTrace(JsonArray events)
    {
        int cnt = 0;
        foreach (var ev in events.OfType<JsonObject>())
        {
            string er = ev["role"]?.GetValue<string>() ?? "";
            string ep = ev["phase"]?.GetValue<string>() ?? "";
            if (ep is "thought" or "subagent_summary" or "todo_plan" or "image_generated" or "member_recovered") continue;
            if (er == "user" && ep is not ("tool_approved" or "tool_denied")) continue;
            cnt++;
        }
        return cnt > 1;
    }

    private static JsonObject? ExtractLiveSubagentSnapshot(JsonObject run)
    {
        if (run["live"] is not JsonArray liveArr) return null;
        for (int i = liveArr.Count - 1; i >= 0; i--)
        {
            if (liveArr[i] is not JsonObject li) continue;
            if (li["kind"]?.GetValue<string>() != "subagent") continue;
            string raw = li["text"]?.GetValue<string>() ?? "";
            if (string.IsNullOrWhiteSpace(raw) || !raw.TrimStart().StartsWith("{")) continue;
            try { return JsonNode.Parse(raw)?.AsObject(); } catch { }
        }
        return null;
    }

    private void UpdateLiveSubagentHost(StackPanel? host, JsonObject? snap)
    {
        if (host == null) return;
        if (snap == null) return;
        string sig = snap.ToJsonString();
        if (sig == _streamSubagentLastSig) return;
        _streamSubagentLastSig = sig;
        host.Children.Clear();
        host.Children.Add(CreateSubagentCard(snap, isLive: true));
        host.Visibility = Visibility.Visible;
    }

    private static Border CreateSubagentCard(JsonObject snap, bool isLive)
    {
        // Streaming snapshots use tasks, saved summaries use items (older ones only include ok).
        var rows = snap["tasks"] as JsonArray ?? snap["items"] as JsonArray;
        var tasks = rows?.OfType<JsonObject>().ToList() ?? new List<JsonObject>();
        static string State(JsonObject item) => item["status"]?.ToString() ??
            (item["ok"]?.GetValue<bool>() switch { true => "done", false => "error", _ => "queued" });
        int total = snap["total"]?.GetValue<int>() ?? tasks.Count;
        int okN = snap["succeeded"]?.GetValue<int>() ?? tasks.Count(t => State(t) == "done");
        int errN = snap["failed"]?.GetValue<int>() ?? tasks.Count(t => State(t) == "error");
        int stopped = snap["cancelled"]?.GetValue<int>() ?? tasks.Count(t => State(t) == "cancelled");
        int conc = snap["concurrency"]?.GetValue<int>() ?? 0;
        string model = snap["model"]?.GetValue<string>() ?? "";
        double wall = snap["wall_seconds"]?.GetValue<double>() ?? 0;

        var card = new Border
        {
            Background = UiTheme.CardSoft,
            BorderBrush = isLive ? UiTheme.LineStrong : UiTheme.LineBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(12, 9, 12, 9),
            Margin = new Thickness(0, 0, 0, 8),
        };
        var root = new StackPanel();

        var headDock = new DockPanel { LastChildFill = false };
        var rightMeta = new TextBlock
        {
            FontSize = 10.8,
            Foreground = UiTheme.InkMuted,
            VerticalAlignment = VerticalAlignment.Center,
            Text = string.Join(" · ", new[]
            {
                conc > 0 ? $"{conc} 路并发" : "",
                !string.IsNullOrEmpty(model) ? model : "",
                wall > 0 ? $"{wall:0.0}s" : "",
            }.Where(x => !string.IsNullOrEmpty(x))),
        };
        DockPanel.SetDock(rightMeta, Dock.Right);
        headDock.Children.Add(rightMeta);

        string headTitle = (isLive ? $"执行中  {okN + errN + stopped}/{total}" : $"成功 {okN}/{total}")
            + (errN > 0 ? $" · 失败 {errN}" : "") + (stopped > 0 ? $" · 已停止 {stopped}" : "");
        var titleRow = UiTheme.CreateStatusDotLabel(headTitle,
            isLive || stopped > 0 ? UiTheme.AmberText : errN > 0 ? UiTheme.DangerText : UiTheme.Emerald, UiTheme.InkPrimary, 11.8);
        titleRow.Cursor = Cursors.Hand;
        headDock.Children.Add(titleRow);
        root.Children.Add(headDock);

        var bodyStack = new StackPanel
        {
            Margin = new Thickness(0, 6, 0, 0),
            Visibility = isLive || tasks.Count <= 4 ? Visibility.Visible : Visibility.Collapsed,
        };
        if (!isLive)
        {
            headDock.Cursor = Cursors.Hand;
            headDock.MouseLeftButtonUp += (_, _) =>
            {
                bodyStack.Visibility = bodyStack.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
            };
        }

        foreach (var t in tasks)
        {
            string st = State(t);
            string title = t["title"]?.GetValue<string>() ?? $"子任务 #{t["index"]?.GetValue<int>() ?? 0}";
            string preview = t["preview"]?.GetValue<string>() ?? "";
            double dur = t["duration_s"]?.GetValue<double>() ?? 0;

            (string icon, Brush fg) = st switch
            {
                "done" => ("✓", UiTheme.Emerald),
                "error" => ("✕", UiTheme.DangerText),
                "running" => ("◉", UiTheme.InkPrimary),
                "cancelled" => ("–", UiTheme.AmberText),
                _ => ("○", UiTheme.InkMuted),
            };
            var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
            var iconTb = new TextBlock { Text = icon, FontSize = 11.2, FontWeight = FontWeights.Bold, Foreground = fg, Width = 16, VerticalAlignment = VerticalAlignment.Top };
            DockPanel.SetDock(iconTb, Dock.Left);
            row.Children.Add(iconTb);

            if (dur > 0)
            {
                var durTb = new TextBlock { Text = $"{dur:0.0}s", FontSize = 10.4, Foreground = UiTheme.InkMuted, Margin = new Thickness(8, 1, 0, 0), VerticalAlignment = VerticalAlignment.Top };
                DockPanel.SetDock(durTb, Dock.Right);
                row.Children.Add(durTb);
            }

            var txtStack = new StackPanel();
            txtStack.Children.Add(new TextBlock { Text = title, FontSize = 11.5, FontWeight = FontWeights.Medium, Foreground = UiTheme.InkPrimary, TextTrimming = TextTrimming.CharacterEllipsis });
            if (!string.IsNullOrWhiteSpace(preview))
            {
                string shortPrev = preview.Replace("\r", "").Replace("\n", " ").Trim();
                if (shortPrev.Length > 110) shortPrev = shortPrev[..110] + "…";
                txtStack.Children.Add(new TextBlock { Text = shortPrev, FontSize = 10.8, Foreground = UiTheme.InkMuted, TextTrimming = TextTrimming.CharacterEllipsis });
            }
            row.Children.Add(txtStack);
            bodyStack.Children.Add(row);
        }
        root.Children.Add(bodyStack);
        card.Child = root;
        return card;
    }

    private static Border? CreateLatestTodoPlanCard(JsonArray events)
    {
        JsonArray? latestItems = null;
        for (int i = events.Count - 1; i >= 0; i--)
        {
            if (events[i] is not JsonObject ev) continue;
            if (ev["phase"]?.GetValue<string>() != "todo_plan") continue;
            try
            {
                var obj = JsonNode.Parse(ev["text"]?.GetValue<string>() ?? "{}")?.AsObject();
                latestItems = obj?["items"]?.AsArray();
                if (latestItems != null && latestItems.Count > 0) break;
            }
            catch { }
        }
        if (latestItems == null || latestItems.Count == 0) return null;

        int doneN = latestItems.OfType<JsonObject>().Count(x => x["status"]?.GetValue<string>() == "completed");
        var card = new Border
        {
            Background = UiTheme.CardSoft,
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(12, 9, 12, 9),
            Margin = new Thickness(0, 0, 0, 8),
        };
        var sp = new StackPanel();
        var planHead = UiTheme.CreateStatusDotLabel(
            $"执行计划清单（已完成 {doneN}/{latestItems.Count}）",
            doneN == latestItems.Count ? UiTheme.Emerald : UiTheme.InkMuted,
            UiTheme.InkPrimary,
            11.6);
        planHead.Margin = new Thickness(0, 0, 0, 5);
        sp.Children.Add(planHead);
        foreach (var item in latestItems.OfType<JsonObject>())
        {
            string st = item["status"]?.GetValue<string>() ?? "pending";
            string txt = item["content"]?.GetValue<string>() ?? "";
            (string ico, Brush fg) = st switch
            {
                "completed" => ("✓", UiTheme.Emerald),
                "in_progress" => ("◉", UiTheme.InkPrimary),
                _ => ("○", UiTheme.InkMuted),
            };
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 1.5, 0, 1.5) };
            row.Children.Add(new TextBlock { Text = ico, FontSize = 11.5, Foreground = fg, Width = 18 });
            row.Children.Add(new TextBlock { Text = txt, FontSize = 11.4, Foreground = st == "completed" ? UiTheme.InkMuted : UiTheme.InkPrimary, TextWrapping = TextWrapping.Wrap });
            sp.Children.Add(row);
        }
        card.Child = sp;
        return card;
    }

    private static bool IsVideoFileName(string name)
    {
        string low = (name ?? "").ToLowerInvariant();
        return low.EndsWith(".mp4") || low.EndsWith(".webm") || low.EndsWith(".mov")
            || low.EndsWith(".mkv") || low.EndsWith(".avi") || low.EndsWith(".wmv") || low.EndsWith(".m4v");
    }

    private FrameworkElement? BuildArtifactGallery(string runId, JsonArray? artifacts)
    {
        if (string.IsNullOrEmpty(runId) || artifacts == null || artifacts.Count == 0) return null;
        var imgNames = new List<(string Name, long Size)>();
        var vidNames = new List<(string Name, long Size)>();
        foreach (var node in artifacts)
        {
            string name = node is JsonObject obj
                ? (obj["name"]?.GetValue<string>() ?? "")
                : (node?.GetValue<string>() ?? "");
            long sz = node is JsonObject o2 ? (o2["size"]?.GetValue<long>() ?? 0) : 0;
            if (string.IsNullOrWhiteSpace(name)) continue;
            string low = name.ToLowerInvariant();
            if (low.EndsWith(".png") || low.EndsWith(".jpg") || low.EndsWith(".jpeg") || low.EndsWith(".webp") || low.EndsWith(".gif") || low.EndsWith(".bmp"))
            {
                imgNames.Add((name, sz));
            }
            else if (IsVideoFileName(name))
            {
                vidNames.Add((name, sz));
            }
        }
        if (imgNames.Count == 0 && vidNames.Count == 0) return null;

        var wrap = new WrapPanel { Margin = new Thickness(0, 10, 0, 2) };
        foreach (var (artName, artSize) in imgNames)
        {
            string capName = artName;
            string cacheKey = $"{runId}::{capName}";
            var frame = new Border
            {
                Background = UiTheme.CardSoft,
                BorderBrush = UiTheme.LineBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(6),
                Margin = new Thickness(0, 0, 10, 8),
                Cursor = Cursors.Hand,
                ToolTip = "点击高清预览或保存到本地",
            };
            var stack = new StackPanel();
            var imgCtrl = new Image
            {
                MaxWidth = 360,
                MaxHeight = 290,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Left,
            };
            var imgClip = new Border
            {
                CornerRadius = new CornerRadius(8),
                ClipToBounds = true,
                MinWidth = 180,
                MinHeight = 120,
                Background = UiTheme.CardSoft,
                Child = imgCtrl,
            };
            var caption = new TextBlock
            {
                Text = $"🖼️ {capName}" + (artSize > 0 ? $" · {Math.Max(1, artSize / 1024)} KB" : "") + "（点击放大/保存）",
                FontSize = 11,
                Foreground = UiTheme.InkMuted,
                Margin = new Thickness(2, 6, 2, 1),
                MaxWidth = 356,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            stack.Children.Add(imgClip);
            stack.Children.Add(caption);
            frame.Child = stack;

            frame.MouseLeftButtonUp += (_, _) =>
            {
                if (_artifactImageCache.TryGetValue(cacheKey, out var cachedBmp))
                {
                    _artifactBytesCache.TryGetValue(cacheKey, out var cachedRaw);
                    string szLbl = artSize > 0 ? $"{Math.Max(1, artSize / 1024)} KB" : "";
                    var dlg = new ImagePreviewDialog(this, capName, szLbl, cachedBmp, cachedRaw);
                    ShowModalWithDepth(dlg);
                }
            };

            if (_artifactImageCache.TryGetValue(cacheKey, out var readyBmp))
            {
                imgCtrl.Source = readyBmp;
                imgClip.MinWidth = 0;
                imgClip.MinHeight = 0;
            }
            else
            {
                _ = Task.Run(async () =>
                {
                    try
                    {
                        string url = $"/api/artifact?id={Uri.EscapeDataString(runId)}&name={Uri.EscapeDataString(capName)}&raw=1";
                        byte[] raw = await Engine.GetBytesAsync(url);
                        var bmp = DecodeFrozenBitmap(raw);
                        if (bmp != null)
                        {
                            Dispatcher.Invoke(() =>
                            {
                                _artifactImageCache[cacheKey] = bmp;
                                _artifactBytesCache[cacheKey] = raw;
                                imgCtrl.Source = bmp;
                                imgClip.MinWidth = 0;
                                imgClip.MinHeight = 0;
                            });
                        }
                    }
                    catch { }
                });
            }
            wrap.Children.Add(frame);
        }

        // 视频交付产物卡片（点击弹出内置可缩放 + 精准拖拽进度条的视频播放器）
        foreach (var (vidName, vidSize) in vidNames)
        {
            string capName = vidName;
            string szLbl = vidSize > 0
                ? (vidSize >= 1024 * 1024 ? $"{vidSize / 1024.0 / 1024.0:F1} MB" : $"{Math.Max(1, vidSize / 1024)} KB")
                : "";
            var vCard = new Border
            {
                Background = UiTheme.CardSoft,
                BorderBrush = UiTheme.LineBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(14, 11, 14, 11),
                Margin = new Thickness(0, 0, 10, 8),
                Cursor = Cursors.Hand,
                MaxWidth = 340,
                ToolTip = "点击打开星穹视频播放器（支持画面放大缩放、拖拽进度条与全屏）",
            };
            vCard.MouseEnter += (_, _) => vCard.Background = UiTheme.CardHover;
            vCard.MouseLeave += (_, _) => vCard.Background = UiTheme.CardSoft;
            var vRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var playBadge = new Border
            {
                Width = 38,
                Height = 38,
                CornerRadius = new CornerRadius(10),
                Background = UiTheme.LagoonSoft,
                BorderBrush = UiTheme.LagoonCardBorder,
                BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 0, 11, 0),
                Child = new TextBlock
                {
                    Text = "▶",
                    FontSize = 15,
                    Foreground = UiTheme.Lagoon,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(2, 0, 0, 0),
                },
            };
            var vInfo = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            vInfo.Children.Add(new TextBlock
            {
                Text = capName,
                FontSize = 12.6,
                FontWeight = FontWeights.SemiBold,
                Foreground = UiTheme.InkPrimary,
                MaxWidth = 240,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            vInfo.Children.Add(new TextBlock
            {
                Text = (string.IsNullOrEmpty(szLbl) ? "视频交付产物" : szLbl) + " · 点击播放 / 放大 / 调进度条",
                FontSize = 11,
                Foreground = UiTheme.InkMuted,
                Margin = new Thickness(0, 2, 0, 0),
            });
            vRow.Children.Add(playBadge);
            vRow.Children.Add(vInfo);
            vCard.Child = vRow;
            vCard.MouseLeftButtonUp += async (_, _) =>
            {
                try
                {
                    var meta = await Engine.GetAsync($"/api/artifact?id={Uri.EscapeDataString(runId)}&name={Uri.EscapeDataString(capName)}");
                    string localPath = meta["path"]?.GetValue<string>() ?? "";
                    if (!string.IsNullOrEmpty(localPath) && File.Exists(localPath))
                    {
                        ShowModalWithDepth(new VideoPreviewDialog(this, capName, szLbl, localPath));
                    }
                    else
                    {
                        ShowNotice("视频文件暂不可用，请刷新后重试。", "warning");
                    }
                }
                catch (Exception ex)
                {
                    ShowNotice("打开视频失败：" + ex.Message, "warning");
                }
            };
            wrap.Children.Add(vCard);
        }
        return wrap;
    }

    private void AppendStructuredCards(StackPanel target, JsonArray events)
    {
        foreach (var ev in events.OfType<JsonObject>())
        {
            if (ev["phase"]?.GetValue<string>() != "subagent_summary") continue;
            try
            {
                var obj = JsonNode.Parse(ev["text"]?.GetValue<string>() ?? "{}")?.AsObject();
                if (obj != null) target.Children.Add(CreateSubagentCard(obj, isLive: false));
            }
            catch { }
        }
        var todoCard = CreateLatestTodoPlanCard(events);
        if (todoCard != null) target.Children.Add(todoCard);
    }

    private static string FormatThoughtDuration(int ms)
    {
        if (ms < 200) return "";
        double sec = ms / 1000.0;
        return sec < 10.0 ? $"{sec:0.0}s" : $"{Math.Round(sec):0}s";
    }

    private void AttachLiveThoughtControls(StackPanel host)
    {
        host.Children.Clear();
        host.Visibility = Visibility.Collapsed;

        var dot = new Ellipse
        {
            Width = 6,
            Height = 6,
            Fill = UiTheme.BrushHex("#38BDF8"),
            Margin = new Thickness(0, 0, 7, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var label = new TextBlock
        {
            Text = "▾ 正在深度思考…",
            FontSize = 11.4,
            Foreground = UiTheme.InkSecondary,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var headRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        headRow.Children.Add(dot);
        headRow.Children.Add(label);

        var pill = new Border
        {
            Background = Brushes.Transparent,
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(0, 2, 4, 6),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Cursor = Cursors.Hand,
            Child = headRow,
        };
        UiMotion.AttachShimmerText(label);

        var tb = UiTheme.CreateSelectableTextBox("", UiTheme.InkMuted, 12.2, 19.5);
        var scroller = new ScrollViewer
        {
            MaxHeight = 220,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = tb,
        };
        UiMotion.AttachSmoothScroll(scroller);
        var body = new Border
        {
            Background = Brushes.Transparent,
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1.5, 0, 0, 0),
            Padding = new Thickness(12, 4, 4, 6),
            Margin = new Thickness(3, 6, 0, 4),
            Child = scroller,
        };

        pill.MouseEnter += (_, _) =>
        {
            if (_streamShownLen > 0) label.Foreground = UiTheme.InkPrimary;
        };
        pill.MouseLeave += (_, _) =>
        {
            if (_streamShownLen > 0) label.Foreground = UiTheme.InkMuted;
        };
        pill.MouseLeftButtonUp += (_, _) =>
        {
            _streamThoughtUserToggled = true;
            bool open = body.Visibility != Visibility.Visible;
            UiMotion.AnimateFold(body, open);
            RefreshLiveThoughtHeaderText(answerStarted: _streamShownLen > 0, finished: false, persistedMs: 0);
        };

        host.Children.Add(pill);
        host.Children.Add(body);

        _streamThoughtHost = host;
        _streamThoughtBody = body;
        _streamThoughtScroll = scroller;
        _streamThoughtText = tb;
        _streamThoughtLabel = label;
        _streamThoughtDot = dot;
        _streamThoughtUserToggled = false;
        _streamThoughtAutoCollapsed = false;
        _streamThoughtStartUtc = default;
        _streamLastThought = "";
    }

    private void RefreshLiveThoughtHeaderText(bool answerStarted, bool finished, int persistedMs)
    {
        if (_streamThoughtLabel == null || _streamThoughtBody == null) return;
        bool open = _streamThoughtBody.Visibility == Visibility.Visible;
        int chars = _streamLastThought.Trim().Length;
        int ms = persistedMs > 0
            ? persistedMs
            : (_streamThoughtStartUtc != default ? (int)Math.Max(0, (DateTime.UtcNow - _streamThoughtStartUtc).TotalMilliseconds) : 0);
        string dur = FormatThoughtDuration(ms);
        string meta = string.IsNullOrEmpty(dur) ? $"{chars} 字" : $"{dur} · {chars} 字";

        if (!answerStarted && !finished)
        {
            if (_streamThoughtDot != null) _streamThoughtDot.Fill = UiTheme.Spruce;
            UiMotion.SetShimmer(_streamThoughtLabel, true);
            _streamThoughtLabel.Text = open
                ? (chars > 0 ? $"▾ 正在深度思考… · {meta}" : "▾ 正在深度思考…")
                : $"▸ 深度思考中 · {meta}";
        }
        else
        {
            if (_streamThoughtDot != null) _streamThoughtDot.Fill = UiTheme.InkMuted;
            UiMotion.SetShimmer(_streamThoughtLabel, false);
            _streamThoughtLabel.Text = open
                ? $"▾ 收起思考 · {meta}"
                : $"▸ 思考过程 · {meta}";
        }
    }

    private void UpdateLiveThoughtPanel(string thoughtText, bool answerStarted)
    {
        if (_streamThoughtHost == null || _streamThoughtBody == null || _streamThoughtText == null) return;
        string trimmed = thoughtText.Trim();
        if (string.IsNullOrEmpty(trimmed)) return;

        if (_streamThoughtStartUtc == default)
        {
            _streamThoughtStartUtc = DateTime.UtcNow;
        }
        bool grew = trimmed.Length > _streamLastThought.Length;
        _streamLastThought = trimmed;

        if (_streamThoughtHost.Visibility != Visibility.Visible)
        {
            _streamThoughtHost.Visibility = Visibility.Visible;
        }
        _streamThoughtText.Text = answerStarted ? trimmed : (trimmed + " ▍");
        if (grew && _streamThoughtBody.Visibility == Visibility.Visible)
        {
            _streamThoughtScroll?.ScrollToEnd();
        }

        // 正文一旦开始吐字且用户未手动展开，自动优雅折叠思考块，让最终答复聚焦舞台中央
        if (answerStarted && !_streamThoughtAutoCollapsed && !_streamThoughtUserToggled)
        {
            _streamThoughtAutoCollapsed = true;
            _streamThoughtBody.Visibility = Visibility.Collapsed;
        }
        RefreshLiveThoughtHeaderText(answerStarted: answerStarted, finished: false, persistedMs: 0);
    }

    private static FrameworkElement CreateStarryThinkingBlock(string thoughtText, int durationMs = 0, bool expandedByDefault = false, bool isLive = false)
    {
        string clean = thoughtText.Trim();
        int chars = clean.Length;
        string dur = FormatThoughtDuration(durationMs);
        string meta = string.IsNullOrEmpty(dur) ? $"{chars} 字" : $"{dur} · {chars} 字";

        // Croli 同款无框极简思考折叠条：思考中扫光 Shimmer，结束后 1px 细线分隔，慢开快收非对称折叠
        var wrap = new StackPanel();
        var dot = new Ellipse
        {
            Width = 5.5,
            Height = 5.5,
            Fill = isLive ? UiTheme.Spruce : UiTheme.InkMuted,
            Margin = new Thickness(0, 0, 7, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var label = new TextBlock
        {
            FontSize = 11.6,
            Foreground = UiTheme.InkMuted,
            VerticalAlignment = VerticalAlignment.Center,
            Text = expandedByDefault
                ? (isLive ? $"▾ 正在深度思考… · {meta}" : $"▾ 收起思考 · {meta}")
                : $"▸ 思考过程 · {meta}",
        };
        if (isLive) UiMotion.AttachShimmerText(label);
        var headRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        headRow.Children.Add(dot);
        headRow.Children.Add(label);

        var togglePill = new Border
        {
            Background = Brushes.Transparent,
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(0, 2, 6, 6),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Cursor = Cursors.Hand,
            Child = headRow,
        };

        var bodyText = UiTheme.CreateSelectableTextBox(
            isLive ? (clean + " ▍") : clean,
            UiTheme.InkMuted,
            12.2,
            19.5);
        var bodyScroll = new ScrollViewer
        {
            MaxHeight = 260,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = bodyText,
        };
        UiMotion.AttachSmoothScroll(bodyScroll);
        var bodyBorder = new Border
        {
            Background = Brushes.Transparent,
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1.5, 0, 0, 0),
            Padding = new Thickness(12, 4, 4, 6),
            Margin = new Thickness(3, 6, 0, 4),
            Visibility = expandedByDefault ? Visibility.Visible : Visibility.Collapsed,
            Child = bodyScroll,
        };

        togglePill.MouseEnter += (_, _) => { if (!isLive) label.Foreground = UiTheme.InkPrimary; };
        togglePill.MouseLeave += (_, _) => { if (!isLive) label.Foreground = UiTheme.InkMuted; };
        togglePill.MouseLeftButtonUp += (_, _) =>
        {
            bool open = bodyBorder.Visibility != Visibility.Visible;
            UiMotion.AnimateFold(bodyBorder, open);
            label.Text = open
                ? (isLive ? $"▾ 正在深度思考… · {meta}" : $"▾ 收起思考 · {meta}")
                : $"▸ 思考过程 · {meta}";
        };

        wrap.Children.Add(togglePill);
        wrap.Children.Add(bodyBorder);
        return wrap;
    }

    private static int CountGroupSpokenEvents(JsonArray events)
    {
        int cnt = 0;
        foreach (var ev in events.OfType<JsonObject>())
        {
            string ep = ev["phase"]?.GetValue<string>() ?? "";
            if (ep is "group" or "error" or "verification_required") cnt++;
        }
        return cnt;
    }

    private bool TryUpdateActiveStreamInPlace(JsonObject run)
    {
        string rid = run["id"]?.GetValue<string>() ?? "";
        if (rid != _streamRunId || _streamTextBlock == null || _streamBodyHost == null || _streamCardStack == null)
            return false;

        string status = run["status"]?.GetValue<string>() ?? "";
        string mode = run["mode"]?.GetValue<string>() ?? "chat";
        string result = run["result"]?.GetValue<string>() ?? "";
        string error = run["error"]?.GetValue<string>() ?? "";
        var events = run["events"]?.AsArray() ?? new JsonArray();

        // 若出现审批、等待电脑、报错、派单切换、新建群聊或验证提示，需要替换该单回合卡片（不清空整个消息流）
        if (status == "waiting_pc" || run["approval"] != null || !string.IsNullOrEmpty(error))
        {
            StopActiveTypewriter();
            return false;
        }

        if (_streamMode == "group")
        {
            if (mode != "group" || status != "running" || string.IsNullOrEmpty(_streamGroupRoleId))
            {
                StopActiveTypewriter();
                return false;
            }
            if (CountGroupSpokenEvents(events) != _streamGroupSpokenCount)
            {
                StopActiveTypewriter();
                return false;
            }
            UpdateReply(ExtractGroupRoleLiveText(run, _streamGroupRoleId),
                        ExtractGroupRoleLiveThought(run, _streamGroupRoleId));
            InPlaceStreamUpdateCountForTest++;
            return true;
        }

        // 单人流式卡片（chat / lead_routing）
        bool isDelegated = mode is "dispatch" or "swarm"
            || events.OfType<JsonObject>().Any(e => e["phase"]?.GetValue<string>() is "assign" or "work");
        bool hasSpecialCta = events.OfType<JsonObject>().Any(e => e["phase"]?.GetValue<string>() is "group_created" or "verification_required");
        if (mode == "group" || isDelegated || hasSpecialCta)
        {
            StopActiveTypewriter();
            return false;
        }

        if (status == "running")
        {
            string liveText = ExtractSingleLiveText(run);
            string liveThought = ExtractSingleLiveThought(run);
            var liveSub = ExtractLiveSubagentSnapshot(run);
            if (liveSub != null) UpdateLiveSubagentHost(_streamSubagentHost, liveSub);
            UpdateReply(liveText, liveThought);
            if (liveText.Length == 0 && _streamShownLen == 0 && liveThought.Length == 0)
            {
                var subEv = events.OfType<JsonObject>().LastOrDefault(e =>
                    e["phase"]?.GetValue<string>() is "subagent_batch" or "subagent_done" or "subagent_error");
                if (subEv != null)
                {
                    string stTxt = (subEv["text"]?.GetValue<string>() ?? "").Trim();
                    if (!string.IsNullOrEmpty(stTxt))
                    {
                        if (stTxt.Length > 130) stTxt = stTxt[..130] + "…";
                        _streamTextBlock.Text = UiTheme.StripDecorativeEmoji(stTxt);
                        _streamTextBlock.Foreground = UiTheme.InkSecondary;
                    }
                }
            }
            InPlaceStreamUpdateCountForTest++;
            return true;
        }

        if (status is "done" or "partial")
        {
            _streamPendingFinalRun = run;
            _streamFinalizing = true;
            if (!string.IsNullOrEmpty(result))
            {
                _streamTargetText = result;
                _streamShownLen = Math.Min(_streamShownLen, result.Length);
            }
            InPlaceStreamUpdateCountForTest++;
            if (_streamShownLen < _streamTargetText.Length)
            {
                StartTypewriter();
            }
            else
            {
                FinalizeActiveStreamCardInPlace();
            }
            return true;
        }

        StopActiveTypewriter();
        return false;
    }

    private void UpdateReply(string text, string thought)
    {
        if (_streamTextBlock == null) return;
        if (thought.Length > 0)
            UpdateLiveThoughtPanel(thought, answerStarted: _streamShownLen > 0 || text.Length > 0);
        if (text.Length == 0)
        {
            if (_streamShownLen == 0 && thought.Length > 0) _streamTextBlock.Visibility = Visibility.Collapsed;
            return; // Transient empty snapshots must not erase an answer already on screen.
        }
        if (text == _streamTargetText) return;
        bool revised = _streamShownLen > 0 &&
            !text.AsSpan().StartsWith(_streamTargetText.AsSpan(0, _streamShownLen));
        _streamTargetText = text;
        _streamTextBlock.Visibility = Visibility.Visible;
        if (revised)
        {
            _streamShownLen = Math.Min(_streamShownLen, text.Length);
            if (_streamShownLen < text.Length && char.IsHighSurrogate(text[_streamShownLen - 1])) _streamShownLen++;
            _streamTextBlock.Text = text[.._streamShownLen] + " ▍";
        }
        if (_streamShownLen < text.Length) StartTypewriter();
    }

    private void StartTypewriter()
    {
        long now = Environment.TickCount64;
        if (_streamFinalizing && _finishDeadlineMs == 0)
            _finishDeadlineMs = now + Math.Clamp(60 + (_streamTargetText.Length - _streamShownLen) / 2, 80, 320);
        if (_typewriterTimer.IsEnabled) return;
        _lastTickMs = now;
        _typewriterTimer.Start();
    }

    private void OnTypewriterTick()
    {
        if (_streamTextBlock == null || string.IsNullOrEmpty(_streamRunId))
        {
            _typewriterTimer.Stop();
            return;
        }

        int targetLen = _streamTargetText.Length;
        if (_streamShownLen < targetLen)
        {
            int backlog = targetLen - _streamShownLen;
            long now = Environment.TickCount64;
            long elapsed = Math.Max(1, now - _lastTickMs);
            _lastTickMs = now;
            // Wall time, not assumed FPS. A stalled UI must not queue seconds of playback.
            int step;
            if (_streamFinalizing)
            {
                long remaining = Math.Max(0, _finishDeadlineMs - now);
                step = (int)Math.Ceiling(backlog * (double)elapsed / (remaining + elapsed));
            }
            else
            {
                _streamCharBudget += Math.Max(55, backlog * 6.0) * elapsed / 1000.0;
                step = Math.Min(backlog, (int)Math.Floor(_streamCharBudget));
                _streamCharBudget -= Math.Floor(_streamCharBudget);
                if (_streamShownLen == 0) step = Math.Max(step, 1);
            }
            if (step >= 1)
            {
                int nextLen = Math.Min(targetLen, _streamShownLen + step);
                // 避免拆断 UTF-16 代理对（如 Emoji）
                if (nextLen < targetLen && char.IsHighSurrogate(_streamTargetText[nextLen - 1]))
                {
                    nextLen = Math.Min(targetLen, nextLen + 1);
                }

                bool stickToBottom = IsMessagesNearBottom();
                _streamShownLen = nextLen;
                if (_streamTextBlock.Visibility != Visibility.Visible) _streamTextBlock.Visibility = Visibility.Visible;
                if (!string.IsNullOrEmpty(_streamLastThought) && !_streamThoughtAutoCollapsed && !_streamThoughtUserToggled)
                {
                    UpdateLiveThoughtPanel(_streamLastThought, answerStarted: true);
                }
                _streamTextBlock.Foreground = UiTheme.InkPrimary;
                bool showCaret = !_streamFinalizing || _streamShownLen < targetLen;
                _streamTextBlock.Text = showCaret
                    ? string.Concat(_streamTargetText.AsSpan(0, _streamShownLen), " ▍".AsSpan())
                    : _streamTargetText;
                if (_streamLiveBadge != null && _streamLiveBadge.Visibility != Visibility.Visible)
                {
                    _streamLiveBadge.Visibility = Visibility.Visible;
                }
                TypewriterTickAdvanceCountForTest++;
                if (stickToBottom)
                {
                    _messagesScroll.ScrollToEnd();
                }
            }
        }

        if (_streamFinalizing && _streamShownLen >= targetLen)
        {
            FinalizeActiveStreamCardInPlace();
        }
        else if (!_streamFinalizing && _streamShownLen >= targetLen)
        {
            // 等待下一波后端增量到达时先暂停空转计时器，省电且保持光标停留
            _typewriterTimer.Stop();
        }
    }

    private void FinalizeActiveStreamCardInPlace()
    {
        var finalRun = _streamPendingFinalRun;
        var bodyHost = _streamBodyHost;
        var cardStack = _streamCardStack;
        var liveBadge = _streamLiveBadge;
        var provHost = _streamProvenanceHost;
        var thoughtHost = _streamThoughtHost;
        var subagentHost = _streamSubagentHost;
        bool keepThoughtOpen = _streamThoughtUserToggled && _streamThoughtBody?.Visibility == Visibility.Visible;
        string fallbackThought = _streamLastThought;
        int fallbackThoughtMs = _streamThoughtStartUtc != default
            ? (int)Math.Max(0, (DateTime.UtcNow - _streamThoughtStartUtc).TotalMilliseconds)
            : 0;
        string primaryRole = _streamPrimaryRoleId;
        string? rid = _streamRunId;
        StopActiveTypewriter();

        if (finalRun == null || bodyHost == null || cardStack == null || string.IsNullOrEmpty(rid))
            return;

        bool stickToBottom = IsMessagesNearBottom();
        string finalText = finalRun["result"]?.GetValue<string>() ?? "";
        string prompt = finalRun["prompt"]?.GetValue<string>() ?? "";
        var events = finalRun["events"]?.AsArray() ?? new JsonArray();

        if (liveBadge != null)
        {
            liveBadge.Visibility = Visibility.Collapsed;
        }
        if (provHost != null)
        {
            provHost.Child = CreateRoleProvenanceBadge(finalRun, primaryRole);
        }

        // 落地最终可折叠「思考过程」组件（保留用户手动展开态）
        var (persistedThought, persistedMs) = ExtractPersistedThought(events, primaryRole);
        if (string.IsNullOrWhiteSpace(persistedThought))
        {
            persistedThought = fallbackThought;
            persistedMs = fallbackThoughtMs;
        }
        if (thoughtHost != null)
        {
            thoughtHost.Children.Clear();
            if (!string.IsNullOrWhiteSpace(persistedThought))
            {
                thoughtHost.Children.Add(CreateStarryThinkingBlock(persistedThought, persistedMs, expandedByDefault: keepThoughtOpen, isLive: false));
                thoughtHost.Visibility = Visibility.Visible;
            }
            else
            {
                thoughtHost.Visibility = Visibility.Collapsed;
            }
        }

        // 落地最终并行子智能体与执行计划卡片
        if (subagentHost != null)
        {
            subagentHost.Children.Clear();
            AppendStructuredCards(subagentHost, events);
            subagentHost.Visibility = subagentHost.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        // 就地升级为富文本 Markdown：不动消息列表、不动头像与卡片外壳，零闪烁！
        bodyHost.Children.Clear();
        bodyHost.Children.Add(UiTheme.CreateMarkdownElement(finalText, UiTheme.InkPrimary, 13.8));
        var artGallery = BuildArtifactGallery(rid, finalRun["artifacts"]?.AsArray());
        if (artGallery != null) bodyHost.Children.Add(artGallery);

        if (HasDisplayableStepTrace(events))
        {
            var traceEl = CreateStarryStepTrace(events);
            traceEl.Margin = new Thickness(0, 0, 0, 10);
            int bodyIdx = cardStack.Children.IndexOf(bodyHost);
            int insertIdx = bodyIdx >= 0 ? bodyIdx : Math.Min(1, cardStack.Children.Count);
            cardStack.Children.Insert(insertIdx, traceEl);
        }

        var ctaRow = new WrapPanel { Margin = new Thickness(0, 10, 0, 0), Opacity = 0.0 };
        cardStack.MouseEnter += (_, _) => UiMotion.AnimateOpacity(ctaRow, 1.0, 140);
        cardStack.MouseLeave += (_, _) => UiMotion.AnimateOpacity(ctaRow, 0.0, 180);
        if (!string.IsNullOrWhiteSpace(finalText))
        {
            var copyReplyChip = CreateCopyActionChip("复制回复", finalText);
            copyReplyChip.Margin = new Thickness(0, 0, 4, 0);
            ctaRow.Children.Add(copyReplyChip);
        }
        if (CurrentView != "machine" && !string.IsNullOrWhiteSpace(prompt))
        {
            string execLbl = finalRun["execution_label"]?.GetValue<string>() ?? "";
            if (execLbl.Contains("极速直出"))
            {
                var escChip = CreateMicroActionChip("sparkles", "用旗舰重答", "本次由极速分流 dsv4.1 直出；点此用原配旗舰大脑重新深度作答", () => _ = RegenerateRunAsync(finalRun, forceFlagship: true));
                escChip.Margin = new Thickness(0, 0, 6, 0);
                ctaRow.Children.Add(escChip);
            }
            var regenChip = CreateMicroActionChip("refresh", "重新回答", "用相同问题和上下文再回答一次", () => _ = RegenerateRunAsync(finalRun));
            regenChip.Margin = new Thickness(0, 0, 6, 0);
            ctaRow.Children.Add(regenChip);
        }
        if (ctaRow.Children.Count > 0)
        {
            cardStack.Children.Add(ctaRow);
        }

        _renderedTurns[rid] = finalRun;

        if (stickToBottom)
        {
            _messagesScroll.ScrollToEnd();
        }
        UpdateSendEnabled();
    }

    private void RenderMessages(bool animateStage = false, bool scrollToBottom = true)
    {
        var lastRun = _conversationRuns.LastOrDefault();
        MaybeAutoOpenCloudPcForLatestRun();
        bool busyOrError = lastRun != null && (
            lastRun["status"]?.GetValue<string>() is "running" or "waiting_pc" or "failed"
            || lastRun["approval"] != null
            || !string.IsNullOrEmpty(lastRun["error"]?.GetValue<string>()));
        _inChatMagicBar.Visibility = (_showFollowupSuggestions && _conversationRuns.Count > 0 && CurrentView != "machine" && !busyOrError)
            ? Visibility.Visible
            : Visibility.Collapsed;

        if (_conversationRuns.Count == 0)
        {
            StopActiveTypewriter();
            _renderedTurnNodes.Clear();
            _renderedTurns.Clear();
            _renderedTurnOrder.Clear();
            _trailingEpochDivider = null;
            ClearHistoryLayout();
            _renderedStageHeaderSig = $"{CurrentView}|{CurrentSession}|{CurrentEpoch}|{_hasMoreHistory}|empty";
            _messagesPanel.Children.Clear();
            ApplyStageHeroMode(CurrentView != "machine");
            RenderEmptyHero();
            if (animateStage) UiMotion.CrossfadeStage(_messagesPanel);
            return;
        }

        _heroMascotAvatar = null;
        ApplyStageHeroMode(false);

        string headerSig = TimelineKey();
        bool orderMatches = _renderedTurnOrder.Count <= _conversationRuns.Count;
        if (orderMatches)
        {
            for (int i = 0; i < _renderedTurnOrder.Count; i++)
            {
                string cid = _conversationRuns[i]["id"]?.GetValue<string>() ?? $"idx_{i}";
                if (_renderedTurnOrder[i] != cid)
                {
                    orderMatches = false;
                    break;
                }
            }
        }

        bool needFullRebuild = animateStage
            || headerSig != _renderedStageHeaderSig
            || _renderedTurnOrder.Count == 0
            || !orderMatches;

        if (needFullRebuild)
        {
            StopActiveTypewriter();
            _renderedTurnNodes.Clear();
            _renderedTurns.Clear();
            _renderedTurnOrder.Clear();
            _trailingEpochDivider = null;
            _renderedStageHeaderSig = headerSig;
            _messagesPanel.Children.Clear();
            FullMessageRebuildCountForTest++;

            InitializeHistoryLayout(animateStage);
            for (int i = 0; i < _deferredTurns; i++)
                _renderedTurnOrder.Add(_conversationRuns[i]["id"]!.ToString());

            int prevEpoch = _conversationRuns[_deferredTurns]["epoch"]?.GetValue<int>() ?? 0;
            for (int idx = _deferredTurns; idx < _conversationRuns.Count; idx++)
            {
                var run = _conversationRuns[idx];
                string rid = run["id"]?.GetValue<string>() ?? $"idx_{idx}";
                int ep = run["epoch"]?.GetValue<int>() ?? 0;
                if (ep > prevEpoch)
                {
                    _messagesPanel.Children.Add(CreateEpochDivider("✦ 以上为历史记录 · 新对话上下文从这里开始 ✦"));
                    prevEpoch = ep;
                }
                bool isLast = idx == _conversationRuns.Count - 1;
                var turnCard = BuildRunTurnElement(run, bindLiveStream: isLast);
                _renderedTurnNodes[rid] = turnCard;
                _renderedTurns[rid] = run;
                _renderedTurnOrder.Add(rid);
                if (animateStage)
                {
                    _animatedTurnIds.Add(rid);
                }
                else if (scrollToBottom && isLast && _animatedTurnIds.Add(rid))
                {
                    UiMotion.SlideFadeIn(turnCard, fromY: 6, durationMs: 155);
                }
                _messagesPanel.Children.Add(turnCard);
            }

            if (CurrentEpoch > prevEpoch)
            {
                _trailingEpochDivider = CreateEpochDivider("✦ 上下文已清空 · 接下来的消息不携带上方历史 ✦");
                _messagesPanel.Children.Add(_trailingEpochDivider);
            }

            if (animateStage) UiMotion.CrossfadeStage(_messagesPanel);
            if (scrollToBottom) _messagesScroll.ScrollToEnd();
            return;
        }

        // 零闪烁增量路径：不清空 _messagesPanel、不重建历史气泡、不重复触发淡入动画！
        for (int idx = _deferredTurns; idx < _conversationRuns.Count; idx++)
        {
            var run = _conversationRuns[idx];
            string rid = run["id"]?.GetValue<string>() ?? $"idx_{idx}";
            bool isLast = idx == _conversationRuns.Count - 1;

            // A running turn with new live fields is removed from this cache before rendering.
            if (_renderedTurns.TryGetValue(rid, out var drawn) && ReferenceEquals(run, drawn)) continue;
            if (rid == _streamRunId && TryUpdateActiveStreamInPlace(run))
            {
                _renderedTurns[rid] = run;
                continue;
            }

            if (_renderedTurnNodes.TryGetValue(rid, out var existingEl))
            {
                int childIdx = _messagesPanel.Children.IndexOf(existingEl);
                bool stickBottom = scrollToBottom && IsMessagesNearBottom();
                var replacement = BuildRunTurnElement(run, bindLiveStream: isLast);
                if (childIdx >= 0)
                {
                    _messagesPanel.Children.RemoveAt(childIdx);
                    _messagesPanel.Children.Insert(childIdx, replacement);
                }
                else
                {
                    _messagesPanel.Children.Add(replacement);
                }
                _renderedTurnNodes[rid] = replacement;
                _renderedTurns[rid] = run;
                if (stickBottom) _messagesScroll.ScrollToEnd();
            }
            else
            {
                // 4. 新追加的回合 -> 仅新卡片执行一次轻柔滑入动画
                if (_trailingEpochDivider != null)
                {
                    _messagesPanel.Children.Remove(_trailingEpochDivider);
                    _trailingEpochDivider = null;
                }
                if (idx > 0)
                {
                    int prevEp = _conversationRuns[idx - 1]["epoch"]?.GetValue<int>() ?? 0;
                    int curEp = run["epoch"]?.GetValue<int>() ?? 0;
                    if (curEp > prevEp)
                    {
                        _messagesPanel.Children.Add(CreateEpochDivider("✦ 以上为历史记录 · 新对话上下文从这里开始 ✦"));
                    }
                }
                var turnCard = BuildRunTurnElement(run, bindLiveStream: isLast);
                _messagesPanel.Children.Add(turnCard);
                _renderedTurnNodes[rid] = turnCard;
                _renderedTurns[rid] = run;
                _renderedTurnOrder.Add(rid);
                if (scrollToBottom && _animatedTurnIds.Add(rid))
                {
                    UiMotion.SlideFadeIn(turnCard, fromY: 6, durationMs: 155);
                }
                if (scrollToBottom) _messagesScroll.ScrollToEnd();
            }
        }

        int lastEp = _conversationRuns[^1]["epoch"]?.GetValue<int>() ?? 0;
        if (CurrentEpoch > lastEp)
        {
            if (_trailingEpochDivider == null)
            {
                _trailingEpochDivider = CreateEpochDivider("✦ 上下文已清空 · 接下来的消息不携带上方历史 ✦");
                _messagesPanel.Children.Add(_trailingEpochDivider);
            }
        }
        else if (_trailingEpochDivider != null)
        {
            _messagesPanel.Children.Remove(_trailingEpochDivider);
            _trailingEpochDivider = null;
        }
    }

    private static string FriendlyRoleBadge(string kind, JsonObject? roleObj = null)
    {
        string mapped = kind switch
        {
            "lead" => "星际小队长",
            "companion" => "暖心好友",
            "companion2" => "脑洞大王",
            "writer" => "写作小帮手",
            "planner" => "计划达人",
            "research" => "百科侦探",
            "builder" => "动手达人",
            "verifier" => "细心考官",
            "code_forge" => "实用主义工程师",
            "data_hawk" => "理性分析顾问",
            "ops_butler" => "条理效率助理",
            "story_weaver" => "实战学习导师",
            "soul_harbor" => "接地气生活参谋",
            "chaos_spark" => "反方挑刺官",
            "group" => "多人小队",
            _ => "",
        };
        if (!string.IsNullOrEmpty(mapped)) return mapped;
        string desc = roleObj?["description"]?.GetValue<string>()?.Trim() ?? "";
        int sep = desc.IndexOfAny(new[] { '｜', '|', '·', '，' });
        if (sep > 1 && sep <= 14) return desc[..sep].Trim();
        return "星穹伙伴";
    }

    private static string[] GetPokeReplies(string kind, string displayName)
    {
        return kind switch
        {
            "code_forge" => new[]
            {
                "直接贴报错或源码，咱们按根因修，不靠猜。",
                "需要写脚本、改代码或做技术选型，给目标就行。",
                "可在「设置 → 对话与工具」中管理电脑操控权限。",
            },
            "data_hawk" => new[]
            {
                "把候选方案或商品丢过来，我拉张硬指标对比表，结论先行。",
                "拿不准是不是智商税？我们关掉宣传滤镜看隐性成本。",
                "长文档、合同要点或竞品调研都可以直接交给我提纯。",
            },
            "ops_butler" => new[]
            {
                "事情太杂没关系，全丢过来，我先帮你分出优先级和第一步。",
                "难开口的回复、周报或会议纪要，我顺手给你备两版措辞。",
                "出行路线、行李清单或日程排期，直接说时间和预算就行。",
            },
            "story_weaver" => new[]
            {
                "有搞不懂的概念直接问，我先用大白话和类比帮你讲透。",
                "想练英文表达、改句子或整理知识脉络，随时发我。",
                "遇到卡壳的题目或代码，把思路贴出来，我们一起找卡点。",
            },
            "soul_harbor" => new[]
            {
                "纠结今晚吃什么、周末去哪逛，还是想挑部不踩雷的剧？直接说。",
                "平时随口聊聊天、吐吐槽也行，我不讲大道理也不写汇报。",
                "懒得动手？告诉我你手头有什么食材或预算，给个省事的方案。",
            },
            "chaos_spark" => new[]
            {
                "把你的方案或想法丢过来，我站对面帮你挑挑毛病、测测漏洞。",
                "标准答案太无聊？我们看看反常识的破局路线。",
                "要准备面试拷打或汇报质询？我来当挑剔的提问官。",
            },
            _ => new[]
            {
                $"你好呀！点下面任意一张空间卡片，{displayName}马上陪你开始～",
                "有什么好奇的、想写的、想做的，直接告诉我，不用记任何复杂指令。",
                "点右上角「语音」即可开启实时语音通话，解放双手直接交流。",
                "第一次打开？点最左边「🧭 玩法」看看 30 秒极简图文指南吧！",
            }
        };
    }

    private static readonly string[] HeroMicroTips =
    {
        "小贴士 · 按 Ctrl+K 随时检索助手、历史聊天与全部工具",
        "小贴士 · 直接粘贴截图或把文档拖入输入框，即可让总管分析",
        "小贴士 · 回复进行中也能继续发消息排队，上一条结束自动续发",
        "小贴士 · 文件修改前自动留底，点顶部「工作区 → 文件修改与回滚」随时反悔",
        "小贴士 · 点左下角太阳 / 月亮图标，可随时切换深色纯黑与浅色纯白主题",
    };

    private static LinearGradientBrush BuildSidebarFrostBrush()
    {
        Color c = UiTheme.LinenSidebar.Color;
        var g = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
        g.GradientStops.Add(new GradientStop(Color.FromArgb(0, c.R, c.G, c.B), 0.0));
        g.GradientStops.Add(new GradientStop(Color.FromArgb(245, c.R, c.G, c.B), 0.85));
        g.GradientStops.Add(new GradientStop(c, 1.0));
        return g;
    }

    private void RefreshThemeToggleIcon()
    {
        bool light = UiTheme.IsLightTheme;
        _themeToggleBtn.Content = UiTheme.CreateVectorIcon(light ? "moon" : "sun", UiTheme.InkMuted, 12.6);
        _themeToggleBtn.ToolTip = light ? "切换到深色模式" : "切换到浅色模式";
    }

    public void ApplyThemeMode(bool light)
    {
        UiTheme.SetLightTheme(light, Engine.DataDir);
        RefreshThemeToggleIcon();
        _sidebarFrostOverlay.Background = BuildSidebarFrostBrush();
        if (_sendBtnVisualTag == "send")
        {
            _sendBtn.Content = UiTheme.CreateVectorIcon("send", UiTheme.PrimaryBtnFg, 14);
        }
        if (_roomHeaderBorder.BorderThickness.Bottom > 0)
        {
            _roomHeaderBorder.Background = ShellMode == "compact" ? Brushes.Transparent : UiTheme.SurfaceHeaderGlass;
        }
        UpdateDirectoryTabs();
        UpdateCloudPcEntryVisuals();
        SyncMeterTabVisuals();
        _rightDrawer.Background = UiTheme.PopupBg;
        _rightDrawer.BorderBrush = SpatialGlass.GlassRimBrush(62, 16);
        RenderContacts();
        RenderRecentSessions();
        ResetMessageStreamCache(clearAnimated: false);
        RenderMessages(animateStage: false, scrollToBottom: false);
    }

    private void ApplyStageHeroMode(bool isEmptyHero)
    {
        bool isCompact = ShellMode == "compact";
        if (isEmptyHero)
        {
            _heroBottomSpacerRow.Height = new GridLength(isCompact ? 0.85 : 1.02, GridUnitType.Star);
            _messagesScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Hidden;
            _messagesPanel.VerticalAlignment = VerticalAlignment.Bottom;
            _messagesPanel.Margin = new Thickness(isCompact ? 14 : 20, 0, isCompact ? 14 : 20, isCompact ? 18 : 22);
            _composeOuter.MaxWidth = 702;
            _composeOuter.Margin = new Thickness(isCompact ? 16 : 24, 0, isCompact ? 16 : 24, 0);
            _promptInput.MinHeight = isCompact ? 42 : 54;
            _heroQuickChipsRow.Visibility = Visibility.Visible;
            _heroTipHost.Visibility = Visibility.Collapsed;
            _roomHeaderBorder.Background = Brushes.Transparent;
            _roomHeaderBorder.BorderThickness = new Thickness(0);
            _roomHeaderBorder.Padding = new Thickness(14, 10, 16, 8);
            _roomHeaderBorder.Visibility = isCompact ? Visibility.Collapsed : Visibility.Visible;
            _headerIdentityGroup.Visibility = Visibility.Collapsed;
            _headerAvatarHost.Visibility = Visibility.Visible;
            _stageTitle.Visibility = Visibility.Visible;
            _sessionPickerBtn.Margin = new Thickness(6, 0, 0, 0);
            _sessionPickerBtn.MaxWidth = 220;
        }
        else
        {
            _heroBottomSpacerRow.Height = new GridLength(0);
            _messagesScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            _messagesPanel.VerticalAlignment = VerticalAlignment.Top;
            _messagesPanel.Margin = new Thickness(isCompact ? 12 : 20, 14, isCompact ? 12 : 20, 14);
            _composeOuter.MaxWidth = 780;
            _composeOuter.Margin = new Thickness(isCompact ? 14 : 24, 0, isCompact ? 14 : 24, isCompact ? 12 : 16);
            _promptInput.MinHeight = 40;
            _heroQuickChipsRow.Visibility = Visibility.Collapsed;
            _heroTipHost.Visibility = Visibility.Collapsed;
            _roomHeaderBorder.Visibility = Visibility.Visible;
            _headerIdentityGroup.Visibility = Visibility.Visible;
            if (isCompact)
            {
                // 小窗口顶栏已呈现头像与名称，次栏仅保留极简通透的会话切换条，杜绝双头栏重复
                _headerAvatarHost.Visibility = Visibility.Collapsed;
                _stageTitle.Visibility = Visibility.Collapsed;
                _sessionPickerBtn.Margin = new Thickness(0);
                _sessionPickerBtn.MaxWidth = 360;
                _roomHeaderBorder.Padding = new Thickness(12, 4, 12, 6);
                _roomHeaderBorder.Background = Brushes.Transparent;
                _roomHeaderBorder.BorderThickness = new Thickness(0, 0, 0, 1);
            }
            else
            {
                _headerAvatarHost.Visibility = Visibility.Visible;
                _stageTitle.Visibility = Visibility.Visible;
                _sessionPickerBtn.Margin = new Thickness(6, 0, 0, 0);
                _sessionPickerBtn.MaxWidth = 220;
                _roomHeaderBorder.Padding = new Thickness(14, 10, 16, 8);
                _roomHeaderBorder.Background = UiTheme.SurfaceHeaderGlass;
                _roomHeaderBorder.BorderThickness = new Thickness(0, 0, 0, 1);
            }
        }
    }

    private void FillHeroQuickPrompt(string fillText)
    {
        // Only replace a prefix we inserted in this conversation. One Undo restores the draft.
        string key = CurrentConvKey();
        string draft = _promptInput.Text;
        if (!_quickPrefixes.TryGetValue(key, out var prefixes))
            _quickPrefixes[key] = prefixes = new(StringComparer.Ordinal);
        int previous = 0;
        foreach (var prefix in prefixes)
            if (prefix.Length > previous && draft.StartsWith(prefix, StringComparison.Ordinal))
                previous = prefix.Length;
        _promptInput.Focus();
        _promptInput.Select(0, previous);
        _promptInput.SelectedText = fillText;
        _promptInput.CaretIndex = _promptInput.Text.Length;
        prefixes.Add(fillText);
        if (_composerCard != null)
        {
            UiMotion.PulseBorder(_composerCard, UiTheme.Spruce.Color, UiTheme.SurfaceComposerBorder.Color, 480);
        }
    }

    private void FollowCaret()
    {
        if (_caretUpdatePending || _heroMascotAvatar == null || !UiMotion.Enabled) return;
        _caretUpdatePending = true;
        // Allow text layout and IME composition to finish before reading the insertion point.
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            _caretUpdatePending = false;
            if (_heroMascotAvatar == null || !_typingIdleTimer.IsEnabled || _promptInput.ActualWidth < 1) return;
            var caret = _promptInput.GetRectFromCharacterIndex(_promptInput.CaretIndex);
            if (!caret.IsEmpty) _heroMascotAvatar.LookAtCaret(caret.X / _promptInput.ActualWidth);
        }));
    }

    private void RenderEmptyHero()
    {
        string avKind = CurrentView.StartsWith("group:") ? "group"
            : CurrentView.StartsWith("role:") ? CurrentView[5..] : "builder";
        JsonObject? activeRoleObj = CurrentView.StartsWith("role:") ? FindRole(avKind) : null;
        string cardAvatarKey = activeRoleObj?["avatar"]?.GetValue<string>() ?? avKind;

        // 极致减法单焦点 + 活物微互动：居中打字联动吉祥物 + 时段问候逐字轻浮入场
        var wrapper = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(8, 0, 8, 2),
        };

        bool isCompact = ShellMode == "compact";
        double heroAvSize = isCompact
            ? (avKind == "lead" ? 68 : 60)
            : (avKind == "lead" ? 84 : 74);
        var heroAvatar = new AvatarControl(cardAvatarKey, heroAvSize, roleId: avKind == "group" ? null : avKind)
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 0, isCompact ? 12 : 14),
            Cursor = avKind == "group" ? Cursors.Arrow : Cursors.Hand,
            ToolTip = avKind == "group" ? null : "双击或右键自定义小伴颜色与造型",
        };
        if (avKind != "group")
        {
            string capAvRole = avKind;
            heroAvatar.MouseLeftButtonDown += (_, me) =>
            {
                if (me.ClickCount == 2)
                {
                    me.Handled = true;
                    OpenAvatarCustomizer(capAvRole);
                }
            };
            var hcm = new ContextMenu { Background = UiTheme.PopupBg, Foreground = UiTheme.InkPrimary, BorderBrush = UiTheme.PopupBorder };
            var miCustomHero = new MenuItem { Header = "自定义小伴颜色与造型…", Foreground = UiTheme.InkPrimary };
            miCustomHero.Click += (_, _) => OpenAvatarCustomizer(capAvRole);
            hcm.Items.Add(miCustomHero);
            heroAvatar.ContextMenu = hcm;
        }
        _heroMascotAvatar = heroAvatar;
        UiMotion.AttachSpring(heroAvatar, 1.06, 0.95);
        wrapper.Children.Add(heroAvatar);

        int hr = DateTime.Now.Hour;
        string timeGreet = hr is >= 5 and < 12
            ? "早上好，今天想做什么？"
            : hr is >= 12 and < 19
                ? "下午好，今天想做什么？"
                : "晚上好，今天想做什么？";

        string heroHeading = CurrentView == "machine"
            ? "本机目录工具"
            : CurrentView.StartsWith("group:")
                ? _stageTitle.Text
                : avKind == "lead"
                    ? timeGreet
                    : $"与 {activeRoleObj?["name"]?.GetValue<string>() ?? _stageTitle.Text} 对话";

        wrapper.Children.Add(UiMotion.CreateStaggeredRevealHeading(heroHeading, isCompact ? 21 : 26));
        _messagesPanel.Children.Add(wrapper);
    }

    // Commit geometry once. Sliding the rail never reflows the message stream on each frame.
    private void PositionSidebar(double width, bool animate = true)
    {
        bool visible = width > 0;
        _sidebarSurface.IsHitTestVisible = visible;
        _sidebarSurface.IsEnabled = visible;
        _sidebarToggleBtn.ToolTip = visible ? "收起侧栏" : "展开侧栏";
        _sidebarCol.Width = new GridLength(_floatingSidebar ? 0 : width);
        if (_cloudPcMode && !string.IsNullOrEmpty(_drawerKind)) FitDrawer();
        double position = visible ? 0 : -SidebarWidth;
        if (animate) UiMotion.AnimateX(_sidebarSlide, position, 190);
        else
        {
            _sidebarSlide.BeginAnimation(TranslateTransform.XProperty, null);
            _sidebarSlide.X = position;
        }
    }

    private static (string Icon, string Title, string Sub, string Fill, string Accent, bool AutoSend)[] GetKidFriendlyMissions(string kind)
    {
        return kind switch
        {
            "lead" => new[]
            {
                ("⚡", "高并发多源调研简报", "用 /research-brief + dsv4.1 并发检索并出对比表", "/research-brief 请并发调研并对比以下方向的核心方案、优缺点与风险：", "#38BDF8", false),
                ("🔍", "深度代码审查与重构", "用 /code-review 定位真实行号、漏洞与最小修复", "/code-review 请核查工作区核心代码的安全边界、并发隐患与可简化逻辑：", "#C084FC", false),
                ("🌐", "真实浏览器自动采集", "拉起 Edge/Chrome CDP 读动态网页、填表与抓数", "请使用真实浏览器工具打开目标网页，读取页面结构并帮我整理关键信息：", "#F59E0B", false),
                ("🚀", "全队协同交付复杂项目", "拆单分工、并行执行、自动留存文件 Diff 检查点", "请总管统筹拆解下面这个目标，安排合适成员分工实施并给出可验收成品：", "#7C5CFF", false),
            },
            "companion" => new[]
            {
                ("🧭", "快速理清一个决策", "帮我把利弊、关键约束和下一步排清楚", "我手头有个决策拿不准，请帮我客观拆解利弊与关键约束：", "#38BDF8", false),
                ("📄", "长文/资料快速摘要", "提纯重点结论、数字与待办，去水分", "/doc-extract 请把下面这份材料提炼成高密度要点与待办清单：", "#A78BFA", false),
                ("✍️", "高效润色沟通消息", "直接给干脆专业版与委婉稳妥版", "请帮我把下面这段沟通内容润色得清晰得体：", "#F59E0B", false),
                ("⏰", "规划后台自动化流程", "梳理哪些重复工作适合做成定时/监听任务", "我想把下面这类重复工作自动化，请帮我设计触发条件与 Agent 执行指令：", "#C084FC", false),
            },
            "companion2" => new[]
            {
                ("💡", "产品功能与破局脑暴", "跳出常规套路，输出 3 个可落地切入点", "请围绕下面这个业务/产品目标，给 3 个差异化且可落地的破局方案：", "#C084FC", false),
                ("🧪", "反常识方案压测", "从反方挑刺，提前发现盲区与隐性成本", "请先站到反方立场，帮我找出下面这个想法最大的 3 个漏洞：", "#38BDF8", false),
                ("🎯", "命名与定位提炼", "生成干净克制、有辨识度的产品与功能命名", "帮我想 6 个专业有辨识度的名称与一句话定位，场景是：", "#F59E0B", false),
                ("🗂️", "原型结构与交互流程", "快速输出核心页面架构与状态流转图", "请帮我梳理下面这个工具的核心页面结构、交互状态与最小 MVP 范围：", "#7C5CFF", false),
            },
            "writer" => new[]
            {
                ("📝", "技术方案 / PRD 起草", "背景、目标、架构、边界与验收标准一次成型", "请帮我起草一份结构清晰的技术方案/需求文档，主题是：", "#F59E0B", false),
                ("🪄", "深度精简与润色改写", "去套话、强逻辑，保留原意并标注关键修改", "请把下面这段文稿改得更精准克制、信息密度更高：", "#C084FC", false),
                ("📊", "周报与汇报提纲整理", "按成果、指标、风险与下周计划结构化输出", "/daily-digest 请把下面这些零散工作记录整理成结论先行的周报/汇报：", "#38BDF8", false),
                ("📋", "文档关键字段抽取", "从合同/文档提取条款、日期、金额与风险项", "/doc-extract 请从下面材料中按表格抽取核心字段与异常风险项：", "#7C5CFF", false),
            },
            "builder" => new[]
            {
                ("🐞", "根因定位与最小修复", "用 /bug-hunt 核对源码与堆栈，附可回滚 Diff", "/bug-hunt 请排查下面这个报错/异常的根因，给最小补丁与验证命令：", "#F472B6", false),
                ("⚙️", "编写自动化脚本工具", "Python / PowerShell 批处理、数据清洗或 CLI", "请帮我写一个零冗余、直接可运行的自动化脚本，需求如下：", "#38BDF8", false),
                ("🏗️", "功能模块实现与单测", "先看现有代码结构再动手，改完自动跑测试", "请在当前工作区帮我实现下面这个功能并补齐回归单元测试：", "#7C5CFF", false),
                ("🧹", "架构重构与性能优化", "识别瓶颈、消除重复逻辑并保持行为兼容", "/code-review 请分析下面模块的性能/维护瓶颈并给出分步重构方案：", "#F59E0B", false),
            },
            "research" => new[]
            {
                ("🔎", "多源技术与竞品调研", "联网核实一手资料，区分事实与待验证项", "/research-brief 请调研下面这个技术/产品领域的主流方案与真实优劣：", "#38BDF8", false),
                ("⚖️", "多方案硬指标对比表", "从成本、性能、复杂度与可维护性拉表对比", "请客观对比下面几个技术/产品选项，给出硬指标对比表与选型建议：", "#C084FC", false),
                ("📚", "检索本地知识库资料", "基于 SQLite FTS5 从本地文档库精准召回出处", "请先检索本地知识库（@kb:）并结合原文出处回答以下问题：", "#F59E0B", false),
                ("🌐", "浏览器深度抓取分析", "打开动态渲染网页读取正文与结构化信息", "请用真实浏览器打开以下网址，提取关键数据并生成结构化摘要：", "#7C5CFF", false),
            },
            "planner" => new[]
            {
                ("🪜", "复杂项目分阶段拆解", "拆成可验证里程碑、依赖关系与最小闭环", "请把下面这个复杂目标拆解为清晰的阶段路线图与每步验收标准：", "#38BDF8", false),
                ("📋", "需求边界与风险清单", "梳理前置条件、隐性依赖与降级预案", "请帮我梳理下面这项工作的范围边界、主要风险和应对预案：", "#F59E0B", false),
                ("⚡", "可并行任务切片设计", "规划适合交给 dsv4.1 并发子代理的子任务清单", "我想高效并行推进以下目标，请把它拆成彼此独立的并行任务清单：", "#C084FC", false),
                ("🗓️", "优先级排期与行动表", "按投入产出比排序，明确第一步开工动作", "我手头有这些待办事项，请按优先级和依赖关系排成清晰执行表：", "#7C5CFF", false),
            },
            "verifier" => new[]
            {
                ("🔍", "逐行审查代码与改动", "查逻辑漏洞、安全隐患、竞态与边界条件", "/code-review 请严格审查下面这段代码或当前工作区改动：", "#38BDF8", false),
                ("✅", "验收清单与回归核对", "对照需求逐条核验完成度与遗漏项", "请对照以下验收标准，逐条核对当前交付物是否有遗漏或矛盾：", "#7C5CFF", false),
                ("🧪", "设计边界与异常测试用例", "覆盖空值、并发、超时、越权与异常恢复", "请针对下面这个模块设计一份覆盖边界和异常路径的测试用例清单：", "#F59E0B", false),
                ("🛡️", "方案压力测试与挑刺", "专门暴露隐含前提错误和上线后高危坑点", "请严格审计下面这份架构/执行方案，列出最容易翻车的 5 个隐患：", "#C084FC", false),
            },
            "code_forge" => new[]
            {
                ("🐞", "贴报错直接定位根因", "分析堆栈与源码，给最小补丁与验证命令", "帮我定位下面这段代码/报错的根因，并给出最小可回退的修复方案：", "#F59E0B", false),
                ("⚙️", "写一个实用自动化脚本", "Python / PowerShell 批处理、解析或提效工具", "帮我写一个直接可运行的自动化脚本，具体需求是：", "#38BDF8", false),
                ("🧹", "审查与精简现有代码", "砍掉冗余逻辑、查并发隐患与边界 Bug", "帮我审查下面这段代码，指出潜在 Bug 和冗余设计，并给精简版：", "#7C5CFF", false),
                ("🏗️", "务实评估技术选型", "对比复杂度与维护成本，给最简落地方案", "我要做下面这个功能/项目，帮我评估下最简单稳妥的技术选型和避坑点：", "#C084FC", false),
            },
            "data_hawk" => new[]
            {
                ("⚖️", "购物/工具多维避坑对比", "挤干宣传水分，按硬指标和隐性成本排序", "我在下面几个选项里纠结，请结论先行拉一张硬指标对比表并说明各自硬伤：", "#38BDF8", false),
                ("📊", "长文档与资料要点提纯", "拆出核心结论、关键数字和风险项", "请把下面这份材料提炼成「核心结论 + 关键数据 + 待核实风险」简报：", "#818CF8", false),
                ("🎯", "梳理汇报 / PPT 结构", "把零散素材整理成逻辑严密的论证大纲", "帮我把下面这些零散想法整理成逻辑清晰、结论先行的汇报大纲：", "#F59E0B", false),
                ("🕵️", "产品与商业模式拆解", "对比竞品优劣、变现逻辑与真实壁垒", "帮我客观拆解一下这个方向/产品的竞品格局、商业逻辑与主要风险：", "#C084FC", false),
            },
            "ops_butler" => new[]
            {
                ("💌", "润色难开口的沟通回复", "并列给出委婉稳妥版和干脆高效版", "帮我润色下面这段消息/邮件，既把意思说到位又得体，背景情况是：", "#A5B4FC", false),
                ("🗓️", "把杂乱事务排成清单", "按优先级排序，拆出 15 分钟可开工第一步", "我手头堆了不少事，帮我按轻重缓急排成清晰的执行清单和第一步：", "#38BDF8", false),
                ("✈️", "规划出行路线与清单", "结合预算、节奏和备选预案，少踩坑不赶场", "帮我规划一趟节奏舒服的行程方案和必带物品清单，目的地和天数是：", "#F59E0B", false),
                ("📝", "会议纪要与周报整理", "自动提炼结论、待办人、节点与风险", "帮我把下面这段零散记录整理成清爽的会议纪要与下一步待办：", "#F472B6", false),
            },
            "story_weaver" => new[]
            {
                ("💡", "用大白话讲透难懂概念", "先给生活类比和底层逻辑，再配准确术语", "请先用通俗的类比，再结合准确概念，帮我彻底讲明白：", "#C084FC", false),
                ("🌐", "地道外语精改与陪练", "指出中式表达问题并给母语常用替换句", "帮我把下面这段英文/外语改得更自然地道，并顺便讲讲改了哪里：", "#38BDF8", false),
                ("🗺️", "搭一份学习路线图", "分阶段排好核心知识点、实战练习和自测题", "我想系统入门下面这个领域，请帮我做一份不走弯路的实战学习路线：", "#F59E0B", false),
                ("🧩", "对照我的理解找盲区", "帮我核对概念是否理解偏了，给针对性例子", "以下是我对这个概念的理解，请帮我看看哪里对、哪里有误区：", "#F472B6", false),
            },
            "soul_harbor" => new[]
            {
                ("🍜", "今晚吃什么 / 快手菜谱", "按口味、预算和懒得动程度给实在推荐", "帮我决定今晚吃什么（或者给个 15 分钟快手菜），我现在的口味和条件是：", "#FB923C", false),
                ("🎬", "按心情挑一部不踩雷的剧", "拒绝敷衍热榜，精准匹配当下想看的类型", "我想放松看部耐看的电影或剧，最近喜欢的风格和雷区是：", "#C084FC", false),
                ("🛋️", "随口聊聊今天的烦心事", "正常聊天接话，不灌鸡汤也不说教", "今天遇到件挺让人郁闷的事，随便找你唠两句：", "#F472B6", false),
                ("🧭", "低成本周末放松方案", "结合天气和精力，给几个舒服好落地的点子", "周末不想太累但也不想纯刷手机，帮我想 3 个轻松舒服的安排：", "#FBBF24", false),
            },
            "chaos_spark" => new[]
            {
                ("🥊", "给我的方案做反方压测", "专找隐含假设、逻辑漏洞和落地死穴", "请站到反方立场，帮我把下面这个方案的漏洞和最容易翻车的地方全挑出来：", "#F472B6", false),
                ("🔀", "跳出套路找反常识思路", "避开平庸答案，给 2~3 个意想不到的切入点", "这个思路我觉得太常规了，帮我想 3 个反常识但有道理的破局办法：", "#38BDF8", false),
                ("🎤", "模拟面试 / 汇报尖锐追问", "提前被拷打一遍，顺手把弱点论据补强", "请扮演挑剔的面试官/评审，针对下面这段内容提出 5 个最难回答的追问：", "#7C5CFF", false),
                ("📝", "一针见血锐评文案/简历", "直指废话与空洞点，给出硬核改写方向", "别客气，帮我直接锐评下面这段文案/简历里最空洞、最容易被刷掉的地方：", "#F59E0B", false),
            },
            "group" => new[]
            {
                ("🎉", "大家轮流打个招呼", "看看群里每位小伙伴各自的绝活", "大家好！请群里的每位伙伴用一句话介绍一下自己最拿手的本领吧！", "#38BDF8", false),
                ("💡", "一起头脑风暴点子", "每人从不同角度提出一个好主意", "大家一起来头脑风暴，每人给我想一个不同的创意：", "#C084FC", false),
                ("🎭", "演一场星际小剧场", "群里小伙伴轮流接力演一段趣事", "我们来演一场搞笑的太空飞船小剧场吧，每个人按顺序接一句台词！", "#F472B6", false),
                ("📋", "齐心完成一个小目标", "群里各位伙伴互相配合出方案", "请大家齐心协力帮我搞定这个小目标：", "#F59E0B", false),
            },
            _ => new[]
            {
                ("👋", "打个招呼认识一下", "看看这位小伙伴最擅长帮你做什么", "你好呀！介绍一下你最拿手帮我做什么吧！", "#38BDF8", false),
                ("✨", "帮我理清一个想法", "把零碎念头变成清晰行动步骤", "我有个想法还没理顺，帮我一起梳理一下：", "#7C5CFF", false),
                ("📚", "讲懂一个新概念", "用轻松易懂的大白话举例说明", "用轻松好懂的例子给我讲讲这个概念：", "#F59E0B", false),
                ("🎨", "一起做个小创作", "脑暴灵感并一步步写出来", "我们一起来创作一个小作品吧，主题是：", "#C084FC", false),
            }
        };
    }

    private static UIElement CreateEpochDivider(string label)
    {
        return new Border
        {
            Background = UiTheme.SpruceSoft,
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(14, 5, 14, 5),
            Margin = new Thickness(0, 10, 0, 14),
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = new TextBlock { Text = label, FontSize = 11.5, Foreground = UiTheme.Lagoon },
        };
    }

    // Keep the recorded failure intact. Older clients conflated CLI discovery and account state.
    private static string? HarnessHistoryHint(string error)
    {
        if (error.Contains("DeepSeek Harness 需要登录，请先在官方客户端登录", StringComparison.OrdinalIgnoreCase))
            return "旧版可能误判了登录状态。若桌面端已登录，可直接重试本轮。";
        if (error.Contains("当前 DeepSeek Harness 入口不支持指定工作区", StringComparison.OrdinalIgnoreCase))
            return "旧版未识别到支持工作区的入口。新版会查找桌面端自带的 CLI，可重试本轮。";
        if (error.Contains("DeepSeek Harness 本地服务返回 HTTP 401", StringComparison.OrdinalIgnoreCase)
            || error.Contains("DeepSeek Harness 本地服务返回 HTTP 403", StringComparison.OrdinalIgnoreCase))
            return "本机服务拒绝了连接。请检查服务授权，账号可能仍处于登录状态。";
        return null;
    }

    private FrameworkElement BuildRunTurnElement(JsonObject run, bool bindLiveStream = false)
    {
        var container = new StackPanel { Margin = new Thickness(0, 0, 0, 16) };
        string runId = run["id"]?.GetValue<string>() ?? "";
        string prompt = run["prompt"]?.GetValue<string>() ?? "";
        string status = run["status"]?.GetValue<string>() ?? "running";
        string mode = run["mode"]?.GetValue<string>() ?? "chat";
        string result = run["result"]?.GetValue<string>() ?? "";
        string error = run["error"]?.GetValue<string>() ?? "";
        string execHost = run["execution_host"]?.GetValue<string>() ?? "";
        string execLabel = run["execution_label"]?.GetValue<string>() ?? "";
        var events = run["events"]?.AsArray() ?? new JsonArray();

        // 1. User Nebula Gradient Bubble (Right-Aligned, with Multimodal Attachments)
        var userBubbleContent = new StackPanel();
        if (run["attachments"] is JsonArray runAtts && runAtts.Count > 0)
        {
            var imgWrap = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
            var docWrap = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
            foreach (var attNode in runAtts.OfType<JsonObject>())
            {
                string attId = attNode["id"]?.GetValue<string>() ?? "";
                string attName = attNode["name"]?.GetValue<string>() ?? "附件";
                string attKind = attNode["kind"]?.GetValue<string>() ?? "text";
                string attSize = attNode["size_label"]?.GetValue<string>() ?? "";
                if (attKind == "image" && !string.IsNullOrEmpty(attId))
                {
                    var imgFrame = new Border
                    {
                        Width = 176,
                        Height = 122,
                        CornerRadius = new CornerRadius(12),
                        Background = new SolidColorBrush(Color.FromArgb(72, 8, 12, 27)),
                        BorderBrush = new SolidColorBrush(Color.FromArgb(115, 255, 255, 255)),
                        BorderThickness = new Thickness(1),
                        Margin = new Thickness(0, 0, 7, 4),
                        VerticalAlignment = VerticalAlignment.Top,
                        Cursor = Cursors.Hand,
                        ToolTip = $"{attName}（点我查看大图）",
                    };
                    if (_attachmentImageCache.TryGetValue(attId, out var cachedBmp))
                    {
                        imgFrame.Background = new ImageBrush(cachedBmp) { Stretch = Stretch.UniformToFill };
                    }
                    else
                    {
                        _ = LoadAttachmentImageToBorderAsync(attId, imgFrame);
                    }
                    imgFrame.MouseLeftButtonUp += async (_, _) =>
                    {
                        var bmp = await LoadAttachmentImageToBorderAsync(attId, imgFrame);
                        if (bmp != null)
                        {
                            _attachmentBytesCache.TryGetValue(attId, out var raw);
                            ShowModalWithDepth(new ImagePreviewDialog(this, attName, attSize, bmp, raw));
                        }
                    };
                    imgWrap.Children.Add(imgFrame);
                }
                else if (attKind == "video" && !string.IsNullOrEmpty(attId))
                {
                    string localPath = attNode["local_path"]?.GetValue<string>() ?? "";
                    var vidChip = new Border
                    {
                        Background = UiTheme.CardSoft,
                        BorderBrush = UiTheme.LineBorder,
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(10),
                        Padding = new Thickness(10, 5, 10, 5),
                        Margin = new Thickness(0, 0, 6, 4),
                        VerticalAlignment = VerticalAlignment.Center,
                        Cursor = Cursors.Hand,
                        ToolTip = $"{attName}（点击播放，支持缩放与拖拽进度条）",
                        Child = new TextBlock
                        {
                            Text = $"{attName}" + (string.IsNullOrEmpty(attSize) ? "" : $" · {attSize}") + "  ▶",
                            FontSize = 11.8,
                            Foreground = UiTheme.InkPrimary,
                            TextTrimming = TextTrimming.CharacterEllipsis,
                            MaxWidth = 300,
                        },
                    };
                    vidChip.MouseLeftButtonUp += async (_, _) =>
                    {
                        try
                        {
                            string playPath = localPath;
                            if (string.IsNullOrEmpty(playPath) || !File.Exists(playPath))
                            {
                                byte[] raw = await Engine.GetBytesAsync($"/api/attachment?id={Uri.EscapeDataString(attId)}&raw=1");
                                string ext = System.IO.Path.GetExtension(attName);
                                if (string.IsNullOrEmpty(ext)) ext = ".mp4";
                                playPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"starbot-vid-{attId}{ext}");
                                await File.WriteAllBytesAsync(playPath, raw);
                            }
                            ShowModalWithDepth(new VideoPreviewDialog(this, attName, attSize, playPath));
                        }
                        catch (Exception ex)
                        {
                            ShowNotice("打开视频失败：" + ex.Message, "warning");
                        }
                    };
                    docWrap.Children.Add(vidChip);
                }
                else
                {
                    var fileChip = new Border
                    {
                        Background = UiTheme.CardWhite,
                        BorderBrush = UiTheme.LineBorder,
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(10),
                        Padding = new Thickness(9, 4, 9, 4),
                        Margin = new Thickness(0, 0, 6, 4),
                        VerticalAlignment = VerticalAlignment.Center,
                        Child = new TextBlock
                        {
                            Text = $"{attName}" + (string.IsNullOrEmpty(attSize) ? "" : $" · {attSize}"),
                            FontSize = 11.8,
                            Foreground = UiTheme.InkPrimary,
                            TextTrimming = TextTrimming.CharacterEllipsis,
                            MaxWidth = 280,
                        },
                    };
                    docWrap.Children.Add(fileChip);
                }
            }
            if (imgWrap.Children.Count > 0) userBubbleContent.Children.Add(imgWrap);
            if (docWrap.Children.Count > 0) userBubbleContent.Children.Add(docWrap);
        }
        userBubbleContent.Children.Add(UiTheme.CreateSelectableTextBox(prompt, UiTheme.InkPrimary, 13.8, 22));

        // 旗舰极简用户指令块（纯中性灰圆角胶囊，深浅双模自动协调）
        var userBlockWrap = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            MaxWidth = 660,
            Margin = new Thickness(80, 2, 0, 14),
        };
        var userBubble = new Border
        {
            Background = UiTheme.SurfaceUserBubble,
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(18),
            Padding = new Thickness(16, 10, 16, 10),
            HorizontalAlignment = HorizontalAlignment.Right,
            Child = userBubbleContent,
        };
        userBlockWrap.Children.Add(userBubble);

        // 极轻悬停显露操作条（默认半隐不抢视觉焦点）
        var userActs = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 4, 2, 0),
            Opacity = 0.82,
        };
        string? onlyMember = (run["deferred_payload"] as JsonObject)?["retry_member"]?.ToString();
        if (!string.IsNullOrEmpty(onlyMember))
            userActs.Children.Add(new TextBlock { Text = "仅重试 · " + FriendlyRoleName(onlyMember), FontSize = 12,
                Foreground = UiTheme.InkSecondary, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
        userActs.Children.Add(CreateCopyActionChip("复制", prompt));
        if (InCurrentContext(run) && (!string.IsNullOrWhiteSpace(prompt) || run["attachments"] is JsonArray { Count: > 0 }))
        {
            var editChip = CreateMicroActionChip("edit", WasInterrupted(run) || status == "failed" ? "恢复到输入框" : "编辑重发",
                "恢复原消息和附件，检查后再发送", () => RestoreTurnDraft(run));
            editChip.Margin = new Thickness(4, 0, 0, 0);
            userActs.Children.Add(editChip);
        }
        userBlockWrap.Children.Add(userActs);
        userBlockWrap.MouseEnter += (_, _) => userActs.Opacity = 1.0;
        userBlockWrap.MouseLeave += (_, _) => userActs.Opacity = 0.82;
        container.Children.Add(userBlockWrap);

        // 2. Waiting-for-PC Starlight Gold Card
        if (status == "waiting_pc")
        {
            string reason = events.OfType<JsonObject>()
                .FirstOrDefault(e => e["phase"]?.GetValue<string>() == "waiting_pc")?["text"]?.GetValue<string>()
                ?? "此任务需要访问电脑本地文件、桌面软件或本机登录账号。";
            var waitCard = new Border
            {
                Background = UiTheme.AmberSoft,
                BorderBrush = UiTheme.AmberBorder,
                BorderThickness = new Thickness(1.2),
                CornerRadius = new CornerRadius(14),
                Padding = new Thickness(16, 12, 16, 12),
                Margin = new Thickness(0, 0, 50, 6),
            };
            var ws = new StackPanel();
            ws.Children.Add(new TextBlock
            {
                Text = "⏳ 等待电脑上线",
                FontSize = 13.5,
                FontWeight = FontWeights.Bold,
                Foreground = UiTheme.AmberText,
            });
            ws.Children.Add(new TextBlock
            {
                Text = reason,
                FontSize = 12.5,
                Foreground = UiTheme.InkPrimary,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 4, 0, 4),
            });
            ws.Children.Add(new TextBlock
            {
                Text = "电脑恢复在线后将按原角色配置自动执行，且同一任务严格只执行一次。",
                FontSize = 11.5,
                Foreground = UiTheme.InkSecondary,
            });
            waitCard.Child = ws;
            container.Children.Add(waitCard);
            return container;
        }

        // 3. Squad Progress Tracker (for Dispatch / Swarm)
        bool isDelegated = mode is "dispatch" or "swarm" || events.OfType<JsonObject>().Any(e => e["phase"]?.GetValue<string>() is "assign" or "work");
        if (isDelegated)
        {
            var tracker = new Border
            {
                Background = UiTheme.CardSoft,
                BorderBrush = UiTheme.LineBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(12, 7, 12, 7),
                Margin = new Thickness(44, 0, 40, 8),
            };
            var trWrap = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
            trWrap.Children.Add(UiTheme.CreateBadge(
                status switch { "running" => "小队协作中", "done" => "小队已完成", "partial" => "部分完成", "failed" => "任务中断", _ => "已停止" },
                UiTheme.TerracottaSoft, UiTheme.Terracotta));
            if (!string.IsNullOrEmpty(execLabel))
            {
                var provBadge = CreateProvenanceBadge(execHost, execLabel);
                provBadge.Margin = new Thickness(8, 0, 0, 0);
                trWrap.Children.Add(provBadge);
            }
            tracker.Child = trWrap;
            container.Children.Add(tracker);

            // Render Specialist Work / Assign Cards
            foreach (var ev in events.OfType<JsonObject>())
            {
                string phase = ev["phase"]?.GetValue<string>() ?? "";
                if (phase is not ("assign" or "work" or "revision" or "verify")) continue;
                string erole = ev["role"]?.GetValue<string>() ?? "lead";
                string etext = ev["text"]?.GetValue<string>() ?? "";
                string rName = FindRole(erole)?["name"]?.GetValue<string>() ?? erole;

                var stepCard = new Border
                {
                    Background = phase == "assign" ? UiTheme.CardSoft : UiTheme.CardWhite,
                    BorderBrush = phase == "assign" ? UiTheme.LineStrong : UiTheme.LineBorder,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(12),
                    Padding = new Thickness(14, 10, 14, 10),
                    Margin = new Thickness(44, 0, 40, 8),
                };
                var sp = new StackPanel();
                var h = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 5) };
                h.Children.Add(new AvatarControl(erole, 22) { Margin = new Thickness(0, 0, 7, 0) });
                h.Children.Add(new TextBlock { Text = rName, FontWeight = FontWeights.Bold, FontSize = 12.5, Foreground = UiTheme.InkPrimary, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
                h.Children.Add(UiTheme.CreateBadge(phase == "assign" ? "派单" : phase == "verify" ? "核验" : "交付", UiTheme.SpruceSoft, UiTheme.Lagoon));
                sp.Children.Add(h);
                string stepPreview = etext.Length > 420 && phase == "work" ? etext[..420] + "…" : etext;
                sp.Children.Add(UiTheme.CreateMarkdownElement(stepPreview, UiTheme.InkPrimary, 13.0));
                stepCard.Child = sp;
                container.Children.Add(stepCard);
            }
        }

        // 4. Multi-Speaker Group Chat Bubbles (Each Member = Separate Avatar + Card + Model Badge!)
        if (mode == "group")
        {
            var groupBubbles = ExtractGroupSpeakerBubbles(run, events, status, result, error);
            string runIdForVerify = run["id"]?.GetValue<string>() ?? "";

            for (int gi = 0; gi < groupBubbles.Count; gi++)
            {
                var gb = groupBubbles[gi];
                string? replyId = gb.IsError ? events.OfType<JsonObject>().LastOrDefault(ev =>
                    ev["phase"]?.ToString() == "member_recovered" && ev["role"]?.ToString() == gb.RoleId)?["text"]?.ToString() : null;
                if (!string.IsNullOrEmpty(replyId))
                {
                    var link = CreateMicroActionChip("check", gb.RoleName + " 已补答，查看回复", "跳转到补答的消息",
                        () => _ = OpenResultAsync(CurrentView, CurrentSession, replyId));
                    link.Margin = new Thickness(43, 0, 0, 8);
                    link.HorizontalAlignment = HorizontalAlignment.Left;
                    container.Children.Add(link);
                    continue;
                }
                var memberRow = new DockPanel { Margin = new Thickness(0, 2, 8, gi == groupBubbles.Count - 1 ? 6 : 16) };
                var memberAv = new AvatarControl(gb.AvatarKey, 34, roleId: gb.RoleId)
                {
                    VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(0, 1, 12, 0),
                };
                DockPanel.SetDock(memberAv, Dock.Left);
                memberRow.Children.Add(memberAv);

                var memberCard = new Border
                {
                    Background = gb.IsError ? UiTheme.CardSoft : Brushes.Transparent,
                    BorderBrush = gb.IsError ? UiTheme.LineBorder : Brushes.Transparent,
                    BorderThickness = gb.IsError ? new Thickness(1) : new Thickness(0),
                    CornerRadius = gb.IsError ? new CornerRadius(10) : new CornerRadius(0),
                    Padding = gb.IsError ? new Thickness(14, 10, 14, 10) : new Thickness(0, 1, 0, 2),
                };
                var memberStack = new StackPanel();

                var memberMeta = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 0, 0, 7) };
                if (gb.IsError)
                {
                    var statusIcon = UiTheme.CreateVectorIcon("alert", UiTheme.AmberText, 13);
                    statusIcon.Margin = new Thickness(0, 0, 6, 0);
                    memberMeta.Children.Add(statusIcon);
                }
                var roleBadge = WasInterrupted(run) && run["usage"]?["roles"] == null ? null : CreateRoleProvenanceBadge(run, gb.RoleId);
                if (roleBadge != null)
                {
                    DockPanel.SetDock(roleBadge, Dock.Right);
                    memberMeta.Children.Add(roleBadge);
                }
                memberMeta.Children.Add(new TextBlock
                {
                    Text = gb.RoleName,
                    FontSize = 13.0,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = UiTheme.InkPrimary,
                    VerticalAlignment = VerticalAlignment.Center,
                });

                bool bindGroupMemberStream = bindLiveStream && status == "running" && run["approval"] == null && gi == groupBubbles.Count - 1 && gb.IsLive;
                if (bindGroupMemberStream)
                {
                    var liveBadge = UiTheme.CreateBadge("✦ 实时输出中", UiTheme.LagoonSoft, UiTheme.Lagoon);
                    liveBadge.Margin = new Thickness(8, 0, 0, 0);
                    liveBadge.Visibility = Visibility.Collapsed;
                    memberMeta.Children.Add(liveBadge);
                    memberStack.Children.Add(memberMeta);

                    var thoughtHost = new StackPanel { Margin = new Thickness(0, 0, 0, 8), Visibility = Visibility.Collapsed };
                    memberStack.Children.Add(thoughtHost);

                    var bodyHost = new StackPanel();
                    var streamTb = UiTheme.CreateSelectableTextBox(
                        "正在组织回复…",
                        UiTheme.InkSecondary,
                        13.8,
                        Math.Round(13.8 * 1.55));
                    bodyHost.Children.Add(streamTb);
                    memberStack.Children.Add(bodyHost);

                    StopActiveTypewriter();
                    AttachLiveThoughtControls(thoughtHost);
                    _streamRunId = runId;
                    _streamMode = "group";
                    _streamGroupRoleId = gb.RoleId;
                    _streamGroupSpokenCount = CountGroupSpokenEvents(events);
                    _streamCardStack = memberStack;
                    _streamBodyHost = bodyHost;
                    _streamTextBlock = streamTb;
                    _streamLiveBadge = liveBadge;
                    _streamTargetText = gb.IsPlaceholder ? "" : gb.Body;
                    _streamShownLen = 0;
                    _streamCharBudget = 0;
                    _streamFinalizing = false;
                    _streamPendingFinalRun = null;
                    string initGroupThought = ExtractGroupRoleLiveThought(run, gb.RoleId);
                    if (!string.IsNullOrEmpty(initGroupThought))
                    {
                        UpdateLiveThoughtPanel(initGroupThought, answerStarted: !string.IsNullOrEmpty(_streamTargetText));
                        if (string.IsNullOrEmpty(_streamTargetText)) streamTb.Visibility = Visibility.Collapsed;
                    }
                    if (!string.IsNullOrEmpty(_streamTargetText))
                    {
                        StartTypewriter();
                    }
                }
                else
                {
                    memberStack.Children.Add(memberMeta);
                    var (mThought, mMs) = ExtractPersistedThought(events, gb.RoleId);
                    bool mLiveThought = false;
                    if (string.IsNullOrWhiteSpace(mThought) && status == "running")
                    {
                        mThought = ExtractGroupRoleLiveThought(run, gb.RoleId);
                        mLiveThought = !string.IsNullOrWhiteSpace(mThought);
                    }
                    if (!string.IsNullOrWhiteSpace(mThought))
                    {
                        var thEl = CreateStarryThinkingBlock(mThought, mMs, expandedByDefault: mLiveThought && gb.IsPlaceholder, isLive: mLiveThought);
                        thEl.Margin = new Thickness(0, 0, 0, 8);
                        memberStack.Children.Add(thEl);
                    }
                    memberStack.Children.Add(UiTheme.CreateMarkdownElement(
                        gb.Body,
                        gb.IsError ? UiTheme.InkSecondary : UiTheme.InkPrimary,
                        13.8));
                }

                if (!string.IsNullOrWhiteSpace(gb.Body) && status != "running")
                {
                    var mActs = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
                    if (!gb.IsError)
                    {
                        mActs.Children.Add(CreateCopyActionChip("复制", gb.Body));
                    }
                    bool canRetry = gb.IsError && status is "partial" or "failed" && InCurrentContext(run)
                        && run["roles"] is JsonArray participants && participants.Any(role => role?.ToString() == gb.RoleId);
                    if (canRetry)
                    {
                        var retry = CreateMicroActionChip("refresh", "只重试这位",
                            $"只让{gb.RoleName}回复，保留其他成员的回答", () => _ = RegenerateRunAsync(run, retryMember: gb.RoleId));
                        mActs.Children.Add(retry);
                    }
                    if (gi == groupBubbles.Count - 1 && InCurrentContext(run) && (onlyMember == null || !canRetry))
                    {
                        var regenBtn = CreateMicroActionChip("refresh", "按原消息重答", "按原消息重新发起本轮群聊", () => _ = RegenerateRunAsync(run));
                        regenBtn.Margin = new Thickness(mActs.Children.Count == 0 ? 0 : 4, 0, 0, 0);
                        mActs.Children.Add(regenBtn);
                    }
                    if (mActs.Children.Count > 0) memberStack.Children.Add(mActs);
                }

                if (gb.NeedsVerify)
                {
                    var verifyBtn = UiTheme.CreatePillButton("打开 Google 账号验证页");
                    verifyBtn.HorizontalAlignment = HorizontalAlignment.Left;
                    verifyBtn.Margin = new Thickness(0, 8, 0, 0);
                    verifyBtn.Click += async (_, _) =>
                    {
                        try { await Engine.PostAsync("/api/desktop", new JsonObject { ["action"] = "google_verify", ["run_id"] = runIdForVerify }); }
                        catch (Exception ex) { ShowNotice(ex.Message); }
                    };
                    memberStack.Children.Add(verifyBtn);
                }

                memberCard.Child = memberStack;
                memberRow.Children.Add(memberCard);
                container.Children.Add(memberRow);
            }

            if (HasDisplayableStepTrace(events))
            {
                var traceEl = CreateStarryStepTrace(events);
                traceEl.Margin = new Thickness(38, 2, 8, 2);
                container.Children.Add(traceEl);
            }
        }
        else
        {
            // 4b. Single Primary Assistant Reply / Summary Card
            string primaryRole = (run["roles"]?.AsArray()?.FirstOrDefault()?.GetValue<string>()) ?? "lead";
            var primaryRoleObj = FindRole(primaryRole);
            string primaryName = primaryRoleObj?["name"]?.GetValue<string>() ?? primaryRole;
            string primaryAvatar = primaryRoleObj?["avatar"]?.GetValue<string>() ?? primaryRole;

            if (!string.IsNullOrEmpty(result) || status == "running" || !string.IsNullOrEmpty(error))
            {
                // 旗舰无框文档流回复（Cursor / Claude Desktop / Linear 风格：告别笨重套娃气泡框）
                var replyRow = new DockPanel { Margin = new Thickness(0, 2, 8, 6) };
                var av = new AvatarControl(primaryAvatar, 36, roleId: primaryRole) { VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 1, 12, 0) };
                DockPanel.SetDock(av, Dock.Left);
                replyRow.Children.Add(av);

                bool isErrCard = !string.IsNullOrEmpty(error);
                var card = new Border
                {
                    Background = isErrCard ? UiTheme.DangerCardBg : Brushes.Transparent,
                    BorderBrush = isErrCard ? UiTheme.DangerCardBorder : Brushes.Transparent,
                    BorderThickness = isErrCard ? new Thickness(1) : new Thickness(0),
                    CornerRadius = isErrCard ? new CornerRadius(10) : new CornerRadius(0),
                    Padding = isErrCard ? new Thickness(14, 11, 14, 11) : new Thickness(0, 1, 0, 4),
                };
                var cardStack = new StackPanel();

                var metaRow = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 0, 0, 8) };
                var provHost = new Border { VerticalAlignment = VerticalAlignment.Center };
                var badge = CreateRoleProvenanceBadge(run, primaryRole);
                if (badge != null) provHost.Child = badge;
                DockPanel.SetDock(provHost, Dock.Right);
                metaRow.Children.Add(provHost);
                metaRow.Children.Add(new TextBlock
                {
                    Text = primaryName,
                    FontSize = 13.0,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = UiTheme.InkPrimary,
                    VerticalAlignment = VerticalAlignment.Center,
                });
                if (isErrCard)
                {
                    var errBadge = new Border
                    {
                        Background = UiTheme.DangerSoft,
                        BorderBrush = UiTheme.DangerCardBorder,
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(8),
                        Padding = new Thickness(7, 1.5, 7, 1.5),
                        Margin = new Thickness(8, 0, 0, 0),
                        VerticalAlignment = VerticalAlignment.Center,
                        Child = UiTheme.CreateIconText("alert", "执行中断", UiTheme.DangerText, UiTheme.DangerText, 10.5, 10.6, FontWeights.SemiBold),
                    };
                    metaRow.Children.Add(errBadge);
                }

                bool hasSpecialCta = events.OfType<JsonObject>().Any(e => e["phase"]?.GetValue<string>() is "group_created" or "verification_required");
                bool isJustSentFastDone = status is "done" or "partial"
                    && !string.IsNullOrEmpty(runId)
                    && runId == _justSentRunId
                    && !string.IsNullOrWhiteSpace(result);
                bool canBindSingleStream = bindLiveStream
                    && !isDelegated
                    && string.IsNullOrEmpty(error)
                    && run["approval"] == null
                    && !hasSpecialCta
                    && ((status == "running" && string.IsNullOrEmpty(result)) || isJustSentFastDone);

                if (canBindSingleStream)
                {
                    if (runId == _justSentRunId) _justSentRunId = null;
                    var liveBadge = UiTheme.CreateBadge("✦ 实时输出中", UiTheme.LagoonSoft, UiTheme.Lagoon);
                    liveBadge.Margin = new Thickness(8, 0, 0, 0);
                    liveBadge.Visibility = Visibility.Collapsed;
                    metaRow.Children.Add(liveBadge);
                    cardStack.Children.Add(metaRow);

                    var thoughtHost = new StackPanel { Margin = new Thickness(0, 0, 0, 10), Visibility = Visibility.Collapsed };
                    cardStack.Children.Add(thoughtHost);

                    var subagentHost = new StackPanel { Margin = new Thickness(0, 0, 0, 4), Visibility = Visibility.Collapsed };
                    cardStack.Children.Add(subagentHost);

                    var bodyHost = new StackPanel();
                    var streamTb = UiTheme.CreateSelectableTextBox(
                        "正在思考…",
                        UiTheme.InkSecondary,
                        13.8,
                        Math.Round(13.8 * 1.58));
                    bodyHost.Children.Add(streamTb);
                    cardStack.Children.Add(bodyHost);

                    StopActiveTypewriter();
                    AttachLiveThoughtControls(thoughtHost);
                    _streamSubagentHost = subagentHost;
                    _streamSubagentLastSig = "";
                    var initSubSnap = ExtractLiveSubagentSnapshot(run);
                    if (initSubSnap != null) UpdateLiveSubagentHost(subagentHost, initSubSnap);
                    _streamRunId = runId;
                    _streamMode = "single";
                    _streamPrimaryRoleId = primaryRole;
                    _streamCardStack = cardStack;
                    _streamBodyHost = bodyHost;
                    _streamTextBlock = streamTb;
                    _streamLiveBadge = liveBadge;
                    _streamProvenanceHost = provHost;
                    _streamShownLen = 0;
                    _streamCharBudget = 0;
                    if (isJustSentFastDone)
                    {
                        _streamTargetText = result;
                        _streamFinalizing = true;
                        _streamPendingFinalRun = run;
                        var (fastTh, fastMs) = ExtractPersistedThought(events, primaryRole);
                        if (!string.IsNullOrWhiteSpace(fastTh))
                        {
                            thoughtHost.Children.Clear();
                            thoughtHost.Children.Add(CreateStarryThinkingBlock(fastTh, fastMs, expandedByDefault: false, isLive: false));
                            thoughtHost.Visibility = Visibility.Visible;
                            _streamLastThought = fastTh;
                            _streamThoughtAutoCollapsed = true;
                        }
                    }
                    else
                    {
                        _streamTargetText = ExtractSingleLiveText(run);
                        _streamFinalizing = false;
                        _streamPendingFinalRun = null;
                        string initThought = ExtractSingleLiveThought(run);
                        if (!string.IsNullOrEmpty(initThought))
                        {
                            UpdateLiveThoughtPanel(initThought, answerStarted: !string.IsNullOrEmpty(_streamTargetText));
                            if (string.IsNullOrEmpty(_streamTargetText)) streamTb.Visibility = Visibility.Collapsed;
                        }
                    }
                    if (!string.IsNullOrEmpty(_streamTargetText))
                    {
                        StartTypewriter();
                    }
                }
                else
                {
                    cardStack.Children.Add(metaRow);

                    // 非绑定流式（历史记录 / 派单总结 / 异常 / 审批中）直接渲染完整 Markdown
                    string bodyText = !string.IsNullOrEmpty(error) ? error : result;
                    bool isLiveStreaming = false;
                    string liveThoughtNow = status == "running" ? ExtractSingleLiveThought(run) : "";
                    if (status == "running" && string.IsNullOrEmpty(bodyText))
                    {
                        string liveTxt = ExtractSingleLiveText(run);
                        if (!string.IsNullOrWhiteSpace(liveTxt))
                        {
                            bodyText = liveTxt;
                            isLiveStreaming = true;
                        }
                        else if (string.IsNullOrWhiteSpace(liveThoughtNow))
                        {
                            bodyText = "正在思考…";
                        }
                    }
                    if (isLiveStreaming)
                    {
                        var liveBadge = UiTheme.CreateBadge("✦ 实时输出中", UiTheme.LagoonSoft, UiTheme.Lagoon);
                        liveBadge.Margin = new Thickness(8, 0, 0, 0);
                        metaRow.Children.Add(liveBadge);
                    }

                    // 优先展示「深度思考」块（思考中自动展开，完成后默认折叠），紧贴在执行链路与正文上方
                    var (persistedTh, persistedThMs) = ExtractPersistedThought(events, primaryRole);
                    if (string.IsNullOrWhiteSpace(persistedTh))
                    {
                        (persistedTh, persistedThMs) = ExtractPersistedThought(events, null);
                    }
                    bool showingLiveThought = string.IsNullOrWhiteSpace(persistedTh) && !string.IsNullOrWhiteSpace(liveThoughtNow);
                    string displayThought = showingLiveThought ? liveThoughtNow : persistedTh;
                    if (!string.IsNullOrWhiteSpace(displayThought))
                    {
                        var thEl = CreateStarryThinkingBlock(
                            displayThought,
                            persistedThMs,
                            expandedByDefault: showingLiveThought && string.IsNullOrWhiteSpace(bodyText),
                            isLive: showingLiveThought && string.IsNullOrWhiteSpace(bodyText));
                        thEl.Margin = new Thickness(0, 0, 0, 8);
                        cardStack.Children.Add(thEl);
                    }

                    // 将子智能体并行汇总卡片与执行计划清单放在正文上方，结构清晰直观
                    AppendStructuredCards(cardStack, events);

                    // 将可折叠执行链路前置在正文上方（对齐 Cursor / Claude / Antigravity 思考与工具调用轨）
                    if (HasDisplayableStepTrace(events))
                    {
                        var traceEl = CreateStarryStepTrace(events);
                        traceEl.Margin = new Thickness(0, 0, 0, 10);
                        cardStack.Children.Add(traceEl);
                    }

                    if (!string.IsNullOrWhiteSpace(bodyText))
                    {
                        cardStack.Children.Add(UiTheme.CreateMarkdownElement(
                            isLiveStreaming ? bodyText + " ▍" : bodyText,
                            !string.IsNullOrEmpty(error) ? UiTheme.DangerText : UiTheme.InkPrimary,
                            13.8));
                    }

                    // 内嵌展示本轮生成的图片与浏览器截图产物（支持点击放大预览与另存为）
                    var artGallery = BuildArtifactGallery(runId, run["artifacts"]?.AsArray());
                    if (artGallery != null) cardStack.Children.Add(artGallery);

                    // Action CTAs: 报错卡片默认常显救援按钮（无需悬停才出现），正常回复悬停轻柔浮现
                    var ctaRow = new WrapPanel { Margin = new Thickness(0, 10, 0, 0), Opacity = isErrCard ? 1.0 : 0.0 };
                    if (!isErrCard)
                    {
                        replyRow.MouseEnter += (_, _) => UiMotion.AnimateOpacity(ctaRow, 1.0, 140);
                        replyRow.MouseLeave += (_, _) => UiMotion.AnimateOpacity(ctaRow, 0.0, 180);
                    }
                    bool isRuntimeAbortOrTimeout = isErrCard && (
                        error.Contains("超时", StringComparison.OrdinalIgnoreCase)
                        || error.Contains("提前退出", StringComparison.OrdinalIgnoreCase)
                        || error.Contains("主动停止", StringComparison.OrdinalIgnoreCase)
                        || error.Contains("手动停止", StringComparison.OrdinalIgnoreCase)
                        || error.Contains("已安全中止", StringComparison.OrdinalIgnoreCase)
                        || error.Contains("未完成该回合", StringComparison.OrdinalIgnoreCase)
                        || error.Contains("电脑操控", StringComparison.OrdinalIgnoreCase)
                        || error.Contains("拒绝", StringComparison.OrdinalIgnoreCase)
                        || error.Contains("429", StringComparison.OrdinalIgnoreCase)
                        || error.Contains("502", StringComparison.OrdinalIgnoreCase)
                        || error.Contains("503", StringComparison.OrdinalIgnoreCase));
                    bool isHarnessError = isErrCard && (
                        error.Contains("DeepSeek Harness", StringComparison.OrdinalIgnoreCase)
                        || error.Contains("DSH_HEADLESS_CLI", StringComparison.OrdinalIgnoreCase)
                        || error.Contains("DSH_CLI", StringComparison.OrdinalIgnoreCase)
                        || error.Contains("DSH_AGENT_", StringComparison.OrdinalIgnoreCase));
                    bool isMissingEngineErr = isErrCard && !isHarnessError && !isRuntimeAbortOrTimeout && (
                        error.Contains("找不到", StringComparison.OrdinalIgnoreCase)
                        || error.Contains("未安装", StringComparison.OrdinalIgnoreCase)
                        || error.Contains("无法启动", StringComparison.OrdinalIgnoreCase)
                        || error.Contains("需要登录", StringComparison.OrdinalIgnoreCase)
                        || error.Contains("API Key", StringComparison.OrdinalIgnoreCase)
                        || error.Contains("密钥", StringComparison.OrdinalIgnoreCase)
                        || error.Contains("未配置", StringComparison.OrdinalIgnoreCase)
                        || error.Contains("401", StringComparison.OrdinalIgnoreCase)
                        || error.Contains("Unauthorized", StringComparison.OrdinalIgnoreCase));
                    string? connectionHint = isHarnessError ? HarnessHistoryHint(error)
                        : isMissingEngineErr ? "请检查这位助手的模型和登录状态。保存后可选择重新发送。" : null;
                    if (connectionHint != null)
                    {
                        cardStack.Children.Add(new TextBlock
                        {
                            Text = connectionHint,
                            FontSize = 11.8,
                            Foreground = UiTheme.InkSecondary,
                            TextWrapping = TextWrapping.Wrap,
                            Margin = new Thickness(0, 8, 0, 2),
                        });
                    }
                    if (isMissingEngineErr)
                    {
                        var setupBrainBtn = UiTheme.CreatePillButton("检查模型连接", primary: true);
                        setupBrainBtn.Padding = new Thickness(13, 5.5, 13, 5.5);
                        setupBrainBtn.FontSize = 12;
                        setupBrainBtn.Margin = new Thickness(0, 0, 8, 0);
                        var capErrRun = run;
                        setupBrainBtn.Click += (_, _) => OpenOnboardingWizard(initialStep: 1, retryRun: capErrRun);
                        ctaRow.Children.Add(setupBrainBtn);
                    }
                    else if (isErrCard && !isHarnessError && error.Contains("超时", StringComparison.OrdinalIgnoreCase))
                    {
                        cardStack.Children.Add(new TextBlock
                        {
                            Text = "提示：本次任务耗时较长或单步生成内容过大导致等待中断，上方的思考与工具记录已保留；点下方「重试本轮」即可继续，或将超大任务拆成两步执行更稳。",
                            FontSize = 11.8,
                            Foreground = UiTheme.InkSecondary,
                            TextWrapping = TextWrapping.Wrap,
                            Margin = new Thickness(0, 8, 0, 2),
                        });
                    }
                    if (status != "running" && string.IsNullOrEmpty(error) && !string.IsNullOrWhiteSpace(bodyText))
                    {
                        var copyReplyChip = CreateCopyActionChip("复制回复", bodyText);
                        copyReplyChip.Margin = new Thickness(0, 0, 4, 0);
                        ctaRow.Children.Add(copyReplyChip);
                    }
                    if (status != "running" && CurrentView != "machine" && !string.IsNullOrWhiteSpace(prompt))
                    {
                        if (isErrCard && !isHarnessError && error.Contains("电脑操控") && !_computerUseEnabled)
                        {
                            var permissions = UiTheme.CreatePillButton("打开对话与工具设置");
                            permissions.Margin = new Thickness(0, 0, 6, 0);
                            permissions.Click += (_, _) => OpenUnifiedSettings("chat");
                            ctaRow.Children.Add(permissions);
                        }
                        string execLbl = run["execution_label"]?.GetValue<string>() ?? "";
                        if (string.IsNullOrEmpty(error) && execLbl.Contains("极速直出"))
                        {
                            var escChip = CreateMicroActionChip("sparkles", "用旗舰重答", "本次由极速分流 dsv4.1 直出；点此用原配旗舰大脑重新深度作答", () => _ = RegenerateRunAsync(run, forceFlagship: true));
                            escChip.Margin = new Thickness(0, 0, 6, 0);
                            ctaRow.Children.Add(escChip);
                        }
                        var regenChip = CreateMicroActionChip("refresh", string.IsNullOrEmpty(error) ? "重新回答" : "重试本轮", "用相同问题和上下文再试一次", () => _ = RegenerateRunAsync(run));
                        regenChip.Margin = new Thickness(0, 0, 6, 0);
                        ctaRow.Children.Add(regenChip);
                    }
                    if (isDelegated && status is "done" or "partial")
                    {
                        var viewDocBtn = UiTheme.CreatePillButton("查看交付成稿 →", lagoon: true);
                        viewDocBtn.Margin = new Thickness(0, 0, 8, 0);
                        viewDocBtn.Click += (_, _) =>
                        {
                            _detailRun = run;
                            _drawerShowResult = true;
                            SetDrawer("details");
                        };
                        ctaRow.Children.Add(viewDocBtn);
                    }

                    var grpCreated = events.OfType<JsonObject>().FirstOrDefault(e => e["phase"]?.GetValue<string>() == "group_created");
                    if (grpCreated != null)
                    {
                        try
                        {
                            var gSpec = JsonNode.Parse(grpCreated["text"]?.GetValue<string>() ?? "{}")?.AsObject();
                            string? gid = gSpec?["id"]?.GetValue<string>();
                            string gTitle = gSpec?["name"]?.GetValue<string>() ?? "新群聊";
                            if (!string.IsNullOrEmpty(gid))
                            {
                                var enterBtn = UiTheme.CreatePillButton($"进入「{gTitle}」群聊 →", primary: true);
                                enterBtn.Click += async (_, _) =>
                                {
                                    await RefreshSidebarAsync();
                                    await OpenConversationAsync("group:" + gid);
                                };
                                ctaRow.Children.Add(enterBtn);
                            }
                        }
                        catch { }
                    }

                    bool needsVerify = events.OfType<JsonObject>().Any(e => e["phase"]?.GetValue<string>() == "verification_required");
                    if (needsVerify)
                    {
                        string rid = run["id"]?.GetValue<string>() ?? "";
                        var verifyBtn = UiTheme.CreatePillButton("打开 Google 账号验证页");
                        verifyBtn.Click += async (_, _) =>
                        {
                            try { await Engine.PostAsync("/api/desktop", new JsonObject { ["action"] = "google_verify", ["run_id"] = rid }); }
                            catch (Exception ex) { ShowNotice(ex.Message); }
                        };
                        ctaRow.Children.Add(verifyBtn);
                    }

                    if (ctaRow.Children.Count > 0) cardStack.Children.Add(ctaRow);
                }

                card.Child = cardStack;
                replyRow.Children.Add(card);
                container.Children.Add(replyRow);

                // 回合极细底部分隔线，让多轮 Agent 对话具备精致文档节奏（深/浅双模自适应发丝线）
                container.Children.Add(new Border
                {
                    Height = 1,
                    Background = UiTheme.LineBorder,
                    Opacity = 0.55,
                    Margin = new Thickness(38, 12, 8, 2),
                });
            }
        }

        // 5. Inline Native Approval Card (if awaiting local tool or Computer Use approval!)
        if (run["approval"] is JsonObject approval)
        {
            string appId = approval["id"]?.GetValue<string>() ?? "";
            string label = approval["label"]?.GetValue<string>() ?? "本机操作申请";
            string target = approval["target"]?.GetValue<string>() ?? "";
            string preview = approval["preview"]?.GetValue<string>() ?? approval["detail"]?.GetValue<string>() ?? "";

            var appCard = new Border
            {
                Background = UiTheme.CardSoft,
                BorderBrush = UiTheme.LineStrong,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(16, 12, 16, 12),
                Margin = new Thickness(44, 6, 36, 4),
            };
            var ast = new StackPanel();
            var appHead = UiTheme.CreateStatusDotLabel($"待你批准电脑操作：{label}", UiTheme.AmberText, UiTheme.InkPrimary, 13.2);
            ast.Children.Add(appHead);
            if (!string.IsNullOrEmpty(target))
            {
                ast.Children.Add(new TextBlock { Text = $"目标：{target}", FontSize = 12, Foreground = UiTheme.InkPrimary, Margin = new Thickness(0, 4, 0, 4) });
            }
            if (!string.IsNullOrEmpty(preview))
            {
                ast.Children.Add(new Border
                {
                    Background = UiTheme.InputBg,
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(10, 6, 10, 6),
                    Margin = new Thickness(0, 2, 0, 8),
                    Child = new TextBlock { Text = preview, FontFamily = UiTheme.MonoFont, FontSize = 11.5, Foreground = UiTheme.InkSecondary, TextWrapping = TextWrapping.Wrap },
                });
            }
            var abtns = new WrapPanel
            {
                HorizontalAlignment = HorizontalAlignment.Right,
                IsEnabled = !_pendingApprovals.ContainsKey((runId, appId))
            };
            if (!abtns.IsEnabled) _pendingApprovals[(runId, appId)] = abtns;
            async Task DecideAsync(bool allow, bool approveAll = false)
            {
                if (!abtns.IsEnabled || !_pendingApprovals.TryAdd((runId, appId), abtns)) return;
                abtns.IsEnabled = false;
                try
                {
                    await Engine.PostAsync("/api/approval", new JsonObject
                    {
                        ["run"] = runId, ["id"] = appId, ["allow"] = allow, ["approve_all"] = approveAll,
                    });
                    await PollLiveUpdatesAsync();
                }
                catch (Exception ex)
                {
                    // A live update can replace the card while the decision is in flight.
                    if (_pendingApprovals.TryGetValue((runId, appId), out var current))
                        current.IsEnabled = true;
                    ShowNotice(ex.Message, "error");
                }
                finally
                {
                    _pendingApprovals.Remove((runId, appId));
                }
            }
            var denyB = UiTheme.CreatePillButton("拒绝");
            denyB.Margin = new Thickness(0, 0, 8, 0);
            denyB.Click += async (_, _) => await DecideAsync(false);
            var allowAllB = UiTheme.CreatePillButton("⚡ 本次任务全部放行", lagoon: true);
            allowAllB.Margin = new Thickness(0, 0, 8, 0);
            allowAllB.ToolTip = "批准本次操作，且本轮后续步骤自动放行（随时可点右下角「⏹ 停止」中止）";
            allowAllB.Click += async (_, _) => await DecideAsync(true, true);
            var allowB = UiTheme.CreatePillButton("批准一次", primary: true);
            allowB.Click += async (_, _) => await DecideAsync(true);
            abtns.Children.Add(denyB);
            abtns.Children.Add(allowAllB);
            abtns.Children.Add(allowB);
            ast.Children.Add(abtns);
            appCard.Child = ast;
            container.Children.Add(appCard);
        }

        return container;
    }

    private sealed record GroupSpeakerBubble(
        string RoleId,
        string RoleName,
        string AvatarKey,
        string Body,
        bool IsError,
        bool NeedsVerify,
        bool IsLive = false,
        bool IsPlaceholder = false);

    private List<GroupSpeakerBubble> ExtractGroupSpeakerBubbles(
        JsonObject run,
        JsonArray events,
        string status,
        string result,
        string error)
    {
        var bubbles = new List<GroupSpeakerBubble>();
        var runRoles = new List<string>();
        if (run["roles"] is JsonArray ra)
        {
            foreach (var r in ra)
            {
                string? s = r?.GetValue<string>();
                if (!string.IsNullOrWhiteSpace(s)) runRoles.Add(s);
            }
        }

        var hasGroupReply = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var verifyRoles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var ev in events.OfType<JsonObject>())
        {
            string ep = ev["phase"]?.GetValue<string>() ?? "";
            string er = ev["role"]?.GetValue<string>() ?? "";
            if (ep == "group" && !string.IsNullOrWhiteSpace(ev["text"]?.GetValue<string>()))
                hasGroupReply.Add(er);
            else if (ep == "verification_required" && !string.IsNullOrWhiteSpace(er))
                verifyRoles.Add(er);
        }

        var spokenRoles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var ev in events.OfType<JsonObject>())
        {
            string ep = ev["phase"]?.GetValue<string>() ?? "";
            string er = ev["role"]?.GetValue<string>() ?? "";
            string et = (ev["text"]?.GetValue<string>() ?? "").Trim();
            if (string.IsNullOrEmpty(er) || er == "user" || string.IsNullOrEmpty(et)) continue;

            if (ep == "group")
            {
                var rObj = FindRole(er);
                string rName = rObj?["name"]?.GetValue<string>() ?? er;
                string avKey = rObj?["avatar"]?.GetValue<string>() ?? er;
                bubbles.Add(new GroupSpeakerBubble(er, rName, avKey, et, false, verifyRoles.Contains(er)));
                spokenRoles.Add(er);
            }
            else if (ep is "error" or "verification_required" or "verification_skipped" && !hasGroupReply.Contains(er) && !spokenRoles.Contains(er))
            {
                var rObj = FindRole(er);
                string rName = rObj?["name"]?.GetValue<string>() ?? er;
                string avKey = rObj?["avatar"]?.GetValue<string>() ?? er;
                bubbles.Add(new GroupSpeakerBubble(er, rName, avKey, et, true, ep == "verification_required" || verifyRoles.Contains(er)));
                spokenRoles.Add(er);
            }
        }

        // Fallback: split legacy "## 成员名\n\n正文" combined result if group events were absent
        if (bubbles.Count == 0 && !string.IsNullOrWhiteSpace(result))
        {
            string normalized = result.Replace("\r\n", "\n").Trim();
            if (normalized.StartsWith("## "))
            {
                var parts = System.Text.RegularExpressions.Regex.Split(normalized, @"(?:^|\n\n)##\s+");
                int idx = 0;
                foreach (string chunk in parts)
                {
                    if (string.IsNullOrWhiteSpace(chunk)) continue;
                    int nl = chunk.IndexOf('\n');
                    string heading = (nl >= 0 ? chunk[..nl] : chunk).Trim();
                    string body = (nl >= 0 ? chunk[(nl + 1)..] : "").Trim();
                    if (string.IsNullOrEmpty(body)) continue;

                    JsonObject? matchedRole = _roles.OfType<JsonObject>().FirstOrDefault(r =>
                        string.Equals(r["name"]?.GetValue<string>(), heading, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(r["id"]?.GetValue<string>(), heading, StringComparison.OrdinalIgnoreCase));

                    string rid = matchedRole?["id"]?.GetValue<string>()
                        ?? (idx < runRoles.Count ? runRoles[idx] : "lead");
                    matchedRole ??= FindRole(rid);
                    string rName = matchedRole?["name"]?.GetValue<string>() ?? heading;
                    string avKey = matchedRole?["avatar"]?.GetValue<string>() ?? rid;
                    bubbles.Add(new GroupSpeakerBubble(rid, rName, avKey, body, false, verifyRoles.Contains(rid)));
                    spokenRoles.Add(rid);
                    idx++;
                }
            }
            else
            {
                string rid = runRoles.FirstOrDefault() ?? "lead";
                var rObj = FindRole(rid);
                bubbles.Add(new GroupSpeakerBubble(
                    rid,
                    rObj?["name"]?.GetValue<string>() ?? rid,
                    rObj?["avatar"]?.GetValue<string>() ?? rid,
                    normalized,
                    false,
                    verifyRoles.Contains(rid)));
                spokenRoles.Add(rid);
            }
        }

        if (status is "partial" or "failed" && WasInterrupted(run))
        {
            foreach (string id in runRoles.Where(id => !spokenRoles.Contains(id)))
                bubbles.Add(new GroupSpeakerBubble(id, FriendlyRoleName(id), FindRole(id)?["avatar"]?.ToString() ?? id,
                    "任务中断，未收到完整回复。重试前请核对已执行的操作。", true, false));
        }

        // Live streaming bubbles per speaking member while running
        if (status == "running")
        {
            bool addedLive = false;
            if (run["live"] is JsonArray liveArr && liveArr.Count > 0)
            {
                var liveByRole = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
                foreach (var li in liveArr.OfType<JsonObject>())
                {
                    string lk = li["kind"]?.GetValue<string>() ?? "reply";
                    if (lk is "command" or "thought") continue;
                    string lr = li["role"]?.GetValue<string>() ?? "";
                    string lt = li["text"]?.GetValue<string>() ?? "";
                    if (string.IsNullOrEmpty(lr) || spokenRoles.Contains(lr) || string.IsNullOrEmpty(lt)) continue;
                    if (!liveByRole.TryGetValue(lr, out var list))
                    {
                        list = new List<string>();
                        liveByRole[lr] = list;
                    }
                    list.Add(lt);
                }
                foreach (var kv in liveByRole)
                {
                    var rObj = FindRole(kv.Key);
                    bubbles.Add(new GroupSpeakerBubble(
                        kv.Key,
                        rObj?["name"]?.GetValue<string>() ?? kv.Key,
                        rObj?["avatar"]?.GetValue<string>() ?? kv.Key,
                        string.Join("", kv.Value),
                        false,
                        false,
                        IsLive: true,
                        IsPlaceholder: false));
                    spokenRoles.Add(kv.Key);
                    addedLive = true;
                }
            }

            if (!addedLive)
            {
                string? nextRole = events.OfType<JsonObject>()
                    .LastOrDefault(e => e["phase"]?.GetValue<string>() == "active")?["role"]?.GetValue<string>();
                if (string.IsNullOrEmpty(nextRole) || spokenRoles.Contains(nextRole))
                    nextRole = runRoles.FirstOrDefault(r => !spokenRoles.Contains(r));
                if (!string.IsNullOrEmpty(nextRole))
                {
                    var rObj = FindRole(nextRole);
                    bubbles.Add(new GroupSpeakerBubble(
                        nextRole,
                        rObj?["name"]?.GetValue<string>() ?? nextRole,
                        rObj?["avatar"]?.GetValue<string>() ?? nextRole,
                        "正在组织回复…",
                        false,
                        false,
                        IsLive: true,
                        IsPlaceholder: true));
                }
            }
        }

        if (status is "failed" or "partial" && !WasInterrupted(run) && runRoles.Count > 1)
        {
            foreach (string id in runRoles.Where(id => !spokenRoles.Contains(id)))
                bubbles.Add(new GroupSpeakerBubble(id, FriendlyRoleName(id), FindRole(id)?["avatar"]?.ToString() ?? id,
                    string.IsNullOrEmpty(error) ? "未收到这位成员的回复。" : error, true, verifyRoles.Contains(id)));
        }

        if (bubbles.Count == 0 && !string.IsNullOrEmpty(error))
        {
            string rid = runRoles.FirstOrDefault() ?? "lead";
            var rObj = FindRole(rid);
            bubbles.Add(new GroupSpeakerBubble(
                rid,
                rObj?["name"]?.GetValue<string>() ?? rid,
                rObj?["avatar"]?.GetValue<string>() ?? rid,
                error,
                true,
                verifyRoles.Count > 0));
        }

        return bubbles;
    }

    private Border? CreateRoleProvenanceBadge(JsonObject run, string roleId)
    {
        string execHost = run["execution_host"]?.GetValue<string>() ?? "";
        string originHost = run["origin_host"]?.GetValue<string>() ?? "";
        string execLabel = run["execution_label"]?.GetValue<string>() ?? "";
        string host = !string.IsNullOrEmpty(execHost) ? execHost : (originHost == "server" ? "server" : "desktop");
        string hostTitle = host == "server" ? "云端服务器" : "本机电脑";

        string modelName = "";
        if (!string.IsNullOrEmpty(roleId) && run["usage"]?["roles"] is JsonNode usageRoles)
        {
            if (usageRoles is JsonObject roleObj && roleObj[roleId] is JsonObject rm)
            {
                modelName = rm["model"]?.GetValue<string>() ?? "";
            }
            else if (usageRoles is JsonArray roleArr)
            {
                foreach (var item in roleArr.OfType<JsonObject>())
                {
                    if (item["role"]?.GetValue<string>() == roleId)
                    {
                        modelName = item["model"]?.GetValue<string>() ?? "";
                        if (!string.IsNullOrEmpty(modelName)) break;
                    }
                }
            }
        }

        if (string.IsNullOrEmpty(modelName) && !string.IsNullOrEmpty(roleId) && run["events"] is JsonArray evs)
        {
            for (int i = evs.Count - 1; i >= 0; i--)
            {
                if (evs[i] is not JsonObject ev) continue;
                if (ev["phase"]?.GetValue<string>() == "active" && ev["role"]?.GetValue<string>() == roleId)
                {
                    string raw = ev["text"]?.GetValue<string>() ?? "";
                    var segs = raw.Split(" · ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    var picked = new List<string>();
                    for (int j = 1; j < segs.Length; j++)
                    {
                        string p = segs[j];
                        if (p is "本机电脑" or "云端服务器" or "low" or "medium" or "high" or "默认思考级别") continue;
                        picked.Add(p);
                    }
                    if (picked.Count > 0)
                    {
                        modelName = picked[^1];
                        break;
                    }
                }
            }
        }

        if (string.IsNullOrEmpty(modelName) && !string.IsNullOrEmpty(execLabel) && !WasInterrupted(run))
        {
            modelName = execLabel
                .Replace("本机电脑 · ", "")
                .Replace("云端服务器 · ", "")
                .Replace("本机电脑", "")
                .Replace("云端服务器", "")
                .Trim(' ', '·');
        }

        string label = string.IsNullOrEmpty(modelName) ? hostTitle : $"{hostTitle} · {modelName}";
        return CreateProvenanceBadge(host, label);
    }

    private FrameworkElement CreateStarryStepTrace(JsonArray events)
    {
        var wrap = new StackPanel();
        var logBorder = new Border
        {
            Background = Brushes.Transparent,
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1.5, 0, 0, 0),
            Padding = new Thickness(12, 4, 4, 6),
            Margin = new Thickness(3, 6, 0, 4),
            Visibility = Visibility.Collapsed,
        };
        var logStack = new StackPanel();
        int count = 0;
        foreach (var ev in events.OfType<JsonObject>())
        {
            string er = ev["role"]?.GetValue<string>() ?? "";
            string ep = ev["phase"]?.GetValue<string>() ?? "";
            string et = ev["text"]?.GetValue<string>() ?? "";
            if (ep is "thought" or "subagent_summary" or "todo_plan" or "image_generated" or "member_recovered") continue;
            if (er == "user" && ep is not ("tool_approved" or "tool_denied")) continue;
            count++;

            (string tagLabel, Brush dotBrush, Brush tagBg, Brush tagFg) = ep switch
            {
                "active" => ("启动大脑", UiTheme.Spruce, UiTheme.SpruceSoft, UiTheme.Spruce),
                "native_tool" or "tool_call" => ("调用工具", UiTheme.Lagoon, UiTheme.LagoonSoft, UiTheme.Lagoon),
                "cloud_pc_activity" => ("云电脑", UiTheme.Emerald, UiTheme.EmeraldSoft, UiTheme.Emerald),
                "subagent_batch" => ("并发派发", UiTheme.Terracotta, UiTheme.TerracottaSoft, UiTheme.Terracotta),
                "subagent_done" => ("子代理完成", UiTheme.Lagoon, UiTheme.LagoonSoft, UiTheme.Lagoon),
                "subagent_error" => ("子代理失败", UiTheme.DangerText, UiTheme.DangerSoft, UiTheme.DangerText),
                "skill_active" => ("技能 SOP", UiTheme.Terracotta, UiTheme.TerracottaSoft, UiTheme.Terracotta),
                "context_ref" => ("上下文引用", UiTheme.Lagoon, UiTheme.LagoonSoft, UiTheme.Lagoon),
                "file_diff" => ("文件改动", UiTheme.AmberText, UiTheme.AmberSoft, UiTheme.AmberText),
                "tool_request" => ("申请批准", UiTheme.AmberText, UiTheme.AmberSoft, UiTheme.AmberText),
                "tool_approved" => ("已批准", UiTheme.Lagoon, UiTheme.LagoonSoft, UiTheme.Lagoon),
                "tool_denied" => ("已拒绝", UiTheme.DangerText, UiTheme.DangerSoft, UiTheme.DangerText),
                "tool_running" => ("执行中", UiTheme.Spruce, UiTheme.SpruceSoft, UiTheme.Spruce),
                "tool_result" => ("工具返回", UiTheme.Terracotta, UiTheme.TerracottaSoft, UiTheme.Terracotta),
                "approval" => ("等待批准", UiTheme.AmberText, UiTheme.AmberSoft, UiTheme.AmberText),
                "error" or "tool_error" => ("执行中断", UiTheme.DangerText, UiTheme.DangerSoft, UiTheme.DangerText),
                "verification_required" => ("需要验证", UiTheme.AmberText, UiTheme.AmberSoft, UiTheme.AmberText),
                _ => ("过程记录", UiTheme.InkMuted, UiTheme.CardSoft, UiTheme.InkSecondary),
            };

            string cleanText = et.Replace("conversation · ", "").Trim();
            if (ep == "cloud_pc_activity" && cleanText.StartsWith("{"))
            {
                try
                {
                    var cobj = JsonNode.Parse(cleanText)?.AsObject();
                    string sum = cobj?["summary"]?.GetValue<string>()?.Trim() ?? "";
                    string art = cobj?["artifact"]?.GetValue<string>()?.Trim() ?? "";
                    cleanText = string.IsNullOrEmpty(sum) ? "正在云电脑执行操作" : (string.IsNullOrEmpty(art) ? sum : $"{sum}（已保存画面 {art}）");
                }
                catch { }
            }
            if (ep == "file_diff" && cleanText.StartsWith("{"))
            {
                try
                {
                    var dobj = JsonNode.Parse(cleanText)?.AsObject();
                    string rel = dobj?["rel_path"]?.GetValue<string>() ?? "文件";
                    int addN = dobj?["added"]?.GetValue<int>() ?? 0;
                    int delN = dobj?["removed"]?.GetValue<int>() ?? 0;
                    string cpid = dobj?["checkpoint_id"]?.GetValue<string>() ?? "";
                    cleanText = $"{rel}（+{addN} / -{delN} 行 · 检查点 {cpid}，可在左侧「变更」中查看高亮 Diff 或一键回滚）";
                }
                catch { }
            }
            if (ep == "tool_request" && cleanText.StartsWith("{"))
            {
                try
                {
                    var obj = JsonNode.Parse(cleanText)?.AsObject();
                    string lbl = obj?["label"]?.GetValue<string>()?.Trim() ?? "本机工具操作";
                    string tgt = (obj?["target"]?.GetValue<string>() ?? obj?["detail"]?.GetValue<string>() ?? "")
                        .Replace("\r", " ").Replace("\n", " ").Trim();
                    cleanText = string.IsNullOrEmpty(tgt) ? lbl : $"{lbl} · {tgt}";
                }
                catch { }
            }
            if (cleanText.Length > 140) cleanText = cleanText[..140] + "…";

            var rowDock = new DockPanel { Margin = new Thickness(0, 2.5, 0, 2.5), LastChildFill = true };
            var dot = new Ellipse
            {
                Width = 6,
                Height = 6,
                Fill = dotBrush,
                Margin = new Thickness(0, 6, 7, 0),
                VerticalAlignment = VerticalAlignment.Top,
            };
            DockPanel.SetDock(dot, Dock.Left);
            rowDock.Children.Add(dot);

            var phaseChip = new Border
            {
                Background = tagBg,
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(6, 1, 6, 1),
                Margin = new Thickness(0, 1, 8, 0),
                VerticalAlignment = VerticalAlignment.Top,
                Child = new TextBlock { Text = tagLabel, FontSize = 10.4, FontWeight = FontWeights.Medium, Foreground = tagFg },
            };
            DockPanel.SetDock(phaseChip, Dock.Left);
            rowDock.Children.Add(phaseChip);

            if (ep == "file_diff")
            {
                var openDiffBtn = UiTheme.CreatePillButton("↩ Diff / 撤销", lagoon: true);
                openDiffBtn.Padding = new Thickness(7, 1, 7, 1);
                openDiffBtn.FontSize = 10.2;
                openDiffBtn.Margin = new Thickness(8, 0, 0, 0);
                openDiffBtn.VerticalAlignment = VerticalAlignment.Top;
                openDiffBtn.Click += (_, _) => OpenSafetyCenter("diff");
                DockPanel.SetDock(openDiffBtn, Dock.Right);
                rowDock.Children.Add(openDiffBtn);
            }

            rowDock.Children.Add(new TextBlock
            {
                Text = cleanText,
                FontSize = 11.4,
                Foreground = ep is "error" or "tool_error" or "subagent_error" ? UiTheme.DangerText : UiTheme.InkSecondary,
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Top,
                LineHeight = 17,
            });
            logStack.Children.Add(rowDock);
        }
        logBorder.Child = logStack;

        var togglePill = new Border
        {
            Background = Brushes.Transparent,
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(0, 2, 6, 6),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Cursor = Cursors.Hand,
        };
        var toggleLabel = new TextBlock
        {
            Text = $"▸ 已执行 {Math.Max(count, 1)} 步",
            FontSize = 11.4,
            Foreground = UiTheme.InkMuted,
        };
        togglePill.Child = toggleLabel;
        togglePill.MouseEnter += (_, _) => toggleLabel.Foreground = UiTheme.InkPrimary;
        togglePill.MouseLeave += (_, _) => toggleLabel.Foreground = UiTheme.InkMuted;
        togglePill.MouseLeftButtonUp += (_, _) =>
        {
            bool open = logBorder.Visibility != Visibility.Visible;
            UiMotion.AnimateFold(logBorder, open);
            toggleLabel.Text = open
                ? $"▾ 收起执行链路 · {Math.Max(count, 1)} 步"
                : $"▸ 已执行 {Math.Max(count, 1)} 步";
        };

        wrap.Children.Add(togglePill);
        wrap.Children.Add(logBorder);
        return wrap;
    }

    private static Border CreateProvenanceBadge(string host, string label)
    {
        Color dotColor = label.Contains("等待电脑")
            ? Color.FromRgb(245, 158, 11)
            : (host == "server" || label.Contains("云端服务器"))
                ? Color.FromRgb(56, 189, 248)
                : Color.FromRgb(16, 185, 129);
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(new Ellipse
        {
            Width = 5,
            Height = 5,
            Fill = new SolidColorBrush(dotColor),
            Margin = new Thickness(0, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center,
        });
        row.Children.Add(new TextBlock
        {
            Text = label,
            FontFamily = UiTheme.MonoFont,
            FontSize = 10.6,
            Foreground = UiTheme.InkMuted,
            VerticalAlignment = VerticalAlignment.Center,
        });
        return new Border
        {
            Background = UiTheme.CardSoft,
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(7, 2, 8, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Child = row,
        };
    }

    // =====================================================================
    // Right Drawer (Deliverable Full View, Roster & Task Inbox)
    // =====================================================================
    private void SetDrawer(string kind)
    {
        if (!string.IsNullOrEmpty(kind) && _floatingSidebar && _sidebarSurface.IsHitTestVisible)
            PositionSidebar(0);
        _drawerKind = kind;
        _taskShortcut.Background = kind == "inbox" ? UiTheme.SpruceSoft : Brushes.Transparent;
        if (string.IsNullOrEmpty(kind))
        {
            ResetInbox();
            _drawerContent.Children.Clear();
            _drawerCol.Width = new GridLength(0);
            _rightDrawer.Visibility = Visibility.Collapsed;
            SpatialGlass.SetDepthRecede(_stageHost, false);
            return;
        }
        FitDrawer();
        _rightDrawer.Visibility = Visibility.Visible;
        SpatialGlass.SetDepthRecede(_stageHost, kind != "inbox");
        RenderDrawer();
        UiMotion.SlideFadeIn(_rightDrawer, fromY: 0, fromX: 26, durationMs: 220);
    }

    private void RenderDrawer()
    {
        _drawerContent.Children.Clear();
        ResetInbox();
        if (_drawerKind == "inbox")
        {
            _drawerTitle.Text = "任务进度";
            _drawerTabsRow.Visibility = Visibility.Collapsed;
            _ = LoadInboxAsync();
            return;
        }

        // Details / Deliverable Mode
        _drawerTitle.Text = "会话详情与交付";
        _drawerTabsRow.Visibility = Visibility.Visible;
        _drawerMembersTab.Background = !_drawerShowResult ? UiTheme.PrimaryBtnBg : UiTheme.CardSoft;
        _drawerMembersTab.Foreground = !_drawerShowResult ? UiTheme.PrimaryBtnFg : UiTheme.InkSecondary;
        _drawerResultTab.Background = _drawerShowResult ? UiTheme.PrimaryBtnBg : UiTheme.CardSoft;
        _drawerResultTab.Foreground = _drawerShowResult ? UiTheme.PrimaryBtnFg : UiTheme.InkSecondary;

        if (!_drawerShowResult)
        {
            var editBtn = UiTheme.CreatePillButton("编辑角色与模型连接…", lagoon: true);
            editBtn.Margin = new Thickness(0, 0, 0, 10);
            editBtn.Click += (_, _) => OpenRoleEditor(false);
            _drawerContent.Children.Add(editBtn);

            foreach (var r in _roles.OfType<JsonObject>())
            {
                var rc = new Border
                {
                    Background = UiTheme.CardWhite,
                    BorderBrush = UiTheme.LineBorder,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(12),
                    Padding = new Thickness(11, 8, 11, 8),
                    Margin = new Thickness(0, 0, 0, 6),
                };
                var dk = new DockPanel();
                string rAvId = r["id"]?.GetValue<string>() ?? "";
                string rAvKey = r["avatar"]?.GetValue<string>() ?? rAvId;
                var avCtrl = new AvatarControl(rAvKey, 32, roleId: rAvId) { Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
                DockPanel.SetDock(avCtrl, Dock.Left);
                dk.Children.Add(avCtrl);

                var dossierBtn = UiTheme.CreatePillButton("档案", quiet: true);
                dossierBtn.Padding = new Thickness(8, 2, 8, 2);
                dossierBtn.FontSize = 11;
                dossierBtn.Foreground = UiTheme.Lagoon;
                dossierBtn.VerticalAlignment = VerticalAlignment.Center;
                dossierBtn.Margin = new Thickness(6, 0, 0, 0);
                var capturedRole = r;
                dossierBtn.Click += (_, _) => OpenCharacterDossierDialog(capturedRole);
                DockPanel.SetDock(dossierBtn, Dock.Right);
                dk.Children.Add(dossierBtn);

                var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                info.Children.Add(new TextBlock { Text = $"{r["name"]?.GetValue<string>()} · {r["model"]?.GetValue<string>() ?? r["provider"]?.GetValue<string>()}", FontSize = 12.5, FontWeight = FontWeights.Bold, Foreground = UiTheme.InkPrimary, TextTrimming = TextTrimming.CharacterEllipsis });
                info.Children.Add(new TextBlock { Text = r["description"]?.GetValue<string>() ?? "", FontSize = 11.3, Foreground = UiTheme.InkSecondary, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
                dk.Children.Add(info);
                rc.Child = dk;
                _drawerContent.Children.Add(rc);
            }
        }
        else
        {
            var target = _detailRun ?? _currentRun;
            if (target == null)
            {
                _drawerContent.Children.Add(new TextBlock { Text = "当前会话暂无交付成稿。", Foreground = UiTheme.InkMuted });
                return;
            }
            string fullDoc = BuildDeliverableText(target);
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
            var copyBtn = UiTheme.CreatePillButton("复制全文", primary: true);
            copyBtn.Margin = new Thickness(0, 0, 8, 0);
            copyBtn.Click += (_, _) =>
            {
                Clipboard.SetText(fullDoc);
                copyBtn.Content = "已复制 ✓";
            };
            var saveMdBtn = UiTheme.CreatePillButton("另存为 .md");
            saveMdBtn.Click += (_, _) =>
            {
                var dlg = new SaveFileDialog { Filter = "Markdown 文档 (*.md)|*.md", FileName = "星穹小伴-交付成稿.md" };
                if (dlg.ShowDialog(this) == true) File.WriteAllText(dlg.FileName, fullDoc, Encoding.UTF8);
            };
            actions.Children.Add(copyBtn);
            actions.Children.Add(saveMdBtn);
            _drawerContent.Children.Add(actions);

            _drawerContent.Children.Add(new Border
            {
                Background = UiTheme.CardWhite,
                BorderBrush = UiTheme.LineBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(14),
                Child = UiTheme.CreateMarkdownElement(fullDoc, UiTheme.InkPrimary, 13.0),
            });
        }
    }

    private static string BuildDeliverableText(JsonObject run)
    {
        var events = run["events"]?.AsArray() ?? new JsonArray();
        var workBlocks = events.OfType<JsonObject>()
            .Where(e => e["phase"]?.GetValue<string>() is "work" or "revision")
            .Select(e => e["text"]?.GetValue<string>() ?? "")
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .ToList();
        string summary = run["result"]?.GetValue<string>() ?? "";
        if (workBlocks.Count == 0) return summary;
        string combined = string.Join("\n\n---\n\n", workBlocks);
        if (!string.IsNullOrWhiteSpace(summary) && !combined.Contains(summary))
            combined += "\n\n---\n【总管小结】\n" + summary;
        return combined;
    }

    // =====================================================================
    // Floating Meter HUD (Model & Thinking Switcher + Token Usage)
    // =====================================================================
    public void OpenMeterHudInstant()
    {
        SyncMeterTabVisuals();
        RenderMeterUsagePane();
        if (_meterShowModel) RenderMeterModelInstantThenRefresh();
        _meterPopup.IsOpen = true;
    }

    public async Task OpenMeterHudAsync()
    {
        OpenMeterHudInstant();
        await Task.CompletedTask;
    }

    public async Task OpenMeterModelHudForTest()
    {
        _meterShowModel = true;
        SyncMeterTabVisuals();
        await PopulateMeterModelPaneAsync();
        _meterPopup.IsOpen = true;
    }

    public void SetModeForTest(string mode)
    {
        ActiveMode = mode;
        UpdateScopeUi();
    }

    public async Task<Window> CreateMeterModelPreviewForTestAsync()
    {
        _meterShowModel = true;
        SyncMeterTabVisuals();
        await PopulateMeterModelPaneAsync();
        var src = _meterPopup.Child;
        _meterPopup.Child = null;
        var host = new Border
        {
            Background = UiTheme.WarmPaper,
            Padding = new Thickness(18),
            Child = src,
        };
        var w = new Window
        {
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            ResizeMode = ResizeMode.NoResize,
            SizeToContent = SizeToContent.WidthAndHeight,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            FontFamily = UiTheme.BodyFont,
            Content = host,
        };
        w.Closed += (_, _) =>
        {
            host.Child = null;
            _meterPopup.Child = src;
        };
        return w;
    }

    private void RenderMeterUsagePane()
    {
        _meterUsagePane.Children.Clear();

        // 若当前选中的最后一轮尚未加载含 usage 的完整详情（/api/runs 列表精简对象不含 usage），自动异步补拉一次
        string? latestRunId = _currentRun?["id"]?.GetValue<string>();
        bool hasUsageObj = _currentRun?["usage"] is JsonObject;
        if (!string.IsNullOrEmpty(latestRunId) && !hasUsageObj && !_usageFetchingForHud)
        {
            _ = FetchUsageForCurrentRunAsync(latestRunId);
        }

        var usage = _currentRun?["usage"]?.AsObject();
        var totals = usage?["totals"]?.AsObject();
        var metrics = usage?["metrics"]?.AsObject();
        int calls = usage?["calls"]?.GetValue<int>() ?? 0;
        bool isEstimated = usage?["estimated"]?.GetValue<bool>() ?? false;

        long? ReadCount(string totalKey, string metricKey)
        {
            if (totals?[totalKey] != null) return totals[totalKey]!.GetValue<long>();
            if (metrics?[metricKey]?["value"] != null) return metrics[metricKey]!["value"]!.GetValue<long>();
            return null;
        }
        string FmtCount(string totalKey, string metricKey)
        {
            var v = ReadCount(totalKey, metricKey);
            return v.HasValue ? $"{v.Value:N0}" : "—";
        }

        string hitRate = "—";
        if (usage?["cache_hit_rate"] != null)
        {
            hitRate = $"{usage["cache_hit_rate"]!.GetValue<double>() * 100.0:F1}%";
        }
        else if (usage?["hit_rate"] != null)
        {
            hitRate = $"{usage["hit_rate"]!.GetValue<double>():F1}%";
        }

        // 顶部来源与模型摘要胶囊
        if (calls > 0)
        {
            var headRow = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 0, 0, 6) };
            var modeTag = UiTheme.CreateBadge(
                isEstimated ? "字符估算" : "真实用量",
                isEstimated ? UiTheme.SpruceSoft : UiTheme.EmeraldSoft,
                isEstimated ? UiTheme.Spruce : UiTheme.Emerald);
            headRow.Children.Add(modeTag);

            long? totalTok = totals?["total_tokens"]?.GetValue<long>();
            if (totalTok.HasValue && totalTok.Value > 0)
            {
                var sumTb = new TextBlock
                {
                    Text = $"本轮合计 {totalTok.Value:N0} Token",
                    FontSize = 11.2,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = UiTheme.InkPrimary,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                DockPanel.SetDock(sumTb, Dock.Right);
                headRow.Children.Add(sumTb);
            }
            _meterUsagePane.Children.Add(headRow);
        }

        var grid = new UniformGrid { Columns = 3, Margin = new Thickness(0, 2, 0, 8) };
        void AddStat(string k, string v)
        {
            var b = new Border
            {
                Background = UiTheme.CardSoft,
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(8, 6, 8, 6),
                Margin = new Thickness(3),
            };
            var s = new StackPanel();
            s.Children.Add(new TextBlock { Text = k, FontSize = 10.5, Foreground = UiTheme.InkMuted });
            s.Children.Add(new TextBlock { Text = v, FontSize = 13, FontWeight = FontWeights.Bold, Foreground = UiTheme.InkPrimary, Margin = new Thickness(0, 2, 0, 0) });
            b.Child = s;
            grid.Children.Add(b);
        }
        AddStat("输入 Token", FmtCount("input_tokens", "input"));
        AddStat("输出 Token", FmtCount("output_tokens", "output"));
        AddStat("缓存命中率", hitRate);
        AddStat("缓存读取", FmtCount("cache_read_tokens", "read"));
        AddStat("思考 Token", FmtCount("thought_tokens", "thought"));
        AddStat("模型调用数", calls > 0 ? $"{calls} 次" : "—");
        _meterUsagePane.Children.Add(grid);

        // 按角色/模型明细
        if (usage?["per_role"] is JsonObject perRole && perRole.Count > 0)
        {
            var roleBox = new StackPanel { Margin = new Thickness(2, 0, 2, 8) };
            foreach (var kv in perRole)
            {
                if (kv.Value is not JsonObject ro) continue;
                var rt = ro["totals"]?.AsObject();
                long rin = rt?["input_tokens"]?.GetValue<long>() ?? 0;
                long rout = rt?["output_tokens"]?.GetValue<long>() ?? 0;
                string modelName = "";
                if (ro["models"] is JsonArray ma && ma.Count > 0)
                {
                    modelName = ma[0]?["model"]?.GetValue<string>() ?? "";
                }
                string roleLabel = FriendlyRoleName(kv.Key);
                string tag = string.IsNullOrEmpty(modelName) ? roleLabel : $"{roleLabel} · {modelName}";
                roleBox.Children.Add(new TextBlock
                {
                    Text = $"• {tag}：输入 {rin:N0} / 输出 {rout:N0}",
                    FontSize = 10.8,
                    Foreground = UiTheme.InkSecondary,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Margin = new Thickness(0, 1, 0, 1),
                });
            }
            if (roleBox.Children.Count > 0) _meterUsagePane.Children.Add(roleBox);
        }

        // 本会话累计用量总览
        if (_currentRun?["session_usage"] is JsonObject sessUsage && (sessUsage["calls"]?.GetValue<int>() ?? 0) > 0)
        {
            var st = sessUsage["totals"]?.AsObject();
            long sIn = st?["input_tokens"]?.GetValue<long>() ?? 0;
            long sOut = st?["output_tokens"]?.GetValue<long>() ?? 0;
            long sRead = st?["cache_read_tokens"]?.GetValue<long>() ?? 0;
            int sCalls = sessUsage["calls"]?.GetValue<int>() ?? 0;
            var sessCard = new Border
            {
                Background = UiTheme.LagoonCardBg,
                BorderBrush = UiTheme.LagoonCardBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(9, 6, 9, 6),
                Margin = new Thickness(2, 0, 2, 6),
                Child = new TextBlock
                {
                    Text = $"本会话累计（{sCalls} 次调用）：输入 {sIn:N0} · 输出 {sOut:N0} · 缓存读 {sRead:N0}",
                    FontSize = 10.8,
                    Foreground = UiTheme.Lagoon,
                    TextWrapping = TextWrapping.Wrap,
                },
            };
            _meterUsagePane.Children.Add(sessCard);
        }

        _meterUsagePane.Children.Add(new TextBlock
        {
            Text = calls > 0
                ? (isEstimated
                    ? "该接口未返回精确计数，已按正文字符自动估算。"
                    : "统计自本轮模型真实返回的 Token 用量。")
                : (_usageFetchingForHud ? "正在读取本轮用量…" : "发送消息后自动汇总本轮 Token 用量。"),
            FontSize = 10.8,
            Foreground = UiTheme.InkMuted,
            TextWrapping = TextWrapping.Wrap,
        });
    }

    private async Task FetchUsageForCurrentRunAsync(string runId)
    {
        _usageFetchingForHud = true;
        try
        {
            var full = await Engine.GetAsync($"/api/run?id={Uri.EscapeDataString(runId)}");
            if (_currentRun?["id"]?.GetValue<string>() == runId)
            {
                _currentRun = full;
                int idx = _conversationRuns.FindIndex(r => r["id"]?.GetValue<string>() == runId);
                if (idx >= 0) _conversationRuns[idx] = full;
            }
        }
        catch { }
        finally
        {
            _usageFetchingForHud = false;
            if (_meterPopup.IsOpen && !_meterShowModel)
            {
                Dispatcher.Invoke(RenderMeterUsagePane);
            }
        }
    }

    private string FriendlyRoleName(string roleId)
    {
        var hit = _roles.OfType<JsonObject>()
            .FirstOrDefault(r => string.Equals(r["id"]?.GetValue<string>(), roleId, StringComparison.OrdinalIgnoreCase));
        return hit?["name"]?.GetValue<string>() ?? roleId;
    }

    private void HidePredictionBar()
    {
        _predictedPrompt = "";
        _predictText.Text = "";
        _predictBar.Visibility = Visibility.Collapsed;
    }

    private void AcceptPredictedPrompt()
    {
        string txt = _predictedPrompt.Trim();
        if (string.IsNullOrEmpty(txt)) return;
        HidePredictionBar();
        _promptInput.Text = txt;
        _promptInput.Focus();
        _promptInput.CaretIndex = _promptInput.Text.Length;
    }

    private async Task RefreshNextPredictionAsync()
    {
        if (CurrentView == "machine" || IsCurrentRoomBusy()) return;
        int myGen = ++_predictGen;
        string room = CurrentView;
        string session = CurrentSession;
        string runId = _currentRun?["id"]?.GetValue<string>() ?? "";
        if (!string.IsNullOrEmpty(runId) && runId == _predictedRunId && !string.IsNullOrEmpty(_predictedPrompt))
        {
            if (string.IsNullOrEmpty(_promptInput.Text)) _predictBar.Visibility = Visibility.Visible;
            return;
        }
        try
        {
            var res = await Engine.GetAsync($"/api/predict-next?room={Uri.EscapeDataString(room)}&session={Uri.EscapeDataString(session)}");
            if (myGen != _predictGen || CurrentView != room || CurrentSession != session) return;
            if (!string.IsNullOrEmpty(_promptInput.Text) || IsCurrentRoomBusy()) return;
            string suggestion = (res["text"]?.GetValue<string>() ?? "").Trim();
            string resRunId = res["run_id"]?.GetValue<string>() ?? runId;
            if (string.IsNullOrEmpty(suggestion))
            {
                HidePredictionBar();
                return;
            }
            _predictedPrompt = suggestion;
            _predictedRunId = resRunId;
            _predictText.Text = suggestion;
            _predictBar.Visibility = Visibility.Visible;
        }
        catch
        {
            if (myGen == _predictGen) HidePredictionBar();
        }
    }

    private void RenderMeterModelInstantThenRefresh()
    {
        string roleId = CurrentView.StartsWith("role:") ? CurrentView[5..] : "lead";
        int gen = ++_meterModelRenderGen;

        // Listing models may start a local CLI. Do this only for an explicit model-picker action.
        var active = FindRole(roleId);
        if (_modelChoicesCache.TryGetValue(roleId, out var cachedInfo) &&
            (cachedInfo["provider"]?.ToString() != active?["provider"]?.ToString() ||
             cachedInfo["model"]?.ToString() != active?["model"]?.ToString() ||
             !JsonNode.DeepEquals(cachedInfo["thinking"], active?["thinking"])))
            _modelChoicesCache.Remove(roleId);
        if (_modelChoicesCache.TryGetValue(roleId, out cachedInfo))
        {
            RenderMeterModelContent(roleId, cachedInfo, isSyncing: false);
        }
        else
        {
            var roleObj = FindRole(roleId);
            string cm = roleObj?["model"]?.GetValue<string>() ?? "";
            string cp = roleObj?["provider"]?.GetValue<string>() ?? "";
            JsonNode? ct = roleObj?["thinking"]?.DeepClone();
            var fallbackChoices = new JsonArray();
            if (!string.IsNullOrEmpty(cm))
            {
                var lvls = new JsonArray();
                if (ct != null) lvls.Add(ct.DeepClone());
                fallbackChoices.Add(new JsonObject { ["id"] = cm, ["label"] = cm, ["levels"] = lvls });
            }
            var seedInfo = new JsonObject
            {
                ["id"] = roleId,
                ["provider"] = cp,
                ["model"] = cm,
                ["thinking"] = ct,
                ["choices"] = fallbackChoices,
            };
            RenderMeterModelContent(roleId, seedInfo, isSyncing: true);
        }

        // 2. 后台静默同步最新模型目录；带递增版本号 gen 防并发重复堆叠，无变化时零重绘
        _ = RefreshMeterModelInBackgroundAsync(roleId, gen);
    }

    private async Task RefreshMeterModelInBackgroundAsync(string roleId, int gen)
    {
        try
        {
            string prevSig = _modelChoicesCache.TryGetValue(roleId, out var prev) ? prev.ToJsonString() : "";
            var info = await Engine.GetAsync($"/api/models?role={Uri.EscapeDataString(roleId)}");
            if (gen != _meterModelRenderGen) return;
            _modelChoicesCache[roleId] = info;
            if (string.Equals(prevSig, info.ToJsonString(), StringComparison.Ordinal)) return;
            RenderMeterModelContent(roleId, info, isSyncing: false);
        }
        catch (Exception ex)
        {
            if (gen != _meterModelRenderGen) return;
            if (!_modelChoicesCache.ContainsKey(roleId))
            {
                RenderMeterModelError(ex.Message);
            }
        }
    }

    private async Task PopulateMeterModelPaneAsync()
    {
        string roleId = CurrentView.StartsWith("role:") ? CurrentView[5..] : "lead";
        int gen = ++_meterModelRenderGen;
        try
        {
            var info = await Engine.GetAsync($"/api/models?role={Uri.EscapeDataString(roleId)}");
            if (gen != _meterModelRenderGen) return;
            _modelChoicesCache[roleId] = info;
            RenderMeterModelContent(roleId, info, isSyncing: false);
        }
        catch (Exception ex)
        {
            if (gen != _meterModelRenderGen) return;
            RenderMeterModelError(ex.Message);
        }
    }

    private void RenderMeterModelError(string message)
    {
        _meterModelPane.Children.Clear();
        _meterModelPane.Children.Add(new TextBlock
        {
            Text = message,
            Foreground = UiTheme.DangerText,
            FontSize = 11.8,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 8),
        });
        var fallbackBtn = UiTheme.CreatePillButton("配置官方 API 订阅…", primary: true);
        fallbackBtn.HorizontalAlignment = HorizontalAlignment.Left;
        fallbackBtn.Click += (_, _) =>
        {
            _meterPopup.IsOpen = false;
            OpenUnifiedSettings("subscriptions");
        };
        _meterModelPane.Children.Add(fallbackBtn);
        _meterModelPane.Children.Add(BuildSubagentPoolCard());
    }

    private static string FriendlyThinkingLabel(string raw)
    {
        return raw.Trim().ToLowerInvariant() switch
        {
            "none" or "false" => "关闭",
            "minimal" => "极简",
            "low" => "低",
            "medium" => "中",
            "high" or "true" => "高",
            "xhigh" => "极高",
            "max" => "最大",
            "ultra" => "极致",
            _ => raw,
        };
    }

    private void RenderMeterModelContent(string roleId, JsonObject info, bool isSyncing)
    {
        _meterModelPane.Children.Clear();

        string roleName = FindRole(roleId)?["name"]?.GetValue<string>() ?? roleId;
        string curProvider = info["provider"]?.GetValue<string>() ?? "";
        string curModel = info["model"]?.GetValue<string>() ?? "";
        JsonNode? curThinkNode = info["thinking"]?.DeepClone();
        string curThink = curThinkNode?.ToString() ?? "";
        var models = info["choices"]?.AsArray() ?? info["models"]?.AsArray() ?? new JsonArray();

        // 顶部一行：当前成员 + 轻盈实时反馈徽章
        var headDock = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 0, 0, 7) };
        var statusChip = new TextBlock
        {
            Text = isSyncing ? "同步模型列表…" : "选完即时生效",
            FontSize = 10.8,
            Foreground = isSyncing ? UiTheme.Lagoon : UiTheme.InkMuted,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DockPanel.SetDock(statusChip, Dock.Right);
        headDock.Children.Add(statusChip);
        headDock.Children.Add(new TextBlock
        {
            Text = $"{roleName} · 模型与思考",
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = UiTheme.InkPrimary,
            VerticalAlignment = VerticalAlignment.Center,
        });
        _meterModelPane.Children.Add(headDock);

        // 1. 高定原生模型单选列表（告别嵌套下拉框抢焦点闪退，点选即刻生效！）
        var modelListBorder = new Border
        {
            Background = UiTheme.CardSoft,
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(4),
            Margin = new Thickness(0, 0, 0, 9),
        };
        var modelListStack = new StackPanel();
        var modelListScroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            MaxHeight = 160,
            Content = modelListStack,
        };
        modelListScroll.Resources[SystemParameters.VerticalScrollBarWidthKey] = 6.0;
        modelListBorder.Child = modelListScroll;

        // 2. 思考强度横向分段胶囊（一点即切、绝不闪退！）
        var thinkSection = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
        var thinkLabel = new TextBlock
        {
            Text = "思考强度",
            FontSize = 11,
            Foreground = UiTheme.InkMuted,
            Margin = new Thickness(2, 0, 0, 5),
        };
        var thinkPillsWrap = new WrapPanel();
        thinkSection.Children.Add(thinkLabel);
        thinkSection.Children.Add(thinkPillsWrap);

        bool applying = false;
        int renderGen = _meterModelRenderGen;
        JsonObject? selectedModelObj = models.OfType<JsonObject>()
            .FirstOrDefault(m => string.Equals(m["id"]?.GetValue<string>() ?? "", curModel, StringComparison.Ordinal))
            ?? models.OfType<JsonObject>().FirstOrDefault();
        JsonNode? selectedThinkNode = curThinkNode?.DeepClone();

        var modelRowItems = new List<(Border Row, Ellipse Dot, TextBlock NameTb, TextBlock CheckTb, JsonObject Obj)>();

        void StyleModelRows(string activeMid)
        {
            foreach (var (row, dot, nameTb, checkTb, obj) in modelRowItems)
            {
                string id = obj["id"]?.GetValue<string>() ?? "";
                bool active = string.Equals(id, activeMid, StringComparison.Ordinal);
                row.Background = active ? UiTheme.CardHover : Brushes.Transparent;
                row.BorderBrush = active ? UiTheme.LineStrong : Brushes.Transparent;
                dot.Fill = active ? UiTheme.Emerald : UiTheme.LineStrong;
                nameTb.Foreground = active ? UiTheme.InkPrimary : UiTheme.InkSecondary;
                nameTb.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
                checkTb.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        async Task ApplyTuningInstantAsync(string targetModel, JsonNode? targetThink)
        {
            if (applying) return;
            if (string.Equals(targetModel, curModel, StringComparison.Ordinal)
                && string.Equals(targetThink?.ToJsonString() ?? "", curThinkNode?.ToJsonString() ?? "", StringComparison.Ordinal))
            {
                return;
            }
            if (renderGen != _meterModelRenderGen) return;
            renderGen = ++_meterModelRenderGen; // Ignore any model-list request launched before this change.
            applying = true;
            modelListBorder.IsEnabled = thinkSection.IsEnabled = false;
            statusChip.Foreground = UiTheme.Lagoon;
            statusChip.Text = "正在切换…";
            try
            {
                await Engine.PostAsync("/api/tuning", new JsonObject
                {
                    ["id"] = roleId,
                    ["provider"] = curProvider,
                    ["previous_model"] = string.IsNullOrEmpty(curModel) ? null : curModel,
                    ["previous_thinking"] = curThinkNode?.DeepClone(),
                    ["model"] = targetModel,
                    ["thinking"] = targetThink?.DeepClone(),
                });
                if (renderGen != _meterModelRenderGen) return;
                curModel = targetModel;
                curThinkNode = targetThink?.DeepClone();
                curThink = curThinkNode?.ToString() ?? "";
                info["model"] = curModel;
                info["thinking"] = curThinkNode?.DeepClone();
                _modelChoicesCache[roleId] = info;

                if (FindRole(roleId) is JsonObject rObj)
                {
                    rObj["model"] = curModel;
                    rObj["thinking"] = curThinkNode?.DeepClone();
                }
                UpdateHeaderAndMentions();
                UpdateScopeUi();
                if (_conversationRuns.Count == 0) RenderEmptyHero();

                statusChip.Foreground = UiTheme.Emerald;
                statusChip.Text = "✓ 已生效";
            }
            catch (Exception ex)
            {
                if (renderGen != _meterModelRenderGen) return;
                selectedModelObj = models.OfType<JsonObject>().FirstOrDefault(obj => obj["id"]?.ToString() == curModel);
                selectedThinkNode = curThinkNode?.DeepClone();
                StyleModelRows(curModel);
                RebuildThinkingPills(triggerApplyIfChanged: false);
                statusChip.Foreground = UiTheme.DangerText;
                statusChip.Text = "切换失败";
                ShowNotice(ex.Message, "warning");
            }
            finally
            {
                applying = false;
                modelListBorder.IsEnabled = thinkSection.IsEnabled = true;
            }
        }

        void RebuildThinkingPills(bool triggerApplyIfChanged)
        {
            thinkPillsWrap.Children.Clear();
            if (selectedModelObj == null
                || selectedModelObj["levels"] is not JsonArray lvls
                || lvls.Count == 0)
            {
                thinkSection.Visibility = Visibility.Collapsed;
                selectedThinkNode = null;
                if (triggerApplyIfChanged && selectedModelObj != null)
                {
                    string nextMid = selectedModelObj["id"]?.GetValue<string>() ?? curModel;
                    _ = ApplyTuningInstantAsync(nextMid, null);
                }
                return;
            }

            thinkSection.Visibility = Visibility.Visible;
            var pillMap = new List<(Button Btn, string Key, JsonNode? Val)>();
            string chosenKey = selectedThinkNode?.ToString() ?? curThink;
            bool matched = lvls.Any(x => string.Equals(x?.ToString() ?? "", chosenKey, StringComparison.OrdinalIgnoreCase));
            if (!matched)
            {
                selectedThinkNode = lvls[0]?.DeepClone();
                chosenKey = selectedThinkNode?.ToString() ?? "";
            }

            void StylePills(string activeKey)
            {
                foreach (var (b, k, _) in pillMap)
                {
                    bool on = string.Equals(k, activeKey, StringComparison.OrdinalIgnoreCase);
                    b.Background = on ? UiTheme.PrimaryBtnBg : UiTheme.CardSoft;
                    b.Foreground = on ? UiTheme.PrimaryBtnFg : UiTheme.InkSecondary;
                    b.BorderBrush = on ? UiTheme.PrimaryBtnBg : UiTheme.LineBorder;
                    b.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
                }
            }

            foreach (var lv in lvls)
            {
                string rawStr = lv?.ToString() ?? "";
                JsonNode? capNode = lv?.DeepClone();
                var pb = UiTheme.CreatePillButton(FriendlyThinkingLabel(rawStr));
                pb.FontSize = 11.4;
                pb.Padding = new Thickness(12, 3.5, 12, 3.5);
                pb.Margin = new Thickness(0, 0, 5, 4);
                pb.ToolTip = $"思考强度：{rawStr}";
                pb.Click += (_, _) =>
                {
                    if (applying || renderGen != _meterModelRenderGen) return;
                    selectedThinkNode = capNode?.DeepClone();
                    StylePills(rawStr);
                    string mid = selectedModelObj?["id"]?.GetValue<string>() ?? curModel;
                    _ = ApplyTuningInstantAsync(mid, selectedThinkNode);
                };
                pillMap.Add((pb, rawStr, capNode));
                thinkPillsWrap.Children.Add(pb);
            }
            StylePills(chosenKey);

            if (triggerApplyIfChanged)
            {
                string nextMid = selectedModelObj["id"]?.GetValue<string>() ?? curModel;
                _ = ApplyTuningInstantAsync(nextMid, selectedThinkNode);
            }
        }

        foreach (var m in models.OfType<JsonObject>())
        {
            var capObj = m;
            string mid = m["id"]?.GetValue<string>() ?? "";
            string mlbl = m["label"]?.GetValue<string>() ?? mid;
            var dot = new Ellipse { Width = 6, Height = 6, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            var nameTb = new TextBlock
            {
                Text = mlbl,
                FontSize = 12,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var checkTb = new TextBlock
            {
                Text = "✓",
                FontSize = 11.5,
                FontWeight = FontWeights.Bold,
                Foreground = UiTheme.Emerald,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 2, 0),
            };
            var rowDock = new DockPanel();
            DockPanel.SetDock(dot, Dock.Left);
            DockPanel.SetDock(checkTb, Dock.Right);
            rowDock.Children.Add(dot);
            rowDock.Children.Add(checkTb);
            rowDock.Children.Add(nameTb);

            var row = new Border
            {
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(8, 5.5, 8, 5.5),
                Margin = new Thickness(0, 1, 0, 1),
                Cursor = Cursors.Hand,
                Child = rowDock,
            };
            row.MouseEnter += (_, _) =>
            {
                if (!string.Equals(mid, selectedModelObj?["id"]?.GetValue<string>(), StringComparison.Ordinal))
                    row.Background = UiTheme.CardHover;
            };
            row.MouseLeave += (_, _) =>
            {
                if (!string.Equals(mid, selectedModelObj?["id"]?.GetValue<string>(), StringComparison.Ordinal))
                    row.Background = Brushes.Transparent;
            };
            row.MouseLeftButtonUp += (_, _) =>
            {
                if (applying || renderGen != _meterModelRenderGen) return;
                selectedModelObj = capObj;
                StyleModelRows(mid);
                RebuildThinkingPills(triggerApplyIfChanged: true);
            };
            modelRowItems.Add((row, dot, nameTb, checkTb, capObj));
            modelListStack.Children.Add(row);
        }

        if (modelRowItems.Count == 0)
        {
            modelListStack.Children.Add(new TextBlock
            {
                Text = isSyncing ? "正在获取可用模型列表…" : "暂无可切换模型，请先配置订阅",
                FontSize = 11.4,
                Foreground = UiTheme.InkMuted,
                Margin = new Thickness(8, 8, 8, 8),
            });
        }
        StyleModelRows(selectedModelObj?["id"]?.GetValue<string>() ?? curModel);
        RebuildThinkingPills(triggerApplyIfChanged: false);

        _meterModelPane.Children.Add(modelListBorder);
        _meterModelPane.Children.Add(thinkSection);

        // 3. 紧凑一行子智能体并发卡片（直接用内存 _subagentConfig 秒画，零串行阻塞）
        _meterModelPane.Children.Add(BuildSubagentPoolCard());

        // 4. 底部极简快捷入口：配置官方 API / 订阅
        var footDock = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 9, 0, 0) };
        var subBtn = UiTheme.CreatePillButton("管理模型订阅与 API…", quiet: true);
        subBtn.FontSize = 11.2;
        subBtn.Padding = new Thickness(8, 3.5, 8, 3.5);
        subBtn.Foreground = UiTheme.InkSecondary;
        subBtn.Click += (_, _) =>
        {
            _meterPopup.IsOpen = false;
            OpenUnifiedSettings("subscriptions");
        };
        DockPanel.SetDock(subBtn, Dock.Left);
        footDock.Children.Add(subBtn);
        _meterModelPane.Children.Add(footDock);
    }

    private Border BuildSubagentPoolCard()
    {
        bool enabled = _subagentConfig["enabled"]?.GetValue<bool>() ?? true;
        string mode = _subagentConfig["mode"]?.GetValue<string>() ?? (enabled ? "high" : "off");
        bool ready = _subagentConfig["ready"]?.GetValue<bool>() ?? false;
        bool followParent = _subagentConfig["follow_parent_model"]?.GetValue<bool>() ?? true;
        string model = _subagentConfig["model"]?.GetValue<string>() ?? "deepseek-v4.1-flash";
        int maxConc = _subagentConfig["max_concurrency"]?.GetValue<int>() ?? 6;

        var card = new Border
        {
            Background = UiTheme.CardSoft,
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(10, 8, 10, 9),
            Margin = new Thickness(0, 4, 0, 0),
        };
        var sp = new StackPanel();

        var topDock = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 0, 0, 7) };
        var statusBadge = new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(7, 2, 7, 2),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var statusTb = new TextBlock { FontSize = 10.4, FontWeight = FontWeights.SemiBold };
        statusBadge.Child = statusTb;

        void RefreshBadge(string curMode, bool curReady, bool curFollow, int curConc)
        {
            if (curMode == "off")
            {
                statusBadge.Background = UiTheme.CardSoft;
                statusTb.Foreground = UiTheme.InkMuted;
                statusTb.Text = "默认不调用";
            }
            else if (curReady || curFollow)
            {
                string mLbl = curMode == "low" ? "少调用" : (curMode == "custom" ? "自定义" : "优先高调用");
                statusBadge.Background = UiTheme.LagoonSoft;
                statusTb.Foreground = UiTheme.Lagoon;
                statusTb.Text = $"✓ {mLbl} · {curConc} 路";
            }
            else
            {
                statusBadge.Background = UiTheme.AmberSoft;
                statusTb.Foreground = UiTheme.AmberText;
                statusTb.Text = "需配置子模型 Key";
            }
        }
        RefreshBadge(mode, ready, followParent, maxConc);

        DockPanel.SetDock(statusBadge, Dock.Right);
        topDock.Children.Add(statusBadge);
        topDock.Children.Add(new TextBlock
        {
            Text = "⚡ 子智能体并发调度",
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = UiTheme.InkPrimary,
            VerticalAlignment = VerticalAlignment.Center,
        });
        sp.Children.Add(topDock);

        // 四挡快捷切换条（不调用 / 少调用 / 高调用 / 自定义）
        var modeRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
        var modeButtons = new Dictionary<string, Button>();
        var concButtons = new Dictionary<int, Button>();

        void StyleModeButtons(string activeM)
        {
            foreach (var (k, b) in modeButtons)
            {
                bool active = k == activeM;
                b.Background = active ? UiTheme.PrimaryBtnBg : UiTheme.CardWhite;
                b.Foreground = active ? UiTheme.PrimaryBtnFg : UiTheme.InkSecondary;
                b.BorderBrush = active ? UiTheme.PrimaryBtnBg : UiTheme.LineBorder;
            }
        }
        void StyleConcButtons(int activeN)
        {
            foreach (var (n, b) in concButtons)
            {
                bool active = n == activeN;
                b.Background = active ? UiTheme.PrimaryBtnBg : UiTheme.CardWhite;
                b.Foreground = active ? UiTheme.PrimaryBtnFg : UiTheme.InkSecondary;
                b.BorderBrush = active ? UiTheme.PrimaryBtnBg : UiTheme.LineBorder;
            }
        }

        async Task SaveSubagentPatchAsync(JsonObject patch)
        {
            try
            {
                var updated = await Engine.PostAsync("/api/subagents/config", patch);
                _subagentConfig = updated;
                string uMode = updated["mode"]?.GetValue<string>() ?? "high";
                bool uRd = updated["ready"]?.GetValue<bool>() ?? ready;
                bool uFp = updated["follow_parent_model"]?.GetValue<bool>() ?? followParent;
                int uCc = updated["max_concurrency"]?.GetValue<int>() ?? maxConc;
                RefreshBadge(uMode, uRd, uFp, uCc);
                StyleModeButtons(uMode);
                StyleConcButtons(uCc);
                UpdateScopeUi();
            }
            catch (Exception ex)
            {
                ShowNotice("更新子智能体调度失败：" + ex.Message);
            }
        }

        foreach (var (mk, ml) in new[] { ("off", "不调用"), ("low", "少调用"), ("high", "高调用"), ("custom", "自定义") })
        {
            string capM = mk;
            var mb = UiTheme.CreatePillButton(ml);
            mb.Padding = new Thickness(8, 2, 8, 2);
            mb.FontSize = 11;
            mb.Margin = new Thickness(0, 0, 5, 2);
            mb.Click += async (_, _) =>
            {
                if (capM == "custom")
                {
                    _meterPopup.IsOpen = false;
                    OpenUnifiedSettings("subagents");
                    return;
                }
                await SaveSubagentPatchAsync(new JsonObject { ["mode"] = capM });
            };
            modeButtons[mk] = mb;
            modeRow.Children.Add(mb);
        }
        StyleModeButtons(mode);
        sp.Children.Add(modeRow);

        var concRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
        concRow.Children.Add(new TextBlock
        {
            Text = "并发上限：",
            FontSize = 11.2,
            Foreground = UiTheme.InkSecondary,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 4, 2),
        });
        foreach (int n in new[] { 4, 6, 8, 16, 24, 32 })
        {
            int capturedN = n;
            var pill = UiTheme.CreatePillButton($"{n} 路");
            pill.Padding = new Thickness(6.5, 2, 6.5, 2);
            pill.FontSize = 10.6;
            pill.Margin = new Thickness(0, 0, 3.5, 2);
            pill.Click += async (_, _) => await SaveSubagentPatchAsync(new JsonObject { ["max_concurrency"] = capturedN });
            concButtons[n] = pill;
            concRow.Children.Add(pill);
        }
        StyleConcButtons(maxConc);
        sp.Children.Add(concRow);

        var detailBtn = UiTheme.CreatePillButton("自定义调度策略…", quiet: true);
        detailBtn.Padding = new Thickness(8, 2.5, 8, 2.5);
        detailBtn.FontSize = 10.8;
        detailBtn.Foreground = UiTheme.Lagoon;
        detailBtn.HorizontalAlignment = HorizontalAlignment.Left;
        detailBtn.Margin = new Thickness(0, 2, 0, 0);
        detailBtn.Click += (_, _) =>
        {
            _meterPopup.IsOpen = false;
            OpenUnifiedSettings("subagents");
        };
        sp.Children.Add(detailBtn);

        card.Child = sp;
        return card;
    }

    // =====================================================================
    // Sending Messages, Sessions, Approvals & Native Dialogs
    // =====================================================================
    public async Task SendCurrentAsync(bool interrupt = false)
    {
        if (_openRequest != null)
        {
            ShowNotice("正在切换会话，请确认发送对象后再发送。");
            return;
        }
        ShowNotice("");
        string convKey = CurrentConvKey();
        string original = _promptInput.Text;
        string text = original.Trim();
        if (_uploadsInFlight.ContainsKey(PendingAttachments))
        {
            ShowNotice("正在添加附件，请稍后再发送。");
            return;
        }
        string[] submittedMentions = _selectedMentions.ToArray();
        if (!_submitting.Add(convKey))
        {
            ShowNotice("上一条消息正在提交，请稍后再发。");
            return;
        }
        // A slow POST may finish after more typing, an upload, or a switch to another chat.
        void ClearSubmittedDraft(List<PendingAttachment>? sent = null)
        {
            if (sent is { Count: > 0 } && _attachmentsByConversation.TryGetValue(convKey, out var staged))
                staged.RemoveAll(a => sent.Contains(a));
            if (convKey != CurrentConvKey())
            {
                if ((_drafts.GetValueOrDefault(convKey) ?? "") == original)
                {
                    _drafts.Remove(convKey);
                    _quickPrefixes.Remove(convKey);
                    if (_mentionDrafts.TryGetValue(convKey, out var saved) && submittedMentions.ToHashSet().SetEquals(saved))
                        _mentionDrafts.Remove(convKey);
                }
                return;
            }
            if (_promptInput.Text == original)
            {
                _promptInput.Clear();
                if (submittedMentions.Length != 0 && _selectedMentions.SetEquals(submittedMentions))
                {
                    _selectedMentions.Clear();
                    UpdateHeaderAndMentions();
                }
            }
            if (sent is { Count: > 0 }) RenderPendingAttachments();
            UpdateSendEnabled();
        }

        try
        {
            if (CurrentView == "machine")
            {
                string op = (_machineToolCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "list";
                var toolObj = new JsonObject { ["op"] = op };
                if (op != "powershell") toolObj["path"] = _machinePathInput.Text.Trim();
                if (op == "write")
                {
                    toolObj["text"] = _promptInput.Text;
                    toolObj["overwrite"] = _machineOverwriteCheck.IsChecked == true;
                }
                if (op == "powershell") toolObj["script"] = _promptInput.Text;

                var payload = new JsonObject
                {
                    ["request_id"] = "req_" + Guid.NewGuid().ToString("N"),
                    ["mode"] = "machine",
                    ["runtime"] = "manual",
                    ["local"] = true,
                    ["prompt"] = string.IsNullOrEmpty(text) ? op : text,
                    ["tool"] = toolObj,
                };
                _sendBtn.IsEnabled = false;
                var res = await Engine.PostAsync("/api/runs", payload);
                string runId = res["id"]?.GetValue<string>() ?? "";
                ClearSubmittedDraft();
                await AttachNewlyStartedRunAsync(runId);
                return;
            }

            if (string.IsNullOrEmpty(text) && PendingAttachments.Count == 0) return;
            string sendText = text;
            if (CurrentView.StartsWith("group:") && _selectedMentions.Count > 0)
            {
                var missing = _selectedMentions.Where(id =>
                {
                    string aliases = System.Text.RegularExpressions.Regex.Escape(id) + "|" +
                        System.Text.RegularExpressions.Regex.Escape(FriendlyRoleName(id));
                    return !System.Text.RegularExpressions.Regex.IsMatch(text,
                        $@"(?<![a-zA-Z0-9_@])@(?:{aliases})(?![a-zA-Z0-9_-])",
                        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
                });
                sendText = (string.Join(" ", missing.Select(id => "@" + id)) + " " + text).Trim();
            }

            string mode = CurrentView.StartsWith("group:") ? "group"
                : CurrentView == "role:lead" ? ActiveMode
                : (ActiveMode == "fanout" ? "fanout" : "chat");
            string roleId = CurrentView.StartsWith("role:")
                ? (mode == "dispatch" ? _dispatchTargetRole : CurrentView[5..])
                : "lead";
            var attSnapshot = PendingAttachments.ToList();
            string displayTxt = !string.IsNullOrWhiteSpace(sendText)
                ? sendText
                : (attSnapshot.Count == 1 ? $"[附件] {attSnapshot[0].Name}" : $"[{attSnapshot.Count} 个附件]");

            var item = new QueuedMessage(
                Id: "q_" + Guid.NewGuid().ToString("N"),
                Room: CurrentView,
                Session: CurrentSession,
                Epoch: CurrentEpoch,
                Mode: mode,
                RoleId: roleId,
                Prompt: sendText,
                DisplayText: displayTxt,
                Local: _localModelCheck.IsChecked == true,
                AllowCloudTools: AllowToolResults,
                AllowWorkspaceEdits: _allowEditsCheck.IsChecked == true || _computerUseEnabled,
                WebSearch: _webSearchEnabled && _localModelCheck.IsChecked != true,
                ComputerUse: _computerUseEnabled,
                LeadRouting: CurrentView == "role:lead" && mode == "chat",
                Attachments: attSnapshot,
                Workspace: _workspacePath);

            if (interrupt || IsCurrentRoomBusy() || CurrentQueueCount() > 0 || _flushingConvKeys.Contains(convKey))
            {
                if (interrupt && _flushingConvKeys.Contains(convKey))
                {
                    ShowNotice("待发消息正在提交，输入框的草稿已保留。");
                    return;
                }
                if (!interrupt) EnqueueMessage(item, announce: true);
                ClearSubmittedDraft(attSnapshot);
                _promptInput.Focus();
                if (interrupt) await InterruptAndSendItemAsync(item);
                return;
            }

            _sendBtn.IsEnabled = false;
            string? started = await SubmitDirectMessageAsync(item);
            if (started == null) return;
            ClearSubmittedDraft(attSnapshot);
            if (started.Length == 0) return; // Moved to the pending queue.
            try { await AttachNewlyStartedRunAsync(started); }
            catch
            {
                if (convKey == CurrentConvKey()) ShowNotice("消息已发送，暂时无法刷新。请重新打开话题。", "warning");
            }
        }
        catch (Exception ex)
        {
            ShowNotice(ex.Message, "error");
            UpdateSendEnabled();
        }
        finally
        {
            _submitting.Remove(convKey);
            if (convKey == CurrentConvKey()) UpdateSendEnabled();
        }
    }

    private void EnqueueMessage(QueuedMessage item, bool announce)
    {
        string convKey = item.Room + "::" + item.Session;
        if (!_queuedByConv.TryGetValue(convKey, out var list))
        {
            list = new List<QueuedMessage>();
            _queuedByConv[convKey] = list;
        }
        list.Add(item);
        if (convKey == CurrentConvKey())
        {
            RenderQueueBar();
            UpdateSendEnabled();
        }
        if (announce)
        {
            if (convKey == CurrentConvKey())
                ShowNotice(list[0].PauseReason == null ? $"已加入待发队列，第 {list.Count} 条。" : "已排队，请先处理首条待发消息。", "info");
        }
    }

    private void ClearCurrentQueue()
    {
        string convKey = CurrentConvKey();
        if (_flushingConvKeys.Contains(convKey))
        {
            ShowNotice("正在提交，请稍后再清空队列。");
            return;
        }
        if (_queuedByConv.Remove(convKey))
        {
            RenderQueueBar();
            UpdateSendEnabled();
            ShowNotice("已清空当前会话的待发队列。", "info");
        }
    }

    private void RenderQueueBar()
    {
        string convKey = CurrentConvKey();
        if (CurrentView == "machine" || !_queuedByConv.TryGetValue(convKey, out var list) || list.Count == 0)
        {
            _queueBar.Visibility = Visibility.Collapsed;
            _queueItemsStack.Children.Clear();
            return;
        }

        bool busy = IsCurrentRoomBusy();
        bool submitting = _flushingConvKeys.Contains(convKey);
        bool paused = list[0].PauseReason != null;
        _queueTitleText.Text = $"待发 {list.Count} 条  ·  " + (submitting ? "正在提交" :
            paused ? "已暂停，请重试或编辑" : busy ? "回复结束后按顺序发送" : "准备发送");
        _queueTitleText.ToolTip = list[0].PauseReason;
        _queueItemsStack.Children.Clear();

        for (int i = 0; i < list.Count; i++)
        {
            var qItem = list[i];
            int idx = i;
            var row = new Border
            {
                Background = UiTheme.CardWhite,
                BorderBrush = UiTheme.LineBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(8, 4.5, 6, 4.5),
                Margin = new Thickness(0, 0, 0, i < list.Count - 1 ? 4 : 0),
                ToolTip = qItem.PauseReason ?? qItem.DisplayText,
            };
            var dock = new DockPanel { LastChildFill = true };

            var numPill = new Border
            {
                Background = UiTheme.CardSoft,
                BorderBrush = UiTheme.LineBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(5.5, 1, 5.5, 1),
                Margin = new Thickness(0, 0, 7, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = $"#{idx + 1}",
                    FontFamily = UiTheme.MonoFont,
                    FontSize = 10.2,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = UiTheme.InkSecondary,
                },
            };
            DockPanel.SetDock(numPill, Dock.Left);
            dock.Children.Add(numPill);

            var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            actions.IsEnabled = !submitting;
            var sendNowBtn = UiTheme.CreatePillButton(qItem.PauseReason != null ? "重试" : busy ? "插队发" : "立即发");
            sendNowBtn.Padding = new Thickness(8, 1.5, 8, 1.5);
            sendNowBtn.FontSize = 10.6;
            sendNowBtn.Margin = new Thickness(4, 0, 3, 0);
            sendNowBtn.ToolTip = busy
                ? "立即打断当前正在执行的回复，并马上发送这一条消息"
                : "立即发送这一条消息";
            if (qItem.PauseReason != null) sendNowBtn.ToolTip = qItem.PauseReason;
            sendNowBtn.Click += async (_, _) => await InterruptAndSendItemAsync(qItem);
            actions.Children.Add(sendNowBtn);

            var recallBtn = UiTheme.CreatePillButton("改字", quiet: true);
            recallBtn.Padding = new Thickness(7, 1.5, 7, 1.5);
            recallBtn.FontSize = 10.6;
            recallBtn.Foreground = UiTheme.InkSecondary;
            recallBtn.Margin = new Thickness(3, 0, 2, 0);
            recallBtn.ToolTip = "撤回到输入框修改后再发";
            recallBtn.Click += (_, _) =>
            {
                if (_flushingConvKeys.Contains(convKey) || convKey != CurrentConvKey()) return;
                if (_uploadsInFlight.ContainsKey(PendingAttachments) || _submitting.Contains(convKey))
                {
                    ShowNotice("输入框还在处理消息或附件，请稍后再试。");
                    return;
                }
                if (qItem.ReceiptUncertain && !StarryDialogChrome.Confirm(this, "将消息移回输入框？",
                    "这条消息可能已经发出。编辑后再发会创建新任务。直接点重试可以沿用原来的任务编号。", confirmLabel: "移回输入框", isDanger: false))
                    return;
                if (PendingAttachments.Concat(qItem.Attachments).Select(a => a.Id).Distinct().Count() > 4)
                {
                    ShowNotice("合并后会超过 4 个附件。请先处理输入框里的附件。");
                    return;
                }
                if (_queuedByConv.TryGetValue(convKey, out var cur))
                {
                    cur.RemoveAll(x => x.Id == qItem.Id);
                    if (cur.Count == 0) _queuedByConv.Remove(convKey);
                }
                if (!string.IsNullOrEmpty(qItem.Prompt))
                {
                    _promptInput.Text = string.IsNullOrWhiteSpace(_promptInput.Text)
                        ? qItem.Prompt
                        : _promptInput.Text.TrimEnd() + "\n" + qItem.Prompt;
                    _promptInput.Focus();
                    _promptInput.CaretIndex = _promptInput.Text.Length;
                }
                if (qItem.Attachments.Count > 0)
                {
                    foreach (var pa in qItem.Attachments)
                    {
                        if (PendingAttachments.All(x => x.Id != pa.Id)) PendingAttachments.Add(pa);
                    }
                    RenderPendingAttachments();
                }
                RenderQueueBar();
                UpdateSendEnabled();
            };
            actions.Children.Add(recallBtn);

            var delBtn = UiTheme.CreatePillButton("×", quiet: true);
            delBtn.Padding = new Thickness(6, 1, 6, 1);
            delBtn.FontSize = 11.5;
            delBtn.Foreground = UiTheme.InkMuted;
            delBtn.ToolTip = "移除这条待发消息";
            delBtn.Click += (_, _) =>
            {
                if (_flushingConvKeys.Contains(convKey)) return;
                if (_queuedByConv.TryGetValue(convKey, out var cur))
                {
                    cur.RemoveAll(x => x.Id == qItem.Id);
                    if (cur.Count == 0) _queuedByConv.Remove(convKey);
                }
                RenderQueueBar();
                UpdateSendEnabled();
            };
            actions.Children.Add(delBtn);

            DockPanel.SetDock(actions, Dock.Right);
            dock.Children.Add(actions);

            string previewText = qItem.DisplayText.Replace("\r", " ").Replace("\n", " ");
            if (qItem.Attachments.Count > 0 && !string.IsNullOrWhiteSpace(qItem.Prompt))
            {
                previewText += $"  [📎 {qItem.Attachments.Count}]";
            }
            dock.Children.Add(new TextBlock
            {
                Text = previewText,
                FontSize = 12,
                Foreground = UiTheme.InkPrimary,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });

            row.Child = dock;
            _queueItemsStack.Children.Add(row);
        }

        _queueBar.Visibility = Visibility.Visible;
    }

    private async Task<string> DispatchQueuedItemAsync(QueuedMessage item, bool useCurrentRoomState, bool queued = false)
    {
        int epoch = item.Epoch;
        string? prevId = null;
        if (useCurrentRoomState && item.Room == CurrentView && item.Session == CurrentSession)
        {
            epoch = CurrentEpoch;
            prevId = _conversationRuns.LastOrDefault(r =>
                (r["epoch"]?.GetValue<int>() ?? 0) == CurrentEpoch
                && (r["status"]?.GetValue<string>() is "done" or "partial"))?["id"]?.GetValue<string>();
        }
        else
        {
            var roomData = await Engine.GetAsync($"/api/runs?room={Uri.EscapeDataString(item.Room)}&session={Uri.EscapeDataString(item.Session)}");
            epoch = roomData["epoch"]?.GetValue<int>() ?? item.Epoch;
            var recentRuns = roomData["runs"]?.AsArray() ?? new JsonArray();
            prevId = recentRuns.OfType<JsonObject>()
                .FirstOrDefault(r => (r["epoch"]?.GetValue<int>() ?? 0) == epoch
                    && (r["status"]?.GetValue<string>() is "done" or "partial"))?["id"]?.GetValue<string>();
        }

        if (queued && PermissionsWithdrawn(item))
            throw new InvalidOperationException("权限或工作目录已改变，请用「改字」移回输入框。");
        if (epoch != item.Epoch)
            throw new InvalidOperationException("话题的上下文已更换，请先将待发消息移回输入框。");
        var payload = new JsonObject
        {
            ["request_id"] = "req_" + item.Id,
            ["mode"] = item.Mode,
            ["room"] = item.Room,
            ["role"] = item.RoleId,
            ["session"] = item.Session,
            ["epoch"] = epoch,
            ["runtime"] = "configured",
            ["local"] = item.Local,
            ["allow_cloud_tools"] = item.AllowCloudTools,
            ["allow_workspace_edits"] = item.AllowWorkspaceEdits,
            ["web_search"] = item.WebSearch,
            ["computer_use"] = item.ComputerUse,
            ["lead_routing"] = item.LeadRouting,
            ["prompt"] = item.Prompt,
        };
        if (item.Attachments.Count > 0)
        {
            var attIds = new JsonArray();
            foreach (var pa in item.Attachments) attIds.Add(pa.Id);
            payload["attachments"] = attIds;
        }
        if (!string.IsNullOrEmpty(prevId) && item.Mode is "chat" or "group" or "fanout")
        {
            payload["previous"] = prevId;
        }

        var res = await Engine.PostAsync("/api/runs", payload);
        string? acknowledged = res["id"]?.GetValue<string>();
        if (string.IsNullOrWhiteSpace(acknowledged))
            throw new IOException("本地服务没有返回任务编号。");
        return acknowledged;
    }

    private async Task AttachNewlyStartedRunAsync(string runId, bool preserveReadingPosition = false)
    {
        if (!string.IsNullOrEmpty(runId))
        {
            var created = await Engine.GetAsync($"/api/run?id={Uri.EscapeDataString(runId)}");
            bool belongsHere = created["mode"]?.GetValue<string>() == "machine"
                ? CurrentView == "machine"
                : created["room"]?.GetValue<string>() == CurrentView
                    && (created["session"]?.GetValue<string>() ?? "main") == CurrentSession;
            if (!belongsHere)
            {
                await RefreshSidebarAsync();
                return;
            }
            if (_conversationRuns.Any(r => r["id"]?.GetValue<string>() == runId)) return;
            if (_streamFinalizing && _streamRunId != null) FinalizeActiveStreamCardInPlace();
            _justSentRunId = runId;
            _conversationRuns.Add(created);
            _currentRun = created;
            ReflectCompletedRetry(created);
            _pollTimer.Interval = TimeSpan.FromMilliseconds(100);
            RenderMessages(scrollToBottom: !preserveReadingPosition || IsMessagesNearBottom());
            RenderQueueBar();
            UpdateSendEnabled();
        }
        if (_currentRun?["status"]?.GetValue<string>() is not ("running" or "waiting_pc"))
        {
            await RefreshSidebarAsync();
        }
    }

    public void EnqueuePreviewItemsForTest(string[] messages)
    {
        string convKey = CurrentConvKey();
        foreach (string msg in messages)
        {
            EnqueueMessage(new QueuedMessage(
                Id: "q_test_" + Guid.NewGuid().ToString("N")[..6],
                Room: CurrentView,
                Session: CurrentSession,
                Epoch: CurrentEpoch,
                Mode: "chat",
                RoleId: CurrentView.StartsWith("role:") ? CurrentView[5..] : "lead",
                Prompt: msg,
                DisplayText: msg,
                Local: false,
                AllowCloudTools: false,
                AllowWorkspaceEdits: false,
                WebSearch: false,
                ComputerUse: _computerUseEnabled,
                LeadRouting: false,
                Attachments: new List<PendingAttachment>()), announce: false);
        }
        RenderQueueBar();
        UpdateSendEnabled();
    }

    private Border CreateMicroActionChip(string iconKey, string label, string tooltip, Action onClick)
    {
        var tb = new TextBlock
        {
            Text = label,
            FontSize = 11.2,
            Foreground = UiTheme.InkMuted,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var icoHost = new Border
        {
            Margin = new Thickness(0, 0, 4.5, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = UiTheme.CreateVectorIcon(iconKey, UiTheme.InkMuted, 11.5),
        };
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(icoHost);
        row.Children.Add(tb);

        var chip = new Border
        {
            Background = Brushes.Transparent,
            BorderBrush = Brushes.Transparent,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(7, 3, 7, 3),
            Cursor = Cursors.Hand,
            ToolTip = tooltip,
            Child = row,
        };
        chip.MouseEnter += (_, _) =>
        {
            chip.Background = UiTheme.CardHover;
            chip.BorderBrush = UiTheme.LineBorder;
            tb.Foreground = UiTheme.InkPrimary;
            icoHost.Child = UiTheme.CreateVectorIcon(iconKey, UiTheme.InkPrimary, 11.5);
        };
        chip.MouseLeave += (_, _) =>
        {
            chip.Background = Brushes.Transparent;
            chip.BorderBrush = Brushes.Transparent;
            tb.Foreground = UiTheme.InkMuted;
            icoHost.Child = UiTheme.CreateVectorIcon(iconKey, UiTheme.InkMuted, 11.5);
        };
        chip.Focusable = true;
        System.Windows.Automation.AutomationProperties.SetName(chip, label);
        chip.PreviewKeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Enter or Key.Space) || Keyboard.Modifiers != ModifierKeys.None) return;
            e.Handled = true;
            if (!e.IsRepeat) onClick();
        };
        chip.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            onClick();
        };
        return chip;
    }

    private Border CreateCopyActionChip(string label, string textToCopy)
    {
        bool copied = false;
        var tb = new TextBlock
        {
            Text = label,
            FontSize = 11.2,
            Foreground = UiTheme.InkMuted,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var icoHost = new Border
        {
            Margin = new Thickness(0, 0, 4.5, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = UiTheme.CreateVectorIcon("copy", UiTheme.InkMuted, 11.5),
        };
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(icoHost);
        row.Children.Add(tb);

        var chip = new Border
        {
            Background = Brushes.Transparent,
            BorderBrush = Brushes.Transparent,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(7, 3, 7, 3),
            Cursor = Cursors.Hand,
            ToolTip = "一键复制到剪贴板",
            Child = row,
        };
        chip.MouseEnter += (_, _) =>
        {
            chip.Background = UiTheme.CardHover;
            chip.BorderBrush = UiTheme.LineBorder;
            if (!copied)
            {
                tb.Foreground = UiTheme.InkPrimary;
                icoHost.Child = UiTheme.CreateVectorIcon("copy", UiTheme.InkPrimary, 11.5);
            }
        };
        chip.MouseLeave += (_, _) =>
        {
            chip.Background = Brushes.Transparent;
            chip.BorderBrush = Brushes.Transparent;
            if (!copied)
            {
                tb.Foreground = UiTheme.InkMuted;
                icoHost.Child = UiTheme.CreateVectorIcon("copy", UiTheme.InkMuted, 11.5);
            }
        };
        chip.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            try { Clipboard.SetText(textToCopy ?? ""); } catch { }
            copied = true;
            tb.Text = "已复制";
            tb.Foreground = UiTheme.Lagoon;
            icoHost.Child = UiTheme.CreateVectorIcon("check", UiTheme.Lagoon, 11.5);
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                copied = false;
                tb.Text = label;
                tb.Foreground = UiTheme.InkMuted;
                icoHost.Child = UiTheme.CreateVectorIcon("copy", UiTheme.InkMuted, 11.5);
            };
            timer.Start();
        };
        return chip;
    }

    private bool AllowToolResults => _cloudToolsCheck.IsChecked == true || _allowEditsCheck.IsChecked == true || _computerUseEnabled;

    private bool PromptEnableCloudToolsContinuation() =>
        StarryDialogChrome.Confirm(
            this,
            "这次发送要带上本机工具结果吗？",
            "上一轮对话中包含本机文件或工具的结果。继续后，当前模型可以看到这些内容，也可以读取你指定的工作目录。\n\n这次授权只对这条消息生效。",
            confirmLabel: "仅允许这次发送",
            isDanger: false);

    private async Task SubmitRetryAsync(JsonObject sourceRun, bool retriedWithAuth, bool forceFlagship, string? retryMember)
    {
        if (CurrentView == "machine") return;
        string convKey = CurrentConvKey();
        if (_currentRun?["status"]?.GetValue<string>() == "running")
        {
            ShowNotice("当前回复正在进行中，稍等片刻再重新回答哦。");
            return;
        }
        ShowNotice("");
        try
        {
            string prompt = sourceRun["prompt"]?.GetValue<string>() ?? "";
            if (string.IsNullOrWhiteSpace(prompt) && sourceRun["attachments"] is not JsonArray { Count: > 0 }) return;
            string mode = sourceRun["mode"]?.GetValue<string>() ?? (CurrentView.StartsWith("group:") ? "group" : "chat");
            string roleId = sourceRun["roles"]?.AsArray()?.FirstOrDefault()?.GetValue<string>()
                ?? (CurrentView.StartsWith("role:") ? CurrentView[5..] : "lead");
            string? prevId = sourceRun["previous"]?.GetValue<string>();
            string runtime = sourceRun["runtime"]?.GetValue<string>() ?? "configured";

            var payload = new JsonObject
            {
                ["request_id"] = "req_" + Guid.NewGuid().ToString("N"),
                ["mode"] = mode,
                ["room"] = CurrentView,
                ["role"] = roleId,
                ["session"] = CurrentSession,
                ["epoch"] = CurrentEpoch,
                ["runtime"] = runtime,
                ["local"] = _localModelCheck.IsChecked == true,
                ["allow_cloud_tools"] = retriedWithAuth || AllowToolResults,
                ["allow_workspace_edits"] = _allowEditsCheck.IsChecked == true || _computerUseEnabled,
                ["web_search"] = _webSearchEnabled && _localModelCheck.IsChecked != true,
                ["computer_use"] = _computerUseEnabled,
                ["lead_routing"] = CurrentView == "role:lead" && mode == "chat",
                ["force_flagship"] = forceFlagship,
                ["prompt"] = prompt,
            };
            if (!string.IsNullOrWhiteSpace(retryMember))
            {
                payload["retry_of"] = sourceRun["id"]?.ToString();
                payload["retry_member"] = retryMember;
            }
            if (sourceRun["attachments"] is JsonArray srcAtts && srcAtts.Count > 0)
            {
                var ids = new JsonArray();
                foreach (var a in srcAtts.OfType<JsonObject>())
                {
                    string aid = a["id"]?.GetValue<string>() ?? "";
                    if (!string.IsNullOrEmpty(aid)) ids.Add(aid);
                }
                if (ids.Count > 0) payload["attachments"] = ids;
            }
            if (!string.IsNullOrEmpty(prevId) && mode is "chat" or "group" or "fanout")
            {
                payload["previous"] = prevId;
            }

            var res = await Engine.PostAsync("/api/runs", payload);
            string runId = res["id"]?.GetValue<string>() ?? "";
            await AttachNewlyStartedRunAsync(runId);
        }
        catch (Exception ex) when (!retriedWithAuth && ex.Message.Contains("上一回合包含本机工具结果"))
        {
            if (convKey == CurrentConvKey() && PromptEnableCloudToolsContinuation())
            {
                if (InCurrentContext(sourceRun)) await SubmitRetryAsync(sourceRun, true, forceFlagship, retryMember);
            }
        }
        catch (Exception ex)
        {
            ShowNotice(ex.Message);
        }
    }

    private void ApplyPointerMarkers(JsonObject response)
    {
        int seq = response["seq"]?.GetValue<int>() ?? 0;
        if (seq <= _lastPointerMarkerSeq || response["markers"] is not JsonArray markers) return;
        _lastPointerMarkerSeq = seq;
        foreach (var item in markers.OfType<JsonObject>())
        {
            ComputerUseMarkerOverlay.ShowClickRipple(item["x"]?.GetValue<int>() ?? 0,
                item["y"]?.GetValue<int>() ?? 0, item["action"]?.GetValue<string>() ?? "点击");
        }
    }

    private static readonly string[] LiveFields = { "live", "approval", "artifacts" };

    private async Task PollLiveUpdatesAsync()
    {
        MaybeRefreshInbox();
        if (_pollInFlight) return;
        _pollInFlight = true;
        int gen = _openConversationGen;
        try
        {
            bool roomHasActive = _conversationRuns.Any(r => r["status"]?.GetValue<string>() is "running" or "waiting_pc");
            bool anyRunning = roomHasActive
                || _currentRun?["status"]?.GetValue<string>() is "running" or "waiting_pc"
                || _activeRuns.Count > 0;

            // Only live output needs frequent polling, not a task waiting for another device.
            if (_conversationRuns.Any(r => r["status"]?.GetValue<string>() == "running"))
            {
                if (_pollTimer.Interval.TotalMilliseconds > 150) _pollTimer.Interval = TimeSpan.FromMilliseconds(100);
            }
            else
            {
                if (_pollTimer.Interval.TotalMilliseconds < 1000) _pollTimer.Interval = TimeSpan.FromMilliseconds(1300);
                await RefreshSidebarAsync(force: false);
                if (gen != _openConversationGen) return;
            }

            if (anyRunning)
            {
                bool justFinished = false, changed = false;
                var pending = _conversationRuns.Where(r => r["status"]?.GetValue<string>() is "running" or "waiting_pc").ToList();
                if (pending.Count == 0)
                {
                    ApplyPointerMarkers(await Engine.GetAsync($"/api/pointer-markers?since={_lastPointerMarkerSeq}"));
                }
                foreach (var old in pending)
                {
                    string rid = old["id"]!.GetValue<string>();
                    string poll = $"/api/run?id={Uri.EscapeDataString(rid)}&markers_since={_lastPointerMarkerSeq}";
                    if (old["status"]?.ToString() == "running" && old["sync_rev"] is JsonValue rev)
                        poll += "&if_running_rev=" + Uri.EscapeDataString(rev.ToString());
                    var updated = await Engine.GetAsync(poll);
                    if (gen != _openConversationGen) return;
                    if (updated["pointer_markers"] is JsonObject markers)
                    {
                        ApplyPointerMarkers(markers);
                        updated.Remove("pointer_markers");
                    }
                    // Pagination and room switches can move or replace a turn during await.
                    int idx = _conversationRuns.IndexOf(old);
                    if (idx < 0) continue;
                    if (updated["tick"]?.GetValue<bool>() == true)
                    {
                        if (updated["id"]?.ToString() != rid || old["status"]?.ToString() != "running") continue;
                        foreach (var key in LiveFields)
                        {
                            if (!updated.TryGetPropertyValue(key, out var value) || JsonNode.DeepEquals(old[key], value)) continue;
                            updated.Remove(key);
                            old[key] = value;
                            // Live deltas mutate only the pending turn. Invalidate the reference fast path.
                            _renderedTurns.Remove(rid);
                            changed = true;
                        }
                        continue;
                    }
                    if (JsonNode.DeepEquals(old, updated)) continue;
                    _conversationRuns[idx] = updated;
                    ReflectCompletedRetry(updated);
                    changed = true;
                    justFinished |= updated["status"]?.GetValue<string>() is not ("running" or "waiting_pc");
                }
                if (changed)
                {
                    _currentRun = _conversationRuns.LastOrDefault();
                    RenderMessages();
                    if (justFinished) RenderQueueBar();
                    UpdateSendEnabled();
                    RefreshPetMood();
                }
                if (justFinished)
                {
                    _pollTimer.Interval = TimeSpan.FromMilliseconds(_queuedByConv.Count > 0 ? 180 : 1300);
                    await RefreshSidebarAsync();
                    if (_meterPopup.IsOpen && !_meterShowModel) RenderMeterUsagePane();
                    if (CurrentView != "machine" && _queuedByConv.Count == 0 && _currentRun?["status"]?.GetValue<string>() is "done" or "partial")
                    {
                        _ = Task.Run(async () =>
                        {
                            // 给后台记忆/预测线程 900ms 写入缓存，随后轻量拉取展示
                            await Task.Delay(900);
                            Dispatcher.Invoke(() => { _ = RefreshNextPredictionAsync(); });
                        });
                    }
                }
            }

            if (_queuedByConv.Count > 0)
            {
                _ = TryFlushQueuedMessagesAsync();
            }
        }
        catch { }
        finally
        {
            _pollInFlight = false;
        }
    }

    private bool HasPendingWork(string key) =>
        _queuedByConv.GetValueOrDefault(key)?.Count > 0 || _flushingConvKeys.Contains(key) || _submitting.Contains(key) ||
        (_attachmentsByConversation.TryGetValue(key, out var draft) && _uploadsInFlight.ContainsKey(draft));

    private bool _changingSession;
    private async Task ChangeSessionAsync(string action)
    {
        if (CurrentView == "machine" || _changingSession) return;
        string original = CurrentConvKey();
        if (action == "reset" && HasPendingWork(original))
        {
            ShowNotice("这个话题还有附件或消息待处理，请先发送或移除，再忘掉上文。");
            return;
        }
        _changingSession = true;
        int gen = _openConversationGen;
        string room = CurrentView;
        try
        {
            var res = await Engine.PostAsync("/api/sessions", new JsonObject
            {
                ["action"] = action,
                ["room"] = CurrentView,
                ["session"] = CurrentSession,
                ["epoch"] = CurrentEpoch,
            });
            string nextSess = res["session"]?.GetValue<string>() ?? CurrentSession;
            if (gen != _openConversationGen) return;
            await OpenConversationAsync(room, nextSess);
            if (CurrentView == room && CurrentSession == nextSess) _promptInput.Focus();
        }
        catch (Exception ex) { ShowNotice(ex.Message); }
        finally { _changingSession = false; }
    }

    public async Task DeleteSessionAsync(string targetSessionId, bool skipConfirm = false)
    {
        if (CurrentView == "machine" || string.IsNullOrWhiteSpace(targetSessionId)) return;
        try
        {
            var targetMeta = _currentSessionsList.OfType<JsonObject>()
                .FirstOrDefault(s => s["id"]?.GetValue<string>() == targetSessionId);
            bool hasMessages = targetMeta?["has_messages"]?.GetValue<bool>()
                ?? (targetSessionId == CurrentSession && _conversationRuns.Count > 0);
            string sessTitle = targetMeta?["title"]?.GetValue<string>() ?? "此会话";

            string deletingRoom = CurrentView;
            string deletedKey = deletingRoom + "::" + targetSessionId;
            if (HasPendingWork(deletedKey))
            {
                ShowNotice("这个话题还有附件或消息待处理，请先发送或移除，再删除话题。");
                return;
            }
            bool hasDraft = _attachmentsByConversation.GetValueOrDefault(deletedKey)?.Count > 0 ||
                !string.IsNullOrWhiteSpace(deletedKey == CurrentConvKey() ? _promptInput.Text : _drafts.GetValueOrDefault(deletedKey));
            if ((hasMessages || hasDraft) && !skipConfirm)
            {
                _sessionPopup.IsOpen = false;
                bool ok = StarryDialogChrome.Confirm(
                    this,
                    "确认删除会话",
                    $"确定要删除会话「{sessTitle}」及其全部聊天记录和草稿吗？\n删除后无法恢复；若该会话曾同步至接力服务器，云端副本也将一并清除。");
                if (!ok) return;
            }

            if (deletingRoom != CurrentView || HasPendingWork(deletedKey)) return;
            var res = await Engine.PostAsync("/api/sessions", new JsonObject
            {
                ["action"] = "delete",
                ["room"] = CurrentView,
                ["session"] = targetSessionId,
            });
            if (Equals(_mentionsBar.Tag, deletedKey)) _selectedMentions.Clear();
            _drafts.Remove(deletedKey);
            _quickPrefixes.Remove(deletedKey);
            _mentionDrafts.Remove(deletedKey);
            _attachmentsByConversation.Remove(deletedKey);
            _queuedByConv.Remove(deletedKey);
            if (deletingRoom != CurrentView) return;

            if (targetSessionId == CurrentSession)
            {
                _sessionPopup.IsOpen = false;
                string nextSess = res["session"]?.GetValue<string>() ?? "main";
                await OpenConversationAsync(CurrentView, nextSess);
            }
            else if (res["sessions"] is JsonArray updatedSessions)
            {
                ApplySessionsDropdown(updatedSessions);
            }
            else
            {
                await OpenConversationAsync(CurrentView, CurrentSession);
            }
            await RefreshSidebarAsync();
        }
        catch (Exception ex) { ShowNotice(ex.Message); }
    }

    private async Task ToggleSessionLocalOnlyAsync(bool flag)
    {
        if (CurrentView == "machine") return;
        try
        {
            await Engine.PostAsync("/api/sessions", new JsonObject
            {
                ["action"] = "local_only",
                ["room"] = CurrentView,
                ["session"] = CurrentSession,
                ["local_only"] = flag,
            });
            var roomData = await Engine.GetAsync($"/api/runs?room={Uri.EscapeDataString(CurrentView)}&session={Uri.EscapeDataString(CurrentSession)}");
            ApplySessionsDropdown(roomData["sessions"]?.AsArray() ?? new JsonArray());
            UpdateScopeUi();
        }
        catch (Exception ex)
        {
            _sessionLocalCheck.IsChecked = !flag;
            ShowNotice(ex.Message);
        }
    }

    private readonly Dictionary<(string RunId, string ApprovalId), WrapPanel> _pendingApprovals = new();

    private async Task CancelCurrentRunAsync()
    {
        string? rid = _currentRun?["id"]?.GetValue<string>();
        if (string.IsNullOrEmpty(rid)) return;
        try
        {
            await Engine.PostAsync("/api/cancel", new JsonObject { ["run"] = rid });
            ShowNotice("⏹ 已发送急停指令，正在停止当前任务…");
            await PollLiveUpdatesAsync();
        }
        catch (Exception ex) { ShowNotice(ex.Message); }
    }

    private async Task ChooseWorkspaceFolderAsync()
    {
        var dlg = new OpenFolderDialog
        {
            Title = "选择本机工作目录",
            InitialDirectory = Directory.Exists(_workspacePath) ? _workspacePath : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        };
        if (dlg.ShowDialog(this) == true)
        {
            try
            {
                var res = await Engine.PostAsync("/api/desktop", new JsonObject
                {
                    ["action"] = "workspace",
                    ["path"] = dlg.FolderName,
                });
                _workspacePath = res["workspace"]?.GetValue<string>() ?? dlg.FolderName;
                UpdateHeaderAndMentions();
                UpdateScopeUi();
            }
            catch (Exception ex) { ShowNotice(ex.Message); }
        }
    }

    private void UpdateLiveVoiceBar(bool active, string statusOrLine)
    {
        _liveVoiceBar.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        _voiceTopBtn.Content = UiTheme.CreateIconText(
            "phone",
            active ? "通话中" : "语音",
            active ? UiTheme.Lagoon : UiTheme.InkSecondary,
            active ? UiTheme.Lagoon : UiTheme.InkSecondary,
            12.5,
            11.8,
            active ? FontWeights.SemiBold : FontWeights.Normal);
        if (active && !string.IsNullOrWhiteSpace(statusOrLine))
        {
            _liveVoiceText.Text = statusOrLine;
        }
    }

    private void ShowModalWithDepth(Window dlg)
    {
        if (dlg is UnifiedSettingsDialog or CommandPaletteDialog || !UiMotion.Enabled)
        {
            dlg.ShowDialog();
            return;
        }
        SpatialGlass.SetDepthRecede(_rootGrid, true);
        try { dlg.ShowDialog(); }
        finally { SpatialGlass.SetDepthRecede(_rootGrid, false); }
    }

    public void OpenQuickGuide()
    {
        var dlg = new QuickGuideDialog { Owner = this };
        ShowModalWithDepth(dlg);
        if (dlg.TryVoiceRequested)
        {
            _ = OpenVoiceStudioAsync();
        }
    }

    private void MaybeOpenFirstRunOnboarding()
    {
        if (_isAutoTest) return;
        if (OnboardingWizardDialog.HasCompletedBefore(Engine.DataDir)) return;

        var lead = FindRole("lead");
        string prov = (lead?["provider"]?.ToString() ?? "acp").Trim().ToLowerInvariant();
        // Preserve existing installations. File discovery by itself cannot establish a signed-in account.
        bool hasProfile = _recentRuns.Count > 0 || lead?["key_configured"]?.GetValue<bool>() == true;
        if (!hasProfile && (prov is "acp" or "codex" or "claude_code" or "deepseek_harness"))
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (IsVisible && !_isAutoTest && !OnboardingWizardDialog.HasCompletedBefore(Engine.DataDir))
                    OpenOnboardingWizard(initialStep: 0);
            }), DispatcherPriority.ApplicationIdle);
        }
        else if (!hasProfile && prov is "openai" or "grok" or "opencode")
            OpenOnboardingWizard(initialStep: 1);
    }

    public void OpenOnboardingWizard(int initialStep = 0, JsonObject? retryRun = null)
    {
        string target = retryRun?["roles"]?.AsArray().FirstOrDefault()?.ToString() ?? "lead";
        if (retryRun?["mode"]?.ToString() == "dispatch")
            target = retryRun["roles"]?.AsArray().LastOrDefault()?.ToString() ?? target;
        var dlg = new OnboardingWizardDialog(Engine, _apiPresets, Engine.DataDir, initialStep,
            retryPending: retryRun != null, targetRoleId: target, targetRoleName: FriendlyRoleName(target)) { Owner = this };
        ShowModalWithDepth(dlg);
        if (dlg.ConnectedSuccessfully)
        {
            if (dlg.UpdatedRoles != null) _roles = dlg.UpdatedRoles;
            _ = RefreshSettingsAndPresetsAfterOnboardingAsync(dlg.StarterPromptToSend,
                dlg.RetryRequested ? retryRun : null, dlg.SavedNotice);
        }
    }

    private async Task RefreshSettingsAndPresetsAfterOnboardingAsync(string? starterPrompt, JsonObject? retryRun, string notice)
    {
        int gen = _openConversationGen;
        try
        {
            var settings = await Engine.GetAsync("/api/settings");
            if (settings["roles"] is JsonArray rr) _roles = rr;
            if (settings["api_presets"] is JsonArray ap) _apiPresets = ap;
            UpdateHeaderAndMentions();
            RenderContacts();
            if (_conversationRuns.Count == 0) RenderMessages();
            ShowNotice(notice, "success");
            if (gen != _openConversationGen) return;
            if (retryRun != null)
                await RegenerateRunAsync(retryRun);
            else if (!string.IsNullOrWhiteSpace(starterPrompt))
            {
                if (CurrentView != "role:lead")
                {
                    if (!await TryOpenConversationAsync("role:lead")) return;
                    SelectDirectory("private");
                }
                // Never attach a prepared file, replay a previous task or consume an existing draft.
                if (_promptInput.Text.Length > 0 || PendingAttachments.Count > 0 || ActiveMode != "chat" ||
                    HasPendingWork(CurrentConvKey()) || AllowToolResults || _currentRun?["status"]?.ToString() is "running" or "waiting_pc")
                {
                    ShowNotice("已保留当前对话，示例消息未发送。");
                    return;
                }
                _promptInput.Text = starterPrompt;
                await SendCurrentAsync();
            }
        }
        catch (Exception ex) { ShowNotice($"已保存连接。刷新时遇到问题：{ex.Message}", "warning"); }
    }

    public async Task OpenVoiceStudioAsync()
    {
        bool firstCreate = VoiceWindow == null;
        if (VoiceWindow == null)
        {
            // Do NOT set Owner = this, so clicking MainWindow brings MainWindow to front freely without VoiceWindow blocking it!
            VoiceWindow = new VoiceStudioWindow(Engine, VoiceEngine, () => _roles, () => SetShellMode("pet"));
        }
        if (firstCreate || double.IsNaN(VoiceWindow.Left))
        {
            var work = SystemParameters.WorkArea;
            double targetLeft = IsVisible ? Left + ActualWidth - VoiceWindow.Width - 24 : work.Right - VoiceWindow.Width - 32;
            double targetTop = IsVisible ? Top + 52 : work.Top + 60;
            VoiceWindow.Left = Math.Clamp(targetLeft, work.Left + 12, Math.Max(work.Left + 12, work.Right - VoiceWindow.Width - 12));
            VoiceWindow.Top = Math.Clamp(targetTop, work.Top + 12, Math.Max(work.Top + 12, work.Bottom - VoiceWindow.Height - 12));
        }
        await VoiceWindow.RefreshStatusAsync();
        VoiceWindow.Show();
        VoiceWindow.Activate();
    }

    public void OpenRelayDialog()
    {
        var dlg = new RelayAndTabletDialog(Engine, async () => await RefreshSidebarAsync()) { Owner = this };
        ShowModalWithDepth(dlg);
    }

    private void OpenMemoryBook()
    {
        var dlg = new MemoryBookDialog(Engine, CurrentView, CurrentSession);
        ShowModalWithDepth(dlg);
    }

    public void OpenExtensionsCenter(string tab = "mcp")
    {
        var dlg = new AgentExtensionsDialog(Engine, insertText =>
        {
            _promptInput.Text = string.IsNullOrWhiteSpace(_promptInput.Text)
                ? insertText
                : _promptInput.Text.TrimEnd() + " " + insertText;
            _promptInput.Focus();
            _promptInput.CaretIndex = _promptInput.Text.Length;
        }, initialTab: tab);
        ShowModalWithDepth(dlg);
    }

    public void OpenAutomationCenter()
    {
        var dlg = new AutomationCenterDialog(Engine, _roles);
        ShowModalWithDepth(dlg);
    }

    public void OpenSafetyCenter(string tab = "diff")
    {
        var dlg = new SafetyAndDiffDialog(Engine, initialTab: tab);
        ShowModalWithDepth(dlg);
    }

    public void OpenBrowserCenter()
    {
        var dlg = new BrowserAgentDialog(Engine);
        ShowModalWithDepth(dlg);
    }

    public void OpenBatchMapReduceCenter(string tab = "files")
    {
        var dlg = new BatchMapReduceDialog(Engine, initialTab: tab) { Owner = this };
        ShowModalWithDepth(dlg);
    }

    public void OpenAutoVerifyCenter()
    {
        var dlg = new AutoVerifyDialog(Engine, _turboState["config"]?.AsObject());
        ShowModalWithDepth(dlg);
        if (dlg.DialogResult == true && dlg.SavedConfig != null)
        {
            _turboState["config"] = dlg.SavedConfig.DeepClone();
            UpdateScopeUi();
            bool on = dlg.SavedConfig["verify_enabled"]?.GetValue<bool>() == true;
            string cmd = dlg.SavedConfig["verify_cmd"]?.GetValue<string>() ?? "";
            ShowNotice(on && !string.IsNullOrWhiteSpace(cmd)
                ? $"🔁 已启用自动验证自愈闭环：{cmd}"
                : "已关闭自动验证自愈闭环。", "info");
        }
    }

    private async Task CompactCurrentContextAsync()
    {
        try
        {
            var res = await Engine.PostAsync("/api/sessions", new JsonObject
            {
                ["room"] = CurrentView,
                ["session"] = CurrentSession,
                ["action"] = "compact",
            });
            int n = res["archived_turns"]?.GetValue<int>() ?? 0;
            await OpenConversationAsync(CurrentView, CurrentSession);
            ShowNotice($"🗜 已将前 {n} 轮对话压缩为轻量上下文纪要，可继续无缝工作。", "info");
        }
        catch (Exception ex) { ShowNotice(ex.Message); }
    }

    public async Task ToggleAutoRouterAsync()
    {
        try
        {
            bool cur = _turboState["config"]?["auto_router_enabled"]?.GetValue<bool>() ?? false;
            var res = await Engine.PostAsync("/api/turbo/config", new JsonObject { ["auto_router_enabled"] = !cur });
            if (res["turbo"] is JsonObject t) _turboState = t;
            UpdateScopeUi();
            ShowNotice(!cur
                ? "⚡ 已开启智能极速分流：轻量问答/翻译自动秒切 dsv4.1 直出，重任务保留旗舰模型（支持一键用旗舰重答）。"
                : "已关闭智能极速分流，全部对话沿用角色原配模型。", "info");
        }
        catch (Exception ex)
        {
            ShowNotice("切换智能极速分流失败：" + ex.Message, "warning");
        }
    }

    public Task OpenCommandPaletteAsync()
    {
        ShowModalWithDepth(CreateCommandPalette());
        return Task.CompletedTask;
    }

    private CommandPaletteDialog CreateCommandPalette()
    {
        var dlg = new CommandPaletteDialog(
            Engine, _roles, _groups, _recentRuns,
            onOpenConversation: (room, session, turn) => _ = OpenResultAsync(room, session, turn),
            roomName: RoomDisplayName,
            onSettings: tab => OpenUnifiedSettings(tab),
            onNew: () => _ = ChangeSessionAsync("new"),
            cachedWorkflows: _turboState["workflows"]?.AsArray() ?? new JsonArray(),
            onStatus: data => _turboState = data,
            onOpenBatch: () => OpenBatchMapReduceCenter("files"),
            onRunWorkflow: (wfid, workflows) => _ = LaunchWorkflowPipelineByIdAsync(wfid, workflows),
            onSwitchRole: rid => _ = OpenResultAsync($"role:{rid}", null, null),
            onInsertSkill: tok =>
            {
                _promptInput.Text = string.IsNullOrWhiteSpace(_promptInput.Text) ? tok : _promptInput.Text.TrimEnd() + " " + tok;
                _promptInput.Focus();
                _promptInput.CaretIndex = _promptInput.Text.Length;
            },
            onOpenAutoVerify: OpenAutoVerifyCenter,
            onToggleAutoRouter: () => _ = ToggleAutoRouterAsync(),
            onOpenCenter: kind =>
            {
                switch (kind)
                {
                    case "mcp": OpenExtensionsCenter("mcp"); break;
                    case "diff": OpenSafetyCenter("diff"); break;
                    case "auto": OpenAutomationCenter(); break;
                    case "browser": OpenBrowserCenter(); break;
                    case "inbox": SetDrawer("inbox"); break;
                    case "hub": ToggleStarryHub(); break;
                    case "compact": _ = CompactCurrentContextAsync(); break;
                }
            });
        dlg.Owner = this;
        return dlg;
    }

    private async Task OpenResultAsync(string room, string? session, string? turn)
    {
        if (!await TryOpenConversationAsync(room, session)) return;
        int gen = _openConversationGen;
        if (room.StartsWith("role:") || room.StartsWith("group:"))
            SelectDirectory(room.StartsWith("group:") ? "groups" : "private");
        if (string.IsNullOrEmpty(turn)) { _promptInput.Focus(); return; }
        if (_deferredTurns != 0 && !_renderedTurnNodes.ContainsKey(turn) &&
            _conversationRuns.Any(r => r["id"]?.ToString() == turn))
            RevealHistory(_deferredTurns, keepAnchor: false);
        // Collect older pages before building visuals, to avoid re-rendering the conversation on each fetch.
        var older = new List<JsonObject>();
        bool more = _hasMoreHistory;
        string? before = _conversationRuns.FirstOrDefault()?["id"]?.ToString();
        string? start = before;
        try
        {
            while (!_renderedTurnNodes.ContainsKey(turn) && more && before != null && older.Count < 120)
            {
                string url = $"/api/runs?detail=page&room={Uri.EscapeDataString(room)}&session={Uri.EscapeDataString(CurrentSession)}&before={Uri.EscapeDataString(before)}";
                JsonObject reply;
                try { reply = await Engine.GetAsync(url); }
                catch (Exception) when (gen == _openConversationGen)
                {
                    await Task.Delay(120);
                    if (gen != _openConversationGen) return;
                    reply = await Engine.GetAsync(url);
                }
                if (gen != _openConversationGen || _conversationRuns.FirstOrDefault()?["id"]?.ToString() != start) return;
                var batch = reply["runs"]?.AsArray() ?? new JsonArray();
                more = batch.Count >= 30;
                older.AddRange(batch.OfType<JsonObject>());
                before = batch.LastOrDefault()?["id"]?.ToString();
                if (batch.Any(x => x?["id"]?.ToString() == turn)) break;
            }
        }
        catch { if (gen == _openConversationGen) await PreviewOldMatchAsync(turn, gen); return; }
        if (!_renderedTurnNodes.ContainsKey(turn) && !older.Any(r => r["id"]?.ToString() == turn))
        {
            await PreviewOldMatchAsync(turn, gen);
            return;
        }
        if (older.Count > 0)
        {
            older.Reverse();
            AddEarlierPage(older, more, keepAnchor: false);
        }
        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Loaded);
        if (gen != _openConversationGen) return;
        if (!_renderedTurnNodes.TryGetValue(turn, out var node))
        {
            ShowNotice("已打开会话，请在顶部加载更早的消息。");
            return;
        }
        _messagesScroll.UpdateLayout();
        if (!node.IsDescendantOf(_messagesScroll)) return;
        var point = node.TranslatePoint(new Point(), _messagesScroll);
        _messagesScroll.ScrollToVerticalOffset(Math.Max(0, _messagesScroll.VerticalOffset + point.Y - 18));
        if (UiMotion.Enabled)
            node.BeginAnimation(OpacityProperty, new DoubleAnimation(.5, 1, TimeSpan.FromMilliseconds(280)) { FillBehavior = FillBehavior.Stop });
    }

    // A search hit can be years back. Show that turn alone instead of building thousands of WPF elements.
    private async Task PreviewOldMatchAsync(string turn, int generation)
    {
        try
        {
            var entry = await Engine.GetAsync("/api/run?id=" + Uri.EscapeDataString(turn));
            if (generation != _openConversationGen || !IsVisible) return;
            string prompt = entry["prompt"]?.ToString() ?? "";
            string answer = entry["result"]?.ToString() ?? "";
            if (string.IsNullOrWhiteSpace(answer) && entry["events"] is JsonArray events)
                answer = string.Join("\n\n", events.OfType<JsonObject>()
                    .Where(ev => ev["phase"]?.ToString() is "group" or "chat" or "finish" or "work")
                    .Select(ev => ev["text"]?.ToString()));
            var dialog = new Window { Owner = this };
            string error = entry["error"]?.ToString() ?? "";
            if (!string.IsNullOrWhiteSpace(error) && !answer.Contains(error))
                answer = (answer + "\n\n" + error).Trim();
            string room = entry["room"]?.ToString() ?? "";
            string title = room.StartsWith("role:") || room.StartsWith("group:") ? RoomDisplayName(room) : "本机任务";
            var (_, body) = StarryDialogChrome.WrapWindow(dialog, title + "  ·  历史消息",
                Math.Min(680, SystemParameters.WorkArea.Width), Math.Min(520, SystemParameters.WorkArea.Height - 125));
            var preview = new TextBox { IsReadOnly = true, Text = prompt + "\n\n" + answer,
                Foreground = UiTheme.InkPrimary, FontSize = 13.5, Background = Brushes.Transparent,
                TextWrapping = TextWrapping.Wrap, BorderThickness = new Thickness(0) };
            body.Children.Add(preview);
            dialog.PreviewKeyDown += (_,e) => { if (e.Key == Key.Escape) dialog.Close(); };
            dialog.ShowDialog();
        }
        catch { if (generation == _openConversationGen) ShowNotice("未能读取这条历史消息，请重试。"); }
    }

    private async Task LaunchWorkflowPipelineByIdAsync(string workflowId, JsonArray workflows)
    {
        var wf = workflows.OfType<JsonObject>().FirstOrDefault(w => w["id"]?.GetValue<string>() == workflowId);
        if (wf == null) return;
        var launchDlg = new WorkflowLaunchDialog(wf);
        ShowModalWithDepth(launchDlg);
        if (launchDlg.DialogResult != true || string.IsNullOrWhiteSpace(launchDlg.GoalText)) return;

        try
        {
            if (CurrentView != "role:lead" && !await TryOpenConversationAsync("role:lead")) return;
            var payload = new JsonObject
            {
                ["request_id"] = "wf_" + Guid.NewGuid().ToString("N"),
                ["mode"] = "pipeline",
                ["workflow_id"] = workflowId,
                ["room"] = "role:lead",
                ["session"] = CurrentSession,
                ["epoch"] = CurrentEpoch,
                ["runtime"] = "configured",
                ["local"] = _localModelCheck.IsChecked == true,
                ["allow_cloud_tools"] = AllowToolResults,
                ["allow_workspace_edits"] = _allowEditsCheck.IsChecked == true || _computerUseEnabled,
                ["web_search"] = _webSearchEnabled && _localModelCheck.IsChecked != true,
                ["computer_use"] = _computerUseEnabled,
                ["prompt"] = launchDlg.GoalText,
            };
            var res = await Engine.PostAsync("/api/runs", payload);
            string runId = res["id"]?.GetValue<string>() ?? "";
            if (!string.IsNullOrEmpty(runId))
            {
                await AttachNewlyStartedRunAsync(runId);
                ShowNotice($"🔗 已启动多角色流水线「{wf["name"]?.GetValue<string>()}」！", "info");
            }
        }
        catch (Exception ex)
        {
            ShowNotice("启动多角色流水线失败：" + ex.Message, "warning");
        }
    }

    public BatchMapReduceDialog CreateBatchDialogForTest() => new(Engine, "files");

    public Task<CommandPaletteDialog> CreatePaletteDialogForTestAsync() => Task.FromResult(CreateCommandPalette());

    private async Task OpenContextRefMenuAsync(Button anchor)
    {
        var cm = new ContextMenu
        {
            Background = UiTheme.CardWhite,
            Foreground = UiTheme.InkPrimary,
            BorderBrush = UiTheme.LineStrong,
            MaxHeight = 420,
        };
        void AddInsertItem(string header, string token, Brush? fg = null)
        {
            var mi = new MenuItem { Header = header, Foreground = fg ?? UiTheme.InkPrimary };
            mi.Click += (_, _) =>
            {
                _promptInput.Text = string.IsNullOrWhiteSpace(_promptInput.Text)
                    ? token
                    : _promptInput.Text.TrimEnd() + " " + token;
                _promptInput.Focus();
                _promptInput.CaretIndex = _promptInput.Text.Length;
            };
            cm.Items.Add(mi);
        }

        try
        {
            var skData = await Engine.GetAsync("/api/agent-skills");
            var skills = skData["skills"]?.AsArray() ?? new JsonArray();
            if (skills.Count > 0)
            {
                cm.Items.Add(new MenuItem { Header = "—— 🧩 Skills 技能 SOP ——", IsEnabled = false, Foreground = UiTheme.InkMuted });
                foreach (var s in skills.OfType<JsonObject>().Take(8))
                {
                    string sid = s["id"]?.GetValue<string>() ?? "";
                    string sname = s["name"]?.GetValue<string>() ?? sid;
                    AddInsertItem($"/{sid}  ·  {sname}", $"/{sid} ", UiTheme.InkPrimary);
                }
            }

            cm.Items.Add(new Separator());
            AddInsertItem("@kb:关键词  ·  检索本地知识库（RAG）", "@kb:", UiTheme.InkPrimary);

            var wsData = await Engine.GetAsync("/api/workspace-files");
            var files = wsData["files"]?.AsArray() ?? new JsonArray();
            if (files.Count > 0)
            {
                cm.Items.Add(new Separator());
                cm.Items.Add(new MenuItem { Header = "—— 📂 当前工作区文件（点击引用） ——", IsEnabled = false, Foreground = UiTheme.InkMuted });
                foreach (var f in files.Take(16))
                {
                    string fp = f?.GetValue<string>() ?? "";
                    if (!string.IsNullOrEmpty(fp))
                    {
                        string tok = fp.Contains(' ') ? $"@\"{fp}\" " : $"@{fp} ";
                        AddInsertItem($"@{fp}", tok);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            AddInsertItem("加载上下文清单失败：" + ex.Message, "", UiTheme.DangerText);
        }

        cm.PlacementTarget = anchor;
        cm.IsOpen = true;
    }

    private VoiceCallerProfile ResolveVoiceCallerProfile()
    {
        return Dispatcher.CheckAccess()
            ? ResolveVoiceCallerProfileOnUi()
            : Dispatcher.Invoke(ResolveVoiceCallerProfileOnUi);
    }

    private VoiceCallerProfile ResolveVoiceCallerProfileOnUi()
    {
        string targetRoom = CurrentView.StartsWith("role:") ? CurrentView : "role:lead";
        string roleId = targetRoom.Length > 5 ? targetRoom[5..] : "lead";
        var roleObj = _roles.OfType<JsonObject>()
            .FirstOrDefault(r => string.Equals(r["id"]?.GetValue<string>(), roleId, StringComparison.OrdinalIgnoreCase))
            ?? _roles.OfType<JsonObject>().FirstOrDefault(r => string.Equals(r["id"]?.GetValue<string>(), "lead", StringComparison.OrdinalIgnoreCase));

        string resolvedId = roleObj?["id"]?.GetValue<string>() ?? "lead";
        string displayName = roleObj?["name"]?.GetValue<string>() ?? "总管";
        string avatarId = roleObj?["avatar"]?.GetValue<string>() ?? resolvedId;
        string modelLabel = roleObj?["model"]?.GetValue<string>() ?? "";
        if (string.IsNullOrWhiteSpace(modelLabel))
        {
            modelLabel = roleObj?["provider"]?.GetValue<string>() ?? "";
        }
        return new VoiceCallerProfile(
            Room: $"role:{resolvedId}",
            RoleId: resolvedId,
            DisplayName: displayName,
            AvatarId: avatarId,
            ModelLabel: modelLabel,
            SessionId: CurrentView == $"role:{resolvedId}" ? CurrentSession : "main",
            Local: _localModelCheck.IsChecked == true,
            SourceGeneration: _openConversationGen,
            Epoch: CurrentView == $"role:{resolvedId}" ? CurrentEpoch : null);
    }

    private async Task<VoiceTurnLaunchResult> SubmitNativeVoiceTurnAsync(VoiceCallerProfile caller, string text, bool interrupt, CancellationToken ct)
    {
        Task<VoiceTurnLaunchResult> innerTask = Dispatcher.CheckAccess()
            ? SubmitNativeVoiceTurnOnUiAsync(caller, text, interrupt, ct)
            : await Dispatcher.InvokeAsync(() => SubmitNativeVoiceTurnOnUiAsync(caller, text, interrupt, ct));
        return await innerTask;
    }

    private async Task<VoiceTurnLaunchResult> SubmitNativeVoiceTurnOnUiAsync(VoiceCallerProfile caller, string text,
        bool interrupt, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        const string changed = "话题或本地模式已切换，刚才的语音未发送。";
        if (caller.SourceGeneration is int original && original != _openConversationGen)
            throw new InvalidOperationException(changed);
        if (CurrentView != caller.Room && !await TryOpenConversationAsync(caller.Room, caller.SessionId))
            throw new InvalidOperationException(changed);
        int gen = _openConversationGen;
        void CheckTarget()
        {
            ct.ThrowIfCancellationRequested();
            if (gen != _openConversationGen || CurrentView != caller.Room || CurrentSession != caller.SessionId ||
                caller.Epoch is int epoch && epoch != CurrentEpoch || caller.Local != (_localModelCheck.IsChecked == true))
                throw new InvalidOperationException(changed);
        }
        CheckTarget();

        // 若当前有上一轮仍在运行且允许插话打断，先快速停止并等待槽位释放
        if (interrupt && IsCurrentRoomBusy())
        {
            string? activeId = _conversationRuns.LastOrDefault(r =>
                (r["epoch"]?.GetValue<int>() ?? 0) == CurrentEpoch
                && (r["status"]?.GetValue<string>() is "running" or "waiting_pc"))?["id"]?.GetValue<string>();
            if (!string.IsNullOrEmpty(activeId))
            {
                await Engine.PostAsync("/api/cancel", new JsonObject { ["run"] = activeId });
                using var stopping = CancellationTokenSource.CreateLinkedTokenSource(ct);
                stopping.CancelAfter(TimeSpan.FromSeconds(3));
                bool stopped = false;
                try
                {
                    while (!stopping.IsCancellationRequested)
                    {
                        await Task.Delay(100, stopping.Token);
                        CheckTarget();
                        JsonObject st;
                        try { st = await Engine.GetAsync($"/api/run?id={Uri.EscapeDataString(activeId)}", stopping.Token); }
                        catch (Exception ex) when (ex is not OperationCanceledException) { continue; }
                        if (st["status"]?.ToString() is "done" or "partial" or "failed" or "cancelled" or "canceled")
                        {
                            stopped = true;
                            break;
                        }
                    }
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
                ct.ThrowIfCancellationRequested();
                if (!stopped) throw new InvalidOperationException("还没确认上一轮已停止，请稍后再说。");
            }
        }

        CheckTarget();
        string? prevId = _conversationRuns.LastOrDefault(r =>
            (r["epoch"]?.GetValue<int>() ?? 0) == CurrentEpoch
            && (r["status"]?.GetValue<string>() is "done" or "partial"))?["id"]?.GetValue<string>();

        var payload = new JsonObject
        {
            ["request_id"] = "vreq_" + Guid.NewGuid().ToString("N"),
            ["mode"] = "chat",
            ["room"] = caller.Room,
            ["role"] = caller.RoleId,
            ["session"] = CurrentSession,
            ["epoch"] = CurrentEpoch,
            ["runtime"] = "configured",
            ["local"] = _localModelCheck.IsChecked == true,
            ["allow_cloud_tools"] = AllowToolResults,
            ["allow_workspace_edits"] = _allowEditsCheck.IsChecked == true || _computerUseEnabled,
            ["web_search"] = _webSearchEnabled && _localModelCheck.IsChecked != true,
            ["computer_use"] = _computerUseEnabled,
            ["lead_routing"] = caller.Room == "role:lead",
            ["voice_mode"] = true,
            ["prompt"] = text,
        };
        if (!string.IsNullOrEmpty(prevId))
        {
            payload["previous"] = prevId;
        }

        JsonObject res;
        try
        {
            res = await Engine.PostAsync("/api/runs", payload);
        }
        catch (Exception ex) when (ex.Message.Contains("上一回合包含本机工具结果"))
        {
            CheckTarget();
            if (!PromptEnableCloudToolsContinuation())
                throw new InvalidOperationException("已取消，本次语音没有继续发送。");
            CheckTarget();
            if (payload["computer_use"]?.GetValue<bool>() == true && !_computerUseEnabled ||
                payload["allow_workspace_edits"]?.GetValue<bool>() == true && !_computerUseEnabled && _allowEditsCheck.IsChecked != true)
                throw new InvalidOperationException("工具权限已更改，请重新发送。");
            payload["allow_cloud_tools"] = true;
            res = await Engine.PostAsync("/api/runs", payload);
        }

        string runId = res["id"]?.GetValue<string>() ?? "";
        if (!string.IsNullOrEmpty(runId) && !ct.IsCancellationRequested)
        {
            try { await AttachNewlyStartedRunAsync(runId); }
            catch { ShowNotice("语音任务已提交，暂时无法刷新对话。", "warning"); }
        }
        return new VoiceTurnLaunchResult(runId, caller.RoleId, caller.DisplayName);
    }

    private async Task PersistLastVoiceSummaryAsync()
    {
        // 原生主管直连模式中每一轮都直接发生在真实聊天流里，不再生成割裂的「会议记录/通话纪要」
        if (!VoiceEngine.ShouldPersistCallSummary) return;
        var (durSec, lines) = VoiceEngine.ConsumeCallRecord();
        if (lines.Count == 0) return;
        try
        {
            var arr = new JsonArray();
            foreach (var (spk, txt) in lines)
            {
                arr.Add(new JsonObject { ["speaker"] = spk, ["text"] = txt });
            }
            var res = await Engine.PostAsync("/api/voice/summary", new JsonObject
            {
                ["duration_sec"] = durSec,
                ["lines"] = arr,
                ["room"] = "role:lead",
                ["save_memory"] = true,
            });
            if (res["saved"]?.GetValue<bool>() == true)
            {
                ShowNotice("📞 本次语音通话纪要已自动存入「总管」聊天记录！");
                await RefreshSidebarAsync();
                if (CurrentView == "role:lead")
                {
                    await OpenConversationAsync("role:lead", CurrentSession);
                }
            }
        }
        catch { }
    }

    private void OpenCharacterDossierDialog(JsonObject roleObj)
    {
        string rid = roleObj["id"]?.GetValue<string>() ?? "lead";
        string rName = roleObj["name"]?.GetValue<string>() ?? rid;
        string rDesc = roleObj["description"]?.GetValue<string>() ?? "";
        string rAv = roleObj["avatar"]?.GetValue<string>() ?? rid;
        string rProv = roleObj["provider"]?.GetValue<string>() ?? "";
        string rModel = roleObj["model"]?.GetValue<string>() ?? "";
        string rSys = roleObj["system"]?.GetValue<string>() ?? "";
        var skills = roleObj["skills"]?.AsArray() ?? new JsonArray();
        var tools = roleObj["tools"]?.AsArray() ?? new JsonArray();

        var win = new Window();
        var (_, body) = StarryDialogChrome.WrapWindow(win, $"🎭 {rName} · 角色档案卡", 560, 620);
        if (IsVisible) win.Owner = this;

        // 顶部 2.5D 头像与身份名片
        var heroDock = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        var miniCard = new LivingCharacterCard25D(rAv, rName, FriendlyRoleBadge(rid, roleObj), width: 146, height: 134, avatarSize: 60, compact: true)
        {
            Margin = new Thickness(0, 0, 14, 0),
        };
        DockPanel.SetDock(miniCard, Dock.Left);
        heroDock.Children.Add(miniCard);

        var metaStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        metaStack.Children.Add(new TextBlock
        {
            Text = rName,
            FontSize = 18,
            FontWeight = FontWeights.Bold,
            Foreground = UiTheme.InkPrimary,
        });
        metaStack.Children.Add(new TextBlock
        {
            Text = rDesc,
            FontSize = 12.6,
            Foreground = UiTheme.InkSecondary,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 19,
            Margin = new Thickness(0, 4, 0, 8),
        });
        var tagWrap = new WrapPanel();
        string provLabel = rProv == "opencode" ? "OpenCode Go" : rProv == "acp" ? "Antigravity" : rProv == "codex" ? "Codex" : rProv;
        var bModel = UiTheme.CreateBadge($"⚡ {provLabel} · {(string.IsNullOrEmpty(rModel) ? "默认模型" : rModel)}", UiTheme.SpruceSoft, UiTheme.Lagoon, UiTheme.BrushHex("#283448"));
        bModel.Margin = new Thickness(0, 0, 6, 4);
        tagWrap.Children.Add(bModel);
        var bTools = UiTheme.CreateBadge(
            tools.Count > 0 ? $"🧰 内置干活工具 ({tools.Count} 项) + 电脑操控" : "💬 专注对话与创意陪伴（可随时开联网/电脑操控）",
            UiTheme.CardSoft,
            UiTheme.InkSecondary,
            UiTheme.LineBorder);
        bTools.Margin = new Thickness(0, 0, 6, 4);
        tagWrap.Children.Add(bTools);
        metaStack.Children.Add(tagWrap);
        heroDock.Children.Add(metaStack);
        body.Children.Add(heroDock);

        // 专属技能卡区
        if (skills.Count > 0)
        {
            body.Children.Add(StarryDialogChrome.Label("✦ 拿手绝活与专属技能"));
            foreach (var sNode in skills)
            {
                string sText = sNode?.GetValue<string>()?.Trim() ?? "";
                if (string.IsNullOrEmpty(sText)) continue;
                body.Children.Add(new Border
                {
                    Background = UiTheme.CardWhite,
                    BorderBrush = UiTheme.LineBorder,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(11),
                    Padding = new Thickness(12, 8, 12, 8),
                    Margin = new Thickness(0, 0, 0, 6),
                    Child = new TextBlock
                    {
                        Text = "✦ " + sText,
                        FontSize = 12.3,
                        Foreground = UiTheme.InkPrimary,
                        TextWrapping = TextWrapping.Wrap,
                        LineHeight = 18.5,
                    },
                });
            }
        }

        // 完整性格人设档案正文
        body.Children.Add(StarryDialogChrome.Label("📜 完整角色卡与性格档案"));
        body.Children.Add(new Border
        {
            Background = UiTheme.CardWhite,
            BorderBrush = SpatialGlass.GlassRimBrush(54, 16),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(14, 12, 14, 12),
            Margin = new Thickness(0, 2, 0, 12),
            Child = UiTheme.CreateMarkdownElement(rSys, UiTheme.InkPrimary, 12.8),
        });

        // 底部按钮：直接开聊 + 编辑人设
        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var editBtn = UiTheme.CreatePillButton("✏️ 编辑人设与模型");
        editBtn.Margin = new Thickness(0, 0, 8, 0);
        editBtn.Click += (_, _) =>
        {
            win.Close();
            OpenRoleEditor(false, false, rid);
        };
        var chatBtn = UiTheme.CreatePillButton($"💬 和 {rName} 聊天", primary: true);
        chatBtn.Click += async (_, _) =>
        {
            win.Close();
            await OpenConversationAsync("role:" + rid);
        };
        footer.Children.Add(editBtn);
        footer.Children.Add(chatBtn);
        body.Children.Add(footer);
        ShowModalWithDepth(win);
    }

    private bool _sidebarVisible = true;
    private StackPanel? _topMenusPanel;

    private Border BuildTopMenuBar()
    {
        var bar = new Border
        {
            Background = UiTheme.SurfaceTopBar,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(10, 0, 4, 0),
        };
        var dock = new DockPanel { VerticalAlignment = VerticalAlignment.Stretch };

        // 右侧：原生窗口控制按钮
        var winBtns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        _minWinBtn = CreateCaptionButton("—", false, () => WindowState = WindowState.Minimized);
        _maxWinBtn = CreateCaptionButton("□", false, () =>
        {
            if (ShellMode == "compact") SetShellMode("main");
            else WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        });
        var closeBtn = CreateCaptionButton("✕", true, Close);
        winBtns.Children.Add(_minWinBtn);
        winBtns.Children.Add(_maxWinBtn);
        winBtns.Children.Add(closeBtn);
        DockPanel.SetDock(winBtns, Dock.Right);
        dock.Children.Add(winBtns);

        // 左侧：图二同款极简简体中文顶部菜单栏（星穹小伴 / 工作区 / 视图 / 窗口）
        var menus = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        _topMenusPanel = menus;

        Button MakeTopMenu(string label, Func<ContextMenu> buildMenu)
        {
            var btn = new Button
            {
                Content = label,
                FontSize = 11.4,
                Foreground = UiTheme.InkMuted,
                Opacity = 0.84,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(7, 3, 7, 3),
                Margin = new Thickness(0, 0, 1, 0),
                Cursor = Cursors.Hand,
                VerticalAlignment = VerticalAlignment.Center,
            };
            btn.Template = CreateMenuButtonTemplate();
            WindowChrome.SetIsHitTestVisibleInChrome(btn, true);
            btn.Click += (_, _) =>
            {
                var cm = buildMenu();
                cm.PlacementTarget = btn;
                cm.Placement = PlacementMode.Bottom;
                cm.IsOpen = true;
            };
            return btn;
        }

        ContextMenu NewDarkMenu() => new()
        {
            Background = UiTheme.CardWhite,
            Foreground = UiTheme.InkPrimary,
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(4),
        };

        MenuItem Item(string header, Action onClick, string? shortcut = null, Brush? fg = null)
        {
            var mi = new MenuItem
            {
                Header = header,
                InputGestureText = shortcut ?? "",
                Foreground = fg ?? UiTheme.InkPrimary,
            };
            mi.Click += (_, _) => onClick();
            return mi;
        }

        // 1. 星穹小伴
        menus.Children.Add(MakeTopMenu("星穹小伴", () =>
        {
            var cm = NewDarkMenu();
            cm.Items.Add(Item("新建对话", () => _ = ChangeSessionAsync("new"), "Ctrl+N"));
            cm.Items.Add(Item("新建助手…", OpenQuickCreateBot));
            cm.Items.Add(Item("新建协作群聊…", () => OpenGroupEditor(null)));
            cm.Items.Add(new Separator());
            cm.Items.Add(Item("订阅与模型管理…", () => OpenUnifiedSettings("subscriptions"), null, UiTheme.Lagoon));
            cm.Items.Add(Item("子智能体并发调度…", () => OpenUnifiedSettings("subagents")));
            cm.Items.Add(Item("图片生成设置…", () => OpenUnifiedSettings("image_gen")));
            cm.Items.Add(Item("设置…", () => OpenUnifiedSettings("general"), "Ctrl+,"));
            cm.Items.Add(Item("快捷指令面板", () => _ = OpenCommandPaletteAsync(), "Ctrl+K"));
            cm.Items.Add(new Separator());
            cm.Items.Add(Item("新手引导与模型连接…", () => OpenOnboardingWizard(0), null, UiTheme.Lagoon));
            cm.Items.Add(Item("使用指南", OpenQuickGuide));
            cm.Items.Add(Item("退出星穹小伴", ForceRealExit, null, UiTheme.DangerText));
            return cm;
        }));

        // 2. 工作区
        menus.Children.Add(MakeTopMenu("工作区", () =>
        {
            var cm = NewDarkMenu();
            cm.Items.Add(Item("打开 Bot 的电脑", ToggleCloudPcView, null, UiTheme.Emerald));
            cm.Items.Add(Item("P2P 加密群聊…", OpenP2pChatDialog, null, UiTheme.InkPrimary));
            cm.Items.Add(new Separator());
            cm.Items.Add(Item("选择工作目录…", () => _ = ChooseWorkspaceFolderAsync()));
            cm.Items.Add(Item("文件修改与回滚记录", () => OpenSafetyCenter("diff")));
            cm.Items.Add(Item("批量处理", () => OpenBatchMapReduceCenter()));
            cm.Items.Add(Item("定时任务管理", OpenAutomationCenter));
            cm.Items.Add(new Separator());
            cm.Items.Add(Item("扩展工具、技能与项目规则", () => OpenExtensionsCenter("mcp")));
            cm.Items.Add(Item("导入本地会话（Codex / Claude / DSH / Antigravity）…", OpenSessionImportDialog, null, UiTheme.Lagoon));
            cm.Items.Add(Item("一键导入其他 Agent 插件…", () => OpenExtensionsCenter("import"), null, UiTheme.Lagoon));
            cm.Items.Add(Item("后台浏览器自动化", OpenBrowserCenter));
            cm.Items.Add(Item("自动测试与验证", OpenAutoVerifyCenter));
            cm.Items.Add(Item("智能模型分流开关", () => _ = ToggleAutoRouterAsync()));
            cm.Items.Add(Item("本地目录工具", () => _ = OpenConversationAsync("machine")));
            return cm;
        }));

        // 3. 视图
        menus.Children.Add(MakeTopMenu("视图", () =>
        {
            var cm = NewDarkMenu();
            var toggleSide = new MenuItem
            {
                Header = "显示左侧 Bot 列表",
                IsCheckable = true,
                IsChecked = _sidebarSurface.IsHitTestVisible,
                Foreground = UiTheme.InkPrimary,
            };
            toggleSide.Click += (_, _) => ToggleSidebar();
            cm.Items.Add(toggleSide);
            cm.Items.Add(Item(UiTheme.IsLightTheme ? "切换到深色模式" : "切换到浅色模式", () => ApplyThemeMode(!UiTheme.IsLightTheme)));
            cm.Items.Add(Item("任务进度    Ctrl+J", () => SetDrawer(_drawerKind == "inbox" ? "" : "inbox")));
            cm.Items.Add(Item("产物与成员详情", () =>
            {
                _detailRun = _currentRun;
                _drawerShowResult = false;
                SetDrawer(_drawerKind == "details" ? "" : "details");
            }));
            cm.Items.Add(new Separator());
            cm.Items.Add(Item("长期记忆本", OpenMemoryBook));
            cm.Items.Add(Item("权限白名单与审计日志", () => OpenSafetyCenter("permissions")));
            return cm;
        }));

        // 4. 窗口
        menus.Children.Add(MakeTopMenu("窗口", () =>
        {
            var cm = NewDarkMenu();
            cm.Items.Add(Item("小伴实时语音通话", () => _ = OpenVoiceStudioAsync()));
            cm.Items.Add(Item("切换为悬浮小宠物", () => SetShellMode("pet")));
            cm.Items.Add(Item("手机与云端 7×24 接力…", OpenRelayDialog));
            cm.Items.Add(new Separator());
            cm.Items.Add(Item("最小化", () => WindowState = WindowState.Minimized));
            cm.Items.Add(Item(WindowState == WindowState.Maximized ? "还原窗口大小" : "最大化窗口", () =>
            {
                WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
            }));
            return cm;
        }));

        DockPanel.SetDock(menus, Dock.Left);
        dock.Children.Add(menus);

        // Apple Spotlight 风格极简小窗单行顶栏（仅在 compact 模式显示：左侧雕塑小伴+标题，右侧 3 枚极净图标钮，彻底去除老旧黑框按钮堆砌）
        _compactTopBar = new Border
        {
            Visibility = Visibility.Collapsed,
            Padding = new Thickness(4, 0, 2, 0),
        };
        var compactDock = new DockPanel { LastChildFill = true, VerticalAlignment = VerticalAlignment.Center };

        Button MakeCompactIconBtn(string iconKey, string tip, Action act)
        {
            var b = UiTheme.CreatePillButton("", quiet: true);
            b.Width = 28;
            b.Height = 28;
            b.Padding = new Thickness(0);
            b.Margin = new Thickness(1, 0, 1, 0);
            b.ToolTip = tip;
            b.Content = UiTheme.CreateVectorIcon(iconKey, UiTheme.InkSecondary, 13.0);
            b.Click += (_, _) => act();
            WindowChrome.SetIsHitTestVisibleInChrome(b, true);
            return b;
        }

        var compactRightOps = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        compactRightOps.Children.Add(MakeCompactIconBtn("phone", "实时语音通话", () => _ = OpenVoiceStudioAsync()));
        compactRightOps.Children.Add(MakeCompactIconBtn("expand", "展开完整主窗口", () => SetShellMode("main")));
        compactRightOps.Children.Add(MakeCompactIconBtn("tuck", "收为桌面悬浮小伴", () => SetShellMode("pet")));
        compactRightOps.Children.Add(new Border
        {
            Width = 1,
            Height = 13,
            Background = UiTheme.LineBorder,
            Margin = new Thickness(5, 0, 3, 0),
            VerticalAlignment = VerticalAlignment.Center,
        });
        DockPanel.SetDock(compactRightOps, Dock.Right);
        compactDock.Children.Add(compactRightOps);

        var compactLeft = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        _compactAvatarHost = new Border
        {
            Margin = new Thickness(2, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new AvatarControl("lead", 22, roleId: "lead"),
        };
        _compactTitle = new TextBlock
        {
            Text = "总管",
            FontSize = 13.0,
            FontWeight = FontWeights.SemiBold,
            Foreground = UiTheme.InkPrimary,
            VerticalAlignment = VerticalAlignment.Center,
        };
        compactLeft.Children.Add(_compactAvatarHost);
        compactLeft.Children.Add(_compactTitle);
        compactDock.Children.Add(compactLeft);

        _compactTopBar.Child = compactDock;
        dock.Children.Add(_compactTopBar);

        bar.Child = dock;
        return bar;
    }

    private static ControlTemplate CreateMenuButtonTemplate()
    {
        var tpl = new ControlTemplate(typeof(Button));
        var bd = new FrameworkElementFactory(typeof(Border));
        bd.Name = "bd";
        bd.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(5));
        bd.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));
        var cp = new FrameworkElementFactory(typeof(ContentPresenter));
        cp.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        cp.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
        bd.AppendChild(cp);
        tpl.VisualTree = bd;

        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Border.BackgroundProperty, UiTheme.Dyn("UiTheme.CardHover"), "bd"));
        hover.Setters.Add(new Setter(Control.ForegroundProperty, UiTheme.Dyn("UiTheme.InkPrimary")));
        tpl.Triggers.Add(hover);
        return tpl;
    }

    private void OpenQuickCreateBot()
    {
        var dlg = new QuickCreateBotDialog(Engine, _roles, _providers, _apiPresets) { Owner = this };
        ShowModalWithDepth(dlg);
        if (dlg.OpenSubscriptionSettingsRequested)
        {
            OpenUnifiedSettings("subscriptions");
            return;
        }
        if (dlg.UpdatedRoles != null)
        {
            _roles = dlg.UpdatedRoles;
            PopulateDispatchRoleCombo();
            UpdateHeaderAndMentions();
            RenderContacts();
            if (!string.IsNullOrEmpty(dlg.CreatedRoleId))
            {
                _ = OpenConversationAsync("role:" + dlg.CreatedRoleId);
            }
        }
    }

    private Border CreateP2pSidebarCard()
    {
        bool selected = _p2pViewActive;
        var card = new Border
        {
            Background = selected ? UiTheme.SpruceSoft : Brushes.Transparent,
            BorderBrush = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(8, 6.5, 8, 6.5),
            Margin = new Thickness(0, 6, 0, 2),
            Cursor = Cursors.Hand,
            ToolTip = "零账号端到端加密多人群聊：互传原图/视频并安全共享本地 AI",
        };
        var contentShift = new TranslateTransform(0, 0);
        if (!selected)
            UiMotion.AttachSmoothHover(card, Colors.Transparent, UiTheme.CardHover.Color, contentShift, nudgePx: 1.5);

        var dock = new DockPanel { RenderTransform = contentShift };
        var iconBox = new Border
        {
            Width = 28,
            Height = 28,
            CornerRadius = new CornerRadius(8),
            Background = UiTheme.CardSoft,
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 9, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = UiTheme.CreateVectorIcon("lock", selected ? UiTheme.InkPrimary : UiTheme.InkSecondary, 13.5),
        };
        DockPanel.SetDock(iconBox, Dock.Left);
        dock.Children.Add(iconBox);

        if (_p2pOnlineCount > 1 || _p2pHasRoom)
        {
            var badgeRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            badgeRow.Children.Add(new Ellipse
            {
                Width = 5.5,
                Height = 5.5,
                Fill = _p2pOnlineCount > 1 ? UiTheme.Emerald : UiTheme.InkMuted,
                Margin = new Thickness(0, 0, 4, 0),
                VerticalAlignment = VerticalAlignment.Center,
            });
            if (_p2pOnlineCount > 1)
            {
                badgeRow.Children.Add(new TextBlock
                {
                    Text = $"{_p2pOnlineCount}",
                    FontSize = 10.6,
                    Foreground = UiTheme.InkMuted,
                    VerticalAlignment = VerticalAlignment.Center,
                });
            }
            DockPanel.SetDock(badgeRow, Dock.Right);
            dock.Children.Add(badgeRow);
        }

        var textCol = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        textCol.Children.Add(new TextBlock
        {
            Text = "P2P 加密群",
            FontSize = 12.6,
            FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = selected ? UiTheme.InkPrimary : UiTheme.InkSecondary,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        if (_p2pOnlineCount > 1)
        {
            textCol.Children.Add(new TextBlock
            {
                Text = $"{_p2pOnlineCount} 人直连 · {_p2pSandboxTag}",
                FontSize = 10.4,
                Foreground = UiTheme.InkMuted,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
        }
        dock.Children.Add(textCol);

        card.Child = dock;
        WireContact(card, "P2P 加密群聊", () => { EnterP2pView(); return Task.CompletedTask; });
        return card;
    }

    public void EnterP2pView()
    {
        if (ShellMode != "main") SetShellMode("main");
        if (_floatingSidebar && _sidebarSurface.IsHitTestVisible) PositionSidebar(0);
        if (!_p2pViewActive)
        {
            ++_openConversationGen;
            _openRequest?.Cancel();
            _openingRoom.Visibility = Visibility.Collapsed;
            _p2pViewActive = true;
            _stageGrid.Visibility = Visibility.Collapsed;
            _p2pView.Visibility = Visibility.Visible;
            UiMotion.CrossfadeStage(_p2pView);
            RenderContacts();
        }
        _ = _p2pView.ActivateAsync();
    }

    private void ExitP2pView(bool renderSidebar = true)
    {
        if (!_p2pViewActive) return;
        _p2pViewActive = false;
        _p2pView.Deactivate();
        _p2pView.Visibility = Visibility.Collapsed;
        _stageGrid.Visibility = Visibility.Visible;
        UiMotion.CrossfadeStage(_stageGrid);
        if (renderSidebar) RenderContacts();
    }

    public void OpenP2pChatDialog() => EnterP2pView();

    internal async Task OpenP2pForTestAsync()
    {
        EnterP2pView();
        await _p2pView.ActivateAsync();
    }

    internal P2pWorkstationView P2pViewForTest => _p2pView;

    public void OpenSessionImportDialog()
    {
        var dlg = new SessionImportDialog(Engine, _roles) { Owner = this };
        ShowModalWithDepth(dlg);
        if (dlg.ImportedAny)
        {
            ShowNotice(string.IsNullOrWhiteSpace(dlg.ResultMessage) ? "已完成本地会话导入。" : dlg.ResultMessage, "success");
            _ = Dispatcher.InvokeAsync(async () =>
            {
                await RefreshSidebarAsync();
                if (!string.IsNullOrWhiteSpace(dlg.FirstRoom) && !string.IsNullOrWhiteSpace(dlg.FirstSession))
                {
                    await OpenConversationAsync(dlg.FirstRoom, dlg.FirstSession);
                }
            });
        }
    }

    private void OpenUnifiedSettings(string initialTab = "general")
    {
        var cb = new UnifiedSettingsDialog.Callbacks
        {
            OpenSubscriptionApiEditor = () => OpenRoleEditor(createNew: false, preferApiMode: true, preferCustomApi: true),
            OpenQuickCreateBot = OpenQuickCreateBot,
            OpenEditBot = rid => OpenRoleEditor(createNew: false, preferApiMode: false, overrideRoleId: rid),
            OpenSubagentPool = () => OpenUnifiedSettings("subagents"),
            OpenRelayAndTablet = OpenRelayDialog,
            OpenCloudPcConfig = () => _cloudPcView.OpenConfigDialog(),
            OpenCloudPcPane = OpenCloudPcView,
            OpenP2pChat = OpenP2pChatDialog,
            OpenExtensions = () => OpenExtensionsCenter("mcp"),
            OpenPluginImporter = () => OpenExtensionsCenter("import"),
            OpenSessionImporter = OpenSessionImportDialog,
            OnSubagentSaved = updated =>
            {
                _subagentConfig = updated;
                UpdateScopeUi();
            },
            OpenAutomations = OpenAutomationCenter,
            OpenSafetyCenter = () => OpenSafetyCenter("diff"),
            OpenWorkspacePicker = () => _ = ChooseWorkspaceFolderAsync(),
            OpenRolesJson = () => _ = Engine.PostAsync("/api/desktop", new JsonObject { ["action"] = "open_roles" }),
            GetMinimizeToTray = () => TrayService.MinimizeToTray,
            SetMinimizeToTray = v => TrayService.SetMinimizeToTray(v),
            GetGlobalHotkey = () => TrayService.GlobalHotkeyEnabled,
            SetGlobalHotkey = v => TrayService.SetGlobalHotkeyEnabled(v),
            GetHotkeyLabel = () => TrayService.ActiveHotkeyLabel,
            SetTheme = ApplyThemeMode,
            IsOffline = () => _localModelCheck.IsChecked == true,
            GetAutoStart = () => TrayService.IsAutoStartEnabled(),
            SetAutoStart = v => TrayService.SetAutoStart(v),
            GetShowSidebarDesc = () => _showSidebarDescriptions,
            SetShowSidebarDesc = v =>
            {
                _showSidebarDescriptions = v;
                TrayService.SetDisplayPreferences(v, _showFollowupSuggestions);
                RenderContacts();
            },
            GetShowFollowupChips = () => _showFollowupSuggestions,
            SetShowFollowupChips = v =>
            {
                _showFollowupSuggestions = v;
                TrayService.SetDisplayPreferences(_showSidebarDescriptions, v);
                RenderMessages(animateStage: false, scrollToBottom: false);
            },
            GetWebSearchEnabled = () => _webSearchEnabled,
            SetWebSearchEnabled = v => { _webSearchEnabled = v; UpdateScopeUi(); },
            GetComputerUseEnabled = () => _computerUseEnabled,
            SetComputerUseEnabled = v => { _computerUseEnabled = v; UpdateScopeUi(); },
            OnConnectionsUpdated = (newRoles, newPresets) =>
            {
                if (newRoles != null) _roles = newRoles;
                if (newPresets != null) _apiPresets = newPresets;
                PopulateDispatchRoleCombo();
                UpdateHeaderAndMentions();
                RenderContacts();
            },
        };
        var dlg = new UnifiedSettingsDialog(_roles, _apiPresets, _workspacePath, cb, initialTab, Engine) { Owner = this };
        ShowModalWithDepth(dlg);
    }

    public void SetTeamExpandedForTest(bool expanded)
    {
        _teamSectionExpanded = expanded;
        RenderContacts();
    }

    public void OpenAvatarCustomizer(string roleId)
    {
        string cleanId = string.IsNullOrWhiteSpace(roleId) ? "lead" : roleId.Trim();
        if (cleanId.StartsWith("role:", StringComparison.OrdinalIgnoreCase)) cleanId = cleanId[5..];
        var rObj = FindRole(cleanId);
        string rName = rObj?["name"]?.GetValue<string>() ?? (cleanId == "lead" ? "总管" : cleanId);
        string baseAv = rObj?["avatar"]?.GetValue<string>() ?? cleanId;
        var dlg = new AvatarCustomizerDialog(cleanId, rName, baseAv) { Owner = this };
        ShowModalWithDepth(dlg);
    }

    private void OpenRoleEditor(bool createNew, bool preferApiMode = false, string? overrideRoleId = null, bool preferCustomApi = false)
    {
        if (createNew)
        {
            OpenQuickCreateBot();
            return;
        }
        string? curRole = !string.IsNullOrEmpty(overrideRoleId)
            ? overrideRoleId
            : (CurrentView.StartsWith("role:") ? CurrentView[5..] : "lead");
        var dlg = new RoleEditorDialog(Engine, _roles, _providers, curRole, false, _apiPresets, preferApiMode, preferCustomApi) { Owner = this };
        ShowModalWithDepth(dlg);
        if (dlg.UpdatedRoles != null)
        {
            _roles = dlg.UpdatedRoles;
            PopulateDispatchRoleCombo();
            UpdateHeaderAndMentions();
            RenderContacts();
            // 同步刷新后端 api_presets 的已导入状态标记
            _ = Engine.GetAsync("/api/settings").ContinueWith(t =>
            {
                if (t.IsCompletedSuccessfully && t.Result["api_presets"] is JsonArray ap)
                {
                    Dispatcher.Invoke(() => _apiPresets = ap);
                }
            });
        }
    }

    private async void OpenGroupEditor(JsonObject? existing)
    {
        var dlg = new GroupEditorDialog(Engine, _roles, existing) { Owner = this };
        ShowModalWithDepth(dlg);
        if (dlg.AskLeadRequested)
        {
            if (!await TryOpenConversationAsync("role:lead")) return;
            SelectDirectory("private");
            if (_promptInput.Text.Length > 0 || PendingAttachments.Count != 0 || HasPendingWork(CurrentConvKey()))
            {
                ShowNotice("已保留总管的草稿。处理好后，可以直接告诉总管想和谁组队。", "info");
                _promptInput.Focus();
                return;
            }
            FillHeroQuickPrompt("请按我的目标挑合适的成员建一个群：");
        }
        else if (dlg.SavedGroup != null)
        {
            string gid = dlg.SavedGroup["id"]?.GetValue<string>() ?? "";
            int gen = _openConversationGen;
            try
            {
                await RefreshSidebarAsync();
                if (gen != _openConversationGen) return;
                SelectDirectory("groups");
                await OpenConversationAsync("group:" + gid);
            }
            catch (Exception ex) { ShowNotice(ex.Message, "warning"); }
        }
    }

    // =====================================================================
    // Helpers & Draft Memory
    // =====================================================================
    private void RememberDraft()
    {
        string key = CurrentView + "::" + CurrentSession;
        if (string.IsNullOrEmpty(_promptInput.Text))
        {
            _drafts.Remove(key);
            _quickPrefixes.Remove(key);
        }
        else _drafts[key] = _promptInput.Text;
    }

    private void RestoreDraft()
    {
        string key = CurrentView + "::" + CurrentSession;
        _promptInput.Text = _drafts.TryGetValue(key, out string? saved) ? saved : "";
        _promptInput.CaretIndex = _promptInput.Text.Length;
        _promptPlaceholder.Visibility = string.IsNullOrEmpty(_promptInput.Text) ? Visibility.Visible : Visibility.Collapsed;
    }

    public void ShowCrashNoticeForGuard(string msg) => ShowNotice(msg, "error");

    public void ShowNoticeForTest(string msg, string? tone = null) => ShowNotice(msg, tone);

    private void HideNoticeToast()
    {
        _toastTimer.Stop();
        _toastCard.Visibility = Visibility.Collapsed;
    }

    private void ShowNotice(string msg, string? tone = null)
    {
        if (string.IsNullOrWhiteSpace(msg))
        {
            HideNoticeToast();
            return;
        }
        string resolved = tone ?? (
            (msg.Contains("失败") || msg.Contains("错误") || msg.Contains("无法") || msg.Contains("异常") || msg.Contains("超时") || msg.Contains("崩溃") || msg.Contains("无效"))
                ? "error"
            : (msg.Contains("离线") || msg.Contains("超过") || msg.Contains("最多") || msg.Contains("请先") || msg.Contains("暂停"))
                ? "warning"
            : (msg.Contains("已保存") || msg.Contains("已完成") || msg.Contains("已记住") || msg.Contains("已切换") || msg.Contains("已复制"))
                ? "success"
            : "info"
        );

        // 2026 统一浮条度量衡：纯净中性浮层（PopupBg + 1px PopupBorder）+ 清晰主墨色正文，仅用左侧一枚极简语义图标表达成功/警告/错误
        (Brush iconFg, string iconKey) = resolved switch
        {
            "error" => (UiTheme.DangerText, "alert"),
            "warning" => (UiTheme.AmberText, "alert"),
            "success" => (UiTheme.Emerald, "check"),
            _ => (UiTheme.InkSecondary, "info"),
        };

        _toastCard.Background = UiTheme.PopupBg;
        _toastCard.BorderBrush = resolved == "error" ? UiTheme.DangerCardBorder : UiTheme.PopupBorder;
        _toastCard.CornerRadius = new CornerRadius(12);
        _toastCard.Effect = new DropShadowEffect
        {
            BlurRadius = 20,
            ShadowDepth = 4,
            Opacity = UiTheme.IsLightTheme ? 0.12 : 0.42,
            Color = Colors.Black,
        };
        _toastText.Text = UiTheme.StripDecorativeEmoji(msg);
        _toastText.Foreground = UiTheme.InkPrimary;
        _toastIconHost.Background = Brushes.Transparent;
        _toastIconHost.Child = UiTheme.CreateVectorIcon(iconKey, iconFg, 13.5);
        if (_toastCard.Visibility != Visibility.Visible)
        {
            _toastCard.Visibility = Visibility.Visible;
            UiMotion.SlideFadeIn(_toastCard, fromY: -6, fromX: 0, durationMs: 145);
        }

        _toastTimer.Stop();
        _toastTimer.Start();
    }

    private JsonObject? FindRole(string id) => _roles.OfType<JsonObject>().FirstOrDefault(r => r["id"]?.GetValue<string>() == id);
    private JsonObject? FindGroup(string id) => _groups.OfType<JsonObject>().FirstOrDefault(g => g["id"]?.GetValue<string>() == id);

    private string RoomDisplayName(string room)
    {
        if (room.StartsWith("role:")) return FindRole(room[5..])?["name"]?.GetValue<string>() ?? room[5..];
        if (room.StartsWith("group:")) return FindGroup(room[6..])?["name"]?.GetValue<string>() ?? "群聊";
        return room;
    }

    private string? LatestSnippetForRoom(string room)
    {
        var r = _recentRuns.OfType<JsonObject>().FirstOrDefault(x => x["room"]?.GetValue<string>() == room);
        if (r == null) return null;
        string s = r["last_message"]?.GetValue<string>() ?? r["snippet"]?.GetValue<string>() ?? r["prompt"]?.GetValue<string>() ?? "";
        return string.IsNullOrWhiteSpace(s) ? null : s;
    }

    // =====================================================================
    // Multimodal Attachments (Image Pick, Ctrl+V Screenshot, File Drag-Drop)
    // =====================================================================
    private async Task PickAndAttachFilesAsync()
    {
        var dlg = new OpenFileDialog
        {
            Title = "选择要发给小伴的图片、视频或文档",
            Multiselect = true,
            Filter = "图片、视频与常用文档|*.png;*.jpg;*.jpeg;*.webp;*.gif;*.bmp;*.mp4;*.mov;*.webm;*.mkv;*.avi;*.wmv;*.m4v;*.docx;*.xlsx;*.pptx;*.pdf;*.txt;*.md;*.json;*.csv;*.py;*.js;*.ts;*.cs;*.java;*.html;*.css;*.xml;*.yaml;*.yml;*.log|" +
                     "图片文件 (*.png;*.jpg;*.webp;*.gif;*.bmp)|*.png;*.jpg;*.jpeg;*.webp;*.gif;*.bmp|" +
                     "视频文件 (*.mp4;*.mov;*.webm;*.mkv;*.avi;*.wmv)|*.mp4;*.mov;*.webm;*.mkv;*.avi;*.wmv;*.m4v|" +
                     "办公文档 (*.docx;*.xlsx;*.pptx;*.pdf)|*.docx;*.xlsx;*.pptx;*.pdf|" +
                     "所有文件 (*.*)|*.*",
        };
        if (dlg.ShowDialog(this) == true && dlg.FileNames.Length > 0)
        {
            await AttachFilesAsync(dlg.FileNames);
        }
    }

    private async Task AttachClipboardImageAsync()
    {
        try
        {
            var bmpSrc = Clipboard.GetImage();
            if (bmpSrc == null) return;
            BitmapSource prepared = bmpSrc;
            if (bmpSrc.PixelWidth > 2048 || bmpSrc.PixelHeight > 2048)
            {
                double scale = Math.Min(2048.0 / bmpSrc.PixelWidth, 2048.0 / bmpSrc.PixelHeight);
                prepared = new TransformedBitmap(bmpSrc, new ScaleTransform(scale, scale));
            }
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(prepared));
            using var ms = new MemoryStream();
            encoder.Save(ms);
            byte[] pngBytes = ms.ToArray();
            string name = $"截图-{DateTime.Now:HHmmss}.png";
            await UploadAndStageAttachmentAsync(name, "image/png", pngBytes, PendingAttachments);
        }
        catch (Exception ex)
        {
            ShowNotice("粘贴截图失败：" + ex.Message);
        }
    }

    // Keep uploads bound to their original draft, including the asynchronous file read.
    private readonly Dictionary<List<PendingAttachment>, int> _uploadsInFlight = new();
    private async Task TrackUploadsAsync(List<PendingAttachment> target, Func<Task> upload)
    {
        _uploadsInFlight[target] = _uploadsInFlight.GetValueOrDefault(target) + 1;
        try
        {
            if (ReferenceEquals(target, PendingAttachments)) UpdateSendEnabled();
            await upload();
        }
        finally
        {
            if (--_uploadsInFlight[target] == 0) _uploadsInFlight.Remove(target);
            if (ReferenceEquals(target, PendingAttachments)) UpdateSendEnabled();
        }
    }

    private Task AttachFilesAsync(IEnumerable<string> paths)
    {
        ShowNotice("");
        var target = PendingAttachments;
        return TrackUploadsAsync(target, () => AttachFilesToDraftAsync(paths, target));
    }

    private async Task AttachFilesToDraftAsync(IEnumerable<string> paths, List<PendingAttachment> target)
    {
        foreach (string rawPath in paths)
        {
            if (target.Count >= 4)
            {
                ShowNotice("每次最多同时附带 4 张图片或文档哦。");
                break;
            }
            if (!File.Exists(rawPath)) continue;
            try
            {
                string fileName = System.IO.Path.GetFileName(rawPath);
                string ext = System.IO.Path.GetExtension(rawPath).ToLowerInvariant();
                string mime = GuessMimeFromExt(ext);
                long inputLimit = ext == ".bmp" ? 45_000_000L : AttachmentLimit(fileName, mime);
                byte[] bytes;
                await using (var input = new FileStream(rawPath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, true))
                {
                    if (input.Length > inputLimit)
                    {
                        ShowNotice($"「{fileName}」超过 {inputLimit / 1_000_000d:0.#} MB 上限，请先压缩或裁剪。");
                        continue;
                    }
                    bytes = new byte[(int)input.Length];
                    await input.ReadExactlyAsync(bytes);
                }
                // 自动将 BMP 转为轻巧 PNG，避免不支持的位图格式
                if (ext == ".bmp")
                {
                    using var srcMs = new MemoryStream(bytes);
                    var bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.StreamSource = srcMs;
                    bmp.EndInit();
                    bmp.Freeze();
                    var enc = new PngBitmapEncoder();
                    enc.Frames.Add(BitmapFrame.Create(bmp));
                    using var outMs = new MemoryStream();
                    enc.Save(outMs);
                    bytes = outMs.ToArray();
                    fileName = System.IO.Path.GetFileNameWithoutExtension(fileName) + ".png";
                    mime = "image/png";
                }
                await UploadAttachmentToDraftAsync(fileName, mime, bytes, target);
            }
            catch (Exception ex)
            {
                ShowNotice(ex.Message);
            }
        }
    }

    private static long AttachmentLimit(string fileName, string mime) =>
        IsVideoFileName(fileName) || mime.StartsWith("video/", StringComparison.OrdinalIgnoreCase) ? 45_000_000L : 7_500_000L;

    private Task UploadAndStageAttachmentAsync(string fileName, string mime, byte[] bytes, List<PendingAttachment> target) =>
        TrackUploadsAsync(target, () => UploadAttachmentToDraftAsync(fileName, mime, bytes, target));

    private async Task UploadAttachmentToDraftAsync(string fileName, string mime, byte[] bytes, List<PendingAttachment> target)
    {
        if (target.Count >= 4)
        {
            ShowNotice("每次最多同时附带 4 张图片或文档哦。");
            return;
        }
        long maxBytes = AttachmentLimit(fileName, mime);
        if (bytes.Length > maxBytes)
        {
            ShowNotice($"「{fileName}」超过 {maxBytes / 1_000_000d:0.#} MB 上限，请先压缩或裁剪后再发送。");
            return;
        }
        var meta = await Engine.UploadAttachmentAsync(fileName, mime, bytes);
        string id = meta["id"]?.GetValue<string>() ?? "";
        string kind = meta["kind"]?.GetValue<string>() ?? "text";
        string sizeLabel = meta["size_label"]?.GetValue<string>() ?? "";
        string note = meta["note"]?.GetValue<string>() ?? "";
        string localPath = meta["local_path"]?.GetValue<string>() ?? "";
        BitmapImage? thumb = null;
        if (kind == "image")
        {
            thumb = DecodeFrozenBitmap(bytes);
            if (thumb != null && !string.IsNullOrEmpty(id))
            {
                RememberPreview(id, thumb, bytes);
            }
        }
        if (target.Count >= 4)
        {
            ShowNotice("单条消息最多添加 4 个附件，未添加「" + fileName + "」。");
            return;
        }
        target.Add(new PendingAttachment(id, meta["name"]?.GetValue<string>() ?? fileName, kind, meta["mime"]?.GetValue<string>() ?? mime, sizeLabel, note, thumb, kind == "image" ? bytes : null, localPath));
        if (target != PendingAttachments) return;
        RenderPendingAttachments();
        UpdateSendEnabled();
        if (!string.IsNullOrEmpty(note))
        {
            ShowNotice(note);
        }
    }

    private void RenderPendingAttachments()
    {
        _attachmentsBar.Children.Clear();
        if (PendingAttachments.Count == 0 || CurrentView == "machine")
        {
            _attachmentsBar.Visibility = Visibility.Collapsed;
            return;
        }
        _attachmentsBar.Visibility = Visibility.Visible;
        foreach (var item in PendingAttachments.ToList())
        {
            if (item.Kind == "image" && item.Thumbnail != null)
            {
                var box = new Grid { Width = 58, Height = 58, Margin = new Thickness(0, 0, 8, 4), VerticalAlignment = VerticalAlignment.Center };
                var frame = new Border
                {
                    CornerRadius = new CornerRadius(12),
                    Background = new ImageBrush(item.Thumbnail) { Stretch = Stretch.UniformToFill },
                    BorderBrush = SpatialGlass.GlassRimBrush(105, 30),
                    BorderThickness = new Thickness(1),
                    Cursor = Cursors.Hand,
                    ToolTip = $"{item.Name} ({item.SizeLabel}) · 点我放大预览",
                };
                frame.MouseLeftButtonUp += (_, _) =>
                    ShowModalWithDepth(new ImagePreviewDialog(this, item.Name, item.SizeLabel, item.Thumbnail, item.RawBytes));
                box.Children.Add(frame);

                var removeBtn = new Border
                {
                    Width = 18,
                    Height = 18,
                    CornerRadius = new CornerRadius(9),
                    Background = UiTheme.PrimaryBtnBg,
                    BorderBrush = UiTheme.LineBorder,
                    BorderThickness = new Thickness(1),
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(0, 3, 3, 0),
                    Cursor = Cursors.Hand,
                    ToolTip = "移除这张图片",
                    Child = new TextBlock
                    {
                        Text = "×",
                        FontSize = 11.5,
                        FontWeight = FontWeights.Bold,
                        Foreground = UiTheme.PrimaryBtnFg,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(0, -1, 0, 0),
                    },
                };
                removeBtn.MouseLeftButtonUp += (_, e) =>
                {
                    e.Handled = true;
                    PendingAttachments.Remove(item);
                    RenderPendingAttachments();
                    UpdateSendEnabled();
                };
                box.Children.Add(removeBtn);
                _attachmentsBar.Children.Add(box);
            }
            else
            {
                bool isVidItem = item.Kind == "video" && !string.IsNullOrEmpty(item.LocalPath) && File.Exists(item.LocalPath);
                var chip = new Border
                {
                    Background = UiTheme.CardSoft,
                    BorderBrush = UiTheme.LineBorder,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(10),
                    Padding = new Thickness(10, 5.5, 7, 5.5),
                    Margin = new Thickness(0, 0, 8, 4),
                    VerticalAlignment = VerticalAlignment.Center,
                    Cursor = isVidItem ? Cursors.Hand : Cursors.Arrow,
                    ToolTip = isVidItem ? $"{item.Name} · {item.SizeLabel}（点击播放与调整进度）" : (string.IsNullOrEmpty(item.Note) ? $"{item.Name} · {item.SizeLabel}" : item.Note),
                };
                if (isVidItem)
                {
                    chip.MouseLeftButtonUp += (_, _) =>
                        ShowModalWithDepth(new VideoPreviewDialog(this, item.Name, item.SizeLabel, item.LocalPath));
                }
                var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                row.Children.Add(UiTheme.CreateVectorIcon(isVidItem ? "image" : "file", UiTheme.InkSecondary, 12.5));
                row.Children.Add(new TextBlock
                {
                    Text = item.Name,
                    Margin = new Thickness(5.5, 0, 0, 0),
                    FontSize = 12,
                    Foreground = UiTheme.InkPrimary,
                    MaxWidth = 190,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center,
                });
                row.Children.Add(new TextBlock
                {
                    Text = $" · {item.SizeLabel}",
                    FontSize = 11,
                    Foreground = UiTheme.InkMuted,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 6, 0),
                });
                var rm = new TextBlock
                {
                    Text = "×",
                    FontSize = 13,
                    FontWeight = FontWeights.Bold,
                    Foreground = UiTheme.InkSecondary,
                    Cursor = Cursors.Hand,
                    Padding = new Thickness(3, 0, 3, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                };
                rm.MouseLeftButtonUp += (_, e) =>
                {
                    e.Handled = true;
                    PendingAttachments.Remove(item);
                    RenderPendingAttachments();
                    UpdateSendEnabled();
                };
                row.Children.Add(rm);
                chip.Child = row;
                _attachmentsBar.Children.Add(chip);
            }
        }
    }

    private async Task<BitmapImage?> LoadAttachmentImageToBorderAsync(string attId, Border? target)
    {
        if (_attachmentImageCache.TryGetValue(attId, out var existing))
        {
            if (target != null) target.Background = new ImageBrush(existing) { Stretch = Stretch.UniformToFill };
            return existing;
        }
        try
        {
            byte[] raw = await Engine.GetBytesAsync($"/api/attachment?id={Uri.EscapeDataString(attId)}&raw=1");
            var bmp = DecodeFrozenBitmap(raw);
            if (bmp != null)
            {
                RememberPreview(attId, bmp, raw);
                if (target != null) target.Background = new ImageBrush(bmp) { Stretch = Stretch.UniformToFill };
            }
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    private static BitmapImage? DecodeFrozenBitmap(byte[] raw)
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

    private static string GuessMimeFromExt(string ext) => ext switch
    {
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".webp" => "image/webp",
        ".gif" => "image/gif",
        ".bmp" => "image/bmp",
        ".mp4" => "video/mp4",
        ".webm" => "video/webm",
        ".mov" => "video/quicktime",
        ".mkv" => "video/x-matroska",
        ".avi" => "video/x-msvideo",
        ".wmv" => "video/x-ms-wmv",
        ".m4v" => "video/x-m4v",
        ".pdf" => "application/pdf",
        ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        ".xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        ".pptx" => "application/vnd.openxmlformats-officedocument.presentationml.presentation",
        ".json" => "application/json",
        ".csv" => "text/csv",
        ".md" => "text/markdown",
        _ => "text/plain",
    };

    public void ResetStreamCountersForTest()
    {
        FullMessageRebuildCountForTest = 0;
        InPlaceStreamUpdateCountForTest = 0;
        TypewriterTickAdvanceCountForTest = 0;
    }

    public void SimulateStreamRunUpdateForTest(JsonObject fakeRun)
    {
        string rid = fakeRun["id"]?.GetValue<string>() ?? "sim_run_1";
        int idx = _conversationRuns.FindIndex(r => r["id"]?.GetValue<string>() == rid);
        if (idx >= 0) _conversationRuns[idx] = fakeRun;
        else _conversationRuns.Add(fakeRun);
        _currentRun = _conversationRuns.LastOrDefault();
        RenderMessages();
    }

    public async Task AttachFileForTestAsync(string filePath)
    {
        await AttachFilesAsync(new[] { filePath });
    }

    public async Task SetSearchForTestAsync(string query)
    {
        _searchBox.Text = query;
        await RunGlobalHistorySearchAsync(query);
    }

    // =====================================================================
    // Pure Native Windows Voice Input (WinMM 录音 -> /api/voice/transcribe)
    // =====================================================================
    private async Task ToggleVoiceInputAsync()
    {
        if (_voiceTranscribing) return;
        if (_micRecorder.IsRecording)
        {
            await StopAndTranscribeVoiceInputAsync(autoSend: false);
            return;
        }
        StartVoiceInput();
    }

    private void StartVoiceInput()
    {
        if (_voiceTranscribing || _micRecorder.IsRecording) return;
        if (VoiceEngine.IsCallActive)
        {
            ShowNotice("正在实时语音通话，请先挂断再使用语音输入。", "warning");
            return;
        }
        try
        {
            _voiceSmoothLevel = 0;
            _micRecorder.Start();
            _voiceDraftKey = CurrentConvKey();
            _voiceDraftGeneration = _openConversationGen;
            _voiceDraftFiles = PendingAttachments;
        }
        catch (Exception ex)
        {
            ShowNotice(ex.Message, "error");
            return;
        }

        _voiceBar.Background = UiTheme.PopupBg;
        _voiceBar.BorderBrush = UiTheme.PopupBorder;
        _voicePulseDot.Fill = UiTheme.DangerText;
        _voicePulseDot.Opacity = 1.0;
        _voiceStatusText.Text = "正在聆听 · 00:00 · 说完点右侧转文字或按 Ctrl+M（Esc 取消）";
        _voiceCancelBtn.Visibility = Visibility.Visible;
        _voiceDoneBtn.Visibility = Visibility.Visible;
        _voiceSendBtn.Visibility = CurrentView == "machine" ? Visibility.Collapsed : Visibility.Visible;
        _voiceBar.Visibility = Visibility.Visible;
        UiMotion.SlideFadeIn(_voiceBar, fromY: 6, fromX: 0, durationMs: 150);

        _voiceInputBtn.Background = UiTheme.DangerSoft;
        _voiceInputBtn.BorderBrush = UiTheme.DangerCardBorder;
        _voiceInputBtn.Content = UiTheme.CreateVectorIcon("stop", UiTheme.DangerText, 10.5);
        _voiceInputBtn.ToolTip = "正在录音（点击停止并转文字，按 Esc 取消）";
        UpdateVoiceWaveform(0.08);
    }

    private void CancelVoiceInput()
    {
        if (_voiceTranscribing) return;
        _micRecorder.Cancel();
        ResetVoiceInputUi();
        ShowNotice("已取消本次语音输入。", "info");
    }

    private void ResetVoiceInputUi()
    {
        _voiceTranscribing = false;
        _voiceDraftFiles = null;
        _voiceSmoothLevel = 0;
        _voiceBar.Visibility = Visibility.Collapsed;
        _voiceInputBtn.IsEnabled = true;
        _voiceInputBtn.Background = Brushes.Transparent;
        _voiceInputBtn.BorderBrush = Brushes.Transparent;
        _voiceInputBtn.Content = UiTheme.CreateVectorIcon("mic", UiTheme.InkSecondary, 13.5);
        _voiceInputBtn.ToolTip = "语音输入转文字（点击开麦，快捷键 Ctrl+M，录音时按 Esc 取消）";
    }

    private void UpdateVoiceWaveform(double rawLevel)
    {
        _voiceSmoothLevel = _voiceSmoothLevel * 0.45 + rawLevel * 0.55;
        double[] shape = { 0.36, 0.58, 0.82, 0.96, 1.0, 0.94, 0.78, 0.56, 0.34 };
        double tick = Environment.TickCount64 * 0.008;
        for (int i = 0; i < _voiceWaveBars.Length; i++)
        {
            double jitter = 0.78 + 0.22 * Math.Sin(tick + i * 1.15);
            double h = 4.0 + Math.Clamp(_voiceSmoothLevel * shape[i] * jitter, 0.0, 1.0) * 15.0;
            _voiceWaveBars[i].Height = h;
        }
    }

    private async Task StopAndTranscribeVoiceInputAsync(bool autoSend)
    {
        if (_voiceTranscribing || !_micRecorder.IsRecording) return;
        var (wavBytes, durSec, peakLevel) = _micRecorder.StopAndBuildWav();
        if (wavBytes.Length < 44 || durSec < 0.25)
        {
            ResetVoiceInputUi();
            ShowNotice("说话时间太短了，请多说一点再结束。", "warning");
            return;
        }
        if (peakLevel < 0.012)
        {
            ResetVoiceInputUi();
            ShowNotice("几乎没听到麦克风声音，请检查麦克风是否静音或换近一点再试。", "warning");
            return;
        }

        string key = _voiceDraftKey;
        int gen = _voiceDraftGeneration;
        var originalFiles = _voiceDraftFiles;
        string originalText = _promptInput.Text;
        var originalAttachments = originalFiles?.ToArray();
        _voiceTranscribing = true;
        _voiceInputBtn.IsEnabled = false;
        _voiceInputBtn.Background = UiTheme.CardHover;
        _voiceInputBtn.BorderBrush = UiTheme.LineBorder;
        _voiceInputBtn.Content = UiTheme.CreateVectorIcon("mic", UiTheme.InkPrimary, 13.5);
        _voiceInputBtn.ToolTip = "正在把语音转为文字…";

        _voiceBar.Background = UiTheme.PopupBg;
        _voiceBar.BorderBrush = UiTheme.PopupBorder;
        _voicePulseDot.Fill = UiTheme.Emerald;
        _voicePulseDot.Opacity = 1.0;
        _voiceStatusText.Text = $"正在将 {durSec:F1} 秒语音转为文字…";
        _voiceCancelBtn.Visibility = Visibility.Collapsed;
        _voiceDoneBtn.Visibility = Visibility.Collapsed;
        _voiceSendBtn.Visibility = Visibility.Collapsed;
        UpdateVoiceWaveform(0.28);

        try
        {
            string b64 = Convert.ToBase64String(wavBytes);
            var res = await Engine.PostAsync("/api/voice/transcribe", new JsonObject
            {
                ["audio_b64"] = b64,
                ["lang"] = "zh",
            });
            string text = (res["text"]?.GetValue<string>() ?? "").Trim();
            string engName = res["engine"]?.GetValue<string>() ?? "语音识别";
            ResetVoiceInputUi();

            if (string.IsNullOrWhiteSpace(text))
            {
                ShowNotice("没有识别出清晰人声，请靠近麦克风再试一次。", "warning");
                return;
            }

            // Transcription can finish well after the user switches rooms or edits a draft.
            if (!_attachmentsByConversation.TryGetValue(key, out var target) || target != originalFiles)
            {
                ShowNotice("原话题或草稿已更换，本次语音未发送。", "warning");
                return;
            }
            if (key != CurrentConvKey())
            {
                string saved = _drafts.GetValueOrDefault(key, "");
                _drafts[key] = saved.Length == 0 ? text : saved + "\n" + text;
                ShowNotice("语音文字已放回原话题的输入框，未自动发送。", "info");
                return;
            }
            autoSend &= gen == _openConversationGen && originalText == _promptInput.Text &&
                originalAttachments != null && originalAttachments.SequenceEqual(target);
            // 精准插入到输入框当前光标处（或末尾），不覆盖已有内容
            string existing = _promptInput.Text ?? "";
            int caret = Math.Clamp(_promptInput.CaretIndex, 0, existing.Length);
            string before = existing[..caret];
            string after = existing[caret..];
            string sep = (!string.IsNullOrEmpty(before) && !char.IsWhiteSpace(before[^1]) && before[^1] is not ('，' or '。' or '！' or '？' or '\n')) ? " " : "";
            string merged = before + sep + text + after;
            _promptInput.Text = merged;
            _promptInput.Focus();
            _promptInput.CaretIndex = before.Length + sep.Length + text.Length;

            if (autoSend && CurrentView != "machine")
            {
                await SendCurrentAsync();
            }
            else
            {
                ShowNotice($"语音转文字完成（{engName}），按 Enter 即可发送。", "success");
            }
        }
        catch (Exception ex)
        {
            ResetVoiceInputUi();
            ShowNotice(ex.Message, "error");
        }
    }

    public void PreviewVoiceInputBarForTest(bool visible = true, double sampleLevel = 0.72)
    {
        if (!visible)
        {
            ResetVoiceInputUi();
            return;
        }
        _voiceBar.Background = UiTheme.PopupBg;
        _voiceBar.BorderBrush = UiTheme.PopupBorder;
        _voicePulseDot.Fill = UiTheme.DangerText;
        _voicePulseDot.Opacity = 1.0;
        _voiceStatusText.Text = "正在聆听 · 00:03 · 说完点右侧转文字或按 Ctrl+M（Esc 取消）";
        _voiceCancelBtn.Visibility = Visibility.Visible;
        _voiceDoneBtn.Visibility = Visibility.Visible;
        _voiceSendBtn.Visibility = Visibility.Visible;
        _voiceBar.Visibility = Visibility.Visible;
        _voiceInputBtn.Background = UiTheme.DangerSoft;
        _voiceInputBtn.BorderBrush = UiTheme.DangerCardBorder;
        _voiceInputBtn.Content = UiTheme.CreateVectorIcon("stop", UiTheme.DangerText, 10.5);
        _voiceSmoothLevel = sampleLevel;
        UpdateVoiceWaveform(sampleLevel);
    }

    public System.Windows.Controls.Primitives.Popup GetAccessPopupForTest() => _accessPopup;
    public System.Windows.Controls.Primitives.Popup GetModePopupForTest() => _modePopup;

    // Exposed helper for automated native QA harness
    public void SetDraftTextForTest(string text)
    {
        _promptInput.Text = text;
        _promptInput.CaretIndex = text.Length;
    }
    public string GetDraftTextForTest() => _promptInput.Text;
    public void OpenDrawerForTest(string kind, bool showResult = true)
    {
        _detailRun = _currentRun;
        _drawerShowResult = showResult;
        SetDrawer(kind);
    }
    public IntPtr GetActiveHwnd()
    {
        Window target = ShellMode == "pet" ? Pet : (VoiceWindow?.IsVisible == true ? VoiceWindow : this);
        return new WindowInteropHelper(target).Handle;
    }
}
