using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace AgyWorkbench;

/// <summary>
/// 极简高级空间玻璃与 2.5D 活角色立体卡引擎（纯原生 WPF 硬件合成，零外部依赖）。
/// 以克制通透的顶缘微光折射、平滑弹簧阻尼与 4 层独立 Z-Depth 视差营造沉浸式立体触感。
/// </summary>
public static class SpatialGlass
{
    /// <summary>
    /// 精密曜石玻璃上缘中性银白微光描边（去除旧版蓝紫偏色）。
    /// </summary>
    public static LinearGradientBrush GlassRimBrush(byte topAlpha = 38, byte botAlpha = 10)
    {
        if (UiTheme.IsLightTheme)
        {
            var lb = new LinearGradientBrush(
                new GradientStopCollection
                {
                    new(Color.FromArgb((byte)Math.Min(255, topAlpha + 165), 220, 220, 226), 0.0),
                    new(Color.FromArgb((byte)Math.Min(255, botAlpha + 180), 228, 228, 232), 1.0),
                },
                90);
            lb.Freeze();
            return lb;
        }
        var b = new LinearGradientBrush(
            new GradientStopCollection
            {
                new(Color.FromArgb(topAlpha, 244, 244, 248), 0.0),
                new(Color.FromArgb((byte)(topAlpha * 0.45), 140, 148, 170), 0.42),
                new(Color.FromArgb(botAlpha, 80, 88, 110), 1.0),
            },
            90);
        b.Freeze();
        return b;
    }

    /// <summary>
    /// 空间悬浮面板底色（自动适配深色纯黑灰 / 浅色纯净白）。
    /// </summary>
    public static LinearGradientBrush IslandSurface(byte alphaTop = 242, byte alphaBot = 236)
    {
        if (UiTheme.IsLightTheme)
        {
            var lb = new LinearGradientBrush(
                new GradientStopCollection
                {
                    new(Color.FromArgb((byte)Math.Max((int)alphaTop, 246), 255, 255, 255), 0.0),
                    new(Color.FromArgb((byte)Math.Max((int)alphaBot, 244), 248, 248, 250), 1.0),
                },
                135);
            lb.Freeze();
            return lb;
        }
        var b = new LinearGradientBrush(
            new GradientStopCollection
            {
                new(Color.FromArgb(alphaTop, 22, 22, 24), 0.0),
                new(Color.FromArgb(alphaBot, 16, 16, 18), 1.0),
            },
            135);
        b.Freeze();
        return b;
    }

    /// <summary>
    /// 为主舞台应用空间景深后退 / 推回阻尼动效（弹窗或抽屉展开时形成前/中/后三层真实空间）。
    /// </summary>
    public static void SetDepthRecede(FrameworkElement stage, bool receded)
    {
        if (stage.RenderTransform is not ScaleTransform st)
        {
            st = new ScaleTransform(1.0, 1.0);
            stage.RenderTransformOrigin = new Point(0.5, 0.5);
            stage.RenderTransform = st;
        }
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var dur = new Duration(TimeSpan.FromMilliseconds(receded ? 260 : 300));
        double targetScale = receded ? 0.985 : 1.0;
        double targetOpacity = receded ? 0.78 : 1.0;
        st.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(targetScale, dur) { EasingFunction = ease });
        st.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(targetScale, dur) { EasingFunction = ease });
        stage.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(targetOpacity, dur) { EasingFunction = ease });
    }
}

/// <summary>
/// 2.5D 活角色多层景深空间玻璃立体卡：
/// - Layer 0（最深）：通透磨砂玻璃卡面 + 角色微光极光 + 细腻星轨刻度环（慢速反向视差）；
/// - Layer 1（中景）：半透明悬浮光盘底座 + 绕轨微光星点（中速视差）；
/// - Layer 2（前景主角）：高清放大版定制活角色（快速视差 + 跟随指针微歪头 + 温柔呼吸漂浮）；
/// - Layer 3（表层折射）：随鼠标斜向流淌的冷白玻璃镜面高光带 + 戳一戳弹性波纹。
/// </summary>
public sealed class LivingCharacterCard25D : Border
{
    private readonly Grid _layerBg;
    private readonly TranslateTransform _bgShift = new();

