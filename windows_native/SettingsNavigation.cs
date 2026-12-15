using System.ComponentModel;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace AgyWorkbench;

// One instance per visited page keeps unsaved values, expanded sections and scroll positions.
public sealed partial class UnifiedSettingsDialog
{
    private static readonly (string Key, string Icon, string Name)[] Tabs =
    {
        ("general", "settings", "通用"), ("chat", "message", "对话与工具"),
        ("subscriptions", "key", "订阅与模型"), ("bots", "team", "助手管理"),
        ("subagents", "layers", "子智能体"), ("image_gen", "image", "图片生成"),
        ("workspace", "folder", "工作区与安全"), ("cloud", "monitor", "设备连接"),
    };

    private sealed class Pane
    {
        public readonly DockPanel View = new();
        public readonly ScrollViewer Scroll = new()
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Padding = new Thickness(0, 0, 12, 10), Focusable = false,
        };
        public readonly Dictionary<string, Action> Targets = new();
        public Button? Save;
        public bool Dirty, Busy;

        public Pane() => UiMotion.AttachSmoothScroll(Scroll);

        public void Pin(UIElement footer)
        {
            DockPanel.SetDock(footer, Dock.Bottom);
            View.Children.Add(footer);
        }
    }

    private readonly Dictionary<string, Pane> _panes = new();
    private readonly Dictionary<string, Button> _nav = new();
    private readonly Dictionary<string, TextBlock> _pending = new();
    private readonly DockPanel _layout = new();
    private readonly Border _host = new() { Margin = new Thickness(24, 0, 12, 12) };
    private readonly TextBlock _heading = Label("", 20, true);
    private readonly TextBox _find = UiTheme.CreateInput("");
    private readonly TextBlock _searchHint = Muted("↑ ↓ 选择     Enter 打开");
    private readonly List<Button> _results = new();
    private int _index;
    private string _current = "";
    private readonly Callbacks _cb;
    private readonly string _workspace;
    private bool _closed;
    private string? _requestedCli;

    public UnifiedSettingsDialog(JsonArray roles, JsonArray? apiPresets, string workspacePath,
        Callbacks cb, string initialTab = "general", EngineClient? engine = null)
    {
        _engine = engine;
        _roles = roles;
        _apiPresets = apiPresets ?? new JsonArray();
        _cb = cb;
        _workspace = workspacePath;
        Rect area = SystemParameters.WorkArea;
        StarryDialogChrome.WrapSurface(this, "设置", Math.Min(890, area.Width), _layout, subtle: true);
        SizeToContent = SizeToContent.Manual;
        Height = Math.Min(636, area.Height);
        bool compact = Height < 565;
        bool narrow = Width < 780;
        bool slim = Width < 600;
        var side = new DockPanel { Margin = slim ? new Thickness(6, 10, 6, 6) :
            compact ? new Thickness(10, 11, 10, 8) : new Thickness(12, 18, 12, 14) };
        var rail = new Border
        {
            Width = slim ? 146 : narrow ? 172 : 206, Background = UiTheme.LinenSidebar,
            BorderBrush = UiTheme.LineBorder, BorderThickness = new Thickness(0, 0, 1, 0), Child = side,
        };
        DockPanel.SetDock(rail, Dock.Left);
        _layout.Children.Add(rail);
        var top = new StackPanel();
        DockPanel.SetDock(top, Dock.Top);
        side.Children.Add(top);
        var title = Label("设置", 18, true);
        title.Margin = new Thickness(11, 0, 0, compact ? 10 : 16);
        title.MouseLeftButtonDown += (_, _) => DragMove();
        top.Children.Add(title);

        var field = new Grid { Margin = new Thickness(0, 0, 0, compact ? 8 : 14) };
        _find.MinHeight = compact ? 32 : 35;
        _find.Padding = new Thickness(29, 5, 29, 5);
        _find.ToolTip = "搜索设置    Ctrl+F";
        AutomationProperties.SetName(_find, "搜索设置");
        AutomationProperties.SetAcceleratorKey(_find, "Ctrl+F");
        field.Children.Add(_find);
        var iconSearch = UiTheme.CreateVectorIcon("search", UiTheme.InkSecondary, 13);
        iconSearch.HorizontalAlignment = HorizontalAlignment.Left;
        iconSearch.Margin = new Thickness(10, 0, 0, 0);
        iconSearch.IsHitTestVisible = false;
        field.Children.Add(iconSearch);
        var hint = Muted("搜索设置");
        var shortcut = Muted("Ctrl+F");
        shortcut.FontSize = 11;
        shortcut.Margin = new Thickness(5,0,0,0);
        if (slim) shortcut.Visibility = Visibility.Collapsed;
        var empty = Pair(hint, shortcut);
        empty.Margin = new Thickness(33,0,10,0);
        empty.IsHitTestVisible = false;
        field.Children.Add(empty);
        var clear = UiTheme.CreatePillButton("×", quiet: true);
        clear.Padding = new Thickness(0);
        clear.Width = clear.Height = 24;
        clear.FontSize = 16;
        clear.HorizontalAlignment = HorizontalAlignment.Right;
        clear.Margin = new Thickness(0, 0, 4, 0);
        clear.Visibility = Visibility.Collapsed;
        clear.ToolTip = "清除搜索";
        AutomationProperties.SetName(clear, "清除搜索");
        clear.Click += (_, _) => { _find.Clear(); _find.Focus(); };
        field.Children.Add(clear);
        top.Children.Add(field);

        var links = new StackPanel();
        var navScroll = new ScrollViewer { Content = links, Focusable = false,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        side.Children.Add(navScroll);
        foreach (var (key, _, titleText) in Tabs)
        {
            if (key is "general" or "subscriptions" or "workspace")
            {
                var section = Muted(key switch { "general" => "偏好", "workspace" => "工作区与设备", _ => "助手与模型" });
                section.FontSize = 11.5;
                section.Margin = new Thickness(12, key == "general" ? 0 : compact ? 7 : 18, 0, compact ? 3 : 6);
                links.Children.Add(section);
            }
            var button = UiTheme.RowButton(titleText);
            button.Padding = new Thickness(3, 0, 6, 0);
            button.MinHeight = Height < 467 ? 29 : compact ? 32 : 39;
            button.Margin = new Thickness(0, 1, 0, 1);
            button.Click += (_, _) => SelectPage(key);
            button.PreviewKeyDown += (_, e) =>
            {
                if (e.Key is not (Key.Up or Key.Down or Key.Home or Key.End)) return;
                int i = Array.FindIndex(Tabs, t => t.Key == key);
                string next = e.Key switch
                {
                    Key.Home => Tabs[0].Key,
                    Key.End => Tabs[^1].Key,
                    _ => Tabs[(i + (e.Key == Key.Down ? 1 : -1) + Tabs.Length) % Tabs.Length].Key
                };
                _nav[next].Focus();
                SelectPage(next);
                e.Handled = true;
            };
            _nav[key] = button;
            links.Children.Add(button);
        }

        var main = new DockPanel();
        double inset = narrow ? 13 : 22;
        _host.Margin = new Thickness(inset, 0, narrow ? 3 : 12, compact ? 6 : 12);
        var head = new DockPanel { Background = Brushes.Transparent, Margin = new Thickness(inset + 10, compact ? 6 : 13, 14, compact ? 7 : 13), MinHeight = 35 };
        head.MouseLeftButtonDown += (_, e) => { if (e.LeftButton == MouseButtonState.Pressed) DragMove(); };
        var close = UiTheme.CreatePillButton("✕", quiet: true);
        close.Padding = new Thickness(0);
        close.Width = close.Height = 32;
        close.Foreground = UiTheme.InkSecondary;
        AutomationProperties.SetName(close, "关闭设置");
        close.ToolTip = "关闭    Esc";
        close.Click += (_, _) => Close();
        DockPanel.SetDock(close, Dock.Right);
        head.Children.Add(close);
        _searchHint.Margin = new Thickness(8, 0, 12, 0);
        _searchHint.Visibility = Visibility.Collapsed;
        DockPanel.SetDock(_searchHint, Dock.Right);
        head.Children.Add(_searchHint);
        _heading.VerticalAlignment = VerticalAlignment.Center;
        head.Children.Add(_heading);
        DockPanel.SetDock(head, Dock.Top);
        main.Children.Add(head);
        main.Children.Add(_host);
        _layout.Children.Add(main);

        _find.TextChanged += (_, _) =>
        {
            clear.Visibility = _find.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            empty.Visibility = _find.Text.Length > 0 ? Visibility.Collapsed : Visibility.Visible;
            if (_find.Text.Trim().Length == 0) Display(_current);
            else Search(_find.Text.Trim());
        };
        PreviewKeyDown += HandleKeys;
        Closing += CheckEdits;
        Closed += (_, _) => _closed = true;
        SelectPage(_nav.ContainsKey(initialTab) ? initialTab : "general");
    }

    private void SelectPage(string key, string? target = null)
    {
        _requestedCli = null;
        _current = key;
        if (_find.Text.Length != 0) _find.Clear();
        else Display(key);
        if (target != null && _panes[key].Targets.TryGetValue(target, out var locate)) locate();
        else if (target != null && target.StartsWith("cli:"))
        {
            _panes[key].Targets["cli"]();
            _requestedCli = target[4..];
        }
    }

    private void Display(string key)
    {
        _results.Clear();
        _searchHint.Visibility = Visibility.Collapsed;
        HighlightNavigation(key);
        if (!_panes.TryGetValue(key, out var pane))
        {
            pane = new Pane();
            _panes.Add(key, pane);
            pane.Scroll.Content = key switch
            {
                "subscriptions" => BuildSubscriptionsPage(_cb),
                "subagents" => BuildSubagentsPage(_cb),
                "image_gen" => BuildImageGenPage(),
                "bots" => BuildBotsPage(_roles, _cb),
                "cloud" => BuildCloudPage(_cb),
                "workspace" => BuildWorkspacePage(_workspace, _cb),
                "chat" => BuildChatPage(_cb),
                _ => BuildGeneralPage(_cb),
            };
            pane.View.Children.Add(pane.Scroll);
        }
        if (_host.Child == pane.View) return;
        _host.Child = pane.View;
        if (IsLoaded && UiMotion.Enabled)
            UiMotion.SlideFadeIn(pane.View, fromY: 3, durationMs: 125);
    }

    private void HighlightNavigation(string? key)
    {
        foreach (var (id, icon, name) in Tabs)
        {
            var b = _nav[id];
            bool selected = key == id;
            if (b.Content == null || !Equals(b.Tag, selected))
            {
                b.Tag = selected;
                b.Background = selected ? UiTheme.CardHover : Brushes.Transparent;
                var caption = UiTheme.CreateIconText(icon, name, selected ? UiTheme.InkPrimary : UiTheme.InkSecondary,
                    selected ? UiTheme.InkPrimary : UiTheme.InkSecondary, 14, 13, selected ? FontWeights.SemiBold : FontWeights.Normal);
                ((FrameworkElement)caption.Children[0]).Margin = new Thickness(0,0,10,0);
                var dot = _pending[id] = Muted("●");
                dot.FontSize = 8;
                dot.Margin = new Thickness(0,0,3,0);
                dot.ToolTip = "有未保存的修改";
                dot.Visibility = _panes.TryGetValue(id, out var state) && state.Dirty ? Visibility.Visible : Visibility.Collapsed;
                var line = Pair(caption, dot);
                var marker = new Border
                {
                    Background = selected ? UiTheme.InkPrimary : Brushes.Transparent,
                    Width = 3, Height = 15, CornerRadius = new CornerRadius(2), Margin = new Thickness(0,0,7,0)
                };
                DockPanel.SetDock(marker, Dock.Left);
                line.Children.Insert(0, marker);
                b.Content = line;
                AutomationProperties.SetItemStatus(b, selected ? "当前页" : "");
            }
            if (selected)
            {
                _heading.Text = name;
                b.BringIntoView();
            }
        }
    }

    private void HandleKeys(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            _find.Focus(); _find.SelectAll();
        }
        else if (e.Key == Key.S && Keyboard.Modifiers == ModifierKeys.Control && _find.Text.Trim().Length == 0)
        {
            if (_panes.TryGetValue(_current, out var pane) && pane.Save is { IsEnabled: true } button)
                button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        }
        else if (e.Key == Key.Escape)
        {
            // A selector owns the first Esc while its choices are open.
            if (e.OriginalSource is ComboBox { IsDropDownOpen: true }) return;
            if (e.IsRepeat) { e.Handled = true; return; }
            if (_find.Text.Length > 0) { _find.Clear(); _find.Focus(); }
            else Close();
        }
        else if (_find.IsKeyboardFocused && _results.Count > 0 && e.Key is Key.Down or Key.Up or Key.Enter)
        {
            if (e.Key == Key.Enter)
            {
                if (!e.IsRepeat) _results[_index].RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            }
            else
            {
                _results[_index].Background = Brushes.Transparent;
                AutomationProperties.SetItemStatus(_results[_index], "");
                _index = (_index + (e.Key == Key.Down ? 1 : -1) + _results.Count) % _results.Count;
                _results[_index].Background = UiTheme.CardHover;
                AutomationProperties.SetItemStatus(_results[_index], "已选");
                _results[_index].BringIntoView();
            }
        }
        else return;
        e.Handled = true;
    }

    private void CheckEdits(object? sender, CancelEventArgs e)
    {
        if (_panes.Values.Any(p => p.Busy))
        {
            e.Cancel = true;
            SelectPage(_panes.First(kv => kv.Value.Busy).Key);
            return;
        }
        var dirty = Tabs.Where(t => _panes.TryGetValue(t.Key, out var p) && p.Dirty).ToList();
        if (dirty.Count == 0) return;
        if (!StarryDialogChrome.Confirm(this, "放弃未保存的修改？",
            string.Join("、", dirty.Select(t => t.Name)) + "还有修改没有保存。取消后可继续编辑。", "放弃修改"))
        {
            e.Cancel = true;
            SelectPage(dirty[0].Key);
        }
    }

    private void Leave(Action open)
    {
        Close();
        if (_closed) open();
    }

    private void FocusRow(FrameworkElement row)
    {
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            if (!row.IsVisible || _closed) return;
            row.BringIntoView();
            if (!row.Focusable || !row.Focus())
                row.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
        }));
    }

    private T Target<T>(string id, T control) where T : FrameworkElement
    {
        _panes[_current].Targets[id] = () => FocusRow(control);
        return control;
    }


    private sealed record Result(string Page, string Id, string Title, string Keywords = "");
    private static readonly Result[] Index =
    {
        new("general","theme","外观主题","浅色 深色 白色 黑色 夜间 亮色 模式"),
        new("general","intro","显示助手简介","侧边栏 侧栏 说明 描述"),
        new("general","follow","显示追问建议","快捷按钮 回复"),
        new("general","tray","关闭窗口时最小化到托盘","后台 常驻"),
        new("general","wake","全局快捷键","唤起 唤醒 alt space alt+space ctrl+shift+space 热键 隐藏"),
        new("general","boot","开机自启","开机启动 自动启动 登录 windows"),
        new("chat","web","联网搜索","上网 网页 实时查找"),
        new("chat","computer","电脑操控","操作本机电脑 电脑控制 权限 键鼠 屏幕 文件 编辑"),
        new("chat","keys","键盘快捷键","ctrl ctrl+k ctrl+j ctrl+n ctrl+m ctrl+, 语音 输入 搜索 换行 新建话题 任务进度"),
        new("subscriptions","cli","本机 CLI","原生 官方 订阅 总管 同步规则 安装"),
        new("subscriptions","cli:codex","OpenAI Codex","本机 cli"),
        new("subscriptions","cli:claude_code","Claude Code","本机 cli"),
        new("subscriptions","cli:deepseek_harness","DeepSeek Harness","本机 cli dsh"),
        new("subscriptions","cli:acp","Antigravity","本机 cli agy acp"),
        new("subscriptions","api","API 平台","模型 密钥 API Key 导入 服务商 接口 平台"),
        new("subscriptions","custom","添加自定义接口","订阅 自定义api 自定义 api 扩展 兼容接口"),
        new("bots","new","新建助手","新建 bot 角色"),
        new("bots","roles","助手配置文件","roles.json"),
        new("subagents","mode","调用方式","子智能体 策略 自动 关闭"),
        new("subagents","limit","最大并发数","子智能体 并行 数量 上限"),
        new("subagents","advanced","高级设置","触发任务 批次 轮数 次数 调用上限 跟随 模型 指令 提示词"),
        new("image_gen","provider","图片服务商","绘图 画图 文生图 图片生成"),
        new("image_gen","size","图片尺寸与画质","图片生成 分辨率 高清"),
        new("image_gen","advanced","图片模型与接口地址","图片生成 自定义 代理 endpoint"),
        new("workspace","folder","工作目录","文件夹 路径 项目"),
        new("workspace","safety","权限与文件变更","安全中心 白名单 回滚 diff 审计 日志"),
        new("workspace","extensions","扩展中心","MCP 插件 技能 规则 知识库 skills"),
        new("workspace","history","导入会话","聊天记录 历史 本地 codex claude deepseek antigravity"),
        new("workspace","plugins","导入插件","迁移 MCP 技能"),
        new("workspace","automation","定时任务","监听 自动化 巡检 文件夹 routines"),
        new("cloud","remote","Bot 的电脑","远程 云电脑 桌面 连接 自动使用"),
        new("cloud","p2p-open","打开群聊","P2P 加密群聊 朋友 好友 匹配码 配对码 PIN 加入房间 邀请"),
        new("cloud","p2p","P2P 加密群聊与 CLI 共享","iroh 端到端 白名单 共享权限 共享本机 CLI 工具共享 沙箱 gemini 朋友"),
        new("cloud","mobile","手机与平板","接力 中转 配对 安卓 连接"),
    };

    private IEnumerable<Result> Entries()
    {
        foreach (var item in Index)
        {
            if (item.Id == "history" && _cb.OpenSessionImporter == null ||
                item.Id == "plugins" && _cb.OpenPluginImporter == null ||
                item.Id == "p2p-open" && _cb.OpenP2pChat == null ||
                item.Id == "web" && (_cb.GetWebSearchEnabled == null || _cb.SetWebSearchEnabled == null) ||
                item.Id == "computer" && (_cb.GetComputerUseEnabled == null || _cb.SetComputerUseEnabled == null)) continue;
            yield return item;
        }
        foreach (var r in _roles.OfType<JsonObject>())
            yield return new("bots", "role:" + r["id"], r["name"]?.ToString() ?? "助手", $"助手 外观 头像 档案 {r["model"]}");
        foreach (var p in _apiPresets.OfType<JsonObject>())
            yield return new("subscriptions", "api:" + p["name"], p["name"]?.ToString() ?? "平台", $"API {p["default_model"]}");
        foreach (var t in Tabs) yield return new(t.Key, "", t.Name);
    }

    private void Search(string q)
    {
        _index = 0;
        _results.Clear();
        _requestedCli = null;
        HighlightNavigation(null);
        var list = new StackPanel();
        var terms = q.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        foreach (var item in Entries()
            .Where(s => terms.All(t => (s.Title + " " + s.Keywords).Contains(t, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(s => s.Title.Equals(q, StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(s => s.Id.Length == 0)
            .ThenByDescending(s => s.Title.StartsWith(q, StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(s => s.Title.Contains(q, StringComparison.OrdinalIgnoreCase)))
        {
            var (_, icon, name) = Tabs.First(t => t.Key == item.Page);
            var result = UiTheme.RowButton(item.Title + " " + name);
            result.MinHeight = 44;
            result.Margin = new Thickness(0,1,0,1);
            var trail = Muted(name == item.Title ? "打开" : name);
            trail.Margin = new Thickness(10,0,0,0);
            var row = Pair(Label(item.Title), trail);
            var glyph = UiTheme.CreateVectorIcon(icon, UiTheme.InkSecondary, 14);
            glyph.VerticalAlignment = VerticalAlignment.Center;
            glyph.Margin = new Thickness(0,0,11,0);
            DockPanel.SetDock(glyph, Dock.Left);
            row.Children.Insert(0, glyph);
            result.Content = row;
            result.Click += (_, _) =>
            {
                _nav[item.Page].Focus();
                SelectPage(item.Page, item.Id);
            };
            if (_results.Count == 0)
            {
                result.Background = UiTheme.CardHover;
                AutomationProperties.SetItemStatus(result, "已选");
            }
            list.Children.Add(result);
            _results.Add(result);
        }
        _heading.Text = _results.Count > 0 ? $"搜索结果 · {_results.Count}" : "搜索结果";
        _searchHint.Visibility = _results.Count > 0 && Width >= 620 ? Visibility.Visible : Visibility.Collapsed;
        if (_results.Count == 0)
        {
            list.Margin = new Thickness(10,18,10,0);
            list.Children.Add(Label("没找到相关设置", 15, true));
            var tip = Muted("换个关键词试试，或从下面选择。");
            tip.Margin = new Thickness(0,6,0,14);
            list.Children.Add(tip);
            var suggestions = new WrapPanel();
            foreach (var term in new[] { "外观主题", "本机 CLI", "快捷键", "共享权限" })
            {
                var button = UiTheme.CreatePillButton(term);
                button.Margin = new Thickness(0,0,8,8);
                button.Click += (_, _) => { _find.Text = term; _find.Focus(); _find.SelectAll(); };
                suggestions.Children.Add(button);
            }
            list.Children.Add(suggestions);
        }
        _host.Child = new ScrollViewer { Content = list, Focusable = false, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Padding = new Thickness(0, 0, 12, 0) };
    }

    // Keep the save button in reach even while editing the last field on a small screen.
    private void EditForm(string path, StackPanel form, Func<JsonObject> read,
        Action<JsonObject> apply, Action<JsonObject>? afterSave = null)
    {
        string pageKey = _current;
        var pane = _panes[pageKey];
        var save = pane.Save = UiTheme.CreatePillButton("保存", primary: true);
        save.MinWidth = 82;
        save.ToolTip = "保存    Ctrl+S";
        save.IsEnabled = false;
        form.IsEnabled = false;
        var note = Muted("正在读取设置…");
        var footer = Pair(note, save);
        pane.Pin(new Border { BorderBrush = UiTheme.LineBorder, BorderThickness = new Thickness(0,1,0,0),
            Padding = new Thickness(0,12,0,6), Margin = new Thickness(0,0,12,0), Child = footer });
        JsonObject? baseline = null;
        bool syncing = false;
        void Changed()
        {
            if (syncing || baseline == null || pane.Busy) return;
            save.IsEnabled = pane.Dirty = !JsonNode.DeepEquals(read(), baseline);
            _pending[pageKey].Visibility = pane.Dirty ? Visibility.Visible : Visibility.Collapsed;
            note.Foreground = UiTheme.InkSecondary;
            note.Text = pane.Dirty ? "有未保存的修改" : "";
        }
        form.AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, _) => Changed()));
        form.AddHandler(Selector.SelectionChangedEvent, new SelectionChangedEventHandler((_, _) => Changed()));
        form.AddHandler(RangeBase.ValueChangedEvent, new RoutedPropertyChangedEventHandler<double>((_, _) => Changed()));
        form.AddHandler(ToggleButton.CheckedEvent, new RoutedEventHandler((_, _) => Changed()));
        form.AddHandler(ToggleButton.UncheckedEvent, new RoutedEventHandler((_, _) => Changed()));
        form.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler((_, _) => Changed()));
        async Task UpdateAsync(bool write)
        {
            if (syncing || _engine == null) return;
            syncing = true;
            pane.Busy = write;
            save.IsEnabled = form.IsEnabled = false;
            note.Text = write ? "正在保存…" : "正在读取设置…";
            try
            {
                var data = write ? await _engine.PostAsync(path, read()) : await _engine.GetAsync(path);
                if (_closed) return;
                apply(data);
                baseline = read();
                pane.Dirty = false;
                _pending[pageKey].Visibility = Visibility.Collapsed;
                form.IsEnabled = true;
                save.Content = "保存";
                note.Foreground = UiTheme.InkSecondary;
                note.Text = write ? "已保存" : "";
                if (write) afterSave?.Invoke(data);
            }
            catch (Exception ex)
            {
                note.Foreground = UiTheme.DangerText;
                note.Text = write ? "未能保存，修改已保留。请重试。" : "未能读取设置，请重试。";
                note.ToolTip = ex.Message;
                save.Content = write ? "重新保存" : "重试";
                save.IsEnabled = true;
                form.IsEnabled = write;
            }
            finally { syncing = pane.Busy = false; }
        }
        save.Click += async (_, _) => await UpdateAsync(baseline != null);
        if (_engine != null) _ = UpdateAsync(false);
        else note.Text = "工作台未连接";
    }
}
