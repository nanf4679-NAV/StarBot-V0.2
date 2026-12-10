using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace AgyWorkbench;

/// <summary>
/// 首次启动与随时可唤起的新手引导向导（OOBE）：
/// 1) 一句话讲清 StarBot 是原生桌面 AI 工作台（不是插件、不是套壳网页）；
/// 2) 自动体检本机已安装的 CLI / Ollama / 已导入订阅；零 Key 新手提供国内直连/免费额度厂商一键直达获取与即填即测；
/// 3) 一键将可用模型同步给「总管」与全部团队成员，彻底避免新机首次发言报错「找不到 Antigravity CLI」。
/// </summary>
public sealed class OnboardingWizardDialog : Window
{
    public sealed record LocalEngineHit(string Id, string Title, string Subtitle, string Provider, string Endpoint, string Model);

    private sealed record BeginnerProviderOption(
        string Id,
        string Name,
        string Tag,
        string Desc,
        string Provider,
        string Endpoint,
        string DefaultModel,
        string KeyUrl,
        string KeyHint,
        string Group,
        string ReferralNote = "");

    private sealed record NativeAgentGuide(
        string Id,
        string Name,
        string Badge,
        string Desc,
        string Provider,
        string DefaultModel,
        string DownloadUrl,
        string InstallCmd,
        string LoginCmd);

    private static readonly NativeAgentGuide[] NativeAgentGuides =
    {
        new("deepseek_harness", "DeepSeek Harness", "国内最简零 Key · 领 2 元额度",
            "DeepSeek 官方开源代理：安装登录后即领 2 元体验额度，保留原厂账号直连 StarBot。",
            "deepseek_harness", "default", "https://github.com/deepseek-ai/deepseek-harness",
            "npm install -g @deepseek-ai/dsh", "npx @deepseek-ai/dsh web"),
        new("claude_code", "Claude Code", "Claude 订阅原厂最佳",
            "Anthropic 官方编码代理，直接复用本机 Claude Pro / Max 订阅，比按量 API 更省钱且满血。",
            "claude_code", "sonnet", "https://docs.anthropic.com/en/docs/claude-code/overview",
            "npm install -g @anthropic-ai/claude-code", "claude login"),
        new("codex", "OpenAI Codex", "ChatGPT 订阅主力",
            "OpenAI 官方 Codex CLI，复用本机 ChatGPT 订阅，深度代码工程与审查能力极强。",
            "codex", "", "https://github.com/openai/codex",
            "npm install -g @openai/codex", "codex login"),
        new("acp", "Antigravity", "Google 原厂 ACP",
            "内置深度集成 Antigravity ACP，保留原厂登录与流式思考体验。",
            "acp", "gemini-4-neon", "https://antigravity.google",
            "agy login", "agy login"),
    };

    private static readonly BeginnerProviderOption[] BeginnerProviders =
    {
        new("siliconflow", "硅基流动 SiliconFlow", "注册送免费额度", "国内直连无需代理，支持 DeepSeek / Qwen 等主流模型，适合作为免配额扩充主力。", "openai", "https://api.siliconflow.cn/v1", "deepseek-ai/DeepSeek-V3", "https://cloud.siliconflow.cn/i/DeG8SDq5", "sk-...", "cn", "提示：点击链接含作者邀请码，新用户注册双方均可获赠官方免费额度（完全自愿，也可自行前往官网注册）。"),
        new("zhipu", "智谱 AI", "GLM-4-Flash 免费", "国内直连，注册即可创建免费 API Key 立即开聊。", "openai", "https://open.bigmodel.cn/api/paas/v4", "glm-4-flash", "https://open.bigmodel.cn/usercenter/apikeys", "xxxx.xxxx", "cn"),
        new("bailian", "阿里云百炼", "新用户免费额度", "通义千问官方平台，国内直连稳定，也支持语音通话。", "openai", "https://dashscope.aliyuncs.com/compatible-mode/v1", "qwen-plus", "https://bailian.console.aliyun.com/?apiKey=1", "sk-...", "cn"),
        new("volcengine", "火山方舟 · 豆包", "国内直连", "字节跳动豆包官方平台，也可调用 DeepSeek 等模型。", "openai", "https://ark.cn-beijing.volces.com/api/v3", "doubao-1-5-pro-32k-250115", "https://console.volcengine.com/ark/region:ark+cn-beijing/apiKey", "填写方舟 Key", "cn"),
        new("deepseek", "DeepSeek 官方", "高性价比", "深度思考与日常对话俱佳，国内直连。", "openai", "https://api.deepseek.com/v1", "deepseek-chat", "https://platform.deepseek.com/api_keys", "sk-...", "cn"),
        new("moonshot", "月之暗面 · Kimi", "长文本强项", "国内直连，长文档阅读与写作表现稳健。", "openai", "https://api.moonshot.cn/v1", "kimi-k2-0905-preview", "https://platform.moonshot.cn/console/api-keys", "sk-...", "cn"),
        new("gemini_official", "Google Gemini", "免费层额度", "Google 官方接口，支持 Gemini 2.5 系列。", "openai", "https://generativelanguage.googleapis.com/v1beta/openai", "gemini-2.5-flash", "https://aistudio.google.com/apikey", "AIza...", "global"),
        new("openai_official", "OpenAI 官方", "GPT 系列", "OpenAI 官方接口，支持 GPT-4.1 / o3 等模型。", "openai", "https://api.openai.com/v1", "gpt-4.1-mini", "https://platform.openai.com/api-keys", "sk-proj-...", "global"),
        new("custom", "自定义兼容接口", "中转站 / 自建", "支持任意 OpenAI 兼容中转站或自建服务。", "openai", "", "gpt-4o-mini", "", "sk-...", "global"),
    };

    private readonly EngineClient _engine;
    private readonly JsonArray _apiPresets;
    private readonly string _dataDir;

