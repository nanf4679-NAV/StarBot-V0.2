using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using Microsoft.Win32;
using IoPath = System.IO.Path;
using ShapesPath = System.Windows.Shapes.Path;

namespace AgyWorkbench;

/// <summary>
/// 纯原生 Win32 系统托盘常驻 + 全局热键（Alt+Space / Ctrl+Shift+Space 回退）+ 开机自启管理。
/// 零 WinForms 依赖，右键菜单使用星穹暗色 WPF 样式。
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
    public bool GlobalHotkeyEnabled { get; private set; } = true;
    public string ActiveHotkeyLabel { get; private set; } = "";
    public bool AllowRealClose { get; set; }

    public event Action? OpenMainRequested;
    public event Action? ToggleQuickWakeRequested;
    public event Action? OpenVoiceRequested;
    public event Action? OpenPetRequested;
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
        string hk = string.IsNullOrEmpty(ActiveHotkeyLabel) ? "点右下角图标" : $"按 {ActiveHotkeyLabel} 或点托盘图标";
        var nid = CreateBaseData(_hwndSource.Handle);
        nid.uFlags = NIF_INFO;
        nid.szInfoTitle = "StarBot · 星穹小伴正在后台守护";
        nid.szInfo = $"已收进右下角系统托盘，{hk}就能随时叫出小伴！";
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
            ? "StarBot · 星穹小伴 · 左键打开，右键菜单"
            : $"StarBot · 按 {ActiveHotkeyLabel} 随时唤起";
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
                ShowDarkTrayMenu(hwnd);
            }
            handled = true;
        }
        return IntPtr.Zero;
    }

    public StarryTrayPopupWindow CreatePopupForPreview(string? hotkeyOverride = null)
    {
        return new StarryTrayPopupWindow(
            hotkeyLabel: hotkeyOverride ?? ActiveHotkeyLabel,
            minimizeToTray: MinimizeToTray,
            autoStart: IsAutoStartEnabled(),
            onOpenMain: () => OpenMainRequested?.Invoke(),
            onQuickWake: () => ToggleQuickWakeRequested?.Invoke(),
            onVoice: () => OpenVoiceRequested?.Invoke(),
            onPet: () => OpenPetRequested?.Invoke(),
            onToggleMinimizeToTray: val => SetMinimizeToTray(val),
            onToggleAutoStart: val => SetAutoStart(val),
            onExit: () =>
            {
                AllowRealClose = true;
                ExitRequested?.Invoke();
            });
    }

    private void ShowDarkTrayMenu(IntPtr hwnd)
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

/// <summary>
/// 旗舰级原生 WPF 星穹空间玻璃托盘菜单弹窗（取代 Windows 默认白边右键菜单）。
/// 支持高分屏精确锚定任务栏上方、矢量图标徽章、交互式星云拨动开关与丝滑入场动效。
/// </summary>
public sealed class StarryTrayPopupWindow : Window
{
    private readonly Border _card;
    private bool _closing;

    public StarryTrayPopupWindow(
        string hotkeyLabel,
        bool minimizeToTray,
        bool autoStart,
        Action onOpenMain,
        Action onQuickWake,
        Action onVoice,
        Action onPet,
        Action<bool> onToggleMinimizeToTray,
        Func<bool, bool> onToggleAutoStart,
        Action onExit)
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        ShowInTaskbar = false;
        Topmost = true;
        ShowActivated = true;
        FontFamily = UiTheme.BodyFont;

        // Obsidian Precision 曜石哑光碳黑浮层（与主窗口顶部菜单栏 100% 统一质感，去除旧版蓝紫霓虹底色）
        var cardBg = UiTheme.BrushHex("#F70D0F14");
        var rimBrush = UiTheme.BrushHex("#242834");

