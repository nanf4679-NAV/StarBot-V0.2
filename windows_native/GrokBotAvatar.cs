using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace AgyWorkbench;

/// <summary>
/// 全局轻量化 Grok Bot 视线追踪与自然眨眼调度中心：
/// 单个共享 DispatcherTimer（~33fps）通过 Win32 GetCursorPos 驱动全部可见 Bot 头像实时跟随鼠标视线与错峰自然眨眼，
/// 极低 CPU 占用，且在控件卸载时自动弱引用回收，零内存泄漏。
/// </summary>
public static class GrokBotGazeHub
{
    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    private static readonly List<WeakReference<AvatarControl>> _avatars = new();
    private static DispatcherTimer? _timer;
    private static Point? _forcedVector; // 供自动化验收测试指定固定视线方向（[-1..1, -1..1]）

    public static void SetForcedLookVector(double nx, double ny)
    {
        _forcedVector = new Point(Math.Clamp(nx, -1.0, 1.0), Math.Clamp(ny, -1.0, 1.0));
        TickAll(immediate: true);
    }

    public static void ClearForcedLookVector()
    {
        _forcedVector = null;
    }

    internal static void Register(AvatarControl avatar)
    {
        for (int i = _avatars.Count - 1; i >= 0; i--)
        {
            if (!_avatars[i].TryGetTarget(out var existing) || ReferenceEquals(existing, avatar))
            {
                _avatars.RemoveAt(i);
            }
        }
        _avatars.Add(new WeakReference<AvatarControl>(avatar));
        EnsureTimer();
    }

    internal static void Unregister(AvatarControl avatar)
    {
        for (int i = _avatars.Count - 1; i >= 0; i--)
        {
            if (!_avatars[i].TryGetTarget(out var existing) || ReferenceEquals(existing, avatar))
            {
                _avatars.RemoveAt(i);
            }
        }
        if (_avatars.Count == 0 && _timer != null)
        {
            _timer.Stop();
        }
    }

    private static void EnsureTimer()
    {
        if (_timer == null)
        {
            _timer = new DispatcherTimer(DispatcherPriority.Render)
            {
                Interval = TimeSpan.FromMilliseconds(30),
            };
            _timer.Tick += (_, _) => TickAll(immediate: false);
        }
        if (!_timer.IsEnabled) _timer.Start();
    }

    private static void TickAll(bool immediate)
    {
        if (_avatars.Count == 0)
        {
            _timer?.Stop();
            return;
        }
        bool hasCursor = GetCursorPos(out POINT cur);
        long nowMs = Environment.TickCount64;

        for (int i = _avatars.Count - 1; i >= 0; i--)
        {
            if (!_avatars[i].TryGetTarget(out var av))
            {
                _avatars.RemoveAt(i);
                continue;
            }
            if (!av.IsVisible || av.ActualWidth < 2 || av.ActualHeight < 2) continue;

            if (_forcedVector.HasValue)
            {
                av.StepGaze(_forcedVector.Value.X, _forcedVector.Value.Y, nowMs, immediate: true);
                continue;
            }
            if (!hasCursor) continue;

            try
            {
                var centerScreen = av.PointToScreen(new Point(av.ActualWidth * 0.5, av.ActualHeight * 0.5));
                double dx = cur.X - centerScreen.X;
                double dy = cur.Y - centerScreen.Y;
                double dist = Math.Sqrt(dx * dx + dy * dy);
                if (dist < 1.0)
                {
                    av.StepGaze(0, 0, nowMs, immediate);
                }
                else
                {
                    // 平滑双曲正切距离曲线：近处柔和聚焦，远处自然转向鼠标方向
                    double strength = Math.Tanh(dist / 170.0);
                    av.StepGaze((dx / dist) * strength, (dy / dist) * strength, nowMs, immediate);
                }
            }
            catch
            {
                // 窗口正在卸载或尚未连接 PresentationSource 时安全跳过
            }
        }
    }
}

