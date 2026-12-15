using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using Microsoft.Win32;
using IoPath = System.IO.Path;
using ShapesPath = System.Windows.Shapes.Path;

namespace AgyWorkbench;

/// <summary>
/// 纯原生 Win32 系统托盘常驻 + 全局热键（Alt+Space / Ctrl+Shift+Space 回退）+ 开机自启管理。
/// 零 WinForms 依赖，右键菜单跟随应用主题。
/// </summary>
public sealed class TrayAndHotkeyService : IDisposable
{
    private const int WM_HOTKEY = 0x0312;
    private const int WM_TRAYICON = 0x8000 + 42;
    private const int WM_LBUTTONUP = 0x0202;
    private const int WM_LBUTTONDBLCLK = 0x0203;
    private const int WM_RBUTTONUP = 0x0205;
    private const int WM_CONTEXTMENU = 0x007B;

    private const uint NIM_ADD = 0x00000000;
    private const uint NIM_MODIFY = 0x00000001;
    private const uint NIM_DELETE = 0x00000002;
    private const uint NIF_MESSAGE = 0x00000001;
    private const uint NIF_ICON = 0x00000002;
    private const uint NIF_TIP = 0x00000004;
    private const uint NIF_INFO = 0x00000010;
    private const uint NIIF_INFO = 0x00000001;

    private const uint MOD_ALT = 0x0001;
    private const uint MOD_CONTROL = 0x0002;
    private const uint MOD_SHIFT = 0x0004;
    private const uint MOD_NOREPEAT = 0x4000;
    private const uint VK_SPACE = 0x20;
    private const int HOTKEY_ID = 0x5354; // "ST"

    private const string RunRegPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunRegName = "StarryCompanion";

    private readonly Window _owner;
    private readonly string _prefsPath;
    private readonly bool _disableTrayAndHotkey;
    private HwndSource? _hwndSource;
    private IntPtr _hIcon = IntPtr.Zero;
    private bool _trayAdded;
    private bool _hotkeyRegistered;
    private bool _shownFirstHideBalloon;
    private StarryTrayPopupWindow? _trayPopup;

    public bool MinimizeToTray { get; private set; } = true;
    public bool ShowDescriptions { get; private set; }
    public bool ShowFollowups { get; private set; }

    public void SetDisplayPreferences(bool descriptions, bool followups)
    {
        ShowDescriptions = descriptions;
        ShowFollowups = followups;
        SavePrefs();
    }

    public bool GlobalHotkeyEnabled { get; private set; } = true;
    public string ActiveHotkeyLabel { get; private set; } = "";
    public bool AllowRealClose { get; set; }

