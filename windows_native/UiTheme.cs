using System.IO;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace AgyWorkbench;

public static class UiTheme
{
    public static bool IsLightTheme { get; private set; }
    public static event Action<bool>? ThemeChanged;

    private static SolidColorBrush MutableHex(string hex)
        => new((Color)ColorConverter.ConvertFromString(hex));

    private static Color ParseColor(string hex)
        => (Color)ColorConverter.ConvertFromString(hex);

    // 纯无彩色中性灰建筑级色阶（借鉴 AlignUI / Croli：彻底去除偏蓝灰脏感，支持深色纯黑曜石 ⇄ 浅色柔和纯白实时无闪切换）
    public static readonly SolidColorBrush PineRail = MutableHex("#0E0E0E");
    public static readonly SolidColorBrush PineActive = MutableHex("#202020");
    public static readonly SolidColorBrush LinenSidebar = MutableHex("#151515");
    public static readonly SolidColorBrush WarmPaper = MutableHex("#111111");

    public static readonly SolidColorBrush CardWhite = MutableHex("#1A1A1A");
    public static readonly SolidColorBrush CardSoft = MutableHex("#151515");
    public static readonly SolidColorBrush CardHover = MutableHex("#242424");
    public static readonly SolidColorBrush InputBg = MutableHex("#171717");

    public static readonly SolidColorBrush SurfaceTopBar = MutableHex("#111111");
    public static readonly SolidColorBrush SurfaceHeaderGlass = MutableHex("#F2111111");
    public static readonly SolidColorBrush SurfaceComposer = MutableHex("#181818");
    public static readonly SolidColorBrush SurfaceComposerBorder = MutableHex("#2A2A2A");
    public static readonly SolidColorBrush SurfaceUserBubble = MutableHex("#222222");
    public static readonly SolidColorBrush SurfaceChipHover = MutableHex("#1E1E1E");
    public static readonly SolidColorBrush ScrollThumbBg = MutableHex("#333333");
    public static readonly SolidColorBrush ScrollThumbHover = MutableHex("#525252");

    public static readonly SolidColorBrush LineBorder = MutableHex("#262626");
    public static readonly SolidColorBrush LineStrong = MutableHex("#3C3C3C");
    public static readonly SolidColorBrush TopRimBrush = MutableHex("#2E2E2E");

    // 黑白极简高反差主行动钮（深色态白底黑字 / 浅色态黑底白字）
    public static readonly SolidColorBrush PrimaryBtnBg = MutableHex("#F5F5F5");
    public static readonly SolidColorBrush PrimaryBtnHover = MutableHex("#FFFFFF");
    public static readonly SolidColorBrush PrimaryBtnFg = MutableHex("#121212");

    // 清晰三阶中性文字对比（深浅双模均严格满足 WCAG AA）
    public static readonly SolidColorBrush InkPrimary = MutableHex("#FAFAFA");
    public static readonly SolidColorBrush InkSecondary = MutableHex("#B4B4B4");
    public static readonly SolidColorBrush InkMuted = MutableHex("#7E7E7E");

    // 极简克制点睛色与中性统一语义体系（2026 统一度量衡：所有卡片/浮条/徽章底层均为纯中性灰，语义色仅用于 6px 状态圆点与小图标）
    public static readonly SolidColorBrush Spruce = MutableHex("#6366F1");
    public static readonly SolidColorBrush NebulaGradient = MutableHex("#222226");
    public static readonly SolidColorBrush SpruceHover = MutableHex("#818CF8");
    public static readonly SolidColorBrush SpruceSoft = MutableHex("#1B1B1F");

    public static readonly SolidColorBrush Emerald = MutableHex("#10B981");
    public static readonly SolidColorBrush EmeraldSoft = MutableHex("#1B1B1F");

    public static readonly SolidColorBrush Terracotta = MutableHex("#A78BFA");
    public static readonly SolidColorBrush TerracottaSoft = MutableHex("#1B1B1F");

    public static readonly SolidColorBrush Lagoon = MutableHex("#60A5FA");
    public static readonly SolidColorBrush LagoonSoft = MutableHex("#1B1B1F");

    public static readonly SolidColorBrush AmberText = MutableHex("#F59E0B");
    public static readonly SolidColorBrush AmberSoft = MutableHex("#1B1B1F");
    public static readonly SolidColorBrush AmberBorder = MutableHex("#2E2E34");

    public static readonly SolidColorBrush DangerText = MutableHex("#F87171");
    public static readonly SolidColorBrush DangerSoft = MutableHex("#211618");

    // 浮层与语义状态卡片深/浅双模动态画刷（100% 统一中性无彩系，绝不涂绿涂蓝涂棕）
    public static readonly SolidColorBrush PopupBg = MutableHex("#FC151518");
    public static readonly SolidColorBrush PopupBorder = MutableHex("#2E2E33");
    public static readonly SolidColorBrush CodeBlockBg = MutableHex("#141417");
    public static readonly SolidColorBrush EmeraldCardBg = MutableHex("#1A1A1D");
    public static readonly SolidColorBrush EmeraldCardBorder = MutableHex("#2B2B30");
    public static readonly SolidColorBrush LagoonCardBg = MutableHex("#1A1A1D");
    public static readonly SolidColorBrush LagoonCardBorder = MutableHex("#2B2B30");
    public static readonly SolidColorBrush SpruceCardBg = MutableHex("#1A1A1D");
    public static readonly SolidColorBrush SpruceCardBorder = MutableHex("#2E2E34");
    public static readonly SolidColorBrush DangerCardBg = MutableHex("#1D1618");
    public static readonly SolidColorBrush DangerCardBorder = MutableHex("#4B262E");

    public static readonly FontFamily BodyFont = new("Segoe UI, Microsoft YaHei UI");
    public static readonly FontFamily MonoFont = new("Cascadia Mono, Consolas, Microsoft YaHei UI");

    public static Color DynamicColor(string darkHex, string lightHex)
        => ParseColor(IsLightTheme ? lightHex : darkHex);

    public static SolidColorBrush DynamicBrush(string darkHex, string lightHex)
        => BrushHex(IsLightTheme ? lightHex : darkHex);

    public static void LoadSavedTheme(string dataDir)
    {
        try
        {
            string p = System.IO.Path.Combine(dataDir, "ui_theme.json");
            if (!File.Exists(p)) return;
            var obj = JsonNode.Parse(File.ReadAllText(p))?.AsObject();
            bool light = string.Equals(obj?["mode"]?.GetValue<string>(), "light", StringComparison.OrdinalIgnoreCase);
            SetLightTheme(light, persistDataDir: null);
        }
        catch { }
    }

    public static DynamicResourceExtension Dyn(string key) => new(key);

    /// <summary>
    /// 将当前主题画刷以冻结副本同步写入 Application.Resources，供 ControlTemplate / Style Setter 通过 DynamicResource 动态取色，
    /// 从而确保静态可变画刷绝不会被 WPF 模板密封过程意外 Freeze()。
    /// </summary>
    public static void SyncApplicationResources()
    {
        var app = Application.Current;
        if (app == null) return;
        var res = app.Resources;
        static SolidColorBrush Frozen(SolidColorBrush src)
        {
            var b = new SolidColorBrush(src.Color);
            b.Freeze();
            return b;
        }
        res["UiTheme.InkPrimary"] = Frozen(InkPrimary);
        res["UiTheme.InkSecondary"] = Frozen(InkSecondary);
        res["UiTheme.InkMuted"] = Frozen(InkMuted);
        res["UiTheme.InputBg"] = Frozen(InputBg);
        res["UiTheme.CardWhite"] = Frozen(CardWhite);
        res["UiTheme.CardSoft"] = Frozen(CardSoft);
        res["UiTheme.CardHover"] = Frozen(CardHover);
        res["UiTheme.PineActive"] = Frozen(PineActive);
        res["UiTheme.LineBorder"] = Frozen(LineBorder);
        res["UiTheme.LineStrong"] = Frozen(LineStrong);
        res["UiTheme.PrimaryBtnBg"] = Frozen(PrimaryBtnBg);
        res["UiTheme.PrimaryBtnHover"] = Frozen(PrimaryBtnHover);
        res["UiTheme.PrimaryBtnFg"] = Frozen(PrimaryBtnFg);
        res["UiTheme.DangerSoft"] = Frozen(DangerSoft);
        res["UiTheme.DangerText"] = Frozen(DangerText);
        res["UiTheme.LagoonSoft"] = Frozen(LagoonSoft);
        res["UiTheme.Spruce"] = Frozen(Spruce);
        res["UiTheme.FocusBorder"] = BrushHex(IsLightTheme ? "#A3A3A3" : "#525252");
    }