    private readonly Grid _layerMid;
    private readonly TranslateTransform _midShift = new();
    private readonly RotateTransform _orbitRot = new(0);

    private readonly Grid _layerHero;
    private readonly TranslateTransform _heroShift = new();
    private readonly RotateTransform _heroTilt = new(0);
    private readonly ScaleTransform _heroBounce = new(1, 1);

    private readonly Ellipse _rippleRing;
    private readonly ScaleTransform _rippleScale = new(1, 1);

    private readonly RadialGradientBrush _glassSheenBrush;
    private readonly Border _glassSheenOverlay;

    private readonly Border _cardShell;
    private readonly TranslateTransform _cardLift = new(0, 0);
    private readonly DropShadowEffect _cardShadow;

    private readonly DispatcherTimer _timer;
    private readonly double _parallaxStrength;

    private double _targetNx;
    private double _targetNy;
    private double _curNx;
    private double _curNy;
    private double _time;
    private double _pokeEnergy;
    private bool _hovered;

    public event Action? CharacterPoked;

    public LivingCharacterCard25D(
        string roleKey,
        string displayName,
        string roleTag,
        double width = 276,
        double height = 178,
        double avatarSize = 84,
        bool compact = false)
    {
        _parallaxStrength = compact ? 0.65 : 1.0;
        double cornerR = compact ? 22 : 26;

        Width = width;
        Height = height;
        Background = Brushes.Transparent;
        BorderThickness = new Thickness(0);
        Cursor = Cursors.Hand;
        ClipToBounds = false;
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        TextOptions.SetTextRenderingMode(this, TextRenderingMode.ClearType);
        RenderTransform = _cardLift;

        var (accentHex, glowRgb, auraHex) = ResolvePalette(roleKey);
        var accentBrush = UiTheme.BrushHex(accentHex);

        var cardBg = UiTheme.CardWhite;

        // 独立投影底板（统一纯中性底色，深浅双模自适应，杜绝外框裁剪漏边与文字发糊）
        _cardShadow = new DropShadowEffect
        {
            BlurRadius = 20,
            ShadowDepth = 4,
            Direction = 270,
            Opacity = UiTheme.IsLightTheme ? 0.10 : 0.34,
            Color = Colors.Black,
        };
        var shadowBackdrop = new Border
        {
            CornerRadius = new CornerRadius(cornerR),
            Background = UiTheme.CardWhite,
            Effect = _cardShadow,
            IsHitTestVisible = false,
        };

        var root = new Grid();
        void SyncRootClip()
        {
            double rw = root.ActualWidth;
            double rh = root.ActualHeight;
            if (rw > 1 && rh > 1)
            {
                double r = Math.Max(0, cornerR - 1.1);
                root.Clip = new RectangleGeometry(new Rect(0, 0, rw, rh), r, r);
            }
        }
        root.SizeChanged += (_, _) => SyncRootClip();

        // ---------------------------------------------------------------------
        // LAYER 0: 深层星云极光 + 细腻星轨圆弧（反向慢速视差，拉出后景景深）
        // ---------------------------------------------------------------------
        _layerBg = new Grid { IsHitTestVisible = false, RenderTransform = _bgShift };
        _layerBg.Children.Add(new Ellipse
        {
            Width = width * 0.92,
            Height = height * 1.12,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Fill = new RadialGradientBrush(Color.FromArgb(62, glowRgb.R, glowRgb.G, glowRgb.B), Colors.Transparent),
        });
        _layerBg.Children.Add(new Ellipse
        {
            Width = avatarSize * 1.92,
            Height = avatarSize * 1.92,
            Stroke = new SolidColorBrush(Color.FromArgb(34, 180, 200, 255)),
            StrokeThickness = 1,
            StrokeDashArray = new DoubleCollection { 4, 6 },
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, compact ? 0 : -14, 0, 0),
        });
        root.Children.Add(_layerBg);