    public event Action? OpenMainRequested;
    public event Action? ToggleQuickWakeRequested;
    public event Action? OpenVoiceRequested;
    public event Action<string>? OpenModeRequested;
    public event Action? ExitRequested;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATAW
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szInfo;
        public uint uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIconW(uint dwMessage, ref NOTIFYICONDATAW lpData);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr ExtractAssociatedIconW(IntPtr hInst, System.Text.StringBuilder lpIconPath, ref ushort lpiIcon);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("user32.dll")]
    private static extern IntPtr LoadIconW(IntPtr hInstance, IntPtr lpIconName);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    public TrayAndHotkeyService(Window owner, string dataDir, bool disableForAutomatedTest = false)
    {
        _owner = owner;
        _prefsPath = IoPath.Combine(dataDir, "desktop_prefs.json");
        _disableTrayAndHotkey = disableForAutomatedTest;
        LoadPrefs();
    }

    public void Attach()
    {
        if (_disableTrayAndHotkey) return;
        var handle = new WindowInteropHelper(_owner).Handle;
        if (handle == IntPtr.Zero) return;
        _hwndSource = HwndSource.FromHwnd(handle);
        _hwndSource?.AddHook(WndProc);

        InstallTrayIcon(handle);
        RefreshGlobalHotkey();
    }

    public bool IsAutoStartEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunRegPath, writable: false);
            var val = key?.GetValue(RunRegName) as string;
            return !string.IsNullOrWhiteSpace(val);
        }
        catch
        {
            return false;
        }
    }

    public bool SetAutoStart(bool enable)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunRegPath);
            if (key == null) return false;
            if (enable)
            {
                string exe = Environment.ProcessPath ?? "";
                if (string.IsNullOrWhiteSpace(exe)) return false;
                key.SetValue(RunRegName, $"\"{exe}\"");
            }
            else
            {
                key.DeleteValue(RunRegName, throwOnMissingValue: false);
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    public void SetMinimizeToTray(bool enabled)
    {
        MinimizeToTray = enabled;
        SavePrefs();
    }

    public void SetGlobalHotkeyEnabled(bool enabled)
    {
        GlobalHotkeyEnabled = enabled;
        SavePrefs();
        RefreshGlobalHotkey();
    }

    public void ShowFirstHideBalloonIfNeeded()
    {
        if (!_trayAdded || _shownFirstHideBalloon || _hwndSource == null) return;
        _shownFirstHideBalloon = true;
        string hint = string.IsNullOrEmpty(ActiveHotkeyLabel) ? "点击托盘图标可重新打开窗口。" : $"点击托盘图标或按 {ActiveHotkeyLabel} 可重新打开窗口。";
        var nid = CreateBaseData(_hwndSource.Handle);
        nid.uFlags = NIF_INFO;
        nid.szInfoTitle = "星穹小伴已最小化到托盘";
        nid.szInfo = hint;
        nid.dwInfoFlags = NIIF_INFO;
        Shell_NotifyIconW(NIM_MODIFY, ref nid);
    }

    private void InstallTrayIcon(IntPtr handle)
    {
        if (_trayAdded) return;
        try
        {
            string exePath = Environment.ProcessPath ?? "";
            if (!string.IsNullOrEmpty(exePath) && File.Exists(exePath))
            {
                var sb = new System.Text.StringBuilder(exePath, 512);
                ushort idx = 0;
                _hIcon = ExtractAssociatedIconW(IntPtr.Zero, sb, ref idx);
            }
            if (_hIcon == IntPtr.Zero)
            {
                _hIcon = LoadIconW(IntPtr.Zero, new IntPtr(32512)); // IDI_APPLICATION
            }
            var nid = CreateBaseData(handle);
            nid.uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP;
            nid.uCallbackMessage = WM_TRAYICON;
            nid.hIcon = _hIcon;
            nid.szTip = "StarBot · 星穹小伴";
            _trayAdded = Shell_NotifyIconW(NIM_ADD, ref nid);
        }
        catch { }
    }

    private void RefreshGlobalHotkey()
    {
        if (_hwndSource == null) return;
        var handle = _hwndSource.Handle;
        if (_hotkeyRegistered)
        {
            UnregisterHotKey(handle, HOTKEY_ID);
            _hotkeyRegistered = false;
            ActiveHotkeyLabel = "";
        }
        if (!GlobalHotkeyEnabled || _disableTrayAndHotkey)
        {
            UpdateTrayTooltip();
            return;
        }
        if (RegisterHotKey(handle, HOTKEY_ID, MOD_ALT | MOD_NOREPEAT, VK_SPACE))
        {
            _hotkeyRegistered = true;
            ActiveHotkeyLabel = "Alt+Space";
        }
        else if (RegisterHotKey(handle, HOTKEY_ID, MOD_CONTROL | MOD_SHIFT | MOD_NOREPEAT, VK_SPACE))
        {
            _hotkeyRegistered = true;
            ActiveHotkeyLabel = "Ctrl+Shift+Space";
        }
        UpdateTrayTooltip();
    }

    private void UpdateTrayTooltip()
    {
        if (!_trayAdded || _hwndSource == null) return;
        var nid = CreateBaseData(_hwndSource.Handle);
        nid.uFlags = NIF_TIP;
        nid.szTip = string.IsNullOrEmpty(ActiveHotkeyLabel)
            ? "星穹小伴"
            : $"星穹小伴  ({ActiveHotkeyLabel})";
        Shell_NotifyIconW(NIM_MODIFY, ref nid);
    }

    private static NOTIFYICONDATAW CreateBaseData(IntPtr handle) => new()
    {
        cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATAW>(),
        hWnd = handle,
        uID = 1,
        szTip = "",
        szInfo = "",
        szInfoTitle = "",
    };

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_HOTKEY && wParam.ToInt32() == HOTKEY_ID)
        {
            handled = true;
            ToggleQuickWakeRequested?.Invoke();
            return IntPtr.Zero;
        }
        if (msg == WM_TRAYICON)
        {
            int evt = lParam.ToInt32() & 0xFFFF;
            if (evt == WM_LBUTTONUP || evt == WM_LBUTTONDBLCLK)
            {
                OpenMainRequested?.Invoke();
            }
            else if (evt == WM_RBUTTONUP || evt == WM_CONTEXTMENU)
            {
                ShowTrayMenu(hwnd);
            }
            handled = true;
        }
        return IntPtr.Zero;
    }

    public StarryTrayPopupWindow CreatePopupForPreview(string? hotkeyOverride = null)
    {
        return new StarryTrayPopupWindow(
            hotkeyLabel: hotkeyOverride ?? ActiveHotkeyLabel,
            isCompact: _owner is MainWindow { ShellMode: "compact" },
            minimizeToTray: MinimizeToTray,
            autoStart: IsAutoStartEnabled(),
            onOpenMain: () => OpenModeRequested?.Invoke("main"),
            onCompact: () => OpenModeRequested?.Invoke("compact"),
            onVoice: () => OpenVoiceRequested?.Invoke(),
            onPet: () => OpenModeRequested?.Invoke("pet"),
            onToggleMinimizeToTray: val => SetMinimizeToTray(val),
            onToggleAutoStart: val => SetAutoStart(val),
            onExit: () =>
            {
                AllowRealClose = true;
                ExitRequested?.Invoke();
            });
    }

    private void ShowTrayMenu(IntPtr hwnd)
    {
        try
        {
            _trayPopup?.Close();
            _trayPopup = null;
        }
        catch { }

        var popup = CreatePopupForPreview();
        _trayPopup = popup;
        popup.Closed += (_, _) =>
        {
            if (ReferenceEquals(_trayPopup, popup)) _trayPopup = null;
        };

        GetCursorPos(out var pt);
        popup.ShowAtScreenPoint(pt.X, pt.Y);
        SetForegroundWindow(new WindowInteropHelper(popup).Handle);
        popup.Activate();
    }

    private void LoadPrefs()
    {
        try
        {
            if (!File.Exists(_prefsPath)) return;
            var obj = JsonNode.Parse(File.ReadAllText(_prefsPath))?.AsObject();
            if (obj == null) return;
            if (obj["minimize_to_tray"] != null) MinimizeToTray = obj["minimize_to_tray"]!.GetValue<bool>();
            ShowDescriptions = obj["sidebar_descriptions"]?.GetValue<bool>() ?? false;
            ShowFollowups = obj["followup_chips"]?.GetValue<bool>() ?? false;
            if (obj["global_hotkey_enabled"] != null) GlobalHotkeyEnabled = obj["global_hotkey_enabled"]!.GetValue<bool>();
        }
        catch { }
    }

    private void SavePrefs()
    {
        try
        {
            Directory.CreateDirectory(IoPath.GetDirectoryName(_prefsPath)!);
            var obj = new JsonObject
            {
                ["sidebar_descriptions"] = ShowDescriptions,
                ["followup_chips"] = ShowFollowups,
                ["minimize_to_tray"] = MinimizeToTray,
                ["global_hotkey_enabled"] = GlobalHotkeyEnabled,
            };
            File.WriteAllText(_prefsPath, obj.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }

    public void Dispose()
    {
        if (_trayPopup != null)
        {
            try { _trayPopup.Close(); } catch { }
            _trayPopup = null;
        }
        if (_hwndSource != null)
        {
            var handle = _hwndSource.Handle;
            if (_hotkeyRegistered)
            {
                try { UnregisterHotKey(handle, HOTKEY_ID); } catch { }
                _hotkeyRegistered = false;
            }
            if (_trayAdded)
            {
                var nid = CreateBaseData(handle);
                try { Shell_NotifyIconW(NIM_DELETE, ref nid); } catch { }
                _trayAdded = false;
            }
            _hwndSource.RemoveHook(WndProc);
            _hwndSource = null;
        }
        if (_hIcon != IntPtr.Zero)
        {
            try { DestroyIcon(_hIcon); } catch { }
            _hIcon = IntPtr.Zero;
        }
    }
}

/// <summary>Keyboard and pointer access to the same seven tray commands.</summary>
public sealed class StarryTrayPopupWindow : Window
{
    private readonly StackPanel _rows = new();
    private readonly List<ButtonBase> _commands = new();
    private bool _closing;

    public StarryTrayPopupWindow(
        string hotkeyLabel, bool isCompact, bool minimizeToTray, bool autoStart,
        Action onOpenMain, Action onCompact, Action onVoice, Action onPet,
        Action<bool> onToggleMinimizeToTray, Func<bool, bool> onToggleAutoStart, Action onExit)
    {
        Title = "星穹小伴";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        ShowInTaskbar = false;
        Topmost = true;
        FontFamily = UiTheme.BodyFont;
        UseLayoutRounding = true;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);

        AddAction("打开主窗口", "panel", onOpenMain, isCompact ? "" : hotkeyLabel);
        AddAction("小窗模式", "compact", onCompact, isCompact ? hotkeyLabel : "");
        AddAction("语音通话", "phone", onVoice);
        AddAction("悬浮小伴", "planet", onPet);
        Divider();
        AddOption("关闭时最小化到托盘", minimizeToTray, value =>
        {
            onToggleMinimizeToTray(value);
            return true;
        });
        AddOption("开机自启", autoStart, onToggleAutoStart);
        Divider();
        AddAction("退出星穹小伴", "power", onExit);

        KeyboardNavigation.SetTabNavigation(_rows, KeyboardNavigationMode.Cycle);
        var shell = new Grid { MinWidth = 226, Margin = new Thickness(8) };
        shell.Children.Add(new Border
        {
            Background = UiTheme.PopupBg,
            BorderBrush = UiTheme.PopupBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(9),
            Effect = new DropShadowEffect
            {
                BlurRadius = 10, ShadowDepth = 2, Direction = 270,
                Opacity = UiTheme.IsLightTheme ? .12 : .25,
            },
        });
        shell.Children.Add(new ScrollViewer
        {
            Content = _rows, Margin = new Thickness(5), MaxHeight = Math.Max(64, SystemParameters.WorkArea.Height - 28),
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Focusable = false,
        });
        Content = shell;

        Deactivated += (_, _) => Dismiss();
        Closing += (_, _) => _closing = true;
        PreviewKeyDown += Navigate;
        Loaded += (_, _) => UiMotion.SlideFadeIn(shell, fromY: 2, durationMs: 105);
    }

    private static FrameworkElement RowIcon(string name)
    {
        string? data = name switch
        {
            "compact" => "M1.5 10.5 V3.5 Q1.5 2 3 2 H13 Q14.5 2 14.5 3.5 V5 M6 7 H14.5 V14 H6 Z",
            "power" => "M8 1.5 V7.5 M4.5 3.8 A5.9 5.9 0 1 0 11.5 3.8",
            _ => null
        };
        if (data == null) return UiTheme.CreateVectorIcon(name, UiTheme.InkSecondary, 14);
        return new ShapesPath
        {
            Data = Geometry.Parse(data), Width = 16, Height = 16,
            Stroke = UiTheme.InkSecondary, StrokeThickness = 1.35,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
        };
    }

    private void AddRow(ButtonBase control, string title, FrameworkElement icon, string shortcut = "", TextBlock? feedback = null)
    {
        var row = new DockPanel { Margin = new Thickness(10, 0, 10, 0) };
        row.Children.Add(new Grid { Width = 16, Margin = new Thickness(0, 0, 11, 0), Children = { icon } });
        if (!string.IsNullOrWhiteSpace(shortcut))
        {
            var hint = new TextBlock
            {
                Text = shortcut, Foreground = UiTheme.InkSecondary, FontSize = 12,
                Margin = new Thickness(18, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
            };
            DockPanel.SetDock(hint, Dock.Right);
            row.Children.Add(hint);
            AutomationProperties.SetAcceleratorKey(control, shortcut);
        }
        if (feedback != null)
        {
            DockPanel.SetDock(feedback, Dock.Right);
            row.Children.Add(feedback);
        }
        row.Children.Add(new TextBlock
        {
            Text = title, VerticalAlignment = VerticalAlignment.Center, FontSize = 13,
            Foreground = UiTheme.InkPrimary,
        });
        control.Content = row;
        control.MinHeight = 35;
        control.Cursor = Cursors.Hand;
        control.FocusVisualStyle = null;
        control.Template = RowTemplate;
        AutomationProperties.SetName(control, title);
        _rows.Children.Add(control);
        _commands.Add(control);
    }

    // Override both the button and checkbox chrome, retaining native activation and accessibility.
    private static readonly ControlTemplate RowTemplate = MakeTemplate();

    private static ControlTemplate MakeTemplate()
    {
        var surface = new FrameworkElementFactory(typeof(Border), "surface");
        surface.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        surface.SetValue(Border.CornerRadiusProperty, new CornerRadius(5));
        surface.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        surface.AppendChild(new FrameworkElementFactory(typeof(ContentPresenter)));
        var template = new ControlTemplate(typeof(ButtonBase)) { VisualTree = surface };
        foreach (var flag in new[] { IsMouseOverProperty, IsKeyboardFocusedProperty, ButtonBase.IsPressedProperty })
        {
            var trigger = new Trigger { Property = flag, Value = true };
            trigger.Setters.Add(new Setter(Border.BackgroundProperty,
                UiTheme.Dyn(flag == ButtonBase.IsPressedProperty ? "UiTheme.LineStrong" : "UiTheme.CardHover"), "surface"));
            if (flag == IsKeyboardFocusedProperty)
                trigger.Setters.Add(new Setter(Border.BorderBrushProperty, UiTheme.Dyn("UiTheme.InkMuted"), "surface"));
            template.Triggers.Add(trigger);
        }
        return template;
    }

    private void AddAction(string title, string icon, Action run, string shortcut = "")
    {
        var button = new Button();
        button.Click += (_, _) =>
        {
            if (_closing) return;
            Dismiss();
            Dispatcher.BeginInvoke(run);
        };
        AddRow(button, title, RowIcon(icon), shortcut);
    }

    private void AddOption(string title, bool initial, Func<bool, bool> save)
    {
        var toggle = new CheckBox { IsChecked = initial };
        var tick = UiTheme.CreateVectorIcon("check", UiTheme.InkPrimary, 9);
        var box = new Border
        {
            Width = 14, Height = 14, CornerRadius = new CornerRadius(3),
            BorderThickness = new Thickness(1), Child = tick,
        };
        var feedback = new TextBlock
        {
            Text = "未保存", FontSize = 12, Foreground = UiTheme.DangerText,
            VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed,
        };
        void Sync()
        {
            bool enabled = toggle.IsChecked == true;
            tick.Visibility = enabled ? Visibility.Visible : Visibility.Hidden;
            box.BorderBrush = enabled ? UiTheme.InkSecondary : UiTheme.InkMuted;
            box.Background = enabled ? UiTheme.CardHover : Brushes.Transparent;
        }
        bool restoring = false;
        void Changed(object sender, RoutedEventArgs e)
        {
            if (restoring) return;
            bool value = toggle.IsChecked == true;
            bool saved = save(value);
            if (!saved)
            {
                restoring = true;
                toggle.IsChecked = !value;
                restoring = false;
            }
            Sync();
            feedback.Visibility = saved ? Visibility.Collapsed : Visibility.Visible;
            AutomationProperties.SetItemStatus(toggle, saved ? "" : "设置未保存，已恢复原值");
            if (!saved) UiMotion.SlideFadeIn(feedback, fromY: 1, durationMs: 115);
            else if (value) UiMotion.SlideFadeIn(tick, fromY: 1, durationMs: 100);
        }
        toggle.Checked += Changed;
        toggle.Unchecked += Changed;
        Sync();
        AddRow(toggle, title, box, feedback: feedback);
    }

    private void Divider() => _rows.Children.Add(new Border
    {
        Height = 1, Background = UiTheme.PopupBorder, Margin = new Thickness(9, 4, 9, 4),
    });

    private void Navigate(object sender, KeyEventArgs e)
    {
        int index = _commands.FindIndex(c => c.IsKeyboardFocused);
        int last = _commands.Count - 1;
        switch (e.Key)
        {
            case Key.Escape: Dismiss(); break;
            case Key.Up: _commands[index <= 0 ? last : index - 1].Focus(); break;
            case Key.Down: _commands[index >= last ? 0 : index + 1].Focus(); break;
            case Key.Home: _commands[0].Focus(); break;
            case Key.End: _commands[last].Focus(); break;
            case Key.Enter when index >= 0 && _commands[index] is CheckBox toggle:
                toggle.IsChecked = toggle.IsChecked != true;
                break;
            default: return;
        }
        e.Handled = true;
    }

    private void Dismiss()
    {
        if (_closing) return;
        _closing = true;
        Close();
    }

    public void ShowAtScreenPoint(int physicalX, int physicalY)
    {
        Opacity = 0;
        Left = Top = -10000;
        Show();
        UpdateLayout();
        var dpi = VisualTreeHelper.GetDpi(this);
        double x = physicalX / dpi.DpiScaleX, y = physicalY / dpi.DpiScaleY;
        Rect work = SystemParameters.WorkArea;
        double top = y - ActualHeight + 4;
        if (top < work.Top + 4) top = y + 6;
        Left = Math.Clamp(x - ActualWidth + 24, work.Left, Math.Max(work.Left, work.Right - ActualWidth));
        Top = Math.Clamp(top, work.Top, Math.Max(work.Top, work.Bottom - ActualHeight));
        Opacity = 1;
    }
}
