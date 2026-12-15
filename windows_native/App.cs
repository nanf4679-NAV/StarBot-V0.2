using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AgyWorkbench;

public sealed class App : Application
{
    private Mutex? _instanceMutex;
    private EngineClient? _engine;
    private TcpListener? _autoTestServer;
    private static Window? _demoModal;
    private static System.Diagnostics.Process? _recFfmpeg;
    private static System.Windows.Threading.DispatcherTimer? _recTimer;
    private static byte[]? _recBuf;
    private static int _recW = 1320, _recH = 820, _recFps = 30;
    private static System.Diagnostics.Stopwatch? _recSw;
    private static long _recWritten;
    private static bool _recBusy;

    [STAThread]
    public static void Main(string[] args)
    {
        var app = new App();
        app.InstallDarkStarryControlStyles();
        UiTheme.ThemeChanged += _ => app.Dispatcher.Invoke(() => app.InstallThemeAwareControlTemplates());
        app.RunWithArgs(args);
    }

    private void InstallDarkStarryControlStyles()
    {
        // 全局彻底关闭 WPF 默认传统白色虚线焦点框（点击任意窗口/面板/滚动区均不再浮现虚线）
        try
        {
            FrameworkElement.FocusVisualStyleProperty.OverrideMetadata(
                typeof(FrameworkElement),
                new FrameworkPropertyMetadata(null));
        }
        catch { }

        foreach (Type t in new[]
        {
            typeof(Button),
            typeof(ToggleButton),
            typeof(RepeatButton),
            typeof(RadioButton),
            typeof(ListBox),
            typeof(ListBoxItem),
            typeof(TabItem),
            typeof(MenuItem),
            typeof(Expander),
            typeof(TreeViewItem),
        })
        {
            var noFocusStyle = new Style(t);
            noFocusStyle.Setters.Add(new Setter(FrameworkElement.FocusVisualStyleProperty, null));
            Resources[t] = noFocusStyle;
        }
        var scrollViewerStyle = new Style(typeof(ScrollViewer));
        scrollViewerStyle.Setters.Add(new Setter(FrameworkElement.FocusVisualStyleProperty, null));
        scrollViewerStyle.Setters.Add(new Setter(UIElement.FocusableProperty, false));
        Resources[typeof(ScrollViewer)] = scrollViewerStyle;

        InstallThemeAwareControlTemplates();
    }

    internal void InstallThemeAwareControlTemplates()
    {
        bool light = UiTheme.IsLightTheme;
        string fgHex = light ? "#171717" : "#FAFAFA";
        string hoverBg = light ? "#EFEFEF" : "#242424";
        string hoverBd = light ? "#D4D4D4" : "#3A3A3A";
        string selBg = light ? "#E8E8E8" : "#2C2C2C";
        string selBd = light ? "#BDBDBD" : "#4A4A4A";
        string menuBg = light ? "#FAFFFFFF" : "#FA171717";
        string menuBd = light ? "#E4E4E4" : "#2B2B2B";
        string chkBg = light ? "#FFFFFF" : "#1B1B1B";
        string chkBd = light ? "#CCCCCC" : "#3A3A3A";
        string scrollIdle = light ? "#D4D4D4" : "#333333";
        string scrollHover = light ? "#A3A3A3" : "#555555";
        string accentHex = light ? "#171717" : "#F5F5F5";
        string accentMarkHex = light ? "#FFFFFF" : "#121212";
        string sepColor = light ? "E5E5E5" : "2B2B2B";
        string menuShadowOp = light ? "0.14" : "0.62";

        UiTheme.SyncApplicationResources();

        static SolidColorBrush Frozen(SolidColorBrush src)
        {
            var b = new SolidColorBrush(src.Color);
            b.Freeze();
            return b;
        }
        Resources[SystemColors.WindowBrushKey] = Frozen(UiTheme.CardWhite);
        Resources[SystemColors.ControlBrushKey] = Frozen(UiTheme.CardWhite);
        Resources[SystemColors.WindowTextBrushKey] = Frozen(UiTheme.InkPrimary);
        Resources[SystemColors.ControlTextBrushKey] = Frozen(UiTheme.InkPrimary);
        Resources[SystemColors.HighlightBrushKey] = Frozen(UiTheme.Spruce);
        Resources[SystemColors.HighlightTextBrushKey] = Brushes.White;
        Resources[SystemColors.InactiveSelectionHighlightBrushKey] = Frozen(UiTheme.CardHover);

        // Custom neutral ComboBox template (supports both Dark & Light seamlessly via DynamicResource!)
        var comboStyle = new Style(typeof(ComboBox));
        comboStyle.Setters.Add(new Setter(FrameworkElement.FocusVisualStyleProperty, null));
        comboStyle.Setters.Add(new Setter(Control.ForegroundProperty, UiTheme.Dyn("UiTheme.InkPrimary")));
        comboStyle.Setters.Add(new Setter(Control.BackgroundProperty, UiTheme.Dyn("UiTheme.InputBg")));
        comboStyle.Setters.Add(new Setter(Control.BorderBrushProperty, UiTheme.Dyn("UiTheme.LineBorder")));
        comboStyle.Setters.Add(new Setter(Control.FontFamilyProperty, UiTheme.BodyFont));
        comboStyle.Setters.Add(new Setter(Control.FontSizeProperty, 12.5));

        var comboTpl = new ControlTemplate(typeof(ComboBox));
        var rootGrid = new FrameworkElementFactory(typeof(Grid));

        var toggle = new FrameworkElementFactory(typeof(ToggleButton));
        toggle.SetValue(ToggleButton.IsCheckedProperty, new System.Windows.Data.Binding("IsDropDownOpen")
        {
            Mode = System.Windows.Data.BindingMode.TwoWay,
            RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent),
        });
        toggle.SetValue(Control.FocusableProperty, false);
        toggle.SetValue(ButtonBase.ClickModeProperty, ClickMode.Press);

