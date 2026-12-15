using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace AgyWorkbench;

// Ctrl+K searches local commands immediately and conversation history in the background.
public sealed class CommandPaletteDialog : Window
{
    public sealed record PaletteItem(string Category, string Icon, string Title, string Subtitle, string SearchKey, Func<Task> Execute);

    private readonly EngineClient _engine;
    private readonly TextBox _searchBox;
    private readonly StackPanel _listHost = new();
    private readonly Border _instantCard;
    private readonly TextBlock _instantMeta;
    private readonly TextBox _instantResultBox;
    private readonly Button _copyResult;
    private readonly TextBlock _searchStatus, _emptyMessage;
    private readonly bool _narrow;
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
        var work = SystemParameters.WorkArea;
        _narrow = work.Width < 500;
        var body = new DockPanel { Margin = new Thickness(_narrow ? 9 : 14) };
        StarryDialogChrome.WrapSurface(this, "搜索", Math.Min(668, work.Width), body, subtle:true);
        Height = Math.Min(556, work.Height);
        SizeToContent = SizeToContent.Manual;

        var search = new DockPanel { Margin = new Thickness(6,2,6,10) };
        search.Children.Add(UiTheme.CreateVectorIcon("search", UiTheme.InkSecondary, 17));
        var close = UiTheme.CreatePillButton("Esc", quiet:true);
        close.Foreground = UiTheme.InkSecondary;
        close.ToolTip = "关闭搜索";
        close.Click += (_,_) => Close();
        DockPanel.SetDock(close, Dock.Right);
        search.Children.Add(close);
        _searchBox = UiTheme.CreateInput(_narrow ? "搜索聊天或指令" : "搜索聊天记录、群聊、助手或指令");
        _searchBox.FontSize = 15;
        _searchBox.Padding = new Thickness(9,7,9,7);
        _searchBox.Background = Brushes.Transparent;
        _searchBox.BorderThickness = new Thickness(0);
        _searchBox.Margin = new Thickness(2,0,0,0);
        AutomationProperties.SetName(_searchBox,"搜索聊天和指令");
        AutomationProperties.SetName(close, "关闭搜索");
        search.Children.Add(_searchBox);
        DockPanel.SetDock(search, Dock.Top);
        body.Children.Add(search);
        var rule = new Border { Height=1, Background=UiTheme.LineBorder, Margin=new Thickness(0,0,0,7) };
        DockPanel.SetDock(rule,Dock.Top);
        body.Children.Add(rule);
        var footer = new DockPanel { Margin = new Thickness(9, 10, 9, 2) };
        var hint = new TextBlock { Text = _narrow ? "↑ ↓ 选择    Enter 打开" : "↑ ↓  选择      Enter  打开      Esc  关闭",
            Foreground = UiTheme.InkSecondary, FontSize = 12 };
        _searchStatus = new TextBlock { Foreground = UiTheme.InkSecondary, FontSize = 12, HorizontalAlignment = HorizontalAlignment.Right,
            TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(8, 0, 0, 0) };
        AutomationProperties.SetLiveSetting(_searchStatus, AutomationLiveSetting.Polite);
        _emptyMessage = new TextBlock { Foreground = UiTheme.InkSecondary, FontSize = 13, TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(10, 18, 10, 14), TextAlignment = TextAlignment.Center };
        footer.Children.Add(hint);
        footer.Children.Add(_searchStatus);
        DockPanel.SetDock(footer, Dock.Bottom);
        body.Children.Add(footer);
        _instantCard = new Border
        {
            Background = UiTheme.CardSoft,
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(10, 7, 10, 7),
            Margin = new Thickness(0, 0, 0, 10),
            Visibility = Visibility.Collapsed,
        };
        var instStack = new StackPanel();
        var instHead = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        _copyResult = UiTheme.CreatePillButton("复制结果", primary: true);
        _copyResult.Padding = new Thickness(10, 4, 10, 4);
        var dismiss = UiTheme.CreatePillButton("×", quiet: true);
        dismiss.FontSize = 17;
        dismiss.Padding = new Thickness(8, 0, 8, 0);
        dismiss.ToolTip = "收起结果";
        AutomationProperties.SetName(dismiss, "收起结果");
        dismiss.Click += (_, _) => { _instantCard.Visibility = Visibility.Collapsed; _searchBox.Focus(); };
        DockPanel.SetDock(dismiss, Dock.Right);
        DockPanel.SetDock(_copyResult, Dock.Right);
        instHead.Children.Add(dismiss);
        instHead.Children.Add(_copyResult);
        _instantMeta = new TextBlock
        {
            Text = "正在处理…",
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = UiTheme.InkPrimary, TextWrapping = TextWrapping.Wrap,
            MaxHeight = 42, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0,0,6,0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetLiveSetting(_instantMeta, AutomationLiveSetting.Polite);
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
            MaxHeight = Math.Clamp(Height - 295, 54, 140),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        _copyResult.Click += (_, _) =>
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
        Add("设置", "sliders", "对话与工具", "联网搜索和电脑操控", "权限 快捷键 操作本机电脑 电脑控制", () => onSettings("chat"));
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

        _allItems.Add(new PaletteItem("工具", "plug", "扩展与知识库", "管理 MCP 服务、技能和本地知识库", "mcp skills rag 扩展 知识库", () => { Close(); onOpenCenter("mcp"); return Task.CompletedTask; }));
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
                if (!e.IsRepeat) await ExecuteAsync(_filtered[_selectedIndex]);
            }
            else if (e.Key is Key.Up or Key.Down)
            {
                e.Handled = true;
                Select((_selectedIndex + (e.Key == Key.Down ? 1 : -1) + _filtered.Count) % _filtered.Count);
            }
            else if (e.Key is Key.PageUp or Key.PageDown)
            {
                e.Handled = true;
                int step = Math.Max(1, (int)(_scroll.ViewportHeight / _rows[0].MinHeight) - 1);
                Select(Math.Clamp(_selectedIndex + (e.Key == Key.PageDown ? step : -step), 0, _rows.Count - 1));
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
        // The result panel can be dismissed while a request is running. Navigation stays available.
        if (_executing)
        {
            if (item.Category != "剪贴板") await item.Execute();
            else _instantCard.Visibility = Visibility.Visible;
            return;
        }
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
        _instantCard.Visibility = Visibility.Visible;
        _instantResultBox.Visibility = _copyResult.Visibility = Visibility.Collapsed;
        _instantResultBox.Clear();
        _instantMeta.ToolTip = null;
        UiMotion.SlideFadeIn(_instantCard, fromY: 3, durationMs: 130);
        if (string.IsNullOrWhiteSpace(text))
        {
            _instantMeta.Text = "请先复制一段文字。";
            return;
        }
        _instantMeta.Text = $"正在处理 {text.Length} 字…";
        try
        {
            var res = await _engine.PostAsync("/api/turbo/instant", new JsonObject
            {
                ["action"] = action,
                ["text"] = text,
            });
            if (_lifetime.IsCancellationRequested) return;
            string mdl = res["model"]?.GetValue<string>() ?? "";
            double sec = res["duration_s"]?.GetValue<double>() ?? 0;
            _instantResultBox.Text = res["output"]?.GetValue<string>() ?? "";
            if (string.IsNullOrWhiteSpace(_instantResultBox.Text)) { _instantMeta.Text = "没有返回内容，请重试。"; return; }
            _instantMeta.Text = _narrow ? "处理完成" : $"{label} · {sec:0.0} 秒";
            _instantMeta.ToolTip = string.IsNullOrWhiteSpace(mdl) ? label : $"{label} · {mdl}";
            _instantResultBox.Visibility = _copyResult.Visibility = Visibility.Visible;
            _instantResultBox.ScrollToHome();
            UiMotion.SlideFadeIn(_instantResultBox, fromY: 2, durationMs: 120);
        }
        catch (Exception ex)
        {
            if (_lifetime.IsCancellationRequested) return;
            _instantMeta.Text = $"处理失败。{ex.Message}";
            _instantMeta.ToolTip = _instantMeta.Text;
        }
    }

