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
    // Velvet Obsidian Layered Palette (Claude Desktop × Linear × Raycast Craft)
    public static readonly Brush PineRail = BrushHex("#08090D");
    public static readonly SolidColorBrush PineActive = BrushHex("#181B24");
    public static readonly Brush LinenSidebar = MakeLinear("#0B0C11", "#090A0F", 90);
    public static readonly Brush WarmPaper = MakeLinear("#0A0B10", "#08090D", 135);

    public static readonly SolidColorBrush CardWhite = BrushHex("#13151D");
    public static readonly SolidColorBrush CardSoft = BrushHex("#0E1017");
    public static readonly SolidColorBrush CardHover = BrushHex("#1B1F2B");
    public static readonly SolidColorBrush InputBg = BrushHex("#0C0E14");

    public static readonly SolidColorBrush LineBorder = BrushHex("#1F2330");
    public static readonly SolidColorBrush LineStrong = BrushHex("#343A4F");
    public static readonly Brush TopRimBrush = MakeLinear("#30364A", "#1C202C", 90);

    // Precision Typography Ink Hierarchy
    public static readonly SolidColorBrush InkPrimary = BrushHex("#F4F4F6");
    public static readonly SolidColorBrush InkSecondary = BrushHex("#A1A6B5");
    public static readonly SolidColorBrush InkMuted = BrushHex("#686E80");

    // Restrained Precision Accents (Zero Cheap Neon Gradients)
    public static readonly SolidColorBrush Spruce = BrushHex("#6366F1");
    public static readonly Brush NebulaGradient = MakeLinear("#242836", "#31374A", 15);
    public static readonly SolidColorBrush SpruceHover = BrushHex("#818CF8");
    public static readonly SolidColorBrush SpruceSoft = BrushHex("#171929");

    public static readonly SolidColorBrush Emerald = BrushHex("#10B981");
    public static readonly SolidColorBrush EmeraldSoft = BrushHex("#0E221B");

    // Secondary Delegation Violet (Muted)
    public static readonly SolidColorBrush Terracotta = BrushHex("#A78BFA");
    public static readonly SolidColorBrush TerracottaSoft = BrushHex("#1B1829");

    // Telemetry Ice-Blue Accent
    public static readonly SolidColorBrush Lagoon = BrushHex("#60A5FA");
    public static readonly SolidColorBrush LagoonSoft = BrushHex("#111B2B");

    // Precision Amber Waiting State
    public static readonly SolidColorBrush AmberText = BrushHex("#FBBF24");
    public static readonly SolidColorBrush AmberSoft = BrushHex("#1F190E");
    public static readonly SolidColorBrush AmberBorder = BrushHex("#5C461B");

    // Precision Crimson Error / Stop
    public static readonly SolidColorBrush DangerText = BrushHex("#F87171");
    public static readonly SolidColorBrush DangerSoft = BrushHex("#261318");

    public static readonly FontFamily BodyFont = new("Segoe UI, Microsoft YaHei UI");
    public static readonly FontFamily MonoFont = new("Cascadia Mono, Consolas, Microsoft YaHei UI");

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
        ph.SetValue(TextBlock.ForegroundProperty, InkMuted);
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
        focusTrig.Setters.Add(new Setter(Border.BorderBrushProperty, BrushHex("#525A73"), "bd"));
        tpl.Triggers.Add(focusTrig);
        tb.Template = tpl;
        return tb;
    }

    public static Button CreatePillButton(string text, bool primary = false, bool lagoon = false, bool quiet = false, bool danger = false)
    {
        Brush bg = primary ? BrushHex("#F4F4F6") : danger ? DangerSoft : lagoon ? LagoonSoft : quiet ? Brushes.Transparent : CardWhite;
        Brush fg = primary ? BrushHex("#09090B") : danger ? DangerText : lagoon ? Lagoon : InkPrimary;
        Brush border = primary ? BrushHex("#FFFFFF") : danger ? BrushHex("#5C232F") : lagoon ? BrushHex("#243957") : quiet ? Brushes.Transparent : LineBorder;

        var btn = new Button
        {
            Content = text,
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
            primary ? BrushHex("#FFFFFF") : danger ? BrushHex("#3B1B23") : lagoon ? BrushHex("#18273D") : CardHover, "bd"));
        hover.Setters.Add(new Setter(Border.BorderBrushProperty,
            primary ? BrushHex("#FFFFFF") : danger ? DangerText : LineStrong, "bd"));
        template.Triggers.Add(hover);

        var disabled = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
        disabled.Setters.Add(new Setter(UIElement.OpacityProperty, 0.42, "bd"));
        template.Triggers.Add(disabled);

        btn.Template = template;
        btn.UseLayoutRounding = true;
        btn.SnapsToDevicePixels = true;
        var pressShift = new TranslateTransform(0, 0);
        btn.RenderTransform = pressShift;
        btn.PreviewMouseLeftButtonDown += (_, _) => UiMotion.AnimateY(pressShift, 1.0, 80);
        btn.PreviewMouseLeftButtonUp += (_, _) => UiMotion.AnimateY(pressShift, 0.0, 170, spring: true);
        btn.MouseLeave += (_, _) => UiMotion.AnimateY(pressShift, 0.0, 140);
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

    public static Border CreateBadge(string text, Brush bg, Brush fg, Brush? border = null)
    {
        return new Border
        {
            Background = bg,
            BorderBrush = border ?? bg,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(7, 2, 7, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = text,
                FontFamily = BodyFont,
                FontSize = 10.8,
                FontWeight = FontWeights.Medium,
                Foreground = fg,
            }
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
    public static FrameworkElement CreateMarkdownElement(string? markdown, Brush defaultFg, double fontSize = 13.5)
    {
        string src = (markdown ?? "").Replace("\r\n", "\n").TrimEnd();
        if (string.IsNullOrEmpty(src))
        {
            return new TextBlock { Text = "", FontSize = fontSize, Foreground = defaultFg };
        }

        var root = new StackPanel();
        var lines = src.Split('\n');
        bool inCodeFence = false;
        string codeLang = "";
        var codeBuf = new List<string>();
        var paraBuf = new List<string>();

        void FlushParagraph()
        {
            if (paraBuf.Count == 0) return;
            string joined = string.Join("\n", paraBuf);
            paraBuf.Clear();
            var tb = BuildInlineTextBlock(joined, defaultFg, fontSize);
            tb.Margin = new Thickness(0, 0, 0, 6);
            root.Children.Add(tb);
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
                Background = BrushHex("#12141B"),
                LastChildFill = false,
            };
            var headerBar = new Border
            {
                Background = BrushHex("#12141B"),
                BorderBrush = BrushHex("#222530"),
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
                Background = BrushHex("#1A1D26"),
                BorderBrush = BrushHex("#2A2E3B"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(8, 2, 8, 2),
                Cursor = System.Windows.Input.Cursors.Hand,
                Child = copyText,
            };
            copyCodeBtn.MouseEnter += (_, _) => copyCodeBtn.Background = BrushHex("#242836");
            copyCodeBtn.MouseLeave += (_, _) => copyCodeBtn.Background = BrushHex("#1A1D26");
            copyCodeBtn.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                try { Clipboard.SetText(code); } catch { }
                copyText.Text = "✓ 已复制";
                copyText.Foreground = BrushHex("#10B981");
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

            codeStack.Children.Add(new TextBox
            {
                Text = code,
                IsReadOnly = true,
                FontFamily = MonoFont,
                FontSize = Math.Max(11.5, fontSize - 1.2),
                Foreground = BrushHex("#E4E4E7"),
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(12, 10, 12, 11),
                TextWrapping = TextWrapping.Wrap,
            });

            var codeBorder = new Border
            {
                Background = BrushHex("#0B0C10"),
                BorderBrush = BrushHex("#222530"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(9),
                Margin = new Thickness(0, 4, 0, 8),
                Child = codeStack,
            };
            root.Children.Add(codeBorder);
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

        Border BuildTableElement(List<string> headers, List<TextAlignment> aligns, List<List<string>> rows)
        {
            int cols = Math.Max(headers.Count, aligns.Count);
            foreach (var r in rows) cols = Math.Max(cols, r.Count);
            var grid = new Grid();
            for (int c = 0; c < cols; c++)
            {
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 72 });
            }
            int totalRows = 1 + rows.Count;
            for (int r = 0; r < totalRows; r++)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            }

            void AddRow(int rIdx, List<string> cells, bool isHeader)
            {
                Brush rowBg = isHeader
                    ? BrushHex("#161A26")
                    : (rIdx % 2 == 1 ? BrushHex("#0D1018") : BrushHex("#10141E"));
                Brush borderLine = BrushHex("#202636");
                for (int c = 0; c < cols; c++)
                {
                    string cellText = c < cells.Count ? cells[c] : "";
                    TextAlignment align = c < aligns.Count ? aligns[c] : TextAlignment.Left;
                    var tb = BuildInlineTextBlock(cellText, isHeader ? InkPrimary : defaultFg, Math.Max(11.5, fontSize - 0.6));
                    if (isHeader) tb.FontWeight = FontWeights.SemiBold;
                    tb.TextAlignment = align;
                    tb.LineHeight = Math.Max(18, (fontSize - 0.6) * 1.48);
                    var cellBorder = new Border
                    {
                        Background = rowBg,
                        BorderBrush = borderLine,
                        BorderThickness = new Thickness(
                            c == 0 ? 0 : 1,
                            0,
                            0,
                            rIdx < totalRows - 1 ? 1 : 0),
                        Padding = new Thickness(11, isHeader ? 8 : 7, 11, isHeader ? 8 : 7),
                        Child = tb,
                    };
                    Grid.SetRow(cellBorder, rIdx);
                    Grid.SetColumn(cellBorder, c);
                    grid.Children.Add(cellBorder);
                }
            }

            AddRow(0, headers, isHeader: true);
            for (int r = 0; r < rows.Count; r++)
            {
                AddRow(r + 1, rows[r], isHeader: false);
            }

            var innerClip = new Border
            {
                CornerRadius = new CornerRadius(8),
                ClipToBounds = true,
                Child = new ScrollViewer
                {
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                    Content = grid,
                },
            };
            return new Border
            {
                Background = BrushHex("#0D1018"),
                BorderBrush = BrushHex("#242A3B"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(9),
                Margin = new Thickness(0, 4, 0, 8),
                Child = innerClip,
            };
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

            // GFM Markdown Table (| H1 | H2 | + separator row | :--- | ---: |)
            if (trimmed.Contains('|')
                && lineIdx + 1 < lines.Length
                && IsTableSeparatorLine(lines[lineIdx + 1], out var colAligns))
            {
                var headerCells = SplitTableRow(rawLine);
                if (headerCells.Count >= 1)
                {
                    FlushParagraph();
                    var bodyRows = new List<List<string>>();
                    lineIdx += 2; // 跳过表头与分隔行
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
                    root.Children.Add(BuildTableElement(headerCells, colAligns, bodyRows));
                    continue;
                }
            }

            // Headings (#, ##, ###, ####)
            if (trimmed.StartsWith('#'))
            {
                int level = 0;
                while (level < trimmed.Length && trimmed[level] == '#') level++;
                if (level is >= 1 and <= 4 && level < trimmed.Length && trimmed[level] == ' ')
                {
                    FlushParagraph();
                    string hText = trimmed[(level + 1)..].Trim();
                    double hSize = level switch { 1 => fontSize + 3.0, 2 => fontSize + 1.8, 3 => fontSize + 0.8, _ => fontSize + 0.2 };
                    var hTb = BuildInlineTextBlock(hText, InkPrimary, hSize);
                    hTb.FontWeight = FontWeights.Bold;
                    hTb.Margin = new Thickness(0, root.Children.Count == 0 ? 0 : 6, 0, 4);
                    root.Children.Add(hTb);
                    continue;
                }
            }

            // Blockquote (> ...)
            if (trimmed.StartsWith("> ") || trimmed == ">")
            {
                FlushParagraph();
                string qText = trimmed.Length > 2 ? trimmed[2..].Trim() : "";
                var qBorder = new Border
                {
                    BorderBrush = Spruce,
                    BorderThickness = new Thickness(3, 0, 0, 0),
                    Padding = new Thickness(10, 2, 4, 2),
                    Margin = new Thickness(0, 2, 0, 6),
                    Child = BuildInlineTextBlock(qText, InkSecondary, fontSize - 0.3),
                };
                root.Children.Add(qBorder);
                continue;
            }

            // Unordered List (- / * / •)
            if (trimmed.StartsWith("- ") || trimmed.StartsWith("* ") || trimmed.StartsWith("• "))
            {
                FlushParagraph();
                string itemText = trimmed[2..].Trim();
                int indent = Math.Min(28, (rawLine.Length - trimmed.Length) * 6);
                var row = new DockPanel { Margin = new Thickness(indent, 0, 0, 4) };
                var bullet = new TextBlock
                {
                    Text = "•",
                    Foreground = Lagoon,
                    FontWeight = FontWeights.Bold,
                    FontSize = fontSize,
                    Width = 14,
                    VerticalAlignment = VerticalAlignment.Top,
                };
                DockPanel.SetDock(bullet, Dock.Left);
                row.Children.Add(bullet);
                row.Children.Add(BuildInlineTextBlock(itemText, defaultFg, fontSize));
                root.Children.Add(row);
                continue;
            }

            // Ordered List (1. / 2. / 1、)
            var numMatch = NumberedListRegex.Match(trimmed);
            if (numMatch.Success)
            {
                FlushParagraph();
                int indent = Math.Min(28, (rawLine.Length - trimmed.Length) * 6);
                var row = new DockPanel { Margin = new Thickness(indent, 0, 0, 4) };
                var numBlock = new TextBlock
                {
                    Text = numMatch.Groups[1].Value,
                    Foreground = BrushHex("#A5B4FC"),
                    FontWeight = FontWeights.SemiBold,
                    FontSize = fontSize,
                    MinWidth = 20,
                    Margin = new Thickness(0, 0, 4, 0),
                    VerticalAlignment = VerticalAlignment.Top,
                };
                DockPanel.SetDock(numBlock, Dock.Left);
                row.Children.Add(numBlock);
                row.Children.Add(BuildInlineTextBlock(numMatch.Groups[2].Value, defaultFg, fontSize));
                root.Children.Add(row);
                continue;
            }

            paraBuf.Add(rawLine);
        }

        if (inCodeFence && codeBuf.Count > 0) FlushCodeFence();
        FlushParagraph();

        if (root.Children.Count == 1 && root.Children[0] is FrameworkElement single)
        {
            // 必须先从临时容器 root 解除逻辑父子关系，否则加入消息卡片时会触发 WPF InvalidOperationException 闪退！
            root.Children.Clear();
            single.Margin = new Thickness(0);
            return single;
        }
        if (root.Children.Count > 0 && root.Children[^1] is FrameworkElement last)
        {
            last.Margin = new Thickness(last.Margin.Left, last.Margin.Top, last.Margin.Right, 0);
        }
        return root;
    }

    private static TextBlock BuildInlineTextBlock(string text, Brush fg, double fontSize)
    {
        var tb = new TextBlock
        {
            FontFamily = BodyFont,
            FontSize = fontSize,
            Foreground = fg,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = Math.Round(fontSize * 1.55),
        };
        int pos = 0;
        foreach (Match m in InlineMarkdownRegex.Matches(text))
        {
            if (m.Index > pos)
            {
                tb.Inlines.Add(new Run(text[pos..m.Index]));
            }
            string tok = m.Value;
            if (tok.StartsWith("**") && tok.EndsWith("**") && tok.Length > 4)
            {
                tb.Inlines.Add(new Run(tok[2..^2])
                {
                    FontWeight = FontWeights.Bold,
                    Foreground = Brushes.White,
                });
            }
            else if (tok.StartsWith('`') && tok.EndsWith('`') && tok.Length > 2)
            {
                tb.Inlines.Add(new Run(" " + tok[1..^1] + " ")
                {
                    FontFamily = MonoFont,
                    FontSize = Math.Max(11.5, fontSize - 1.0),
                    Foreground = BrushHex("#E4E4E7"),
                    Background = BrushHex("#1B1E28"),
                });
            }
            else
            {
                tb.Inlines.Add(new Run(tok));
            }
            pos = m.Index + m.Length;
        }
        if (pos < text.Length)
        {
            tb.Inlines.Add(new Run(text[pos..]));
        }
        return tb;
    }
}

/// <summary>
/// Hardware-accelerated WPF animation helpers for silky-smooth UI transitions.
/// </summary>
public static class UiMotion
{
    private static readonly CubicEase OutCubic = new() { EasingMode = EasingMode.EaseOut };
    private static readonly BackEase OutSpring = new() { EasingMode = EasingMode.EaseOut, Amplitude = 0.35 };

    public static void SlideFadeIn(UIElement element, double fromY = 14, double fromX = 0, int durationMs = 240, int delayMs = 0)
    {
        var trans = new TranslateTransform(fromX, fromY);
        element.RenderTransform = trans;
        element.Opacity = 0;

        var dur = new Duration(TimeSpan.FromMilliseconds(durationMs));
        var begin = TimeSpan.FromMilliseconds(delayMs);

        var fade = new DoubleAnimation(0, 1, dur) { BeginTime = begin, EasingFunction = OutCubic };
        element.BeginAnimation(UIElement.OpacityProperty, fade);

        if (Math.Abs(fromY) > 0.01)
        {
            var animY = new DoubleAnimation(fromY, 0, dur) { BeginTime = begin, EasingFunction = OutCubic };
            trans.BeginAnimation(TranslateTransform.YProperty, animY);
        }
        if (Math.Abs(fromX) > 0.01)
        {
            var animX = new DoubleAnimation(fromX, 0, dur) { BeginTime = begin, EasingFunction = OutCubic };
            trans.BeginAnimation(TranslateTransform.XProperty, animX);
        }
    }

    public static void CrossfadeStage(UIElement element)
    {
        SlideFadeIn(element, fromY: 8, fromX: 0, durationMs: 190);
    }

    public static void PopOpen(UIElement element)
    {
        var group = new TransformGroup();
        var scale = new ScaleTransform(0.95, 0.95);
        var trans = new TranslateTransform(0, 8);
        group.Children.Add(scale);
        group.Children.Add(trans);
        element.RenderTransformOrigin = new Point(0.5, 1.0);
        element.RenderTransform = group;
        element.Opacity = 0;

        var dur = new Duration(TimeSpan.FromMilliseconds(210));
        element.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, dur) { EasingFunction = OutCubic });
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.95, 1.0, dur) { EasingFunction = OutSpring });
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.95, 1.0, dur) { EasingFunction = OutSpring });
        trans.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(8, 0, dur) { EasingFunction = OutCubic });
    }

    public static void AttachSpring(FrameworkElement el, double hoverScale = 1.025, double pressScale = 0.96)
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

        el.MouseEnter += (_, _) => AnimateTo(hoverScale, 150, OutCubic);
        el.MouseLeave += (_, _) => AnimateTo(1.0, 180, OutCubic);
        el.PreviewMouseLeftButtonDown += (_, _) => AnimateTo(pressScale, 90, OutCubic);
        el.PreviewMouseLeftButtonUp += (_, _) => AnimateTo(el.IsMouseOver ? hoverScale : 1.0, 180, OutSpring);
    }

    public static void AnimateOpacity(UIElement el, double to, int ms = 160)
    {
        el.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(to, new Duration(TimeSpan.FromMilliseconds(ms)))
        {
            EasingFunction = OutCubic,
        });
    }

    public static void AnimateY(TranslateTransform trans, double to, int ms = 170, bool spring = false)
    {
        trans.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(to, new Duration(TimeSpan.FromMilliseconds(ms)))
        {
            EasingFunction = spring ? OutSpring : OutCubic,
        });
    }

    public static void AnimateX(TranslateTransform trans, double to, int ms = 150)
    {
        trans.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(to, new Duration(TimeSpan.FromMilliseconds(ms)))
        {
            EasingFunction = OutCubic,
        });
    }

    public static void AttachSmoothHover(Border target, Color normalBg, Color hoverBg, TranslateTransform? nudgeX = null, double nudgePx = 2.0, Func<bool>? skipCheck = null)
    {
        var bgBrush = new SolidColorBrush(normalBg);
        target.Background = bgBrush;
        target.MouseEnter += (_, _) =>
        {
            if (skipCheck?.Invoke() == true) return;
            bgBrush.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(hoverBg, new Duration(TimeSpan.FromMilliseconds(130))) { EasingFunction = OutCubic });
            if (nudgeX != null) AnimateX(nudgeX, nudgePx, 150);
        };
        target.MouseLeave += (_, _) =>
        {
            if (skipCheck?.Invoke() == true) return;
            bgBrush.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(normalBg, new Duration(TimeSpan.FromMilliseconds(160))) { EasingFunction = OutCubic });
            if (nudgeX != null) AnimateX(nudgeX, 0, 160);
        };
    }

    public static void AttachComposerFocusGlow(Border card, UIElement focusTarget, DropShadowEffect shadow)
    {
        var borderBrush = new SolidColorBrush(Color.FromRgb(0x28, 0x2D, 0x3D));
        card.BorderBrush = borderBrush;
        var idleColor = Color.FromRgb(0x28, 0x2D, 0x3D);
        var hoverColor = Color.FromRgb(0x3A, 0x42, 0x5A);
        var focusColor = Color.FromRgb(0x63, 0x66, 0xF1);

        void ApplyState(bool focused, bool hovered)
        {
            var dur = new Duration(TimeSpan.FromMilliseconds(200));
            Color c = focused ? focusColor : (hovered ? hoverColor : idleColor);
            borderBrush.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(c, dur) { EasingFunction = OutCubic });
            shadow.BeginAnimation(DropShadowEffect.OpacityProperty, new DoubleAnimation(focused ? 0.48 : 0.28, dur) { EasingFunction = OutCubic });
            shadow.BeginAnimation(DropShadowEffect.BlurRadiusProperty, new DoubleAnimation(focused ? 28.0 : 18.0, dur) { EasingFunction = OutCubic });
            shadow.Color = focused ? Color.FromRgb(0x31, 0x36, 0x7A) : Color.FromRgb(0x00, 0x00, 0x00);
        }

        focusTarget.GotKeyboardFocus += (_, _) => ApplyState(true, card.IsMouseOver);
        focusTarget.LostKeyboardFocus += (_, _) => ApplyState(false, card.IsMouseOver);
        card.MouseEnter += (_, _) => { if (!focusTarget.IsKeyboardFocusWithin) ApplyState(false, true); };
        card.MouseLeave += (_, _) => { if (!focusTarget.IsKeyboardFocusWithin) ApplyState(false, false); };
    }
}

