using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace AgyWorkbench;

// =========================================================================
// 2. Ctrl+K 全局极速指令与多角色流水线面板（Raycast 级零摩擦呼出）
// =========================================================================
public sealed class CommandPaletteDialog : Window
{
    public sealed record PaletteItem(string Category, string Icon, string Title, string Subtitle, string SearchKey, Func<Task> Execute);

    private readonly EngineClient _engine;
    private readonly TextBox _searchBox;
    private readonly StackPanel _listHost = new();
    private readonly Border _instantCard;
    private readonly TextBlock _instantMeta;
    private readonly TextBox _instantResultBox;
    private readonly List<PaletteItem> _allItems = new();
    private readonly List<PaletteItem> _filtered = new();
    private readonly List<Button> _rows = new();
    private readonly List<PaletteItem> _matches = new();
    private readonly List<PaletteItem> _recent = new();
    private readonly ScrollViewer _scroll;
    private readonly Action<string, string?, string?> _openRoom;
    private readonly Func<string, string> _roomName;
    private readonly CancellationTokenSource _lifetime = new();
    private CancellationTokenSource? _search;
    private bool _loadingHistory;
    private bool _historyError;
    private bool _executing;
    private int _selectedIndex;

    public CommandPaletteDialog(
        EngineClient engine, JsonArray roles, JsonArray groups, JsonArray recent,
        Action<string,string?,string?> onOpenConversation, Func<string,string> roomName, Action<string> onSettings,
        Action onNew, JsonArray cachedWorkflows, Action<JsonObject> onStatus,
        Action onOpenBatch, Action<string, JsonArray> onRunWorkflow,
        Action<string> onSwitchRole, Action<string> onInsertSkill,
        Action onOpenAutoVerify, Action onToggleAutoRouter, Action<string> onOpenCenter)
    {
        _engine = engine;
        _openRoom = onOpenConversation;
        _roomName = roomName;
        var body = new DockPanel { Margin = new Thickness(14) };
        StarryDialogChrome.WrapSurface(this, "搜索", Math.Min(698, SystemParameters.WorkArea.Width), body, subtle:true);
        Height = Math.Min(568, SystemParameters.WorkArea.Height);
        SizeToContent = SizeToContent.Manual;

        var search = new DockPanel { Margin = new Thickness(6,2,6,10) };
        search.Children.Add(UiTheme.CreateVectorIcon("search", UiTheme.InkSecondary, 17));
        var close = UiTheme.CreatePillButton("Esc", quiet:true);
        close.Foreground = UiTheme.InkSecondary;
        close.ToolTip = "关闭搜索";
        close.Click += (_,_) => Close();
        DockPanel.SetDock(close, Dock.Right);
        search.Children.Add(close);
        _searchBox = UiTheme.CreateInput("搜索聊天记录、群聊、助手或指令");
        _searchBox.FontSize = 15;
        _searchBox.Padding = new Thickness(9,7,9,7);
        _searchBox.Background = Brushes.Transparent;
        _searchBox.BorderThickness = new Thickness(0);
        _searchBox.Margin = new Thickness(2,0,0,0);
        System.Windows.Automation.AutomationProperties.SetName(_searchBox,"搜索聊天和指令");
        search.Children.Add(_searchBox);
        DockPanel.SetDock(search, Dock.Top);
        body.Children.Add(search);
        var rule = new Border { Height=1, Background=UiTheme.LineBorder, Margin=new Thickness(0,0,0,7) };
        DockPanel.SetDock(rule,Dock.Top);
        body.Children.Add(rule);
        var hint = new TextBlock { Text = "↑ ↓  选择       Enter  打开       Esc  关闭", Foreground = UiTheme.InkSecondary,
            Margin = new Thickness(10,10,0,2), FontSize = 11.5 };
        DockPanel.SetDock(hint, Dock.Bottom);
        body.Children.Add(hint);
        // 剪贴板瞬时结果展示卡（触发剪贴板闪电操作后即时展示，支持一键回写剪贴板）
        _instantCard = new Border
        {
            Background = UiTheme.CardSoft,
            BorderBrush = UiTheme.LineStrong,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(12, 10, 12, 10),
            Margin = new Thickness(0, 0, 0, 10),
            Visibility = Visibility.Collapsed,
        };
        var instStack = new StackPanel();
        var instHead = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        var copyBackBtn = UiTheme.CreatePillButton("复制结果", primary: true);
        copyBackBtn.Padding = new Thickness(11, 3.5, 11, 3.5);
        copyBackBtn.FontSize = 11.4;
        DockPanel.SetDock(copyBackBtn, Dock.Right);
        instHead.Children.Add(copyBackBtn);
        _instantMeta = new TextBlock
        {
            Text = "正在处理…",
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = UiTheme.InkPrimary, TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
        };
        instHead.Children.Add(_instantMeta);
        instStack.Children.Add(instHead);

        _instantResultBox = new TextBox
        {
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Foreground = UiTheme.InkPrimary,
            FontSize = 12.2,
            MaxHeight = 140,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        copyBackBtn.Click += (_, _) =>
        {
            if (!string.IsNullOrEmpty(_instantResultBox.Text))
            {
                try { Clipboard.SetText(_instantResultBox.Text); _instantMeta.Text = "已复制"; }
                catch { _instantMeta.Text = "未能写入剪贴板，请重试。"; }
            }
        };
        instStack.Children.Add(_instantResultBox);
        _instantCard.Child = instStack;
        DockPanel.SetDock(_instantCard, Dock.Top);
        body.Children.Add(_instantCard);
        _scroll = new ScrollViewer { Content = _listHost, Focusable = false, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Padding = new Thickness(0,0,5,0) };
        body.Children.Add(_scroll);
        void Add(string category, string icon, string title, string subtitle, string terms, Action action)
        {
            _allItems.Add(new PaletteItem(category, icon, title, subtitle, terms, () =>
            {
                Close();
                action();
                return Task.CompletedTask;
            }));
        }
        Add("对话", "plus", "新建话题", "Ctrl+N", "新建 对话 聊天", onNew);
        Add("设置", "settings", "打开设置", "Ctrl+,", "通用 外观 主题 托盘 全局快捷键 开机自启", () => onSettings("general"));
        Add("设置", "key", "订阅与模型", "本机 CLI 和 API 平台", "密钥 接口 模型 订阅 codex claude deepseek antigravity", () => onSettings("subscriptions"));
        _allItems.Add(new PaletteItem("批量处理", "bolt", "批量处理", "选择文件、网页或清单，逐项处理后汇总结果", "batch 批量 百路 mapreduce 文件夹 网页", () => { Close(); onOpenBatch(); return Task.CompletedTask; }));
        _allItems.Add(new PaletteItem("剪贴板", "globe", "中英互译", "使用剪贴板中的文字", "clipboard 剪贴板 翻译 translate 英文 中文", () => RunClipboardInstantAsync("translate", "剪贴板快速翻译")));
        _allItems.Add(new PaletteItem("剪贴板", "code", "分析报错", "使用剪贴板中的文字", "clipboard 剪贴板 报错 error bug fix 堆栈", () => RunClipboardInstantAsync("fix_error", "报错定位与排障")));
        _allItems.Add(new PaletteItem("剪贴板", "file", "提取要点", "使用剪贴板中的文字", "clipboard 剪贴板 总结 summarize 提炼", () => RunClipboardInstantAsync("summarize", "剪贴板核心总结")));
        _allItems.Add(new PaletteItem("剪贴板", "sparkles", "润色文字", "使用剪贴板中的文字", "clipboard 剪贴板 润色 polish 改写", () => RunClipboardInstantAsync("polish", "剪贴板专业润色")));
        _allItems.Add(new PaletteItem("剪贴板", "list", "整理成表格或 JSON", "使用剪贴板中的文字", "clipboard 剪贴板 表格 json extract 提取", () => RunClipboardInstantAsync("extract_json", "结构化信息提取")));

        Add("工具", "list", "任务进度", "Ctrl+J", "中断 进行中 群聊 重试 恢复", () => onOpenCenter("inbox"));
        Add("设置", "team", "助手管理", "模型与外观", "bot 头像 角色", () => onSettings("bots"));
        Add("设置", "layers", "子智能体", "调用方式和并发上限", "并发 并行", () => onSettings("subagents"));
        Add("设置", "image", "图片生成", "服务商、尺寸和画质", "画图 模型 绘图", () => onSettings("image_gen"));
        Add("设置", "folder", "工作区与安全", "工作目录和导入", "文件夹 会话 插件 权限 目录", () => onSettings("workspace"));
        Add("设置", "monitor", "设备连接", "云电脑、手机和平板", "bot 电脑 接力 手机 平板", () => onSettings("cloud"));
        Add("设置", "sliders", "对话与工具", "联网搜索和本机操作", "权限 快捷键 操控", () => onSettings("chat"));
        foreach (var group in groups.OfType<JsonObject>())
        {
            string id = group["id"]?.ToString() ?? "";
            string name = group["name"]?.ToString() ?? id;
            Add("群聊", "team", name, "", "群聊 group " + id, () => _openRoom("group:" + id, null, null));
        }
        var seen = new HashSet<(string,string)>();
        foreach (var run in recent.OfType<JsonObject>())
        {
            string room = run["room"]?.ToString() ?? "";
            string session = run["session"]?.ToString() ?? "main";
            string title = run["prompt"]?.ToString()?.ReplaceLineEndings(" ").Trim() ?? "";
            if (room.Length == 0 || title.Length == 0 || !seen.Add((room, session))) continue;
            _recent.Add(Conversation("最近会话", room, session, title));
            if (_recent.Count >= 4) break;
        }
        // 工具
        _allItems.Add(new PaletteItem("工具", "bolt", "切换自动分流", "根据任务类型选择模型", "router 分流 极速 提速 auto", () => { Close(); onToggleAutoRouter(); return Task.CompletedTask; }));
        _allItems.Add(new PaletteItem("工具", "refresh", "自动验证设置", "设置验证命令和重试次数", "verify 自愈 自动验证 测试 ralph loop", () => { Close(); onOpenAutoVerify(); return Task.CompletedTask; }));
        _allItems.Add(new PaletteItem("工具", "layers", "压缩当前会话", "将之前的对话整理为摘要", "compact 压缩 上下文 清空", () => { Close(); onOpenCenter("compact"); return Task.CompletedTask; }));

        // Agent OS 中枢
        _allItems.Add(new PaletteItem("工具", "plug", "扩展与知识库", "查看常驻温热 MCP 池、SOP 与本地 FTS5 知识库", "mcp skills rag 扩展 知识库", () => { Close(); onOpenCenter("mcp"); return Task.CompletedTask; }));
        _allItems.Add(new PaletteItem("工具", "shield", "文件变更与权限", "检查写前快照、撤销改动与查看审计日志", "diff rollback safety 变更 回滚 权限", () => { Close(); onOpenCenter("diff"); return Task.CompletedTask; }));
        _allItems.Add(new PaletteItem("工具", "clock", "定时任务与文件夹监听", "Cron / 每日简报 / 目录新增自动触发", "automation cron 定时 监听 自动", () => { Close(); onOpenCenter("auto"); return Task.CompletedTask; }));
        _allItems.Add(new PaletteItem("工具", "globe", "浏览器工具", "操控可视化 Edge / Chrome 网页并保留登录态", "browser cdp 浏览器 网页", () => { Close(); onOpenCenter("browser"); return Task.CompletedTask; }));
        _allItems.Add(new PaletteItem("工具", "sparkles", "快捷导航", "切换小伴形态与快捷工作台", "hub 星穹 快捷", () => { Close(); onOpenCenter("hub"); return Task.CompletedTask; }));

        // 快速切角色
        foreach (var r in roles.OfType<JsonObject>())
        {
            string rid = r["id"]?.GetValue<string>() ?? "";
            string rname = r["name"]?.GetValue<string>() ?? rid;
            string rdesc = r["description"]?.GetValue<string>() ?? "";
            _allItems.Add(new PaletteItem("助手", "team", $"{rname}", rdesc, $"role 角色 切换 {rid} {rname} {rdesc}", () =>
            {
                Close();
                onSwitchRole(rid);
                return Task.CompletedTask;
            }));
        }

        void Populate(JsonArray workflows, JsonArray skills)
        {
            _allItems.RemoveAll(x => x.Category == "流水线" || x.Category == "技能");
            // 多角色串联流水线
            foreach (var wf in workflows.OfType<JsonObject>())
            {
                string wfid = wf["id"]?.GetValue<string>() ?? "";
                string wfname = wf["name"]?.GetValue<string>() ?? wfid;
                string wfdesc = wf["description"]?.GetValue<string>() ?? "";
                string cleanTitle = wfname.Length > 2 && char.IsSurrogate(wfname[0]) ? wfname[2..].TrimStart() : wfname;
                _allItems.Add(new PaletteItem("流水线", "workflow", cleanTitle, wfdesc, $"pipeline workflow 流水线 {wfid} {wfname} {wfdesc}", () =>
                {
                    Close();
                    onRunWorkflow(wfid, workflows);
                    return Task.CompletedTask;
                }));
            }

            // Skills SOP
            foreach (var sk in skills.OfType<JsonObject>())
            {
                string sid = sk["id"]?.GetValue<string>() ?? "";
                string sname = sk["name"]?.GetValue<string>() ?? sid;
                string sdesc = sk["description"]?.GetValue<string>() ?? "";
                _allItems.Add(new PaletteItem("技能", "plug", $"/{sid} · {sname}", sdesc, $"skill 技能 /{sid} {sname} {sdesc}", () =>
                {
                    Close();
                    onInsertSkill($"/{sid} ");
                    return Task.CompletedTask;
                }));
            }

        }
        Populate(cachedWorkflows, new JsonArray());
        async Task<JsonObject?> Fetch(string url)
        {
            try { return await engine.GetAsync(url, _lifetime.Token); }
            catch { return null; }
        }
        Loaded += async (_, _) =>
        {
            _searchBox.Focus();
            RefreshList();
            var status = Fetch("/api/turbo/status");
            var skills = Fetch("/api/agent-skills");
            await Task.WhenAll(status,skills);
            if (_lifetime.IsCancellationRequested) return;
            if (status.Result is JsonObject data) onStatus(data);
            Populate(status.Result?["workflows"]?.AsArray() ?? cachedWorkflows, skills.Result?["skills"]?.AsArray() ?? new JsonArray());
            RefreshList(preserve:true);
        };
        Closed += (_, _) => { _lifetime.Cancel(); _search?.Cancel(); };
        _searchBox.TextChanged += (_, _) => Query();
        PreviewKeyDown += async (_, e) =>
        {
            if (e.Key == Key.Escape) { e.Handled = true; Close(); return; }
            if (!_searchBox.IsKeyboardFocused || _filtered.Count == 0) return;
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                await ExecuteAsync(_filtered[_selectedIndex]);
            }
            else if (e.Key is Key.Up or Key.Down)
            {
                e.Handled = true;
                Select((_selectedIndex + (e.Key == Key.Down ? 1 : -1) + _filtered.Count) % _filtered.Count);
            }
        };
    }