    private void Select(int index)
    {
        if (_rows.Count == 0) return;
        _rows[_selectedIndex].Background = Brushes.Transparent;
        AutomationProperties.SetItemStatus(_rows[_selectedIndex], "");
        _selectedIndex = index;
        _rows[index].Background = UiTheme.CardHover;
        AutomationProperties.SetItemStatus(_rows[index], "已选");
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
        // Retain command controls across keystrokes. Any old conversation hits fall out of scope here.
        var reusable = new Dictionary<PaletteItem, Button>(_rows.Count, ReferenceEqualityComparer.Instance);
        foreach (var row in _rows) reusable[(PaletteItem)row.Tag] = row;
        _rows.Clear();
        _listHost.Children.Clear();
        for (int i = 0; i < _filtered.Count; i++)
        {
            var item = _filtered[i];
            var row = reusable.TryGetValue(item, out var known) ? known : CreateRow(item);
            row.Background = i == _selectedIndex ? UiTheme.CardHover : Brushes.Transparent;
            AutomationProperties.SetItemStatus(row, i == _selectedIndex ? "已选" : "");
            _listHost.Children.Add(row);
            _rows.Add(row);
        }
        _searchStatus.Text = _loadingHistory ? "搜索中…" : _historyError ? "聊天搜索失败" :
            q.Length == 0 ? "" : $"{_filtered.Count} 项结果";
        if (_filtered.Count == 0)
        {
            _emptyMessage.Text = _loadingHistory ? "正在查找聊天记录…" :
                _historyError ? "暂时无法查询聊天记录。" : "没有匹配项，试试助手名字或聊天中的关键词。";
            _listHost.Children.Add(_emptyMessage);
        }
        if (!preserve) _scroll.ScrollToTop();
        else if (_selectedIndex > 0) _rows[_selectedIndex].BringIntoView();
    }

