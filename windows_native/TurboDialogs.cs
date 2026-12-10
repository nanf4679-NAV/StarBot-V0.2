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
// 1. 批量百路 Map-Reduce 流水线中心（一次吞几十个文件 / 网页 / 清单）
// =========================================================================
public sealed class BatchMapReduceDialog : Window
{
    private readonly EngineClient _engine;
    private readonly Button _tabFiles;
    private readonly Button _tabUrls;
    private readonly Button _tabItems;
    private readonly Button _tabHistory;
    private readonly StackPanel _sourceHost = new();
    private readonly TextBox _mapPromptBox;
    private readonly TextBox _reducePromptBox;
    private readonly CheckBox _reduceCheck;
    private readonly TextBlock _statusText;
    private readonly Button _startBtn;
    private readonly Button _cancelBtn;
    private readonly Border _progressCard;
    private readonly TextBlock _progressTitle;
    private readonly Border _progressFill;
    private readonly StackPanel _resultHost = new();
    private readonly DispatcherTimer _pollTimer;

    private string _activeTab = "files";
    private int _concurrency = 16;
    private readonly Dictionary<int, Button> _concButtons = new();
    private string _selectedFolder = "";
    private string _folderGlob = "*";
    private readonly List<string> _pickedFiles = new();
    private string _urlsRaw = "";
    private string _itemsRaw = "";
    private string _activeBatchId = "";
    private JsonArray _presets = new();
    private JsonArray _history = new();
    private readonly WrapPanel _presetRow = new() { Margin = new Thickness(0, 0, 0, 8) };