        // ---------------------------------------------------------------------
        // LAYER 1: 中景悬浮折射光环 + 两颗静谧微光星点
        // ---------------------------------------------------------------------
        _layerMid = new Grid { IsHitTestVisible = false, RenderTransform = _midShift };
        var orbitRingHost = new Grid
        {
            Width = avatarSize * 1.62,
            Height = avatarSize * 1.62,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, compact ? 0 : -14, 0, 0),
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = _orbitRot,
        };
        orbitRingHost.Children.Add(new Ellipse
        {
            Stroke = new SolidColorBrush(Color.FromArgb(58, glowRgb.R, glowRgb.G, glowRgb.B)),
            StrokeThickness = 1.15,
        });
        orbitRingHost.Children.Add(new Ellipse
        {
            Width = 6,
            Height = 6,
            Fill = accentBrush,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, -3, 0),
            Effect = new DropShadowEffect { BlurRadius = 8, ShadowDepth = 0, Color = glowRgb, Opacity = 0.9 },
        });
        orbitRingHost.Children.Add(new Ellipse
        {
            Width = 4.5,
            Height = 4.5,
            Fill = UiTheme.BrushHex(auraHex),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(16, 12, 0, 0),
        });
        _layerMid.Children.Add(orbitRingHost);

        // 角色下方空间光盘倒影底座
        _layerMid.Children.Add(new Ellipse
        {
            Width = avatarSize * 1.06,
            Height = 14,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, avatarSize * 0.56 + (compact ? 4 : -8), 0, 0),
            Fill = new RadialGradientBrush(Color.FromArgb(74, glowRgb.R, glowRgb.G, glowRgb.B), Colors.Transparent),
        });
        root.Children.Add(_layerMid);

        // 戳一戳向外扩散的极细玻璃光环涟漪
        _rippleRing = new Ellipse
        {
            Width = avatarSize * 1.12,
            Height = avatarSize * 1.12,
            Stroke = accentBrush,
            StrokeThickness = 1.6,
            Opacity = 0,
            IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, compact ? 0 : -14, 0, 0),
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = _rippleScale,
        };
        root.Children.Add(_rippleRing);

        // ---------------------------------------------------------------------
        // LAYER 2: 前景活角色主体（最快视差 + 微歪头凝视 + 温柔呼吸浮动）
        // ---------------------------------------------------------------------
        var heroXf = new TransformGroup();
        heroXf.Children.Add(_heroBounce);
        heroXf.Children.Add(_heroTilt);
        heroXf.Children.Add(_heroShift);

        _layerHero = new Grid
        {
            IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, compact ? 0 : -14, 0, 0),
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = heroXf,
        };

        var portraitHalo = new Border
        {
            Width = avatarSize + 10,
            Height = avatarSize + 10,
            CornerRadius = new CornerRadius((avatarSize + 10) * 0.34),
            Background = new SolidColorBrush(Color.FromArgb(46, 255, 255, 255)),
            BorderBrush = SpatialGlass.GlassRimBrush(120, 28),
            BorderThickness = new Thickness(1.4),
            Effect = new DropShadowEffect { BlurRadius = 20, ShadowDepth = 6, Opacity = 0.52, Color = Color.FromRgb(4, 8, 24) },
            Child = new AvatarControl(roleKey, avatarSize)
            {
                CornerRadius = new CornerRadius(avatarSize * 0.31),
                BorderThickness = new Thickness(0),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        _layerHero.Children.Add(portraitHalo);
        root.Children.Add(_layerHero);

        // 底部极简名牌微胶囊（仅非 compact 模式显示）
        if (!compact)
        {
            var tagPill = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(148, 12, 18, 40)),
                BorderBrush = SpatialGlass.GlassRimBrush(55, 16),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(11),
                Padding = new Thickness(11, 3, 11, 3),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 0, 12),
                IsHitTestVisible = false,
                Child = new TextBlock
                {
                    Text = string.IsNullOrWhiteSpace(roleTag) ? displayName : $"{displayName} · {roleTag}",
                    FontSize = 11.2,
                    FontWeight = FontWeights.Medium,
                    Foreground = UiTheme.InkSecondary,
                }
            };
            root.Children.Add(tagPill);
        }

        // ---------------------------------------------------------------------
        // LAYER 3: 顶部 1px 镜面高光反射 + 随指针流淌的玻璃冷光扫光层
        // ---------------------------------------------------------------------
        _glassSheenBrush = new RadialGradientBrush
        {
            RadiusX = 0.72,
            RadiusY = 0.72,
            GradientOrigin = new Point(0.3, 0.2),
            Center = new Point(0.3, 0.2),
            GradientStops = new GradientStopCollection
            {
                new(Color.FromArgb(46, 240, 248, 255), 0.0),
                new(Color.FromArgb(18, glowRgb.R, glowRgb.G, glowRgb.B), 0.42),
                new(Colors.Transparent, 1.0),
            }
        };
        _glassSheenOverlay = new Border
        {
            CornerRadius = new CornerRadius(Math.Max(0, cornerR - 1)),
            Background = _glassSheenBrush,
            Opacity = 0.28,
            IsHitTestVisible = false,
        };
        root.Children.Add(_glassSheenOverlay);

        _cardShell = new Border
        {
            CornerRadius = new CornerRadius(cornerR),
            Background = cardBg,
            BorderBrush = SpatialGlass.GlassRimBrush(68, 16),
            BorderThickness = new Thickness(1.1),
            Child = root,
        };

        var outerLayers = new Grid();
        outerLayers.Children.Add(shadowBackdrop);
        outerLayers.Children.Add(_cardShell);
        Child = outerLayers;

        MouseEnter += (_, _) =>
        {
            _hovered = true;
            _glassSheenOverlay.Opacity = 0.92;
            _cardShell.BorderBrush = SpatialGlass.GlassRimBrush(125, 32);
            _cardShadow.Color = glowRgb;
            _cardShadow.Opacity = 0.34;
            _cardShadow.BlurRadius = 32;
            _cardLift.Y = -2;
        };

        MouseMove += (_, e) =>
        {
            if (ActualWidth < 2 || ActualHeight < 2) return;
            var pt = e.GetPosition(this);
            double nx = Math.Clamp((pt.X / ActualWidth - 0.5) * 2.0, -1.0, 1.0);
            double ny = Math.Clamp((pt.Y / ActualHeight - 0.5) * 2.0, -1.0, 1.0);
            _targetNx = nx;
            _targetNy = ny;
            _glassSheenBrush.GradientOrigin = new Point(Math.Clamp(pt.X / ActualWidth, 0, 1), Math.Clamp(pt.Y / ActualHeight, 0, 1));
            _glassSheenBrush.Center = _glassSheenBrush.GradientOrigin;
        };

        MouseLeave += (_, _) =>
        {
            _hovered = false;
            _targetNx = 0;
            _targetNy = 0;
            _glassSheenOverlay.Opacity = 0.28;
            _cardShell.BorderBrush = SpatialGlass.GlassRimBrush(68, 16);
            _cardShadow.Color = Color.FromRgb(4, 7, 22);
            _cardShadow.Opacity = 0.42;
            _cardShadow.BlurRadius = 26;
            _cardLift.Y = 0;
        };

        MouseLeftButtonDown += (_, e) =>
        {
            _cardLift.Y = 1;
            e.Handled = true;
        };

        MouseLeftButtonUp += (_, e) =>
        {
            _cardLift.Y = _hovered ? -2 : 0;
            Poke();
            CharacterPoked?.Invoke();
            e.Handled = true;
        };

        _timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(22) };
        _timer.Tick += (_, _) => StepPhysics();
        Loaded += (_, _) => _timer.Start();
        Unloaded += (_, _) => _timer.Stop();
    }

    public void Poke()
    {
        _pokeEnergy = 1.0;
    }

    private void StepPhysics()
    {
        _time += 0.042;
        // 丝滑阻尼插值（外框保持真圆角与锐利文字，内部 3 层角色与星环做细腻 2.5D 立体视差）
        _curNx += (_targetNx - _curNx) * 0.12;
        _curNy += (_targetNy - _curNy) * 0.12;

        // 三层错位视差：背景反向漂移、中景微随、前景活角色快速立体浮出并微歪头！
        _bgShift.X = -_curNx * 6.5 * _parallaxStrength;
        _bgShift.Y = -_curNy * 5.0 * _parallaxStrength;

        _midShift.X = _curNx * 4.5 * _parallaxStrength;
        _midShift.Y = _curNy * 3.5 * _parallaxStrength;
        _orbitRot.Angle = (_orbitRot.Angle + (0.28 + _pokeEnergy * 2.4)) % 360;

        double breatheY = Math.Sin(_time * 1.05) * 3.0;
        double pokeLift = Math.Sin(_pokeEnergy * Math.PI) * -7.5;
        _heroShift.X = _curNx * 12.0 * _parallaxStrength;
        _heroShift.Y = _curNy * 8.5 * _parallaxStrength + breatheY + pokeLift;
        _heroTilt.Angle = _curNx * 6.5 * _parallaxStrength + Math.Sin(_pokeEnergy * Math.PI * 2.0) * 5.0 * _pokeEnergy;

        double bounce = 1.0 + Math.Sin(_pokeEnergy * Math.PI) * 0.08;
        _heroBounce.ScaleX = bounce;
        _heroBounce.ScaleY = bounce;

        // 戳一戳涟漪扩散
        if (_pokeEnergy > 0.01)
        {
            double progress = 1.0 - _pokeEnergy;
            double rs = 0.96 + progress * 0.62;
            _rippleScale.ScaleX = rs;
            _rippleScale.ScaleY = rs;
            _rippleRing.Opacity = _pokeEnergy * 0.78;
            _pokeEnergy *= 0.91;
            if (_pokeEnergy < 0.01)
            {
                _pokeEnergy = 0;
                _rippleRing.Opacity = 0;
            }
        }
    }

    private static (string AccentHex, Color GlowRgb, string AuraHex) ResolvePalette(string? key)
    {
        string k = (key ?? "lead").Trim().ToLowerInvariant();
        if (k.StartsWith("role:")) k = k[5..];
        if (k.StartsWith("group:")) k = "group";

        return k switch
        {
            "pal" or "voice" or "🐬" => ("#38BDF8", Color.FromRgb(56, 189, 248), "#A5B4FC"),
            "research" or "🦉" => ("#818CF8", Color.FromRgb(129, 140, 248), "#7DD3FC"),
            "builder" or "🐻" => ("#A78BFA", Color.FromRgb(139, 92, 246), "#38BDF8"),
            "writer" or "🐱" => ("#FBBF24", Color.FromRgb(245, 158, 11), "#C084FC"),
            "companion" or "🐰" => ("#F472B6", Color.FromRgb(244, 114, 182), "#C4B5FD"),
            "companion2" or "spark" or "🐶" => ("#C084FC", Color.FromRgb(192, 132, 252), "#7DD3FC"),
            "verifier" or "🐼" => ("#93C5FD", Color.FromRgb(96, 165, 250), "#E0E7FF"),
            "planner" or "🐧" => ("#38BDF8", Color.FromRgb(56, 189, 248), "#FCD34D"),
            "code_forge" or "lion" or "🦁" => ("#F59E0B", Color.FromRgb(245, 158, 11), "#38BDF8"),
            "data_hawk" or "tiger" or "🐯" => ("#38BDF8", Color.FromRgb(56, 189, 248), "#94A3B8"),
            "ops_butler" or "koala" or "🐨" => ("#A5B4FC", Color.FromRgb(165, 180, 252), "#FCD34D"),
            "story_weaver" or "butterfly" or "🦋" => ("#C084FC", Color.FromRgb(192, 132, 252), "#38BDF8"),
            "soul_harbor" or "hamster" or "🐹" => ("#FB923C", Color.FromRgb(251, 146, 60), "#F472B6"),
            "chaos_spark" or "octopus" or "🐙" => ("#F472B6", Color.FromRgb(244, 114, 182), "#7C5CFF"),
            "group" => ("#A78BFA", Color.FromRgb(124, 92, 255), "#38BDF8"),
            _ => ("#FB923C", Color.FromRgb(249, 115, 22), "#A78BFA"),
        };
    }
}