    private PaletteItem Conversation(string kind, string room, string session, string title, string? turn = null)
        => new(kind, "message", title, _roomName(room), room + "::" + session + "::" + turn, () =>
        {
            Close();
            _openRoom(room,session,turn);
            return Task.CompletedTask;
        });

    private async Task ExecuteAsync(PaletteItem item)
    {
        if (_executing) return;
        _executing = true;
        try { await item.Execute(); }
        finally { _executing = false; }
    }

    private async void Query()
    {
        _search?.Cancel();
        _matches.Clear();
        string query = _searchBox.Text.Trim();
        _historyError = false;
        _loadingHistory = query.Length > 0;
        RefreshList();
        if (!_loadingHistory) return;
        using var cts = new CancellationTokenSource();
        _search = cts;
        try
        {
            await Task.Delay(200, cts.Token);
            var data = await _engine.GetAsync("/api/search?q=" + Uri.EscapeDataString(query), cts.Token);
            if (cts.IsCancellationRequested) return;
            if (data["results"] is JsonArray results)
            {
                foreach (var hit in results.OfType<JsonObject>())
                {
                    string room = hit["room"]?.ToString() ?? "";
                    if (string.IsNullOrEmpty(room)) continue;
                    string preview = hit["snippet"]?.ToString()?.ReplaceLineEndings(" ").Trim() ?? "";
                    _matches.Add(Conversation("聊天记录", room, hit["session"]?.ToString() ?? "main",
                        string.IsNullOrEmpty(preview) ? _roomName(room) : preview, hit["id"]?.ToString()));
                }
            }
        }
        catch (Exception) when (cts.IsCancellationRequested) { return; }
        catch { _historyError = true; }
        finally
        {
            if (ReferenceEquals(_search, cts))
            {
                _search = null;
                _loadingHistory = false;
                if (!cts.IsCancellationRequested) RefreshList(preserve:true);
            }
        }
    }