/// <summary>
/// 真 3D 纵深星海透视画布：每颗星辰拥有 (X, Y, Z) 立体坐标，支持鼠标移动 3D 视差景深
/// 以及发送消息时的「星际跃迁微加速」动态反馈（零绿色）。
/// </summary>
public sealed class StarfieldBackdrop : Canvas
{
    private sealed class Star3D
    {
        public required Ellipse Dot;
        public double X; // -1.1 .. 1.1
        public double Y; // -1.1 .. 1.1
        public double Z; // 0.18 .. 1.0 (越小越近)
        public double BaseSize;
        public double BaseOpacity;
        public double Speed;
        public double Phase;
    }

    private readonly List<Star3D> _stars = new();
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

        // 极克制的 Linear / Vercel 风格顶部冷银环境聚光（摒弃廉价蓝紫高饱和光斑与彩色飘星）
        _nebulaA = new Ellipse
        {
            Width = 680,
            Height = 340,
            Fill = new RadialGradientBrush(Color.FromArgb(16, 180, 196, 224), Colors.Transparent),
        };
        SetLeft(_nebulaA, 140);
        SetTop(_nebulaA, -160);
        Children.Add(_nebulaA);

        _nebulaB = new Ellipse
        {
            Width = 460,
            Height = 280,
            Fill = new RadialGradientBrush(Color.FromArgb(10, 99, 102, 241), Colors.Transparent),
        };
        SetLeft(_nebulaB, 420);
        SetTop(_nebulaB, 260);
        Children.Add(_nebulaB);

