using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace AgyWorkbench;

public sealed partial class MainWindow
{
    private readonly Border _inboxFilter;
    private int _inboxTab, _inboxGeneration;
    private bool _inboxBusy, _inboxPaged, _inboxPaging;
    private DateTime _inboxRefreshAt;
    private JsonObject? _lastInboxPage;
    private CancellationTokenSource? _inboxRequest;
    private UIElement? _inboxReturnFocus;
    private Button? _inboxMore;
    private TextBlock? _inboxWarning;

    private void FitDrawer()
    {
        if (string.IsNullOrEmpty(_drawerKind)) return;
        // On small windows let the drawer float over the stage instead of shrinking the composer.
        bool overlay = ActualWidth < 1090 ||
            (_cloudPcMode && ActualWidth < _sidebarCol.Width.Value + SplitMinWidth + 364 + 4);
        _drawerCol.Width = new GridLength(overlay ? 0 : 364);
        Grid.SetColumn(_rightDrawer, overlay ? 2 : 3);
        _rightDrawer.HorizontalAlignment = overlay ? HorizontalAlignment.Right : HorizontalAlignment.Stretch;
        _rightDrawer.Width = overlay ? Math.Clamp(ActualWidth - 24, 270, 354) : double.NaN;
        _rightDrawer.Background = UiTheme.PopupBg;
    }

    private void CancelInboxRead()
    {
        ++_inboxGeneration;
        var pending = _inboxRequest;
        _inboxRequest = null;
        _inboxPaging = _inboxBusy = false;
        pending?.Cancel();
    }

    private void InboxClosed(object? sender, EventArgs e) => CancelInboxRead();

    private Button[] InboxTabs() => _inboxFilter.Child is Panel panel
        ? panel.Children.OfType<Button>().ToArray() : Array.Empty<Button>();

    private void ResetInbox()
    {
        CancelInboxRead();
        _inboxPaged = false;
        _lastInboxPage = null;
        _inboxMore = null;
        _inboxWarning = null;
        _drawerScroll.ScrollToTop();
        bool open = _drawerKind == "inbox";
        bool wasOpen = _inboxFilter.Visibility == Visibility.Visible;
        bool hadFocus = _rightDrawer.IsKeyboardFocusWithin;
        _inboxFilter.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        if (open == wasOpen)
        {
            if (open && hadFocus) InboxTabs().ElementAtOrDefault(_inboxTab)?.Focus();
            return;
        }
        if (open)
        {
            _inboxReturnFocus = Keyboard.FocusedElement as UIElement;
            _rightDrawer.PreviewKeyDown += InboxKeyDown;
            Closed += InboxClosed;
            AutomationProperties.SetName(_inboxFilter, "任务分类");
            _inboxFilter.ToolTip = "左右切换分类，上下选择任务，Enter 打开，F5 刷新";
            InboxTabs().ElementAtOrDefault(_inboxTab)?.Focus();
        }
        else
        {
            _rightDrawer.PreviewKeyDown -= InboxKeyDown;
            Closed -= InboxClosed;
            if (hadFocus && _drawerKind == "" && _inboxReturnFocus is { IsVisible: true, IsEnabled: true } previous)
                previous.Focus();
            _inboxReturnFocus = null;
        }
    }