    private async Task RunClipboardInstantAsync(string action, string label)
    {
        string text = "";
        try { if (Clipboard.ContainsText()) text = Clipboard.GetText().Trim(); } catch { }
        if (string.IsNullOrWhiteSpace(text))
        {
            _instantCard.Visibility = Visibility.Visible;
            _instantMeta.Text = "请先复制一段文字。";
            _instantResultBox.Text = "";
            return;
        }
        _instantCard.Visibility = Visibility.Visible;
        _instantMeta.Text = $"{label} · 正在处理（共 {text.Length} 字）…";
        _instantResultBox.Text = "";
        try
        {
            var res = await _engine.PostAsync("/api/turbo/instant", new JsonObject
            {
                ["action"] = action,
                ["text"] = text,
            });
            string mdl = res["model"]?.GetValue<string>() ?? "dsv4.1";
            double sec = res["duration_s"]?.GetValue<double>() ?? 0;
            _instantMeta.Text = $"{label} 完成 · {mdl} · {sec:0.1}s";
            _instantResultBox.Text = res["output"]?.GetValue<string>() ?? "";
        }
        catch (Exception ex)
        {
            _instantMeta.Text = $"处理失败：{ex.Message}";
        }
    }

    private void Select(int index)
    {
        if (_rows.Count == 0) return;
        _rows[_selectedIndex].Background = Brushes.Transparent;
        _selectedIndex = index;
        _rows[index].Background = UiTheme.CardHover;
        _rows[index].BringIntoView();
    }

