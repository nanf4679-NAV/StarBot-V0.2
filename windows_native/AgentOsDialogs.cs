using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace AgyWorkbench;

// =========================================================================
// 1. 扩展与插件兼容中心：MCP（Stdio/HTTP/SSE）· 技能 · 项目规则 · 跨 Agent 一键导入 · 本地知识库
// =========================================================================
public sealed class AgentExtensionsDialog : Window
{
    private readonly EngineClient _engine;
    private readonly Action<string>? _onInsertPrompt;
    private readonly StackPanel _contentHost = new();
    private readonly TextBlock _statusText;
    private readonly Button _tabMcp;
    private readonly Button _tabSkills;
    private readonly Button _tabRules;
    private readonly Button _tabImport;
    private readonly Button _tabKb;
    private string _activeTab = "mcp";

    public AgentExtensionsDialog(EngineClient engine, Action<string>? onInsertPrompt = null, string initialTab = "mcp")
    {
        _engine = engine;
        _onInsertPrompt = onInsertPrompt;
        _activeTab = initialTab;

        var (_, body) = StarryDialogChrome.WrapWindow(this, "插件与扩展", 940, 720);

        var tabRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
        _tabMcp = UiTheme.CreatePillButton("🔌 MCP 服务", primary: true);
        _tabSkills = UiTheme.CreatePillButton("🧩 技能与指令");
        _tabRules = UiTheme.CreatePillButton("📜 项目规则");
        _tabImport = UiTheme.CreatePillButton("📥 一键导入插件");
        _tabKb = UiTheme.CreatePillButton("📚 本地知识库");
        foreach (var b in new[] { _tabMcp, _tabSkills, _tabRules, _tabImport, _tabKb })
        {
            b.Margin = new Thickness(0, 0, 8, 4);
        }
        _tabMcp.Click += async (_, _) => await SwitchTabAsync("mcp");
        _tabSkills.Click += async (_, _) => await SwitchTabAsync("skills");
        _tabRules.Click += async (_, _) => await SwitchTabAsync("rules");
        _tabImport.Click += async (_, _) => await SwitchTabAsync("import");
        _tabKb.Click += async (_, _) => await SwitchTabAsync("kb");
        tabRow.Children.Add(_tabMcp);
        tabRow.Children.Add(_tabSkills);
        tabRow.Children.Add(_tabRules);
        tabRow.Children.Add(_tabImport);
        tabRow.Children.Add(_tabKb);
        body.Children.Add(tabRow);

        _statusText = new TextBlock
        {
            FontSize = 11.8,
            Foreground = UiTheme.Lagoon,
            Margin = new Thickness(2, 0, 2, 8),
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed,
        };
        body.Children.Add(_statusText);

        var scroller = new ScrollViewer
        {
            MaxHeight = 565,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = _contentHost,
        };
        body.Children.Add(scroller);

        Loaded += async (_, _) => await SwitchTabAsync(_activeTab);
    }

    private void SetStatus(string msg, bool error = false)
    {
        _statusText.Text = msg;
        _statusText.Foreground = error ? UiTheme.DangerText : UiTheme.Lagoon;
        _statusText.Visibility = string.IsNullOrWhiteSpace(msg) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void StyleTabs()
    {
        void SetStyle(Button b, bool active)
        {
            b.Background = active ? UiTheme.BrushHex("#F4F4F6") : UiTheme.CardSoft;
            b.Foreground = active ? UiTheme.BrushHex("#09090B") : UiTheme.InkSecondary;
            b.BorderBrush = active ? UiTheme.BrushHex("#E4E4E7") : UiTheme.LineBorder;
        }
        SetStyle(_tabMcp, _activeTab == "mcp");
        SetStyle(_tabSkills, _activeTab == "skills");
        SetStyle(_tabRules, _activeTab == "rules");
        SetStyle(_tabImport, _activeTab == "import");
        SetStyle(_tabKb, _activeTab == "kb");
    }

    public async Task SwitchTabAsync(string tab, bool keepStatus = false)
    {
        _activeTab = tab;
        StyleTabs();
        if (!keepStatus) SetStatus("");
        _contentHost.Children.Clear();
        try
        {
            if (tab == "mcp") await RenderMcpTabAsync();
            else if (tab == "skills") await RenderSkillsTabAsync();
            else if (tab == "rules") await RenderRulesTabAsync();
            else if (tab == "import") await RenderImportTabAsync();
            else await RenderKbTabAsync();
        }
        catch (Exception ex)
        {
            SetStatus("加载失败：" + ex.Message, error: true);
        }
    }

    private async Task RenderMcpTabAsync()
    {
        var data = await _engine.GetAsync("/api/mcp");
        var servers = data["servers"]?.AsArray() ?? new JsonArray();
        var templates = data["templates"]?.AsArray() ?? new JsonArray();

        var topDock = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var jumpImportBtn = UiTheme.CreatePillButton("📥 从 Claude / Cursor / Codex 一键导入 →", lagoon: true);
        jumpImportBtn.Padding = new Thickness(10, 3.5, 10, 3.5);
        jumpImportBtn.FontSize = 11.4;
        jumpImportBtn.Click += async (_, _) => await SwitchTabAsync("import");
        DockPanel.SetDock(jumpImportBtn, Dock.Right);
        topDock.Children.Add(jumpImportBtn);
        topDock.Children.Add(new TextBlock
        {
            Text = "兼容挂载 Stdio 本地进程、Streamable HTTP 与 SSE 远程 MCP 服务，启用后自动接入全部模型工具链。",
            FontSize = 12,
            Foreground = UiTheme.InkSecondary,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 12, 0),
        });
        _contentHost.Children.Add(topDock);

        // 模板一键填充栏
        var tplPanel = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
        tplPanel.Children.Add(new TextBlock
        {
            Text = "常用模板：",
            FontSize = 11.5,
            Foreground = UiTheme.InkMuted,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 4),
        });

        string editingId = "";
        var nameBox = UiTheme.CreateInput("服务名称（如 GitHub / SQLite / 远程检索）");
        var transportCombo = new ComboBox { Padding = new Thickness(8, 5, 8, 5) };
        transportCombo.Items.Add(new ComboBoxItem { Content = "Stdio 本地进程", Tag = "stdio" });
        transportCombo.Items.Add(new ComboBoxItem { Content = "Streamable HTTP 远程服务", Tag = "http" });
        transportCombo.Items.Add(new ComboBoxItem { Content = "SSE 远程服务", Tag = "sse" });
        transportCombo.SelectedIndex = 0;

        var cmdBox = UiTheme.CreateInput("启动命令（如 npx / uvx / python）");
        var argsBox = UiTheme.CreateInput("启动参数（空格分隔，支持 ${workspaceFolder} 占位符）");
        var cwdBox = UiTheme.CreateInput("可选工作目录 cwd（留空默认当前工作区）");
        var envBox = UiTheme.CreateInput("可选环境变量（每行 KEY=VALUE，支持 ${ENV_NAME} 引用，留空跳过）", multiline: true);
        envBox.Height = 48;

        var urlBox = UiTheme.CreateInput("远程 MCP 服务地址（https://... 或 http://127.0.0.1:...）");
        var headersBox = UiTheme.CreateInput("可选 HTTP 请求头（每行 Header: Value，如 Authorization: Bearer ${TOKEN}）", multiline: true);
        headersBox.Height = 48;