        _card = new Border
        {
            Width = 288,
            Margin = new Thickness(14),
            Background = cardBg,
            BorderBrush = rimBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(8, 9, 8, 8),
            RenderTransformOrigin = new Point(0.5, 0.92),
            RenderTransform = new TransformGroup
            {
                Children =
                {
                    new ScaleTransform(1, 1),
                    new TranslateTransform(0, 0),
                },
            },
            Effect = new DropShadowEffect
            {
                BlurRadius = 26,
                ShadowDepth = 8,
                Direction = 270,
                Opacity = 0.68,
                Color = Color.FromRgb(0, 0, 0),
            },
        };

        var root = new StackPanel();

        // 1. 顶部极简曜石品牌状态栏（无嵌套发光框，干净克制）
        var header = new Border
        {
            Background = UiTheme.BrushHex("#12151D"),
            BorderBrush = UiTheme.BrushHex("#1E222E"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(10, 8, 10, 8),
            Margin = new Thickness(1, 0, 1, 6),
        };
        var headerDock = new DockPanel();

        var crest = new Border
        {
            Width = 28,
            Height = 28,
            CornerRadius = new CornerRadius(8),
            Background = UiTheme.MakeLinear("#1F2330", "#13161E", 135),
            BorderBrush = UiTheme.BrushHex("#2E3446"),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 9, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = MakeVectorIcon("M8,1 L9.8,6.2 L15,8 L9.8,9.8 L8,15 L6.2,9.8 L1,8 L6.2,6.2 Z", UiTheme.InkPrimary, filled: true, size: 13),
        };
        DockPanel.SetDock(crest, Dock.Left);
        headerDock.Children.Add(crest);

        var statusPill = new Border
        {
            Background = UiTheme.BrushHex("#10221C"),
            BorderBrush = UiTheme.BrushHex("#1E5242"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(7, 2.5, 7, 2.5),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var statusRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        statusRow.Children.Add(new Ellipse
        {
            Width = 6,
            Height = 6,
            Fill = UiTheme.Emerald,
            Margin = new Thickness(0, 0, 5, 0),
            VerticalAlignment = VerticalAlignment.Center,
        });
        statusRow.Children.Add(new TextBlock
        {
            Text = "运行中",
            FontSize = 10.6,
            FontWeight = FontWeights.SemiBold,
            Foreground = UiTheme.BrushHex("#6EE7B7"),
            VerticalAlignment = VerticalAlignment.Center,
        });
        statusPill.Child = statusRow;
        DockPanel.SetDock(statusPill, Dock.Right);
        headerDock.Children.Add(statusPill);

        var brandStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        brandStack.Children.Add(new TextBlock
        {
            Text = "StarBot",
            FontSize = 13.4,
            FontWeight = FontWeights.SemiBold,
            Foreground = UiTheme.InkPrimary,
        });
        brandStack.Children.Add(new TextBlock
        {
            Text = "星穹小伴 · 后台守护",
            FontSize = 10.6,
            Foreground = UiTheme.InkMuted,
            Margin = new Thickness(0, 1, 0, 0),
        });
        headerDock.Children.Add(brandStack);
        header.Child = headerDock;
        root.Children.Add(header);

        var neutralTile = UiTheme.BrushHex("#151821");
        var neutralIcon = UiTheme.BrushHex("#A6B0C3");

        // 2. 四项高频快捷操作（统一单色精密图标风格）
        root.Children.Add(CreateActionRow(
            title: "打开主工作台",
            iconGeo: "M2,3.5 A1.5,1.5 0 0 1 3.5,2 L12.5,2 A1.5,1.5 0 0 1 14,3.5 L14,12.5 A1.5,1.5 0 0 1 12.5,14 L3.5,14 A1.5,1.5 0 0 1 2,12.5 Z M2,5.6 L14,5.6",
            iconFilled: false,
            iconTileBg: neutralTile,
            iconBrush: neutralIcon,
            titleBrush: UiTheme.InkPrimary,
            badgeText: "",
            isKeycap: false,
            isDanger: false,
            onClick: () => RunAndClose(onOpenMain)));

        root.Children.Add(CreateActionRow(
            title: "快速唤起小窗",
            iconGeo: "M9.2,1 L3,9 L7.7,9 L6.6,15 L13,7 L8.3,7 Z",
            iconFilled: true,
            iconTileBg: neutralTile,
            iconBrush: UiTheme.InkPrimary,
            titleBrush: UiTheme.InkPrimary,
            badgeText: string.IsNullOrWhiteSpace(hotkeyLabel) ? "Alt+Space" : hotkeyLabel,
            isKeycap: true,
            isDanger: false,
            onClick: () => RunAndClose(onQuickWake)));

        root.Children.Add(CreateActionRow(
            title: "实时语音通话",
            iconGeo: "M3.2,2.5 C2.7,2.5 2.3,2.9 2.3,3.5 C2.3,9.1 6.9,13.7 12.5,13.7 C13.1,13.7 13.5,13.3 13.5,12.8 L13.5,10.6 C13.5,10.1 13.1,9.7 12.6,9.7 L10.3,9.7 C9.9,9.7 9.6,9.9 9.4,10.2 L8.7,11.1 C7.1,10.3 5.7,8.9 4.9,7.3 L5.8,6.6 C6.1,6.4 6.3,6.1 6.3,5.7 L6.3,3.4 C6.3,2.9 5.9,2.5 5.4,2.5 Z",
            iconFilled: false,
            iconTileBg: neutralTile,
            iconBrush: neutralIcon,
            titleBrush: UiTheme.InkPrimary,
            badgeText: "",
            isKeycap: false,
            isDanger: false,
            onClick: () => RunAndClose(onVoice)));

        root.Children.Add(CreateActionRow(
            title: "极简悬浮胶囊",
            iconGeo: "M8,4.2 A3.8,3.8 0 1 0 8,11.8 A3.8,3.8 0 1 0 8,4.2 Z M1.6,9.2 C4.2,11.1 11.8,7.1 14.4,6.4",
            iconFilled: false,
            iconTileBg: neutralTile,
            iconBrush: neutralIcon,
            titleBrush: UiTheme.InkPrimary,
            badgeText: "",
            isKeycap: false,
            isDanger: false,
            onClick: () => RunAndClose(onPet)));

        root.Children.Add(CreateDivider());

        // 3. 现代极简拨动开关
        root.Children.Add(CreateToggleRow(
            title: "关闭时收进托盘",
            iconGeo: "M2.5,9.5 L2.5,12.5 A1,1 0 0 0 3.5,13.5 L12.5,13.5 A1,1 0 0 0 13.5,12.5 L13.5,9.5 M8,2.5 L8,9.8 M5.3,7.3 L8,10 L10.7,7.3",
            initialValue: minimizeToTray,
            onChanged: val =>
            {
                onToggleMinimizeToTray(val);
                return val;
            }));

        root.Children.Add(CreateToggleRow(
            title: "开机自动启动",
            iconGeo: "M8,2 L12.5,7.2 L9.7,7.2 L9.7,13.5 L6.3,13.5 L6.3,7.2 L3.5,7.2 Z",
            initialValue: autoStart,
            onChanged: val => onToggleAutoStart(val) ? val : !val));

        root.Children.Add(CreateDivider());

        // 4. 底部柔和退出项
        root.Children.Add(CreateActionRow(
            title: "退出 StarBot",
            iconGeo: "M8,2 L8,7.5 M4.6,4.2 A5.2,5.2 0 1 0 11.4,4.2",
            iconFilled: false,
            iconTileBg: UiTheme.BrushHex("#1D1318"),
            iconBrush: UiTheme.DangerText,
            titleBrush: UiTheme.DangerText,
            badgeText: "",
            isKeycap: false,
            isDanger: true,
            onClick: () => RunAndClose(onExit)));

        _card.Child = root;
        Content = _card;

        Deactivated += (_, _) => SafeClose();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                SafeClose();
            }
        };
        Loaded += (_, _) => PlayEntrance();
    }

