using System;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;

namespace AgyWorkbench;

/// <summary>
/// 受限沙箱 HTML / SVG 动画实时预览窗口：
/// - 在独立 WebView2 容器中加载纯外壳页面，内嵌 `<iframe sandbox="allow-scripts" referrerpolicy="no-referrer">`；
/// - 显式禁用宿主对象桥接、WebMessage、弹窗与全部浏览器权限（摄像头/麦克风/定位/剪贴板），
///   让群内共享的 HTML/CSS/JS/SVG 动画流畅运行的同时完全隔绝宿主机与本地工作台上下文。
/// </summary>
public sealed class SandboxHtmlPreviewDialog : Window
{
    private readonly string _lang;
    private readonly string _sourceCode;
    private readonly PreviewHwndHost _host;
    private CoreWebView2Controller? _controller;
    private readonly TextBlock _statusText;
    private bool _closed;
    private bool _loadingShell;

    public SandboxHtmlPreviewDialog(string lang, string sourceCode)
    {
        _lang = string.IsNullOrWhiteSpace(lang) ? "html" : lang.Trim().ToLowerInvariant();
        _sourceCode = sourceCode ?? "";

        // WebView2 is a native child window. Give it a non-layered, resizable WPF host.
        Rect wa = SystemParameters.WorkArea;
        Title = $"实时预览 · {_lang.ToUpperInvariant()}";
        Width = Math.Min(920, wa.Width);
        Height = Math.Min(680, wa.Height);
        MinWidth = Math.Min(380, wa.Width);
        MinHeight = Math.Min(260, wa.Height);
        Background = UiTheme.PopupBg;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FontFamily = UiTheme.BodyFont;
        var grid = new Grid { Margin = new Thickness(14) };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Content = grid;

        _statusText = new TextBlock
        {
            Text = "正在加载预览…",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 10, 0),
            FontSize = 11.8,
            Foreground = UiTheme.InkMuted,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var bar = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var ops = new StackPanel { Orientation = Orientation.Horizontal };
        var reloadBtn = UiTheme.CreatePillButton("重新播放");
        reloadBtn.Margin = new Thickness(0, 0, 6, 0);
        reloadBtn.Click += (_, _) => RenderSandboxedIframe();
        var copyBtn = UiTheme.CreatePillButton("复制源码", quiet: true);
        copyBtn.Click += (_, _) =>
        {
            try { Clipboard.SetText(_sourceCode); } catch { }
            _statusText.Text = "已复制完整源码到剪贴板。";
        };
        ops.Children.Add(reloadBtn);
        ops.Children.Add(copyBtn);
        DockPanel.SetDock(ops, Dock.Right);
        bar.Children.Add(ops);
        bar.Children.Add(_statusText);

        Grid.SetRow(bar, 0);
        grid.Children.Add(bar);

        var frameBorder = new Border
        {
            CornerRadius = new CornerRadius(12),
            BorderBrush = UiTheme.LineBorder,
            BorderThickness = new Thickness(1),
            Background = Brushes.White,
            ClipToBounds = true,
        };
        _host = new PreviewHwndHost();
        _host.HostResized += ResizeWebView;
        frameBorder.Child = _host;
        Grid.SetRow(frameBorder, 1);
        grid.Children.Add(frameBorder);

        Loaded += async (_, _) => await InitWebViewAsync();
        Closed += (_, _) =>
        {
            _closed = true;
            try { _controller?.Close(); } catch { }
            _controller = null;
        };
    }