/// <summary>
/// Grok Bot 风格 3D 哑光陶瓷/软萌几何卡通形象控件：
/// - 10+ 种辨识度极高的圆润体态（圆角方块、豆豆、机甲双耳、云朵、胶囊、六边形、猫耳、水滴、圆盾、天线宝）
/// - 标志性极简黑色竖向胶囊双眼，60fps 级实时视线追踪鼠标 + 身体微视差倾侧 + 随机错峰自然眨眼
/// - 悬停轻微 Q 弹呼吸缩放
/// </summary>
public sealed class AvatarControl : Border
{
    public sealed record CharacterStyle(
        string Shape,
        string HighlightHex,
        string MidHex,
        string ShadowHex,
        string OutlineHex,
        string TileBgHex,
        double EyeCenterY = 50.0,
        bool IsGroup = false);

    private readonly TranslateTransform _bodyTx = new();
    private readonly ScaleTransform _hoverScale = new(1.0, 1.0, 50, 50);
    private readonly List<TranslateTransform> _eyeTxs = new();
    private readonly List<ScaleTransform> _blinkScales = new();

    private double _curNx;
    private double _curNy;
    private long _nextBlinkMs;
    private long _blinkStartMs;
    private bool _blinking;
    private readonly int _seed;

    public string CharacterKey { get; }

    public AvatarControl(string kind, double size = 36)
    {
        CharacterKey = string.IsNullOrWhiteSpace(kind) ? "lead" : kind.Trim();
        _seed = Math.Abs(StringComparer.OrdinalIgnoreCase.GetHashCode(CharacterKey));
        long now = Environment.TickCount64;
        _nextBlinkMs = now + 1800 + (_seed % 4200);

        Width = size;
        Height = size;
        CornerRadius = new CornerRadius(Math.Max(7, size * 0.28));
        BorderThickness = new Thickness(1);
        ClipToBounds = true;

        var style = ResolveCharacter(CharacterKey);
        bool isCommander = style.Shape == "commander";
        if (isCommander)
        {
            var haloBg = new RadialGradientBrush
            {
                Center = new Point(0.5, 0.32),
                GradientOrigin = new Point(0.5, 0.25),
                RadiusX = 0.78,
                RadiusY = 0.78,
                GradientStops =
                {
                    new GradientStop((Color)ColorConverter.ConvertFromString("#1D2D4E"), 0.0),
                    new GradientStop((Color)ColorConverter.ConvertFromString("#11192B"), 0.65),
                    new GradientStop((Color)ColorConverter.ConvertFromString("#0B101C"), 1.0),
                },
            };
            haloBg.Freeze();
            Background = haloBg;
            BorderBrush = UiTheme.BrushHex("#385182");
        }
        else
        {
            Background = UiTheme.BrushHex(style.TileBgHex);
            BorderBrush = UiTheme.BrushHex("#232735");
        }

        var rootCanvas = new Canvas { Width = 100, Height = 100 };

        if (style.IsGroup)
        {
            BuildMiniCharacter(rootCanvas, "pebble", "#B8F7DF", "#34D399", "#047857", "#065F46", offsetX: -14, offsetY: 6, scale: 0.64, eyeY: 50);
            BuildMiniCharacter(rootCanvas, "squircle", "#EDE5FF", "#A78BFA", "#6D28D9", "#5B21B6", offsetX: 16, offsetY: -4, scale: 0.68, eyeY: 50);
        }
        else if (isCommander)
        {
            BuildCommanderBot(rootCanvas, showGlint: size >= 24);
        }
        else
        {
            BuildSingleCharacter(rootCanvas, style, showGlint: size >= 26);
        }

        var viewbox = new Viewbox
        {
            Stretch = Stretch.Uniform,
            Child = rootCanvas,
            Margin = new Thickness(Math.Max(1.0, size * 0.035)),
        };
        Child = viewbox;

        Loaded += (_, _) => GrokBotGazeHub.Register(this);
        Unloaded += (_, _) => GrokBotGazeHub.Unregister(this);
        MouseEnter += (_, _) =>
        {
            _hoverScale.ScaleX = 1.07;
            _hoverScale.ScaleY = 1.07;
        };
        MouseLeave += (_, _) =>
        {
            _hoverScale.ScaleX = 1.0;
            _hoverScale.ScaleY = 1.0;
        };
    }

