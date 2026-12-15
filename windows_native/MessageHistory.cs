using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace AgyWorkbench;

public sealed partial class MainWindow
{
    // All 30 turn records stay available to search, drafts, context selection and live updates.
    // Initially lay out the last screenful plus a buffer. Older cards are built only on demand.
    private const int InitialTurnCount = 10;
    private int _deferredTurns;
    private int _historyRevealGeneration;
    private Action<double>? _shiftScrollTarget;
    private Button? _historyButton;
    private string TimelineKey() => $"{CurrentView}|{CurrentSession}|{_hasMoreHistory}|nonempty";

    private void ClearHistoryLayout()
    {
        _historyRevealGeneration++;
        _deferredTurns = 0;
        _historyButton = null;
    }

    private void InitializeHistoryLayout(bool enteringRoom)
    {
        ClearHistoryLayout();
        if (!_hasMoreHistory || CurrentView == "machine") return;
        if (enteringRoom && _conversationRuns.Count > InitialTurnCount &&
            !_conversationRuns.Take(_conversationRuns.Count - InitialTurnCount)
                .Any(r => r["status"]?.ToString() is "running" or "waiting_pc"))
            _deferredTurns = _conversationRuns.Count - InitialTurnCount;
        _historyButton = UiTheme.CreatePillButton("加载更早的消息", quiet: true);
        _historyButton.HorizontalAlignment = HorizontalAlignment.Center;
        _historyButton.Margin = new Thickness(0, 2, 0, 14);
        _historyButton.Click += async (_, _) => await LoadOlderMessagesAsync();
        _messagesPanel.Children.Add(_historyButton);
    }

    private async Task RevealHistoryOnScrollAsync()
    {
        if (_deferredTurns == 0) return;
        int version = ++_historyRevealGeneration;
        try
        {
            while (version == _historyRevealGeneration && _deferredTurns > 0)
            {
                await Dispatcher.Yield(DispatcherPriority.Background);
                if (version != _historyRevealGeneration || _deferredTurns == 0) break;
                RevealHistory(Math.Min(4, _deferredTurns), keepAnchor: true);
                await Task.Delay(20);
            }
        }
        catch (Exception ex)
        {
            if (version == _historyRevealGeneration)
                ShowNotice("暂时无法显示更早的消息。" + ex.Message);
        }
    }

    private void AddEarlierPage(List<JsonObject> older, bool more, bool keepAnchor)
    {
        _historyRevealGeneration++;
        if (older.Count != 0)
        {
            _conversationRuns.InsertRange(0, older);
            _renderedTurnOrder.InsertRange(0, older.Select(r => r["id"]!.ToString()));
            _deferredTurns += older.Count;
        }
        _hasMoreHistory = more;
        _renderedStageHeaderSig = TimelineKey();
        RevealHistory(_deferredTurns, keepAnchor);
    }

    private void RevealHistory(int count, bool keepAnchor)
    {
        if (_historyButton == null || _conversationRuns.Count == 0) return;
        double oldExtent = _messagesScroll.ExtentHeight;
        double oldOffset = _messagesScroll.VerticalOffset;
        // Prepend only the new cards. Keep the live response and text selections attached.
        int before = _deferredTurns;
        int first = Math.Max(0, before - count);
        var cards = new List<(string id, JsonObject run, FrameworkElement card, bool divider)>();
        for (int i = first; i < before; i++)
        {
            var run = _conversationRuns[i];
            string id = run["id"]!.ToString();
            int epoch = run["epoch"]?.GetValue<int>() ?? 0;
            bool divider = i + 1 < _conversationRuns.Count &&
                (_conversationRuns[i + 1]["epoch"]?.GetValue<int>() ?? 0) > epoch;
            cards.Add((id, run, BuildRunTurnElement(run, bindLiveStream: false), divider));
        }
        int pos = 1;
        foreach (var item in cards)
        {
            _messagesPanel.Children.Insert(pos++, item.card);
            if (item.divider) _messagesPanel.Children.Insert(pos++, CreateEpochDivider("以上为历史消息"));
            _renderedTurnNodes[item.id] = item.card;
            _renderedTurns[item.id] = item.run;
            _animatedTurnIds.Add(item.id);
        }
        _deferredTurns = first;
        _historyButton.Visibility = _hasMoreHistory || first != 0 ? Visibility.Visible : Visibility.Collapsed;
        if (!keepAnchor) return;
        _messagesScroll.UpdateLayout();
        double delta = _messagesScroll.ExtentHeight - oldExtent;
        if (Math.Abs(delta) < .5) return;
        _shiftScrollTarget?.Invoke(delta);
        _messagesScroll.ScrollToVerticalOffset(Math.Max(0, oldOffset + delta));
        _messagesScroll.UpdateLayout();
    }
}
