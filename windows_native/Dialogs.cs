using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace AgyWorkbench;

public static class StarryDialogChrome
{
    // Shared surface for dialogs that need their own scrolling content and fixed controls.
    internal static Border WrapSurface(Window win, string title, double width, UIElement content, bool subtle = false)
    {
        win.Title = title;
        win.Width = width;
        win.SizeToContent = SizeToContent.Height;
        win.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        win.WindowStyle = WindowStyle.None;
        win.AllowsTransparency = true;
        win.Background = Brushes.Transparent;
        win.ResizeMode = ResizeMode.NoResize;
        win.FontFamily = UiTheme.BodyFont;
        win.UseLayoutRounding = true;
        win.SnapsToDevicePixels = true;
        TextOptions.SetTextFormattingMode(win, TextFormattingMode.Display);
        TextOptions.SetTextRenderingMode(win, TextRenderingMode.ClearType);

        // 阴影层与内容卡片彻底解耦，曜石精密圆角 14px + 1px 建筑细线描边（移除弹窗内噪点星空）
        var shadowLayer = new Border
        {
            Margin = new Thickness(16),
            Background = UiTheme.CardWhite,
            CornerRadius = new CornerRadius(14),
            Effect = new DropShadowEffect
            {
                BlurRadius = UiTheme.IsLightTheme ? 28 : 34,
                ShadowDepth = UiTheme.IsLightTheme ? 8 : 10,
                Opacity = UiTheme.IsLightTheme ? 0.16 : 0.62,
                Color = Color.FromRgb(0, 0, 0),
            },
            IsHitTestVisible = false,
        };

        var card = new Border
        {
            Margin = new Thickness(16),
            Background = UiTheme.CardWhite,
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            ClipToBounds = true,
            UseLayoutRounding = true,
            SnapsToDevicePixels = true,
        };

        var outerGrid = new Grid();
        outerGrid.SizeChanged += (_, _) =>
        {
            double ow = outerGrid.ActualWidth;
            double oh = outerGrid.ActualHeight;
            if (ow > 1 && oh > 1)
            {
                outerGrid.Clip = new RectangleGeometry(new Rect(0, 0, ow, oh), 13.0, 13.0);
            }
        };

        outerGrid.Children.Add(content);
        card.Child = outerGrid;
        var hostGrid = new Grid();
        hostGrid.Children.Add(shadowLayer);
        hostGrid.Children.Add(card);
        win.Content = hostGrid;
        win.Loaded += (_, _) =>
        {
            if (!SystemParameters.ClientAreaAnimation) return;
            if (subtle)
                hostGrid.BeginAnimation(UIElement.OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0, 1,
                    TimeSpan.FromMilliseconds(105)) { FillBehavior = System.Windows.Media.Animation.FillBehavior.Stop });
            else UiMotion.PopOpen(hostGrid);
        };
        return card;
    }

    public static (Border RootCard, StackPanel Body) WrapWindow(Window win, string title, double width, double maxHeight,
        FrameworkElement? footer = null)
    {
        Rect area = SystemParameters.WorkArea;
        var dock = new DockPanel { Margin = new Thickness(20, 16, 20, 18) };
        var card = WrapSurface(win, title, Math.Min(width, area.Width), dock);
        win.MaxHeight = area.Height;
        var head = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 0, 0, 12), Background = Brushes.Transparent };
        head.MouseLeftButtonDown += (_, e) => { if (e.LeftButton == System.Windows.Input.MouseButtonState.Pressed) win.DragMove(); };

        var closeBtn = UiTheme.CreatePillButton("✕", quiet: true);
        closeBtn.Width = 28;
        closeBtn.Height = 28;
        closeBtn.Padding = new Thickness(0);
        closeBtn.FontSize = 12.5;
        closeBtn.Foreground = UiTheme.InkMuted;
        closeBtn.Click += (_, _) => win.Close();
        DockPanel.SetDock(closeBtn, Dock.Right);

        var titleBlock = new TextBlock
        {
            Text = title,
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Foreground = UiTheme.InkPrimary,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DockPanel.SetDock(titleBlock, Dock.Left);

        head.Children.Add(closeBtn);
        head.Children.Add(titleBlock);
        var headWrap = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
        head.Margin = new Thickness(0, 0, 0, 10);
        headWrap.Children.Add(head);
        headWrap.Children.Add(new Border { Height = 1, Background = UiTheme.LineBorder });
        DockPanel.SetDock(headWrap, Dock.Top);
        dock.Children.Add(headWrap);
        if (footer != null)
        {
            DockPanel.SetDock(footer, Dock.Bottom);
            dock.Children.Add(footer);
        }

        var body = new StackPanel();
        var scroll = new ScrollViewer
        {
            MaxHeight = maxHeight,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = body,
        };
        UiMotion.AttachSmoothScroll(scroll);
        dock.Children.Add(scroll);
        return (card, body);
    }

    public static TextBlock Label(string text) => new()
    {
        Text = text,
        FontSize = 12,
        Foreground = UiTheme.InkSecondary,
        Margin = new Thickness(0, 6, 0, 3),
    };

    public static bool Confirm(Window owner, string title, string message, string confirmLabel = "确认删除", bool isDanger = true)
    {
        var win = new Window();
        var (_, body) = WrapWindow(win, title, 420, 340);
        if (owner.IsVisible) win.Owner = owner;

        body.Children.Add(new TextBlock
        {
            Text = message,
            FontSize = 13.2,
            Foreground = UiTheme.InkPrimary,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 20,
            Margin = new Thickness(0, 2, 0, 16),
        });

        bool confirmed = false;
        var footer = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        var cancelBtn = UiTheme.CreatePillButton("取消");
        cancelBtn.Margin = new Thickness(0, 0, 8, 0);
        cancelBtn.Click += (_, _) => { confirmed = false; win.Close(); };

        var okBtn = UiTheme.CreatePillButton(confirmLabel, primary: !isDanger, danger: isDanger);
        okBtn.Click += (_, _) => { confirmed = true; win.Close(); };

        footer.Children.Add(cancelBtn);
        footer.Children.Add(okBtn);
        body.Children.Add(footer);
        win.ShowDialog();
        return confirmed;
    }
}

/// <summary>
/// Native Starry Cosmos Dialog for LAN Tablet Pairing + Cloud Relay Server & Domestic Model Configuration.
/// </summary>
public sealed class RelayAndTabletDialog : Window
{
    private readonly EngineClient _engine;
    private readonly Action _onChanged;
    private readonly DispatcherTimer _pollTimer;

    private readonly TextBlock _lanStatus;
    private readonly ComboBox _lanHostCombo;
    private readonly Button _lanToggleBtn;
    private readonly StackPanel _pendingPanel;
    private readonly StackPanel _devicesPanel;

    private readonly TextBox _relayUrlInput;
    private readonly PasswordBox _relayTokenInput;
    private readonly TextBlock _relayTokenHint;
    private readonly TextBox _relayPinInput;
    private readonly TextBlock _relayStateBanner;
    private readonly Border _tabletTokenRow;
    private readonly TextBlock _tabletTokenCode;
    private readonly Button _relayDisconnectBtn;

    private readonly Border _modelSection;
    private readonly ComboBox _providerCombo;
    private readonly ComboBox _modelCombo;
    private readonly Button _fetchRelayModelsBtn;
    private readonly TextBlock _relayModelFetchHint;
    private readonly TextBox _modelInput;
    private readonly TextBox _endpointInput;
    private readonly PasswordBox _apiKeyInput;
    private readonly TextBlock _apiKeyHint;
    private bool _syncingRelayModel;

    private string _currentLanAddress = "";
    private JsonObject _providerCatalog = new();

    public RelayAndTabletDialog(EngineClient engine, Action onChanged)
    {
        _engine = engine;
        _onChanged = onChanged;
        var (_, body) = StarryDialogChrome.WrapWindow(this, "连接平板与关机星云接力", 600, 650);

        // Section 1: LAN Wi-Fi Pairing
        var sec1 = new Border
        {
            Background = UiTheme.CardWhite,
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(16, 14, 16, 14),
            Margin = new Thickness(0, 0, 0, 14),
        };
        var s1 = new StackPanel();
        s1.Children.Add(new TextBlock
        {
            Text = "1 · 同一 Wi-Fi 局域网直连平板",
            FontSize = 14.5,
            FontWeight = FontWeights.Bold,
            Foreground = UiTheme.InkPrimary,
        });
        s1.Children.Add(new TextBlock
        {
            Text = "电脑在线时平板优先通过固定证书 TLS 直连电脑，直接使用电脑上的 Gemini 4 Neon High 与本机登录账号。",
            FontSize = 12,
            Foreground = UiTheme.InkSecondary,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 8),
        });

        var hostRow = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        _lanToggleBtn = UiTheme.CreatePillButton("开启平板连接", primary: true);
        _lanToggleBtn.Click += async (_, _) => await ToggleLanAsync();
        DockPanel.SetDock(_lanToggleBtn, Dock.Right);

        var leftHost = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        _lanStatus = new TextBlock { Text = "正在检测局域网地址…", FontSize = 12.5, Foreground = UiTheme.Lagoon, VerticalAlignment = VerticalAlignment.Center };
        _lanHostCombo = new ComboBox { Width = 155, Margin = new Thickness(8, 0, 8, 0), Visibility = Visibility.Collapsed };
        leftHost.Children.Add(_lanStatus);
        leftHost.Children.Add(_lanHostCombo);
        hostRow.Children.Add(_lanToggleBtn);
        hostRow.Children.Add(leftHost);
        s1.Children.Add(hostRow);

        _pendingPanel = new StackPanel();
        _devicesPanel = new StackPanel();
        s1.Children.Add(_pendingPanel);
        s1.Children.Add(_devicesPanel);
        sec1.Child = s1;
        body.Children.Add(sec1);