    private void BuildSingleCharacter(Canvas host, CharacterStyle st, bool showGlint)
    {
        var charGroup = new Canvas { Width = 100, Height = 100 };
        var tg = new TransformGroup();
        tg.Children.Add(_hoverScale);
        tg.Children.Add(_bodyTx);
        charGroup.RenderTransform = tg;

        // 1. 底部柔和接触阴影（营造立体公仔漂浮感）
        var contactShadow = new Ellipse
        {
            Width = 56,
            Height = 11,
            Fill = new SolidColorBrush(Color.FromArgb(95, 0, 0, 0)),
        };
        Canvas.SetLeft(contactShadow, 22);
        Canvas.SetTop(contactShadow, 85);
        charGroup.Children.Add(contactShadow);

        // 2. 3D 哑光陶瓷球面渐变体态
        var bodyBrush = MakeClayBrush(st.HighlightHex, st.MidHex, st.ShadowHex);
        var bodyPath = new Path
        {
            Data = Geometry.Parse(GetShapeGeometry(st.Shape)),
            Fill = bodyBrush,
            Stroke = UiTheme.BrushHex(st.OutlineHex),
            StrokeThickness = 1.4,
            StrokeLineJoin = PenLineJoin.Round,
        };
        charGroup.Children.Add(bodyPath);

        // 3. 顶部柔和高光反光斑（增强 Grok Bot 哑光软陶质感）
        var sheen = new Ellipse
        {
            Width = 28,
            Height = 12,
            Fill = new SolidColorBrush(Color.FromArgb(62, 255, 255, 255)),
            RenderTransform = new RotateTransform(-22, 14, 6),
        };
        Canvas.SetLeft(sheen, 24);
        Canvas.SetTop(sheen, 20);
        charGroup.Children.Add(sheen);

        // 4. 标志性 Grok Bot 双竖向胶囊黑眼（随鼠标视线平移 + 眨眼纵向压缩）
        var eyeTx = new TranslateTransform();
        var blinkScale = new ScaleTransform(1.0, 1.0, 50, st.EyeCenterY);
        _eyeTxs.Add(eyeTx);
        _blinkScales.Add(blinkScale);

        var eyesGroup = new Canvas { Width = 100, Height = 100 };
        var etg = new TransformGroup();
        etg.Children.Add(blinkScale);
        etg.Children.Add(eyeTx);
        eyesGroup.RenderTransform = etg;

        var eyeFill = UiTheme.BrushHex("#0C0E15");
        double eyeW = 11.2;
        double eyeH = 24.5;
        double leftX = 36.5 - eyeW * 0.5;
        double rightX = 63.5 - eyeW * 0.5;
        double eyeTop = st.EyeCenterY - eyeH * 0.5;

        foreach (double ex in new[] { leftX, rightX })
        {
            var eye = new Rectangle
            {
                Width = eyeW,
                Height = eyeH,
                RadiusX = eyeW * 0.5,
                RadiusY = eyeW * 0.5,
                Fill = eyeFill,
            };
            Canvas.SetLeft(eye, ex);
            Canvas.SetTop(eye, eyeTop);
            eyesGroup.Children.Add(eye);

            if (showGlint)
            {
                var glint = new Ellipse
                {
                    Width = 3.4,
                    Height = 3.4,
                    Fill = new SolidColorBrush(Color.FromArgb(215, 255, 255, 255)),
                };
                Canvas.SetLeft(glint, ex + 2.3);
                Canvas.SetTop(glint, eyeTop + 4.0);
                eyesGroup.Children.Add(glint);
            }
        }

        charGroup.Children.Add(eyesGroup);
        host.Children.Add(charGroup);
    }

