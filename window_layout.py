"""Switch the existing WinForms/WebView2 window without reloading its document."""


class DesktopLayout:
    def __init__(self):
        self.mode = 'main'
        self.main = None
        self.anchor = None

    def change(self, window, mode):
        if mode not in ('main', 'compact', 'pet') or window is None or window.native is None:
            return {'error': '当前窗口无法切换。'}
        from System import Action
        from System.Drawing import Rectangle, Size, Region
        from System.Drawing.Drawing2D import GraphicsPath
        from System.Windows.Forms import Screen, FormBorderStyle, FormWindowState

        form = window.native
        outcome = {}

        def apply():
            if mode == self.mode:
                return
            try:
                area = Screen.FromControl(form).WorkingArea
                scale = form.DeviceDpi / 96.0 if hasattr(form, 'DeviceDpi') else form._scale
                if self.mode == 'main':
                    bounds = form.Bounds if form.WindowState == FormWindowState.Normal else form.RestoreBounds
                    self.main = (bounds, form.WindowState, form.MinimumSize, form.FormBorderStyle, form.TopMost)
                form.SuspendLayout()
                if mode == 'main':
                    self.anchor = (form.Right, form.Bottom)
                    bounds, state, minimum, border, top = self.main
                    form.Region = None
                    form.MinimumSize = Size.Empty
                    form.FormBorderStyle = border
                    form.TopMost = top
                    form.Bounds = bounds
                    form.MinimumSize = minimum
                    form.WindowState = state
                else:
                    margin = round(18 * scale)
                    width, height = (424, 620) if mode == 'compact' else (212, 74)
                    width, height = min(area.Width, round(width * scale)), min(area.Height, round(height * scale))
                    if self.mode != 'main':
                        right, bottom = form.Right, form.Bottom
                    elif self.anchor and area.Contains(self.anchor[0]-1, self.anchor[1]-1):
                        right, bottom = self.anchor
                    else:
                        right, bottom = area.Right - margin, area.Bottom - margin
                    left = min(max(area.Left, right-width), area.Right-width)
                    top = min(max(area.Top, bottom-height), area.Bottom-height)
                    form.WindowState = FormWindowState.Normal
                    form.MinimumSize = Size.Empty
                    form.FormBorderStyle = getattr(FormBorderStyle, 'None')
                    form.TopMost = True
                    form.Bounds = Rectangle(left, top, width, height)
                    radius = min(height, round((74 if mode == 'pet' else 24) * scale))
                    path = GraphicsPath()
                    try:
                        for x, y, angle in ((0,0,180),(width-radius,0,270),(width-radius,height-radius,0),(0,height-radius,90)):
                            path.AddArc(x, y, radius, radius, angle, 90)
                        path.CloseFigure()
                        form.Region = Region(path)
                    finally:
                        path.Dispose()
                self.mode = mode
            except Exception:
                import logging
                logging.exception('Switching desktop layout failed')
                outcome['error'] = '窗口切换失败，请重试。'
            finally:
                form.ResumeLayout()

        form.Invoke(Action(apply))
        return outcome or {'layout': self.mode}
