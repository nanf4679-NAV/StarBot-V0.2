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
            Text = "填写你的 7×24 云电脑工作站地址与访问令牌，保存后即可在桌面端直接查看云电脑实时画面、键鼠接管操作并与云端助手对话。",
            FontSize = 12,
            Foreground = UiTheme.InkSecondary,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 12),
        });

        body.Children.Add(StarryDialogChrome.Label("云电脑工作站地址（HTTPS，如 https://your-relay.example.com/starbot）"));
        var urlBox = UiTheme.CreateInputBox();
        urlBox.Text = string.IsNullOrWhiteSpace(current.RelayUrl)
            ? ""
            : current.RelayUrl;
        urlBox.ToolTip = "填写自托管的 StarBot 云端中转 HTTPS 地址，例如 https://your-relay.example.com/starbot";
        urlBox.Margin = new Thickness(0, 0, 0, 10);
        body.Children.Add(urlBox);

        body.Children.Add(StarryDialogChrome.Label("访问令牌（Device Token，Windows DPAPI 本地加密保存）"));
        var tokenBox = new PasswordBox
        {
            Background = UiTheme.BrushHex("#141722"),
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

        var footer = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 8, 0, 0) };
        var clearBtn = UiTheme.CreatePillButton("断开并清除", quiet: true);
        clearBtn.Foreground = UiTheme.DangerText;
        clearBtn.Click += (_, _) =>
        {
            SavedConfig = new CloudPcConfig("", "");
            Close();
        };
        DockPanel.SetDock(clearBtn, Dock.Left);

        var saveBtn = UiTheme.CreatePillButton("测试连接并保存", primary: true);
        saveBtn.Click += async (_, _) =>
        {
            string url = urlBox.Text.Trim().TrimEnd('/');
            string tok = tokenBox.Password.Trim();
            if (!url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) &&
                !url.StartsWith("http://127.0.0.1", StringComparison.OrdinalIgnoreCase))
            {
                statusText.Foreground = UiTheme.DangerText;
                statusText.Text = "请输入以 https:// 开头的云电脑工作站地址。";
                return;
            }
            if (string.IsNullOrEmpty(tok))
            {
                statusText.Foreground = UiTheme.DangerText;
                statusText.Text = "请粘贴访问令牌（Device Token）。";
                return;
            }
            saveBtn.IsEnabled = false;
            statusText.Foreground = UiTheme.Lagoon;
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
                saveBtn.IsEnabled = true;
            }
        };
        DockPanel.SetDock(saveBtn, Dock.Right);

        footer.Children.Add(clearBtn);
        footer.Children.Add(saveBtn);
        body.Children.Add(footer);
    }
}

