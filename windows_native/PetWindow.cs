using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;

namespace AgyWorkbench;

/// <summary>
/// Apple Dynamic Island 风格透明悬浮桌面小伴胶囊（60fps 活体雕塑小伴 + 深浅双模实时联动 + 真实弹簧入场）。
/// </summary>
public sealed class PetWindow : Window
{
    private readonly Ellipse _moodDot;
    private readonly TextBlock _titleText;
    private readonly TextBlock _statusText;
    private readonly Border _capsule;
    private readonly DropShadowEffect _shadow;

    public string CurrentMood { get; private set; } = "idle";
    public string CurrentStatusText => _statusText.Text;

    public event Action? WakeRequested;

    public PetWindow()
    {
        Title = "StarBot · 星穹小伴";
        Width = 232;
        Height = 84;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = true;
        ResizeMode = ResizeMode.NoResize;
        FontFamily = UiTheme.BodyFont;
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;

        var area = SystemParameters.WorkArea;
        Left = Math.Max(20, area.Right - Width - 26);
        Top = Math.Max(20, area.Bottom - Height - 26);

        _shadow = new DropShadowEffect
        {
            BlurRadius = 24,
            ShadowDepth = 6,
            Opacity = UiTheme.IsLightTheme ? 0.16 : 0.52,
            Color = Colors.Black,
        };

        _capsule = new Border
        {
            Margin = new Thickness(10),
            Height = 62,
            CornerRadius = new CornerRadius(31),
            Background = UiTheme.PopupBg,
            BorderBrush = UiTheme.PopupBorder,
            BorderThickness = new Thickness(1),
            Effect = _shadow,
            Padding = new Thickness(11, 6, 12, 6),
        };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var wakeButton = new Border
        {
            Background = Brushes.Transparent,
            Cursor = System.Windows.Input.Cursors.Hand,
            ToolTip = "点击展开快速小窗",
        };
        var wakeRow = new DockPanel();

        // 直接呈现无框 60fps 雕塑小伴 + 精致状态圆点
        var avatarWrap = new Grid { Width = 44, Height = 44, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
        avatarWrap.Children.Add(new AvatarControl("lead", 40, roleId: "lead")
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        });
        _moodDot = new Ellipse
        {
            Width = 9.5,
            Height = 9.5,
            Fill = UiTheme.Emerald,
            Stroke = UiTheme.PopupBg,
            StrokeThickness = 2,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 1, 1),
        };
        avatarWrap.Children.Add(_moodDot);
        DockPanel.SetDock(avatarWrap, Dock.Left);

        var textStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        _titleText = new TextBlock
        {
            Text = "StarBot",
            FontSize = 13.2,
            FontWeight = FontWeights.SemiBold,
            Foreground = UiTheme.InkPrimary,
        };
        _statusText = new TextBlock
        {
            Text = "点击展开快速小窗",
            FontSize = 11,
            Foreground = UiTheme.InkMuted,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 1, 0, 0),
        };
        textStack.Children.Add(_titleText);
        textStack.Children.Add(_statusText);
        wakeRow.Children.Add(avatarWrap);
        wakeRow.Children.Add(textStack);
        wakeButton.Child = wakeRow;
        wakeButton.MouseLeftButtonUp += (_, _) => WakeRequested?.Invoke();

        Grid.SetColumn(wakeButton, 0);
        Grid.SetColumnSpan(wakeButton, 2);
        grid.Children.Add(wakeButton);

        // 右侧极轻拖拽手柄
        var grip = new Border
        {
            Background = Brushes.Transparent,
            Padding = new Thickness(8, 6, 3, 6),
            Cursor = System.Windows.Input.Cursors.SizeAll,
            ToolTip = "按住拖动位置",
            Opacity = 0.55,
        };
        grip.MouseEnter += (_, _) => grip.Opacity = 1.0;
        grip.MouseLeave += (_, _) => grip.Opacity = 0.55;
        var dots = new UniformGrid { Rows = 3, Columns = 2, Width = 9, Height = 16 };
        for (int i = 0; i < 6; i++)
        {
            dots.Children.Add(new Ellipse
            {
                Width = 2.8,
                Height = 2.8,
                Fill = UiTheme.InkMuted,
                Margin = new Thickness(1),
            });
        }
        grip.Child = dots;
        grip.MouseLeftButtonDown += (_, e) =>
        {
            if (e.LeftButton == System.Windows.Input.MouseButtonState.Pressed)
            {
                DragMove();
                e.Handled = true;
            }
        };
        Grid.SetColumn(grip, 2);
        grid.Children.Add(grip);

        _capsule.Child = grid;
        UiMotion.AttachSpring(_capsule, 1.035, 0.96);
        Content = _capsule;

        UiTheme.ThemeChanged += light => Dispatcher.Invoke(() =>
        {
            _shadow.Opacity = light ? 0.16 : 0.52;
        });
    }

    public void PlaySpringEntrance()
    {
        UiMotion.SpringPopIn(_capsule, fromScale: 0.88, fromY: 12.0, stiffness: 460.0, damping: 28.0);
    }

    public void UpdateState(bool voiceActive, bool awaitingApproval, int runningCount, bool hasDraft)
    {
        if (voiceActive)
        {
            CurrentMood = "voice";
            _moodDot.Fill = UiTheme.Lagoon;
            _capsule.BorderBrush = UiTheme.LagoonCardBorder;
            _titleText.Text = "语音通话中";
            _statusText.Text = "点击展开或结束通话";
        }
        else if (awaitingApproval)
        {
            CurrentMood = "waiting";
            _moodDot.Fill = UiTheme.AmberText;
            _capsule.BorderBrush = UiTheme.AmberBorder;
            _titleText.Text = "等待确认操作";
            _statusText.Text = "点击查看审批请求";
        }
        else if (runningCount > 0)
        {
            CurrentMood = "busy";
            _moodDot.Fill = UiTheme.Emerald;
            _capsule.BorderBrush = UiTheme.EmeraldCardBorder;
            _titleText.Text = "StarBot 执行中";
            _statusText.Text = $"{runningCount} 项任务后台运行中";
        }
        else if (hasDraft)
        {
            CurrentMood = "draft";
            _moodDot.Fill = UiTheme.Emerald;
            _capsule.BorderBrush = UiTheme.PopupBorder;
            _titleText.Text = "StarBot · 有草稿";
            _statusText.Text = "点击展开继续输入";
        }
        else
        {
            CurrentMood = "idle";
            _moodDot.Fill = UiTheme.Emerald;
            _capsule.BorderBrush = UiTheme.PopupBorder;
            _titleText.Text = "StarBot";
            _statusText.Text = "点击展开快速小窗";
        }
    }
}
