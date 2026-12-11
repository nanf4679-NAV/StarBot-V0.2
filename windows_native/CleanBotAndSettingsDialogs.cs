using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace AgyWorkbench;

/// <summary>
/// 极简化「新建 Bot」对话框：
/// 自动识别并复用已导入的订阅/API 与本机就绪引擎，用户只需填名称、选人设与模型即可 3 秒建好新 Bot，
/// 不再强迫填写英文 ID、接口地址与 API Key。
/// </summary>
public sealed class QuickCreateBotDialog : Window
{
    private sealed record ModelSourceOption(
        string Label,
        string SubscriptionName,
        string Provider,
        string? Endpoint,
        string DefaultModel,
        string? Thinking,
        List<string> Models,
        bool IsImportedSub);

    public JsonArray? UpdatedRoles { get; private set; }
    public string? CreatedRoleId { get; private set; }
    public bool OpenSubscriptionSettingsRequested { get; private set; }

    public QuickCreateBotDialog(
        EngineClient engine,
        JsonArray roles,
        JsonObject providers,
        JsonArray? apiPresets = null)
    {
        var (_, body) = StarryDialogChrome.WrapWindow(this, "新建 Bot", 548, 748);

        var sources = BuildAvailableSources(roles, providers, apiPresets);

        // 1. 顶部订阅复用状态提示条（极简中性灰条 + 6px 翡翠圆点，告别整片绿框）
        var readyHintBanner = new Border
        {
            Background = UiTheme.CardSoft,
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12, 8, 12, 8),
            Margin = new Thickness(0, 0, 0, 12),
        };
        var readyHintDock = new DockPanel();
        var manageSubLink = UiTheme.CreatePillButton("管理订阅 →", quiet: true);
        manageSubLink.FontSize = 11.4;
        manageSubLink.Foreground = UiTheme.InkSecondary;
        manageSubLink.Padding = new Thickness(8, 2, 8, 2);
        manageSubLink.Click += (_, _) =>
        {
            OpenSubscriptionSettingsRequested = true;
            Close();
        };
        DockPanel.SetDock(manageSubLink, Dock.Right);
        var readyHintDot = new System.Windows.Shapes.Ellipse
        {
            Width = 6.5,
            Height = 6.5,
            Fill = UiTheme.Emerald,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 7, 0),
        };
        DockPanel.SetDock(readyHintDot, Dock.Left);
        var readyHintText = new TextBlock
        {
            FontSize = 12,
            Foreground = UiTheme.InkSecondary,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
        };
        readyHintDock.Children.Add(manageSubLink);
        readyHintDock.Children.Add(readyHintDot);
        readyHintDock.Children.Add(readyHintText);
        readyHintBanner.Child = readyHintDock;
        body.Children.Add(readyHintBanner);

        // 2. 实时预览卡通形象 + Bot 名称
        string selectedAvatarKey = AvatarControl.PickerPresets[0].AvatarKey;
        string selectedColorHex = "";
        var previewHost = new Border
        {
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 12, 0),
            Child = new AvatarControl(selectedAvatarKey, 56, previewColorHex: selectedColorHex),
        };

        var topRow = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        DockPanel.SetDock(previewHost, Dock.Left);
        topRow.Children.Add(previewHost);

        var nameStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        nameStack.Children.Add(StarryDialogChrome.Label("Bot 名称"));
        var nameInput = UiTheme.CreateInputBox();
        nameInput.Text = "";
        nameStack.Children.Add(nameInput);
        topRow.Children.Add(nameStack);
        body.Children.Add(topRow);

        // 2b. 可视化雕塑小伴形象 + 专属陶瓷色选择器（实时跟随鼠标转眼睛）
        body.Children.Add(StarryDialogChrome.Label("选择雕塑形象与专属配色（60fps 跟随鼠标转眼睛）"));
        var avatarGrid = new UniformGrid { Columns = 6, Margin = new Thickness(0, 2, 0, 6) };
        var avatarTiles = new Dictionary<string, (Border Tile, Border AvHost)>(StringComparer.Ordinal);
        var colorRings = new List<(string Token, Border Ring)>();
        var customHexInput = UiTheme.CreateInputBox();
        customHexInput.Width = 96;
        customHexInput.Padding = new Thickness(7, 3.5, 7, 3.5);
        customHexInput.FontSize = 11.2;
        customHexInput.ToolTip = "可输入任意 #HEX 十六进制色值，例如 #FF6B8B";
        bool syncingColorText = false;

        void RefreshAvatarSelection()
        {
            previewHost.Child = new AvatarControl(selectedAvatarKey, 56, previewColorHex: selectedColorHex);
            foreach (var kv in avatarTiles)
            {
                bool active = kv.Key == selectedAvatarKey;
                kv.Value.Tile.Background = active ? UiTheme.CardHover : UiTheme.CardSoft;
                kv.Value.Tile.BorderBrush = active ? UiTheme.InkPrimary : UiTheme.LineBorder;
                kv.Value.AvHost.Child = new AvatarControl(kv.Key, 40, previewColorHex: selectedColorHex)
                {
                    HorizontalAlignment = HorizontalAlignment.Center,
                };
            }
            foreach (var (tok, ring) in colorRings)
            {
                bool active = string.Equals(tok, selectedColorHex, StringComparison.OrdinalIgnoreCase);
                ring.BorderBrush = active ? UiTheme.InkPrimary : Brushes.Transparent;
                ring.BorderThickness = new Thickness(active ? 1.8 : 1.0);
            }
            if (!syncingColorText)
            {
                syncingColorText = true;
                customHexInput.Text = selectedColorHex.StartsWith("#") ? selectedColorHex.ToUpperInvariant() : "";
                syncingColorText = false;
            }
        }

        void SelectAvatar(string key)
        {
            selectedAvatarKey = key;
            RefreshAvatarSelection();
        }

        foreach (var preset in AvatarControl.PickerPresets)
        {
            string capKey = preset.AvatarKey;
            var tile = new Border
            {
                CornerRadius = new CornerRadius(10),
                BorderThickness = new Thickness(1.3),
                Padding = new Thickness(0, 5, 0, 4),
                Margin = new Thickness(0, 0, 6, 5),
                Cursor = Cursors.Hand,
                ToolTip = preset.Label,
            };
            var tileStack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
            var avHost = new Border { Width = 40, Height = 40, HorizontalAlignment = HorizontalAlignment.Center };
            tileStack.Children.Add(avHost);
            tileStack.Children.Add(new TextBlock
            {
                Text = preset.Label,
                FontSize = 10.2,
                Foreground = UiTheme.InkSecondary,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 4, 0, 0),
            });
            tile.Child = tileStack;
            tile.MouseLeftButtonUp += (_, _) => SelectAvatar(capKey);
            avatarTiles[capKey] = (tile, avHost);
            avatarGrid.Children.Add(tile);
        }
        body.Children.Add(avatarGrid);

        // 2c. 专属陶瓷色圆点条 + 自定义 HEX 输入
        var colorRow = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        DockPanel.SetDock(customHexInput, Dock.Right);
        colorRow.Children.Add(customHexInput);
        var swatchPanel = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        foreach (var sw in AvatarAppearanceStore.ColorSwatches.Take(12))
        {
            string capVal = sw.Value;
            var ring = new Border
            {
                Width = 24,
                Height = 24,
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(2.2),
                Margin = new Thickness(0, 0, 4, 2),
                Cursor = Cursors.Hand,
                ToolTip = string.IsNullOrEmpty(capVal) ? "默认多彩陶瓷色" : $"{sw.Name}（{capVal}）",
            };
            Brush dotBg;
            if (string.IsNullOrEmpty(capVal))
            {
                var lg = new LinearGradientBrush(
                    (Color)ColorConverter.ConvertFromString("#4888D8"),
                    (Color)ColorConverter.ConvertFromString("#E05B81"),
                    45);
                lg.Freeze();
                dotBg = lg;
            }
            else if (capVal == "mono")
            {
                dotBg = UiTheme.InkPrimary;
            }
            else
            {
                dotBg = UiTheme.BrushHex(sw.PreviewHex);
            }
            ring.Child = new Border
            {
                CornerRadius = new CornerRadius(10),
                Background = dotBg,
                BorderBrush = UiTheme.LineBorder,
                BorderThickness = new Thickness(0.7),
            };
            ring.MouseLeftButtonUp += (_, _) =>
            {
                selectedColorHex = capVal;
                RefreshAvatarSelection();
            };
            colorRings.Add((capVal, ring));
            swatchPanel.Children.Add(ring);
        }
        colorRow.Children.Add(swatchPanel);
        body.Children.Add(colorRow);

        customHexInput.TextChanged += (_, _) =>
        {
            if (syncingColorText) return;
            string t = customHexInput.Text.Trim();
            if (string.IsNullOrEmpty(t))
            {
                selectedColorHex = "";
                syncingColorText = true;
                RefreshAvatarSelection();
                syncingColorText = false;
                return;
            }
            if (AvatarAppearanceStore.TryParseHexColor(t, out var col))
            {
                selectedColorHex = $"#{col.R:X2}{col.G:X2}{col.B:X2}";
                syncingColorText = true;
                RefreshAvatarSelection();
                syncingColorText = false;
            }
        };

        RefreshAvatarSelection();

        // 3. 快捷人设模板胶囊（一键填入简介与提示词）
        body.Children.Add(StarryDialogChrome.Label("快捷定位模板（点选即可，也可自由修改）"));
        var tplWrap = new WrapPanel { Margin = new Thickness(0, 2, 0, 8) };
        var descInput = UiTheme.CreateInputBox();
        var sysInput = UiTheme.CreateInputBox(multiline: true);
        sysInput.Height = 62;

        var templates = new (string Label, string DefName, string Avatar, string Desc, string Sys)[]
        {
            ("💬 日常聊天", "聊天搭子", "🐰", "自然轻松的日常对话与百科解答助手", "你是用户的私人聊天搭子。说话自然真诚、有温度、不机械不端着，默认使用简体中文清晰回答。"),
            ("💻 代码开发", "代码专家", "🦁", "负责代码编写、排查 Bug 与架构设计", "你是资深全栈软件工程师，擅长用最小改动解决复杂问题，代码清晰健壮，默认使用简体中文解释。"),
            ("🔍 深度调研", "调研助手", "🦉", "搜集资料、对比方案并输出结构化结论", "你是专业的行业与技术调研员，善于拆解问题、核实信息并输出结论先行的简体中文简报。"),
            ("✍️ 写作润色", "文字编辑", "🐱", "文案撰写、内容润色、摘要提炼与翻译", "你是资深中文内容编辑，文风克制高级、逻辑清晰，帮用户把想法打磨成高质量成稿。"),
            ("🌐 效率管家", "效率管家", "🐨", "规划日程、整理待办与推进执行计划", "你是高效的个人助理，擅长将模糊目标拆解为清晰的行动清单与优先级，使用简体中文沟通。"),
        };
        foreach (var tpl in templates)
        {
            var t = tpl;
            var chip = UiTheme.CreatePillButton(t.Label, quiet: true);
            chip.FontSize = 11.4;
            chip.Padding = new Thickness(10, 4, 10, 4);
            chip.Margin = new Thickness(0, 0, 6, 6);
            chip.Background = UiTheme.CardSoft;
            chip.BorderBrush = UiTheme.LineBorder;
            chip.Click += (_, _) =>
            {
                if (string.IsNullOrWhiteSpace(nameInput.Text)) nameInput.Text = t.DefName;
                descInput.Text = t.Desc;
                sysInput.Text = t.Sys;
                SelectAvatar(t.Avatar);
            };
            tplWrap.Children.Add(chip);
        }
        body.Children.Add(tplWrap);

        // 4. 简介与系统人设
        body.Children.Add(StarryDialogChrome.Label("一句话简介（可留空，自动生成）"));
        descInput.Margin = new Thickness(0, 0, 0, 8);
        body.Children.Add(descInput);

        body.Children.Add(StarryDialogChrome.Label("系统人设提示词（告诉这个 Bot 怎么干活）"));
        sysInput.Text = "你是用户的专属 AI 助手，回答清晰可靠、直接给结论，默认使用简体中文。";
        sysInput.Margin = new Thickness(0, 0, 0, 12);
        body.Children.Add(sysInput);

        // 5. 模型选择（仅选已导入订阅与具体型号，彻底告别重填 API Key / 地址）
        var modelCard = new Border
        {
            Background = UiTheme.CardWhite,
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(12, 10, 12, 10),
            Margin = new Thickness(0, 0, 0, 8),
        };
        var modelGrid = new Grid();
        modelGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.15, GridUnitType.Star) });
        modelGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        modelGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var srcStack = new StackPanel();
        srcStack.Children.Add(StarryDialogChrome.Label("使用已导入订阅 / 引擎"));
        var sourceCombo = new ComboBox { Padding = new Thickness(8, 5, 8, 5) };
        foreach (var s in sources)
        {
            sourceCombo.Items.Add(new ComboBoxItem { Content = s.Label, Tag = s });
        }
        srcStack.Children.Add(sourceCombo);
        Grid.SetColumn(srcStack, 0);

        var mdlStack = new StackPanel();
        mdlStack.Children.Add(StarryDialogChrome.Label("模型型号"));
        var modelCombo = new ComboBox { Padding = new Thickness(8, 5, 8, 5), IsEditable = false };
        mdlStack.Children.Add(modelCombo);
        Grid.SetColumn(mdlStack, 2);

        modelGrid.Children.Add(srcStack);
        modelGrid.Children.Add(mdlStack);
        modelCard.Child = modelGrid;
        body.Children.Add(modelCard);

        void SyncSelectedSource()
        {
            if (sourceCombo.SelectedItem is not ComboBoxItem { Tag: ModelSourceOption opt }) return;
            modelCombo.Items.Clear();
            var seenModels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrWhiteSpace(opt.DefaultModel) && seenModels.Add(opt.DefaultModel))
            {
                modelCombo.Items.Add(new ComboBoxItem { Content = opt.DefaultModel, Tag = opt.DefaultModel });
            }
            foreach (string m in opt.Models)
            {
                if (!string.IsNullOrWhiteSpace(m) && seenModels.Add(m))
                {
                    modelCombo.Items.Add(new ComboBoxItem { Content = m, Tag = m });
                }
            }
            if (modelCombo.Items.Count > 0)
            {
                modelCombo.SelectedIndex = 0;
            }
            if (opt.IsImportedSub)
            {
                readyHintDot.Fill = UiTheme.Emerald;
                readyHintText.Foreground = UiTheme.InkPrimary;
                readyHintText.Text = $"已复用「{opt.SubscriptionName}」，无需再填 API Key";
            }
            else
            {
                readyHintDot.Fill = UiTheme.InkMuted;
                readyHintText.Foreground = UiTheme.InkSecondary;
                readyHintText.Text = $"当前使用「{opt.SubscriptionName}」，如需换其他订阅可点右侧管理";
            }
        }

        sourceCombo.SelectionChanged += (_, _) => SyncSelectedSource();
        if (sourceCombo.Items.Count > 0) sourceCombo.SelectedIndex = 0;

        var notice = new TextBlock
        {
            Foreground = UiTheme.DangerText,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed,
            Margin = new Thickness(0, 4, 0, 0),
        };
        body.Children.Add(notice);

        var footer = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 12, 0, 0) };
        var cancelBtn = UiTheme.CreatePillButton("取消", quiet: true);
        cancelBtn.Click += (_, _) => Close();
        DockPanel.SetDock(cancelBtn, Dock.Left);

        var createBtn = UiTheme.CreatePillButton("立即创建 Bot", primary: true);
        createBtn.Click += async (_, _) =>
        {
            string botName = nameInput.Text.Trim();
            if (string.IsNullOrEmpty(botName))
            {
                notice.Text = "请先给新 Bot 起个名字（比如「聊天搭子」或「调研助手」）。";
                notice.Visibility = Visibility.Visible;
                nameInput.Focus();
                return;
            }
            if (botName.Length > 28) botName = botName[..28];
            string desc = descInput.Text.Trim();
            if (string.IsNullOrEmpty(desc)) desc = $"{botName} · 专属 AI 助手";
            string sys = sysInput.Text.Trim();
            if (string.IsNullOrEmpty(sys)) sys = $"你是{botName}，用户的专属 AI 助手。使用简体中文清晰回答。";

            var opt = (sourceCombo.SelectedItem as ComboBoxItem)?.Tag as ModelSourceOption ?? sources[0];
            string chosenModel = ((modelCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "").Trim();
            if (string.IsNullOrEmpty(chosenModel)) chosenModel = opt.DefaultModel;

            // 自动生成符合 [a-z][a-z0-9_-]{0,23} 规则且不冲突的内部 ID，无需用户操心英文 ID
            var existingIds = new HashSet<string>(
                roles.OfType<JsonObject>().Select(r => r["id"]?.GetValue<string>() ?? ""),
                StringComparer.OrdinalIgnoreCase);
            string autoId = "bot_" + Guid.NewGuid().ToString("N")[..8];
            while (existingIds.Contains(autoId))
            {
                autoId = "bot_" + Guid.NewGuid().ToString("N")[..8];
            }

            string? epVal = string.IsNullOrWhiteSpace(opt.Endpoint) ? null : opt.Endpoint.Trim();
            if (opt.Provider is "grok" or "opencode") epVal = null;

            string? avatarVal = selectedAvatarKey;

            createBtn.IsEnabled = false;
            try
            {
                var payload = new JsonObject
                {
                    ["id"] = autoId,
                    ["create"] = true,
                    ["name"] = botName,
                    ["description"] = desc,
                    ["provider"] = opt.Provider,
                    ["model"] = string.IsNullOrWhiteSpace(chosenModel) ? null : chosenModel,
                    ["thinking"] = string.IsNullOrWhiteSpace(opt.Thinking) ? null : opt.Thinking,
                    ["endpoint"] = epVal,
                    ["system"] = sys,
                    ["avatar"] = avatarVal,
                    ["key"] = "",
                };
                var res = await engine.PostAsync("/api/connections", payload);
                if (!string.IsNullOrWhiteSpace(selectedColorHex))
                {
                    AvatarAppearanceStore.SetRoleAppearance(autoId, selectedColorHex, null);
                }
                UpdatedRoles = res["roles"] as JsonArray;
                CreatedRoleId = autoId;
                Close();
            }
            catch (Exception ex)
            {
                notice.Text = ex.Message;
                notice.Visibility = Visibility.Visible;
            }
            finally
            {
                createBtn.IsEnabled = true;
            }
        };
        DockPanel.SetDock(createBtn, Dock.Right);
        footer.Children.Add(cancelBtn);
        footer.Children.Add(createBtn);
        body.Children.Add(footer);

        Loaded += (_, _) => nameInput.Focus();
    }

    private static List<ModelSourceOption> BuildAvailableSources(JsonArray roles, JsonObject providers, JsonArray? apiPresets)
    {
        var list = new List<ModelSourceOption>();
        var seenKey = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void TryAdd(ModelSourceOption opt)
        {
            string k = $"{opt.Provider}|{opt.Endpoint ?? ""}|{opt.SubscriptionName}";
            if (seenKey.Add(k)) list.Add(opt);
        }

        // 1. 优先收录后端检测到 key_configured=true 的已导入官方订阅 / API
        if (apiPresets != null)
        {
            foreach (var p in apiPresets.OfType<JsonObject>())
            {
                if (p["key_configured"]?.GetValue<bool>() != true) continue;
                string prov = p["provider"]?.GetValue<string>() ?? "openai";
                string pname = p["name"]?.GetValue<string>() ?? prov;
                string ep = p["endpoint"]?.GetValue<string>() ?? "";
                string defM = p["default_model"]?.GetValue<string>() ?? "";
                var mdls = (p["models"]?.AsArray() ?? new JsonArray())
                    .Select(x => x?.GetValue<string>() ?? "")
                    .Where(x => !string.IsNullOrEmpty(x))
                    .ToList();
                TryAdd(new ModelSourceOption($"✓ {pname}（已导入）", pname, prov, ep, defM, null, mdls, true));
            }
        }

        // 2. 自动收录现有角色已配置好的模型来源（例如用户已经给总管/成员绑好的订阅或本机 Antigravity / Codex）
        foreach (var r in roles.OfType<JsonObject>())
        {
            string prov = r["provider"]?.GetValue<string>() ?? "";
            if (string.IsNullOrEmpty(prov) || prov == "demo") continue;
            bool keyOk = r["key_configured"]?.GetValue<bool>() == true;
            bool isLocalReady = prov is "acp" or "codex" or "claude_code" or "deepseek_harness" or "opencode_serve" or "ollama" or "lmstudio" or "llamacpp";
            if (!keyOk && !isLocalReady) continue;

            string ep = r["endpoint"]?.GetValue<string>() ?? "";
            string mdl = r["model"]?.GetValue<string>() ?? "";
            string? think = r["thinking"]?.GetValue<string>();
            string provLabel = providers[prov]?["name"]?.GetValue<string>() ?? prov;
            var presetMatch = apiPresets?.OfType<JsonObject>().FirstOrDefault(p =>
                p["id"]?.GetValue<string>() == r["preset_id"]?.GetValue<string>());
            if (presetMatch != null)
            {
                provLabel = presetMatch["name"]?.GetValue<string>() ?? provLabel;
            }
            var mdls = presetMatch != null
                ? (presetMatch["models"]?.AsArray() ?? new JsonArray())
                    .Select(x => x?.GetValue<string>() ?? "")
                    .Where(x => !string.IsNullOrEmpty(x))
                    .ToList()
                : new List<string>();
            if (!string.IsNullOrWhiteSpace(mdl) && !mdls.Contains(mdl)) mdls.Insert(0, mdl);
            string badge = keyOk ? $"✓ {provLabel}（已导入）" : $"💻 {provLabel}（本机就绪）";
            TryAdd(new ModelSourceOption(badge, provLabel, prov, ep, mdl, think, mdls, keyOk));
        }

        // 3. 兜底本机默认选项（保证即使全新安装也能立刻建 Bot）
        if (list.Count == 0)
        {
            TryAdd(new ModelSourceOption(
                "💻 DeepSeek Harness（原厂账号 · 登录领 2 元额度）",
                "DeepSeek Harness",
                "deepseek_harness",
                null,
                "default",
                null,
                new List<string> { "default", "deepseek-chat", "deepseek-reasoner" },
                false));
            TryAdd(new ModelSourceOption(
                "💻 Claude Code（Claude 原厂订阅）",
                "Claude Code",
                "claude_code",
                null,
                "sonnet",
                "high",
                new List<string> { "sonnet", "opus", "haiku" },
                false));
            TryAdd(new ModelSourceOption(
                "💻 Codex CLI（ChatGPT 原厂订阅）",
                "Codex CLI",
                "codex",
                null,
                "gpt-6.2-sol",
                null,
                new List<string> { "gpt-6.2-sol", "gpt-6.2-astra" },
                false));
            TryAdd(new ModelSourceOption(
                "💻 Antigravity CLI（本机登录）",
                "Antigravity CLI",
                "acp",
                null,
                "gemini-4-neon",
                "high",
                new List<string> { "gemini-4-neon", "gemini-4-carbon" },
                false));
        }

        return list;
    }
}