    private void InboxKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.None || e.Handled || _drawerKind != "inbox") return;
        if (e.Key is not (Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End or Key.F5)) return;
        if (!_inboxFilter.IsKeyboardFocusWithin && !_drawerScroll.IsKeyboardFocusWithin) return;
        e.Handled = true;
        if (e.Key == Key.F5)
        {
            if (!e.IsRepeat)
            {
                InboxTabs().ElementAtOrDefault(_inboxTab)?.Focus();
                RenderDrawer();
            }
            return;
        }
        var tabs = InboxTabs();
        if (e.Key is Key.Left or Key.Right)
        {
            if (tabs.Length == 0) return;
            var next = tabs[(_inboxTab + (e.Key == Key.Right ? 1 : -1) + tabs.Length) % tabs.Length];
            next.Focus();
            next.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            return;
        }
        var rows = _drawerContent.Children.OfType<Button>().Where(b => b.IsEnabled && b.IsVisible).ToArray();
        if (rows.Length == 0) return;
        int current = Array.FindIndex(rows, b => b.IsKeyboardFocusWithin);
        if (e.Key == Key.Up && current == 0)
        {
            tabs.ElementAtOrDefault(_inboxTab)?.Focus();
            return;
        }
        int target = e.Key switch
        {
            Key.Home => 0,
            Key.End => rows.Length - 1,
            Key.Up => current < 0 ? rows.Length - 1 : current - 1,
            _ => Math.Min(current + 1, rows.Length - 1),
        };
        rows[target].Focus();
        rows[target].BringIntoView();
    }

    private void MaybeRefreshInbox()
    {
        if (_drawerKind == "inbox" && IsVisible && WindowState != WindowState.Minimized
            && !_inboxPaged && !_inboxBusy && DateTime.UtcNow >= _inboxRefreshAt)
            _ = LoadInboxAsync();
    }

    private static TextBlock InboxHint(string text) => new()
    {
        Text = text, Foreground = UiTheme.InkSecondary, FontSize = 13, TextWrapping = TextWrapping.Wrap,
        TextAlignment = TextAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
        Margin = new Thickness(6, 24, 6, 10),
    };

    private async Task LoadInboxAsync(string? before = null)
    {
        if (_drawerKind != "inbox") return;
        if (_inboxBusy)
        {
            // Explicit navigation wins over the periodic read, without duplicating a page request.
            if (before == null || _inboxPaging) return;
            CancelInboxRead();
        }
        using var request = new CancellationTokenSource();
        _inboxRequest = request;
        _inboxBusy = true;
        _inboxPaging = before != null;
        int gen = _inboxGeneration;
        string tab = _inboxTab switch { 1 => "active", 2 => "attention", _ => "recent" };
        if (_inboxPaging && _inboxMore != null) _inboxMore.Content = "正在读取…";
        else if (_drawerContent.Children.Count == 0) _drawerContent.Children.Add(InboxHint("正在读取任务…"));
        try
        {
            string url = "/api/task-list?view=" + tab;
            if (before != null) url += "&before=" + Uri.EscapeDataString(before);
            var page = await Engine.GetAsync(url, request.Token);
            if (gen != _inboxGeneration || _drawerKind != "inbox") return;
            if (_inboxWarning != null) { _drawerContent.Children.Remove(_inboxWarning); _inboxWarning = null; }
            if (before == null && JsonNode.DeepEquals(page, _lastInboxPage)) return;
            ShowInboxPage(page, before);
            if (before == null) _lastInboxPage = page;
            else _inboxPaged = true;
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (gen != _inboxGeneration) return;
            if (before != null) ShowNotice("读取失败，请重试。" + ex.Message);
            else if (_lastInboxPage == null)
            {
                _drawerContent.Children.Clear();
                _drawerContent.Children.Add(InboxHint("暂时无法读取任务，稍后自动重试。"));
                var retry = UiTheme.CreatePillButton("重试");
                retry.HorizontalAlignment = HorizontalAlignment.Center;
                retry.Click += async (_, _) => await LoadInboxAsync();
                _drawerContent.Children.Add(retry);
            }
            else if (_inboxWarning == null)
            {
                _inboxWarning = InboxHint("更新失败，暂时显示上次结果。");
                _inboxWarning.Margin = new Thickness(4, 2, 4, 8);
                _drawerContent.Children.Insert(0, _inboxWarning);
            }
        }
        finally
        {
            if (gen == _inboxGeneration)
            {
                _inboxRequest = null;
                _inboxPaging = _inboxBusy = false;
                if (_inboxMore != null) _inboxMore.Content = "再看早一些的任务";
                _inboxRefreshAt = DateTime.UtcNow.AddSeconds(2);
            }
        }
    }

    private static int InboxPriority(JsonObject item) => item["awaiting_approval"]?.GetValue<bool>() == true ? 0
        : item["status"]?.ToString() switch { "running" => 1, "waiting_pc" => 2, _ => 3 };

    private void ShowInboxPage(JsonObject page, string? before)
    {
        var items = page["items"]?.AsArray() ?? throw new InvalidDataException();
        // Always derive the cursor from server order, before prioritizing visible live tasks.
        string? cursor = page["more"]?.GetValue<bool>() == true ? items.LastOrDefault()?["id"]?.ToString() : null;
        var ordered = items.OfType<JsonObject>();
        if (before == null) ordered = ordered.OrderBy(InboxPriority);
        var controls = _drawerContent.Children;
        var existing = controls.OfType<Button>().Where(b => b.Tag is JsonObject)
            .ToDictionary(b => ((JsonObject)b.Tag)["id"]!.ToString());
        var focus = controls.OfType<Button>().FirstOrDefault(b => b.IsKeyboardFocusWithin);
        bool nextPage = before != null;
        double offset = _drawerScroll.VerticalOffset;
        bool atEnd = _drawerScroll.ScrollableHeight - offset < 1;
        // Keep the first visible task at the same height when newer work arrives above it.
        var anchor = !nextPage && offset > 1
            ? existing.Values.FirstOrDefault(row => row.TranslatePoint(new Point(), _drawerScroll).Y >= 0)
            : null;
        double anchorY = anchor?.TranslatePoint(new Point(), _drawerScroll).Y ?? 0;
        var rows = new List<Button>();
        var seen = new HashSet<string>();
        foreach (var item in ordered)
        {
            string id = item["id"]?.ToString() ?? throw new InvalidDataException();
            if (!seen.Add(id)) continue;
            if (existing.TryGetValue(id, out var button))
            {
                if (nextPage) continue;
                if (!JsonNode.DeepEquals(item, (JsonObject)button.Tag)) UpdateInboxRow(button, item);
                else button.Tag = item; // Release the previous page, which is reachable via JsonNode.Parent.
            }
            else button = InboxRow(item);
            rows.Add(button);
        }

        bool first = _lastInboxPage == null;
        bool focusMore = focus != null && focus == _inboxMore && !nextPage;
        int oldIndex = focus == null ? -1 : controls.IndexOf(focus);
        if (nextPage)
        {
            if (_inboxMore != null) controls.Remove(_inboxMore);
            foreach (var row in rows) controls.Add(row);
        }
        else
        {
            // Avoid recreating the full list, stealing keyboard focus or restarting row animations.
            for (int i = controls.Count - 1; i >= 0; --i)
                if (controls[i] is not Button { Tag: JsonObject data } || !seen.Contains(data["id"]!.ToString()))
                    controls.RemoveAt(i);
            for (int i = 0; i < rows.Count; ++i)
            {
                var row = rows[i];
                if (i < controls.Count && controls[i] == row) continue;
                if (row.Parent != null) controls.Remove(row);
                controls.Insert(i, row);
            }
        }
        _inboxMore = null;
        if (controls.Count == 0)
        {
            controls.Add(InboxHint(_inboxTab switch
            {
                1 => "当前没有进行中的任务", 2 => "没有失败或中断的任务", _ => "发出第一条消息后，任务会显示在这里"
            }));
        }
        if (!string.IsNullOrEmpty(cursor) && cursor != before)
        {
            var more = _inboxMore = UiTheme.CreatePillButton("再看早一些的任务", quiet: true);
            more.Margin = new Thickness(0, 8, 0, 4);
            more.Foreground = UiTheme.InkSecondary;
            more.Click += async (_, _) => { if (more == _inboxMore) await LoadInboxAsync(cursor); };
            controls.Add(more);
        }
        if (first) UiMotion.SlideFadeIn(_drawerContent, fromY: 3, durationMs: 130);
        if (focus != null && !focus.IsKeyboardFocusWithin)
        {
            var target = focusMore && _inboxMore != null ? _inboxMore : controls.Contains(focus) ? focus :
                controls[Math.Clamp(oldIndex, 0, controls.Count - 1)] as Button ?? InboxTabs().ElementAtOrDefault(_inboxTab);
            target?.Focus();
            target?.BringIntoView();
        }
        else if (anchor != null && controls.Contains(anchor))
        {
            int generation = _inboxGeneration;
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                if (generation != _inboxGeneration || !anchor.IsVisible || !controls.Contains(anchor)) return;
                // WPF may reapply a previously clamped offset when the scroll extent grows.
                double current = _drawerScroll.VerticalOffset;
                if (current < offset - 1 || (!atEnd && current > offset + 1)) return;
                double delta = anchor.TranslatePoint(new Point(), _drawerScroll).Y - anchorY;
                if (Math.Abs(delta) > 0.5) _drawerScroll.ScrollToVerticalOffset(current + delta);
            }));
        }
    }

    private Button InboxRow(JsonObject item)
    {
        var row = UiTheme.RowButton("");
        row.Padding = new Thickness(8, 8, 8, 8);
        UpdateInboxRow(row, item);
        row.Click += async (_, _) =>
        {
            if (_drawerKind != "inbox" || row.Parent != _drawerContent || row.Tag is not JsonObject data) return;
            string rid = data["id"]!.ToString(), room = data["room"]?.ToString() ?? "";
            string session = data["session"]?.ToString() ?? "main";
            SetDrawer("");
            if (room.StartsWith("role:") || room.StartsWith("group:")) await OpenResultAsync(room, session, rid);
            else await PreviewOldMatchAsync(rid, _openConversationGen);
        };
        return row;
    }

    private void UpdateInboxRow(Button row, JsonObject item)
    {
        string room = item["room"]?.ToString() ?? "";
        string state = item["status"]?.ToString() ?? "";
        bool interrupted = item["interrupted"]?.GetValue<bool>() == true;
        bool pending = item["awaiting_approval"]?.GetValue<bool>() == true;
        bool resolved = item["resolved"]?.GetValue<bool>() == true;
        bool active = !resolved && !interrupted && InboxPriority(item) < 3;
        string label = resolved ? "已补齐" : pending ? "等你确认" : interrupted ? "意外中断" : state switch
        {
            "running" => "进行中", "waiting_pc" => "等待电脑上线", "failed" => "失败",
            "partial" => "部分完成", "done" => "已完成", "cancelled" or "canceled" => "已停止", _ => "已结束"
        };
        if (!resolved && item["mode"]?.ToString() == "group" && item["members"]?.GetValue<int>() is > 1 &&
            state is "running" or "partial" or "failed")
            label += $"  {item["replies"]}/{item["members"]}";
        string time = "";
        if (DateTimeOffset.TryParse(item["created"]?.ToString(), out var when))
        {
            var local = when.LocalDateTime;
            time = local.ToString(local.Date == DateTime.Today ? "HH:mm" : "M/d HH:mm");
        }
        string prompt = (item["prompt"]?.ToString() ?? "").ReplaceLineEndings(" ").Trim();
        string name = room.StartsWith("role:") || room.StartsWith("group:") ? RoomDisplayName(room) : "本机任务";
        if (prompt.Length == 0) prompt = "查看任务详情";
        row.Tag = item;
        row.ToolTip = $"{name}  {time}\n{prompt}";
        AutomationProperties.SetName(row, $"{name}，{label}，{prompt}");
        AutomationProperties.SetItemStatus(row, label);
        AutomationProperties.SetHelpText(row, "回到这条消息");
        var tint = resolved ? UiTheme.InkSecondary : pending ? UiTheme.AmberText :
            interrupted || state == "failed" ? UiTheme.DangerText : state == "partial" ? UiTheme.AmberText :
            state == "running" ? UiTheme.Lagoon : UiTheme.InkSecondary;
        var body = new StackPanel();
        body.Children.Add(new TextBlock
        {
            Text = prompt, FontSize = 13.5, LineHeight = 20, Foreground = UiTheme.InkPrimary,
            FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal,
            TextWrapping = active ? TextWrapping.Wrap : TextWrapping.NoWrap, MaxHeight = active ? 40 : 20,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        var meta = new DockPanel { Margin = new Thickness(0, 4, 0, 0) };
        var status = new TextBlock { Text = label, FontSize = 12, Foreground = tint, Margin = new Thickness(8,0,0,0) };
        if (row.IsLoaded && UiMotion.Enabled) UiMotion.SlideFadeIn(status, fromY: 1, durationMs: 115);
        DockPanel.SetDock(status, Dock.Right);
        meta.Children.Add(status);
        meta.Children.Add(new TextBlock { Text = $"{name}   {time}", FontSize = 12, Foreground = UiTheme.InkSecondary,
            TextTrimming = TextTrimming.CharacterEllipsis });
        body.Children.Add(meta);
        var content = new DockPanel();
        if (active)
        {
            content.Children.Add(new Border
            {
                Width = 3, Background = tint, CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 2, 9, 2),
            });
        }
        content.Children.Add(body);
        row.Content = content;
    }
}