    /// <summary>
    /// 星穹总管专属高辨识度 Bot 形象：
    /// 珍珠钛金属流线头盔 + 双侧耳机光条 + 顶部发光四芒星天线徽章 + 深曜石曲面面罩 + 发光冰青双眸（实时视线追踪与自然眨眼）。
    /// </summary>
    private void BuildCommanderBot(Canvas host, bool showGlint)
    {
        var charGroup = new Canvas { Width = 100, Height = 100 };
        var tg = new TransformGroup();
        tg.Children.Add(_hoverScale);
        tg.Children.Add(_bodyTx);
        charGroup.RenderTransform = tg;

        // 1. 底部柔光接触影
        var contactShadow = new Ellipse
        {
            Width = 58,
            Height = 10,
            Fill = new SolidColorBrush(Color.FromArgb(115, 0, 0, 0)),
        };
        Canvas.SetLeft(contactShadow, 21);
        Canvas.SetTop(contactShadow, 87);
        charGroup.Children.Add(contactShadow);

        // 2. 顶部星穹四芒星微天线底座 + 发光星标
        var stem = new Rectangle
        {
            Width = 3.2,
            Height = 7.5,
            RadiusX = 1.6,
            RadiusY = 1.6,
            Fill = UiTheme.BrushHex("#7DD3FC"),
        };
        Canvas.SetLeft(stem, 48.4);
        Canvas.SetTop(stem, 15.5);
        charGroup.Children.Add(stem);

        var starHalo = new Ellipse
        {
            Width = 22,
            Height = 22,
            Fill = new RadialGradientBrush(Color.FromArgb(120, 56, 189, 248), Color.FromArgb(0, 56, 189, 248)),
        };
        Canvas.SetLeft(starHalo, 39);
        Canvas.SetTop(starHalo, 1);
        charGroup.Children.Add(starHalo);

        var starCrest = new Path
        {
            Data = Geometry.Parse("M50,3.5 Q51.4,10.5 58.2,12 Q51.4,13.5 50,20.5 Q48.6,13.5 41.8,12 Q48.6,10.5 50,3.5 Z"),
            Fill = new LinearGradientBrush(
                (Color)ColorConverter.ConvertFromString("#FFFFFF"),
                (Color)ColorConverter.ConvertFromString("#38BDF8"),
                90),
        };
        charGroup.Children.Add(starCrest);

        // 3. 珍珠钛陶瓷机甲头盔轮廓（带对称双侧通讯耳罩）
        var helmetPath = new Path
        {
            Data = Geometry.Parse("M14,46 C9.5,46 7.5,49.5 7.5,55.5 C7.5,61.5 9.5,65 14,65 L17,65 C20,80.5 32.5,89 50,89 C67.5,89 80,80.5 83,65 L86,65 C90.5,65 92.5,61.5 92.5,55.5 C92.5,49.5 90.5,46 86,46 L83,46 C80,30 67.5,21.5 50,21.5 C32.5,21.5 20,30 17,46 Z"),
            Fill = MakeClayBrush("#FFFFFF", "#E6ECF7", "#9AA9C4"),
            Stroke = UiTheme.BrushHex("#CBD5E1"),
            StrokeThickness = 1.2,
            StrokeLineJoin = PenLineJoin.Round,
        };
        charGroup.Children.Add(helmetPath);

        // 双侧耳罩冰青发光条
        foreach (double earX in new[] { 9.8, 87.4 })
        {
            var earGlow = new Rectangle
            {
                Width = 2.8,
                Height = 11,
                RadiusX = 1.4,
                RadiusY = 1.4,
                Fill = UiTheme.BrushHex("#38BDF8"),
            };
            Canvas.SetLeft(earGlow, earX);
            Canvas.SetTop(earGlow, 50);
            charGroup.Children.Add(earGlow);
        }

        // 4. 深曜石弧面光学面罩（科技感 Bot 核心辨识特征）
        var visorBg = new LinearGradientBrush(
            (Color)ColorConverter.ConvertFromString("#151C2F"),
            (Color)ColorConverter.ConvertFromString("#070A12"),
            90);
        visorBg.Freeze();
        var visor = new Path
        {
            Data = Geometry.Parse("M24,45 C24,35 34,31 50,31 C66,31 76,35 76,45 L76,64 C76,74 66,78.5 50,78.5 C34,78.5 24,74 24,64 Z"),
            Fill = visorBg,
            Stroke = UiTheme.BrushHex("#38BDF8"),
            StrokeThickness = 1.15,
        };
        charGroup.Children.Add(visor);

        // 面罩顶部柔和曲面反光弧
        var visorSheen = new Ellipse
        {
            Width = 34,
            Height = 9,
            Fill = new SolidColorBrush(Color.FromArgb(46, 255, 255, 255)),
        };
        Canvas.SetLeft(visorSheen, 33);
        Canvas.SetTop(visorSheen, 33.5);
        charGroup.Children.Add(visorSheen);

        // 5. 发光冰青双眸（33fps 跟随鼠标视线 + 自然眨眼）
        var eyeTx = new TranslateTransform();
        var blinkScale = new ScaleTransform(1.0, 1.0, 50, 55.5);
        _eyeTxs.Add(eyeTx);
        _blinkScales.Add(blinkScale);

        var eyesGroup = new Canvas { Width = 100, Height = 100 };
        var etg = new TransformGroup();
        etg.Children.Add(blinkScale);
        etg.Children.Add(eyeTx);
        eyesGroup.RenderTransform = etg;

        var eyeBrush = new LinearGradientBrush(
            (Color)ColorConverter.ConvertFromString("#FFFFFF"),
            (Color)ColorConverter.ConvertFromString("#7DD3FC"),
            90);
        eyeBrush.Freeze();

        double eyeW = 10.6;
        double eyeH = 20.5;
        double eyeTop = 55.5 - eyeH * 0.5;
        foreach (double cx in new[] { 38.5, 61.5 })
        {
            var glow = new Ellipse
            {
                Width = 22,
                Height = 28,
                Fill = new RadialGradientBrush(Color.FromArgb(90, 56, 189, 248), Color.FromArgb(0, 56, 189, 248)),
            };
            Canvas.SetLeft(glow, cx - 11);
            Canvas.SetTop(glow, 55.5 - 14);
            eyesGroup.Children.Add(glow);

            var eye = new Rectangle
            {
                Width = eyeW,
                Height = eyeH,
                RadiusX = eyeW * 0.5,
                RadiusY = eyeW * 0.5,
                Fill = eyeBrush,
            };
            Canvas.SetLeft(eye, cx - eyeW * 0.5);
            Canvas.SetTop(eye, eyeTop);
            eyesGroup.Children.Add(eye);

            if (showGlint)
            {
                var glint = new Ellipse
                {
                    Width = 3.2,
                    Height = 3.2,
                    Fill = Brushes.White,
                };
                Canvas.SetLeft(glint, cx - 2.6);
                Canvas.SetTop(glint, eyeTop + 3.4);
                eyesGroup.Children.Add(glint);
            }
        }

        charGroup.Children.Add(eyesGroup);
        host.Children.Add(charGroup);
    }

