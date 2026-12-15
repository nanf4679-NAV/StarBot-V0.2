using System.Diagnostics;
using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using static AgyWorkbench.OnboardingSources;

namespace AgyWorkbench;

/// <summary>Choose a model source for one assistant, optionally filling unconfigured roles.</summary>
public sealed class OnboardingWizardDialog : Window
{
    private enum Source { Cli, Api, Custom, Ollama }

    private readonly EngineClient _engine;
    private readonly string _dataDir;
    private readonly string _roleId;
    private readonly string _roleName;
    private readonly bool _retryPending;
    private JsonArray _apiPresets;

    private readonly CancellationTokenSource _lifetime = new();
    private readonly Grid _root = new();
    private readonly ContentControl _stage = new()
    {
        HorizontalContentAlignment = HorizontalAlignment.Stretch,
        VerticalContentAlignment = VerticalAlignment.Stretch,
    };
    private readonly Button[] _steps = new Button[3];
    private readonly TextBlock _discovery = Note("正在查找本机工具…");
    private readonly TextBlock _notice = Note("");
    private readonly Button _save = UiTheme.CreatePillButton("保存配置", primary: true);
    private readonly StackPanel _cliPage = new();
    private readonly TextBlock _cliIntro = Note("");
    private readonly StackPanel _cliRows = new();
    private readonly Dictionary<Cli, Button> _toolButtons = new();
    private readonly bool _short;
    private readonly bool _twoColumns;
    private readonly StackPanel _ollamaPage = new();
    private readonly ScrollViewer _sourceScroll = Scroller();
    private readonly CheckBox _fillOthers;
    private readonly ComboBox _models = DropDown("Ollama 模型");
    private readonly Dictionary<string, ApiFields> _forms = new();
    private readonly Button _scanCli = UiTheme.CreatePillButton("重新检测", quiet: true);
    private readonly Button _scanOllama = UiTheme.CreatePillButton("重新检测");
    private readonly HashSet<string> _installed = new();
    private Source _source;
    private FrameworkElement? _connectionPage;
    private Api _api;
    private Cli? _cli;
    private string? _expanded;
    private FrameworkElement? _installation;
    private bool _scanning, _checkingTools, _scanned, _saving, _closed;
    private string[]? _localModels;
    private int _step = -1;

    // The host must refresh settings after a save. This flag does not imply an authenticated response.
    public bool ConnectedSuccessfully { get; private set; }
    public string ConnectedSummary { get; private set; } = "";
    public string SavedNotice { get; private set; } = "";
    public string? StarterPromptToSend { get; private set; }
    public bool RetryRequested { get; private set; }
    public JsonArray? UpdatedRoles { get; private set; }