        var stdioPanel = new StackPanel();
        var cmdRow = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        cmdRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        cmdRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        cmdRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.6, GridUnitType.Star) });
        Grid.SetColumn(cmdBox, 0);
        Grid.SetColumn(argsBox, 2);
        cmdRow.Children.Add(cmdBox);
        cmdRow.Children.Add(argsBox);
        cwdBox.Margin = new Thickness(0, 0, 0, 6);
        envBox.Margin = new Thickness(0, 0, 0, 6);
        stdioPanel.Children.Add(cmdRow);
        stdioPanel.Children.Add(cwdBox);
        stdioPanel.Children.Add(envBox);

        var remotePanel = new StackPanel { Visibility = Visibility.Collapsed };
        urlBox.Margin = new Thickness(0, 0, 0, 6);
        headersBox.Margin = new Thickness(0, 0, 0, 6);
        remotePanel.Children.Add(urlBox);
        remotePanel.Children.Add(headersBox);

        void SyncTransportFields()
        {
            string tr = (transportCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "stdio";
            bool isRemote = tr is "http" or "sse";
            stdioPanel.Visibility = isRemote ? Visibility.Collapsed : Visibility.Visible;
            remotePanel.Visibility = isRemote ? Visibility.Visible : Visibility.Collapsed;
        }
        transportCombo.SelectionChanged += (_, _) => SyncTransportFields();

        foreach (var t in templates.OfType<JsonObject>())
        {
            string tName = t["name"]?.GetValue<string>() ?? "";
            string tTr = t["transport"]?.GetValue<string>() ?? "stdio";
            string tCmd = t["command"]?.GetValue<string>() ?? "";
            string tUrl = t["url"]?.GetValue<string>() ?? "";
            string tArgs = string.Join(" ", (t["args"]?.AsArray() ?? new JsonArray()).Select(x => x?.GetValue<string>() ?? ""));
            var envObj = t["env"]?.AsObject();
            string tEnv = envObj != null ? string.Join("\n", envObj.Select(kv => $"{kv.Key}={kv.Value?.GetValue<string>() ?? ""}")) : "";
            var btn = UiTheme.CreatePillButton("＋ " + tName, lagoon: true);
            btn.Padding = new Thickness(9, 3, 9, 3);
            btn.FontSize = 11.2;
            btn.Margin = new Thickness(0, 0, 6, 4);
            btn.Click += (_, _) =>
            {
                editingId = "";
                nameBox.Text = tName;
                transportCombo.SelectedIndex = tTr == "http" ? 1 : (tTr == "sse" ? 2 : 0);
                cmdBox.Text = tCmd;
                argsBox.Text = tArgs;
                envBox.Text = tEnv;
                urlBox.Text = tUrl;
                SyncTransportFields();
                SetStatus($"已填入模板「{tName}」，核对路径或令牌后点击保存。");
            };
            tplPanel.Children.Add(btn);
        }
        _contentHost.Children.Add(tplPanel);

        // 新增/编辑 MCP 表单卡
        var formCard = new Border
        {
            Background = UiTheme.CardSoft,
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(12),
            Margin = new Thickness(0, 0, 0, 12),
        };
        var fStack = new StackPanel();
        var row1 = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        row1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.4, GridUnitType.Star) });
        row1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        row1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(nameBox, 0);
        Grid.SetColumn(transportCombo, 2);
        row1.Children.Add(nameBox);
        row1.Children.Add(transportCombo);
        fStack.Children.Add(row1);
        fStack.Children.Add(stdioPanel);
        fStack.Children.Add(remotePanel);

        var addBtn = UiTheme.CreatePillButton("＋ 保存并启用 MCP 服务", primary: true);
        addBtn.HorizontalAlignment = HorizontalAlignment.Right;
        addBtn.Click += async (_, _) =>
        {
            try
            {
                string tr = (transportCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "stdio";
                var envMap = new JsonObject();
                foreach (var ln in envBox.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                {
                    int eq = ln.IndexOf('=');
                    if (eq > 0) envMap[ln[..eq].Trim()] = ln[(eq + 1)..].Trim();
                }
                var hdrMap = new JsonObject();
                foreach (var ln in headersBox.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                {
                    int sep = ln.IndexOf(':');
                    if (sep <= 0) sep = ln.IndexOf('=');
                    if (sep > 0) hdrMap[ln[..sep].Trim()] = ln[(sep + 1)..].Trim();
                }
                var bodyObj = new JsonObject
                {
                    ["action"] = "upsert",
                    ["name"] = nameBox.Text.Trim(),
                    ["transport"] = tr,
                    ["command"] = cmdBox.Text.Trim(),
                    ["args"] = argsBox.Text.Trim(),
                    ["cwd"] = cwdBox.Text.Trim(),
                    ["url"] = urlBox.Text.Trim(),
                    ["env"] = envMap,
                    ["headers"] = hdrMap,
                    ["enabled"] = true,
                };
                if (!string.IsNullOrEmpty(editingId)) bodyObj["id"] = editingId;
                await _engine.PostAsync("/api/mcp", bodyObj);
                SetStatus("✓ 已保存 MCP 服务，点击「探测工具」即可发现并载入其全部工具。");
                await SwitchTabAsync("mcp", keepStatus: true);
            }
            catch (Exception ex) { SetStatus(ex.Message, error: true); }
        };
        fStack.Children.Add(addBtn);
        formCard.Child = fStack;
        _contentHost.Children.Add(formCard);

        if (servers.Count == 0)
        {
            _contentHost.Children.Add(new TextBlock
            {
                Text = "尚未挂载外部 MCP 服务。你可以直接填表添加，或切到「一键导入插件」自动迁入本机已有的 Claude / Cursor / Codex 插件。",
                FontSize = 12,
                Foreground = UiTheme.InkMuted,
                Margin = new Thickness(4, 4, 4, 8),
            });
            return;
        }

        foreach (var s in servers.OfType<JsonObject>())
        {
            string sid = s["id"]?.GetValue<string>() ?? "";
            string sname = s["name"]?.GetValue<string>() ?? sid;
            bool enabled = s["enabled"]?.GetValue<bool>() ?? true;
            string tr = (s["transport"]?.GetValue<string>() ?? "stdio").ToLowerInvariant();
            string src = s["source"]?.GetValue<string>() ?? "custom";
            string addrLine = tr is "http" or "sse"
                ? (s["url"]?.GetValue<string>() ?? "")
                : $"{s["command"]?.GetValue<string>()} {string.Join(" ", (s["args"]?.AsArray() ?? new JsonArray()).Select(x => x?.GetValue<string>() ?? ""))}".Trim();
            int toolCnt = s["cached_tools"]?.AsArray()?.Count ?? s["tool_count"]?.GetValue<int>() ?? 0;
            string lastErr = s["last_error"]?.GetValue<string>() ?? "";

            var itemCard = new Border
            {
                Background = UiTheme.CardWhite,
                BorderBrush = enabled ? UiTheme.BrushHex("#4E4296") : UiTheme.LineBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(12, 9, 12, 9),
                Margin = new Thickness(0, 0, 0, 8),
            };
            var dock = new DockPanel();
            var rightActs = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

            var chk = new CheckBox { Content = "启用", IsChecked = enabled, Foreground = UiTheme.InkSecondary, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
            chk.Click += async (_, _) =>
            {
                try
                {
                    await _engine.PostAsync("/api/mcp", new JsonObject { ["action"] = "toggle", ["id"] = sid, ["enabled"] = chk.IsChecked == true });
                    await SwitchTabAsync("mcp");
                }
                catch (Exception ex) { SetStatus(ex.Message, error: true); }
            };
            var editBtn = UiTheme.CreatePillButton("编辑", quiet: true);
            editBtn.Padding = new Thickness(8, 3, 8, 3);
            editBtn.Margin = new Thickness(0, 0, 6, 0);
            editBtn.Click += (_, _) =>
            {
                editingId = sid;
                nameBox.Text = sname;
                transportCombo.SelectedIndex = tr == "http" ? 1 : (tr == "sse" ? 2 : 0);
                cmdBox.Text = s["command"]?.GetValue<string>() ?? "";
                argsBox.Text = string.Join(" ", (s["args"]?.AsArray() ?? new JsonArray()).Select(x => x?.GetValue<string>() ?? ""));
                cwdBox.Text = s["cwd"]?.GetValue<string>() ?? "";
                urlBox.Text = s["url"]?.GetValue<string>() ?? "";
                envBox.Text = "";
                headersBox.Text = "";
                SyncTransportFields();
                SetStatus($"正在编辑「{sname}」（环境变量或请求头留空将自动保留原有凭据）。");
            };
            var probeBtn = UiTheme.CreatePillButton("探测工具", lagoon: true);
            probeBtn.Padding = new Thickness(9, 3, 9, 3);
            probeBtn.Margin = new Thickness(0, 0, 6, 0);
            probeBtn.Click += async (_, _) =>
            {
                SetStatus($"正在连接并探测 MCP「{sname}」的工具列表…");
                try
                {
                    var pr = await _engine.PostAsync("/api/mcp", new JsonObject { ["action"] = "probe", ["id"] = sid });
                    int n = pr["tools"]?.AsArray()?.Count ?? 0;
                    SetStatus($"✓ 探测成功：发现 {n} 个可用 MCP 工具，已自动接入全部角色工具链。");
                    await SwitchTabAsync("mcp", keepStatus: true);
                }
                catch (Exception ex) { SetStatus(ex.Message, error: true); }
            };
            var delBtn = UiTheme.CreatePillButton("删除", danger: true);
            delBtn.Padding = new Thickness(8, 3, 8, 3);
            delBtn.Click += async (_, _) =>
            {
                await _engine.PostAsync("/api/mcp", new JsonObject { ["action"] = "delete", ["id"] = sid });
                await SwitchTabAsync("mcp");
            };
            rightActs.Children.Add(chk);
            rightActs.Children.Add(editBtn);
            rightActs.Children.Add(probeBtn);
            rightActs.Children.Add(delBtn);
            DockPanel.SetDock(rightActs, Dock.Right);
            dock.Children.Add(rightActs);

            var leftInfo = new StackPanel();
            var titleRow = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
            titleRow.Children.Add(new TextBlock { Text = sname, FontSize = 13, FontWeight = FontWeights.Bold, Foreground = UiTheme.InkPrimary, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center });
            var trBadge = UiTheme.CreateBadge(tr.ToUpperInvariant(), UiTheme.BrushHex("#171E30"), UiTheme.BrushHex("#93C5FD"));
            trBadge.Margin = new Thickness(0, 0, 6, 0);
            titleRow.Children.Add(trBadge);
            if (!string.IsNullOrEmpty(src) && src != "custom")
            {
                var srcBadge = UiTheme.CreateBadge("来源：" + src, UiTheme.BrushHex("#1D192B"), UiTheme.BrushHex("#C4B5FD"));
                srcBadge.Margin = new Thickness(0, 0, 6, 0);
                titleRow.Children.Add(srcBadge);
            }
            titleRow.Children.Add(UiTheme.CreateBadge(toolCnt > 0 ? $"已发现 {toolCnt} 个工具" : "未探测", UiTheme.SpruceSoft, toolCnt > 0 ? UiTheme.Lagoon : UiTheme.InkMuted));
            leftInfo.Children.Add(titleRow);
            leftInfo.Children.Add(new TextBlock { Text = addrLine, FontFamily = UiTheme.MonoFont, FontSize = 11, Foreground = UiTheme.InkMuted, Margin = new Thickness(0, 3, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis });
            if (!string.IsNullOrEmpty(lastErr))
            {
                leftInfo.Children.Add(new TextBlock { Text = "最近错误：" + lastErr, FontSize = 11, Foreground = UiTheme.DangerText, Margin = new Thickness(0, 2, 0, 0), TextWrapping = TextWrapping.Wrap });
            }
            dock.Children.Add(leftInfo);
            itemCard.Child = dock;
            _contentHost.Children.Add(itemCard);
        }
    }

    private async Task RenderSkillsTabAsync()
    {
        var data = await _engine.GetAsync("/api/agent-skills");
        var skills = data["skills"]?.AsArray() ?? new JsonArray();

        _contentHost.Children.Add(new TextBlock
        {
            Text = "兼容标准 SKILL.md（含 YAML frontmatter、$ARGUMENTS 传参与 scripts/references 目录），支持自动识别工作区 .claude/skills、.claude/commands 与 .cursor/skills。输入 /技能ID 调用，或勾选「常驻」。",
            FontSize = 12,
            Foreground = UiTheme.InkSecondary,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 10),
        });

        var formCard = new Border
        {
            Background = UiTheme.CardSoft,
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(12),
            Margin = new Thickness(0, 0, 0, 12),
        };
        var fs = new StackPanel();
        var r1 = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        r1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });
        r1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        r1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var idBox = UiTheme.CreateInput("短命令 ID（如 weekly-report）");
        var nameBox = UiTheme.CreateInput("技能名称（如 周报提纯模板）");
        Grid.SetColumn(idBox, 0);
        Grid.SetColumn(nameBox, 2);
        r1.Children.Add(idBox);
        r1.Children.Add(nameBox);
        var promptBox = UiTheme.CreateInput("填写完整执行指令（支持使用 $ARGUMENTS 接收用户输入参数）…", multiline: true);
        promptBox.Height = 64;
        promptBox.Margin = new Thickness(0, 0, 0, 8);
        var saveBtn = UiTheme.CreatePillButton("＋ 保存自定义技能", primary: true);
        saveBtn.HorizontalAlignment = HorizontalAlignment.Right;
        saveBtn.Click += async (_, _) =>
        {
            try
            {
                await _engine.PostAsync("/api/agent-skills", new JsonObject
                {
                    ["action"] = "upsert",
                    ["id"] = idBox.Text.Trim(),
                    ["name"] = nameBox.Text.Trim(),
                    ["description"] = "用户自定义技能",
                    ["prompt"] = promptBox.Text.Trim(),
                });
                SetStatus("✓ 已保存自定义技能。");
                await SwitchTabAsync("skills", keepStatus: true);
            }
            catch (Exception ex) { SetStatus(ex.Message, error: true); }
        };
        fs.Children.Add(r1);
        fs.Children.Add(promptBox);
        fs.Children.Add(saveBtn);
        formCard.Child = fs;
        _contentHost.Children.Add(formCard);

        foreach (var sk in skills.OfType<JsonObject>())
        {
            string sid = sk["id"]?.GetValue<string>() ?? "";
            string sname = sk["name"]?.GetValue<string>() ?? sid;
            string sdesc = sk["description"]?.GetValue<string>() ?? "";
            string ssrc = sk["source"]?.GetValue<string>() ?? "";
            bool alwaysOn = sk["always_on"]?.GetValue<bool>() ?? false;
            bool builtin = sk["builtin"]?.GetValue<bool>() ?? false;
            bool fromWs = sk["workspace"]?.GetValue<bool>() ?? false;
            int scriptCnt = sk["scripts"]?.AsArray()?.Count ?? 0;
            int refCnt = sk["references"]?.AsArray()?.Count ?? 0;

            var card = new Border
            {
                Background = UiTheme.CardWhite,
                BorderBrush = alwaysOn ? UiTheme.BrushHex("#6D5DFB") : UiTheme.LineBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(12, 9, 12, 9),
                Margin = new Thickness(0, 0, 0, 7),
            };
            var dock = new DockPanel();
            var acts = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var chk = new CheckBox { Content = "常驻", IsChecked = alwaysOn, Foreground = UiTheme.InkSecondary, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
            chk.Click += async (_, _) =>
            {
                await _engine.PostAsync("/api/agent-skills", new JsonObject { ["action"] = "toggle", ["id"] = sid, ["always_on"] = chk.IsChecked == true });
                await SwitchTabAsync("skills");
            };
            acts.Children.Add(chk);
            if (_onInsertPrompt != null)
            {
                var useBtn = UiTheme.CreatePillButton("插入 /" + sid, lagoon: true);
                useBtn.Padding = new Thickness(9, 3, 9, 3);
                useBtn.Margin = new Thickness(0, 0, 6, 0);
                useBtn.Click += (_, _) =>
                {
                    _onInsertPrompt($"/{sid} ");
                    Close();
                };
                acts.Children.Add(useBtn);
            }
            if (!builtin && !fromWs)
            {
                var delBtn = UiTheme.CreatePillButton("删除", danger: true);
                delBtn.Padding = new Thickness(8, 3, 8, 3);
                delBtn.Click += async (_, _) =>
                {
                    await _engine.PostAsync("/api/agent-skills", new JsonObject { ["action"] = "delete", ["id"] = sid });
                    await SwitchTabAsync("skills");
                };
                acts.Children.Add(delBtn);
            }
            DockPanel.SetDock(acts, Dock.Right);
            dock.Children.Add(acts);

            var info = new StackPanel();
            var tr = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
            tr.Children.Add(UiTheme.CreateBadge("/" + sid, UiTheme.SpruceSoft, UiTheme.Lagoon));
            tr.Children.Add(new TextBlock { Text = sname, FontSize = 13, FontWeight = FontWeights.Bold, Foreground = UiTheme.InkPrimary, Margin = new Thickness(8, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center });
            if (fromWs)
            {
                var wb = UiTheme.CreateBadge("工作区自动发现", UiTheme.BrushHex("#132620"), UiTheme.BrushHex("#6EE7B7"));
                wb.Margin = new Thickness(0, 0, 6, 0);
                tr.Children.Add(wb);
            }
            else if (!string.IsNullOrEmpty(ssrc) && ssrc is not ("builtin" or "custom"))
            {
                var sb = UiTheme.CreateBadge("来自 " + ssrc, UiTheme.BrushHex("#1D192B"), UiTheme.BrushHex("#C4B5FD"));
                sb.Margin = new Thickness(0, 0, 6, 0);
                tr.Children.Add(sb);
            }
            if (scriptCnt > 0 || refCnt > 0)
            {
                tr.Children.Add(UiTheme.CreateBadge($"附带 {scriptCnt} 脚本 / {refCnt} 文档", UiTheme.CardSoft, UiTheme.InkMuted));
            }
            info.Children.Add(tr);
            info.Children.Add(new TextBlock { Text = sdesc, FontSize = 11.4, Foreground = UiTheme.InkSecondary, Margin = new Thickness(0, 4, 0, 0), TextWrapping = TextWrapping.Wrap });
            dock.Children.Add(info);
            card.Child = dock;
            _contentHost.Children.Add(card);
        }
    }

    private async Task RenderRulesTabAsync()
    {
        var data = await _engine.GetAsync("/api/agent-rules");
        var rules = data["rules"]?.AsArray() ?? new JsonArray();

        _contentHost.Children.Add(new TextBlock
        {
            Text = "自动兼容当前工作区内的 CLAUDE.md、AGENTS.md、.cursorrules、.cursor/rules/*.mdc 与 .claude/rules/*.md，并支持添加全局自定义规则。启用的规则会自动注入给所有 Bot。",
            FontSize = 12,
            Foreground = UiTheme.InkSecondary,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 10),
        });

        var formCard = new Border
        {
            Background = UiTheme.CardSoft,
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(12),
            Margin = new Thickness(0, 0, 0, 12),
        };
        var fs = new StackPanel();
        var r1 = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        r1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.2, GridUnitType.Star) });
        r1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        r1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var nameBox = UiTheme.CreateInput("规则名称（如 代码提交与测试规范）");
        var globsBox = UiTheme.CreateInput("可选文件匹配（如 *.py,*.cs，留空全局生效）");
        Grid.SetColumn(nameBox, 0);
        Grid.SetColumn(globsBox, 2);
        r1.Children.Add(nameBox);
        r1.Children.Add(globsBox);
        var contentBox = UiTheme.CreateInput("填写规则正文（如：修改核心逻辑前必须先补充单测，回复默认使用简体中文）…", multiline: true);
        contentBox.Height = 64;
        contentBox.Margin = new Thickness(0, 0, 0, 8);
        var saveBtn = UiTheme.CreatePillButton("＋ 添加规则", primary: true);
        saveBtn.HorizontalAlignment = HorizontalAlignment.Right;
        saveBtn.Click += async (_, _) =>
        {
            try
            {
                var globs = new JsonArray();
                foreach (var g in globsBox.Text.Split(new[] { ',', '，', ' ' }, StringSplitOptions.RemoveEmptyEntries))
                    globs.Add(g.Trim());
                await _engine.PostAsync("/api/agent-rules", new JsonObject
                {
                    ["action"] = "upsert",
                    ["name"] = nameBox.Text.Trim(),
                    ["content"] = contentBox.Text.Trim(),
                    ["globs"] = globs,
                    ["always_apply"] = globs.Count == 0,
                    ["enabled"] = true,
                });
                SetStatus("✓ 已保存项目规则。");
                await SwitchTabAsync("rules", keepStatus: true);
            }
            catch (Exception ex) { SetStatus(ex.Message, error: true); }
        };
        fs.Children.Add(r1);
        fs.Children.Add(contentBox);
        fs.Children.Add(saveBtn);
        formCard.Child = fs;
        _contentHost.Children.Add(formCard);

        if (rules.Count == 0)
        {
            _contentHost.Children.Add(new TextBlock
            {
                Text = "当前工作区未发现 CLAUDE.md / AGENTS.md / .cursorrules，也没有自定义规则。",
                FontSize = 12,
                Foreground = UiTheme.InkMuted,
                Margin = new Thickness(4, 4, 4, 8),
            });
            return;
        }

        foreach (var r in rules.OfType<JsonObject>())
        {
            string rid = r["id"]?.GetValue<string>() ?? "";
            string rname = r["name"]?.GetValue<string>() ?? rid;
            string rsrc = r["source"]?.GetValue<string>() ?? "custom";
            string rpath = r["path"]?.GetValue<string>() ?? "";
            string rbody = r["content"]?.GetValue<string>() ?? "";
            bool enabled = r["enabled"]?.GetValue<bool>() ?? true;
            bool readonlyWs = r["readonly"]?.GetValue<bool>() ?? false;
            var globs = (r["globs"]?.AsArray() ?? new JsonArray()).Select(x => x?.GetValue<string>() ?? "").Where(x => !string.IsNullOrEmpty(x)).ToList();

            var card = new Border
            {
                Background = UiTheme.CardWhite,
                BorderBrush = enabled ? UiTheme.BrushHex("#38584C") : UiTheme.LineBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(12, 9, 12, 9),
                Margin = new Thickness(0, 0, 0, 7),
            };
            var dock = new DockPanel();
            var acts = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var chk = new CheckBox { Content = "生效", IsChecked = enabled, Foreground = UiTheme.InkSecondary, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
            chk.Click += async (_, _) =>
            {
                await _engine.PostAsync("/api/agent-rules", new JsonObject { ["action"] = "toggle", ["id"] = rid, ["enabled"] = chk.IsChecked == true });
                await SwitchTabAsync("rules");
            };
            acts.Children.Add(chk);
            if (!readonlyWs)
            {
                var delBtn = UiTheme.CreatePillButton("删除", danger: true);
                delBtn.Padding = new Thickness(8, 3, 8, 3);
                delBtn.Click += async (_, _) =>
                {
                    await _engine.PostAsync("/api/agent-rules", new JsonObject { ["action"] = "delete", ["id"] = rid });
                    await SwitchTabAsync("rules");
                };
                acts.Children.Add(delBtn);
            }
            DockPanel.SetDock(acts, Dock.Right);
            dock.Children.Add(acts);

            var info = new StackPanel();
            var tr = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
            tr.Children.Add(new TextBlock { Text = rname, FontSize = 13, FontWeight = FontWeights.Bold, Foreground = UiTheme.InkPrimary, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center });
            var sb = UiTheme.CreateBadge(readonlyWs ? $"工作区 · {rsrc}" : $"来源：{rsrc}", UiTheme.BrushHex("#132620"), UiTheme.BrushHex("#6EE7B7"));
            sb.Margin = new Thickness(0, 0, 6, 0);
            tr.Children.Add(sb);
            if (globs.Count > 0)
            {
                tr.Children.Add(UiTheme.CreateBadge("范围：" + string.Join(", ", globs), UiTheme.CardSoft, UiTheme.InkMuted));
            }
            info.Children.Add(tr);
            if (!string.IsNullOrEmpty(rpath))
            {
                info.Children.Add(new TextBlock { Text = rpath, FontFamily = UiTheme.MonoFont, FontSize = 10.6, Foreground = UiTheme.InkMuted, Margin = new Thickness(0, 2, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis });
            }
            string preview = rbody.Replace("\r", "").Replace("\n", " ").Trim();
            if (preview.Length > 150) preview = preview[..150] + "…";
            info.Children.Add(new TextBlock { Text = preview, FontSize = 11.4, Foreground = UiTheme.InkSecondary, Margin = new Thickness(0, 3, 0, 0), TextWrapping = TextWrapping.Wrap });
            dock.Children.Add(info);
            card.Child = dock;
            _contentHost.Children.Add(card);
        }
    }

    private async Task RenderImportTabAsync()
    {
        var data = await _engine.GetAsync("/api/extensions/scan");
        var items = (data["items"]?.AsArray() ?? new JsonArray()).OfType<JsonObject>().ToList();
        var counts = data["counts"]?.AsObject();
        int mcpN = counts?["mcp"]?.GetValue<int>() ?? 0;
        int skillN = counts?["skill"]?.GetValue<int>() ?? 0;
        int ruleN = counts?["rule"]?.GetValue<int>() ?? 0;

        _contentHost.Children.Add(new TextBlock
        {
            Text = "只读扫描本机已安装的 Claude Code、Claude Desktop、Cursor、OpenAI Codex、Antigravity、OpenCode 与 OpenClaw 插件配置。所有敏感 Token / 密钥仅在服务端安全迁移，不在界面明文展示。",
            FontSize = 12,
            Foreground = UiTheme.InkSecondary,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 10),
        });

        var checkMap = new Dictionary<string, (CheckBox Box, bool AlreadyImported)>();

        var barCard = new Border
        {
            Background = UiTheme.CardSoft,
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(12, 9, 12, 9),
            Margin = new Thickness(0, 0, 0, 12),
        };
        var barDock = new DockPanel();
        var rightBtns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var rescanBtn = UiTheme.CreatePillButton("↻ 重新扫描", quiet: true);
        rescanBtn.Margin = new Thickness(0, 0, 6, 0);
        rescanBtn.Click += async (_, _) => await SwitchTabAsync("import");

        var selectNewBtn = UiTheme.CreatePillButton("全选新发现", lagoon: true);
        selectNewBtn.Margin = new Thickness(0, 0, 8, 0);
        selectNewBtn.Click += (_, _) =>
        {
            foreach (var kv in checkMap.Values) kv.Box.IsChecked = !kv.AlreadyImported;
        };

        var importBtn = UiTheme.CreatePillButton("导入所选插件", primary: true);
        importBtn.Click += async (_, _) =>
        {
            var keys = new JsonArray();
            foreach (var (k, v) in checkMap)
            {
                if (v.Box.IsChecked == true) keys.Add(k);
            }
            if (keys.Count == 0)
            {
                SetStatus("请先勾选至少一项要导入的 MCP 服务、技能或规则。", error: true);
                return;
            }
            importBtn.IsEnabled = false;
            try
            {
                var res = await _engine.PostAsync("/api/extensions/import", new JsonObject { ["item_keys"] = keys });
                int tot = res["total_imported"]?.GetValue<int>() ?? 0;
                var errs = res["imported"]?["errors"]?.AsArray();
                string errNote = (errs != null && errs.Count > 0) ? $"（{errs.Count} 项跳过）" : "";
                SetStatus($"✓ 已成功安全导入 {tot} 项外部插件/技能/规则{errNote}！现在即可在全部 Bot 中直接使用。");
                await SwitchTabAsync("import", keepStatus: true);
            }
            catch (Exception ex) { SetStatus("导入失败：" + ex.Message, error: true); }
            finally { importBtn.IsEnabled = true; }
        };

        rightBtns.Children.Add(rescanBtn);
        rightBtns.Children.Add(selectNewBtn);
        rightBtns.Children.Add(importBtn);
        DockPanel.SetDock(rightBtns, Dock.Right);
        barDock.Children.Add(rightBtns);

        barDock.Children.Add(new TextBlock
        {
            Text = $"扫描完成：共发现 {items.Count} 项（MCP 服务 {mcpN} 个 · 技能 {skillN} 个 · 规则 {ruleN} 条）",
            FontSize = 12.2,
            FontWeight = FontWeights.SemiBold,
            Foreground = UiTheme.InkPrimary,
            VerticalAlignment = VerticalAlignment.Center,
        });
        barCard.Child = barDock;
        _contentHost.Children.Add(barCard);

        if (items.Count == 0)
        {
            _contentHost.Children.Add(new TextBlock
            {
                Text = "暂未在本机常见目录中检测到其他 Agent 的 MCP 或技能配置文件。",
                FontSize = 12.2,
                Foreground = UiTheme.InkMuted,
                Margin = new Thickness(4, 8, 4, 8),
            });
            return;
        }

        // 按来源分组展示（Claude Code / Cursor / Codex / Antigravity / OpenCode / OpenClaw ...）
        foreach (var grp in items.GroupBy(x => x["source_label"]?.GetValue<string>() ?? "其他来源"))
        {
            var headerRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2, 6, 0, 6) };
            headerRow.Children.Add(new TextBlock
            {
                Text = grp.Key,
                FontSize = 13.2,
                FontWeight = FontWeights.SemiBold,
                Foreground = UiTheme.InkPrimary,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0),
            });
            headerRow.Children.Add(UiTheme.CreateBadge($"{grp.Count()} 项", UiTheme.CardSoft, UiTheme.InkSecondary));
            _contentHost.Children.Add(headerRow);

            foreach (var it in grp)
            {
                string key = it["item_key"]?.GetValue<string>() ?? "";
                string kind = it["kind"]?.GetValue<string>() ?? "mcp";
                string name = it["name"]?.GetValue<string>() ?? key;
                string desc = it["description"]?.GetValue<string>() ?? "";
                bool already = it["already_imported"]?.GetValue<bool>() ?? false;
                bool hasSecrets = it["has_secrets"]?.GetValue<bool>() ?? false;

                var card = new Border
                {
                    Background = already ? UiTheme.BrushHex("#0F1716") : UiTheme.CardWhite,
                    BorderBrush = already ? UiTheme.BrushHex("#20493C") : UiTheme.LineBorder,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(10),
                    Padding = new Thickness(11, 8, 11, 8),
                    Margin = new Thickness(0, 0, 0, 6),
                };
                var dock = new DockPanel();
                var chk = new CheckBox
                {
                    IsChecked = !already,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 10, 0),
                };
                checkMap[key] = (chk, already);
                DockPanel.SetDock(chk, Dock.Left);
                dock.Children.Add(chk);

                var statusPill = UiTheme.CreateBadge(
                    already ? "✓ 已导入" : "新发现",
                    already ? UiTheme.BrushHex("#14352A") : UiTheme.BrushHex("#171E30"),
                    already ? UiTheme.BrushHex("#6EE7B7") : UiTheme.BrushHex("#93C5FD"));
                statusPill.VerticalAlignment = VerticalAlignment.Center;
                DockPanel.SetDock(statusPill, Dock.Right);
                dock.Children.Add(statusPill);

                var info = new StackPanel { Margin = new Thickness(0, 0, 10, 0) };
                var tr = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
                string kindLbl = kind == "mcp" ? "MCP" : (kind == "skill" ? "技能" : "规则");
                var kindBg = kind == "mcp" ? UiTheme.BrushHex("#1E1B36") : (kind == "skill" ? UiTheme.SpruceSoft : UiTheme.BrushHex("#241F14"));
                var kindFg = kind == "mcp" ? UiTheme.BrushHex("#C4B5FD") : (kind == "skill" ? UiTheme.Lagoon : UiTheme.AmberText);
                var kb = UiTheme.CreateBadge(kindLbl, kindBg, kindFg);
                kb.Margin = new Thickness(0, 0, 7, 0);
                tr.Children.Add(kb);
                tr.Children.Add(new TextBlock { Text = name, FontSize = 12.6, FontWeight = FontWeights.SemiBold, Foreground = UiTheme.InkPrimary, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
                if (hasSecrets)
                {
                    tr.Children.Add(UiTheme.CreateBadge("🔒 含密钥（服务端安全迁入）", UiTheme.CardSoft, UiTheme.InkMuted));
                }
                info.Children.Add(tr);
                if (!string.IsNullOrEmpty(desc))
                {
                    info.Children.Add(new TextBlock
                    {
                        Text = desc,
                        FontSize = 11.2,
                        Foreground = UiTheme.InkMuted,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        Margin = new Thickness(0, 3, 0, 0),
                    });
                }
                dock.Children.Add(info);
                card.Child = dock;
                _contentHost.Children.Add(card);
            }
        }
    }

    private async Task RenderKbTabAsync()
    {
        var data = await _engine.GetAsync("/api/knowledge");
        var sources = data["sources"]?.AsArray() ?? new JsonArray();

        _contentHost.Children.Add(new TextBlock
        {
            Text = "基于本机 SQLite FTS5 建立离线文档与代码全文索引（支持 PDF / Word / Excel / Markdown / 源码）。建库后 Agent 可自动调用 knowledge_search，也可在聊天中输入 @kb:关键词 精准召回。",
            FontSize = 12,
            Foreground = UiTheme.InkSecondary,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 10),
        });

        var topBar = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var addDirBtn = UiTheme.CreatePillButton("＋ 添加本地文件夹建库…", primary: true);
        addDirBtn.Click += async (_, _) =>
        {
            var dlg = new OpenFolderDialog { Title = "选择要加入本地知识库（RAG）的目录" };
            if (dlg.ShowDialog(this) == true && !string.IsNullOrWhiteSpace(dlg.FolderName))
            {
                SetStatus("正在扫描并建立 SQLite FTS5 本地全文索引…");
                try
                {
                    var res = await _engine.PostAsync("/api/knowledge", new JsonObject { ["action"] = "add", ["path"] = dlg.FolderName });
                    var st = res["stats"]?.AsObject();
                    SetStatus($"✓ 索引完成：{st?["files"]?.GetValue<int>() ?? 0} 个文件，{st?["chunks"]?.GetValue<int>() ?? 0} 个检索片段。");
                    await SwitchTabAsync("kb", keepStatus: true);
                }
                catch (Exception ex) { SetStatus(ex.Message, error: true); }
            }
        };
        var reindexAllBtn = UiTheme.CreatePillButton("↻ 全部增量更新", lagoon: true);
        reindexAllBtn.Margin = new Thickness(8, 0, 0, 0);
        reindexAllBtn.Click += async (_, _) =>
        {
            SetStatus("正在增量刷新全部知识库目录…");
            var res = await _engine.PostAsync("/api/knowledge", new JsonObject { ["action"] = "reindex" });
            var st = res["stats"]?.AsObject();
            SetStatus($"✓ 增量刷新完成：共 {st?["files"]?.GetValue<int>() ?? 0} 个文件 / {st?["chunks"]?.GetValue<int>() ?? 0} 个片段。");
            await SwitchTabAsync("kb", keepStatus: true);
        };
        var leftBtns = new StackPanel { Orientation = Orientation.Horizontal };
        leftBtns.Children.Add(addDirBtn);
        leftBtns.Children.Add(reindexAllBtn);
        topBar.Children.Add(leftBtns);
        _contentHost.Children.Add(topBar);

        foreach (var src in sources.OfType<JsonObject>())
        {
            string sid = src["id"]?.GetValue<string>() ?? "";
            string sname = src["name"]?.GetValue<string>() ?? "";
            string spath = src["path"]?.GetValue<string>() ?? "";
            int fc = src["file_count"]?.GetValue<int>() ?? 0;
            int cc = src["chunk_count"]?.GetValue<int>() ?? 0;

            var card = new Border
            {
                Background = UiTheme.CardWhite,
                BorderBrush = UiTheme.LineBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(12, 9, 12, 9),
                Margin = new Thickness(0, 0, 0, 7),
            };
            var dock = new DockPanel();
            var delBtn = UiTheme.CreatePillButton("移除", danger: true);
            delBtn.Padding = new Thickness(8, 3, 8, 3);
            delBtn.VerticalAlignment = VerticalAlignment.Center;
            delBtn.Click += async (_, _) =>
            {
                await _engine.PostAsync("/api/knowledge", new JsonObject { ["action"] = "remove", ["id"] = sid });
                await SwitchTabAsync("kb");
            };
            DockPanel.SetDock(delBtn, Dock.Right);
            dock.Children.Add(delBtn);

            var inf = new StackPanel();
            var tr = new StackPanel { Orientation = Orientation.Horizontal };
            tr.Children.Add(new TextBlock { Text = "📁 " + sname, FontSize = 13, FontWeight = FontWeights.Bold, Foreground = UiTheme.InkPrimary, Margin = new Thickness(0, 0, 8, 0) });
            tr.Children.Add(UiTheme.CreateBadge($"{fc} 文件 · {cc} 片段", UiTheme.SpruceSoft, UiTheme.Lagoon));
            inf.Children.Add(tr);
            inf.Children.Add(new TextBlock { Text = spath, FontFamily = UiTheme.MonoFont, FontSize = 11, Foreground = UiTheme.InkMuted, Margin = new Thickness(0, 3, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis });
            dock.Children.Add(inf);
            card.Child = dock;
            _contentHost.Children.Add(card);
        }

        // 在线检索测试栏
        var searchBox = UiTheme.CreateInput("测试检索知识库关键词（如：权限、架构、合同条款）…");
        var searchBtn = UiTheme.CreatePillButton("🔍 测试召回", lagoon: true);
        searchBtn.Margin = new Thickness(8, 0, 0, 0);
        var hitsStack = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        searchBtn.Click += async (_, _) =>
        {
            hitsStack.Children.Clear();
            string q = searchBox.Text.Trim();
            if (string.IsNullOrEmpty(q)) return;
            var res = await _engine.PostAsync("/api/knowledge", new JsonObject { ["action"] = "search", ["query"] = q, ["top_k"] = 5 });
            var hits = res["hits"]?.AsArray() ?? new JsonArray();
            if (hits.Count == 0)
            {
                hitsStack.Children.Add(new TextBlock { Text = "未检索到匹配片段。", FontSize = 11.5, Foreground = UiTheme.InkMuted });
                return;
            }
            foreach (var h in hits.OfType<JsonObject>())
            {
                var hb = new Border
                {
                    Background = UiTheme.CardSoft,
                    BorderBrush = UiTheme.LineBorder,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(10),
                    Padding = new Thickness(10, 7, 10, 7),
                    Margin = new Thickness(0, 0, 0, 6),
                };
                var hs = new StackPanel();
                hs.Children.Add(new TextBlock { Text = $"{h["source"]?.GetValue<string>()} / {h["rel_path"]?.GetValue<string>()}", FontSize = 11.4, FontWeight = FontWeights.SemiBold, Foreground = UiTheme.Lagoon });
                hs.Children.Add(new TextBlock { Text = h["content"]?.GetValue<string>() ?? "", FontSize = 11.4, Foreground = UiTheme.InkSecondary, TextWrapping = TextWrapping.Wrap, MaxHeight = 68, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 3, 0, 0) });
                hb.Child = hs;
                hitsStack.Children.Add(hb);
            }
        };
        var sDock = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        DockPanel.SetDock(searchBtn, Dock.Right);
        sDock.Children.Add(searchBtn);
        sDock.Children.Add(searchBox);
        _contentHost.Children.Add(sDock);
        _contentHost.Children.Add(hitsStack);
    }
}