    private void BuildMiniCharacter(
        Canvas host,
        string shape,
        string hi,
        string mid,
        string sh,
        string outline,
        double offsetX,
        double offsetY,
        double scale,
        double eyeY)
    {
        var mini = new Canvas { Width = 100, Height = 100 };
        var tg = new TransformGroup();
        tg.Children.Add(new ScaleTransform(scale, scale, 50, 50));
        tg.Children.Add(new TranslateTransform(offsetX, offsetY));
        tg.Children.Add(_bodyTx);
        mini.RenderTransform = tg;

        mini.Children.Add(new Path
        {
            Data = Geometry.Parse(GetShapeGeometry(shape)),
            Fill = MakeClayBrush(hi, mid, sh),
            Stroke = UiTheme.BrushHex(outline),
            StrokeThickness = 1.6,
            StrokeLineJoin = PenLineJoin.Round,
        });

        var eyeTx = new TranslateTransform();
        var blinkScale = new ScaleTransform(1.0, 1.0, 50, eyeY);
        _eyeTxs.Add(eyeTx);
        _blinkScales.Add(blinkScale);

        var eyes = new Canvas { Width = 100, Height = 100 };
        var etg = new TransformGroup();
        etg.Children.Add(blinkScale);
        etg.Children.Add(eyeTx);
        eyes.RenderTransform = etg;

        var fill = UiTheme.BrushHex("#0C0E15");
        foreach (double cx in new[] { 37.0, 63.0 })
        {
            var e = new Rectangle { Width = 11.5, Height = 24, RadiusX = 5.75, RadiusY = 5.75, Fill = fill };
            Canvas.SetLeft(e, cx - 5.75);
            Canvas.SetTop(e, eyeY - 12);
            eyes.Children.Add(e);
        }
        mini.Children.Add(eyes);
        host.Children.Add(mini);
    }