    private void RefreshList(bool preserve = false)
    {
        string q = _searchBox.Text.Trim();
        var previous = preserve && _filtered.Count > 0 ? _filtered[_selectedIndex] : null;
        _filtered.Clear();
        if (q.Length == 0)
        {
            _filtered.AddRange(_allItems.Take(4));
            _filtered.AddRange(_recent);
            _filtered.AddRange(_allItems.Skip(4));
        }
        else
        {
            var terms = q.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var actions = _allItems.Where(x => terms.All(t =>
                (x.Category + " " + x.Title + " " + x.SearchKey).Contains(t,StringComparison.OrdinalIgnoreCase)))
                .OrderByDescending(x => x.Title.StartsWith(q, StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(x => x.Title.Contains(q, StringComparison.OrdinalIgnoreCase)).ToArray();
            _filtered.AddRange(actions.Take(5));
            _filtered.AddRange(_matches);
            _filtered.AddRange(actions.Skip(5));
        }
        _selectedIndex = previous == null ? 0 : Math.Max(0, _filtered.FindIndex(x =>
            x.Title == previous.Title && x.SearchKey == previous.SearchKey && x.Category == previous.Category));
        _listHost.Children.Clear();
        _rows.Clear();
        for (int i = 0; i < _filtered.Count; i++)
        {
            var item = _filtered[i];
            var row = UiTheme.RowButton(item.Title);
            row.Focusable = false;
            row.MinHeight = 43;
            if (i == _selectedIndex) row.Background = UiTheme.CardHover;
            var dock = new DockPanel();
            var icon = UiTheme.CreateVectorIcon(item.Icon, UiTheme.InkSecondary, 14);
            icon.Margin = new Thickness(0,0,12,0);
            dock.Children.Add(icon);
            string tag = item.Category is "聊天记录" or "最近会话" ? item.Category + "  ·  " + item.Subtitle :
                item.Subtitle.StartsWith("Ctrl+") ? item.Subtitle : item.Title == item.Category ? "工具" : item.Category;
            var right = new TextBlock { Text = tag, MaxWidth = 160, TextTrimming = TextTrimming.CharacterEllipsis,
                FontSize = 11.8, VerticalAlignment = VerticalAlignment.Center, Foreground = UiTheme.InkSecondary };
            DockPanel.SetDock(right, Dock.Right);
            dock.Children.Add(right);
            dock.Children.Add(new TextBlock { Text = item.Title, VerticalAlignment = VerticalAlignment.Center,
                FontSize = 13.3, Foreground = UiTheme.InkPrimary, TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0,0,14,0) });
            row.Content = dock;
            row.ToolTip = string.IsNullOrWhiteSpace(item.Subtitle) ? item.Title : item.Title + "\n" + item.Subtitle;
            row.Click += async (_, _) => await ExecuteAsync(item);
            _listHost.Children.Add(row);
            _rows.Add(row);
        }
        if (_filtered.Count == 0 || _loadingHistory || _historyError)
            _listHost.Children.Add(new TextBlock { Text = _loadingHistory ? "正在查找聊天记录…" :
                _historyError ? "暂时无法查询聊天记录。" : "没有找到匹配项，试试助手名字或聊天中的关键词。",
                TextWrapping = TextWrapping.Wrap, Foreground = UiTheme.InkSecondary, FontSize = 12.5, Margin = new Thickness(10,14,10,14) });
        if (!preserve || _selectedIndex == 0) _scroll.ScrollToTop();
        else _rows[_selectedIndex].BringIntoView();
    }
}

// =========================================================================
// 3. 自动验证自愈闭环配置（Auto-Verify / Ralph Loop）
// =========================================================================
public sealed class AutoVerifyDialog : Window
{
    private readonly EngineClient _engine;
    public JsonObject? SavedConfig { get; private set; }

