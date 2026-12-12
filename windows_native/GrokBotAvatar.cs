using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using Path = System.Windows.Shapes.Path;

namespace AgyWorkbench;

/// <summary>
/// 60fps~144fps 真垂直同步（CompositionTarget.Rendering）全局小伴视线追踪、微呼吸与自然眨眼引擎：
/// - 直接挂载 WPF DirectX 合成器每帧回调，与显示器刷新率完全锁步（60Hz 即稳 60fps，高刷屏自动 120/144fps）
/// - 采用基于 Stopwatch 真实帧间隔 dt 的指数阻尼滤波，任意刷新率下眼球追踪、身体微倾与呼吸漂浮都丝般顺滑
/// - 全程弱引用自动清理，零可见小伴时自动卸载渲染回调，静止零额外耗电
/// </summary>
public static class GrokBotGazeHub
{
    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    private static readonly List<WeakReference<AvatarControl>> _avatars = new();
    private static bool _renderingHooked;
    private static long _lastTicks;
    private static readonly double _invFreq = 1.0 / Stopwatch.Frequency;
    private static Point? _forcedVector;

    public static void SetForcedLookVector(double nx, double ny)
    {
        _forcedVector = new Point(Math.Clamp(nx, -1.0, 1.0), Math.Clamp(ny, -1.0, 1.0));
        StepAll(dt: 1.0 / 60.0, nowSec: Stopwatch.GetTimestamp() * _invFreq, immediate: true);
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
        EnsureHooked();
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
        if (_avatars.Count == 0 && _renderingHooked)
        {
            CompositionTarget.Rendering -= OnCompositionRendering;
            _renderingHooked = false;
        }
    }

    private static void EnsureHooked()
    {
        if (!_renderingHooked)
        {
            _lastTicks = Stopwatch.GetTimestamp();
            CompositionTarget.Rendering += OnCompositionRendering;
            _renderingHooked = true;
        }
    }

    private static void OnCompositionRendering(object? sender, EventArgs e)
    {
        long nowTicks = Stopwatch.GetTimestamp();
        double dt = (nowTicks - _lastTicks) * _invFreq;
        if (dt < 0.003) return;
        _lastTicks = nowTicks;
        dt = Math.Clamp(dt, 0.004, 0.05);
        StepAll(dt, nowTicks * _invFreq, immediate: false);
    }

    private static void StepAll(double dt, double nowSec, bool immediate)
    {
        if (_avatars.Count == 0)
        {
            if (_renderingHooked)
            {
                CompositionTarget.Rendering -= OnCompositionRendering;
                _renderingHooked = false;
            }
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
            if (!immediate && !av.InViewport()) continue;

            if (_forcedVector.HasValue)
            {
                av.StepFrame(_forcedVector.Value.X, _forcedVector.Value.Y, dt, nowSec, nowMs, immediate: true);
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
                    av.StepFrame(0, 0, dt, nowSec, nowMs, immediate);
                }
                else
                {
                    double strength = Math.Tanh(dist / 165.0);
                    av.StepFrame((dx / dist) * strength, (dy / dist) * strength, dt, nowSec, nowMs, immediate);
                }
            }
            catch
            {
                // 窗口卸载或尚未挂接 PresentationSource 时安全跳过
            }
        }
    }
}

/// <summary>
/// 小伴外观与自定义颜色本地持久化中心（保存于 {DataDir}/avatar_styles.json）：
/// - 支持全局「陶瓷多彩（默认）」与「极简纯色」一键切换
/// - 支持为任意角色（含总管、14 位专业成员与新建自定义 Bot）单独定制任意 HEX 颜色与 15 款雕塑造型
/// - 修改后实时广播 AppearanceChanged，全站所有小伴（侧栏、主舞台、聊天、小窗、悬浮胶囊）0ms 同步换装
/// </summary>
public static class AvatarAppearanceStore
{
    public sealed class RoleAppearance
    {
        public string? ColorHex { get; set; }
        public string? Shape { get; set; }
    }

    private static readonly Dictionary<string, RoleAppearance> _roles = new(StringComparer.OrdinalIgnoreCase);
    private static string? _storePath;

    /// <summary>全局色系模式："ceramic"（2026 温润陶瓷多彩，默认）或 "mono"（极简黑白纯色）。</summary>
    public static string PaletteMode { get; private set; } = "ceramic";

    public static event Action? AppearanceChanged;

    /// <summary>16 枚高定陶瓷釉面精选色盘（供所有调色 UI 复用）。</summary>
    public static readonly (string Value, string Name, string PreviewHex)[] ColorSwatches =
    {
        ("",        "默认多彩", "#71717A"),
        ("mono",    "极简黑白", "#22242A"),
        ("#1E2026", "曜石石墨", "#1E2026"),
        ("#3B79C9", "冰川瓷蓝", "#3B79C9"),
        ("#229276", "青瓷薄荷", "#229276"),
        ("#6860D0", "鸢尾靛紫", "#6860D0"),
        ("#D96F32", "暖杏陶橘", "#D96F32"),
        ("#D64E75", "绯樱珊瑚", "#D64E75"),
        ("#D4931E", "琥珀暖金", "#D4931E"),
        ("#9359C2", "丁香紫釉", "#9359C2"),
        ("#1D7F9C", "深海青钛", "#1D7F9C"),
        ("#448E54", "鼠尾草绿", "#448E54"),
        ("#BF4F89", "玫瑰浆果", "#BF4F89"),
        ("#CA4A54", "丹霞绯红", "#CA4A54"),
        ("#586B82", "冷冽岩青", "#586B82"),
        ("#C06738", "肉桂暖栗", "#C06738"),
    };

    /// <summary>15 款无框极简雕塑造型清单（与 AvatarControl 几何廓形一一对应）。</summary>
    public static readonly (string ShapeKey, string Label)[] ShapeOptions =
    {
        ("squircle",     "星穹方仔"),
        ("capsule",      "镜片胶囊"),
        ("ears_round",   "耳机工坊"),
        ("shield",       "圆盾守护"),
        ("hex",          "柔角六边"),
        ("droplet",      "灵感墨滴"),
        ("pebble",       "圆润暖豆"),
        ("cloud",        "蓬松云朵"),
        ("antenna",      "信号天线"),
        ("tv_bot",       "宽屏机甲"),
        ("diamond_soft", "柔菱宝石"),
        ("bear_ears",    "圆耳小熊"),
        ("clover",       "四瓣花团"),
        ("bun_ears",     "长耳萌兔"),
        ("cat_ears",     "尖耳酷猫"),
    };

    public static void Load(string? dataDir)
    {
        if (string.IsNullOrWhiteSpace(dataDir)) return;
        _storePath = System.IO.Path.Combine(dataDir, "avatar_styles.json");
        _roles.Clear();
        PaletteMode = "ceramic";
        try
        {
            if (!File.Exists(_storePath)) return;
            var root = JsonNode.Parse(File.ReadAllText(_storePath)) as JsonObject;
            if (root == null) return;
            string? pm = root["palette"]?.GetValue<string>();
            if (pm is "ceramic" or "mono") PaletteMode = pm;
            if (root["roles"] is JsonObject ro)
            {
                foreach (var kv in ro)
                {
                    if (kv.Value is not JsonObject item) continue;
                    string? c = item["color"]?.GetValue<string>();
                    string? s = item["shape"]?.GetValue<string>();
                    if (!string.IsNullOrWhiteSpace(c) || !string.IsNullOrWhiteSpace(s))
                    {
                        _roles[kv.Key] = new RoleAppearance
                        {
                            ColorHex = string.IsNullOrWhiteSpace(c) ? null : c.Trim(),
                            Shape = string.IsNullOrWhiteSpace(s) ? null : s.Trim(),
                        };
                    }
                }
            }
        }
        catch
        {
            // 损坏配置静默回退默认多彩
        }
    }

