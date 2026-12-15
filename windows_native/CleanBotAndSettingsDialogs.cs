using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace AgyWorkbench;

/// <summary>
/// 新建助手，复用已有模型连接。命令行工具的安装状态与登录状态分开处理。
/// </summary>
public sealed class QuickCreateBotDialog : Window
{
    private sealed record ModelSourceOption(
        string SubscriptionName,
        string Provider,
        string? Endpoint,
        string DefaultModel,
        JsonNode? Thinking,
        List<string> Models,
        bool IsImportedSub,
        string? KeyEnv = null)
    {
        public bool IsCli => OnboardingSources.Tools.Any(t => t.Id == Provider);
        public bool? Installed { get; set; }
        public string Label => !IsCli ? SubscriptionName : Installed switch
        {
            true => SubscriptionName + " · 已检测到",
            false => SubscriptionName + " · 未检测到",
            null => SubscriptionName + " · 检测中",
        };
    }

    public JsonArray? UpdatedRoles { get; private set; }
    public string? CreatedRoleId { get; private set; }
    public bool OpenSubscriptionSettingsRequested { get; private set; }

    public QuickCreateBotDialog(
        EngineClient engine,
        JsonArray roles,
        JsonObject providers,
        JsonArray? apiPresets = null)
    {
        var bottom = new StackPanel();
        var (_, body) = StarryDialogChrome.WrapWindow(this, "新建 Bot", 570, 715, bottom);

        var sources = BuildAvailableSources(roles, providers, apiPresets);
        var readyHintDock = new DockPanel { Margin = new Thickness(0, 4, 0, 6) };
        var manageSubLink = UiTheme.CreatePillButton("管理订阅 →", quiet: true);
        manageSubLink.FontSize = 12;
        manageSubLink.Foreground = UiTheme.InkSecondary;
        manageSubLink.Padding = new Thickness(8, 2, 8, 2);
        manageSubLink.Click += (_, _) =>
        {
            OpenSubscriptionSettingsRequested = true;
            Close();
        };
        DockPanel.SetDock(manageSubLink, Dock.Right);
        var readyHintText = new TextBlock
        {
            FontSize = 12,
            Foreground = UiTheme.InkSecondary,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
        };
        readyHintDock.Children.Add(manageSubLink);
        readyHintDock.Children.Add(readyHintText);
        AutomationProperties.SetLiveSetting(readyHintText, AutomationLiveSetting.Polite);

        string selectedAvatarKey = AvatarControl.PickerPresets[0].AvatarKey;
        string selectedColorHex = "";
        var previewHost = new Border
        {
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 12, 0),
            Cursor = Cursors.Hand, ToolTip = "头像与配色"
        };

        var topRow = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        DockPanel.SetDock(previewHost, Dock.Left);
        topRow.Children.Add(previewHost);
        var appearance = UiTheme.CreatePillButton("头像与配色", quiet: true);
        appearance.VerticalAlignment = VerticalAlignment.Bottom;
        appearance.Margin = new Thickness(8, 0, 0, 1);
        appearance.FontSize = 12;
        DockPanel.SetDock(appearance, Dock.Right);
        topRow.Children.Add(appearance);

        var nameStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        nameStack.Children.Add(StarryDialogChrome.Label("Bot 名称"));
        var nameInput = UiTheme.CreateInputBox("给助手取个名字");
        nameInput.MaxLength = 28;
        AutomationProperties.SetName(nameInput, "Bot 名称");
        nameStack.Children.Add(nameInput);
        topRow.Children.Add(nameStack);
        body.Children.Add(topRow);