    public AutoVerifyDialog(EngineClient engine, JsonObject? currentConfig)
    {
        _engine = engine;
        var (_, body) = StarryDialogChrome.WrapWindow(this, "自动验证自愈闭环（Auto-Verify Loop）", 560, 390);

        body.Children.Add(new TextBlock
        {
            Text = "开启后，每当 Agent 修改工作区代码并完成回答时，会自动执行下方验证命令；若失败则自动将报错堆栈回喂给 Agent 定位修复，直至绿灯通过或达到上限轮数。",
            FontSize = 11.8,
            Foreground = UiTheme.InkSecondary,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 12),
        });

        bool initEn = currentConfig?["verify_enabled"]?.GetValue<bool>() ?? false;
        string initCmd = currentConfig?["verify_cmd"]?.GetValue<string>() ?? "";
        int initRounds = currentConfig?["verify_max_rounds"]?.GetValue<int>() ?? 3;

        var enableCheck = new CheckBox
        {
            Content = "启用代码修改后自动运行验证与失败自愈闭环",
            IsChecked = initEn,
            Foreground = UiTheme.InkPrimary,
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 10),
        };
        body.Children.Add(enableCheck);

        var presetRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        var cmdBox = UiTheme.CreateInputBox("例如：python -B -m unittest discover -s tests");
        cmdBox.Text = initCmd;
        cmdBox.Margin = new Thickness(0, 0, 0, 10);