/// <summary>
/// 统一「设置中心」弹窗：将订阅与 API Key 管理、自定义模型、Bot 阵容、云端接力、工作区安全与系统通用项集中收拢，
/// 让主页面回归极简纯粹。
/// </summary>
public sealed class UnifiedSettingsDialog : Window
{
    public sealed class Callbacks
    {
        public required Action OpenSubscriptionApiEditor { get; init; }
        public required Action OpenQuickCreateBot { get; init; }
        public required Action<string> OpenEditBot { get; init; }
        public required Action OpenSubagentPool { get; init; }
        public required Action OpenRelayAndTablet { get; init; }
        public Action? OpenCloudPcConfig { get; init; }
        public Action? OpenCloudPcPane { get; init; }
        public required Action OpenExtensions { get; init; }
        public Action? OpenPluginImporter { get; init; }
        public Action? OpenSessionImporter { get; init; }
        public Action<JsonObject>? OnSubagentSaved { get; init; }
        public required Action OpenAutomations { get; init; }
        public required Action OpenSafetyCenter { get; init; }
        public required Action OpenWorkspacePicker { get; init; }
        public required Action OpenRolesJson { get; init; }
        public required Func<bool> GetMinimizeToTray { get; init; }
        public required Action<bool> SetMinimizeToTray { get; init; }
        public required Func<bool> GetGlobalHotkey { get; init; }
        public required Action<bool> SetGlobalHotkey { get; init; }
        public required Func<string> GetHotkeyLabel { get; init; }
        public required Func<bool> GetAutoStart { get; init; }
        public required Func<bool, bool> SetAutoStart { get; init; }
        public Func<bool>? GetShowSidebarDesc { get; init; }
        public Action<bool>? SetShowSidebarDesc { get; init; }
        public Func<bool>? GetShowFollowupChips { get; init; }
        public Action<bool>? SetShowFollowupChips { get; init; }
        public Func<bool>? GetWebSearchEnabled { get; init; }
        public Action<bool>? SetWebSearchEnabled { get; init; }
        public Func<bool>? GetComputerUseEnabled { get; init; }
        public Action<bool>? SetComputerUseEnabled { get; init; }
        public Action<JsonArray?, JsonArray?>? OnConnectionsUpdated { get; init; }
    }

    private readonly EngineClient? _engine;
    private JsonArray _roles;
    private JsonArray _apiPresets;
    private Action<string>? _selectTabAction;