        // Section 2: Cloud Relay Standby Server
        var sec2 = new Border
        {
            Background = UiTheme.CardWhite,
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(16, 14, 16, 14),
        };
        var s2 = new StackPanel();
        s2.Children.Add(new TextBlock
        {
            Text = "2 · 电脑关机后继续用 · 云端接力服务器",
            FontSize = 14.5,
            FontWeight = FontWeights.Bold,
            Foreground = UiTheme.InkPrimary,
        });
        s2.Children.Add(new TextBlock
        {
            Text = "连接你已有的国内服务器。非「仅本地」对话自动增量同步；电脑关机或休眠后，平板自动切换至服务器，通过国内直连 API 续聊与派活。",
            FontSize = 12,
            Foreground = UiTheme.InkSecondary,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 8),
        });

        s2.Children.Add(StarryDialogChrome.Label("服务器地址（HTTPS，如 https://starry.example.com:17935）"));
        _relayUrlInput = UiTheme.CreateInputBox();
        s2.Children.Add(_relayUrlInput);

        s2.Children.Add(StarryDialogChrome.Label("服务器同步密钥 (Sync Token)"));
        _relayTokenInput = new PasswordBox
        {
            Background = UiTheme.InputBg,
            Foreground = UiTheme.InkPrimary,
            BorderBrush = UiTheme.LineBorder,
            Padding = new Thickness(10, 6, 10, 6),
        };
        _relayTokenHint = new TextBlock { FontSize = 11, Foreground = UiTheme.InkMuted, Margin = new Thickness(0, 2, 0, 4) };
        s2.Children.Add(_relayTokenInput);
        s2.Children.Add(_relayTokenHint);

        var pinExp = new Expander
        {
            Header = "高级：自签名 IP 证书 SHA-256 指纹（正规域名留空）",
            FontSize = 11.5,
            Foreground = UiTheme.InkMuted,
            Margin = new Thickness(0, 2, 0, 8),
        };
        _relayPinInput = UiTheme.CreateInputBox();
        _relayPinInput.Margin = new Thickness(0, 4, 0, 0);
        pinExp.Content = _relayPinInput;
        s2.Children.Add(pinExp);

        var relayActions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 4, 0, 8) };
        _relayDisconnectBtn = UiTheme.CreatePillButton("断开接力");
        _relayDisconnectBtn.Margin = new Thickness(0, 0, 8, 0);
        _relayDisconnectBtn.Visibility = Visibility.Collapsed;
        _relayDisconnectBtn.Click += async (_, _) => await DisconnectRelayAsync();

        var connectBtn = UiTheme.CreatePillButton("连接并同步服务器", primary: true);
        connectBtn.Click += async (_, _) => await ConnectRelayAsync();
        relayActions.Children.Add(_relayDisconnectBtn);
        relayActions.Children.Add(connectBtn);
        s2.Children.Add(relayActions);

        _relayStateBanner = new TextBlock
        {
            FontSize = 12,
            Foreground = UiTheme.Lagoon,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 2, 0, 6),
            Visibility = Visibility.Collapsed,
        };
        s2.Children.Add(_relayStateBanner);

        // Tablet direct token row
        _tabletTokenRow = new Border
        {
            Background = UiTheme.CardSoft,
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(10, 7, 10, 7),
            Margin = new Thickness(0, 0, 0, 10),
            Visibility = Visibility.Collapsed,
        };
        var tokDock = new DockPanel();
        var copyTokBtn = UiTheme.CreatePillButton("复制令牌");
        DockPanel.SetDock(copyTokBtn, Dock.Right);
        _tabletTokenCode = new TextBlock
        {
            FontFamily = UiTheme.MonoFont,
            FontSize = 11.5,
            Foreground = UiTheme.InkPrimary,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 0, 8, 0),
        };
        copyTokBtn.Click += (_, _) =>
        {
            if (!string.IsNullOrEmpty(_tabletTokenCode.Text))
            {
                Clipboard.SetText(_tabletTokenCode.Text);
                copyTokBtn.Content = "已复制";
            }
        };
        var tokLeft = new StackPanel();
        tokLeft.Children.Add(new TextBlock { Text = "平板直连令牌（已配对平板会自动下发，也可手动粘贴）：", FontSize = 11, Foreground = UiTheme.InkSecondary });
        tokLeft.Children.Add(_tabletTokenCode);
        tokDock.Children.Add(copyTokBtn);
        tokDock.Children.Add(tokLeft);
        _tabletTokenRow.Child = tokDock;
        s2.Children.Add(_tabletTokenRow);

        // Server Domestic Model Box
        _modelSection = new Border
        {
            Background = UiTheme.CardSoft,
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(12, 10, 12, 10),
            Visibility = Visibility.Collapsed,
        };
        var ms = new StackPanel();
        ms.Children.Add(new TextBlock
        {
            Text = "服务器端国产模型 API（Key 仅保存在服务器端，无需 VPN）",
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = UiTheme.InkPrimary,
            Margin = new Thickness(0, 0, 0, 6),
        });

        var twoCol = new Grid();
        twoCol.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        twoCol.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        twoCol.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var pCol = new StackPanel();
        pCol.Children.Add(StarryDialogChrome.Label("模型厂商（自动对齐官方地址）"));
        _providerCombo = new ComboBox { Padding = new Thickness(8, 5, 8, 5) };
        _providerCombo.SelectionChanged += OnProviderSelectionChanged;
        pCol.Children.Add(_providerCombo);
        Grid.SetColumn(pCol, 0);

        var mCol = new StackPanel();
        mCol.Children.Add(StarryDialogChrome.Label("推荐模型（可点右侧实时获取）"));
        var mDock = new DockPanel();
        _fetchRelayModelsBtn = UiTheme.CreatePillButton("🔄 获取模型", lagoon: true);
        _fetchRelayModelsBtn.Padding = new Thickness(9, 4, 9, 4);
        _fetchRelayModelsBtn.Margin = new Thickness(6, 0, 0, 0);
        _fetchRelayModelsBtn.Click += async (_, _) => await FetchRelayModelsAsync();
        DockPanel.SetDock(_fetchRelayModelsBtn, Dock.Right);
        _modelCombo = new ComboBox { Padding = new Thickness(8, 5, 8, 5) };
        mDock.Children.Add(_fetchRelayModelsBtn);
        mDock.Children.Add(_modelCombo);
        mCol.Children.Add(mDock);
        Grid.SetColumn(mCol, 2);

        twoCol.Children.Add(pCol);
        twoCol.Children.Add(mCol);
        ms.Children.Add(twoCol);

        _relayModelFetchHint = new TextBlock { FontSize = 11, Foreground = UiTheme.Lagoon, Margin = new Thickness(0, 3, 0, 2), Visibility = Visibility.Collapsed };
        ms.Children.Add(_relayModelFetchHint);

        ms.Children.Add(StarryDialogChrome.Label("当前模型型号（跟随上方选择，也可手动输入）"));
        _modelInput = UiTheme.CreateInputBox();
        _modelCombo.SelectionChanged += (_, _) =>
        {
            if (_syncingRelayModel) return;
            if (_modelCombo.SelectedItem is ComboBoxItem item && item.Tag is string mid && !string.IsNullOrEmpty(mid))
            {
                _modelInput.Text = mid;
            }
        };
        ms.Children.Add(_modelInput);

        ms.Children.Add(StarryDialogChrome.Label("官方 API 基础地址（选厂商已自动对齐）"));
        _endpointInput = UiTheme.CreateInputBox();
        ms.Children.Add(_endpointInput);

        ms.Children.Add(StarryDialogChrome.Label("服务器 API Key"));
        _apiKeyInput = new PasswordBox
        {
            Background = UiTheme.InputBg,
            Foreground = UiTheme.InkPrimary,
            BorderBrush = UiTheme.LineBorder,
            Padding = new Thickness(10, 6, 10, 6),
        };
        _apiKeyHint = new TextBlock { FontSize = 11, Foreground = UiTheme.InkMuted, Margin = new Thickness(0, 2, 0, 8) };
        ms.Children.Add(_apiKeyInput);
        ms.Children.Add(_apiKeyHint);

        var saveModelBtn = UiTheme.CreatePillButton("保存到服务器", primary: true);
        saveModelBtn.HorizontalAlignment = HorizontalAlignment.Right;
        saveModelBtn.Click += async (_, _) => await SaveServerModelAsync();
        ms.Children.Add(saveModelBtn);

        _modelSection.Child = ms;
        s2.Children.Add(_modelSection);

        sec2.Child = s2;
        body.Children.Add(sec2);

        _pollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1600) };
        _pollTimer.Tick += async (_, _) => await PollLanAsync("status", "");
        Loaded += async (_, _) =>
        {
            await PollLanAsync("status", "");
            await LoadRelayAsync();
            _pollTimer.Start();
        };
        Closed += async (_, _) =>
        {
            _pollTimer.Stop();
            try { await _engine.PostAsync("/api/desktop", new JsonObject { ["action"] = "tablet", ["subaction"] = "dismiss" }); }
            catch { }
        };
    }

    private async Task PollLanAsync(string subaction, string value)
    {
        try
        {
            var data = await _engine.PostAsync("/api/desktop", new JsonObject
            {
                ["action"] = "tablet",
                ["subaction"] = subaction,
                ["value"] = value,
            });
            _currentLanAddress = data["address"]?.GetValue<string>() ?? "";
            var hosts = data["hosts"]?.AsArray() ?? new JsonArray();

            if (!string.IsNullOrEmpty(_currentLanAddress))
            {
                _lanStatus.Text = $"已开启 · 在平板输入地址 {_currentLanAddress}";
                _lanHostCombo.Visibility = Visibility.Collapsed;
                _lanToggleBtn.Content = "关闭平板连接";
                _lanToggleBtn.IsEnabled = true;
            }
            else if (hosts.Count > 0)
            {
                _lanStatus.Text = "选择本机 Wi-Fi 地址：";
                string? prev = _lanHostCombo.SelectedItem?.ToString();
                _lanHostCombo.Items.Clear();
                foreach (var h in hosts) _lanHostCombo.Items.Add(h?.GetValue<string>() ?? "");
                _lanHostCombo.SelectedItem = prev != null && _lanHostCombo.Items.Contains(prev) ? prev : _lanHostCombo.Items[0];
                _lanHostCombo.Visibility = Visibility.Visible;
                _lanToggleBtn.Content = "开启平板连接";
                _lanToggleBtn.IsEnabled = true;
            }
            else
            {
                _lanStatus.Text = "未检测到家庭局域网地址，也可直接使用下方云端接力服务器";
                _lanHostCombo.Visibility = Visibility.Collapsed;
                _lanToggleBtn.IsEnabled = false;
            }

            _pendingPanel.Children.Clear();
            foreach (var item in data["pending"]?.AsArray() ?? new JsonArray())
            {
                if (item is not JsonObject p) continue;
                string id = p["id"]?.GetValue<string>() ?? "";
                string code = p["code"]?.GetValue<string>() ?? "";
                string name = p["name"]?.GetValue<string>() ?? "Android 平板";
                string formatted = code.Length == 8 ? $"{code[..4]} {code[4..]}" : code;

                var row = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
                var btns = new StackPanel { Orientation = Orientation.Horizontal };
                var okBtn = UiTheme.CreatePillButton("两边一致，连接", primary: true);
                okBtn.Margin = new Thickness(0, 0, 6, 0);
                okBtn.Click += async (_, _) => await PollLanAsync("approve", id);
                var denyBtn = UiTheme.CreatePillButton("拒绝");
                denyBtn.Click += async (_, _) => await PollLanAsync("deny", id);
                btns.Children.Add(okBtn);
                btns.Children.Add(denyBtn);
                DockPanel.SetDock(btns, Dock.Right);

                row.Children.Add(btns);
                row.Children.Add(new TextBlock
                {
                    Text = $"{name} · 核对码 {formatted}",
                    Foreground = UiTheme.AmberText,
                    FontWeight = FontWeights.SemiBold,
                    VerticalAlignment = VerticalAlignment.Center,
                });
                _pendingPanel.Children.Add(row);
            }

            _devicesPanel.Children.Clear();
            foreach (var item in data["devices"]?.AsArray() ?? new JsonArray())
            {
                if (item is not JsonObject d) continue;
                string id = d["id"]?.GetValue<string>() ?? "";
                string name = d["name"]?.GetValue<string>() ?? "平板";
                var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
                var rmBtn = UiTheme.CreatePillButton("移除");
                rmBtn.Click += async (_, _) => await PollLanAsync("revoke", id);
                DockPanel.SetDock(rmBtn, Dock.Right);
                row.Children.Add(rmBtn);
                row.Children.Add(new TextBlock
                {
                    Text = $"已配对设备 · {name}",
                    FontSize = 12,
                    Foreground = UiTheme.InkSecondary,
                    VerticalAlignment = VerticalAlignment.Center,
                });
                _devicesPanel.Children.Add(row);
            }
        }
        catch (Exception ex)
        {
            _lanStatus.Text = ex.Message;
        }
    }

    private async Task ToggleLanAsync()
    {
        if (!string.IsNullOrEmpty(_currentLanAddress))
            await PollLanAsync("disable", "");
        else
            await PollLanAsync("enable", _lanHostCombo.SelectedItem?.ToString() ?? "");
    }

    private async Task LoadRelayAsync()
    {
        try
        {
            var data = await _engine.GetAsync("/api/relay");
            ApplyRelayData(data);
        }
        catch (Exception ex)
        {
            _relayStateBanner.Text = ex.Message;
            _relayStateBanner.Foreground = UiTheme.DangerText;
            _relayStateBanner.Visibility = Visibility.Visible;
        }
    }

    private void ApplyRelayData(JsonObject data)
    {
        _relayUrlInput.Text = data["server_url"]?.GetValue<string>() ?? "";
        _relayPinInput.Text = data["server_pin"]?.GetValue<string>() ?? "";
        _relayTokenInput.Password = "";
        bool hasTok = data["has_token"]?.GetValue<bool>() ?? false;
        _relayTokenHint.Text = hasTok ? "已通过 Windows DPAPI 加密保存同步密钥（留空沿用）" : "粘贴 relay_server.py 启动输出的 Sync Token";

        bool enabled = data["enabled"]?.GetValue<bool>() ?? false;
        bool connected = data["connected"]?.GetValue<bool>() ?? false;
        string err = data["error"]?.GetValue<string>() ?? "";

        _relayDisconnectBtn.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
        _modelSection.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;

        if (!string.IsNullOrEmpty(err))
        {
            _relayStateBanner.Text = err;
            _relayStateBanner.Foreground = UiTheme.DangerText;
            _relayStateBanner.Visibility = Visibility.Visible;
        }
        else if (enabled)
        {
            _relayStateBanner.Text = connected
                ? "✦ 已连接云端接力服务器 · 非「仅本地」对话实时增量同步中"
                : "已保存服务器地址，正在等待服务器响应…";
            _relayStateBanner.Foreground = UiTheme.Lagoon;
            _relayStateBanner.Visibility = Visibility.Visible;
        }
        else
        {
            _relayStateBanner.Visibility = Visibility.Collapsed;
        }

        string tabTok = data["tablet_token"]?.GetValue<string>() ?? "";
        _tabletTokenCode.Text = tabTok;
        _tabletTokenRow.Visibility = string.IsNullOrEmpty(tabTok) ? Visibility.Collapsed : Visibility.Visible;

        if (data["domestic_providers"] is JsonObject cat)
        {
            _providerCatalog = cat;
            _providerCombo.SelectionChanged -= OnProviderSelectionChanged;
            _providerCombo.Items.Clear();
            foreach (var kv in cat)
            {
                string label = kv.Value?["name"]?.GetValue<string>() ?? kv.Key;
                _providerCombo.Items.Add(new ComboBoxItem { Content = label, Tag = kv.Key });
            }
            var srvModel = data["server_model"] as JsonObject;
            string curProv = srvModel?["provider"]?.GetValue<string>() ?? "deepseek";
            foreach (ComboBoxItem item in _providerCombo.Items)
            {
                if (item.Tag?.ToString() == curProv) { _providerCombo.SelectedItem = item; break; }
            }
            if (_providerCombo.SelectedItem == null && _providerCombo.Items.Count > 0) _providerCombo.SelectedIndex = 0;

            _endpointInput.Text = srvModel?["endpoint"]?.GetValue<string>()
                ?? cat[curProv]?["endpoint"]?.GetValue<string>() ?? "";
            string initModel = srvModel?["model"]?.GetValue<string>()
                ?? cat[curProv]?["model"]?.GetValue<string>() ?? "";
            _modelInput.Text = initModel;
            PopulateRelayModelChoices(cat[curProv] as JsonObject, initModel);
            bool keySaved = srvModel?["key_configured"]?.GetValue<bool>() ?? false;
            _apiKeyHint.Text = keySaved
                ? "服务器端已安全保存 API Key（留空沿用，不会发回电脑）"
                : "首次使用请填入 API Key，仅保存在你的服务器上";
            _providerCombo.SelectionChanged += OnProviderSelectionChanged;
        }
    }

    private void PopulateRelayModelChoices(JsonObject? preset, string preferModel, IEnumerable<string>? liveModels = null)
    {
        _syncingRelayModel = true;
        try
        {
            _modelCombo.Items.Clear();
            var list = new List<string>();
            if (liveModels != null)
            {
                foreach (string m in liveModels)
                {
                    if (!string.IsNullOrWhiteSpace(m) && !list.Contains(m)) list.Add(m);
                }
            }
            if (preset?["models"] is JsonArray arr)
            {
                foreach (var n in arr)
                {
                    string m = n?.GetValue<string>() ?? "";
                    if (!string.IsNullOrWhiteSpace(m) && !list.Contains(m)) list.Add(m);
                }
            }
            if (!string.IsNullOrWhiteSpace(preferModel) && !list.Contains(preferModel))
            {
                list.Insert(0, preferModel);
            }
            foreach (string m in list)
            {
                _modelCombo.Items.Add(new ComboBoxItem { Content = m, Tag = m });
            }
            foreach (ComboBoxItem ci in _modelCombo.Items)
            {
                if (ci.Tag?.ToString() == preferModel) { _modelCombo.SelectedItem = ci; break; }
            }
            if (_modelCombo.SelectedItem == null && _modelCombo.Items.Count > 0) _modelCombo.SelectedIndex = 0;
        }
        finally
        {
            _syncingRelayModel = false;
        }
    }

    private void OnProviderSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_providerCombo.SelectedItem is ComboBoxItem item && item.Tag is string key && _providerCatalog[key] is JsonObject preset)
        {
            string ep = preset["endpoint"]?.GetValue<string>() ?? "";
            string md = preset["model"]?.GetValue<string>() ?? "";
            _endpointInput.Text = ep;
            if (!string.IsNullOrEmpty(md)) _modelInput.Text = md;
            PopulateRelayModelChoices(preset, md);
            _relayModelFetchHint.Visibility = Visibility.Collapsed;
        }
    }

    private async Task FetchRelayModelsAsync()
    {
        string prov = (_providerCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "deepseek";
        _fetchRelayModelsBtn.IsEnabled = false;
        _relayModelFetchHint.Foreground = UiTheme.InkSecondary;
        _relayModelFetchHint.Text = "⏳ 正在通过服务器拉取该厂商最新模型列表…";
        _relayModelFetchHint.Visibility = Visibility.Visible;
        try
        {
            var res = await _engine.PostAsync("/api/relay", new JsonObject
            {
                ["action"] = "fetch_models",
                ["provider"] = prov,
                ["endpoint"] = _endpointInput.Text.Trim(),
                ["key"] = _apiKeyInput.Password.Trim(),
            });
            var fetched = (res["models"]?.AsArray() ?? new JsonArray())
                .Select(x => x?.GetValue<string>() ?? "")
                .Where(x => !string.IsNullOrEmpty(x))
                .ToList();
            string cur = _modelInput.Text.Trim();
            string pick = fetched.Contains(cur) ? cur : (fetched.FirstOrDefault() ?? cur);
            PopulateRelayModelChoices(_providerCatalog[prov] as JsonObject, pick, fetched);
            if (!string.IsNullOrEmpty(pick)) _modelInput.Text = pick;
            _relayModelFetchHint.Foreground = UiTheme.Lagoon;
            _relayModelFetchHint.Text = $"✓ 已从官方接口实时获取到 {fetched.Count} 个可用模型，可在下拉框直接选择！";
        }
        catch (Exception ex)
        {
            _relayModelFetchHint.Foreground = UiTheme.DangerText;
            _relayModelFetchHint.Text = ex.Message;
        }
        finally
        {
            _fetchRelayModelsBtn.IsEnabled = true;
        }
    }

    private async Task ConnectRelayAsync()
    {
        try
        {
            var res = await _engine.PostAsync("/api/relay", new JsonObject
            {
                ["action"] = "connect",
                ["server_url"] = _relayUrlInput.Text.Trim(),
                ["sync_token"] = _relayTokenInput.Password.Trim(),
                ["server_pin"] = _relayPinInput.Text.Trim(),
            });
            ApplyRelayData(res);
            _onChanged();
        }
        catch (Exception ex)
        {
            _relayStateBanner.Text = ex.Message;
            _relayStateBanner.Foreground = UiTheme.DangerText;
            _relayStateBanner.Visibility = Visibility.Visible;
        }
    }

    private async Task DisconnectRelayAsync()
    {
        try
        {
            var res = await _engine.PostAsync("/api/relay", new JsonObject { ["action"] = "disable" });
            ApplyRelayData(res);
            _onChanged();
        }
        catch (Exception ex)
        {
            _relayStateBanner.Text = ex.Message;
            _relayStateBanner.Foreground = UiTheme.DangerText;
            _relayStateBanner.Visibility = Visibility.Visible;
        }
    }

    private async Task SaveServerModelAsync()
    {
        try
        {
            string prov = (_providerCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "deepseek";
            var res = await _engine.PostAsync("/api/relay", new JsonObject
            {
                ["action"] = "server_model",
                ["provider"] = prov,
                ["endpoint"] = _endpointInput.Text.Trim(),
                ["model"] = _modelInput.Text.Trim(),
                ["key"] = _apiKeyInput.Password.Trim(),
            });
            _apiKeyInput.Password = "";
            ApplyRelayData(res);
            var sm = res["server_model"] as JsonObject;
            _relayStateBanner.Text = $"✦ 服务器国产模型已就绪（{sm?["provider_name"]?.GetValue<string>()} · {sm?["model"]?.GetValue<string>()}）";
            _relayStateBanner.Foreground = UiTheme.Lagoon;
            _relayStateBanner.Visibility = Visibility.Visible;
            _onChanged();
        }
        catch (Exception ex)
        {
            _relayStateBanner.Text = ex.Message;
            _relayStateBanner.Foreground = UiTheme.DangerText;
            _relayStateBanner.Visibility = Visibility.Visible;
        }
    }
}

/// <summary>
/// Native Group Create / Manage Dialog.
/// </summary>
public sealed class GroupEditorDialog : Window
{
    public JsonObject? SavedGroup { get; private set; }
    public bool AskLeadRequested { get; private set; }

    public GroupEditorDialog(EngineClient engine, JsonArray roles, JsonObject? existingGroup = null)
    {
        bool editing = existingGroup != null;
        var bottom = new StackPanel();
        var (_, body) = StarryDialogChrome.WrapWindow(this, editing ? "管理群聊成员" : "新建星团群聊", 460, 540, bottom);

        body.Children.Add(StarryDialogChrome.Label("群聊名称（1–28 字）"));
        var nameInput = UiTheme.CreateInputBox();
        nameInput.Text = existingGroup?["name"]?.GetValue<string>() ?? "";
        body.Children.Add(nameInput);

        body.Children.Add(StarryDialogChrome.Label("选择群聊成员（可多选）"));
        var existingMembers = new HashSet<string>();
        if (existingGroup?["members"] is JsonArray arr)
        {
            foreach (var m in arr) if (m != null) existingMembers.Add(m.GetValue<string>());
        }

        var checks = new List<(string Id, CheckBox Box)>();
        var listPanel = new StackPanel { Margin = new Thickness(0, 4, 0, 10) };
        foreach (var item in roles)
        {
            if (item is not JsonObject r) continue;
            string id = r["id"]?.GetValue<string>() ?? "";
            string rName = r["name"]?.GetValue<string>() ?? id;
            string desc = r["description"]?.GetValue<string>() ?? "";

            var cb = new CheckBox
            {
                IsChecked = editing ? existingMembers.Contains(id) : id is "lead" or "writer" or "research",
                Foreground = UiTheme.InkPrimary,
                Margin = new Thickness(0, 4, 0, 4),
                VerticalContentAlignment = VerticalAlignment.Center,
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Children =
                    {
                        new AvatarControl(r["avatar"]?.GetValue<string>() ?? id, 24) { Margin = new Thickness(4, 0, 8, 0) },
                        new TextBlock { Text = $"{rName}  ", FontWeight = FontWeights.SemiBold, Foreground = UiTheme.InkPrimary, VerticalAlignment = VerticalAlignment.Center },
                        new TextBlock { Text = desc, FontSize = 11.5, Foreground = UiTheme.InkMuted, VerticalAlignment = VerticalAlignment.Center },
                    }
                }
            };
            checks.Add((id, cb));
            listPanel.Children.Add(cb);
        }
        body.Children.Add(listPanel);

        var notice = new TextBlock { Foreground = UiTheme.DangerText, FontSize = 12, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 0, 8) };
        notice.TextWrapping = TextWrapping.Wrap;
        bottom.Children.Add(notice);

        var footer = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 6, 0, 0) };
        var askLeadBtn = UiTheme.CreatePillButton("让总管帮我挑人组队");
        askLeadBtn.Click += (_, _) => { AskLeadRequested = true; Close(); };
        DockPanel.SetDock(askLeadBtn, Dock.Left);

        var saveBtn = UiTheme.CreatePillButton(editing ? "保存群聊" : "创建群聊", primary: true);
        saveBtn.HorizontalAlignment = HorizontalAlignment.Right;
        bool saving = false;
        Closing += (_, e) => { if (saving) e.Cancel = true; };
        saveBtn.Click += async (_, _) =>
        {
            if (saving) return;
            var chosen = new JsonArray();
            foreach (var (id, cb) in checks) if (cb.IsChecked == true) chosen.Add(id);
            if (chosen.Count == 0 || nameInput.Text.Trim().Length == 0)
            {
                notice.Text = chosen.Count == 0 ? "请至少选择一位群聊成员。" : "请填写群聊名称。";
                notice.Visibility = Visibility.Visible;
                if (chosen.Count != 0) nameInput.Focus();
                return;
            }
            saving = true;
            body.IsEnabled = bottom.IsEnabled = false;
            try
            {
                var payload = new JsonObject
                {
                    ["name"] = nameInput.Text.Trim(),
                    ["members"] = chosen,
                };
                if (editing && existingGroup?["id"] != null) payload["id"] = existingGroup["id"]!.GetValue<string>();
                SavedGroup = await engine.PostAsync("/api/groups", payload);
                saving = false;
                Close();
            }
            catch (Exception ex)
            {
                notice.Text = ex.Message;
                notice.Visibility = Visibility.Visible;
            }
            finally { saving = false; body.IsEnabled = bottom.IsEnabled = true; }
        };
        DockPanel.SetDock(saveBtn, Dock.Right);
        footer.Children.Add(askLeadBtn);
        footer.Children.Add(saveBtn);
        bottom.Children.Add(footer);
    }
}