        foreach (var (lbl, cmd) in new[]
        {
            ("Python unittest", "python -B -m unittest discover -s tests"),
            ("pytest", "pytest -q"),
            (".NET build", "dotnet build --nologo"),
            ("npm test", "npm test"),
        })
        {
            string c = cmd;
            var p = UiTheme.CreatePillButton($"+ {lbl}", lagoon: true);
            p.Padding = new Thickness(9, 3, 9, 3);
            p.FontSize = 11.2;
            p.Margin = new Thickness(0, 0, 6, 4);
            p.Click += (_, _) => { cmdBox.Text = c; enableCheck.IsChecked = true; };
            presetRow.Children.Add(p);
        }
        body.Children.Add(presetRow);
        body.Children.Add(cmdBox);

        var roundsRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 14) };
        roundsRow.Children.Add(new TextBlock
        {
            Text = "最大自愈修复轮数：",
            FontSize = 12,
            Foreground = UiTheme.InkSecondary,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0),
        });
        int selectedRounds = Math.Clamp(initRounds, 1, 5);
        var roundBtns = new Dictionary<int, Button>();
        void StyleRounds()
        {
            foreach (var (r, b) in roundBtns)
            {
                bool active = r == selectedRounds;
                b.Background = active ? UiTheme.PrimaryBtnBg : UiTheme.CardSoft;
                b.Foreground = active ? UiTheme.PrimaryBtnFg : UiTheme.InkSecondary;
                b.BorderBrush = active ? UiTheme.PrimaryBtnBg : UiTheme.LineBorder;
            }
        }
        foreach (int r in new[] { 1, 2, 3, 4, 5 })
        {
            int rr = r;
            var b = UiTheme.CreatePillButton($"{r} 轮");
            b.Padding = new Thickness(10, 3, 10, 3);
            b.Margin = new Thickness(0, 0, 6, 0);
            b.Click += (_, _) => { selectedRounds = rr; StyleRounds(); };
            roundBtns[r] = b;
            roundsRow.Children.Add(b);
        }
        StyleRounds();
        body.Children.Add(roundsRow);

        var errTb = new TextBlock { FontSize = 11.5, Foreground = UiTheme.DangerText, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 0, 8) };
        body.Children.Add(errTb);

        var btnRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var cancelBtn = UiTheme.CreatePillButton("取消");
        cancelBtn.Margin = new Thickness(0, 0, 8, 0);
        cancelBtn.Click += (_, _) => { DialogResult = false; Close(); };
        var saveBtn = UiTheme.CreatePillButton("保存自愈配置", primary: true);
        saveBtn.Click += async (_, _) =>
        {
            try
            {
                var res = await _engine.PostAsync("/api/turbo/config", new JsonObject
                {
                    ["verify_enabled"] = enableCheck.IsChecked == true,
                    ["verify_cmd"] = cmdBox.Text.Trim(),
                    ["verify_max_rounds"] = selectedRounds,
                });
                SavedConfig = res["config"]?.AsObject();
                DialogResult = true;
                Close();
            }
            catch (Exception ex)
            {
                errTb.Text = "保存失败：" + ex.Message;
                errTb.Visibility = Visibility.Visible;
            }
        };
        btnRow.Children.Add(cancelBtn);
        btnRow.Children.Add(saveBtn);
        body.Children.Add(btnRow);
    }
}

