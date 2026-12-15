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

    public static readonly SolidColorBrush PineRail = MutableHex("#101115");
    public static readonly SolidColorBrush PineActive = MutableHex("#292F3D");
    public static readonly SolidColorBrush LinenSidebar = MutableHex("#151619");
    public static readonly SolidColorBrush WarmPaper = MutableHex("#101114");

    public static readonly SolidColorBrush CardWhite = MutableHex("#1E2025");
    public static readonly SolidColorBrush CardSoft = MutableHex("#191B20");
    public static readonly SolidColorBrush CardHover = MutableHex("#262930");
    public static readonly SolidColorBrush InputBg = MutableHex("#17181D");

    public static readonly SolidColorBrush SurfaceTopBar = MutableHex("#101114");
    public static readonly SolidColorBrush SurfaceHeaderGlass = MutableHex("#F5101114");
    public static readonly SolidColorBrush SurfaceComposer = MutableHex("#1B1D22");
    public static readonly SolidColorBrush SurfaceComposerBorder = MutableHex("#343740");
    public static readonly SolidColorBrush SurfaceUserBubble = MutableHex("#242933");
    public static readonly SolidColorBrush SurfaceChipHover = MutableHex("#272932");
    public static readonly SolidColorBrush ScrollThumbBg = MutableHex("#414550");
    public static readonly SolidColorBrush ScrollThumbHover = MutableHex("#636B7B");

    public static readonly SolidColorBrush LineBorder = MutableHex("#282B32");
    public static readonly SolidColorBrush LineStrong = MutableHex("#424652");
    public static readonly SolidColorBrush TopRimBrush = MutableHex("#333740");

    public static readonly SolidColorBrush PrimaryBtnBg = MutableHex("#EDF1FA");
    public static readonly SolidColorBrush PrimaryBtnHover = MutableHex("#FFFFFF");
    public static readonly SolidColorBrush PrimaryBtnFg = MutableHex("#141722");

    public static readonly SolidColorBrush InkPrimary = MutableHex("#F0F2F7");
    public static readonly SolidColorBrush InkSecondary = MutableHex("#BFC3CF");
    public static readonly SolidColorBrush InkMuted = MutableHex("#969EAF");

    public static readonly SolidColorBrush Spruce = MutableHex("#A1B3FF");
    public static readonly SolidColorBrush NebulaGradient = MutableHex("#222226");
    public static readonly SolidColorBrush SpruceHover = MutableHex("#C1CCFF");
    public static readonly SolidColorBrush SpruceSoft = MutableHex("#252C44");

    public static readonly SolidColorBrush Emerald = MutableHex("#61D5AF");
    public static readonly SolidColorBrush EmeraldSoft = MutableHex("#172D29");

    public static readonly SolidColorBrush Terracotta = MutableHex("#A78BFA");
    public static readonly SolidColorBrush TerracottaSoft = MutableHex("#1B1B1F");

    public static readonly SolidColorBrush Lagoon = MutableHex("#92B8FF");
    public static readonly SolidColorBrush LagoonSoft = MutableHex("#202C3F");

    public static readonly SolidColorBrush AmberText = MutableHex("#F5C376");
    public static readonly SolidColorBrush AmberSoft = MutableHex("#302719");
    public static readonly SolidColorBrush AmberBorder = MutableHex("#50412C");

    public static readonly SolidColorBrush DangerText = MutableHex("#FF989D");
    public static readonly SolidColorBrush DangerSoft = MutableHex("#311E22");

    public static readonly SolidColorBrush PopupBg = MutableHex("#FE1B1D22");
    public static readonly SolidColorBrush PopupBorder = MutableHex("#353945");
    public static readonly SolidColorBrush CodeBlockBg = MutableHex("#181A1F");
    public static readonly SolidColorBrush EmeraldCardBg = MutableHex("#1A1A1D");
    public static readonly SolidColorBrush EmeraldCardBorder = MutableHex("#2B2B30");
    public static readonly SolidColorBrush LagoonCardBg = MutableHex("#1A1A1D");
    public static readonly SolidColorBrush LagoonCardBorder = MutableHex("#2B2B30");
    public static readonly SolidColorBrush SpruceCardBg = MutableHex("#1D2130");
    public static readonly SolidColorBrush SpruceCardBorder = MutableHex("#343C57");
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
        res["UiTheme.FocusBorder"] = Frozen(Spruce);
    }

    public static void SetLightTheme(bool light, string? persistDataDir = null)
    {
        IsLightTheme = light;
        if (light)
        {
            PineRail.Color = ParseColor("#F0F2F6");
            PineActive.Color = ParseColor("#E4E9F5");
            LinenSidebar.Color = ParseColor("#F5F6F9");
            WarmPaper.Color = ParseColor("#FFFFFF");

            CardWhite.Color = ParseColor("#FFFFFF");
            CardSoft.Color = ParseColor("#F6F7FA");
            CardHover.Color = ParseColor("#E9ECF2");
            InputBg.Color = ParseColor("#F6F7FB");

            SurfaceTopBar.Color = ParseColor("#FFFFFF");
            SurfaceHeaderGlass.Color = ParseColor("#F5FFFFFF");
            SurfaceComposer.Color = ParseColor("#FFFFFF");
            SurfaceComposerBorder.Color = ParseColor("#DCE0E9");
            SurfaceUserBubble.Color = ParseColor("#EDF1FA");
            SurfaceChipHover.Color = ParseColor("#EEF1F7");
            ScrollThumbBg.Color = ParseColor("#C8CED9");
            ScrollThumbHover.Color = ParseColor("#9098A9");

            LineBorder.Color = ParseColor("#E5E8EF");
            LineStrong.Color = ParseColor("#C9CFDB");
            TopRimBrush.Color = ParseColor("#E3E6EC");

            PrimaryBtnBg.Color = ParseColor("#202635");
            PrimaryBtnHover.Color = ParseColor("#303B54");
            PrimaryBtnFg.Color = ParseColor("#FFFFFF");

            InkPrimary.Color = ParseColor("#1D2330");
            InkSecondary.Color = ParseColor("#4A5264");
            InkMuted.Color = ParseColor("#626C7E");

            Spruce.Color = ParseColor("#425AC4");
            NebulaGradient.Color = ParseColor("#EFEFF2");
            SpruceHover.Color = ParseColor("#3346AC");
            SpruceSoft.Color = ParseColor("#E9EEFF");

            Emerald.Color = ParseColor("#087556");
            EmeraldSoft.Color = ParseColor("#E6F7F0");

            Terracotta.Color = ParseColor("#7C3AED");
            TerracottaSoft.Color = ParseColor("#F4F4F6");

            Lagoon.Color = ParseColor("#2859B0");
            LagoonSoft.Color = ParseColor("#EAF1FF");

            AmberText.Color = ParseColor("#95580D");
            AmberSoft.Color = ParseColor("#FFF4DE");
            AmberBorder.Color = ParseColor("#F2DDB7");

            DangerText.Color = ParseColor("#B42837");
            DangerSoft.Color = ParseColor("#FFF0F0");

            PopupBg.Color = ParseColor("#FEFFFFFF");
            PopupBorder.Color = ParseColor("#DDE2EC");
            CodeBlockBg.Color = ParseColor("#F5F7FB");
            EmeraldCardBg.Color = ParseColor("#FFFFFF");
            EmeraldCardBorder.Color = ParseColor("#E2E2E6");
            LagoonCardBg.Color = ParseColor("#FFFFFF");
            LagoonCardBorder.Color = ParseColor("#E2E2E6");
            SpruceCardBg.Color = ParseColor("#F1F4FF");
            SpruceCardBorder.Color = ParseColor("#DCE3FA");
            DangerCardBg.Color = ParseColor("#FDF4F5");
            DangerCardBorder.Color = ParseColor("#F0C8CE");
        }
        else
        {
            PineRail.Color = ParseColor("#101115");
            PineActive.Color = ParseColor("#292F3D");
            LinenSidebar.Color = ParseColor("#151619");
            WarmPaper.Color = ParseColor("#101114");

            CardWhite.Color = ParseColor("#1E2025");
            CardSoft.Color = ParseColor("#191B20");
            CardHover.Color = ParseColor("#262930");
            InputBg.Color = ParseColor("#17181D");

            SurfaceTopBar.Color = ParseColor("#101114");
            SurfaceHeaderGlass.Color = ParseColor("#F5101114");
            SurfaceComposer.Color = ParseColor("#1B1D22");
            SurfaceComposerBorder.Color = ParseColor("#343740");
            SurfaceUserBubble.Color = ParseColor("#242933");
            SurfaceChipHover.Color = ParseColor("#272932");
            ScrollThumbBg.Color = ParseColor("#414550");
            ScrollThumbHover.Color = ParseColor("#636B7B");

            LineBorder.Color = ParseColor("#282B32");
            LineStrong.Color = ParseColor("#424652");
            TopRimBrush.Color = ParseColor("#333740");

            PrimaryBtnBg.Color = ParseColor("#EDF1FA");
            PrimaryBtnHover.Color = ParseColor("#FFFFFF");
            PrimaryBtnFg.Color = ParseColor("#141722");

            InkPrimary.Color = ParseColor("#F0F2F7");
            InkSecondary.Color = ParseColor("#BFC3CF");
            InkMuted.Color = ParseColor("#969EAF");

            Spruce.Color = ParseColor("#A1B3FF");
            NebulaGradient.Color = ParseColor("#222226");
            SpruceHover.Color = ParseColor("#C1CCFF");
            SpruceSoft.Color = ParseColor("#252C44");

            Emerald.Color = ParseColor("#61D5AF");
            EmeraldSoft.Color = ParseColor("#172D29");

            Terracotta.Color = ParseColor("#A78BFA");
            TerracottaSoft.Color = ParseColor("#1B1B1F");

            Lagoon.Color = ParseColor("#92B8FF");
            LagoonSoft.Color = ParseColor("#202C3F");

            AmberText.Color = ParseColor("#F5C376");
            AmberSoft.Color = ParseColor("#302719");
            AmberBorder.Color = ParseColor("#50412C");

            DangerText.Color = ParseColor("#FF989D");
            DangerSoft.Color = ParseColor("#311E22");

            PopupBg.Color = ParseColor("#FE1B1D22");
            PopupBorder.Color = ParseColor("#353945");
            CodeBlockBg.Color = ParseColor("#181A1F");
            EmeraldCardBg.Color = ParseColor("#1A1A1D");
            EmeraldCardBorder.Color = ParseColor("#2B2B30");
            LagoonCardBg.Color = ParseColor("#1A1A1D");
            LagoonCardBorder.Color = ParseColor("#2B2B30");
            SpruceCardBg.Color = ParseColor("#1D2130");
            SpruceCardBorder.Color = ParseColor("#343C57");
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
        tb.Template = multiline ? MultiLineInput : SingleLineInput;
        return tb;
    }

    private static readonly ControlTemplate SingleLineInput = BuildInputTemplate(false);
    private static readonly ControlTemplate MultiLineInput = BuildInputTemplate(true);

    private static ControlTemplate BuildInputTemplate(bool multiline)
    {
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
        return tpl;
    }

    // Shared list item surface. Use dynamic resources in templates so changing theme never freezes global brushes.
    // IsPressed covers Space, pointer capture loss and cancelled presses. A transform is
    // allocated only when a control is actually pressed, never when building a long list.
    private sealed class ActionButton : Button
    {
        private ScaleTransform? _press;
        protected override void OnIsPressedChanged(DependencyPropertyChangedEventArgs e)
        {
            base.OnIsPressedChanged(e);
            if (_press == null)
            {
                if (!IsPressed || !UiMotion.Enabled || RenderTransform != Transform.Identity) return;
                RenderTransformOrigin = new Point(.5, .5);
                RenderTransform = _press = new ScaleTransform();
            }
            if (ReferenceEquals(RenderTransform, _press))
                UiMotion.AnimateScale(_press, IsPressed ? (ActualWidth > 128 ? .992 : .972) : 1, IsPressed ? 65 : 125);
        }
    }

    internal static Button RowButton(string name)
    {
        var button = new ActionButton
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
        Add(UIElement.IsKeyboardFocusedProperty, Border.BorderBrushProperty, "UiTheme.FocusBorder");
        return template;
    }

    public static Button CreatePillButton(string text, bool primary = false, bool lagoon = false, bool quiet = false, bool danger = false)
    {
            Brush bg = primary ? PrimaryBtnBg : danger ? DangerSoft : quiet ? Brushes.Transparent : CardWhite;
        Brush fg = primary ? PrimaryBtnFg : danger ? DangerText : InkPrimary;
        Brush border = primary ? PrimaryBtnBg : danger ? DangerCardBorder : quiet ? Brushes.Transparent : LineBorder;

        var btn = new ActionButton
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

        btn.HorizontalContentAlignment = HorizontalAlignment.Center;
        btn.Template = primary ? ActionTemplate : danger ? DangerTemplate : quiet ? GhostTemplate : NormalTemplate;
        btn.UseLayoutRounding = true;
        btn.SnapsToDevicePixels = true;
        return btn;
    }

    // Templates contain dynamic resources only. Reuse across rows, flyouts and recycled messages.
    private static readonly ControlTemplate NormalTemplate = MakeButtonTemplate(false, false, false);
    private static readonly ControlTemplate GhostTemplate = MakeButtonTemplate(false, false, true);
    private static readonly ControlTemplate DangerTemplate = MakeButtonTemplate(false, true, false);
    private static readonly ControlTemplate ActionTemplate = MakeButtonTemplate(true, false, false);

    private static ControlTemplate MakeButtonTemplate(bool primary, bool danger, bool quiet)
    {
        var template = new ControlTemplate(typeof(Button));
        var bd = new FrameworkElementFactory(typeof(Border));
        bd.Name = "bd";
        bd.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        bd.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
        bd.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Control.BorderThicknessProperty));
        bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
        bd.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));

        var cp = new FrameworkElementFactory(typeof(ContentPresenter));
        cp.SetValue(FrameworkElement.HorizontalAlignmentProperty, new TemplateBindingExtension(Control.HorizontalContentAlignmentProperty));
        cp.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        bd.AppendChild(cp);
        template.VisualTree = bd;

        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Border.BackgroundProperty,
            primary ? Dyn("UiTheme.PrimaryBtnHover") : danger ? Dyn("UiTheme.DangerSoft") : Dyn("UiTheme.CardHover"), "bd"));
        hover.Setters.Add(new Setter(Border.BorderBrushProperty,
            primary ? Dyn("UiTheme.PrimaryBtnHover") : danger ? Dyn("UiTheme.DangerText") : (quiet ? Brushes.Transparent : Dyn("UiTheme.LineStrong")), "bd"));
        template.Triggers.Add(hover);

        var pressed = new Trigger { Property = Button.IsPressedProperty, Value = true };
        pressed.Setters.Add(new Setter(UIElement.OpacityProperty, .82, "bd"));
        template.Triggers.Add(pressed);

        var keyboardFocus = new Trigger { Property = UIElement.IsKeyboardFocusedProperty, Value = true };
        keyboardFocus.Setters.Add(new Setter(Border.BorderBrushProperty, Dyn("UiTheme.FocusBorder"), "bd"));
        template.Triggers.Add(keyboardFocus);
        var disabled = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
        disabled.Setters.Add(new Setter(UIElement.OpacityProperty, 0.42, "bd"));
        template.Triggers.Add(disabled);

        return template;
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
        var tb = CreateInput(placeholder, multiline);
        tb.FontSize = 12.6;
        tb.Padding = new Thickness(10, 6.5, 10, 6.5);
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
    public static bool Enabled => SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast;

    // Long-running effects only have clocks while their host is on screen.
    internal static void WatchMotion(FrameworkElement host, Action<bool> update)
    {
        Window? window = null;
        bool attached = false;
        void Refresh() => update(attached && host.IsVisible && Enabled &&
            window?.WindowState != WindowState.Minimized);
        void OnState(object? sender, EventArgs e) => Refresh();
        void OnPreference(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName is not (nameof(SystemParameters.ClientAreaAnimation) or nameof(SystemParameters.HighContrast) or null or "")) return;
            if (host.Dispatcher.CheckAccess()) Refresh();
            else host.Dispatcher.InvokeAsync(Refresh);
        }
        void Attach()
        {
            if (attached) return;
            attached = true;
            window = Window.GetWindow(host);
            if (window != null) window.StateChanged += OnState;
            SystemParameters.StaticPropertyChanged += OnPreference;
            Refresh();
        }
        host.Loaded += (_, _) => Attach();
        host.IsVisibleChanged += (_, _) => { if (attached) Refresh(); };
        host.Unloaded += (_, _) =>
        {
            attached = false;
            if (window != null) window.StateChanged -= OnState;
            SystemParameters.StaticPropertyChanged -= OnPreference;
            window = null;
            update(false);
        };
        if (host.IsLoaded) Attach();
    }

    private static readonly ExponentialEase OutExpo = new() { EasingMode = EasingMode.EaseOut, Exponent = 5.0 };
    private static readonly CubicEase OutCubic = new() { EasingMode = EasingMode.EaseOut };
    private static readonly QuinticEase OutQuint = new() { EasingMode = EasingMode.EaseOut };

    private static void Tween(IAnimatable target, DependencyProperty property, double from, double to, int ms,
        IEasingFunction ease, int delay = 0)
    {
        if (!Enabled || (Math.Abs(from - to) < .0001 && delay == 0))
        {
            target.BeginAnimation(property, null);
            return;
        }
        target.BeginAnimation(property, new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(ms))
        {
            BeginTime = TimeSpan.FromMilliseconds(delay), EasingFunction = ease, FillBehavior = FillBehavior.Stop
        });
    }

    public static void SlideFadeIn(UIElement element, double fromY = 10, double fromX = 0, int durationMs = 190, int delayMs = 0)
    {
        var offset = new TranslateTransform();
        element.RenderTransform = offset;
        element.Opacity = 1;
        if (!Enabled)
        {
            element.BeginAnimation(UIElement.OpacityProperty, null);
            return;
        }
        var time = Math.Clamp(durationMs, 90, 220);
        // Delayed animation clocks show the base value while waiting. Start the fade
        // with a zero key frame instead, so a staggered item never flashes on screen.
        if (delayMs > 0)
        {
            var fade = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
            fade.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
            fade.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(delayMs))));
            fade.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(delayMs + time)), OutCubic));
            element.BeginAnimation(UIElement.OpacityProperty, fade);
        }
        else Tween(element, UIElement.OpacityProperty, .14, 1, Math.Min(time, 150), OutCubic);
        Tween(offset, TranslateTransform.YProperty, fromY, 0, time, OutExpo, delayMs);
        Tween(offset, TranslateTransform.XProperty, fromX, 0, time, OutExpo, delayMs);
    }

    public static void CrossfadeStage(UIElement element)
    {
        var offset = new TranslateTransform();
        element.RenderTransform = offset;
        double start = element.Opacity is > .8 and < 1 ? element.Opacity : .78;
        element.SetCurrentValue(UIElement.OpacityProperty, 1d);
        Tween(element, UIElement.OpacityProperty, start, 1, 110, OutCubic);
        Tween(offset, TranslateTransform.YProperty, 3, 0, 145, OutQuint);
    }

    public static void SpringPopIn(UIElement element, double fromScale = 0.96, double fromY = 10.0, double stiffness = 430.0, double damping = 29.0, Point? origin = null)
    {
        element.Opacity = 1;
        if (!Enabled)
        {
            element.BeginAnimation(UIElement.OpacityProperty, null);
            element.RenderTransform = Transform.Identity;
            return;
        }
        var scale = new ScaleTransform();
        var move = new TranslateTransform();
        var group = new TransformGroup();
        group.Children.Add(scale);
        group.Children.Add(move);
        element.RenderTransformOrigin = origin ?? new Point(.5, .5);
        element.RenderTransform = group;
        int ms = (int)Math.Clamp(3000 * damping / stiffness, 145, 225);
        double initial = Math.Clamp(fromScale, .974, 1.015);
        Tween(element, UIElement.OpacityProperty, .45, 1, 115, OutCubic);
        Tween(scale, ScaleTransform.ScaleXProperty, initial, 1, ms, OutQuint);
        Tween(scale, ScaleTransform.ScaleYProperty, initial, 1, ms, OutQuint);
        Tween(move, TranslateTransform.YProperty, Math.Clamp(fromY, -7, 7), 0, ms, OutQuint);
    }

    private static bool ChildCanScroll(ScrollViewer owner, object source, int delta)
    {
        // Honour the innermost editor, code block or reasoning panel until it reaches an edge.
        for (var node = source as DependencyObject; node != null && node != owner;)
        {
            if (node is ScrollViewer nested && (delta > 0 ? nested.VerticalOffset > .5 :
                nested.ScrollableHeight - nested.VerticalOffset > .5)) return true;
            node = node is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node);
        }
        return false;
    }

    public static Action AttachSmoothScroll(ScrollViewer sv, Action<Action<double>>? registerShift = null)
    {
        double targetOffset = 0;
        double lastPosition = double.NaN;
        int stalls = 0;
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
            stalls = Math.Abs(cur - lastPosition) < .01 ? stalls + 1 : 0;
            lastPosition = cur;
            if (!sv.IsVisible || !Enabled || stalls >= 4)
            {
                if (sv.IsVisible) sv.ScrollToVerticalOffset(targetOffset);
                Stop();
                return;
            }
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
            if (!Enabled || e.Delta == 0 || sv.ScrollableHeight <= .5 || ChildCanScroll(sv, e.OriginalSource, e.Delta)) return;
            int lines = SystemParameters.WheelScrollLines;
            if (lines == 0) { e.Handled = true; return; }
            e.Handled = true;
            if (!active) targetOffset = sv.VerticalOffset;
            if (active && Math.Sign(e.Delta) == Math.Sign(targetOffset - sv.VerticalOffset))
                targetOffset = sv.VerticalOffset; // Respond immediately to a reversed wheel.
            double distance = lines < 0 ? sv.ViewportHeight : Math.Min(sv.ViewportHeight, 26d * lines);
            targetOffset = Math.Clamp(targetOffset - e.Delta * distance / 120d, 0, sv.ScrollableHeight);
            if (!active && Math.Abs(targetOffset - sv.VerticalOffset) > .1)
            {
                active = true;
                stalls = 0;
                lastPosition = double.NaN;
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
        sv.IsVisibleChanged += (_, _) => { if (!sv.IsVisible) Stop(); };
        sv.PreviewKeyDown += (_, _) => Stop();
        sv.PreviewMouseDown += (_, _) => Stop();
        return Stop;
    }

    public static void PopOpen(UIElement element, Point? origin = null)
    {
        SpringPopIn(element, fromScale: .978, fromY: 5, stiffness: 490, damping: 30, origin: origin ?? new Point(.5, 0));
    }

    public static void AnimateScale(ScaleTransform st, double target, int ms = 140)
    {
        double x = st.ScaleX, y = st.ScaleY;
        st.ScaleX = st.ScaleY = target;
        Tween(st, ScaleTransform.ScaleXProperty, x, target, ms, OutQuint);
        Tween(st, ScaleTransform.ScaleYProperty, y, target, ms, OutQuint);
    }

    public static void AttachSpring(FrameworkElement el, double hoverScale = 1.025, double pressScale = .965)
    {
        var scale = new ScaleTransform();
        el.RenderTransformOrigin = new Point(.5, .5);
        el.RenderTransform = scale;
        double hover = Math.Min(hoverScale, 1.025);
        el.MouseEnter += (_, _) => { if (Enabled) AnimateScale(scale, hover); };
        el.MouseLeave += (_, _) => AnimateScale(scale, 1);
        el.PreviewMouseLeftButtonDown += (_, _) => { if (Enabled) AnimateScale(scale, Math.Max(pressScale, .96), 75); };
        el.PreviewMouseLeftButtonUp += (_, _) => AnimateScale(scale, el.IsMouseOver && Enabled ? hover : 1);
        el.LostMouseCapture += (_, _) => AnimateScale(scale, 1);
    }

    public static void AnimateOpacity(UIElement el, double to, int ms = 150)
    {
        double from = el.Opacity;
        el.SetCurrentValue(UIElement.OpacityProperty, to);
        Tween(el, UIElement.OpacityProperty, from, to, ms, OutCubic);
    }

    public static void AnimateY(TranslateTransform trans, double to, int ms = 160, bool spring = false)
    {
        double from = trans.Y;
        trans.Y = to;
        Tween(trans, TranslateTransform.YProperty, from, to, ms, spring ? OutExpo : OutCubic);
    }

    public static void AnimateX(TranslateTransform trans, double to, int ms = 145)
    {
        double from = trans.X;
        trans.X = to;
        Tween(trans, TranslateTransform.XProperty, from, to, ms, OutQuint);
    }

    public static void PulseBorder(Border card, Color pulseHex, Color restoreHex, int ms = 520)
    {
        if (!Enabled) return;
        // Keep the original local brush. Replacing it would disconnect the composer focus handler.
        if (card.BorderBrush is not SolidColorBrush brush || brush.IsFrozen || ReferenceEquals(brush, UiTheme.SurfaceComposerBorder)) return;
        var anim = new ColorAnimationUsingKeyFrames { Duration = TimeSpan.FromMilliseconds(ms), FillBehavior = FillBehavior.Stop };
        anim.KeyFrames.Add(new EasingColorKeyFrame(pulseHex, KeyTime.FromPercent(.20), OutCubic));
        anim.KeyFrames.Add(new EasingColorKeyFrame(brush.GetAnimationBaseValue(SolidColorBrush.ColorProperty) is Color c ? c : restoreHex,
            KeyTime.FromPercent(1), OutCubic));
        brush.BeginAnimation(SolidColorBrush.ColorProperty, anim);
    }

    private static void ChangeColor(SolidColorBrush brush, Color color, int ms)
    {
        Color from = brush.Color;
        brush.Color = color;
        brush.BeginAnimation(SolidColorBrush.ColorProperty, Enabled && from != color ?
            new ColorAnimation(from, color, TimeSpan.FromMilliseconds(ms)) { EasingFunction = OutCubic, FillBehavior = FillBehavior.Stop } : null);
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
            ChangeColor(bgBrush, hoverBg, 110);
            if (nudgeX != null) AnimateX(nudgeX, nudgePx, 130);
        };
        target.MouseLeave += (_, _) =>
        {
            if (skipCheck?.Invoke() == true) return;
            ChangeColor(bgBrush, cleanNormal, 130);
            if (nudgeX != null) AnimateX(nudgeX, 0, 130);
        };
    }

    public static void AttachComposerFocusGlow(Border card, UIElement focusTarget, DropShadowEffect shadow)
    {
        var borderBrush = new SolidColorBrush(UiTheme.SurfaceComposerBorder.Color);
        card.BorderBrush = borderBrush;

        void ApplyState(bool focused, bool hovered)
        {
            var idle = UiTheme.SurfaceComposerBorder.Color;
            var border = focused ? UiTheme.Spruce.Color : hovered ? UiTheme.LineStrong.Color : idle;
            ChangeColor(borderBrush, border, 135);
            // Avoid recomputing a large blur on every frame of the focus transition.
            shadow.BlurRadius = 18;
            shadow.Opacity = UiTheme.IsLightTheme ? (focused ? .09 : .055) : (focused ? .25 : .16);
            shadow.Color = UiTheme.IsLightTheme ? Color.FromRgb(28, 47, 90) : Colors.Black;
        }

        void Sync(bool _) => ApplyState(focusTarget.IsKeyboardFocusWithin, card.IsMouseOver);
        card.Loaded += (_, _) => { UiTheme.ThemeChanged += Sync; Sync(false); };
        card.Unloaded += (_, _) => UiTheme.ThemeChanged -= Sync;
        focusTarget.IsKeyboardFocusWithinChanged += (_, _) => Sync(false);
        card.MouseEnter += (_, _) => Sync(false);
        card.MouseLeave += (_, _) => Sync(false);
    }

    private static readonly DependencyProperty ShimmerRefresh = DependencyProperty.RegisterAttached(
        "ShimmerRefresh", typeof(Action<bool>), typeof(UiMotion), new PropertyMetadata(null));

    internal static void SetShimmer(TextBlock tb, bool live)
    {
        if (tb.GetValue(ShimmerRefresh) is Action<bool> set)
            set(live);
        else if (live) AttachShimmerText(tb);
    }

    public static void AttachShimmerText(TextBlock tb)
    {
        if (tb.GetValue(ShimmerRefresh) is Action<bool> existing)
        {
            existing(true);
            return;
        }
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
        bool visible = false, live = true;
        void Refresh()
        {
            bool play = visible && live;
            tb.Foreground = play ? grad : UiTheme.InkMuted;
            tx.BeginAnimation(TranslateTransform.XProperty, play ? anim : null);
        }
        tb.SetValue(ShimmerRefresh, new Action<bool>(next =>
        {
            if (live == next) return;
            live = next;
            Refresh();
        }));
        WatchMotion(tb, active =>
        {
            visible = active;
            Refresh();
        });
    }

    public static void AnimateFold(FrameworkElement target, bool open)
    {
        if (!Enabled)
        {
            target.BeginAnimation(UIElement.OpacityProperty, null);
            target.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            target.Opacity = open ? 1 : 0;
            return;
        }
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
        if (open && Enabled)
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
        SlideFadeIn(heading, fromY: 4, durationMs: 170);
        return heading;
    }
}