// =========================================================================
// 2. 定时自动化与文件夹监听值守中心
// =========================================================================
public sealed class AutomationCenterDialog : Window
{
    private readonly EngineClient _engine;
    private readonly JsonArray _roles;
    private readonly StackPanel _jobsHost = new();
    private readonly TextBlock _statusText;

    public AutomationCenterDialog(EngineClient engine, JsonArray roles)
    {
        _engine = engine;
        _roles = roles;
        var (_, body) = StarryDialogChrome.WrapWindow(this, "定时与自动化", 840, 680);

        body.Children.Add(new TextBlock
        {
            Text = "让 Agent 定时值守或监听本机文件夹：支持每日定时出简报、按间隔巡检、5 段 Cron、以及「目录新增 PDF/文档自动分析入档」。",
            FontSize = 12,
            Foreground = UiTheme.InkSecondary,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 10),
        });

        _statusText = new TextBlock { FontSize = 11.8, Foreground = UiTheme.Lagoon, Margin = new Thickness(0, 0, 0, 8), Visibility = Visibility.Collapsed };
        body.Children.Add(_statusText);

        // 新建自动化任务卡
        var formCard = new Border
        {
            Background = UiTheme.CardSoft,
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(12),
            Margin = new Thickness(0, 0, 0, 12),
        };
        var fs = new StackPanel();