    private Button CreateRow(PaletteItem item)
    {
        var row = UiTheme.RowButton(item.Title);
        row.Tag = item;
        row.Focusable = false;
        row.MinHeight = _narrow ? 40 : 41;
        var dock = new DockPanel();
        var icon = UiTheme.CreateVectorIcon(item.Icon, UiTheme.InkSecondary, 14);
        icon.Margin = new Thickness(0, 0, _narrow ? 9 : 12, 0);
        dock.Children.Add(icon);
        string tag = item.Category is "聊天记录" or "最近会话"
            ? _narrow ? item.Category : item.Category + "  ·  " + item.Subtitle
            : item.Subtitle.StartsWith("Ctrl+") ? item.Subtitle : item.Title == item.Category ? "工具" : item.Category;
        var right = new TextBlock { Text = tag, MaxWidth = _narrow ? 68 : 160, TextTrimming = TextTrimming.CharacterEllipsis,
            FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Foreground = UiTheme.InkSecondary };
        DockPanel.SetDock(right, Dock.Right);
        dock.Children.Add(right);
        dock.Children.Add(new TextBlock { Text = item.Title, VerticalAlignment = VerticalAlignment.Center,
            FontSize = 13.5, Foreground = UiTheme.InkPrimary, TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 0, _narrow ? 8 : 14, 0) });
        row.Content = dock;
        row.ToolTip = string.IsNullOrWhiteSpace(item.Subtitle) ? item.Title : item.Title + "\n" + item.Subtitle;
        row.Click += async (_, _) => await ExecuteAsync(item);
        return row;
    }
}

// Compact forms keep the action row in view while the fields scroll independently.
internal static class TurboForm
{
    public static TextBlock Label(string text, bool secondary = false) => new()
    {
        Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 13,
        Foreground = secondary ? UiTheme.InkSecondary : UiTheme.InkPrimary,
        FontWeight = secondary ? FontWeights.Normal : FontWeights.SemiBold,
        LineHeight = 20, VerticalAlignment = VerticalAlignment.Center,
    };

    public static (StackPanel Body, Button Submit, StackPanel Footer) Create(Window window, string title, string action)
    {
        var submit = UiTheme.CreatePillButton(action, primary: true);
        var cancel = UiTheme.CreatePillButton("取消", quiet: true);
        submit.MinWidth = 92;
        cancel.IsCancel = true;
        cancel.Margin = new Thickness(0, 0, 8, 0);
        foreach (var button in new[] { submit, cancel })
        {
            button.MinHeight = 36;
            button.FontSize = 13;
            AutomationProperties.SetName(button, button.Content.ToString());
        }
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 14, 0, 0), Children = { cancel, submit } };
        var footer = new StackPanel { Children = { row } };
        var (_, body) = StarryDialogChrome.WrapWindow(window, title, 524, 384, footer);
        return (body, submit, footer);
    }
}