    public static void SetLightTheme(bool light, string? persistDataDir = null)
    {
        IsLightTheme = light;
        if (light)
        {
            PineRail.Color = ParseColor("#F2F2F2");
            PineActive.Color = ParseColor("#E8E8E8");
            LinenSidebar.Color = ParseColor("#F7F7F7");
            WarmPaper.Color = ParseColor("#FFFFFF");

            CardWhite.Color = ParseColor("#FFFFFF");
            CardSoft.Color = ParseColor("#F7F7F7");
            CardHover.Color = ParseColor("#EFEFEF");
            InputBg.Color = ParseColor("#F7F7F7");

            SurfaceTopBar.Color = ParseColor("#FFFFFF");
            SurfaceHeaderGlass.Color = ParseColor("#F2FFFFFF");
            SurfaceComposer.Color = ParseColor("#FFFFFF");
            SurfaceComposerBorder.Color = ParseColor("#E2E2E2");
            SurfaceUserBubble.Color = ParseColor("#F2F2F2");
            SurfaceChipHover.Color = ParseColor("#F3F3F3");
            ScrollThumbBg.Color = ParseColor("#D4D4D4");
            ScrollThumbHover.Color = ParseColor("#A3A3A3");

            LineBorder.Color = ParseColor("#E6E6E6");
            LineStrong.Color = ParseColor("#CCCCCC");
            TopRimBrush.Color = ParseColor("#E5E5E5");

            PrimaryBtnBg.Color = ParseColor("#171717");
            PrimaryBtnHover.Color = ParseColor("#2B2B2B");
            PrimaryBtnFg.Color = ParseColor("#FAFAFA");

            InkPrimary.Color = ParseColor("#171717");
            InkSecondary.Color = ParseColor("#525252");
            InkMuted.Color = ParseColor("#7B7B7B");

            Spruce.Color = ParseColor("#4F46E5");
            NebulaGradient.Color = ParseColor("#EFEFF2");
            SpruceHover.Color = ParseColor("#6366F1");
            SpruceSoft.Color = ParseColor("#F4F4F6");

            Emerald.Color = ParseColor("#059669");
            EmeraldSoft.Color = ParseColor("#F4F4F6");

            Terracotta.Color = ParseColor("#7C3AED");
            TerracottaSoft.Color = ParseColor("#F4F4F6");

            Lagoon.Color = ParseColor("#2563EB");
            LagoonSoft.Color = ParseColor("#F4F4F6");

            AmberText.Color = ParseColor("#D97706");
            AmberSoft.Color = ParseColor("#F4F4F6");
            AmberBorder.Color = ParseColor("#E2E2E6");

            DangerText.Color = ParseColor("#DC2626");
            DangerSoft.Color = ParseColor("#FDF2F3");

            PopupBg.Color = ParseColor("#FCFFFFFF");
            PopupBorder.Color = ParseColor("#E2E2E6");
            CodeBlockBg.Color = ParseColor("#F4F4F6");
            EmeraldCardBg.Color = ParseColor("#FFFFFF");
            EmeraldCardBorder.Color = ParseColor("#E2E2E6");
            LagoonCardBg.Color = ParseColor("#FFFFFF");
            LagoonCardBorder.Color = ParseColor("#E2E2E6");
            SpruceCardBg.Color = ParseColor("#F6F6F8");
            SpruceCardBorder.Color = ParseColor("#DCDCE2");
            DangerCardBg.Color = ParseColor("#FDF4F5");
            DangerCardBorder.Color = ParseColor("#F0C8CE");
        }
        else
        {
            PineRail.Color = ParseColor("#0E0E0E");
            PineActive.Color = ParseColor("#202020");
            LinenSidebar.Color = ParseColor("#151515");
            WarmPaper.Color = ParseColor("#111111");

            CardWhite.Color = ParseColor("#1A1A1A");
            CardSoft.Color = ParseColor("#151515");
            CardHover.Color = ParseColor("#242424");
            InputBg.Color = ParseColor("#171717");

            SurfaceTopBar.Color = ParseColor("#111111");
            SurfaceHeaderGlass.Color = ParseColor("#F2111111");
            SurfaceComposer.Color = ParseColor("#181818");
            SurfaceComposerBorder.Color = ParseColor("#2A2A2A");
            SurfaceUserBubble.Color = ParseColor("#222222");
            SurfaceChipHover.Color = ParseColor("#1E1E1E");
            ScrollThumbBg.Color = ParseColor("#333333");
            ScrollThumbHover.Color = ParseColor("#525252");

            LineBorder.Color = ParseColor("#262626");
            LineStrong.Color = ParseColor("#3C3C3C");
            TopRimBrush.Color = ParseColor("#2E2E2E");

            PrimaryBtnBg.Color = ParseColor("#F5F5F5");
            PrimaryBtnHover.Color = ParseColor("#FFFFFF");
            PrimaryBtnFg.Color = ParseColor("#121212");

            InkPrimary.Color = ParseColor("#FAFAFA");
            InkSecondary.Color = ParseColor("#B4B4B4");
            InkMuted.Color = ParseColor("#7E7E7E");

            Spruce.Color = ParseColor("#6366F1");
            NebulaGradient.Color = ParseColor("#222226");
            SpruceHover.Color = ParseColor("#818CF8");
            SpruceSoft.Color = ParseColor("#1B1B1F");

            Emerald.Color = ParseColor("#10B981");
            EmeraldSoft.Color = ParseColor("#1B1B1F");

            Terracotta.Color = ParseColor("#A78BFA");
            TerracottaSoft.Color = ParseColor("#1B1B1F");

            Lagoon.Color = ParseColor("#60A5FA");
            LagoonSoft.Color = ParseColor("#1B1B1F");

            AmberText.Color = ParseColor("#F59E0B");
            AmberSoft.Color = ParseColor("#1B1B1F");
            AmberBorder.Color = ParseColor("#2E2E34");

            DangerText.Color = ParseColor("#F87171");
            DangerSoft.Color = ParseColor("#211618");

            PopupBg.Color = ParseColor("#FC151518");
            PopupBorder.Color = ParseColor("#2E2E33");
            CodeBlockBg.Color = ParseColor("#141417");
            EmeraldCardBg.Color = ParseColor("#1A1A1D");
            EmeraldCardBorder.Color = ParseColor("#2B2B30");
            LagoonCardBg.Color = ParseColor("#1A1A1D");
            LagoonCardBorder.Color = ParseColor("#2B2B30");
            SpruceCardBg.Color = ParseColor("#1A1A1D");
            SpruceCardBorder.Color = ParseColor("#2E2E34");
            DangerCardBg.Color = ParseColor("#1D1618");
            DangerCardBorder.Color = ParseColor("#4B262E");
        }

        if (!string.IsNullOrWhiteSpace(persistDataDir))
        {
            try
            {
                Directory.CreateDirectory(persistDataDir);
                File.WriteAllText(System.IO.Path.Combine(persistDataDir, "ui_theme.json"),
                    new JsonObject { ["mode"] = light ? "light" : "dark" }.ToJsonString());
            }
            catch { }
        }
        SyncApplicationResources();
        ThemeChanged?.Invoke(light);
    }

    public static SolidColorBrush BrushHex(string hex)
    {
        var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
        brush.Freeze();
        return brush;
    }

    public static LinearGradientBrush MakeLinear(string startHex, string endHex, double angleDeg)
    {
        var start = (Color)ColorConverter.ConvertFromString(startHex);
        var end = (Color)ColorConverter.ConvertFromString(endHex);
        var b = new LinearGradientBrush(start, end, angleDeg);
        b.Freeze();
        return b;
    }