    public UnifiedSettingsDialog(
        JsonArray roles,
        JsonArray? apiPresets,
        string workspacePath,
        Callbacks cb,
        string initialTab = "subscriptions",
        EngineClient? engine = null)
    {
        _engine = engine;
        _roles = roles;
        _apiPresets = apiPresets ?? new JsonArray();
        var (_, body) = StarryDialogChrome.WrapWindow(this, "设置中心", 850, 650);

        var grid = new Grid { Height = 538 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(178) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        // 左侧导航栏（纯中性灰侧栏，深浅双模自动融合）
        var navBorder = new Border
        {
            Background = UiTheme.LinenSidebar,
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(0, 0, 1, 0),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(6, 6, 6, 6),
            Margin = new Thickness(0, 0, 16, 0),
        };
        var navStack = new StackPanel();
        navBorder.Child = navStack;
        Grid.SetColumn(navBorder, 0);

        // 右侧内容区（接入 60~144fps 惯性顺滑滚轮）
        var contentHost = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(0, 0, 8, 0),
        };
        UiMotion.AttachSmoothScroll(contentHost);
        Grid.SetColumn(contentHost, 1);

        var tabBorders = new Dictionary<string, (Border Card, Border IconHost, TextBlock Label, string IconKey)>();
        string currentTabKey = "";
        void SelectTab(string key)
        {
            currentTabKey = key;
            foreach (var (k, pair) in tabBorders)
            {
                bool active = k == key;
                pair.Card.Background = active ? UiTheme.CardHover : Brushes.Transparent;
                pair.Label.Foreground = active ? UiTheme.InkPrimary : UiTheme.InkSecondary;
                pair.Label.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
                pair.IconHost.Child = UiTheme.CreateVectorIcon(pair.IconKey, active ? UiTheme.InkPrimary : UiTheme.InkMuted, 13.5);
            }
            contentHost.Content = key switch
            {
                "subscriptions" => BuildSubscriptionsPage(_apiPresets, cb),
                "subagents" => BuildSubagentsPage(cb),
                "image_gen" => BuildImageGenPage(),
                "bots" => BuildBotsPage(_roles, cb),
                "cloud" => BuildCloudPage(cb),
                "workspace" => BuildWorkspacePage(workspacePath, cb),
                _ => BuildGeneralPage(cb),
            };
            contentHost.ScrollToTop();
        }
        _selectTabAction = SelectTab;

        var tabs = new (string Key, string IconKey, string Label)[]
        {
            ("subscriptions", "key", "订阅与模型"),
            ("subagents", "bolt", "子智能体"),
            ("image_gen", "image", "图片生成"),
            ("bots", "team", "助手管理"),
            ("cloud", "monitor", "Bot 的电脑"),
            ("workspace", "shield", "工作区与安全"),
            ("general", "settings", "通用与系统"),
        };
        foreach (var (key, iconKey, label) in tabs)
        {
            string cap = key;
            var iconHost = new Border
            {
                Width = 18,
                Height = 18,
                Margin = new Thickness(0, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = UiTheme.CreateVectorIcon(iconKey, UiTheme.InkMuted, 13.5),
            };
            var tb = new TextBlock
            {
                Text = label,
                FontSize = 12.6,
                Foreground = UiTheme.InkSecondary,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            row.Children.Add(iconHost);
            row.Children.Add(tb);

            var itemBorder = new Border
            {
                CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                Padding = new Thickness(10, 8, 10, 8),
                Margin = new Thickness(0, 0, 0, 3),
                Cursor = Cursors.Hand,
                Child = row,
            };
            itemBorder.MouseEnter += (_, _) => { if (currentTabKey != cap) itemBorder.Background = UiTheme.CardSoft; };
            itemBorder.MouseLeave += (_, _) => { if (currentTabKey != cap) itemBorder.Background = Brushes.Transparent; };
            itemBorder.MouseLeftButtonUp += (_, _) => SelectTab(cap);
            tabBorders[key] = (itemBorder, iconHost, tb, iconKey);
            navStack.Children.Add(itemBorder);
        }

        grid.Children.Add(navBorder);
        grid.Children.Add(contentHost);
        body.Children.Add(grid);

        SelectTab(tabBorders.ContainsKey(initialTab) ? initialTab : "subscriptions");
    }

    private StackPanel BuildSubagentsPage(Callbacks cb)
    {
        var page = new StackPanel();
        page.Children.Add(SectionHeading(
            "子智能体并发调度",
            "控制助手在处理复杂任务时何时自动派出并行子智能体，以及最大并发路数上限。"));

        var statusBanner = new Border
        {
            Background = UiTheme.CardSoft,
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12, 9, 12, 9),
            Margin = new Thickness(0, 0, 0, 12),
        };
        var statusRow = new DockPanel();
        var statusDot = new System.Windows.Shapes.Ellipse
        {
            Width = 6.5,
            Height = 6.5,
            Fill = UiTheme.Emerald,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0),
        };
        DockPanel.SetDock(statusDot, Dock.Left);
        var statusText = new TextBlock
        {
            Text = "正在读取当前子智能体调度策略…",
            FontSize = 12,
            Foreground = UiTheme.InkSecondary,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
        };
        statusRow.Children.Add(statusDot);
        statusRow.Children.Add(statusText);
        statusBanner.Child = statusRow;
        page.Children.Add(statusBanner);

        // 1. 四挡策略卡片（默认不调用 / 默认少调用 / 优先高调用 / 自定义策略）
        page.Children.Add(StarryDialogChrome.Label("调用模式"));
        var modeGrid = new UniformGrid { Columns = 2, Margin = new Thickness(0, 4, 0, 12) };
        string selectedMode = "high";
        var modeCards = new Dictionary<string, (Border Card, TextBlock Title, TextBlock Desc, TextBlock Badge)>();

        var modeDefs = new (string Key, string Title, string Badge, string Desc)[]
        {
            ("off", "默认不调用", "零开销", "由主模型独立完成全部步骤，不主动派出并行子智能体。"),
            ("low", "默认少调用", "稳健省流", "仅在面对多文件分析或大范围搜索时谨慎派出少量子智能体。"),
            ("high", "优先高调用", "默认推荐", "处理非寒暄任务时优先主动拆解，多路并发查资料、读代码与交叉验证。"),
            ("custom", "自定义策略", "完全可控", "自由调节并发数、调用轮次上限、任务触发类型与自定义调度指令。"),
        };

        // 控件前向声明以便挡位切换时联动更新
        var concSlider = new Slider { Minimum = 1, Maximum = 32, IsSnapToTickEnabled = true, TickFrequency = 1, Value = 8 };
        var concValTb = new TextBlock { FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = UiTheme.InkPrimary, VerticalAlignment = VerticalAlignment.Center };
        var callsSlider = new Slider { Minimum = 0, Maximum = 20, IsSnapToTickEnabled = true, TickFrequency = 1, Value = 6 };
        var callsValTb = new TextBlock { FontSize = 12.2, FontWeight = FontWeights.SemiBold, Foreground = UiTheme.InkPrimary, VerticalAlignment = VerticalAlignment.Center };
        var batchSlider = new Slider { Minimum = 1, Maximum = 32, IsSnapToTickEnabled = true, TickFrequency = 1, Value = 12 };
        var batchValTb = new TextBlock { FontSize = 12.2, FontWeight = FontWeights.SemiBold, Foreground = UiTheme.InkPrimary, VerticalAlignment = VerticalAlignment.Center };
        var totalSlider = new Slider { Minimum = 1, Maximum = 64, IsSnapToTickEnabled = true, TickFrequency = 1, Value = 32 };
        var totalValTb = new TextBlock { FontSize = 12.2, FontWeight = FontWeights.SemiBold, Foreground = UiTheme.InkPrimary, VerticalAlignment = VerticalAlignment.Center };

        var triggerChecks = new Dictionary<string, CheckBox>();
        var followParentChk = new CheckBox
        {
            Content = "优先自动复用当前 Bot 的模型接口（未单独填子智能体 Key 时免配置即用）",
            IsChecked = true,
            Foreground = UiTheme.InkPrimary,
            FontSize = 12.2,
            Margin = new Thickness(0, 0, 0, 8),
        };
        var providerCombo = new ComboBox { Padding = new Thickness(8, 5, 8, 5) };
        foreach (var (pid, plbl) in new[]
        {
            ("opencode", "OpenCode Go（deepseek-v4.1-flash）"),
            ("openai", "OpenAI 兼容接口"),
            ("grok", "xAI Grok"),
            ("ollama", "Ollama 本机模型"),
            ("lmstudio", "LM Studio 本机模型"),
        })
        {
            providerCombo.Items.Add(new ComboBoxItem { Content = plbl, Tag = pid });
        }
        providerCombo.SelectedIndex = 0;

        var modelInput = UiTheme.CreateInputBox();
        modelInput.Text = "deepseek-v4.1-flash";

        var customPromptInput = UiTheme.CreateInputBox(multiline: true);
        customPromptInput.Height = 64;
        customPromptInput.ToolTip = "可选：补充你的专属子智能体调用偏好，例如「代码评审必须拆成安全、性能、边界条件 3 路并发检查」。";

        var limitsCard = new Border();
        var customSection = new StackPanel();
        bool updatingProgrammatically = false;

        void RefreshModeStyles()
        {
            foreach (var (k, ui) in modeCards)
            {
                bool active = k == selectedMode;
                ui.Card.Background = active ? UiTheme.CardHover : UiTheme.CardWhite;
                ui.Card.BorderBrush = active ? UiTheme.InkPrimary : UiTheme.LineBorder;
                ui.Title.Foreground = active ? UiTheme.InkPrimary : UiTheme.InkSecondary;
                ui.Badge.Foreground = active ? UiTheme.InkPrimary : UiTheme.InkMuted;
            }
            bool isOff = selectedMode == "off";
            limitsCard.Opacity = isOff ? 0.48 : 1.0;
            limitsCard.IsEnabled = !isOff;
            customSection.Opacity = isOff ? 0.48 : 1.0;
            customSection.IsEnabled = !isOff;
        }

        void ApplyModePreset(string mode, bool applyPresetValues)
        {
            selectedMode = mode;
            if (applyPresetValues)
            {
                updatingProgrammatically = true;
                try
                {
                    if (mode == "low")
                    {
                        concSlider.Value = 4;
                        callsSlider.Value = 2;
                        batchSlider.Value = 4;
                        totalSlider.Value = 8;
                        foreach (var kv in triggerChecks)
                            kv.Value.IsChecked = kv.Key is "research" or "code" or "analyze";
                    }
                    else if (mode == "high")
                    {
                        concSlider.Value = 8;
                        callsSlider.Value = 6;
                        batchSlider.Value = 12;
                        totalSlider.Value = 32;
                        foreach (var kv in triggerChecks)
                            kv.Value.IsChecked = true;
                    }
                }
                finally { updatingProgrammatically = false; }
            }
            RefreshModeStyles();
        }

        foreach (var def in modeDefs)
        {
            string capKey = def.Key;
            var card = new Border
            {
                CornerRadius = new CornerRadius(11),
                BorderThickness = new Thickness(1.2),
                Padding = new Thickness(11, 9, 11, 9),
                Margin = new Thickness(0, 0, 8, 8),
                Cursor = Cursors.Hand,
            };
            var stack = new StackPanel();
            var head = new DockPanel { LastChildFill = false };
            var badge = new TextBlock { Text = def.Badge, FontSize = 10.6, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(badge, Dock.Right);
            var title = new TextBlock { Text = def.Title, FontSize = 13, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
            head.Children.Add(badge);
            head.Children.Add(title);
            var desc = new TextBlock
            {
                Text = def.Desc,
                FontSize = 11.2,
                Foreground = UiTheme.InkMuted,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 4, 0, 0),
                LineHeight = 16,
            };
            stack.Children.Add(head);
            stack.Children.Add(desc);
            card.Child = stack;
            card.MouseLeftButtonUp += (_, _) => ApplyModePreset(capKey, applyPresetValues: capKey is "low" or "high");
            modeCards[capKey] = (card, title, desc, badge);
            modeGrid.Children.Add(card);
        }
        page.Children.Add(modeGrid);

        // 2. 并发上限与调用额度滑块卡片
        limitsCard = new Border
        {
            Background = UiTheme.CardWhite,
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(13, 11, 13, 11),
            Margin = new Thickness(0, 0, 0, 11),
        };
        var limStack = new StackPanel();

        StackPanel MakeSliderRow(string title, string unit, Slider slider, TextBlock valTb, bool showQuickConc = false)
        {
            var row = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
            var head = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 0, 0, 3) };
            DockPanel.SetDock(valTb, Dock.Right);
            head.Children.Add(valTb);
            head.Children.Add(new TextBlock { Text = title, FontSize = 12.2, Foreground = UiTheme.InkPrimary, VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(head);
            row.Children.Add(slider);
            slider.ValueChanged += (_, _) =>
            {
                valTb.Text = $"{(int)Math.Round(slider.Value)} {unit}";
            };
            valTb.Text = $"{(int)Math.Round(slider.Value)} {unit}";
            if (showQuickConc)
            {
                var quickWrap = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
                foreach (int n in new[] { 2, 4, 6, 8, 12, 16, 24, 32 })
                {
                    int capN = n;
                    var qb = UiTheme.CreatePillButton($"{n} 路", quiet: true);
                    qb.Padding = new Thickness(8, 2, 8, 2);
                    qb.FontSize = 10.8;
                    qb.Margin = new Thickness(0, 0, 5, 0);
                    qb.Click += (_, _) => slider.Value = capN;
                    quickWrap.Children.Add(qb);
                }
                row.Children.Add(quickWrap);
            }
            return row;
        }

        limStack.Children.Add(MakeSliderRow("最大并发数量（同时运行的子智能体上限）", "路并发", concSlider, concValTb, showQuickConc: true));
        var subGrid = new Grid { Margin = new Thickness(0, 4, 0, 0) };
        subGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        subGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        subGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        subGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        subGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var rCalls = MakeSliderRow("单次任务最多调用", "轮", callsSlider, callsValTb);
        var rBatch = MakeSliderRow("单批最多派出", "个", batchSlider, batchValTb);
        var rTotal = MakeSliderRow("单任务累计上限", "个", totalSlider, totalValTb);
        Grid.SetColumn(rCalls, 0);
        Grid.SetColumn(rBatch, 2);
        Grid.SetColumn(rTotal, 4);
        subGrid.Children.Add(rCalls);
        subGrid.Children.Add(rBatch);
        subGrid.Children.Add(rTotal);
        limStack.Children.Add(subGrid);

        // 若用户在低/高挡位下手动精调轮次或任务数，自动标注为自定义策略
        void OnFineTuneSlider(object? s, RoutedPropertyChangedEventArgs<double> e)
        {
            if (updatingProgrammatically) return;
            if (selectedMode is "low" or "high")
            {
                selectedMode = "custom";
                RefreshModeStyles();
            }
        }
        callsSlider.ValueChanged += OnFineTuneSlider;
        batchSlider.ValueChanged += OnFineTuneSlider;
        totalSlider.ValueChanged += OnFineTuneSlider;

        limitsCard.Child = limStack;
        page.Children.Add(limitsCard);

        // 3. 任务类型触发开关 + 模型来源 + 自定义调度指令
        var customCard = new Border
        {
            Background = UiTheme.CardWhite,
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(13, 11, 13, 11),
            Margin = new Thickness(0, 0, 0, 12),
        };
        customSection.Children.Add(StarryDialogChrome.Label("自动优先启用子智能体的任务类型"));
        var trigWrap = new WrapPanel { Margin = new Thickness(0, 4, 0, 10) };
        foreach (var (tk, tlbl) in new[]
        {
            ("research", "资料与网页调研"),
            ("code", "代码阅读与分析"),
            ("analyze", "多方案对比评估"),
            ("write", "长文与多段起草"),
            ("general", "其他可拆分任务"),
        })
        {
            var chk = new CheckBox
            {
                Content = tlbl,
                IsChecked = true,
                Foreground = UiTheme.InkPrimary,
                FontSize = 11.8,
                Margin = new Thickness(0, 0, 14, 6),
            };
            chk.Click += (_, _) =>
            {
                if (!updatingProgrammatically && selectedMode is "low" or "high")
                {
                    selectedMode = "custom";
                    RefreshModeStyles();
                }
            };
            triggerChecks[tk] = chk;
            trigWrap.Children.Add(chk);
        }
        customSection.Children.Add(trigWrap);

        customSection.Children.Add(followParentChk);
        var modelRow = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        modelRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.1, GridUnitType.Star) });
        modelRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        modelRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var pCol = new StackPanel();
        pCol.Children.Add(StarryDialogChrome.Label("专用子智能体提供方（未跟随主模型时使用）"));
        pCol.Children.Add(providerCombo);
        var mCol = new StackPanel();
        mCol.Children.Add(StarryDialogChrome.Label("专用子智能体模型名称"));
        mCol.Children.Add(modelInput);
        Grid.SetColumn(pCol, 0);
        Grid.SetColumn(mCol, 2);
        modelRow.Children.Add(pCol);
        modelRow.Children.Add(mCol);
        customSection.Children.Add(modelRow);

        customSection.Children.Add(StarryDialogChrome.Label("自定义调度策略补充说明（选填，将直接注入给主智能体）"));
        customSection.Children.Add(customPromptInput);
        customCard.Child = customSection;
        page.Children.Add(customCard);

        // 4. 底部保存栏
        var footer = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 2, 0, 4) };
        var saveHint = new TextBlock
        {
            FontSize = 11.8,
            Foreground = UiTheme.InkMuted,
            VerticalAlignment = VerticalAlignment.Center,
            Text = "修改后立即对所有 Bot 会话与并发门控生效。",
        };
        var saveBtn = UiTheme.CreatePillButton("保存子智能体配置", primary: true);
        DockPanel.SetDock(saveBtn, Dock.Right);
        footer.Children.Add(saveBtn);
        footer.Children.Add(saveHint);
        page.Children.Add(footer);

        void ApplyServerPayload(JsonObject cfg)
        {
            updatingProgrammatically = true;
            try
            {
                string mode = cfg["mode"]?.GetValue<string>() ?? (cfg["enabled"]?.GetValue<bool>() == false ? "off" : "high");
                if (mode is not ("off" or "low" or "high" or "custom")) mode = "high";
                selectedMode = mode;
                concSlider.Value = Math.Clamp(cfg["max_concurrency"]?.GetValue<int>() ?? 6, 1, 32);
                callsSlider.Value = Math.Clamp(cfg["max_calls_per_run"]?.GetValue<int>() ?? 6, 0, 20);
                batchSlider.Value = Math.Clamp(cfg["max_tasks_per_call"]?.GetValue<int>() ?? 12, 1, 32);
                totalSlider.Value = Math.Clamp(cfg["max_total_tasks_per_run"]?.GetValue<int>() ?? 32, 1, 64);
                followParentChk.IsChecked = cfg["follow_parent_model"]?.GetValue<bool>() ?? true;
                string prov = cfg["provider"]?.GetValue<string>() ?? "opencode";
                for (int i = 0; i < providerCombo.Items.Count; i++)
                {
                    if ((providerCombo.Items[i] as ComboBoxItem)?.Tag?.ToString() == prov)
                    {
                        providerCombo.SelectedIndex = i;
                        break;
                    }
                }
                modelInput.Text = cfg["model"]?.GetValue<string>() ?? "deepseek-v4.1-flash";
                customPromptInput.Text = cfg["custom_prompt"]?.GetValue<string>() ?? "";
                if (cfg["task_triggers"] is JsonObject tr)
                {
                    foreach (var kv in triggerChecks)
                    {
                        kv.Value.IsChecked = tr[kv.Key]?.GetValue<bool>() ?? true;
                    }
                }
                bool ready = cfg["ready"]?.GetValue<bool>() ?? false;
                bool fp = followParentChk.IsChecked == true;
                string modeLabel = mode switch
                {
                    "off" => "默认不调用",
                    "low" => "默认少调用",
                    "high" => "优先高调用",
                    _ => "自定义策略",
                };
                if (mode == "off")
                {
                    statusBanner.Background = UiTheme.CardSoft;
                    statusBanner.BorderBrush = UiTheme.LineBorder;
                    statusDot.Fill = UiTheme.InkMuted;
                    statusText.Foreground = UiTheme.InkSecondary;
                    statusText.Text = "当前处于「默认不调用」模式：主模型将独立完成任务。";
                }
                else if (ready || fp)
                {
                    statusBanner.Background = UiTheme.CardSoft;
                    statusBanner.BorderBrush = UiTheme.LineBorder;
                    statusDot.Fill = UiTheme.Emerald;
                    statusText.Foreground = UiTheme.InkPrimary;
                    statusText.Text = ready
                        ? $"已就绪 · 当前挡位「{modeLabel}」· 最大 {(int)concSlider.Value} 路并发 · 专用池 {modelInput.Text}"
                        : $"已就绪 · 当前挡位「{modeLabel}」· 最大 {(int)concSlider.Value} 路并发 · 自动跟随当前 Bot 模型";
                }
                else
                {
                    statusBanner.Background = UiTheme.AmberSoft;
                    statusBanner.BorderBrush = UiTheme.AmberBorder;
                    statusDot.Fill = UiTheme.AmberText;
                    statusText.Foreground = UiTheme.AmberText;
                    statusText.Text = "未检测到专用子智能体 Key，且已关闭「跟随当前 Bot 模型」：请勾选自动跟随或先导入对应 API 订阅。";
                }
                RefreshModeStyles();
            }
            finally { updatingProgrammatically = false; }
        }

        saveBtn.Click += async (_, _) =>
        {
            if (_engine == null) return;
            saveBtn.IsEnabled = false;
            try
            {
                var triggers = new JsonObject();
                foreach (var kv in triggerChecks) triggers[kv.Key] = kv.Value.IsChecked == true;
                string prov = (providerCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "opencode";
                var payload = new JsonObject
                {
                    ["mode"] = selectedMode,
                    ["enabled"] = selectedMode != "off",
                    ["max_concurrency"] = (int)Math.Round(concSlider.Value),
                    ["max_calls_per_run"] = selectedMode == "off" ? 0 : (int)Math.Round(callsSlider.Value),
                    ["max_tasks_per_call"] = (int)Math.Round(batchSlider.Value),
                    ["max_total_tasks_per_run"] = (int)Math.Round(totalSlider.Value),
                    ["task_triggers"] = triggers,
                    ["follow_parent_model"] = followParentChk.IsChecked == true,
                    ["provider"] = prov,
                    ["model"] = modelInput.Text.Trim(),
                    ["custom_prompt"] = customPromptInput.Text.Trim(),
                };
                var updated = await _engine.PostAsync("/api/subagents/config", payload);
                ApplyServerPayload(updated);
                cb.OnSubagentSaved?.Invoke(updated);
                saveHint.Foreground = UiTheme.Emerald;
                saveHint.Text = "✓ 子智能体调度策略已保存并立即生效。";
            }
            catch (Exception ex)
            {
                saveHint.Foreground = UiTheme.DangerText;
                saveHint.Text = "保存失败：" + ex.Message;
            }
            finally { saveBtn.IsEnabled = true; }
        };

        RefreshModeStyles();
        if (_engine != null)
        {
            _ = _engine.GetAsync("/api/subagents/config").ContinueWith(t =>
            {
                if (t.IsCompletedSuccessfully)
                {
                    Dispatcher.Invoke(() => ApplyServerPayload(t.Result));
                }
            });
        }
        return page;
    }

    private StackPanel BuildImageGenPage()
    {
        var page = new StackPanel();
        page.Children.Add(SectionHeading(
            "图片生成",
            "让助手可以直接创作配图、海报与概念设计，并在聊天中高清预览与保存。"));

        var statusBanner = new Border
        {
            Background = UiTheme.CardSoft,
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12, 8, 12, 8),
            Margin = new Thickness(0, 0, 0, 12),
        };
        var imgStatusRow = new DockPanel();
        var imgStatusDot = new System.Windows.Shapes.Ellipse
        {
            Width = 6.5,
            Height = 6.5,
            Fill = UiTheme.InkMuted,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0),
        };
        DockPanel.SetDock(imgStatusDot, Dock.Left);
        var statusText = new TextBlock
        {
            Text = "正在检测图片生成服务配置…",
            FontSize = 12,
            Foreground = UiTheme.InkSecondary,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
        };
        imgStatusRow.Children.Add(imgStatusDot);
        imgStatusRow.Children.Add(statusText);
        statusBanner.Child = imgStatusRow;
        page.Children.Add(statusBanner);

        var card = new Border
        {
            Background = UiTheme.CardWhite,
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(14, 12, 14, 12),
            Margin = new Thickness(0, 0, 0, 12),
        };
        var stack = new StackPanel();

        var providerCombo = new ComboBox { Padding = new Thickness(8, 5, 8, 5), Margin = new Thickness(0, 0, 0, 10) };
        var modelInput = UiTheme.CreateInputBox();
        modelInput.Margin = new Thickness(0, 0, 0, 10);
        var endpointInput = UiTheme.CreateInputBox();
        endpointInput.Margin = new Thickness(0, 0, 0, 10);

        var sizeCombo = new ComboBox { Padding = new Thickness(8, 5, 8, 5) };
        foreach (var sz in new[] { "1024x1024", "1536x1024", "1024x1536", "1792x1024", "1024x1792", "768x768", "512x512" })
            sizeCombo.Items.Add(new ComboBoxItem { Content = sz, Tag = sz });
        sizeCombo.SelectedIndex = 0;

        var qualityCombo = new ComboBox { Padding = new Thickness(8, 5, 8, 5) };
        foreach (var (qv, ql) in new[] { ("standard", "标准（推荐）"), ("hd", "高清（HD）"), ("high", "高画质"), ("medium", "中等"), ("low", "快速草图") })
            qualityCombo.Items.Add(new ComboBoxItem { Content = ql, Tag = qv });
        qualityCombo.SelectedIndex = 0;

        var providerPresets = new Dictionary<string, (string Endpoint, string DefModel)>();

        stack.Children.Add(StarryDialogChrome.Label("图片生成服务商（默认自动复用你已导入的 OpenAI / Grok / 硅基流动 / Gemini / 百炼订阅）"));
        stack.Children.Add(providerCombo);
        stack.Children.Add(StarryDialogChrome.Label("模型名称（留空则使用所选服务商的默认文生图模型）"));
        stack.Children.Add(modelInput);
        stack.Children.Add(StarryDialogChrome.Label("自定义接口地址（仅当选择「自定义接口」或需要代理端点时填写，支持 https:// 或本机地址）"));
        stack.Children.Add(endpointInput);

        var sqGrid = new Grid();
        sqGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        sqGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        sqGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var sCol = new StackPanel();
        sCol.Children.Add(StarryDialogChrome.Label("默认分辨率"));
        sCol.Children.Add(sizeCombo);
        var qCol = new StackPanel();
        qCol.Children.Add(StarryDialogChrome.Label("默认画质"));
        qCol.Children.Add(qualityCombo);
        Grid.SetColumn(sCol, 0);
        Grid.SetColumn(qCol, 2);
        sqGrid.Children.Add(sCol);
        sqGrid.Children.Add(qCol);
        stack.Children.Add(sqGrid);

        card.Child = stack;
        page.Children.Add(card);

        var footer = new DockPanel { LastChildFill = false };
        var hint = new TextBlock { FontSize = 11.8, Foreground = UiTheme.InkMuted, VerticalAlignment = VerticalAlignment.Center, Text = "聊天中直接说「帮我画一张…」即可自动调用。" };
        var saveBtn = UiTheme.CreatePillButton("保存图片生成配置", primary: true);
        DockPanel.SetDock(saveBtn, Dock.Right);
        footer.Children.Add(saveBtn);
        footer.Children.Add(hint);
        page.Children.Add(footer);

        void ApplyImageGenPayload(JsonObject data)
        {
            if (providerCombo.Items.Count == 0 && data["presets"] is JsonArray arr)
            {
                foreach (var p in arr.OfType<JsonObject>())
                {
                    string pid = p["id"]?.GetValue<string>() ?? "auto";
                    string pname = p["name"]?.GetValue<string>() ?? pid;
                    string pep = p["endpoint"]?.GetValue<string>() ?? "";
                    string pdm = p["default_model"]?.GetValue<string>() ?? "";
                    providerPresets[pid] = (pep, pdm);
                    providerCombo.Items.Add(new ComboBoxItem { Content = pname, Tag = pid });
                }
            }
            string curProv = data["provider"]?.GetValue<string>() ?? "auto";
            for (int i = 0; i < providerCombo.Items.Count; i++)
            {
                if ((providerCombo.Items[i] as ComboBoxItem)?.Tag?.ToString() == curProv)
                {
                    providerCombo.SelectedIndex = i;
                    break;
                }
            }
            modelInput.Text = data["model"]?.GetValue<string>() ?? "";
            endpointInput.Text = data["endpoint"]?.GetValue<string>() ?? "";
            string curSz = data["size"]?.GetValue<string>() ?? "1024x1024";
            for (int i = 0; i < sizeCombo.Items.Count; i++)
            {
                if ((sizeCombo.Items[i] as ComboBoxItem)?.Tag?.ToString() == curSz) { sizeCombo.SelectedIndex = i; break; }
            }
            string curQ = data["quality"]?.GetValue<string>() ?? "standard";
            for (int i = 0; i < qualityCombo.Items.Count; i++)
            {
                if ((qualityCombo.Items[i] as ComboBoxItem)?.Tag?.ToString() == curQ) { qualityCombo.SelectedIndex = i; break; }
            }
            bool ready = data["ready"]?.GetValue<bool>() ?? false;
            string rp = data["resolved_provider"]?.GetValue<string>() ?? curProv;
            string rm = data["resolved_model"]?.GetValue<string>() ?? "";
            if (ready)
            {
                statusBanner.Background = UiTheme.CardSoft;
                statusBanner.BorderBrush = UiTheme.LineBorder;
                imgStatusDot.Fill = UiTheme.Emerald;
                statusText.Foreground = UiTheme.InkPrimary;
                statusText.Text = $"图片生成已就绪 · 生效后端「{rp}」" + (string.IsNullOrEmpty(rm) ? "" : $" · 模型 {rm}");
            }
            else
            {
                statusBanner.Background = UiTheme.AmberSoft;
                statusBanner.BorderBrush = UiTheme.AmberBorder;
                imgStatusDot.Fill = UiTheme.AmberText;
                statusText.Foreground = UiTheme.AmberText;
                statusText.Text = "暂未检测到可用的图片生成订阅 Key：请前往左侧「订阅与模型」导入 OpenAI / Grok / 硅基流动 / Gemini，或在此选择「自定义接口」填入本机/代理端点。";
            }
        }

        providerCombo.SelectionChanged += (_, _) =>
        {
            string pid = (providerCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "auto";
            if (providerPresets.TryGetValue(pid, out var preset))
            {
                if (pid != "auto" && string.IsNullOrWhiteSpace(modelInput.Text)) modelInput.Text = preset.DefModel;
                if (pid != "auto" && pid != "custom" && string.IsNullOrWhiteSpace(endpointInput.Text)) endpointInput.Text = preset.Endpoint;
            }
        };

        saveBtn.Click += async (_, _) =>
        {
            if (_engine == null) return;
            saveBtn.IsEnabled = false;
            try
            {
                var updated = await _engine.PostAsync("/api/image-gen/config", new JsonObject
                {
                    ["provider"] = (providerCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "auto",
                    ["model"] = modelInput.Text.Trim(),
                    ["endpoint"] = endpointInput.Text.Trim(),
                    ["size"] = (sizeCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "1024x1024",
                    ["quality"] = (qualityCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "standard",
                });
                ApplyImageGenPayload(updated);
                hint.Foreground = UiTheme.Emerald;
                hint.Text = "图片生成配置已保存。";
            }
            catch (Exception ex)
            {
                hint.Foreground = UiTheme.DangerText;
                hint.Text = "保存失败：" + ex.Message;
            }
            finally { saveBtn.IsEnabled = true; }
        };

        if (_engine != null)
        {
            _ = _engine.GetAsync("/api/image-gen/config").ContinueWith(t =>
            {
                if (t.IsCompletedSuccessfully) Dispatcher.Invoke(() => ApplyImageGenPayload(t.Result));
            });
        }
        return page;
    }

    private StackPanel BuildSubscriptionsPage(JsonArray? apiPresets, Callbacks cb)
    {
        var page = new StackPanel();
        page.Children.Add(SectionHeading("订阅与模型", "一次性导入订阅或自定义模型接口，后续新建任何助手都会自动复用，无需重复填写密钥。"));

        var actionRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 14) };
        var cfgApiBtn = UiTheme.CreatePillButton("", primary: true);
        cfgApiBtn.Content = UiTheme.CreateIconText("key", "导入订阅 / 自定义 API", UiTheme.PrimaryBtnFg, UiTheme.PrimaryBtnFg, 12.5, 12, FontWeights.Medium);
        cfgApiBtn.Margin = new Thickness(0, 0, 8, 6);
        cfgApiBtn.Click += (_, _) => { Close(); cb.OpenSubscriptionApiEditor(); };

        var subagentBtn = UiTheme.CreatePillButton("");
        subagentBtn.Content = UiTheme.CreateIconText("bolt", "子智能体并发设置", UiTheme.InkSecondary, UiTheme.InkPrimary, 12.5, 12);
        subagentBtn.Margin = new Thickness(0, 0, 8, 6);
        subagentBtn.Click += (_, _) => _selectTabAction?.Invoke("subagents");

        var jsonBtn = UiTheme.CreatePillButton("", quiet: true);
        jsonBtn.Content = UiTheme.CreateIconText("file", "打开 roles.json", UiTheme.InkMuted, UiTheme.InkSecondary, 12.5, 11.8);
        jsonBtn.Margin = new Thickness(0, 0, 0, 6);
        jsonBtn.Click += (_, _) => cb.OpenRolesJson();

        actionRow.Children.Add(cfgApiBtn);
        actionRow.Children.Add(subagentBtn);
        actionRow.Children.Add(jsonBtn);
        page.Children.Add(actionRow);

        // 1. 原生编码引擎与安全钩子（Apple / Linear 极简分组列表，零绿框色噪，6px 翡翠点表达就绪态）
        page.Children.Add(StarryDialogChrome.Label("原生编码引擎与安全钩子（保留各家原厂订阅，绝不改动账号与 API Key）"));
        var nativeAgentsHost = new StackPanel { Margin = new Thickness(0, 4, 0, 16) };
        var nativeStatusHint = new TextBlock
        {
            Text = "正在检测本机 DeepSeek Harness / Claude Code / Codex / Antigravity…",
            FontSize = 11.4,
            Foreground = UiTheme.InkMuted,
            Margin = new Thickness(2, 4, 0, 6),
        };
        nativeAgentsHost.Children.Add(nativeStatusHint);
        page.Children.Add(nativeAgentsHost);

        void RenderNativeAgents(JsonObject data)
        {
            nativeAgentsHost.Children.Clear();
            var arr = data["agents"]?.AsArray();
            if (arr == null || arr.Count == 0)
            {
                nativeAgentsHost.Children.Add(new TextBlock { Text = "暂未获取到原生引擎清单。", FontSize = 11.4, Foreground = UiTheme.InkMuted });
                return;
            }
            var opNotice = new TextBlock
            {
                FontSize = 11.5,
                Foreground = UiTheme.Emerald,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(2, 0, 0, 8),
                Visibility = Visibility.Collapsed,
            };
            nativeAgentsHost.Children.Add(opNotice);

            // 统一 Apple 分组容器（1 张干净中性卡片 + 1px 发丝内部分割线，彻底告别满屏墨绿砖块）
            var groupBox = new Border
            {
                Background = UiTheme.CardWhite,
                BorderBrush = UiTheme.LineBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                ClipToBounds = true,
            };
            var groupStack = new StackPanel();
            var list = arr.OfType<JsonObject>().ToList();

            for (int idx = 0; idx < list.Count; idx++)
            {
                var ag = list[idx];
                string aid = ag["id"]?.GetValue<string>() ?? "";
                string aname = ag["name"]?.GetValue<string>() ?? aid;
                string badge = ag["badge"]?.GetValue<string>() ?? "";
                string hint = ag["status_hint"]?.GetValue<string>() ?? "";
                string prov = ag["provider"]?.GetValue<string>() ?? aid;
                string defModel = ag["default_model"]?.GetValue<string>() ?? "";
                string dlUrl = ag["download_url"]?.GetValue<string>() ?? "";
                string installCmd = ag["install_cmd"]?.GetValue<string>() ?? "";
                bool installed = ag["installed"]?.GetValue<bool>() == true;
                bool synced = ag["synced"]?.GetValue<bool>() == true;
                var syncedItems = (ag["synced_items"]?.AsArray() ?? new JsonArray())
                    .Select(x => x?.GetValue<string>() ?? "")
                    .Where(x => !string.IsNullOrEmpty(x))
                    .ToList();

                var rowItem = new Border
                {
                    Background = Brushes.Transparent,
                    BorderBrush = UiTheme.LineBorder,
                    BorderThickness = idx < list.Count - 1 ? new Thickness(0, 0, 0, 1) : new Thickness(0),
                    Padding = new Thickness(14, 10, 12, 10),
                };
                rowItem.MouseEnter += (_, _) => rowItem.Background = UiTheme.CardHover;
                rowItem.MouseLeave += (_, _) => rowItem.Background = Brushes.Transparent;

                var dock = new DockPanel();
                var btns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

                if (installed && _engine != null)
                {
                    var useLeadBtn = UiTheme.CreatePillButton("设为总管");
                    useLeadBtn.Padding = new Thickness(10, 4, 10, 4);
                    useLeadBtn.FontSize = 11.2;
                    useLeadBtn.Margin = new Thickness(0, 0, 6, 0);
                    useLeadBtn.Click += async (_, _) =>
                    {
                        useLeadBtn.IsEnabled = false;
                        try
                        {
                            var res = await _engine.PostAsync("/api/connections", new JsonObject
                            {
                                ["role"] = "lead",
                                ["provider"] = prov,
                                ["endpoint"] = "",
                                ["model"] = defModel,
                                ["key"] = "",
                                ["apply_scope"] = "single",
                            });
                            if (res["roles"] is JsonArray ur) _roles = ur;
                            if (res["api_presets"] is JsonArray up) _apiPresets = up;
                            cb.OnConnectionsUpdated?.Invoke(_roles, _apiPresets);
                            opNotice.Foreground = UiTheme.Emerald;
                            opNotice.Text = $"已将「总管」切换为本机 {aname}（直接复用原厂订阅）。";
                            opNotice.Visibility = Visibility.Visible;
                        }
                        catch (Exception ex)
                        {
                            opNotice.Foreground = UiTheme.DangerText;
                            opNotice.Text = ex.Message;
                            opNotice.Visibility = Visibility.Visible;
                        }
                        finally { useLeadBtn.IsEnabled = true; }
                    };
                    btns.Children.Add(useLeadBtn);

                    var syncBtn = UiTheme.CreatePillButton(synced ? "撤回同步" : "同步规则", quiet: true);
                    syncBtn.Padding = new Thickness(9, 4, 9, 4);
                    syncBtn.FontSize = 11.2;
                    syncBtn.Margin = new Thickness(0, 0, 4, 0);
                    syncBtn.Foreground = synced ? UiTheme.AmberText : UiTheme.InkSecondary;
                    syncBtn.ToolTip = synced ? "撤回同步到此引擎的钩子与规则" : "将工作区规则、Skills 与安全钩子同步给此编码引擎";
                    syncBtn.Click += async (_, _) =>
                    {
                        syncBtn.IsEnabled = false;
                        try
                        {
                            JsonObject updated = synced
                                ? await _engine.PostAsync("/api/agent-hooks/remove", new JsonObject { ["agent_id"] = aid })
                                : await _engine.PostAsync("/api/agent-hooks/sync", new JsonObject
                                {
                                    ["agent_id"] = aid,
                                    ["sync_rules"] = true,
                                    ["sync_skills"] = true,
                                    ["sync_hooks"] = true,
                                    ["sync_mcp"] = aid == "codex",
                                });
                            RenderNativeAgents(updated);
                        }
                        catch (Exception ex)
                        {
                            opNotice.Foreground = UiTheme.DangerText;
                            opNotice.Text = ex.Message;
                            opNotice.Visibility = Visibility.Visible;
                            syncBtn.IsEnabled = true;
                        }
                    };
                    btns.Children.Add(syncBtn);
                }
                else if (!string.IsNullOrEmpty(installCmd))
                {
                    var copyBtn = UiTheme.CreatePillButton("复制安装命令");
                    copyBtn.Padding = new Thickness(10, 4, 10, 4);
                    copyBtn.FontSize = 11.2;
                    copyBtn.Margin = new Thickness(0, 0, 4, 0);
                    copyBtn.Click += (_, _) =>
                    {
                        try { Clipboard.SetText(installCmd); } catch { }
                        opNotice.Foreground = UiTheme.InkSecondary;
                        opNotice.Text = $"已复制安装命令：{installCmd}";
                        opNotice.Visibility = Visibility.Visible;
                    };
                    btns.Children.Add(copyBtn);
                }

                if (!string.IsNullOrEmpty(dlUrl))
                {
                    var dlBtn = UiTheme.CreatePillButton("官网 ↗", quiet: true);
                    dlBtn.Padding = new Thickness(7, 4, 7, 4);
                    dlBtn.FontSize = 11.2;
                    dlBtn.Foreground = UiTheme.InkMuted;
                    dlBtn.Click += (_, _) =>
                    {
                        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(dlUrl) { UseShellExecute = true }); }
                        catch { }
                    };
                    btns.Children.Add(dlBtn);
                }
                DockPanel.SetDock(btns, Dock.Right);
                dock.Children.Add(btns);

                var info = new StackPanel { Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
                var titleRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                titleRow.Children.Add(new TextBlock
                {
                    Text = aname,
                    FontSize = 13,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = UiTheme.InkPrimary,
                    Margin = new Thickness(0, 0, 9, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                });
                if (installed)
                {
                    string stTxt = synced ? $"已同步 ({string.Join("/", syncedItems)})" : "本机已装";
                    titleRow.Children.Add(UiTheme.CreateStatusDotLabel(stTxt, UiTheme.Emerald, UiTheme.InkMuted, 11.0));
                }
                else if (!string.IsNullOrWhiteSpace(badge))
                {
                    titleRow.Children.Add(UiTheme.CreateStatusDotLabel(badge, UiTheme.InkMuted, UiTheme.InkMuted, 11.0));
                }
                info.Children.Add(titleRow);
                info.Children.Add(new TextBlock
                {
                    Text = hint,
                    FontSize = 11.2,
                    Foreground = UiTheme.InkMuted,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 2.5, 0, 0),
                });
                dock.Children.Add(info);
                rowItem.Child = dock;
                groupStack.Children.Add(rowItem);
            }
            groupBox.Child = groupStack;
            nativeAgentsHost.Children.Add(groupBox);
        }

        if (_engine != null)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    var data = await _engine.GetAsync("/api/agent-hooks");
                    Dispatcher.Invoke(() => RenderNativeAgents(data));
                }
                catch
                {
                    Dispatcher.Invoke(() => nativeStatusHint.Text = "可在「新手引导」中查看 DeepSeek Harness / Claude Code / Codex 下载与接入指引。");
                }
            });
        }

        // 2. 模型平台分组清单（纯净中性卡片 + 1px 发丝线 + 6px 翡翠点，彻底去绿油油）
        page.Children.Add(StarryDialogChrome.Label("模型平台接口（点击任意一行导入或管理 API Key，各助手可自由混搭）"));
        var presets = (apiPresets ?? new JsonArray()).OfType<JsonObject>().ToList();
        var ordered = presets.OrderByDescending(p => p["key_configured"]?.GetValue<bool>() == true).ToList();

        var platformsCard = new Border
        {
            Background = UiTheme.CardWhite,
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Margin = new Thickness(0, 4, 0, 8),
            ClipToBounds = true,
        };
        var platformsStack = new StackPanel();

        for (int i = 0; i < ordered.Count; i++)
        {
            var capPreset = ordered[i];
            bool configured = capPreset["key_configured"]?.GetValue<bool>() == true;
            string pname = capPreset["name"]?.GetValue<string>() ?? "";
            string defM = capPreset["default_model"]?.GetValue<string>() ?? "";
            string ep = capPreset["endpoint"]?.GetValue<string>() ?? "自定义兼容地址";

            var rowItem = new Border
            {
                Background = Brushes.Transparent,
                BorderBrush = UiTheme.LineBorder,
                BorderThickness = i < ordered.Count - 1 ? new Thickness(0, 0, 0, 1) : new Thickness(0),
                Padding = new Thickness(14, 10, 14, 10),
                Cursor = Cursors.Hand,
                ToolTip = configured ? $"点击更新「{pname}」密钥或分配模型" : $"点击直接导入「{pname}」API Key",
            };
            rowItem.MouseEnter += (_, _) => rowItem.Background = UiTheme.CardHover;
            rowItem.MouseLeave += (_, _) => rowItem.Background = Brushes.Transparent;

            var dock = new DockPanel();
            var rightStatus = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
            };
            if (configured)
            {
                rightStatus.Children.Add(UiTheme.CreateStatusDotLabel("已导入", UiTheme.Emerald, UiTheme.InkSecondary, 11.4));
                rightStatus.Children.Add(new TextBlock
                {
                    Text = "管理 ›",
                    FontSize = 11.4,
                    Foreground = UiTheme.InkMuted,
                    Margin = new Thickness(10, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                });
            }
            else
            {
                rightStatus.Children.Add(new TextBlock
                {
                    Text = "导入 Key ›",
                    FontSize = 11.4,
                    Foreground = UiTheme.InkMuted,
                    VerticalAlignment = VerticalAlignment.Center,
                });
            }
            DockPanel.SetDock(rightStatus, Dock.Right);

            var info = new StackPanel { Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
            info.Children.Add(new TextBlock { Text = pname, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = UiTheme.InkPrimary });
            info.Children.Add(new TextBlock
            {
                Text = string.IsNullOrEmpty(defM) ? ep : $"{defM}  ·  {ep}",
                FontSize = 11.2,
                Foreground = UiTheme.InkMuted,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 2, 0, 0),
            });
            dock.Children.Add(rightStatus);
            dock.Children.Add(info);
            rowItem.Child = dock;
            rowItem.MouseLeftButtonUp += (_, _) =>
            {
                if (_engine == null)
                {
                    Close();
                    cb.OpenSubscriptionApiEditor();
                    return;
                }
                var imp = new ImportProviderKeyDialog(_engine, capPreset, _roles) { Owner = this };
                imp.ShowDialog();
                if (imp.Saved)
                {
                    if (imp.UpdatedRoles != null) _roles = imp.UpdatedRoles;
                    if (imp.UpdatedPresets != null) _apiPresets = imp.UpdatedPresets;
                    cb.OnConnectionsUpdated?.Invoke(imp.UpdatedRoles, imp.UpdatedPresets);
                    _selectTabAction?.Invoke("subscriptions");
                }
            };
            platformsStack.Children.Add(rowItem);
        }
        platformsCard.Child = platformsStack;
        page.Children.Add(platformsCard);
        return page;
    }

    private StackPanel BuildBotsPage(JsonArray roles, Callbacks cb)
    {
        var page = new StackPanel();
        page.Children.Add(SectionHeading("助手管理", "每位助手都可以单独指定不同厂商与模型，互不干扰。"));

        var addBtn = UiTheme.CreatePillButton("", primary: true);
        addBtn.Content = UiTheme.CreateIconText("plus", "新建助手", UiTheme.PrimaryBtnFg, UiTheme.PrimaryBtnFg, 12.5, 12, FontWeights.Medium);
        addBtn.HorizontalAlignment = HorizontalAlignment.Left;
        addBtn.Margin = new Thickness(0, 0, 0, 12);
        addBtn.Click += (_, _) => { Close(); cb.OpenQuickCreateBot(); };
        page.Children.Add(addBtn);

        foreach (var r in roles.OfType<JsonObject>())
        {
            string rid = r["id"]?.GetValue<string>() ?? "";
            string rname = r["name"]?.GetValue<string>() ?? rid;
            string rdesc = r["description"]?.GetValue<string>() ?? "";
            string rprov = r["provider"]?.GetValue<string>() ?? "";
            string rmodel = r["model"]?.GetValue<string>() ?? "";

            var card = new Border
            {
                Background = UiTheme.CardWhite,
                BorderBrush = UiTheme.LineBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(12, 9, 12, 9),
                Margin = new Thickness(0, 0, 0, 7),
            };
            var dock = new DockPanel();
            string ravKey = r["avatar"]?.GetValue<string>() ?? rid;
            string capRid = rid;
            string capRname = rname;
            string capRav = ravKey;
            var av = new AvatarControl(ravKey, 34, roleId: rid)
            {
                Margin = new Thickness(0, 0, 10, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Cursor = Cursors.Hand,
                ToolTip = "点击自定义此助手的颜色与造型",
            };
            av.MouseLeftButtonUp += (_, _) =>
            {
                var cd = new AvatarCustomizerDialog(capRid, capRname, capRav) { Owner = this };
                cd.ShowDialog();
            };
            DockPanel.SetDock(av, Dock.Left);

            var actionRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var colorBtn = UiTheme.CreatePillButton("换外观", quiet: true);
            colorBtn.Padding = new Thickness(9, 3.5, 9, 3.5);
            colorBtn.FontSize = 11.4;
            colorBtn.Foreground = UiTheme.InkSecondary;
            colorBtn.Margin = new Thickness(0, 0, 6, 0);
            colorBtn.Click += (_, _) =>
            {
                var cd = new AvatarCustomizerDialog(capRid, capRname, capRav) { Owner = this };
                cd.ShowDialog();
            };

            var editBtn = UiTheme.CreatePillButton("模型与档案", quiet: true);
            editBtn.Padding = new Thickness(10, 3.5, 10, 3.5);
            editBtn.FontSize = 11.4;
            editBtn.Foreground = UiTheme.InkPrimary;
            editBtn.Click += (_, _) => { Close(); cb.OpenEditBot(capRid); };
            actionRow.Children.Add(colorBtn);
            actionRow.Children.Add(editBtn);
            DockPanel.SetDock(actionRow, Dock.Right);

            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            info.Children.Add(new TextBlock
            {
                Text = $"{rname}  ·  {rprov}" + (string.IsNullOrEmpty(rmodel) ? "" : $" / {rmodel}"),
                FontSize = 12.8,
                FontWeight = FontWeights.SemiBold,
                Foreground = UiTheme.InkPrimary,
            });
            info.Children.Add(new TextBlock
            {
                Text = rdesc,
                FontSize = 11.4,
                Foreground = UiTheme.InkMuted,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 2, 10, 0),
            });
            dock.Children.Add(av);
            dock.Children.Add(actionRow);
            dock.Children.Add(info);
            card.Child = dock;
            page.Children.Add(card);
        }
        return page;
    }

    private StackPanel BuildCloudPage(Callbacks cb)
    {
        var page = new StackPanel();
        page.Children.Add(SectionHeading(
            "Bot 的电脑",
            "为所有助手提供全天候在线的远程桌面，也支持手机与平板远程接力。"));

        // 1. 7×24 云电脑连接状态 + 主页全部 Bot 默认自动使用开关
        var cpcCard = new Border
        {
            Background = UiTheme.CardWhite,
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(14, 12, 14, 12),
            Margin = new Thickness(0, 0, 0, 12),
        };
        var cpcStack = new StackPanel();

        var statusRow = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var statusBadge = new Border
        {
            Background = UiTheme.CardSoft,
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(9, 3, 9, 3),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var statusBadgeText = new TextBlock { Text = "正在检测连接…", FontSize = 11.2, Foreground = UiTheme.InkSecondary };
        statusBadge.Child = statusBadgeText;
        DockPanel.SetDock(statusBadge, Dock.Right);
        statusRow.Children.Add(statusBadge);

        var cpcHeadInfo = new StackPanel();
        cpcHeadInfo.Children.Add(new TextBlock { Text = "Bot 的电脑", FontSize = 14.0, FontWeight = FontWeights.SemiBold, Foreground = UiTheme.InkPrimary });
        var cpcSubText = new TextBlock
        {
            Text = "24 小时云端在线。配置连接后，主页里的总管与所有助手都能直接查看桌面、操作软件和打开网页。",
            FontSize = 11.5,
            Foreground = UiTheme.InkMuted,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 3, 12, 0),
        };
        cpcHeadInfo.Children.Add(cpcSubText);
        statusRow.Children.Add(cpcHeadInfo);
        cpcStack.Children.Add(statusRow);

        // 现代胶囊开关：允许主页全部 Bot 默认自动使用云电脑
        bool autoCloudPc = true;
        var emerald = Color.FromRgb(0x10, 0xB9, 0x81);
        var trackBg = new SolidColorBrush(emerald);
        var knobTrans = new TranslateTransform(15.0, 0);
        var track = new Border
        {
            Width = 36,
            Height = 20,
            CornerRadius = new CornerRadius(10),
            Background = trackBg,
            VerticalAlignment = VerticalAlignment.Center,
            Padding = new Thickness(2.5),
            Child = new Border
            {
                Width = 15,
                Height = 15,
                CornerRadius = new CornerRadius(7.5),
                Background = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Left,
                RenderTransform = knobTrans,
            },
        };
        void SyncSwitchUi(bool on, bool animate)
        {
            autoCloudPc = on;
            Color offCol = UiTheme.IsLightTheme ? Color.FromRgb(0xD4, 0xD4, 0xD8) : Color.FromRgb(0x2E, 0x2E, 0x32);
            if (animate)
            {
                var dur = new Duration(TimeSpan.FromMilliseconds(160));
                trackBg.BeginAnimation(SolidColorBrush.ColorProperty, new System.Windows.Media.Animation.ColorAnimation(on ? emerald : offCol, dur));
                UiMotion.AnimateX(knobTrans, on ? 15.0 : 0.0, 160);
            }
            else
            {
                trackBg.Color = on ? emerald : offCol;
                knobTrans.X = on ? 15.0 : 0.0;
            }
        }

        var toggleRow = new Border
        {
            Background = UiTheme.CardSoft,
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(11, 9, 11, 9),
            Margin = new Thickness(0, 0, 0, 11),
            Cursor = Cursors.Hand,
        };
        toggleRow.MouseEnter += (_, _) => toggleRow.Background = UiTheme.CardHover;
        toggleRow.MouseLeave += (_, _) => toggleRow.Background = UiTheme.CardSoft;
        var tgDock = new DockPanel();
        DockPanel.SetDock(track, Dock.Right);
        tgDock.Children.Add(track);
        var tgInfo = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
        tgInfo.Children.Add(new TextBlock { Text = "允许所有助手默认使用 Bot 的电脑", FontSize = 12.6, FontWeight = FontWeights.Medium, Foreground = UiTheme.InkPrimary });
        tgInfo.Children.Add(new TextBlock
        {
            Text = "默认开启 · 助手在后台操作时，主页右侧画面会自动同步显示",
            FontSize = 11.1,
            Foreground = UiTheme.InkMuted,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 2, 0, 0),
        });
        tgDock.Children.Add(tgInfo);
        toggleRow.Child = tgDock;
        toggleRow.MouseLeftButtonUp += async (_, _) =>
        {
            bool next = !autoCloudPc;
            SyncSwitchUi(next, animate: true);
            if (_engine != null)
            {
                try
                {
                    await _engine.PostAsync("/api/cloud-pc/config", new JsonObject { ["auto_use_cloud_pc"] = next });
                }
                catch
                {
                    SyncSwitchUi(!next, animate: true);
                }
            }
        };
        cpcStack.Children.Add(toggleRow);

        var btnRow = new StackPanel { Orientation = Orientation.Horizontal };
        if (cb.OpenCloudPcConfig != null)
        {
            var cfgBtn = UiTheme.CreatePillButton("连接设置…", primary: true);
            cfgBtn.Padding = new Thickness(13, 5, 13, 5);
            cfgBtn.FontSize = 11.8;
            cfgBtn.Margin = new Thickness(0, 0, 8, 0);
            cfgBtn.Click += (_, _) => { Close(); cb.OpenCloudPcConfig(); };
            btnRow.Children.Add(cfgBtn);
        }
        if (cb.OpenCloudPcPane != null)
        {
            var openPaneBtn = UiTheme.CreatePillButton("打开电脑画面");
            openPaneBtn.Padding = new Thickness(12, 5, 12, 5);
            openPaneBtn.FontSize = 11.8;
            openPaneBtn.Click += (_, _) => { Close(); cb.OpenCloudPcPane(); };
            btnRow.Children.Add(openPaneBtn);
        }
        cpcStack.Children.Add(btnRow);
        cpcCard.Child = cpcStack;
        page.Children.Add(cpcCard);

        // 异步同步真实云电脑在线状态与开关偏好
        if (_engine != null)
        {
            _ = _engine.GetAsync("/api/cloud-pc/status?check_online=1").ContinueWith(t =>
            {
                if (!t.IsCompletedSuccessfully) return;
                var st = t.Result;
                Dispatcher.Invoke(() =>
                {
                    bool configured = st["configured"]?.GetValue<bool>() ?? false;
                    bool online = st["online"]?.GetValue<bool>() ?? false;
                    bool autoOn = st["auto_use_cloud_pc"]?.GetValue<bool>() ?? true;
                    string win = st["active_window"]?.GetValue<string>() ?? "";
                    SyncSwitchUi(autoOn, animate: false);
                    if (configured && online)
                    {
                        statusBadge.Background = UiTheme.EmeraldSoft;
                        statusBadge.BorderBrush = UiTheme.EmeraldCardBorder;
                        statusBadgeText.Foreground = UiTheme.Emerald;
                        statusBadgeText.Text = string.IsNullOrEmpty(win) ? "● 在线就绪" : $"● 在线 · {win}";
                    }
                    else if (configured)
                    {
                        statusBadge.Background = UiTheme.AmberSoft;
                        statusBadge.BorderBrush = UiTheme.AmberBorder;
                        statusBadgeText.Foreground = UiTheme.AmberText;
                        statusBadgeText.Text = "● 等待上线";
                    }
                    else
                    {
                        statusBadge.Background = UiTheme.CardSoft;
                        statusBadge.BorderBrush = UiTheme.LineBorder;
                        statusBadgeText.Foreground = UiTheme.InkMuted;
                        statusBadgeText.Text = "未配置连接";
                    }
                });
            });
        }

        page.Children.Add(ActionCard("手机与平板连接", "配置局域网直连或公网加密中转，随时用手机远程操控。", "打开连接设置", () => { Close(); cb.OpenRelayAndTablet(); }));
        return page;
    }

    private StackPanel BuildWorkspacePage(string workspacePath, Callbacks cb)
    {
        var page = new StackPanel();
        page.Children.Add(SectionHeading("工作区与安全", "管理本地工作目录、插件扩展与文件变更回滚策略。"));
        page.Children.Add(ActionCard("当前工作目录", string.IsNullOrEmpty(workspacePath) ? "未选择目录" : workspacePath, "切换工作目录", () => { Close(); cb.OpenWorkspacePicker(); }, "folder"));
        page.Children.Add(ActionCard("文件变更 Diff、权限白名单与审计日志", "查看每次代码修改的高亮 Diff、一键回滚与安全执行策略。", "打开安全中心", () => { Close(); cb.OpenSafetyCenter(); }, "shield"));
        page.Children.Add(ActionCard("扩展中心（MCP · 技能 · 项目规则 · 知识库）", "挂载 Stdio / HTTP / SSE 工具服务、自定义技能、CLAUDE.md 规则与本地知识库。", "打开扩展中心", () => { Close(); cb.OpenExtensions(); }, "plug"));
        if (cb.OpenSessionImporter != null)
        {
            page.Children.Add(ActionCard("导入本地会话", "自动扫描本机 Codex、Claude Code、DeepSeek 与 Antigravity 的历史对话，勾选一键导入并支持增量刷新续聊。", "扫描并导入", () => { Close(); cb.OpenSessionImporter(); }, "message"));
        }
        if (cb.OpenPluginImporter != null)
        {
            page.Children.Add(ActionCard("跨 Agent 插件一键导入", "自动扫描本机 Claude Code、Claude Desktop、Cursor、Codex、Antigravity、OpenCode 与 OpenClaw 的 MCP、技能与规则，一键安全迁入。", "一键扫描导入", () => { Close(); cb.OpenPluginImporter(); }, "download"));
        }
        page.Children.Add(ActionCard("定时巡检与文件夹监听（Routines）", "设置每日定时任务、间隔巡检与目录新增文件自动触发。", "管理定时任务", () => { Close(); cb.OpenAutomations(); }, "clock"));
        return page;
    }

    private StackPanel BuildGeneralPage(Callbacks cb)
    {
        var page = new StackPanel();
        page.Children.Add(SectionHeading("通用与系统", "调整界面显示细节与系统后台行为。"));

        static Border MakeToggleRow(string title, string sub, bool initial, Func<bool, bool> onToggle, Color accent)
        {
            bool state = initial;
            Color offCol = UiTheme.IsLightTheme ? Color.FromRgb(0xD4, 0xD4, 0xD8) : Color.FromRgb(0x2E, 0x2E, 0x32);
            var trackBg = new SolidColorBrush(state ? accent : offCol);
            var knobTrans = new TranslateTransform(state ? 15.0 : 0.0, 0);
            var track = new Border
            {
                Width = 36,
                Height = 20,
                CornerRadius = new CornerRadius(10),
                Background = trackBg,
                VerticalAlignment = VerticalAlignment.Center,
                Padding = new Thickness(2.5),
                Child = new Border
                {
                    Width = 15,
                    Height = 15,
                    CornerRadius = new CornerRadius(7.5),
                    Background = Brushes.White,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    RenderTransform = knobTrans,
                },
            };

            var row = new Border
            {
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(8, 7, 8, 7),
                Margin = new Thickness(0, 1, 0, 1),
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand,
            };
            row.MouseEnter += (_, _) => row.Background = UiTheme.CardHover;
            row.MouseLeave += (_, _) => row.Background = Brushes.Transparent;
            var dock = new DockPanel();
            DockPanel.SetDock(track, Dock.Right);
            dock.Children.Add(track);
            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
            info.Children.Add(new TextBlock { Text = title, FontSize = 12.6, FontWeight = FontWeights.Medium, Foreground = UiTheme.InkPrimary });
            if (!string.IsNullOrEmpty(sub))
            {
                info.Children.Add(new TextBlock { Text = sub, FontSize = 11, Foreground = UiTheme.InkMuted, Margin = new Thickness(0, 1.5, 0, 0), TextWrapping = TextWrapping.Wrap });
            }
            dock.Children.Add(info);
            row.Child = dock;

            row.MouseLeftButtonUp += (_, _) =>
            {
                bool next = !state;
                if (!onToggle(next)) return;
                state = next;
                var dur = new Duration(TimeSpan.FromMilliseconds(160));
                Color curOff = UiTheme.IsLightTheme ? Color.FromRgb(0xD4, 0xD4, 0xD8) : Color.FromRgb(0x2E, 0x2E, 0x32);
                trackBg.BeginAnimation(SolidColorBrush.ColorProperty, new System.Windows.Media.Animation.ColorAnimation(state ? accent : curOff, dur));
                UiMotion.AnimateX(knobTrans, state ? 15.0 : 0.0, 160);
            };
            return row;
        }

        // 1. 界面极简度与默认对话能力
        var uiCard = new Border
        {
            Background = UiTheme.CardWhite,
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(10, 10, 10, 8),
            Margin = new Thickness(0, 0, 0, 12),
        };
        var uiStack = new StackPanel();
        uiStack.Children.Add(new TextBlock { Text = "主界面极简与默认对话能力", FontSize = 11.4, FontWeight = FontWeights.SemiBold, Foreground = UiTheme.InkMuted, Margin = new Thickness(8, 0, 0, 5) });

        var emerald = Color.FromRgb(0x10, 0xB9, 0x81);
        var indigo = emerald;
        var blue = emerald;
        var amber = emerald;

        if (cb.GetShowSidebarDesc != null && cb.SetShowSidebarDesc != null)
        {
            uiStack.Children.Add(MakeToggleRow(
                "侧边栏显示助手简介副标题",
                "默认关闭，以极简单行呈现全部助手，视觉更专注",
                cb.GetShowSidebarDesc(),
                v => { cb.SetShowSidebarDesc(v); return true; },
                indigo));
        }

        if (cb.GetShowFollowupChips != null && cb.SetShowFollowupChips != null)
        {
            uiStack.Children.Add(MakeToggleRow(
                "对话结束后显示追问快捷按钮",
                "在输入框上方提供「继续深入 / 补充验证 / 精简总结」快捷入口",
                cb.GetShowFollowupChips(),
                v => { cb.SetShowFollowupChips(v); return true; },
                indigo));
        }

        if (cb.GetWebSearchEnabled != null && cb.SetWebSearchEnabled != null)
        {
            uiStack.Children.Add(MakeToggleRow(
                "开启实时联网搜索",
                "回答问题前自动检索最新网页信息与事实出处",
                cb.GetWebSearchEnabled(),
                v => { cb.SetWebSearchEnabled(v); return true; },
                blue));
        }

        if (cb.GetComputerUseEnabled != null && cb.SetComputerUseEnabled != null)
        {
            uiStack.Children.Add(MakeToggleRow(
                "开启本机电脑操控权限",
                "允许助手查看屏幕、操作键鼠及编辑本地文件（敏感操作前需确认）",
                cb.GetComputerUseEnabled(),
                v => { cb.SetComputerUseEnabled(v); return true; },
                amber));
        }
        uiCard.Child = uiStack;
        page.Children.Add(uiCard);

        // 2. 系统窗口与托盘行为
        var card = new Border
        {
            Background = UiTheme.CardWhite,
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(10, 10, 10, 8),
        };
        var stack = new StackPanel();
        stack.Children.Add(new TextBlock { Text = "系统托盘与全局快捷键", FontSize = 11.4, FontWeight = FontWeights.SemiBold, Foreground = UiTheme.InkMuted, Margin = new Thickness(8, 0, 0, 5) });

        stack.Children.Add(MakeToggleRow(
            "关闭主窗口时最小化至右下角托盘",
            "后台任务、云端接力与定时巡检持续运行不中断",
            cb.GetMinimizeToTray(),
            v => { cb.SetMinimizeToTray(v); return true; },
            emerald));

        stack.Children.Add(MakeToggleRow(
            $"开启全局随时唤起快捷键（{cb.GetHotkeyLabel()}）",
            "在任意软件界面按下快捷键即可呼出悬浮快问小窗",
            cb.GetGlobalHotkey(),
            v => { cb.SetGlobalHotkey(v); return true; },
            emerald));

        stack.Children.Add(MakeToggleRow(
            "开机自动启动星穹小伴",
            "登录 Windows 后静默驻留托盘，随时待命",
            cb.GetAutoStart(),
            v => cb.SetAutoStart(v),
            emerald));

        card.Child = stack;
        page.Children.Add(card);
        return page;
    }

    private static StackPanel SectionHeading(string title, string subtitle)
    {
        var s = new StackPanel { Margin = new Thickness(0, 0, 0, 14) };
        s.Children.Add(new TextBlock { Text = title, FontSize = 16, FontWeight = FontWeights.SemiBold, Foreground = UiTheme.InkPrimary });
        s.Children.Add(new TextBlock { Text = subtitle, FontSize = 12, Foreground = UiTheme.InkSecondary, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) });
        return s;
    }

    private static Border ActionCard(string title, string desc, string btnText, Action onClick, string? iconKey = null)
    {
        var card = new Border
        {
            Background = UiTheme.CardWhite,
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(11),
            Padding = new Thickness(13, 10, 13, 10),
            Margin = new Thickness(0, 0, 0, 8),
        };
        var dock = new DockPanel();
        if (!string.IsNullOrEmpty(iconKey))
        {
            var iconChip = new Border
            {
                Width = 30,
                Height = 30,
                CornerRadius = new CornerRadius(8),
                Background = UiTheme.CardSoft,
                BorderBrush = UiTheme.LineBorder,
                BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 0, 11, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = UiTheme.CreateVectorIcon(iconKey, UiTheme.InkSecondary, 14),
            };
            DockPanel.SetDock(iconChip, Dock.Left);
            dock.Children.Add(iconChip);
        }
        var btn = UiTheme.CreatePillButton(btnText);
        btn.Padding = new Thickness(11, 4.5, 11, 4.5);
        btn.FontSize = 11.6;
        btn.VerticalAlignment = VerticalAlignment.Center;
        btn.Click += (_, _) => onClick();
        DockPanel.SetDock(btn, Dock.Right);

        var info = new StackPanel { Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
        info.Children.Add(new TextBlock { Text = title, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = UiTheme.InkPrimary });
        info.Children.Add(new TextBlock { Text = desc, FontSize = 11.4, Foreground = UiTheme.InkMuted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2.5, 0, 0) });
        dock.Children.Add(btn);
        dock.Children.Add(info);
        card.Child = dock;
        return card;
    }
}