/// <summary>
/// 桌面端内嵌「云电脑工作台」：
/// 左侧为 7×24 云电脑实时交互桌面（支持鼠标点击、双击、右键、滚轮、文字输入、快捷键与窗口切换），
/// 右侧为云端助手对话与任务派发面板，与主窗口无缝融为一体。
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
    private string _cloudRoom = "role:lead";
    private string _cloudSession = "main";
    private string _lastChatSig = "";
    private JsonArray _cloudRoles = new();
    private JsonArray _cloudRuns = new();

    private readonly DispatcherTimer _screenTimer;
    private readonly DispatcherTimer _chatTimer;

    // UI Elements
    private readonly Ellipse _statusDot;
    private readonly TextBlock _statusText;
    private readonly TextBlock _activeWindowText;
    private readonly Button _takeoverBtn;
    private readonly Border _takeoverBanner;
    private readonly TextBlock _takeoverBannerText;

    private readonly Border _unconfiguredCard;
    private readonly Grid _workGrid;
    private readonly Border _cloudChatDrawer;
    private readonly RowDefinition _cloudChatRow;
    private readonly Button _cloudChatToggleBtn;
    private bool _cloudChatExpanded;

    private readonly Border _viewportCard;
    private readonly Image _screenImage;
    private readonly StackPanel _viewportPlaceholder;
    private readonly TextBlock _viewportHintText;
    private readonly Border _watchHintPill;
    private readonly Ellipse _clickRipple;
    private readonly Canvas _rippleCanvas;
    private readonly WrapPanel _windowStrip;
    private readonly TextBox _urlInput;
    private readonly TextBox _remoteTypeInput;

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

        Background = UiTheme.BrushHex("#0B0C11");
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 顶部栏
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 接管请求提示条
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // 主体

        // =====================================================================
        // 1. 一体化精简顶部控制栏
        // =====================================================================
        var headerBorder = new Border
        {
            Background = UiTheme.BrushHex("#0E1017"),
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(12, 8, 10, 8),
        };
        var headDock = new DockPanel();

        var rightBtns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        _takeoverBtn = UiTheme.CreatePillButton("接管控制", lagoon: true);
        _takeoverBtn.FontSize = 11.4;
        _takeoverBtn.Padding = new Thickness(9, 4, 9, 4);
        _takeoverBtn.Margin = new Thickness(0, 0, 4, 0);
        _takeoverBtn.Click += async (_, _) => await SetTakeoverAsync(_takeoverActive ? "release" : "take");

        var refreshBtn = UiTheme.CreatePillButton("刷新", quiet: true);
        refreshBtn.FontSize = 11.4;
        refreshBtn.Padding = new Thickness(7, 4, 7, 4);
        refreshBtn.Margin = new Thickness(0, 0, 3, 0);
        refreshBtn.ToolTip = "立即抓取一帧最新云电脑画面";
        refreshBtn.Click += async (_, _) =>
        {
            await SendInputAsync(new JsonObject { ["action"] = "capture" });
            _lastFrameSeq = 0;
            await PollScreenOnceAsync();
        };

        _cloudChatToggleBtn = UiTheme.CreatePillButton("云端助手", quiet: true);
        _cloudChatToggleBtn.FontSize = 11.4;
        _cloudChatToggleBtn.Padding = new Thickness(7, 4, 7, 4);
        _cloudChatToggleBtn.Margin = new Thickness(0, 0, 3, 0);
        _cloudChatToggleBtn.ToolTip = "展开或折叠云端本地原生助手（平时直接在左侧指挥主页 Bot 即可操作本云电脑）";
        _cloudChatToggleBtn.Click += (_, _) => ToggleCloudChatDrawer(!_cloudChatExpanded);

        var cfgBtn = UiTheme.CreatePillButton("连接", quiet: true);
        cfgBtn.FontSize = 11.4;
        cfgBtn.Padding = new Thickness(7, 4, 7, 4);
        cfgBtn.Margin = new Thickness(0, 0, 3, 0);
        cfgBtn.ToolTip = "配置或更换云电脑中转连接";
        cfgBtn.Click += (_, _) => OpenConfigDialog();

        var closeBtn = UiTheme.CreatePillButton("×", quiet: true);
        closeBtn.FontSize = 13.5;
        closeBtn.FontWeight = FontWeights.SemiBold;
        closeBtn.Padding = new Thickness(7, 2.5, 7, 2.5);
        closeBtn.ToolTip = "收起右侧云电脑分屏画布";
        closeBtn.Click += (_, _) => RequestClose?.Invoke();

        rightBtns.Children.Add(_takeoverBtn);
        rightBtns.Children.Add(refreshBtn);
        rightBtns.Children.Add(_cloudChatToggleBtn);
        rightBtns.Children.Add(cfgBtn);
        rightBtns.Children.Add(closeBtn);
        DockPanel.SetDock(rightBtns, Dock.Right);
        headDock.Children.Add(rightBtns);

        var leftIdent = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var monitorBadge = new Border
        {
            Width = 26,
            Height = 26,
            CornerRadius = new CornerRadius(8),
            Background = UiTheme.BrushHex("#13221D"),
            BorderBrush = UiTheme.BrushHex("#204F3E"),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = UiTheme.CreateVectorIcon("monitor", UiTheme.Emerald, 13),
        };
        leftIdent.Children.Add(monitorBadge);
        var titleCol = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var titleRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        titleRow.Children.Add(new TextBlock
        {
            Text = "Bot 的电脑",
            FontSize = 13.4,
            FontWeight = FontWeights.SemiBold,
            Foreground = UiTheme.InkPrimary,
            VerticalAlignment = VerticalAlignment.Center,
        });

        _statusDot = new Ellipse { Width = 6.5, Height = 6.5, Fill = UiTheme.AmberText, Margin = new Thickness(7, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center };
        _statusText = new TextBlock { Text = _config.IsConfigured ? "连接中…" : "未连接", FontSize = 10.8, Foreground = UiTheme.InkSecondary, VerticalAlignment = VerticalAlignment.Center };
        var statusPill = new Border
        {
            Background = UiTheme.BrushHex("#141722"),
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(1, 1.5, 7, 1.5),
            Margin = new Thickness(6, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { _statusDot, _statusText } },
        };
        titleRow.Children.Add(statusPill);
        titleCol.Children.Add(titleRow);

        _activeWindowText = new TextBlock
        {
            Text = "24 小时在线 · 实时观看并支持键鼠接管",
            FontSize = 10.6,
            Foreground = UiTheme.InkMuted,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 1, 8, 0),
        };
        titleCol.Children.Add(_activeWindowText);
        leftIdent.Children.Add(titleCol);
        headDock.Children.Add(leftIdent);

        headerBorder.Child = headDock;
        Grid.SetRow(headerBorder, 0);
        Children.Add(headerBorder);

        // =====================================================================
        // 2. 助手请求人工接管横幅
        // =====================================================================
        _takeoverBanner = new Border
        {
            Background = UiTheme.BrushHex("#281D0F"),
            BorderBrush = UiTheme.BrushHex("#6B4B1A"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(18, 8, 16, 8),
            Visibility = Visibility.Collapsed,
        };
        var tkDock = new DockPanel();
        var tkBtns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var tkTakeBtn = UiTheme.CreatePillButton("立即接管", primary: true);
        tkTakeBtn.Padding = new Thickness(10, 3.5, 10, 3.5);
        tkTakeBtn.Margin = new Thickness(0, 0, 6, 0);
        tkTakeBtn.Click += async (_, _) => await SetTakeoverAsync("take");
        var tkDoneBtn = UiTheme.CreatePillButton("已完成，交还给助手");
        tkDoneBtn.Padding = new Thickness(10, 3.5, 10, 3.5);
        tkDoneBtn.Click += async (_, _) => await SetTakeoverAsync("release");
        tkBtns.Children.Add(tkTakeBtn);
        tkBtns.Children.Add(tkDoneBtn);
        DockPanel.SetDock(tkBtns, Dock.Right);
        tkDock.Children.Add(tkBtns);

        _takeoverBannerText = new TextBlock
        {
            Text = "需要你手动完成登录或验证，完成后点击「交还给助手」。",
            FontSize = 12.2,
            Foreground = UiTheme.BrushHex("#FDE68A"),
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
        };
        tkDock.Children.Add(_takeoverBannerText);
        _takeoverBanner.Child = tkDock;
        Grid.SetRow(_takeoverBanner, 1);
        Children.Add(_takeoverBanner);

        // =====================================================================
        // 3. 主体区域：未配置引导卡 / 双栏实时工作台
        // =====================================================================
        var bodyHost = new Grid();
        Grid.SetRow(bodyHost, 2);
        Children.Add(bodyHost);

        // 3a. 未配置引导卡
        _unconfiguredCard = new Border
        {
            Background = UiTheme.BrushHex("#11131B"),
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(16),
            Padding = new Thickness(28, 26, 28, 26),
            MaxWidth = 440,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
        };
        var emptyStack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        emptyStack.Children.Add(new AvatarControl("code_forge", 56) { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 14) });
        emptyStack.Children.Add(new TextBlock
        {
            Text = "尚未连接 Bot 的电脑",
            FontSize = 17,
            FontWeight = FontWeights.SemiBold,
            Foreground = UiTheme.InkPrimary,
            HorizontalAlignment = HorizontalAlignment.Center,
        });
        emptyStack.Children.Add(new TextBlock
        {
            Text = "填入远程工作站地址和访问令牌后，即可随时观看画面、接管键鼠，并让主页所有助手直接操控它完成任务。",
            FontSize = 12.4,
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

        var rentBtn = UiTheme.CreatePillButton("还没有云电脑？查看自建云主机推荐（雨云等） ↗", quiet: true);
        rentBtn.HorizontalAlignment = HorizontalAlignment.Center;
        rentBtn.FontSize = 11.4;
        rentBtn.Foreground = UiTheme.BrushHex("#93C5FD");
        rentBtn.Margin = new Thickness(0, 10, 0, 0);
        rentBtn.Click += (_, _) =>
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("https://www.rainyun.com/MTI4ODA4OQ==_") { UseShellExecute = true }); }
            catch { }
        };
        emptyStack.Children.Add(rentBtn);
        emptyStack.Children.Add(new TextBlock
        {
            Text = "任意 Windows 云主机均可接入；以上链接含作者邀请码，完全自愿选用。",
            FontSize = 10.6,
            Foreground = UiTheme.InkMuted,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 4, 0, 0),
        });
        _unconfiguredCard.Child = emptyStack;
        bodyHost.Children.Add(_unconfiguredCard);

        // 3b. 一体化实时云电脑画布（默认 100% 专注云桌面，绝不抢占左侧主页面 Bot 对话；云端原生助手按需在底部折展）
        _workGrid = new Grid { Margin = new Thickness(10, 10, 10, 10) };
        _workGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // 实时云桌面主画布
        _cloudChatRow = new RowDefinition { Height = new GridLength(0) }; // 按需展开的云端原生助手抽屉
        _workGrid.RowDefinitions.Add(_cloudChatRow);

        // --- 上方（主区域）：云桌面画布 ---
        var screenCol = new Grid();
        screenCol.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 快捷网址栏
        screenCol.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // 实时画面
        screenCol.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 窗口切换条
        screenCol.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 键盘输入条
        screenCol.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 融合协作提示条

        var urlBar = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var openUrlBtn = UiTheme.CreatePillButton("打开网页");
        openUrlBtn.Padding = new Thickness(11, 5, 11, 5);
        openUrlBtn.Margin = new Thickness(6, 0, 0, 0);
        openUrlBtn.FontSize = 11.8;
        DockPanel.SetDock(openUrlBtn, Dock.Right);
        _urlInput = UiTheme.CreateInputBox();
        _urlInput.FontSize = 12.2;
        _urlInput.Padding = new Thickness(10, 5.5, 10, 5.5);
        _urlInput.Text = "";
        _urlInput.Tag = "url";
        var urlHint = new TextBlock
        {
            Text = "输入网址并在浏览器中打开…",
            FontSize = 11.8,
            Foreground = UiTheme.InkMuted,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0),
            IsHitTestVisible = false,
        };
        _urlInput.TextChanged += (_, _) => urlHint.Visibility = string.IsNullOrEmpty(_urlInput.Text) ? Visibility.Visible : Visibility.Collapsed;
        async Task SubmitUrlAsync()
        {
            string u = _urlInput.Text.Trim();
            if (string.IsNullOrEmpty(u)) return;
            if (!u.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !u.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                u = "https://" + u;
            _notify($"正在云电脑浏览器中打开 {u}…", "info");
            await SendInputAsync(new JsonObject { ["action"] = "open_url", ["url"] = u });
            _urlInput.Text = "";
        }
        openUrlBtn.Click += async (_, _) => await SubmitUrlAsync();
        _urlInput.KeyDown += async (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; await SubmitUrlAsync(); } };
        var urlHost = new Grid();
        urlHost.Children.Add(_urlInput);
        urlHost.Children.Add(urlHint);
        urlBar.Children.Add(openUrlBtn);
        urlBar.Children.Add(urlHost);
        Grid.SetRow(urlBar, 0);
        screenCol.Children.Add(urlBar);

        // 实时画面框
        _viewportCard = new Border
        {
            Background = UiTheme.BrushHex("#06070B"),
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1.2),
            CornerRadius = new CornerRadius(12),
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
            if (!_takeoverActive) await SetTakeoverAsync("take");
            string act = e.ClickCount >= 2 ? "double_click" : "click";
            await SendInputAsync(new JsonObject { ["action"] = act, ["x"] = pt.Value.x, ["y"] = pt.Value.y });
        };
        _screenImage.MouseRightButtonDown += async (_, e) =>
        {
            var pt = ComputeImageCoords(e.GetPosition(_screenImage));
            if (pt == null) return;
            e.Handled = true;
            FlashRipple(e.GetPosition(vpGrid));
            if (!_takeoverActive) await SetTakeoverAsync("take");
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
        };
        _viewportPlaceholder.Children.Add(UiTheme.CreateVectorIcon("monitor", UiTheme.InkMuted, 32));
        _viewportHintText = new TextBlock
        {
            Text = "正在拉取云电脑实时桌面画面…",
            FontSize = 12.6,
            Foreground = UiTheme.InkSecondary,
            Margin = new Thickness(0, 10, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        _viewportPlaceholder.Children.Add(_viewportHintText);
        vpGrid.Children.Add(_viewportPlaceholder);

        _watchHintPill = new Border
        {
            Background = UiTheme.BrushHex("#CC0E1118"),
            BorderBrush = UiTheme.LineStrong,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(12, 4.5, 12, 4.5),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 0, 12),
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false,
            Child = new TextBlock
            {
                Text = "观看模式 · 直接点击画面或右上角「接管控制」即可操作键鼠",
                FontSize = 11.2,
                Foreground = UiTheme.InkSecondary,
            },
        };
        vpGrid.Children.Add(_watchHintPill);

        _clickRipple = new Ellipse
        {
            Width = 18,
            Height = 18,
            Stroke = UiTheme.BrushHex("#FBBF24"),
            StrokeThickness = 2,
            Fill = new SolidColorBrush(Color.FromArgb(60, 251, 191, 36)),
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false,
        };
        _rippleCanvas = new Canvas { IsHitTestVisible = false };
        _rippleCanvas.Children.Add(_clickRipple);
        vpGrid.Children.Add(_rippleCanvas);

        _viewportCard.Child = vpGrid;
        Grid.SetRow(_viewportCard, 1);
        screenCol.Children.Add(_viewportCard);

        // 窗口切换条
        _windowStrip = new WrapPanel { Margin = new Thickness(0, 7, 0, 0), Visibility = Visibility.Collapsed };
        Grid.SetRow(_windowStrip, 2);
        screenCol.Children.Add(_windowStrip);

        // 底部远程文字输入与快捷键条
        var kbBar = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
        var keyBtns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        Button MakeKeyBtn(string label, Action onClick, bool primary = false)
        {
            var b = UiTheme.CreatePillButton(label, primary: primary, quiet: !primary);
            b.FontSize = 11.2;
            b.Padding = new Thickness(8, 4.5, 8, 4.5);
            b.Margin = new Thickness(4, 0, 0, 0);
            if (!primary)
            {
                b.Background = UiTheme.BrushHex("#141722");
                b.BorderBrush = UiTheme.LineBorder;
                b.Foreground = UiTheme.InkSecondary;
            }
            b.Click += (_, _) => onClick();
            return b;
        }
        _remoteTypeInput = UiTheme.CreateInputBox();
        _remoteTypeInput.FontSize = 12;
        _remoteTypeInput.Padding = new Thickness(10, 5, 10, 5);
        var typeHint = new TextBlock
        {
            Text = "输入文字发送到云电脑当前光标处…",
            FontSize = 11.5,
            Foreground = UiTheme.InkMuted,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0),
            IsHitTestVisible = false,
        };
        _remoteTypeInput.TextChanged += (_, _) => typeHint.Visibility = string.IsNullOrEmpty(_remoteTypeInput.Text) ? Visibility.Visible : Visibility.Collapsed;
        async Task SendTypeAsync(bool enter)
        {
            string txt = _remoteTypeInput.Text;
            if (string.IsNullOrEmpty(txt)) return;
            if (!_takeoverActive) await SetTakeoverAsync("take");
            _remoteTypeInput.Text = "";
            await SendInputAsync(new JsonObject { ["action"] = "type", ["text"] = txt, ["press_enter"] = enter });
        }
        _remoteTypeInput.KeyDown += async (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; await SendTypeAsync(true); } };

        keyBtns.Children.Add(MakeKeyBtn("发送文字", () => _ = SendTypeAsync(false), primary: true));
        keyBtns.Children.Add(MakeKeyBtn("回车", () => _ = SendInputAsync(new JsonObject { ["action"] = "hotkey", ["keys"] = "enter" })));
        keyBtns.Children.Add(MakeKeyBtn("退格", () => _ = SendInputAsync(new JsonObject { ["action"] = "hotkey", ["keys"] = "backspace" })));
        keyBtns.Children.Add(MakeKeyBtn("Esc", () => _ = SendInputAsync(new JsonObject { ["action"] = "hotkey", ["keys"] = "escape" })));
        keyBtns.Children.Add(MakeKeyBtn("Win", () => _ = SendInputAsync(new JsonObject { ["action"] = "hotkey", ["keys"] = "win" })));
        DockPanel.SetDock(keyBtns, Dock.Right);
        var typeHost = new Grid();
        typeHost.Children.Add(_remoteTypeInput);
        typeHost.Children.Add(typeHint);
        kbBar.Children.Add(keyBtns);
        kbBar.Children.Add(typeHost);
        Grid.SetRow(kbBar, 3);
        screenCol.Children.Add(kbBar);

        var unifiedNote = new Border
        {
            Background = UiTheme.BrushHex("#10141E"),
            BorderBrush = UiTheme.BrushHex("#1D2434"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(9, 5, 9, 5),
            Margin = new Thickness(0, 7, 0, 0),
            Child = new TextBlock
            {
                Text = "在左侧向总管或任意助手下达任务，即可自动操作这台电脑",
                FontSize = 11,
                Foreground = UiTheme.InkMuted,
                TextTrimming = TextTrimming.CharacterEllipsis,
            },
        };
        Grid.SetRow(unifiedNote, 4);
        screenCol.Children.Add(unifiedNote);

        Grid.SetRow(screenCol, 0);
        _workGrid.Children.Add(screenCol);

        // --- 下方（默认折叠）：云端原生助手抽屉（OpenCode），仅在用户主动点击「云端助手」时展开 ---
        var chatBorder = new Border
        {
            Background = UiTheme.BrushHex("#10121A"),
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(10, 8, 10, 8),
            Margin = new Thickness(0, 8, 0, 0),
            Visibility = Visibility.Collapsed,
        };
        _cloudChatDrawer = chatBorder;
        var chatCol = new Grid();
        chatCol.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 顶部栏
        chatCol.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // 消息流
        chatCol.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 输入框

        var chatHead = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var newSessBtn = UiTheme.CreatePillButton("新对话", quiet: true);
        newSessBtn.FontSize = 11.2;
        newSessBtn.Padding = new Thickness(8, 3, 8, 3);
        newSessBtn.Click += async (_, _) => await NewCloudSessionAsync();
        DockPanel.SetDock(newSessBtn, Dock.Right);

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
        _roleCombo.SelectionChanged += async (_, _) =>
        {
            if (_roleCombo.SelectedItem is ComboBoxItem { Tag: string rk } && rk != _cloudRoom)
            {
                _cloudRoom = rk;
                _cloudSession = "main";
                _lastChatSig = "";
                await PollChatOnceAsync(forceScroll: true);
            }
        };

        var chatHeadLeft = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        chatHeadLeft.Children.Add(new TextBlock
        {
            Text = "云端助手",
            FontSize = 13.2,
            FontWeight = FontWeights.SemiBold,
            Foreground = UiTheme.InkPrimary,
            VerticalAlignment = VerticalAlignment.Center,
        });
        chatHeadLeft.Children.Add(_roleCombo);
        chatHead.Children.Add(newSessBtn);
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
        Grid.SetRow(_chatScroll, 1);
        chatCol.Children.Add(_chatScroll);

        var compBox = new Border
        {
            Background = UiTheme.BrushHex("#141722"),
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(8, 6, 8, 6),
            Margin = new Thickness(0, 8, 0, 0),
        };
        var compGrid = new Grid();
        compGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        compGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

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
            MinHeight = 38,
            MaxHeight = 96,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        var chatPlaceholder = new TextBlock
        {
            Text = "给云电脑上的助手发任务（Enter 发送）…",
            FontSize = 12,
            Foreground = UiTheme.InkMuted,
            IsHitTestVisible = false,
            Margin = new Thickness(3, 2, 0, 0),
        };
        _chatInput.TextChanged += (_, _) => chatPlaceholder.Visibility = string.IsNullOrEmpty(_chatInput.Text) ? Visibility.Visible : Visibility.Collapsed;
        _chatInput.PreviewKeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None)
            {
                e.Handled = true;
                await SendCloudPromptAsync(_chatInput.Text);
            }
        };
        var chatInHost = new Grid();
        chatInHost.Children.Add(_chatInput);
        chatInHost.Children.Add(chatPlaceholder);
        Grid.SetRow(chatInHost, 0);
        compGrid.Children.Add(chatInHost);

        var sendDock = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
        _chatSendBtn = UiTheme.CreatePillButton("发送", primary: true);
        _chatSendBtn.FontSize = 11.6;
        _chatSendBtn.Padding = new Thickness(12, 4, 12, 4);
        _chatSendBtn.Click += async (_, _) => await SendCloudPromptAsync(_chatInput.Text);
        DockPanel.SetDock(_chatSendBtn, Dock.Right);

        var quickTip = new TextBlock
        {
            Text = "在云电脑 7×24 执行",
            FontSize = 10.6,
            Foreground = UiTheme.InkMuted,
            VerticalAlignment = VerticalAlignment.Center,
        };
        sendDock.Children.Add(_chatSendBtn);
        sendDock.Children.Add(quickTip);
        Grid.SetRow(sendDock, 1);
        compGrid.Children.Add(sendDock);

        compBox.Child = compGrid;
        Grid.SetRow(compBox, 2);
        chatCol.Children.Add(compBox);

        chatBorder.Child = chatCol;
        Grid.SetRow(chatBorder, 1);
        _workGrid.Children.Add(chatBorder);

        bodyHost.Children.Add(_workGrid);

        // 轮询定时器（仅在云电脑分屏打开时活跃，收起后自动暂停零消耗）
        _screenTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(550) };
        _screenTimer.Tick += async (_, _) => await PollScreenOnceAsync();

        _chatTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1600) };
        _chatTimer.Tick += async (_, _) => await PollChatOnceAsync(forceScroll: false);

        SyncConfiguredVisibility();
        RenderEmptyChatGuide();
    }

    private void ToggleCloudChatDrawer(bool expanded)
    {
        _cloudChatExpanded = expanded;
        _cloudChatDrawer.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        _cloudChatRow.Height = expanded ? new GridLength(248) : new GridLength(0);
        _cloudChatToggleBtn.Background = expanded ? UiTheme.BrushHex("#1B2133") : Brushes.Transparent;
        _cloudChatToggleBtn.BorderBrush = expanded ? UiTheme.BrushHex("#374162") : Brushes.Transparent;
        _cloudChatToggleBtn.Foreground = expanded ? UiTheme.InkPrimary : UiTheme.InkSecondary;
        if (expanded && _active && _config.IsConfigured)
        {
            _ = PollChatOnceAsync(forceScroll: true);
            _chatTimer.Start();
        }
        else
        {
            _chatTimer.Stop();
        }
    }

    public void SetActive(bool active)
    {
        _active = active;
        if (active)
        {
            _config = CloudPcConfigStore.Load(_dataDir);
            SyncConfiguredVisibility();
            if (_config.IsConfigured)
            {
                _ = BootstrapAsync();
                _screenTimer.Start();
                if (_cloudChatExpanded) _chatTimer.Start();
            }
        }
        else
        {
            _screenTimer.Stop();
            _chatTimer.Stop();
        }
    }

    public async Task RefreshStatusBadgeAsync()
    {
        _config = CloudPcConfigStore.Load(_dataDir);
        if (!_config.IsConfigured)
        {
            _pcOnline = false;
            StatusChanged?.Invoke(false, false);
            return;
        }
        try
        {
            var st = await ApiGetJsonAsync("/api/cloud-screen/state");
            _pcOnline = st?["pc_online"]?.GetValue<bool>() ?? false;
            StatusChanged?.Invoke(_pcOnline, true);
        }
        catch
        {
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
            _config = dlg.SavedConfig;
            CloudPcConfigStore.Save(_dataDir, _config);
            _lastFrameSeq = 0;
            _lastChatSig = "";
            SyncConfiguredVisibility();
            if (_config.IsConfigured)
            {
                _notify("已保存云电脑连接，主页全部 Bot 已自动接入该云电脑。", "success");
                if (_active)
                {
                    _ = BootstrapAsync();
                    _screenTimer.Start();
                    if (_cloudChatExpanded) _chatTimer.Start();
                }
                else
                {
                    _ = RefreshStatusBadgeAsync();
                }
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
        bool ok = _config.IsConfigured;
        _unconfiguredCard.Visibility = ok ? Visibility.Collapsed : Visibility.Visible;
        _workGrid.Visibility = ok ? Visibility.Visible : Visibility.Collapsed;
        if (!ok)
        {
            _statusDot.Fill = UiTheme.InkMuted;
            _statusText.Text = "未配置连接";
            _takeoverBanner.Visibility = Visibility.Collapsed;
        }
    }

    private async Task BootstrapAsync()
    {
        if (!_config.IsConfigured) return;
        try
        {
            var settings = await ApiGetJsonAsync("/api/settings");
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

        await PollScreenOnceAsync();
        if (_cloudChatExpanded)
            await PollChatOnceAsync(forceScroll: true);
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
        if (!_active || !_config.IsConfigured || _screenInFlight) return;
        _screenInFlight = true;
        try
        {
            var st = await ApiGetJsonAsync("/api/cloud-screen/state");
            if (st == null) return;
            _pcOnline = st["pc_online"]?.GetValue<bool>() ?? false;
            string activeWin = st["active_window"]?.GetValue<string>() ?? "";
            long seq = st["seq"]?.GetValue<long>() ?? 0;

            _statusDot.Fill = _pcOnline ? UiTheme.Emerald : UiTheme.AmberText;
            _statusText.Text = _pcOnline ? "在线" : "等待上线";
            _activeWindowText.Text = !string.IsNullOrWhiteSpace(activeWin)
                ? $"当前窗口：{activeWin}"
                : (_pcOnline ? "云电脑 Windows 桌面实时画面" : "云电脑暂时离线，上线后画面将自动恢复");
            StatusChanged?.Invoke(_pcOnline, true);

            if (st["takeover"] is JsonObject tk) ApplyTakeoverUi(tk);
            if (st["windows"] is JsonArray wins) RenderWindowStrip(wins);

            if (seq > 0 && seq != _lastFrameSeq)
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, $"{_config.NormalizedBaseUrl}/api/cloud-screen/frame?t={DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}");
                req.Headers.Add("X-Device-Token", _config.Token);
                using var resp = await _http.SendAsync(req);
                if (resp.IsSuccessStatusCode)
                {
                    byte[] bytes = await resp.Content.ReadAsByteArrayAsync();
                    if (bytes.Length > 200)
                    {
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
                        _watchHintPill.Visibility = _takeoverActive ? Visibility.Collapsed : Visibility.Visible;
                        _lastFrameSeq = seq;
                    }
                }
            }
            else if (!_pcOnline && _screenImage.Source == null)
            {
                _viewportHintText.Text = "云电脑暂时离线，上线后画面将自动恢复…";
            }
        }
        catch
        {
            // 忽略单帧网络波动
        }
        finally
        {
            _screenInFlight = false;
        }
    }

    private void ApplyTakeoverUi(JsonObject tk)
    {
        _takeoverActive = tk["active"]?.GetValue<bool>() ?? false;
        _takeoverRequestedByBot = tk["requested_by_bot"]?.GetValue<bool>() ?? false;
        _takeoverReason = tk["reason"]?.GetValue<string>() ?? "";

        _takeoverBtn.Content = _takeoverActive ? "交还给助手" : "接管控制";
        _takeoverBtn.Background = _takeoverActive ? UiTheme.AmberSoft : UiTheme.LagoonSoft;
        _takeoverBtn.BorderBrush = _takeoverActive ? UiTheme.AmberBorder : UiTheme.BrushHex("#243957");
        _takeoverBtn.Foreground = _takeoverActive ? UiTheme.AmberText : UiTheme.Lagoon;

        _viewportCard.BorderBrush = _takeoverActive ? UiTheme.BrushHex("#D97706") : UiTheme.LineBorder;
        _watchHintPill.Visibility = (!_takeoverActive && _screenImage.Visibility == Visibility.Visible)
            ? Visibility.Visible
            : Visibility.Collapsed;

        _takeoverBanner.Visibility = _takeoverRequestedByBot ? Visibility.Visible : Visibility.Collapsed;
        if (_takeoverRequestedByBot && !string.IsNullOrWhiteSpace(_takeoverReason))
        {
            _takeoverBannerText.Text = "云端助手请求接管：" + _takeoverReason;
        }
    }

    private string _lastWinSig = "";
    private void RenderWindowStrip(JsonArray wins)
    {
        var list = wins.Select(x => x?.GetValue<string>()?.Trim() ?? "").Where(x => !string.IsNullOrEmpty(x)).Take(6).ToList();
        string sig = string.Join("|", list);
        if (sig == _lastWinSig) return;
        _lastWinSig = sig;
        _windowStrip.Children.Clear();
        _windowStrip.Visibility = list.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (string title in list)
        {
            string cap = title;
            var btn = UiTheme.CreatePillButton(title.Length > 20 ? title[..20] + "…" : title, quiet: true);
            btn.FontSize = 10.8;
            btn.Padding = new Thickness(8, 2.5, 8, 2.5);
            btn.Margin = new Thickness(0, 0, 5, 4);
            btn.Background = UiTheme.BrushHex("#141722");
            btn.BorderBrush = UiTheme.LineBorder;
            btn.Foreground = UiTheme.InkSecondary;
            btn.ToolTip = "切换到窗口：" + title;
            btn.Click += async (_, _) => await SendInputAsync(new JsonObject { ["action"] = "focus_window", ["title"] = cap });
            _windowStrip.Children.Add(btn);
        }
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
        Canvas.SetLeft(_clickRipple, posInVp.X - 9);
        Canvas.SetTop(_clickRipple, posInVp.Y - 9);
        _clickRipple.Visibility = Visibility.Visible;
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(260) };
        t.Tick += (_, _) => { t.Stop(); _clickRipple.Visibility = Visibility.Collapsed; };
        t.Start();
    }

    private async Task SendInputAsync(JsonObject cmd)
    {
        if (!_config.IsConfigured) return;
        try
        {
            await ApiPostJsonAsync("/api/cloud-screen/input", cmd);
            await Task.Delay(220);
            await PollScreenOnceAsync();
        }
        catch (Exception ex)
        {
            _notify("云电脑操作失败：" + ex.Message, "warning");
        }
    }

    private async Task SetTakeoverAsync(string action)
    {
        if (!_config.IsConfigured) { OpenConfigDialog(); return; }
        try
        {
            var res = await ApiPostJsonAsync("/api/cloud-screen/takeover", new JsonObject { ["action"] = action, ["note"] = "" });
            if (res?["takeover"] is JsonObject tk) ApplyTakeoverUi(tk);
            _notify(action == "take"
                ? "已进入接管模式：可直接点击左侧云电脑画面或发送按键。"
                : "已交还控制权给云端助手。", "info");
            await PollScreenOnceAsync();
        }
        catch (Exception ex)
        {
            _notify(ex.Message, "warning");
        }
    }

    private async Task PollChatOnceAsync(bool forceScroll)
    {
        if (!_active || !_config.IsConfigured || _chatInFlight) return;
        _chatInFlight = true;
        try
        {
            string url = $"/api/runs?room={Uri.EscapeDataString(_cloudRoom)}&session={Uri.EscapeDataString(_cloudSession)}";
            var data = await ApiGetJsonAsync(url);
            if (data == null) return;
            var runs = data["runs"] as JsonArray ?? new JsonArray();
            string sig = string.Join(";", runs.OfType<JsonObject>().Select(r =>
                $"{r["id"]}|{r["status"]}|{(r["result"]?.GetValue<string>() ?? "").Length}|{(r["error"]?.GetValue<string>() ?? "").Length}|{(r["live"] as JsonArray)?.Count ?? 0}"));
            if (sig == _lastChatSig && !forceScroll) return;
            _lastChatSig = sig;
            _cloudRuns = runs;
            RenderCloudChat(forceScroll);
        }
        catch
        {
            // 忽略单次网络波动
        }
        finally
        {
            _chatInFlight = false;
        }
    }

    private void RenderEmptyChatGuide()
    {
        _chatList.Children.Clear();
        var box = new StackPanel { Margin = new Thickness(4, 18, 4, 12) };
        box.Children.Add(new TextBlock
        {
            Text = "直接向云电脑上的助手下达任务",
            FontSize = 13.4,
            FontWeight = FontWeights.SemiBold,
            Foreground = UiTheme.InkPrimary,
            Margin = new Thickness(0, 0, 0, 6),
        });
        box.Children.Add(new TextBlock
        {
            Text = "你可以在这里让助手打开网页、操作软件或运行后台巡检，并在左侧实时观看执行过程。",
            FontSize = 11.6,
            Foreground = UiTheme.InkMuted,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 12),
        });
        var presets = new[]
        {
            ("打开云电脑浏览器", "请帮我打开云电脑上的 Chrome 浏览器，准备处理网页任务。"),
            ("查看云桌面当前画面", "请截取当前云电脑屏幕并告诉我屏幕上正在显示什么。"),
            ("检查云端服务器状态", "请简单汇报一下云电脑当前是否正常运行、可用内存和磁盘空间情况。"),
        };
        foreach (var (lbl, prompt) in presets)
        {
            string cap = prompt;
            var b = UiTheme.CreatePillButton(lbl, quiet: true);
            b.HorizontalAlignment = HorizontalAlignment.Stretch;
            b.HorizontalContentAlignment = HorizontalAlignment.Left;
            b.Background = UiTheme.BrushHex("#141722");
            b.BorderBrush = UiTheme.LineBorder;
            b.Foreground = UiTheme.InkSecondary;
            b.FontSize = 11.6;
            b.Padding = new Thickness(10, 6, 10, 6);
            b.Margin = new Thickness(0, 0, 0, 6);
            b.Click += async (_, _) => await SendCloudPromptAsync(cap);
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

        foreach (var r in _cloudRuns.OfType<JsonObject>())
        {
            string prompt = r["prompt"]?.GetValue<string>() ?? "";
            string status = r["status"]?.GetValue<string>() ?? "done";
            string result = r["result"]?.GetValue<string>() ?? "";
            string error = r["error"]?.GetValue<string>() ?? "";

            string liveReply = "";
            if (r["live"] is JsonArray liveArr)
            {
                liveReply = string.Concat(liveArr.OfType<JsonObject>()
                    .Where(x => x["kind"]?.GetValue<string>() != "thought")
                    .Select(x => x["text"]?.GetValue<string>() ?? ""));
            }

            // 用户消息胶囊
            var uCard = new Border
            {
                Background = UiTheme.BrushHex("#1B2030"),
                BorderBrush = UiTheme.BrushHex("#2C3348"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12, 12, 3, 12),
                Padding = new Thickness(10, 7, 10, 7),
                Margin = new Thickness(26, 0, 0, 8),
                HorizontalAlignment = HorizontalAlignment.Right,
                Child = new TextBlock
                {
                    Text = prompt,
                    FontSize = 12.2,
                    Foreground = UiTheme.InkPrimary,
                    TextWrapping = TextWrapping.Wrap,
                },
            };
            _chatList.Children.Add(uCard);

            // 云端助手回复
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
                _ => "已完成",
            };
            Brush stBg = status == "running" ? UiTheme.LagoonSoft : status == "failed" ? UiTheme.DangerSoft : UiTheme.BrushHex("#142820");
            Brush stFg = status == "running" ? UiTheme.Lagoon : status == "failed" ? UiTheme.DangerText : UiTheme.Emerald;
            head.Children.Add(new Border
            {
                Background = stBg,
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(6, 1.5, 6, 1.5),
                Margin = new Thickness(6, 0, 0, 0),
                Child = new TextBlock { Text = stLabel, FontSize = 10.2, Foreground = stFg },
            });
            bStack.Children.Add(head);

            string bodyText = status == "running"
                ? (!string.IsNullOrWhiteSpace(liveReply) ? liveReply : (string.IsNullOrWhiteSpace(result) ? "正在云电脑执行任务…" : result))
                : (!string.IsNullOrWhiteSpace(result) ? result : error);

            bStack.Children.Add(new TextBox
            {
                Text = string.IsNullOrWhiteSpace(bodyText) ? "（无文本输出）" : bodyText,
                IsReadOnly = true,
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                Foreground = !string.IsNullOrEmpty(error) && string.IsNullOrEmpty(result) ? UiTheme.DangerText : UiTheme.BrushHex("#DCE0EA"),
                FontFamily = UiTheme.BodyFont,
                FontSize = 12.2,
                TextWrapping = TextWrapping.Wrap,
                Padding = new Thickness(0),
            });
            _chatList.Children.Add(bStack);
        }

        if (nearBottom) _chatScroll.ScrollToEnd();
    }

    private async Task SendCloudPromptAsync(string rawPrompt)
    {
        string prompt = (rawPrompt ?? "").Trim();
        if (string.IsNullOrEmpty(prompt) || _sending || !_config.IsConfigured) return;
        _sending = true;
        _chatSendBtn.IsEnabled = false;
        try
        {
            string roleId = _cloudRoom.StartsWith("role:") ? _cloudRoom[5..] : "lead";
            var payload = new JsonObject
            {
                ["mode"] = "chat",
                ["room"] = _cloudRoom,
                ["role"] = roleId,
                ["session"] = _cloudSession,
                ["epoch"] = 0,
                ["runtime"] = "configured",
                ["local"] = false,
                ["allow_cloud_tools"] = true,
                ["allow_workspace_edits"] = false,
                ["computer_use"] = false,
                ["lead_routing"] = false,
                ["prompt"] = prompt,
            };
            var lastDone = _cloudRuns.OfType<JsonObject>().LastOrDefault(r => r["status"]?.GetValue<string>() == "done");
            if (lastDone?["id"]?.GetValue<string>() is string prevId && !string.IsNullOrEmpty(prevId))
                payload["previous"] = prevId;

            await ApiPostJsonAsync("/api/runs", payload);
            _chatInput.Text = "";
            await PollChatOnceAsync(forceScroll: true);
        }
        catch (Exception ex)
        {
            _notify("发送云端任务失败：" + ex.Message, "warning");
        }
        finally
        {
            _sending = false;
            _chatSendBtn.IsEnabled = true;
        }
    }

    private async Task NewCloudSessionAsync()
    {
        if (!_config.IsConfigured) return;
        try
        {
            var res = await ApiPostJsonAsync("/api/sessions", new JsonObject { ["action"] = "new", ["room"] = _cloudRoom });
            _cloudSession = res?["session"]?.GetValue<string>() ?? res?["id"]?.GetValue<string>() ?? "main";
            _lastChatSig = "";
            await PollChatOnceAsync(forceScroll: true);
        }
        catch (Exception ex)
        {
            _notify(ex.Message, "warning");
        }
    }
}