    private int _step = 0; // 0 = Welcome, 1 = Connect Brain, 2 = Ready
    private string _activeConnectTab = "cn";
    private readonly Border[] _stepPills = new Border[3];
    private readonly TextBlock[] _stepLabels = new TextBlock[3];
    private readonly ContentControl _stageHost = new();
    private readonly List<LocalEngineHit> _detectedLocal = new();
    private bool _localScanDone;

    public bool ConnectedSuccessfully { get; private set; }
    public string ConnectedSummary { get; private set; } = "";
    public string? StarterPromptToSend { get; private set; }
    public JsonArray? UpdatedRoles { get; private set; }

    public OnboardingWizardDialog(EngineClient engine, JsonArray? apiPresets, string dataDir, int initialStep = 0)
    {
        _engine = engine;
        _apiPresets = apiPresets ?? new JsonArray();
        _dataDir = dataDir;
        _step = Math.Clamp(initialStep, 0, 2);

        var (_, body) = StarryDialogChrome.WrapWindow(this, "新手引导", 780, 668);

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // 顶部三步极简进度条
        var stepBar = new UniformGrid { Columns = 3, Margin = new Thickness(0, 0, 0, 16) };
        var stepNames = new[] { "1 · 认识星穹小伴", "2 · 接入 AI 大脑", "3 · 开始使用" };
        for (int i = 0; i < 3; i++)
        {
            int idx = i;
            var tb = new TextBlock
            {
                Text = stepNames[i],
                FontSize = 11.8,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var pill = new Border
            {
                CornerRadius = new CornerRadius(9),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(10, 6.5, 10, 6.5),
                Margin = new Thickness(i == 0 ? 0 : 4, 0, i == 2 ? 0 : 4, 0),
                Cursor = idx < 2 ? Cursors.Hand : Cursors.Arrow,
                Child = tb,
            };
            if (idx < 2)
            {
                pill.MouseLeftButtonUp += (_, _) => SetStep(idx);
            }
            _stepPills[i] = pill;
            _stepLabels[i] = tb;
            stepBar.Children.Add(pill);
        }
        Grid.SetRow(stepBar, 0);
        root.Children.Add(stepBar);

        Grid.SetRow(_stageHost, 1);
        root.Children.Add(_stageHost);
        body.Children.Add(root);

        SetStep(_step);
        Loaded += async (_, _) => await ScanLocalEnginesAsync();
    }

    public static string MarkerPath(string dataDir) => System.IO.Path.Combine(dataDir, "onboarding_v1.done");

    public static bool HasCompletedBefore(string dataDir)
    {
        try { return File.Exists(MarkerPath(dataDir)); }
        catch { return false; }
    }

    public static void MarkCompleted(string dataDir)
    {
        try
        {
            Directory.CreateDirectory(dataDir);
            File.WriteAllText(MarkerPath(dataDir), DateTime.Now.ToString("O"));
        }
        catch { }
    }

    /// <summary>快速检测本机是否存在可用的 CLI（Antigravity / Codex）或已配置 API 密钥，用于判断新机器是否需要自动弹出首次引导。</summary>
    public static bool IsCliInstalled(params string[] names)
    {
        string pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
        var dirs = pathEnv.Split(System.IO.Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries).ToList();
        string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string roamingApp = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        dirs.Add(System.IO.Path.Combine(localApp, "Programs", "Antigravity", "bin"));
        dirs.Add(System.IO.Path.Combine(localApp, "Programs", "antigravity", "bin"));
        dirs.Add(System.IO.Path.Combine(roamingApp, "npm"));

        var exts = new[] { ".exe", ".cmd", ".bat", "" };
        foreach (string dir in dirs)
        {
            if (string.IsNullOrWhiteSpace(dir)) continue;
            foreach (string name in names)
            {
                foreach (string ext in exts)
                {
                    try
                    {
                        string candidate = System.IO.Path.Combine(dir.Trim().Trim('"'), name + ext);
                        if (File.Exists(candidate)) return true;
                    }
                    catch { }
                }
            }
        }
        return false;
    }

    public static bool IsDshAvailable()
    {
        if (IsCliInstalled("dsh")) return true;
        try
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return File.Exists(System.IO.Path.Combine(home, ".dsh", "agent-token.txt"));
        }
        catch { return false; }
    }

    private async Task ScanLocalEnginesAsync()
    {
        var hits = await Task.Run(async () =>
        {
            var found = new List<LocalEngineHit>();

            if (IsDshAvailable())
            {
                found.Add(new LocalEngineHit("deepseek_harness", "DeepSeek Harness", "检测到本机 DSH，保留原厂账号（新账号含 2 元体验额度）", "deepseek_harness", "", "default"));
            }
            if (IsCliInstalled("claude"))
            {
                found.Add(new LocalEngineHit("claude_code", "Claude Code", "检测到本机 Claude Code，直接复用原厂 Claude 订阅", "claude_code", "", "sonnet"));
            }
            if (IsCliInstalled("codex"))
            {
                found.Add(new LocalEngineHit("codex", "Codex CLI", "已检测到本机 Codex，直接复用 ChatGPT 原厂订阅", "codex", "", ""));
            }
            if (IsCliInstalled("antigravity", "agy"))
            {
                found.Add(new LocalEngineHit("acp", "Antigravity CLI", "已检测到本机登录，无需填 Key", "acp", "", "gemini-4-neon"));
            }

            // 探测本机 Ollama 服务（免 Key 免费离线）
            try
            {
                using var http = new HttpClient { Timeout = TimeSpan.FromMilliseconds(750) };
                string json = await http.GetStringAsync("http://127.0.0.1:11434/api/tags");
                var root = JsonNode.Parse(json)?.AsObject();
                var models = root?["models"]?.AsArray();
                if (models != null && models.Count > 0)
                {
                    string firstModel = models[0]?["name"]?.GetValue<string>() ?? "qwen2.5:7b";
                    found.Add(new LocalEngineHit("ollama", $"本机 Ollama · {firstModel}", $"检测到 {models.Count} 个本地离线模型，完全免费无需 Key", "ollama", "http://127.0.0.1:11434", firstModel));
                }
            }
            catch { }

            return found;
        });

        _detectedLocal.Clear();
        _detectedLocal.AddRange(hits);
        _localScanDone = true;
        if (_step == 1)
        {
            SetStep(1);
        }
    }