/// <summary>
/// Native Role & Official API / Model Settings Dialog (Supports One-Click Vendor Presets + Auto Official URL + Live /models Fetch).
/// </summary>
public sealed class RoleEditorDialog : Window
{
    public JsonArray? UpdatedRoles { get; private set; }

    public RoleEditorDialog(
        EngineClient engine,
        JsonArray roles,
        JsonObject providers,
        string? initialRoleId,
        bool createNew = false,
        JsonArray? apiPresets = null,
        bool preferApiMode = false,
        bool preferCustomApi = false)
    {
        var bottom = new StackPanel();
        var (_, body) = StarryDialogChrome.WrapWindow(
            this,
            createNew ? "新建助手" : (preferCustomApi ? "添加自定义接口" : preferApiMode ? "API 与模型" : "编辑助手"),
            572,
            660, bottom);

        // 兜底内置常用厂商目录（优先使用后端 /api/settings 返回的权威 api_presets）
        var presetsList = new List<JsonObject>();
        if (apiPresets != null && apiPresets.Count > 0)
        {
            foreach (var p in apiPresets.OfType<JsonObject>()) presetsList.Add(p);
        }
        if (presetsList.Count == 0)
        {
            presetsList.Add(new JsonObject
            {
                ["id"] = "deepseek", ["name"] = "DeepSeek 官方", ["provider"] = "openai",
                ["endpoint"] = "https://api.deepseek.com/v1", ["default_model"] = "deepseek-chat",
                ["models"] = new JsonArray("deepseek-chat", "deepseek-reasoner"), ["key_hint"] = "sk-...",
            });
            presetsList.Add(new JsonObject
            {
                ["id"] = "bailian", ["name"] = "阿里云百炼（通义千问）", ["provider"] = "openai",
                ["endpoint"] = "https://dashscope.aliyuncs.com/compatible-mode/v1", ["default_model"] = "qwen-plus",
                ["models"] = new JsonArray("qwen-plus", "qwen-max", "qwen-turbo", "qwen3-max"), ["key_hint"] = "sk-...",
            });
            presetsList.Add(new JsonObject
            {
                ["id"] = "custom_openai", ["name"] = "自定义兼容接口", ["provider"] = "openai",
                ["endpoint"] = "", ["default_model"] = "", ["models"] = new JsonArray(), ["key_hint"] = "填写 API Key",
            });
        }
        if (!presetsList.Any(p => p["id"]?.ToString() == "custom_openai"))
            presetsList.Add(new JsonObject { ["id"] = "custom_openai", ["name"] = "自定义兼容接口",
                ["provider"] = "openai", ["endpoint"] = "" });

        var roleSelector = new ComboBox { Margin = new Thickness(0, 0, 0, 8), Padding = new Thickness(8, 5, 8, 5) };
        var idInput = UiTheme.CreateInputBox();
        var nameInput = UiTheme.CreateInputBox();
        var descInput = UiTheme.CreateInputBox();
        var sysInput = UiTheme.CreateInputBox(multiline: true);
        sysInput.Height = 84;

        // 顶部角色选择（或新建 ID）
        if (!createNew)
        {
            body.Children.Add(StarryDialogChrome.Label("要修改的助手"));
            foreach (var item in roles)
            {
                if (item is not JsonObject r) continue;
                string rid = r["id"]?.GetValue<string>() ?? "";
                roleSelector.Items.Add(new ComboBoxItem { Content = $"{r["name"]?.GetValue<string>()} ({rid})", Tag = r });
            }
            body.Children.Add(roleSelector);
        }
        else
        {
            body.Children.Add(StarryDialogChrome.Label("新成员英文 ID（如 analyst）"));
            body.Children.Add(idInput);
        }

        // =====================================================================
        // 核心卡片：模型与官方 API 极简配置区（选厂商 -> 自动对齐官方地址 -> 选型号/获取最新模型 -> 填 API Key）
        // =====================================================================
        var connCard = new Border
        {
            Background = UiTheme.CardWhite,
            BorderBrush = SpatialGlass.GlassRimBrush(66, 18),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(15),
            Padding = new Thickness(14, 12, 14, 12),
            Margin = new Thickness(0, 4, 0, 10),
        };
        var connStack = new StackPanel();

        bool useOfficialApiTab = true;
        bool syncingUi = false;

        // -- A. 官方 API 厂商选择区 --
        var apiVendorPanel = new StackPanel();
        apiVendorPanel.Children.Add(StarryDialogChrome.Label("平台"));
        var vendorCombo = new ComboBox { Padding = new Thickness(8, 6, 8, 6) };
        foreach (var p in presetsList)
        {
            string pid = p["id"]?.GetValue<string>() ?? "";
            string pname = p["name"]?.GetValue<string>() ?? pid;
            vendorCombo.Items.Add(new ComboBoxItem { Content = pname, Tag = p });
        }
        apiVendorPanel.Children.Add(vendorCombo);

        var endpointAlignBanner = new TextBlock
        {
            FontSize = 11.3,
            Foreground = UiTheme.Lagoon,
            Margin = new Thickness(2, 4, 2, 2),
            TextWrapping = TextWrapping.Wrap,
        };
        apiVendorPanel.Children.Add(endpointAlignBanner);
        connStack.Children.Add(apiVendorPanel);

        // -- B. 本机 CLI / 本地模型后端选择区 --
        var localProvPanel = new StackPanel { Visibility = Visibility.Collapsed };
        localProvPanel.Children.Add(StarryDialogChrome.Label("本机工具或模型服务"));
        var providerCombo = new ComboBox { Padding = new Thickness(8, 6, 8, 6) };
        string[] localOrder = { "deepseek_harness", "claude_code", "codex", "acp", "opencode", "ollama", "lmstudio", "llamacpp", "opencode_serve", "bundled", "demo" };
        foreach (string pKey in localOrder)
        {
            string pLabel = OnboardingSources.Tools.FirstOrDefault(t => t.Id == pKey)?.Name ??
                providers[pKey]?["name"]?.GetValue<string>() ?? pKey;
            providerCombo.Items.Add(new ComboBoxItem { Content = pLabel, Tag = pKey, ToolTip = pKey });
        }
        localProvPanel.Children.Add(providerCombo);
        connStack.Children.Add(localProvPanel);

        // -- 模型型号下拉 + 「🔄 获取最新模型」按钮 --
        var modelSection = new StackPanel { Margin = new Thickness(0, 4, 0, 0) };
        var modelLabel = StarryDialogChrome.Label("选择模型");
        modelSection.Children.Add(modelLabel);
        var modelFetchRow = new DockPanel();
        var fetchModelsBtn = UiTheme.CreatePillButton("获取最新模型", lagoon: true);
        fetchModelsBtn.Padding = new Thickness(11, 5, 11, 5);
        fetchModelsBtn.Margin = new Thickness(8, 0, 0, 0);
        DockPanel.SetDock(fetchModelsBtn, Dock.Right);

        var modelCombo = new ComboBox { Padding = new Thickness(8, 6, 8, 6) };
        var emptyModels = StarryDialogChrome.Label("也可直接填写下方的模型 ID");
        emptyModels.VerticalAlignment = VerticalAlignment.Center;
        modelFetchRow.Children.Add(fetchModelsBtn);
        modelFetchRow.Children.Add(new Grid { Children = { modelCombo, emptyModels } });
        modelSection.Children.Add(modelFetchRow);

        var fetchStatusText = new TextBlock
        {
            FontSize = 11.3,
            Foreground = UiTheme.Lagoon,
            Margin = new Thickness(2, 4, 2, 0),
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed,
        };
        modelSection.Children.Add(fetchStatusText);

        var g2 = new Grid { Margin = new Thickness(0, 2, 0, 0) };
        g2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.55, GridUnitType.Star) });
        g2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        g2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var mStack = new StackPanel();
        var modelIdLabel = StarryDialogChrome.Label("模型 ID");
        mStack.Children.Add(modelIdLabel);
        var modelInput = UiTheme.CreateInputBox();
        mStack.Children.Add(modelInput);
        Grid.SetColumn(mStack, 0);

        var tStack = new StackPanel();
        var thinkingLabel = StarryDialogChrome.Label("思考强度（可选）");
        tStack.Children.Add(thinkingLabel);
        var thinkingInput = UiTheme.CreateInputBox();
        tStack.Children.Add(thinkingInput);
        Grid.SetColumn(tStack, 2);
        g2.Children.Add(mStack);
        g2.Children.Add(tStack);
        modelSection.Children.Add(g2);

        // -- 接口地址（选官方厂商已自动对齐；选择自定义或本地模型时可自由修改） --
        var endpointBoxStack = new StackPanel { Margin = new Thickness(0, 2, 0, 0) };
        var endpointLabel = StarryDialogChrome.Label("官方接口地址（已自动对齐，通常无需修改）");
        var endpointInput = UiTheme.CreateInputBox();
        endpointBoxStack.Children.Add(endpointLabel);
        endpointBoxStack.Children.Add(endpointInput);
        connStack.Children.Add(endpointBoxStack);

        // -- API Key（直接粘贴保存） --
        var keyBoxStack = new StackPanel { Margin = new Thickness(0, 2, 0, 0) };
        var keyLabel = StarryDialogChrome.Label("API Key");
        var keyInput = new PasswordBox
        {
            Background = UiTheme.InputBg,
            Foreground = UiTheme.InkPrimary,
            BorderBrush = UiTheme.LineBorder,
            Padding = new Thickness(10, 6, 10, 6),
        };
        var keyHintText = new TextBlock
        {
            FontSize = 11.2,
            Foreground = UiTheme.InkMuted,
            Margin = new Thickness(2, 3, 2, 0),
            TextWrapping = TextWrapping.Wrap,
        };
        keyBoxStack.Children.Add(keyLabel);
        keyBoxStack.Children.Add(keyInput);
        keyBoxStack.Children.Add(keyHintText);
        connStack.Children.Add(keyBoxStack);
        connStack.Children.Add(modelSection);

        // -- 应用范围（绝不默认勾选全队覆盖，避免改一个助手意外把全队全部覆写） --
        var applyAllCheck = new CheckBox
        {
            Content = $"将此模型连接应用给全部 {roles.Count} 位助手",
            Foreground = UiTheme.InkSecondary,
            FontWeight = FontWeights.Medium,
            FontSize = 11.8,
            Margin = new Thickness(0, 10, 0, 2),
            IsChecked = false,
            Visibility = createNew ? Visibility.Collapsed : Visibility.Visible,
        };
        connStack.Children.Add(applyAllCheck);

        connCard.Child = connStack;
        body.Children.Add(connCard);

        // =====================================================================
        // 成员名称 / 职责 / 系统人设（快速配置官方 API 时自动折叠在 Expander 中保持界面极简！）
        // =====================================================================
        var personaPanel = new StackPanel();
        var g1 = new Grid();
        g1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        g1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.4, GridUnitType.Star) });

        var nStack = new StackPanel();
        nStack.Children.Add(StarryDialogChrome.Label("显示名称"));
        nStack.Children.Add(nameInput);
        Grid.SetColumn(nStack, 0);

        var dStack = new StackPanel();
        dStack.Children.Add(StarryDialogChrome.Label("职责简介"));
        dStack.Children.Add(descInput);
        Grid.SetColumn(dStack, 2);
        g1.Children.Add(nStack);
        g1.Children.Add(dStack);
        personaPanel.Children.Add(g1);
        personaPanel.Children.Add(StarryDialogChrome.Label("系统人设提示词 (System Prompt)"));
        personaPanel.Children.Add(sysInput);

        if (!createNew && preferApiMode)
        {
            var personaExp = new Expander
            {
                Header = "进阶：查看或修改成员名称、职责与系统人设",
                FontSize = 12,
                Foreground = UiTheme.InkSecondary,
                IsExpanded = false,
                Margin = new Thickness(0, 0, 0, 4),
                Content = personaPanel,
            };
            body.Children.Add(personaExp);
        }
        else
        {
            body.Children.Add(personaPanel);
        }

        // =====================================================================
        // 交互逻辑：模式切换、厂商预设自动对齐、型号下拉同步与实时拉取 /api/provider-models
        // =====================================================================
        JsonObject? SelectedPreset() => (vendorCombo.SelectedItem as ComboBoxItem)?.Tag as JsonObject;
        string SelectedLocalProvider() => (providerCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "";
        string SelectedProvider() => useOfficialApiTab ? SelectedPreset()?["provider"]?.ToString() ?? "" : SelectedLocalProvider();
        bool HasEndpoint(string provider) => provider is "openai" or "ollama" or "lmstudio" or "llamacpp" or "opencode_serve";
        string? Endpoint(string provider) => HasEndpoint(provider) && !string.IsNullOrWhiteSpace(endpointInput.Text)
            ? endpointInput.Text.Trim() : null;
        bool MatchesRole(string provider) => roleSelector.SelectedItem is ComboBoxItem { Tag: JsonObject r }
            && provider == r["provider"]?.ToString() && (!HasEndpoint(provider) ||
                (Endpoint(provider) ?? "").TrimEnd('/') == (r["endpoint"]?.ToString() ?? "").TrimEnd('/'));
        string? KeyEnv(string provider)
        {
            if (OnboardingSources.Tools.Any(t => t.Id == provider)) return null;
            if (MatchesRole(provider) && roleSelector.SelectedItem is ComboBoxItem { Tag: JsonObject r }
                && r["api_key_env"]?.ToString() is { Length: > 0 } original) return original;
            return MatchingPreset()?["key_env"]?.ToString() is { Length: > 0 } env ? env : null;
        }
        JsonObject? MatchingPreset() => useOfficialApiTab && SelectedPreset() is { } p &&
            p["endpoint"]?.ToString() is { Length: > 0 } endpoint &&
            endpoint.TrimEnd('/') == endpointInput.Text.Trim().TrimEnd('/') ? p : null;
        static IEnumerable<string> Models(JsonObject? data) =>
            (data?["models"] as JsonArray ?? new JsonArray()).Select(x => x?.ToString() ?? "");
        int lookupRevision = 0;
        string? modelBeforeLookup = null;
        void ResetLookup()
        {
            ++lookupRevision;
            fetchStatusText.Visibility = Visibility.Collapsed;
            fetchModelsBtn.IsEnabled = true;
        }
        void ForgetFetchedModels()
        {
            ResetLookup();
            if (modelBeforeLookup is not { } before) return;
            modelBeforeLookup = null;
            if (syncingUi) return;
            // Drop picks from the previous account, keeping any manually typed ID.
            if (modelCombo.Items.OfType<ComboBoxItem>().Any(i => i.Tag?.ToString() == modelInput.Text))
                modelInput.Text = before;
            PopulateModelDropdown(Models(MatchingPreset()), modelInput.Text.Trim());
        }
        Closed += (_, _) => ResetLookup();
        keyInput.PasswordChanged += (_, _) => ForgetFetchedModels();
        endpointInput.TextChanged += (_, _) =>
        {
            ForgetFetchedModels();
            if (syncingUi) return;
            keyInput.Clear();
            if (useOfficialApiTab && !endpointInput.IsReadOnly)
            {
                keyHintText.Text = "请填写这个接口的密钥。";
                keyHintText.Foreground = UiTheme.InkMuted;
            }
        };
        modelInput.TextChanged += (_, _) => ResetLookup();
        idInput.TextChanged += (_, _) => ResetLookup();

        Action<int>? selectMode = null;
        var modeTabs = OptionControls.ChoiceBar(new[] { "API 平台", "本机 CLI / 本地模型" }, 0,
            index => SwitchMode(index == 0), out selectMode);
        modeTabs.Margin = new Thickness(0, 0, 0, 10);
        connStack.Children.Insert(0, modeTabs);

        void PopulateModelDropdown(IEnumerable<string> models, string preferModel)
        {
            bool previous = syncingUi;
            syncingUi = true;
            try
            {
                modelCombo.Items.Clear();
                var seen = new List<string>();
                foreach (string m in models)
                {
                    if (!string.IsNullOrWhiteSpace(m) && !seen.Contains(m)) seen.Add(m);
                }
                if (!string.IsNullOrWhiteSpace(preferModel) && !seen.Contains(preferModel))
                {
                    seen.Insert(0, preferModel);
                }
                foreach (string m in seen)
                {
                    modelCombo.Items.Add(new ComboBoxItem { Content = m, Tag = m });
                }
                foreach (ComboBoxItem ci in modelCombo.Items)
                {
                    if (ci.Tag?.ToString() == preferModel) { modelCombo.SelectedItem = ci; break; }
                }
                if (modelCombo.SelectedItem == null && modelCombo.Items.Count > 0) modelCombo.SelectedIndex = 0;
                modelCombo.Visibility = modelCombo.Items.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
                emptyModels.Visibility = modelCombo.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            }
            finally
            {
                syncingUi = previous;
            }
        }

        void RefreshModeVisuals()
        {
            selectMode?.Invoke(useOfficialApiTab ? 0 : 1);
            apiVendorPanel.Visibility = useOfficialApiTab ? Visibility.Visible : Visibility.Collapsed;
            localProvPanel.Visibility = !useOfficialApiTab ? Visibility.Visible : Visibility.Collapsed;
            string provider = SelectedProvider();
            bool cli = OnboardingSources.Tools.Any(t => t.Id == provider);
            modelSection.Visibility = provider.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            modelLabel.Visibility = modelFetchRow.Visibility = cli || provider is "" or "demo" or "bundled"
                ? Visibility.Collapsed : Visibility.Visible;
            modelIdLabel.Text = cli ? "模型 ID（留空沿用工具默认值）" : "模型 ID";
            modelInput.IsReadOnly = provider == "deepseek_harness";
            if (modelInput.IsReadOnly) modelIdLabel.Text = "模型（跟随 DeepSeek Harness 设置）";
            thinkingLabel.Text = provider == "ollama" ? "思考（true / false）" : "思考强度（可选）";
            tStack.Visibility = provider is "lmstudio" or "deepseek_harness" ? Visibility.Collapsed : Visibility.Visible;

            if (useOfficialApiTab)
            {
                var p = SelectedPreset();
                string pid = p?["id"]?.GetValue<string>() ?? "custom_openai";
                string ep = p?["endpoint"]?.GetValue<string>() ?? "";
                bool isCustom = pid == "custom_openai" || string.IsNullOrEmpty(ep);
                endpointLabel.Text = isCustom ? "HTTPS 接口地址" : "平台接口地址";
                endpointInput.IsReadOnly = !isCustom;
                endpointAlignBanner.Text = isCustom ? "修改接口地址后，请重新填写密钥。" : "";
                endpointAlignBanner.Visibility = isCustom ? Visibility.Visible : Visibility.Collapsed;
                endpointAlignBanner.Foreground = UiTheme.InkSecondary;
                endpointBoxStack.Visibility = Visibility.Visible;
                keyBoxStack.Visibility = Visibility.Visible;
                fetchModelsBtn.Visibility = Visibility.Visible;
            }
            else
            {
                string lp = SelectedLocalProvider();
                bool needsEndpoint = HasEndpoint(lp);
                bool needsKey = lp is "opencode";
                bool canFetch = lp is "ollama" or "lmstudio" or "llamacpp" or "opencode";
                endpointInput.IsReadOnly = false;
                endpointLabel.Text = "本机服务地址";
                keyHintText.Text = "使用 OpenCode Go 的 API Key。";
                keyHintText.Foreground = UiTheme.InkMuted;
                endpointBoxStack.Visibility = needsEndpoint ? Visibility.Visible : Visibility.Collapsed;
                keyBoxStack.Visibility = needsKey ? Visibility.Visible : Visibility.Collapsed;
                fetchModelsBtn.Visibility = canFetch ? Visibility.Visible : Visibility.Collapsed;
                fetchModelsBtn.Content = lp is "ollama" or "lmstudio" or "llamacpp" ? "获取本地模型" : "获取最新模型";
            }
            if (useOfficialApiTab) fetchModelsBtn.Content = "获取最新模型";
        }

        void ApplyVendorPreset(JsonObject preset)
        {
            ResetLookup();
            modelBeforeLookup = null;
            keyInput.Clear();
            string ep = preset["endpoint"]?.GetValue<string>() ?? "";
            string defModel = preset["default_model"]?.GetValue<string>() ?? "";
            string hint = preset["key_hint"]?.GetValue<string>() ?? "sk-...";
            string pname = preset["name"]?.GetValue<string>() ?? "";
            endpointInput.Text = ep;
            modelInput.Text = defModel;
            thinkingInput.Clear();
            PopulateModelDropdown(Models(preset), defModel);
            keyHintText.Text = preset["key_configured"]?.GetValue<bool>() == true
                ? "已配置此平台的密钥。留空沿用，填写新密钥可更新。"
                : $"填写 {pname} 的密钥（如 {hint}），仅在本机加密保存。";
            keyHintText.Foreground = UiTheme.InkMuted;
            fetchStatusText.Visibility = Visibility.Collapsed;
            RefreshModeVisuals();
        }

        void ApplyLocalProvider()
        {
            ResetLookup();
            modelBeforeLookup = null;
            keyInput.Clear();
            string provider = SelectedLocalProvider();
            endpointInput.Text = providers[provider]?["endpoint"]?.ToString() ?? (provider switch
            {
                "ollama" => OnboardingSources.OllamaEndpoint,
                "lmstudio" => "http://127.0.0.1:1234",
                "opencode_serve" => "http://127.0.0.1:4096",
                _ => "",
            });
            modelInput.Text = provider switch
            {
                "opencode" => presetsList.FirstOrDefault(p => p["provider"]?.ToString() == provider)?["default_model"]?.ToString() ?? "",
                "deepseek_harness" => "default",
                _ => "",
            };
            thinkingInput.Clear();
            PopulateModelDropdown(Array.Empty<string>(), modelInput.Text);
            RefreshModeVisuals();
        }

        void SwitchMode(bool api)
        {
            if (useOfficialApiTab == api) return;
            useOfficialApiTab = api;
            if (!api) ApplyLocalProvider();
            else if (vendorCombo.SelectedItem == null && vendorCombo.Items.Count > 0)
                vendorCombo.SelectedIndex = 0;
            else if (SelectedPreset() is JsonObject p)
                ApplyVendorPreset(p);
        }

        vendorCombo.SelectionChanged += (_, _) =>
        {
            if (syncingUi) return;
            if (SelectedPreset() is JsonObject p)
            {
                ApplyVendorPreset(p);
            }
        };

        providerCombo.SelectionChanged += (_, _) =>
        {
            if (syncingUi) return;
            ApplyLocalProvider();
        };

        modelCombo.SelectionChanged += (_, _) =>
        {
            if (syncingUi) return;
            if (modelCombo.SelectedItem is ComboBoxItem ci && ci.Tag is string mid && !string.IsNullOrEmpty(mid))
            {
                modelInput.Text = mid;
            }
        };

        fetchModelsBtn.Click += async (_, _) =>
        {
            int revision = ++lookupRevision;
            fetchModelsBtn.IsEnabled = false;
            fetchStatusText.Foreground = UiTheme.InkSecondary;
            fetchStatusText.Text = "正在读取可用模型…";
            fetchStatusText.Visibility = Visibility.Visible;
            try
            {
                string activeProv = SelectedProvider();
                var res = await engine.PostAsync("/api/provider-models", new JsonObject
                {
                    ["preset"] = MatchingPreset()?["id"]?.ToString(),
                    ["provider"] = activeProv,
                    ["endpoint"] = endpointInput.Text.Trim(),
                    ["key"] = keyInput.Password.Trim(),
                    ["role_id"] = MatchesRole(activeProv) ? idInput.Text.Trim() : null,
                });
                if (revision != lookupRevision) return;
                var fetched = Models(res).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().ToList();
                string cur = modelInput.Text.Trim();
                modelBeforeLookup ??= cur;
                string pick = fetched.Contains(cur) ? cur : (fetched.FirstOrDefault() ?? cur);
                PopulateModelDropdown(fetched, pick);
                if (!string.IsNullOrEmpty(pick)) modelInput.Text = pick;
                fetchStatusText.Visibility = Visibility.Visible;
                fetchStatusText.Foreground = UiTheme.Lagoon;
                fetchStatusText.Text = fetched.Count == 0 ? "未返回模型，可手动填写模型 ID。" : $"已读取 {fetched.Count} 个模型。";
            }
            catch (Exception ex)
            {
                if (revision != lookupRevision) return;
                fetchStatusText.Foreground = UiTheme.DangerText;
                fetchStatusText.Text = ex.Message;
            }
            finally
            {
                if (revision == lookupRevision) fetchModelsBtn.IsEnabled = true;
            }
        };

        void PopulateFromRole(JsonObject r, bool forceApiTab)
        {
            ResetLookup();
            modelBeforeLookup = null;
            applyAllCheck.IsChecked = false;
            syncingUi = true;
            try
            {
                idInput.Text = r["id"]?.GetValue<string>() ?? "";
                nameInput.Text = r["name"]?.GetValue<string>() ?? "";
                descInput.Text = r["description"]?.GetValue<string>() ?? "";
                modelInput.Text = r["model"]?.GetValue<string>() ?? "";
                thinkingInput.Text = r["thinking"]?.ToString() ?? "";
                endpointInput.Text = r["endpoint"]?.GetValue<string>() ?? "";
                sysInput.Text = r["system"]?.GetValue<string>() ?? $"你是{nameInput.Text}。使用简体中文。";
                keyInput.Password = "";

                string prov = r["provider"]?.GetValue<string>() ?? "acp";
                string presetId = r["preset_id"]?.GetValue<string>() ?? "";
                bool keySaved = r["key_configured"]?.GetValue<bool>() == true;
                bool isApiProv = prov is "openai" or "grok" or "opencode";

                useOfficialApiTab = forceApiTab || preferCustomApi || isApiProv;
                if (useOfficialApiTab)
                {
                    string targetPresetId = preferCustomApi ? "custom_openai" : !string.IsNullOrEmpty(presetId)
                        ? presetId : prov switch { "opencode" => "opencode_go", "grok" => "grok_official",
                                                  "openai" => "custom_openai", _ => "deepseek" };
                    ComboBoxItem? matchedItem = null;
                    foreach (ComboBoxItem item in vendorCombo.Items)
                    {
                        if (item.Tag is JsonObject pObj && pObj["id"]?.GetValue<string>() == targetPresetId)
                        {
                            matchedItem = item;
                            break;
                        }
                    }
                    vendorCombo.SelectedItem = matchedItem ?? (vendorCombo.Items.Count > 0 ? vendorCombo.Items[0] : null);
                    if (SelectedPreset() is JsonObject chosenPreset)
                    {
                        if (!isApiProv || (preferCustomApi && presetId != "custom_openai"))
                        {
                            // 用户从非 API 角色点击「官方 API 快速配置」，自动切到首个厂商的官方地址与默认型号，并清空旧后端思考强度避免参数冲突
                            endpointInput.Text = chosenPreset["endpoint"]?.GetValue<string>() ?? "";
                            modelInput.Text = chosenPreset["default_model"]?.GetValue<string>() ?? "";
                            thinkingInput.Text = "";
                            keySaved = false;
                        }
                        else if (string.IsNullOrWhiteSpace(endpointInput.Text))
                        {
                            endpointInput.Text = chosenPreset["endpoint"]?.GetValue<string>() ?? "";
                        }
                        PopulateModelDropdown(Models(chosenPreset), modelInput.Text.Trim());
                        if (isApiProv && keySaved)
                        {
                            keyHintText.Text = "已配置密钥。留空沿用，填写新密钥可更新。";
                            keyHintText.Foreground = UiTheme.Lagoon;
                        }
                        else
                        {
                            string hint = chosenPreset["key_hint"]?.GetValue<string>() ?? "sk-...";
                            keyHintText.Text = $"填写平台密钥（如 {hint}），仅在本机加密保存。";
                            keyHintText.Foreground = UiTheme.InkMuted;
                        }
                    }
                }
                else
                {
                    providerCombo.SelectedIndex = -1;
                    foreach (ComboBoxItem item in providerCombo.Items)
                    {
                        if (item.Tag?.ToString() == prov) { providerCombo.SelectedItem = item; break; }
                    }
                    PopulateModelDropdown(new[] { modelInput.Text.Trim() }, modelInput.Text.Trim());
                }
                fetchStatusText.Visibility = Visibility.Collapsed;
            }
            finally
            {
                syncingUi = false;
            }
            RefreshModeVisuals();
        }

        roleSelector.SelectionChanged += (_, _) =>
        {
            if (roleSelector.SelectedItem is ComboBoxItem { Tag: JsonObject r })
            {
                PopulateFromRole(r, forceApiTab: preferApiMode);
            }
        };

        if (!createNew && roleSelector.Items.Count > 0)
        {
            int idx = 0;
            for (int i = 0; i < roleSelector.Items.Count; i++)
            {
                if (roleSelector.Items[i] is ComboBoxItem { Tag: JsonObject r } && r["id"]?.GetValue<string>() == initialRoleId)
                { idx = i; break; }
            }
            roleSelector.SelectedIndex = idx;
        }
        else if (createNew)
        {
            useOfficialApiTab = true;
            if (vendorCombo.Items.Count > 0) vendorCombo.SelectedIndex = 0;
            sysInput.Text = "你是一位专业可靠的小队成员。使用简体中文清晰回答与交付。";
        }

        var notice = new TextBlock
        {
            Foreground = UiTheme.DangerText,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed,
            Margin = new Thickness(0, 6, 0, 0),
        };
        bottom.Children.Add(notice);

        var footer = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 10, 0, 0) };
        var openJsonBtn = UiTheme.CreatePillButton("打开 roles.json");
        openJsonBtn.Click += async (_, _) =>
        {
            try
            {
                var msg = await engine.PostAsync("/api/desktop", new JsonObject { ["action"] = "open_roles" });
                notice.Foreground = UiTheme.Lagoon;
                notice.Text = msg["message"]?.GetValue<string>() ?? "已打开。";
                notice.Visibility = Visibility.Visible;
            }
            catch (Exception ex) { notice.Foreground = UiTheme.DangerText; notice.Text = ex.Message; notice.Visibility = Visibility.Visible; }
        };
        DockPanel.SetDock(openJsonBtn, Dock.Left);

        var saveBtn = UiTheme.CreatePillButton(createNew ? "创建成员" : "保存并生效", primary: true);
        saveBtn.HorizontalAlignment = HorizontalAlignment.Right;
        bool saving = false;
        Closing += (_, e) => { if (saving) e.Cancel = true; };
        saveBtn.Click += async (_, _) =>
        {
            if (saving) return;
            string prov = SelectedProvider();
            if (prov.Length == 0 || (!createNew && roleSelector.SelectedItem == null))
            {
                notice.Foreground = UiTheme.DangerText;
                notice.Text = "请先选择助手和模型来源。";
                notice.Visibility = Visibility.Visible;
                notice.BringIntoView();
                return;
            }
            bool applyAll = !createNew && applyAllCheck.IsChecked == true;
            if (applyAll && !StarryDialogChrome.Confirm(this, "更换全部助手的模型连接？",
                $"全部 {roles.Count} 位助手将改用此连接，已有配置会被覆盖。名称和人设只修改当前助手。", "全部更换")) return;
            ResetLookup();
            saving = true;
            body.IsEnabled = bottom.IsEnabled = false;
            try
            {
                string think = thinkingInput.Text.Trim();
                JsonNode? level = think.Length == 0 || prov is "lmstudio" or "deepseek_harness" ? null
                    : prov == "ollama" && bool.TryParse(think, out bool enabled) ? JsonValue.Create(enabled)
                    : JsonValue.Create(think);

                var payload = new JsonObject
                {
                    ["id"] = idInput.Text.Trim(),
                    ["create"] = createNew,
                    ["apply_scope"] = applyAll ? "all" : "single",
                    ["name"] = nameInput.Text.Trim(),
                    ["description"] = descInput.Text.Trim(),
                    ["provider"] = prov,
                    ["model"] = string.IsNullOrWhiteSpace(modelInput.Text) ? null : modelInput.Text.Trim(),
                    ["thinking"] = level,
                    ["endpoint"] = Endpoint(prov),
                    ["api_key_env"] = KeyEnv(prov),
                    ["system"] = sysInput.Text.Trim(),
                    ["key"] = prov is "openai" or "grok" or "opencode" ? keyInput.Password.Trim() : "",
                };
                var res = await engine.PostAsync("/api/connections", payload);
                UpdatedRoles = res["roles"] as JsonArray ?? throw new InvalidOperationException("未收到保存结果，请重新检查设置。");
                saving = false;
                Close();
            }
            catch (Exception ex)
            {
                notice.Foreground = UiTheme.DangerText;
                notice.Text = ex.Message;
                notice.Visibility = Visibility.Visible;
                notice.BringIntoView();
            }
            finally { saving = false; body.IsEnabled = bottom.IsEnabled = true; }
        };
        DockPanel.SetDock(saveBtn, Dock.Right);
        footer.Children.Add(openJsonBtn);
        footer.Children.Add(saveBtn);
        bottom.Children.Add(footer);
    }
}