        var toggleTpl = new ControlTemplate(typeof(ToggleButton));
        var bd = new FrameworkElementFactory(typeof(Border));
        bd.Name = "bd";
        bd.SetResourceReference(Border.BackgroundProperty, "UiTheme.InputBg");
        bd.SetResourceReference(Border.BorderBrushProperty, "UiTheme.LineBorder");
        bd.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(10));
        var arrow = new FrameworkElementFactory(typeof(TextBlock));
        arrow.SetValue(TextBlock.TextProperty, "▾");
        arrow.SetResourceReference(TextBlock.ForegroundProperty, "UiTheme.InkSecondary");
        arrow.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Right);
        arrow.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        arrow.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 10, 0));
        bd.AppendChild(arrow);
        toggleTpl.VisualTree = bd;
        var tHover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        tHover.Setters.Add(new Setter(Border.BorderBrushProperty, UiTheme.Dyn("UiTheme.LineStrong"), "bd"));
        toggleTpl.Triggers.Add(tHover);
        toggle.SetValue(Control.TemplateProperty, toggleTpl);
        rootGrid.AppendChild(toggle);

        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(ContentPresenter.ContentProperty, new TemplateBindingExtension(ComboBox.SelectionBoxItemProperty));
        presenter.SetValue(ContentPresenter.ContentTemplateProperty, new TemplateBindingExtension(ComboBox.SelectionBoxItemTemplateProperty));
        presenter.SetValue(FrameworkElement.MarginProperty, new Thickness(11, 5, 26, 5));
        presenter.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        presenter.SetValue(UIElement.IsHitTestVisibleProperty, false);
        rootGrid.AppendChild(presenter);

        var popup = new FrameworkElementFactory(typeof(Popup));
        popup.Name = "PART_Popup";
        popup.SetValue(Popup.AllowsTransparencyProperty, true);
        popup.SetValue(Popup.PlacementProperty, PlacementMode.Bottom);
        popup.SetValue(Popup.IsOpenProperty, new TemplateBindingExtension(ComboBox.IsDropDownOpenProperty));
        popup.SetValue(UIElement.FocusableProperty, false);

        var dropBd = new FrameworkElementFactory(typeof(Border));
        dropBd.SetResourceReference(Border.BackgroundProperty, "UiTheme.CardWhite");
        dropBd.SetResourceReference(Border.BorderBrushProperty, "UiTheme.LineStrong");
        dropBd.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        dropBd.SetValue(Border.CornerRadiusProperty, new CornerRadius(10));
        dropBd.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 4, 0, 0));
        dropBd.SetValue(FrameworkElement.MinWidthProperty, new System.Windows.Data.Binding("ActualWidth")
        {
            RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent),
        });
        dropBd.SetValue(FrameworkElement.MaxHeightProperty, 260.0);

        var sv = new FrameworkElementFactory(typeof(ScrollViewer));
        var itemsHost = new FrameworkElementFactory(typeof(StackPanel));
        itemsHost.SetValue(Panel.IsItemsHostProperty, true);
        sv.AppendChild(itemsHost);
        dropBd.AppendChild(sv);
        popup.AppendChild(dropBd);
        rootGrid.AppendChild(popup);

        comboTpl.VisualTree = rootGrid;
        comboStyle.Setters.Add(new Setter(Control.TemplateProperty, comboTpl));
        Resources[typeof(ComboBox)] = comboStyle;

        string comboItemXaml = $$"""
            <Style xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                   xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                   TargetType="ComboBoxItem">
              <Setter Property="Foreground" Value="{{fgHex}}"/>
              <Setter Property="Background" Value="Transparent"/>
              <Setter Property="FocusVisualStyle" Value="{x:Null}"/>
              <Setter Property="Padding" Value="10,7,10,7"/>
              <Setter Property="Margin" Value="3,2,3,2"/>
              <Setter Property="Template">
                <Setter.Value>
                  <ControlTemplate TargetType="ComboBoxItem">
                    <Border x:Name="bd"
                            Background="{TemplateBinding Background}"
                            BorderBrush="Transparent"
                            BorderThickness="1"
                            CornerRadius="8"
                            Padding="{TemplateBinding Padding}">
                      <ContentPresenter VerticalAlignment="Center"/>
                    </Border>
                    <ControlTemplate.Triggers>
                      <Trigger Property="IsHighlighted" Value="True">
                        <Setter TargetName="bd" Property="Background" Value="{{hoverBg}}"/>
                        <Setter TargetName="bd" Property="BorderBrush" Value="{{hoverBd}}"/>
                      </Trigger>
                      <Trigger Property="IsMouseOver" Value="True">
                        <Setter TargetName="bd" Property="Background" Value="{{hoverBg}}"/>
                        <Setter TargetName="bd" Property="BorderBrush" Value="{{hoverBd}}"/>
                      </Trigger>
                      <Trigger Property="IsSelected" Value="True">
                        <Setter TargetName="bd" Property="Background" Value="{{selBg}}"/>
                        <Setter TargetName="bd" Property="BorderBrush" Value="{{selBd}}"/>
                      </Trigger>
                    </ControlTemplate.Triggers>
                  </ControlTemplate>
                </Setter.Value>
              </Setter>
            </Style>
            """;
        Resources[typeof(ComboBoxItem)] = (Style)System.Windows.Markup.XamlReader.Parse(comboItemXaml);

        string passwordBoxXaml = $$"""
            <Style xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                   xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                   TargetType="PasswordBox">
              <Setter Property="Template">
                <Setter.Value>
                  <ControlTemplate TargetType="PasswordBox">
                    <Border x:Name="bd"
                            Background="{TemplateBinding Background}"
                            BorderBrush="{TemplateBinding BorderBrush}"
                            BorderThickness="{TemplateBinding BorderThickness}"
                            CornerRadius="8">
                      <ScrollViewer x:Name="PART_ContentHost" Margin="2,0,2,0" VerticalAlignment="Center"/>
                    </Border>
                    <ControlTemplate.Triggers>
                      <Trigger Property="IsKeyboardFocusWithin" Value="True">
                        <Setter TargetName="bd" Property="BorderBrush" Value="{{accentHex}}"/>
                      </Trigger>
                    </ControlTemplate.Triggers>
                  </ControlTemplate>
                </Setter.Value>
              </Setter>
            </Style>
            """;
        Resources[typeof(PasswordBox)] = (Style)System.Windows.Markup.XamlReader.Parse(passwordBoxXaml);

        // Croli 同款 6px 悬浮隐形胶囊滚动条（静止微隐 0.25，悬停 0.85，拖动满亮，圆角 3px）
        Resources[SystemParameters.VerticalScrollBarWidthKey] = 6.0;
        Resources[SystemParameters.HorizontalScrollBarHeightKey] = 6.0;
        string scrollBarXaml = $$"""
            <Style xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                   xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                   TargetType="ScrollBar">
              <Setter Property="SnapsToDevicePixels" Value="True"/>
              <Setter Property="OverridesDefaultStyle" Value="True"/>
              <Setter Property="Background" Value="Transparent"/>
              <Setter Property="Opacity" Value="0.24"/>
              <Style.Triggers>
                <Trigger Property="IsMouseOver" Value="True">
                  <Setter Property="Opacity" Value="0.92"/>
                </Trigger>
                <Trigger Property="Orientation" Value="Vertical">
                  <Setter Property="Width" Value="6"/>
                  <Setter Property="MinWidth" Value="6"/>
                  <Setter Property="Template">
                    <Setter.Value>
                      <ControlTemplate TargetType="ScrollBar">
                        <Grid Background="Transparent" Margin="1,3,1,3">
                          <Track x:Name="PART_Track" IsDirectionReversed="True">
                            <Track.Thumb>
                              <Thumb>
                                <Thumb.Template>
                                  <ControlTemplate TargetType="Thumb">
                                    <Border x:Name="thumbBd" Background="{{scrollIdle}}" CornerRadius="3"/>
                                    <ControlTemplate.Triggers>
                                      <Trigger Property="IsMouseOver" Value="True">
                                        <Setter TargetName="thumbBd" Property="Background" Value="{{scrollHover}}"/>
                                      </Trigger>
                                      <Trigger Property="IsDragging" Value="True">
                                        <Setter TargetName="thumbBd" Property="Background" Value="{{accentHex}}"/>
                                      </Trigger>
                                    </ControlTemplate.Triggers>
                                  </ControlTemplate>
                                </Thumb.Template>
                              </Thumb>
                            </Track.Thumb>
                          </Track>
                        </Grid>
                      </ControlTemplate>
                    </Setter.Value>
                  </Setter>
                </Trigger>
                <Trigger Property="Orientation" Value="Horizontal">
                  <Setter Property="Height" Value="6"/>
                  <Setter Property="MinHeight" Value="6"/>
                  <Setter Property="Template">
                    <Setter.Value>
                      <ControlTemplate TargetType="ScrollBar">
                        <Grid Background="Transparent" Margin="3,1,3,1">
                          <Track x:Name="PART_Track" IsDirectionReversed="False">
                            <Track.Thumb>
                              <Thumb>
                                <Thumb.Template>
                                  <ControlTemplate TargetType="Thumb">
                                    <Border x:Name="thumbBd" Background="{{scrollIdle}}" CornerRadius="3"/>
                                    <ControlTemplate.Triggers>
                                      <Trigger Property="IsMouseOver" Value="True">
                                        <Setter TargetName="thumbBd" Property="Background" Value="{{scrollHover}}"/>
                                      </Trigger>
                                      <Trigger Property="IsDragging" Value="True">
                                        <Setter TargetName="thumbBd" Property="Background" Value="{{accentHex}}"/>
                                      </Trigger>
                                    </ControlTemplate.Triggers>
                                  </ControlTemplate>
                                </Thumb.Template>
                              </Thumb>
                            </Track.Thumb>
                          </Track>
                        </Grid>
                      </ControlTemplate>
                    </Setter.Value>
                  </Setter>
                </Trigger>
              </Style.Triggers>
            </Style>
            """;
        Resources[typeof(ScrollBar)] = (Style)System.Windows.Markup.XamlReader.Parse(scrollBarXaml);

        string checkBoxXaml = $$"""
            <Style xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                   xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                   TargetType="CheckBox">
              <Setter Property="Foreground" Value="{{fgHex}}"/>
              <Setter Property="Cursor" Value="Hand"/>
              <Setter Property="FocusVisualStyle" Value="{x:Null}"/>
              <Setter Property="VerticalContentAlignment" Value="Center"/>
              <Setter Property="Template">
                <Setter.Value>
                  <ControlTemplate TargetType="CheckBox">
                    <StackPanel Orientation="Horizontal" VerticalAlignment="Center" Background="Transparent">
                      <Border x:Name="box"
                              Width="16" Height="16"
                              CornerRadius="4.5"
                              Background="{{chkBg}}"
                              BorderBrush="{{chkBd}}"
                              BorderThickness="1.2"
                              VerticalAlignment="Center"
                              SnapsToDevicePixels="True">
                        <Path x:Name="mark"
                              Data="M 3,8.2 L 6.3,11.3 L 12.2,4.6"
                              Stroke="{{accentMarkHex}}"
                              StrokeThickness="1.8"
                              StrokeStartLineCap="Round"
                              StrokeEndLineCap="Round"
                              StrokeLineJoin="Round"
                              Visibility="Collapsed"/>
                      </Border>
                      <ContentPresenter x:Name="cp"
                                        Margin="7,0,0,0"
                                        VerticalAlignment="{TemplateBinding VerticalContentAlignment}"
                                        RecognizesAccessKey="True"/>
                    </StackPanel>
                    <ControlTemplate.Triggers>
                      <Trigger Property="Content" Value="{x:Null}">
                        <Setter TargetName="cp" Property="Margin" Value="0"/>
                      </Trigger>
                      <Trigger Property="IsMouseOver" Value="True">
                        <Setter TargetName="box" Property="BorderBrush" Value="{{hoverBd}}"/>
                        <Setter TargetName="box" Property="Background" Value="{{hoverBg}}"/>
                      </Trigger>
                      <Trigger Property="IsChecked" Value="True">
                        <Setter TargetName="box" Property="Background" Value="{{accentHex}}"/>
                        <Setter TargetName="box" Property="BorderBrush" Value="{{accentHex}}"/>
                        <Setter TargetName="mark" Property="Visibility" Value="Visible"/>
                      </Trigger>
                      <Trigger Property="IsEnabled" Value="False">
                        <Setter Property="Opacity" Value="0.45"/>
                      </Trigger>
                    </ControlTemplate.Triggers>
                  </ControlTemplate>
                </Setter.Value>
              </Setter>
            </Style>
            """;
        Resources[typeof(CheckBox)] = (Style)System.Windows.Markup.XamlReader.Parse(checkBoxXaml);

        string contextMenuXaml = $$"""
            <Style xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                   xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                   TargetType="ContextMenu">
              <Setter Property="SnapsToDevicePixels" Value="True"/>
              <Setter Property="HasDropShadow" Value="False"/>
              <Setter Property="OverridesDefaultStyle" Value="True"/>
              <Setter Property="Background" Value="{{menuBg}}"/>
              <Setter Property="BorderBrush" Value="{{menuBd}}"/>
              <Setter Property="BorderThickness" Value="1"/>
              <Setter Property="Foreground" Value="{{fgHex}}"/>
              <Setter Property="FontFamily" Value="Microsoft YaHei UI, Segoe UI"/>
              <Setter Property="FontSize" Value="12.6"/>
              <Setter Property="Template">
                <Setter.Value>
                  <ControlTemplate TargetType="ContextMenu">
                    <Border Margin="10"
                            Background="{TemplateBinding Background}"
                            BorderBrush="{TemplateBinding BorderBrush}"
                            BorderThickness="{TemplateBinding BorderThickness}"
                            CornerRadius="12"
                            Padding="5">
                      <Border.Effect>
                        <DropShadowEffect BlurRadius="24" ShadowDepth="8" Direction="270" Opacity="{{menuShadowOp}}" Color="#000000"/>
                      </Border.Effect>
                      <StackPanel IsItemsHost="True" KeyboardNavigation.DirectionalNavigation="Cycle"/>
                    </Border>
                  </ControlTemplate>
                </Setter.Value>
              </Setter>
            </Style>
            """;
        Resources[typeof(ContextMenu)] = (Style)System.Windows.Markup.XamlReader.Parse(contextMenuXaml);

        string menuItemXaml = $$"""
            <Style xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                   xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                   TargetType="MenuItem">
              <Setter Property="Foreground" Value="{{fgHex}}"/>
              <Setter Property="Background" Value="Transparent"/>
              <Setter Property="FontFamily" Value="Microsoft YaHei UI, Segoe UI"/>
              <Setter Property="FontSize" Value="12.4"/>
              <Setter Property="Cursor" Value="Hand"/>
              <Setter Property="FocusVisualStyle" Value="{x:Null}"/>
              <Setter Property="Margin" Value="0,1,0,1"/>
              <Setter Property="OverridesDefaultStyle" Value="True"/>
              <Setter Property="Template">
                <Setter.Value>
                  <ControlTemplate TargetType="MenuItem">
                    <Border x:Name="bd"
                            Background="{TemplateBinding Background}"
                            BorderBrush="Transparent"
                            BorderThickness="1"
                            CornerRadius="8"
                            Padding="10,7,10,7">
                      <DockPanel LastChildFill="True">
                        <Border x:Name="toggleTrack"
                                DockPanel.Dock="Right"
                                Width="34"
                                Height="18"
                                CornerRadius="9"
                                Background="{{chkBg}}"
                                BorderBrush="{{chkBd}}"
                                BorderThickness="1"
                                Margin="14,0,0,0"
                                VerticalAlignment="Center"
                                Visibility="Collapsed">
                          <Ellipse x:Name="toggleThumb"
                                   Width="12"
                                   Height="12"
                                   Fill="#888888"
                                   HorizontalAlignment="Left"
                                   VerticalAlignment="Center"
                                   Margin="2,0,2,0"/>
                        </Border>
                        <ContentPresenter ContentSource="Header"
                                          VerticalAlignment="Center"
                                          RecognizesAccessKey="True"/>
                      </DockPanel>
                    </Border>
                    <ControlTemplate.Triggers>
                      <Trigger Property="IsCheckable" Value="True">
                        <Setter TargetName="toggleTrack" Property="Visibility" Value="Visible"/>
                      </Trigger>
                      <Trigger Property="IsChecked" Value="True">
                        <Setter TargetName="toggleTrack" Property="Background" Value="#10B981"/>
                        <Setter TargetName="toggleTrack" Property="BorderBrush" Value="#34D399"/>
                        <Setter TargetName="toggleThumb" Property="Fill" Value="#FFFFFF"/>
                        <Setter TargetName="toggleThumb" Property="HorizontalAlignment" Value="Right"/>
                      </Trigger>
                      <Trigger Property="IsHighlighted" Value="True">
                        <Setter TargetName="bd" Property="Background" Value="{{hoverBg}}"/>
                        <Setter TargetName="bd" Property="BorderBrush" Value="{{hoverBd}}"/>
                      </Trigger>
                      <Trigger Property="IsEnabled" Value="False">
                        <Setter TargetName="bd" Property="Opacity" Value="0.45"/>
                      </Trigger>
                    </ControlTemplate.Triggers>
                  </ControlTemplate>
                </Setter.Value>
              </Setter>
            </Style>
            """;
        Resources[typeof(MenuItem)] = (Style)System.Windows.Markup.XamlReader.Parse(menuItemXaml);

        string menuSepXaml = $$"""
            <Style xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                   xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                   TargetType="Separator">
              <Setter Property="Height" Value="1"/>
              <Setter Property="Margin" Value="8,5,8,5"/>
              <Setter Property="Template">
                <Setter.Value>
                  <ControlTemplate TargetType="Separator">
                    <Border Height="1" SnapsToDevicePixels="True">
                      <Border.Background>
                        <LinearGradientBrush StartPoint="0,0" EndPoint="1,0">
                          <GradientStop Color="#00{{sepColor}}" Offset="0"/>
                          <GradientStop Color="#CC{{sepColor}}" Offset="0.2"/>
                          <GradientStop Color="#CC{{sepColor}}" Offset="0.8"/>
                          <GradientStop Color="#00{{sepColor}}" Offset="1"/>
                        </LinearGradientBrush>
                      </Border.Background>
                    </Border>
                  </ControlTemplate>
                </Setter.Value>
              </Setter>
            </Style>
            """;
        var sepStyle = (Style)System.Windows.Markup.XamlReader.Parse(menuSepXaml);
        Resources[typeof(Separator)] = sepStyle;
        Resources[MenuItem.SeparatorStyleKey] = sepStyle;

        // 曜石极简高定 Slider 样式（视频播放进度条与音量条）
        const string sliderXaml = """
            <Style xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                   xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                   TargetType="Slider">
              <Setter Property="Height" Value="20"/>
              <Setter Property="Background" Value="Transparent"/>
              <Setter Property="Template">
                <Setter.Value>
                  <ControlTemplate TargetType="Slider">
                    <Grid VerticalAlignment="Center" Height="20" Background="Transparent">
                      <Border Height="4" CornerRadius="2" Background="{DynamicResource UiTheme.LineStrong}" VerticalAlignment="Center"/>
                      <Track x:Name="PART_Track" VerticalAlignment="Center">
                        <Track.DecreaseRepeatButton>
                          <RepeatButton Command="Slider.DecreaseLarge" Focusable="False">
                            <RepeatButton.Template>
                              <ControlTemplate TargetType="RepeatButton">
                                <Border Height="4" CornerRadius="2" Background="{DynamicResource UiTheme.InkPrimary}"/>
                              </ControlTemplate>
                            </RepeatButton.Template>
                          </RepeatButton>
                        </Track.DecreaseRepeatButton>
                        <Track.IncreaseRepeatButton>
                          <RepeatButton Command="Slider.IncreaseLarge" Focusable="False">
                            <RepeatButton.Template>
                              <ControlTemplate TargetType="RepeatButton">
                                <Border Height="4" Background="Transparent"/>
                              </ControlTemplate>
                            </RepeatButton.Template>
                          </RepeatButton>
                        </Track.IncreaseRepeatButton>
                        <Track.Thumb>
                          <Thumb Focusable="False">
                            <Thumb.Template>
                              <ControlTemplate TargetType="Thumb">
                                <Ellipse x:Name="knob" Width="13" Height="13" Fill="{DynamicResource UiTheme.CardWhite}" Stroke="{DynamicResource UiTheme.InkPrimary}" StrokeThickness="2"/>
                                <ControlTemplate.Triggers>
                                  <Trigger Property="IsMouseOver" Value="True">
                                    <Setter TargetName="knob" Property="Width" Value="15"/>
                                    <Setter TargetName="knob" Property="Height" Value="15"/>
                                  </Trigger>
                                </ControlTemplate.Triggers>
                              </ControlTemplate>
                            </Thumb.Template>
                          </Thumb>
                        </Track.Thumb>
                      </Track>
                    </Grid>
                  </ControlTemplate>
                </Setter.Value>
              </Setter>
            </Style>
            """;
        Resources[typeof(Slider)] = (Style)System.Windows.Markup.XamlReader.Parse(sliderXaml);
    }

    private void InstallGlobalCrashGuards(string dataDir)
    {
        void LogException(string source, Exception? ex)
        {
            if (ex == null) return;
            try
            {
                Directory.CreateDirectory(dataDir);
                string logPath = Path.Combine(dataDir, "crash.log");
                File.AppendAllText(logPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] [{source}]\n{ex}\n\n", Encoding.UTF8);
            }
            catch { }
        }

        DispatcherUnhandledException += (_, e) =>
        {
            LogException("UI", e.Exception);
            e.Handled = true;
            try
            {
                if (MainWindow is MainWindow mw)
                {
                    mw.ShowCrashNoticeForGuard("界面遇到一个小波动已自动恢复：" + e.Exception.Message);
                }
            }
            catch { }
        };

        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            LogException("Task", e.Exception);
            e.SetObserved();
        };

        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            LogException("Domain", e.ExceptionObject as Exception);
        };
    }

    private void RunWithArgs(string[] args)
    {
        string localAppData = Environment.GetEnvironmentVariable("LOCALAPPDATA") is { Length: > 0 } envLocal
            ? envLocal
            : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string legacyDir = Path.Combine(localAppData, "Agy Workbench");
        string starryDir = Path.Combine(localAppData, "StarryCompanion");
        // Check actual database file rather than folder existence so fresh installs never flip directories on 2nd launch!
        bool hasLegacyDb = File.Exists(Path.Combine(legacyDir, "workbench.sqlite3"));
        bool hasStarryDb = File.Exists(Path.Combine(starryDir, "workbench.sqlite3"));
        string dataDir = (hasLegacyDb && !hasStarryDb) ? legacyDir : starryDir;
        int autoTestPort = 0;

        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--data-dir" && i + 1 < args.Length) dataDir = args[++i];
            else if (args[i] == "--auto-test-port" && i + 1 < args.Length && int.TryParse(args[++i], out int p)) autoTestPort = p;
        }
        dataDir = Path.GetFullPath(dataDir);
        InstallGlobalCrashGuards(dataDir);

        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(dataDir.ToLowerInvariant())))[..24];
        _instanceMutex = new Mutex(true, $"Local\\AgyWorkbench-{hash}", out bool createdNew);
        if (!createdNew)
        {
            MessageBox.Show("StarBot（星穹小伴）已经在运行中，请从任务栏切换到现有窗口。", "StarBot · 星穹小伴", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        ShutdownMode = ShutdownMode.OnMainWindowClose;
        Startup += async (_, _) =>
        {
            try
            {
                _engine = new EngineClient(dataDir);
                await _engine.StartAsync();
                var win = new MainWindow(_engine, isAutoTest: autoTestPort > 0);
                MainWindow = win;
                win.Show();

                if (autoTestPort > 0)
                {
                    StartAutoTestHarness(win, autoTestPort);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"启动失败：\n\n{ex.Message}\n\n数据目录：{dataDir}", "StarBot · 星穹小伴", MessageBoxButton.OK, MessageBoxImage.Error);
                Shutdown(1);
            }
        };

        Exit += (_, _) =>
        {
            try { _autoTestServer?.Stop(); } catch { }
            _engine?.Dispose();
            try { _instanceMutex?.ReleaseMutex(); _instanceMutex?.Dispose(); } catch { }
        };

        Run();
    }

    private void StartAutoTestHarness(MainWindow win, int port)
    {
        _autoTestServer = new TcpListener(IPAddress.Loopback, port);
        _autoTestServer.Start();
        _ = Task.Run(async () =>
        {
            while (true)
            {
                TcpClient client;
                try { client = await _autoTestServer.AcceptTcpClientAsync(); }
                catch { break; }
                _ = Task.Run(async () =>
                {
                    using (client)
                    using (var reader = new StreamReader(client.GetStream(), Encoding.UTF8))
                    using (var writer = new StreamWriter(client.GetStream(), new UTF8Encoding(false)) { AutoFlush = true })
                    {
                        string? line = await reader.ReadLineAsync();
                        if (string.IsNullOrWhiteSpace(line)) return;
                        var cmd = JsonNode.Parse(line)?.AsObject() ?? new JsonObject();
                        var reply = await Dispatcher.InvokeAsync(async () => await HandleTestCommandAsync(win, cmd)).Task.Unwrap();
                        await writer.WriteLineAsync(reply.ToJsonString());
                    }
                });
            }
        });
    }

    private static async Task<JsonObject> HandleTestCommandAsync(MainWindow win, JsonObject cmd)
    {
        string op = cmd["op"]?.GetValue<string>() ?? "state";
        switch (op)
        {
            case "mode":
                win.SetShellMode(cmd["mode"]?.GetValue<string>() ?? "main");
                break;
            case "draft":
                win.SetDraftTextForTest(cmd["text"]?.GetValue<string>() ?? "");
                break;
            case "open_rooms_fast":
                // Dispatch in click order on the UI thread, without waiting between clicks.
                if (cmd["rooms"] is JsonArray rooms)
                    await Task.WhenAll(rooms.Select(r => win.OpenConversationAsync(r!.GetValue<string>())));
                break;
            case "open_room":
                await win.OpenConversationAsync(cmd["room"]?.GetValue<string>() ?? "role:lead", cmd["session"]?.GetValue<string>());
                break;
            case "open_p2p":
                await win.OpenP2pForTestAsync();
                break;
            case "p2p_drawer":
                win.P2pViewForTest.SetDrawerForTest(cmd["open"]?.GetValue<bool>() ?? true);
                break;
            case "p2p_popover":
                win.P2pViewForTest.OpenPopoverForTest(cmd["which"]?.GetValue<string>() ?? "");
                break;
            case "p2p_refresh":
                await win.P2pViewForTest.RefreshStatusAsync(refreshDocker: false);
                break;
            case "screenshot_main":
            {
                string outPath = cmd["path"]?.GetValue<string>() ?? "";
                win.UpdateLayout();
                await Task.Delay(260);
                win.UpdateLayout();
                var dpi = VisualTreeHelper.GetDpi(win);
                int pw = Math.Max(1, (int)Math.Ceiling(win.ActualWidth * dpi.DpiScaleX));
                int ph = Math.Max(1, (int)Math.Ceiling(win.ActualHeight * dpi.DpiScaleY));
                var rtb = new RenderTargetBitmap(pw, ph, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
                if (win.Content is Visual cv) rtb.Render(cv);
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(rtb));
                Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
                using (var fs = File.Create(outPath)) enc.Save(fs);
                break;
            }
            case "send":
                if (cmd["text"] != null) win.SetDraftTextForTest(cmd["text"]!.GetValue<string>());
                await win.SendCurrentAsync();
                break;
            case "voice_open":
                await win.OpenVoiceStudioAsync();
                break;
            case "voice_settings":
                await win.OpenVoiceStudioAsync();
                win.VoiceWindow?.OpenSettingsSheetForTest();
                break;
            case "voice_start":
                await win.OpenVoiceStudioAsync();
                await win.VoiceEngine.StartCallAsync(new JsonArray());
                break;
            case "voice_stop":
                await win.VoiceEngine.HangUpAsync();
                win.VoiceWindow?.Hide();
                break;
            case "voice_preview":
                await win.OpenVoiceStudioAsync();
                win.VoiceWindow?.ApplyPreviewForTest(
                    cmd["active"]?.GetValue<bool>() ?? false,
                    cmd["muted"]?.GetValue<bool>() ?? false,
                    cmd["phase"]?.GetValue<string>() ?? "idle",
                    cmd["status"]?.GetValue<string>() ?? "",
                    cmd["elapsed"]?.GetValue<int>() ?? -1,
                    cmd["captions"]?.AsArray());
                break;
            case "meter_open":
                await win.OpenMeterHudAsync();
                break;
            case "hub_open":
                win.OpenStarryHubForTest();
                break;
            case "drawer":
                win.OpenDrawerForTest(cmd["kind"]?.GetValue<string>() ?? "", cmd["result"]?.GetValue<bool>() ?? true);
                break;
            case "attach_file":
                await win.AttachFileForTestAsync(cmd["path"]?.GetValue<string>() ?? "");
                break;
            case "set_search":
                await win.SetSearchForTestAsync(cmd["query"]?.GetValue<string>() ?? "");
                break;
            case "select_directory":
                win.SelectDirectory(cmd["groups"]?.GetValue<bool>() == true ? "groups" : "private");
                break;
            case "stream_reset_counters":
                win.ResetStreamCountersForTest();
                break;
            case "stream_sim_update":
                if (cmd["run"] is JsonObject simRun)
                {
                    win.SimulateStreamRunUpdateForTest(simRun);
                }
                break;
            case "show_notice":
                win.ShowNoticeForTest(cmd["text"]?.GetValue<string>() ?? "", cmd["tone"]?.GetValue<string>());
                break;
            case "screenshot_guide_dialog":
            {
                string outPath = cmd["path"]?.GetValue<string>() ?? "";
                var dlg = new QuickGuideDialog();
                dlg.Show();
                dlg.UpdateLayout();
                await Task.Delay(320);
                // 模拟鼠标悬停在第一张 01 步骤卡上，实拍验证文字 100% 锐利不虚化
                if (cmd["hover_first"]?.GetValue<bool>() == true)
                {
                    var stack = FindFirstStarry3DCard(dlg);
                    stack?.SetHoverVisual(true, 0.32, 0.45);
                }
                dlg.UpdateLayout();
                var dpi = VisualTreeHelper.GetDpi(dlg);
                int pw = Math.Max(1, (int)Math.Ceiling(dlg.ActualWidth * dpi.DpiScaleX));
                int ph = Math.Max(1, (int)Math.Ceiling(dlg.ActualHeight * dpi.DpiScaleY));
                var rtb = new RenderTargetBitmap(pw, ph, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
                if (dlg.Content is Visual cv) rtb.Render(cv);
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(rtb));
                Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
                using (var fs = File.Create(outPath)) enc.Save(fs);
                dlg.Close();
                break;
            }
            case "screenshot_onboarding":
            {
                string outPath = cmd["path"]?.GetValue<string>() ?? "";
                int step = cmd["step"]?.GetValue<int>() ?? 0;
                var settings = await win.Engine.GetAsync("/api/settings");
                var presets = settings["api_presets"]?.AsArray() ?? new JsonArray();
                var dlg = new OnboardingWizardDialog(win.Engine, presets, win.Engine.DataDir, step);
                dlg.Show();
                dlg.UpdateLayout();
                await Task.Delay(step == 1 ? 950 : 320);
                dlg.UpdateLayout();
                var dpi = VisualTreeHelper.GetDpi(dlg);
                int pw = Math.Max(1, (int)Math.Ceiling(dlg.ActualWidth * dpi.DpiScaleX));
                int ph = Math.Max(1, (int)Math.Ceiling(dlg.ActualHeight * dpi.DpiScaleY));
                var rtb = new RenderTargetBitmap(pw, ph, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
                if (dlg.Content is Visual cv) rtb.Render(cv);
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(rtb));
                Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
                using (var fs = File.Create(outPath)) enc.Save(fs);
                dlg.Close();
                break;
            }
            case "screenshot_quick_bot":
            {
                string outPath = cmd["path"]?.GetValue<string>() ?? "";
                var settings = await win.Engine.GetAsync("/api/settings");
                var presets = settings["api_presets"]?.AsArray() ?? new JsonArray();
                // QA 预览标注首个已导入订阅以直观验收复用状态
                if (presets.Count > 0 && presets[0] is JsonObject p0 && p0["key_configured"]?.GetValue<bool>() != true)
                {
                    p0["key_configured"] = true;
                }
                var dlg = new QuickCreateBotDialog(
                    win.Engine,
                    settings["roles"]?.AsArray() ?? new JsonArray(),
                    settings["providers"]?.AsObject() ?? new JsonObject(),
                    presets);
                dlg.Show();
                dlg.UpdateLayout();
                await Task.Delay(240);
                dlg.UpdateLayout();
                var dpi = VisualTreeHelper.GetDpi(dlg);
                int pw = Math.Max(1, (int)Math.Ceiling(dlg.ActualWidth * dpi.DpiScaleX));
                int ph = Math.Max(1, (int)Math.Ceiling(dlg.ActualHeight * dpi.DpiScaleY));
                var rtb = new RenderTargetBitmap(pw, ph, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
                if (dlg.Content is Visual cv) rtb.Render(cv);
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(rtb));
                Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
                using (var fs = File.Create(outPath)) enc.Save(fs);
                dlg.Close();
                break;
            }
            case "screenshot_settings_center":
            {
                string outPath = cmd["path"]?.GetValue<string>() ?? "";
                string tab = cmd["tab"]?.GetValue<string>() ?? "subscriptions";
                var settings = await win.Engine.GetAsync("/api/settings");
                var presets = settings["api_presets"]?.AsArray() ?? new JsonArray();
                if (presets.Count > 0 && presets[0] is JsonObject p0 && p0["key_configured"]?.GetValue<bool>() != true)
                {
                    p0["key_configured"] = true;
                }
                var cb = new UnifiedSettingsDialog.Callbacks
                {
                    OpenSubscriptionApiEditor = () => { },
                    OpenQuickCreateBot = () => { },
                    OpenEditBot = _ => { },
                    OpenSubagentPool = () => { },
                    OpenRelayAndTablet = () => { },
                    OpenCloudPcConfig = () => { },
                    OpenCloudPcPane = () => { },
                    OpenExtensions = () => { },
                    OpenPluginImporter = () => { },
                    OpenSessionImporter = () => { },
                    SetTheme = win.ApplyThemeMode,
                    OpenAutomations = () => { },
                    OpenSafetyCenter = () => { },
                    OpenWorkspacePicker = () => { },
                    OpenRolesJson = () => { },
                    GetMinimizeToTray = () => true,
                    SetMinimizeToTray = _ => { },
                    GetGlobalHotkey = () => true,
                    SetGlobalHotkey = _ => { },
                    GetHotkeyLabel = () => "Alt+Space",
                    GetAutoStart = () => false,
                    SetAutoStart = _ => true,
                    GetShowSidebarDesc = () => false,
                    SetShowSidebarDesc = _ => { },
                    GetShowFollowupChips = () => false,
                    SetShowFollowupChips = _ => { },
                    GetWebSearchEnabled = () => false,
                    SetWebSearchEnabled = _ => { },
                    GetComputerUseEnabled = () => false,
                    SetComputerUseEnabled = _ => { },
                };
                var dlg = new UnifiedSettingsDialog(
                    settings["roles"]?.AsArray() ?? new JsonArray(),
                    presets,
                    settings["workspace"]?.GetValue<string>() ?? "",
                    cb,
                    tab,
                    win.Engine);
                dlg.Show();
                dlg.UpdateLayout();
                await Task.Delay(tab == "cloud" ? 1300 : 520);
                dlg.UpdateLayout();
                var dpi = VisualTreeHelper.GetDpi(dlg);
                int pw = Math.Max(1, (int)Math.Ceiling(dlg.ActualWidth * dpi.DpiScaleX));
                int ph = Math.Max(1, (int)Math.Ceiling(dlg.ActualHeight * dpi.DpiScaleY));
                var rtb = new RenderTargetBitmap(pw, ph, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
                if (dlg.Content is Visual cv) rtb.Render(cv);
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(rtb));
                Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
                using (var fs = File.Create(outPath)) enc.Save(fs);
                dlg.Close();
                break;
            }
            case "screenshot_role_dialog":
            {
                string outPath = cmd["path"]?.GetValue<string>() ?? "";
                bool apiMode = cmd["api_mode"]?.GetValue<bool>() ?? true;
                var settings = await win.Engine.GetAsync("/api/settings");
                var dlg = new RoleEditorDialog(
                    win.Engine,
                    settings["roles"]?.AsArray() ?? new JsonArray(),
                    settings["providers"]?.AsObject() ?? new JsonObject(),
                    "lead",
                    false,
                    settings["api_presets"]?.AsArray(),
                    apiMode);
                dlg.Show();
                dlg.UpdateLayout();
                await Task.Delay(260);
                dlg.UpdateLayout();
                var dpi = VisualTreeHelper.GetDpi(dlg);
                int pw = Math.Max(1, (int)Math.Ceiling(dlg.ActualWidth * dpi.DpiScaleX));
                int ph = Math.Max(1, (int)Math.Ceiling(dlg.ActualHeight * dpi.DpiScaleY));
                var rtb = new RenderTargetBitmap(pw, ph, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
                if (dlg.Content is Visual cv) rtb.Render(cv);
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(rtb));
                Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
                using (var fs = File.Create(outPath)) enc.Save(fs);
                dlg.Close();
                break;
            }
            case "screenshot_tray_menu":
            {
                string outPath = cmd["path"]?.GetValue<string>() ?? "";
                var popup = win.TrayService.CreatePopupForPreview(cmd["hotkey"]?.GetValue<string>() ?? "Ctrl+Shift+Space");
                popup.WindowStartupLocation = WindowStartupLocation.CenterScreen;
                popup.Show();
                popup.UpdateLayout();
                await Task.Delay(240);
                popup.UpdateLayout();
                var dpi = VisualTreeHelper.GetDpi(popup);
                int pw = Math.Max(1, (int)Math.Ceiling(popup.ActualWidth * dpi.DpiScaleX));
                int ph = Math.Max(1, (int)Math.Ceiling(popup.ActualHeight * dpi.DpiScaleY));
                var rtb = new RenderTargetBitmap(pw, ph, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
                if (popup.Content is Visual cv) rtb.Render(cv);
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(rtb));
                Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
                using (var fs = File.Create(outPath)) enc.Save(fs);
                popup.Close();
                break;
            }
            case "screenshot_starry_hub":
            {
                string outPath = cmd["path"]?.GetValue<string>() ?? "";
                var hubWin = win.CreateStarryHubPreviewForTest();
                hubWin.Show();
                hubWin.UpdateLayout();
                await Task.Delay(200);
                hubWin.UpdateLayout();
                var dpi = VisualTreeHelper.GetDpi(hubWin);
                int pw = Math.Max(1, (int)Math.Ceiling(hubWin.ActualWidth * dpi.DpiScaleX));
                int ph = Math.Max(1, (int)Math.Ceiling(hubWin.ActualHeight * dpi.DpiScaleY));
                var rtb = new RenderTargetBitmap(pw, ph, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
                if (hubWin.Content is Visual cv) rtb.Render(cv);
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(rtb));
                Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
                using (var fs = File.Create(outPath)) enc.Save(fs);
                hubWin.Close();
                break;
            }
            case "screenshot_batch_dialog":
            {
                string outPath = cmd["path"]?.GetValue<string>() ?? "";
                var dlg = win.CreateBatchDialogForTest();
                dlg.Show();
                dlg.UpdateLayout();
                await Task.Delay(320);
                dlg.UpdateLayout();
                var dpi = VisualTreeHelper.GetDpi(dlg);
                int pw = Math.Max(1, (int)Math.Ceiling(dlg.ActualWidth * dpi.DpiScaleX));
                int ph = Math.Max(1, (int)Math.Ceiling(dlg.ActualHeight * dpi.DpiScaleY));
                var rtb = new RenderTargetBitmap(pw, ph, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
                if (dlg.Content is Visual cv) rtb.Render(cv);
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(rtb));
                Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
                using (var fs = File.Create(outPath)) enc.Save(fs);
                dlg.Close();
                break;
            }
            case "screenshot_palette_dialog":
            {
                string outPath = cmd["path"]?.GetValue<string>() ?? "";
                var dlg = await win.CreatePaletteDialogForTestAsync();
                dlg.Show();
                dlg.UpdateLayout();
                await Task.Delay(320);
                dlg.UpdateLayout();
                var dpi = VisualTreeHelper.GetDpi(dlg);
                int pw = Math.Max(1, (int)Math.Ceiling(dlg.ActualWidth * dpi.DpiScaleX));
                int ph = Math.Max(1, (int)Math.Ceiling(dlg.ActualHeight * dpi.DpiScaleY));
                var rtb = new RenderTargetBitmap(pw, ph, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
                if (dlg.Content is Visual cv) rtb.Render(cv);
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(rtb));
                Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
                using (var fs = File.Create(outPath)) enc.Save(fs);
                dlg.Close();
                break;
            }
            case "preview_voice_bar":
            {
                bool show = cmd["visible"]?.GetValue<bool>() ?? true;
                double lvl = cmd["level"]?.GetValue<double>() ?? 0.76;
                win.PreviewVoiceInputBarForTest(show, lvl);
                break;
            }
            case "enqueue_preview":
            {
                var arr = cmd["messages"]?.AsArray();
                var msgs = arr != null
                    ? arr.Select(x => x?.GetValue<string>() ?? "").Where(x => !string.IsNullOrEmpty(x)).ToArray()
                    : new[] { "你咋的了", "帮我顺便查一下明天天气" };
                win.EnqueuePreviewItemsForTest(msgs);
                break;
            }
            case "open_cloud_pc":
            {
                string? previewImg = cmd["image"]?.GetValue<string>();
                if (!string.IsNullOrEmpty(previewImg) || cmd["preview"]?.GetValue<bool>() == true)
                {
                    string activeWin = cmd["active_window"]?.GetValue<string>() ?? "Program Manager";
                    var wins = cmd["windows"]?.AsArray()?.Select(x => x?.GetValue<string>() ?? "").Where(s => !string.IsNullOrEmpty(s)).ToArray();
                    bool tk = cmd["takeover"]?.GetValue<bool>() == true;
                    win.PreviewCloudPcForTest(previewImg, activeWin, wins, tk);
                }
                else
                {
                    win.OpenCloudPcView();
                }
                int waitMs = cmd["wait_ms"]?.GetValue<int>() ?? 450;
                await Task.Delay(Math.Clamp(waitMs, 150, 10000));
                break;
            }
            case "screenshot_popup":
            {
                string kind = cmd["kind"]?.GetValue<string>() ?? "access";
                string outPath = cmd["path"]?.GetValue<string>() ?? "";
                var parentPop = kind == "tools" ? win.GetToolsHubPopupForTest()
                    : kind == "mode" ? win.GetModePopupForTest()
                    : win.GetAccessPopupForTest();
                var srcEl = parentPop.Child;
                parentPop.Child = null;
                var host = new Window
                {
                    WindowStyle = WindowStyle.None,
                    AllowsTransparency = true,
                    Background = Brushes.Transparent,
                    SizeToContent = SizeToContent.WidthAndHeight,
                    WindowStartupLocation = WindowStartupLocation.CenterScreen,
                    ShowInTaskbar = false,
                    Content = new Border { Padding = new Thickness(18), Background = UiTheme.BrushHex("#0B0C11"), Child = srcEl },
                };
                host.Show();
                host.UpdateLayout();
                await Task.Delay(200);
                host.UpdateLayout();
                var dpi = VisualTreeHelper.GetDpi(host);
                int pw = Math.Max(1, (int)Math.Ceiling(host.ActualWidth * dpi.DpiScaleX));
                int ph = Math.Max(1, (int)Math.Ceiling(host.ActualHeight * dpi.DpiScaleY));
                var rtb = new RenderTargetBitmap(pw, ph, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
                if (host.Content is Visual cv) rtb.Render(cv);
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(rtb));
                Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
                using (var fs = File.Create(outPath)) enc.Save(fs);
                if (host.Content is Border hb) hb.Child = null;
                host.Content = null;
                host.Close();
                parentPop.Child = srcEl;
                break;
            }
            case "set_gaze":
            {
                if (cmd["clear"]?.GetValue<bool>() == true)
                {
                    GrokBotGazeHub.ClearForcedLookVector();
                }
                else
                {
                    double nx = cmd["nx"]?.GetValue<double>() ?? 0.0;
                    double ny = cmd["ny"]?.GetValue<double>() ?? 0.0;
                    GrokBotGazeHub.SetForcedLookVector(nx, ny);
                }
                await Task.Delay(60);
                break;
            }
            case "screenshot":
            {
                string outPath = cmd["path"]?.GetValue<string>() ?? "";
                string targetName = cmd["target"]?.GetValue<string>() ?? "auto";
                Window snapWin = targetName == "pet" ? win.Pet
                    : targetName == "voice" && win.VoiceWindow != null ? win.VoiceWindow
                    : (win.ShellMode == "pet" ? win.Pet : win);
                snapWin.UpdateLayout();
                int w = Math.Max(1, (int)Math.Ceiling(snapWin.ActualWidth));
                int h = Math.Max(1, (int)Math.Ceiling(snapWin.ActualHeight));
                var dpi = VisualTreeHelper.GetDpi(snapWin);
                int pw = Math.Max(1, (int)Math.Ceiling(w * dpi.DpiScaleX));
                int ph = Math.Max(1, (int)Math.Ceiling(h * dpi.DpiScaleY));
                var rtb = new RenderTargetBitmap(pw, ph, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
                if (snapWin.Content is Visual contentVisual) rtb.Render(contentVisual);
                else rtb.Render(snapWin);
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(rtb));
                Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
                using (var fs = File.Create(outPath)) enc.Save(fs);
                break;
            }
            case "set_mode":
            {
                string mode = cmd["mode"]?.GetValue<string>() ?? "chat";
                win.SetModeForTest(mode);
                break;
            }
            case "screenshot_subagent_hud":
            {
                string outPath = cmd["path"]?.GetValue<string>() ?? "";
                var preview = await win.CreateMeterModelPreviewForTestAsync();
                preview.Show();
                preview.UpdateLayout();
                await Task.Delay(250);
                preview.UpdateLayout();
                var dpi = VisualTreeHelper.GetDpi(preview);
                int pw = Math.Max(1, (int)Math.Ceiling(preview.ActualWidth * dpi.DpiScaleX));
                int ph = Math.Max(1, (int)Math.Ceiling(preview.ActualHeight * dpi.DpiScaleY));
                var rtb = new RenderTargetBitmap(pw, ph, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
                if (preview.Content is Visual cv) rtb.Render(cv);
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(rtb));
                Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
                using (var fs = File.Create(outPath)) enc.Save(fs);
                preview.Close();
                break;
            }
            case "screenshot_agent_os":
            {
                string kind = cmd["kind"]?.GetValue<string>() ?? "extensions";
                string tab = cmd["tab"]?.GetValue<string>() ?? "mcp";
                string outPath = cmd["path"]?.GetValue<string>() ?? "";
                Window dlg = kind switch
                {
                    "automations" => new AutomationCenterDialog(win.Engine, new JsonArray()),
                    "safety" => new SafetyAndDiffDialog(win.Engine, initialTab: tab),
                    "browser" => new BrowserAgentDialog(win.Engine),
                    _ => new AgentExtensionsDialog(win.Engine, null, initialTab: tab),
                };
                dlg.Owner = win;
                dlg.Show();
                dlg.UpdateLayout();
                await Task.Delay(550);
                dlg.UpdateLayout();
                var dpi = VisualTreeHelper.GetDpi(dlg);
                int pw = Math.Max(1, (int)Math.Ceiling(dlg.ActualWidth * dpi.DpiScaleX));
                int ph = Math.Max(1, (int)Math.Ceiling(dlg.ActualHeight * dpi.DpiScaleY));
                var rtb = new RenderTargetBitmap(pw, ph, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
                if (dlg.Content is Visual cv) rtb.Render(cv);
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(rtb));
                Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
                using (var fs = File.Create(outPath)) enc.Save(fs);
                dlg.Close();
                break;
            }
            case "screenshot_memory_dialog":
            {
                string outPath = cmd["path"]?.GetValue<string>() ?? "";
                var dlg = new MemoryBookDialog(win.Engine) { Owner = win };
                dlg.Show();
                dlg.UpdateLayout();
                await Task.Delay(500);
                dlg.UpdateLayout();
                var dpi = VisualTreeHelper.GetDpi(dlg);
                int pw = Math.Max(1, (int)Math.Ceiling(dlg.ActualWidth * dpi.DpiScaleX));
                int ph = Math.Max(1, (int)Math.Ceiling(dlg.ActualHeight * dpi.DpiScaleY));
                var rtb = new RenderTargetBitmap(pw, ph, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
                if (dlg.Content is Visual cv) rtb.Render(cv);
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(rtb));
                Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
                using (var fs = File.Create(outPath)) enc.Save(fs);
                dlg.Close();
                break;
            }
            case "screenshot_image_preview":
            {
                string srcImg = cmd["src"]?.GetValue<string>() ?? "";
                string outPath = cmd["path"]?.GetValue<string>() ?? "";
                double zoomVal = cmd["zoom"]?.GetValue<double>() ?? 1.5;
                byte[] raw = File.ReadAllBytes(srcImg);
                var bmp = new BitmapImage();
                using (var ms = new MemoryStream(raw))
                {
                    bmp.BeginInit();
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.StreamSource = ms;
                    bmp.EndInit();
                    bmp.Freeze();
                }
                var dlg = new ImagePreviewDialog(win, Path.GetFileName(srcImg), $"{Math.Max(1, raw.Length / 1024)} KB", bmp, raw);
                dlg.Show();
                dlg.UpdateLayout();
                await Task.Delay(200);
                dlg.SetZoomForTest(zoomVal);
                dlg.UpdateLayout();
                await Task.Delay(180);
                var dpi = VisualTreeHelper.GetDpi(dlg);
                int pw = Math.Max(1, (int)Math.Ceiling(dlg.ActualWidth * dpi.DpiScaleX));
                int ph = Math.Max(1, (int)Math.Ceiling(dlg.ActualHeight * dpi.DpiScaleY));
                var rtb = new RenderTargetBitmap(pw, ph, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
                if (dlg.Content is Visual cv) rtb.Render(cv);
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(rtb));
                Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
                using (var fs = File.Create(outPath)) enc.Save(fs);
                dlg.Close();
                break;
            }
            case "screenshot_video_preview":
            {
                string srcVid = cmd["src"]?.GetValue<string>() ?? "";
                string outPath = cmd["path"]?.GetValue<string>() ?? "";
                var dlg = new VideoPreviewDialog(win, Path.GetFileName(srcVid), "测试视频", srcVid);
                dlg.Show();
                dlg.UpdateLayout();
                await Task.Delay(320);
                dlg.UpdateLayout();
                var dpi = VisualTreeHelper.GetDpi(dlg);
                int pw = Math.Max(1, (int)Math.Ceiling(dlg.ActualWidth * dpi.DpiScaleX));
                int ph = Math.Max(1, (int)Math.Ceiling(dlg.ActualHeight * dpi.DpiScaleY));
                var rtb = new RenderTargetBitmap(pw, ph, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
                if (dlg.Content is Visual cv) rtb.Render(cv);
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(rtb));
                Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
                using (var fs = File.Create(outPath)) enc.Save(fs);
                dlg.Close();
                break;
            }
            case "set_size":
            {
                double w = cmd["width"]?.GetValue<double>() ?? 1320;
                double h = cmd["height"]?.GetValue<double>() ?? 820;
                win.WindowState = WindowState.Normal;
                win.Width = w;
                win.Height = h;
                win.UpdateLayout();
                break;
            }
            case "set_theme":
            {
                string mode = (cmd["mode"]?.GetValue<string>() ?? "dark").Trim().ToLowerInvariant();
                win.ApplyThemeMode(mode == "light");
                win.UpdateLayout();
                break;
            }
            case "set_shell_mode":
            {
                string sm = (cmd["mode"]?.GetValue<string>() ?? "main").Trim().ToLowerInvariant();
                win.SetShellMode(sm);
                win.UpdateLayout();
                break;
            }
            case "set_avatar_color":
            {
                string rid = cmd["role"]?.GetValue<string>() ?? "lead";
                string? col = cmd["color"]?.GetValue<string>();
                string? shp = cmd["shape"]?.GetValue<string>();
                AvatarAppearanceStore.SetRoleAppearance(rid, col, shp);
                win.UpdateLayout();
                break;
            }
            case "set_avatar_palette":
            {
                string mode = (cmd["mode"]?.GetValue<string>() ?? "ceramic").Trim().ToLowerInvariant();
                AvatarAppearanceStore.SetPaletteMode(mode);
                win.UpdateLayout();
                break;
            }
            case "set_team_expanded":
            {
                bool exp = cmd["expanded"]?.GetValue<bool>() ?? true;
                win.SetTeamExpandedForTest(exp);
                win.UpdateLayout();
                break;
            }
            case "verify_text_selection":
            {
                var userBoxes = new List<TextBox>();
                var replyRtbs = new List<RichTextBox>();
                void Walk(DependencyObject? d)
                {
                    if (d == null) return;
                    if (d is TextBox tb && tb.IsReadOnly && !string.IsNullOrWhiteSpace(tb.Text)) userBoxes.Add(tb);
                    else if (d is RichTextBox rtb && rtb.IsReadOnly) replyRtbs.Add(rtb);
                    int n = VisualTreeHelper.GetChildrenCount(d);
                    for (int i = 0; i < n; i++) Walk(VisualTreeHelper.GetChild(d, i));
                }
                Walk(win);
                string userSample = "";
                if (userBoxes.Count > 0)
                {
                    var u = userBoxes[^1];
                    int len = Math.Min(8, Math.Max(1, u.Text.Length - 2));
                    u.Focus();
                    u.Select(Math.Min(2, u.Text.Length), len);
                    userSample = u.SelectedText;
                }
                string replySample = "";
                if (replyRtbs.Count > 0)
                {
                    var r = replyRtbs[^1];
                    var start = r.Document.ContentStart.GetPositionAtOffset(6, System.Windows.Documents.LogicalDirection.Forward);
                    var end = r.Document.ContentStart.GetPositionAtOffset(28, System.Windows.Documents.LogicalDirection.Forward);
                    if (start != null && end != null)
                    {
                        r.Focus();
                        r.Selection.Select(start, end);
                        replySample = r.Selection.Text;
                    }
                }
                win.UpdateLayout();
                return new JsonObject
                {
                    ["ok"] = true,
                    ["user_selectable_count"] = userBoxes.Count,
                    ["reply_selectable_count"] = replyRtbs.Count,
                    ["user_selected_sample"] = userSample,
                    ["reply_selected_sample"] = replySample,
                };
            }
            case "screenshot_avatar_customizer":
            {
                string rid = cmd["role"]?.GetValue<string>() ?? "research";
                string outPath = cmd["path"]?.GetValue<string>() ?? "";
                string rName = cmd["name"]?.GetValue<string>() ?? (rid == "lead" ? "总管" : "调研员");
                var dlg = new AvatarCustomizerDialog(rid, rName, rid) { Owner = win };
                dlg.Show();
                dlg.UpdateLayout();
                await Task.Delay(320);
                dlg.UpdateLayout();
                var dpi = VisualTreeHelper.GetDpi(dlg);
                int pw = Math.Max(1, (int)Math.Ceiling(dlg.ActualWidth * dpi.DpiScaleX));
                int ph = Math.Max(1, (int)Math.Ceiling(dlg.ActualHeight * dpi.DpiScaleY));
                var rtb = new RenderTargetBitmap(pw, ph, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
                if (dlg.Content is Visual cv) rtb.Render(cv);
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(rtb));
                Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
                using (var fs = File.Create(outPath)) enc.Save(fs);
                dlg.Close();
                break;
            }
            case "open_avatar_customizer":
            {
                string rid = cmd["role"]?.GetValue<string>() ?? "lead";
                _ = win.Dispatcher.BeginInvoke(new Action(() => win.OpenAvatarCustomizer(rid)), System.Windows.Threading.DispatcherPriority.Background);
                break;
            }
            case "show_ripple":
            {
                int rx = cmd["x"]?.GetValue<int>() ?? 660;
                int ry = cmd["y"]?.GetValue<int>() ?? 410;
                string lbl = cmd["action"]?.GetValue<string>() ?? "点击";
                ComputerUseMarkerOverlay.ShowClickRipple(rx, ry, lbl);
                break;
            }
            case "record_start":
            {
                StopDemoRecorder();
                string outPath = cmd["path"]?.GetValue<string>() ?? "";
                _recW = Math.Max(320, cmd["width"]?.GetValue<int>() ?? 1320);
                _recH = Math.Max(240, cmd["height"]?.GetValue<int>() ?? 820);
                _recW -= _recW % 2;
                _recH -= _recH % 2;
                int fps = Math.Clamp(cmd["fps"]?.GetValue<int>() ?? 30, 15, 60);
                _recFps = fps;
                _recWritten = 0;
                Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
                var psi = new System.Diagnostics.ProcessStartInfo
                {
                    FileName = "ffmpeg",
                    Arguments = $"-y -loglevel error -f rawvideo -pix_fmt bgra -s {_recW}x{_recH} -r {fps} -i - -r 60 -c:v libx264 -preset veryfast -crf 15 -pix_fmt yuv420p \"{outPath}\"",
                    UseShellExecute = false,
                    RedirectStandardInput = true,
                    CreateNoWindow = true,
                };
                _recFfmpeg = System.Diagnostics.Process.Start(psi);
                _recBuf = new byte[_recW * _recH * 4];
                _recSw = System.Diagnostics.Stopwatch.StartNew();
                _recTimer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Render)
                {
                    Interval = TimeSpan.FromMilliseconds(1000.0 / fps),
                };
                _recTimer.Tick += (_, _) => CaptureCompositeFrame(win);
                _recTimer.Start();
                CaptureCompositeFrame(win);
                break;
            }
            case "record_stop":
            {
                StopDemoRecorder();
                break;
            }
            case "modal_open":
            {
                if (_demoModal != null) { try { _demoModal.Close(); } catch { } _demoModal = null; }
                string kind = cmd["kind"]?.GetValue<string>() ?? "";
                string tab = cmd["tab"]?.GetValue<string>() ?? "";
                var settings = await win.Engine.GetAsync("/api/settings");
                var rolesArr = settings["roles"]?.AsArray() ?? new JsonArray();
                var presetsArr = settings["api_presets"]?.AsArray() ?? new JsonArray();
                if (kind == "batch")
                {
                    _demoModal = win.CreateBatchDialogForTest();
                }
                else if (kind == "palette")
                {
                    _demoModal = await win.CreatePaletteDialogForTestAsync();
                }
                else if (kind == "safety")
                {
                    _demoModal = new SafetyAndDiffDialog(win.Engine, initialTab: string.IsNullOrEmpty(tab) ? "diff" : tab);
                }
                else if (kind == "browser")
                {
                    _demoModal = new BrowserAgentDialog(win.Engine);
                }
                else if (kind == "automations")
                {
                    _demoModal = new AutomationCenterDialog(win.Engine, rolesArr);
                }
                else if (kind == "extensions")
                {
                    _demoModal = new AgentExtensionsDialog(win.Engine, null, initialTab: string.IsNullOrEmpty(tab) ? "knowledge" : tab);
                }
                else if (kind == "session_import")
                {
                    _demoModal = new SessionImportDialog(win.Engine, rolesArr);
                }
                else if (kind == "onboarding")
                {
                    int stepIdx = int.TryParse(tab, out int si) ? si : 0;
                    _demoModal = new OnboardingWizardDialog(win.Engine, presetsArr, win.Engine.DataDir, initialStep: stepIdx);
                }
                else if (kind == "settings")
                {
                    var cb = new UnifiedSettingsDialog.Callbacks
                    {
                        OpenSubscriptionApiEditor = () => { },
                        OpenQuickCreateBot = () => { },
                        OpenEditBot = _ => { },
                        OpenSubagentPool = () => { },
                        OpenRelayAndTablet = () => { },
                        OpenCloudPcConfig = () => { },
                        OpenCloudPcPane = () => { },
                        OpenExtensions = () => { },
                        OpenPluginImporter = () => { },
                        OpenSessionImporter = () => { },
                        OpenAutomations = () => { },
                        OpenSafetyCenter = () => { },
                        OpenWorkspacePicker = () => { },
                        OpenRolesJson = () => { },
                        GetMinimizeToTray = () => true, SetMinimizeToTray = _ => { },
                        GetGlobalHotkey = () => true, SetGlobalHotkey = _ => { },
                        GetHotkeyLabel = () => "Alt+Space",
                        GetAutoStart = () => false, SetAutoStart = _ => true,
                        GetShowSidebarDesc = () => false, SetShowSidebarDesc = _ => { },
                        GetShowFollowupChips = () => true, SetShowFollowupChips = _ => { },
                        GetWebSearchEnabled = () => false, SetWebSearchEnabled = _ => { },
                        GetComputerUseEnabled = () => false, SetComputerUseEnabled = _ => { },
                    };
                    _demoModal = new UnifiedSettingsDialog(rolesArr, presetsArr, settings["workspace"]?.GetValue<string>() ?? "", cb, string.IsNullOrEmpty(tab) ? "subscriptions" : tab, win.Engine);
                }
                if (_demoModal != null)
                {
                    _demoModal.Owner = win;
                    _demoModal.WindowStartupLocation = WindowStartupLocation.CenterOwner;
                    _demoModal.Show();
                    _demoModal.UpdateLayout();
                }
                break;
            }
            case "modal_click":
            {
                string needle = cmd["text"]?.GetValue<string>() ?? "";
                DependencyObject rootObj = (DependencyObject?)_demoModal ?? win;
                bool clicked = ClickVisualByText(rootObj, needle);
                return new JsonObject { ["ok"] = true, ["clicked"] = clicked };
            }
            case "modal_type":
            {
                string text = cmd["text"]?.GetValue<string>() ?? "";
                DependencyObject rootObj = (DependencyObject?)_demoModal ?? win;
                var tb = FindFirstTextBox(rootObj);
                if (tb != null) { tb.Text = text; tb.CaretIndex = text.Length; }
                break;
            }
            case "modal_close":
            {
                if (_demoModal != null) { try { _demoModal.Close(); } catch { } _demoModal = null; }
                break;
            }
            case "close":
                StopDemoRecorder();
                win.ForceRealExit();
                return new JsonObject { ["ok"] = true };
        }

        Window target = win.ShellMode == "pet" ? win.Pet : (win.VoiceWindow?.IsVisible == true ? win.VoiceWindow : win);
        return new JsonObject
        {
            ["ok"] = true,
            ["shell_mode"] = win.ShellMode,
            ["view"] = win.CurrentView,
            ["draft"] = win.GetDraftTextForTest(),
            ["attachment_count"] = win.PendingAttachmentCountForTest,
            ["pet_mood"] = win.Pet.CurrentMood,
            ["pet_status"] = win.Pet.CurrentStatusText,
            ["voice_active"] = win.VoiceEngine.IsCallActive,
            ["voice_muted"] = win.VoiceEngine.IsMuted,
            ["voice_transport_ready"] = win.VoiceEngine.IsTransportReady,
            ["voice_phase"] = win.VoiceEngine.CurrentPhase,
            ["voice_status"] = win.VoiceEngine.StatusMessage,
            ["engine_port"] = win.Engine.Port,
            ["engine_token"] = win.Engine.Token,
            ["sidebar_renders"] = win.SidebarRendersForTest,
            ["drawn_turns"] = win.RenderedTurnCountForTest,
            ["loaded_turns"] = win.LoadedTurnCountForTest,
            ["inbox_ready"] = win.IsInboxReadyForTest,
            ["directory_slider_x"] = win.DirectorySliderX,
            ["motion_enabled"] = SystemParameters.ClientAreaAnimation,
            ["full_rebuilds"] = win.FullMessageRebuildCountForTest,
            ["inplace_updates"] = win.InPlaceStreamUpdateCountForTest,
            ["typewriter_ticks"] = win.TypewriterTickAdvanceCountForTest,
            ["typewriter_running"] = win.IsTypewriterRunningForTest,
            ["active_stream_text"] = win.ActiveStreamDisplayedTextForTest,
            ["hwnd"] = win.GetActiveHwnd().ToInt64(),
            ["bounds"] = new JsonObject
            {
                ["left"] = target.Left,
                ["top"] = target.Top,
                ["width"] = target.ActualWidth > 0 ? target.ActualWidth : target.Width,
                ["height"] = target.ActualHeight > 0 ? target.ActualHeight : target.Height,
                ["topmost"] = target.Topmost,
            }
        };
    }

    private static void CaptureCompositeFrame(MainWindow win)
    {
        if (_recBusy || _recFfmpeg == null || _recFfmpeg.HasExited || _recBuf == null) return;
        _recBusy = true;
        try
        {
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawRectangle(new SolidColorBrush(UiTheme.WarmPaper.Color), null, new Rect(0, 0, _recW, _recH));
                Window baseWin = win.ShellMode == "pet" ? win.Pet : win;
                if (baseWin.Content is Visual baseVis && baseWin.ActualWidth > 10 && baseWin.ActualHeight > 10)
                {
                    double bw = baseWin.ActualWidth;
                    double bh = baseWin.ActualHeight;
                    double scale = win.ShellMode == "main" ? 1.0 : (win.ShellMode == "pet" ? 2.4 : 1.05);
                    double dw = win.ShellMode == "main" ? _recW : Math.Min(_recW - 40, bw * scale);
                    double dh = win.ShellMode == "main" ? _recH : Math.Min(_recH - 40, bh * scale);
                    double bx = win.ShellMode == "main" ? 0 : Math.Max(0, (_recW - dw) / 2.0);
                    double by = win.ShellMode == "main" ? 0 : Math.Max(0, (_recH - dh) / 2.0);
                    dc.DrawRectangle(new VisualBrush(baseVis) { Stretch = Stretch.Uniform }, null, new Rect(bx, by, dw, dh));
                }
                if (_demoModal != null && _demoModal.IsVisible && _demoModal.Content is Visual modVis && _demoModal.ActualWidth > 10 && _demoModal.ActualHeight > 10)
                {
                    dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(140, 4, 6, 12)), null, new Rect(0, 0, _recW, _recH));
                    double mw = _demoModal.ActualWidth;
                    double mh = _demoModal.ActualHeight;
                    double scale = Math.Min(1.0, Math.Min((_recW - 40.0) / mw, (_recH - 40.0) / mh));
                    double dw = mw * scale;
                    double dh = mh * scale;
                    double mx = (_recW - dw) / 2.0;
                    double my = (_recH - dh) / 2.0;
                    dc.DrawRectangle(new VisualBrush(modVis) { Stretch = Stretch.Uniform }, null, new Rect(mx, my, dw, dh));
                }
            }
            var rtb = new RenderTargetBitmap(_recW, _recH, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            rtb.CopyPixels(_recBuf, _recW * 4, 0);
            long target = _recSw != null ? Math.Max(_recWritten + 1, (long)(_recSw.Elapsed.TotalSeconds * _recFps)) : _recWritten + 1;
            long count = Math.Clamp(target - _recWritten, 1, 15);
            for (long i = 0; i < count; i++)
            {
                _recFfmpeg.StandardInput.BaseStream.Write(_recBuf, 0, _recBuf.Length);
                _recWritten++;
            }
        }
        catch { }
        finally { _recBusy = false; }
    }

    private static void StopDemoRecorder()
    {
        if (_recTimer != null) { _recTimer.Stop(); _recTimer = null; }
        if (_recFfmpeg != null)
        {
            try
            {
                _recFfmpeg.StandardInput.BaseStream.Flush();
                _recFfmpeg.StandardInput.Close();
                if (!_recFfmpeg.WaitForExit(10000)) _recFfmpeg.Kill();
            }
            catch { }
            finally { _recFfmpeg.Dispose(); _recFfmpeg = null; }
        }
        _recBuf = null;
    }

    private static string ExtractElementText(DependencyObject obj)
    {
        if (obj is TextBlock tb) return tb.Text ?? "";
        if (obj is ContentControl cc && cc.Content is string s) return s;
        var sb = new StringBuilder();
        int n = VisualTreeHelper.GetChildrenCount(obj);
        for (int i = 0; i < n; i++) sb.Append(ExtractElementText(VisualTreeHelper.GetChild(obj, i)));
        return sb.ToString();
    }

    private static bool ClickVisualByText(DependencyObject root, string needle)
    {
        if (string.IsNullOrWhiteSpace(needle)) return false;
        if (root is ButtonBase btn && btn.IsVisible && btn.IsEnabled)
        {
            if (ExtractElementText(btn).Contains(needle, StringComparison.OrdinalIgnoreCase))
            {
                btn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                return true;
            }
        }
        if (root is Border bd && bd.IsVisible && bd.Cursor == System.Windows.Input.Cursors.Hand)
        {
            if (ExtractElementText(bd).Contains(needle, StringComparison.OrdinalIgnoreCase))
            {
                var args = new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0, System.Windows.Input.MouseButton.Left)
                {
                    RoutedEvent = UIElement.MouseLeftButtonUpEvent,
                    Source = bd,
                };
                bd.RaiseEvent(args);
                return true;
            }
        }
        int n = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < n; i++)
        {
            if (ClickVisualByText(VisualTreeHelper.GetChild(root, i), needle)) return true;
        }
        return false;
    }

    private static TextBox? FindFirstTextBox(DependencyObject root)
    {
        if (root is TextBox tb && tb.IsVisible && !tb.IsReadOnly) return tb;
        int n = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < n; i++)
        {
            var found = FindFirstTextBox(VisualTreeHelper.GetChild(root, i));
            if (found != null) return found;
        }
        return null;
    }

    private static Starry3DCard? FindFirstStarry3DCard(DependencyObject root)
    {
        if (root is Starry3DCard c) return c;
        int n = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < n; i++)
        {
            var found = FindFirstStarry3DCard(VisualTreeHelper.GetChild(root, i));
            if (found != null) return found;
        }
        return null;
    }
}