        var r1 = new Grid { Margin = new Thickness(0, 0, 0, 7) };
        r1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        r1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        r1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(145) });
        r1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        r1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(145) });
        r1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        r1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(140) });

        var nameBox = UiTheme.CreateInput("任务名称（如 每日早间 AI 简报 / 发票目录监听）");
        var triggerCombo = new ComboBox { Padding = new Thickness(8, 5, 8, 5) };
        triggerCombo.Items.Add(new ComboBoxItem { Content = "每日定时", Tag = "daily" });
        triggerCombo.Items.Add(new ComboBoxItem { Content = "间隔轮询", Tag = "interval" });
        triggerCombo.Items.Add(new ComboBoxItem { Content = "文件夹监听", Tag = "watch_folder" });
        triggerCombo.Items.Add(new ComboBoxItem { Content = "Cron 表达式", Tag = "cron" });
        triggerCombo.SelectedIndex = 0;

        var roleCombo = new ComboBox { Padding = new Thickness(8, 5, 8, 5) };
        foreach (var r in _roles.OfType<JsonObject>())
        {
            roleCombo.Items.Add(new ComboBoxItem { Content = r["name"]?.GetValue<string>() ?? "总管", Tag = r["id"]?.GetValue<string>() ?? "lead" });
        }
        if (roleCombo.Items.Count > 0) roleCombo.SelectedIndex = 0;

        var modeCombo = new ComboBox { Padding = new Thickness(8, 5, 8, 5) };
        modeCombo.Items.Add(new ComboBoxItem { Content = "标准执行", Tag = "chat" });
        modeCombo.Items.Add(new ComboBoxItem { Content = "⚡ dsv4.1 并发", Tag = "fanout" });
        modeCombo.SelectedIndex = 0;

        Grid.SetColumn(nameBox, 0);
        Grid.SetColumn(triggerCombo, 2);
        Grid.SetColumn(roleCombo, 4);
        Grid.SetColumn(modeCombo, 6);
        r1.Children.Add(nameBox);
        r1.Children.Add(triggerCombo);
        r1.Children.Add(roleCombo);
        r1.Children.Add(modeCombo);
        fs.Children.Add(r1);

        var paramDock = new DockPanel { Margin = new Thickness(0, 0, 0, 7) };
        var paramBox = UiTheme.CreateInput("每日时间 HH:MM（如 08:30）");
        paramBox.Text = "08:30";
        var pickDirBtn = UiTheme.CreatePillButton("选文件夹…", lagoon: true);
        pickDirBtn.Margin = new Thickness(8, 0, 0, 0);
        pickDirBtn.Visibility = Visibility.Collapsed;
        pickDirBtn.Click += (_, _) =>
        {
            var dlg = new OpenFolderDialog { Title = "选择要持续监听新增文件的文件夹" };
            if (dlg.ShowDialog(this) == true) paramBox.Text = dlg.FolderName;
        };
        triggerCombo.SelectionChanged += (_, _) =>
        {
            string t = (triggerCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "daily";
            pickDirBtn.Visibility = t == "watch_folder" ? Visibility.Visible : Visibility.Collapsed;
            paramBox.Tag = t switch
            {
                "daily" => "每日时间 HH:MM（如 08:30）",
                "interval" => "每隔多少分钟自动执行（如 60）",
                "cron" => "5 段 Cron 表达式（分 时 日 月 周，如 30 8 * * 1-5）",
                "watch_folder" => "点击右侧选择要监听新增文件的本地目录…",
                _ => "每日时间 HH:MM",
            };
            paramBox.Text = t switch
            {
                "daily" => "08:30",
                "interval" => "60",
                "cron" => "30 8 * * 1-5",
                "watch_folder" => "",
                _ => "08:30",
            };
        };
        DockPanel.SetDock(pickDirBtn, Dock.Right);
        paramDock.Children.Add(pickDirBtn);
        paramDock.Children.Add(paramBox);
        fs.Children.Add(paramDock);

        var promptBox = UiTheme.CreateInput("填写触发后交给 Agent 自动执行的指令（可结合 /daily-digest 或 /doc-extract 技能）…", multiline: true);
        promptBox.Height = 56;
        promptBox.Margin = new Thickness(0, 0, 0, 8);
        fs.Children.Add(promptBox);

        var addBtn = UiTheme.CreatePillButton("＋ 创建并启用后台任务", primary: true);
        addBtn.HorizontalAlignment = HorizontalAlignment.Right;
        addBtn.Click += async (_, _) =>
        {
            try
            {
                string t = (triggerCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "daily";
                var payload = new JsonObject
                {
                    ["action"] = "upsert",
                    ["name"] = nameBox.Text.Trim(),
                    ["trigger_type"] = t,
                    ["role_id"] = (roleCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "lead",
                    ["mode"] = (modeCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "chat",
                    ["prompt"] = promptBox.Text.Trim(),
                    ["enabled"] = true,
                    ["web_search"] = true,
                };
                if (t == "daily") payload["time_hhmm"] = paramBox.Text.Trim();
                else if (t == "interval") payload["interval_minutes"] = int.TryParse(paramBox.Text.Trim(), out int m) ? m : 60;
                else if (t == "cron") payload["cron_expr"] = paramBox.Text.Trim();
                else if (t == "watch_folder") payload["watch_folder"] = paramBox.Text.Trim();

                await _engine.PostAsync("/api/automations", payload);
                nameBox.Clear();
                promptBox.Clear();
                _statusText.Text = "✓ 已创建后台自动化任务，调度守护线程正在实时值守。";
                _statusText.Foreground = UiTheme.Lagoon;
                _statusText.Visibility = Visibility.Visible;
                await RefreshJobsAsync();
            }
            catch (Exception ex)
            {
                _statusText.Text = ex.Message;
                _statusText.Foreground = UiTheme.DangerText;
                _statusText.Visibility = Visibility.Visible;
            }
        };
        fs.Children.Add(addBtn);
        formCard.Child = fs;
        body.Children.Add(formCard);

        body.Children.Add(new ScrollViewer
        {
            MaxHeight = 320,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = _jobsHost,
        });

        Loaded += async (_, _) =>
        {
            if (roleCombo.Items.Count == 0)
            {
                try
                {
                    var st = await _engine.GetAsync("/api/settings");
                    foreach (var r in (st["roles"]?.AsArray() ?? new JsonArray()).OfType<JsonObject>())
                    {
                        roleCombo.Items.Add(new ComboBoxItem { Content = r["name"]?.GetValue<string>() ?? "总管", Tag = r["id"]?.GetValue<string>() ?? "lead" });
                    }
                    if (roleCombo.Items.Count > 0) roleCombo.SelectedIndex = 0;
                }
                catch { }
            }
            await RefreshJobsAsync();
        };
    }

    private async Task RefreshJobsAsync()
    {
        _jobsHost.Children.Clear();
        var data = await _engine.GetAsync("/api/automations");
        var jobs = data["jobs"]?.AsArray() ?? new JsonArray();
        if (jobs.Count == 0)
        {
            _jobsHost.Children.Add(new TextBlock { Text = "还没有后台自动化任务，可在上方 10 秒创建一个每日简报或目录监听器。", FontSize = 12, Foreground = UiTheme.InkMuted, Margin = new Thickness(4) });
            return;
        }
        foreach (var j in jobs.OfType<JsonObject>())
        {
            string jid = j["id"]?.GetValue<string>() ?? "";
            string jname = j["name"]?.GetValue<string>() ?? "";
            bool en = j["enabled"]?.GetValue<bool>() ?? true;
            string tt = j["trigger_type"]?.GetValue<string>() ?? "daily";
            string trigDesc = tt switch
            {
                "daily" => $"每日 {j["time_hhmm"]?.GetValue<string>()}",
                "interval" => $"每 {j["interval_minutes"]?.GetValue<int>() ?? 60} 分钟",
                "cron" => $"Cron: {j["cron_expr"]?.GetValue<string>()}",
                "watch_folder" => $"监听目录: {Path.GetFileName(j["watch_folder"]?.GetValue<string>() ?? "")}",
                _ => tt,
            };
            string lastSt = j["last_status"]?.GetValue<string>() ?? "idle";
            string lastSum = j["last_summary"]?.GetValue<string>() ?? "";

            var card = new Border
            {
                Background = UiTheme.CardWhite,
                BorderBrush = en ? UiTheme.BrushHex("#4E4296") : UiTheme.LineBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(12, 9, 12, 9),
                Margin = new Thickness(0, 0, 0, 7),
            };
            var dock = new DockPanel();
            var acts = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var chk = new CheckBox { Content = "值守", IsChecked = en, Foreground = UiTheme.InkSecondary, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
            chk.Click += async (_, _) =>
            {
                await _engine.PostAsync("/api/automations", new JsonObject { ["action"] = "toggle", ["id"] = jid, ["enabled"] = chk.IsChecked == true });
                await RefreshJobsAsync();
            };
            var runBtn = UiTheme.CreatePillButton("▶ 立即运行", lagoon: true);
            runBtn.Padding = new Thickness(9, 3, 9, 3);
            runBtn.Margin = new Thickness(0, 0, 6, 0);
            runBtn.Click += async (_, _) =>
            {
                await _engine.PostAsync("/api/automations", new JsonObject { ["action"] = "run_now", ["id"] = jid });
                _statusText.Text = $"✓ 已手动触发任务「{jname}」，正在后台运行。";
                _statusText.Foreground = UiTheme.Lagoon;
                _statusText.Visibility = Visibility.Visible;
                await RefreshJobsAsync();
            };
            var delBtn = UiTheme.CreatePillButton("删除", danger: true);
            delBtn.Padding = new Thickness(8, 3, 8, 3);
            delBtn.Click += async (_, _) =>
            {
                await _engine.PostAsync("/api/automations", new JsonObject { ["action"] = "delete", ["id"] = jid });
                await RefreshJobsAsync();
            };
            string lastRunId = j["last_run_id"]?.GetValue<string>() ?? "";
            acts.Children.Add(chk);
            acts.Children.Add(runBtn);
            if (!string.IsNullOrEmpty(lastRunId))
            {
                var viewBtn = UiTheme.CreatePillButton("📄 结果");
                viewBtn.Padding = new Thickness(8, 3, 8, 3);
                viewBtn.Margin = new Thickness(0, 0, 6, 0);
                string capturedRunId = lastRunId;
                string capturedName = jname;
                viewBtn.Click += async (_, _) =>
                {
                    try
                    {
                        var rData = await _engine.GetAsync($"/api/run?id={Uri.EscapeDataString(capturedRunId)}");
                        string bodyTxt = rData["result"]?.GetValue<string>() ?? rData["error"]?.GetValue<string>() ?? "任务仍在执行或尚无输出。";
                        var popWin = new Window { Owner = this };
                        var (_, pBody) = StarryDialogChrome.WrapWindow(popWin, $"📄 自动化执行结果 · {capturedName}", 680, 560);
                        pBody.Children.Add(new ScrollViewer
                        {
                            MaxHeight = 450,
                            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                            Content = UiTheme.CreateMarkdownElement(bodyTxt, UiTheme.InkPrimary, 13),
                        });
                        popWin.ShowDialog();
                    }
                    catch (Exception ex)
                    {
                        _statusText.Text = ex.Message;
                        _statusText.Foreground = UiTheme.DangerText;
                        _statusText.Visibility = Visibility.Visible;
                    }
                };
                acts.Children.Add(viewBtn);
            }
            acts.Children.Add(delBtn);
            DockPanel.SetDock(acts, Dock.Right);
            dock.Children.Add(acts);

            var inf = new StackPanel();
            var top = new StackPanel { Orientation = Orientation.Horizontal };
            top.Children.Add(new TextBlock { Text = jname, FontSize = 13, FontWeight = FontWeights.Bold, Foreground = UiTheme.InkPrimary, Margin = new Thickness(0, 0, 8, 0) });
            top.Children.Add(UiTheme.CreateBadge(trigDesc, UiTheme.SpruceSoft, UiTheme.Lagoon));
            if (lastSt != "idle")
            {
                var stBg = lastSt is "error" or "failed" ? UiTheme.DangerSoft : UiTheme.CardSoft;
                var stFg = lastSt is "error" or "failed" ? UiTheme.DangerText : UiTheme.BrushHex("#C4B5FD");
                var b = UiTheme.CreateBadge(lastSt, stBg, stFg);
                b.Margin = new Thickness(6, 0, 0, 0);
                top.Children.Add(b);
            }
            inf.Children.Add(top);
            inf.Children.Add(new TextBlock { Text = string.IsNullOrEmpty(lastSum) ? (j["prompt"]?.GetValue<string>() ?? "") : $"最近结果：{lastSum}", FontSize = 11.4, Foreground = UiTheme.InkSecondary, Margin = new Thickness(0, 4, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis });
            dock.Children.Add(inf);
            card.Child = dock;
            _jobsHost.Children.Add(card);
        }
    }
}

// =========================================================================
// 3. 安全与变更中心：文件 Diff 一键回滚 + 分级权限白名单 + 完整操作审计日志
// =========================================================================
public sealed class SafetyAndDiffDialog : Window
{
    private readonly EngineClient _engine;
    private readonly StackPanel _contentHost = new();
    private readonly TextBlock _statusText;
    private readonly Button _tabDiff;
    private readonly Button _tabPerm;
    private readonly Button _tabAudit;
    private string _activeTab;

    public SafetyAndDiffDialog(EngineClient engine, string initialTab = "diff")
    {
        _engine = engine;
        _activeTab = initialTab;
        var (_, body) = StarryDialogChrome.WrapWindow(this, "安全与回滚", 860, 690);

        var tabs = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
        _tabDiff = UiTheme.CreatePillButton("↩ 文件 Diff 与一键回滚", primary: true);
        _tabPerm = UiTheme.CreatePillButton("🛡️ 分级权限白名单");
        _tabAudit = UiTheme.CreatePillButton("📜 完整操作审计日志");
        _tabDiff.Margin = new Thickness(0, 0, 8, 0);
        _tabPerm.Margin = new Thickness(0, 0, 8, 0);
        _tabDiff.Click += async (_, _) => await SwitchTabAsync("diff");
        _tabPerm.Click += async (_, _) => await SwitchTabAsync("perm");
        _tabAudit.Click += async (_, _) => await SwitchTabAsync("audit");
        tabs.Children.Add(_tabDiff);
        tabs.Children.Add(_tabPerm);
        tabs.Children.Add(_tabAudit);
        body.Children.Add(tabs);

        _statusText = new TextBlock { FontSize = 11.8, Foreground = UiTheme.Lagoon, Margin = new Thickness(0, 0, 0, 8), Visibility = Visibility.Collapsed };
        body.Children.Add(_statusText);

        body.Children.Add(new ScrollViewer
        {
            MaxHeight = 530,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = _contentHost,
        });

        Loaded += async (_, _) => await SwitchTabAsync(_activeTab);
    }

    public async Task SwitchTabAsync(string tab, bool keepStatus = false)
    {
        _activeTab = tab;
        void Style(Button b, bool on)
        {
            b.Background = on ? UiTheme.BrushHex("#F4F4F6") : UiTheme.CardSoft;
            b.Foreground = on ? UiTheme.BrushHex("#09090B") : UiTheme.InkSecondary;
            b.BorderBrush = on ? UiTheme.BrushHex("#F4F4F6") : UiTheme.LineBorder;
        }
        Style(_tabDiff, tab == "diff");
        Style(_tabPerm, tab == "perm");
        Style(_tabAudit, tab == "audit");
        if (!keepStatus) _statusText.Visibility = Visibility.Collapsed;
        _contentHost.Children.Clear();
        try
        {
            if (tab == "diff") await RenderDiffTabAsync();
            else if (tab == "perm") await RenderPermTabAsync();
            else await RenderAuditTabAsync();
        }
        catch (Exception ex)
        {
            _statusText.Text = ex.Message;
            _statusText.Foreground = UiTheme.DangerText;
            _statusText.Visibility = Visibility.Visible;
        }
    }

    private async Task RenderDiffTabAsync()
    {
        var data = await _engine.GetAsync("/api/checkpoints");
        var cps = data["checkpoints"]?.AsArray() ?? new JsonArray();
        if (cps.Count == 0)
        {
            _contentHost.Children.Add(new TextBlock
            {
                Text = "暂无文件改动检查点。每当 Agent 修改或新建工作区文件时，系统都会在写入前自动拍下快照并生成高亮 Diff，支持随时一键整轮回滚。",
                FontSize = 12.2,
                Foreground = UiTheme.InkSecondary,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(4, 8, 4, 8),
            });
            return;
        }

        foreach (var cp in cps.OfType<JsonObject>())
        {
            string cid = cp["id"]?.GetValue<string>() ?? "";
            bool rolled = cp["rolled_back"]?.GetValue<bool>() ?? false;
            string created = cp["created"]?.GetValue<string>() ?? "";
            var files = cp["files"]?.AsArray() ?? new JsonArray();
            int totAdd = files.OfType<JsonObject>().Sum(f => f["added"]?.GetValue<int>() ?? 0);
            int totDel = files.OfType<JsonObject>().Sum(f => f["removed"]?.GetValue<int>() ?? 0);

            var card = new Border
            {
                Background = UiTheme.CardWhite,
                BorderBrush = rolled ? UiTheme.LineBorder : UiTheme.BrushHex("#4E4296"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(13),
                Padding = new Thickness(12, 10, 12, 10),
                Margin = new Thickness(0, 0, 0, 10),
            };
            var cs = new StackPanel();
            var head = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            if (!rolled)
            {
                var undoBtn = UiTheme.CreatePillButton("↩ 一键撤销本轮改动", danger: true);
                undoBtn.Padding = new Thickness(10, 3.5, 10, 3.5);
                undoBtn.Click += async (_, _) =>
                {
                    try
                    {
                        var res = await _engine.PostAsync("/api/checkpoints", new JsonObject { ["action"] = "rollback", ["id"] = cid });
                        if (res["conflict"]?.GetValue<bool>() == true)
                        {
                            var lines = new List<string>();
                            foreach (var c in (res["conflicts"]?.AsArray() ?? new JsonArray()).OfType<JsonObject>())
                            {
                                lines.Add($"• {c["rel_path"]?.GetValue<string>()}：{c["reason"]?.GetValue<string>()}");
                            }
                            string prompt = "检测到以下文件在 Agent 修改后又被手动编辑，继续回滚将覆盖你的后续改动：\n\n"
                                + string.Join("\n", lines)
                                + "\n\n是否仍要强制回滚并覆盖这些文件？";
                            if (MessageBox.Show(this, prompt, "检测到后续编辑冲突", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
                            {
                                res = await _engine.PostAsync("/api/checkpoints", new JsonObject { ["action"] = "rollback", ["id"] = cid, ["force"] = true });
                            }
                            else
                            {
                                _statusText.Text = "已取消回滚，未覆盖你的后续改动。";
                                _statusText.Foreground = UiTheme.InkSecondary;
                                _statusText.Visibility = Visibility.Visible;
                                return;
                            }
                        }
                        _statusText.Text = "✓ " + (res["summary"]?.GetValue<string>() ?? "已回滚文件改动。");
                        _statusText.Foreground = UiTheme.Lagoon;
                        _statusText.Visibility = Visibility.Visible;
                        await SwitchTabAsync("diff", keepStatus: true);
                    }
                    catch (Exception ex)
                    {
                        _statusText.Text = ex.Message;
                        _statusText.Foreground = UiTheme.DangerText;
                        _statusText.Visibility = Visibility.Visible;
                    }
                };
                DockPanel.SetDock(undoBtn, Dock.Right);
                head.Children.Add(undoBtn);
            }
            else
            {
                var doneTag = UiTheme.CreateBadge("已撤销回滚", UiTheme.CardSoft, UiTheme.InkMuted);
                DockPanel.SetDock(doneTag, Dock.Right);
                head.Children.Add(doneTag);
            }

            var leftH = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            leftH.Children.Add(new TextBlock { Text = $"检查点 {cid} · {files.Count} 个文件", FontSize = 12.8, FontWeight = FontWeights.Bold, Foreground = UiTheme.InkPrimary, Margin = new Thickness(0, 0, 8, 0) });
            leftH.Children.Add(UiTheme.CreateBadge($"+{totAdd} / -{totDel}", UiTheme.SpruceSoft, UiTheme.Lagoon));
            leftH.Children.Add(new TextBlock { Text = created, FontSize = 11, Foreground = UiTheme.InkMuted, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
            head.Children.Add(leftH);
            cs.Children.Add(head);

            foreach (var f in files.OfType<JsonObject>())
            {
                string rel = f["rel_path"]?.GetValue<string>() ?? "";
                string diffTxt = f["diff"]?.GetValue<string>() ?? "";
                cs.Children.Add(new TextBlock { Text = $"📄 {rel}（+{f["added"]?.GetValue<int>() ?? 0} / -{f["removed"]?.GetValue<int>() ?? 0}）", FontFamily = UiTheme.MonoFont, FontSize = 11.4, Foreground = UiTheme.BrushHex("#C4B5FD"), Margin = new Thickness(0, 4, 0, 3) });

                var diffBox = new Border
                {
                    Background = UiTheme.BrushHex("#0B0C10"),
                    BorderBrush = UiTheme.LineBorder,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(9),
                    Padding = new Thickness(9, 6, 9, 6),
                    Margin = new Thickness(0, 0, 0, 4),
                };
                var tb = new TextBlock { FontFamily = UiTheme.MonoFont, FontSize = 11, TextWrapping = TextWrapping.NoWrap };
                foreach (var ln in diffTxt.Split('\n').Take(48))
                {
                    Brush fg = ln.StartsWith("+") && !ln.StartsWith("+++") ? UiTheme.Lagoon
                        : ln.StartsWith("-") && !ln.StartsWith("---") ? UiTheme.DangerText
                        : ln.StartsWith("@@") ? UiTheme.BrushHex("#A78BFA")
                        : UiTheme.InkSecondary;
                    tb.Inlines.Add(new Run(ln.TrimEnd('\r') + "\n") { Foreground = fg });
                }
                diffBox.Child = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = tb };
                cs.Children.Add(diffBox);
            }
            card.Child = cs;
            _contentHost.Children.Add(card);
        }
    }

    private async Task RenderPermTabAsync()
    {
        var data = await _engine.GetAsync("/api/permissions");
        var pol = data["policy"]?.AsObject() ?? new JsonObject();
        var presets = data["presets"]?.AsArray() ?? new JsonArray();
        string curPreset = pol["preset"]?.GetValue<string>() ?? "strict";

        _contentHost.Children.Add(new TextBlock
        {
            Text = "选择符合你习惯的权限放行级别：只读操作始终自动放行，系统级破坏命令（如递归删盘/改注册表/强制覆盖推送）在任何模式下都会被强制拦截确认。",
            FontSize = 12,
            Foreground = UiTheme.InkSecondary,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 10),
        });

        var presetGrid = new System.Windows.Controls.Primitives.UniformGrid { Columns = 3, Margin = new Thickness(0, 0, 0, 12) };
        foreach (var pr in presets.OfType<JsonObject>())
        {
            string pid = pr["id"]?.GetValue<string>() ?? "";
            string lbl = pr["label"]?.GetValue<string>() ?? pid;
            string desc = pr["description"]?.GetValue<string>() ?? "";
            bool sel = pid == curPreset;
            var card = new Border
            {
                Background = sel ? UiTheme.MakeLinear("#1D202B", "#212333", 35) : UiTheme.CardSoft,
                BorderBrush = sel ? UiTheme.BrushHex("#7C5CFF") : UiTheme.LineBorder,
                BorderThickness = new Thickness(sel ? 1.5 : 1),
                CornerRadius = new CornerRadius(13),
                Padding = new Thickness(11),
                Margin = new Thickness(4),
                Cursor = System.Windows.Input.Cursors.Hand,
            };
            var ps = new StackPanel();
            ps.Children.Add(new TextBlock { Text = (sel ? "✦ " : "") + lbl, FontSize = 13, FontWeight = FontWeights.Bold, Foreground = sel ? Brushes.White : UiTheme.InkPrimary });
            ps.Children.Add(new TextBlock { Text = desc, FontSize = 11.2, Foreground = UiTheme.InkSecondary, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) });
            card.Child = ps;
            card.MouseLeftButtonUp += async (_, _) =>
            {
                await _engine.PostAsync("/api/permissions", new JsonObject { ["action"] = "update", ["preset"] = pid });
                _statusText.Text = $"✓ 已切换到「{lbl}」权限策略。";
                _statusText.Foreground = UiTheme.Lagoon;
                _statusText.Visibility = Visibility.Visible;
                await SwitchTabAsync("perm", keepStatus: true);
            };
            presetGrid.Children.Add(card);
        }
        _contentHost.Children.Add(presetGrid);

        // 细粒度复选开关
        var detailCard = new Border
        {
            Background = UiTheme.CardWhite,
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(14),
        };
        var ds = new StackPanel();
        CheckBox MakeFlag(string text, string key) => new()
        {
            Content = text,
            IsChecked = pol[key]?.GetValue<bool>() ?? false,
            Foreground = UiTheme.InkPrimary,
            FontSize = 12.2,
            Margin = new Thickness(0, 0, 0, 8),
        };
        var cWrite = MakeFlag("工作区写文件自动放行（自动留存 Diff 快照可随时一键回滚）", "auto_workspace_write");
        var cShell = MakeFlag("只读与测试白名单命令自动放行（git status / diff / pytest / unittest / dotnet build 等）", "auto_safe_shell");
        var cBrowser = MakeFlag("真实浏览器页面点击与填表自动放行", "auto_browser_interact");
        var cMcp = MakeFlag("已挂载的外部 MCP 工具自动放行", "auto_mcp_tools");
        var cDesktop = MakeFlag("Windows 桌面键鼠模拟操控自动放行（谨慎开启）", "auto_desktop_input");
        ds.Children.Add(cWrite);
        ds.Children.Add(cShell);
        ds.Children.Add(cBrowser);
        ds.Children.Add(cMcp);
        ds.Children.Add(cDesktop);

        ds.Children.Add(new TextBlock { Text = "自定义额外安全命令前缀（每行一条，仅匹配单条无管道命令）：", FontSize = 11.4, Foreground = UiTheme.InkMuted, Margin = new Thickness(0, 4, 0, 4) });
        var customCmds = UiTheme.CreateInput("例如：npm run typecheck", multiline: true);
        customCmds.Height = 54;
        var curCmdArr = pol["custom_safe_commands"]?.AsArray() ?? new JsonArray();
        customCmds.Text = string.Join("\n", curCmdArr.Select(x => x?.GetValue<string>() ?? ""));
        ds.Children.Add(customCmds);

        var saveBtn = UiTheme.CreatePillButton("保存细粒度权限策略", primary: true);
        saveBtn.HorizontalAlignment = HorizontalAlignment.Right;
        saveBtn.Margin = new Thickness(0, 10, 0, 0);
        saveBtn.Click += async (_, _) =>
        {
            await _engine.PostAsync("/api/permissions", new JsonObject
            {
                ["action"] = "update",
                ["auto_workspace_write"] = cWrite.IsChecked == true,
                ["auto_safe_shell"] = cShell.IsChecked == true,
                ["auto_browser_interact"] = cBrowser.IsChecked == true,
                ["auto_mcp_tools"] = cMcp.IsChecked == true,
                ["auto_desktop_input"] = cDesktop.IsChecked == true,
                ["custom_safe_commands"] = customCmds.Text,
            });
            _statusText.Text = "✓ 已保存分级权限白名单，立即生效。";
            _statusText.Foreground = UiTheme.Lagoon;
            _statusText.Visibility = Visibility.Visible;
        };
        ds.Children.Add(saveBtn);
        detailCard.Child = ds;
        _contentHost.Children.Add(detailCard);
    }

    private async Task RenderAuditTabAsync()
    {
        var data = await _engine.GetAsync("/api/permissions");
        var audit = data["audit"]?.AsArray() ?? new JsonArray();

        var topDock = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var clearBtn = UiTheme.CreatePillButton("清空审计日志", danger: true);
        clearBtn.Click += async (_, _) =>
        {
            await _engine.PostAsync("/api/permissions", new JsonObject { ["action"] = "clear_audit" });
            await SwitchTabAsync("audit");
        };
        DockPanel.SetDock(clearBtn, Dock.Right);
        topDock.Children.Add(clearBtn);
        topDock.Children.Add(new TextBlock { Text = $"最近 {audit.Count} 条本机/外部工具与审批审计记录（持久化于 audit.jsonl）：", FontSize = 12, Foreground = UiTheme.InkSecondary, VerticalAlignment = VerticalAlignment.Center });
        _contentHost.Children.Add(topDock);

        if (audit.Count == 0)
        {
            _contentHost.Children.Add(new TextBlock { Text = "尚无操作审计记录。", FontSize = 12, Foreground = UiTheme.InkMuted, Margin = new Thickness(4) });
            return;
        }
        foreach (var item in audit.OfType<JsonObject>())
        {
            string dec = item["decision"]?.GetValue<string>() ?? "";
            (string decLbl, Brush bg, Brush fg) = dec switch
            {
                "user_approved" => ("人工批准", UiTheme.LagoonSoft, UiTheme.Lagoon),
                "policy_allowed" => ("策略放行", UiTheme.BrushHex("#1B1726"), UiTheme.BrushHex("#E9D5FF")),
                "auto_allowed" => ("自动放行", UiTheme.SpruceSoft, UiTheme.BrushHex("#A5B4FC")),
                "denied" or "cancelled" => ("已拦截", UiTheme.DangerSoft, UiTheme.DangerText),
                _ => (dec, UiTheme.CardSoft, UiTheme.InkSecondary),
            };
            var row = new Border
            {
                Background = UiTheme.CardWhite,
                BorderBrush = UiTheme.LineBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(10, 6, 10, 6),
                Margin = new Thickness(0, 0, 0, 5),
            };
            var rd = new DockPanel();
            var badge = UiTheme.CreateBadge(decLbl, bg, fg);
            badge.Margin = new Thickness(0, 0, 8, 0);
            DockPanel.SetDock(badge, Dock.Left);
            rd.Children.Add(badge);

            var tm = new TextBlock { Text = item["time"]?.GetValue<string>() ?? "", FontFamily = UiTheme.MonoFont, FontSize = 10.5, Foreground = UiTheme.InkMuted, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(tm, Dock.Right);
            rd.Children.Add(tm);

            rd.Children.Add(new TextBlock
            {
                Text = $"[{item["role"]?.GetValue<string>()}] {item["action"]?.GetValue<string>()} · {item["target"]?.GetValue<string>()}",
                FontSize = 11.6,
                Foreground = UiTheme.InkPrimary,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
            });
            row.Child = rd;
            _contentHost.Children.Add(row);
        }
    }
}

// =========================================================================
// 4. 真实浏览器操控控制台（本机 Edge / Chrome CDP 持久会话预览）
// =========================================================================
public sealed class BrowserAgentDialog : Window
{
    private readonly EngineClient _engine;
    private readonly TextBlock _metaText;
    private readonly TextBox _urlBox;
    private readonly Image _previewImage;
    private readonly TextBlock _previewEmptyText;
    private readonly Button _openBtn;
    private readonly Button _snapBtn;
    private readonly TextBlock _domPreview;

    public BrowserAgentDialog(EngineClient engine)
    {
        _engine = engine;
        var (_, body) = StarryDialogChrome.WrapWindow(this, "🌐 真实浏览器操控引擎（Edge / Chrome CDP）", 820, 680);

        _metaText = new TextBlock { FontSize = 12, Foreground = UiTheme.Lagoon, Margin = new Thickness(0, 0, 0, 8), TextWrapping = TextWrapping.Wrap };
        body.Children.Add(_metaText);

        var navDock = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        _openBtn = UiTheme.CreatePillButton("打开网页", primary: true);
        _snapBtn = UiTheme.CreatePillButton("刷新快照与截屏", lagoon: true);
        var closeBtn = UiTheme.CreatePillButton("关闭浏览器", danger: true);
        _snapBtn.Margin = new Thickness(6, 0, 6, 0);
        var btns = new StackPanel { Orientation = Orientation.Horizontal };
        btns.Children.Add(_openBtn);
        btns.Children.Add(_snapBtn);
        btns.Children.Add(closeBtn);
        DockPanel.SetDock(btns, Dock.Right);
        navDock.Children.Add(btns);

        _urlBox = UiTheme.CreateInput("输入网址（如 https://www.bing.com），Agent 将使用独立持久 Profile 保留你的登录态…");
        _urlBox.Text = "https://www.bing.com";
        _urlBox.Margin = new Thickness(0, 0, 8, 0);
        navDock.Children.Add(_urlBox);
        body.Children.Add(navDock);

        _previewImage = new Image { MaxHeight = 290, Stretch = Stretch.Uniform };
        _previewEmptyText = new TextBlock
        {
            Text = "🌐 浏览器画面预览区\n点击上方「打开网页」启动真实可视化 Edge / Chrome，或直接在聊天中让 Agent 自主浏览与填表",
            FontSize = 12.2,
            Foreground = UiTheme.InkMuted,
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            LineHeight = 22,
        };
        var imgGrid = new Grid { MinHeight = 148 };
        imgGrid.Children.Add(_previewEmptyText);
        imgGrid.Children.Add(_previewImage);
        var imgFrame = new Border
        {
            Background = UiTheme.BrushHex("#090A0D"),
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(8),
            Margin = new Thickness(0, 0, 0, 8),
            Child = imgGrid,
        };
        body.Children.Add(imgFrame);

        _domPreview = new TextBlock
        {
            FontFamily = UiTheme.MonoFont,
            FontSize = 11.2,
            Foreground = UiTheme.InkSecondary,
            TextWrapping = TextWrapping.Wrap,
            Text = "点击「打开网页」启动真实可视化 Edge/Chrome；也可直接在聊天中让 Agent 自动调用 browser_open / browser_click / browser_type。",
        };
        body.Children.Add(new Border
        {
            Background = UiTheme.CardSoft,
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(11),
            Padding = new Thickness(10),
            Child = new ScrollViewer { MaxHeight = 160, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _domPreview },
        });

        _openBtn.Click += async (_, _) => await RunActionAsync("open", new JsonObject { ["url"] = _urlBox.Text.Trim(), ["visible"] = true }, capturePng: true);
        _snapBtn.Click += async (_, _) => await RunActionAsync("snapshot", new JsonObject(), capturePng: true);
        closeBtn.Click += async (_, _) =>
        {
            await _engine.PostAsync("/api/browser", new JsonObject { ["action"] = "close" });
            _previewImage.Source = null;
            _previewEmptyText.Visibility = Visibility.Visible;
            _domPreview.Text = "浏览器实例已关闭（持久登录态已保留在本地 Profile）。";
            await RefreshStatusAsync();
        };

        Loaded += async (_, _) => await RefreshStatusAsync();
    }

    private async Task RefreshStatusAsync()
    {
        try
        {
            var st = await _engine.GetAsync("/api/browser");
            bool avail = st["available"]?.GetValue<bool>() ?? false;
            bool running = st["running"]?.GetValue<bool>() ?? false;
            string name = st["browser_name"]?.GetValue<string>() ?? "未检测到";
            string title = st["title"]?.GetValue<string>() ?? "";
            string url = st["url"]?.GetValue<string>() ?? "";
            _metaText.Foreground = avail ? UiTheme.Lagoon : UiTheme.DangerText;
            _metaText.Text = avail
                ? $"✓ 引擎就绪：{name} ｜ 状态：{(running ? $"运行中 · {title} ({url})" : "待命（按需拉起，支持保留登录态）")}"
                : "未检测到本机 Microsoft Edge 或 Google Chrome，请安装后重启。";
        }
        catch (Exception ex)
        {
            _metaText.Text = "状态查询失败：" + ex.Message;
            _metaText.Foreground = UiTheme.DangerText;
        }
    }

    private async Task RunActionAsync(string action, JsonObject payload, bool capturePng)
    {
        _openBtn.IsEnabled = false;
        _snapBtn.IsEnabled = false;
        try
        {
            _metaText.Text = "正在通过本机 CDP 操控真实浏览器…";
            payload["action"] = action;
            var res = await _engine.PostAsync("/api/browser", payload);
            var snap = res["snapshot"]?.AsObject();
            if (snap != null)
            {
                string title = snap["title"]?.GetValue<string>() ?? "";
                string url = snap["url"]?.GetValue<string>() ?? "";
                var elems = snap["elements"]?.AsArray() ?? new JsonArray();
                _domPreview.Text = $"页面：{title} ({url})\n检测到 {elems.Count} 个可交互 DOM 元素：\n"
                    + string.Join("\n", elems.OfType<JsonObject>().Take(18).Select(e => $"  [{e["index"]}] <{e["tag"]}> {e["text"]}"));
            }
            if (capturePng)
            {
                var shot = await _engine.PostAsync("/api/browser", new JsonObject { ["action"] = "screenshot" });
                string b64 = shot["png_b64"]?.GetValue<string>() ?? "";
                if (!string.IsNullOrEmpty(b64))
                {
                    byte[] raw = Convert.FromBase64String(b64);
                    var bmp = new BitmapImage();
                    using (var ms = new MemoryStream(raw))
                    {
                        bmp.BeginInit();
                        bmp.CacheOption = BitmapCacheOption.OnLoad;
                        bmp.StreamSource = ms;
                        bmp.EndInit();
                    }
                    bmp.Freeze();
                    _previewImage.Source = bmp;
                    _previewEmptyText.Visibility = Visibility.Collapsed;
                }
            }
            await RefreshStatusAsync();
        }
        catch (Exception ex)
        {
            _metaText.Text = "浏览器操控失败：" + ex.Message;
            _metaText.Foreground = UiTheme.DangerText;
        }
        finally
        {
            _openBtn.IsEnabled = true;
            _snapBtn.IsEnabled = true;
        }
    }
}