    public void ShowAtScreenPoint(int physicalX, int physicalY)
    {
        // 先在屏幕外不可见预测量尺寸，再基于真实 DPI 与 WorkArea 精准落在托盘图标正上方
        Opacity = 0;
        Left = -10000;
        Top = -10000;
        Show();
        UpdateLayout();

        var source = PresentationSource.FromVisual(this);
        double dpiX = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
        double dpiY = source?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;
        double dipX = physicalX / dpiX;
        double dipY = physicalY / dpiY;

        double w = ActualWidth > 0 ? ActualWidth : 332;
        double h = ActualHeight > 0 ? ActualHeight : 380;
        Rect work = SystemParameters.WorkArea;

        // 右下角托盘优先向左上方展开，同时自动适配左/上/右侧任务栏
        double targetLeft = dipX - w + 28;
        double targetTop = dipY - h + 6;
        if (targetTop < work.Top + 6) targetTop = dipY + 8;
        if (targetLeft + w > work.Right - 4) targetLeft = work.Right - w - 4;
        if (targetLeft < work.Left + 4) targetLeft = work.Left + 4;
        if (targetTop + h > work.Bottom - 4) targetTop = work.Bottom - h - 4;
        if (targetTop < work.Top + 4) targetTop = work.Top + 4;

        Left = targetLeft;
        Top = targetTop;
        PlayEntrance();
    }