    public static TextBox CreateInput(string placeholder, bool multiline = false)
    {
        var tb = new TextBox
        {
            FontFamily = BodyFont,
            FontSize = 12.2,
            Foreground = InkPrimary,
            CaretBrush = InkPrimary,
            Background = InputBg,
            BorderBrush = LineBorder,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(9, 6, 9, 6),
            AcceptsReturn = multiline,
            TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
            VerticalScrollBarVisibility = multiline ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled,
            VerticalContentAlignment = multiline ? VerticalAlignment.Top : VerticalAlignment.Center,
            Tag = placeholder,
        };
        var tpl = new ControlTemplate(typeof(TextBox));
        var bd = new FrameworkElementFactory(typeof(Border));
        bd.Name = "bd";
        bd.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        bd.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
        bd.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Control.BorderThicknessProperty));
        bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
        var grid = new FrameworkElementFactory(typeof(Grid));
        var ph = new FrameworkElementFactory(typeof(TextBlock));
        ph.Name = "ph";
        ph.SetValue(TextBlock.TextProperty, new TemplateBindingExtension(FrameworkElement.TagProperty));
        ph.SetResourceReference(TextBlock.ForegroundProperty, "UiTheme.InkMuted");
        ph.SetValue(TextBlock.FontSizeProperty, 11.8);
        ph.SetValue(FrameworkElement.MarginProperty, new Thickness(11, 6, 9, 6));
        ph.SetValue(UIElement.IsHitTestVisibleProperty, false);
        ph.SetValue(FrameworkElement.VerticalAlignmentProperty, multiline ? VerticalAlignment.Top : VerticalAlignment.Center);
        ph.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        ph.SetValue(UIElement.VisibilityProperty, Visibility.Collapsed);
        var host = new FrameworkElementFactory(typeof(ScrollViewer));
        host.Name = "PART_ContentHost";
        host.SetValue(FrameworkElement.MarginProperty, new Thickness(2, 0, 2, 0));
        grid.AppendChild(ph);
        grid.AppendChild(host);
        bd.AppendChild(grid);
        tpl.VisualTree = bd;

        var emptyTrig = new Trigger { Property = TextBox.TextProperty, Value = "" };
        emptyTrig.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Visible, "ph"));
        tpl.Triggers.Add(emptyTrig);
        var focusTrig = new Trigger { Property = UIElement.IsKeyboardFocusedProperty, Value = true };
        focusTrig.Setters.Add(new Setter(Border.BorderBrushProperty, Dyn("UiTheme.FocusBorder"), "bd"));
        tpl.Triggers.Add(focusTrig);
        tb.Template = tpl;
        return tb;
    }

    // Shared list item surface. Use dynamic resources in templates so changing theme never freezes global brushes.
    internal static Button RowButton(string name)
    {
        var button = new Button
        {
            Background = Brushes.Transparent, Cursor = System.Windows.Input.Cursors.Hand,
            BorderThickness = new Thickness(1), BorderBrush = Brushes.Transparent,
            MinHeight = 42, Padding = new Thickness(10, 6, 10, 6), FocusVisualStyle = null, Template = RowTemplate
        };
        System.Windows.Automation.AutomationProperties.SetName(button, name);
        return button;
    }

    internal static readonly ControlTemplate RowTemplate = MakeRowTemplate();

    private static ControlTemplate MakeRowTemplate()
    {
        var border = new FrameworkElementFactory(typeof(Border), "frame");
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(7));
        border.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        border.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));
        var content = new FrameworkElementFactory(typeof(ContentPresenter));
        content.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(content);
        var template = new ControlTemplate(typeof(System.Windows.Controls.Primitives.ButtonBase)) { VisualTree = border };
        void Add(DependencyProperty property, DependencyProperty dest, string key)
        {
            var t = new Trigger { Property = property, Value = true };
            t.Setters.Add(new Setter(dest, Dyn(key), "frame"));
            template.Triggers.Add(t);
        }
        Add(UIElement.IsMouseOverProperty, Border.BackgroundProperty, "UiTheme.CardHover");
        Add(System.Windows.Controls.Primitives.ButtonBase.IsPressedProperty, Border.BackgroundProperty, "UiTheme.LineStrong");
        Add(UIElement.IsKeyboardFocusedProperty, Border.BorderBrushProperty, "UiTheme.InkMuted");
        return template;
    }

    public static Button CreatePillButton(string text, bool primary = false, bool lagoon = false, bool quiet = false, bool danger = false)
    {
        // 统一按钮三阶视觉度量衡：主行动钮（高反差黑白）/ 次级中性钮（含历史 lagoon 统一收归中性）/ 幽灵透明钮 / 危险操作钮
        Brush bg = primary ? PrimaryBtnBg : danger ? DangerSoft : quiet ? Brushes.Transparent : CardWhite;
        Brush fg = primary ? PrimaryBtnFg : danger ? DangerText : InkPrimary;
        Brush border = primary ? PrimaryBtnBg : danger ? DangerCardBorder : quiet ? Brushes.Transparent : LineBorder;

        var btn = new Button
        {
            Content = StripDecorativeEmoji(text),
            FontFamily = BodyFont,
            FontSize = 12.2,
            FontWeight = primary ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = fg,
            Background = bg,
            BorderBrush = border,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 5.5, 12, 5.5),
            Cursor = System.Windows.Input.Cursors.Hand,
            FocusVisualStyle = null,
        };

        var template = new ControlTemplate(typeof(Button));
        var bd = new FrameworkElementFactory(typeof(Border));
        bd.Name = "bd";
        bd.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        bd.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
        bd.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Control.BorderThicknessProperty));
        bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
        bd.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));

        var cp = new FrameworkElementFactory(typeof(ContentPresenter));
        cp.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        cp.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        bd.AppendChild(cp);
        template.VisualTree = bd;

        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Border.BackgroundProperty,
            primary ? Dyn("UiTheme.PrimaryBtnHover") : danger ? Dyn("UiTheme.DangerSoft") : Dyn("UiTheme.CardHover"), "bd"));
        hover.Setters.Add(new Setter(Border.BorderBrushProperty,
            primary ? Dyn("UiTheme.PrimaryBtnHover") : danger ? Dyn("UiTheme.DangerText") : (quiet ? Brushes.Transparent : Dyn("UiTheme.LineStrong")), "bd"));
        template.Triggers.Add(hover);

        var keyboardFocus = new Trigger { Property = UIElement.IsKeyboardFocusedProperty, Value = true };
        keyboardFocus.Setters.Add(new Setter(Border.BorderBrushProperty, Dyn("UiTheme.InkMuted"), "bd"));
        template.Triggers.Add(keyboardFocus);
        var disabled = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
        disabled.Setters.Add(new Setter(UIElement.OpacityProperty, 0.42, "bd"));
        template.Triggers.Add(disabled);

        btn.Template = template;
        btn.UseLayoutRounding = true;
        btn.SnapsToDevicePixels = true;
        var pressScale = new ScaleTransform(1.0, 1.0);
        btn.RenderTransformOrigin = new Point(0.5, 0.5);
        btn.RenderTransform = pressScale;
        btn.PreviewMouseLeftButtonDown += (_, _) =>
        {
            if (SystemParameters.ClientAreaAnimation) UiMotion.AnimateScale(pressScale, 0.976, 75);
        };
        btn.PreviewMouseLeftButtonUp += (_, _) => UiMotion.AnimateScale(pressScale, 1.0, 150);
        btn.MouseLeave += (_, _) => UiMotion.AnimateScale(pressScale, 1.0, 130);
        return btn;
    }

    /// <summary>
    /// 统一矢量图标库（取代模糊/单色线条的 Windows 系统 Emoji，保持高分屏锐利与配色一致）。
    /// </summary>
    public static FrameworkElement CreateVectorIcon(string iconKey, Brush brush, double size = 13.5)
    {
        (string geo, bool filled) = iconKey switch
        {
            "phone" => ("M3.2,2.5 C2.7,2.5 2.3,2.9 2.3,3.5 C2.3,9.1 6.9,13.7 12.5,13.7 C13.1,13.7 13.5,13.3 13.5,12.8 L13.5,10.6 C13.5,10.1 13.1,9.7 12.6,9.7 L10.3,9.7 C9.9,9.7 9.6,9.9 9.4,10.2 L8.7,11.1 C7.1,10.3 5.7,8.9 4.9,7.3 L5.8,6.6 C6.1,6.4 6.3,6.1 6.3,5.7 L6.3,3.4 C6.3,2.9 5.9,2.5 5.4,2.5 Z", false),
            "expand" => ("M9.6,2.4 L13.6,2.4 L13.6,6.4 M13.4,2.6 L9.0,7.0 M6.4,13.6 L2.4,13.6 L2.4,9.6 M2.6,13.4 L7.0,9.0", false),
            "tuck" => ("M13.2,2.8 L7.4,8.6 M11.0,8.6 L7.4,8.6 L7.4,5.0 M3.0,10.6 L3.0,13.0 L5.4,13.0", false),
            "palette" => ("M8,1.8 A6.2,6.2 0 1 0 11.4,13.2 C10.6,13.7 9.6,13.1 9.6,12.2 C9.6,11.4 10.2,10.8 11.0,10.8 L12.3,10.8 A2.0,2.0 0 0 0 14.2,8.6 A6.2,6.2 0 0 0 8,1.8 Z M5.3,6.6 A0.75,0.75 0 1 0 5.3,6.59 M8.0,4.8 A0.75,0.75 0 1 0 8.0,4.79 M10.8,6.6 A0.75,0.75 0 1 0 10.8,6.59", false),
            "mic" => ("M8,1.8 A2.3,2.3 0 0 1 10.3,4.1 L10.3,7.7 A2.3,2.3 0 0 1 5.7,7.7 L5.7,4.1 A2.3,2.3 0 0 1 8,1.8 Z M3.5,7.4 A4.5,4.5 0 0 0 12.5,7.4 M8,11.9 L8,14.2 M5.6,14.2 L10.4,14.2", false),
            "planet" => ("M8,4.2 A3.8,3.8 0 1 0 8,11.8 A3.8,3.8 0 1 0 8,4.2 Z M1.6,9.2 C4.2,11.1 11.8,7.1 14.4,6.4", false),
            "layers" => ("M8,2.2 L14,5.5 L8,8.8 L2,5.5 Z M2,8.5 L8,11.8 L14,8.5 M2,11.3 L8,14.3 L14,11.3", false),
            "team" => ("M5.5,7.2 A2.3,2.3 0 1 0 5.5,2.6 A2.3,2.3 0 1 0 5.5,7.2 Z M1.8,13.4 C1.8,10.9 3.4,9.6 5.5,9.6 C7.6,9.6 9.2,10.9 9.2,13.4 M11,7.5 A1.9,1.9 0 1 0 11,3.7 M10.2,9.8 C12.2,9.9 13.8,11 14,13.4", false),
            "paperclip" => ("M12.4,6.7 L6.7,12.4 A2.6,2.6 0 0 1 3.0,8.7 L9.3,2.4 A1.8,1.8 0 0 1 11.8,4.9 L5.7,11.0 A1.0,1.0 0 0 1 4.3,9.6 L9.6,4.3", false),
            "globe" => ("M8,1.8 A6.2,6.2 0 1 0 8,14.2 A6.2,6.2 0 1 0 8,1.8 Z M2,8 L14,8 M8,1.8 C9.9,3.8 9.9,12.2 8,14.2 M8,1.8 C6.1,3.8 6.1,12.2 8,14.2", false),
            "monitor" => ("M2,3.2 A1.2,1.2 0 0 1 3.2,2 L12.8,2 A1.2,1.2 0 0 1 14,3.2 L14,10 A1.2,1.2 0 0 1 12.8,11.2 L3.2,11.2 A1.2,1.2 0 0 1 2,10 Z M5.4,14 L10.6,14 M8,11.2 L8,14", false),
            "sparkles" => ("M8,1.2 L9.5,6.2 L14.5,7.7 L9.5,9.2 L8,14.2 L6.5,9.2 L1.5,7.7 L6.5,6.2 Z", true),
            "shield" => ("M8,1.8 L13.2,4.0 L13.2,7.9 C13.2,11.2 10.9,13.5 8,14.5 C5.1,13.5 2.8,11.2 2.8,7.9 L2.8,4.0 Z", false),
            "cpu" => ("M4.8,4.8 L11.2,4.8 L11.2,11.2 L4.8,11.2 Z M6.5,1.8 L6.5,4.8 M9.5,1.8 L9.5,4.8 M6.5,11.2 L6.5,14.2 M9.5,11.2 L9.5,14.2 M1.8,6.5 L4.8,6.5 M1.8,9.5 L4.8,9.5 M11.2,6.5 L14.2,6.5 M11.2,9.5 L14.2,9.5", false),
            "copy" => ("M5.5,5.5 L12.5,5.5 A1,1 0 0 1 13.5,6.5 L13.5,13 A1,1 0 0 1 12.5,14 L5.5,14 A1,1 0 0 1 4.5,13 L4.5,6.5 A1,1 0 0 1 5.5,5.5 Z M3,10.5 L2.5,10.5 A1,1 0 0 1 1.5,9.5 L1.5,3 A1,1 0 0 1 2.5,2 L9.5,2 A1,1 0 0 1 10.5,3 L10.5,3.5", false),
            "edit" => ("M11.3,2.3 L13.7,4.7 L5.2,13.2 L2.2,13.8 L2.8,10.8 Z M9.4,4.2 L11.8,6.6", false),
            "refresh" => ("M13.3,7.7 A5.3,5.3 0 1 1 11.7,4.1 M12.2,1.9 L12.2,4.8 L9.3,4.8", false),
            "stop" => ("M4,4 L12,4 L12,12 L4,12 Z", true),
            "send" => ("M8,13 L8,3 M4.2,6.8 L8,3 L11.8,6.8", false),
            "queue" => ("M2.5,4.2 L10.5,4.2 M2.5,8 L8.5,8 M2.5,11.8 L7.5,11.8 M11.8,8.4 L11.8,13.6 M9.5,11.2 L11.8,13.6 L14.1,11.2", false),
            "info" => ("M8,1.8 A6.2,6.2 0 1 0 8,14.2 A6.2,6.2 0 1 0 8,1.8 Z M8,7.1 L8,11.2 M8,4.7 L8,5.1", false),
            "check" => ("M3,8.3 L6.4,11.7 L13.2,4.5", false),
            "alert" => ("M8,2.2 L14.2,13.2 L1.8,13.2 Z M8,6.3 L8,9.4 M8,11.2 L8,11.6", false),
            "plus" => ("M8,3 L8,13 M3,8 L13,8", false),
            "trash" => ("M3,4.5 L13,4.5 M5.5,4.5 L5.5,3 A0.8,0.8 0 0 1 6.3,2.2 L9.7,2.2 A0.8,0.8 0 0 1 10.5,3 L10.5,4.5 M4.3,4.5 L5,13.2 A1,1 0 0 0 6,14 L10,14 A1,1 0 0 0 11,13.2 L11.7,4.5", false),
            "broom" => ("M2.5,13.5 L6.5,9.5 M5.4,8.4 L11.8,2 L14,4.2 L7.6,10.6 Z M3.2,10.8 L5.2,12.8", false),
            "bolt" => ("M9,1.8 L3.2,9 L7.8,9 L6.8,14.2 L12.8,7 L8.2,7 Z", false),
            "plug" => ("M6,2 L6,5.5 M10,2 L10,5.5 M4,5.5 L12,5.5 L12,8.5 A4,4 0 0 1 4,8.5 Z M8,12.5 L8,14.5", false),
            "clock" => ("M8,2 A6,6 0 1 0 8,14 A6,6 0 1 0 8,2 Z M8,4.6 L8,8.2 L10.6,9.8", false),
            "brain" => ("M6.2,3 A2.3,2.3 0 0 0 3.5,5.3 A2.2,2.2 0 0 0 3.2,9.2 A2.3,2.3 0 0 0 6.5,12.8 L8,12.8 L8,3 Z M9.8,3 A2.3,2.3 0 0 1 12.5,5.3 A2.2,2.2 0 0 1 12.8,9.2 A2.3,2.3 0 0 1 9.5,12.8 L8,12.8 L8,3 Z", false),
            "list" => ("M3,4.2 L13,4.2 M3,8 L13,8 M3,11.8 L9.5,11.8", false),
            "settings" => ("M8,5.4 A2.6,2.6 0 1 0 8,10.6 A2.6,2.6 0 1 0 8,5.4 Z M8,2 L8,3.6 M8,12.4 L8,14 M2,8 L3.6,8 M12.4,8 L14,8 M3.8,3.8 L5,5 M11,11 L12.2,12.2 M12.2,3.8 L11,5 M5,11 L3.8,12.2", false),
            "message" => ("M2.5,3.2 A1.2,1.2 0 0 1 3.7,2 L12.3,2 A1.2,1.2 0 0 1 13.5,3.2 L13.5,10 A1.2,1.2 0 0 1 12.3,11.2 L6.5,11.2 L3.2,14 L3.2,11.2 A1.2,1.2 0 0 1 2.5,10 Z", false),
            "search" => ("M7.2,2.2 A5,5 0 1 0 7.2,12.2 A5,5 0 1 0 7.2,2.2 Z M11,11 L14,14", false),
            "command" => ("M5.5,5.5 L10.5,5.5 L10.5,10.5 L5.5,10.5 Z M5.5,5.5 A1.8,1.8 0 1 1 3.7,3.7 A1.8,1.8 0 0 1 5.5,5.5 M10.5,5.5 A1.8,1.8 0 1 1 12.3,3.7 A1.8,1.8 0 0 1 10.5,5.5 M5.5,10.5 A1.8,1.8 0 1 1 3.7,12.3 A1.8,1.8 0 0 1 5.5,10.5 M10.5,10.5 A1.8,1.8 0 1 1 12.3,12.3 A1.8,1.8 0 0 1 10.5,10.5", false),
            "folder" => ("M2,4.2 A1.2,1.2 0 0 1 3.2,3 L6.5,3 L8,4.6 L12.8,4.6 A1.2,1.2 0 0 1 14,5.8 L14,12 A1.2,1.2 0 0 1 12.8,13.2 L3.2,13.2 A1.2,1.2 0 0 1 2,12 Z", false),
            "code" => ("M5.5,4.2 L2,8 L5.5,11.8 M10.5,4.2 L14,8 L10.5,11.8 M9,3 L7,13", false),
            "terminal" => ("M2.5,3.2 A1.2,1.2 0 0 1 3.7,2 L12.3,2 A1.2,1.2 0 0 1 13.5,3.2 L13.5,12.8 A1.2,1.2 0 0 1 12.3,14 L3.7,14 A1.2,1.2 0 0 1 2.5,12.8 Z M5,6.2 L7.2,8.2 L5,10.2 M8.4,10.2 L11.2,10.2", false),
            "workflow" => ("M3,3.5 A1.5,1.5 0 1 0 3,6.5 A1.5,1.5 0 1 0 3,3.5 M13,3.5 A1.5,1.5 0 1 0 13,6.5 A1.5,1.5 0 1 0 13,3.5 M8,10.5 A1.5,1.5 0 1 0 8,13.5 A1.5,1.5 0 1 0 8,10.5 M4.5,5 L11.5,5 M8,5 L8,10.5", false),
            "sliders" => ("M2.5,4.2 L13.5,4.2 M2.5,8 L13.5,8 M2.5,11.8 L13.5,11.8 M5.5,2.7 L5.5,5.7 M10.5,6.5 L10.5,9.5 M6.8,10.3 L6.8,13.3", false),
            "panel" => ("M2.5,3.2 A1.2,1.2 0 0 1 3.7,2 L12.3,2 A1.2,1.2 0 0 1 13.5,3.2 L13.5,12.8 A1.2,1.2 0 0 1 12.3,14 L3.7,14 A1.2,1.2 0 0 1 2.5,12.8 Z M6.2,2 L6.2,14", false),
            "image" => ("M2.5,3.5 A1.2,1.2 0 0 1 3.7,2.3 L12.3,2.3 A1.2,1.2 0 0 1 13.5,3.5 L13.5,12.5 A1.2,1.2 0 0 1 12.3,13.7 L3.7,13.7 A1.2,1.2 0 0 1 2.5,12.5 Z M5.5,6.2 A1,1 0 1 0 5.5,6.3 M3,11.5 L6.8,8.2 L9.5,10.6 L11.2,9.1 L13.2,11.2", false),
            "dots" => ("M4,8 A0.9,0.9 0 1 0 4,8.1 M8,8 A0.9,0.9 0 1 0 8,8.1 M12,8 A0.9,0.9 0 1 0 12,8.1", true),
            "sun" => ("M8,4.6 A3.4,3.4 0 1 0 8,11.4 A3.4,3.4 0 1 0 8,4.6 Z M8,1.5 L8,2.9 M8,13.1 L8,14.5 M1.5,8 L2.9,8 M13.1,8 L14.5,8 M3.4,3.4 L4.4,4.4 M11.6,11.6 L12.6,12.6 M12.6,3.4 L11.6,4.4 M4.4,11.6 L3.4,12.6", false),
            "moon" => ("M12.6,10.2 A5.4,5.4 0 1 1 6.2,2.6 A4.3,4.3 0 0 0 12.6,10.2 Z", false),
            "key" => ("M5.6,10.4 A3.2,3.2 0 1 1 5.6,4.0 A3.2,3.2 0 1 1 5.6,10.4 Z M8.3,7.2 L14.2,7.2 M11.8,7.2 L11.8,9.6 M14.0,7.2 L14.0,9.2", false),
            "file" => ("M4,2 L9.5,2 L13,5.5 L13,13 A1,1 0 0 1 12,14 L4,14 A1,1 0 0 1 3,13 L3,3 A1,1 0 0 1 4,2 Z M9.5,2 L9.5,5.5 L13,5.5", false),
            "download" => ("M8,2.2 L8,10.5 M4.6,7.4 L8,10.8 L11.4,7.4 M2.6,13.2 L13.4,13.2", false),
            "lock" => ("M4,7.2 L12,7.2 A1.2,1.2 0 0 1 13.2,8.4 L13.2,13 A1.2,1.2 0 0 1 12,14.2 L4,14.2 A1.2,1.2 0 0 1 2.8,13 L2.8,8.4 A1.2,1.2 0 0 1 4,7.2 Z M5.2,7.2 L5.2,5.0 A2.8,2.8 0 0 1 10.8,5.0 L10.8,7.2", false),
            "play" => ("M4.5,2.8 L13.2,8.0 L4.5,13.2 Z", true),
            "video" => ("M2,4.2 A1.2,1.2 0 0 1 3.2,3 L9.6,3 A1.2,1.2 0 0 1 10.8,4.2 L10.8,11.8 A1.2,1.2 0 0 1 9.6,13 L3.2,13 A1.2,1.2 0 0 1 2,11.8 Z M10.8,6.4 L14.2,4.2 L14.2,11.8 L10.8,9.6 Z", false),
            "eye-off" => ("M2.2,2.2 L13.8,13.8 M6.4,6.4 A2.3,2.3 0 0 0 9.6,9.6 M2.0,8.0 C3.4,5.4 5.5,4.2 8.0,4.2 C9.0,4.2 9.9,4.4 10.7,4.8 M14.0,8.0 C12.8,10.2 10.8,11.8 8.0,11.8 C6.8,11.8 5.7,11.5 4.8,11.0", false),
            "link" => ("M6.5,9.5 L9.5,6.5 M4.5,11.5 A2.6,2.6 0 0 1 4.5,7.8 L6.2,6.1 A2.6,2.6 0 0 1 9.9,6.1 M11.5,4.5 A2.6,2.6 0 0 1 11.5,8.2 L9.8,9.9 A2.6,2.6 0 0 1 6.1,9.9", false),
            "users" => ("M5.6,7.0 A2.2,2.2 0 1 0 5.6,2.6 A2.2,2.2 0 1 0 5.6,7.0 Z M1.8,13.4 C1.8,10.9 3.4,9.6 5.6,9.6 C7.8,9.6 9.4,10.9 9.4,13.4 M11.0,7.2 A1.8,1.8 0 1 0 11.0,3.6 M10.2,9.8 C12.2,9.9 13.8,11.0 14.0,13.4", false),
            _ => ("M8,2 L9.6,6.4 L14,8 L9.6,9.6 L8,14 L6.4,9.6 L2,8 L6.4,6.4 Z", true),
        };

        var p = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse(geo),
            Stretch = Stretch.Uniform,
            Width = size,
            Height = size,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            SnapsToDevicePixels = false,
        };
        if (filled)
        {
            p.Fill = brush;
        }
        else
        {
            p.Stroke = brush;
            p.StrokeThickness = 1.5;
            p.StrokeStartLineCap = PenLineCap.Round;
            p.StrokeEndLineCap = PenLineCap.Round;
            p.StrokeLineJoin = PenLineJoin.Round;
        }
        return p;
    }

    /// <summary>
    /// 2026 Apple / Linear 极简状态小点标签：用一枚 6px 圆点 + 克制灰色小字表达「已安装 / 已导入 / 在线」，彻底告别整片绿框绿底。
    /// </summary>
    public static StackPanel CreateStatusDotLabel(string text, Brush dotBrush, Brush? textBrush = null, double fontSize = 11.2)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        sp.Children.Add(new System.Windows.Shapes.Ellipse
        {
            Width = 6,
            Height = 6,
            Fill = dotBrush,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 5.5, 0),
        });
        sp.Children.Add(new TextBlock
        {
            Text = text,
            FontFamily = BodyFont,
            FontSize = fontSize,
            Foreground = textBrush ?? InkSecondary,
            VerticalAlignment = VerticalAlignment.Center,
        });
        return sp;
    }

    public static StackPanel CreateIconText(string iconKey, string text, Brush? iconBrush = null, Brush? textBrush = null, double iconSize = 13, double fontSize = 12.2, FontWeight? weight = null)
    {
        var fg = textBrush ?? InkPrimary;
        var sp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var ico = CreateVectorIcon(iconKey, iconBrush ?? fg, iconSize);
        ico.Margin = new Thickness(0, 0, 5.5, 0);
        sp.Children.Add(ico);
        sp.Children.Add(new TextBlock
        {
            Text = text,
            FontFamily = BodyFont,
            FontSize = fontSize,
            FontWeight = weight ?? FontWeights.Normal,
            Foreground = fg,
            VerticalAlignment = VerticalAlignment.Center,
        });
        return sp;
    }

    /// <summary>
    /// 清理提示条、按钮与标签前缀里杂乱的彩色系统 Emoji，保持高分屏极简排版一致。
    /// </summary>
    public static string StripDecorativeEmoji(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        string s = text;
        string[] prefixes =
        {
            "🎙 ", "🎙", "🎤 ", "🎤", "🚀 ", "🚀", "⚡ ", "⚡", "✨ ", "✨", "🔥 ", "🔥",
            "🎯 ", "🎯", "🛡️ ", "🛡 ", "🌐 ", "🌐", "✅ ", "✅", "⚠️ ", "⚠ ", "📁 ", "📁",
            "📂 ", "📂", "🔍 ", "🔍", "🔒 ", "🔒", "📄 ", "📄", "🔄 ", "🔄", "✦ ", "🎉 ", "🎉",
            "💡 ", "💡", "🧠 ", "🧠", "🖥️ ", "🖥 ", "📞 ", "📞", "🎨 ", "🎨", "⏳ ", "⏳", "⌛ ", "⌛", "📋 ", "📋"
        };
        bool changed = true;
        while (changed)
        {
            changed = false;
            string trimmed = s.TrimStart();
            foreach (string p in prefixes)
            {
                if (trimmed.StartsWith(p, StringComparison.Ordinal))
                {
                    s = trimmed[p.Length..].TrimStart();
                    changed = true;
                    break;
                }
            }
        }
        return s;
    }

    /// <summary>
    /// 2026 统一徽章规范：全站徽章一律使用纯净中性底 + 1px 细边框；若传入语义色（绿/琥珀/红），仅以一枚 5.5px 状态小圆点呈现，绝不把整块标签涂绿涂蓝涂紫。
    /// </summary>
    public static Border CreateBadge(string text, Brush bg, Brush fg, Brush? border = null)
    {
        string cleanText = StripDecorativeEmoji(text);
        Brush? dotBrush = ReferenceEquals(fg, Emerald) ? Emerald
            : ReferenceEquals(fg, AmberText) ? AmberText
            : ReferenceEquals(fg, DangerText) ? DangerText
            : null;
        bool isDanger = ReferenceEquals(fg, DangerText);

        UIElement child;
        if (dotBrush != null)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            sp.Children.Add(new System.Windows.Shapes.Ellipse
            {
                Width = 5.5,
                Height = 5.5,
                Fill = dotBrush,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 5, 0),
            });
            sp.Children.Add(new TextBlock
            {
                Text = cleanText,
                FontFamily = BodyFont,
                FontSize = 10.8,
                FontWeight = FontWeights.Medium,
                Foreground = isDanger ? DangerText : InkSecondary,
                VerticalAlignment = VerticalAlignment.Center,
            });
            child = sp;
        }
        else
        {
            child = new TextBlock
            {
                Text = cleanText,
                FontFamily = BodyFont,
                FontSize = 10.8,
                FontWeight = FontWeights.Medium,
                Foreground = InkSecondary,
                VerticalAlignment = VerticalAlignment.Center,
            };
        }

        return new Border
        {
            Background = isDanger ? DangerSoft : CardSoft,
            BorderBrush = isDanger ? DangerCardBorder : LineBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(7.5, 2.5, 7.5, 2.5),
            VerticalAlignment = VerticalAlignment.Center,
            Child = child,
        };
    }

    public static TextBox CreateInputBox(string placeholder = "", bool multiline = false)
    {
        var tb = new TextBox
        {
            FontFamily = BodyFont,
            FontSize = 12.6,
            Foreground = InkPrimary,
            CaretBrush = InkPrimary,
            Background = InputBg,
            BorderBrush = LineBorder,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 6.5, 10, 6.5),
            AcceptsReturn = multiline,
            TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
            Tag = placeholder,
        };
        const string roundedTbXaml = """
            <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                             xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                             TargetType="TextBox">
              <Border x:Name="bd"
                      Background="{TemplateBinding Background}"
                      BorderBrush="{TemplateBinding BorderBrush}"
                      BorderThickness="{TemplateBinding BorderThickness}"
                      CornerRadius="8">
                <ScrollViewer x:Name="PART_ContentHost" Margin="2,0,2,0" VerticalAlignment="Top"/>
              </Border>
              <ControlTemplate.Triggers>
                <Trigger Property="IsKeyboardFocusWithin" Value="True">
                  <Setter TargetName="bd" Property="BorderBrush" Value="#525A73"/>
                </Trigger>
              </ControlTemplate.Triggers>
            </ControlTemplate>
            """;
        tb.Template = (ControlTemplate)System.Windows.Markup.XamlReader.Parse(roundedTbXaml);
        return tb;
    }

    private static readonly Regex InlineMarkdownRegex = new(@"(`[^`\r\n]+`|\*\*[^*\r\n]+\*\*)", RegexOptions.Compiled);
    private static readonly Regex NumberedListRegex = new(@"^(\d+[\.\、])\s+(.*)$", RegexOptions.Compiled);

    /// <summary>
    /// Pure native WPF rich Markdown block renderer (headings, bold, inline code, fenced code blocks, lists, blockquotes).
    /// </summary>
    private static ControlTemplate? _framelessTextTemplate;

    private static ControlTemplate GetFramelessTextTemplate()
    {
        if (_framelessTextTemplate != null) return _framelessTextTemplate;
        const string xaml = """
            <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                             xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <ScrollViewer x:Name="PART_ContentHost"
                            Focusable="False"
                            Background="Transparent"
                            BorderThickness="0"
                            Padding="0"
                            Margin="0"
                            HorizontalScrollBarVisibility="Disabled"
                            VerticalScrollBarVisibility="Disabled"/>
            </ControlTemplate>
            """;
        _framelessTextTemplate = (ControlTemplate)System.Windows.Markup.XamlReader.Parse(xaml);
        return _framelessTextTemplate;
    }

    private static void AttachWheelPassthrough(UIElement ctrl)
    {
        // 若外层未在 Preview 阶段接管滚轮，则将未处理的滚轮事件冒泡给父级 ScrollViewer，杜绝只读选字框吞掉滚轮
        ctrl.PreviewMouseWheel += (s, e) =>
        {
            if (e.Handled) return;
            if (s is DependencyObject dep)
            {
                var parent = VisualTreeHelper.GetParent(dep);
                while (parent != null && parent is not UIElement)
                {
                    parent = VisualTreeHelper.GetParent(parent);
                }
                if (parent is UIElement parentEl)
                {
                    e.Handled = true;
                    var bubbled = new System.Windows.Input.MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta)
                    {
                        RoutedEvent = UIElement.MouseWheelEvent,
                        Source = s,
                    };
                    parentEl.RaiseEvent(bubbled);
                }
            }
        };
    }

    /// <summary>
    /// 创建零边框、零聚焦框、支持自由拖拽划词与 Ctrl+C 复制的只读文本控件（适用于用户消息气泡、流式正文、思考过程与代码块）。
    /// </summary>
    public static TextBox CreateSelectableTextBox(
        string? text,
        Brush foreground,
        double fontSize = 13.8,
        double lineHeight = 0,
        FontFamily? fontFamily = null)
    {
        double lh = lineHeight > 0 ? lineHeight : Math.Round(fontSize * 1.56);
        var tb = new TextBox
        {
            Text = text ?? "",
            IsReadOnly = true,
            IsReadOnlyCaretVisible = false,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            Background = Brushes.Transparent,
            BorderBrush = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            Margin = new Thickness(0),
            FontFamily = fontFamily ?? BodyFont,
            FontSize = fontSize,
            Foreground = foreground,
            SelectionBrush = BrushHex(IsLightTheme ? "#2563EB" : "#60A5FA"),
            SelectionOpacity = IsLightTheme ? 0.24 : 0.34,
            Cursor = System.Windows.Input.Cursors.IBeam,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Template = GetFramelessTextTemplate(),
        };
        TextBlock.SetLineHeight(tb, lh);
        TextBlock.SetLineStackingStrategy(tb, LineStackingStrategy.BlockLineHeight);
        AttachWheelPassthrough(tb);

        var cm = new ContextMenu
        {
            Background = PopupBg,
            Foreground = InkPrimary,
            BorderBrush = PopupBorder,
        };
        var miCopySel = new MenuItem { Header = "复制选中内容", Foreground = InkPrimary };
        miCopySel.Click += (_, _) =>
        {
            string sel = tb.SelectedText;
            if (!string.IsNullOrEmpty(sel))
            {
                try { Clipboard.SetText(sel); } catch { }
            }
        };
        var miCopyAll = new MenuItem { Header = "复制整段", Foreground = InkPrimary };
        miCopyAll.Click += (_, _) =>
        {
            try { Clipboard.SetText(tb.Text ?? ""); } catch { }
        };
        var miSelectAll = new MenuItem { Header = "全选", Foreground = InkSecondary };
        miSelectAll.Click += (_, _) => tb.SelectAll();
        cm.Opened += (_, _) =>
        {
            miCopySel.IsEnabled = !string.IsNullOrEmpty(tb.SelectedText);
        };
        cm.Items.Add(miCopySel);
        cm.Items.Add(miCopyAll);
        cm.Items.Add(new Separator());
        cm.Items.Add(miSelectAll);
        tb.ContextMenu = cm;
        return tb;
    }

    public static FrameworkElement CreateMarkdownElement(string? markdown, Brush defaultFg, double fontSize = 13.5)
    {
        string src = (markdown ?? "").Replace("\r\n", "\n").TrimEnd();
        if (string.IsNullOrEmpty(src))
        {
            return CreateSelectableTextBox("", defaultFg, fontSize);
        }

        double baseLineHeight = Math.Round(fontSize * 1.58);
        var doc = new System.Windows.Documents.FlowDocument
        {
            FontFamily = BodyFont,
            FontSize = fontSize,
            Foreground = defaultFg,
            PagePadding = new Thickness(0),
            TextAlignment = TextAlignment.Left,
            LineHeight = baseLineHeight,
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
        };

        var lines = src.Split('\n');
        bool inCodeFence = false;
        string codeLang = "";
        var codeBuf = new List<string>();
        var paraBuf = new List<string>();

        void AddInlineRuns(System.Windows.Documents.InlineCollection inlines, string text, Brush fg, double fSize)
        {
            int pos = 0;
            foreach (Match m in InlineMarkdownRegex.Matches(text))
            {
                if (m.Index > pos)
                {
                    inlines.Add(new Run(text[pos..m.Index]) { Foreground = fg });
                }
                string tok = m.Value;
                if (tok.StartsWith("**") && tok.EndsWith("**") && tok.Length > 4)
                {
                    inlines.Add(new Run(tok[2..^2])
                    {
                        FontWeight = FontWeights.Bold,
                        Foreground = InkPrimary,
                    });
                }
                else if (tok.StartsWith('`') && tok.EndsWith('`') && tok.Length > 2)
                {
                    inlines.Add(new Run(" " + tok[1..^1] + " ")
                    {
                        FontFamily = MonoFont,
                        FontSize = Math.Max(11.5, fSize - 1.0),
                        Foreground = InkPrimary,
                        Background = CardHover,
                    });
                }
                else
                {
                    inlines.Add(new Run(tok) { Foreground = fg });
                }
                pos = m.Index + m.Length;
            }
            if (pos < text.Length)
            {
                inlines.Add(new Run(text[pos..]) { Foreground = fg });
            }
        }

        void FlushParagraph()
        {
            if (paraBuf.Count == 0) return;
            string joined = string.Join("\n", paraBuf);
            paraBuf.Clear();
            var p = new System.Windows.Documents.Paragraph
            {
                Margin = new Thickness(0, 0, 0, 7),
                LineHeight = baseLineHeight,
                FontSize = fontSize,
                Foreground = defaultFg,
            };
            AddInlineRuns(p.Inlines, joined, defaultFg, fontSize);
            doc.Blocks.Add(p);
        }

        void FlushCodeFence()
        {
            string code = string.Join("\n", codeBuf);
            string langLabel = string.IsNullOrWhiteSpace(codeLang) ? "代码" : codeLang.Trim().ToUpperInvariant();
            codeBuf.Clear();
            codeLang = "";

            var codeStack = new StackPanel();
            var headerDock = new DockPanel
            {
                Background = Brushes.Transparent,
                LastChildFill = false,
            };
            var headerBar = new Border
            {
                Background = CardSoft,
                BorderBrush = LineBorder,
                BorderThickness = new Thickness(0, 0, 0, 1),
                CornerRadius = new CornerRadius(8, 8, 0, 0),
                Padding = new Thickness(12, 6, 8, 6),
                Child = headerDock,
            };
            headerDock.Children.Add(new TextBlock
            {
                Text = langLabel,
                FontFamily = MonoFont,
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = InkMuted,
                VerticalAlignment = VerticalAlignment.Center,
            });
            var copyText = new TextBlock
            {
                Text = "复制代码",
                FontSize = 11,
                Foreground = InkSecondary,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var copyCodeBtn = new Border
            {
                Background = CardWhite,
                BorderBrush = LineBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(8, 2, 8, 2),
                Cursor = System.Windows.Input.Cursors.Hand,
                Child = copyText,
            };
            copyCodeBtn.MouseEnter += (_, _) => copyCodeBtn.Background = CardHover;
            copyCodeBtn.MouseLeave += (_, _) => copyCodeBtn.Background = CardWhite;
            copyCodeBtn.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                try { Clipboard.SetText(code); } catch { }
                copyText.Text = "✓ 已复制";
                copyText.Foreground = Emerald;
                var resetTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
                resetTimer.Tick += (_, _) =>
                {
                    resetTimer.Stop();
                    copyText.Text = "复制代码";
                    copyText.Foreground = InkSecondary;
                };
                resetTimer.Start();
            };
            DockPanel.SetDock(copyCodeBtn, Dock.Right);
            headerDock.Children.Add(copyCodeBtn);
            codeStack.Children.Add(headerBar);

            var codeBox = CreateSelectableTextBox(
                code,
                InkPrimary,
                Math.Max(11.5, fontSize - 1.2),
                Math.Round(Math.Max(11.5, fontSize - 1.2) * 1.52),
                MonoFont);
            codeBox.Margin = new Thickness(12, 10, 12, 11);
            codeStack.Children.Add(codeBox);

            var codeBorder = new Border
            {
                Background = CodeBlockBg,
                BorderBrush = LineBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(9),
                Child = codeStack,
            };
            doc.Blocks.Add(new System.Windows.Documents.BlockUIContainer(codeBorder)
            {
                Margin = new Thickness(0, 4, 0, 8),
            });
        }

        static List<string> SplitTableRow(string line)
        {
            string s = line.Trim();
            if (s.StartsWith('|')) s = s[1..];
            if (s.EndsWith('|')) s = s[..^1];
            var cells = new List<string>();
            var cur = new System.Text.StringBuilder();
            for (int k = 0; k < s.Length; k++)
            {
                if (s[k] == '\\' && k + 1 < s.Length && s[k + 1] == '|')
                {
                    cur.Append('|');
                    k++;
                }
                else if (s[k] == '|')
                {
                    cells.Add(cur.ToString().Trim());
                    cur.Clear();
                }
                else
                {
                    cur.Append(s[k]);
                }
            }
            cells.Add(cur.ToString().Trim());
            return cells;
        }

        static bool IsTableSeparatorLine(string line, out List<TextAlignment> alignments)
        {
            alignments = new List<TextAlignment>();
            if (!line.Contains('-')) return false;
            var parts = SplitTableRow(line);
            if (parts.Count == 0) return false;
            foreach (string rawPart in parts)
            {
                string p = rawPart.Trim();
                if (p.Length < 2) return false;
                bool leftColon = p.StartsWith(':');
                bool rightColon = p.EndsWith(':');
                string core = p.Trim(':');
                if (core.Length < 2) return false;
                foreach (char ch in core)
                {
                    if (ch != '-') return false;
                }
                alignments.Add(leftColon && rightColon ? TextAlignment.Center
                    : rightColon ? TextAlignment.Right
                    : TextAlignment.Left);
            }
            return true;
        }

        System.Windows.Documents.Table BuildFlowTable(List<string> headers, List<TextAlignment> aligns, List<List<string>> rows)
        {
            int cols = Math.Max(headers.Count, aligns.Count);
            foreach (var r in rows) cols = Math.Max(cols, r.Count);
            var table = new System.Windows.Documents.Table
            {
                CellSpacing = 0,
                Margin = new Thickness(0, 4, 0, 8),
                BorderBrush = LineBorder,
                BorderThickness = new Thickness(1),
                Background = CardWhite,
            };
            for (int c = 0; c < cols; c++)
            {
                table.Columns.Add(new System.Windows.Documents.TableColumn());
            }
            var rg = new System.Windows.Documents.TableRowGroup();
            int totalRows = 1 + rows.Count;
            double cellFontSize = Math.Max(11.5, fontSize - 0.6);
            double cellLh = Math.Max(18, Math.Round(cellFontSize * 1.48));

            void AddRow(int rIdx, List<string> cells, bool isHeader)
            {
                var tr = new System.Windows.Documents.TableRow
                {
                    Background = isHeader ? CardSoft : (rIdx % 2 == 1 ? CardWhite : CodeBlockBg),
                };
                for (int c = 0; c < cols; c++)
                {
                    string cellText = c < cells.Count ? cells[c] : "";
                    TextAlignment align = c < aligns.Count ? aligns[c] : TextAlignment.Left;
                    var cp = new System.Windows.Documents.Paragraph
                    {
                        Margin = new Thickness(0),
                        TextAlignment = align,
                        FontSize = cellFontSize,
                        LineHeight = cellLh,
                        FontWeight = isHeader ? FontWeights.SemiBold : FontWeights.Normal,
                        Foreground = isHeader ? InkPrimary : defaultFg,
                    };
                    AddInlineRuns(cp.Inlines, cellText, isHeader ? InkPrimary : defaultFg, cellFontSize);
                    var tc = new System.Windows.Documents.TableCell(cp)
                    {
                        BorderBrush = LineBorder,
                        BorderThickness = new Thickness(c == 0 ? 0 : 1, 0, 0, rIdx < totalRows - 1 ? 1 : 0),
                        Padding = new Thickness(10, isHeader ? 7 : 6, 10, isHeader ? 7 : 6),
                    };
                    tr.Cells.Add(tc);
                }
                rg.Rows.Add(tr);
            }

            AddRow(0, headers, isHeader: true);
            for (int r = 0; r < rows.Count; r++)
            {
                AddRow(r + 1, rows[r], isHeader: false);
            }
            table.RowGroups.Add(rg);
            return table;
        }

        for (int lineIdx = 0; lineIdx < lines.Length; lineIdx++)
        {
            string rawLine = lines[lineIdx];
            string trimmed = rawLine.TrimStart();
            if (trimmed.StartsWith("```"))
            {
                FlushParagraph();
                if (inCodeFence)
                {
                    FlushCodeFence();
                    inCodeFence = false;
                }
                else
                {
                    inCodeFence = true;
                    codeLang = trimmed.Length > 3 ? trimmed[3..].Trim() : "";
                }
                continue;
            }

            if (inCodeFence)
            {
                codeBuf.Add(rawLine);
                continue;
            }

            if (string.IsNullOrWhiteSpace(rawLine))
            {
                FlushParagraph();
                continue;
            }

            // GFM 表格（原生 FlowDocument Table，任意单元格与跨段均可自由划词复制）
            if (trimmed.Contains('|')
                && lineIdx + 1 < lines.Length
                && IsTableSeparatorLine(lines[lineIdx + 1], out var colAligns))
            {
                var headerCells = SplitTableRow(rawLine);
                if (headerCells.Count >= 1)
                {
                    FlushParagraph();
                    var bodyRows = new List<List<string>>();
                    lineIdx += 2;
                    while (lineIdx < lines.Length)
                    {
                        string nextRaw = lines[lineIdx];
                        if (string.IsNullOrWhiteSpace(nextRaw) || !nextRaw.Contains('|'))
                        {
                            lineIdx--;
                            break;
                        }
                        bodyRows.Add(SplitTableRow(nextRaw));
                        lineIdx++;
                    }
                    doc.Blocks.Add(BuildFlowTable(headerCells, colAligns, bodyRows));
                    continue;
                }
            }

            // 标题（#, ##, ###, ####）
            if (trimmed.StartsWith('#'))
            {
                int level = 0;
                while (level < trimmed.Length && trimmed[level] == '#') level++;
                if (level is >= 1 and <= 4 && level < trimmed.Length && trimmed[level] == ' ')
                {
                    FlushParagraph();
                    string hText = trimmed[(level + 1)..].Trim();
                    double hSize = level switch { 1 => fontSize + 3.0, 2 => fontSize + 1.8, 3 => fontSize + 0.8, _ => fontSize + 0.2 };
                    var hp = new System.Windows.Documents.Paragraph
                    {
                        FontSize = hSize,
                        FontWeight = FontWeights.Bold,
                        Foreground = InkPrimary,
                        LineHeight = Math.Round(hSize * 1.48),
                        Margin = new Thickness(0, doc.Blocks.Count == 0 ? 0 : 7, 0, 5),
                    };
                    AddInlineRuns(hp.Inlines, hText, InkPrimary, hSize);
                    doc.Blocks.Add(hp);
                    continue;
                }
            }

            // 引用块（> ...）
            if (trimmed.StartsWith("> ") || trimmed == ">")
            {
                FlushParagraph();
                string qText = trimmed.Length > 2 ? trimmed[2..].Trim() : "";
                var qp = new System.Windows.Documents.Paragraph
                {
                    BorderBrush = LineStrong,
                    BorderThickness = new Thickness(2.5, 0, 0, 0),
                    Padding = new Thickness(10, 2, 4, 2),
                    Margin = new Thickness(0, 2, 0, 6),
                    FontSize = fontSize - 0.3,
                    Foreground = InkSecondary,
                    LineHeight = Math.Round((fontSize - 0.3) * 1.56),
                };
                AddInlineRuns(qp.Inlines, qText, InkSecondary, fontSize - 0.3);
                doc.Blocks.Add(qp);
                continue;
            }

            // 无序列表（- / * / •）
            if (trimmed.StartsWith("- ") || trimmed.StartsWith("* ") || trimmed.StartsWith("• "))
            {
                FlushParagraph();
                string itemText = trimmed[2..].Trim();
                int indent = Math.Min(28, (rawLine.Length - trimmed.Length) * 6);
                var lp = new System.Windows.Documents.Paragraph
                {
                    Margin = new Thickness(indent + 16, 0, 0, 4.5),
                    TextIndent = -14,
                    FontSize = fontSize,
                    Foreground = defaultFg,
                    LineHeight = baseLineHeight,
                };
                lp.Inlines.Add(new Run("•  ") { Foreground = InkMuted, FontWeight = FontWeights.Bold });
                AddInlineRuns(lp.Inlines, itemText, defaultFg, fontSize);
                doc.Blocks.Add(lp);
                continue;
            }

            // 有序列表（1. / 2. / 1、）
            var numMatch = NumberedListRegex.Match(trimmed);
            if (numMatch.Success)
            {
                FlushParagraph();
                int indent = Math.Min(28, (rawLine.Length - trimmed.Length) * 6);
                var np = new System.Windows.Documents.Paragraph
                {
                    Margin = new Thickness(indent + 20, 0, 0, 4.5),
                    TextIndent = -20,
                    FontSize = fontSize,
                    Foreground = defaultFg,
                    LineHeight = baseLineHeight,
                };
                np.Inlines.Add(new Run(numMatch.Groups[1].Value + " ") { Foreground = InkSecondary, FontWeight = FontWeights.SemiBold });
                AddInlineRuns(np.Inlines, numMatch.Groups[2].Value, defaultFg, fontSize);
                doc.Blocks.Add(np);
                continue;
            }

            paraBuf.Add(rawLine);
        }

        if (inCodeFence && codeBuf.Count > 0) FlushCodeFence();
        FlushParagraph();

        if (doc.Blocks.LastBlock != null)
        {
            var lm = doc.Blocks.LastBlock.Margin;
            doc.Blocks.LastBlock.Margin = new Thickness(lm.Left, lm.Top, lm.Right, 0);
        }

        // 单块无框只读 RichTextBox：全篇标题、正文、列表与表格支持任意跨段鼠标拖选与 Ctrl+C 复制
        var rtb = new RichTextBox(doc)
        {
            IsReadOnly = true,
            IsReadOnlyCaretVisible = false,
            IsDocumentEnabled = true,
            Background = Brushes.Transparent,
            BorderBrush = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            Margin = new Thickness(0),
            SelectionBrush = BrushHex(IsLightTheme ? "#2563EB" : "#60A5FA"),
            SelectionOpacity = IsLightTheme ? 0.24 : 0.34,
            Cursor = System.Windows.Input.Cursors.IBeam,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Template = GetFramelessTextTemplate(),
        };
        AttachWheelPassthrough(rtb);

        var cm = new ContextMenu
        {
            Background = PopupBg,
            Foreground = InkPrimary,
            BorderBrush = PopupBorder,
        };
        var miCopySel = new MenuItem { Header = "复制选中内容", Foreground = InkPrimary };
        miCopySel.Click += (_, _) =>
        {
            if (!rtb.Selection.IsEmpty)
            {
                try { Clipboard.SetText(rtb.Selection.Text); } catch { }
            }
        };
        var miCopyAll = new MenuItem { Header = "复制完整回答", Foreground = InkPrimary };
        miCopyAll.Click += (_, _) =>
        {
            try { Clipboard.SetText(src); } catch { }
        };
        var miSelectAll = new MenuItem { Header = "全选本条回答", Foreground = InkSecondary };
        miSelectAll.Click += (_, _) => rtb.SelectAll();
        cm.Opened += (_, _) =>
        {
            miCopySel.IsEnabled = !rtb.Selection.IsEmpty;
        };
        cm.Items.Add(miCopySel);
        cm.Items.Add(miCopyAll);
        cm.Items.Add(new Separator());
        cm.Items.Add(miSelectAll);
        rtb.ContextMenu = cm;

        return rtb;
    }
}