    public OnboardingWizardDialog(EngineClient engine, JsonArray? apiPresets, string dataDir, int initialStep = 0,
        bool retryPending = false, string targetRoleId = "lead", string? targetRoleName = null)
    {
        _engine = engine;
        _dataDir = dataDir;
        _apiPresets = apiPresets ?? new JsonArray();
        _roleId = targetRoleId;
        _roleName = !string.IsNullOrWhiteSpace(targetRoleName) ? targetRoleName : targetRoleId == "lead" ? "总管" : targetRoleId;
        _retryPending = retryPending;
        _api = Platforms.FirstOrDefault(HasSavedKey) ?? Platforms[0];
        bool firstSetup = !retryPending && targetRoleId == "lead" && !HasCompletedBefore(dataDir)
            && !Platforms.Any(HasSavedKey);
        _fillOthers = OptionControls.Toggle("同时应用到还没配置模型的助手", "", firstSetup);
        _models.SelectionChanged += (_, _) => UpdateSaveButton();
        AutomationProperties.SetLiveSetting(_notice, AutomationLiveSetting.Polite);
        _notice.Visibility = Visibility.Collapsed;
        _notice.Margin = new Thickness(6, 5, 6, 0);
        _scanCli.Click += async (_, _) => await ScanAsync();
        _scanOllama.Click += async (_, _) => await ScanAsync();

        var area = SystemParameters.WorkArea;
        _root.Height = Math.Clamp(area.Height - 122, 226, 510);
        _short = _root.Height < 425;
        _twoColumns = _short && area.Width >= 520;
        if (_short)
        {
            _fillOthers.MinHeight = 35;
            _fillOthers.Padding = new Thickness(8, 4, 8, 4);
        }
        _save.MinWidth = 96;
        var (_, body) = StarryDialogChrome.WrapWindow(this, "新手引导",
            Math.Clamp(area.Width - 24, 345, 680), _root.Height + 2);
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition());
        _root.Children.Add(StepBar());
        Grid.SetRow(_stage, 1);
        _root.Children.Add(_stage);
        body.Children.Add(_root);
        SetStep(Math.Clamp(initialStep, 0, 2));
        Loaded += async (_, _) => { if (_step < 2) await ScanAsync(); };
        Closing += (_, e) => { if (_saving) e.Cancel = true; };
        Closed += (_, _) =>
        {
            _closed = true;
            _lifetime.Cancel();
            _lifetime.Dispose();
            foreach (var form in _forms.Values) form.Key.Clear();
        };
        KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || e.Handled) return;
            e.Handled = true;
            if (!e.IsRepeat) Close();
        };
    }

    public static string MarkerPath(string dataDir) => Path.Combine(dataDir, "onboarding_v1.done");
    public static bool HasCompletedBefore(string dataDir) => File.Exists(MarkerPath(dataDir));

    public static void MarkCompleted(string dataDir)
    {
        try
        {
            Directory.CreateDirectory(dataDir);
            File.WriteAllText(MarkerPath(dataDir), DateTime.Now.ToString("O"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    public static bool IsProviderInstalled(string provider) => IsInstalled(provider);

    private async Task ScanAsync()
    {
        if (_scanning || _closed) return;
        _scanning = _checkingTools = true;
        SetNotice("");
        _scanCli.IsEnabled = _scanOllama.IsEnabled = false;
        _scanCli.Content = _scanOllama.Content = "检测中…";
        UpdateSaveButton();
        try
        {
            var cancel = _lifetime.Token;
            var models = ListOllamaModelsAsync(cancel);
            var installed = await Task.Run(() => Tools.Where(t => IsProviderInstalled(t.Id)).ToList(), cancel);
            if (_closed) return;
            _installed.Clear();
            foreach (var cli in installed) _installed.Add(cli.Id);
            if (_cli != null && !_installed.Contains(_cli.Id)) _cli = null;
            if (!_scanned && installed.Count == 1) _cli = installed[0];
            _scanned = true;
            // A slow Ollama endpoint must not hold up a choice of local CLI.
            _checkingTools = false;
            _scanCli.Content = "已检测";
            _discovery.Text = _installed.Count > 0
                ? $"找到 {_installed.Count} 个命令行工具，正在查看 Ollama 模型…"
                : "正在查看 Ollama 模型…";
            if (_connectionPage != null) RenderTools();
            _localModels = await models;
            if (_closed) return;
            _discovery.Text = (_installed.Count, _localModels?.Length ?? 0) switch
            {
                (0, 0) => "未检测到本机工具。下一步可以查看安装说明或添加 API。",
                (0, var n) => $"Ollama 已列出 {n} 个模型。",
                (var n, 0) => $"检测到 {n} 个本机命令行工具，尚未验证登录状态。",
                (var n, var m) => $"检测到 {n} 个命令行工具和 {m} 个 Ollama 模型。",
            };
        }
        catch (OperationCanceledException) when (_closed) { }
        finally
        {
            _scanning = _checkingTools = false;
            if (!_closed)
            {
                _scanCli.Content = _scanOllama.Content = "重新检测";
                _scanCli.IsEnabled = _scanOllama.IsEnabled = true;
                if (_connectionPage != null) RenderOllama();
                UpdateSaveButton();
            }
        }
    }

    private FrameworkElement StepBar()
    {
        var bar = new UniformGrid { Rows = 1, MaxWidth = 415, Margin = new Thickness(0, 0, 0, _short ? 4 : 16) };
        var names = new[] { "欢迎", "选择模型", "开始使用" };
        for (int i = 0; i < names.Length; i++)
        {
            int step = i;
            var button = _steps[i] = UiTheme.RowButton($"{i + 1}  {names[i]}");
            button.Tag = names[i];
            button.Padding = new Thickness(1, 3, 1, 3);
            button.MinHeight = 28;
            button.Click += (_, _) => SetStep(step);
            bar.Children.Add(button);
        }
        return bar;
    }

    private void SetStep(int step)
    {
        if (_step == step || _saving || _closed) return;
        _step = step;
        for (int i = 0; i < _steps.Length; i++)
        {
            bool active = i == step;
            var b = _steps[i];
            b.IsEnabled = !active && (i < 2 || ConnectedSuccessfully);
            b.Cursor = b.IsEnabled ? Cursors.Hand : Cursors.Arrow;
            var content = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
            var number = new TextBlock
            {
                Text = (i + 1).ToString(), FontSize = 11, FontWeight = FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                Foreground = active ? UiTheme.PrimaryBtnFg : UiTheme.InkSecondary,
            };
            content.Children.Add(new Border
            {
                Width = 19, Height = 19, CornerRadius = new CornerRadius(10),
                Background = active ? UiTheme.PrimaryBtnBg : UiTheme.CardHover, Child = number,
            });
            content.Children.Add(new TextBlock
            {
                Text = (string)b.Tag, FontSize = 12.5, Margin = new Thickness(7,0,0,0),
                FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal,
                VerticalAlignment = VerticalAlignment.Center, Foreground = active ? UiTheme.InkPrimary : UiTheme.InkSecondary,
            });
            b.Content = content;
            AutomationProperties.SetItemStatus(b, active ? "当前步骤" : "");
        }
        SetNotice("");
        FrameworkElement page = step switch
        {
            0 => _welcomePage ??= BuildWelcome(),
            1 => _connectionPage ??= BuildConnection(),
            _ => BuildReady(),
        };
        _stage.Content = page;
        if (UiMotion.Enabled) UiMotion.CrossfadeStage(page);
    }

    private FrameworkElement? _welcomePage;

    private FrameworkElement BuildWelcome()
    {
        var center = CenterPanel();
        center.Children.Add(new AvatarControl("lead", _short ? 50 : 72)
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, _short ? 3 : 12),
        });
        center.Children.Add(Heading("欢迎使用星穹小伴", _short ? 20 : 24));
        center.Children.Add(Caption($"先为「{_roleName}」选一个模型，之后可以随时更换。", _short ? 7 : 17));
        foreach (var (icon, title, description) in new[]
        {
            ("terminal", "连接模型", "沿用官方 CLI 的登录，也可选择 API 或 Ollama。"),
            ("team", "群聊点名", "用「@ 点名」邀请几位助手一起讨论。"),
            ("folder", "处理文件", "选好工作目录，再按需授权助手读写。"),
        })
        {
            var row = new DockPanel { Margin = new Thickness(4, _short ? 5 : 9, 4, _short ? 5 : 9) };
            var mark = UiTheme.CreateVectorIcon(icon, UiTheme.InkSecondary, 15);
            mark.Margin = new Thickness(0, 0, 10, 0);
            mark.VerticalAlignment = VerticalAlignment.Center;
            var label = Note(title);
            label.Foreground = UiTheme.InkPrimary;
            label.FontWeight = FontWeights.SemiBold;
            label.Margin = new Thickness(0, 0, 14, 0);
            label.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(mark);
            row.Children.Add(label);
            row.Children.Add(Note(description));
            center.Children.Add(row);
        }
        _discovery.Margin = new Thickness(0, _short ? 8 : 17, 0, 0);
        _discovery.TextAlignment = TextAlignment.Center;
        center.Children.Add(_discovery);
        var next = UiTheme.CreatePillButton("选择模型", primary: true);
        next.MinWidth = 100;
        next.IsDefault = true;
        next.Click += (_, _) => SetStep(1);
        return Page(Scroller(center), Footer(Skip(), next));
    }

    private FrameworkElement BuildConnection()
    {
        var page = new DockPanel();
        var header = new StackPanel { Margin = new Thickness(0, 0, 0, _short ? 1 : 8) };
        header.Children.Add(Heading($"为「{_roleName}」选择模型", _short ? 16 : 19));
        var tabs = OptionControls.ChoiceBar(new[] { "本机 CLI", "API 平台", "自定义", "Ollama" },
            (int)_source, index => ShowSource((Source)index), out _);
        tabs.Margin = new Thickness(0, _short ? 6 : 13, 0, 0);
        header.Children.Add(tabs);
        DockPanel.SetDock(header, Dock.Top);
        page.Children.Add(header);

        _save.Click += async (_, _) => await SaveAsync();
        var previous = UiTheme.CreatePillButton("上一步", quiet: true);
        previous.Click += (_, _) => SetStep(0);
        var actions = new StackPanel { Orientation = Orientation.Horizontal };
        var skip = Skip();
        skip.Margin = new Thickness(0, 0, 8, 0);
        actions.Children.Add(skip);
        actions.Children.Add(_save);
        var footer = new StackPanel();
        footer.Children.Add(new Border { Height = 1, Background = UiTheme.LineBorder, Margin = new Thickness(0, 4, 0, 0) });
        footer.Children.Add(_notice);
        footer.Children.Add(_fillOthers);
        footer.Children.Add(Footer(previous, actions));
        DockPanel.SetDock(footer, Dock.Bottom);
        page.Children.Add(footer);
        page.Children.Add(_sourceScroll);

        var toolsHeader = new DockPanel { Margin = new Thickness(9, 0, 0, _short ? 2 : 7) };
        DockPanel.SetDock(_scanCli, Dock.Right);
        toolsHeader.Children.Add(_scanCli);
        _cliIntro.VerticalAlignment = VerticalAlignment.Center;
        toolsHeader.Children.Add(_cliIntro);
        _cliPage.Children.Add(toolsHeader);
        _cliPage.Children.Add(_cliRows);
        RenderTools();
        RenderOllama();
        ShowSource(_source);
        return page;
    }

    private FrameworkElement? _apiPanel;

    private void ShowSource(Source source)
    {
        _source = source;
        SetNotice("");
        _sourceScroll.Content = source switch
        {
            Source.Cli => _cliPage,
            Source.Api => _apiPanel ??= BuildApiPage(),
            Source.Custom => Fields(null).View,
            _ => _ollamaPage,
        };
        _sourceScroll.ScrollToTop();
        if (_sourceScroll.IsLoaded && UiMotion.Enabled)
            UiMotion.SlideFadeIn(_sourceScroll, fromY: 3, durationMs: 120);
        UpdateSaveButton();
    }

    private void UpdateSaveButton()
    {
        _save.IsEnabled = !_saving && (_source switch
        {
            Source.Cli => _cli != null && !_checkingTools,
            Source.Ollama => _models.SelectedItem is string && !_scanning,
            _ => true,
        });
    }

    private void RenderTools()
    {
        _cliRows.Children.Clear();
        _installation = null;
        _toolButtons.Clear();
        _cliIntro.Text = !_scanned ? "正在查找本机命令行工具…"
            : _installed.Count == 0 ? "未找到本机工具。点开安装说明，或换一种连接方式。"
            : "请先在工具内登录，首次对话时才能确认是否可用。";
        Panel rows = _cliRows;
        if (_twoColumns)
        {
            rows = new UniformGrid { Columns = 2 };
            _cliRows.Children.Add(rows);
        }
        foreach (var tool in Tools)
        {
            bool installed = _installed.Contains(tool.Id);
            bool selected = _cli == tool;
            bool open = !installed && _expanded == tool.Id;
            var row = UiTheme.RowButton(tool.Name);
            row.MinHeight = _short ? 39 : 45;
            row.Margin = new Thickness(_twoColumns ? 2 : 0, 2, _twoColumns ? 2 : 0, 2);
            row.Padding = new Thickness(_twoColumns ? 6 : 10, 4, _twoColumns ? 6 : 10, 4);
            row.Background = selected || open ? UiTheme.CardHover : _twoColumns ? UiTheme.CardSoft : Brushes.Transparent;
            var line = new DockPanel();
            var status = !_scanned ? "检测中" : selected
                ? installed ? "已选择" : "本机服务"
                : installed ? "已安装" : open ? "收起说明" : "安装说明";
            AutomationProperties.SetItemStatus(row, status);
            FrameworkElement indicator = installed || selected ? new Border
            {
                Width = 14, Height = 14, CornerRadius = new CornerRadius(7),
                BorderBrush = selected ? UiTheme.InkPrimary : UiTheme.InkMuted, BorderThickness = new Thickness(1),
                Child = selected ? new Border { Background = UiTheme.InkPrimary, CornerRadius = new CornerRadius(4), Margin = new Thickness(2) } : null,
            } : new TextBlock { Text = open ? "▾" : "›", Foreground = UiTheme.InkMuted, FontSize = 15, Width = 14, TextAlignment = TextAlignment.Center };
            indicator.VerticalAlignment = VerticalAlignment.Center;
            indicator.Margin = new Thickness(_twoColumns ? 5 : 10, 0, 0, 0);
            DockPanel.SetDock(indicator, Dock.Right);
            line.Children.Add(indicator);
            var state = Note(status);
            if (selected) state.Foreground = UiTheme.InkPrimary;
            state.VerticalAlignment = VerticalAlignment.Center;
            state.Margin = new Thickness(5, 0, 0, 0);
            DockPanel.SetDock(state, Dock.Right);
            line.Children.Add(state);
            var name = Note(tool.Name);
            name.Foreground = UiTheme.InkPrimary;
            name.VerticalAlignment = VerticalAlignment.Center;
            name.FontSize = _twoColumns ? 13 : 13.5;
            name.FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;
            line.Children.Add(name);
            row.Content = line;
            row.IsEnabled = _scanned;
            row.Click += (_, _) =>
            {
                if (installed)
                {
                    _cli = tool;
                    _expanded = null;
                }
                else
                {
                    _expanded = open ? null : tool.Id;
                    _cli = null;
                }
                SetNotice("");
                RenderTools();
                FocusTool(tool);
            };
            _toolButtons[tool] = row;
            rows.Children.Add(row);
            if (open) _cliRows.Children.Add(_installation = Installation(tool));
        }
        var selectedCli = _cli;
        if (selectedCli != null && _installed.Contains(selectedCli.Id))
        {
            var help = new WrapPanel { Margin = new Thickness(0, 3, 0, 0) };
            help.Children.Add(SiteButton("使用说明 ↗", selectedCli.Site));
            help.Children.Add(CopyCommand("复制登录命令", selectedCli.Login));
            _cliRows.Children.Add(help);
        }
        UpdateSaveButton();
    }

    private void FocusTool(Cli tool)
    {
        if (!_toolButtons.TryGetValue(tool, out var button)) return;
        button.Focus();
        if (_expanded == tool.Id)
            Dispatcher.InvokeAsync(() =>
            {
                if (_source == Source.Cli && _expanded == tool.Id && !_closed)
                    _installation?.BringIntoView();
            }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private FrameworkElement Installation(Cli tool)
    {
        var stack = new StackPanel { Margin = new Thickness(10, 0, 8, 7) };
        var hint = tool.Id switch
        {
            "acp" => "未找到 agy。安装登录后重新检测。自定义路径请设置 AGY_CLI 并重启小伴。",
            "deepseek_harness" => "未找到 dsh。安装后在终端登录，再点「重新检测」。已配置本机服务也可以直接选择。",
            _ => "未检测到命令行工具。请先安装并在终端登录，再点「重新检测」。",
        };
        stack.Children.Add(Note(hint));
        var actions = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        actions.Children.Add(SiteButton("官网 ↗", tool.Site));
        if (tool.Install.Length > 0) actions.Children.Add(CopyCommand("复制安装命令", tool.Install));
        actions.Children.Add(CopyCommand("复制登录命令", tool.Login));
        if (tool.Id == "deepseek_harness")
        {
            var service = UiTheme.CreatePillButton("选择本机服务", quiet: true);
            service.Click += (_, _) =>
            {
                _expanded = null;
                _cli = tool;
                RenderTools();
                FocusTool(tool);
                SetNotice("已选择本机服务，尚未检查服务状态。");
            };
            actions.Children.Add(service);
        }
        stack.Children.Add(actions);
        return stack;
    }

    private void RenderOllama()
    {
        _ollamaPage.Children.Clear();
        string? prior = _models.SelectedItem as string;
        _models.ItemsSource = _localModels;
        _ollamaPage.Margin = new Thickness(6, 8, 6, 0);
        if (_localModels is { Length: > 0 } models)
        {
            _ollamaPage.Children.Add(Note("选择本机 Ollama 列出的模型。首次发送消息时会加载该模型。"));
            _ollamaPage.Children.Add(StarryDialogChrome.Label("模型"));
            _models.SelectedItem = prior != null && models.Contains(prior) ? prior : models[0];
            _ollamaPage.Children.Add(_models);
        }
        else if (!_scanned || _scanning)
        {
            _ollamaPage.Children.Add(Note("正在获取本机 Ollama 模型列表…"));
        }
        else
        {
            var lead = Note(_localModels == null
                ? "未能连接本机 Ollama，请确认服务已在 11434 端口运行。"
                : "已连接本机 Ollama，还没有找到模型。");
            lead.Foreground = UiTheme.InkPrimary;
            _ollamaPage.Children.Add(lead);
            var info = Note("安装并启动 Ollama 后，在终端下载一个模型，再点「重新检测」。");
            info.Margin = new Thickness(0, 8, 0, 12);
            _ollamaPage.Children.Add(info);
            var actions = new WrapPanel();
            actions.Children.Add(SiteButton("下载 Ollama ↗", "https://ollama.com/download"));
            actions.Children.Add(CopyCommand("复制示例命令", "ollama run qwen2.5:7b"));
            _ollamaPage.Children.Add(actions);
        }
        _scanOllama.HorizontalAlignment = HorizontalAlignment.Left;
        _scanOllama.Margin = new Thickness(0, 16, 0, 0);
        _ollamaPage.Children.Add(_scanOllama);
    }

    private bool HasSavedKey(Api option) => _apiPresets.OfType<JsonObject>().Any(p =>
        p["id"]?.ToString() == option.Id && p["endpoint"]?.ToString().TrimEnd('/') == option.Endpoint &&
        p["key_configured"]?.GetValue<bool>() == true);

    private FrameworkElement ApiInputs(string title, FrameworkElement source, FrameworkElement model)
    {
        var row = new UniformGrid { Columns = _twoColumns ? 2 : 1 };
        var left = new StackPanel { Margin = new Thickness(0, 0, _twoColumns ? 5 : 0, 0) };
        left.Children.Add(StarryDialogChrome.Label(title));
        left.Children.Add(source);
        var right = new StackPanel { Margin = new Thickness(_twoColumns ? 5 : 0, 0, 0, 0) };
        right.Children.Add(StarryDialogChrome.Label("模型 ID"));
        right.Children.Add(model);
        row.Children.Add(left);
        row.Children.Add(right);
        return row;
    }

    private FrameworkElement BuildApiPage()
    {
        var page = new StackPanel { Margin = new Thickness(5, _short ? 0 : 4, 5, 0) };
        var providers = DropDown("API 平台");
        foreach (var platform in Platforms)
            providers.Items.Add(platform.Name + (HasSavedKey(platform) ? "  ·  已有密钥" : ""));
        var model = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch };
        var form = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch };
        providers.SelectionChanged += (_, _) =>
        {
            if (providers.SelectedIndex < 0) return;
            _api = Platforms[providers.SelectedIndex];
            SetNotice("");
            var fields = Fields(_api);
            model.Content = fields.Model;
            form.Content = fields.View;
        };
        providers.SelectedIndex = Array.IndexOf(Platforms, _api);
        page.Children.Add(ApiInputs("选择平台", providers, model));
        page.Children.Add(form);
        return page;
    }

    // Keep drafts in separate controls: switching platforms must never reuse another provider's key.
    private sealed record ApiFields(StackPanel View, TextBox Endpoint, TextBox Model, PasswordBox Key);

    private ApiFields Fields(Api? platform)
    {
        string id = platform?.Id ?? "custom";
        if (_forms.TryGetValue(id, out var existing)) return existing;
        var view = new StackPanel();
        var endpoint = UiTheme.CreateInput("https://api.example.com/v1");
        var model = UiTheme.CreateInput("填写模型 ID");
        model.MinHeight = endpoint.MinHeight = 33;
        var key = new PasswordBox
        {
            Background = Brushes.Transparent, Foreground = UiTheme.InkPrimary, CaretBrush = UiTheme.InkPrimary,
            FontSize = 13, BorderThickness = new Thickness(0), Padding = new Thickness(1, 0, 1, 0),
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetName(endpoint, "接口地址");
        AutomationProperties.SetName(model, "模型 ID");
        AutomationProperties.SetName(key, "API Key");
        if (platform == null)
        {
            view.Margin = new Thickness(5, 4, 5, 0);
            view.Children.Add(Note("使用兼容 OpenAI 的 HTTPS 接口。请确认地址属于你信任的服务。"));
            view.Children.Add(ApiInputs("接口地址（Base URL）", endpoint, model));
            endpoint.TextChanged += (_, _) => key.Clear();
        }
        else
        {
            endpoint.Text = platform.Endpoint;
            model.Text = platform.Model;
        }
        var label = new DockPanel();
        if (platform != null)
        {
            var link = SiteButton("获取 API Key ↗", platform.Site);
            link.Padding = new Thickness(4, 3, 4, 3);
            DockPanel.SetDock(link, Dock.Right);
            label.Children.Add(link);
        }
        bool saved = platform != null && HasSavedKey(platform);
        label.Children.Add(StarryDialogChrome.Label(saved ? "API Key（留空沿用已有密钥）" : "API Key"));
        if (!_short) label.Margin = new Thickness(0, 3, 0, 0);
        view.Children.Add(label);
        var frame = new Border
        {
            Background = UiTheme.InputBg, BorderBrush = UiTheme.LineBorder, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8), Padding = new Thickness(8, 6, 8, 6), Child = key,
        };
        key.GotKeyboardFocus += (_, _) => frame.BorderBrush = UiTheme.LineStrong;
        key.LostKeyboardFocus += (_, _) => frame.BorderBrush = UiTheme.LineBorder;
        view.Children.Add(frame);
        var tip = Note(saved ? "更换密钥会影响使用该接口的其他助手。" :
            "此接口的密钥保存在本机，使用同一接口的助手会共用它。");
        tip.Margin = new Thickness(0, _short ? 3 : 6, 0, 0);
        if (_short) tip.LineHeight = 16;
        view.Children.Add(tip);
        if (platform?.Id == "siliconflow")
        {
            var note = Note("「获取 API Key」链接含作者邀请码，也可以自行前往硅基流动官网。");
            if (_short) note.LineHeight = 16;
            else note.Margin = new Thickness(0, 4, 0, 0);
            view.Children.Add(note);
        }
        return _forms[id] = new ApiFields(view, endpoint, model, key);
    }

    private sealed record Connection(string Provider, string? Endpoint, string? Model, string Name,
        string Key = "", string? KeyEnv = null);

    private Connection? ReadSelection()
    {
        if (_source == Source.Cli)
        {
            if (_cli == null) return null;
            // Keep the CLI's selected model and thinking defaults when a choice is optional.
            return new Connection(_cli.Id, null, null, _cli.Name);
        }
        if (_source == Source.Ollama)
        {
            if (_models.SelectedItem is not string selected) return null;
            return new Connection("ollama", OllamaEndpoint, selected, "Ollama · " + selected);
        }

        var platform = _source == Source.Api ? _api : null;
        var fields = Fields(platform);
        string endpoint = fields.Endpoint.Text.Trim();
        string model = fields.Model.Text.Trim();
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var address) || address.Scheme != Uri.UriSchemeHttps ||
            address.UserInfo.Length != 0 || address.Fragment.Length != 0 || address.Query.Length != 0 ||
            address.Port == 0 || endpoint.Any(char.IsWhiteSpace))
        {
            SetNotice("请填写 HTTPS 基础地址，去掉用户名、密码和查询参数。", true);
            fields.Endpoint.Focus();
            return null;
        }
        if (model.Length == 0)
        {
            SetNotice("请填写模型 ID。", true);
            fields.Model.Focus();
            return null;
        }
        string key = fields.Key.Password.Trim();
        if (key.Length == 0 && (platform == null || !HasSavedKey(platform)))
        {
            SetNotice("请填写这个接口的 API Key。", true);
            fields.Key.Focus();
            return null;
        }
        return new Connection("openai", endpoint, model, $"{platform?.Name ?? "自定义接口"} · {model}",
            key, platform?.KeyEnv);
    }

    private async Task SaveAsync()
    {
        if (_saving || !_save.IsEnabled || ReadSelection() is not { } selected) return;
        _saving = true;
        _root.IsEnabled = false;
        _save.Content = "正在保存…";
        SetNotice("");
        try
        {
            var payload = new JsonObject
            {
                ["id"] = _roleId,
                ["create"] = false,
                ["apply_scope"] = _fillOthers.IsChecked == true ? "unconfigured" : "single",
                ["provider"] = selected.Provider,
                ["endpoint"] = selected.Endpoint,
                ["model"] = selected.Model,
                ["thinking"] = null,
                // Never carry a previous platform's credential environment variable into another endpoint.
                ["api_key_env"] = selected.KeyEnv,
                ["key"] = selected.Key,
            };
            var result = await _engine.PostAsync("/api/connections", payload);
            if (_closed) return;
            if (result["roles"] is not JsonArray roles ||
                !roles.OfType<JsonObject>().Any(role => role["id"]?.ToString() == _roleId &&
                    role["provider"]?.ToString() == selected.Provider))
            {
                SetNotice("没有收到保存结果，请打开设置核对。", true);
                return;
            }
            UpdatedRoles = roles;
            if (result["api_presets"] is JsonArray presets) _apiPresets = presets;
            int count = result["applied_roles"] is JsonArray applied ? applied.Count : 1;
            SavedNotice = count > 1 ? $"已为「{_roleName}」和另外 {count - 1} 位助手保存配置。"
                : $"已为「{_roleName}」保存配置。";
            ConnectedSummary = selected.Name;
            ConnectedSuccessfully = true;
            foreach (var form in _forms.Values) form.Key.Clear();
            _forms.Clear();
            _apiPanel = null;
            if (_source is Source.Api or Source.Custom) ShowSource(_source);
            MarkCompleted(_dataDir);
        }
        catch (Exception ex)
        {
            // Avoid reflecting arbitrary API errors or credentials into an onboarding status message.
            string issue = ex.Message switch
            {
                var text when text.Contains("当前任务") => "请等当前任务结束后再保存。",
                var text when text.Contains("API Key") => "密钥格式有误，请检查后再试。",
                var text when text.Contains("角色不存在") => "找不到这位助手，请返回工作台刷新。",
                _ => "未能确认保存结果，请检查工作台连接后重试。",
            };
            SetNotice(issue, true);
            return;
        }
        finally
        {
            _saving = false;
            _root.IsEnabled = true;
            _save.Content = "保存配置";
            UpdateSaveButton();
        }
        SetStep(2);
    }

    private FrameworkElement BuildReady()
    {
        var center = CenterPanel();
        if (!_short) center.Children.Add(new Border
        {
            Width = 44, Height = 44, CornerRadius = new CornerRadius(22), Background = UiTheme.CardSoft,
            HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 12),
            Child = UiTheme.CreateVectorIcon("check", UiTheme.InkPrimary, 20),
        });
        center.Children.Add(Heading(ConnectedSuccessfully ? "模型配置已保存" : "开始对话", _short ? 19 : 22));
        if (ConnectedSuccessfully) center.Children.Add(Caption(ConnectedSummary, _short ? 0 : 12));
        if (SavedNotice.Length > 0) center.Children.Add(Caption(SavedNotice, 0));
        center.Children.Add(Caption("首次发送消息并收到回复后，才能确认模型可用。", _short ? 8 : 16));
        var done = UiTheme.CreatePillButton("进入工作台", primary: true);
        done.Click += (_, _) => Close();
        var back = UiTheme.CreatePillButton("更改配置", quiet: true);
        back.Click += (_, _) => SetStep(1);
        if (_retryPending)
        {
            center.Children.Add(Caption("重新发送会把原消息和附件交给当前模型。如果任务已执行过部分操作，请先核对进度。", 12));
            var retry = UiTheme.CreatePillButton("重新发送原消息");
            retry.HorizontalAlignment = HorizontalAlignment.Center;
            retry.Click += (_, _) => { RetryRequested = true; Close(); };
            center.Children.Add(retry);
            done.Content = "返回对话";
        }
        else if (_roleId == "lead")
        {
            center.Children.Add(Caption("选一条示例发送，或直接进入工作台。", 6));
            foreach (var prompt in new[]
            {
                "用三句话介绍一下你能帮我做什么。",
                "今天事情很多，帮我列一个安排优先级的方法。",
                "帮我写一段简短的产品介绍，先问我三个问题。",
            })
            {
                var button = UiTheme.RowButton("发送示例消息，" + prompt);
                if (_short)
                {
                    button.MinHeight = 31;
                    button.Padding = new Thickness(10, 3, 10, 3);
                }
                var row = new DockPanel();
                var send = Note("发送 →");
                send.Margin = new Thickness(12, 0, 0, 0);
                send.VerticalAlignment = VerticalAlignment.Center;
                DockPanel.SetDock(send, Dock.Right);
                row.Children.Add(send);
                var text = Note(prompt);
                text.Foreground = UiTheme.InkPrimary;
                row.Children.Add(text);
                button.Content = row;
                button.Click += (_, _) => { StarterPromptToSend = prompt; Close(); };
                center.Children.Add(button);
            }
        }
        return Page(Scroller(center), Footer(back, done));
    }

    private void SetNotice(string text, bool error = false)
    {
        _notice.Foreground = error ? UiTheme.DangerText : UiTheme.InkSecondary;
        _notice.Text = text;
        _notice.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private Button CopyCommand(string label, string command)
    {
        var button = UiTheme.CreatePillButton(label, quiet: true);
        button.ToolTip = command;
        button.Click += (_, _) =>
        {
            try
            {
                Clipboard.SetText(command);
                SetNotice($"已复制 {command}");
            }
            catch { SetNotice("无法访问剪贴板，请稍后再试。", true); }
        };
        return button;
    }

    private Button SiteButton(string label, string address)
    {
        var button = UiTheme.CreatePillButton(label, quiet: true);
        button.ToolTip = address;
        button.Click += (_, _) =>
        {
            try { Process.Start(new ProcessStartInfo(address) { UseShellExecute = true }); }
            catch { SetNotice("无法启动浏览器，请检查默认浏览器设置。", true); }
        };
        return button;
    }

    private Button Skip()
    {
        var button = UiTheme.CreatePillButton("稍后设置", quiet: true);
        button.Foreground = UiTheme.InkSecondary;
        button.Click += (_, _) => { MarkCompleted(_dataDir); Close(); };
        return button;
    }

    private static ComboBox DropDown(string label)
    {
        var picker = new ComboBox { MinHeight = 33, Padding = new Thickness(9, 5, 9, 5) };
        AutomationProperties.SetName(picker, label);
        return picker;
    }

    private static StackPanel CenterPanel() => new()
    {
        MaxWidth = 460, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
    };

    private static TextBlock Note(string text) => new()
    {
        Text = text, FontSize = 12.5, Foreground = UiTheme.InkSecondary,
        TextWrapping = TextWrapping.Wrap, LineHeight = 19,
    };

    private static TextBlock Heading(string text, double size) => new()
    {
        Text = text, FontSize = size, FontWeight = FontWeights.SemiBold, Foreground = UiTheme.InkPrimary,
        TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center,
    };

    private static TextBlock Caption(string text, double space)
    {
        var label = Note(text);
        label.TextAlignment = TextAlignment.Center;
        label.Margin = new Thickness(0, 5, 0, space);
        return label;
    }

    private static ScrollViewer Scroller(FrameworkElement? content = null)
    {
        var scroll = new ScrollViewer
        {
            Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalContentAlignment = VerticalAlignment.Center,
            Padding = new Thickness(0, 0, 4, 0), Focusable = false,
        };
        UiMotion.AttachSmoothScroll(scroll);
        return scroll;
    }

    private static DockPanel Footer(FrameworkElement left, FrameworkElement right)
    {
        var bar = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 6, 0, 0) };
        DockPanel.SetDock(left, Dock.Left);
        DockPanel.SetDock(right, Dock.Right);
        bar.Children.Add(left);
        bar.Children.Add(right);
        return bar;
    }

    private static DockPanel Page(FrameworkElement body, FrameworkElement footer)
    {
        var page = new DockPanel();
        DockPanel.SetDock(footer, Dock.Bottom);
        page.Children.Add(footer);
        page.Children.Add(body);
        return page;
    }
}
