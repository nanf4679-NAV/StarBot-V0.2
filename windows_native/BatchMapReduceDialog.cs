using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Win32;

namespace AgyWorkbench;

/// <summary>Batch setup, review and results share a single window. Drafts live until it closes.</summary>
public sealed class BatchMapReduceDialog : Window
{
    private readonly EngineClient _engine;
    private readonly StackPanel _page = new();
    private readonly ScrollViewer _scroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly Grid _header = new() { Background = Brushes.Transparent };
    private readonly Grid _footer = new();
    private readonly TextBlock _status = Text("", 13);
    private readonly DispatcherTimer _poll = new() { Interval = TimeSpan.FromMilliseconds(850) };
    private readonly List<string> _files = new();
    private readonly Dictionary<string, string> _lines = new() { ["urls"] = "", ["items"] = "" };
    private readonly Dictionary<string, (string Map, string Summary)> _edits = new();
    private readonly List<JsonObject> _presets = new();
    private readonly Style _focus;
    private string _source, _view = "", _folder = "", _glob = "*", _presetId = "";
    private int _limit = 16, _generation;
    private bool _summarize = true, _starting, _closed, _loadingChoices;
    private string? _jobId;
    private Action<JsonObject>? _refreshProgress;
    private JsonArray? _scan;
    private Button _start = null!;
    private Button? _retry;
    private Border? _dropZone;
    private TextBlock? _dropHint, _capacity;
    private TextBox? _sourceBox;
    private readonly DockPanel _sourceArea = new() { Height = 200 };
    private readonly StackPanel _taskArea = new();
    private readonly bool _compact;

    private static TextBlock Text(string value, double size = 14, bool bold = false, Brush? color = null) => new()
    {
        Text = value, FontSize = size, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
        Foreground = color ?? UiTheme.InkPrimary, TextWrapping = TextWrapping.Wrap, LineHeight = Math.Ceiling(size * 1.48),
        VerticalAlignment = VerticalAlignment.Center,
    };

    private static Grid Pair(FrameworkElement first, FrameworkElement last, bool fixedLeft = false)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new() { Width = fixedLeft ? GridLength.Auto : new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new() { Width = fixedLeft ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
        Grid.SetColumn(first, 0);
        Grid.SetColumn(last, 1);
        first.VerticalAlignment = last.VerticalAlignment = VerticalAlignment.Center;
        grid.Children.Add(first);
        grid.Children.Add(last);
        return grid;
    }

    private static StackPanel Row(params FrameworkElement[] items)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        foreach (var child in items) row.Children.Add(child);
        return row;
    }

    private Button Act(string title, Action action, bool primary = false, string? icon = null, bool quiet = true)
    {
        var b = UiTheme.CreatePillButton(title, primary: primary, quiet: !primary && quiet);
        var fg = primary ? UiTheme.PrimaryBtnFg : quiet ? UiTheme.InkSecondary : UiTheme.InkPrimary;
        b.Foreground = fg;
        b.FontSize = 14;
        b.FocusVisualStyle = _focus;
        b.MinHeight = primary || !quiet ? 38 : 34;
        b.Padding = new Thickness(primary || !quiet ? 16 : 8, 5, primary || !quiet ? 16 : 8, 5);
        if (icon != null) b.Content = UiTheme.CreateIconText(icon, title, fg, fg, 16, 13);
        if (!quiet && !primary) b.BorderBrush = UiTheme.LineStrong;
        AutomationProperties.SetName(b, title);
        b.Click += (_, _) => action();
        return b;
    }

    private TextBox Field(string name, string value, double height, bool multi = true)
    {
        var box = UiTheme.CreateInputBox(multiline: multi);
        box.Text = value;
        box.FontSize = 14;
        box.MinHeight = height;
        box.MaxHeight = height;
        box.BorderBrush = UiTheme.LineStrong;
        box.VerticalScrollBarVisibility = multi ? ScrollBarVisibility.Auto : ScrollBarVisibility.Hidden;
        box.FocusVisualStyle = _focus;
        AutomationProperties.SetName(box, name);
        return box;
    }

    private ComboBox Choices(string label, IEnumerable<string> options, int selected)
    {
        var combo = new ComboBox
        {
            FontSize = 14, MinHeight = 40, FocusVisualStyle = _focus, Cursor = Cursors.Hand,
            ItemsSource = options.ToArray(), SelectedIndex = selected, MinWidth = 80,
        };
        AutomationProperties.SetName(combo, label);
        return combo;
    }

    private CheckBox Check(string label, bool on)
    {
        var cb = new CheckBox { Content = label, IsChecked = on, Foreground = UiTheme.InkSecondary,
            FontSize = 13, MinHeight = 32, VerticalAlignment = VerticalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center, FocusVisualStyle = _focus, Cursor = Cursors.Hand };
        AutomationProperties.SetName(cb, label);
        return cb;
    }