/// <summary>
/// Hardware-accelerated WPF animation helpers using critically-damped zero-bounce curves
/// (Apple / Linear / Jakub Krehel better-motion discipline: fast exits, subtle 0.97 scale, zero rubbery bounce).
/// </summary>
public static class UiMotion
{
    private static readonly ExponentialEase OutExpo = new() { EasingMode = EasingMode.EaseOut, Exponent = 5.0 };
    private static readonly CubicEase OutCubic = new() { EasingMode = EasingMode.EaseOut };
    private static readonly QuinticEase OutQuint = new() { EasingMode = EasingMode.EaseOut };

    public static void SlideFadeIn(UIElement element, double fromY = 10, double fromX = 0, int durationMs = 210, int delayMs = 0)
    {
        var offset = new TranslateTransform();
        element.RenderTransform = offset;
        var duration = TimeSpan.FromMilliseconds(durationMs);
        var delay = TimeSpan.FromMilliseconds(delayMs);
        element.Opacity = 1;
        if (!SystemParameters.ClientAreaAnimation)
        {
            element.BeginAnimation(UIElement.OpacityProperty, null);
            return;
        }
        element.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, duration)
        {
            BeginTime = delay, EasingFunction = OutCubic, FillBehavior = FillBehavior.Stop,
        });
        if (fromY != 0) offset.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(fromY, 0, duration)
            { BeginTime = delay, EasingFunction = OutExpo, FillBehavior = FillBehavior.Stop });
        if (fromX != 0) offset.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(fromX, 0, duration)
            { BeginTime = delay, EasingFunction = OutExpo, FillBehavior = FillBehavior.Stop });
    }

    public static void CrossfadeStage(UIElement element)
    {
        // Retarget from the currently presented frame instead of flashing a blank conversation.
        var offset = new TranslateTransform();
        element.RenderTransform = offset;
        double start = Math.Min(element.Opacity, .65);
        element.Opacity = 1;
        element.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(start, 1, TimeSpan.FromMilliseconds(120))
            { EasingFunction = OutCubic, FillBehavior = FillBehavior.Stop });
        if (SystemParameters.ClientAreaAnimation)
            offset.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(4, 0, TimeSpan.FromMilliseconds(145))
                { EasingFunction = OutQuint, FillBehavior = FillBehavior.Stop });
    }

    public static void SpringPopIn(UIElement element, double fromScale = 0.96, double fromY = 10.0, double stiffness = 430.0, double damping = 29.0, Point? origin = null)
    {
        // WPF owns the clocks. A second request replaces the first, with no frame callbacks left behind.
        var scale = new ScaleTransform();
        var move = new TranslateTransform();
        var group = new TransformGroup();
        group.Children.Add(scale);
        group.Children.Add(move);
        element.RenderTransformOrigin = origin ?? new Point(.5, .5);
        element.RenderTransform = group;
        element.Opacity = 1;
        element.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(.45, 1, TimeSpan.FromMilliseconds(125))
            { EasingFunction = OutCubic, FillBehavior = FillBehavior.Stop });
        if (!SystemParameters.ClientAreaAnimation) return;
        var duration = TimeSpan.FromSeconds(Math.Clamp(4.5 * damping / stiffness, .2, .42));
        var grow = new DoubleAnimation(fromScale, 1, duration) { EasingFunction = OutQuint, FillBehavior = FillBehavior.Stop };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
        move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(fromY, 0, duration)
            { EasingFunction = OutQuint, FillBehavior = FillBehavior.Stop });
    }

    /// <summary>
    /// macOS 级 60~144fps 惯性顺滑滚轮滚动（告别 Windows WPF 生硬的 48px 阶梯跳滚，静止自动卸载回调零 CPU 占用）。
    /// </summary>
    public static Action AttachSmoothScroll(ScrollViewer sv, Action<Action<double>>? registerShift = null)
    {
        double targetOffset = 0;
        bool active = false;
        registerShift?.Invoke(delta => { if (active) targetOffset += delta; });
        long lastTicks = 0;
        double invFreq = 1.0 / System.Diagnostics.Stopwatch.Frequency;
        EventHandler? renderHandler = null;

        renderHandler = (_, _) =>
        {
            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            double dt = (now - lastTicks) * invFreq;
            if (dt < 0.002) return;
            lastTicks = now;
            dt = Math.Clamp(dt, 0.004, 0.04);

            double cur = sv.VerticalOffset;
            double maxOff = sv.ScrollableHeight;
            targetOffset = Math.Clamp(targetOffset, 0, Math.Max(0, maxOff));
            double diff = targetOffset - cur;
            if (Math.Abs(diff) < 1.0)
            {
                sv.ScrollToVerticalOffset(targetOffset);
                CompositionTarget.Rendering -= renderHandler;
                active = false;
                return;
            }
            double next = cur + diff * (1.0 - Math.Exp(-20 * dt));
            // A rounded offset must not leave a rendering callback spinning indefinitely.
            sv.ScrollToVerticalOffset(Math.Abs(next - cur) < .75 ? targetOffset : next);
        };

        sv.PreviewMouseWheel += (_, e) =>
        {
            if ((System.Windows.Input.Keyboard.Modifiers & System.Windows.Input.ModifierKeys.Control) != 0) return;
            if (!SystemParameters.ClientAreaAnimation || sv.ScrollableHeight <= 0.5) return;
            e.Handled = true;
            if (!active) targetOffset = sv.VerticalOffset;
            if (active && Math.Sign(e.Delta) == Math.Sign(targetOffset - sv.VerticalOffset))
                targetOffset = sv.VerticalOffset; // Respond immediately to a reversed wheel.
            // 将 Windows 每次滚轮 120 delta 映射为克制顺滑的 84px 目标位移并叠加惯性
            targetOffset = Math.Clamp(targetOffset - (e.Delta / 120.0) * 84.0, 0, sv.ScrollableHeight);
            if (!active)
            {
                active = true;
                lastTicks = System.Diagnostics.Stopwatch.GetTimestamp();
                CompositionTarget.Rendering += renderHandler;
            }
        };
        void Stop()
        {
            if (!active) return;
            CompositionTarget.Rendering -= renderHandler;
            active = false;
        }
        sv.Unloaded += (_, _) => Stop();
        sv.PreviewKeyDown += (_, _) => Stop();
        sv.PreviewMouseDown += (_, _) => Stop();
        return Stop;
    }

    public static void PopOpen(UIElement element, Point? origin = null)
    {
        if (!SystemParameters.ClientAreaAnimation) return;
        SpringPopIn(element, fromScale: 0.94, fromY: 8.0, stiffness: 470.0, damping: 32.0, origin: origin ?? new Point(0.5, 0.0));
    }

    public static void AnimateScale(ScaleTransform st, double target, int ms = 140)
    {
        var d = new Duration(TimeSpan.FromMilliseconds(ms));
        st.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(target, d) { EasingFunction = OutQuint });
        st.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(target, d) { EasingFunction = OutQuint });
    }

    public static void AttachSpring(FrameworkElement el, double hoverScale = 1.025, double pressScale = 0.965)
    {
        var scale = new ScaleTransform(1, 1);
        el.RenderTransformOrigin = new Point(0.5, 0.5);
        el.RenderTransform = scale;

        void AnimateTo(double target, int ms, IEasingFunction ease)
        {
            var d = new Duration(TimeSpan.FromMilliseconds(ms));
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(target, d) { EasingFunction = ease });
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(target, d) { EasingFunction = ease });
        }

        el.MouseEnter += (_, _) => AnimateTo(hoverScale, 150, OutQuint);
        el.MouseLeave += (_, _) => AnimateTo(1.0, 150, OutCubic);
        el.PreviewMouseLeftButtonDown += (_, _) => AnimateTo(pressScale, 75, OutCubic);
        el.PreviewMouseLeftButtonUp += (_, _) => AnimateTo(el.IsMouseOver ? hoverScale : 1.0, 160, OutQuint);
    }

    public static void AnimateOpacity(UIElement el, double to, int ms = 150)
    {
        el.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(to, new Duration(TimeSpan.FromMilliseconds(ms)))
        {
            EasingFunction = OutCubic,
        });
    }

    public static void AnimateY(TranslateTransform trans, double to, int ms = 160, bool spring = false)
    {
        trans.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(to, new Duration(TimeSpan.FromMilliseconds(ms)))
        {
            EasingFunction = spring ? OutExpo : OutCubic,
        });
    }

    public static void AnimateX(TranslateTransform trans, double to, int ms = 145)
    {
        trans.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(to, new Duration(TimeSpan.FromMilliseconds(ms)))
        {
            EasingFunction = OutQuint,
        });
    }

    public static void PulseBorder(Border card, Color pulseHex, Color restoreHex, int ms = 520)
    {
        var b = new SolidColorBrush(restoreHex);
        card.BorderBrush = b;
        var anim = new ColorAnimationUsingKeyFrames { Duration = new Duration(TimeSpan.FromMilliseconds(ms)) };
        anim.KeyFrames.Add(new EasingColorKeyFrame(pulseHex, KeyTime.FromPercent(0.22), OutCubic));
        anim.KeyFrames.Add(new EasingColorKeyFrame(restoreHex, KeyTime.FromPercent(1.0), OutCubic));
        b.BeginAnimation(SolidColorBrush.ColorProperty, anim);
    }

    public static void AttachSmoothHover(Border target, Color normalBg, Color hoverBg, TranslateTransform? nudgeX = null, double nudgePx = 2.0, Func<bool>? skipCheck = null)
    {
        // 当 normalBg 全透明时使用与 hoverBg 同 RGB 的 Alpha=0，防止 WPF 往 #00FFFFFF 插值时闪出亮灰鬼影
        Color cleanNormal = normalBg.A == 0 ? Color.FromArgb(0, hoverBg.R, hoverBg.G, hoverBg.B) : normalBg;
        var bgBrush = new SolidColorBrush(cleanNormal);
        target.Background = bgBrush;
        target.MouseEnter += (_, _) =>
        {
            if (skipCheck?.Invoke() == true) return;
            bgBrush.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(hoverBg, new Duration(TimeSpan.FromMilliseconds(110))) { EasingFunction = OutCubic });
            if (nudgeX != null) AnimateX(nudgeX, nudgePx, 130);
        };
        target.MouseLeave += (_, _) =>
        {
            if (skipCheck?.Invoke() == true) return;
            bgBrush.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(cleanNormal, new Duration(TimeSpan.FromMilliseconds(130))) { EasingFunction = OutCubic });
            if (nudgeX != null) AnimateX(nudgeX, 0, 130);
        };
    }

    public static void AttachComposerFocusGlow(Border card, UIElement focusTarget, DropShadowEffect shadow)
    {
        var borderBrush = new SolidColorBrush(UiTheme.SurfaceComposerBorder.Color);
        card.BorderBrush = borderBrush;

        void ApplyState(bool focused, bool hovered)
        {
            var dur = new Duration(TimeSpan.FromMilliseconds(180));
            bool light = UiTheme.IsLightTheme;
            Color idleColor = light ? Color.FromRgb(0xE2, 0xE2, 0xE6) : Color.FromRgb(0x2A, 0x2A, 0x2E);
            Color hoverColor = light ? Color.FromRgb(0xC8, 0xC8, 0xCE) : Color.FromRgb(0x3E, 0x3E, 0x44);
            Color focusColor = light ? Color.FromRgb(0xA1, 0xA1, 0xAA) : Color.FromRgb(0x4E, 0x4E, 0x56);
            Color c = focused ? focusColor : (hovered ? hoverColor : idleColor);
            borderBrush.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(c, dur) { EasingFunction = OutCubic });
            shadow.BeginAnimation(DropShadowEffect.OpacityProperty, new DoubleAnimation(
                light ? (focused ? 0.13 : 0.07) : (focused ? 0.36 : 0.24), dur) { EasingFunction = OutCubic });
            shadow.BeginAnimation(DropShadowEffect.BlurRadiusProperty, new DoubleAnimation(focused ? 26.0 : 18.0, dur) { EasingFunction = OutCubic });
            shadow.Color = Color.FromRgb(0x00, 0x00, 0x00);
        }

        UiTheme.ThemeChanged += _ => ApplyState(focusTarget.IsKeyboardFocusWithin, card.IsMouseOver);
        focusTarget.GotKeyboardFocus += (_, _) => ApplyState(true, card.IsMouseOver);
        focusTarget.LostKeyboardFocus += (_, _) => ApplyState(false, card.IsMouseOver);
        card.MouseEnter += (_, _) => { if (!focusTarget.IsKeyboardFocusWithin) ApplyState(false, true); };
        card.MouseLeave += (_, _) => { if (!focusTarget.IsKeyboardFocusWithin) ApplyState(false, false); };
    }

    /// <summary>
    /// Croli 同款金属扫光文字动效（croli-shimmer）：思考中 / 执行工具状态字自带 2.0s 线性高光掠过，替代廉价转圈。
    /// </summary>
    public static void AttachShimmerText(TextBlock tb)
    {
        if (!SystemParameters.ClientAreaAnimation) return;
        Color baseC = UiTheme.InkMuted.Color;
        Color shineC = UiTheme.IsLightTheme ? Color.FromRgb(0x17, 0x17, 0x17) : Color.FromRgb(0xFF, 0xFF, 0xFF);
        var grad = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0.5),
            EndPoint = new Point(1, 0.5),
            MappingMode = BrushMappingMode.RelativeToBoundingBox,
        };
        grad.GradientStops.Add(new GradientStop(baseC, 0.0));
        grad.GradientStops.Add(new GradientStop(baseC, 0.36));
        grad.GradientStops.Add(new GradientStop(shineC, 0.50));
        grad.GradientStops.Add(new GradientStop(baseC, 0.64));
        grad.GradientStops.Add(new GradientStop(baseC, 1.0));

        var tx = new TranslateTransform(-1.0, 0);
        grad.RelativeTransform = tx;
        var anim = new DoubleAnimation(-1.0, 1.0, new Duration(TimeSpan.FromMilliseconds(1850)))
        {
            RepeatBehavior = RepeatBehavior.Forever,
        };
        tx.BeginAnimation(TranslateTransform.XProperty, anim);
        tb.Foreground = grad;
    }

    /// <summary>
    /// Croli 同款「慢开快收」非对称阻尼折叠动效（展开 200ms OutQuint，收起 140ms OutCubic）。
    /// </summary>
    public static void AnimateFold(FrameworkElement target, bool open)
    {
        double start = target.Visibility == Visibility.Visible ? target.Opacity : 0;
        target.Visibility = Visibility.Visible;
        target.Opacity = open ? 1 : 0;
        var fade = new DoubleAnimation(start, open ? 1 : 0, TimeSpan.FromMilliseconds(open ? 160 : 105))
            { EasingFunction = OutCubic, FillBehavior = FillBehavior.Stop };
        if (!open) fade.Completed += (_, _) =>
        {
            if (target.Opacity < .001) target.Visibility = Visibility.Collapsed;
        };
        target.BeginAnimation(UIElement.OpacityProperty, fade);
        if (open && SystemParameters.ClientAreaAnimation)
        {
            var move = new TranslateTransform();
            target.RenderTransform = move;
            move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-4 * (1 - start), 0,
                TimeSpan.FromMilliseconds(165)) { EasingFunction = OutQuint, FillBehavior = FillBehavior.Stop });
        }
    }

    public static FrameworkElement CreateStaggeredRevealHeading(string text, double fontSize = 29)
    {
        // Keep emoji and combining marks intact and avoid one layout node per character.
        var heading = new TextBlock
        {
            Text = text,
            FontFamily = UiTheme.BodyFont,
            FontSize = fontSize,
            FontWeight = FontWeights.SemiBold,
            Foreground = UiTheme.InkPrimary,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        SlideFadeIn(heading, fromY: 6, durationMs: 225);
        if (SystemParameters.ClientAreaAnimation)
        {
            var sweep = new TranslateTransform(1, 0);
            var mask = new LinearGradientBrush(Colors.White, Colors.Transparent, 0)
            {
                RelativeTransform = sweep,
            };
            mask.GradientStops[0].Offset = .25;
            mask.GradientStops[1].Offset = .75;
            heading.OpacityMask = mask;
            var reveal = new DoubleAnimation(-.75, 1, TimeSpan.FromMilliseconds(355))
            {
                EasingFunction = OutCubic, FillBehavior = FillBehavior.Stop,
            };
            reveal.Completed += (_, _) => heading.OpacityMask = null;
            sweep.BeginAnimation(TranslateTransform.XProperty, reveal);
        }
        return heading;
    }
}

