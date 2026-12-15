using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace AgyWorkbench;

/// <summary>
/// 云电脑连接配置（使用 Windows DPAPI CurrentUser 加密落盘，绝不以明文存储令牌）。
/// </summary>
public sealed record CloudPcConfig(string RelayUrl, string Token)
{
    public bool IsConfigured => !string.IsNullOrWhiteSpace(RelayUrl) && !string.IsNullOrWhiteSpace(Token);
    public string NormalizedBaseUrl => RelayUrl.Trim().TrimEnd('/');
}

public static class CloudPcConfigStore
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DATA_BLOB
    {
        public int cbData;
        public IntPtr pbData;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptProtectData(
        ref DATA_BLOB pDataIn,
        string? szDataDescr,
        IntPtr pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        int dwFlags,
        out DATA_BLOB pDataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptUnprotectData(
        ref DATA_BLOB pDataIn,
        IntPtr ppszDataDescr,
        IntPtr pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        int dwFlags,
        out DATA_BLOB pDataOut);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr hMem);

    private static string GetStorePath(string dataDir)
        => System.IO.Path.Combine(dataDir, "credentials", "cloud-pc.dpapi");

    public static CloudPcConfig Load(string dataDir)
    {
        try
        {
            string path = GetStorePath(dataDir);
            if (!File.Exists(path) && Environment.GetEnvironmentVariable("STARBOT_ISOLATE_CLOUD_PC") != "1")
            {
                string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (!string.IsNullOrWhiteSpace(localApp))
                {
                    string fallback = System.IO.Path.Combine(localApp, "Agy Workbench", "credentials", "cloud-pc.dpapi");
                    if (File.Exists(fallback)) path = fallback;
                }
            }
            if (!File.Exists(path)) return new CloudPcConfig("", "");
            byte[] cipher = File.ReadAllBytes(path);
            byte[] plain = Unprotect(cipher);
            var obj = JsonNode.Parse(Encoding.UTF8.GetString(plain))?.AsObject();
            string url = obj?["relay_url"]?.GetValue<string>()?.Trim() ?? "";
            string tok = obj?["token"]?.GetValue<string>()?.Trim() ?? "";
            return new CloudPcConfig(url, tok);
        }
        catch
        {
            return new CloudPcConfig("", "");
        }
    }

    public static void Save(string dataDir, CloudPcConfig cfg)
    {
        string path = GetStorePath(dataDir);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        if (!cfg.IsConfigured)
        {
            if (File.Exists(path)) File.Delete(path);
            return;
        }
        var obj = new JsonObject
        {
            ["relay_url"] = cfg.NormalizedBaseUrl,
            ["token"] = cfg.Token.Trim(),
        };
        byte[] plain = Encoding.UTF8.GetBytes(obj.ToJsonString());
        byte[] cipher = Protect(plain);
        File.WriteAllBytes(path, cipher);
    }

    private static byte[] Protect(byte[] plain)
    {
        var inBlob = new DATA_BLOB { cbData = plain.Length, pbData = Marshal.AllocHGlobal(plain.Length) };
        try
        {
            Marshal.Copy(plain, 0, inBlob.pbData, plain.Length);
            if (!CryptProtectData(ref inBlob, "StarBotCloudPC", IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0, out var outBlob))
                throw new InvalidOperationException("Windows DPAPI 加密保存失败。");
            try
            {
                byte[] res = new byte[outBlob.cbData];
                Marshal.Copy(outBlob.pbData, res, 0, outBlob.cbData);
                return res;
            }
            finally
            {
                if (outBlob.pbData != IntPtr.Zero) LocalFree(outBlob.pbData);
            }
        }
        finally
        {
            if (inBlob.pbData != IntPtr.Zero) Marshal.FreeHGlobal(inBlob.pbData);
        }
    }

    private static byte[] Unprotect(byte[] cipher)
    {
        var inBlob = new DATA_BLOB { cbData = cipher.Length, pbData = Marshal.AllocHGlobal(cipher.Length) };
        try
        {
            Marshal.Copy(cipher, 0, inBlob.pbData, cipher.Length);
            if (!CryptUnprotectData(ref inBlob, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0, out var outBlob))
                throw new InvalidOperationException("Windows DPAPI 解密失败。");
            try
            {
                byte[] res = new byte[outBlob.cbData];
                Marshal.Copy(outBlob.pbData, res, 0, outBlob.cbData);
                return res;
            }
            finally
            {
                if (outBlob.pbData != IntPtr.Zero) LocalFree(outBlob.pbData);
            }
        }
        finally
        {
            if (inBlob.pbData != IntPtr.Zero) Marshal.FreeHGlobal(inBlob.pbData);
        }
    }
}

/// <summary>
/// 云电脑连接配置弹窗：填写中转工作站地址与访问令牌，校验连通性后 DPAPI 加密保存。
/// </summary>
public sealed class CloudPcConfigDialog : Window
{
    public CloudPcConfig? SavedConfig { get; private set; }

    public CloudPcConfigDialog(CloudPcConfig current, HttpClient http)
    {
        var (_, body) = StarryDialogChrome.WrapWindow(this, "连接 Bot 的电脑", 470, 355);

        body.Children.Add(new TextBlock
        {
            Text = "先测试连接。保存后，你可以查看并接管桌面，助手也能使用这台电脑。",
            FontSize = 12,
            Foreground = UiTheme.InkSecondary,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 12),
        });

        body.Children.Add(StarryDialogChrome.Label("工作站地址（HTTPS）"));
        var urlBox = UiTheme.CreateInputBox("https://your-relay.example.com/starbot");
        urlBox.Text = string.IsNullOrWhiteSpace(current.RelayUrl) ? "" : current.RelayUrl;
        urlBox.ToolTip = "填写自托管的 StarBot 云端中转 HTTPS 地址";
        urlBox.Margin = new Thickness(0, 0, 0, 10);
        body.Children.Add(urlBox);

        body.Children.Add(StarryDialogChrome.Label("访问令牌（Device Token，由 Windows 在本机加密保存）"));
        var tokenBox = new PasswordBox
        {
            Background = UiTheme.InputBg,
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1),
            Foreground = UiTheme.InkPrimary,
            FontFamily = UiTheme.BodyFont,
            FontSize = 12.6,
            Padding = new Thickness(10, 7, 10, 7),
            Margin = new Thickness(0, 0, 0, 6),
        };
        if (!string.IsNullOrEmpty(current.Token)) tokenBox.Password = current.Token;
        body.Children.Add(tokenBox);

        var statusText = new TextBlock
        {
            FontSize = 11.6,
            Foreground = UiTheme.InkMuted,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 2, 0, 10),
        };
        body.Children.Add(statusText);
        // Never send the previously saved token to an edited relay URL.
        bool savedToken = !string.IsNullOrEmpty(current.Token);
        tokenBox.PasswordChanged += (_, _) => savedToken = false;
        urlBox.TextChanged += (_, _) =>
        {
            if (!savedToken || urlBox.Text.Trim().TrimEnd('/') == current.NormalizedBaseUrl) return;
            tokenBox.Clear();
            statusText.Foreground = UiTheme.InkSecondary;
            statusText.Text = "地址已更改，请填写对应的访问令牌。";
        };
        Loaded += (_, _) => { if (IsActive) urlBox.Focus(); };

        var footer = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 8, 0, 0) };
        var clearBtn = UiTheme.CreatePillButton("断开并清除", quiet: true);
        clearBtn.Foreground = UiTheme.DangerText;
        clearBtn.Visibility = current.IsConfigured ? Visibility.Visible : Visibility.Collapsed;
        clearBtn.Click += (_, _) =>
        {
            SavedConfig = new CloudPcConfig("", "");
            Close();
        };
        DockPanel.SetDock(clearBtn, Dock.Left);

        var saveBtn = UiTheme.CreatePillButton("测试连接并保存", primary: true);
        saveBtn.IsDefault = true;
        saveBtn.Click += async (_, _) =>
        {
            string url = urlBox.Text.Trim().TrimEnd('/');
            string tok = tokenBox.Password.Trim();
            if (!Uri.TryCreate(url, UriKind.Absolute, out var endpoint) ||
                !(endpoint.Scheme == Uri.UriSchemeHttps ||
                  (endpoint.Scheme == Uri.UriSchemeHttp && endpoint.Host == "127.0.0.1")) ||
                endpoint.UserInfo.Length > 0 || endpoint.Query.Length > 0 || endpoint.Fragment.Length > 0)
            {
                statusText.Foreground = UiTheme.DangerText;
                statusText.Text = "请输入完整的 HTTPS 工作站地址，不要附带账号、参数或锚点。";
                urlBox.Focus();
                return;
            }
            if (string.IsNullOrEmpty(tok))
            {
                statusText.Foreground = UiTheme.DangerText;
                statusText.Text = "请粘贴访问令牌（Device Token）。";
                tokenBox.Focus();
                return;
            }
            saveBtn.IsEnabled = clearBtn.IsEnabled = tokenBox.IsEnabled = urlBox.IsEnabled = false;
            saveBtn.Content = "正在连接…";
            statusText.Foreground = UiTheme.InkSecondary;
            statusText.Text = "正在验证云电脑中转连接…";
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, url + "/paired");
                req.Headers.Add("X-Device-Token", tok);
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                using var resp = await http.SendAsync(req, cts.Token);
                if (!resp.IsSuccessStatusCode)
                {
                    statusText.Foreground = UiTheme.DangerText;
                    statusText.Text = resp.StatusCode == System.Net.HttpStatusCode.Forbidden
                        ? "访问令牌无效，请核对后再试。"
                        : $"连接失败（HTTP {(int)resp.StatusCode}）。";
                    return;
                }
                if (!IsVisible) return;
                SavedConfig = new CloudPcConfig(url, tok);
                Close();
            }
            catch (Exception ex)
            {
                statusText.Foreground = UiTheme.DangerText;
                statusText.Text = "无法连接服务器：" + ex.Message;
            }
            finally
            {
                saveBtn.IsEnabled = clearBtn.IsEnabled = tokenBox.IsEnabled = urlBox.IsEnabled = true;
                saveBtn.Content = "测试连接并保存";
            }
        };
        DockPanel.SetDock(saveBtn, Dock.Right);

        footer.Children.Add(clearBtn);
        footer.Children.Add(saveBtn);
        body.Children.Add(footer);
    }
}