/// <summary>
/// 高质感星穹空间玻璃互动卡片（彻底解耦阴影与文字层、禁用破坏 ClearType 的斜切与小数缩放，
/// 确保悬停/点击时中文字体始终 100% 像素级锐利不虚化，同时保留顺滑光标聚光高光与微浮反馈）。
/// </summary>
public sealed class Starry3DCard : Border
{
    private readonly TranslateTransform _shift = new(0, 0);
    private readonly RadialGradientBrush _glareBrush;
    private readonly Border _surfaceBorder;
    private readonly Border _glareOverlay;
    private readonly Border _shadowBackdrop;
    private readonly DropShadowEffect _shadow;
    private readonly Brush _normalBg;
    private readonly Brush _hoverBg;
    private readonly Brush _normalBorder;
    private readonly Brush _hoverBorder;
    private readonly Color _glowColor;

    public Starry3DCard(UIElement innerContent, string? accentHex = null)
    {
        _glowColor = (Color)ColorConverter.ConvertFromString(accentHex ?? "#94A3B8");
        _normalBorder = UiTheme.LineBorder;
        _hoverBorder = UiTheme.LineStrong;

        _normalBg = UiTheme.CardWhite;
        _hoverBg = UiTheme.CardHover;

        Background = Brushes.Transparent;
        BorderThickness = new Thickness(0);
        Cursor = Cursors.Hand;
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        TextOptions.SetTextRenderingMode(this, TextRenderingMode.ClearType);
        RenderTransform = _shift;

        // 极克制的微投影底板（零荧光模糊，保持工业级锐利）
        _shadow = new DropShadowEffect
        {
            BlurRadius = 14,
            ShadowDepth = 2,
            Direction = 270,
            Opacity = 0.22,
            Color = Color.FromRgb(0, 0, 0),
        };
        _shadowBackdrop = new Border
        {
            CornerRadius = new CornerRadius(14),
            Background = UiTheme.CardWhite,
            Effect = _shadow,
            IsHitTestVisible = false,
        };

        // 极轻中性银白扫光（光标滑过时像拉丝阳极氧化铝表面微反射）
        _glareBrush = new RadialGradientBrush
        {
            RadiusX = 0.65,
            RadiusY = 0.65,
            GradientOrigin = new Point(0.5, 0.5),
            Center = new Point(0.5, 0.5),
            GradientStops = new GradientStopCollection
            {
                new(Color.FromArgb(20, 255, 255, 255), 0.0),
                new(Color.FromArgb(10, _glowColor.R, _glowColor.G, _glowColor.B), 0.48),
                new(Colors.Transparent, 1.0),
            }
        };
        _glareOverlay = new Border
        {
            CornerRadius = new CornerRadius(13),
            Background = _glareBrush,
            Opacity = 0,
            IsHitTestVisible = false,
        };

        _surfaceBorder = new Border
        {
            Background = _normalBg,
            BorderBrush = _normalBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Child = _glareOverlay,
            IsHitTestVisible = false,
        };
        _surfaceBorder.SizeChanged += (_, _) =>
        {
            double sw = _surfaceBorder.ActualWidth;
            double sh = _surfaceBorder.ActualHeight;
            if (sw > 1 && sh > 1)
            {
                double r = Math.Max(0, _surfaceBorder.CornerRadius.TopLeft - 1.0);
                _glareOverlay.Clip = new RectangleGeometry(new Rect(0, 0, Math.Max(0, sw - 2.1), Math.Max(0, sh - 2.1)), r, r);
            }
        };

        // Layer 2：完全无 Effect、无斜切/小数缩放的原生清晰内容层
        var contentHost = new Border
        {
            Background = Brushes.Transparent,
            UseLayoutRounding = true,
            SnapsToDevicePixels = true,
            Child = innerContent,
        };

        var layers = new Grid();
        layers.Children.Add(_shadowBackdrop);
        layers.Children.Add(_surfaceBorder);
        layers.Children.Add(contentHost);
        Child = layers;

        MouseEnter += (_, _) =>
        {
            _surfaceBorder.Background = _hoverBg;
            _surfaceBorder.BorderBrush = _hoverBorder;
            UiMotion.AnimateOpacity(_glareOverlay, 1.0, 180);
            _shadow.Color = _glowColor;
            _shadow.BeginAnimation(DropShadowEffect.OpacityProperty, new DoubleAnimation(0.28, new Duration(TimeSpan.FromMilliseconds(160))));
            _shadow.BeginAnimation(DropShadowEffect.BlurRadiusProperty, new DoubleAnimation(22, new Duration(TimeSpan.FromMilliseconds(160))));
            UiMotion.AnimateY(_shift, -2.0, 150, spring: true);
        };

        MouseMove += (_, e) =>
        {
            if (ActualWidth < 2 || ActualHeight < 2) return;
            var pt = e.GetPosition(this);
            double nx = Math.Clamp(pt.X / ActualWidth, 0, 1);
            double ny = Math.Clamp(pt.Y / ActualHeight, 0, 1);
            _glareBrush.GradientOrigin = new Point(nx, ny);
            _glareBrush.Center = new Point(nx, ny);
        };

        MouseLeave += (_, _) =>
        {
            _surfaceBorder.Background = _normalBg;
            _surfaceBorder.BorderBrush = _normalBorder;
            UiMotion.AnimateOpacity(_glareOverlay, 0.0, 150);
            _shadow.Color = Color.FromRgb(4, 7, 22);
            _shadow.BeginAnimation(DropShadowEffect.OpacityProperty, new DoubleAnimation(0.22, new Duration(TimeSpan.FromMilliseconds(150))));
            _shadow.BeginAnimation(DropShadowEffect.BlurRadiusProperty, new DoubleAnimation(14, new Duration(TimeSpan.FromMilliseconds(150))));
            UiMotion.AnimateY(_shift, 0.0, 150);
        };

        PreviewMouseLeftButtonDown += (_, _) => UiMotion.AnimateY(_shift, 0.5, 70);
        PreviewMouseLeftButtonUp += (_, _) => UiMotion.AnimateY(_shift, IsMouseOver ? -2.0 : 0.0, 150, spring: true);
    }