    private void PlayEntrance()
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(150)) { EasingFunction = ease });
        if (_card.RenderTransform is TransformGroup tg && tg.Children.Count >= 2)
        {
            if (tg.Children[0] is ScaleTransform st)
            {
                st.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.95, 1.0, TimeSpan.FromMilliseconds(160)) { EasingFunction = ease });
                st.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.95, 1.0, TimeSpan.FromMilliseconds(160)) { EasingFunction = ease });
            }
            if (tg.Children[1] is TranslateTransform tt)
            {
                tt.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(8, 0, TimeSpan.FromMilliseconds(160)) { EasingFunction = ease });
            }
        }
    }

    private void RunAndClose(Action action)
    {
        SafeClose();
        Dispatcher.BeginInvoke(action);
    }

    private void SafeClose()
    {
        if (_closing) return;
        _closing = true;
        try { Close(); } catch { }
    }

    private static UIElement MakeVectorIcon(string geometryData, Brush brush, bool filled, double size = 14)
    {
        var path = new ShapesPath
        {
            Data = Geometry.Parse(geometryData),
            Stretch = Stretch.Uniform,
            Width = size,
            Height = size,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            SnapsToDevicePixels = false,
        };
        if (filled)
        {
            path.Fill = brush;
        }
        else
        {
            path.Stroke = brush;
            path.StrokeThickness = 1.55;
            path.StrokeStartLineCap = PenLineCap.Round;
            path.StrokeEndLineCap = PenLineCap.Round;
            path.StrokeLineJoin = PenLineJoin.Round;
        }
        return path;
    }

    private static Border CreateDivider()
    {
        return new Border
        {
            Height = 1,
            Margin = new Thickness(6, 5, 6, 5),
            Background = UiTheme.BrushHex("#1C202B"),
            SnapsToDevicePixels = true,
        };
    }

    private Border CreateActionRow(
        string title,
        string iconGeo,
        bool iconFilled,
        Brush iconTileBg,
        Brush iconBrush,
        Brush titleBrush,
        string badgeText,
        bool isKeycap,
        bool isDanger,
        Action onClick)
    {
        var hoverBg = isDanger ? UiTheme.BrushHex("#28141C") : UiTheme.BrushHex("#171A23");
        var hoverRim = isDanger ? UiTheme.BrushHex("#5E2438") : UiTheme.BrushHex("#272C3A");

        var row = new Border
        {
            Background = Brushes.Transparent,
            BorderBrush = Brushes.Transparent,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(7, 6.5, 9, 6.5),
            Margin = new Thickness(0, 1, 0, 1),
            Cursor = Cursors.Hand,
        };

        var dock = new DockPanel { LastChildFill = true };

        var iconTile = new Border
        {
            Width = 25,
            Height = 25,
            CornerRadius = new CornerRadius(7),
            Background = iconTileBg,
            BorderBrush = isDanger ? UiTheme.BrushHex("#3E1C28") : UiTheme.BrushHex("#222633"),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 9, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = MakeVectorIcon(iconGeo, iconBrush, iconFilled, size: 12.5),
        };
        DockPanel.SetDock(iconTile, Dock.Left);
        dock.Children.Add(iconTile);

        if (!string.IsNullOrEmpty(badgeText))
        {
            UIElement rightBadge = isKeycap
                ? new Border
                {
                    Background = UiTheme.BrushHex("#13161E"),
                    BorderBrush = UiTheme.BrushHex("#262B38"),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(5),
                    Padding = new Thickness(6, 1.5, 6, 1.5),
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(8, 0, 0, 0),
                    Child = new TextBlock
                    {
                        Text = badgeText,
                        FontFamily = UiTheme.MonoFont,
                        FontSize = 10,
                        Foreground = UiTheme.InkSecondary,
                    },
                }
                : new TextBlock
                {
                    Text = badgeText,
                    FontSize = 11,
                    Foreground = UiTheme.InkMuted,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(8, 0, 0, 0),
                };
            DockPanel.SetDock(rightBadge, Dock.Right);
            dock.Children.Add(rightBadge);
        }

        dock.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 12.6,
            FontWeight = FontWeights.Normal,
            Foreground = titleBrush,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });

        row.Child = dock;
        row.MouseEnter += (_, _) =>
        {
            row.Background = hoverBg;
            row.BorderBrush = hoverRim;
        };
        row.MouseLeave += (_, _) =>
        {
            row.Background = Brushes.Transparent;
            row.BorderBrush = Brushes.Transparent;
        };
        row.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            onClick();
        };
        return row;
    }

    private Border CreateToggleRow(string title, string iconGeo, bool initialValue, Func<bool, bool> onChanged)
    {
        bool state = initialValue;
        var row = new Border
        {
            Background = Brushes.Transparent,
            BorderBrush = Brushes.Transparent,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(7, 6.5, 9, 6.5),
            Margin = new Thickness(0, 1, 0, 1),
            Cursor = Cursors.Hand,
        };

        var dock = new DockPanel { LastChildFill = true };

        var iconTile = new Border
        {
            Width = 25,
            Height = 25,
            CornerRadius = new CornerRadius(7),
            Background = UiTheme.BrushHex("#151821"),
            BorderBrush = UiTheme.BrushHex("#222633"),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 9, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = MakeVectorIcon(iconGeo, UiTheme.BrushHex("#A6B0C3"), filled: false, size: 12.5),
        };
        DockPanel.SetDock(iconTile, Dock.Left);
        dock.Children.Add(iconTile);

        var thumb = new Ellipse
        {
            Width = 13,
            Height = 13,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(2.5, 0, 2.5, 0),
        };
        var track = new Border
        {
            Width = 34,
            Height = 19,
            CornerRadius = new CornerRadius(9.5),
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0, 0, 0),
            Child = thumb,
        };
        void SyncVisual(bool on)
        {
            track.Background = on ? UiTheme.BrushHex("#10B981") : UiTheme.BrushHex("#1A1E28");
            track.BorderBrush = on ? UiTheme.BrushHex("#34D399") : UiTheme.BrushHex("#2B3040");
            thumb.Fill = on ? Brushes.White : UiTheme.BrushHex("#737E96");
            thumb.HorizontalAlignment = on ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        }
        SyncVisual(state);
        DockPanel.SetDock(track, Dock.Right);
        dock.Children.Add(track);

        dock.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 12.5,
            Foreground = UiTheme.InkPrimary,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });

        row.Child = dock;
        row.MouseEnter += (_, _) =>
        {
            row.Background = UiTheme.BrushHex("#171A23");
            row.BorderBrush = UiTheme.BrushHex("#272C3A");
        };
        row.MouseLeave += (_, _) =>
        {
            row.Background = Brushes.Transparent;
            row.BorderBrush = Brushes.Transparent;
        };
        row.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            state = onChanged(!state);
            SyncVisual(state);
        };
        return row;
    }
}
