using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace AgyWorkbench;

/// <summary>
/// 「导入本地会话」弹窗：
/// 1) 扫描阶段：并发遍历本机 Codex / Claude Code / DeepSeek / Antigravity 会话存储，实时跳动各家数量；
/// 2) 勾选导入阶段：支持按来源筛选、关键词搜索、选择导入到的目标助手、一键全选与顺带刷新已导入会话，导入后可直接续聊。
/// </summary>
public sealed class SessionImportDialog : Window
{
    private sealed record AgentMeta(string Id, string Name, string AccentHex, string GlyphGeometry);

    private static readonly AgentMeta[] Agents =
    {
        new("codex", "Codex", "#E2E8F0",
            "M 12,2 A 10,10 0 1 1 2,12 A 10,10 0 0 1 12,2 M 8,9 L 12,6 L 16,9 L 16,15 L 12,18 L 8,15 Z"),
        new("claude_code", "Claude Code", "#F97316",
            "M 6,6 H 18 V 14 H 15 V 18 H 13 V 14 H 11 V 18 H 9 V 14 H 6 Z M 9,9 H 10.5 V 11 H 9 Z M 13.5,9 H 15 V 11 H 13.5 Z"),
        new("deepseek", "DeepSeek", "#60A5FA",
            "M 4,13 C 4,8 8,5 13,5 C 17,5 20,7.5 20,11.5 C 20,15.5 16.5,18 11.5,18 C 8,18 5.5,16.5 4,13 Z M 14.5,10 A 1.3,1.3 0 1 0 14.5,12.6 A 1.3,1.3 0 1 0 14.5,10"),
        new("antigravity", "Antigravity", "#A78BFA",
            "M 12,3 L 20,20 H 16.4 L 14.2,15 H 9.8 L 7.6,20 H 4 Z M 10.8,12.2 H 13.2 L 12,9.2 Z"),
    };

    private readonly EngineClient _engine;
    private readonly JsonArray _roles;

    private readonly Grid _scanStage = new();
    private readonly Grid _listStage = new() { Visibility = Visibility.Collapsed };

    private readonly Dictionary<string, TextBlock> _scanCountLabels = new();
    private readonly Dictionary<string, Border> _scanPills = new();
    private readonly TextBlock _scanErrorText = new();

    private string _jobId = "";
    private bool _disposed;
    private List<JsonObject> _allItems = new();
    private readonly HashSet<string> _selectedKeys = new(StringComparer.Ordinal);
    private string _activeFilter = "all";

    private readonly StackPanel _filterBar = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
    private readonly Dictionary<string, Button> _filterButtons = new();
    private readonly StackPanel _listHost = new();
    private readonly TextBox _searchInput;
    private readonly ComboBox _targetRoleCombo;
    private readonly CheckBox _refreshExistingCheck;
    private readonly Button _importBtn;
    private readonly TextBlock _listNoticeText;

    public bool ImportedAny { get; private set; }
    public string FirstRoom { get; private set; } = "";
    public string FirstSession { get; private set; } = "";
    public string ResultMessage { get; private set; } = "";

    public SessionImportDialog(EngineClient engine, JsonArray roles)
    {
        _engine = engine;
        _roles = roles ?? new JsonArray();

        var (_, body) = StarryDialogChrome.WrapWindow(this, "导入本地会话", 760, 620);

        var root = new Grid();
        body.Children.Add(root);

        // =====================================================================
        // 阶段 1：实时扫描动画与四家计数进度页
        // =====================================================================
        var scanCenter = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            MaxWidth = 480,
        };