/// <summary>
/// 30 秒轻松上手 3D 互动玩法向导（面向 12 岁小朋友与新用户，大白话三步讲清全部核心玩法）。
/// </summary>
public sealed class QuickGuideDialog : Window
{
    public bool TryVoiceRequested { get; private set; }

    public QuickGuideDialog()
    {
        var (_, body) = StarryDialogChrome.WrapWindow(this, "快速上手指南", 580, 620);

        var heroRow = new DockPanel { Margin = new Thickness(0, 0, 0, 14) };
        var miniCard = new LivingCharacterCard25D("pal", "小伴", "星穹语音伙伴", width: 124, height: 124, avatarSize: 60, compact: true)
        {
            Margin = new Thickness(0, 0, 16, 0),
            ToolTip = "晃晃鼠标或戳一下小伴试试！",
        };
        DockPanel.SetDock(miniCard, Dock.Left);
        heroRow.Children.Add(miniCard);

        var introStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        introStack.Children.Add(new TextBlock
        {
            Text = "欢迎来到你的星际伙伴空间",
            FontSize = 17,
            FontWeight = FontWeights.Bold,
            Foreground = UiTheme.InkPrimary,
        });
        introStack.Children.Add(new TextBlock
        {
            Text = "这里住着 8 位性格不同的 AI 小伙伴，不用背任何复杂命令，像跟好朋友聊天一样说话就行。点一下左边的「小伴」立体卡还能跟它互动哦。",
            FontSize = 12.6,
            Foreground = UiTheme.InkSecondary,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 5, 0, 0),
        });
        heroRow.Children.Add(introStack);
        body.Children.Add(heroRow);