/// <summary>
/// 单平台 API Key 极简导入弹窗（点击「订阅与模型」中任意厂商卡片直达）：
/// 默认仅将 Key 加密存入模型池，绝不粗暴覆盖全队；用户可显式选择仅保存、只填补未配置助手或应用给全部助手。
/// </summary>
public sealed class ImportProviderKeyDialog : Window
{
    public bool Saved { get; private set; }
    public JsonArray? UpdatedRoles { get; private set; }
    public JsonArray? UpdatedPresets { get; private set; }

    private static readonly Dictionary<string, string> PortalUrls = new(StringComparer.OrdinalIgnoreCase)
    {
        ["deepseek"] = "https://platform.deepseek.com/api_keys",
        ["bailian"] = "https://bailian.console.aliyun.com/?apiKey=1",
        ["moonshot"] = "https://platform.moonshot.cn/console/api-keys",
        ["zhipu"] = "https://open.bigmodel.cn/usercenter/apikeys",
        ["volcengine"] = "https://console.volcengine.com/ark/region:ark+cn-beijing/apiKey",
        ["siliconflow"] = "https://cloud.siliconflow.cn/i/DeG8SDq5",
        ["minimax"] = "https://platform.minimaxi.com/user-center/basic-information/interface-key",
        ["stepfun"] = "https://platform.stepfun.com/interface-key",
        ["openai_official"] = "https://platform.openai.com/api-keys",
        ["gemini_official"] = "https://aistudio.google.com/apikey",
    };

