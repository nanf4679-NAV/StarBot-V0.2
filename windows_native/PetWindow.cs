using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;

namespace AgyWorkbench;

/// <summary>
/// True per-pixel transparent rounded floating Desktop Pet capsule (224x78 including shadow margin).
/// </summary>
public sealed class PetWindow : Window
{
    private readonly Border _avatarHalo;
    private readonly Ellipse _moodDot;
    private readonly TextBlock _titleText;
    private readonly TextBlock _statusText;
    private readonly Border _capsule;

    public string CurrentMood { get; private set; } = "idle";
    public string CurrentStatusText => _statusText.Text;

    public event Action? WakeRequested;

    public PetWindow()
    {
        Title = "StarBot · 星穹小伴";
        Width = 236;
        Height = 88;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = true;
        ResizeMode = ResizeMode.NoResize;
        FontFamily = UiTheme.BodyFont;

        // Place near bottom-right work area initially
        var area = SystemParameters.WorkArea;
        Left = Math.Max(20, area.Right - Width - 28);
        Top = Math.Max(20, area.Bottom - Height - 28);

        _capsule = new Border
        {
            Margin = new Thickness(8),
            Height = 68,
            CornerRadius = new CornerRadius(34),
            Background = UiTheme.BrushHex("#F50D0F14"),
            BorderBrush = UiTheme.BrushHex("#262B38"),
            BorderThickness = new Thickness(1),
            Effect = new DropShadowEffect { BlurRadius = 22, ShadowDepth = 6, Opacity = 0.6, Color = Color.FromRgb(0, 0, 0) },
            Padding = new Thickness(11, 7, 11, 7),
        };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // Avatar
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); // Status
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // Drag grip

        // Wake click area (left + middle)
        var wakeButton = new Border
        {
            Background = Brushes.Transparent,
            Cursor = System.Windows.Input.Cursors.Hand,
            ToolTip = "点击展开快速小窗",
        };
        var wakeRow = new DockPanel();
        var avatarWrap = new Grid { Width = 44, Height = 44, Margin = new Thickness(0, 0, 10, 0) };
        _avatarHalo = new Border
        {
            Width = 42,
            Height = 42,
            CornerRadius = new CornerRadius(14),
            Background = UiTheme.MakeLinear("#1E222E", "#12151C", 135),
            BorderBrush = UiTheme.BrushHex("#2E3446"),
            BorderThickness = new Thickness(1),
            Child = UiTheme.CreateVectorIcon("sparkles", UiTheme.InkPrimary, 18),
        };
        avatarWrap.Children.Add(_avatarHalo);
        _moodDot = new Ellipse
        {
            Width = 10,
            Height = 10,
            Fill = UiTheme.Emerald,
            Stroke = UiTheme.BrushHex("#0D0F14"),
            StrokeThickness = 2,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
        };
        avatarWrap.Children.Add(_moodDot);
        DockPanel.SetDock(avatarWrap, Dock.Left);

        var textStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        _titleText = new TextBlock
        {
            Text = "StarBot",
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = UiTheme.InkPrimary,
        };
        _statusText = new TextBlock
        {
            Text = "点击展开快速小窗",
            FontSize = 11,
            Foreground = UiTheme.InkMuted,
            TextTrimming = TextTrimming.CharacterEllipsis,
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

        // Right drag handle (6 dots)
        var grip = new Border
        {
            Background = Brushes.Transparent,
            Padding = new Thickness(8, 6, 4, 6),
            Cursor = System.Windows.Input.Cursors.SizeAll,
            ToolTip = "按住拖动位置",
        };
        var dots = new UniformGrid { Rows = 3, Columns = 2, Width = 10, Height = 18 };
        for (int i = 0; i < 6; i++)
        {
            dots.Children.Add(new Ellipse
            {
                Width = 3.2,
                Height = 3.2,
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
        UiMotion.AttachSpring(_capsule, 1.03, 0.96);
        Content = _capsule;
    }

    public void UpdateState(bool voiceActive, bool awaitingApproval, int runningCount, bool hasDraft)
    {
        if (voiceActive)
        {
            CurrentMood = "voice";
            _moodDot.Fill = UiTheme.Lagoon;
            _capsule.BorderBrush = UiTheme.BrushHex("#2E4A66");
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
            _capsule.BorderBrush = UiTheme.BrushHex("#1F5A46");
            _titleText.Text = "StarBot 执行中";
            _statusText.Text = $"{runningCount} 项任务后台运行中";
        }
        else if (hasDraft)
        {
            CurrentMood = "draft";
            _moodDot.Fill = UiTheme.Emerald;
            _capsule.BorderBrush = UiTheme.BrushHex("#262B38");
            _titleText.Text = "StarBot · 有草稿";
            _statusText.Text = "点击展开继续输入";
        }
        else
        {
            CurrentMood = "idle";
            _moodDot.Fill = UiTheme.Emerald;
            _capsule.BorderBrush = UiTheme.BrushHex("#262B38");
            _titleText.Text = "StarBot";
            _statusText.Text = "点击展开快速小窗";
        }
    }
}