        // Keep the picker alive when folded so changing the template preserves the chosen color.
        var profile = new StackPanel { Visibility = Visibility.Collapsed };
        body.Children.Add(profile);
        AutomationProperties.SetName(appearance, "头像与配色");
        void SetPicker(bool open)
        {
            profile.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            appearance.Content = open ? "收起外观" : "头像与配色";
            AutomationProperties.SetItemStatus(appearance, open ? "已展开" : "已收起");
            if (open && UiMotion.Enabled)
                UiMotion.SlideFadeIn(profile, fromY: 3, durationMs: 125);
        }
        SetPicker(false);
        appearance.Click += (_, _) => SetPicker(!profile.IsVisible);
        previewHost.MouseLeftButtonUp += (_, _) => SetPicker(!profile.IsVisible);
        KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || e.Handled) return;
            e.Handled = true;
            if (e.IsRepeat) return;
            if (profile.IsVisible) { SetPicker(false); appearance.Focus(); }
            else Close();
        };
        var avatarGrid = new UniformGrid { Columns = 6, Margin = new Thickness(0, 2, 0, 6) };
        KeyboardNavigation.SetTabNavigation(avatarGrid, KeyboardNavigationMode.Once);
        var avatarTiles = new Dictionary<string, (Border Tile, Border AvHost)>(StringComparer.Ordinal);
        var colorRings = new List<(string Token, Border Ring)>();
        var customHexInput = UiTheme.CreateInputBox("#RRGGBB");
        AutomationProperties.SetName(customHexInput, "自定义颜色");
        customHexInput.Width = 96;
        customHexInput.Padding = new Thickness(7, 3.5, 7, 3.5);
        customHexInput.FontSize = 11.2;
        customHexInput.ToolTip = "可输入任意 #HEX 十六进制色值，例如 #FF6B8B";
        bool syncingColorText = false;
        string? renderedColor = null;

        void RefreshAvatarSelection()
        {
            previewHost.Child = new AvatarControl(selectedAvatarKey, 56, previewColorHex: selectedColorHex);
            foreach (var kv in avatarTiles)
            {
                bool active = kv.Key == selectedAvatarKey;
                kv.Value.Tile.Background = active ? UiTheme.CardHover : Brushes.Transparent;
                kv.Value.Tile.BorderBrush = active ? UiTheme.InkPrimary : kv.Value.Tile.IsKeyboardFocused ? UiTheme.InkSecondary : Brushes.Transparent;
                AutomationProperties.SetItemStatus(kv.Value.Tile, active ? "已选" : "");
                if (renderedColor != selectedColorHex)
                    kv.Value.AvHost.Child = new AvatarControl(kv.Key, 40, previewColorHex: selectedColorHex)
                    {
                        HorizontalAlignment = HorizontalAlignment.Center,
                    };
            }
            renderedColor = selectedColorHex;
            foreach (var (tok, ring) in colorRings)
            {
                bool active = string.Equals(tok, selectedColorHex, StringComparison.OrdinalIgnoreCase);
                ring.BorderBrush = active ? UiTheme.InkPrimary : ring.IsKeyboardFocused ? UiTheme.InkSecondary : Brushes.Transparent;
                ring.BorderThickness = new Thickness(active ? 1.8 : 1.0);
                AutomationProperties.SetItemStatus(ring, active ? "已选" : "");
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
            if (selectedAvatarKey == key) return;
            selectedAvatarKey = key;
            RefreshAvatarSelection();
        }

        static void Choice(Border item, string name, Action select)
        {
            item.Focusable = true;
            AutomationProperties.SetName(item, name);
            item.IsKeyboardFocusedChanged += (_, _) =>
            {
                if (AutomationProperties.GetItemStatus(item) != "已选")
                    item.BorderBrush = item.IsKeyboardFocused ? UiTheme.InkSecondary : Brushes.Transparent;
            };
            item.KeyDown += (_, e) =>
            {
                if (e.Key is not (Key.Space or Key.Enter)) return;
                e.Handled = true;
                if (!e.IsRepeat) select();
            };
            item.MouseLeftButtonUp += (_, _) => select();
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
            Choice(tile, preset.Label, () => SelectAvatar(capKey));
            avatarTiles[capKey] = (tile, avHost);
            avatarGrid.Children.Add(tile);
        }
        profile.Children.Add(avatarGrid);

        var colorRow = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        DockPanel.SetDock(customHexInput, Dock.Right);
        colorRow.Children.Add(customHexInput);
        var swatchPanel = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        KeyboardNavigation.SetTabNavigation(swatchPanel, KeyboardNavigationMode.Once);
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
            Choice(ring, sw.Name, () =>
            {
                selectedColorHex = capVal;
                RefreshAvatarSelection();
            });
            colorRings.Add((capVal, ring));
            swatchPanel.Children.Add(ring);
        }
        colorRow.Children.Add(swatchPanel);
        profile.Children.Add(colorRow);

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

        var modelsBlock = new StackPanel();
        body.Children.Add(modelsBlock);
        body.Children.Add(new Border { Height = 1, Margin = new Thickness(0, 4, 0, 8), Background = UiTheme.LineBorder });
        body.Children.Add(StarryDialogChrome.Label("角色模板"));
        var tplWrap = new WrapPanel { Margin = new Thickness(0, 3, 0, 1) };
        var descInput = UiTheme.CreateInputBox("留空时自动生成");
        var sysInput = UiTheme.CreateInputBox(multiline: true);
        sysInput.Height = 74;
        AutomationProperties.SetName(descInput, "一句话简介");
        AutomationProperties.SetName(sysInput, "角色指令");

        var templates = new (string Label, string DefName, string Avatar, string Desc, string Sys)[]
        {
            ("日常聊天", "聊天搭子", "🐰", "自然轻松的日常对话与百科解答助手", "你是用户的私人聊天搭子。说话自然真诚、有温度、不机械不端着，默认使用简体中文清晰回答。"),
            ("代码开发", "代码专家", "🦁", "负责代码编写、排查 Bug 与架构设计", "你是资深全栈软件工程师，擅长用最小改动解决复杂问题，代码清晰健壮，默认使用简体中文解释。"),
            ("深度调研", "调研助手", "🦉", "搜集资料、对比方案并输出结构化结论", "你是专业的行业与技术调研员，善于拆解问题、核实信息并输出结论先行的简体中文简报。"),
            ("写作润色", "文字编辑", "🐱", "文案撰写、内容润色、摘要提炼与翻译", "你是资深中文内容编辑，文风克制高级、逻辑清晰，帮用户把想法打磨成高质量成稿。"),
            ("效率管家", "效率管家", "🐨", "规划日程、整理待办与推进执行计划", "你是高效的个人助理，擅长将模糊目标拆解为清晰的行动清单与优先级，使用简体中文沟通。"),
        };
        string? suggestedName = null;
        Button? selectedTemplate = null;
        foreach (var tpl in templates)
        {
            var t = tpl;
            var chip = UiTheme.CreatePillButton(t.Label);
            chip.FontSize = 12;
            chip.Padding = new Thickness(12, 5, 12, 5);
            chip.Margin = new Thickness(0, 0, 6, 6);
            chip.ToolTip = t.Desc;
            chip.Click += (_, _) =>
            {
                if (selectedTemplate != null)
                {
                    selectedTemplate.BorderBrush = UiTheme.LineBorder;
                    selectedTemplate.Background = UiTheme.CardWhite;
                    AutomationProperties.SetItemStatus(selectedTemplate, "");
                }
                selectedTemplate = chip;
                chip.BorderBrush = UiTheme.InkSecondary;
                chip.Background = UiTheme.CardHover;
                AutomationProperties.SetItemStatus(chip, "已选");
                if (string.IsNullOrWhiteSpace(nameInput.Text) || nameInput.Text == suggestedName)
                    nameInput.Text = suggestedName = t.DefName;
                descInput.Text = t.Desc;
                sysInput.Text = t.Sys;
                SelectAvatar(t.Avatar);
            };
            tplWrap.Children.Add(chip);
        }
        body.Children.Add(tplWrap);

        body.Children.Add(StarryDialogChrome.Label("一句话简介"));
        descInput.Margin = new Thickness(0, 0, 0, 8);
        body.Children.Add(descInput);

        body.Children.Add(StarryDialogChrome.Label("角色指令"));
        sysInput.Text = "你是用户的专属 AI 助手，回答清晰可靠、直接给结论，默认使用简体中文。";
        sysInput.Margin = new Thickness(0, 0, 0, 3);
        body.Children.Add(sysInput);

        var modelGrid = new Grid();
        modelGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.15, GridUnitType.Star) });
        modelGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        modelGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var srcStack = new StackPanel();
        srcStack.Children.Add(StarryDialogChrome.Label("模型来源"));
        var sourceCombo = new ComboBox { MinHeight = 33, Padding = new Thickness(8, 5, 8, 5) };
        AutomationProperties.SetName(sourceCombo, "模型来源");
        foreach (var s in sources)
        {
            sourceCombo.Items.Add(new ComboBoxItem { Content = s.Label, Tag = s });
        }
        var sourceField = new Grid();
        sourceField.Children.Add(sourceCombo);
        var sourceHint = new TextBlock
        {
            Text = "选择本机工具或平台", FontSize = 12.5, Foreground = UiTheme.InkSecondary,
            Margin = new Thickness(11, 0, 25, 0), IsHitTestVisible = false,
            VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
        };
        sourceField.Children.Add(sourceHint);
        srcStack.Children.Add(sourceField);
        Grid.SetColumn(srcStack, 0);

        var mdlStack = new StackPanel();
        mdlStack.Children.Add(StarryDialogChrome.Label("模型型号"));
        var modelCombo = new ComboBox { MinHeight = 33, Padding = new Thickness(8, 5, 8, 5), IsEditable = false };
        AutomationProperties.SetName(modelCombo, "模型型号");
        mdlStack.Children.Add(modelCombo);
        Grid.SetColumn(mdlStack, 2);

        modelGrid.Children.Add(srcStack);
        modelGrid.Children.Add(mdlStack);
        modelsBlock.Children.Add(modelGrid);
        modelsBlock.Children.Add(readyHintDock);

        void ShowSourceHint()
        {
            var opt = (sourceCombo.SelectedItem as ComboBoxItem)?.Tag as ModelSourceOption;
            sourceHint.Visibility = opt == null ? Visibility.Visible : Visibility.Collapsed;
            modelCombo.IsEnabled = opt != null;
            readyHintText.Text = opt switch
            {
                null => "可沿用命令行工具的登录，或添加 API 密钥。",
                { IsImportedSub: true } => $"沿用「{opt.SubscriptionName}」的密钥。",
                { IsCli: true, Installed: false } => $"未检测到 {opt.SubscriptionName}。可先创建，使用前请安装并登录。",
                { IsCli: true, Installed: true } => $"已找到 {opt.SubscriptionName}，首次发言时确认登录是否可用。",
                { IsCli: true } => "正在检测本机工具…",
                _ => $"已配置 {opt.SubscriptionName}，请确认本机服务已启动。",
            };
        }

        void SyncSelectedSource()
        {
            modelCombo.Items.Clear();
            ShowSourceHint();
            if (sourceCombo.SelectedItem is not ComboBoxItem { Tag: ModelSourceOption opt }) return;
            var seenModels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(opt.DefaultModel) && opt.IsCli)
                modelCombo.Items.Add(new ComboBoxItem { Content = "工具默认模型", Tag = "" });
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
            if (modelCombo.Items.Count == 0)
                modelCombo.Items.Add(new ComboBoxItem { Content = "默认模型", Tag = "" });
            modelCombo.SelectedIndex = 0;
        }

        sourceCombo.SelectionChanged += (_, _) => SyncSelectedSource();
        ShowSourceHint();
        sourceCombo.SelectedIndex = sources.FindIndex(s => !s.IsCli);
        bool selectionChanged = false;
        sourceCombo.SelectionChanged += (_, _) => selectionChanged = true;
        Loaded += async (_, _) =>
        {
            var installed = await Task.Run(() => OnboardingSources.Tools.Where(t => OnboardingSources.IsInstalled(t.Id))
                .Select(t => t.Id).ToHashSet());
            if (!IsVisible) return;
            foreach (ComboBoxItem item in sourceCombo.Items)
            {
                if (item.Tag is not ModelSourceOption { IsCli: true } option) continue;
                option.Installed = installed.Contains(option.Provider);
                item.Content = option.Label;
            }
            if (!selectionChanged && sourceCombo.SelectedItem == null)
                sourceCombo.SelectedIndex = sources.FindIndex(s => s.Installed == true);
            ShowSourceHint();
        };

        var notice = new TextBlock
        {
            Foreground = UiTheme.DangerText,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed,
            Margin = new Thickness(0, 4, 0, 0),
        };
        bottom.Children.Add(notice);
        nameInput.TextChanged += (_, _) => notice.Visibility = Visibility.Collapsed;
        sourceCombo.SelectionChanged += (_, _) => notice.Visibility = Visibility.Collapsed;
        modelCombo.SelectionChanged += (_, _) => notice.Visibility = Visibility.Collapsed;

        var footer = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 12, 0, 0) };
        var cancelBtn = UiTheme.CreatePillButton("取消", quiet: true);
        cancelBtn.Click += (_, _) => Close();
        DockPanel.SetDock(cancelBtn, Dock.Left);

        var createBtn = UiTheme.CreatePillButton("立即创建 Bot", primary: true);
        bool saving = false;
        Closing += (_, e) => { if (saving) e.Cancel = true; };
        createBtn.Click += async (_, _) =>
        {
            if (saving) return;
            string botName = nameInput.Text.Trim();
            if (string.IsNullOrEmpty(botName))
            {
                notice.Text = "请填写 Bot 名称，也可以选择一个角色模板。";
                notice.Visibility = Visibility.Visible;
                nameInput.Focus();
                return;
            }
            if (botName.Length > 28) botName = botName[..28];
            string desc = descInput.Text.Trim();
            if (string.IsNullOrEmpty(desc)) desc = $"{botName} · 专属 AI 助手";
            string sys = sysInput.Text.Trim();
            if (string.IsNullOrEmpty(sys)) sys = $"你是{botName}，用户的专属 AI 助手。使用简体中文清晰回答。";

            if (sourceCombo.SelectedItem is not ComboBoxItem { Tag: ModelSourceOption opt } ||
                (modelCombo.Items.Count > 0 && modelCombo.SelectedItem == null))
            {
                notice.Text = "请选择模型来源和型号。";
                notice.Visibility = Visibility.Visible;
                var missing = sourceCombo.SelectedItem == null ? sourceCombo : modelCombo;
                missing.Focus();
                missing.BringIntoView();
                return;
            }
            string chosenModel = ((modelCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "").Trim();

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

            saving = true;
            body.IsEnabled = bottom.IsEnabled = false;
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
                    ["thinking"] = opt.Thinking?.DeepClone(),
                    ["endpoint"] = epVal,
                    ["api_key_env"] = opt.KeyEnv,
                    ["system"] = sys,
                    ["avatar"] = avatarVal,
                    ["key"] = "",
                };
                var res = await engine.PostAsync("/api/connections", payload);
                if (!string.IsNullOrWhiteSpace(selectedColorHex))
                {
                    AvatarAppearanceStore.SetRoleAppearance(autoId, selectedColorHex, null);
                }
                UpdatedRoles = res["roles"] as JsonArray ?? throw new InvalidOperationException("未收到保存结果，请重新检查设置。");
                CreatedRoleId = autoId;
                saving = false;
                Close();
            }
            catch (Exception ex)
            {
                notice.Text = ex.Message;
                notice.Visibility = Visibility.Visible;
            }
            finally
            {
                saving = false;
                body.IsEnabled = bottom.IsEnabled = true;
            }
        };
        DockPanel.SetDock(createBtn, Dock.Right);
        footer.Children.Add(cancelBtn);
        footer.Children.Add(createBtn);
        bottom.Children.Add(footer);

        Loaded += (_, _) =>
        {
            // Keep the action buttons in place as the avatar picker and inline errors open.
            Height = ActualHeight;
            SizeToContent = SizeToContent.Manual;
            nameInput.Focus();
        };
    }

    private static List<ModelSourceOption> BuildAvailableSources(JsonArray roles, JsonObject providers, JsonArray? apiPresets)
    {
        var list = new List<ModelSourceOption>();
        void Add(ModelSourceOption source)
        {
            var prior = list.FirstOrDefault(item => item.Provider == source.Provider &&
                (item.Endpoint ?? "").TrimEnd('/') == (source.Endpoint ?? "").TrimEnd('/'));
            if (prior == null) list.Add(source);
            else foreach (var model in source.Models)
                if (!prior.Models.Contains(model)) prior.Models.Add(model);
        }
        static List<string> Models(JsonObject? data) => data?["models"] is JsonArray models
            ? models.Select(m => m?.ToString() ?? "").Where(m => m.Length > 0).ToList() : new();
        static string? Env(JsonObject? data, string field) =>
            data?[field]?.ToString() is { Length: > 0 } env ? env : null;

        foreach (var p in (apiPresets ?? new JsonArray()).OfType<JsonObject>())
        {
            if (p["key_configured"]?.GetValue<bool>() != true || p["id"]?.ToString() == "custom_openai") continue;
            string provider = p["provider"]?.ToString() ?? "openai";
            string? endpoint = provider is "grok" or "opencode" ? null : p["endpoint"]?.ToString();
            Add(new(p["name"]?.ToString() ?? provider, provider, endpoint,
                p["default_model"]?.ToString() ?? "", null, Models(p), true, Env(p, "key_env")));
        }

        foreach (var r in roles.OfType<JsonObject>())
        {
            string provider = r["provider"]?.ToString() ?? "";
            var cli = OnboardingSources.Tools.FirstOrDefault(t => t.Id == provider);
            bool key = r["key_configured"]?.GetValue<bool>() == true;
            if (!key && cli == null && provider is not ("ollama" or "lmstudio" or "llamacpp" or "opencode_serve" or "bundled"))
                continue;
            string? endpoint = cli != null || provider is "grok" or "opencode" ? null : r["endpoint"]?.ToString();
            var preset = apiPresets?.OfType<JsonObject>().FirstOrDefault(p =>
                p["id"]?.ToString() == r["preset_id"]?.ToString() && p["provider"]?.ToString() == provider &&
                (provider is "grok" or "opencode" || p["endpoint"]?.ToString()?.TrimEnd('/') == endpoint?.TrimEnd('/')));
            string name = cli?.Name ?? preset?["name"]?.ToString() ?? providers[provider]?["name"]?.ToString() ?? provider;
            if (provider == "openai" && preset == null && Uri.TryCreate(endpoint, UriKind.Absolute, out var custom))
                name = custom.Host;
            string model = r["model"]?.ToString() ?? "";
            var models = Models(preset);
            if (model.Length > 0 && !models.Contains(model)) models.Insert(0, model);
            string? env = cli == null ? Env(r, "api_key_env") ?? Env(preset, "key_env") : null;
            Add(new(name, provider, endpoint, model, r["thinking"], models, key, env));
        }

        // Keep all four tools discoverable. A missing tool is never auto-selected.
        foreach (var tool in OnboardingSources.Tools)
        {
            if (list.Any(s => s.Provider == tool.Id)) continue;
            var models = tool.Id switch
            {
                "claude_code" => new List<string> { "sonnet", "opus", "haiku" },
                "acp" => new List<string> { "gemini-4-neon", "gemini-4-carbon" },
                "codex" => new List<string> { "gpt-6.2-sol", "gpt-6.2-astra" },
                _ => new List<string> { "default" },
            };
            Add(new(tool.Name, tool.Id, null, tool.Id == "deepseek_harness" ? "default" : "", null, models, false));
        }

        return list;
    }
}