        void AddStepCard(string stepNum, string title, string desc, string accentHex)
        {
            var inner = new DockPanel { Margin = new Thickness(14, 11, 14, 11) };
            var iconBadge = new Border
            {
                Width = 40,
                Height = 40,
                CornerRadius = new CornerRadius(12),
                Background = UiTheme.CardSoft,
                BorderBrush = UiTheme.LineBorder,
                BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 0, 12, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = stepNum,
                    FontSize = 18,
                    FontWeight = FontWeights.Bold,
                    Foreground = UiTheme.InkPrimary,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                }
            };
            DockPanel.SetDock(iconBadge, Dock.Left);
            inner.Children.Add(iconBadge);

            var txt = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            txt.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 14,
                FontWeight = FontWeights.Bold,
                Foreground = UiTheme.InkPrimary,
            });
            txt.Children.Add(new TextBlock
            {
                Text = desc,
                FontSize = 12.2,
                Foreground = UiTheme.InkSecondary,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 3, 0, 0),
            });
            inner.Children.Add(txt);

            var card3D = new Starry3DCard(inner, accentHex)
            {
                Margin = new Thickness(0, 0, 0, 10),
            };
            card3D.MouseLeftButtonUp += (_, _) => miniCard.Poke();
            body.Children.Add(card3D);
        }

        AddStepCard(
            "01",
            "选一位小伙伴，或者点空间任务卡直接开聊",
            "不知道怎么问？首页 4 张空间卡片点一下就能讲懂难题、编科幻冒险故事、排周末计划，完全零门槛！",
            "#38BDF8");

        AddStepCard(
            "02",
            "随时开启实时语音通话",
            "点右上角「语音」就能直接开口交流；通话时点右上角「—」可收起到后台，边语音沟通边处理工作。",
            "#C084FC");

        AddStepCard(
            "03",
            "遇到复杂任务，一键启用「全队协作」",
            "点输入框左下角「工具 → 全队协作」，总管会带领调研员、实施员与验证员分工交付完整结果。",
            "#F59E0B");

        var btnRow = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 10, 0, 0) };
        var callBtn = UiTheme.CreatePillButton("开启语音通话", lagoon: true);
        callBtn.Padding = new Thickness(16, 8, 16, 8);
        callBtn.Click += (_, _) => { TryVoiceRequested = true; Close(); };
        DockPanel.SetDock(callBtn, Dock.Left);

        var startBtn = UiTheme.CreatePillButton("🚀 我会了，开始玩！", primary: true);
        startBtn.Padding = new Thickness(20, 8, 20, 8);
        startBtn.Click += (_, _) => Close();
        DockPanel.SetDock(startBtn, Dock.Right);

        btnRow.Children.Add(callBtn);
        btnRow.Children.Add(startBtn);
        body.Children.Add(btnRow);
    }
}

/// <summary>
/// 旗舰级高清图片查看器：支持 JPG/PNG/WebP/GIF 等全部格式滚轮无级缩放（10%–800%）、
/// 按钮缩放、1:1 原图、适应窗口、鼠标拖拽平移、双击切换放大、90°旋转、复制到剪贴板、全屏与保存。
/// </summary>
public sealed class ImagePreviewDialog : Window
{
    private readonly Action<double> _setZoomApi;

    public void SetZoomForTest(double zoom) => _setZoomApi(zoom);