    private async Task InitWebViewAsync()
    {
        try
        {
            string userData = Path.Combine(Path.GetTempPath(), "starbot-sandbox-preview-wv2");
            Directory.CreateDirectory(userData);
            var env = await CoreWebView2Environment.CreateAsync(null, userData);
            if (_closed || _host.Handle == IntPtr.Zero) return;
            _controller = await env.CreateCoreWebView2ControllerAsync(_host.Handle);
            if (_closed)
            {
                _controller.Close();
                return;
            }
            var core = _controller.CoreWebView2;
            core.Settings.AreHostObjectsAllowed = false;
            core.Settings.IsWebMessageEnabled = false;
            core.Settings.AreDefaultScriptDialogsEnabled = false;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
            core.NewWindowRequested += (_, e) => e.Handled = true;
            core.DownloadStarting += (_, e) => e.Cancel = true;
            core.NavigationStarting += (_, e) =>
            {
                // NavigateToString starts a data: navigation on recent WebView2 runtimes.
                bool shell = _loadingShell && (e.Uri == "about:blank" ||
                    e.Uri.StartsWith("data:text/html", StringComparison.OrdinalIgnoreCase));
                e.Cancel = !shell;
                if (shell) _loadingShell = false;
            };
            core.NavigationCompleted += (_, e) =>
            {
                if (!e.IsSuccess && !_closed) _statusText.Text = "预览未能加载。请检查代码后重试。";
            };
            core.FrameNavigationStarting += (_, e) => e.Cancel = !IsEmbeddedDocument(e.Uri);
            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += (_, e) =>
            {
                if (!IsEmbeddedDocument(e.Request.Uri) && !e.Request.Uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                    e.Response = env.CreateWebResourceResponse(Stream.Null, 403, "Local preview only", "");
            };

            ResizeWebView();
            _statusText.Text = "仅预览代码块里的内容。需要联网加载的资源不会显示。";
            RenderSandboxedIframe();
        }
        catch (Exception ex)
        {
            _statusText.Text = "无法初始化 WebView2 预览组件：" + ex.Message;
        }
    }

    private static bool IsEmbeddedDocument(string uri) =>
        uri is "about:blank" or "about:srcdoc" || uri.StartsWith("about:srcdoc#", StringComparison.Ordinal);

    private void ResizeWebView()
    {
        if (_controller == null || _host.Handle == IntPtr.Zero) return;
        var source = PresentationSource.FromVisual(this);
        double sx = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
        double sy = source?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;
        int pw = Math.Max(1, (int)Math.Round(_host.ActualWidth * sx));
        int ph = Math.Max(1, (int)Math.Round(_host.ActualHeight * sy));
        _controller.Bounds = new System.Drawing.Rectangle(0, 0, pw, ph);
    }

    private void RenderSandboxedIframe()
    {
        if (_controller?.CoreWebView2 == null) return;
        string innerDoc = _lang == "svg" || (_sourceCode.TrimStart().StartsWith("<svg", StringComparison.OrdinalIgnoreCase))
            ? "<!doctype html><html><head><meta charset=\"utf-8\"><style>html,body{margin:0;width:100%;height:100%;display:flex;align-items:center;justify-content:center;background:#0d0d11;overflow:hidden}svg{max-width:96vw;max-height:96vh}</style></head><body>"
              + _sourceCode + "</body></html>"
            : _sourceCode;

        string escapedSrcDoc = WebUtility.HtmlEncode(innerDoc);
        // The embedded document inherits the shell policy. Only self-contained previews are supported.
        string wrapperHtml =
            "<!doctype html><html><head><meta charset=\"utf-8\">"
            + "<meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; script-src 'unsafe-inline'; "
            + "style-src 'unsafe-inline'; img-src data:; media-src data:; font-src data:; frame-src about:; "
            + "base-uri 'none'; form-action 'none'\">"
            + "<style>html,body{margin:0;padding:0;width:100%;height:100%;overflow:hidden;background:#0d0d11;}"
            + "iframe{width:100%;height:100%;border:0;display:block;background:#ffffff;}</style></head>"
            + "<body><iframe sandbox=\"allow-scripts\" referrerpolicy=\"no-referrer\" srcdoc=\""
            + escapedSrcDoc
            + "\"></iframe></body></html>";

        if (System.Text.Encoding.UTF8.GetByteCount(wrapperHtml) >= 2_000_000)
        {
            _statusText.Text = "这段代码太长，请复制源码后在本地查看。";
            return;
        }
        _loadingShell = true;
        _controller.CoreWebView2.NavigateToString(wrapperHtml);
    }

    private sealed class PreviewHwndHost : HwndHost
    {
        public event Action? HostResized;
        private IntPtr _hwnd = IntPtr.Zero;

        private const int WS_CHILD = 0x40000000;
        private const int WS_VISIBLE = 0x10000000;

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateWindowEx(
            int dwExStyle, string lpClassName, string lpWindowName, int dwStyle,
            int x, int y, int nWidth, int nHeight,
            IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyWindow(IntPtr hwnd);

        protected override HandleRef BuildWindowCore(HandleRef hwndParent)
        {
            _hwnd = CreateWindowEx(
                0, "static", "", WS_CHILD | WS_VISIBLE,
                0, 0, 100, 100,
                hwndParent.Handle, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            return new HandleRef(this, _hwnd);
        }

        protected override void DestroyWindowCore(HandleRef hwnd)
        {
            if (_hwnd != IntPtr.Zero)
            {
                DestroyWindow(_hwnd);
                _hwnd = IntPtr.Zero;
            }
        }

        protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
        {
            base.OnRenderSizeChanged(sizeInfo);
            HostResized?.Invoke();
        }
    }
}