public sealed class AutoVerifyDialog : Window
{
    public JsonObject? SavedConfig { get; private set; }

    public AutoVerifyDialog(EngineClient engine, JsonObject? currentConfig)
    {
        var (body, save, footer) = TurboForm.Create(this, "自动验证", "保存");
        bool compact = SystemParameters.WorkArea.Height < 400;
        var enable = new CheckBox
        {
            Content = "修改代码后自动验证", IsChecked = currentConfig?["verify_enabled"]?.GetValue<bool>() == true,
            Foreground = UiTheme.InkPrimary, FontSize = 14, FontWeight = FontWeights.SemiBold,
            MinHeight = 30, VerticalContentAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand,
        };
        body.Children.Add(enable);
        var hint = TurboForm.Label(compact ? "验证失败时，助手会尝试修复。" :
            "在工作区运行验证命令。未通过时，助手会根据报错尝试修复。", secondary: true);
        hint.Margin = new Thickness(0, 3, 0, compact ? 6 : 14);
        body.Children.Add(hint);

        var command = UiTheme.CreateInput("输入命令，或选择常用命令");
        command.Text = currentConfig?["verify_cmd"]?.GetValue<string>() ?? "";
        command.FontSize = 13;
        command.FontFamily = UiTheme.MonoFont;
        command.MinHeight = 36;
        command.Margin = new Thickness(0, 5, 0, compact ? 8 : 16);
        AutomationProperties.SetName(command, "验证命令");
        var presets = new (string Label, string Command)[]
        {
            ("Python unittest", "python -B -m unittest discover -s tests"),
            ("pytest", "pytest -q"), (".NET build", "dotnet build --nologo"), ("npm test", "npm test"),
        };
        var fill = UiTheme.CreatePillButton("常用命令 ▾", quiet: true);
        fill.MinHeight = 32;
        fill.FontSize = 13;
        fill.Foreground = UiTheme.InkSecondary;
        fill.Padding = new Thickness(7, 3, 7, 3);
        AutomationProperties.SetName(fill, "常用命令");
        var menu = new ContextMenu { PlacementTarget = fill, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        foreach (var (label, value) in presets)
        {
            var option = new MenuItem { Header = label, ToolTip = value };
            option.Click += (_, _) =>
            {
                command.Text = value;
                enable.IsChecked = true;
                command.Focus();
                command.CaretIndex = command.Text.Length;
            };
            menu.Items.Add(option);
        }
        fill.Click += (_, _) => menu.IsOpen = true;
        var line = new DockPanel();
        DockPanel.SetDock(fill, Dock.Right);
        line.Children.Add(fill);
        line.Children.Add(TurboForm.Label("验证命令"));
        body.Children.Add(line);
        body.Children.Add(command);

        var rounds = new ComboBox
        {
            Width = 96, MinHeight = 35, FontSize = 13, Cursor = Cursors.Hand,
            ItemsSource = Enumerable.Range(1, 5).Select(n => $"{n} 轮").ToArray(),
            SelectedIndex = Math.Clamp(currentConfig?["verify_max_rounds"]?.GetValue<int>() ?? 3, 1, 5) - 1,
        };
        AutomationProperties.SetName(rounds, "最多修复轮数");
        var limit = new DockPanel();
        DockPanel.SetDock(rounds, Dock.Right);
        limit.Children.Add(rounds);
        limit.Children.Add(TurboForm.Label("最多修复轮数"));
        body.Children.Add(limit);

        var feedback = TurboForm.Label("");
        feedback.Visibility = Visibility.Collapsed;
        feedback.Foreground = UiTheme.DangerText;
        feedback.MaxHeight = 60;
        feedback.TextTrimming = TextTrimming.CharacterEllipsis;
        feedback.Margin = new Thickness(0, 8, 0, 0);
        AutomationProperties.SetLiveSetting(feedback, AutomationLiveSetting.Polite);
        footer.Children.Insert(0, feedback);
        void Error(string message)
        {
            feedback.Text = message;
            feedback.ToolTip = message;
            feedback.Visibility = message.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            if (message.Length != 0) UiMotion.SlideFadeIn(feedback, fromY: 2, durationMs: 120);
        }
        command.TextChanged += (_, _) => Error("");
        enable.Click += (_, _) => Error("");
        save.Click += async (_, _) =>
        {
            if (!save.IsEnabled) return;
            var value = command.Text.Trim();
            if (enable.IsChecked == true && value.Length == 0)
            {
                Error("请填写验证命令，或关闭自动验证。");
                command.Focus();
                return;
            }
            if (value.Length > 300 && value.EnumerateRunes().Count() > 300)
            {
                Error("命令最多 300 个字符，请缩短后再保存。");
                command.Focus();
                return;
            }
            if (rounds.SelectedIndex < 0)
            {
                Error("请选择修复轮数。");
                rounds.Focus();
                return;
            }
            Error("");
            body.IsEnabled = footer.IsEnabled = false;
            save.Content = "正在保存…";
            try
            {
                var res = await engine.PostAsync("/api/turbo/config", new JsonObject
                {
                    ["verify_enabled"] = enable.IsChecked == true,
                    ["verify_cmd"] = value,
                    ["verify_max_rounds"] = rounds.SelectedIndex + 1,
                });
                if (!IsVisible) return;
                SavedConfig = res["config"]?.AsObject();
                DialogResult = true;
            }
            catch (Exception ex) { if (IsVisible) Error("保存失败。" + ex.Message); }
            finally
            {
                save.Content = "保存";
                body.IsEnabled = footer.IsEnabled = true;
            }
        };
    }
}

public sealed class WorkflowLaunchDialog : Window
{
    public string GoalText { get; private set; } = "";

