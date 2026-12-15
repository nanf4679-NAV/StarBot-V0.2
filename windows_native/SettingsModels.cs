using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace AgyWorkbench;

public sealed partial class UnifiedSettingsDialog
{
    private StackPanel BuildSubscriptionsPage(Callbacks cb)
    {
        var pane = _panes["subscriptions"];
        var page = new StackPanel();
        var native = new StackPanel();
        var api = new StackPanel();
        var cliList = new StackPanel();
        var notice = Muted("正在检测本机 CLI…");
        notice.Margin = new Thickness(10, 6, 10, 10);
        var add = UiTheme.CreatePillButton("添加自定义接口");
        add.Click += (_, _) => Leave(cb.OpenSubscriptionApiEditor);
        void Show(int index)
        {
            // A manual tab change supersedes any pending search for a CLI.
            _requestedCli = null;
            native.Visibility = index == 0 ? Visibility.Visible : Visibility.Collapsed;
            api.Visibility = index == 1 ? Visibility.Visible : Visibility.Collapsed;
            pane.Scroll.ScrollToTop();
        }
        var kind = OptionControls.ChoiceBar(new[] { "本机 CLI", "API 平台" }, 0, Show, out var mark);
        kind.HorizontalAlignment = HorizontalAlignment.Left;
        kind.MinWidth = Width < 640 ? 136 : 176;
        page.Children.Add(Pair(kind, add));
        page.Children.Add(native);
        page.Children.Add(api);
        Show(0);
        pane.Targets["cli"] = () => { mark(0); Show(0); FocusRow(kind); };
        pane.Targets["api"] = () => { mark(1); Show(1); FocusRow(kind); };
        pane.Targets["custom"] = () => FocusRow(add);

        var intro = Muted("沿用本机登录和订阅。已安装的工具需在首次对话时确认可用。");
        intro.Margin = new Thickness(10, 4, 7, 4);
        var detect = UiTheme.CreatePillButton("重新检测", quiet: true);
        detect.Foreground = UiTheme.InkSecondary;
        var helper = Pair(intro, detect);
        helper.Margin = new Thickness(0, 12, 0, 6);
        native.Children.Add(helper);
        native.Children.Add(cliList);
        native.Children.Add(notice);
        int scan = 0;
        detect.Click += async (_, _) => await LoadAgents();

        void Message(string text, bool error = false)
        {
            notice.Text = text;
            notice.Foreground = error ? UiTheme.DangerText : UiTheme.InkSecondary;
            notice.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
        }

        async Task LoadAgents()
        {
            if (_engine == null) { Message("工作台未连接。"); return; }
            int current = ++scan;
            detect.IsEnabled = cliList.IsEnabled = false;
            Message("正在检测本机 CLI…");
            try
            {
                var data = await _engine.GetAsync("/api/agent-hooks");
                if (!_closed && current == scan) Render(data);
            }
            catch { if (!_closed && current == scan) Message("无法获取本机工具列表，请重新检测。", true); }
            finally { if (current == scan) detect.IsEnabled = cliList.IsEnabled = true; }
        }

        async Task ChangeAsync(Func<Task> action)
        {
            if (pane.Busy) return;
            pane.Busy = true;
            page.IsEnabled = false;
            Message("正在处理…");
            try { await action(); }
            catch (Exception ex) { Message(ex.Message, true); }
            finally { pane.Busy = false; page.IsEnabled = true; }
        }

        void RefreshBots()
        {
            // The user can visit the assistant list while a subscription change is pending.
            if (_current == "bots" && _panes.TryGetValue("bots", out var bots))
            {
                double offset = bots.Scroll.VerticalOffset;
                bots.Targets.Clear();
                bots.Scroll.Content = BuildBotsPage(_roles, cb);
                bots.Scroll.ScrollToVerticalOffset(offset);
            }
            else _panes.Remove("bots");
        }

        void Render(JsonObject data, string? keep = null)
        {
            cliList.Children.Clear();
            foreach (var key in pane.Targets.Keys.Where(k => k.StartsWith("cli:")).ToList()) pane.Targets.Remove(key);
            var items = data["agents"]?.AsArray().OfType<JsonObject>().ToList() ?? new();
            Message(items.Count == 0 ? "没有检测到可用的命令行工具。" : "");
            var lead = _roles.OfType<JsonObject>().FirstOrDefault(r => r["id"]?.ToString() == "lead");
            Action<bool>? collapse = null;
            foreach (var agent in items)
            {
                string id = agent["id"]?.ToString() ?? "";
                string name = agent["name"]?.ToString() ?? id;
                string provider = agent["provider"]?.ToString() ?? id;
                string command = agent["install_cmd"]?.ToString() ?? "";
                string url = agent["download_url"]?.ToString() ?? "";
                bool installed = agent["installed"]?.GetValue<bool>() == true;
                bool synced = agent["synced"]?.GetValue<bool>() == true;
                bool active = lead?["provider"]?.ToString() == provider;
                var actions = new WrapPanel { Margin = new Thickness(0,9,0,0) };
                var detail = new StackPanel { Margin = new Thickness(12, 4, 12, 10) };
                var description = Muted(agent["status_hint"]?.ToString() ?? "");
                if (synced && agent["synced_items"] is JsonArray entries && entries.Count > 0)
                    description.Text += "    已同步 " + string.Join(" / ", entries.Select(i => i?.ToString()));
                detail.Children.Add(description);
                detail.Children.Add(actions);
                void Add(string text, Action run, bool primary = false, string? tip = null)
                {
                    var b = UiTheme.CreatePillButton(text, primary: primary);
                    b.Margin = new Thickness(0, 0, 8, 4);
                    b.ToolTip = tip;
                    b.Click += (_, _) => run();
                    actions.Children.Add(b);
                }
                if (installed && _engine != null)
                {
                    Add(active ? "恢复默认模型" : "设为总管", () =>
                    {
                        if (active && !StarryDialogChrome.Confirm(this, "恢复默认模型？",
                            $"将总管切回 {name} 的默认模型。", "恢复", false)) return;
                        _ = ChangeAsync(async () =>
                        {
                            var res = await _engine.PostAsync("/api/connections", new JsonObject
                            {
                                ["id"] = "lead", ["provider"] = provider, ["endpoint"] = null,
                                ["api_key_env"] = null, ["thinking"] = null,
                                ["model"] = agent["default_model"]?.ToString() ?? "", ["key"] = "", ["apply_scope"] = "single",
                            });
                            if (res["roles"] is not JsonArray roles || !roles.OfType<JsonObject>().Any(
                                role => role["id"]?.ToString() == "lead" && role["provider"]?.ToString() == provider))
                                throw new InvalidOperationException("未能确认总管的模型连接，请重新检查设置。");
                            _roles = roles;
                            if (res["api_presets"] is JsonArray presets) _apiPresets = presets;
                            cb.OnConnectionsUpdated?.Invoke(_roles, _apiPresets);
                            RefreshBots();
                            Render(data, id);
                            ApiList();
                            Message($"已为总管选择 {name}。下次发消息时将使用本机登录。");
                        });
                    }, !active);
                    Add(synced ? "撤回同步" : "同步规则", () => _ = ChangeAsync(async () =>
                    {
                        if (!synced)
                        {
                            var features = new List<string>();
                            if (id != "acp") features.Add("工作区规则");
                            features.Add("技能");
                            if (id == "codex") features.Add("MCP 配置");
                            if (id == "claude_code") features.Add("工具审批钩子");
                            if (!StarryDialogChrome.Confirm(this, $"同步到 {name}？",
                                $"将更新 {name} 的本机配置（{string.Join("、", features)}）。可在这里撤回。", "同步", false)) return;
                        }
                        var res = synced
                            ? await _engine.PostAsync("/api/agent-hooks/remove", new JsonObject { ["agent_id"] = id })
                            : await _engine.PostAsync("/api/agent-hooks/sync", new JsonObject
                            {
                                ["agent_id"] = id, ["sync_rules"] = true, ["sync_skills"] = true,
                                ["sync_hooks"] = true, ["sync_mcp"] = id == "codex",
                            });
                        Render(res, id);
                        Message(synced ? "已撤回同步。" : "已同步规则。");
                    }), false, "工作区规则、技能和安全钩子" + (id == "codex" ? "，包括 MCP" : ""));
                }
                else if (command.Length > 0)
                    Add("复制安装命令", () =>
                    {
                        try { Clipboard.SetText(command); Message("安装命令已复制。"); }
                        catch { Message("无法写入剪贴板，请重试。", true); }
                    });
                if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http")
                    Add("官网 ↗", () =>
                    {
                        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); }
                        catch { Message("无法打开网页。", true); }
                    });
                var row = Expand(name, detail, out var expand);
                row.MinHeight = Height < 565 ? 45 : 55;
                string state = installed ? (synced ? "已同步" : "已安装") : "未安装";
                var panel = (DockPanel)row.Content;
                var status = Muted(state);
                status.Margin = new Thickness(5, 0, 12, 0);
                DockPanel.SetDock(status, Dock.Right);
                panel.Children.Insert(1, status);
                if (active)
                {
                    var current = UiTheme.CreateIconText("check", "总管已选", UiTheme.InkPrimary, UiTheme.InkPrimary, 12, 12);
                    current.Margin = new Thickness(4, 0, 10, 0);
                    current.VerticalAlignment = VerticalAlignment.Center;
                    DockPanel.SetDock(current, Dock.Right);
                    panel.Children.Insert(2, current);
                }
                void RevealControls()
                {
                    // Keep the expanded actions next to their tool on a short screen.
                    Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(() =>
                    {
                        if (_closed || !detail.IsVisible || _host.Child != pane.View) return;
                        double top = row.TranslatePoint(new Point(), pane.Scroll).Y;
                        double bottom = detail.TranslatePoint(new Point(0, detail.ActualHeight), pane.Scroll).Y;
                        double over = bottom - pane.Scroll.ViewportHeight + 8;
                        if (over > 0 && top > 0)
                            pane.Scroll.ScrollToVerticalOffset(pane.Scroll.VerticalOffset + Math.Min(top, over));
                    }));
                }
                row.Click += (_, _) =>
                {
                    if (detail.Visibility != Visibility.Visible) return;
                    if (collapse != expand) collapse?.Invoke(false);
                    collapse = expand;
                    RevealControls();
                };
                if (id == keep) { expand(true); collapse = expand; }
                void Locate()
                {
                    mark(0);
                    Show(0);
                    if (collapse != expand) collapse?.Invoke(false);
                    expand(true);
                    collapse = expand;
                    FocusRow(row);
                    RevealControls();
                }
                pane.Targets["cli:" + id] = Locate;
                if (id == _requestedCli)
                {
                    _requestedCli = null;
                    Locate();
                }
                cliList.Children.Add(row);
                cliList.Children.Add(detail);
                cliList.Children.Add(new Border { Height = 1, Background = UiTheme.LineBorder, Margin = new Thickness(10,0,10,0) });
            }
        }

        void ApiList()
        {
            api.Children.Clear();
            foreach (var key in pane.Targets.Keys.Where(k => k.StartsWith("api:")).ToList()) pane.Targets.Remove(key);
            // A custom key has no destination until the user supplies the API address.
            var platforms = _apiPresets.OfType<JsonObject>();
            foreach (var custom in platforms.Where(p => p["id"]?.ToString() == "custom_openai"))
                pane.Targets["api:" + custom["name"]] = pane.Targets["custom"];
            var ordered = platforms.Where(p => p["id"]?.ToString() != "custom_openai")
                .GroupBy(p => p["key_configured"]?.GetValue<bool>() == true)
                .OrderByDescending(g => g.Key);
            foreach (var group in ordered)
            {
                api.Children.Add(Group(group.Key ? "已配置" : "添加平台"));
                foreach (var preset in group)
                {
                    string name = preset["name"]?.ToString() ?? "";
                    var row = Link(name, preset["default_model"]?.ToString() ?? "", () =>
                    {
                        if (_engine == null) { Leave(cb.OpenSubscriptionApiEditor); return; }
                        var imp = new ImportProviderKeyDialog(_engine, preset, _roles) { Owner = this };
                        imp.ShowDialog();
                        if (!imp.Saved) return;
                        if (imp.UpdatedRoles != null) _roles = imp.UpdatedRoles;
                        if (imp.UpdatedPresets != null) _apiPresets = imp.UpdatedPresets;
                        cb.OnConnectionsUpdated?.Invoke(imp.UpdatedRoles, imp.UpdatedPresets);
                        RefreshBots();
                        ApiList();
                        _ = LoadAgents();
                        if (pane.Targets.TryGetValue("api:" + name, out var jump)) jump();
                    }, group.Key ? "管理  ›" : "导入密钥  ›");
                    row.ToolTip = preset["endpoint"]?.ToString();
                    api.Children.Add(row);
                    pane.Targets["api:" + name] = () => { mark(1); Show(1); FocusRow(row); };
                }
            }
            if (api.Children.Count == 0) api.Children.Add(Group("暂无可用平台，可添加自定义接口。"));
        }
        ApiList();
        _ = LoadAgents();
        return page;
    }

    private StackPanel BuildBotsPage(JsonArray roles, Callbacks cb)
    {
        var page = new StackPanel();
        var add = Target("new", UiTheme.CreatePillButton("新建助手", primary: true));
        add.Click += (_, _) => Leave(cb.OpenQuickCreateBot);
        var file = Target("roles", UiTheme.CreatePillButton("打开 roles.json", quiet:true));
        file.ToolTip = "查看助手配置文件";
        file.Foreground = UiTheme.InkSecondary;
        file.Click += (_, _) => cb.OpenRolesJson();
        file.HorizontalAlignment = HorizontalAlignment.Left;
        page.Children.Add(Pair(file, add));
        page.Children.Add(Rule());
        foreach (var r in roles.OfType<JsonObject>().OrderByDescending(role => role["id"]?.ToString() == "lead"))
        {
            string rid = r["id"]?.ToString() ?? "";
            string name = r["name"]?.ToString() ?? rid;
            string avatar = r["avatar"]?.ToString() ?? rid;
            var look = UiTheme.CreatePillButton("外观", quiet:true);
            look.Foreground = UiTheme.InkSecondary;
            look.Click += (_, _) => new AvatarCustomizerDialog(rid,name,avatar) { Owner = this }.ShowDialog();
            var edit = Target("role:" + rid, UiTheme.RowButton(name + " 模型与档案"));
            var title = Label(name, 13.4, true);
            title.TextTrimming = TextTrimming.CharacterEllipsis;
            title.TextWrapping = TextWrapping.NoWrap;
            string model = string.Join("  /  ", new[] { r["provider"]?.ToString(), r["model"]?.ToString() }.Where(x => !string.IsNullOrEmpty(x)));
            var detail = Muted(model);
            detail.TextWrapping = TextWrapping.NoWrap;
            detail.TextTrimming = TextTrimming.CharacterEllipsis;
            edit.ToolTip = $"{name}   {r["description"]}\n{model}";
            var info = new StackPanel { Children = { title, detail } };
            var av = UiTheme.RowButton(name + " 外观");
            av.Padding = new Thickness(5,0,5,0);
            av.Content = new AvatarControl(avatar, 32, roleId:rid);
            av.Click += (_, _) => new AvatarCustomizerDialog(rid,name,avatar) { Owner = this }.ShowDialog();
            edit.Content = Pair(info, Muted("模型与档案  ›"));
            edit.Click += (_, _) => Leave(() => cb.OpenEditBot(rid));
            var row = Pair(edit, look);
            row.Margin = new Thickness(0, 4, 0, 0);
            DockPanel.SetDock(av, Dock.Left);
            row.Children.Insert(0, av);
            page.Children.Add(row);
        }
        return page;
    }
}