/// <summary>
/// 统一「设置中心」弹窗：将订阅与 API Key 管理、自定义模型、Bot 阵容、云端接力、工作区安全与系统通用项集中收拢，
/// 让主页面回归极简纯粹。
/// </summary>
public sealed partial class UnifiedSettingsDialog : Window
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
        public Action? OpenP2pChat { get; init; }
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
        public Func<bool>? IsOffline { get; init; }
        public Action<bool>? SetTheme { get; init; }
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

    private StackPanel BuildSubagentsPage(Callbacks cb)
    {
        var page = new StackPanel();
        string selectedMode = "high";
        var modes = new[] { "off", "low", "high", "custom" };
        var hints = new[]
        {
            "由主助手独立完成任务。",
            "遇到多文件分析或大范围检索时再分工。",
            "优先拆分复杂任务，让多个助手同时处理。",
            "自行设置并发数、任务类型和调度指令。",
        };
        var note = Muted("");
        note.Margin = new Thickness(1,9,0,10);
        var statusText = Muted("");
        statusText.Margin = new Thickness(1, 12, 0, 0);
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
            Content = "没有专用密钥时，跟随当前助手的模型",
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

        bool updatingProgrammatically = false;
        var customSection = new StackPanel { Margin = new Thickness(10, 4, 10, 10) };
        var limits = new StackPanel();
        var advanced = Expand("高级设置", customSection, out var reveal);
        Action<int> selectMode = _ => { };
        var modeBar = Target("mode", OptionControls.ChoiceBar(new[] { "关闭", "按需", "优先并行", "自定义" }, 2, i =>
        {
            ApplyModePreset(modes[i], i == 1 || i == 2);
            if (i == 3) reveal(true);
        }, out selectMode));
        page.Children.Add(StarryDialogChrome.Label("调用方式"));
        page.Children.Add(modeBar);
        page.Children.Add(note);
        page.Children.Add(limits);
        limits.Children.Add(Rule());
        void RefreshModeStyles()
        {
            int i = Array.IndexOf(modes, selectedMode);
            selectMode(i);
            note.Text = hints[i];
            limits.Visibility = selectedMode == "off" ? Visibility.Collapsed : Visibility.Visible;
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

        StackPanel MakeSliderRow(string title, string unit, Slider slider, TextBlock valTb, bool showQuickConc = false)
        {
            var row = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
            var head = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 0, 0, 3) };
            DockPanel.SetDock(valTb, Dock.Right);
            head.Children.Add(valTb);
            head.Children.Add(new TextBlock { Text = title, FontSize = 12.2, Foreground = UiTheme.InkPrimary, VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(head);
            System.Windows.Automation.AutomationProperties.SetName(slider, title);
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


        limits.Children.Add(MakeSliderRow("最大并发数", "个助手", concSlider, concValTb, showQuickConc: true));
        limits.Children.Add(advanced);
        limits.Children.Add(customSection);
        page.Children.Add(statusText);
        _panes["subagents"].Targets["limit"] = () => FocusRow(selectedMode == "off" ? modeBar : concSlider);
        _panes["subagents"].Targets["advanced"] = () =>
        {
            if (selectedMode == "off") { FocusRow(modeBar); return; }
            reveal(true);
            FocusRow(advanced);
        };
        customSection.Children.Add(MakeSliderRow("每个任务最多调用", "轮", callsSlider, callsValTb));
        customSection.Children.Add(MakeSliderRow("每批最多派出", "个", batchSlider, batchValTb));
        customSection.Children.Add(MakeSliderRow("单个任务累计上限", "个", totalSlider, totalValTb));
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
        customSection.Children.Add(StarryDialogChrome.Label("优先分工的任务"));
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
        pCol.Children.Add(StarryDialogChrome.Label("专用服务商"));
        pCol.Children.Add(providerCombo);
        var mCol = new StackPanel();
        mCol.Children.Add(StarryDialogChrome.Label("专用模型"));
        mCol.Children.Add(modelInput);
        Grid.SetColumn(pCol, 0);
        Grid.SetColumn(mCol, 2);
        modelRow.Children.Add(pCol);
        modelRow.Children.Add(mCol);
        customSection.Children.Add(modelRow);

        customSection.Children.Add(StarryDialogChrome.Label("补充调度指令（选填）"));
        customSection.Children.Add(customPromptInput);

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
                statusText.Text = mode == "off" ? "" : ready ? $"当前专用模型  ·  {modelInput.Text}" :
                    followParentChk.IsChecked == true ? "当前跟随主助手的模型" : "未配置专用密钥，请开启跟随或导入订阅。";
                RefreshModeStyles();
            }
            finally { updatingProgrammatically = false; }
        }

        JsonObject Read()
        {
            var triggers = new JsonObject();
            foreach (var kv in triggerChecks) triggers[kv.Key] = kv.Value.IsChecked == true;
            return new JsonObject
            {
                ["mode"] = selectedMode,
                ["enabled"] = selectedMode != "off",
                ["max_concurrency"] = (int)Math.Round(concSlider.Value),
                ["max_calls_per_run"] = selectedMode == "off" ? 0 : (int)Math.Round(callsSlider.Value),
                ["max_tasks_per_call"] = (int)Math.Round(batchSlider.Value),
                ["max_total_tasks_per_run"] = (int)Math.Round(totalSlider.Value),
                ["task_triggers"] = triggers,
                ["follow_parent_model"] = followParentChk.IsChecked == true,
                ["provider"] = (providerCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "opencode",
                ["model"] = modelInput.Text.Trim(),
                ["custom_prompt"] = customPromptInput.Text.Trim(),
            };
        }
        RefreshModeStyles();
        EditForm("/api/subagents/config", page, Read, ApplyServerPayload, cb.OnSubagentSaved);
        return page;
    }

    private StackPanel BuildImageGenPage()
    {
        var stack = new StackPanel();
        var statusText = Muted("");
        statusText.Margin = new Thickness(0,12,0,10);
        var providerCombo = new ComboBox { Padding = new Thickness(8, 5, 8, 5), Margin = new Thickness(0, 0, 0, 10) };
        var modelInput = UiTheme.CreateInput("留空使用默认模型");
        modelInput.Margin = new Thickness(0, 0, 0, 10);
        var endpointInput = UiTheme.CreateInput("HTTPS 或本机地址");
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

        stack.Children.Add(StarryDialogChrome.Label("图片服务商"));
        stack.Children.Add(Target("provider", providerCombo));
        var sqGrid = new Grid();
        sqGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        sqGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        sqGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var sCol = new StackPanel();
        sCol.Children.Add(StarryDialogChrome.Label("图片尺寸"));
        sCol.Children.Add(sizeCombo);
        var qCol = new StackPanel();
        qCol.Children.Add(StarryDialogChrome.Label("画质"));
        qCol.Children.Add(qualityCombo);
        Grid.SetColumn(sCol, 0);
        Grid.SetColumn(qCol, 2);
        sqGrid.Children.Add(sCol);
        sqGrid.Children.Add(qCol);
        stack.Children.Add(sqGrid);

        Target("size", sizeCombo);
        stack.Children.Add(statusText);
        stack.Children.Add(Rule());
        var detail = new StackPanel { Margin = new Thickness(10,0,10,10) };
        detail.Children.Add(StarryDialogChrome.Label("自定义模型"));
        detail.Children.Add(modelInput);
        detail.Children.Add(StarryDialogChrome.Label("接口地址"));
        detail.Children.Add(endpointInput);
        var advanced = Expand("模型与接口地址", detail, out var reveal);
        stack.Children.Add(advanced);
        stack.Children.Add(detail);
        _panes["image_gen"].Targets["advanced"] = () => { reveal(true); FocusRow(modelInput); };
        bool loading = false;
        void ApplyImageGenPayload(JsonObject data)
        {
            loading = true;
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

            statusText.Text = ready ? $"当前使用  ·  {rp}  {rm}" : "未找到可用订阅。请在「订阅与模型」导入密钥，或使用自定义接口。";
            statusText.Foreground = ready ? UiTheme.InkSecondary : UiTheme.AmberText;
            if (curProv == "custom" || endpointInput.Text.Length > 0 || modelInput.Text.Length > 0) reveal(true);
            loading = false;
        }
        providerCombo.SelectionChanged += (_, e) =>
        {
            if (loading) return;
            string id = (providerCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "auto";
            if (id == "custom") reveal(true);
            string last = (e.RemovedItems.OfType<ComboBoxItem>().FirstOrDefault())?.Tag?.ToString() ?? "";
            if (providerPresets.TryGetValue(last, out var prior))
            {
                if (modelInput.Text == prior.DefModel) modelInput.Clear();
                if (endpointInput.Text == prior.Endpoint) endpointInput.Clear();
            }
            if (providerPresets.TryGetValue(id, out var preset))
                modelInput.Tag = string.IsNullOrEmpty(preset.DefModel) ? "留空使用默认模型" : preset.DefModel;
        };
        EditForm("/api/image-gen/config", stack, () => new JsonObject
        {
            ["provider"] = (providerCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "auto",
            ["model"] = modelInput.Text.Trim(),
            ["endpoint"] = endpointInput.Text.Trim(),
            ["size"] = (sizeCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "1024x1024",
            ["quality"] = (qualityCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "standard",
        }, ApplyImageGenPayload);
        return stack;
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

        var bottom = new StackPanel();
        var (_, body) = StarryDialogChrome.WrapWindow(this, $"导入 {pname}", 520, 445, bottom);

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
                Text = "上方链接含作者邀请码。也可以自行前往官网。",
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
                Text = "已配置密钥。留空沿用，填写新密钥会影响使用此平台的助手。",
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
            Content = "仅保存密钥，保留现有助手的模型设置",
            GroupName = "import_scope",
            Foreground = UiTheme.InkPrimary,
            FontSize = 11.8,
            IsChecked = true,
            Margin = new Thickness(0, 0, 0, 7),
        };
        var rbUnconf = new RadioButton
        {
            Content = "仅应用给未配置的助手",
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
        bottom.Children.Add(notice);

        int lookupRevision = 0;
        (string Before, string Picked)? fetchedModel = null;
        void ResetLookup()
        {
            ++lookupRevision;
            notice.Visibility = Visibility.Collapsed;
            fetchModelsBtn.IsEnabled = true;
            fetchModelsBtn.Content = "读取可用模型";
        }
        keyBox.PasswordChanged += (_, _) =>
        {
            ResetLookup();
            if (fetchedModel is { } saved && modelInput.Text == saved.Picked) modelInput.Text = saved.Before;
            fetchedModel = null;
        };
        modelInput.TextChanged += (_, _) => ResetLookup();
        Closed += (_, _) => ResetLookup();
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
            int revision = ++lookupRevision;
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
                if (revision != lookupRevision) return;
                var list = res["models"]?.AsArray()?.Select(x => x?.GetValue<string>() ?? "").Where(s => !string.IsNullOrEmpty(s)).ToList() ?? new List<string>();
                if (list.Count > 0)
                {
                    if (!list.Contains(modelInput.Text.Trim()))
                    {
                        fetchedModel = (fetchedModel?.Before ?? modelInput.Text, list[0]);
                        modelInput.Text = list[0];
                    }
                    notice.Foreground = UiTheme.Emerald;
                    notice.Text = $"已读取 {list.Count} 个模型。首次发言时确认模型是否可用。";
                }
                else
                {
                    notice.Foreground = UiTheme.InkSecondary;
                    notice.Text = "未返回模型，可手动填写模型 ID。";
                }
                notice.Visibility = Visibility.Visible;
            }
            catch (Exception ex)
            {
                if (revision != lookupRevision) return;
                notice.Foreground = UiTheme.DangerText;
                notice.Text = "读取模型失败：" + ex.Message;
                notice.Visibility = Visibility.Visible;
            }
            finally
            {
                if (revision == lookupRevision)
                {
                    fetchModelsBtn.IsEnabled = true;
                    fetchModelsBtn.Content = "读取可用模型";
                }
            }
        };

        var footer = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 6, 0, 0) };
        var cancelBtn = UiTheme.CreatePillButton("取消", quiet: true);
        cancelBtn.Click += (_, _) => Close();
        DockPanel.SetDock(cancelBtn, Dock.Left);

        var saveBtn = UiTheme.CreatePillButton("保存", primary: true);
        saveBtn.Padding = new Thickness(18, 6.5, 18, 6.5);
        bool saving = false;
        Closing += (_, e) => { if (saving) e.Cancel = true; };
        saveBtn.Click += async (_, _) =>
        {
            if (saving) return;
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

            if (scope == "all" && !StarryDialogChrome.Confirm(this, "更换全部助手的模型连接？",
                $"包括总管在内的 {roles.Count} 位助手将改用「{pname}」，原有模型连接会被覆盖。", "全部更换")) return;
            ResetLookup();
            saving = true;
            body.IsEnabled = bottom.IsEnabled = false;
            saveBtn.Content = "保存中…";
            try
            {
                var payload = new JsonObject
                {
                    ["id"] = "lead",
                    ["create"] = false,
                    ["apply_scope"] = scope,
                    ["only_unconfigured"] = scope == "unconfigured",
                    ["save_key_only"] = scope == "vault_only",
                    ["provider"] = prov,
                    ["endpoint"] = string.IsNullOrWhiteSpace(endpoint) ? null : endpoint,
                    ["api_key_env"] = preset["key_env"]?.ToString() is { Length: > 0 } env ? env : null,
                    ["model"] = string.IsNullOrWhiteSpace(modelInput.Text) ? defaultModel : modelInput.Text.Trim(),
                    ["thinking"] = null,
                    ["key"] = k,
                };
                var res = await engine.PostAsync("/api/connections", payload);
                UpdatedRoles = res["roles"] as JsonArray ?? throw new InvalidOperationException("未收到保存结果，请重新检查设置。");
                UpdatedPresets = res["api_presets"] as JsonArray;
                Saved = true;
                saving = false;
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
                saving = false;
                body.IsEnabled = bottom.IsEnabled = true;
                saveBtn.Content = "保存";
            }
        };
        DockPanel.SetDock(saveBtn, Dock.Right);
        footer.Children.Add(cancelBtn);
        footer.Children.Add(saveBtn);
        bottom.Children.Add(footer);

        body.Children.Add(stack);
    }
}