/// <summary>
/// 2026 Apple / Manus 极简无彩「Bot 的电脑」分屏工作站：
/// 与左侧现代对话栏完全对齐（同高度无框顶栏、居中华丽圆角显示屏卡片、底部同款双生悬浮指令胶囊、按需展开快捷键与云端助手抽屉），彻底告别传统 VNC 工具栏堆叠。
/// </summary>
public sealed class CloudPcWorkstationView : Grid
{
    private readonly string _dataDir;
    private readonly Action<string, string> _notify;
    private readonly Func<Window> _ownerProvider;
    private readonly HttpClient _http;

    private CloudPcConfig _config;
    private bool _active;
    private bool _pcOnline;
    private bool _takeoverActive;
    private bool _takeoverRequestedByBot;
    private string _takeoverReason = "";
    private long _lastFrameSeq;
    private bool _screenInFlight;
    private bool _chatInFlight;
    private bool _sending;
    private bool _creatingSession;
    private bool _commandPending;
    private int _commandEdits;
    private int _promptEdits;
    private bool _changingTakeover;
    private bool _pendingChatRefresh;
    private int _connectionRevision;
    private int _takeoverRevision;
    private int _chatRevision;
    private readonly Dictionary<string, (string Session, string Draft)> _chatDrafts = new();
    private readonly Button _newSessionButton;
    private readonly DispatcherTimer _rippleTimer = new() { Interval = TimeSpan.FromMilliseconds(200) };
    private Window? _hostWindow;
    private string _cloudRoom = "role:lead";
    private string _cloudSession = "main";
    private int? _cloudEpoch;
    private readonly Dictionary<string, (string Prompt, string Result, string Error)> _expandedRuns = new();
    private JsonArray _cloudRoles = new();
    private JsonArray _cloudRuns = new();
    private bool _isUrlCommandMode = true;
    private bool? _showHotkeys;
    private bool _testPreviewMode;

    private readonly DispatcherTimer _screenTimer;
    private readonly DispatcherTimer _chatTimer;

    // 顶栏（与左侧聊天顶栏高度完全对齐）
    private readonly Ellipse _statusDot;
    private readonly TextBlock _statusMetaText;
    private readonly Button _takeoverBtn;
    private readonly Button _refreshBtn;
    private readonly Button _moreBtn;
    private readonly Button _closeBtn;

    // 接管提醒横幅
    private readonly Border _takeoverBanner;
    private readonly TextBlock _takeoverBannerText;

    // 主体
    private readonly Border _unconfiguredCard;
    private readonly Grid _workGrid;
    private readonly Border _cloudChatDrawer;
    private readonly RowDefinition _cloudChatRow;
    private bool _cloudChatExpanded;

    // 居中现代显示屏卡片（Manus / Apple Screen Sharing 质感）
    private readonly Border _monitorCard;
    private readonly Border _monitorHeaderBar;
    private readonly TextBlock _monitorTitleText;
    private readonly Ellipse _monitorModeDot;
    private readonly TextBlock _monitorModeText;
    private readonly StackPanel _windowStrip;
    private readonly Border _screenSurface;
    private readonly Image _screenImage;
    private readonly StackPanel _viewportPlaceholder;
    private readonly TextBlock _viewportHintText;
    private readonly Border _hoverHintPill;
    private readonly Ellipse _clickRipple;
    private readonly Canvas _rippleCanvas;

    // 底部极简悬浮指令胶囊（与左侧聊天下方输入框视觉对齐）
    private readonly Border _hotkeyStrip;
    private readonly Border _commandCapsule;
    private readonly Button _cmdModeBtn;
    private readonly TextBox _commandInput;
    private readonly TextBlock _commandPlaceholder;
    private readonly Button _hotkeyToggleBtn;
    private readonly Button _commandSendBtn;

    // 按需展开的云端助手抽屉
    private readonly ComboBox _roleCombo;
    private readonly StackPanel _chatList;
    private readonly ScrollViewer _chatScroll;
    private readonly TextBox _chatInput;
    private readonly Button _chatSendBtn;

    public event Action<bool, bool>? StatusChanged;
    public event Action? RequestClose;
    public event Action? ConfigChanged;

    public bool IsConfigured => _config.IsConfigured;
    public bool IsPcOnline => _pcOnline;