    public ImagePreviewDialog(Window owner, string fileName, string sizeLabel, BitmapSource image, byte[]? rawBytes = null)
    {
        Title = fileName;
        Owner = owner;
        double workW = SystemParameters.WorkArea.Width;
        double workH = SystemParameters.WorkArea.Height;
        Width = Math.Clamp(Math.Max(image.PixelWidth + 120, 760), 760, Math.Min(1160, workW - 60));
        Height = Math.Clamp(Math.Max(image.PixelHeight + 170, 560), 560, Math.Min(840, workH - 60));
        MinWidth = 640;
        MinHeight = 460;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = UiTheme.BrushHex("#08090C");
        FontFamily = UiTheme.BodyFont;

        double zoom = 1.0;
        double fitZoom = 1.0;
        int rotateDeg = 0;
        bool userZoomed = false;
        bool isFullscreen = false;
        Rect savedBounds = Rect.Empty;
        WindowState savedState = WindowState.Normal;
        WindowStyle savedStyle = WindowStyle.SingleBorderWindow;

        var scaleTf = new ScaleTransform(1.0, 1.0);
        var rotateTf = new RotateTransform(0.0);
        var tfGroup = new TransformGroup();
        tfGroup.Children.Add(scaleTf);
        tfGroup.Children.Add(rotateTf);

        var root = new DockPanel();
        var rootSurface = new Border
        {
            Background = UiTheme.BrushHex("#08090C"),
            Padding = new Thickness(14, 10, 14, 12),
            Child = root,
        };

        // 1. 顶部一体化工具栏
        var head = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 0, 0, 10) };

        var titleStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        titleStack.Children.Add(new TextBlock
        {
            Text = fileName,
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Foreground = UiTheme.InkPrimary,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 300,
        });
        titleStack.Children.Add(new TextBlock
        {
            Text = $"{image.PixelWidth} × {image.PixelHeight}" + (string.IsNullOrEmpty(sizeLabel) ? "" : $" · {sizeLabel}"),
            FontSize = 11.2,
            Foreground = UiTheme.InkMuted,
        });
        DockPanel.SetDock(titleStack, Dock.Left);
        head.Children.Add(titleStack);

        var rightBar = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

        Button MakeToolBtn(string text, string tip, bool quiet = true, bool lagoon = false)
        {
            var b = UiTheme.CreatePillButton(text, lagoon: lagoon, quiet: quiet);
            b.FontSize = 11.6;
            b.Padding = new Thickness(9, 4, 9, 4);
            b.Margin = new Thickness(0, 0, 4, 0);
            b.ToolTip = tip;
            return b;
        }

        var zoomLabel = new TextBlock
        {
            Text = "100%",
            FontFamily = UiTheme.MonoFont,
            FontSize = 11.5,
            Foreground = UiTheme.InkPrimary,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            MinWidth = 44,
            TextAlignment = TextAlignment.Center,
        };
        var zoomPill = new Border
        {
            Background = UiTheme.BrushHex("#131620"),
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(4, 2, 4, 2),
            Margin = new Thickness(0, 0, 8, 0),
        };
        var zoomStrip = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var zoomOutBtn = MakeToolBtn("－", "缩小（滚轮向下或按 - 键）");
        zoomOutBtn.Padding = new Thickness(8, 2.5, 8, 2.5);
        zoomOutBtn.Margin = new Thickness(0);
        var zoomInBtn = MakeToolBtn("＋", "放大（滚轮向上或按 + 键）");
        zoomInBtn.Padding = new Thickness(8, 2.5, 8, 2.5);
        zoomInBtn.Margin = new Thickness(0);
        zoomStrip.Children.Add(zoomOutBtn);
        zoomStrip.Children.Add(zoomLabel);
        zoomStrip.Children.Add(zoomInBtn);
        zoomPill.Child = zoomStrip;
        rightBar.Children.Add(zoomPill);

        var fitBtn = MakeToolBtn("适应", "自适应铺满窗口（快捷键 0）");
        var actualBtn = MakeToolBtn("1:1", "查看 100% 原始像素（快捷键 1）");
        var rotateBtn = MakeToolBtn("↻ 旋转", "顺时针旋转 90°（快捷键 R）");
        var copyBtn = MakeToolBtn("复制", "复制当前图片到剪贴板");
        var fsBtn = MakeToolBtn("全屏", "全屏查看（快捷键 F11）");

        rightBar.Children.Add(fitBtn);
        rightBar.Children.Add(actualBtn);
        rightBar.Children.Add(rotateBtn);
        rightBar.Children.Add(copyBtn);

        if (rawBytes != null && rawBytes.Length > 0)
        {
            var saveBtn = MakeToolBtn("保存图片", "将原图保存到本地磁盘", quiet: false, lagoon: true);
            saveBtn.Click += (_, _) =>
            {
                var dlg = new Microsoft.Win32.SaveFileDialog
                {
                    FileName = fileName,
                    Filter = "图片文件 (*.png;*.jpg;*.jpeg;*.webp;*.gif)|*.png;*.jpg;*.jpeg;*.webp;*.gif|所有文件 (*.*)|*.*",
                };
                if (dlg.ShowDialog(this) == true)
                {
                    System.IO.File.WriteAllBytes(dlg.FileName, rawBytes);
                }
            };
            rightBar.Children.Add(saveBtn);
        }

        rightBar.Children.Add(fsBtn);

        var closeBtn = MakeToolBtn("关闭", "关闭预览（Esc）");
        closeBtn.Margin = new Thickness(0);
        closeBtn.Click += (_, _) => Close();
        rightBar.Children.Add(closeBtn);

        DockPanel.SetDock(rightBar, Dock.Right);
        head.Children.Add(rightBar);
        DockPanel.SetDock(head, Dock.Top);
        root.Children.Add(head);

        // 2. 底部轻提示条
        var footHint = new TextBlock
        {
            Text = "滚轮自由缩放（10%–800%） · 放大后按住左键拖拽平移 · 双击切换适应/高清放大 · F11 全屏 · Esc 关闭",
            FontSize = 11,
            Foreground = UiTheme.InkMuted,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 7, 0, 0),
        };
        DockPanel.SetDock(footHint, Dock.Bottom);
        root.Children.Add(footHint);

        // 3. 高清缩放拖拽画布
        var imgEl = new Image
        {
            Source = image,
            Width = Math.Max(1, image.PixelWidth),
            Height = Math.Max(1, image.PixelHeight),
            Stretch = Stretch.Fill,
            LayoutTransform = tfGroup,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        RenderOptions.SetBitmapScalingMode(imgEl, BitmapScalingMode.HighQuality);

        var canvasHost = new Grid
        {
            Background = Brushes.Transparent,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        canvasHost.Children.Add(imgEl);

        var scroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Background = Brushes.Transparent,
            CanContentScroll = false,
            Content = canvasHost,
            Cursor = Cursors.Hand,
        };
        scroll.Resources[SystemParameters.VerticalScrollBarWidthKey] = 7.0;
        scroll.Resources[SystemParameters.HorizontalScrollBarHeightKey] = 7.0;

        double ComputeFitZoom()
        {
            double vw = Math.Max(120, scroll.ViewportWidth - 20);
            double vh = Math.Max(120, scroll.ViewportHeight - 20);
            bool swapped = (rotateDeg % 180) != 0;
            double iw = swapped ? Math.Max(1, image.PixelHeight) : Math.Max(1, image.PixelWidth);
            double ih = swapped ? Math.Max(1, image.PixelWidth) : Math.Max(1, image.PixelHeight);
            return Math.Clamp(Math.Min(vw / iw, vh / ih), 0.1, 4.0);
        }

        void ApplyZoom(double nextZoom, Point? anchorInViewport = null)
        {
            double clamped = Math.Clamp(nextZoom, 0.10, 8.0);
            double prevZoom = zoom;
            double oldOffX = scroll.HorizontalOffset;
            double oldOffY = scroll.VerticalOffset;

            zoom = clamped;
            scaleTf.ScaleX = zoom;
            scaleTf.ScaleY = zoom;
            zoomLabel.Text = $"{Math.Round(zoom * 100)}%";
            scroll.UpdateLayout();

            if (anchorInViewport.HasValue && prevZoom > 0.001)
            {
                double ratio = zoom / prevZoom;
                double targetX = (oldOffX + anchorInViewport.Value.X) * ratio - anchorInViewport.Value.X;
                double targetY = (oldOffY + anchorInViewport.Value.Y) * ratio - anchorInViewport.Value.Y;
                scroll.ScrollToHorizontalOffset(Math.Max(0, targetX));
                scroll.ScrollToVerticalOffset(Math.Max(0, targetY));
            }
        }

        void FitToWindow()
        {
            fitZoom = ComputeFitZoom();
            userZoomed = false;
            ApplyZoom(fitZoom);
        }

        void ToggleFullscreen()
        {
            if (!isFullscreen)
            {
                savedBounds = new Rect(Left, Top, Width, Height);
                savedState = WindowState;
                savedStyle = WindowStyle;
                WindowStyle = WindowStyle.None;
                WindowState = WindowState.Maximized;
                isFullscreen = true;
                fsBtn.Content = "退出全屏";
            }
            else
            {
                WindowStyle = savedStyle;
                WindowState = savedState;
                if (!savedBounds.IsEmpty && savedState == WindowState.Normal)
                {
                    Left = savedBounds.Left;
                    Top = savedBounds.Top;
                    Width = savedBounds.Width;
                    Height = savedBounds.Height;
                }
                isFullscreen = false;
                fsBtn.Content = "全屏";
            }
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
            {
                if (!userZoomed) FitToWindow();
            });
        }

        _setZoomApi = z =>
        {
            userZoomed = true;
            ApplyZoom(z);
        };

        zoomInBtn.Click += (_, _) => { userZoomed = true; ApplyZoom(zoom * 1.25); };
        zoomOutBtn.Click += (_, _) => { userZoomed = true; ApplyZoom(zoom / 1.25); };
        fitBtn.Click += (_, _) => FitToWindow();
        actualBtn.Click += (_, _) => { userZoomed = true; ApplyZoom(1.0); };
        rotateBtn.Click += (_, _) =>
        {
            rotateDeg = (rotateDeg + 90) % 360;
            rotateTf.Angle = rotateDeg;
            if (!userZoomed) FitToWindow();
        };
        copyBtn.Click += (_, _) =>
        {
            try
            {
                Clipboard.SetImage(image);
                copyBtn.Content = "✓ 已复制";
                var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1400) };
                t.Tick += (_, _) => { t.Stop(); copyBtn.Content = "复制"; };
                t.Start();
            }
            catch { }
        };
        fsBtn.Click += (_, _) => ToggleFullscreen();

        // 滚轮以鼠标所在点为中心平滑缩放
        scroll.PreviewMouseWheel += (_, e) =>
        {
            e.Handled = true;
            userZoomed = true;
            double factor = e.Delta > 0 ? 1.18 : (1.0 / 1.18);
            ApplyZoom(zoom * factor, e.GetPosition(scroll));
        };

        // 左键拖拽平移 + 双击切换适应/高清放大
        bool dragging = false;
        Point dragStart = default;
        double startOffX = 0, startOffY = 0;
        scroll.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount >= 2)
            {
                e.Handled = true;
                double curFit = ComputeFitZoom();
                if (Math.Abs(zoom - curFit) < 0.08)
                {
                    userZoomed = true;
                    ApplyZoom(Math.Max(1.0, curFit * 1.85), e.GetPosition(scroll));
                }
                else
                {
                    FitToWindow();
                }
                return;
            }
            if (e.OriginalSource is Thumb) return;
            dragging = true;
            dragStart = e.GetPosition(scroll);
            startOffX = scroll.HorizontalOffset;
            startOffY = scroll.VerticalOffset;
            scroll.CaptureMouse();
            scroll.Cursor = Cursors.ScrollAll;
        };
        scroll.PreviewMouseMove += (_, e) =>
        {
            if (!dragging) return;
            var cur = e.GetPosition(scroll);
            scroll.ScrollToHorizontalOffset(Math.Max(0, startOffX - (cur.X - dragStart.X)));
            scroll.ScrollToVerticalOffset(Math.Max(0, startOffY - (cur.Y - dragStart.Y)));
        };
        void EndDrag()
        {
            if (!dragging) return;
            dragging = false;
            if (scroll.IsMouseCaptured) scroll.ReleaseMouseCapture();
            scroll.Cursor = Cursors.Hand;
        }
        scroll.PreviewMouseLeftButtonUp += (_, _) => EndDrag();
        scroll.LostMouseCapture += (_, _) => EndDrag();

        scroll.SizeChanged += (_, _) =>
        {
            if (!userZoomed && scroll.ViewportWidth > 60 && scroll.ViewportHeight > 60)
            {
                FitToWindow();
            }
        };
        Loaded += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.Loaded, FitToWindow);

        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                if (isFullscreen) ToggleFullscreen();
                else Close();
            }
            else if (e.Key is Key.OemPlus or Key.Add) { userZoomed = true; ApplyZoom(zoom * 1.25); }
            else if (e.Key is Key.OemMinus or Key.Subtract) { userZoomed = true; ApplyZoom(zoom / 1.25); }
            else if (e.Key is Key.D0 or Key.NumPad0) FitToWindow();
            else if (e.Key is Key.D1 or Key.NumPad1) { userZoomed = true; ApplyZoom(1.0); }
            else if (e.Key == Key.R)
            {
                rotateDeg = (rotateDeg + 90) % 360;
                rotateTf.Angle = rotateDeg;
                if (!userZoomed) FitToWindow();
            }
            else if (e.Key == Key.F11) ToggleFullscreen();
        };

        var imgFrame = new Border
        {
            Background = UiTheme.BrushHex("#0C0E14"),
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            ClipToBounds = true,
            Child = scroll,
        };
        root.Children.Add(imgFrame);
        Content = rootSurface;
    }
}