    internal void StepGaze(double targetNx, double targetNy, long nowMs, bool immediate)
    {
        if (immediate)
        {
            _curNx = targetNx;
            _curNy = targetNy;
        }
        else
        {
            const double smooth = 0.26;
            _curNx += (targetNx - _curNx) * smooth;
            _curNy += (targetNy - _curNy) * smooth;
        }

        // 眼睛平滑追踪鼠标（±10.0 水平，±7.2 垂直，安全留白不越出脸廓）+ 身体微视差倾侧（±2.0）
        double ex = _curNx * 10.0;
        double ey = _curNy * 7.2;
        foreach (var tx in _eyeTxs)
        {
            tx.X = ex;
            tx.Y = ey;
        }
        _bodyTx.X = _curNx * 2.0;
        _bodyTx.Y = _curNy * 1.5;

        // 错峰自然眨眼（约 140ms 一眨，间隔 2.8~6.6 秒）
        if (immediate)
        {
            foreach (var bs in _blinkScales) bs.ScaleY = 1.0;
            return;
        }
        if (!_blinking && nowMs >= _nextBlinkMs)
        {
            _blinking = true;
            _blinkStartMs = nowMs;
        }
        if (_blinking)
        {
            double elapsed = nowMs - _blinkStartMs;
            const double dur = 140.0;
            if (elapsed >= dur)
            {
                _blinking = false;
                _nextBlinkMs = nowMs + 2800 + ((int)((nowMs + _seed * 31) % 3800));
                foreach (var bs in _blinkScales) bs.ScaleY = 1.0;
            }
            else
            {
                double p = elapsed / dur;
                double sy = p < 0.5 ? (1.0 - (p * 2.0) * 0.90) : (0.10 + ((p - 0.5) * 2.0) * 0.90);
                foreach (var bs in _blinkScales) bs.ScaleY = sy;
            }
        }
    }

    private static RadialGradientBrush MakeClayBrush(string hi, string mid, string shadow)
    {
        var b = new RadialGradientBrush
        {
            Center = new Point(0.36, 0.28),
            GradientOrigin = new Point(0.32, 0.22),
            RadiusX = 0.78,
            RadiusY = 0.78,
            GradientStops =
            {
                new GradientStop((Color)ColorConverter.ConvertFromString(hi), 0.0),
                new GradientStop((Color)ColorConverter.ConvertFromString(mid), 0.54),
                new GradientStop((Color)ColorConverter.ConvertFromString(shadow), 1.0),
            },
        };
        b.Freeze();
        return b;
    }