    private void SetStep(int step)
    {
        _step = Math.Clamp(step, 0, 2);
        for (int i = 0; i < 3; i++)
        {
            bool active = i == _step;
            bool done = i < _step;
            _stepPills[i].Background = active ? UiTheme.BrushHex("#182136") : (done ? UiTheme.BrushHex("#10221C") : UiTheme.BrushHex("#10121A"));
            _stepPills[i].BorderBrush = active ? UiTheme.BrushHex("#3E588F") : (done ? UiTheme.BrushHex("#1F5A46") : UiTheme.LineBorder);
            _stepLabels[i].Foreground = active ? UiTheme.InkPrimary : (done ? UiTheme.BrushHex("#6EE7B7") : UiTheme.InkMuted);
            _stepLabels[i].FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
        }

        _stageHost.Content = _step switch
        {
            0 => BuildWelcomeStep(),
            1 => BuildConnectStep(),
            _ => BuildReadyStep(),
        };
    }

    private UIElement BuildWelcomeStep()
    {
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var center = new StackPanel { VerticalAlignment = VerticalAlignment.Center };

        // 主角总管头像 + 柔和光晕
        var avWrap = new Border
        {
            Width = 84,
            Height = 84,
            CornerRadius = new CornerRadius(24),
            Background = new RadialGradientBrush(Color.FromArgb(65, 56, 189, 248), Color.FromArgb(0, 56, 189, 248)),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 14),
            Child = new AvatarControl("lead", 68) { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        center.Children.Add(avWrap);

        center.Children.Add(new TextBlock
        {
            Text = "欢迎来到 StarBot",
            FontSize = 26,
            FontWeight = FontWeights.SemiBold,
            Foreground = UiTheme.InkPrimary,
            HorizontalAlignment = HorizontalAlignment.Center,
        });
        center.Children.Add(new TextBlock
        {
            Text = "不是浏览器插件，也不是网页 —— 这是装在你电脑上的原生个人 AI 工作台。",
            FontSize = 13.2,
            Foreground = UiTheme.InkSecondary,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(24, 8, 24, 24),
        });

        var cards = new UniformGrid { Columns = 3, Margin = new Thickness(0, 0, 0, 10) };
        var pillars = new[]
        {
            ("sparkles", "总管与专业团队", "平时直接找总管聊天，遇到复杂任务会自动派发多路子智能体并行处理。", "#7DD3FC"),
            ("cpu", "聚合任意 AI 大脑", "支持免费 API Key、国内主流大模型与本地 Ollama，一次配置全队复用。", "#A78BFA"),
            ("monitor", "语音与 Bot 的电脑", "点右上角即可和总管直接实时通话，也可以连接远程电脑 24 小时替你干活。", "#34D399"),
        };
        foreach (var (ico, title, desc, hex) in pillars)
        {
            var st = new StackPanel();
            var icoBox = new Border
            {
                Width = 30,
                Height = 30,
                CornerRadius = new CornerRadius(9),
                Background = UiTheme.BrushHex("#171C2A"),
                BorderBrush = UiTheme.BrushHex("#283047"),
                BorderThickness = new Thickness(1),
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 0, 0, 10),
                Child = UiTheme.CreateVectorIcon(ico, UiTheme.BrushHex(hex), 14.5),
            };
            st.Children.Add(icoBox);
            st.Children.Add(new TextBlock { Text = title, FontSize = 13.4, FontWeight = FontWeights.SemiBold, Foreground = UiTheme.InkPrimary, Margin = new Thickness(0, 0, 0, 5) });
            st.Children.Add(new TextBlock { Text = desc, FontSize = 11.6, Foreground = UiTheme.InkMuted, TextWrapping = TextWrapping.Wrap, LineHeight = 18 });

            cards.Children.Add(new Border
            {
                Background = UiTheme.BrushHex("#10131C"),
                BorderBrush = UiTheme.LineBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(13),
                Padding = new Thickness(14, 14, 14, 14),
                Margin = new Thickness(5),
                Child = st,
            });
        }
        center.Children.Add(cards);
        Grid.SetRow(center, 0);
        grid.Children.Add(center);

        // 底部操作栏
        var footer = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 12, 0, 0) };
        var skipBtn = UiTheme.CreatePillButton("稍后再说", quiet: true);
        skipBtn.Foreground = UiTheme.InkMuted;
        skipBtn.Click += (_, _) => { MarkCompleted(_dataDir); Close(); };
        DockPanel.SetDock(skipBtn, Dock.Left);
        footer.Children.Add(skipBtn);

        var nextBtn = UiTheme.CreatePillButton("下一步：接入 AI 大脑 →", primary: true);
        nextBtn.Padding = new Thickness(18, 8, 18, 8);
        nextBtn.FontSize = 12.8;
        nextBtn.Click += (_, _) => SetStep(1);
        DockPanel.SetDock(nextBtn, Dock.Right);
        footer.Children.Add(nextBtn);

        Grid.SetRow(footer, 1);
        grid.Children.Add(footer);
        return grid;
    }

    private UIElement BuildConnectStep()
    {
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(0, 0, 4, 0) };
        var stack = new StackPanel();

        stack.Children.Add(new TextBlock
        {
            Text = "接入你的第一个 AI 大脑",
            FontSize = 19,
            FontWeight = FontWeights.SemiBold,
            Foreground = UiTheme.InkPrimary,
        });
        stack.Children.Add(new TextBlock
        {
            Text = "没有 Key 也没关系 —— 选一家提供免费额度的国内平台 30 秒领一个，或者直接使用本机已安装的免费引擎。",
            FontSize = 12,
            Foreground = UiTheme.InkMuted,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 12),
        });

        var noticeText = new TextBlock
        {
            FontSize = 11.8,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 6, 0, 4),
            Visibility = Visibility.Collapsed,
        };

        // 1. 本机自动体检卡片（如发现 Ollama / Codex / Antigravity 直接一键使用！）
        if (_detectedLocal.Count > 0)
        {
            var localBox = new Border
            {
                Background = UiTheme.BrushHex("#0E1D19"),
                BorderBrush = UiTheme.BrushHex("#1E5745"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(12, 10, 12, 10),
                Margin = new Thickness(0, 0, 0, 12),
            };
            var lStack = new StackPanel();
            lStack.Children.Add(new TextBlock
            {
                Text = "检测到本机可用引擎 · 无需填 Key",
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = UiTheme.BrushHex("#6EE7B7"),
                Margin = new Thickness(0, 0, 0, 7),
            });
            foreach (var hit in _detectedLocal)
            {
                var cap = hit;
                var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
                var useBtn = UiTheme.CreatePillButton("直接使用 →", primary: true);
                useBtn.Padding = new Thickness(12, 4.5, 12, 4.5);
                useBtn.FontSize = 11.6;
                useBtn.Click += async (_, _) =>
                {
                    useBtn.IsEnabled = false;
                    useBtn.Content = "配置中…";
                    await ApplyConnectionAsync(cap.Provider, cap.Endpoint, cap.Model, "", cap.Title, "unconfigured", noticeText);
                    useBtn.IsEnabled = true;
                    useBtn.Content = "直接使用 →";
                };
                DockPanel.SetDock(useBtn, Dock.Right);
                row.Children.Add(useBtn);

                var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
                info.Children.Add(new TextBlock { Text = cap.Title, FontSize = 12.6, FontWeight = FontWeights.SemiBold, Foreground = UiTheme.InkPrimary });
                info.Children.Add(new TextBlock { Text = cap.Subtitle, FontSize = 11, Foreground = UiTheme.InkSecondary });
                row.Children.Add(info);
                lStack.Children.Add(row);
            }
            localBox.Child = lStack;
            stack.Children.Add(localBox);
        }
        else if (!_localScanDone)
        {
            stack.Children.Add(new TextBlock
            {
                Text = "正在检测本机是否安装 Ollama / Codex / Antigravity…",
                FontSize = 11.4,
                Foreground = UiTheme.InkMuted,
                Margin = new Thickness(0, 0, 0, 10),
            });
        }

        // 2. 分组切换（国内免费/直连 | 原厂编码引擎 | 国际与自定义 | 本机 Ollama）
        string activeTab = _activeConnectTab;
        BeginnerProviderOption selectedOpt = BeginnerProviders[0];

        var tabBar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
        var tabBtns = new Dictionary<string, Button>();
        var providerCardsHost = new UniformGrid { Columns = 3, Margin = new Thickness(0, 0, 0, 10) };
        var formCard = new Border
        {
            Background = UiTheme.BrushHex("#10131C"),
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(14, 12, 14, 12),
        };
        var ollamaCard = new Border
        {
            Background = UiTheme.BrushHex("#10131C"),
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(16, 14, 16, 14),
            Visibility = Visibility.Collapsed,
        };
        var nativeEnginesCard = new Border
        {
            Background = UiTheme.BrushHex("#10131C"),
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(14, 12, 14, 12),
            Visibility = Visibility.Collapsed,
        };
        var nativeStack = new StackPanel();
        nativeStack.Children.Add(new TextBlock
        {
            Text = "原厂编码引擎（保留各家原装订阅 · 最省钱也最满血）",
            FontSize = 13.6,
            FontWeight = FontWeights.SemiBold,
            Foreground = UiTheme.InkPrimary,
        });
        nativeStack.Children.Add(new TextBlock
        {
            Text = "国内新手最快路径：装 DeepSeek Harness 登录领 2 元试用 → 不够用再去「国内免费与直连」领硅基流动等免费额度 → 重度开发接 Claude Code / Codex 原厂订阅。",
            FontSize = 11.4,
            Foreground = UiTheme.InkSecondary,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 10),
        });
        foreach (var ag in NativeAgentGuides)
        {
            var capAg = ag;
            bool installed = _detectedLocal.Any(h => h.Id == ag.Id);
            var rowCard = new Border
            {
                Background = installed ? UiTheme.BrushHex("#0E1D19") : UiTheme.BrushHex("#0C0F17"),
                BorderBrush = installed ? UiTheme.BrushHex("#1E5745") : UiTheme.LineBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(11, 8, 11, 8),
                Margin = new Thickness(0, 0, 0, 7),
            };
            var rowDock = new DockPanel();
            var btnStack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            if (installed)
            {
                var bindBtn = UiTheme.CreatePillButton("直接接入 →", primary: true);
                bindBtn.Padding = new Thickness(10, 4, 10, 4);
                bindBtn.FontSize = 11.2;
                bindBtn.Margin = new Thickness(0, 0, 5, 0);
                bindBtn.Click += async (_, _) =>
                {
                    bindBtn.IsEnabled = false;
                    await ApplyConnectionAsync(capAg.Provider, "", capAg.DefaultModel, "", capAg.Name, "unconfigured", noticeText);
                    bindBtn.IsEnabled = true;
                };
                btnStack.Children.Add(bindBtn);
            }
            else
            {
                var copyCmdBtn = UiTheme.CreatePillButton("复制安装命令");
                copyCmdBtn.Padding = new Thickness(9, 4, 9, 4);
                copyCmdBtn.FontSize = 11;
                copyCmdBtn.Margin = new Thickness(0, 0, 5, 0);
                copyCmdBtn.Click += (_, _) =>
                {
                    try { Clipboard.SetText(capAg.InstallCmd); } catch { }
                    noticeText.Foreground = UiTheme.BrushHex("#6EE7B7");
                    noticeText.Text = $"已复制命令：{capAg.InstallCmd}（装完运行 `{capAg.LoginCmd}` 登录原厂账号后，点上方重新检测即可接入）";
                    noticeText.Visibility = Visibility.Visible;
                };
                btnStack.Children.Add(copyCmdBtn);
            }
            var dlBtn = UiTheme.CreatePillButton("官方下载 ↗", quiet: true);
            dlBtn.Padding = new Thickness(8, 4, 8, 4);
            dlBtn.FontSize = 11;
            dlBtn.Foreground = UiTheme.BrushHex("#93C5FD");
            dlBtn.Click += (_, _) => OpenUrlSafe(capAg.DownloadUrl);
            btnStack.Children.Add(dlBtn);
            DockPanel.SetDock(btnStack, Dock.Right);
            rowDock.Children.Add(btnStack);

            var infoCol = new StackPanel { Margin = new Thickness(0, 0, 10, 0) };
            var headLine = new StackPanel { Orientation = Orientation.Horizontal };
            headLine.Children.Add(new TextBlock { Text = ag.Name, FontSize = 12.6, FontWeight = FontWeights.SemiBold, Foreground = UiTheme.InkPrimary, Margin = new Thickness(0, 0, 6, 0) });
            headLine.Children.Add(UiTheme.CreateBadge(
                installed ? "✓ 已就绪" : ag.Badge,
                installed ? UiTheme.BrushHex("#102926") : UiTheme.BrushHex("#172036"),
                installed ? UiTheme.BrushHex("#6EE7B7") : UiTheme.BrushHex("#93C5FD")));
            infoCol.Children.Add(headLine);
            infoCol.Children.Add(new TextBlock { Text = ag.Desc, FontSize = 11, Foreground = UiTheme.InkMuted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) });
            rowDock.Children.Add(infoCol);
            rowCard.Child = rowDock;
            nativeStack.Children.Add(rowCard);
        }
        var rescanNativeBtn = UiTheme.CreatePillButton("重新检测本机引擎", quiet: true);
        rescanNativeBtn.HorizontalAlignment = HorizontalAlignment.Left;
        rescanNativeBtn.FontSize = 11.4;
        rescanNativeBtn.Click += async (_, _) =>
        {
            rescanNativeBtn.Content = "检测中…";
            await ScanLocalEnginesAsync();
            rescanNativeBtn.Content = "重新检测本机引擎";
        };
        nativeStack.Children.Add(rescanNativeBtn);
        nativeEnginesCard.Child = nativeStack;

        // 表单控件
        var formStack = new StackPanel();
        var formHead = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var getKeyBtn = UiTheme.CreatePillButton("去官网免费领取 Key ↗");
        getKeyBtn.Padding = new Thickness(10, 4, 10, 4);
        getKeyBtn.FontSize = 11.4;
        getKeyBtn.Foreground = UiTheme.BrushHex("#93C5FD");
        getKeyBtn.BorderBrush = UiTheme.BrushHex("#2C436E");
        getKeyBtn.Background = UiTheme.BrushHex("#131D32");
        DockPanel.SetDock(getKeyBtn, Dock.Right);
        formHead.Children.Add(getKeyBtn);

        var formTitle = new TextBlock { FontSize = 13.4, FontWeight = FontWeights.SemiBold, Foreground = UiTheme.InkPrimary, VerticalAlignment = VerticalAlignment.Center };
        formHead.Children.Add(formTitle);
        formStack.Children.Add(formHead);

        var epRow = new StackPanel { Margin = new Thickness(0, 0, 0, 8), Visibility = Visibility.Collapsed };
        epRow.Children.Add(StarryDialogChrome.Label("接口地址 Base URL"));
        var epInput = UiTheme.CreateInputBox("https://api.openai.com/v1");
        epRow.Children.Add(epInput);
        formStack.Children.Add(epRow);

        var inputGrid = new Grid { Margin = new Thickness(0, 0, 0, 4) };
        inputGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.45, GridUnitType.Star) });
        inputGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        inputGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });

        var keyCol = new StackPanel();
        keyCol.Children.Add(StarryDialogChrome.Label("API Key"));
        var keyBox = new PasswordBox
        {
            Background = UiTheme.InputBg,
            Foreground = UiTheme.InkPrimary,
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 6.5, 10, 6.5),
            FontSize = 12.2,
        };
        keyCol.Children.Add(keyBox);
        Grid.SetColumn(keyCol, 0);
        inputGrid.Children.Add(keyCol);

        var modelCol = new StackPanel();
        modelCol.Children.Add(StarryDialogChrome.Label("默认模型"));
        var modelInput = UiTheme.CreateInputBox("");
        modelCol.Children.Add(modelInput);
        Grid.SetColumn(modelCol, 2);
        inputGrid.Children.Add(modelCol);

        formStack.Children.Add(inputGrid);

        var savedKeyHint = new TextBlock
        {
            FontSize = 11.2,
            Foreground = UiTheme.BrushHex("#6EE7B7"),
            Margin = new Thickness(0, 4, 0, 0),
            Visibility = Visibility.Collapsed,
        };
        formStack.Children.Add(savedKeyHint);

        var referralHint = new TextBlock
        {
            FontSize = 11,
            Foreground = UiTheme.InkMuted,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 0),
            Visibility = Visibility.Collapsed,
        };
        formStack.Children.Add(referralHint);

        var fillUnconfiguredCheck = new CheckBox
        {
            Content = "同时分配给其余尚未配置模型的助手（随时可在「设置 → 助手管理」给每位助手单独换模型）",
            FontSize = 11.4,
            Foreground = UiTheme.InkSecondary,
            IsChecked = true,
            Margin = new Thickness(0, 8, 0, 0),
        };
        formStack.Children.Add(fillUnconfiguredCheck);
        formCard.Child = formStack;

        // 本机 Ollama 零 Key 卡片
        var olStack = new StackPanel();
        olStack.Children.Add(new TextBlock { Text = "零 Key 离线使用：安装本机 Ollama", FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = UiTheme.InkPrimary });
        olStack.Children.Add(new TextBlock
        {
            Text = "如果不想注册任何账号或 API Key，安装开源的 Ollama 即可把大模型装在自己电脑上免费运行，完全断网可用。",
            FontSize = 11.8,
            Foreground = UiTheme.InkSecondary,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 5, 0, 12),
        });
        var olSteps = new Border
        {
            Background = UiTheme.BrushHex("#0A0C12"),
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(12, 9, 12, 9),
            Margin = new Thickness(0, 0, 0, 12),
            Child = new TextBlock
            {
                Text = "1. 下载并安装 Ollama（Windows 一键安装包）\n2. 在命令行运行：ollama run qwen2.5:7b\n3. 点下方「重新检测本机 Ollama」，检测到即可直接开聊",
                FontSize = 11.8,
                Foreground = UiTheme.BrushHex("#CBD5E1"),
                LineHeight = 20,
            },
        };
        olStack.Children.Add(olSteps);
        var olBtns = new StackPanel { Orientation = Orientation.Horizontal };
        var dlOllamaBtn = UiTheme.CreatePillButton("前往下载 Ollama ↗", primary: true);
        dlOllamaBtn.Margin = new Thickness(0, 0, 8, 0);
        dlOllamaBtn.Click += (_, _) => OpenUrlSafe("https://ollama.com/download");
        var rescanBtn = UiTheme.CreatePillButton("重新检测本机 Ollama");
        rescanBtn.Click += async (_, _) =>
        {
            rescanBtn.Content = "检测中…";
            await ScanLocalEnginesAsync();
            rescanBtn.Content = "重新检测本机 Ollama";
            if (!_detectedLocal.Any(h => h.Id == "ollama"))
            {
                noticeText.Foreground = UiTheme.AmberText;
                noticeText.Text = "暂未检测到运行中的 Ollama（默认端口 11434）。安装并拉取模型后再点检测即可。";
                noticeText.Visibility = Visibility.Visible;
            }
        };
        olBtns.Children.Add(dlOllamaBtn);
        olBtns.Children.Add(rescanBtn);
        olStack.Children.Add(olBtns);
        ollamaCard.Child = olStack;

        bool IsPresetAlreadySaved(string presetId)
        {
            foreach (var p in _apiPresets.OfType<JsonObject>())
            {
                if (string.Equals(p["id"]?.GetValue<string>(), presetId, StringComparison.OrdinalIgnoreCase))
                    return p["key_configured"]?.GetValue<bool>() == true;
            }
            return false;
        }

        void RefreshFormForSelected()
        {
            formTitle.Text = selectedOpt.Name;
            epRow.Visibility = selectedOpt.Id == "custom" ? Visibility.Visible : Visibility.Collapsed;
            epInput.Text = selectedOpt.Endpoint;
            modelInput.Text = selectedOpt.DefaultModel;
            getKeyBtn.Visibility = string.IsNullOrEmpty(selectedOpt.KeyUrl) ? Visibility.Collapsed : Visibility.Visible;
            getKeyBtn.Content = string.IsNullOrEmpty(selectedOpt.ReferralNote) ? "去官网免费领取 Key ↗" : "领免费额度并获取 Key ↗";
            bool hasSaved = IsPresetAlreadySaved(selectedOpt.Id);
            savedKeyHint.Visibility = hasSaved ? Visibility.Visible : Visibility.Collapsed;
            savedKeyHint.Text = hasSaved ? "✓ 本机已保存该平台 API Key，留空将直接复用。" : "";
            referralHint.Visibility = string.IsNullOrEmpty(selectedOpt.ReferralNote) ? Visibility.Collapsed : Visibility.Visible;
            referralHint.Text = selectedOpt.ReferralNote;
        }

        getKeyBtn.Click += (_, _) =>
        {
            if (!string.IsNullOrEmpty(selectedOpt.KeyUrl)) OpenUrlSafe(selectedOpt.KeyUrl);
        };

        void RebuildProviderCards()
        {
            providerCardsHost.Children.Clear();
            var list = BeginnerProviders.Where(p => p.Group == activeTab).ToList();
            if (!list.Any(p => p.Id == selectedOpt.Id) && list.Count > 0)
            {
                selectedOpt = list[0];
            }

            foreach (var opt in list)
            {
                var cap = opt;
                bool active = selectedOpt.Id == opt.Id;
                bool hasKey = IsPresetAlreadySaved(opt.Id);

                var cStack = new StackPanel();
                var topRow = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
                var tagBadge = UiTheme.CreateBadge(
                    hasKey ? "✓ 已导入" : opt.Tag,
                    hasKey ? UiTheme.BrushHex("#102926") : UiTheme.BrushHex("#172036"),
                    hasKey ? UiTheme.BrushHex("#6EE7B7") : UiTheme.BrushHex("#93C5FD"));
                DockPanel.SetDock(tagBadge, Dock.Right);
                topRow.Children.Add(tagBadge);
                topRow.Children.Add(new TextBlock
                {
                    Text = opt.Name,
                    FontSize = 12.8,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = UiTheme.InkPrimary,
                    VerticalAlignment = VerticalAlignment.Center,
                });
                cStack.Children.Add(topRow);
                cStack.Children.Add(new TextBlock
                {
                    Text = opt.Desc,
                    FontSize = 11.1,
                    Foreground = UiTheme.InkMuted,
                    TextWrapping = TextWrapping.Wrap,
                });

                var card = new Border
                {
                    Background = active ? UiTheme.BrushHex("#162035") : UiTheme.BrushHex("#10131C"),
                    BorderBrush = active ? UiTheme.BrushHex("#4E6BB0") : UiTheme.LineBorder,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(11),
                    Padding = new Thickness(11, 9, 11, 9),
                    Margin = new Thickness(0, 0, 6, 6),
                    Cursor = Cursors.Hand,
                    Child = cStack,
                };
                card.MouseLeftButtonUp += (_, _) =>
                {
                    selectedOpt = cap;
                    RebuildProviderCards();
                    RefreshFormForSelected();
                };
                providerCardsHost.Children.Add(card);
            }
            RefreshFormForSelected();
        }

        void SwitchTab(string key)
        {
            activeTab = key;
            _activeConnectTab = key;
            foreach (var (k, b) in tabBtns)
            {
                bool on = k == key;
                b.Background = on ? UiTheme.BrushHex("#1E263B") : UiTheme.BrushHex("#11131B");
                b.BorderBrush = on ? UiTheme.BrushHex("#44588A") : UiTheme.LineBorder;
                b.Foreground = on ? UiTheme.InkPrimary : UiTheme.InkSecondary;
            }
            bool isOllama = key == "ollama";
            bool isNative = key == "native";
            bool isApi = !isOllama && !isNative;
            providerCardsHost.Visibility = isApi ? Visibility.Visible : Visibility.Collapsed;
            formCard.Visibility = isApi ? Visibility.Visible : Visibility.Collapsed;
            ollamaCard.Visibility = isOllama ? Visibility.Visible : Visibility.Collapsed;
            nativeEnginesCard.Visibility = isNative ? Visibility.Visible : Visibility.Collapsed;
            noticeText.Visibility = Visibility.Collapsed;
            if (isApi) RebuildProviderCards();
        }

        foreach (var (k, label) in new[] { ("cn", "国内免费与直连"), ("native", "原厂编码引擎（DSH / Claude / Codex）"), ("global", "国际与自定义 API"), ("ollama", "零 Key 本地离线") })
        {
            string cap = k;
            var btn = UiTheme.CreatePillButton(label);
            btn.Padding = new Thickness(11, 5.5, 11, 5.5);
            btn.FontSize = 11.8;
            btn.Margin = new Thickness(0, 0, 6, 0);
            btn.Click += (_, _) => SwitchTab(cap);
            tabBtns[k] = btn;
            tabBar.Children.Add(btn);
        }

        stack.Children.Add(tabBar);
        stack.Children.Add(providerCardsHost);
        stack.Children.Add(formCard);
        stack.Children.Add(nativeEnginesCard);
        stack.Children.Add(ollamaCard);
        stack.Children.Add(noticeText);

        SwitchTab(_activeConnectTab);

        scroll.Content = stack;
        Grid.SetRow(scroll, 0);
        grid.Children.Add(scroll);

        // 底部操作栏
        var footer = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 12, 0, 0) };
        var backBtn = UiTheme.CreatePillButton("← 上一步", quiet: true);
        backBtn.Foreground = UiTheme.InkSecondary;
        backBtn.Click += (_, _) => SetStep(0);
        DockPanel.SetDock(backBtn, Dock.Left);
        footer.Children.Add(backBtn);

        var rightBtns = new StackPanel { Orientation = Orientation.Horizontal };
        var skipLaterBtn = UiTheme.CreatePillButton("先随便看看", quiet: true);
        skipLaterBtn.Foreground = UiTheme.InkMuted;
        skipLaterBtn.Margin = new Thickness(0, 0, 8, 0);
        skipLaterBtn.Click += (_, _) => { MarkCompleted(_dataDir); Close(); };

        var applyBtn = UiTheme.CreatePillButton("保存并接入", primary: true);
        applyBtn.Padding = new Thickness(16, 7.5, 16, 7.5);
        applyBtn.FontSize = 12.6;
        applyBtn.Click += async (_, _) =>
        {
            if (activeTab == "native")
            {
                var firstNative = _detectedLocal.FirstOrDefault(h => h.Id is "deepseek_harness" or "claude_code" or "codex" or "acp");
                if (firstNative == null)
                {
                    noticeText.Foreground = UiTheme.AmberText;
                    noticeText.Text = "本机尚未检测到原厂编码引擎：推荐点击 DeepSeek Harness 的「复制安装命令」装好登录（送 2 元额度），或切回「国内免费与直连」领硅基流动免费额度。";
                    noticeText.Visibility = Visibility.Visible;
                    return;
                }
                applyBtn.IsEnabled = false;
                await ApplyConnectionAsync(firstNative.Provider, firstNative.Endpoint, firstNative.Model, "", firstNative.Title, fillUnconfiguredCheck.IsChecked == true ? "unconfigured" : "single", noticeText);
                applyBtn.IsEnabled = true;
                return;
            }
            if (activeTab == "ollama")
            {
                var olHit = _detectedLocal.FirstOrDefault(h => h.Id == "ollama");
                if (olHit == null)
                {
                    noticeText.Foreground = UiTheme.AmberText;
                    noticeText.Text = "请先安装并运行 Ollama，或切换到左侧「国内免费与直连」填入免费 API Key。";
                    noticeText.Visibility = Visibility.Visible;
                    return;
                }
                applyBtn.IsEnabled = false;
                await ApplyConnectionAsync(olHit.Provider, olHit.Endpoint, olHit.Model, "", olHit.Title, fillUnconfiguredCheck.IsChecked == true ? "unconfigured" : "single", noticeText);
                applyBtn.IsEnabled = true;
                return;
            }

            string ep = selectedOpt.Id == "custom" ? epInput.Text.Trim() : selectedOpt.Endpoint;
            string mdl = string.IsNullOrWhiteSpace(modelInput.Text) ? selectedOpt.DefaultModel : modelInput.Text.Trim();
            string key = keyBox.Password.Trim();
            bool hasSaved = IsPresetAlreadySaved(selectedOpt.Id);

            if (string.IsNullOrWhiteSpace(ep))
            {
                noticeText.Foreground = UiTheme.DangerText;
                noticeText.Text = "请填写兼容接口的 Base URL 地址（例如 https://api.deepseek.com/v1）。";
                noticeText.Visibility = Visibility.Visible;
                return;
            }
            if (string.IsNullOrEmpty(key) && !hasSaved)
            {
                noticeText.Foreground = UiTheme.AmberText;
                noticeText.Text = $"请粘贴你的 {selectedOpt.Name} API Key；如果还没有，点右上角「去官网免费领取 Key」30 秒即可免费创建。";
                noticeText.Visibility = Visibility.Visible;
                return;
            }

            applyBtn.IsEnabled = false;
            applyBtn.Content = "正在验证并配置…";
            string scope = fillUnconfiguredCheck.IsChecked == true ? "unconfigured" : "single";
            await ApplyConnectionAsync(selectedOpt.Provider, ep, mdl, key, $"{selectedOpt.Name} · {mdl}", scope, noticeText);
            applyBtn.IsEnabled = true;
            applyBtn.Content = "保存并接入";
        };
        rightBtns.Children.Add(skipLaterBtn);
        rightBtns.Children.Add(applyBtn);
        DockPanel.SetDock(rightBtns, Dock.Right);
        footer.Children.Add(rightBtns);

        Grid.SetRow(footer, 1);
        grid.Children.Add(footer);
        return grid;
    }

    private async Task ApplyConnectionAsync(string provider, string endpoint, string model, string key, string label, string applyScope, TextBlock notice)
    {
        try
        {
            notice.Foreground = UiTheme.InkSecondary;
            notice.Text = applyScope == "single"
                ? "正在保存配置并接入「总管」…"
                : "正在保存配置并分配给未配置的助手…";
            notice.Visibility = Visibility.Visible;

            var payload = new JsonObject
            {
                ["id"] = "lead",
                ["create"] = false,
                ["apply_scope"] = applyScope,
                ["provider"] = provider,
                ["endpoint"] = string.IsNullOrWhiteSpace(endpoint) ? null : endpoint,
                ["model"] = string.IsNullOrWhiteSpace(model) ? null : model,
                ["key"] = key,
            };
            var res = await _engine.PostAsync("/api/connections", payload);
            UpdatedRoles = res["roles"] as JsonArray;
            ConnectedSuccessfully = true;
            ConnectedSummary = label;
            MarkCompleted(_dataDir);
            SetStep(2);
        }
        catch (Exception ex)
        {
            notice.Foreground = UiTheme.DangerText;
            notice.Text = "配置失败：" + ex.Message;
            notice.Visibility = Visibility.Visible;
        }
    }

    private UIElement BuildReadyStep()
    {
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var center = new StackPanel { VerticalAlignment = VerticalAlignment.Center };

        var okBadge = new Border
        {
            Width = 64,
            Height = 64,
            CornerRadius = new CornerRadius(32),
            Background = UiTheme.BrushHex("#102921"),
            BorderBrush = UiTheme.BrushHex("#28785C"),
            BorderThickness = new Thickness(1.5),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 14),
            Child = new TextBlock { Text = "✓", FontSize = 30, FontWeight = FontWeights.Bold, Foreground = UiTheme.Emerald, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        center.Children.Add(okBadge);

        center.Children.Add(new TextBlock
        {
            Text = "AI 大脑已就绪",
            FontSize = 24,
            FontWeight = FontWeights.SemiBold,
            Foreground = UiTheme.InkPrimary,
            HorizontalAlignment = HorizontalAlignment.Center,
        });
        center.Children.Add(new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(ConnectedSummary)
                ? "已同步配置给总管和全部助手，现在可以直接开始对话。"
                : $"已接入：{ConnectedSummary}，并已自动应用给总管与全部团队成员。",
            FontSize = 12.6,
            Foreground = UiTheme.InkSecondary,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(24, 8, 24, 22),
        });

        center.Children.Add(new TextBlock
        {
            Text = "点下面任意一句话，立刻和总管开始第一次对话：",
            FontSize = 11.6,
            Foreground = UiTheme.InkMuted,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 10),
        });

        var starters = new[]
        {
            "你好，简单介绍一下你能帮我做什么？",
            "帮我把今天要做的事按轻重缓急排个计划。",
            "帮我写一段 100 字以内、专业自然的产品自我介绍。",
        };
        foreach (string s in starters)
        {
            string cap = s;
            var btn = new Border
            {
                Background = UiTheme.BrushHex("#10141F"),
                BorderBrush = UiTheme.LineBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(11),
                Padding = new Thickness(14, 10, 14, 10),
                Margin = new Thickness(48, 0, 48, 8),
                Cursor = Cursors.Hand,
                Child = new DockPanel
                {
                    Children =
                    {
                        new TextBlock { Text = "发送 →", FontSize = 11.5, Foreground = UiTheme.BrushHex("#93C5FD"), VerticalAlignment = VerticalAlignment.Center },
                    },
                },
            };
            var dp = (DockPanel)btn.Child;
            DockPanel.SetDock(dp.Children[0], Dock.Right);
            dp.Children.Add(new TextBlock { Text = cap, FontSize = 12.6, Foreground = UiTheme.InkPrimary, VerticalAlignment = VerticalAlignment.Center });
            btn.MouseEnter += (_, _) => btn.BorderBrush = UiTheme.BrushHex("#4E6BB0");
            btn.MouseLeave += (_, _) => btn.BorderBrush = UiTheme.LineBorder;
            btn.MouseLeftButtonUp += (_, _) =>
            {
                StarterPromptToSend = cap;
                Close();
            };
            center.Children.Add(btn);
        }

        Grid.SetRow(center, 0);
        grid.Children.Add(center);

        var footer = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 12, 0, 0) };
        var startBtn = UiTheme.CreatePillButton("进入工作台", primary: true);
        startBtn.Padding = new Thickness(20, 8, 20, 8);
        startBtn.Click += (_, _) => Close();
        DockPanel.SetDock(startBtn, Dock.Right);
        footer.Children.Add(startBtn);
        Grid.SetRow(footer, 1);
        grid.Children.Add(footer);
        return grid;
    }

    private static void OpenUrlSafe(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch { }
    }
}