/// <summary>
/// 旗舰级内置视频播放器：支持画面无级滚轮/按钮放大缩放与拖拽平移、可点击/拖拽实时预览进度条、
/// 播放/暂停、快进快退 5 秒、倍速切换（0.5x–2.0x）、音量静音控制、全屏与另存为。
/// </summary>
public sealed class VideoPreviewDialog : Window
{
    public VideoPreviewDialog(Window owner, string fileName, string sizeLabel, string videoPath)
    {
        Title = fileName;
        Owner = owner;
        double workW = SystemParameters.WorkArea.Width;
        double workH = SystemParameters.WorkArea.Height;
        Width = Math.Min(1040, workW - 80);
        Height = Math.Min(720, workH - 80);
        MinWidth = 680;
        MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = UiTheme.BrushHex("#08090C");
        FontFamily = UiTheme.BodyFont;

        double zoom = 1.0;
        bool userZoomed = false;
        bool isPlaying = false;
        bool isMuted = false;
        bool isDraggingSeek = false;
        bool isFullscreen = false;
        double totalSeconds = 0;
        double savedVolume = 0.85;
        double[] speeds = { 0.5, 1.0, 1.25, 1.5, 2.0 };
        int speedIdx = 1;
        int natW = 1280, natH = 720;
        Rect savedBounds = Rect.Empty;
        WindowState savedState = WindowState.Normal;
        WindowStyle savedStyle = WindowStyle.SingleBorderWindow;

        var scaleTf = new ScaleTransform(1.0, 1.0);
        var root = new DockPanel();
        var rootSurface = new Border
        {
            Background = UiTheme.BrushHex("#08090C"),
            Padding = new Thickness(14, 10, 14, 12),
            Child = root,
        };

        Button MakeCtrlBtn(string text, string tip, bool quiet = true, bool lagoon = false, bool primary = false)
        {
            var b = UiTheme.CreatePillButton(text, primary: primary, lagoon: lagoon, quiet: quiet);
            b.FontSize = 11.4;
            b.Padding = new Thickness(9, 4, 9, 4);
            b.Margin = new Thickness(0, 0, 4, 0);
            b.ToolTip = tip;
            return b;
        }

        // 1. 顶部工具栏（含视频画面缩放控制！）
        var head = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 0, 0, 10) };
        var metaText = new TextBlock
        {
            Text = string.IsNullOrEmpty(sizeLabel) ? "正在载入视频…" : sizeLabel,
            FontSize = 11.2,
            Foreground = UiTheme.InkMuted,
        };
        var titleStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        titleStack.Children.Add(new TextBlock
        {
            Text = $"🎬 {fileName}",
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Foreground = UiTheme.InkPrimary,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 340,
        });
        titleStack.Children.Add(metaText);
        DockPanel.SetDock(titleStack, Dock.Left);
        head.Children.Add(titleStack);

        var rightBar = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var zoomLabel = new TextBlock
        {
            Text = "适应",
            FontFamily = UiTheme.MonoFont,
            FontSize = 11.2,
            Foreground = UiTheme.InkPrimary,
            VerticalAlignment = VerticalAlignment.Center,
            MinWidth = 42,
            TextAlignment = TextAlignment.Center,
        };
        var zoomPill = new Border
        {
            Background = UiTheme.BrushHex("#131620"),
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(4, 2, 4, 2),
            Margin = new Thickness(0, 0, 6, 0),
        };
        var zoomStrip = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var zoomOutBtn = MakeCtrlBtn("－", "缩小画面（滚轮向下）");
        zoomOutBtn.Padding = new Thickness(8, 2.5, 8, 2.5);
        zoomOutBtn.Margin = new Thickness(0);
        var zoomInBtn = MakeCtrlBtn("＋", "放大画面（滚轮向上，放大后可拖拽平移）");
        zoomInBtn.Padding = new Thickness(8, 2.5, 8, 2.5);
        zoomInBtn.Margin = new Thickness(0);
        zoomStrip.Children.Add(zoomOutBtn);
        zoomStrip.Children.Add(zoomLabel);
        zoomStrip.Children.Add(zoomInBtn);
        zoomPill.Child = zoomStrip;
        rightBar.Children.Add(zoomPill);

        var fitBtn = MakeCtrlBtn("适应", "画面自适应窗口（快捷键 0）");
        var actualBtn = MakeCtrlBtn("1:1", "查看 100% 原始分辨率（快捷键 1）");
        var saveBtn = MakeCtrlBtn("保存视频", "另存视频到本地", quiet: false, lagoon: true);
        var fsBtn = MakeCtrlBtn("全屏", "全屏播放（快捷键 F11）");
        var closeBtn = MakeCtrlBtn("关闭", "关闭播放器（Esc）");
        closeBtn.Margin = new Thickness(0);

        rightBar.Children.Add(fitBtn);
        rightBar.Children.Add(actualBtn);
        rightBar.Children.Add(saveBtn);
        rightBar.Children.Add(fsBtn);
        rightBar.Children.Add(closeBtn);
        DockPanel.SetDock(rightBar, Dock.Right);
        head.Children.Add(rightBar);
        DockPanel.SetDock(head, Dock.Top);
        root.Children.Add(head);

        // 2. 底部专业播放与进度条控制栏
        var ctrlCard = new Border
        {
            Background = UiTheme.BrushHex("#10131C"),
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(14, 10, 14, 10),
            Margin = new Thickness(0, 10, 0, 0),
        };
        var ctrlStack = new StackPanel();

        // 进度条行：当前时间 | 可点击/拖拽进度条 | 总时长
        var seekRow = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var curTimeTb = new TextBlock
        {
            Text = "00:00",
            FontFamily = UiTheme.MonoFont,
            FontSize = 11.4,
            Foreground = UiTheme.InkPrimary,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 10, 0),
            MinWidth = 44,
        };
        var totalTimeTb = new TextBlock
        {
            Text = "00:00",
            FontFamily = UiTheme.MonoFont,
            FontSize = 11.4,
            Foreground = UiTheme.InkMuted,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0, 0, 0),
            MinWidth = 44,
            TextAlignment = TextAlignment.Right,
        };
        var seekSlider = new Slider
        {
            Minimum = 0,
            Maximum = 100,
            Value = 0,
            IsMoveToPointEnabled = true,
            VerticalAlignment = VerticalAlignment.Center,
            Cursor = Cursors.Hand,
            ToolTip = "点击或拖动滑块精准调整播放进度",
        };
        DockPanel.SetDock(curTimeTb, Dock.Left);
        DockPanel.SetDock(totalTimeTb, Dock.Right);
        seekRow.Children.Add(curTimeTb);
        seekRow.Children.Add(totalTimeTb);
        seekRow.Children.Add(seekSlider);
        ctrlStack.Children.Add(seekRow);

        // 播放按钮行：快退/播放/快进 | 倍速 | 音量
        var btnRow = new DockPanel { LastChildFill = false };
        var leftCtrls = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var backBtn = MakeCtrlBtn("⏮ -5s", "快退 5 秒（←）");
        var playBtn = MakeCtrlBtn("▶ 播放", "播放 / 暂停（空格键）", quiet: false, primary: true);
        playBtn.Padding = new Thickness(14, 4.5, 14, 4.5);
        var fwdBtn = MakeCtrlBtn("+5s ⏭", "快进 5 秒（→）");
        var speedBtn = MakeCtrlBtn("1.0x", "点击切换播放倍速（0.5x / 1.0x / 1.25x / 1.5x / 2.0x）");
        leftCtrls.Children.Add(backBtn);
        leftCtrls.Children.Add(playBtn);
        leftCtrls.Children.Add(fwdBtn);
        leftCtrls.Children.Add(speedBtn);
        DockPanel.SetDock(leftCtrls, Dock.Left);
        btnRow.Children.Add(leftCtrls);

        var volRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var muteBtn = MakeCtrlBtn("🔊", "静音 / 取消静音（M）");
        muteBtn.Padding = new Thickness(8, 3.5, 8, 3.5);
        var volSlider = new Slider
        {
            Minimum = 0,
            Maximum = 1,
            Value = savedVolume,
            Width = 96,
            IsMoveToPointEnabled = true,
            VerticalAlignment = VerticalAlignment.Center,
            Cursor = Cursors.Hand,
            ToolTip = "调节音量",
        };
        volRow.Children.Add(muteBtn);
        volRow.Children.Add(volSlider);
        DockPanel.SetDock(volRow, Dock.Right);
        btnRow.Children.Add(volRow);

        ctrlStack.Children.Add(btnRow);
        ctrlCard.Child = ctrlStack;
        DockPanel.SetDock(ctrlCard, Dock.Bottom);
        root.Children.Add(ctrlCard);

        // 3. 中央可缩放可拖拽视频画布
        var media = new MediaElement
        {
            LoadedBehavior = MediaState.Manual,
            UnloadedBehavior = MediaState.Manual,
            ScrubbingEnabled = true,
            Stretch = Stretch.Uniform,
            Volume = savedVolume,
            LayoutTransform = scaleTf,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var mediaHost = new Grid
        {
            Background = Brushes.Transparent,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        mediaHost.Children.Add(media);

        var statusOverlay = new TextBlock
        {
            Text = "",
            FontSize = 13,
            Foreground = UiTheme.DangerText,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(24),
            Visibility = Visibility.Collapsed,
        };

        var scroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Background = Brushes.Transparent,
            CanContentScroll = false,
            Content = mediaHost,
            Cursor = Cursors.Hand,
        };
        scroll.Resources[SystemParameters.VerticalScrollBarWidthKey] = 7.0;
        scroll.Resources[SystemParameters.HorizontalScrollBarHeightKey] = 7.0;

        var vpHost = new Grid();
        vpHost.Children.Add(scroll);
        vpHost.Children.Add(statusOverlay);

        var videoFrame = new Border
        {
            Background = UiTheme.BrushHex("#06070B"),
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            ClipToBounds = true,
            Child = vpHost,
        };
        root.Children.Add(videoFrame);
        Content = rootSurface;

        static string FmtTime(TimeSpan ts)
        {
            if (ts < TimeSpan.Zero) ts = TimeSpan.Zero;
            return ts.TotalHours >= 1
                ? $"{(int)ts.TotalHours:D2}:{ts.Minutes:D2}:{ts.Seconds:D2}"
                : $"{ts.Minutes:D2}:{ts.Seconds:D2}";
        }

        void ApplyVideoZoom(double nextZoom, bool fitMode = false)
        {
            double vw = Math.Max(200, scroll.ViewportWidth - 16);
            double vh = Math.Max(160, scroll.ViewportHeight - 16);
            double baseFit = Math.Min(vw / Math.Max(1, natW), vh / Math.Max(1, natH));
            if (fitMode)
            {
                userZoomed = false;
                zoom = Math.Clamp(baseFit, 0.1, 4.0);
                zoomLabel.Text = "适应";
            }
            else
            {
                userZoomed = true;
                zoom = Math.Clamp(nextZoom, 0.25, 4.0);
                zoomLabel.Text = $"{Math.Round(zoom * 100)}%";
            }
            media.Width = Math.Max(160, natW);
            media.Height = Math.Max(90, natH);
            scaleTf.ScaleX = zoom;
            scaleTf.ScaleY = zoom;
        }

        void TogglePlay()
        {
            if (totalSeconds > 0 && media.Position.TotalSeconds >= totalSeconds - 0.15)
            {
                media.Position = TimeSpan.Zero;
            }
            if (isPlaying)
            {
                media.Pause();
                isPlaying = false;
                playBtn.Content = "▶ 播放";
            }
            else
            {
                media.Play();
                isPlaying = true;
                playBtn.Content = "⏸ 暂停";
            }
        }

        void SeekTo(double seconds)
        {
            if (totalSeconds <= 0) return;
            double clamped = Math.Clamp(seconds, 0, totalSeconds);
            media.Position = TimeSpan.FromSeconds(clamped);
            seekSlider.Value = clamped;
            curTimeTb.Text = FmtTime(TimeSpan.FromSeconds(clamped));
        }

        void ToggleFullscreen()
        {
            if (!isFullscreen)
            {
                savedBounds = new Rect(Left, Top, Width, Height);
                savedState = WindowState;
                savedStyle = WindowStyle;
                WindowStyle = WindowStyle.None;
                WindowState = WindowState.Maximized;
                isFullscreen = true;
                fsBtn.Content = "退出全屏";
            }
            else
            {
                WindowStyle = savedStyle;
                WindowState = savedState;
                if (!savedBounds.IsEmpty && savedState == WindowState.Normal)
                {
                    Left = savedBounds.Left;
                    Top = savedBounds.Top;
                    Width = savedBounds.Width;
                    Height = savedBounds.Height;
                }
                isFullscreen = false;
                fsBtn.Content = "全屏";
            }
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
            {
                if (!userZoomed) ApplyVideoZoom(1.0, fitMode: true);
            });
        }

        var tickTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        tickTimer.Tick += (_, _) =>
        {
            if (isDraggingSeek || totalSeconds <= 0) return;
            double pos = media.Position.TotalSeconds;
            if (!double.IsNaN(pos) && !double.IsInfinity(pos))
            {
                seekSlider.Value = Math.Clamp(pos, 0, totalSeconds);
                curTimeTb.Text = FmtTime(TimeSpan.FromSeconds(seekSlider.Value));
            }
        };

        media.MediaOpened += (_, _) =>
        {
            if (media.NaturalVideoWidth > 0 && media.NaturalVideoHeight > 0)
            {
                natW = media.NaturalVideoWidth;
                natH = media.NaturalVideoHeight;
            }
            if (media.NaturalDuration.HasTimeSpan)
            {
                totalSeconds = Math.Max(0.1, media.NaturalDuration.TimeSpan.TotalSeconds);
                seekSlider.Maximum = totalSeconds;
                totalTimeTb.Text = FmtTime(media.NaturalDuration.TimeSpan);
            }
            metaText.Text = $"{natW} × {natH}" + (totalSeconds > 0 ? $" · 时长 {FmtTime(TimeSpan.FromSeconds(totalSeconds))}" : "")
                + (string.IsNullOrEmpty(sizeLabel) ? "" : $" · {sizeLabel}");
            ApplyVideoZoom(1.0, fitMode: true);
            tickTimer.Start();
        };
        media.MediaEnded += (_, _) =>
        {
            isPlaying = false;
            playBtn.Content = "▶ 重播";
        };
        media.MediaFailed += (_, e) =>
        {
            statusOverlay.Text = $"无法解码该视频格式：{e.ErrorException?.Message ?? "请尝试用系统播放器打开"}";
            statusOverlay.Visibility = Visibility.Visible;
        };

        // 精准支持「点击进度条任意位置秒跳」与「按住滑块拖动实时预览」
        seekSlider.AddHandler(Thumb.DragStartedEvent, new DragStartedEventHandler((_, _) => isDraggingSeek = true));
        seekSlider.AddHandler(Thumb.DragDeltaEvent, new DragDeltaEventHandler((_, _) =>
        {
            if (totalSeconds > 0)
            {
                curTimeTb.Text = FmtTime(TimeSpan.FromSeconds(seekSlider.Value));
                media.Position = TimeSpan.FromSeconds(seekSlider.Value);
            }
        }));
        seekSlider.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler((_, _) =>
        {
            isDraggingSeek = false;
            SeekTo(seekSlider.Value);
        }));
        seekSlider.PreviewMouseLeftButtonDown += (_, _) => isDraggingSeek = true;
        seekSlider.PreviewMouseLeftButtonUp += (_, _) =>
        {
            isDraggingSeek = false;
            SeekTo(seekSlider.Value);
        };

        playBtn.Click += (_, _) => TogglePlay();
        backBtn.Click += (_, _) => SeekTo(media.Position.TotalSeconds - 5);
        fwdBtn.Click += (_, _) => SeekTo(media.Position.TotalSeconds + 5);
        speedBtn.Click += (_, _) =>
        {
            speedIdx = (speedIdx + 1) % speeds.Length;
            media.SpeedRatio = speeds[speedIdx];
            speedBtn.Content = $"{speeds[speedIdx]:0.##}x";
        };
        muteBtn.Click += (_, _) =>
        {
            isMuted = !isMuted;
            media.IsMuted = isMuted;
            muteBtn.Content = isMuted ? "🔇" : "🔊";
        };
        volSlider.ValueChanged += (_, _) =>
        {
            savedVolume = volSlider.Value;
            media.Volume = savedVolume;
            if (savedVolume > 0.01 && isMuted)
            {
                isMuted = false;
                media.IsMuted = false;
                muteBtn.Content = "🔊";
            }
        };

        zoomInBtn.Click += (_, _) => ApplyVideoZoom(zoom * 1.25);
        zoomOutBtn.Click += (_, _) => ApplyVideoZoom(zoom / 1.25);
        fitBtn.Click += (_, _) => ApplyVideoZoom(1.0, fitMode: true);
        actualBtn.Click += (_, _) => ApplyVideoZoom(1.0, fitMode: false);
        fsBtn.Click += (_, _) => ToggleFullscreen();
        closeBtn.Click += (_, _) => Close();
        saveBtn.Click += (_, _) =>
        {
            if (!System.IO.File.Exists(videoPath)) return;
            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                FileName = fileName,
                Filter = "视频文件 (*.mp4;*.mov;*.webm;*.mkv;*.avi;*.wmv)|*.mp4;*.mov;*.webm;*.mkv;*.avi;*.wmv;*.m4v|所有文件 (*.*)|*.*",
            };
            if (dlg.ShowDialog(this) == true)
            {
                System.IO.File.Copy(videoPath, dlg.FileName, overwrite: true);
            }
        };

        // 滚轮缩放视频画面 + 拖拽平移 + 单击暂停/播放 + 双击全屏
        scroll.PreviewMouseWheel += (_, e) =>
        {
            e.Handled = true;
            double factor = e.Delta > 0 ? 1.15 : (1.0 / 1.15);
            ApplyVideoZoom(zoom * factor);
        };
        bool dragging = false;
        bool moved = false;
        Point dragStart = default;
        double startOffX = 0, startOffY = 0;
        scroll.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount >= 2)
            {
                e.Handled = true;
                ToggleFullscreen();
                return;
            }
            if (e.OriginalSource is Thumb) return;
            dragging = true;
            moved = false;
            dragStart = e.GetPosition(scroll);
            startOffX = scroll.HorizontalOffset;
            startOffY = scroll.VerticalOffset;
            scroll.CaptureMouse();
        };
        scroll.PreviewMouseMove += (_, e) =>
        {
            if (!dragging) return;
            var cur = e.GetPosition(scroll);
            if (Math.Abs(cur.X - dragStart.X) > 4 || Math.Abs(cur.Y - dragStart.Y) > 4) moved = true;
            if (moved)
            {
                scroll.Cursor = Cursors.ScrollAll;
                scroll.ScrollToHorizontalOffset(Math.Max(0, startOffX - (cur.X - dragStart.X)));
                scroll.ScrollToVerticalOffset(Math.Max(0, startOffY - (cur.Y - dragStart.Y)));
            }
        };
        void EndVideoDrag()
        {
            if (!dragging) return;
            bool wasClick = !moved;
            dragging = false;
            if (scroll.IsMouseCaptured) scroll.ReleaseMouseCapture();
            scroll.Cursor = Cursors.Hand;
            if (wasClick) TogglePlay();
        }
        scroll.PreviewMouseLeftButtonUp += (_, _) => EndVideoDrag();
        scroll.LostMouseCapture += (_, _) => { dragging = false; scroll.Cursor = Cursors.Hand; };

        scroll.SizeChanged += (_, _) =>
        {
            if (!userZoomed && scroll.ViewportWidth > 80 && scroll.ViewportHeight > 80)
                ApplyVideoZoom(1.0, fitMode: true);
        };

        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                if (isFullscreen) ToggleFullscreen();
                else Close();
            }
            else if (e.Key == Key.Space) { e.Handled = true; TogglePlay(); }
            else if (e.Key == Key.Left) { e.Handled = true; SeekTo(media.Position.TotalSeconds - 5); }
            else if (e.Key == Key.Right) { e.Handled = true; SeekTo(media.Position.TotalSeconds + 5); }
            else if (e.Key is Key.OemPlus or Key.Add) ApplyVideoZoom(zoom * 1.25);
            else if (e.Key is Key.OemMinus or Key.Subtract) ApplyVideoZoom(zoom / 1.25);
            else if (e.Key is Key.D0 or Key.NumPad0) ApplyVideoZoom(1.0, fitMode: true);
            else if (e.Key is Key.D1 or Key.NumPad1) ApplyVideoZoom(1.0, fitMode: false);
            else if (e.Key == Key.M) muteBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            else if (e.Key == Key.F11) ToggleFullscreen();
        };

        Loaded += (_, _) =>
        {
            if (System.IO.File.Exists(videoPath))
            {
                media.Source = new Uri(videoPath, UriKind.Absolute);
                media.Play();
                isPlaying = true;
                playBtn.Content = "⏸ 暂停";
            }
            else
            {
                statusOverlay.Text = "视频文件不存在或已被移除。";
                statusOverlay.Visibility = Visibility.Visible;
            }
        };
        Closed += (_, _) =>
        {
            tickTimer.Stop();
            try { media.Stop(); media.Close(); } catch { }
        };
    }
}

