using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace AgyWorkbench;

/// <summary>
/// 借鉴 Croli computer-marker 的电脑操控空间可视化透明穿透浮窗：
/// 当 AI 执行本机鼠标点击/双击/右键/拖拽时，在真实屏幕像素坐标处绽放一圈紫色扩散涟漪与微指针光点，
/// 全程采用 Win32 WS_EX_TRANSPARENT | WS_EX_NOACTIVATE，绝不抢占焦点、绝不拦截任何真实鼠标点击。
/// </summary>
public static class ComputerUseMarkerOverlay
{
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TRANSPARENT = 0x00000020;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_NOACTIVATE = 0x08000000;

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hwnd, int index);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hwnd, int index, int newStyle);

    public static void ShowClickRipple(int screenPixelX, int screenPixelY, string actionLabel = "点击")
    {
        if (Application.Current == null) return;
        Application.Current.Dispatcher.BeginInvoke(() =>
        {
            try
            {
                const double winSize = 112.0;
                double scaleX = 1.0, scaleY = 1.0;
                if (Application.Current.MainWindow != null)
                {
                    var dpi = VisualTreeHelper.GetDpi(Application.Current.MainWindow);
                    scaleX = Math.Max(0.5, dpi.DpiScaleX);
                    scaleY = Math.Max(0.5, dpi.DpiScaleY);
                }

                double dipX = screenPixelX / scaleX;
                double dipY = screenPixelY / scaleY;

                var win = new Window
                {
                    WindowStyle = WindowStyle.None,
                    AllowsTransparency = true,
                    Background = Brushes.Transparent,
                    Topmost = true,
                    ShowInTaskbar = false,
                    ShowActivated = false,
                    Focusable = false,
                    IsHitTestVisible = false,
                    ResizeMode = ResizeMode.NoResize,
                    Width = winSize,
                    Height = winSize,
                    Left = dipX - winSize * 0.5,
                    Top = dipY - winSize * 0.5,
                };

                win.SourceInitialized += (_, _) =>
                {
                    var hwnd = new WindowInteropHelper(win).Handle;
                    if (hwnd != IntPtr.Zero)
                    {
                        int ex = GetWindowLong(hwnd, GWL_EXSTYLE);
                        SetWindowLong(hwnd, GWL_EXSTYLE, ex | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE);
                    }
                };

                var root = new Grid { Width = winSize, Height = winSize, IsHitTestVisible = false };

                // 外圈扩散光环（scale 0.35 -> 2.55，opacity 0.95 -> 0，860ms OutExpo）
                var ringScale = new ScaleTransform(0.35, 0.35);
                var ring = new Ellipse
                {
                    Width = 36,
                    Height = 36,
                    Stroke = new SolidColorBrush(Color.FromRgb(0x7C, 0x3A, 0xED)),
                    StrokeThickness = 2.4,
                    Fill = new SolidColorBrush(Color.FromArgb(34, 139, 92, 246)),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    RenderTransformOrigin = new Point(0.5, 0.5),
                    RenderTransform = ringScale,
                };
                root.Children.Add(ring);

                // 二次延迟微涟漪（增加空间层次感）
                var ring2Scale = new ScaleTransform(0.35, 0.35);
                var ring2 = new Ellipse
                {
                    Width = 36,
                    Height = 36,
                    Stroke = new SolidColorBrush(Color.FromRgb(0x63, 0x66, 0xF1)),
                    StrokeThickness = 1.4,
                    Opacity = 0,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    RenderTransformOrigin = new Point(0.5, 0.5),
                    RenderTransform = ring2Scale,
                };
                root.Children.Add(ring2);

                // 中心高亮锚点（带白色细外环，在深浅任何桌面上都清晰锐利）
                var dot = new Ellipse
                {
                    Width = 10,
                    Height = 10,
                    Fill = new SolidColorBrush(Color.FromRgb(0x7C, 0x3A, 0xED)),
                    Stroke = Brushes.White,
                    StrokeThickness = 2,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                root.Children.Add(dot);

                // 极简动作微标签（点击 / 双击 / 右键 / 拖拽）
                if (!string.IsNullOrWhiteSpace(actionLabel))
                {
                    var badge = new Border
                    {
                        Background = new SolidColorBrush(Color.FromArgb(228, 23, 23, 28)),
                        BorderBrush = new SolidColorBrush(Color.FromArgb(180, 139, 92, 246)),
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(6),
                        Padding = new Thickness(6, 1.5, 6, 1.5),
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Bottom,
                        Margin = new Thickness(0, 0, 0, 10),
                        Child = new TextBlock
                        {
                            Text = actionLabel,
                            FontFamily = UiTheme.BodyFont,
                            FontSize = 10.2,
                            FontWeight = FontWeights.SemiBold,
                            Foreground = Brushes.White,
                        },
                    };
                    root.Children.Add(badge);
                }

                win.Content = root;
                win.Show();

                var expo = new ExponentialEase { EasingMode = EasingMode.EaseOut, Exponent = 4.5 };
                var ringDur = new Duration(TimeSpan.FromMilliseconds(860));
                ringScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.35, 2.55, ringDur) { EasingFunction = expo });
                ringScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.35, 2.55, ringDur) { EasingFunction = expo });
                ring.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0.95, 0.0, ringDur) { EasingFunction = expo });

                var ring2Delay = TimeSpan.FromMilliseconds(110);
                var ring2Dur = new Duration(TimeSpan.FromMilliseconds(760));
                ring2Scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.35, 2.1, ring2Dur) { BeginTime = ring2Delay, EasingFunction = expo });
                ring2Scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.35, 2.1, ring2Dur) { BeginTime = ring2Delay, EasingFunction = expo });
                ring2.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0.65, 0.0, ring2Dur) { BeginTime = ring2Delay, EasingFunction = expo });

                var fadeOut = new DoubleAnimation(1.0, 0.0, new Duration(TimeSpan.FromMilliseconds(320)))
                {
                    BeginTime = TimeSpan.FromMilliseconds(680),
                };
                fadeOut.Completed += (_, _) =>
                {
                    try { win.Close(); } catch { }
                };
                root.BeginAnimation(UIElement.OpacityProperty, fadeOut);
            }
            catch { }
        });
    }
}