        // 标题行：流畅旋转圆弧 + 文案
        var headRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 10),
        };
        var spinnerHost = new Grid { Width = 20, Height = 20, Margin = new Thickness(0, 0, 9, 0), VerticalAlignment = VerticalAlignment.Center };
        var spinRot = new RotateTransform(0, 10, 10);
        var trackRing = new Ellipse
        {
            Width = 18,
            Height = 18,
            Stroke = UiTheme.BrushHex("#252B3B"),
            StrokeThickness = 2,
        };
        var arcPath = new System.Windows.Shapes.Path
        {
            Width = 20,
            Height = 20,
            Stroke = UiTheme.BrushHex("#60A5FA"),
            StrokeThickness = 2.2,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            Data = Geometry.Parse("M 10,1 A 9,9 0 0 1 19,10"),
            RenderTransform = spinRot,
        };
        spinRot.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(0, 360, TimeSpan.FromMilliseconds(950))
        {
            RepeatBehavior = RepeatBehavior.Forever,
        });
        spinnerHost.Children.Add(trackRing);
        spinnerHost.Children.Add(arcPath);
        headRow.Children.Add(spinnerHost);
        headRow.Children.Add(new TextBlock
        {
            Text = "正在扫描本地智能体会话…",
            FontSize = 16.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = UiTheme.InkPrimary,
            VerticalAlignment = VerticalAlignment.Center,
        });
        scanCenter.Children.Add(headRow);

        scanCenter.Children.Add(new TextBlock
        {
            Text = "正在遍历各智能体的本地会话存储，历史较多时可能需要一些时间。已导入的会话会顺带刷新。",
            FontSize = 12.2,
            Foreground = UiTheme.InkMuted,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 0, 0, 24),
        });

        var agentGrid = new UniformGrid
        {
            Columns = 2,
            Width = 420,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        foreach (var ag in Agents)
        {
            var cell = new DockPanel { Margin = new Thickness(12, 8, 12, 8) };
            var countTb = new TextBlock
            {
                Text = "…",
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = UiTheme.InkMuted,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            var pill = new Border
            {
                MinWidth = 34,
                Height = 22,
                CornerRadius = new CornerRadius(11),
                Background = UiTheme.BrushHex("#171B26"),
                BorderBrush = UiTheme.BrushHex("#252B3C"),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(8, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = countTb,
            };
            DockPanel.SetDock(pill, Dock.Right);
            cell.Children.Add(pill);

            var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            left.Children.Add(CreateAgentIcon(ag, 17));
            left.Children.Add(new TextBlock
            {
                Text = ag.Name,
                FontSize = 13.4,
                FontWeight = FontWeights.Medium,
                Foreground = UiTheme.InkSecondary,
                Margin = new Thickness(9, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
            });
            cell.Children.Add(left);
            agentGrid.Children.Add(cell);

            _scanCountLabels[ag.Id] = countTb;
            _scanPills[ag.Id] = pill;
        }
        scanCenter.Children.Add(agentGrid);

        _scanErrorText.FontSize = 12;
        _scanErrorText.Foreground = UiTheme.DangerText;
        _scanErrorText.TextAlignment = TextAlignment.Center;
        _scanErrorText.TextWrapping = TextWrapping.Wrap;
        _scanErrorText.Margin = new Thickness(0, 16, 0, 0);
        _scanErrorText.Visibility = Visibility.Collapsed;
        scanCenter.Children.Add(_scanErrorText);

        _scanStage.Children.Add(scanCenter);
        root.Children.Add(_scanStage);

        // =====================================================================
        // 阶段 2：筛选、预览与多选导入页
        // =====================================================================
        _listStage.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 搜索与目标助手栏
        _listStage.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 来源过滤胶囊
        _listStage.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // 会话列表
        _listStage.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 提示条
        _listStage.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 底部操作栏

        var topBar = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };

        var rightControls = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        rightControls.Children.Add(new TextBlock
        {
            Text = "导入到",
            FontSize = 11.8,
            Foreground = UiTheme.InkMuted,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 6, 0),
        });
        _targetRoleCombo = new ComboBox
        {
            MinWidth = 112,
            Padding = new Thickness(8, 5, 8, 5),
            FontSize = 12,
        };
        foreach (var r in _roles.OfType<JsonObject>())
        {
            string rid = r["id"]?.GetValue<string>() ?? "";
            string rname = r["name"]?.GetValue<string>() ?? rid;
            if (!string.IsNullOrEmpty(rid))
            {
                _targetRoleCombo.Items.Add(new ComboBoxItem { Content = rname, Tag = rid });
            }
        }
        if (_targetRoleCombo.Items.Count == 0)
        {
            _targetRoleCombo.Items.Add(new ComboBoxItem { Content = "总管", Tag = "lead" });
        }
        _targetRoleCombo.SelectedIndex = 0;
        rightControls.Children.Add(_targetRoleCombo);

        var rescanBtn = UiTheme.CreatePillButton("重新扫描", quiet: true);
        rescanBtn.Padding = new Thickness(10, 5, 10, 5);
        rescanBtn.FontSize = 11.6;
        rescanBtn.Margin = new Thickness(6, 0, 0, 0);
        rescanBtn.Click += async (_, _) => await StartScanAndPollAsync();
        rightControls.Children.Add(rescanBtn);
        DockPanel.SetDock(rightControls, Dock.Right);
        topBar.Children.Add(rightControls);

        _searchInput = UiTheme.CreateInputBox("搜索会话标题、目录或关键词…");
        _searchInput.TextChanged += (_, _) => RenderList();
        topBar.Children.Add(_searchInput);
        Grid.SetRow(topBar, 0);
        _listStage.Children.Add(topBar);

        Grid.SetRow(_filterBar, 1);
        _listStage.Children.Add(_filterBar);

        var listScroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Padding = new Thickness(0, 0, 4, 0),
            Content = _listHost,
        };
        Grid.SetRow(listScroll, 2);
        _listStage.Children.Add(listScroll);

        _listNoticeText = new TextBlock
        {
            FontSize = 11.6,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(2, 8, 2, 0),
            Visibility = Visibility.Collapsed,
        };
        Grid.SetRow(_listNoticeText, 3);
        _listStage.Children.Add(_listNoticeText);

        var footer = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 12, 0, 0) };
        var leftActions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

        var selectAllBtn = UiTheme.CreatePillButton("全选当前", quiet: true);
        selectAllBtn.Padding = new Thickness(9, 4.5, 9, 4.5);
        selectAllBtn.FontSize = 11.6;
        selectAllBtn.Margin = new Thickness(0, 0, 6, 0);
        selectAllBtn.Click += (_, _) =>
        {
            foreach (var it in FilteredItems())
            {
                string k = it["key"]?.GetValue<string>() ?? "";
                if (!string.IsNullOrEmpty(k)) _selectedKeys.Add(k);
            }
            RenderList();
        };

        var clearBtn = UiTheme.CreatePillButton("清空", quiet: true);
        clearBtn.Padding = new Thickness(8, 4.5, 8, 4.5);
        clearBtn.FontSize = 11.6;
        clearBtn.Foreground = UiTheme.InkMuted;
        clearBtn.Margin = new Thickness(0, 0, 10, 0);
        clearBtn.Click += (_, _) =>
        {
            _selectedKeys.Clear();
            RenderList();
        };

        _refreshExistingCheck = new CheckBox
        {
            Content = "顺带刷新已导入会话",
            IsChecked = true,
            Foreground = UiTheme.InkSecondary,
            FontSize = 11.6,
            VerticalAlignment = VerticalAlignment.Center,
        };

        leftActions.Children.Add(selectAllBtn);
        leftActions.Children.Add(clearBtn);
        leftActions.Children.Add(_refreshExistingCheck);
        DockPanel.SetDock(leftActions, Dock.Left);
        footer.Children.Add(leftActions);

        var rightActions = new StackPanel { Orientation = Orientation.Horizontal };
        var cancelBtn = UiTheme.CreatePillButton("关闭", quiet: true);
        cancelBtn.Foreground = UiTheme.InkMuted;
        cancelBtn.Margin = new Thickness(0, 0, 8, 0);
        cancelBtn.Click += (_, _) => Close();

        _importBtn = UiTheme.CreatePillButton("导入所选会话", primary: true);
        _importBtn.Padding = new Thickness(16, 7, 16, 7);
        _importBtn.FontSize = 12.4;
        _importBtn.Click += async (_, _) => await RunImportAsync();

        rightActions.Children.Add(cancelBtn);
        rightActions.Children.Add(_importBtn);
        DockPanel.SetDock(rightActions, Dock.Right);
        footer.Children.Add(rightActions);

        Grid.SetRow(footer, 4);
        _listStage.Children.Add(footer);
        root.Children.Add(_listStage);

        Closed += (_, _) => _disposed = true;
        Loaded += async (_, _) => await StartScanAndPollAsync();
    }

    private static Viewbox CreateAgentIcon(AgentMeta ag, double size)
    {
        var path = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse(ag.GlyphGeometry),
            Fill = UiTheme.BrushHex(ag.AccentHex),
            Stretch = Stretch.Uniform,
        };
        return new Viewbox
        {
            Width = size,
            Height = size,
            Child = path,
            VerticalAlignment = VerticalAlignment.Center,
        };
    }

    private async Task StartScanAndPollAsync()
    {
        _scanStage.Visibility = Visibility.Visible;
        _listStage.Visibility = Visibility.Collapsed;
        _scanErrorText.Visibility = Visibility.Collapsed;
        _selectedKeys.Clear();

        foreach (var ag in Agents)
        {
            _scanCountLabels[ag.Id].Text = "…";
            _scanCountLabels[ag.Id].Foreground = UiTheme.InkMuted;
            _scanPills[ag.Id].Background = UiTheme.BrushHex("#171B26");
            _scanPills[ag.Id].BorderBrush = UiTheme.BrushHex("#252B3C");
        }

        try
        {
            var startRes = await _engine.PostAsync("/api/sessions/import/scan", new JsonObject
            {
                ["limit_per_source"] = 60,
                ["sync"] = false,
            });
            _jobId = startRes["job_id"]?.GetValue<string>() ?? "";
            if (string.IsNullOrEmpty(_jobId))
            {
                throw new InvalidOperationException("未能创建会话扫描任务。");
            }

            JsonObject latest = startRes;
            while (!_disposed)
            {
                UpdateScanProgressUi(latest);
                string status = latest["status"]?.GetValue<string>() ?? "";
                if (status == "done")
                {
                    await Task.Delay(220); // 让用户清晰看到最终计数再切换
                    break;
                }
                if (status == "failed")
                {
                    throw new InvalidOperationException(latest["error"]?.GetValue<string>() ?? "扫描本地会话失败。");
                }
                await Task.Delay(130);
                latest = await _engine.GetAsync($"/api/sessions/import/scan?job_id={Uri.EscapeDataString(_jobId)}");
            }

            if (_disposed) return;
            _allItems = (latest["items"]?.AsArray() ?? new JsonArray())
                .OfType<JsonObject>()
                .ToList();

            RebuildFilterPills();
            RenderList();
            _scanStage.Visibility = Visibility.Collapsed;
            _listStage.Visibility = Visibility.Visible;
        }
        catch (Exception ex)
        {
            if (_disposed) return;
            _scanErrorText.Text = ex.Message;
            _scanErrorText.Visibility = Visibility.Visible;
        }
    }

    private void UpdateScanProgressUi(JsonObject data)
    {
        if (data["progress"] is not JsonObject prog) return;
        foreach (var ag in Agents)
        {
            if (prog[ag.Id] is not JsonObject st) continue;
            int cnt = st["count"]?.GetValue<int>() ?? 0;
            bool done = st["done"]?.GetValue<bool>() == true;
            var tb = _scanCountLabels[ag.Id];
            var pill = _scanPills[ag.Id];
            if (cnt > 0 || done)
            {
                tb.Text = cnt.ToString();
                tb.Foreground = cnt > 0 ? UiTheme.InkPrimary : UiTheme.InkMuted;
                pill.Background = done && cnt > 0 ? UiTheme.BrushHex("#132520") : UiTheme.BrushHex("#171B26");
                pill.BorderBrush = done && cnt > 0 ? UiTheme.BrushHex("#215C48") : UiTheme.BrushHex("#252B3C");
            }
        }
    }

    private void RebuildFilterPills()
    {
        _filterBar.Children.Clear();
        _filterButtons.Clear();

        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) { ["all"] = _allItems.Count };
        foreach (var ag in Agents)
        {
            counts[ag.Id] = _allItems.Count(x => string.Equals(x["source"]?.GetValue<string>(), ag.Id, StringComparison.OrdinalIgnoreCase));
        }

        var defs = new List<(string Id, string Label)> { ("all", $"全部 ({counts["all"]})") };
        foreach (var ag in Agents)
        {
            defs.Add((ag.Id, $"{ag.Name} ({counts[ag.Id]})"));
        }

        foreach (var (id, label) in defs)
        {
            string cap = id;
            var btn = UiTheme.CreatePillButton(label);
            btn.Padding = new Thickness(11, 4.5, 11, 4.5);
            btn.FontSize = 11.6;
            btn.Margin = new Thickness(0, 0, 6, 0);
            btn.Click += (_, _) =>
            {
                _activeFilter = cap;
                UpdateFilterStyles();
                RenderList();
            };
            _filterButtons[id] = btn;
            _filterBar.Children.Add(btn);
        }
        UpdateFilterStyles();
    }

    private void UpdateFilterStyles()
    {
        foreach (var (k, b) in _filterButtons)
        {
            bool on = k == _activeFilter;
            b.Background = on ? UiTheme.BrushHex("#1E263B") : UiTheme.BrushHex("#11131B");
            b.BorderBrush = on ? UiTheme.BrushHex("#44588A") : UiTheme.LineBorder;
            b.Foreground = on ? UiTheme.InkPrimary : UiTheme.InkSecondary;
        }
    }

    private List<JsonObject> FilteredItems()
    {
        string q = (_searchInput.Text ?? "").Trim();
        return _allItems.Where(item =>
        {
            string src = item["source"]?.GetValue<string>() ?? "";
            if (_activeFilter != "all" && !string.Equals(src, _activeFilter, StringComparison.OrdinalIgnoreCase))
                return false;
            if (!string.IsNullOrEmpty(q))
            {
                string title = item["title"]?.GetValue<string>() ?? "";
                string prev = item["preview"]?.GetValue<string>() ?? "";
                string ws = item["workspace"]?.GetValue<string>() ?? "";
                if (!title.Contains(q, StringComparison.OrdinalIgnoreCase)
                    && !prev.Contains(q, StringComparison.OrdinalIgnoreCase)
                    && !ws.Contains(q, StringComparison.OrdinalIgnoreCase))
                    return false;
            }
            return true;
        }).ToList();
    }

    private void RenderList()
    {
        _listHost.Children.Clear();
        var visible = FilteredItems();

        if (visible.Count == 0)
        {
            _listHost.Children.Add(new TextBlock
            {
                Text = _allItems.Count == 0
                    ? "暂未在本机发现可导入的 Codex / Claude Code / DeepSeek / Antigravity 会话记录。"
                    : "当前筛选条件下没有匹配的会话。",
                FontSize = 12.6,
                Foreground = UiTheme.InkMuted,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 48, 0, 0),
            });
            UpdateImportButtonText();
            return;
        }

        foreach (var item in visible)
        {
            string key = item["key"]?.GetValue<string>() ?? "";
            string src = item["source"]?.GetValue<string>() ?? "";
            string srcName = item["source_name"]?.GetValue<string>() ?? src;
            string title = item["title"]?.GetValue<string>() ?? "未命名会话";
            string preview = item["preview"]?.GetValue<string>() ?? "";
            string ws = item["workspace"]?.GetValue<string>() ?? "";
            int turns = item["turn_count"]?.GetValue<int>() ?? 0;
            string updated = FormatShortTime(item["updated"]?.GetValue<string>() ?? "");
            bool already = item["already_imported"]?.GetValue<bool>() == true;
            bool hasUpdates = item["has_updates"]?.GetValue<bool>() == true;
            var meta = Agents.FirstOrDefault(a => a.Id == src) ?? Agents[0];
            bool selected = _selectedKeys.Contains(key);

            var card = new Border
            {
                Background = selected ? UiTheme.BrushHex("#141C2E") : UiTheme.CardWhite,
                BorderBrush = selected ? UiTheme.BrushHex("#3E5B94") : UiTheme.LineBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(12, 9, 12, 9),
                Margin = new Thickness(0, 0, 0, 6),
                Cursor = Cursors.Hand,
            };

            var dock = new DockPanel();

            var chk = new CheckBox
            {
                IsChecked = selected,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 10, 0),
                IsHitTestVisible = false,
            };
            DockPanel.SetDock(chk, Dock.Left);
            dock.Children.Add(chk);

            var rightMeta = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(10, 0, 0, 0),
            };
            if (hasUpdates)
            {
                rightMeta.Children.Add(UiTheme.CreateBadge("有新消息 · 待刷新", UiTheme.AmberSoft, UiTheme.AmberText));
            }
            else if (already)
            {
                rightMeta.Children.Add(UiTheme.CreateBadge("✓ 已导入", UiTheme.BrushHex("#102926"), UiTheme.BrushHex("#6EE7B7")));
            }
            rightMeta.Children.Add(new TextBlock
            {
                Text = $"{turns} 轮 · {updated}",
                FontSize = 10.8,
                Foreground = UiTheme.InkMuted,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, already || hasUpdates ? 4 : 0, 0, 0),
            });
            DockPanel.SetDock(rightMeta, Dock.Right);
            dock.Children.Add(rightMeta);

            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var titleRow = new StackPanel { Orientation = Orientation.Horizontal };
            titleRow.Children.Add(UiTheme.CreateBadge(srcName, UiTheme.BrushHex("#171C2B"), UiTheme.BrushHex(meta.AccentHex)));
            titleRow.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 12.8,
                FontWeight = FontWeights.SemiBold,
                Foreground = UiTheme.InkPrimary,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(7, 0, 0, 0),
                MaxWidth = 420,
            });
            info.Children.Add(titleRow);

            string subLine = string.IsNullOrWhiteSpace(ws) ? preview : $"📁 {ws}  ·  {preview}";
            info.Children.Add(new TextBlock
            {
                Text = subLine,
                FontSize = 11.1,
                Foreground = UiTheme.InkMuted,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 3.5, 0, 0),
            });
            dock.Children.Add(info);
            card.Child = dock;

            card.MouseLeftButtonUp += (_, _) =>
            {
                if (_selectedKeys.Contains(key)) _selectedKeys.Remove(key);
                else _selectedKeys.Add(key);
                RenderList();
            };
            _listHost.Children.Add(card);
        }

        UpdateImportButtonText();
    }

    private void UpdateImportButtonText()
    {
        int n = _selectedKeys.Count;
        int updatable = _allItems.Count(x => x["has_updates"]?.GetValue<bool>() == true);
        if (n > 0)
        {
            _importBtn.Content = $"导入所选 ({n})";
            _importBtn.IsEnabled = true;
        }
        else if (_refreshExistingCheck.IsChecked == true && updatable > 0)
        {
            _importBtn.Content = $"刷新已导入 ({updatable})";
            _importBtn.IsEnabled = true;
        }
        else
        {
            _importBtn.Content = "请选择要导入的会话";
            _importBtn.IsEnabled = false;
        }
    }

    private async Task RunImportAsync()
    {
        _importBtn.IsEnabled = false;
        _importBtn.Content = "正在导入…";
        _listNoticeText.Visibility = Visibility.Collapsed;
        try
        {
            string targetRole = (_targetRoleCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "lead";
            var keyArr = new JsonArray();
            foreach (string k in _selectedKeys) keyArr.Add(k);

            var res = await _engine.PostAsync("/api/sessions/import/apply", new JsonObject
            {
                ["job_id"] = _jobId,
                ["keys"] = keyArr,
                ["target_role"] = targetRole,
                ["refresh_existing"] = _refreshExistingCheck.IsChecked == true,
            });

            ImportedAny = true;
            FirstRoom = res["first_room"]?.GetValue<string>() ?? "";
            FirstSession = res["first_session"]?.GetValue<string>() ?? "";
            ResultMessage = res["message"]?.GetValue<string>() ?? "已完成本地会话导入。";
            Close();
        }
        catch (Exception ex)
        {
            _listNoticeText.Foreground = UiTheme.DangerText;
            _listNoticeText.Text = ex.Message;
            _listNoticeText.Visibility = Visibility.Visible;
            UpdateImportButtonText();
        }
    }

    private static string FormatShortTime(string iso)
    {
        if (DateTimeOffset.TryParse(iso, out var dto))
        {
            var local = dto.ToLocalTime();
            return local.Date == DateTime.Today ? local.ToString("HH:mm") : local.ToString("MM-dd HH:mm");
        }
        return iso.Length >= 10 ? iso[..10] : iso;
    }
}