    public ImportProviderKeyDialog(EngineClient engine, JsonObject preset, JsonArray roles)
    {
        string presetId = preset["id"]?.GetValue<string>() ?? "";
        string pname = preset["name"]?.GetValue<string>() ?? "模型平台";
        string prov = preset["provider"]?.GetValue<string>() ?? "openai";
        string endpoint = preset["endpoint"]?.GetValue<string>() ?? "";
        string defaultModel = preset["default_model"]?.GetValue<string>() ?? "";
        bool hasSaved = preset["key_configured"]?.GetValue<bool>() == true;

        var (_, body) = StarryDialogChrome.WrapWindow(this, $"导入 {pname}", 520, 445);

        var stack = new StackPanel();

        // 顶部说明 + 获取 Key 直达
        var topDock = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 0, 12) };
        if (PortalUrls.TryGetValue(presetId, out string? portalUrl))
        {
            var urlBtn = UiTheme.CreatePillButton("获取 Key ↗");
            urlBtn.Padding = new Thickness(10, 4, 10, 4);
            urlBtn.FontSize = 11.4;
            urlBtn.Foreground = UiTheme.InkPrimary;
            urlBtn.Click += (_, _) =>
            {
                try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(portalUrl) { UseShellExecute = true }); }
                catch { }
            };
            DockPanel.SetDock(urlBtn, Dock.Right);
            topDock.Children.Add(urlBtn);
        }
        topDock.Children.Add(new TextBlock
        {
            Text = string.IsNullOrEmpty(endpoint) ? "自定义兼容接口" : endpoint,
            FontSize = 11.4,
            Foreground = UiTheme.InkMuted,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0),
        });
        stack.Children.Add(topDock);

        if (string.Equals(presetId, "siliconflow", StringComparison.OrdinalIgnoreCase))
        {
            stack.Children.Add(new TextBlock
            {
                Text = "提示：上方链接含作者邀请码，新用户注册双方均可获赠官方免费额度（完全自愿，也可自行前往官网）。",
                FontSize = 11,
                Foreground = UiTheme.InkMuted,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, -6, 0, 10),
            });
        }

        stack.Children.Add(StarryDialogChrome.Label("API Key"));
        var keyBox = new PasswordBox
        {
            Background = UiTheme.InputBg,
            Foreground = UiTheme.InkPrimary,
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 7, 10, 7),
            FontSize = 12.4,
            Margin = new Thickness(0, 0, 0, 6),
        };
        stack.Children.Add(keyBox);

        if (hasSaved)
        {
            stack.Children.Add(new TextBlock
            {
                Text = "✓ 本机已加密保存该平台 Key；如需替换请粘贴新 Key，留空可直接分配模型。",
                FontSize = 11.2,
                Foreground = UiTheme.Emerald,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 10),
            });
        }

        // 模型选择（可填或拉取实时模型列表）
        var mdlLabelRow = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 4, 0, 3) };
        mdlLabelRow.Children.Add(StarryDialogChrome.Label("模型型号"));
        var fetchModelsBtn = UiTheme.CreatePillButton("读取可用模型", quiet: true);
        fetchModelsBtn.Padding = new Thickness(8, 2, 8, 2);
        fetchModelsBtn.FontSize = 11;
        fetchModelsBtn.Foreground = UiTheme.Lagoon;
        DockPanel.SetDock(fetchModelsBtn, Dock.Right);
        mdlLabelRow.Children.Add(fetchModelsBtn);
        stack.Children.Add(mdlLabelRow);

        var modelInput = UiTheme.CreateInputBox(defaultModel);
        modelInput.Margin = new Thickness(0, 0, 0, 12);
        stack.Children.Add(modelInput);

        // 明确 3 档生效范围（默认绝不粗暴覆盖全队！）
        stack.Children.Add(StarryDialogChrome.Label("生效范围"));
        var scopeBox = new Border
        {
            Background = UiTheme.CardSoft,
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(11, 9, 11, 9),
            Margin = new Thickness(0, 2, 0, 10),
        };
        var scopeStack = new StackPanel();
        var rbVault = new RadioButton
        {
            Content = "仅保存到模型池（不改动现有助手，之后可给任意助手单独选用）",
            GroupName = "import_scope",
            Foreground = UiTheme.InkPrimary,
            FontSize = 11.8,
            IsChecked = true,
            Margin = new Thickness(0, 0, 0, 7),
        };
        var rbUnconf = new RadioButton
        {
            Content = "只填补尚未配置可用的助手（不覆盖已配好其他模型的助手）",
            GroupName = "import_scope",
            Foreground = UiTheme.InkSecondary,
            FontSize = 11.8,
            Margin = new Thickness(0, 0, 0, 7),
        };
        var rbAll = new RadioButton
        {
            Content = $"统一应用给全部 {roles.Count} 位助手",
            GroupName = "import_scope",
            Foreground = UiTheme.InkSecondary,
            FontSize = 11.8,
        };
        scopeStack.Children.Add(rbVault);
        scopeStack.Children.Add(rbUnconf);
        scopeStack.Children.Add(rbAll);
        scopeBox.Child = scopeStack;
        stack.Children.Add(scopeBox);

        var notice = new TextBlock
        {
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 8),
            Visibility = Visibility.Collapsed,
        };
        stack.Children.Add(notice);

        fetchModelsBtn.Click += async (_, _) =>
        {
            string k = keyBox.Password.Trim();
            if (string.IsNullOrEmpty(k) && !hasSaved)
            {
                notice.Foreground = UiTheme.AmberText;
                notice.Text = "请先粘贴 API Key 再读取该账号可用模型列表。";
                notice.Visibility = Visibility.Visible;
                return;
            }
            fetchModelsBtn.IsEnabled = false;
            fetchModelsBtn.Content = "读取中…";
            try
            {
                var res = await engine.PostAsync("/api/provider-models", new JsonObject
                {
                    ["provider"] = prov,
                    ["preset"] = presetId,
                    ["endpoint"] = endpoint,
                    ["key"] = k,
                });
                var list = res["models"]?.AsArray()?.Select(x => x?.GetValue<string>() ?? "").Where(s => !string.IsNullOrEmpty(s)).ToList() ?? new List<string>();
                if (list.Count > 0)
                {
                    modelInput.Text = list[0];
                    notice.Foreground = UiTheme.Emerald;
                    notice.Text = $"✓ 验证连通！拉取到 {list.Count} 个可用模型（首推：{list[0]}）。";
                    notice.Visibility = Visibility.Visible;
                }
            }
            catch (Exception ex)
            {
                notice.Foreground = UiTheme.DangerText;
                notice.Text = "读取模型失败：" + ex.Message;
                notice.Visibility = Visibility.Visible;
            }
            finally
            {
                fetchModelsBtn.IsEnabled = true;
                fetchModelsBtn.Content = "读取可用模型";
            }
        };

        var footer = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 6, 0, 0) };
        var cancelBtn = UiTheme.CreatePillButton("取消", quiet: true);
        cancelBtn.Click += (_, _) => Close();
        DockPanel.SetDock(cancelBtn, Dock.Left);

        var saveBtn = UiTheme.CreatePillButton("保存", primary: true);
        saveBtn.Padding = new Thickness(18, 6.5, 18, 6.5);
        saveBtn.Click += async (_, _) =>
        {
            string k = keyBox.Password.Trim();
            string scope = rbAll.IsChecked == true ? "all" : (rbUnconf.IsChecked == true ? "unconfigured" : "vault_only");
            if (scope == "vault_only" && string.IsNullOrEmpty(k))
            {
                notice.Foreground = UiTheme.AmberText;
                notice.Text = hasSaved ? "本机已保存该平台 Key。如需切换助手模型，请选择下方对应范围，或粘贴新 Key 更新。" : "请粘贴 API Key 后保存。";
                notice.Visibility = Visibility.Visible;
                return;
            }
            if (scope != "vault_only" && string.IsNullOrEmpty(k) && !hasSaved)
            {
                notice.Foreground = UiTheme.AmberText;
                notice.Text = "请先粘贴该平台的 API Key。";
                notice.Visibility = Visibility.Visible;
                return;
            }

            saveBtn.IsEnabled = false;
            saveBtn.Content = "保存中…";
            try
            {
                var payload = new JsonObject
                {
                    ["id"] = "lead",
                    ["create"] = false,
                    ["apply_scope"] = scope,
                    ["save_key_only"] = scope == "vault_only",
                    ["provider"] = prov,
                    ["endpoint"] = string.IsNullOrWhiteSpace(endpoint) ? null : endpoint,
                    ["model"] = string.IsNullOrWhiteSpace(modelInput.Text) ? defaultModel : modelInput.Text.Trim(),
                    ["key"] = k,
                };
                var res = await engine.PostAsync("/api/connections", payload);
                UpdatedRoles = res["roles"] as JsonArray;
                UpdatedPresets = res["api_presets"] as JsonArray;
                Saved = true;
                Close();
            }
            catch (Exception ex)
            {
                notice.Foreground = UiTheme.DangerText;
                notice.Text = "保存失败：" + ex.Message;
                notice.Visibility = Visibility.Visible;
            }
            finally
            {
                saveBtn.IsEnabled = true;
                saveBtn.Content = "保存";
            }
        };
        DockPanel.SetDock(saveBtn, Dock.Right);
        footer.Children.Add(cancelBtn);
        footer.Children.Add(saveBtn);
        stack.Children.Add(footer);

        body.Children.Add(stack);
    }
}