public sealed class MemoryBookDialog : Window
{
    private readonly EngineClient _engine;
    private readonly string _room;
    private readonly string _session;
    private readonly ComboBox _catCombo;
    private readonly TextBox _inputBox;
    private readonly TextBlock _statusText;
    private readonly StackPanel _listPanel;
    private readonly Button _longTabBtn;
    private readonly Button _shortTabBtn;
    private string _activeScope = "long_term"; // "long_term" | "short_term"
    private JsonArray _longItems = new();
    private JsonArray _shortItems = new();
    private static readonly string[] Categories = { "称呼与身份", "喜好与习惯", "正在做的事", "工作偏好与规则", "通话要点", "其他" };

    public MemoryBookDialog(EngineClient engine, string room = "", string session = "main")
    {
        _engine = engine;
        _room = room ?? "";
        _session = string.IsNullOrWhiteSpace(session) ? "main" : session;
        Title = "长短期记忆本";
        Width = 640;
        Height = 548;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        FontFamily = UiTheme.BodyFont;
        KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) Close(); };

        var outerFrame = new Border
        {
            Background = UiTheme.WarmPaper,
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1.2),
            CornerRadius = new CornerRadius(20),
            Margin = new Thickness(10),
            Effect = new DropShadowEffect { BlurRadius = 28, ShadowDepth = 6, Opacity = 0.28, Color = Colors.Black },
        };

        var root = new DockPanel { Margin = new Thickness(22, 18, 22, 18) };

        // Header
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 12), Background = Brushes.Transparent };
        head.MouseLeftButtonDown += (_, e) => { if (e.ButtonState == System.Windows.Input.MouseButtonState.Pressed) DragMove(); };

        var closeBtn = UiTheme.CreatePillButton("完成", quiet: false);
        closeBtn.Padding = new Thickness(14, 5, 14, 5);
        closeBtn.VerticalAlignment = VerticalAlignment.Top;
        closeBtn.Margin = new Thickness(12, 0, 0, 0);
        closeBtn.Click += (_, _) => Close();
        DockPanel.SetDock(closeBtn, Dock.Right);
        head.Children.Add(closeBtn);

        var titleStack = new StackPanel();
        titleStack.Children.Add(UiTheme.CreateIconText("layers", "长短期记忆本", UiTheme.InkPrimary, UiTheme.InkPrimary, 17, 18, FontWeights.Bold));
        titleStack.Children.Add(new TextBlock
        {
            Text = "每轮对话后自动提炼你的偏好、习惯、项目背景写入长期记忆，并自动记录当前会话的短期工作目标与约束（无需手动逐条填写）",
            FontSize = 11.6,
            Foreground = UiTheme.InkSecondary,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 0),
        });
        head.Children.Add(titleStack);
        DockPanel.SetDock(head, Dock.Top);
        root.Children.Add(head);

        // Long-term vs Short-term segmented tab switch
        var scopeBar = new Border
        {
            Background = UiTheme.CardSoft,
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(3),
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 0, 0, 10),
        };
        var scopeTabs = new StackPanel { Orientation = Orientation.Horizontal };
        _longTabBtn = UiTheme.CreatePillButton("长期记忆（跨会话）", primary: true);
        _longTabBtn.FontSize = 11.8;
        _longTabBtn.Padding = new Thickness(12, 4.5, 12, 4.5);
        _longTabBtn.Margin = new Thickness(0, 0, 4, 0);
        _shortTabBtn = UiTheme.CreatePillButton("当前会话短期记忆", quiet: true);
        _shortTabBtn.FontSize = 11.8;
        _shortTabBtn.Padding = new Thickness(12, 4.5, 12, 4.5);
        _longTabBtn.Click += (_, _) => { _activeScope = "long_term"; SyncTabsAndRender(); };
        _shortTabBtn.Click += (_, _) => { _activeScope = "short_term"; SyncTabsAndRender(); };
        scopeTabs.Children.Add(_longTabBtn);
        scopeTabs.Children.Add(_shortTabBtn);
        scopeBar.Child = scopeTabs;
        DockPanel.SetDock(scopeBar, Dock.Top);
        root.Children.Add(scopeBar);

        // Quick Add Composer Card
        var addCard = new Border
        {
            Background = SpatialGlass.IslandSurface(200, 178),
            BorderBrush = SpatialGlass.GlassRimBrush(62, 18),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(12, 10, 12, 10),
            Margin = new Thickness(0, 0, 0, 12),
        };
        var addStack = new StackPanel();
        var topRow = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        _catCombo = new ComboBox { Width = 132, Margin = new Thickness(0, 0, 8, 0) };
        foreach (string c in Categories) _catCombo.Items.Add(new ComboBoxItem { Content = c, Tag = c });
        _catCombo.SelectedIndex = 0;
        DockPanel.SetDock(_catCombo, Dock.Left);
        topRow.Children.Add(_catCombo);

        var addBtn = UiTheme.CreatePillButton("＋ 手动补充", primary: true);
        addBtn.Padding = new Thickness(14, 5, 14, 5);
        addBtn.Click += async (_, _) => await AddMemoryAsync();
        DockPanel.SetDock(addBtn, Dock.Right);
        topRow.Children.Add(addBtn);

        _inputBox = UiTheme.CreateInputBox();
        _inputBox.ToolTip = "除自动沉淀外，也可随时在此手动补充或置顶重要记忆";
        _inputBox.KeyDown += async (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Enter) { e.Handled = true; await AddMemoryAsync(); }
        };
        topRow.Children.Add(_inputBox);
        addStack.Children.Add(topRow);

        _statusText = new TextBlock
        {
            Text = "系统会在对话中自动提取偏好、工作流规则与正在推进的任务，并支持一键把短期记忆转为永久长期记忆。",
            FontSize = 11.2,
            Foreground = UiTheme.InkMuted,
            TextWrapping = TextWrapping.Wrap,
        };
        addStack.Children.Add(_statusText);
        addCard.Child = addStack;
        DockPanel.SetDock(addCard, Dock.Top);
        root.Children.Add(addCard);

        // Scrollable Memory List
        _listPanel = new StackPanel();
        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = _listPanel,
        };
        root.Children.Add(scroll);
        outerFrame.Child = root;
        Content = outerFrame;

        Loaded += async (_, _) => await LoadMemoriesAsync();
    }

    private void ApplyBundle(JsonObject res)
    {
        _longItems = res["long_term"]?.AsArray() ?? new JsonArray();
        _shortItems = res["short_term"]?.AsArray() ?? new JsonArray();
        if (_longItems.Count == 0 && _shortItems.Count == 0 && res["memories"] is JsonArray allArr)
        {
            foreach (var m in allArr.OfType<JsonObject>())
            {
                string sc = m["scope"]?.GetValue<string>() ?? "long_term";
                if (sc == "short_term") _shortItems.Add(m.DeepClone());
                else _longItems.Add(m.DeepClone());
            }
        }
        SyncTabsAndRender();
    }

    private void SyncTabsAndRender()
    {
        _longTabBtn.Content = $"长期记忆 ({_longItems.Count})";
        _shortTabBtn.Content = $"短期工作记忆 ({_shortItems.Count})";
        void StyleTab(Button btn, bool active)
        {
            btn.Background = active ? UiTheme.PrimaryBtnBg : Brushes.Transparent;
            btn.Foreground = active ? UiTheme.PrimaryBtnFg : UiTheme.InkSecondary;
            btn.BorderBrush = active ? UiTheme.PrimaryBtnBg : Brushes.Transparent;
            btn.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
        }
        StyleTab(_longTabBtn, _activeScope == "long_term");
        StyleTab(_shortTabBtn, _activeScope == "short_term");
        RenderList(_activeScope == "short_term" ? _shortItems : _longItems);
    }

    private async Task LoadMemoriesAsync()
    {
        try
        {
            string qs = string.IsNullOrEmpty(_room)
                ? ""
                : $"?room={Uri.EscapeDataString(_room)}&session={Uri.EscapeDataString(_session)}";
            var res = await _engine.GetAsync("/api/memories" + qs);
            ApplyBundle(res);
        }
        catch (Exception ex)
        {
            _statusText.Text = ex.Message;
            _statusText.Foreground = UiTheme.DangerText;
        }
    }

    private async Task AddMemoryAsync()
    {
        string text = _inputBox.Text.Trim();
        if (string.IsNullOrEmpty(text)) return;
        string cat = (_catCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "喜好与习惯";
        try
        {
            var res = await _engine.PostAsync("/api/memories", new JsonObject
            {
                ["action"] = "add",
                ["category"] = cat,
                ["content"] = text,
                ["source"] = "手动记录",
                ["scope"] = _activeScope,
                ["room"] = _room,
                ["session"] = _session,
            });
            _inputBox.Clear();
            _statusText.Text = _activeScope == "short_term"
                ? "✓ 已记入当前会话短期工作记忆！"
                : "✓ 已记入永久长期记忆，跨所有会话与语音通话均会自动生效！";
            _statusText.Foreground = UiTheme.Lagoon;
            ApplyBundle(res);
        }
        catch (Exception ex)
        {
            _statusText.Text = ex.Message;
            _statusText.Foreground = UiTheme.DangerText;
        }
    }

    private void RenderList(JsonArray items)
    {
        _listPanel.Children.Clear();
        if (items.Count == 0)
        {
            _listPanel.Children.Add(new Border
            {
                Background = SpatialGlass.IslandSurface(150, 130),
                BorderBrush = SpatialGlass.GlassRimBrush(42, 12),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(14),
                Padding = new Thickness(18, 22, 18, 22),
                Child = new TextBlock
                {
                    Text = _activeScope == "short_term"
                        ? "当前会话暂无短期工作记忆。\n随着对话推进，系统会自动提炼本会话的目标、约束与未完成事项。"
                        : "当前暂无长期记忆条目。\n正常聊天时，系统会在每轮回复后自动提炼你的习惯、偏好与项目背景并写入这里。",
                    FontSize = 12.4,
                    Foreground = UiTheme.InkSecondary,
                    TextWrapping = TextWrapping.Wrap,
                    TextAlignment = TextAlignment.Center,
                },
            });
            return;
        }

        foreach (var item in items.OfType<JsonObject>())
        {
            string id = item["id"]?.GetValue<string>() ?? "";
            string cat = item["category"]?.GetValue<string>() ?? "其他";
            string content = item["content"]?.GetValue<string>() ?? "";
            string src = item["source"]?.GetValue<string>() ?? "自动记忆";
            string scope = item["scope"]?.GetValue<string>() ?? "long_term";
            bool pinned = item["pinned"]?.GetValue<bool>() ?? false;

            var card = new Border
            {
                Background = SpatialGlass.IslandSurface((byte)(pinned ? 206 : 178), (byte)(pinned ? 186 : 156)),
                BorderBrush = pinned ? UiTheme.Lagoon : SpatialGlass.GlassRimBrush(52, 14),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(13),
                Padding = new Thickness(13, 10, 13, 10),
                Margin = new Thickness(0, 0, 0, 8),
            };
            var stack = new StackPanel();
            var top = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 0, 0, 6) };
            top.Children.Add(UiTheme.CreateBadge(cat, UiTheme.SpruceSoft, UiTheme.Lagoon));
            if (src == "自动记忆")
            {
                var autoBadge = UiTheme.CreateBadge("自动提炼", UiTheme.EmeraldSoft, UiTheme.Emerald);
                autoBadge.Margin = new Thickness(6, 0, 0, 0);
                top.Children.Add(autoBadge);
            }
            else
            {
                var srcLabel = new TextBlock
                {
                    Text = $"· {src}",
                    FontSize = 11,
                    Foreground = UiTheme.InkMuted,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(7, 0, 0, 0),
                };
                top.Children.Add(srcLabel);
            }

            var delBtn = UiTheme.CreatePillButton("删除", quiet: true);
            delBtn.Padding = new Thickness(7, 2, 7, 2);
            delBtn.FontSize = 11;
            delBtn.ToolTip = "忘掉这条记忆";
            delBtn.Click += async (_, _) =>
            {
                try
                {
                    var res = await _engine.PostAsync("/api/memories", new JsonObject { ["action"] = "delete", ["id"] = id, ["room"] = _room, ["session"] = _session });
                    ApplyBundle(res);
                }
                catch { }
            };
            DockPanel.SetDock(delBtn, Dock.Right);
            top.Children.Add(delBtn);

            if (scope == "short_term")
            {
                var promoteBtn = UiTheme.CreatePillButton("↑ 转为长期", quiet: false, lagoon: true);
                promoteBtn.Padding = new Thickness(8, 2, 8, 2);
                promoteBtn.FontSize = 11;
                promoteBtn.Margin = new Thickness(0, 0, 5, 0);
                promoteBtn.Click += async (_, _) =>
                {
                    try
                    {
                        var res = await _engine.PostAsync("/api/memories", new JsonObject { ["action"] = "promote", ["id"] = id, ["room"] = _room, ["session"] = _session });
                        _statusText.Text = "✓ 已晋升为跨会话永久长期记忆！";
                        _statusText.Foreground = UiTheme.Lagoon;
                        ApplyBundle(res);
                    }
                    catch { }
                };
                DockPanel.SetDock(promoteBtn, Dock.Right);
                top.Children.Add(promoteBtn);
            }

            var pinBtn = UiTheme.CreatePillButton(pinned ? "已置顶" : "置顶", quiet: !pinned, lagoon: pinned);
            pinBtn.Padding = new Thickness(8, 2, 8, 2);
            pinBtn.FontSize = 11;
            pinBtn.Margin = new Thickness(0, 0, 5, 0);
            pinBtn.Click += async (_, _) =>
            {
                try
                {
                    var res = await _engine.PostAsync("/api/memories", new JsonObject { ["action"] = "pin", ["id"] = id, ["room"] = _room, ["session"] = _session });
                    ApplyBundle(res);
                }
                catch { }
            };
            DockPanel.SetDock(pinBtn, Dock.Right);
            top.Children.Add(pinBtn);

            stack.Children.Add(top);
            stack.Children.Add(new TextBlock
            {
                Text = content,
                FontSize = 13.0,
                Foreground = UiTheme.InkPrimary,
                TextWrapping = TextWrapping.Wrap,
            });
            card.Child = stack;
            _listPanel.Children.Add(card);
        }
    }
}