// =========================================================================
// 4. 多角色串联流水线目标输入弹窗（一行目标 → 多专家接力交付）
// =========================================================================
public sealed class WorkflowLaunchDialog : Window
{
    public string GoalText { get; private set; } = "";

    public WorkflowLaunchDialog(JsonObject workflow)
    {
        string wfname = workflow["name"]?.GetValue<string>() ?? "多角色流水线";
        string wfdesc = workflow["description"]?.GetValue<string>() ?? "";
        var (_, body) = StarryDialogChrome.WrapWindow(this, $"启动：{wfname}", 580, 340);

        body.Children.Add(new TextBlock
        {
            Text = wfdesc,
            FontSize = 12,
            Foreground = UiTheme.InkSecondary,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 10),
        });

        var stagesWrap = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
        var steps = workflow["steps"]?.AsArray();
        if (steps != null)
        {
            int idx = 0;
            foreach (var st in steps.OfType<JsonObject>())
            {
                idx++;
                if (idx > 1)
                {
                    stagesWrap.Children.Add(new TextBlock
                    {
                        Text = " → ",
                        Foreground = UiTheme.InkMuted,
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(2, 0, 2, 4),
                    });
                }
                stagesWrap.Children.Add(new Border
                {
                    Background = UiTheme.CardSoft,
                    BorderBrush = UiTheme.LineBorder,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(9, 4, 9, 4),
                    Margin = new Thickness(0, 0, 0, 4),
                    Child = new TextBlock
                    {
                        Text = $"{idx}. {st["title"]?.GetValue<string>() ?? ""}",
                        FontSize = 11.4,
                        Foreground = UiTheme.Lagoon,
                    },
                });
            }
        }
        body.Children.Add(stagesWrap);

        var goalBox = UiTheme.CreateInputBox("输入你本次流水线的目标或素材（按 Ctrl+Enter 或点击下方按钮直接发车）…", multiline: true);
        goalBox.Height = 90;
        goalBox.Margin = new Thickness(0, 0, 0, 12);
        goalBox.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control)
            {
                e.Handled = true;
                GoalText = goalBox.Text.Trim();
                if (!string.IsNullOrEmpty(GoalText)) { DialogResult = true; Close(); }
            }
        };
        body.Children.Add(goalBox);

        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var cancelBtn = UiTheme.CreatePillButton("取消");
        cancelBtn.Margin = new Thickness(0, 0, 8, 0);
        cancelBtn.Click += (_, _) => { DialogResult = false; Close(); };
        var goBtn = UiTheme.CreatePillButton("🚀 启动多角色流水线", primary: true);
        goBtn.Click += (_, _) =>
        {
            GoalText = goalBox.Text.Trim();
            if (!string.IsNullOrEmpty(GoalText)) { DialogResult = true; Close(); }
        };
        row.Children.Add(cancelBtn);
        row.Children.Add(goBtn);
        body.Children.Add(row);

        Loaded += (_, _) => goalBox.Focus();
    }
}