        int subtleCount = Math.Min(starCount, 18);
        var rng = new Random(4207);
        for (int i = 0; i < subtleCount; i++)
        {
            double baseSize = i % 5 == 0 ? 1.8 : 1.2;
            double baseOp = 0.05 + rng.NextDouble() * 0.09;
            var dot = new Ellipse
            {
                Width = baseSize,
                Height = baseSize,
                Fill = UiTheme.BrushHex("#CBD5E1"),
                Opacity = baseOp,
            };
            Children.Add(dot);
            _stars.Add(new Star3D
            {
                Dot = dot,
                X = (rng.NextDouble() - 0.5) * 2.0,
                Y = (rng.NextDouble() - 0.5) * 2.0,
                Z = 0.35 + rng.NextDouble() * 0.65,
                BaseSize = baseSize,
                BaseOpacity = baseOp,
                Speed = 0.35 + rng.NextDouble() * 0.6,
                Phase = rng.NextDouble() * Math.PI * 2,
            });
        }

        SizeChanged += (_, _) => StepStars();
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(90) };
        _timer.Tick += (_, _) => StepStars();
        Loaded += (_, _) => { StepStars(); _timer.Start(); };
        Unloaded += (_, _) => _timer.Stop();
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
        double cx = w * 0.5;
        double cy = h * 0.5;

        _time += 0.055;
        _px += (_targetPx - _px) * 0.12;
        _py += (_targetPy - _py) * 0.12;
        _warpBoost *= 0.92;
        if (_warpBoost < 0.005) _warpBoost = 0;

        // 星云缓慢反向 3D 视差漂移
        SetLeft(_nebulaA, -120 - _px * 26);
        SetTop(_nebulaA, -140 - _py * 20);
        SetLeft(_nebulaB, Math.Max(120, w - 360) + _px * 34);
        SetTop(_nebulaB, Math.Max(80, h - 300) + _py * 24);

        double dz = 0.0012 + _warpBoost * 0.014;
        foreach (var s in _stars)
        {
            s.Z -= dz;
            if (s.Z < 0.16)
            {
                s.Z = 1.0;
            }
            double depthFactor = 1.0 / s.Z;
            double sx = cx + (s.X * 0.48 * w) * (0.45 + 0.55 * depthFactor * 0.42) - _px * 30.0 * (1.15 - s.Z);
            double sy = cy + (s.Y * 0.48 * h) * (0.45 + 0.55 * depthFactor * 0.42) - _py * 22.0 * (1.15 - s.Z);

            double sz = Math.Clamp(s.BaseSize * (0.65 + (1.0 - s.Z) * 0.95), 1.1, 4.8);
            s.Dot.Width = sz;
            s.Dot.Height = sz;
            SetLeft(s.Dot, sx);
            SetTop(s.Dot, sy);

            double wave = 0.5 + 0.5 * Math.Sin(_time * s.Speed + s.Phase);
            double proximity = 0.48 + (1.0 - s.Z) * 0.52;
            s.Dot.Opacity = Math.Clamp(s.BaseOpacity * proximity * (0.55 + 0.85 * wave + _warpBoost * 0.35), 0.08, 0.96);
        }
    }
}

// AvatarControl 已迁移至独立模块 GrokBotAvatar.cs（Grok Bot 风格 3D 圆润卡通形象 + 全局 60fps 视线追踪与自然眨眼）。