/// <summary>
/// 纯净建筑级空气光晕画布（零散碎噪点，深/浅双模自适应微距视差）。
/// </summary>
public sealed class StarfieldBackdrop : Canvas
{
    private readonly Ellipse _nebulaA;
    private readonly Ellipse _nebulaB;
    private readonly DispatcherTimer _timer;
    private double _time;
    private double _targetPx;
    private double _targetPy;
    private double _px;
    private double _py;
    private double _warpBoost;

    public StarfieldBackdrop(int starCount = 62)
    {
        IsHitTestVisible = false;
        ClipToBounds = true;

        _nebulaA = new Ellipse { Width = 860, Height = 460 };
        SetLeft(_nebulaA, 140);
        SetTop(_nebulaA, -120);
        Children.Add(_nebulaA);

        _nebulaB = new Ellipse { Width = 560, Height = 360 };
        SetLeft(_nebulaB, 340);
        SetTop(_nebulaB, 140);
        Children.Add(_nebulaB);

        ApplyBackdropTheme(UiTheme.IsLightTheme);
        UiTheme.ThemeChanged += light => Dispatcher.Invoke(() => ApplyBackdropTheme(light));
        _ = starCount;

        SizeChanged += (_, _) => StepStars();
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(90) };
        _timer.Tick += (_, _) => StepStars();
        Loaded += (_, _) => { StepStars(); _timer.Start(); };
        Unloaded += (_, _) => _timer.Stop();
    }

    private void ApplyBackdropTheme(bool light)
    {
        // 纯净零条带架构级画布：去除低色深下会产生同心圆色阶的微弱渐变，保持深/浅双模绝对通透锐利
        _nebulaA.Fill = Brushes.Transparent;
        _nebulaB.Fill = Brushes.Transparent;
        _ = light;
    }

    public void SetParallax(double normX, double normY)
    {
        _targetPx = Math.Clamp(normX, -1.0, 1.0);
        _targetPy = Math.Clamp(normY, -1.0, 1.0);
    }

    public void TriggerWarp(double intensity = 1.0)
    {
        _warpBoost = Math.Min(1.6, _warpBoost + intensity);
    }

    private void StepStars()
    {
        double w = Math.Max(ActualWidth, 320);
        double h = Math.Max(ActualHeight, 240);

        _time += 0.055;
        _px += (_targetPx - _px) * 0.10;
        _py += (_targetPy - _py) * 0.10;
        _warpBoost *= 0.92;
        if (_warpBoost < 0.005) _warpBoost = 0;

        // 顶部柔和空气光晕随鼠标产生极克制的空间视差
        SetLeft(_nebulaA, (w - _nebulaA.Width) * 0.5 - _px * 20);
        SetTop(_nebulaA, -150 - _py * 14);
        SetLeft(_nebulaB, (w - _nebulaB.Width) * 0.5 + _px * 26);
        SetTop(_nebulaB, Math.Max(40, h * 0.24) + _py * 18);
    }
}

// AvatarControl 已迁移至独立模块 GrokBotAvatar.cs（Grok Bot 风格 3D 圆润卡通形象 + 全局 60fps 视线追踪与自然眨眼）。

