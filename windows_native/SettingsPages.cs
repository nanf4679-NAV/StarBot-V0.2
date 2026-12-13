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
        var group = Muted(name);
        group.FontWeight = FontWeights.SemiBold;
        group.Margin = new Thickness(10, first ? 4 : 20, 0, 6);
        return group;
    }

    private static Border Rule() => new()
    {
        Height = 1, Background = UiTheme.LineBorder, Margin = new Thickness(10, 10, 10, 0),
    };

    private static Button Link(string title, string description, Action go, string trail = "›")
    {
        var btn = UiTheme.RowButton(title);
        var caption = Muted(trail);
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
            AutomationProperties.SetItemStatus(button, open ? "已展开" : "已收起");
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
            string.IsNullOrEmpty(cb.GetHotkeyLabel()) ? "快捷键被占用，请关闭冲突的应用后重新开启。" :
            $"{cb.GetHotkeyLabel()}  显示或隐藏窗口";
        var wake = Toggle("全局快捷键", "", cb.GetGlobalHotkey(), v => { cb.SetGlobalHotkey(v); return true; }, WakeHint);
        page.Children.Add(Target("wake", wake));
        return page;
    }

    private StackPanel BuildChatPage(Callbacks cb)
    {
        var page = new StackPanel();
        page.Children.Add(Group("本次运行期间生效", true));
        if (cb.GetWebSearchEnabled != null && cb.SetWebSearchEnabled != null)
        {
            bool offline = cb.IsOffline?.Invoke() == true;
            var web = Toggle("联网搜索", offline ? "请先在对话工具中关闭离线模式。" : "允许助手查找网页资料。",
                !offline && cb.GetWebSearchEnabled(), v => { cb.SetWebSearchEnabled(v); return true; });
            web.IsEnabled = !offline;
            web.Opacity = offline ? .65 : 1;
            page.Children.Add(Target("web", web));
        }
        if (cb.GetComputerUseEnabled != null && cb.SetComputerUseEnabled != null)
            page.Children.Add(Target("computer", Toggle("操作本机电脑", "允许助手查看屏幕、操作键鼠和编辑文件。", cb.GetComputerUseEnabled(),
                v => { cb.SetComputerUseEnabled(v); return true; })));
        page.Children.Add(Rule());
        page.Children.Add(Target("keys", Group("键盘快捷键")));
        foreach (var (title, key) in new[] { ("搜索聊天和指令", "Ctrl+K"), ("新建话题", "Ctrl+N"),
            ("语音输入", "Ctrl+M"), ("消息换行", "Shift+Enter"), ("打开设置", "Ctrl+,") })
        {
            var row = Pair(Label(title), Muted(key));
            row.Margin = new Thickness(11, 9, 11, 9);
            page.Children.Add(row);
        }
        return page;
    }

    private StackPanel BuildWorkspacePage(string workspacePath, Callbacks cb)
    {
        var page = new StackPanel();
        page.Children.Add(Group("本地项目", true));
        page.Children.Add(Target("folder", Link("工作目录", string.IsNullOrEmpty(workspacePath) ? "未选择目录" : workspacePath,
            () => Leave(cb.OpenWorkspacePicker), "更换")));
        page.Children.Add(Target("safety", Link("权限与文件变更", "查看改动、回滚文件或调整权限白名单。", () => Leave(cb.OpenSafetyCenter))));
        page.Children.Add(Target("automation", Link("定时任务", "按时间或文件夹变动触发任务。", () => Leave(cb.OpenAutomations))));
        page.Children.Add(Rule());
        page.Children.Add(Group("扩展与导入"));
        page.Children.Add(Target("extensions", Link("扩展中心", "管理 MCP 服务、技能、项目规则和知识库。", () => Leave(cb.OpenExtensions))));
        if (cb.OpenSessionImporter != null)
            page.Children.Add(Target("history", Link("导入历史会话", "从 Codex、Claude Code、DeepSeek 或 Antigravity 继续对话。", () => Leave(cb.OpenSessionImporter))));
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
        page.Children.Add(status);
        var commands = new WrapPanel { Margin = new Thickness(10, 0, 0, 12) };
        var setup = UiTheme.CreatePillButton("连接设置", primary:true);
        if (cb.OpenCloudPcConfig != null)
        {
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
        var use = Toggle("允许所有助手使用云电脑", "助手操作时，主界面右侧会显示远程画面。", false);
        use.IsEnabled = false;
        use.Visibility = Visibility.Collapsed;
        page.Children.Add(use);
        page.Children.Add(Rule());
        page.Children.Add(Group("其他设备"));
        page.Children.Add(Target("mobile", Link("手机与平板", "设置局域网连接或公网中转。", () => Leave(cb.OpenRelayAndTablet))));
        var pane = _panes["cloud"];
        async Task LoadAsync()
        {
            if (_engine == null) return;
            try
            {
                var data = await _engine.GetAsync("/api/cloud-pc/status?check_online=1");
                if (_closed) return;
                bool connected = data["configured"]?.GetValue<bool>() == true;
                bool online = data["online"]?.GetValue<bool>() == true;
                string window = data["active_window"]?.ToString() ?? "";
                status.Text = !connected ? "尚未连接云电脑。" : !online ? "等待云电脑上线。" :
                    string.IsNullOrEmpty(window) ? "已连接" : $"已连接 · {window}";
                use.IsChecked = data["auto_use_cloud_pc"]?.GetValue<bool>() ?? true;
                use.IsEnabled = true;
                use.Visibility = Visibility.Visible;
                async void Save(object sender, RoutedEventArgs e)
                {
                    if (pane.Busy) return;
                    pane.Busy = true;
                    use.IsEnabled = false;
                    bool next = use.IsChecked == true;
                    try
                    {
                        await _engine.PostAsync("/api/cloud-pc/config", new JsonObject { ["auto_use_cloud_pc"] = next });
                        status.Foreground = UiTheme.InkSecondary;
                        status.Text = "已保存";
                    }
                    catch
                    {
                        use.IsChecked = !next;
                        status.Foreground = UiTheme.DangerText;
                        status.Text = "保存失败，已恢复之前的设置。";
                    }
                    finally { pane.Busy = false; use.IsEnabled = true; }
                }
                use.Checked += Save;
                use.Unchecked += Save;
            }
            catch { status.Text = "暂时无法获取连接状态。"; }
        }
        _ = LoadAsync();
        return page;
    }
}
