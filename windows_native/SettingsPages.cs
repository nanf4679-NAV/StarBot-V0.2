using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using static AgyWorkbench.OptionControls;

namespace AgyWorkbench;

public sealed partial class UnifiedSettingsDialog
{
    private static TextBlock Label(string title, double size = 13.3, bool bold = false) => new()
    {
        Text = title, TextWrapping = TextWrapping.Wrap, FontSize = size,
        FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, Foreground = UiTheme.InkPrimary,
        VerticalAlignment = VerticalAlignment.Center,
    };

    private static TextBlock Muted(string value)
    {
        var text = Label(value, 12);
        text.Foreground = UiTheme.InkSecondary;
        return text;
    }

    private static DockPanel Pair(UIElement left, FrameworkElement right)
    {
        var pair = new DockPanel();
        right.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(right, Dock.Right);
        pair.Children.Add(right);
        pair.Children.Add(left);
        return pair;
    }

    private static StackPanel Info(string title, string? detail = null)
    {
        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0,0,12,0) };
        stack.Children.Add(Label(title));
        if (!string.IsNullOrEmpty(detail))
        {
            var line = Muted(detail);
            line.Margin = new Thickness(0, 3, 0, 0);
            stack.Children.Add(line);
        }
        return stack;
    }

    private static TextBlock Group(string name, bool first = false)
    {
        var group = Label(name, 13, true);
        group.Margin = new Thickness(10, first ? 5 : 17, 0, 6);
        return group;
    }

    private static Border Keycap(string key)
    {
        var text = Muted(key);
        text.FontSize = 11.5;
        return new Border
        {
            BorderBrush = UiTheme.LineBorder, BorderThickness = new Thickness(1),
            Background = UiTheme.CardSoft, CornerRadius = new CornerRadius(5),
            Padding = new Thickness(7, 2, 7, 2), Child = text, IsHitTestVisible = false
        };
    }

    private static Border Rule() => new()
    {
        Height = 1, Background = UiTheme.LineBorder, Margin = new Thickness(10, 10, 10, 0),
    };

    private static Button Link(string title, string description, Action go, string trail = "›")
    {
        var btn = UiTheme.RowButton(title);
        var caption = Muted(trail);
        caption.Margin = new Thickness(8, 0, 0, 0);
        caption.FontSize = trail == "›" ? 19 : 12;
        btn.Content = Pair(Info(title, description), caption);
        btn.MinHeight = string.IsNullOrEmpty(description) ? 44 : 56;
        btn.Click += (_, _) => go();
        return btn;
    }

    private static Button Expand(string title, FrameworkElement panel, out Action<bool> set)
    {
        var button = UiTheme.RowButton(title);
        var arrow = Label("›", 19);
        arrow.RenderTransformOrigin = new Point(.5,.5);
        var turn = new RotateTransform();
        arrow.RenderTransform = turn;
        button.Content = Pair(Label(title), arrow);
        void TogglePanel(bool open)
        {
            panel.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            turn.Angle = open ? 90 : 0;
            arrow.Foreground = open ? UiTheme.InkPrimary : UiTheme.InkSecondary;
            AutomationProperties.SetItemStatus(button, open ? "已展开" : "已收起");
            if (open && panel.IsLoaded && UiMotion.Enabled)
                UiMotion.SlideFadeIn(panel, fromY: 3, durationMs: 125);
        }
        set = TogglePanel;
        TogglePanel(false);
        button.Click += (_, _) => TogglePanel(panel.Visibility != Visibility.Visible);
        return button;
    }

    private StackPanel BuildGeneralPage(Callbacks cb)
    {
        var page = new StackPanel();
        page.Children.Add(Group("界面", true));
        var themes = ChoiceBar(new[] { "浅色", "深色" }, UiTheme.IsLightTheme ? 0 : 1,
            i => { if (UiTheme.IsLightTheme != (i == 0)) cb.SetTheme?.Invoke(i == 0); }, out _);
        themes.MinWidth = 132;
        page.Children.Add(Target("theme", new Border { Child = Pair(Label("外观主题"), themes), Padding = new Thickness(11,4,11,4) }));
        if (cb.GetShowSidebarDesc != null && cb.SetShowSidebarDesc != null)
            page.Children.Add(Target("intro", Toggle("在侧栏显示助手简介", "", cb.GetShowSidebarDesc(),
                v => { cb.SetShowSidebarDesc(v); return true; })));
        if (cb.GetShowFollowupChips != null && cb.SetShowFollowupChips != null)
            page.Children.Add(Target("follow", Toggle("回复后显示追问建议", "", cb.GetShowFollowupChips(),
                v => { cb.SetShowFollowupChips(v); return true; })));
        page.Children.Add(Rule());
        page.Children.Add(Group("启动与窗口"));
        page.Children.Add(Target("boot", Toggle("开机自启", "", cb.GetAutoStart(), cb.SetAutoStart)));
        page.Children.Add(Target("tray", Toggle("关闭窗口时最小化到托盘", "后台任务会继续运行。", cb.GetMinimizeToTray(),
            v => { cb.SetMinimizeToTray(v); return true; })));
        string WakeHint() => !cb.GetGlobalHotkey() ? "在其他应用中显示或隐藏窗口。" :
            string.IsNullOrEmpty(cb.GetHotkeyLabel()) ? "快捷键未注册，请检查是否被其他应用占用。" :
            $"{cb.GetHotkeyLabel()}  显示或隐藏窗口";
        var wake = Toggle("全局快捷键", "", cb.GetGlobalHotkey(), v => { cb.SetGlobalHotkey(v); return true; }, WakeHint);
        page.Children.Add(Target("wake", wake));
        return page;
    }

    private StackPanel BuildChatPage(Callbacks cb)
    {
        var page = new StackPanel();
        page.Children.Add(Group("对话权限 · 仅本次运行生效", true));
        if (cb.GetWebSearchEnabled != null && cb.SetWebSearchEnabled != null)
        {
            bool offline = cb.IsOffline?.Invoke() == true;
            var web = Toggle("联网搜索", offline ? "请先在输入框的「工具」中关闭「离线本地模型」。" : "允许助手查找网页资料。",
                !offline && cb.GetWebSearchEnabled(), v => { cb.SetWebSearchEnabled(v); return true; });
            web.IsEnabled = !offline;
            web.Opacity = offline ? .65 : 1;
            page.Children.Add(Target("web", web));
        }
        if (cb.GetComputerUseEnabled != null && cb.SetComputerUseEnabled != null)
            page.Children.Add(Target("computer", Toggle("电脑操控", "允许助手查看屏幕、操作键鼠、编辑文件和执行命令。", cb.GetComputerUseEnabled(),
                v => { cb.SetComputerUseEnabled(v); return true; })));
        page.Children.Add(Rule());
        var keys = new StackPanel();
        keys.Children.Add(Group("键盘快捷键"));
        foreach (var (title, key) in new[] { ("搜索助手、聊天和指令", "Ctrl+K"), ("任务进度", "Ctrl+J"), ("新建话题", "Ctrl+N"),
            ("语音输入", "Ctrl+M"), ("消息换行", "Shift+Enter"), ("打开设置", "Ctrl+,") })
        {
            var row = Pair(Label(title), Keycap(key));
            row.Margin = new Thickness(11, 7, 11, 7);
            keys.Children.Add(row);
        }
        page.Children.Add(Target("keys", keys));
        return page;
    }

    private StackPanel BuildWorkspacePage(string workspacePath, Callbacks cb)
    {
        var page = new StackPanel();
        page.Children.Add(Group("本地项目", true));
        bool hasFolder = !string.IsNullOrWhiteSpace(workspacePath);
        page.Children.Add(Target("folder", Link("工作目录", hasFolder ? workspacePath : "未选择目录",
            () => Leave(cb.OpenWorkspacePicker), hasFolder ? "更换" : "选择")));
        page.Children.Add(Target("safety", Link("权限与文件变更", "查看改动、回滚文件或调整权限白名单。", () => Leave(cb.OpenSafetyCenter))));
        page.Children.Add(Target("automation", Link("定时任务", "按时间或文件夹变动触发任务。", () => Leave(cb.OpenAutomations))));
        page.Children.Add(Rule());
        page.Children.Add(Group("扩展与导入"));
        page.Children.Add(Target("extensions", Link("扩展中心", "管理 MCP 服务、技能、项目规则和知识库。", () => Leave(cb.OpenExtensions))));
        if (cb.OpenSessionImporter != null)
            page.Children.Add(Target("history", Link("导入会话", "从 Codex、Claude Code、DeepSeek 或 Antigravity 继续对话。", () => Leave(cb.OpenSessionImporter))));
        if (cb.OpenPluginImporter != null)
            page.Children.Add(Target("plugins", Link("导入插件", "从其他应用迁移 MCP、技能和规则。", () => Leave(cb.OpenPluginImporter))));
        return page;
    }

    private StackPanel BuildCloudPage(Callbacks cb)
    {
        var page = new StackPanel();
        page.Children.Add(Group("Bot 的电脑", true));
        var status = Muted("正在检查连接…");
        status.Margin = new Thickness(10,4,10,14);
        var retry = UiTheme.CreatePillButton("重新读取");
        retry.Visibility = Visibility.Collapsed;
        page.Children.Add(Pair(status, retry));
        var commands = new WrapPanel { Margin = new Thickness(10, 0, 0, 12) };
        if (cb.OpenCloudPcConfig != null)
        {
            var setup = UiTheme.CreatePillButton("连接设置", primary:true);
            setup.Click += (_, _) => Leave(cb.OpenCloudPcConfig);
            commands.Children.Add(Target("remote", setup));
        }
        if (cb.OpenCloudPcPane != null)
        {
            var show = UiTheme.CreatePillButton("打开电脑画面");
            show.Margin = new Thickness(8,0,0,0);
            show.Click += (_, _) => Leave(cb.OpenCloudPcPane);
            commands.Children.Add(show);
        }
        page.Children.Add(commands);
        var use = Toggle("允许所有助手自动使用云电脑", "助手操作时，主界面右侧会显示远程画面。", false);
        use.Visibility = Visibility.Hidden;
        page.Children.Add(use);
        page.Children.Add(Rule());
        page.Children.Add(Group("其他设备"));
        page.Children.Add(Target("mobile", Link("手机与平板", "设置局域网连接或公网中转。", () => Leave(cb.OpenRelayAndTablet))));
        page.Children.Add(Rule());
        page.Children.Add(Group("P2P 加密群聊"));
        if (cb.OpenP2pChat != null)
            page.Children.Add(Target("p2p-open", Link("打开群聊", "邀请朋友或加入已有群聊。", () => Leave(cb.OpenP2pChat))));

        var pane = _panes["cloud"];
        void SetSaving(bool saving)
        {
            pane.Busy = saving;
            page.IsEnabled = !saving;
        }
        page.Children.Add(BuildCliSharing(pane, SetSaving));
        if (_engine == null)
        {
            status.Text = "工作台未连接";
            use.Visibility = Visibility.Collapsed;
            return page;
        }

        bool loading = false;
        string connection = "";
        async Task LoadAsync()
        {
            loading = true;
            retry.Visibility = Visibility.Collapsed;
            status.Foreground = UiTheme.InkSecondary;
            status.Text = "正在检查连接…";
            try
            {
                var data = await _engine.GetAsync("/api/cloud-pc/status?check_online=1");
                if (_closed) return;
                bool connected = data["configured"]?.GetValue<bool>() == true;
                bool online = data["online"]?.GetValue<bool>() == true;
                string window = data["active_window"]?.ToString() ?? "";
                connection = !connected ? "尚未连接云电脑。" : !online ? "等待云电脑上线。" :
                    string.IsNullOrEmpty(window) ? "已连接" : $"已连接 · {window}";
                status.Text = connection;
                use.IsChecked = data["auto_use_cloud_pc"]?.GetValue<bool>() ?? throw new InvalidOperationException();
                use.Visibility = Visibility.Visible;
            }
            catch
            {
                status.Text = "暂时无法获取连接状态。";
                use.Visibility = Visibility.Collapsed;
                retry.Visibility = Visibility.Visible;
            }
            finally { loading = false; }
        }
        async void Save(object sender, RoutedEventArgs e)
        {
            if (pane.Busy || loading) return;
            SetSaving(true);
            bool next = use.IsChecked == true;
            status.Text = "正在保存…";
            try
            {
                var ack = await _engine.PostAsync("/api/cloud-pc/config", new { auto_use_cloud_pc = next });
                if (ack["auto_use_cloud_pc"]?.GetValue<bool>() != next)
                    throw new InvalidOperationException();
                status.Text = connection;
            }
            catch
            {
                use.Visibility = Visibility.Collapsed;
                retry.Visibility = Visibility.Visible;
                status.Foreground = UiTheme.DangerText;
                status.Text = "保存未确认，请重新读取。";
            }
            finally { SetSaving(false); }
        }
        retry.Click += async (_, _) => await LoadAsync();
        use.Checked += Save;
        use.Unchecked += Save;
        _ = LoadAsync();
        return page;
    }

    private StackPanel BuildCliSharing(Pane pane, Action<bool> setSaving)
    {
        var block = new StackPanel();
        var detail = new StackPanel { Margin = new Thickness(10, 0, 10, 0) };
        var header = Expand("共享本机 CLI", detail, out var expand);
        var summary = Muted("正在读取…");
        summary.Margin = new Thickness(10, 0, 10, 0);
        DockPanel.SetDock(summary, Dock.Right);
        ((DockPanel)header.Content).Children.Insert(1, summary);
        block.Children.Add(header);
        block.Children.Add(detail);
        void ShowPermissions()
        {
            // Bringing an oversized panel into view can leave just its title at the bottom.
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(() =>
            {
                if (!detail.IsVisible || _closed) return;
                header.Focus();
                double top = block.TranslatePoint(new Point(), pane.Scroll).Y;
                pane.Scroll.ScrollToVerticalOffset(pane.Scroll.VerticalOffset + top);
            }));
        }
        pane.Targets["p2p"] = () => { expand(true); ShowPermissions(); };
        header.Click += (_, _) => { if (detail.IsVisible) ShowPermissions(); };
        if (_engine == null)
        {
            header.IsEnabled = false;
            summary.Text = "工作台未连接";
            return block;
        }

        var hint = Muted("");
        var switches = new StackPanel();
        var retry = UiTheme.CreatePillButton("重新读取共享权限");
        retry.HorizontalAlignment = HorizontalAlignment.Left;
        retry.Margin = new Thickness(0, 8, 0, 0);
        detail.Children.Add(hint);
        detail.Children.Add(switches);
        detail.Children.Add(retry);

        void ShowError(string message)
        {
            switches.Children.Clear();
            summary.Foreground = UiTheme.DangerText;
            summary.Text = message;
            hint.Text = "请重新读取，确认哪些工具允许群聊成员调用。";
            retry.Visibility = Visibility.Visible;
        }

        async Task LoadAsync()
        {
            retry.Visibility = Visibility.Collapsed;
            summary.Foreground = UiTheme.InkSecondary;
            summary.Text = "正在读取…";
            hint.Text = "";
            try
            {
                var data = await _engine.GetAsync("/api/p2p/status");
                if (_closed) return;
                if (data["clis"] is not JsonArray { Count: > 0 } clis)
                    throw new InvalidOperationException();
                var shared = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                string mode = data["sandbox"]?["active_mode"]?.ToString() switch
                {
                    "docker" => "当前使用 Docker 沙箱。",
                    "lightweight" => "当前使用轻量模式。",
                    _ => "",
                };
                hint.Text = "群聊成员可以调用你开启的工具，可能消耗你的额度。" + mode;
                void ShowCount() => summary.Text = shared.Count == 0 ? "未共享" : $"已共享 {shared.Count} 项";
                foreach (var item in clis)
                {
                    if (item is not JsonObject cli || cli["id"]?.ToString() is not { Length: > 0 } id ||
                        cli["shared"]?.GetValue<bool>() is not bool enabled)
                        throw new InvalidOperationException();
                    if (enabled) shared.Add(id);
                    string name = cli["name"]?.ToString() ?? id;
                    bool installed = cli["installed"]?.GetValue<bool>() == true;
                    var sw = Toggle(name, installed ? "" : "本机未检测到", enabled);
                    if (cli["sandbox_note"]?.ToString() is { Length: > 0 } note)
                    {
                        sw.ToolTip = note;
                        AutomationProperties.SetHelpText(sw, note);
                    }
                    async void Save(object sender, RoutedEventArgs e)
                    {
                        if (pane.Busy) return;
                        setSaving(true);
                        summary.Text = "正在保存…";
                        try
                        {
                            // The API replaces the whole list. Only advance the baseline after confirmation.
                            var next = new HashSet<string>(shared, StringComparer.OrdinalIgnoreCase);
                            if (sw.IsChecked == true) next.Add(id);
                            else next.Remove(id);
                            var ack = await _engine.PostAsync("/api/p2p/config", new { shared_clis = next });
                            if (ack["config"]?["shared_clis"] is not JsonArray saved ||
                                !next.SetEquals(saved.Select(s => s?.ToString() ?? "")))
                                throw new InvalidOperationException();
                            shared = next;
                            ShowCount();
                        }
                        catch { ShowError("保存未确认"); }
                        finally { setSaving(false); }
                    }
                    sw.Checked += Save;
                    sw.Unchecked += Save;
                    switches.Children.Add(sw);
                }
                ShowCount();
                if (detail.IsVisible && header.IsKeyboardFocusWithin) ShowPermissions();
            }
            catch { if (!_closed) ShowError("读取失败"); }
        }
        retry.Click += async (_, _) => await LoadAsync();
        _ = LoadAsync();
        return block;
    }
}