    public BatchMapReduceDialog(EngineClient engine, string initialTab = "files")
    {
        _engine = engine;
        _source = initialTab is "urls" or "items" ? initialTab : "files";
        var outline = new FrameworkElementFactory(typeof(Border));
        outline.SetValue(Border.BorderBrushProperty, UiTheme.Lagoon);
        outline.SetValue(Border.BorderThicknessProperty, new Thickness(2));
        outline.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
        outline.SetValue(IsHitTestVisibleProperty, false);
        _focus = new Style(typeof(Control));
        _focus.Setters.Add(new Setter(Control.TemplateProperty, new ControlTemplate(typeof(Control)) { VisualTree = outline }));

        var root = new Grid();
        var work = SystemParameters.WorkArea;
        StarryDialogChrome.WrapSurface(this, "批量处理", Math.Min(610, work.Width), root, subtle: true);
        SizeToContent = SizeToContent.Manual;
        Height = Math.Min(506, work.Height);
        _compact = Height < 460 || Width < 455;
        root.RowDefinitions.Add(new() { Height = GridLength.Auto });
        root.RowDefinitions.Add(new());
        root.RowDefinitions.Add(new() { Height = GridLength.Auto });
        root.RowDefinitions.Add(new() { Height = GridLength.Auto });
        _scroll.Content = _page;
        _scroll.Focusable = true;
        _scroll.FocusVisualStyle = _focus;
        AutomationProperties.SetName(_scroll, "批量处理内容");
        _scroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        _page.Margin = new Thickness(2);
        _header.Margin = new Thickness(0, 0, 0, _compact ? 4 : 10);
        _footer.Margin = new Thickness(0, _compact ? 8 : 16, 0, 0);
        _status.Visibility = Visibility.Collapsed;
        _status.Margin = new Thickness(2, 6, 2, 0);
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        var feedback = new ScrollViewer { Content = _status, MaxHeight = 70, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, FocusVisualStyle = _focus };
        AutomationProperties.SetName(feedback, "操作提示");
        feedback.ScrollChanged += (_, _) => feedback.Focusable = feedback.ScrollableHeight > 0;
        var slots = new FrameworkElement[] { _header, _scroll, feedback, _footer };
        for (int i = 0; i < slots.Length; i++)
        {
            Grid.SetRow(slots[i], i);
            root.Children.Add(slots[i]);
        }
        root.Margin = _compact ? new Thickness(12) : new Thickness(22, 16, 22, 18);
        _scroll.ScrollChanged += (_, e) => { if (e.OriginalSource == _scroll && e.ViewportHeightChange != 0) FitSource(); };
        _sourceArea.Loaded += (_, _) => FitSource();
        _taskArea.SizeChanged += (_, _) => FitSource();
        _header.MouseLeftButtonDown += (_, e) => { if (e.LeftButton == MouseButtonState.Pressed) DragMove(); };
        AllowDrop = true;
        PreviewDragOver += (_, e) =>
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            e.Handled = true;
            e.Effects = _view == "setup" && !_starting ? DragDropEffects.Copy : DragDropEffects.None;
            HighlightDrop(e.Effects == DragDropEffects.Copy);
        };
        PreviewDragLeave += (_, _) => HighlightDrop(false);
        PreviewDrop += (_, e) =>
        {
            if (e.Data.GetData(DataFormats.FileDrop) is not string[] paths) return;
            e.Handled = true;
            HighlightDrop(false);
            if (_view == "setup" && !_starting) AddPaths(paths);
        };
        _poll.Tick += async (_, _) => await ReadJobAsync(_generation);
        Closed += (_, _) => { _closed = true; ++_generation; _poll.Stop(); };
        KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || e.Handled) return;
            e.Handled = true;
            if (!_starting) Back();
        };
        PreviewKeyDown += async (_, e) =>
        {
            if (e.Key != Key.Enter || Keyboard.Modifiers != ModifierKeys.Control || _view != "setup" || !_start.IsEnabled) return;
            e.Handled = true;
            if (!e.IsRepeat) await StartAsync();
        };
        if (initialTab != "history") Setup();
        Loaded += async (_, _) =>
        {
            if (initialTab == "history") await HistoryAsync();
            else await LoadChoicesAsync();
        };
    }

    private void Status(string message = "", bool error = false)
    {
        _status.Text = message;
        _status.ToolTip = message;
        _status.Foreground = error ? UiTheme.DangerText : UiTheme.InkSecondary;
        _status.Visibility = string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
        if (IsLoaded && message.Length > 0)
            UIElementAutomationPeer.FromElement(_status)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private void Back()
    {
        if (_view == "setup") Close();
        else if (_view == "detail") _ = HistoryAsync();
        else Setup();
    }

    private int Page(string view, string title)
    {
        _poll.Stop();
        _jobId = null;
        _refreshProgress = null;
        _retry = null;
        _dropZone = null;
        _dropHint = _capacity = null;
        _sourceBox = null;
        _view = view;
        ++_generation;
        _header.Children.Clear();
        _page.Children.Clear();
        _footer.Children.Clear();
        _page.IsEnabled = _footer.IsEnabled = true;
        AllowDrop = view == "setup";
        Status();
        _scroll.ScrollToTop();
        var close = Act("关闭", Close);
        close.Content = "×";
        close.FontSize = 22;
        close.Padding = new Thickness(0);
        close.Width = 34;
        close.ToolTip = "关闭";
        var heading = Text(title, _compact ? 17 : 19, true);
        AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level1);
        var tools = Row();
        FrameworkElement left = heading;
        if (view == "setup")
        {
            var history = Act("历史记录", async () => await HistoryAsync(), icon: "clock");
            history.Margin = new Thickness(0, 0, 10, 0);
            tools.Children.Add(history);
        }
        else
        {
            var back = Act("返回", Back);
            back.Content = "‹";
            back.FontSize = 26;
            back.Width = 32;
            back.ToolTip = "返回";
            back.Margin = new Thickness(-6, 0, 6, 0);
            left = Row(back, heading);
            if (IsLoaded) back.Loaded += (_, _) => { if (!IsKeyboardFocusWithin) back.Focus(); };
        }
        tools.Children.Add(close);
        _header.Children.Add(Pair(left, tools));
        if (IsLoaded) UiMotion.SlideFadeIn(_page, fromY: 3, durationMs: 135);
        return _generation;
    }

    private void Setup()
    {
        Page("setup", "批量处理");
        var tabs = Row();
        var markers = new List<(string Key, Button Tab)>();
        var offset = new TranslateTransform();
        var indicator = new Border
        {
            Height = 2, Width = 28, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(8, 0, 0, 0), CornerRadius = new CornerRadius(1),
            Background = UiTheme.Lagoon, RenderTransform = offset, IsHitTestVisible = false,
        };
        const double tabStep = 60;
        void Select(string key)
        {
            _source = key;
            foreach (var (id, tab) in markers)
            {
                bool active = id == key;
                tab.Foreground = active ? UiTheme.InkPrimary : UiTheme.InkSecondary;
                tab.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
                AutomationProperties.SetItemStatus(tab, active ? "已选" : "");
            }
            double target = markers.FindIndex(m => m.Key == key) * tabStep;
            if (tabs.IsLoaded && UiMotion.Enabled) UiMotion.AnimateX(offset, target, 150);
            else { offset.BeginAnimation(TranslateTransform.XProperty, null); offset.X = target; }
            Status();
            Source();
            if (_sourceBox != null && IsLoaded) _sourceBox.Focus();
        }
        foreach (var (key, title) in new[] { ("files", "文件"), ("urls", "网页"), ("items", "清单") })
        {
            var tab = Act(title, () => { if (_source != key) Select(key); });
            tab.FontSize = 14;
            tab.Padding = new Thickness(0, 0, 0, 3);
            tab.Width = 44;
            if (markers.Count > 0) tab.Margin = new Thickness(tabStep - tab.Width, 0, 0, 0);
            tab.KeyDown += (_, e) =>
            {
                if (e.Key is not (Key.Left or Key.Right)) return;
                int delta = e.Key == Key.Right ? 1 : -1;
                var next = markers[(markers.FindIndex(m => m.Key == key) + delta + markers.Count) % markers.Count];
                Select(next.Key);
                next.Tab.Focus();
                e.Handled = true;
            };
            tabs.Children.Add(tab);
            markers.Add((key, tab));
        }
        _capacity = Text("", 12, color: UiTheme.InkSecondary);
        _capacity.HorizontalAlignment = HorizontalAlignment.Right;
        _capacity.Margin = new Thickness(0, 0, 0, 4);
        var sources = Pair(new Grid { Children = { tabs, indicator } }, _capacity, fixedLeft: true);
        sources.Margin = new Thickness(-6, 0, 0, _compact ? 6 : 12);
        _page.Children.Add(sources);
        _page.Children.Add(_sourceArea);
        _page.Children.Add(_taskArea);
        _start = Act("开始处理", async () => await StartAsync(), primary: true);
        _start.MinWidth = Width < 390 ? 98 : 122;
        _start.Padding = new Thickness(Width < 390 ? 10 : 15, 5, Width < 390 ? 10 : 15, 5);
        AutomationProperties.SetAcceleratorKey(_start, "Ctrl+Enter");
        ToolTipService.SetShowOnDisabled(_start, true);
        var settings = Act("更多设置", Settings, icon: "sliders");
        settings.Margin = new Thickness(-6, 0, 0, 0);
        var summary = Check("生成汇总报告", _summarize);
        summary.Margin = new Thickness(0, 0, _compact ? 8 : 18, 0);
        if (Width < 410)
        {
            settings.Content = "设置";
            settings.ToolTip = "更多设置";
            summary.Content = Width < 360 ? "汇总" : "生成汇总";
            summary.ToolTip = "生成汇总报告";
        }
        summary.Click += (_, _) => _summarize = summary.IsChecked == true;
        var right = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        right.Children.Add(summary);
        right.Children.Add(_start);
        _footer.Children.Add(Pair(settings, right, fixedLeft: true));
        Select(_source);
        ShowTask();
        if (IsLoaded && _presetId == "") _ = LoadChoicesAsync();
    }

    private static readonly (string Name, string Hint) Custom = ("自定义", "填写你想要的处理方式");
    private static (string Name, string Hint) Describe(JsonObject preset) => preset["id"]?.ToString() switch
    {
        "doc_extract" => ("提取要点", "整理关键信息、风险和待办事项"),
        "code_audit" => ("检查代码", "找出潜在问题，给出修改建议"),
        "url_research" => ("对比网页", "比较主要观点、数据和差异"),
        "batch_translate" => ("中英互译", "保留原文格式，统一术语"),
        _ => (preset["name"]?.ToString() ?? "其他", ""),
    };

    private (string Map, string Summary) Prompts(string id)
    {
        if (_edits.TryGetValue(id, out var saved)) return saved;
        var preset = _presets.FirstOrDefault(p => p["id"]?.ToString() == id);
        return (preset?["map_prompt"]?.ToString() ?? "", preset?["reduce_prompt"]?.ToString() ?? "");
    }

    private void AcceptChoices(JsonObject meta)
    {
        if (_presetId.Length != 0 || meta["presets"] is not JsonArray choices) return;
        _presets.AddRange(choices.OfType<JsonObject>());
        _presetId = _presets.FirstOrDefault()?["id"]?.ToString() ?? "custom";
    }

    private async Task LoadChoicesAsync()
    {
        if (_loadingChoices) return;
        _loadingChoices = true;
        try
        {
            var meta = await _engine.GetAsync("/api/turbo/batch");
            if (_closed) return;
            AcceptChoices(meta);
            if (_presetId.Length == 0) throw new InvalidOperationException();
            if (_view == "setup") ShowTask();
        }
        catch (Exception)
        {
            if (_closed || _presetId.Length != 0) return;
            _presetId = "custom";
            if (_view == "setup") { ShowTask(); Status("模板加载失败。可以先编辑要求，或重新打开窗口。", true); }
        }
        finally { _loadingChoices = false; }
    }

    private void ShowTask()
    {
        _taskArea.Children.Clear();
        _taskArea.Margin = new Thickness(0, _compact ? 4 : 10, 0, 0);
        if (_presetId == "") { _taskArea.Children.Add(Text("正在读取处理方式…", 13, color: UiTheme.InkSecondary)); UpdateStart(); return; }
        var edit = Act("编辑要求", () => Edit(_presetId), icon: "edit");
        edit.Margin = new Thickness(0, 0, -6, 0);
        var method = Text("处理方式", 14, true);
        _taskArea.Children.Add(Pair(method, edit));
        var options = _presets.Select(Describe).Append(Custom).ToArray();
        int index = _presets.FindIndex(p => p["id"]?.ToString() == _presetId);
        if (index < 0) index = _presets.Count;
        var combo = Choices("处理方式", options.Select(t => t.Name), index);
        combo.Name = "TaskChoice";
        combo.MinWidth = 132;
        var description = Text("", 13, color: UiTheme.InkSecondary);
        description.Margin = new Thickness(12, 0, 0, 0);
        description.TextTrimming = TextTrimming.CharacterEllipsis;
        description.MaxHeight = 40;
        void DescribeSelection(int i)
        {
            bool edited = _edits.TryGetValue(_presetId, out var saved);
            method.Text = edited ? "处理方式 · 已编辑" : "处理方式";
            description.Text = edited ? saved.Map.Split('\n', 2)[0].Trim() : options[i].Hint;
            description.ToolTip = description.Text;
            AutomationProperties.SetHelpText(combo, description.Text);
            combo.ToolTip = description.Text;
        }
        DescribeSelection(index);
        combo.SelectionChanged += (_, _) =>
        {
            int i = combo.SelectedIndex;
            if (i < 0) return;
            if (i == _presets.Count && !_edits.ContainsKey("custom")) { Edit("custom"); return; }
            _presetId = i == _presets.Count ? "custom" : _presets[i]["id"]!.ToString();
            DescribeSelection(i);
            UpdateStart();
        };
        // A full-width selector leaves the text intact when there is no room for a separate hint.
        _taskArea.Children.Add(Width < 430 ? combo : Pair(combo, description, fixedLeft: true));
        UpdateStart();
    }

    private void Edit(string id)
    {
        Page("edit", "编辑要求");
        var draft = Prompts(id);
        bool shortWindow = Height < 390;
        var map = Field("逐项处理要求", draft.Map, shortWindow ? 54 : _compact ? 82 : 124);
        var summary = Field("汇总要求", draft.Summary, shortWindow ? 50 : _compact ? 68 : 94);
        var enabled = Check("生成汇总报告", _summarize);
        enabled.Margin = new Thickness(0, shortWindow ? 4 : _compact ? 6 : 14, 0, shortWindow ? 0 : 4);
        _page.Children.Add(Text("逐项处理要求", 14, true));
        map.Margin = new Thickness(0, shortWindow ? 4 : 8, 0, 0);
        _page.Children.Add(map);
        _page.Children.Add(enabled);
        var label = Text("汇总要求（可选）", 13, color: UiTheme.InkSecondary);
        label.Margin = new Thickness(0, 0, 0, shortWindow ? 2 : 6);
        var summaryArea = new StackPanel { Children = { label, summary },
            Visibility = _summarize ? Visibility.Visible : Visibility.Collapsed };
        _page.Children.Add(summaryArea);
        enabled.Click += (_, _) =>
        {
            bool show = enabled.IsChecked == true;
            summaryArea.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (show) UiMotion.SlideFadeIn(summaryArea, 3, durationMs: 130);
        };
        Footer("保存", () =>
        {
            if (string.IsNullOrWhiteSpace(map.Text)) { Status("填写每项的处理要求后再保存。", true); map.Focus(); return; }
            _presetId = id;
            _summarize = enabled.IsChecked == true;
            _edits.Remove(id);
            var newValue = (map.Text.Trim(), summary.Text.Trim());
            if (newValue != Prompts(id)) _edits[id] = newValue;
            Setup();
        });
        if (id != "custom")
        {
            var preset = _presets.First(p => p["id"]!.ToString() == id);
            var reset = Act("恢复模板", () =>
            {
                map.Text = preset["map_prompt"]!.ToString();
                summary.Text = preset["reduce_prompt"]!.ToString();
            });
            reset.HorizontalAlignment = HorizontalAlignment.Left;
            _footer.Children.Add(reset);
        }
        map.Focus();
    }

    private void Footer(string label, Action action)
    {
        var save = Act(label, action, primary: true);
        save.MinWidth = 98;
        save.HorizontalAlignment = HorizontalAlignment.Right;
        _footer.Children.Add(save);
    }

    private void Settings()
    {
        Page("settings", "更多设置");
        int[] limits = { 4, 8, 16, 24, 32 };
        var limit = Choices("同时处理的数量", limits.Select(n => $"{n} 项"), Array.IndexOf(limits, _limit));
        limit.Width = 104;
        _page.Children.Add(Pair(Text("同时处理的数量", 14, true), limit));
        _page.Children.Add(Text("遇到模型限流时，可以调低这个数字。", 13, color: UiTheme.InkSecondary));
        var folder = Field("文件夹路径", _folder, 38, false);
        var glob = Field("文件名筛选", _glob, 38, false);
        if (_source == "files")
        {
            folder.Margin = glob.Margin = new Thickness(0, 0, 0, 6);
            var title = Text("文件夹路径", 14, true);
            title.Margin = new Thickness(0, 24, 0, 8);
            _page.Children.Add(title);
            _page.Children.Add(folder);
            _page.Children.Add(Text(_files.Count > 0 ? "填入路径会替换已选文件。" : "也可以直接粘贴路径，包含子文件夹。", 13, color: UiTheme.InkSecondary));
            var filter = Text("文件名筛选", 14, true);
            filter.Margin = new Thickness(0, 20, 0, 8);
            _page.Children.Add(filter);
            _page.Children.Add(glob);
            _page.Children.Add(Text("仅用于文件夹。用 * 匹配全部，或输入 *.pdf, *.docx。", 13, color: UiTheme.InkSecondary));
        }
        Footer("保存", async () =>
        {
            if (limit.SelectedIndex < 0) { Status("请选择同时处理的数量。", true); limit.Focus(); return; }
            var path = folder.Text.Trim().Trim('"');
            string pattern = string.IsNullOrWhiteSpace(glob.Text) ? "*" : glob.Text.Trim();
            if (path.Length > 0 && (path != _folder || pattern != _glob))
            {
                if (!await ScanAsync(path, pattern)) return;
            }
            else if (path.Length == 0) { _folder = ""; _scan = null; }
            _glob = pattern;
            _limit = limits[limit.SelectedIndex];
            Setup();
        });
    }

    // Match the engine's splitlines() without allocating one string per line on every edit.
    private static IEnumerable<Range> SourceRows(string text)
    {
        int start = -1;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] is '\r' or '\n' or '\v' or '\f' or '\u001c' or '\u001d' or '\u001e' or '\u0085' or '\u2028' or '\u2029')
            {
                if (start >= 0) yield return start..i;
                start = -1;
            }
            else if (start < 0 && !char.IsWhiteSpace(text[i])) start = i;
        }
        if (start >= 0) yield return start..text.Length;
    }

    private int Count => _source == "files" ? _scan?.Count ?? _files.Count : SourceRows(_lines[_source]).Count();

    private void UpdateStart(int? count = null)
    {
        int n = count ?? Count;
        bool valid = n is > 0 and <= 100;
        _start.IsEnabled = !_starting && valid && _presetId != "";
        string caption = _starting ? "正在提交…" : valid ? $"开始处理 ({n})" : "开始处理";
        if (!Equals(_start.Content, caption))
        {
            _start.Content = caption;
            AutomationProperties.SetName(_start, caption);
        }
        _start.ToolTip = n > 100 ? "每批最多 100 项" : n == 0 ? _source switch
        {
            "urls" => "先填入网址", "items" => "先输入清单", _ => "先添加文件或文件夹",
        } : "开始处理  Ctrl+Enter";
        if (_capacity != null)
        {
            _capacity.Text = n == 0 ? (Width < 370 ? "最多 100 项" : "每批最多 100 项") : $"{n} / 100";
            _capacity.Foreground = n > 100 ? UiTheme.DangerText : UiTheme.InkSecondary;
        }
    }

    private void Source()
    {
        _sourceArea.Children.Clear();
        _dropZone = null;
        _dropHint = null;
        _sourceBox = null;
        if (_source == "files")
        {
            if (_folder == "" && _files.Count == 0) EmptyFiles();
            else SelectedFiles();
        }
        else
        {
            bool web = _source == "urls";
            string key = _source;
            string label = web ? "每行粘贴一个网址" : "每行一项，支持 CSV";
            var hint = Text(label, 13, color: UiTheme.InkSecondary);
            hint.Margin = new Thickness(0, 0, 0, _compact ? 5 : 8);
            DockPanel.SetDock(hint, Dock.Top);
            _sourceArea.Children.Add(hint);
            var box = _sourceBox = Field(label, _lines[key], 169);
            box.MinHeight = 48;
            box.VerticalAlignment = VerticalAlignment.Stretch;
            void Changed()
            {
                _lines[key] = box.Text;
                var n = Count;
                if (n > 100) Status("每批最多 100 项，请分批处理。", true);
                else if (_status.Text.Length > 0) Status();
                UpdateStart(n);
            }
            box.TextChanged += (_, _) => Changed();
            Changed();
            _sourceArea.Children.Add(box);
        }
        if (_sourceArea.IsLoaded) UiMotion.SlideFadeIn(_sourceArea, fromY: 2, durationMs: 115);
        FitSource();
        UpdateStart();
    }

    private void HighlightDrop(bool over)
    {
        if (_dropZone == null || _dropHint == null) return;
        _dropZone.BorderBrush = over ? UiTheme.Lagoon : Brushes.Transparent;
        _dropZone.Background = over ? UiTheme.LagoonSoft : UiTheme.CardSoft;
        _dropHint.Text = over ? "松开即可添加" : "拖入文件或文件夹";
    }

    private void EmptyFiles()
    {
        var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        _dropHint = Text("拖入文件或文件夹", _compact ? 14 : 16, true);
        _dropHint.TextAlignment = TextAlignment.Center;
        stack.Children.Add(_dropHint);
        var pick = Act("选择文件", PickFiles, primary: true);
        var folder = Act("选择文件夹", PickFolder, quiet: false);
        folder.Margin = new Thickness(10, 0, 0, 0);
        var controls = Row(pick, folder);
        controls.Margin = new Thickness(0, _compact ? 9 : 16, 0, 0);
        controls.HorizontalAlignment = HorizontalAlignment.Center;
        stack.Children.Add(controls);
        var surface = new Grid();
        surface.Children.Add(new System.Windows.Shapes.Rectangle
        {
            Stroke = UiTheme.LineStrong, StrokeThickness = 1, RadiusX = 11, RadiusY = 11,
            StrokeDashArray = new DoubleCollection { 5, 4 }, IsHitTestVisible = false,
        });
        surface.Children.Add(stack);
        _dropZone = new Border { CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1),
            Background = UiTheme.CardSoft, BorderBrush = Brushes.Transparent, Child = surface };
        _sourceArea.Children.Add(_dropZone);
    }
    private void FitSource()
    {
        if (_view != "setup" || _scroll.ViewportHeight <= 0 || _page.Children.Count == 0) return;
        // Keep both the inputs and the selected action visible before submission.
        double room = _scroll.ViewportHeight - _page.Margin.Top - _page.Margin.Bottom
            - _page.Children[0].DesiredSize.Height - _taskArea.DesiredSize.Height;
        _sourceArea.Height = Math.Clamp(Math.Floor(room), _dropZone != null ? 86 : 76, 190);
    }

    private void SelectedFiles()
    {
        bool folder = _folder != "";
        var panel = new DockPanel { LastChildFill = true };
        var more = folder ? Act("筛选", Settings) : Act("添加文件", PickFiles);
        var clear = Act("清空", () => { _folder = ""; _files.Clear(); _scan = null; Status(); Source(); });
        string name = folder ? $"{Path.GetFileName(_folder.TrimEnd('\\'))} · {Count} 个文件" : $"已选 {Count} 个文件";
        var heading = Text(name, 14, true);
        heading.TextWrapping = TextWrapping.NoWrap;
        heading.TextTrimming = TextTrimming.CharacterEllipsis;
        heading.ToolTip = _folder;
        var head = Pair(heading, Row(more, clear));
        DockPanel.SetDock(head, Dock.Top);
        panel.Children.Add(head);
        var list = new StackPanel();
        IEnumerable<string> paths = folder ? _scan!.OfType<JsonObject>().Select(x => x["title"]!.ToString()) : _files;
        foreach (var path in paths)
        {
            var text = Text(folder ? path : Path.GetFileName(path), 13);
            text.ToolTip = path;
            text.TextWrapping = TextWrapping.NoWrap;
            text.TextTrimming = TextTrimming.CharacterEllipsis;
            text.Margin = new Thickness(8, 0, 6, 0);
            var line = Pair(UiTheme.CreateVectorIcon("file", UiTheme.InkSecondary, 16), text, fixedLeft: true);
            line.MinHeight = 34;
            if (folder) list.Children.Add(line);
            else
            {
                // Keep the viewport and keyboard position when pruning a long selection.
                var remove = Act("移除", () =>
                {
                    int index = _files.IndexOf(path);
                    if (index < 0) return;
                    bool restoreFocus = list.Children[index].IsKeyboardFocusWithin;
                    _files.RemoveAt(index);
                    Status();
                    if (_files.Count == 0) { Source(); return; }
                    list.Children.RemoveAt(index);
                    heading.Text = $"已选 {_files.Count} 个文件";
                    UpdateStart();
                    if (restoreFocus)
                        list.Children[Math.Min(index, _files.Count - 1)].MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
                });
                AutomationProperties.SetName(remove, "移除 " + path);
                list.Children.Add(Pair(line, remove));
            }
        }
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = list,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Focusable = true, FocusVisualStyle = _focus };
        AutomationProperties.SetName(scroll, "已选文件");
        panel.Children.Add(new Border { Background = UiTheme.CardSoft, CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12, 4, 6, 4), Child = scroll });
        _sourceArea.Children.Add(panel);
        if (_scan?.Count == 100) Status("本批只处理前 100 个文件，可在更多设置中筛选。");
    }

    private void PickFiles()
    {
        var picker = new OpenFileDialog { Title = "选择文件（最多 100 个）", Multiselect = true };
        if (picker.ShowDialog(this) == true) AddPaths(picker.FileNames);
    }

    private void PickFolder()
    {
        var picker = new OpenFolderDialog { Title = "选择文件夹" };
        if (picker.ShowDialog(this) == true) AddPaths(new[] { picker.FolderName });
    }

    private async void AddPaths(string[] paths)
    {
        if (paths.Length == 1 && Directory.Exists(paths[0]))
        {
            if (!await ScanAsync(paths[0], _glob)) return;
        }
        else
        {
            if (paths.Any(Directory.Exists)) { Status("一次只能选择一个文件夹，或同时选择多个文件。", true); return; }
            var files = _files.Concat(paths.Where(File.Exists)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (files.Count > 100) { Status("每批最多 100 个文件，请减少数量后重试。", true); return; }
            if (files.Count == 0) { Status("找不到这些文件，请重新选择。", true); return; }
            _files.Clear();
            _files.AddRange(files);
            _folder = "";
            _scan = null;
        }
        if (_source == "files") { Status(); Source(); }
        else { _source = "files"; Setup(); }
    }

    private async Task<bool> ScanAsync(string folder, string glob)
    {
        var gen = _generation;
        try
        {
            _page.IsEnabled = _footer.IsEnabled = false;
            AllowDrop = false;
            Status("正在读取文件夹…");
            var data = await _engine.PostAsync("/api/turbo/scan-folder", new JsonObject
                { ["folder"] = folder, ["glob"] = glob, ["max_items"] = 100 });
            if (gen != _generation) return false;
            var files = data["files"]!.AsArray();
            if (files.Count < 1) { Status("没有匹配的文件。换一个文件夹，或在更多设置中调整筛选。", true); return false; }
            _scan = files;
            _folder = folder;
            _files.Clear();
            return true;
        }
        catch (Exception ex)
        {
            if (gen == _generation) Status("检查路径后重试。" + ex.Message, true);
            return false;
        }
        finally
        {
            if (gen == _generation)
            {
                _page.IsEnabled = _footer.IsEnabled = true;
                AllowDrop = _view == "setup";
            }
        }
    }

    private JsonObject Payload()
    {
        var prompts = Prompts(_presetId);
        var payload = new JsonObject
        {
            ["action"] = "start", ["map_prompt"] = prompts.Map,
            ["reduce_enabled"] = _summarize, ["reduce_prompt"] = prompts.Summary,
            ["concurrency"] = _limit, ["source_type"] = _source,
        };
        if (_source != "files") payload[_source] = _lines[_source];
        else if (_folder != "")
        {
            payload["source_type"] = "folder";
            payload["folder"] = _folder;
            payload["glob"] = _glob;
        }
        else
        {
            var files = new JsonArray();
            foreach (string path in _files) files.Add(path);
            payload["files"] = files;
        }
        return payload;
    }

    private async Task StartAsync()
    {
        if (_starting || Count is < 1 or > 100) return;
        if (string.IsNullOrWhiteSpace(Prompts(_presetId).Map)) { Edit(_presetId); return; }
        if (_source == "urls")
        {
            string urls = _lines["urls"];
            foreach (var row in SourceRows(urls))
            {
                string line = urls[row].TrimEnd();
                if (Uri.TryCreate(line, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http") continue;
                Status("检查网址。每行填一个以 https:// 或 http:// 开头的链接。", true);
                _sourceBox?.Focus();
                _sourceBox?.Select(row.Start.Value, line.Length);
                return;
            }
        }
        try
        {
            _starting = true;
            _page.IsEnabled = _header.IsEnabled = _footer.IsEnabled = false;
            UpdateStart();
            Status();
            var job = await _engine.PostAsync("/api/turbo/batch", Payload());
            if (_closed) return;
            Page("result", "处理进度");
            _jobId = job["id"]!.ToString();
            Result(job);
        }
        catch (Exception ex)
        {
            if (!_closed) Status(ex.Message switch
            {
                var message when message.Contains("API Key") => "请在设置的「订阅与模型」中为总管选择工具，或添加平台密钥。",
                var message when message.Contains("任务内容超出长度限制") => "内容太长，请缩短单项文字或分批处理。",
                _ => "提交失败，请检查内容后重试。" + ex.Message,
            }, true);
        }
        finally
        {
            _starting = false;
            _page.IsEnabled = _header.IsEnabled = _footer.IsEnabled = true;
            if (_view == "setup") UpdateStart();
        }
    }

    private static string Phase(string code) => code switch
    {
        "running" => "处理中", "reducing" => "正在汇总", "queued" => "等待中", "done" => "已完成",
        "cancelled" => "已停止", "failed" => "处理失败", "interrupted" => "已中断", _ => code
    };

    private async Task HistoryAsync()
    {
        var gen = Page("history", "历史记录");
        Status("正在读取记录…");
        try
        {
            var data = await _engine.GetAsync("/api/turbo/batch");
            if (gen != _generation) return;
            AcceptChoices(data);
            Status();
            var rows = data["batches"]!.AsArray();
            if (rows.Count == 0)
            {
                var empty = Text("还没有处理记录", 16, true);
                empty.Margin = new Thickness(0, 86, 0, 10);
                empty.HorizontalAlignment = HorizontalAlignment.Center;
                _page.Children.Add(empty);
                var hint = Text("开始处理后，可以在这里查看进度和导出结果。", 13, color: UiTheme.InkSecondary);
                hint.TextAlignment = TextAlignment.Center;
                _page.Children.Add(hint);
                var create = Act("新建任务", Setup, primary: true);
                create.HorizontalAlignment = HorizontalAlignment.Center;
                create.Margin = new Thickness(0, 22, 0, 0);
                _page.Children.Add(create);
                return;
            }
            foreach (var h in rows.OfType<JsonObject>())
            {
                string name = h["name"]!.ToString(), id = h["id"]!.ToString(), state = h["status"]!.ToString();
                var text = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
                var title = Text(name, 14, true);
                title.TextTrimming = TextTrimming.CharacterEllipsis;
                title.TextWrapping = TextWrapping.NoWrap;
                title.ToolTip = name;
                text.Children.Add(title);
                string time = DateTimeOffset.TryParse(h["created_at"]?.ToString(), out var dt) ? dt.ToLocalTime().ToString("MM-dd HH:mm") : "";
                int stopped = h["cancelled"]?.GetValue<int>() ?? 0;
                string stateLabel = stopped > 0 ? $"已停止 {stopped} 项" : Phase(state);
                var meta = Text($"{time}   {stateLabel}   {h["succeeded"]}/{h["total"]} 项成功", 12, color: UiTheme.InkSecondary);
                meta.Margin = new Thickness(0, 2, 0, 0);
                text.Children.Add(meta);
                var open = Act("查看", async () =>
                {
                    var current = Page("detail", "任务详情");
                    _jobId = id;
                    Status("正在读取结果…");
                    await ReadJobAsync(current);
                });
                open.Foreground = UiTheme.InkPrimary;
                AutomationProperties.SetName(open, "查看 " + name);
                var buttons = Row(open);
                if (state is not ("running" or "reducing"))
                {
                    var remove = Act("删除", async () =>
                    {
                        if (!StarryDialogChrome.Confirm(this, "删除这条记录？", $"「{name}」的处理结果将一并删除，原文件会保留。", "删除记录")) return;
                        try
                        {
                            await _engine.PostAsync("/api/turbo/batch", new JsonObject { ["action"] = "delete", ["id"] = id });
                            if (gen == _generation) await HistoryAsync();
                        }
                        catch (Exception ex) { if (gen == _generation) Status("删除失败，请重试。" + ex.Message, true); }
                    });
                    remove.Content = UiTheme.CreateVectorIcon("trash", UiTheme.InkSecondary, 14);
                    remove.Width = 32;
                    remove.ToolTip = "删除记录";
                    AutomationProperties.SetName(remove, "删除 " + name);
                    buttons.Children.Add(remove);
                }
                else buttons.Children.Add(new Border { Width = 32 });
                var row = Pair(text, buttons);
                _page.Children.Add(new Border { BorderBrush = UiTheme.LineBorder, BorderThickness = new Thickness(0,0,0,1),
                    Padding = new Thickness(0, 8, 0, 10), Child = row });
            }
        }
        catch (Exception ex)
        {
            if (gen == _generation) { Status("读取失败，请重试。" + ex.Message, true); Footer("重试", async () => await HistoryAsync()); }
        }
    }

    private async Task ReadJobAsync(int gen, bool afterStop = false)
    {
        if (_jobId == null || gen != _generation) return;
        _poll.Stop();
        if (_retry != null) _retry.IsEnabled = false;
        try
        {
            var job = await _engine.GetAsync("/api/turbo/batch?id=" + Uri.EscapeDataString(_jobId));
            if (gen != _generation) return;
            if (_retry != null) { _footer.Children.Remove(_retry); _retry = null; }
            Status();
            Result(job);
        }
        catch (Exception ex)
        {
            if (gen != _generation) return;
            if (afterStop)
            {
                _footer.Children.Clear();
                _retry = null;
                _refreshProgress = null;
                Status("停止请求已收到。读取结果失败，请重试。", true);
            }
            else Status("读取进度失败，请重试。" + ex.Message, true);
            // Losing the progress request does not mean the previous job stopped.
            if (_retry != null) { _retry.IsEnabled = true; return; }
            bool active = _refreshProgress != null;
            _retry = Act("重试", async () => await ReadJobAsync(_generation, afterStop), primary: !active, quiet: false);
            _retry.HorizontalAlignment = active ? HorizontalAlignment.Left : HorizontalAlignment.Right;
            _footer.Children.Add(_retry);
        }
    }

    private async Task StopAsync()
    {
        int gen = ++_generation;
        _poll.Stop();
        _footer.IsEnabled = false;
        Status("正在停止…");
        try
        {
            await _engine.PostAsync("/api/turbo/batch", new JsonObject { ["action"] = "cancel", ["id"] = _jobId });
            if (gen == _generation) await ReadJobAsync(gen, afterStop: true);
        }
        catch (Exception ex)
        {
            if (gen == _generation) { Status("停止未确认，正在重新读取进度。" + ex.Message, true); _poll.Start(); }
        }
        finally { if (gen == _generation) _footer.IsEnabled = true; }
    }

    private void Result(JsonObject job)
    {
        string state = job["status"]!.ToString();
        bool busy = state is "running" or "reducing";
        int total = job["total"]!.GetValue<int>(), count = job["completed"]!.GetValue<int>();
        if (busy && _refreshProgress != null)
        {
            _refreshProgress(job);
            _poll.Start();
            return;
        }
        _refreshProgress = null;
        _page.Children.Clear();
        _footer.Children.Clear();
        var phase = Text(Phase(state), 16, true);
        var tally = Text("", 14, true);
        var heading = Pair(phase, tally);
        _page.Children.Add(heading);
        var progress = new ProgressBar { Maximum = Math.Max(total, 1), Value = count, BorderThickness = new Thickness(0),
            Height = 5, Foreground = UiTheme.Lagoon, Background = UiTheme.LineStrong, Margin = new Thickness(0, 12, 0, 10) };
        AutomationProperties.SetName(progress, "处理进度");
        _page.Children.Add(progress);
        var stats = Text("", 13, color: UiTheme.InkSecondary);
        _page.Children.Add(stats);
        var detail = Text($"{job["model"]}    同时处理上限 {job["concurrency"]} 项", 13, color: UiTheme.InkSecondary);
        detail.Margin = new Thickness(0, 4, 0, 14);
        _page.Children.Add(detail);
        if (job["error"]?.ToString() is { Length: > 0 } error) _page.Children.Add(Text(error, 13, color: UiTheme.DangerText));
        if (busy)
        {
            _page.Children.Add(Text("关闭此窗口后继续处理，可在历史记录中查看。", 13, color: UiTheme.InkSecondary));
            var stop = Act("停止处理", async () => await StopAsync(), quiet: false);
            stop.Foreground = UiTheme.DangerText;
            stop.HorizontalAlignment = HorizontalAlignment.Right;
            _footer.Children.Add(stop);
            _poll.Start();
        }
        else
        {
            string summary = job["reduce_output"]?.ToString() ?? "";
            var export = Act("导出结果", () => ExportMenu(job["id"]!.ToString()), primary: true);
            var copy = Act("复制报告", () =>
            {
                try { Clipboard.SetText(summary); Status("已复制汇总报告。"); }
                catch { Status("剪贴板正忙，请重试。", true); }
            }, icon: "copy");
            copy.HorizontalAlignment = HorizontalAlignment.Left;
            if (summary.Length == 0) copy.Visibility = Visibility.Collapsed;
            _footer.Children.Add(Pair(copy, export));
            if (summary.Length > 0)
            {
                _page.Children.Add(Text("汇总报告", 15, true));
                _page.Children.Add(Output(summary));
            }
        }
        // Only update changed rows. Keep keyboard focus, selection and scroll offsets intact.
        var rows = new Dictionary<int, (StackPanel Row, TextBlock Label, string State)>();
        void Refresh(JsonObject current)
        {
            int stopped = current["cancelled"]?.GetValue<int>() ?? 0;
            bool stoppedSummary = current["status"]!.ToString() == "cancelled" && stopped == 0 &&
                current["reduce_enabled"]?.GetValue<bool>() == true && current["succeeded"]?.GetValue<int>() > 0;
            phase.Text = stoppedSummary ? "已停止汇总" : Phase(current["status"]!.ToString());
            int completed = Math.Max(0, current["completed"]!.GetValue<int>() - stopped);
            double prior = progress.Value;
            progress.Value = completed;
            if (progress.IsLoaded && UiMotion.Enabled && completed > prior)
                progress.BeginAnimation(ProgressBar.ValueProperty, new DoubleAnimation(prior, completed, TimeSpan.FromMilliseconds(180))
                {
                    FillBehavior = FillBehavior.Stop,
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                });
            tally.Text = $"{completed} / {total}";
            double elapsed = current["wall_seconds"]?.GetValue<double>() ?? 0;
            string stoppedText = stopped > 0 ? $"    已停止 {stopped} 项" : "";
            stats.Text = $"成功 {current["succeeded"]} 项    失败 {current["failed"]} 项{stoppedText}    {elapsed:0.0} 秒";
            foreach (var item in current["items"]!.AsArray().OfType<JsonObject>())
            {
                int index = item["index"]!.GetValue<int>();
                string step = item["status"]!.ToString();
                if (!rows.TryGetValue(index, out var row))
                {
                    row = (new StackPanel { Margin = new Thickness(0, 14, 0, 4) }, Text("", 13, color: UiTheme.InkSecondary), "");
                    var name = Text($"{index}.  {item["title"]}", 14, true);
                    name.Margin = new Thickness(0, 0, 12, 0);
                    name.TextWrapping = TextWrapping.NoWrap;
                    name.TextTrimming = TextTrimming.CharacterEllipsis;
                    name.ToolTip = item["title"]?.ToString();
                    row.Row.Children.Add(Pair(name, row.Label));
                    _page.Children.Add(row.Row);
                }
                if (row.State == step) continue;
                row.State = step;
                rows[index] = row;
                double seconds = item["duration_s"]?.GetValue<double>() ?? 0;
                string display = state == "interrupted" && step is "queued" or "running" ? "已中断" : Phase(step);
                row.Label.Text = display + (seconds > 0 ? $"  {seconds:0.0} 秒" : "");
                row.Label.Foreground = step switch
                {
                    "failed" or "interrupted" => UiTheme.DangerText,
                    "running" when state != "interrupted" => UiTheme.Lagoon,
                    _ => UiTheme.InkSecondary,
                };
                if (item["output"]?.ToString() is { Length: > 0 } output) row.Row.Children.Add(Output(output));
                if (step != "cancelled" && item["error"]?.ToString() is { Length: > 0 } err) row.Row.Children.Add(Text(err, 13, color: UiTheme.DangerText));
            }
        }
        Refresh(job);
        if (busy) _refreshProgress = Refresh;
    }

    private TextBox Output(string value)
    {
        var box = Field("处理结果", value, 40);
        box.IsReadOnly = true;
        box.MaxHeight = 240;
        box.Margin = new Thickness(0, 5, 0, 0);
        box.BorderThickness = new Thickness(0);
        return box;
    }

    private void ExportMenu(string id)
    {
        var menu = new ContextMenu { PlacementTarget = _footer, Placement = System.Windows.Controls.Primitives.PlacementMode.Top,
            HorizontalOffset = Math.Max(0, _footer.ActualWidth - 160), Width = 160 };
        foreach (var (fmt, label, filter) in new[] {
            ("csv", "CSV 表格", "CSV 表格 (*.csv)|*.csv"),
            ("markdown", "Markdown 报告", "Markdown 文档 (*.md)|*.md"),
            ("json", "JSON 数据", "JSON 数据 (*.json)|*.json") })
        {
            var item = new MenuItem { Header = label, FocusVisualStyle = _focus };
            item.Click += async (_, _) =>
            {
                int gen = _generation;
                try
                {
                    var data = await _engine.GetAsync($"/api/turbo/batch/export?id={Uri.EscapeDataString(id)}&format={fmt}");
                    if (gen != _generation) return;
                    var save = new SaveFileDialog { Filter = filter, FileName = data["filename"]!.ToString() };
                    if (save.ShowDialog(this) != true) return;
                    await File.WriteAllTextAsync(save.FileName, data["content"]!.ToString(), new UTF8Encoding(false));
                    if (gen == _generation) Status("已导出到 " + save.FileName);
                }
                catch (Exception ex) { if (gen == _generation) Status("导出失败，请重试。" + ex.Message, true); }
            };
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }
}
