using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace AgyWorkbench;

public sealed partial class MainWindow
{
    private readonly Border _inboxFilter;
    private int _inboxTab, _inboxGeneration;
    private bool _inboxBusy, _inboxPaged;
    private DateTime _inboxRefreshAt;
    private JsonObject? _lastInboxPage;

    private void FitDrawer()
    {
        if (string.IsNullOrEmpty(_drawerKind)) return;
        // On small windows let the drawer float over the stage instead of shrinking the composer.
        bool overlay = ActualWidth < 1090;
        _drawerCol.Width = new GridLength(overlay ? 0 : 364);
        Grid.SetColumn(_rightDrawer, overlay ? 2 : 3);
        _rightDrawer.HorizontalAlignment = overlay ? HorizontalAlignment.Right : HorizontalAlignment.Stretch;
        _rightDrawer.Width = overlay ? Math.Clamp(ActualWidth - 24, 270, 354) : double.NaN;
        _rightDrawer.Background = UiTheme.PopupBg;
    }

    private void ResetInbox()
    {
        _inboxGeneration++;
        _inboxBusy = _inboxPaged = false;
        _lastInboxPage = null;
        _inboxFilter.Visibility = _drawerKind == "inbox" ? Visibility.Visible : Visibility.Collapsed;
        _drawerScroll.ScrollToTop();
    }

    private void MaybeRefreshInbox()
    {
        if (_drawerKind == "inbox" && IsVisible && WindowState != WindowState.Minimized
            && !_inboxPaged && !_inboxBusy && DateTime.UtcNow >= _inboxRefreshAt)
            _ = LoadInboxAsync();
    }

    private TextBlock InboxHint(string text) => new()
    {
        Text = text, Foreground = UiTheme.InkMuted, FontSize = 12.5, TextWrapping = TextWrapping.Wrap,
        HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(8, 26, 8, 8)
    };

    private async Task LoadInboxAsync(string? before = null)
    {
        if (_inboxBusy || _drawerKind != "inbox") return;
        _inboxBusy = true;
        int gen = _inboxGeneration;
        string tab = _inboxTab switch { 1 => "active", 2 => "attention", _ => "recent" };
        try
        {
            string url = "/api/task-list?view=" + tab;
            if (before != null) url += "&before=" + Uri.EscapeDataString(before);
            var page = await Engine.GetAsync(url);
            if (gen != _inboxGeneration || _drawerKind != "inbox") return;
            if (before == null && JsonNode.DeepEquals(page, _lastInboxPage)) return;
            var items = page["items"]?.AsArray() ?? throw new InvalidDataException();
            if (before == null)
            {
                _drawerContent.Children.Clear();
                _lastInboxPage = page;
            }
            else
            {
                _inboxPaged = true;
                if (_drawerContent.Children.Count > 0)
                    _drawerContent.Children.RemoveAt(_drawerContent.Children.Count - 1);
            }
            foreach (var item in items.OfType<JsonObject>()) _drawerContent.Children.Add(InboxRow(item));
            if (_drawerContent.Children.Count == 0)
            {
                _drawerContent.Children.Add(InboxHint(_inboxTab switch
                {
                    1 => "当前没有进行中的任务", 2 => "没有失败或中断的任务", _ => "发出第一条消息后，任务会显示在这里"
                }));
            }
            if (page["more"]?.GetValue<bool>() == true && items.LastOrDefault()?["id"]?.ToString() is string cursor)
            {
                var more = UiTheme.CreatePillButton("再看早一些的任务", quiet: true);
                more.Margin = new Thickness(0, 8, 0, 4);
                more.Click += async (_, _) => await LoadInboxAsync(cursor);
                _drawerContent.Children.Add(more);
            }
        }
        catch (Exception ex)
        {
            if (gen != _inboxGeneration) return;
            if (before != null) ShowNotice(ex.Message);
            else if (_lastInboxPage == null)
            {
                _drawerContent.Children.Clear();
                _drawerContent.Children.Add(InboxHint("暂时无法读取任务，稍后自动重试。"));
            }
        }
        finally
        {
            if (gen == _inboxGeneration)
            {
                _inboxBusy = false;
                _inboxRefreshAt = DateTime.UtcNow.AddSeconds(2);
            }
        }
    }

    private Button InboxRow(JsonObject item)
    {
        string rid = item["id"]!.ToString(), room = item["room"]?.ToString() ?? "";
        string session = item["session"]?.ToString() ?? "main";
        string state = item["status"]?.ToString() ?? "";
        bool interrupted = item["interrupted"]?.GetValue<bool>() == true;
        bool pending = item["awaiting_approval"]?.GetValue<bool>() == true;
        bool resolved = item["resolved"]?.GetValue<bool>() == true;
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
        var row = UiTheme.RowButton($"{name}，{label}，{prompt}");
        row.Padding = new Thickness(9, 9, 9, 9);
        row.ToolTip = "回到这条消息";
        var body = new StackPanel();
        body.Children.Add(new TextBlock { Text = prompt, FontSize = 13, Foreground = UiTheme.InkPrimary,
            TextTrimming = TextTrimming.CharacterEllipsis });
        var meta = new DockPanel { Margin = new Thickness(0, 5, 0, 0) };
        var badge = new TextBlock { Text = label, FontSize = 11.6, Margin = new Thickness(8, 0, 0, 0),
            Foreground = resolved ? UiTheme.InkMuted : pending || state == "running" ? UiTheme.Lagoon :
                interrupted || state == "partial" ? UiTheme.AmberText : state == "failed" ? UiTheme.DangerText : UiTheme.InkMuted };
        DockPanel.SetDock(badge, Dock.Right);
        meta.Children.Add(badge);
        meta.Children.Add(new TextBlock { Text = name + "   " + time, FontSize = 11.6, Foreground = UiTheme.InkMuted,
            TextTrimming = TextTrimming.CharacterEllipsis });
        body.Children.Add(meta);
        row.Content = body;
        row.Click += async (_, _) =>
        {
            SetDrawer("");
            if (room.StartsWith("role:") || room.StartsWith("group:")) await OpenResultAsync(room, session, rid);
            else await PreviewOldMatchAsync(rid, _openConversationGen);
        };
        return row;
    }
}