    public BatchMapReduceDialog(EngineClient engine, string initialTab = "files")
    {
        _engine = engine;
        _activeTab = initialTab;
        AllowDrop = true;
        Drop += OnFilesDropped;

        var (_, body) = StarryDialogChrome.WrapWindow(this, "⚡ 批量百路 Map-Reduce 流水线（文件夹 · 多文件 · 多网页 · 清单）", 920, 760);

        // 顶部来源切换栏
        var tabRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        _tabFiles = UiTheme.CreatePillButton("📁 文件夹 / 多文件（支持拖放）", primary: true);
        _tabUrls = UiTheme.CreatePillButton("🌐 批量网页 URL");
        _tabItems = UiTheme.CreatePillButton("📝 清单 / CSV 行");
        _tabHistory = UiTheme.CreatePillButton("🕘 历史批次");
        foreach (var b in new[] { _tabFiles, _tabUrls, _tabItems }) b.Margin = new Thickness(0, 0, 8, 0);
        _tabFiles.Click += (_, _) => SwitchSourceTab("files");
        _tabUrls.Click += (_, _) => SwitchSourceTab("urls");
        _tabItems.Click += (_, _) => SwitchSourceTab("items");
        _tabHistory.Click += async (_, _) => { SwitchSourceTab("history"); await LoadMetaAsync(); RenderSourceTab(); };
        tabRow.Children.Add(_tabFiles);
        tabRow.Children.Add(_tabUrls);
        tabRow.Children.Add(_tabItems);
        tabRow.Children.Add(_tabHistory);
        body.Children.Add(tabRow);

        _statusText = new TextBlock
        {
            FontSize = 11.8,
            Foreground = UiTheme.Lagoon,
            Margin = new Thickness(2, 0, 2, 6),
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed,
        };
        body.Children.Add(_statusText);

        var scroller = new ScrollViewer
        {
            MaxHeight = 620,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        var contentStack = new StackPanel();

        // 1. 来源输入区
        var sourceCard = CreateGlassCard();
        sourceCard.Child = _sourceHost;
        contentStack.Children.Add(sourceCard);

        // 2. 模板与批量处理指令区
        var promptCard = CreateGlassCard();
        var promptStack = new StackPanel();
        promptStack.Children.Add(new TextBlock
        {
            Text = "一键高频模板（点击自动填充 Map 并发指令与 Reduce 汇总要求）：",
            FontSize = 11.6,
            Foreground = UiTheme.InkSecondary,
            Margin = new Thickness(0, 0, 0, 6),
        });
        promptStack.Children.Add(_presetRow);

        _mapPromptBox = UiTheme.CreateInputBox("填写每个文件/网页/条目要并行执行的处理指令（例如：提取合同甲方、金额、日期与风险点）…", multiline: true);
        _mapPromptBox.Height = 88;
        _mapPromptBox.Margin = new Thickness(0, 0, 0, 8);
        promptStack.Children.Add(_mapPromptBox);

        // 并发路数 + Reduce 选项 + 执行按钮
        var ctrlDock = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 0, 0, 6) };
        var concWrap = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        concWrap.Children.Add(new TextBlock
        {
            Text = "真并发路数：",
            FontSize = 11.8,
            Foreground = UiTheme.InkSecondary,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0),
        });
        foreach (int n in new[] { 4, 8, 16, 24, 32 })
        {
            int cap = n;
            var p = UiTheme.CreatePillButton($"{n} 路");
            p.Padding = new Thickness(9, 3, 9, 3);
            p.FontSize = 11.3;
            p.Margin = new Thickness(0, 0, 5, 0);
            p.Click += (_, _) => { _concurrency = cap; StyleConcButtons(); };
            _concButtons[n] = p;
            concWrap.Children.Add(p);
        }
        StyleConcButtons();
        DockPanel.SetDock(concWrap, Dock.Left);
        ctrlDock.Children.Add(concWrap);

        var runBtnRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        _cancelBtn = UiTheme.CreatePillButton("⏹ 停止批次");
        _cancelBtn.Foreground = UiTheme.DangerText;
        _cancelBtn.BorderBrush = UiTheme.BrushHex("#7E2844");
        _cancelBtn.Margin = new Thickness(0, 0, 8, 0);
        _cancelBtn.Visibility = Visibility.Collapsed;
        _cancelBtn.Click += async (_, _) => await CancelActiveBatchAsync();

        _startBtn = UiTheme.CreatePillButton("⚡ 启动百路并行处理", primary: true);
        _startBtn.Padding = new Thickness(16, 6, 16, 6);
        _startBtn.Click += async (_, _) => await StartBatchAsync();

        runBtnRow.Children.Add(_cancelBtn);
        runBtnRow.Children.Add(_startBtn);
        DockPanel.SetDock(runBtnRow, Dock.Right);
        ctrlDock.Children.Add(runBtnRow);
        promptStack.Children.Add(ctrlDock);

        _reduceCheck = new CheckBox
        {
            Content = "全部并行完成后，自动用旗舰主脑生成横向对比与综合结论报告（Reduce 阶段）",
            IsChecked = true,
            Foreground = UiTheme.InkPrimary,
            FontSize = 11.6,
            Margin = new Thickness(0, 2, 0, 6),
        };
        promptStack.Children.Add(_reduceCheck);

        _reducePromptBox = UiTheme.CreateInputBox("可选：自定义 Reduce 汇总要求（留空自动生成对比表、风险预警与结论摘要）…");
        _reducePromptBox.Height = 32;
        promptStack.Children.Add(_reducePromptBox);

        promptCard.Child = promptStack;
        contentStack.Children.Add(promptCard);

        // 3. 实时进度条卡片
        _progressCard = CreateGlassCard();
        _progressCard.Visibility = Visibility.Collapsed;
        var progStack = new StackPanel();
        _progressTitle = new TextBlock
        {
            FontSize = 12.4,
            FontWeight = FontWeights.SemiBold,
            Foreground = UiTheme.InkPrimary,
            Margin = new Thickness(0, 0, 0, 6),
        };
        progStack.Children.Add(_progressTitle);
        var track = new Border
        {
            Height = 8,
            CornerRadius = new CornerRadius(4),
            Background = UiTheme.BrushHex("#181B24"),
            ClipToBounds = true,
        };
        _progressFill = new Border
        {
            Height = 8,
            Width = 0,
            HorizontalAlignment = HorizontalAlignment.Left,
            CornerRadius = new CornerRadius(4),
            Background = UiTheme.NebulaGradient,
        };
        track.Child = _progressFill;
        progStack.Children.Add(track);
        _progressCard.Child = progStack;
        contentStack.Children.Add(_progressCard);

        // 4. 结果展示与一键导出区
        contentStack.Children.Add(_resultHost);

        scroller.Content = contentStack;
        body.Children.Add(scroller);

        _pollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
        _pollTimer.Tick += async (_, _) => await PollActiveBatchAsync();
        Closed += (_, _) => _pollTimer.Stop();

        Loaded += async (_, _) =>
        {
            await LoadMetaAsync();
            SwitchSourceTab(_activeTab);
        };
    }

    private static Border CreateGlassCard() => new()
    {
        Background = UiTheme.BrushHex("#12141B"),
        BorderBrush = UiTheme.LineBorder,
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(12),
        Padding = new Thickness(14, 11, 14, 11),
        Margin = new Thickness(0, 0, 0, 10),
    };

    private void StyleConcButtons()
    {
        foreach (var (n, b) in _concButtons)
        {
            bool active = n == _concurrency;
            b.Background = active ? UiTheme.BrushHex("#F4F4F6") : UiTheme.CardSoft;
            b.Foreground = active ? UiTheme.BrushHex("#09090B") : UiTheme.InkSecondary;
            b.BorderBrush = active ? UiTheme.BrushHex("#E4E4E7") : UiTheme.LineBorder;
        }
    }

    private void ShowStatus(string msg, bool err = false)
    {
        _statusText.Text = msg;
        _statusText.Foreground = err ? UiTheme.DangerText : UiTheme.Lagoon;
        _statusText.Visibility = string.IsNullOrWhiteSpace(msg) ? Visibility.Collapsed : Visibility.Visible;
    }

    private async Task LoadMetaAsync()
    {
        try
        {
            var data = await _engine.GetAsync("/api/turbo/batch");
            _presets = data["presets"]?.AsArray() ?? new JsonArray();
            _history = data["batches"]?.AsArray() ?? new JsonArray();
            RenderPresets();
        }
        catch (Exception ex)
        {
            ShowStatus("加载批量配置失败：" + ex.Message, err: true);
        }
    }

    private void RenderPresets()
    {
        _presetRow.Children.Clear();
        foreach (var p in _presets.OfType<JsonObject>())
        {
            string pname = p["name"]?.GetValue<string>() ?? "";
            string mp = p["map_prompt"]?.GetValue<string>() ?? "";
            string rp = p["reduce_prompt"]?.GetValue<string>() ?? "";
            var chip = UiTheme.CreatePillButton(pname, lagoon: true);
            chip.Padding = new Thickness(10, 4, 10, 4);
            chip.FontSize = 11.3;
            chip.Margin = new Thickness(0, 0, 6, 5);
            chip.ToolTip = p["description"]?.GetValue<string>() ?? "";
            chip.Click += (_, _) =>
            {
                _mapPromptBox.Text = mp;
                _reducePromptBox.Text = rp;
                ShowStatus($"已套用模板「{pname}」，可直接点击启动百路并行处理！");
            };
            _presetRow.Children.Add(chip);
        }
        if (string.IsNullOrWhiteSpace(_mapPromptBox.Text) && _presets.FirstOrDefault() is JsonObject first)
        {
            _mapPromptBox.Text = first["map_prompt"]?.GetValue<string>() ?? "";
            _reducePromptBox.Text = first["reduce_prompt"]?.GetValue<string>() ?? "";
        }
    }

    private void SwitchSourceTab(string tab)
    {
        _activeTab = tab;
        void SetTab(Button b, bool active)
        {
            b.Background = active ? UiTheme.BrushHex("#F4F4F6") : UiTheme.CardSoft;
            b.Foreground = active ? UiTheme.BrushHex("#09090B") : UiTheme.InkSecondary;
            b.BorderBrush = active ? UiTheme.BrushHex("#E4E4E7") : UiTheme.LineBorder;
        }
        SetTab(_tabFiles, tab == "files");
        SetTab(_tabUrls, tab == "urls");
        SetTab(_tabItems, tab == "items");
        SetTab(_tabHistory, tab == "history");
        RenderSourceTab();
    }

    private void RenderSourceTab()
    {
        _sourceHost.Children.Clear();
        if (_activeTab == "files")
        {
            _sourceHost.Children.Add(new TextBlock
            {
                Text = "一次选择整个文件夹或勾选几十份文件（支持 PDF / Word / Excel / PPT / 全部源码与文本，也可直接把文件或目录拖进本窗口）：",
                FontSize = 11.8,
                Foreground = UiTheme.InkSecondary,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 8),
            });
            var row = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var folderBox = UiTheme.CreateInputBox("目标文件夹路径（留空则处理下方已勾选多文件）…");
            folderBox.Text = _selectedFolder;
            folderBox.TextChanged += (_, _) => _selectedFolder = folderBox.Text.Trim();
            Grid.SetColumn(folderBox, 0);
            row.Children.Add(folderBox);

            var globBox = UiTheme.CreateInputBox("过滤如 *.py;*.pdf");
            globBox.Text = _folderGlob;
            globBox.TextChanged += (_, _) => _folderGlob = string.IsNullOrWhiteSpace(globBox.Text) ? "*" : globBox.Text.Trim();
            Grid.SetColumn(globBox, 2);
            row.Children.Add(globBox);

            var pickFolderBtn = UiTheme.CreatePillButton("📁 选文件夹", lagoon: true);
            pickFolderBtn.Click += async (_, _) =>
            {
                var dlg = new OpenFolderDialog { Title = "选择要批量百路处理的文件夹" };
                if (dlg.ShowDialog(this) == true)
                {
                    _selectedFolder = dlg.FolderName;
                    _pickedFiles.Clear();
                    folderBox.Text = _selectedFolder;
                    await ScanFolderPreviewAsync();
                }
            };
            Grid.SetColumn(pickFolderBtn, 4);
            row.Children.Add(pickFolderBtn);

            var pickFilesBtn = UiTheme.CreatePillButton("📄 多选文件");
            pickFilesBtn.Click += (_, _) =>
            {
                var dlg = new OpenFileDialog { Title = "多选要并行处理的文件（最多 100 份）", Multiselect = true };
                if (dlg.ShowDialog(this) == true)
                {
                    _selectedFolder = "";
                    folderBox.Text = "";
                    foreach (var fp in dlg.FileNames)
                    {
                        if (!_pickedFiles.Contains(fp) && _pickedFiles.Count < 100) _pickedFiles.Add(fp);
                    }
                    ShowStatus($"已载入 {_pickedFiles.Count} 份待处理文件。");
                    RenderSourceTab();
                }
            };
            Grid.SetColumn(pickFilesBtn, 6);
            row.Children.Add(pickFilesBtn);
            _sourceHost.Children.Add(row);

            var summaryRow = new DockPanel();
            if (_pickedFiles.Count > 0)
            {
                var clearBtn = UiTheme.CreatePillButton("清空已选");
                clearBtn.Padding = new Thickness(9, 2, 9, 2);
                clearBtn.FontSize = 11;
                clearBtn.Click += (_, _) => { _pickedFiles.Clear(); RenderSourceTab(); };
                DockPanel.SetDock(clearBtn, Dock.Right);
                summaryRow.Children.Add(clearBtn);
                summaryRow.Children.Add(new TextBlock
                {
                    Text = $"已选 {_pickedFiles.Count} 份文件：" + string.Join("、", _pickedFiles.Take(6).Select(Path.GetFileName)) + (_pickedFiles.Count > 6 ? $" 等 {_pickedFiles.Count} 份" : ""),
                    FontSize = 11.6,
                    Foreground = UiTheme.Lagoon,
                    TextWrapping = TextWrapping.Wrap,
                    VerticalAlignment = VerticalAlignment.Center,
                });
            }
            else if (!string.IsNullOrWhiteSpace(_selectedFolder))
            {
                var scanBtn = UiTheme.CreatePillButton("🔎 预览匹配文件数");
                scanBtn.Padding = new Thickness(10, 2, 10, 2);
                scanBtn.FontSize = 11.2;
                scanBtn.Click += async (_, _) => await ScanFolderPreviewAsync();
                DockPanel.SetDock(scanBtn, Dock.Right);
                summaryRow.Children.Add(scanBtn);
                summaryRow.Children.Add(new TextBlock
                {
                    Text = $"将递归扫描目录「{_selectedFolder}」（过滤：{_folderGlob}，自动跳过 .git / node_modules / bin / obj）",
                    FontSize = 11.5,
                    Foreground = UiTheme.InkMuted,
                    TextWrapping = TextWrapping.Wrap,
                    VerticalAlignment = VerticalAlignment.Center,
                });
            }
            else
            {
                summaryRow.Children.Add(new TextBlock
                {
                    Text = "💡 提示：可直接从桌面或资源管理器把整个文件夹或几十份 PDF/Word/代码文件拖进本窗口！",
                    FontSize = 11.4,
                    Foreground = UiTheme.InkMuted,
                });
            }
            _sourceHost.Children.Add(summaryRow);
        }
        else if (_activeTab == "urls")
        {
            _sourceHost.Children.Add(new TextBlock
            {
                Text = "每行粘贴一个网页 URL（最多 100 个，并行抓取正文并交由高速模型同步提炼与横向对比）：",
                FontSize = 11.8,
                Foreground = UiTheme.InkSecondary,
                Margin = new Thickness(0, 0, 0, 6),
            });
            var box = UiTheme.CreateInputBox("https://example.com/article-1\nhttps://example.com/article-2\n…", multiline: true);
            box.Height = 96;
            box.Text = _urlsRaw;
            box.TextChanged += (_, _) => _urlsRaw = box.Text;
            _sourceHost.Children.Add(box);
        }
        else if (_activeTab == "items")
        {
            _sourceHost.Children.Add(new TextBlock
            {
                Text = "每行一条待处理内容、CSV 行、客户反馈、候选标题或独立子任务（最多 100 条同时并行）：",
                FontSize = 11.8,
                Foreground = UiTheme.InkSecondary,
                Margin = new Thickness(0, 0, 0, 6),
            });
            var box = UiTheme.CreateInputBox("每行输入一条独立内容…", multiline: true);
            box.Height = 96;
            box.Text = _itemsRaw;
            box.TextChanged += (_, _) => _itemsRaw = box.Text;
            _sourceHost.Children.Add(box);
        }
        else
        {
            if (_history.Count == 0)
            {
                _sourceHost.Children.Add(new TextBlock
                {
                    Text = "还没有批量历史记录，去前面选一批文件或链接试跑一次吧！",
                    FontSize = 12,
                    Foreground = UiTheme.InkMuted,
                });
                return;
            }
            foreach (var h in _history.OfType<JsonObject>())
            {
                string bid = h["id"]?.GetValue<string>() ?? "";
                string bname = h["name"]?.GetValue<string>() ?? bid;
                string st = h["status"]?.GetValue<string>() ?? "";
                int okN = h["succeeded"]?.GetValue<int>() ?? 0;
                int tot = h["total"]?.GetValue<int>() ?? 0;
                double sec = h["wall_seconds"]?.GetValue<double>() ?? 0;
                int conc = h["concurrency"]?.GetValue<int>() ?? 0;

                var row = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
                var right = new StackPanel { Orientation = Orientation.Horizontal };
                var openBtn = UiTheme.CreatePillButton("查看与导出", lagoon: true);
                openBtn.Padding = new Thickness(10, 3, 10, 3);
                openBtn.FontSize = 11.2;
                openBtn.Margin = new Thickness(0, 0, 6, 0);
                openBtn.Click += async (_, _) =>
                {
                    _activeBatchId = bid;
                    var full = await _engine.GetAsync($"/api/turbo/batch?id={Uri.EscapeDataString(bid)}");
                    RenderBatchResult(full);
                };
                var delBtn = UiTheme.CreatePillButton("删除");
                delBtn.Padding = new Thickness(9, 3, 9, 3);
                delBtn.FontSize = 11.2;
                delBtn.Foreground = UiTheme.DangerText;
                delBtn.Click += async (_, _) =>
                {
                    await _engine.PostAsync("/api/turbo/batch", new JsonObject { ["action"] = "delete", ["id"] = bid });
                    await LoadMetaAsync();
                    RenderSourceTab();
                };
                right.Children.Add(openBtn);
                right.Children.Add(delBtn);
                DockPanel.SetDock(right, Dock.Right);
                row.Children.Add(right);

                row.Children.Add(new TextBlock
                {
                    Text = $"{bname}  ·  {st}（{okN}/{tot} · {conc} 路 · {sec:0.1}s）",
                    FontSize = 12,
                    Foreground = UiTheme.InkPrimary,
                    VerticalAlignment = VerticalAlignment.Center,
                });
                _sourceHost.Children.Add(row);
            }
        }
    }

    private void OnFilesDropped(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] dropped || dropped.Length == 0) return;
        if (dropped.Length == 1 && Directory.Exists(dropped[0]))
        {
            _selectedFolder = dropped[0];
            _pickedFiles.Clear();
            SwitchSourceTab("files");
            _ = ScanFolderPreviewAsync();
        }
        else
        {
            _selectedFolder = "";
            foreach (var p in dropped)
            {
                if (File.Exists(p) && !_pickedFiles.Contains(p) && _pickedFiles.Count < 100)
                {
                    _pickedFiles.Add(p);
                }
            }
            SwitchSourceTab("files");
            ShowStatus($"已拖入 {_pickedFiles.Count} 份待处理文件，可直接点击启动百路并行处理！");
        }
    }

    private async Task ScanFolderPreviewAsync()
    {
        if (string.IsNullOrWhiteSpace(_selectedFolder)) return;
        try
        {
            var res = await _engine.PostAsync("/api/turbo/scan-folder", new JsonObject
            {
                ["folder"] = _selectedFolder,
                ["glob"] = _folderGlob,
                ["max_items"] = 100,
            });
            int cnt = res["count"]?.GetValue<int>() ?? 0;
            ShowStatus(cnt > 0
                ? $"✓ 扫描完成：匹配到 {cnt} 份可读文档/代码文件，可一键并发处理！"
                : "该目录在当前过滤条件下未匹配到支持的文件。", err: cnt == 0);
        }
        catch (Exception ex)
        {
            ShowStatus("扫描文件夹失败：" + ex.Message, err: true);
        }
    }

    private async Task StartBatchAsync()
    {
        string mp = _mapPromptBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(mp))
        {
            ShowStatus("请先选择模板或填写批量处理指令。", err: true);
            return;
        }
        var payload = new JsonObject
        {
            ["action"] = "start",
            ["map_prompt"] = mp,
            ["reduce_enabled"] = _reduceCheck.IsChecked == true,
            ["reduce_prompt"] = _reducePromptBox.Text.Trim(),
            ["concurrency"] = _concurrency,
        };
        if (_activeTab == "files")
        {
            if (_pickedFiles.Count > 0)
            {
                payload["source_type"] = "files";
                var arr = new JsonArray();
                foreach (var fp in _pickedFiles) arr.Add(fp);
                payload["files"] = arr;
            }
            else if (!string.IsNullOrWhiteSpace(_selectedFolder))
            {
                payload["source_type"] = "folder";
                payload["folder"] = _selectedFolder;
                payload["glob"] = _folderGlob;
            }
            else
            {
                ShowStatus("请先选择文件夹、多选文件或直接拖放文件进窗口。", err: true);
                return;
            }
        }
        else if (_activeTab == "urls")
        {
            payload["source_type"] = "urls";
            payload["urls"] = _urlsRaw;
        }
        else if (_activeTab == "items")
        {
            payload["source_type"] = "items";
            payload["items"] = _itemsRaw;
        }
        else
        {
            ShowStatus("请切回「文件夹/多文件」「批量网页」或「清单」发起新批次。", err: true);
            return;
        }

        try
        {
            _startBtn.IsEnabled = false;
            ShowStatus("正在启动高并发批量流水线…");
            var job = await _engine.PostAsync("/api/turbo/batch", payload);
            _activeBatchId = job["id"]?.GetValue<string>() ?? "";
            _cancelBtn.Visibility = Visibility.Visible;
            _progressCard.Visibility = Visibility.Visible;
            RenderBatchResult(job);
            _pollTimer.Start();
        }
        catch (Exception ex)
        {
            _startBtn.IsEnabled = true;
            ShowStatus("启动批量任务失败：" + ex.Message, err: true);
        }
    }

    private async Task CancelActiveBatchAsync()
    {
        if (string.IsNullOrEmpty(_activeBatchId)) return;
        try
        {
            await _engine.PostAsync("/api/turbo/batch", new JsonObject { ["action"] = "cancel", ["id"] = _activeBatchId });
            ShowStatus("已发送停止信号，正在回收并发工作线程…");
        }
        catch { }
    }

    private async Task PollActiveBatchAsync()
    {
        if (string.IsNullOrEmpty(_activeBatchId))
        {
            _pollTimer.Stop();
            return;
        }
        try
        {
            var job = await _engine.GetAsync($"/api/turbo/batch?id={Uri.EscapeDataString(_activeBatchId)}");
            RenderBatchResult(job);
            string st = job["status"]?.GetValue<string>() ?? "";
            if (st is "done" or "failed" or "cancelled" or "interrupted")
            {
                _pollTimer.Stop();
                _startBtn.IsEnabled = true;
                _cancelBtn.Visibility = Visibility.Collapsed;
                await LoadMetaAsync();
            }
        }
        catch { }
    }

    private void RenderBatchResult(JsonObject job)
    {
        string bid = job["id"]?.GetValue<string>() ?? "";
        string st = job["status"]?.GetValue<string>() ?? "";
        int total = Math.Max(1, job["total"]?.GetValue<int>() ?? 1);
        int comp = job["completed"]?.GetValue<int>() ?? 0;
        int okN = job["succeeded"]?.GetValue<int>() ?? 0;
        int failN = job["failed"]?.GetValue<int>() ?? 0;
        int conc = job["concurrency"]?.GetValue<int>() ?? _concurrency;
        double sec = job["wall_seconds"]?.GetValue<double>() ?? 0;
        string mdl = job["model"]?.GetValue<string>() ?? "";

        _progressCard.Visibility = Visibility.Visible;
        string phaseText = st switch
        {
            "running" => $"⚡ {conc} 路真并发 Map 执行中（{mdl}）· {comp}/{total} · 成功 {okN} · 耗时 {sec:0.1}s",
            "reducing" => $"🧠 Map 全部完成（{okN}/{total}，{sec:0.1}s），旗舰大脑正在 Reduce 综合汇总对比…",
            "done" => $"✅ 批量流水线完成！成功 {okN}/{total}（失败 {failN}）· {conc} 路并发 · 总耗时 {sec:0.1}s",
            "cancelled" => $"⏹ 已停止批次（已完成 {comp}/{total}，成功 {okN}）",
            _ => $"⚠ 批次结束（状态：{st}，成功 {okN}/{total}）",
        };
        _progressTitle.Text = phaseText;
        double ratio = st == "done" ? 1.0 : Math.Min(1.0, (double)comp / total);
        _progressFill.Width = Math.Max(12, ratio * 840.0);

        _resultHost.Children.Clear();

        // 导出操作栏
        if (st is "done" or "cancelled" or "failed")
        {
            var exportRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
            Button MakeExportBtn(string label, string fmt, string filter, bool primary = false)
            {
                var b = UiTheme.CreatePillButton(label, primary: primary, lagoon: !primary);
                b.Margin = new Thickness(0, 0, 8, 0);
                b.Padding = new Thickness(12, 4.5, 12, 4.5);
                b.Click += async (_, _) =>
                {
                    try
                    {
                        var exp = await _engine.GetAsync($"/api/turbo/batch/export?id={Uri.EscapeDataString(bid)}&format={fmt}");
                        var dlg = new SaveFileDialog
                        {
                            FileName = exp["filename"]?.GetValue<string>() ?? $"starbot-batch.{fmt}",
                            Filter = filter,
                        };
                        if (dlg.ShowDialog(this) == true)
                        {
                            await File.WriteAllTextAsync(dlg.FileName, exp["content"]?.GetValue<string>() ?? "", new UTF8Encoding(false));
                            ShowStatus($"✓ 已导出到：{dlg.FileName}");
                        }
                    }
                    catch (Exception ex)
                    {
                        ShowStatus("导出失败：" + ex.Message, err: true);
                    }
                };
                return b;
            }
            exportRow.Children.Add(MakeExportBtn("📊 导出 Excel CSV", "csv", "CSV 表格 (*.csv)|*.csv", primary: true));
            exportRow.Children.Add(MakeExportBtn("📄 导出 Markdown 报告", "markdown", "Markdown 文档 (*.md)|*.md"));
            exportRow.Children.Add(MakeExportBtn("🧾 导出 JSON", "json", "JSON 数据 (*.json)|*.json"));

            string reduceOut = job["reduce_output"]?.GetValue<string>() ?? "";
            if (!string.IsNullOrWhiteSpace(reduceOut))
            {
                var copyBtn = UiTheme.CreatePillButton("📋 复制综合报告");
                copyBtn.Padding = new Thickness(12, 4.5, 12, 4.5);
                copyBtn.Click += (_, _) =>
                {
                    Clipboard.SetText(reduceOut);
                    ShowStatus("✓ 已将 Reduce 综合报告复制到剪贴板！");
                };
                exportRow.Children.Add(copyBtn);
            }
            _resultHost.Children.Add(exportRow);
        }

        // Reduce 综合汇总卡片
        string reduceText = job["reduce_output"]?.GetValue<string>() ?? "";
        if (!string.IsNullOrWhiteSpace(reduceText))
        {
            var rCard = CreateGlassCard();
            rCard.BorderBrush = UiTheme.BrushHex("#3A4159");
            var rStack = new StackPanel();
            rStack.Children.Add(new TextBlock
            {
                Text = $"🧠 旗舰综合汇总报告（{job["reduce_model"]?.GetValue<string>() ?? "Reduce"}）",
                FontSize = 13,
                FontWeight = FontWeights.Bold,
                Foreground = UiTheme.BrushHex("#E9D5FF"),
                Margin = new Thickness(0, 0, 0, 6),
            });
            var tb = new TextBox
            {
                Text = reduceText,
                IsReadOnly = true,
                TextWrapping = TextWrapping.Wrap,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Foreground = UiTheme.InkPrimary,
                FontSize = 12.2,
                MaxHeight = 220,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            };
            rStack.Children.Add(tb);
            rCard.Child = rStack;
            _resultHost.Children.Add(rCard);
        }

        // 逐条并发结果卡片
        var items = job["items"]?.AsArray();
        if (items != null)
        {
            foreach (var it in items.OfType<JsonObject>())
            {
                string ist = it["status"]?.GetValue<string>() ?? "queued";
                string title = it["title"]?.GetValue<string>() ?? "";
                int idx = it["index"]?.GetValue<int>() ?? 0;
                double dt = it["duration_s"]?.GetValue<double>() ?? 0;
                string outTxt = it["output"]?.GetValue<string>() ?? "";
                string errTxt = it["error"]?.GetValue<string>() ?? "";

                string icon = ist switch { "done" => "✅", "running" => "⚡", "failed" => "❌", "cancelled" => "⏹", _ => "⏳" };
                var card = new Border
                {
                    Background = UiTheme.BrushHex("#0E1016"),
                    BorderBrush = ist == "done" ? UiTheme.BrushHex("#25394A") : ist == "failed" ? UiTheme.BrushHex("#6B243A") : UiTheme.LineBorder,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(10),
                    Padding = new Thickness(11, 8, 11, 8),
                    Margin = new Thickness(0, 0, 0, 6),
                };
                var sp = new StackPanel();
                var head = new DockPanel();
                var durTb = new TextBlock
                {
                    Text = dt > 0 ? $"{dt:0.1}s" : ist,
                    FontSize = 11,
                    Foreground = UiTheme.InkMuted,
                };
                DockPanel.SetDock(durTb, Dock.Right);
                head.Children.Add(durTb);
                head.Children.Add(new TextBlock
                {
                    Text = $"{icon} #{idx}  {title}",
                    FontSize = 12.2,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = UiTheme.InkPrimary,
                });
                sp.Children.Add(head);

                if (!string.IsNullOrWhiteSpace(outTxt))
                {
                    string preview = outTxt.Length > 420 ? outTxt[..420] + "…" : outTxt;
                    sp.Children.Add(new TextBlock
                    {
                        Text = preview,
                        FontSize = 11.4,
                        Foreground = UiTheme.InkSecondary,
                        TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(0, 4, 0, 0),
                    });
                }
                else if (!string.IsNullOrWhiteSpace(errTxt))
                {
                    sp.Children.Add(new TextBlock
                    {
                        Text = "错误：" + errTxt,
                        FontSize = 11.4,
                        Foreground = UiTheme.DangerText,
                        TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(0, 4, 0, 0),
                    });
                }
                card.Child = sp;
                _resultHost.Children.Add(card);
            }
        }
    }
}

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
        var (_, body) = StarryDialogChrome.WrapWindow(this, "⚡ StarBot 极速指令面板（Ctrl+K · 流水线 · 批量 · 剪贴板闪电处理）", 700, 610);

        _searchBox = UiTheme.CreateInputBox("输入关键词模糊搜索：批量 / 流水线 / 剪贴板翻译 / 排障 / 角色 / 技能 / 自愈…（↑↓ 选择，Enter 执行，Esc 关闭）");
        _searchBox.FontSize = 13.5;
        _searchBox.Padding = new Thickness(12, 9, 12, 9);
        _searchBox.Margin = new Thickness(0, 0, 0, 10);
        body.Children.Add(_searchBox);

        // 剪贴板瞬时结果展示卡（触发剪贴板闪电操作后即时展示，支持一键回写剪贴板）
        _instantCard = new Border
        {
            Background = UiTheme.BrushHex("#151822"),
            BorderBrush = UiTheme.BrushHex("#3A4159"),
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
        copyBackBtn.Click += (_, _) =>
        {
            if (!string.IsNullOrEmpty(_instantResultBox.Text))
            {
                Clipboard.SetText(_instantResultBox.Text);
                _instantMeta.Text = "✅ 已写回系统剪贴板，按 Ctrl+V 即可直接粘贴！";
            }
        };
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

        _allItems.Add(new PaletteItem("批量并发", "⚡", "打开批量 Map-Reduce 工作台", "批量处理本地目录、多个 PDF、代码文件或网页 URL，支持最高 32 路并发与 Excel 导出", "batch 批量 百路 mapreduce 文件夹 网页", () => { Close(); onOpenBatch(); return Task.CompletedTask; }));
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
                Background = selected ? UiTheme.BrushHex("#1B1F2B") : UiTheme.BrushHex("#12141B"),
                BorderBrush = selected ? UiTheme.BrushHex("#E4E4E7") : UiTheme.LineBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(12, 8, 12, 8),
                Margin = new Thickness(0, 0, 0, 5),
                Cursor = Cursors.Hand,
            };
            var dock = new DockPanel();
            var catPill = new Border
            {
                Background = UiTheme.BrushHex("#181B24"),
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
        var (_, body) = StarryDialogChrome.WrapWindow(this, "🔁 自动验证自愈闭环（Auto-Verify Loop）", 560, 390);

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
                b.Background = active ? UiTheme.BrushHex("#F4F4F6") : UiTheme.CardSoft;
                b.Foreground = active ? UiTheme.BrushHex("#09090B") : UiTheme.InkSecondary;
                b.BorderBrush = active ? UiTheme.BrushHex("#F4F4F6") : UiTheme.LineBorder;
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
        var (_, body) = StarryDialogChrome.WrapWindow(this, $"🔗 启动：{wfname}", 580, 340);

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
                    Background = UiTheme.BrushHex("#161922"),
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
