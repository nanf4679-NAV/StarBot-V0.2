using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace AgyWorkbench;

internal static class OptionControls
{
    internal static CheckBox Toggle(string title, string sub, bool value, Func<bool, bool>? change = null, Func<string>? dynamicHint = null)
    {
        var toggle = new CheckBox { IsChecked = value, MinHeight = 45, Cursor = Cursors.Hand,
            Background = Brushes.Transparent, Padding = new Thickness(10,7,10,7), Template = UiTheme.RowTemplate, FocusVisualStyle = null };
        AutomationProperties.SetName(toggle, title);
        var pos = new TranslateTransform();
        var knob = new Border { Width = 14, Height = 14, HorizontalAlignment = HorizontalAlignment.Left,
            CornerRadius = new CornerRadius(7), RenderTransform = pos };
        var track = new Border { CornerRadius = new CornerRadius(10), Width = 34, Height = 20,
            Padding = new Thickness(3), Child = knob };
        var info = new StackPanel { Margin = new Thickness(0,0,10,0), VerticalAlignment = VerticalAlignment.Center };
        info.Children.Add(new TextBlock { Text = title, Foreground = UiTheme.InkPrimary, FontSize = 13.3, TextWrapping = TextWrapping.Wrap });
        var hint = Muted(sub);
        hint.Visibility = string.IsNullOrEmpty(sub) && dynamicHint == null ? Visibility.Collapsed : Visibility.Visible;
        hint.Margin = new Thickness(0,3,0,0);
        info.Children.Add(hint);
        TextBlock Muted(string value) => new() { Text = value, FontSize = 12, Foreground = UiTheme.InkSecondary, TextWrapping = TextWrapping.Wrap };
        var error = Muted("未能更改，请重试。");
        error.Foreground = UiTheme.DangerText;
        error.Visibility = Visibility.Collapsed;
        info.Children.Add(error);
        var content = new DockPanel();
        track.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(track, Dock.Right);
        content.Children.Add(track);
        content.Children.Add(info);
        toggle.Content = content;
        void Update(bool animate)
        {
            if (dynamicHint != null) hint.Text = dynamicHint();
            bool on = toggle.IsChecked == true;
            track.Background = on ? UiTheme.PrimaryBtnBg : UiTheme.LineStrong;
            knob.Background = on ? UiTheme.PrimaryBtnFg : UiTheme.PrimaryBtnBg;
            double start = pos.X;
            pos.BeginAnimation(TranslateTransform.XProperty, null);
            pos.X = on ? 14 : 0;
            pos.BeginAnimation(TranslateTransform.XProperty, animate && SystemParameters.ClientAreaAnimation
                ? new DoubleAnimation(start, pos.X, TimeSpan.FromMilliseconds(115))
                    { FillBehavior = FillBehavior.Stop, EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } }
                : null);
        }
        bool restoring = false;
        void OnChange(object sender, RoutedEventArgs e)
        {
            if (restoring) return;
            bool next = toggle.IsChecked == true;
            bool ok = change?.Invoke(next) ?? true;
            if (!ok)
            {
                restoring = true;
                toggle.IsChecked = !next;
                restoring = false;
            }
            error.Visibility = ok ? Visibility.Collapsed : Visibility.Visible;
            Update(true);
        }
        toggle.Checked += OnChange;
        toggle.Unchecked += OnChange;
        toggle.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            toggle.IsChecked = toggle.IsChecked != true;
        };
        Update(false);
        return toggle;
    }

    internal static Border ChoiceBar(string[] labels, int selected, Action<int> choose, out Action<int> select)
    {
        var grid = new System.Windows.Controls.Primitives.UniformGrid { Rows = 1 };
        void Mark(int index)
        {
            for (int i = 0; i < grid.Children.Count; i++)
            {
                var b = (Button)grid.Children[i];
                bool on = index == i;
                b.Background = on ? UiTheme.LineStrong : Brushes.Transparent;
                b.Foreground = on ? UiTheme.InkPrimary : UiTheme.InkSecondary;
                b.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
                b.BorderBrush = Brushes.Transparent;
                AutomationProperties.SetItemStatus(b, on ? "已选" : "");
            }
        }
        for (int i = 0; i < labels.Length; i++)
        {
            int idx = i;
            var btn = UiTheme.RowButton(labels[i]);
            btn.Content = new TextBlock { Text = labels[i], FontSize = 12.6, HorizontalAlignment = HorizontalAlignment.Center };
            btn.MinHeight = 31;
            btn.Padding = new Thickness(7, 4, 7, 4);
            btn.Click += (_, _) => { Mark(idx); choose(idx); };
            grid.Children.Add(btn);
        }
        select = Mark;
        Mark(selected);
        return new Border { Child = grid, CornerRadius = new CornerRadius(11),
            Padding = new Thickness(3), Background = UiTheme.CardSoft };
    }

}