    private static void Save()
    {
        if (string.IsNullOrWhiteSpace(_storePath)) return;
        try
        {
            string? dir = System.IO.Path.GetDirectoryName(_storePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var rolesNode = new JsonObject();
            foreach (var kv in _roles)
            {
                if (string.IsNullOrWhiteSpace(kv.Value.ColorHex) && string.IsNullOrWhiteSpace(kv.Value.Shape)) continue;
                var item = new JsonObject();
                if (!string.IsNullOrWhiteSpace(kv.Value.ColorHex)) item["color"] = kv.Value.ColorHex;
                if (!string.IsNullOrWhiteSpace(kv.Value.Shape)) item["shape"] = kv.Value.Shape;
                rolesNode[kv.Key] = item;
            }
            var root = new JsonObject
            {
                ["palette"] = PaletteMode,
                ["roles"] = rolesNode,
            };
            File.WriteAllText(_storePath, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
        catch
        {
            // 忽略磁盘只读等异常
        }
    }

    public static RoleAppearance? GetOverride(string? roleId)
    {
        if (string.IsNullOrWhiteSpace(roleId)) return null;
        string clean = roleId.Trim();
        if (clean.StartsWith("role:", StringComparison.OrdinalIgnoreCase)) clean = clean[5..];
        return _roles.TryGetValue(clean, out var app) ? app : null;
    }

    public static void SetRoleAppearance(string roleId, string? colorHex, string? shape)
    {
        if (string.IsNullOrWhiteSpace(roleId)) return;
        string clean = roleId.Trim();
        if (clean.StartsWith("role:", StringComparison.OrdinalIgnoreCase)) clean = clean[5..];

        string? normColor = NormalizeColorToken(colorHex);
        string? normShape = string.IsNullOrWhiteSpace(shape) ? null : shape.Trim();
        if (string.IsNullOrEmpty(normColor) && string.IsNullOrEmpty(normShape))
        {
            _roles.Remove(clean);
        }
        else
        {
            _roles[clean] = new RoleAppearance { ColorHex = normColor, Shape = normShape };
        }
        Save();
        AppearanceChanged?.Invoke();
    }

    public static void SetPaletteMode(string mode)
    {
        string target = mode == "mono" ? "mono" : "ceramic";
        if (PaletteMode == target) return;
        PaletteMode = target;
        Save();
        AppearanceChanged?.Invoke();
    }

    public static void ResetAllOverrides()
    {
        _roles.Clear();
        PaletteMode = "ceramic";
        Save();
        AppearanceChanged?.Invoke();
    }

    public static string? NormalizeColorToken(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        string t = raw.Trim();
        if (string.Equals(t, "auto", StringComparison.OrdinalIgnoreCase)) return null;
        if (string.Equals(t, "mono", StringComparison.OrdinalIgnoreCase)) return "mono";
        if (TryParseHexColor(t, out var col))
        {
            return $"#{col.R:X2}{col.G:X2}{col.B:X2}";
        }
        return null;
    }

    public static bool TryParseHexColor(string? raw, out Color color)
    {
        color = default;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        string s = raw.Trim();
        if (s.StartsWith("#")) s = s[1..];
        if (s.Length == 3)
        {
            s = $"{s[0]}{s[0]}{s[1]}{s[1]}{s[2]}{s[2]}";
        }
        if (s.Length != 6) return false;
        try
        {
            byte r = Convert.ToByte(s.Substring(0, 2), 16);
            byte g = Convert.ToByte(s.Substring(2, 2), 16);
            byte b = Convert.ToByte(s.Substring(4, 2), 16);
            color = Color.FromRgb(r, g, b);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static Color MixColor(Color a, Color b, double t)
    {
        t = Math.Clamp(t, 0.0, 1.0);
        return Color.FromRgb(
            (byte)Math.Round(a.R + (b.R - a.R) * t),
            (byte)Math.Round(a.G + (b.G - a.G) * t),
            (byte)Math.Round(a.B + (b.B - a.B) * t));
    }

    public static double RelativeLuma(Color c) => (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) / 255.0;
}

/// <summary>
/// 2026 高定陶瓷釉面多色彩活体 Bot 头像系统（15 款无框极简雕塑体态 + 群聊双子体态 + 支持任意自定义色与造型 + 60~144fps 垂直同步）：
/// - 零黑底方框、零廉价塑料反光，采用 Apple / Teenage Engineering 级低中饱和温润陶瓷釉面微渐变
/// - 总管默认旗舰极简石墨（浅色）/ 温润钛白（深色）稳坐主角位，14 位专业成员各具协调陶瓷色，展开团队清晰鲜活又克制高级
/// - 所有角色（含总管与新建 Bot）均支持一键换色、自由输入 HEX 色值与更换 15 款造型，全站实时联动刷新
/// </summary>
public sealed class AvatarControl : Border
{
    public sealed record CharacterStyle(
        string Shape,
        string LightTopHex,
        string LightBotHex,
        string DarkTopHex,
        string DarkBotHex,
        double EyeCenterY = 51.0,
        string EyeStyle = "capsule",
        bool HasSpark = false,
        bool HasMonocle = false,
        bool HasVisorRim = false,
        bool IsGroup = false,
        bool IsMonoDefault = false);

    private readonly TranslateTransform _bodyTx = new();
    private readonly RotateTransform _bodyRot = new(0, 50, 52);
    private readonly ScaleTransform _hoverScale = new(1.0, 1.0, 50, 50);
    private readonly List<TranslateTransform> _eyeTxs = new();
    private readonly List<ScaleTransform> _blinkScales = new();

    private CharacterStyle _style;
    private string _renderedShape = "";
    private readonly double _size;
    private readonly string? _roleId;
    private readonly string? _previewColorHex;
    private readonly string? _previewShape;
    private readonly Canvas _rootCanvas;

    private Path? _primaryBody;
    private Path? _secondaryBody;
    private readonly List<Shape> _primaryEyes = new();
    private readonly List<Shape> _secondaryEyes = new();
    private Path? _sparkAccent;
    private Ellipse? _monocleAccent;
    private Path? _visorAccent;
    private Action<bool>? _themeHandler;
    private Action? _appearanceHandler;

    private double _curNx;
    private double _curNy;
    private double _curBodyNx;
    private double _curBodyNy;
    private bool _typingActive;
    private double _caretTarget;
    private long _nextBlinkMs;
    private long _blinkStartMs;
    private bool _blinking;
    private bool _doubleBlinkPending;
    private readonly int _seed;
    private readonly double _breathPhase;

    public string CharacterKey { get; }

    /// <summary>
    /// 打字联动专注态：用户输入时主舞台小伴柔和俯视输入区并随输入微幅扫视，停笔后丝滑回归鼠标追踪。
    /// </summary>
    public void LookAtCaret(double fraction) => _caretTarget = Math.Clamp(fraction * 1.64 - .82, -.82, .82);

    public void SetTypingActive(bool active)
    {
        if (!SystemParameters.ClientAreaAnimation) return;
        if (_typingActive == active) return;
        _typingActive = active;
        if (active)
        {
            UiMotion.AnimateScale(_hoverScale, 1.05, 160);
        }
        else if (!IsMouseOver)
        {
            UiMotion.AnimateScale(_hoverScale, 1.0, 180);
        }
    }

    public AvatarControl(
        string kind,
        double size = 36,
        string? roleId = null,
        string? previewColorHex = null,
        string? previewShape = null)
    {
        CharacterKey = string.IsNullOrWhiteSpace(kind) ? "lead" : kind.Trim();
        _roleId = string.IsNullOrWhiteSpace(roleId) ? null : roleId.Trim();
        _previewColorHex = previewColorHex;
        _previewShape = previewShape;
        _size = size;
        string seedKey = _roleId ?? CharacterKey;
        _seed = Math.Abs(StringComparer.OrdinalIgnoreCase.GetHashCode(seedKey));
        _breathPhase = (_seed % 628) / 100.0;
        long now = Environment.TickCount64;
        _nextBlinkMs = now + 1600 + (_seed % 4400);

        Width = size;
        Height = size;
        Background = Brushes.Transparent;
        BorderBrush = Brushes.Transparent;
        BorderThickness = new Thickness(0);
        CornerRadius = new CornerRadius(0);
        ClipToBounds = false;
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;

        _rootCanvas = new Canvas { Width = 100, Height = 100 };
        _style = ResolveEffectiveStyle();
        RebuildVisuals();

        Child = new Viewbox
        {
            Stretch = Stretch.Uniform,
            Child = _rootCanvas,
        };

        ApplyAvatarTheme(UiTheme.IsLightTheme);

        Loaded += (_, _) =>
        {
            _window = Window.GetWindow(this);
            for (DependencyObject? v = VisualTreeHelper.GetParent(this); v != null; v = VisualTreeHelper.GetParent(v))
            {
                if (v is ScrollViewer scroll) { _viewport = scroll; break; }
            }
            if (IsVisible && SystemParameters.ClientAreaAnimation) GrokBotGazeHub.Register(this);
            if (_themeHandler == null)
            {
                _themeHandler = light => Dispatcher.Invoke(() => ApplyAvatarTheme(light));
                UiTheme.ThemeChanged += _themeHandler;
            }
            if (_appearanceHandler == null && _previewColorHex == null && _previewShape == null)
            {
                _appearanceHandler = () => Dispatcher.Invoke(RefreshFromStore);
                AvatarAppearanceStore.AppearanceChanged += _appearanceHandler;
            }
            RefreshFromStore();
        };
        IsVisibleChanged += (_, _) =>
        {
            if (!IsLoaded) return;
            if (IsVisible && SystemParameters.ClientAreaAnimation) GrokBotGazeHub.Register(this);
            else GrokBotGazeHub.Unregister(this);
        };
        Unloaded += (_, _) =>
        {
            GrokBotGazeHub.Unregister(this);
            _viewport = null;
            _window = null;
            if (_themeHandler != null)
            {
                UiTheme.ThemeChanged -= _themeHandler;
                _themeHandler = null;
            }
            if (_appearanceHandler != null)
            {
                AvatarAppearanceStore.AppearanceChanged -= _appearanceHandler;
                _appearanceHandler = null;
            }
        };

        MouseEnter += (_, _) => UiMotion.AnimateScale(_hoverScale, 1.08, 140);
        MouseLeave += (_, _) => { if (!_typingActive) UiMotion.AnimateScale(_hoverScale, 1.0, 165); };
    }

    private string EffectiveLookupId => _roleId ?? CharacterKey;

    private CharacterStyle ResolveEffectiveStyle()
    {
        var baseStyle = ResolveCharacter(CharacterKey);
        if (baseStyle.IsGroup) return baseStyle;

        string? customShape = _previewShape;
        if (string.IsNullOrWhiteSpace(customShape) && _previewColorHex == null)
        {
            var ov = AvatarAppearanceStore.GetOverride(EffectiveLookupId);
            customShape = ov?.Shape;
        }

        if (!string.IsNullOrWhiteSpace(customShape) && !string.Equals(customShape, baseStyle.Shape, StringComparison.OrdinalIgnoreCase))
        {
            // 按选定造型同步匹配其最自然眼位与微雕点缀
            var shapeDonor = FallbackStyles.FirstOrDefault(s => string.Equals(s.Shape, customShape, StringComparison.OrdinalIgnoreCase));
            if (shapeDonor != null)
            {
                return baseStyle with
                {
                    Shape = shapeDonor.Shape,
                    EyeCenterY = shapeDonor.EyeCenterY,
                    EyeStyle = shapeDonor.EyeStyle,
                    HasSpark = shapeDonor.HasSpark,
                    HasMonocle = shapeDonor.HasMonocle,
                    HasVisorRim = shapeDonor.HasVisorRim,
                };
            }
            return baseStyle with { Shape = customShape };
        }
        return baseStyle;
    }

    private void RefreshFromStore()
    {
        var next = ResolveEffectiveStyle();
        if (!string.Equals(next.Shape, _renderedShape, StringComparison.OrdinalIgnoreCase))
        {
            _style = next;
            RebuildVisuals();
        }
        else
        {
            _style = next;
        }
        ApplyAvatarTheme(UiTheme.IsLightTheme);
    }

    private void RebuildVisuals()
    {
        _rootCanvas.Children.Clear();
        _eyeTxs.Clear();
        _blinkScales.Clear();
        _primaryEyes.Clear();
        _secondaryEyes.Clear();
        _primaryBody = null;
        _secondaryBody = null;
        _sparkAccent = null;
        _monocleAccent = null;
        _visorAccent = null;

        _renderedShape = _style.Shape;
        if (_style.IsGroup)
        {
            BuildMinimalGroupMascot(_rootCanvas);
        }
        else
        {
            BuildSculpturalMascot(_rootCanvas, _style);
        }
    }

    private void BuildSculpturalMascot(Canvas host, CharacterStyle st)
    {
        var charGroup = new Canvas { Width = 100, Height = 100 };
        var tg = new TransformGroup();
        tg.Children.Add(_hoverScale);
        tg.Children.Add(_bodyRot);
        tg.Children.Add(_bodyTx);
        charGroup.RenderTransform = tg;

        // 1. 极致纯粹的哑光陶瓷雕塑体态廓形（零黑底方框、零廉价塑料反光斑）
        _primaryBody = new Path
        {
            Data = Geometry.Parse(GetShapeGeometry(st.Shape)),
            StrokeThickness = 0.95,
            StrokeLineJoin = PenLineJoin.Round,
        };
        charGroup.Children.Add(_primaryBody);

        if (st.HasVisorRim)
        {
            _visorAccent = new Path
            {
                Data = Geometry.Parse("M25,30 L75,30 C80,30 82,34 82,40 L82,63 C82,70 79,74 72,74 L28,74 C21,74 18,70 18,63 L18,40 C18,34 20,30 25,30 Z"),
                Fill = Brushes.Transparent,
                StrokeThickness = 1.5,
                Opacity = 0.25,
            };
            charGroup.Children.Add(_visorAccent);
        }

        if (st.HasSpark && _size >= 38)
        {
            _sparkAccent = new Path
            {
                Data = Geometry.Parse("M86,8 Q87.2,13.6 92.6,14.8 Q87.2,16.0 86,21.6 Q84.8,16.0 79.4,14.8 Q84.8,13.6 86,8 Z"),
            };
            charGroup.Children.Add(_sparkAccent);
        }

        // 2. 60fps 灵动追踪双眸
        var eyeTx = new TranslateTransform();
        var blinkScale = new ScaleTransform(1.0, 1.0, 50, st.EyeCenterY);
        _eyeTxs.Add(eyeTx);
        _blinkScales.Add(blinkScale);

        var eyesGroup = new Canvas { Width = 100, Height = 100 };
        var etg = new TransformGroup();
        etg.Children.Add(blinkScale);
        etg.Children.Add(eyeTx);
        eyesGroup.RenderTransform = etg;

        (double eyeW, double eyeH, double spacing, double radius) = st.EyeStyle switch
        {
            "wide_happy" => (10.6, 17.5, 13.0, 5.3),
            "soft_oval" => (10.2, 19.0, 12.2, 5.1),
            "sharp_pill" => (8.4, 21.5, 12.4, 4.2),
            "pixel_tall" => (9.0, 22.0, 13.8, 3.0),
            "monocle" => (9.2, 19.5, 12.6, 4.6),
            _ => (9.6, 20.8, 12.5, 4.8),
        };

        double eyeTop = st.EyeCenterY - eyeH * 0.5;
        foreach (double cx in new[] { 50.0 - spacing, 50.0 + spacing })
        {
            var eye = new Rectangle
            {
                Width = eyeW,
                Height = eyeH,
                RadiusX = radius,
                RadiusY = radius,
            };
            Canvas.SetLeft(eye, cx - eyeW * 0.5);
            Canvas.SetTop(eye, eyeTop);
            _primaryEyes.Add(eye);
            eyesGroup.Children.Add(eye);
        }

        if (st.HasMonocle && _size >= 26)
        {
            double mcx = 50.0 + spacing;
            double mSize = 23.0;
            _monocleAccent = new Ellipse
            {
                Width = mSize,
                Height = mSize,
                Fill = Brushes.Transparent,
                StrokeThickness = 1.9,
                Opacity = 0.55,
            };
            Canvas.SetLeft(_monocleAccent, mcx - mSize * 0.5);
            Canvas.SetTop(_monocleAccent, st.EyeCenterY - mSize * 0.5);
            eyesGroup.Children.Add(_monocleAccent);
        }

        charGroup.Children.Add(eyesGroup);
        host.Children.Add(charGroup);
    }

    private void BuildMinimalGroupMascot(Canvas host)
    {
        var groupRoot = new Canvas { Width = 100, Height = 100 };
        var tg = new TransformGroup();
        tg.Children.Add(_hoverScale);
        tg.Children.Add(_bodyRot);
        tg.Children.Add(_bodyTx);
        groupRoot.RenderTransform = tg;

        var backBuddy = new Canvas { Width = 100, Height = 100 };
        var btg = new TransformGroup();
        btg.Children.Add(new ScaleTransform(0.66, 0.66, 50, 50));
        btg.Children.Add(new TranslateTransform(-15, -8));
        backBuddy.RenderTransform = btg;

        _secondaryBody = new Path
        {
            Data = Geometry.Parse(GetShapeGeometry("pebble")),
            StrokeThickness = 1.4,
            StrokeLineJoin = PenLineJoin.Round,
        };
        backBuddy.Children.Add(_secondaryBody);
        AddMiniEyes(backBuddy, 52.0, _secondaryEyes);
        groupRoot.Children.Add(backBuddy);

        var frontBuddy = new Canvas { Width = 100, Height = 100 };
        var ftg = new TransformGroup();
        ftg.Children.Add(new ScaleTransform(0.72, 0.72, 50, 50));
        ftg.Children.Add(new TranslateTransform(13, 10));
        frontBuddy.RenderTransform = ftg;

        _primaryBody = new Path
        {
            Data = Geometry.Parse(GetShapeGeometry("squircle")),
            StrokeThickness = 2.0,
            StrokeLineJoin = PenLineJoin.Round,
        };
        frontBuddy.Children.Add(_primaryBody);
        AddMiniEyes(frontBuddy, 51.0, _primaryEyes);
        groupRoot.Children.Add(frontBuddy);

        host.Children.Add(groupRoot);
    }

    private void AddMiniEyes(Canvas parent, double eyeY, List<Shape> sink)
    {
        var eyeTx = new TranslateTransform();
        var blinkScale = new ScaleTransform(1.0, 1.0, 50, eyeY);
        _eyeTxs.Add(eyeTx);
        _blinkScales.Add(blinkScale);

        var eyes = new Canvas { Width = 100, Height = 100 };
        var etg = new TransformGroup();
        etg.Children.Add(blinkScale);
        etg.Children.Add(eyeTx);
        eyes.RenderTransform = etg;

        foreach (double cx in new[] { 37.0, 63.0 })
        {
            var e = new Rectangle { Width = 10.6, Height = 22.0, RadiusX = 5.3, RadiusY = 5.3 };
            Canvas.SetLeft(e, cx - 5.3);
            Canvas.SetTop(e, eyeY - 11.0);
            sink.Add(e);
            eyes.Children.Add(e);
        }
        parent.Children.Add(eyes);
    }

    private void ApplyAvatarTheme(bool light)
    {
        // 解析最终配色优先级：预览指定色 > 单角色本地自定义色 > 全局黑白模式 > 2026 高定陶瓷多彩默认色
        string? customToken = _previewColorHex ?? AvatarAppearanceStore.GetOverride(EffectiveLookupId)?.ColorHex;
        bool forceMono = string.Equals(customToken, "mono", StringComparison.OrdinalIgnoreCase)
            || (string.IsNullOrEmpty(customToken) && AvatarAppearanceStore.PaletteMode == "mono");

        Color topColor;
        Color botColor;
        Color rimColor;
        Color eyeColor;

        if (!string.IsNullOrEmpty(customToken) && AvatarAppearanceStore.TryParseHexColor(customToken, out Color userColor))
        {
            // 若用户在深色画布选了极暗色，自动微提明度避免融进黑底；在浅色画布选了极白，自动微沉避免融进白底
            double luma = AvatarAppearanceStore.RelativeLuma(userColor);
            Color adapted = userColor;
            if (!light && luma < 0.16)
            {
                adapted = AvatarAppearanceStore.MixColor(userColor, Colors.White, 0.24);
            }
            else if (light && luma > 0.92)
            {
                adapted = AvatarAppearanceStore.MixColor(userColor, Colors.Black, 0.10);
            }
            topColor = AvatarAppearanceStore.MixColor(adapted, Colors.White, 0.10);
            botColor = AvatarAppearanceStore.MixColor(adapted, Colors.Black, 0.10);
            rimColor = AvatarAppearanceStore.MixColor(adapted, light ? Colors.Black : Colors.White, light ? 0.14 : 0.20);
            double midLuma = AvatarAppearanceStore.RelativeLuma(adapted);
            // 彩色与中亮色统一使用深邃黑眼睛；仅极暗本体（如黑/炭灰/深藏青）反白以保证瞳孔清晰
            eyeColor = midLuma < 0.28 ? Colors.White : (Color)ColorConverter.ConvertFromString("#14151A");
        }
        else if (forceMono || _style.IsMonoDefault)
        {
            topColor = (Color)ColorConverter.ConvertFromString(light ? "#26262C" : "#F7F7F8");
            botColor = (Color)ColorConverter.ConvertFromString(light ? "#141418" : "#DFDFE5");
            rimColor = (Color)ColorConverter.ConvertFromString(light ? "#34343C" : "#FFFFFF");
            eyeColor = (Color)ColorConverter.ConvertFromString(light ? "#FFFFFF" : "#121215");
        }
        else
        {
            topColor = (Color)ColorConverter.ConvertFromString(light ? _style.LightTopHex : _style.DarkTopHex);
            botColor = (Color)ColorConverter.ConvertFromString(light ? _style.LightBotHex : _style.DarkBotHex);
            Color mid = AvatarAppearanceStore.MixColor(topColor, botColor, 0.5);
            rimColor = AvatarAppearanceStore.MixColor(mid, light ? Colors.Black : Colors.White, light ? 0.12 : 0.18);
            // 全部多彩陶瓷小伴统一采用有神的深曜石黑眼睛（仅极暗色兜底反白）
            double midLuma = AvatarAppearanceStore.RelativeLuma(mid);
            eyeColor = midLuma < 0.28 ? Colors.White : (Color)ColorConverter.ConvertFromString("#14151A");
        }

        if (_primaryBody != null)
        {
            var bodyGrad = new LinearGradientBrush(topColor, botColor, 152);
            bodyGrad.Freeze();
            _primaryBody.Fill = bodyGrad;
            if (_style.IsGroup)
            {
                _primaryBody.Stroke = light ? UiTheme.BrushHex("#FFFFFF") : UiTheme.BrushHex("#141416");
            }
            else
            {
                var rimBrush = new SolidColorBrush(rimColor);
                rimBrush.Freeze();
                _primaryBody.Stroke = rimBrush;
            }
        }

        if (_secondaryBody != null)
        {
            // 群聊后排伙伴：多彩模式下取柔和冰川瓷蓝，黑白模式下取柔和中性灰
            bool monoGroup = AvatarAppearanceStore.PaletteMode == "mono";
            _secondaryBody.Fill = monoGroup
                ? (light ? UiTheme.BrushHex("#A1A1AA") : UiTheme.BrushHex("#52525B"))
                : (light ? UiTheme.BrushHex("#4B86D4") : UiTheme.BrushHex("#6AA6EE"));
            _secondaryBody.Stroke = light ? UiTheme.BrushHex("#FFFFFF") : UiTheme.BrushHex("#141416");
        }

        var primaryEyeBrush = new SolidColorBrush(eyeColor);
        primaryEyeBrush.Freeze();
        foreach (var e in _primaryEyes) e.Fill = primaryEyeBrush;

        Brush secondaryEye = UiTheme.BrushHex("#14151A");
        foreach (var e in _secondaryEyes) e.Fill = secondaryEye;

        if (_sparkAccent != null)
        {
            var sparkBrush = new SolidColorBrush(topColor);
            sparkBrush.Freeze();
            _sparkAccent.Fill = sparkBrush;
        }
        if (_monocleAccent != null)
        {
            _monocleAccent.Stroke = primaryEyeBrush;
        }
        if (_visorAccent != null)
        {
            _visorAccent.Stroke = primaryEyeBrush;
        }
    }

    private ScrollViewer? _viewport;
    private Window? _window;

    internal bool InViewport()
    {
        if (_window?.WindowState == WindowState.Minimized) return false;
        if (_viewport == null || !_viewport.IsAncestorOf(this)) return true;
        var p = TranslatePoint(new Point(0, 0), _viewport);
        return p.Y < _viewport.ActualHeight && p.Y > -ActualHeight;
    }

    internal void StepFrame(double targetNx, double targetNy, double dt, double nowSec, long nowMs, bool immediate)
    {
        if (_typingActive && !immediate)
        {
            targetNx = _caretTarget;
            targetNy = 0.68;
        }

        if (immediate)
        {
            _curNx = targetNx;
            _curNy = targetNy;
            _curBodyNx = targetNx;
            _curBodyNy = targetNy;
        }
        else
        {
            double eyeRate = _typingActive ? 11.5 : 19.0;
            double bodyRate = _typingActive ? 8.5 : 11.0;
            double eyeAlpha = 1.0 - Math.Exp(-eyeRate * dt);
            double bodyAlpha = 1.0 - Math.Exp(-bodyRate * dt);

            _curNx += (targetNx - _curNx) * eyeAlpha;
            _curNy += (targetNy - _curNy) * eyeAlpha;
            _curBodyNx += (targetNx - _curBodyNx) * bodyAlpha;
            _curBodyNy += (targetNy - _curBodyNy) * bodyAlpha;
        }

        double ex = _curNx * 8.6;
        double ey = _curNy * 6.4;
        foreach (var tx in _eyeTxs)
        {
            tx.X = ex;
            tx.Y = ey;
        }

        double breathAmp = _size >= 48 ? 1.15 : 0.45;
        double breathY = immediate ? 0.0 : Math.Sin(nowSec * 2.15 + _breathPhase) * breathAmp;
        _bodyTx.X = _curBodyNx * 1.9;
        _bodyTx.Y = _curBodyNy * 1.4 + breathY + (_typingActive ? 1.2 : 0.0);
        _bodyRot.Angle = _curBodyNx * (_size >= 44 ? 3.4 : 2.2);

        if (immediate)
        {
            foreach (var bs in _blinkScales) bs.ScaleY = 1.0;
            return;
        }

        if (!_blinking && nowMs >= _nextBlinkMs)
        {
            _blinking = true;
            _blinkStartMs = nowMs;
            _doubleBlinkPending = !_doubleBlinkPending && ((nowMs + _seed) % 5 == 0);
        }
        if (_blinking)
        {
            double elapsed = nowMs - _blinkStartMs;
            const double dur = 128.0;
            if (elapsed >= dur)
            {
                _blinking = false;
                foreach (var bs in _blinkScales) bs.ScaleY = 1.0;
                if (_doubleBlinkPending)
                {
                    _nextBlinkMs = nowMs + 110;
                }
                else
                {
                    _nextBlinkMs = nowMs + 2800 + ((int)((nowMs + _seed * 37) % 3800));
                }
            }
            else
            {
                double p = elapsed / dur;
                double sy = 1.0 - 0.92 * Math.Sin(p * Math.PI);
                foreach (var bs in _blinkScales) bs.ScaleY = sy;
            }
        }
    }

    private static string GetShapeGeometry(string shape) => shape switch
    {
        "squircle"     => "M50,12 C77,12 88,23 88,50 C88,77 77,88 50,88 C23,88 12,77 12,50 C12,23 23,12 50,12 Z",
        "capsule"      => "M50,10 C71,10 82,21 82,42 L82,58 C82,79 71,90 50,90 C29,90 18,79 18,58 L18,42 C18,21 29,10 50,10 Z",
        "ears_round"   => "M12,42 C7.5,42 5.5,45.5 5.5,51.5 C5.5,57.5 7.5,61 12,61 L15.5,61 C18.5,78 31,88 50,88 C69,88 81.5,78 84.5,61 L88,61 C92.5,61 94.5,57.5 94.5,51.5 C94.5,45.5 92.5,42 88,42 L84.5,42 C81.5,24 69,14 50,14 C31,14 18.5,24 15.5,42 Z",
        "shield"       => "M50,11 C68,11 84,18 86,28 C88,48 83,70 67,83 C58,89 42,89 33,83 C17,70 12,48 14,28 C16,18 32,11 50,11 Z",
        "hex"          => "M50,10 C57,10 81,22 85,30 C89,38 89,62 85,70 C81,78 57,90 50,90 C43,90 19,78 15,70 C11,62 11,38 15,30 C19,22 43,10 50,10 Z",
        "droplet"      => "M50,10 C64,18 86,37 86,59 C86,79 71,90 50,90 C29,90 14,79 14,59 C14,37 36,18 50,10 Z",
        "pebble"       => "M50,13 C74,13 88,29 88,52 C88,75 73,88 50,88 C27,88 12,75 12,52 C12,29 26,13 50,13 Z",
        "cloud"        => "M33,20 C42,11 58,11 67,20 C81,20 90,32 88,47 C92,62 84,78 69,84 C58,89 42,89 31,84 C16,78 8,62 12,47 C10,32 19,20 33,20 Z",
        "antenna"      => "M50,7 A5.2,5.2 0 1 1 49.9,7 M47.8,14.5 L52.2,14.5 L52.2,21 C73,22 86,34 86,54 C86,76 72,89 50,89 C28,89 14,76 14,54 C14,34 27,22 47.8,21 Z",
        "tv_bot"       => "M24,18 L76,18 C85,18 90,25 90,36 L90,66 C90,78 83,86 71,86 L29,86 C17,86 10,78 10,66 L10,36 C10,25 15,18 24,18 Z",
        "diamond_soft" => "M50,9 C60,9 90,38 90,50 C90,62 60,91 50,91 C40,91 10,62 10,50 C10,38 40,9 50,9 Z",
        "bear_ears"    => "M24,13 C32,13 37,18 38,23 C42,21 58,21 62,23 C63,18 68,13 76,13 C84,13 88,19 87,27 C86,32 84,35 82,37 C86,44 88,52 87,61 C85,78 71,89 50,89 C29,89 15,78 13,61 C12,52 14,44 18,37 C16,35 14,32 13,27 C12,19 16,13 24,13 Z",
        "clover"       => "M50,12 C62,12 71,16 76,24 C84,29 88,38 88,50 C88,62 84,71 76,76 C71,84 62,88 50,88 C38,88 29,84 24,76 C16,71 12,62 12,50 C12,38 16,29 24,24 C29,16 38,12 50,12 Z",
        "bun_ears"     => "M33,8 C39,8 43,14 44,24 C46,23.5 54,23.5 56,24 C57,14 61,8 67,8 C73,8 76,16 74,28 C82,35 87,45 87,57 C87,77 72,89 50,89 C28,89 13,77 13,57 C13,45 18,35 26,28 C24,16 27,8 33,8 Z",
        "cat_ears"     => "M22,13 C27,10 35,17 40,22 C46,20 54,20 60,22 C65,17 73,10 78,13 C83,16 85,29 84,37 C88,45 89,55 86,66 C82,81 69,89 50,89 C31,89 18,81 14,66 C11,55 12,45 16,37 C15,29 17,16 22,13 Z",
        _              => "M50,12 C77,12 88,23 88,50 C88,77 77,88 50,88 C23,88 12,77 12,50 C12,23 23,12 50,12 Z",
    };

    /// <summary>
    /// 供「新建 Bot」可视化选择器使用的 12 款雕塑极简活体形象预设（完全兼容后端既有 avatar 键）。
    /// </summary>
    public static readonly (string AvatarKey, string Label)[] PickerPresets =
    {
        ("🦊", "星穹方仔"),
        ("🦉", "镜片胶囊"),
        ("🐻", "耳机工坊"),
        ("🐼", "盾形守护"),
        ("🐧", "柔角六边"),
        ("🐱", "灵感墨滴"),
        ("🐰", "圆润豆豆"),
        ("🐶", "蓬松云朵"),
        ("🦁", "宽屏极客"),
        ("🐨", "圆耳小熊"),
        ("🦋", "四瓣花团"),
        ("🐙", "尖耳酷猫"),
    };

    // 2026 温润陶瓷釉面多色体系（统一配深曜石黑眼睛，浅/深底均清透灵动有神；总管默认旗舰石墨/钛白，也可自由换色）
    private static readonly CharacterStyle[] FallbackStyles =
    {
        // 0: 总管（星穹方仔 + 4角星 — 旗舰石墨 / 钛白，也可自由换色）
        new("squircle",     "#26262C", "#141418", "#F7F7F8", "#DFDFE5", EyeCenterY: 51.0, EyeStyle: "capsule", HasSpark: true, IsMonoDefault: true),
        // 1: 调研员（冰川瓷蓝 + 极简单片镜）
        new("capsule",      "#72B0F5", "#5192E0", "#7BB6FA", "#5C98E6", EyeCenterY: 48.0, EyeStyle: "monocle", HasMonocle: true),
        // 2: 实施员（青瓷薄荷 + 双耳机甲）
        new("ears_round",   "#54CFAF", "#38B090", "#5ED6B5", "#40B997", EyeCenterY: 51.0, EyeStyle: "capsule"),
        // 3: 验证员（鸢尾靛紫 + 极简圆盾）
        new("shield",       "#A299FA", "#847AE8", "#ABA3FC", "#8D84EE", EyeCenterY: 47.0, EyeStyle: "sharp_pill"),
        // 4: 拆解员（暖杏陶橘 + 柔角六边）
        new("hex",          "#F49E66", "#DE8045", "#F7A672", "#E4884E", EyeCenterY: 50.0, EyeStyle: "capsule"),
        // 5: 撰稿员（绯樱珊瑚 + 优雅墨滴）
        new("droplet",      "#F38AA8", "#DC6B8C", "#F694B0", "#E27495", EyeCenterY: 58.0, EyeStyle: "soft_oval"),
        // 6: 聊天搭子（琥珀暖金 + 圆润暖豆）
        new("pebble",       "#F4C75C", "#DFA938", "#F7CE6A", "#E4B244", EyeCenterY: 51.0, EyeStyle: "wide_happy"),
        // 7: 灵感搭子（丁香紫釉 + 蓬松云朵）
        new("cloud",        "#C796EE", "#AA77DA", "#CEA0F2", "#B382E0", EyeCenterY: 51.0, EyeStyle: "soft_oval"),
        // 8: 语音伙伴（晴海青蓝 + 信号天线）
        new("antenna",      "#57C9DC", "#38AEC2", "#62D0E2", "#42B7CB", EyeCenterY: 56.0, EyeStyle: "capsule"),
        // 9: 代码专家（深海青钛 + 宽屏机甲）
        new("tv_bot",       "#58C1E3", "#39A3C7", "#62C9EA", "#42ADD0", EyeCenterY: 52.0, EyeStyle: "pixel_tall", HasVisorRim: true),
        // 10: 分析顾问（蜂蜜焦糖 + 柔菱宝石）
        new("diamond_soft", "#EEBB5E", "#D69E3B", "#F2C36B", "#DCA646", EyeCenterY: 50.0, EyeStyle: "sharp_pill"),
        // 11: 效率助理（肉桂暖栗 + 圆耳小熊）
        new("bear_ears",    "#EE9B6D", "#D67E4E", "#F2A478", "#DC8758", EyeCenterY: 55.0, EyeStyle: "soft_oval"),
        // 12: 学习导师（鼠尾草绿 + 四瓣花团）
        new("clover",       "#7FCE8F", "#5FB370", "#88D698", "#68BC7A", EyeCenterY: 50.0, EyeStyle: "wide_happy"),
        // 13: 心灵生活（玫瑰浆果 + 长耳萌兔）
        new("bun_ears",     "#EE8DC0", "#D76FA7", "#F297C7", "#DD79B0", EyeCenterY: 59.0, EyeStyle: "soft_oval"),
        // 14: 逆向思辨（丹霞绯红 + 尖耳酷猫）
        new("cat_ears",     "#F1858E", "#D86771", "#F59098", "#DF717B", EyeCenterY: 56.0, EyeStyle: "sharp_pill"),
    };

    private static readonly CharacterStyle GroupStyle = new(
        "group",
        "#26262C",
        "#141418",
        "#F7F7F8",
        "#DFDFE5",
        IsGroup: true,
        IsMonoDefault: true);

    public static CharacterStyle ResolveCharacter(string? id)
    {
        string raw = (id ?? "lead").Trim();
        string key = raw.ToLowerInvariant();
        if (key.StartsWith("role:")) key = key[5..];
        if (key.StartsWith("group:")) return GroupStyle;

        return key switch
        {
            "lead" or "fox" or "🦊" => FallbackStyles[0],
            "research" or "owl" or "🦉" => FallbackStyles[1],
            "builder" or "bear" or "🐻" => FallbackStyles[2],
            "verifier" or "panda" or "🐼" => FallbackStyles[3],
            "planner" or "penguin" or "🐧" => FallbackStyles[4],
            "writer" or "cat" or "🐱" => FallbackStyles[5],
            "companion" or "bunny" or "🐰" => FallbackStyles[6],
            "companion2" or "spark" or "muse" or "dog" or "🐶" => FallbackStyles[7],
            "pal" or "voice" or "whale" or "🐳" or "🐬" => FallbackStyles[8],
            "code_forge" or "coder" or "lion" or "🦁" => FallbackStyles[9],
            "data_hawk" or "analyst" or "tiger" or "🐯" => FallbackStyles[10],
            "ops_butler" or "assistant" or "koala" or "🐨" => FallbackStyles[11],
            "story_weaver" or "study_coach" or "tutor" or "butterfly" or "🦋" => FallbackStyles[12],
            "soul_harbor" or "life_advisor" or "designer" or "hamster" or "🐹" => FallbackStyles[13],
            "chaos_spark" or "critic" or "ops" or "pm" or "octopus" or "🐙" => FallbackStyles[14],
            "group" or "team" => GroupStyle,
            _ => FallbackStyles[1 + (Math.Abs(StringComparer.OrdinalIgnoreCase.GetHashCode(key)) % (FallbackStyles.Length - 1))],
        };
    }
}

/// <summary>
/// 高定 Apple 级「小伴颜色与造型自定义」弹窗：
/// - 实时 76px 60fps 活体大预览
/// - 16 枚精选陶瓷色圆点 + 任意 HEX 色值自由输入 + 随机配色 + 恢复默认
/// - 15 款无框极简雕塑造型自由搭配，应用后全站 0ms 同步生效并持久化
/// </summary>
public sealed class AvatarCustomizerDialog : Window
{
    public bool Saved { get; private set; }

    public AvatarCustomizerDialog(string roleId, string roleName, string baseAvatarKey)
    {
        var (_, body) = StarryDialogChrome.WrapWindow(this, $"自定义外观 · {roleName}", 540, 610);

        var existing = AvatarAppearanceStore.GetOverride(roleId);
        var defaultStyle = AvatarControl.ResolveCharacter(string.IsNullOrWhiteSpace(baseAvatarKey) ? roleId : baseAvatarKey);

        string selectedColor = existing?.ColorHex ?? "";
        string selectedShape = existing?.Shape ?? defaultStyle.Shape;

        // 1. 顶部实时 60fps 大预览卡片
        var previewCard = new Border
        {
            Background = UiTheme.CardSoft,
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(16, 14, 16, 14),
            Margin = new Thickness(0, 0, 0, 12),
        };
        var previewDock = new DockPanel();
        var previewHost = new Border
        {
            Width = 82,
            Height = 82,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(4, 0, 18, 0),
        };
        DockPanel.SetDock(previewHost, Dock.Left);
        previewDock.Children.Add(previewHost);

        var previewMeta = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        previewMeta.Children.Add(new TextBlock
        {
            Text = roleName,
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            Foreground = UiTheme.InkPrimary,
        });
        var previewSub = new TextBlock
        {
            FontSize = 11.8,
            Foreground = UiTheme.InkMuted,
            Margin = new Thickness(0, 4, 0, 8),
        };
        previewMeta.Children.Add(previewSub);

        var quickRow = new StackPanel { Orientation = Orientation.Horizontal };
        var randomBtn = UiTheme.CreatePillButton("随机配色", quiet: true);
        randomBtn.FontSize = 11.2;
        randomBtn.Padding = new Thickness(10, 4, 10, 4);
        randomBtn.Margin = new Thickness(0, 0, 6, 0);
        var resetBtn = UiTheme.CreatePillButton("恢复默认", quiet: true);
        resetBtn.FontSize = 11.2;
        resetBtn.Padding = new Thickness(10, 4, 10, 4);
        quickRow.Children.Add(randomBtn);
        quickRow.Children.Add(resetBtn);
        previewMeta.Children.Add(quickRow);

        previewDock.Children.Add(previewMeta);
        previewCard.Child = previewDock;
        body.Children.Add(previewCard);

        // 2. 高定陶瓷色盘（16 枚精选圆点）+ 自由 HEX 输入
        body.Children.Add(StarryDialogChrome.Label("选择专属陶瓷色（点选色点，或下方输入任意 #HEX 十六进制色值）"));
        var swatchGrid = new UniformGrid { Columns = 8, Margin = new Thickness(0, 4, 0, 10) };
        var swatchBorders = new List<(string Token, Border Ring, Border Inner)>();

        var hexInput = UiTheme.CreateInputBox();
        hexInput.Width = 136;
        hexInput.Padding = new Thickness(10, 5.5, 10, 5.5);
        hexInput.FontSize = 12.2;
        hexInput.ToolTip = "支持任意 6 位或 3 位十六进制色值，例如 #FF6B8B、#00B894、#3B82F6";

        var hexPreviewDot = new Border
        {
            Width = 22,
            Height = 22,
            CornerRadius = new CornerRadius(11),
            BorderBrush = UiTheme.LineStrong,
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0),
        };

        var shapeGrid = new UniformGrid { Columns = 5, Margin = new Thickness(0, 4, 0, 12) };
        var shapeTiles = new Dictionary<string, (Border Tile, Border AvHost)>(StringComparer.OrdinalIgnoreCase);

        bool updatingHexBox = false;

        void RefreshPreview()
        {
            string effColorArg = selectedColor;
            previewHost.Child = new AvatarControl(
                string.IsNullOrWhiteSpace(baseAvatarKey) ? roleId : baseAvatarKey,
                76,
                roleId: roleId,
                previewColorHex: string.IsNullOrEmpty(effColorArg) ? "" : effColorArg,
                previewShape: selectedShape);

            string shapeName = AvatarAppearanceStore.ShapeOptions
                .FirstOrDefault(x => string.Equals(x.ShapeKey, selectedShape, StringComparison.OrdinalIgnoreCase)).Label ?? selectedShape;
            string colorDesc = string.IsNullOrEmpty(selectedColor)
                ? "默认陶瓷色"
                : (selectedColor == "mono" ? "极简黑白" : selectedColor.ToUpperInvariant());
            previewSub.Text = $"造型：{shapeName}   ·   色彩：{colorDesc}";

            foreach (var (tok, ring, _) in swatchBorders)
            {
                bool active = string.Equals(tok, selectedColor, StringComparison.OrdinalIgnoreCase);
                ring.BorderBrush = active ? UiTheme.InkPrimary : Brushes.Transparent;
                ring.BorderThickness = new Thickness(active ? 2.0 : 1.0);
            }

            if (AvatarAppearanceStore.TryParseHexColor(selectedColor, out var parsed))
            {
                var b = new SolidColorBrush(parsed);
                b.Freeze();
                hexPreviewDot.Background = b;
            }
            else if (selectedColor == "mono")
            {
                hexPreviewDot.Background = UiTheme.InkPrimary;
            }
            else
            {
                hexPreviewDot.Background = UiTheme.BrushHex(UiTheme.IsLightTheme ? defaultStyle.LightTopHex : defaultStyle.DarkTopHex);
            }

            if (!updatingHexBox)
            {
                updatingHexBox = true;
                hexInput.Text = selectedColor.StartsWith("#") ? selectedColor.ToUpperInvariant() : "";
                updatingHexBox = false;
            }

            // 同步更新造型网格中小预览颜色与选中框
            foreach (var kv in shapeTiles)
            {
                bool active = string.Equals(kv.Key, selectedShape, StringComparison.OrdinalIgnoreCase);
                kv.Value.Tile.Background = active ? UiTheme.CardHover : UiTheme.CardSoft;
                kv.Value.Tile.BorderBrush = active ? UiTheme.InkPrimary : UiTheme.LineBorder;
                kv.Value.Tile.BorderThickness = new Thickness(active ? 1.5 : 1.0);
                kv.Value.AvHost.Child = new AvatarControl(
                    string.IsNullOrWhiteSpace(baseAvatarKey) ? roleId : baseAvatarKey,
                    32,
                    roleId: roleId,
                    previewColorHex: string.IsNullOrEmpty(effColorArg) ? "" : effColorArg,
                    previewShape: kv.Key);
            }
        }

        foreach (var sw in AvatarAppearanceStore.ColorSwatches)
        {
            string capVal = sw.Value;
            var ring = new Border
            {
                Width = 34,
                Height = 34,
                CornerRadius = new CornerRadius(17),
                Padding = new Thickness(3),
                Margin = new Thickness(0, 0, 0, 8),
                HorizontalAlignment = HorizontalAlignment.Center,
                Cursor = Cursors.Hand,
                ToolTip = string.IsNullOrEmpty(capVal)
                    ? "默认陶瓷配色"
                    : (capVal == "mono" ? "极简黑白纯色" : $"{sw.Name}（{capVal}）"),
            };

            Brush dotFill;
            if (string.IsNullOrEmpty(capVal))
            {
                // 默认多彩指示：柔和彩虹三色圆点
                var lg = new LinearGradientBrush
                {
                    StartPoint = new Point(0, 0),
                    EndPoint = new Point(1, 1),
                };
                lg.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#4888D8"), 0.0));
                lg.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#2BA283"), 0.5));
                lg.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#E05B81"), 1.0));
                lg.Freeze();
                dotFill = lg;
            }
            else if (capVal == "mono")
            {
                var lg = new LinearGradientBrush
                {
                    StartPoint = new Point(0, 0),
                    EndPoint = new Point(1, 1),
                };
                lg.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#18181B"), 0.0));
                lg.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#18181B"), 0.48));
                lg.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#F4F4F5"), 0.52));
                lg.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#F4F4F5"), 1.0));
                lg.Freeze();
                dotFill = lg;
            }
            else
            {
                dotFill = UiTheme.BrushHex(sw.PreviewHex);
            }

            var inner = new Border
            {
                CornerRadius = new CornerRadius(14),
                Background = dotFill,
                BorderBrush = UiTheme.LineBorder,
                BorderThickness = new Thickness(0.8),
            };
            ring.Child = inner;
            UiMotion.AttachSpring(ring, hoverScale: 1.12, pressScale: 0.93);
            ring.MouseLeftButtonUp += (_, _) =>
            {
                selectedColor = capVal;
                RefreshPreview();
            };
            swatchBorders.Add((capVal, ring, inner));
            swatchGrid.Children.Add(ring);
        }
        body.Children.Add(swatchGrid);

        // 自定义 HEX 输入行
        var hexRow = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        var hexLeft = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        hexLeft.Children.Add(hexPreviewDot);
        hexLeft.Children.Add(new TextBlock
        {
            Text = "自定义 HEX 色值",
            FontSize = 11.8,
            Foreground = UiTheme.InkSecondary,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 10, 0),
        });
        hexLeft.Children.Add(hexInput);
        hexLeft.Children.Add(new TextBlock
        {
            Text = "例：#FF6B8B / #0EA5E9",
            FontSize = 11,
            Foreground = UiTheme.InkMuted,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0, 0, 0),
        });
        hexRow.Children.Add(hexLeft);
        body.Children.Add(hexRow);

        hexInput.TextChanged += (_, _) =>
        {
            if (updatingHexBox) return;
            string txt = hexInput.Text.Trim();
            if (string.IsNullOrEmpty(txt))
            {
                selectedColor = "";
                updatingHexBox = true;
                RefreshPreview();
                updatingHexBox = false;
                return;
            }
            if (AvatarAppearanceStore.TryParseHexColor(txt, out var col))
            {
                selectedColor = $"#{col.R:X2}{col.G:X2}{col.B:X2}";
                updatingHexBox = true;
                RefreshPreview();
                updatingHexBox = false;
            }
        };

        randomBtn.Click += (_, _) =>
        {
            var pool = AvatarAppearanceStore.ColorSwatches.Where(x => x.Value.StartsWith("#")).ToArray();
            var pick = pool[Random.Shared.Next(pool.Length)];
            selectedColor = pick.Value;
            RefreshPreview();
        };
        resetBtn.Click += (_, _) =>
        {
            selectedColor = "";
            selectedShape = defaultStyle.Shape;
            RefreshPreview();
        };

        // 3. 15 款无框极简雕塑造型网格
        body.Children.Add(StarryDialogChrome.Label("自由搭配雕塑造型（15 款 60fps 活体廓形）"));
        foreach (var opt in AvatarAppearanceStore.ShapeOptions)
        {
            string capShape = opt.ShapeKey;
            var tile = new Border
            {
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(4, 6, 4, 5),
                Margin = new Thickness(0, 0, 6, 6),
                Cursor = Cursors.Hand,
                ToolTip = opt.Label,
            };
            var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
            var avHost = new Border { Width = 32, Height = 32, HorizontalAlignment = HorizontalAlignment.Center };
            stack.Children.Add(avHost);
            stack.Children.Add(new TextBlock
            {
                Text = opt.Label,
                FontSize = 10.2,
                Foreground = UiTheme.InkSecondary,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 3, 0, 0),
            });
            tile.Child = stack;
            UiMotion.AttachSpring(tile, hoverScale: 1.04, pressScale: 0.96);
            tile.MouseLeftButtonUp += (_, _) =>
            {
                selectedShape = capShape;
                RefreshPreview();
            };
            shapeTiles[capShape] = (tile, avHost);
            shapeGrid.Children.Add(tile);
        }
        body.Children.Add(shapeGrid);

        // 4. 底部操作栏（含全员色系一键切换 + 取消 / 应用）
        var footer = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 4, 0, 0) };
        var modeToggleBtn = UiTheme.CreatePillButton(
            AvatarAppearanceStore.PaletteMode == "mono" ? "全员切回陶瓷多彩" : "全员切为极简黑白",
            quiet: true);
        modeToggleBtn.FontSize = 11.4;
        modeToggleBtn.Click += (_, _) =>
        {
            string nextMode = AvatarAppearanceStore.PaletteMode == "mono" ? "ceramic" : "mono";
            AvatarAppearanceStore.SetPaletteMode(nextMode);
            modeToggleBtn.Content = nextMode == "mono" ? "全员切回陶瓷多彩" : "全员切为极简黑白";
            RefreshPreview();
        };
        DockPanel.SetDock(modeToggleBtn, Dock.Left);

        var saveBtn = UiTheme.CreatePillButton("应用外观", primary: true);
        saveBtn.Click += (_, _) =>
        {
            string? shapeToSave = string.Equals(selectedShape, defaultStyle.Shape, StringComparison.OrdinalIgnoreCase)
                ? null
                : selectedShape;
            AvatarAppearanceStore.SetRoleAppearance(roleId, selectedColor, shapeToSave);
            Saved = true;
            Close();
        };
        DockPanel.SetDock(saveBtn, Dock.Right);

        var cancelBtn = UiTheme.CreatePillButton("取消", quiet: true);
        cancelBtn.Margin = new Thickness(0, 0, 8, 0);
        cancelBtn.Click += (_, _) => Close();
        DockPanel.SetDock(cancelBtn, Dock.Right);

        footer.Children.Add(modeToggleBtn);
        footer.Children.Add(saveBtn);
        footer.Children.Add(cancelBtn);
        body.Children.Add(footer);

        RefreshPreview();
    }
}