    public void SetHoverVisual(bool hovered, double spotlightX = 0.35, double spotlightY = 0.45)
    {
        if (hovered)
        {
            _surfaceBorder.Background = _hoverBg;
            _surfaceBorder.BorderBrush = _hoverBorder;
            _glareBrush.GradientOrigin = new Point(spotlightX, spotlightY);
            _glareBrush.Center = new Point(spotlightX, spotlightY);
            _glareOverlay.Opacity = 1;
            _shadow.Color = _glowColor;
            _shadow.Opacity = 0.30;
            _shadow.BlurRadius = 22;
            _shift.Y = -2;
        }
        else
        {
            _surfaceBorder.Background = _normalBg;
            _surfaceBorder.BorderBrush = _normalBorder;
            _glareOverlay.Opacity = 0;
            _shadow.Color = Color.FromRgb(4, 7, 22);
            _shadow.Opacity = 0.28;
            _shadow.BlurRadius = 16;
            _shift.Y = 0;
        }
    }

    public new CornerRadius CornerRadius
    {
        get => _surfaceBorder.CornerRadius;
        set
        {
            _surfaceBorder.CornerRadius = value;
            _shadowBackdrop.CornerRadius = value;
            _glareOverlay.CornerRadius = new CornerRadius(
                Math.Max(0, value.TopLeft - 1),
                Math.Max(0, value.TopRight - 1),
                Math.Max(0, value.BottomRight - 1),
                Math.Max(0, value.BottomLeft - 1));
        }
    }

    public new Thickness Padding
    {
        get => base.Padding;
        set
        {
            if (Child is Grid g && g.Children.Count >= 3 && g.Children[2] is Border ch)
            {
                ch.Padding = value;
            }
        }
    }
}