    public CloudPcWorkstationView(string dataDir, Action<string, string> notify, Func<Window> ownerProvider)
    {
        _dataDir = dataDir;
        _notify = notify;
        _ownerProvider = ownerProvider;
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        _config = CloudPcConfigStore.Load(_dataDir);

        Background = UiTheme.WarmPaper;
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 极简顶栏（与左侧同高）
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 接管请求提示条
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // 主画布

        // =====================================================================
        // 1. 极简无框顶栏（与左侧「聊天搭子」顶栏处在同一水平基线）
        // =====================================================================
        var headerBorder = new Border
        {
            Background = Brushes.Transparent,
            Padding = new Thickness(18, 13, 14, 10),
        };
        var headDock = new DockPanel { LastChildFill = true };

        var rightBtns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

        _takeoverBtn = UiTheme.CreatePillButton("接管控制");
        _takeoverBtn.FontSize = 11.4;
        _takeoverBtn.Padding = new Thickness(10, 4.5, 10, 4.5);
        _takeoverBtn.Margin = new Thickness(0, 0, 6, 0);
        _takeoverBtn.ToolTip = "进入或退出键鼠接管模式";
        _takeoverBtn.Click += async (_, _) => await SetTakeoverAsync(_takeoverActive ? "release" : "take");

        _refreshBtn = CreateGhostIconButton("refresh", "立即刷新最新画面");
        _refreshBtn.Margin = new Thickness(0, 0, 2, 0);
        _refreshBtn.Click += async (_, _) =>
        {
            _refreshBtn.IsEnabled = false;
            try
            {
                _lastFrameSeq = 0;
                await SendInputAsync(new JsonObject { ["action"] = "capture" });
            }
            finally { _refreshBtn.IsEnabled = true; }
        };

        _moreBtn = CreateGhostIconButton("dots", "更多选项（云端助手 / 连接设置）");
        _moreBtn.Margin = new Thickness(0, 0, 2, 0);
        _moreBtn.Click += (_, _) => OpenMoreActionsMenu();

        _closeBtn = CreateGhostCustomPathButton("M4,4 L12,12 M12,4 L4,12", "收起右侧电脑画布");
        _closeBtn.Click += (_, _) => RequestClose?.Invoke();

        rightBtns.Children.Add(_takeoverBtn);
        rightBtns.Children.Add(_refreshBtn);
        rightBtns.Children.Add(_moreBtn);
        rightBtns.Children.Add(_closeBtn);
        DockPanel.SetDock(rightBtns, Dock.Right);
        headDock.Children.Add(rightBtns);

        var leftIdent = new DockPanel { VerticalAlignment = VerticalAlignment.Center };
        _statusDot = new Ellipse
        {
            Width = 6.5,
            Height = 6.5,
            Fill = _config.IsConfigured ? UiTheme.AmberText : UiTheme.InkMuted,
            Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        leftIdent.Children.Add(_statusDot);
        leftIdent.Children.Add(new TextBlock
        {
            Text = "Bot 的电脑",
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Foreground = UiTheme.InkPrimary,
            VerticalAlignment = VerticalAlignment.Center,
        });
        _statusMetaText = new TextBlock
        {
            Text = _config.IsConfigured ? "· 连接中" : "· 未连接",
            FontSize = 11.8,
            Foreground = UiTheme.InkMuted,
            Margin = new Thickness(7, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        leftIdent.Children.Add(_statusMetaText);
        headDock.Children.Add(leftIdent);

        headerBorder.Child = headDock;
        Grid.SetRow(headerBorder, 0);
        Children.Add(headerBorder);

        // =====================================================================
        // 2. 助手请求人工接管横幅（统一纯中性浮条，仅用琥珀圆点提示）
        // =====================================================================
        _takeoverBanner = new Border
        {
            Background = UiTheme.CardSoft,
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(12, 8, 10, 8),
            Margin = new Thickness(18, 0, 18, 8),
            Visibility = Visibility.Collapsed,
        };
        var tkDock = new DockPanel();
        var tkBtns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var tkTakeBtn = UiTheme.CreatePillButton("立即接管", primary: true);
        tkTakeBtn.FontSize = 11.4;
        tkTakeBtn.Padding = new Thickness(10, 4, 10, 4);
        tkTakeBtn.Margin = new Thickness(8, 0, 6, 0);
        tkTakeBtn.Click += async (_, _) => await SetTakeoverAsync("take");
        var tkDoneBtn = UiTheme.CreatePillButton("交还给助手");
        tkDoneBtn.FontSize = 11.4;
        tkDoneBtn.Padding = new Thickness(10, 4, 10, 4);
        tkDoneBtn.Click += async (_, _) => await SetTakeoverAsync("release");
        tkBtns.Children.Add(tkTakeBtn);
        tkBtns.Children.Add(tkDoneBtn);
        DockPanel.SetDock(tkBtns, Dock.Right);
        tkDock.Children.Add(tkBtns);

        var tkLeft = new DockPanel { VerticalAlignment = VerticalAlignment.Center };
        tkLeft.Children.Add(new Ellipse
        {
            Width = 6,
            Height = 6,
            Fill = UiTheme.AmberText,
            Margin = new Thickness(0, 0, 7, 0),
            VerticalAlignment = VerticalAlignment.Center,
        });
        _takeoverBannerText = new TextBlock
        {
            Text = "助手请求你接管",
            MaxHeight = 54,
            TextTrimming = TextTrimming.CharacterEllipsis,
            FontSize = 11.8,
            Foreground = UiTheme.InkPrimary,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
        };
        tkLeft.Children.Add(_takeoverBannerText);
        tkDock.Children.Add(tkLeft);
        _takeoverBanner.Child = tkDock;
        Grid.SetRow(_takeoverBanner, 1);
        Children.Add(_takeoverBanner);

        // =====================================================================
        // 3. 主体区域：未配置引导卡 / 2026 极简实时画布工作站
        // =====================================================================
        var bodyHost = new Grid();
        Grid.SetRow(bodyHost, 2);
        Children.Add(bodyHost);

        // 3a. 未配置引导卡
        _unconfiguredCard = new Border
        {
            Padding = new Thickness(12),
            MaxWidth = 354,
            Margin = new Thickness(20),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
        };
        var emptyStack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        emptyStack.Children.Add(new AvatarControl("code_forge", 56) { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 14) });
        emptyStack.Children.Add(new TextBlock
        {
            Text = "连接云电脑",
            FontSize = 16.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = UiTheme.InkPrimary,
            HorizontalAlignment = HorizontalAlignment.Center,
        });
        emptyStack.Children.Add(new TextBlock
        {
            Text = "填入工作站地址和访问令牌，查看远程桌面，或把任务交给云端助手。",
            FontSize = 12.2,
            Foreground = UiTheme.InkSecondary,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 8, 0, 18),
        });
        var setupBtn = UiTheme.CreatePillButton("连接设置", primary: true);
        setupBtn.HorizontalAlignment = HorizontalAlignment.Center;
        setupBtn.Padding = new Thickness(18, 7, 18, 7);
        setupBtn.Click += (_, _) => OpenConfigDialog();
        emptyStack.Children.Add(setupBtn);

        var rentBtn = UiTheme.CreatePillButton("还没有云电脑？查看雨云主机 ↗", quiet: true);
        rentBtn.HorizontalAlignment = HorizontalAlignment.Center;
        rentBtn.FontSize = 11.4;
        rentBtn.Foreground = UiTheme.InkSecondary;
        rentBtn.Margin = new Thickness(0, 10, 0, 0);
        rentBtn.Click += (_, _) =>
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("https://www.rainyun.com/MTI4ODA4OQ==_") { UseShellExecute = true }); }
            catch { }
        };
        emptyStack.Children.Add(rentBtn);
        emptyStack.Children.Add(new TextBlock
        {
            Text = "链接含作者邀请码，也可使用自己的 Windows 主机。",
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            FontSize = 10.6,
            Foreground = UiTheme.InkMuted,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 4, 0, 0),
        });
        _unconfiguredCard.Child = new ScrollViewer
        {
            Content = emptyStack, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        bodyHost.Children.Add(_unconfiguredCard);

        // 3b. 主工作区：居中圆角显示器画框 + 底部极简悬浮指令胶囊 + 按需折展云端助手
        _workGrid = new Grid();
        _workGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // 显示屏舞台
        _workGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 底部悬浮指令胶囊（与左侧输入框齐平）
        _cloudChatRow = new RowDefinition { Height = new GridLength(0) }; // 按需展开的云端助手抽屉
        _workGrid.RowDefinitions.Add(_cloudChatRow);

        // --- Row 0：居中现代硬件质感显示器卡片（绝不再拉满大片死黑空边）---
        var stageArea = new Grid { Margin = new Thickness(18, 6, 18, 12) };

        _monitorCard = new Border
        {
            Background = UiTheme.CardWhite,
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            VerticalAlignment = VerticalAlignment.Center,
            ClipToBounds = true,
        };

        var monitorStack = new Grid();
        monitorStack.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 32px 精简视窗顶条
        monitorStack.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // 贴合 16:9 画面区
        monitorStack.SizeChanged += (_, _) =>
        {
            if (monitorStack.ActualWidth > 1 && monitorStack.ActualHeight > 1)
            {
                monitorStack.Clip = new RectangleGeometry(
                    new Rect(0, 0, monitorStack.ActualWidth, monitorStack.ActualHeight),
                    13, 13);
            }
        };

        _monitorHeaderBar = new Border
        {
            Background = UiTheme.CardSoft,
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(11, 6, 11, 6),
        };
        var monHeadDock = new DockPanel { LastChildFill = true };

        // 右侧：紧凑模式状态指示（观看中 / 接管中）
        var modeBadge = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        _monitorModeDot = new Ellipse
        {
            Width = 5.5,
            Height = 5.5,
            Fill = UiTheme.Emerald,
            Margin = new Thickness(0, 0, 5, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        _monitorModeText = new TextBlock
        {
            Text = "实时观看",
            FontSize = 10.8,
            Foreground = UiTheme.InkMuted,
            VerticalAlignment = VerticalAlignment.Center,
        };
        modeBadge.Children.Add(_monitorModeDot);
        modeBadge.Children.Add(_monitorModeText);
        DockPanel.SetDock(modeBadge, Dock.Right);
        monHeadDock.Children.Add(modeBadge);

        // 右侧偏左：紧凑在线窗口快速切换胶囊（直接内嵌在顶条里，不再多占一整行）
        _windowStrip = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0),
            Visibility = Visibility.Collapsed,
        };
        _monitorHeaderBar.SizeChanged += (_, _) => FitWindowShortcuts();
        DockPanel.SetDock(_windowStrip, Dock.Right);
        monHeadDock.Children.Add(_windowStrip);

        // 左侧：显示器小图标 + 当前活跃窗口名
        var monLeft = new DockPanel { VerticalAlignment = VerticalAlignment.Center };
        var monIco = UiTheme.CreateVectorIcon("monitor", UiTheme.InkMuted, 12);
        monIco.Margin = new Thickness(0, 0, 6, 0);
        monLeft.Children.Add(monIco);
        _monitorTitleText = new TextBlock
        {
            Text = "Windows 实时桌面",
            FontSize = 11.4,
            FontWeight = FontWeights.Medium,
            Foreground = UiTheme.InkSecondary,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        monLeft.Children.Add(_monitorTitleText);
        monHeadDock.Children.Add(monLeft);

        _monitorHeaderBar.Child = monHeadDock;
        Grid.SetRow(_monitorHeaderBar, 0);
        monitorStack.Children.Add(_monitorHeaderBar);

        // 实时画面容器（自动贴合图像比例，加载态采用柔和中性底板）
        _screenSurface = new Border
        {
            Background = UiTheme.CardSoft,
            MinHeight = 0,
            ClipToBounds = true,
        };
        var vpGrid = new Grid();
        _screenImage = new Image
        {
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Cursor = Cursors.Hand,
            Visibility = Visibility.Collapsed,
        };
        RenderOptions.SetBitmapScalingMode(_screenImage, BitmapScalingMode.HighQuality);
        _screenImage.MouseLeftButtonDown += async (_, e) =>
        {
            var pt = ComputeImageCoords(e.GetPosition(_screenImage));
            if (pt == null) return;
            FlashRipple(e.GetPosition(vpGrid));
            if (!await EnsureTakeoverAsync()) return;
            string act = e.ClickCount >= 2 ? "double_click" : "click";
            await SendInputAsync(new JsonObject { ["action"] = act, ["x"] = pt.Value.x, ["y"] = pt.Value.y });
        };
        _screenImage.MouseRightButtonDown += async (_, e) =>
        {
            var pt = ComputeImageCoords(e.GetPosition(_screenImage));
            if (pt == null) return;
            e.Handled = true;
            FlashRipple(e.GetPosition(vpGrid));
            if (!await EnsureTakeoverAsync()) return;
            await SendInputAsync(new JsonObject { ["action"] = "right_click", ["x"] = pt.Value.x, ["y"] = pt.Value.y });
        };
        _screenImage.MouseWheel += async (_, e) =>
        {
            if (!_takeoverActive) return;
            e.Handled = true;
            var pt = ComputeImageCoords(e.GetPosition(_screenImage)) ?? (500, 500);
            await SendInputAsync(new JsonObject
            {
                ["action"] = "scroll",
                ["x"] = pt.x,
                ["y"] = pt.y,
                ["delta"] = e.Delta > 0 ? 360 : -360,
            });
        };
        vpGrid.Children.Add(_screenImage);

        _viewportPlaceholder = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 3, 10, 3),
        };
        var monitorGlyph = UiTheme.CreateVectorIcon("monitor", UiTheme.InkMuted, 24);
        _viewportPlaceholder.Children.Add(monitorGlyph);
        stageArea.SizeChanged += (_, _) =>
            monitorGlyph.Visibility = stageArea.ActualHeight >= 98 ? Visibility.Visible : Visibility.Collapsed;
        _viewportHintText = new TextBlock
        {
            Text = "正在连接远程桌面…",
            FontSize = 12.2,
            Foreground = UiTheme.InkSecondary,
            Margin = new Thickness(0, 4, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        _viewportPlaceholder.Children.Add(_viewportHintText);
        vpGrid.Children.Add(_viewportPlaceholder);

        // 极轻悬停提示：仅在鼠标悬停画面且未接管时轻轻浮现，平时 100% 干净零遮挡
        _hoverHintPill = new Border
        {
            Background = UiTheme.PopupBg,
            BorderBrush = UiTheme.PopupBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(11, 4, 11, 4),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 0, 12),
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false,
            Child = new TextBlock
            {
                Text = "点击画面即可接管",
                FontSize = 11,
                Foreground = UiTheme.InkPrimary,
            },
        };
        vpGrid.Children.Add(_hoverHintPill);
        _screenSurface.MouseEnter += (_, _) =>
        {
            if (!_takeoverActive && _screenImage.Visibility == Visibility.Visible)
                _hoverHintPill.Visibility = Visibility.Visible;
        };
        _screenSurface.MouseLeave += (_, _) => _hoverHintPill.Visibility = Visibility.Collapsed;

        _rippleTimer.Tick += (_, _) =>
        {
            _rippleTimer.Stop();
            _clickRipple!.Visibility = Visibility.Collapsed;
        };
        _clickRipple = new Ellipse
        {
            Width = 18,
            Height = 18,
            Stroke = UiTheme.AmberText,
            StrokeThickness = 2,
            Fill = new SolidColorBrush(Color.FromArgb(48, 245, 158, 11)),
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false,
        };
        _rippleCanvas = new Canvas { IsHitTestVisible = false };
        _rippleCanvas.Children.Add(_clickRipple);
        vpGrid.Children.Add(_rippleCanvas);

        _screenSurface.Child = vpGrid;
        Grid.SetRow(_screenSurface, 1);
        monitorStack.Children.Add(_screenSurface);

        _monitorCard.Child = monitorStack;
        stageArea.Children.Add(_monitorCard);
        Grid.SetRow(stageArea, 0);
        _workGrid.Children.Add(stageArea);

        // --- Row 1：底部极简双生悬浮指令胶囊（与左侧 Chat Composer 同底距、同圆角、同质感！）---
        var bottomDock = new StackPanel { Margin = new Thickness(18, 0, 18, 16) };

        // 按需展开的快捷键浮条（平时折叠隐藏，接管模式或点击键盘钮时优雅展开）
        var keysWrap = new WrapPanel { Orientation = Orientation.Horizontal };
        Button MakeKeyChip(string label, string keysCmd)
        {
            var b = UiTheme.CreatePillButton(label);
            b.FontSize = 11;
            b.Padding = new Thickness(9, 3, 9, 3);
            b.Margin = new Thickness(0, 1, 5, 1);
            b.Click += async (_, _) => await SendInputAsync(new JsonObject { ["action"] = "hotkey", ["keys"] = keysCmd });
            return b;
        }
        keysWrap.Children.Add(MakeKeyChip("Enter", "enter"));
        keysWrap.Children.Add(MakeKeyChip("Backspace", "backspace"));
        keysWrap.Children.Add(MakeKeyChip("Esc", "escape"));
        keysWrap.Children.Add(MakeKeyChip("Win", "win"));
        keysWrap.Children.Add(MakeKeyChip("Ctrl+C", "ctrl+c"));
        keysWrap.Children.Add(MakeKeyChip("Ctrl+V", "ctrl+v"));

        _hotkeyStrip = new Border
        {
            Background = UiTheme.CardSoft,
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(11),
            Padding = new Thickness(8, 5, 8, 5),
            Margin = new Thickness(0, 0, 0, 8),
            Visibility = Visibility.Collapsed,
            Child = keysWrap,
        };
        bottomDock.Children.Add(_hotkeyStrip);

        // 单行极简双生悬浮胶囊（左：网址/键盘模式切换 · 中：无框输入框 · 右：快捷键展开 + 圆形主发送钮）
        _commandCapsule = new Border
        {
            Background = UiTheme.SurfaceComposer,
            BorderBrush = UiTheme.SurfaceComposerBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(16),
            Padding = new Thickness(10, 8, 10, 8),
        };
        var capDock = new DockPanel { LastChildFill = true };

        _cmdModeBtn = UiTheme.CreatePillButton("", quiet: true);
        _cmdModeBtn.MinWidth = 54;
        _cmdModeBtn.Height = 30;
        _cmdModeBtn.Padding = new Thickness(5, 0, 5, 0);
        _cmdModeBtn.Margin = new Thickness(0, 0, 6, 0);
        DockPanel.SetDock(_cmdModeBtn, Dock.Left);
        capDock.Children.Add(_cmdModeBtn);

        var capRight = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        _hotkeyToggleBtn = CreateGhostIconButton("command", "展开 / 收起常用快捷键（Enter / Esc / Win）");
        _hotkeyToggleBtn.Margin = new Thickness(4, 0, 6, 0);
        _hotkeyToggleBtn.Click += (_, _) =>
        {
            _showHotkeys = _hotkeyStrip.Visibility != Visibility.Visible;
            SyncHotkeyStripVisibility();
        };

        _commandSendBtn = UiTheme.CreatePillButton("", primary: true);
        _commandSendBtn.Width = 30;
        _commandSendBtn.Height = 30;
        _commandSendBtn.Padding = new Thickness(0);
        _commandSendBtn.ToolTip = "发送执行（Enter）";
        _commandSendBtn.Content = UiTheme.CreateVectorIcon("send", UiTheme.PrimaryBtnFg, 13.5);
        _commandSendBtn.Click += async (_, _) => await SubmitCommandInputAsync();

        capRight.Children.Add(_hotkeyToggleBtn);
        capRight.Children.Add(_commandSendBtn);
        DockPanel.SetDock(capRight, Dock.Right);
        capDock.Children.Add(capRight);

        _commandInput = new TextBox
        {
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Foreground = UiTheme.InkPrimary,
            CaretBrush = UiTheme.InkPrimary,
            FontFamily = UiTheme.BodyFont,
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            Padding = new Thickness(2, 0, 2, 0),
        };
        _cmdModeBtn.Click += (_, _) =>
        {
            _isUrlCommandMode = !_isUrlCommandMode;
            SyncCommandModeUi();
            _commandInput.Focus();
        };
        _commandPlaceholder = new TextBlock
        {
            Text = "输入网址打开网页，或接管后直接向电脑输入文字…",
            FontSize = 12.6,
            Foreground = UiTheme.InkMuted,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 0, 0, 0),
            IsHitTestVisible = false,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        _commandInput.TextChanged += (_, _) =>
        {
            _commandEdits++;
            _commandPlaceholder.Visibility = string.IsNullOrEmpty(_commandInput.Text) ? Visibility.Visible : Visibility.Collapsed;
            UpdateCommandButton();
        };
        _commandInput.GotKeyboardFocus += (_, _) => _commandCapsule.BorderBrush = UiTheme.LineStrong;
        _commandInput.LostKeyboardFocus += (_, _) => _commandCapsule.BorderBrush = UiTheme.SurfaceComposerBorder;
        _commandInput.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                if (!e.IsRepeat) await SubmitCommandInputAsync();
            }
        };

        var cmdInputHost = new Grid { VerticalAlignment = VerticalAlignment.Center };
        cmdInputHost.Children.Add(_commandInput);
        cmdInputHost.Children.Add(_commandPlaceholder);
        capDock.Children.Add(cmdInputHost);

        _commandCapsule.Child = capDock;
        bottomDock.Children.Add(_commandCapsule);

        Grid.SetRow(bottomDock, 1);
        _workGrid.Children.Add(bottomDock);

        // --- Row 2（默认折叠）：云端原生助手抽屉（OpenCode），通过顶栏「⋯ → 云端助手」展开 ---
        var chatBorder = new Border
        {
            Background = UiTheme.CardSoft,
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(12, 9, 12, 10),
            Margin = new Thickness(18, 0, 18, 14),
            Visibility = Visibility.Collapsed,
        };
        _cloudChatDrawer = chatBorder;
        var chatCol = new Grid();
        chatCol.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        chatCol.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        chatCol.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var chatHead = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var chatRightBtns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var newSessBtn = _newSessionButton = UiTheme.CreatePillButton("新对话", quiet: true);
        newSessBtn.FontSize = 11.2;
        newSessBtn.Padding = new Thickness(8, 3, 8, 3);
        newSessBtn.Click += async (_, _) => await NewCloudSessionAsync();
        var hideChatBtn = CreateGhostCustomPathButton("M4,4 L12,12 M12,4 L4,12", "收起云端助手");
        hideChatBtn.Margin = new Thickness(2, 0, 0, 0);
        hideChatBtn.Click += (_, _) => ToggleCloudChatDrawer(false);
        chatRightBtns.Children.Add(newSessBtn);
        chatRightBtns.Children.Add(hideChatBtn);
        DockPanel.SetDock(chatRightBtns, Dock.Right);

        _roleCombo = new ComboBox
        {
            Width = 128,
            Padding = new Thickness(7, 3, 7, 3),
            FontSize = 11.8,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0),
        };
        _roleCombo.Items.Add(new ComboBoxItem { Content = "总管", Tag = "role:lead" });
        _roleCombo.SelectedIndex = 0;
        var chatHeadLeft = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        chatHeadLeft.Children.Add(new TextBlock
        {
            Text = "云端助手",
            FontSize = 12.8,
            FontWeight = FontWeights.SemiBold,
            Foreground = UiTheme.InkPrimary,
            VerticalAlignment = VerticalAlignment.Center,
        });
        chatHeadLeft.Children.Add(_roleCombo);
        chatHead.Children.Add(chatRightBtns);
        chatHead.Children.Add(chatHeadLeft);
        Grid.SetRow(chatHead, 0);
        chatCol.Children.Add(chatHead);

        _chatList = new StackPanel();
        _chatScroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = _chatList,
            Padding = new Thickness(0, 2, 4, 6),
        };
        UiMotion.AttachSmoothScroll(_chatScroll);
        Grid.SetRow(_chatScroll, 1);
        chatCol.Children.Add(_chatScroll);

        var compBox = new Border
        {
            Background = UiTheme.InputBg,
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(8, 6, 8, 6),
            Margin = new Thickness(0, 6, 0, 0),
        };
        var compGrid = new Grid();
        compGrid.ColumnDefinitions.Add(new ColumnDefinition());
        compGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _chatInput = new TextBox
        {
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Foreground = UiTheme.InkPrimary,
            CaretBrush = UiTheme.InkPrimary,
            FontFamily = UiTheme.BodyFont,
            FontSize = 12.4,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 25,
            MaxHeight = 54,
            VerticalContentAlignment = VerticalAlignment.Center,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        _roleCombo.SelectionChanged += async (_, _) =>
        {
            if (_roleCombo.SelectedItem is ComboBoxItem { Tag: string rk } && rk != _cloudRoom)
            {
                _chatDrafts[_cloudRoom] = (_cloudSession, _chatInput.Text);
                _cloudRoom = rk;
                var (session, draft) = _chatDrafts.GetValueOrDefault(rk, ("main", ""));
                _cloudSession = session;
                _chatInput.IsUndoEnabled = false;
                _chatInput.Text = draft;
                _chatInput.CaretIndex = _chatInput.Text.Length;
                _chatInput.IsUndoEnabled = true;
                ResetCloudChat();
                await PollChatOnceAsync(forceScroll: true);
            }
        };

        var chatPlaceholder = new TextBlock
        {
            Text = "交给云端助手的任务…",
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 12,
            Foreground = UiTheme.InkMuted,
            IsHitTestVisible = false,
            Margin = new Thickness(3, 2, 0, 0),
        };
        _chatInput.TextChanged += (_, _) =>
        {
            _promptEdits++;
            chatPlaceholder.Visibility = string.IsNullOrEmpty(_chatInput.Text) ? Visibility.Visible : Visibility.Collapsed;
            UpdateChatButtons();
        };
        _chatInput.GotKeyboardFocus += (_, _) => compBox.BorderBrush = UiTheme.LineStrong;
        _chatInput.LostKeyboardFocus += (_, _) => compBox.BorderBrush = UiTheme.LineBorder;
        _chatInput.PreviewKeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None)
            {
                e.Handled = true;
                if (!e.IsRepeat) await SendCloudPromptAsync(_chatInput.Text);
            }
        };
        var chatInHost = new Grid();
        chatInHost.Children.Add(_chatInput);
        chatInHost.Children.Add(chatPlaceholder);
        compGrid.Children.Add(chatInHost);

        _chatSendBtn = UiTheme.CreatePillButton("发送", primary: true);
        _chatSendBtn.FontSize = 11.4;
        _chatSendBtn.Padding = new Thickness(12, 3.5, 12, 3.5);
        _chatSendBtn.Click += async (_, _) => await SendCloudPromptAsync(_chatInput.Text);
        _chatSendBtn.ToolTip = "Enter 发送，Shift+Enter 换行";
        _chatSendBtn.Margin = new Thickness(8, 0, 0, 0);
        _chatSendBtn.VerticalAlignment = VerticalAlignment.Bottom;
        Grid.SetColumn(_chatSendBtn, 1);
        compGrid.Children.Add(_chatSendBtn);

        compBox.Child = compGrid;
        Grid.SetRow(compBox, 2);
        chatCol.Children.Add(compBox);

        chatBorder.Child = chatCol;
        Grid.SetRow(chatBorder, 2);
        _workGrid.Children.Add(chatBorder);

        bodyHost.Children.Add(_workGrid);

        // 轮询定时器
        _screenTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(550) };
        _screenTimer.Tick += async (_, _) => await PollScreenOnceAsync();

        _chatTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1600) };
        _chatTimer.Tick += async (_, _) => await PollChatOnceAsync(forceScroll: false);

        SyncCommandModeUi();
        SyncConfiguredVisibility();
        UpdateCommandButton();
        UpdateChatButtons();
        RenderEmptyChatGuide();

        Loaded += (_, _) =>
        {
            UiTheme.ThemeChanged += OnThemeChanged;
            _hostWindow = Window.GetWindow(this);
            if (_hostWindow != null) _hostWindow.StateChanged += OnHostStateChanged;
            SyncPolling();
        };
        IsVisibleChanged += (_, _) => SyncPolling();
        Unloaded += (_, _) =>
        {
            UiTheme.ThemeChanged -= OnThemeChanged;
            if (_hostWindow != null) _hostWindow.StateChanged -= OnHostStateChanged;
            _hostWindow = null;
            SyncPolling();
        };
    }

    private void OnThemeChanged(bool _)
    {
        Dispatcher.Invoke(ApplyTheme);
    }

    private void ApplyTheme()
    {
        Background = UiTheme.WarmPaper;
        _monitorCard.Background = UiTheme.CardWhite;
        _monitorCard.BorderBrush = _takeoverActive ? UiTheme.AmberText : UiTheme.LineBorder;
        _monitorHeaderBar.Background = UiTheme.CardSoft;
        _monitorHeaderBar.BorderBrush = UiTheme.LineBorder;
        _screenSurface.Background = UiTheme.CardSoft;
        _commandCapsule.Background = UiTheme.SurfaceComposer;
        _commandCapsule.BorderBrush = UiTheme.SurfaceComposerBorder;
        _commandSendBtn.Content = _commandPending ? "…" : UiTheme.CreateVectorIcon("send", UiTheme.PrimaryBtnFg, 13.5);
        _hotkeyToggleBtn.Tag = null;
        _refreshBtn.Content = UiTheme.CreateVectorIcon("refresh", UiTheme.InkSecondary, 13.5);
        _moreBtn.Content = UiTheme.CreateVectorIcon("dots", UiTheme.InkSecondary, 14);
        _closeBtn.Content = CreateCustomStrokeIcon("M4,4 L12,12 M12,4 L4,12", UiTheme.InkSecondary, 12.5);
        SyncHotkeyStripVisibility();
        SyncCommandModeUi();
    }

    private static Button CreateGhostIconButton(string iconKey, string tooltip)
    {
        var btn = UiTheme.CreatePillButton("", quiet: true);
        btn.Width = 28;
        btn.Height = 28;
        btn.Padding = new Thickness(0);
        btn.BorderThickness = new Thickness(0);
        btn.Background = Brushes.Transparent;
        btn.ToolTip = tooltip;
        btn.Content = UiTheme.CreateVectorIcon(iconKey, UiTheme.InkSecondary, 13.5);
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
        btn.Content = CreateCustomStrokeIcon(pathData, UiTheme.InkSecondary, 12.5);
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

    private void OpenMoreActionsMenu()
    {
        var cm = new ContextMenu { PlacementTarget = _moreBtn };

        var miChat = new MenuItem { IsEnabled = _config.IsConfigured || _testPreviewMode, Header = _cloudChatExpanded ? "收起云端直连助手" : "展开云端直连助手" };
        miChat.Click += (_, _) => ToggleCloudChatDrawer(!_cloudChatExpanded);
        cm.Items.Add(miChat);

        var miKeys = new MenuItem { IsEnabled = _config.IsConfigured || _testPreviewMode, Header = _hotkeyStrip.Visibility == Visibility.Visible ? "收起常用快捷键条" : "显示常用快捷键条" };
        miKeys.Click += (_, _) =>
        {
            _showHotkeys = _hotkeyStrip.Visibility != Visibility.Visible;
            SyncHotkeyStripVisibility();
        };
        cm.Items.Add(miKeys);
        // Narrow panes still expose every window action through the overflow menu.
        foreach (var item in _windowStrip.Children.OfType<Button>())
        {
            if (item.Visibility == Visibility.Visible || item.Content is not TextBlock title) continue;
            var window = new MenuItem
            {
                Header = new TextBlock { Text = "切换到 " + title.Text, MaxWidth = 245, TextTrimming = TextTrimming.CharacterEllipsis },
                ToolTip = title.Text,
            };
            window.Click += async (_, _) => await SendInputAsync(new JsonObject { ["action"] = "focus_window", ["title"] = title.Text });
            cm.Items.Add(window);
        }

        cm.Items.Add(new Separator());

        var miCfg = new MenuItem { Header = "云电脑连接与中转设置…" };
        miCfg.Click += (_, _) => OpenConfigDialog();
        cm.Items.Add(miCfg);

        cm.IsOpen = true;
    }

    private void SyncCommandModeUi()
    {
        if (_cmdModeBtn == null || _commandPlaceholder == null) return;
        if (_isUrlCommandMode)
        {
            _cmdModeBtn.Content = UiTheme.CreateIconText("globe", "网页", UiTheme.InkSecondary, UiTheme.InkSecondary, 12, 11.4);
            _cmdModeBtn.ToolTip = "当前：打开网页模式（点击切换为向光标输入文字）";
            _commandPlaceholder.Text = "输入网址，回车打开";
        }
        else
        {
            _cmdModeBtn.Content = UiTheme.CreateIconText("terminal", "输入", UiTheme.InkPrimary, UiTheme.InkPrimary, 12, 11.4);
            _cmdModeBtn.ToolTip = "当前：文字输入模式（点击切换为打开网页）";
            _commandPlaceholder.Text = "输入到远程光标并回车";
        }
    }

    private void SyncHotkeyStripVisibility()
    {
        bool show = _showHotkeys ?? _takeoverActive;
        bool didChange = show != (_hotkeyStrip.Visibility == Visibility.Visible);
        if (!didChange && _hotkeyToggleBtn.Tag is bool old && old == show) return;
        _hotkeyToggleBtn.Tag = show;
        _hotkeyStrip.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (show && didChange && UiMotion.Enabled) UiMotion.SlideFadeIn(_hotkeyStrip, 4, 0, 110);
        _hotkeyToggleBtn.Content = UiTheme.CreateVectorIcon("command", show ? UiTheme.InkPrimary : UiTheme.InkSecondary, 13.5);
    }

    private void UpdateCommandButton()
    {
        _commandSendBtn.IsEnabled = !_commandPending && !string.IsNullOrWhiteSpace(_commandInput.Text);
        _cmdModeBtn.IsEnabled = !_commandPending;
    }

    private async Task SubmitCommandInputAsync()
    {
        int edit = _commandEdits;
        string draft = _commandInput.Text;
        string raw = draft.Trim();
        if (_commandPending || string.IsNullOrEmpty(raw)) return;
        int connection = _connectionRevision;
        _commandPending = true;
        UpdateCommandButton();
        _commandSendBtn.Content = "…";
        try
        {
            bool accepted;
            if (_isUrlCommandMode || raw.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                raw.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                string u = raw;
                if (!u.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !u.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    u = "https://" + u;
                accepted = await SendInputAsync(new JsonObject { ["action"] = "open_url", ["url"] = u });
            }
            else
            {
                if (!await EnsureTakeoverAsync() || connection != _connectionRevision) return;
                accepted = await SendInputAsync(new JsonObject { ["action"] = "type", ["text"] = raw, ["press_enter"] = true });
            }
            if (accepted && connection == _connectionRevision && _commandEdits == edit)
                _commandInput.Clear();
        }
        finally
        {
            _commandPending = false;
            _commandSendBtn.Content = UiTheme.CreateVectorIcon("send", UiTheme.PrimaryBtnFg, 13.5);
            UpdateCommandButton();
        }
    }

    private void ToggleCloudChatDrawer(bool expanded)
    {
        _cloudChatExpanded = expanded;
        _cloudChatDrawer.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        _cloudChatRow.Height = expanded ? new GridLength(1.4, GridUnitType.Star) : new GridLength(0);
        _cloudChatRow.MaxHeight = 320;
        SyncPolling();
        if (expanded)
        {
            if (UiMotion.Enabled) UiMotion.SlideFadeIn(_cloudChatDrawer, 7, 0, 140);
            if (_active && IsVisible) _chatInput.Focus();
        }
        else if (_active && IsVisible) _commandInput.Focus();
    }

    private void OnHostStateChanged(object? sender, EventArgs e) => SyncPolling();

    private void SyncPolling()
    {
        bool show = IsVisible && IsLoaded && _hostWindow?.WindowState != WindowState.Minimized &&
                    _active && !_testPreviewMode && _config.IsConfigured;
        bool start = show && !_screenTimer.IsEnabled;
        bool resumeChat = show && _cloudChatExpanded && !_chatTimer.IsEnabled;
        _screenTimer.IsEnabled = show;
        _chatTimer.IsEnabled = show && _cloudChatExpanded;
        if (!show)
        {
            _rippleTimer.Stop();
            _clickRipple.Visibility = Visibility.Collapsed;
        }
        if (start) _ = BootstrapAsync();
        else if (resumeChat) _ = PollChatOnceAsync(forceScroll: true);
    }

    public void SetActive(bool active)
    {
        _active = active;
        if (active && !_testPreviewMode)
        {
            ChangeConnection(CloudPcConfigStore.Load(_dataDir));
            SyncConfiguredVisibility();
        }
        SyncPolling();
    }

    private void ChangeConnection(CloudPcConfig config)
    {
        if (_config == config) return;
        _connectionRevision++;
        _screenTimer.Stop();
        _chatTimer.Stop();
        _config = config;
        _pcOnline = false;
        _screenImage.Source = null;
        _screenImage.Visibility = Visibility.Collapsed;
        _viewportPlaceholder.Visibility = Visibility.Visible;
        _viewportHintText.Text = "正在连接远程桌面…";
        _statusMetaText.Text = config.IsConfigured ? "· 连接中" : "· 未连接";
        _statusDot.Fill = config.IsConfigured ? UiTheme.AmberText : UiTheme.InkMuted;
        _monitorTitleText.Text = "Windows 实时桌面";
        _lastFrameSeq = 0;
        _lastWinSig = "";
        _windowStrip.Children.Clear();
        _showHotkeys = null;
        ApplyTakeoverUi(new JsonObject());
        _isUrlCommandMode = true;
        SyncCommandModeUi();
        _chatDrafts.Clear();
        _cloudSession = "main";
        _cloudRoom = "role:lead";
        _cloudRoles = new JsonArray();
        _roleCombo.Items.Clear();
        _roleCombo.Items.Add(new ComboBoxItem { Content = "总管", Tag = _cloudRoom });
        _roleCombo.SelectedIndex = 0;
        foreach (var input in new[] { _chatInput, _commandInput })
        {
            input.IsUndoEnabled = false;
            input.Clear();
            input.IsUndoEnabled = true;
        }
        ResetCloudChat();
    }

    internal void ApplyPreviewForTest(string? imagePath, string activeWindow, string[]? windows, bool takeover)
    {
        _testPreviewMode = true;
        _screenTimer.Stop();
        _chatTimer.Stop();
        SyncConfiguredVisibility();
        _pcOnline = true;
        _statusDot.Fill = UiTheme.Emerald;
        _statusMetaText.Text = "· 在线";
        _monitorTitleText.Text = string.IsNullOrWhiteSpace(activeWindow) ? "Windows 实时桌面" : activeWindow;

        if (!string.IsNullOrWhiteSpace(imagePath) && File.Exists(imagePath))
        {
            var bmp = new BitmapImage();
            using (var ms = new MemoryStream(File.ReadAllBytes(imagePath)))
            {
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.StreamSource = ms;
                bmp.EndInit();
                bmp.Freeze();
            }
            _screenImage.Source = bmp;
            _screenImage.Visibility = Visibility.Visible;
            _viewportPlaceholder.Visibility = Visibility.Collapsed;
        }
        if (windows != null)
        {
            var arr = new JsonArray();
            foreach (var w in windows) arr.Add(w);
            _lastWinSig = "";
            RenderWindowStrip(arr);
        }
        ApplyTakeoverUi(new JsonObject { ["active"] = takeover, ["requested_by_bot"] = false });
    }

    public async Task RefreshStatusBadgeAsync()
    {
        if (_testPreviewMode) return;
        ChangeConnection(CloudPcConfigStore.Load(_dataDir));
        SyncConfiguredVisibility();
        SyncPolling();
        int revision = _connectionRevision;
        if (!_config.IsConfigured)
        {
            _pcOnline = false;
            StatusChanged?.Invoke(false, false);
            return;
        }
        try
        {
            var st = await ApiGetJsonAsync("/api/cloud-screen/state");
            if (revision != _connectionRevision) return;
            _pcOnline = st?["pc_online"]?.GetValue<bool>() ?? false;
            StatusChanged?.Invoke(_pcOnline, true);
        }
        catch
        {
            if (revision != _connectionRevision) return;
            _pcOnline = false;
            StatusChanged?.Invoke(false, true);
        }
    }

    public void OpenConfigDialog()
    {
        var dlg = new CloudPcConfigDialog(_config, _http) { Owner = _ownerProvider() };
        dlg.ShowDialog();
        if (dlg.SavedConfig != null)
        {
            _testPreviewMode = false;
            ChangeConnection(dlg.SavedConfig);
            CloudPcConfigStore.Save(_dataDir, _config);
            _lastFrameSeq = 0;
            SyncConfiguredVisibility();
            if (_config.IsConfigured)
            {
                _notify("已保存云电脑连接", "success");
                SyncPolling();
                if (!_active) _ = RefreshStatusBadgeAsync();
            }
            else
            {
                _screenTimer.Stop();
                _chatTimer.Stop();
                _pcOnline = false;
                StatusChanged?.Invoke(false, false);
                _notify("已断开云电脑连接。", "info");
            }
            ConfigChanged?.Invoke();
        }
    }

    private void SyncConfiguredVisibility()
    {
        bool ok = _config.IsConfigured || _testPreviewMode;
        _unconfiguredCard.Visibility = ok ? Visibility.Collapsed : Visibility.Visible;
        _workGrid.Visibility = ok ? Visibility.Visible : Visibility.Collapsed;
        _takeoverBtn.Visibility = _refreshBtn.Visibility = _workGrid.Visibility;
        if (!ok)
        {
            _statusDot.Fill = UiTheme.InkMuted;
            _statusMetaText.Text = "· 未配置";
            _takeoverBanner.Visibility = Visibility.Collapsed;
        }
    }

    private async Task BootstrapAsync()
    {
        if (!_config.IsConfigured) return;
        try
        {
            int revision = _connectionRevision;
            var settings = await ApiGetJsonAsync("/api/settings");
            if (revision != _connectionRevision || !_screenTimer.IsEnabled) return;
            if (settings?["roles"] is JsonArray roles && roles.Count > 0)
            {
                _cloudRoles = roles;
                _roleCombo.Items.Clear();
                int selIdx = 0;
                for (int i = 0; i < roles.Count; i++)
                {
                    if (roles[i] is not JsonObject r) continue;
                    string rid = r["id"]?.GetValue<string>() ?? "lead";
                    string rname = r["name"]?.GetValue<string>() ?? rid;
                    string rk = "role:" + rid;
                    _roleCombo.Items.Add(new ComboBoxItem { Content = rname, Tag = rk });
                    if (rk == _cloudRoom) selIdx = _roleCombo.Items.Count - 1;
                }
                if (_roleCombo.Items.Count > 0) _roleCombo.SelectedIndex = selIdx;
            }
        }
        catch { }

        if (!_screenTimer.IsEnabled) return;
        await PollScreenOnceAsync();
        if (_chatTimer.IsEnabled) await PollChatOnceAsync(forceScroll: true);
    }

    private async Task<JsonObject?> ApiGetJsonAsync(string path)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, _config.NormalizedBaseUrl + path);
        req.Headers.Add("X-Device-Token", _config.Token);
        using var resp = await _http.SendAsync(req);
        if (!resp.IsSuccessStatusCode) return null;
        string body = await resp.Content.ReadAsStringAsync();
        return JsonNode.Parse(body) as JsonObject;
    }

    private async Task<JsonObject?> ApiPostJsonAsync(string path, JsonObject payload)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, _config.NormalizedBaseUrl + path);
        req.Headers.Add("X-Device-Token", _config.Token);
        req.Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json");
        using var resp = await _http.SendAsync(req);
        string body = await resp.Content.ReadAsStringAsync();
        if (!resp.IsSuccessStatusCode)
        {
            string err = "";
            try { err = JsonNode.Parse(body)?["error"]?.GetValue<string>() ?? ""; } catch { }
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(err) ? $"请求失败（HTTP {(int)resp.StatusCode}）" : err);
        }
        return string.IsNullOrWhiteSpace(body) ? new JsonObject() : JsonNode.Parse(body) as JsonObject;
    }

    private async Task PollScreenOnceAsync()
    {
        if (_testPreviewMode || !_active || !_config.IsConfigured || _screenInFlight) return;
        _screenInFlight = true;
        int revision = _connectionRevision;
        int request = _takeoverRevision;
        try
        {
            var st = await ApiGetJsonAsync("/api/cloud-screen/state");
            if (revision != _connectionRevision || !_screenTimer.IsEnabled) return;
            if (st == null) { ShowScreenUnavailable(); return; }
            _pcOnline = st["pc_online"]?.GetValue<bool>() ?? false;
            string activeWin = st["active_window"]?.GetValue<string>() ?? "";
            long seq = st["seq"]?.GetValue<long>() ?? 0;

            _statusDot.Fill = _pcOnline ? UiTheme.Emerald : UiTheme.AmberText;
            _statusMetaText.Text = _pcOnline ? "· 在线" : "· 等待上线";
            _monitorTitleText.Text = !string.IsNullOrWhiteSpace(activeWin)
                ? activeWin
                : (_pcOnline ? "Windows 实时桌面" : "暂时离线");
            StatusChanged?.Invoke(_pcOnline, true);

            if (!_changingTakeover && request == _takeoverRevision && st["takeover"] is JsonObject tk)
                ApplyTakeoverUi(tk);
            if (st["windows"] is JsonArray wins) RenderWindowStrip(wins);

            if (!_pcOnline)
            {
                _viewportHintText.Text = "云电脑暂时离线，上线后自动恢复";
                _viewportPlaceholder.Visibility = Visibility.Visible;
                _screenImage.Visibility = Visibility.Collapsed;
                _lastFrameSeq = 0;
                return;
            }
            if (seq > 0 && seq != _lastFrameSeq)
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, $"{_config.NormalizedBaseUrl}/api/cloud-screen/frame?t={DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}");
                req.Headers.Add("X-Device-Token", _config.Token);
                using var resp = await _http.SendAsync(req);
                if (revision != _connectionRevision || !_screenTimer.IsEnabled) return;
                if (!resp.IsSuccessStatusCode) { ShowScreenUnavailable(); return; }
                byte[] bytes = await resp.Content.ReadAsByteArrayAsync();
                if (revision != _connectionRevision || !_screenTimer.IsEnabled) return;
                if (bytes.Length <= 200) { ShowScreenUnavailable(); return; }
                var bmp = new BitmapImage();
                using (var ms = new MemoryStream(bytes))
                {
                    bmp.BeginInit();
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.StreamSource = ms;
                    bmp.EndInit();
                    bmp.Freeze();
                }
                _screenImage.Source = bmp;
                _screenImage.Visibility = Visibility.Visible;
                _viewportPlaceholder.Visibility = Visibility.Collapsed;
                _lastFrameSeq = seq;
            }
            else if (_screenImage.Visibility != Visibility.Visible)
                _viewportHintText.Text = "等待第一帧画面…";
        }
        catch
        {
            if (revision == _connectionRevision && _screenTimer.IsEnabled) ShowScreenUnavailable();
        }
        finally { _screenInFlight = false; }
    }

    private void ShowScreenUnavailable()
    {
        if (_pcOnline)
        {
            _pcOnline = false;
            StatusChanged?.Invoke(false, true);
        }
        _statusMetaText.Text = "· 重连中";
        _statusDot.Fill = UiTheme.AmberText;
        _monitorModeText.Text = "画面已暂停";
        _hoverHintPill.Visibility = Visibility.Collapsed;
        _monitorModeDot.Fill = UiTheme.AmberText;
        _viewportPlaceholder.Visibility = Visibility.Visible;
        _viewportHintText.Text = "暂时无法获取画面，正在重试…";
        _screenImage.Visibility = Visibility.Collapsed;
        _lastFrameSeq = 0;
    }

    private void ApplyTakeoverUi(JsonObject tk)
    {
        bool prior = _takeoverActive;
        _takeoverActive = tk["active"]?.GetValue<bool>() ?? false;
        _takeoverRequestedByBot = tk["requested_by_bot"]?.GetValue<bool>() ?? false;
        _takeoverReason = tk["reason"]?.GetValue<string>() ?? "";

        _takeoverBtn.Content = _takeoverActive ? "交还给助手" : "接管控制";
        _takeoverBtn.Background = _takeoverActive ? UiTheme.PrimaryBtnBg : UiTheme.CardWhite;
        _takeoverBtn.BorderBrush = _takeoverActive ? UiTheme.PrimaryBtnBg : UiTheme.LineBorder;
        _takeoverBtn.Foreground = _takeoverActive ? UiTheme.PrimaryBtnFg : UiTheme.InkPrimary;

        _monitorCard.BorderBrush = _takeoverActive ? UiTheme.AmberText : UiTheme.LineBorder;
        _monitorModeDot.Fill = _takeoverActive ? UiTheme.AmberText : (_pcOnline ? UiTheme.Emerald : UiTheme.InkMuted);
        _monitorModeText.Text = !_pcOnline ? "等待上线" : _takeoverActive ? "人工接管中" : "实时观看";
        if (prior != _takeoverActive)
        {
            _showHotkeys = null;
            _hoverHintPill.Visibility = Visibility.Collapsed;
            if (_commandInput.Text.Length == 0) _isUrlCommandMode = !_takeoverActive;
            SyncCommandModeUi();
        }
        SyncHotkeyStripVisibility();

        _takeoverBanner.Visibility = _takeoverRequestedByBot ? Visibility.Visible : Visibility.Collapsed;
        _takeoverBannerText.Text = string.IsNullOrWhiteSpace(_takeoverReason)
            ? "助手请求你接管" : _takeoverReason;
        _takeoverBannerText.ToolTip = _takeoverBannerText.Text;
    }

    private void FitWindowShortcuts()
    {
        int count = Math.Clamp((int)((_monitorHeaderBar.ActualWidth - 198) / 98), 0, 3);
        for (int i = 0; i < _windowStrip.Children.Count; i++)
            _windowStrip.Children[i].Visibility = i < count ? Visibility.Visible : Visibility.Collapsed;
    }

    private string _lastWinSig = "";
    private void RenderWindowStrip(JsonArray wins)
    {
        var list = wins.Select(x => x?.GetValue<string>()?.Trim() ?? "").Where(x => !string.IsNullOrEmpty(x)).Take(3).ToList();
        string sig = string.Join("|", list);
        if (sig == _lastWinSig) return;
        _lastWinSig = sig;
        _windowStrip.Children.Clear();
        _windowStrip.Visibility = list.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (string title in list)
        {
            string cap = title;
            var btn = UiTheme.CreatePillButton("", quiet: true);
            btn.Content = new TextBlock { Text = title, MaxWidth = 72, TextTrimming = TextTrimming.CharacterEllipsis };
            btn.FontSize = 10.4;
            btn.Padding = new Thickness(7, 2, 7, 2);
            btn.Margin = new Thickness(0, 0, 4, 0);
            btn.Foreground = UiTheme.InkMuted;
            btn.ToolTip = "切换焦点到窗口：" + title;
            btn.Click += async (_, _) => await SendInputAsync(new JsonObject { ["action"] = "focus_window", ["title"] = cap });
            _windowStrip.Children.Add(btn);
        }
        FitWindowShortcuts();
    }

    private (int x, int y)? ComputeImageCoords(Point posOnImage)
    {
        double w = _screenImage.ActualWidth;
        double h = _screenImage.ActualHeight;
        if (w < 2 || h < 2) return null;
        double rx = posOnImage.X / w;
        double ry = posOnImage.Y / h;
        if (rx < 0 || rx > 1 || ry < 0 || ry > 1) return null;
        return (Math.Clamp((int)Math.Round(rx * 1000), 0, 1000), Math.Clamp((int)Math.Round(ry * 1000), 0, 1000));
    }

    private void FlashRipple(Point posInVp)
    {
        if (!UiMotion.Enabled) return;
        Canvas.SetLeft(_clickRipple, posInVp.X - 9);
        Canvas.SetTop(_clickRipple, posInVp.Y - 9);
        _clickRipple.Visibility = Visibility.Visible;
        _rippleTimer.Stop();
        _rippleTimer.Start();
    }

    private async Task<bool> SendInputAsync(JsonObject cmd)
    {
        if (_testPreviewMode || !_config.IsConfigured || !_active) return false;
        int revision = _connectionRevision;
        try
        {
            var result = await ApiPostJsonAsync("/api/cloud-screen/input", cmd);
            if (revision != _connectionRevision) return false;
            if (result?["ok"]?.GetValue<bool>() != true)
                throw new InvalidOperationException("未收到操作确认，请先核对画面。");
            await Task.Delay(220);
            if (revision == _connectionRevision && _screenTimer.IsEnabled) await PollScreenOnceAsync();
            return true;
        }
        catch (Exception ex)
        {
            if (revision == _connectionRevision) _notify("云电脑操作失败：" + ex.Message, "warning");
            return false;
        }
    }

    private async Task<bool> EnsureTakeoverAsync()
    {
        if (_changingTakeover) return false;
        if (!_takeoverActive) await SetTakeoverAsync("take");
        return _takeoverActive && _active && !_changingTakeover;
    }

    private async Task SetTakeoverAsync(string action)
    {
        if (_testPreviewMode)
        {
            ApplyTakeoverUi(new JsonObject { ["active"] = action == "take", ["requested_by_bot"] = false });
            return;
        }
        if (!_config.IsConfigured) { OpenConfigDialog(); return; }
        if (_changingTakeover || !_active) return;
        int revision = _connectionRevision;
        _changingTakeover = true;
        _takeoverRevision++;
        _takeoverBtn.IsEnabled = _takeoverBanner.IsEnabled = false;
        _takeoverBtn.Content = action == "take" ? "接管中…" : "交还中…";
        try
        {
            var res = await ApiPostJsonAsync("/api/cloud-screen/takeover", new JsonObject { ["action"] = action, ["note"] = "" });
            if (revision != _connectionRevision) return;
            if (res?["takeover"] is not JsonObject tk || tk["active"]?.GetValue<bool>() != (action == "take"))
                throw new InvalidOperationException("未确认控制权变更，请刷新后重试。");
            ApplyTakeoverUi(tk);
            _notify(action == "take" ? "已接管云电脑" : "已交还控制权给助手", "info");
        }
        catch (Exception ex)
        {
            if (revision == _connectionRevision) _notify(ex.Message, "warning");
        }
        finally
        {
            _changingTakeover = false;
            _takeoverRevision++;
            _takeoverBtn.IsEnabled = _takeoverBanner.IsEnabled = true;
            _takeoverBtn.Content = _takeoverActive ? "交还给助手" : "接管控制";
        }
    }

    private void ResetCloudChat()
    {
        _chatRevision++;
        _cloudRuns = new JsonArray();
        _cloudEpoch = null;
        _expandedRuns.Clear();
        RenderEmptyChatGuide();
    }

    private void UpdateChatButtons()
    {
        bool ready = !_sending && !_creatingSession;
        _roleCombo.IsEnabled = _newSessionButton.IsEnabled = ready;
        _chatSendBtn.IsEnabled = ready && !string.IsNullOrWhiteSpace(_chatInput.Text);
        _chatSendBtn.Content = _sending ? "发送中…" : "发送";
        _newSessionButton.Content = _creatingSession ? "新建中…" : "新对话";
    }

    private async Task PollChatOnceAsync(bool forceScroll)
    {
        if (!_active || !_config.IsConfigured || !_chatTimer.IsEnabled || _testPreviewMode) return;
        if (_chatInFlight)
        {
            _pendingChatRefresh |= forceScroll;
            return;
        }
        _chatInFlight = true;
        int revision = _chatRevision;
        try
        {
            string url = $"/api/runs?room={Uri.EscapeDataString(_cloudRoom)}&session={Uri.EscapeDataString(_cloudSession)}";
            var data = await ApiGetJsonAsync(url);
            if (data == null || revision != _chatRevision || !_chatTimer.IsEnabled) return;
            if (data["runs"] is not JsonArray runs || !MatchesCloudSession(data) ||
                runs.OfType<JsonObject>().Any(r => !MatchesCloudSession(r))) return;
            int epoch = data["epoch"]?.GetValue<int>() ?? 0;
            if (!forceScroll && _cloudEpoch == epoch && JsonNode.DeepEquals(_cloudRuns, runs)) return;
            _cloudEpoch = epoch;
            foreach (string id in _expandedRuns.Keys.ToArray())
            {
                var current = runs.OfType<JsonObject>().FirstOrDefault(r => r["id"]?.ToString() == id);
                var prior = _cloudRuns.OfType<JsonObject>().FirstOrDefault(r => r["id"]?.ToString() == id);
                if (current == null || !JsonNode.DeepEquals(current, prior)) _expandedRuns.Remove(id);
            }
            _cloudRuns = runs;
            RenderCloudChat(forceScroll);
        }
        catch { }
        finally
        {
            _chatInFlight = false;
            if (_pendingChatRefresh)
            {
                _pendingChatRefresh = false;
                _ = PollChatOnceAsync(forceScroll: true);
            }
        }
    }

    private bool MatchesCloudSession(JsonObject item) =>
        (item["room"] == null || item["room"]?.ToString() == _cloudRoom) &&
        (item["session"] == null || item["session"]?.ToString() == _cloudSession);

    private async Task ExpandCloudReplyAsync(JsonObject summary, Button button)
    {
        if (!button.IsEnabled || !_chatTimer.IsEnabled || _testPreviewMode || !_active) return;
        int revision = _chatRevision;
        string id = summary["id"]!.ToString();
        button.IsEnabled = false;
        button.Content = "读取中…";
        try
        {
            // The relay lists 110-character previews. Only an explicit expansion needs a detail request.
            var detail = await ApiGetJsonAsync("/api/run?id=" + Uri.EscapeDataString(id));
            if (revision != _chatRevision || !_chatTimer.IsEnabled) return;
            if (detail == null || detail["id"]?.ToString() != id || !MatchesCloudSession(detail) ||
                (!detail.ContainsKey("result") && !detail.ContainsKey("error")) ||
                (detail["epoch"] is { } actual && summary["epoch"] is { } expected && !JsonNode.DeepEquals(actual, expected)))
                throw new InvalidOperationException();
            if (!_cloudRuns.OfType<JsonObject>().Any(r => r["id"]?.ToString() == id && JsonNode.DeepEquals(r, summary))) return;
            _expandedRuns[id] = (detail["prompt"]?.ToString() ?? summary["prompt"]?.ToString() ?? "",
                detail["result"]?.ToString() ?? summary["snippet"]?.ToString() ?? "", detail["error"]?.ToString() ?? "");
            RenderCloudChat(false);
        }
        catch
        {
            if (revision == _chatRevision && _chatTimer.IsEnabled) _notify("未能读取全文，已保留摘要。", "warning");
        }
        finally
        {
            button.Content = "查看全文";
            button.IsEnabled = true;
        }
    }

    private void RenderEmptyChatGuide()
    {
        _chatList.Children.Clear();
        var box = new WrapPanel { Margin = new Thickness(0, 2, 0, 0) };
        var presets = new[]
        {
            ("打开浏览器", "请帮我打开云电脑上的 Chrome 浏览器，准备处理网页任务。"),
            ("查看桌面", "请截取当前云电脑屏幕并告诉我屏幕上正在显示什么。"),
            ("检查状态", "请简单汇报一下云电脑当前是否正常运行、可用内存和磁盘空间情况。"),
        };
        foreach (var (lbl, prompt) in presets)
        {
            string cap = prompt;
            var b = UiTheme.CreatePillButton(lbl);
            b.HorizontalAlignment = HorizontalAlignment.Stretch;
            b.HorizontalContentAlignment = HorizontalAlignment.Left;
            b.FontSize = 11.4;
            b.Padding = new Thickness(10, 6, 10, 6);
            b.Margin = new Thickness(0, 0, 6, 6);
            b.ToolTip = cap;
            b.Click += async (_, _) => await SendCloudPromptAsync(cap, fromInput: false);
            box.Children.Add(b);
        }
        _chatList.Children.Add(box);
    }

    private void RenderCloudChat(bool forceScroll)
    {
        if (_cloudRuns.Count == 0)
        {
            RenderEmptyChatGuide();
            return;
        }
        bool nearBottom = forceScroll || (_chatScroll.ScrollableHeight - _chatScroll.VerticalOffset < 80);
        _chatList.Children.Clear();

        string botName = (_roleCombo.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "云端助手";

        // /api/runs is newest first. Read from the bottom of the list to display the oldest turn first.
        foreach (var r in _cloudRuns.OfType<JsonObject>().Reverse())
        {
            string id = r["id"]?.ToString() ?? "";
            string prompt = r["prompt"]?.GetValue<string>() ?? "";
            string status = r["status"]?.GetValue<string>() ?? "done";
            string result = r["result"]?.GetValue<string>() ?? r["snippet"]?.GetValue<string>() ?? "";
            string error = r["error"]?.GetValue<string>() ?? "";
            bool expanded = _expandedRuns.TryGetValue(id, out var full);
            if (expanded) (prompt, result, error) = full;
            bool canExpand = !expanded && id.Length > 0 && r["result"] == null &&
                status is not ("running" or "waiting_pc" or "queued") &&
                (prompt.Length >= 110 || result.Length >= 110 || (result.Length == 0 && error.Length == 0));

            string liveReply = "";
            if (r["live"] is JsonArray liveArr)
            {
                liveReply = string.Concat(liveArr.OfType<JsonObject>()
                    .Where(x => x["kind"]?.GetValue<string>() != "thought")
                    .Select(x => x["text"]?.GetValue<string>() ?? ""));
            }

            var uCard = new Border
            {
                Background = UiTheme.SurfaceUserBubble,
                BorderBrush = UiTheme.LineBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12, 12, 3, 12),
                Padding = new Thickness(10, 7, 10, 7),
                Margin = new Thickness(26, 0, 0, 8),
                HorizontalAlignment = HorizontalAlignment.Right,
                Child = UiTheme.CreateSelectableTextBox(prompt, UiTheme.InkPrimary, 12.2, 19),
            };
            _chatList.Children.Add(uCard);

            var bStack = new StackPanel { Margin = new Thickness(0, 0, 6, 14) };
            var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
            head.Children.Add(new TextBlock
            {
                Text = botName,
                FontSize = 11.8,
                FontWeight = FontWeights.SemiBold,
                Foreground = UiTheme.InkPrimary,
                VerticalAlignment = VerticalAlignment.Center,
            });
            string stLabel = status switch
            {
                "running" => "执行中…",
                "waiting_pc" => "等待云电脑",
                "failed" => "执行中断",
                "cancelled" or "canceled" or "stopped" => "已停止",
                "partial" => "部分完成",
                "done" => "已完成",
                _ => "等待中",
            };
            Brush stFg = status == "done" ? UiTheme.Emerald : status == "failed" ? UiTheme.DangerText : UiTheme.InkSecondary;
            var stBadge = UiTheme.CreateBadge(stLabel, UiTheme.CardSoft, stFg);
            stBadge.Margin = new Thickness(6, 0, 0, 0);
            head.Children.Add(stBadge);
            bStack.Children.Add(head);

            string bodyText = status == "running"
                ? (!string.IsNullOrWhiteSpace(liveReply) ? liveReply : (string.IsNullOrWhiteSpace(result) ? "正在云电脑执行任务…" : result))
                : (!string.IsNullOrWhiteSpace(result) ? result : error);

            bStack.Children.Add(UiTheme.CreateSelectableTextBox(
                string.IsNullOrWhiteSpace(bodyText) ? (canExpand ? "暂无摘要" : "（无文本输出）") : bodyText,
                !string.IsNullOrEmpty(error) && string.IsNullOrEmpty(result) ? UiTheme.DangerText : UiTheme.InkPrimary,
                12.2,
                19));
            if (canExpand)
            {
                var more = UiTheme.CreatePillButton("查看全文", quiet: true);
                more.HorizontalAlignment = HorizontalAlignment.Left;
                more.Click += async (_, _) => await ExpandCloudReplyAsync(r, more);
                bStack.Children.Add(more);
            }
            _chatList.Children.Add(bStack);
        }

        if (nearBottom) _chatScroll.ScrollToEnd();
    }

    private async Task SendCloudPromptAsync(string rawPrompt, bool fromInput = true)
    {
        string prompt = (rawPrompt ?? "").Trim();
        if (string.IsNullOrEmpty(prompt) || _creatingSession || _sending || !_config.IsConfigured || _testPreviewMode) return;
        int revision = _chatRevision;
        int edit = _promptEdits;
        _sending = true;
        UpdateChatButtons();
        try
        {
            if (_cloudEpoch == null) await PollChatOnceAsync(forceScroll: true);
            if (revision != _chatRevision) return;
            if (_cloudEpoch == null) throw new InvalidOperationException("尚未读取到当前会话，请稍后重试。");
            string roleId = _cloudRoom.StartsWith("role:") ? _cloudRoom[5..] : "lead";
            var payload = new JsonObject
            {
                ["mode"] = "chat",
                ["room"] = _cloudRoom,
                ["role"] = roleId,
                ["session"] = _cloudSession,
                ["epoch"] = _cloudEpoch.Value,
                ["runtime"] = "configured",
                ["local"] = false,
                ["allow_cloud_tools"] = true,
                ["allow_workspace_edits"] = false,
                ["computer_use"] = false,
                ["lead_routing"] = false,
                ["prompt"] = prompt,
            };
            var lastDone = _cloudRuns.OfType<JsonObject>().FirstOrDefault(r =>
                r["status"]?.ToString() == "done" && (r["epoch"]?.GetValue<int>() ?? 0) == _cloudEpoch &&
                r["runtime"]?.ToString() is null or "configured" && r["local"]?.GetValue<bool>() != true &&
                (r["mode"]?.ToString() is null or "chat" or "fanout" ||
                    (_cloudRoom == "role:lead" && r["mode"]?.ToString() is "dispatch" or "swarm")));
            if (lastDone?["id"]?.GetValue<string>() is string prevId && !string.IsNullOrEmpty(prevId))
                payload["previous"] = prevId;

            var reply = await ApiPostJsonAsync("/api/runs", payload);
            if (revision != _chatRevision) return;
            if (string.IsNullOrWhiteSpace(reply?["id"]?.ToString()))
                throw new InvalidOperationException("未收到任务编号，请先核对对话记录。");
            if (fromInput && edit == _promptEdits && _chatInput.Text == rawPrompt) _chatInput.Clear();
            await PollChatOnceAsync(forceScroll: true);
        }
        catch (Exception ex)
        {
            if (revision == _chatRevision) _notify("发送云端任务失败：" + ex.Message, "warning");
        }
        finally
        {
            _sending = false;
            UpdateChatButtons();
        }
    }

    private async Task NewCloudSessionAsync()
    {
        if (!_config.IsConfigured || _testPreviewMode || _creatingSession || _sending) return;
        int revision = _chatRevision;
        _creatingSession = true;
        UpdateChatButtons();
        try
        {
            var res = await ApiPostJsonAsync("/api/sessions", new JsonObject { ["action"] = "new", ["room"] = _cloudRoom });
            if (revision != _chatRevision) return;
            string? session = res?["session"]?.GetValue<string>() ?? res?["id"]?.GetValue<string>();
            if (string.IsNullOrWhiteSpace(session)) throw new InvalidOperationException("未收到新对话编号，请重试。");
            _cloudSession = session;
            ResetCloudChat();
            await PollChatOnceAsync(forceScroll: true);
        }
        catch (Exception ex)
        {
            if (revision == _chatRevision) _notify(ex.Message, "warning");
        }
        finally
        {
            _creatingSession = false;
            UpdateChatButtons();
        }
    }
}
