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
    private int _selectedIndex = 0;

    public CommandPaletteDialog(
        EngineClient engine,
        JsonArray roles,
        JsonArray workflows,
        JsonArray skills,
        Action onOpenBatch,
        Action<string> onRunWorkflow,
        Action<string> onSwitchRole,
        Action<string> onInsertSkill,
        Action onOpenAutoVerify,
        Action onToggleAutoRouter,
        Action<string> onOpenCenter)
    {
        _engine = engine;
        var (_, body) = StarryDialogChrome.WrapWindow(this, "极速指令面板（Ctrl+K）", 700, 610);

        _searchBox = UiTheme.CreateInputBox("输入关键词模糊搜索：批量 / 流水线 / 剪贴板翻译 / 排障 / 角色 / 技能 / 自愈…（↑↓ 选择，Enter 执行，Esc 关闭）");
        _searchBox.FontSize = 13.5;
        _searchBox.Padding = new Thickness(12, 9, 12, 9);
        _searchBox.Margin = new Thickness(0, 0, 0, 10);
        body.Children.Add(_searchBox);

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
        var copyBackBtn = UiTheme.CreatePillButton("📋 一键写回剪贴板", primary: true);
        copyBackBtn.Padding = new Thickness(11, 3.5, 11, 3.5);
        copyBackBtn.FontSize = 11.4;
        DockPanel.SetDock(copyBackBtn, Dock.Right);
        instHead.Children.Add(copyBackBtn);
        _instantMeta = new TextBlock
        {
            Text = "⚡ 闪电处理中…",
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = UiTheme.Lagoon,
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
                Clipboard.SetText(_instantResultBox.Text);
                _instantMeta.Text = "✅ 已写回系统剪贴板，按 Ctrl+V 即可直接粘贴！";
            }
        };
        instStack.Children.Add(_instantResultBox);
        _instantCard.Child = instStack;
        body.Children.Add(_instantCard);

        var scroller = new ScrollViewer
        {
            MaxHeight = 450,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = _listHost,
        };
        body.Children.Add(scroller);

        // 构造全部极速指令项
        string clipPreview = "";
        try { if (Clipboard.ContainsText()) clipPreview = Clipboard.GetText().Trim(); } catch { }
        string clipHint = string.IsNullOrEmpty(clipPreview)
            ? "当前剪贴板无文字"
            : $"剪贴板已有 {clipPreview.Length} 字：{clipPreview.Replace('\n', ' ')[..Math.Min(36, clipPreview.Length)]}…";

        _allItems.Add(new PaletteItem("批量处理", "⚡", "批量处理", "选择文件、网页或清单，逐项处理后汇总结果", "batch 批量 百路 mapreduce 文件夹 网页", () => { Close(); onOpenBatch(); return Task.CompletedTask; }));
        _allItems.Add(new PaletteItem("剪贴板", "🌐", "剪贴板快速互译（中英互译）", clipHint, "clipboard 剪贴板 翻译 translate 英文 中文", () => RunClipboardInstantAsync("translate", "剪贴板快速翻译")));
        _allItems.Add(new PaletteItem("剪贴板", "🛠️", "剪贴板报错定位与修复建议", clipHint, "clipboard 剪贴板 报错 error bug fix 堆栈", () => RunClipboardInstantAsync("fix_error", "报错定位与排障")));
        _allItems.Add(new PaletteItem("剪贴板", "📝", "剪贴板核心要点总结", clipHint, "clipboard 剪贴板 总结 summarize 提炼", () => RunClipboardInstantAsync("summarize", "剪贴板核心总结")));
        _allItems.Add(new PaletteItem("剪贴板", "✨", "剪贴板文本专业润色", clipHint, "clipboard 剪贴板 润色 polish 改写", () => RunClipboardInstantAsync("polish", "剪贴板专业润色")));
        _allItems.Add(new PaletteItem("剪贴板", "📊", "剪贴板提炼 Markdown 表格 / JSON", clipHint, "clipboard 剪贴板 表格 json extract 提取", () => RunClipboardInstantAsync("extract_json", "结构化信息提取")));

        // 多角色串联流水线
        foreach (var wf in workflows.OfType<JsonObject>())
        {
            string wfid = wf["id"]?.GetValue<string>() ?? "";
            string wfname = wf["name"]?.GetValue<string>() ?? wfid;
            string wfdesc = wf["description"]?.GetValue<string>() ?? "";
            string cleanTitle = wfname.Length > 2 && char.IsSurrogate(wfname[0]) ? wfname[2..].TrimStart() : wfname;
            _allItems.Add(new PaletteItem("串联流水线", "🔗", cleanTitle, wfdesc, $"pipeline workflow 流水线 {wfid} {wfname} {wfdesc}", () =>
            {
                Close();
                onRunWorkflow(wfid);
                return Task.CompletedTask;
            }));
        }

        // 提效控制
        _allItems.Add(new PaletteItem("提效控制", "⚡", "切换智能极速分流（Auto-Router）", "轻量问答自动 0.8s 走 dsv4.1 直出，重任务保留旗舰大脑", "router 分流 极速 提速 auto", () => { Close(); onToggleAutoRouter(); return Task.CompletedTask; }));
        _allItems.Add(new PaletteItem("提效控制", "🔁", "配置自动验证自愈闭环（Auto-Verify）", "改完代码自动跑单测/编译，失败自动回喂 stderr 修复至绿灯", "verify 自愈 自动验证 测试 ralph loop", () => { Close(); onOpenAutoVerify(); return Task.CompletedTask; }));
        _allItems.Add(new PaletteItem("提效控制", "🗜", "立即压缩当前会话长上下文", "把前文多轮归档为高密度纪要，省 Token 且提速响应", "compact 压缩 上下文 清空", () => { Close(); onOpenCenter("compact"); return Task.CompletedTask; }));

        // Agent OS 中枢
        _allItems.Add(new PaletteItem("Agent 中枢", "🔌", "打开外部 MCP / Skills / 知识库中心", "查看常驻温热 MCP 池、SOP 与本地 FTS5 知识库", "mcp skills rag 扩展 知识库", () => { Close(); onOpenCenter("mcp"); return Task.CompletedTask; }));
        _allItems.Add(new PaletteItem("Agent 中枢", "🛡️", "打开文件 Diff 一键回滚与权限策略", "检查写前快照、撤销改动与查看审计日志", "diff rollback safety 变更 回滚 权限", () => { Close(); onOpenCenter("diff"); return Task.CompletedTask; }));
        _allItems.Add(new PaletteItem("Agent 中枢", "⏰", "打开后台定时与文件夹值守中心", "Cron / 每日简报 / 目录新增自动触发", "automation cron 定时 监听 自动", () => { Close(); onOpenCenter("auto"); return Task.CompletedTask; }));
        _allItems.Add(new PaletteItem("Agent 中枢", "🌐", "打开真实浏览器操控引擎（CDP）", "操控可视化 Edge / Chrome 网页并保留登录态", "browser cdp 浏览器 网页", () => { Close(); onOpenCenter("browser"); return Task.CompletedTask; }));
        _allItems.Add(new PaletteItem("Agent 中枢", "✨", "打开星穹快捷导航中心", "切换小伴形态与快捷工作台", "hub 星穹 快捷", () => { Close(); onOpenCenter("hub"); return Task.CompletedTask; }));

        // Skills SOP
        foreach (var sk in skills.OfType<JsonObject>())
        {
            string sid = sk["id"]?.GetValue<string>() ?? "";
            string sname = sk["name"]?.GetValue<string>() ?? sid;
            string sdesc = sk["description"]?.GetValue<string>() ?? "";
            _allItems.Add(new PaletteItem("技能 SOP", "🧩", $"/{sid} · {sname}", sdesc, $"skill 技能 /{sid} {sname} {sdesc}", () =>
            {
                Close();
                onInsertSkill($"/{sid} ");
                return Task.CompletedTask;
            }));
        }

        // 快速切角色
        foreach (var r in roles.OfType<JsonObject>())
        {
            string rid = r["id"]?.GetValue<string>() ?? "";
            string rname = r["name"]?.GetValue<string>() ?? rid;
            string rdesc = r["description"]?.GetValue<string>() ?? "";
            _allItems.Add(new PaletteItem("切换伙伴", "👤", $"切换到：{rname}", rdesc, $"role 角色 切换 {rid} {rname} {rdesc}", () =>
            {
                Close();
                onSwitchRole(rid);
                return Task.CompletedTask;
            }));
        }

        _searchBox.TextChanged += (_, _) => { _selectedIndex = 0; RefreshList(); };
        PreviewKeyDown += async (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Close();
            }
            else if (e.Key == Key.Down && _filtered.Count > 0)
            {
                e.Handled = true;
                _selectedIndex = (_selectedIndex + 1) % _filtered.Count;
                RenderFiltered();
            }
            else if (e.Key == Key.Up && _filtered.Count > 0)
            {
                e.Handled = true;
                _selectedIndex = (_selectedIndex - 1 + _filtered.Count) % _filtered.Count;
                RenderFiltered();
            }
            else if (e.Key == Key.Enter && _filtered.Count > 0)
            {
                e.Handled = true;
                await _filtered[Math.Clamp(_selectedIndex, 0, _filtered.Count - 1)].Execute();
            }
        };

        Loaded += (_, _) =>
        {
            RefreshList();
            _searchBox.Focus();
        };
    }

    private async Task RunClipboardInstantAsync(string action, string label)
    {
        string text = "";
        try { if (Clipboard.ContainsText()) text = Clipboard.GetText().Trim(); } catch { }
        if (string.IsNullOrWhiteSpace(text))
        {
            _instantCard.Visibility = Visibility.Visible;
            _instantMeta.Text = "⚠ 系统剪贴板当前没有文字，请先复制一段内容再试。";
            _instantResultBox.Text = "";
            return;
        }
        _instantCard.Visibility = Visibility.Visible;
        _instantMeta.Text = $"{label} · 正在极速处理（共 {text.Length} 字）…";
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
            _instantMeta.Text = $"✅ {label} 完成 · {mdl} · {sec:0.1}s";
            _instantResultBox.Text = res["output"]?.GetValue<string>() ?? "";
        }
        catch (Exception ex)
        {
            _instantMeta.Text = $"❌ 处理失败：{ex.Message}";
        }
    }

    private void RefreshList()
    {
        string q = _searchBox.Text.Trim().ToLowerInvariant();
        _filtered.Clear();
        foreach (var item in _allItems)
        {
            if (string.IsNullOrEmpty(q) || item.SearchKey.ToLowerInvariant().Contains(q) || item.Title.ToLowerInvariant().Contains(q))
            {
                _filtered.Add(item);
                if (_filtered.Count >= 22) break;
            }
        }
        RenderFiltered();
    }

    private void RenderFiltered()
    {
        _listHost.Children.Clear();
        if (_filtered.Count == 0)
        {
            _listHost.Children.Add(new TextBlock
            {
                Text = "没有匹配的指令，换个关键词试试（例如：批量、翻译、流水线、自愈）。",
                FontSize = 12,
                Foreground = UiTheme.InkMuted,
                Margin = new Thickness(4, 10, 4, 10),
            });
            return;
        }
        for (int i = 0; i < _filtered.Count; i++)
        {
            var item = _filtered[i];
            int idx = i;
            bool selected = i == _selectedIndex;
            var card = new Border
            {
                Background = selected ? UiTheme.CardHover : UiTheme.CardWhite,
                BorderBrush = selected ? UiTheme.LineStrong : UiTheme.LineBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(12, 8, 12, 8),
                Margin = new Thickness(0, 0, 0, 5),
                Cursor = Cursors.Hand,
            };
            var dock = new DockPanel();
            var catPill = new Border
            {
                Background = UiTheme.CardSoft,
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(7, 2, 7, 2),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = item.Category, FontSize = 10.6, Foreground = UiTheme.Lagoon },
            };
            DockPanel.SetDock(catPill, Dock.Right);
            dock.Children.Add(catPill);

            var left = new StackPanel();
            left.Children.Add(new TextBlock
            {
                Text = $"{item.Icon}  {item.Title}",
                FontSize = 12.6,
                FontWeight = FontWeights.SemiBold,
                Foreground = UiTheme.InkPrimary,
            });
            if (!string.IsNullOrWhiteSpace(item.Subtitle))
            {
                left.Children.Add(new TextBlock
                {
                    Text = item.Subtitle,
                    FontSize = 11.1,
                    Foreground = UiTheme.InkMuted,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Margin = new Thickness(20, 2, 12, 0),
                });
            }
            dock.Children.Add(left);
            card.Child = dock;
            card.MouseEnter += (_, _) => { _selectedIndex = idx; };
            card.MouseLeftButtonUp += async (_, _) => await item.Execute();
            _listHost.Children.Add(card);
        }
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