    private static string GetShapeGeometry(string shape) => shape switch
    {
        // 1. 圆润小方块（经典 Grok Bot 标志造型）
        "squircle" => "M50,11 C76,11 89,24 89,50 C89,76 76,89 50,89 C24,89 11,76 11,50 C11,24 24,11 50,11 Z",
        // 2. 竖胶囊豆
        "capsule" => "M50,10 C71,10 83,22 83,44 L83,56 C83,78 71,90 50,90 C29,90 17,78 17,56 L17,44 C17,22 29,10 50,10 Z",
        // 3. 萌耳机甲仔（两侧圆胶囊耳罩）
        "ears_round" => "M12,41 C7,41 5,45 5,51 C5,57 7,61 12,61 L15,61 C18,78 31,88 50,88 C69,88 82,78 85,61 L88,61 C93,61 95,57 95,51 C95,45 93,41 88,41 L85,41 C82,23 69,13 50,13 C31,13 18,23 15,41 Z",
        // 4. 圆盾守护仔
        "shield" => "M50,11 C68,11 84,18 86,28 C88,48 84,70 67,83 C58,89 42,89 33,83 C16,70 12,48 14,28 C16,18 32,11 50,11 Z",
        // 5. 软枕六边形
        "hex" => "M50,10 C57,10 81,22 85,30 C89,38 89,62 85,70 C81,78 57,90 50,90 C43,90 19,78 15,70 C11,62 11,38 15,30 C19,22 43,10 50,10 Z",
        // 6. 软萌水滴仔
        "droplet" => "M50,10 C64,18 87,37 87,59 C87,79 71,90 50,90 C29,90 13,79 13,59 C13,37 36,18 50,10 Z",
        // 7. 圆滚软豆豆
        "pebble" => "M50,13 C74,13 89,29 89,52 C89,75 73,89 50,89 C27,89 11,75 11,52 C11,29 26,13 50,13 Z",
        // 8. 蓬松小云朵
        "cloud" => "M33,20 C42,11 58,11 67,20 C81,20 90,32 88,47 C92,62 84,78 69,84 C58,90 42,90 31,84 C16,78 8,62 12,47 C10,32 19,20 33,20 Z",
        // 9. 天线小宝
        "antenna" => "M50,6 A5.5,5.5 0 1 1 49.9,6 M47.5,14 L52.5,14 L52.5,20 C73,21 86,33 86,54 C86,76 72,89 50,89 C28,89 14,76 14,54 C14,33 27,21 47.5,20 Z",
        // 10. 复古像素机甲头（微拱宽屏圆角机甲）
        "tv_bot" => "M24,18 L76,18 C85,18 90,25 90,36 L90,66 C90,78 83,86 71,86 L29,86 C17,86 10,78 10,66 L10,36 C10,25 15,18 24,18 Z",
        // 11. 软润圆菱仔
        "diamond_soft" => "M50,9 C60,9 91,38 91,50 C91,62 60,91 50,91 C40,91 9,62 9,50 C9,38 40,9 50,9 Z",
        // 12. 萌熊圆耳仔
        "bear_ears" => "M24,12 C32,12 37,17 38,22 C42,20 58,20 62,22 C63,17 68,12 76,12 C84,12 89,19 88,27 C87,32 84,35 82,37 C86,44 88,52 87,61 C85,78 71,89 50,89 C29,89 15,78 13,61 C12,52 14,44 18,37 C16,35 13,32 12,27 C11,19 16,12 24,12 Z",
        // 13. 软糯花瓣仔（四圆瓣胖团子）
        "clover" => "M50,12 C62,12 71,16 76,24 C84,29 88,38 88,50 C88,62 84,71 76,76 C71,84 62,88 50,88 C38,88 29,84 24,76 C16,71 12,62 12,50 C12,38 16,29 24,24 C29,16 38,12 50,12 Z",
        // 14. 萌兔长耳豆
        "bun_ears" => "M33,8 C39,8 43,14 44,24 C46,23.5 54,23.5 56,24 C57,14 61,8 67,8 C73,8 76,16 74,28 C82,35 87,45 87,57 C87,77 72,89 50,89 C28,89 13,77 13,57 C13,45 18,35 26,28 C24,16 27,8 33,8 Z",
        // 15. 萌猫尖耳圆仔
        "cat_ears" => "M22,13 C27,10 35,17 40,22 C46,20 54,20 60,22 C65,17 73,10 78,13 C83,16 85,29 84,37 C88,45 89,55 86,66 C82,81 69,89 50,89 C31,89 18,81 14,66 C11,55 12,45 16,37 C15,29 17,16 22,13 Z",
        _ => "M50,11 C76,11 89,24 89,50 C89,76 76,89 50,89 C24,89 11,76 11,50 C11,24 24,11 50,11 Z",
    };

    /// <summary>
    /// 供「新建 Bot」可视化卡通形象选择器展示的 12 款精选 Grok Bot 角色预设（对应后端合法 avatar 键）。
    /// </summary>
    public static readonly (string AvatarKey, string Label)[] PickerPresets =
    {
        ("🦊", "珍珠方仔"),
        ("🦉", "冰蓝胶囊"),
        ("🐻", "薄荷机甲"),
        ("🐼", "靛蓝圆盾"),
        ("🐧", "暖橘六边"),
        ("🐱", "珊瑚水滴"),
        ("🐰", "奶油豆豆"),
        ("🐶", "星云云朵"),
        ("🦁", "霓虹极客"),
        ("🐨", "蜜桃熊耳"),
        ("🦋", "樱花花瓣"),
        ("🐙", "绯红猫耳"),
    };