    public WorkflowLaunchDialog(JsonObject workflow)
    {
        string name = UiTheme.StripDecorativeEmoji(workflow["name"]?.GetValue<string>() ?? "多角色流水线");
        var (body, go, _) = TurboForm.Create(this, "启动流水线", "开始执行");
        bool compact = SystemParameters.WorkArea.Height < 400;
        body.Children.Add(TurboForm.Label(name));
        if (workflow["description"]?.ToString() is { Length: > 0 } desc)
        {
            var hint = TurboForm.Label(desc, secondary: true);
            hint.Margin = new Thickness(0, compact ? 2 : 4, 0, 0);
            body.Children.Add(hint);
        }
        if (workflow["steps"] is JsonArray { Count: > 0 } steps)
        {
            var stages = new WrapPanel { Margin = new Thickness(0, compact ? 4 : 9, 0, 0) };
            int i = 0;
            foreach (var stage in steps.OfType<JsonObject>())
            {
                string label = UiTheme.StripDecorativeEmoji(stage["title"]?.ToString());
                var step = TurboForm.Label($"{++i}. {label}", secondary: true);
                step.Margin = new Thickness(0, 0, 14, 3);
                step.MaxWidth = Math.Max(120, Width - 108);
                stages.Children.Add(step);
            }
            body.Children.Add(stages);
        }
        var caption = TurboForm.Label("任务目标");
        caption.Margin = new Thickness(0, compact ? 5 : 14, 0, compact ? 3 : 6);
        body.Children.Add(caption);
        var input = UiTheme.CreateInput("输入目标或粘贴素材", multiline: true);
        input.Height = compact ? 64 : SystemParameters.WorkArea.Height < 430 ? 84 : 112;
        input.FontSize = 14;
        AutomationProperties.SetName(input, "任务目标");
        body.Children.Add(input);
        go.IsEnabled = false;
        go.ToolTip = "开始执行  Ctrl+Enter";
        AutomationProperties.SetAcceleratorKey(go, "Ctrl+Enter");
        input.TextChanged += (_, _) => go.IsEnabled = !string.IsNullOrWhiteSpace(input.Text);
        void Launch()
        {
            if (!go.IsEnabled) return;
            GoalText = input.Text.Trim();
            DialogResult = true;
        }
        go.Click += (_, _) => Launch();
        input.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || Keyboard.Modifiers != ModifierKeys.Control) return;
            e.Handled = true;
            if (!e.IsRepeat) Launch();
        };
        Loaded += (_, _) => input.Focus();
    }
}