    private static readonly CharacterStyle[] FallbackPalette =
    {
        // 0: 星穹总管专属机甲 Bot (lead / 🦊)
        new("commander", "#FFFFFF", "#EAEFF8", "#BAC6DB", "#9BA9C2", "#11192B"),
        // 1: 冰蓝胶囊仔 (research / 🦉)
        new("capsule", "#E6F7FF", "#7DD3FC", "#0284C7", "#0369A1", "#101721"),
        // 2: 薄荷双耳机甲 (builder / 🐻)
        new("ears_round", "#D7FDE9", "#6EE7B7", "#059669", "#047857", "#0F1816"),
        // 3: 晴空靛蓝圆盾 (verifier / 🐼)
        new("shield", "#E6EBFF", "#A5B4FC", "#4F46E5", "#4338CA", "#121422"),
        // 4: 暖橘六边仔 (planner / 🐧)
        new("hex", "#FFF0DB", "#FDBA74", "#EA580C", "#C2410C", "#1B1510"),
        // 5: 珊瑚水滴仔 (writer / 🐱)
        new("droplet", "#FFE8EC", "#FDA4AF", "#E11D48", "#BE123C", "#1B1216", EyeCenterY: 56.0),
        // 6: 奶油豆豆 (companion / 🐰)
        new("pebble", "#FFF9C8", "#FDE047", "#D97706", "#B45309", "#1A160E"),
        // 7: 薰衣草云朵 (companion2 / 🐶)
        new("cloud", "#F4EBFF", "#D8B4FE", "#7C3AED", "#6D28D9", "#161321"),
        // 8: 青碧天线宝 (pal / 🐳)
        new("antenna", "#D5FCF5", "#5EEAD4", "#0D9488", "#0F766E", "#0F1818", EyeCenterY: 56.0),
        // 9: 霓虹青机甲 (code_forge / 🦁)
        new("tv_bot", "#D9FAFF", "#67E8F9", "#0891B2", "#0E7490", "#0E181D", EyeCenterY: 52.0),
        // 10: 琥珀软菱仔 (data_hawk / 🐯)
        new("diamond_soft", "#FEF6CC", "#FCD34D", "#D97706", "#B45309", "#1B160E"),
        // 11: 蜜桃圆耳熊 (ops_butler / 🐨)
        new("bear_ears", "#FFF0DF", "#FDBA74", "#DC6803", "#B54708", "#1B1510", EyeCenterY: 55.0),
        // 12: 樱花四叶团 (story_weaver / 🦋)
        new("clover", "#FFE8F5", "#F9A8D4", "#DB2777", "#BE185D", "#1B1218"),
        // 13: 抹茶兔耳豆 (soul_harbor / 🐹)
        new("bun_ears", "#F2FDCB", "#BEF264", "#65A30D", "#4D7C0F", "#141A0F", EyeCenterY: 58.0),
        // 14: 绯红猫耳仔 (chaos_spark / 🐙)
        new("cat_ears", "#FFE6E6", "#FCA5A5", "#DC2626", "#B91C1C", "#1C1213", EyeCenterY: 55.0),
    };

    public static CharacterStyle ResolveCharacter(string? id)
    {
        string raw = (id ?? "lead").Trim();
        string key = raw.ToLowerInvariant();
        if (key.StartsWith("role:")) key = key[5..];
        if (key.StartsWith("group:")) return new("group", "#FFF", "#FFF", "#FFF", "#FFF", "#141520", IsGroup: true);

        return key switch
        {
            "lead" or "fox" or "🦊" => FallbackPalette[0],
            "research" or "owl" or "🦉" => FallbackPalette[1],
            "builder" or "bear" or "🐻" => FallbackPalette[2],
            "verifier" or "panda" or "🐼" => FallbackPalette[3],
            "planner" or "penguin" or "🐧" => FallbackPalette[4],
            "writer" or "cat" or "🐱" => FallbackPalette[5],
            "companion" or "bunny" or "🐰" => FallbackPalette[6],
            "companion2" or "spark" or "muse" or "dog" or "🐶" => FallbackPalette[7],
            "pal" or "voice" or "whale" or "🐳" or "🐬" => FallbackPalette[8],
            "code_forge" or "lion" or "🦁" => FallbackPalette[9],
            "data_hawk" or "tiger" or "🐯" => FallbackPalette[10],
            "ops_butler" or "koala" or "🐨" => FallbackPalette[11],
            "story_weaver" or "study_coach" or "butterfly" or "🦋" => FallbackPalette[12],
            "soul_harbor" or "life_advisor" or "hamster" or "🐹" => FallbackPalette[13],
            "chaos_spark" or "critic" or "octopus" or "🐙" => FallbackPalette[14],
            "group" or "team" => new("group", "#FFF", "#FFF", "#FFF", "#FFF", "#141520", IsGroup: true),
            _ => FallbackPalette[Math.Abs(StringComparer.OrdinalIgnoreCase.GetHashCode(key)) % FallbackPalette.Length],
        };
    }
}
