using System.IO;
using System.Net.Http;
using System.Text.Json.Nodes;

namespace AgyWorkbench;

public sealed partial class MainWindow
{
    private const string ReceiptWarning = "未收到发送回执。消息已保留，点重试可核对原任务。";

    private static bool ReceiptMayBeLost(Exception ex) =>
        ex is IOException or HttpRequestException or OperationCanceledException;

    private bool PermissionsWithdrawn(QueuedMessage item) =>
        item.ComputerUse && !_computerUseEnabled ||
        item.AllowWorkspaceEdits && !(_computerUseEnabled || _allowEditsCheck.IsChecked == true) ||
        item.AllowCloudTools && !AllowToolResults ||
        item.WebSearch && !_webSearchEnabled ||
        !item.Local && _localModelCheck.IsChecked == true ||
        (item.AllowCloudTools || item.AllowWorkspaceEdits || item.Local) && item.Workspace != null &&
            !string.Equals(item.Workspace, _workspacePath, StringComparison.OrdinalIgnoreCase);

    private async Task<string?> SubmitDirectMessageAsync(QueuedMessage item)
    {
        string key = item.Room + "::" + item.Session;
        try
        {
            try { return await DispatchQueuedItemAsync(item, useCurrentRoomState: true); }
            catch (Exception ex) when (ex.Message.Contains("上一回合包含本机工具结果"))
            {
                if (key != CurrentConvKey() || !PromptEnableCloudToolsContinuation() ||
                    key != CurrentConvKey() || PermissionsWithdrawn(item)) return null;
                return await DispatchQueuedItemAsync(item with { AllowCloudTools = true }, useCurrentRoomState: true);
            }
        }
        catch (Exception ex) when (ex.Message.Contains("对方还在回复"))
        {
            EnqueueMessage(item, announce: true);
        }
        catch (Exception ex) when (ReceiptMayBeLost(ex))
        {
            EnqueueMessage(item with { PauseReason = ReceiptWarning, ReceiptUncertain = true }, announce: false);
            if (key == CurrentConvKey()) ShowNotice(ReceiptWarning, "warning");
        }
        return "";
    }

    private bool _confirmingExit;

    private bool ConfirmExitWithPendingMessages()
    {
        if (_confirmingExit) return false;
        int queued = _queuedByConv.Values.Sum(list => list.Count);
        if (queued == 0 && _submitting.Count == 0 && _uploadsInFlight.Count == 0) return true;
        _confirmingExit = true;
        try
        {
            string summary = queued > 0 ? $"还有 {queued} 条待发消息。" : "还有消息或附件正在提交。";
            return StarryDialogChrome.Confirm(this, "仍要退出星穹小伴吗？",
                summary + "退出后，未发送的消息不会保留。已提交的任务可能还会继续执行。",
                confirmLabel: "仍然退出");
        }
        finally { _confirmingExit = false; }
    }

    private void RefreshQueueIfCurrent(string key)
    {
        if (key != CurrentConvKey()) return;
        RenderQueueBar();
        UpdateSendEnabled();
    }

    private Task InterruptAndSendItemAsync(QueuedMessage item)
    {
        string key = item.Room + "::" + item.Session;
        if (key != CurrentConvKey() || _flushingConvKeys.Contains(key)) return Task.CompletedTask;
        if (!_queuedByConv.TryGetValue(key, out var list)) _queuedByConv[key] = list = new();
        list.RemoveAll(q => q.Id == item.Id);
        list.Insert(0, item);
        return SubmitQueueHeadAsync(key, list, explicitSend: true);
    }

    private async Task TryFlushQueuedMessagesAsync()
    {
        if (_confirmingExit) return;
        // Independent rooms must not block the active stream or each other during a slow POST.
        var work = new List<Task>();
        foreach (var (key, list) in _queuedByConv.ToArray())
        {
            if (list.Count == 0 || list[0].PauseReason != null ||
                _flushingConvKeys.Contains(key) || _submitting.Contains(key)) continue;
            var next = list[0];
            bool busy = key == CurrentConvKey()
                ? IsCurrentRoomBusy() || (_streamFinalizing && _streamRunId != null)
                : _activeRuns.OfType<JsonObject>().Any(r =>
                    r["room"]?.ToString() == next.Room && (r["session"]?.ToString() ?? "main") == next.Session &&
                    r["status"]?.ToString() is "running" or "waiting_pc");
            if (!busy) work.Add(SubmitQueueHeadAsync(key, list, explicitSend: false));
        }
        if (work.Count > 0) await Task.WhenAll(work);
    }

    private async Task SubmitQueueHeadAsync(string key, List<QueuedMessage> list, bool explicitSend)
    {
        if (list.Count == 0 || !_flushingConvKeys.Add(key)) return;
        var item = list[0];
        bool StillQueued() => _queuedByConv.TryGetValue(key, out var current) && ReferenceEquals(list, current)
            && list.Count > 0 && list[0].Id == item.Id;
        void Pause(string reason)
        {
            if (!StillQueued()) return;
            list[0] = item with { PauseReason = reason };
            if (key == CurrentConvKey()) ShowNotice(reason, "warning");
        }

        try
        {
            RefreshQueueIfCurrent(key);
            if (PermissionsWithdrawn(item))
            {
                Pause("权限或工作目录已改变。点「改字」移回输入框，核对后再发。");
                return;
            }
            bool interrupt = explicitSend && item.PauseReason == null && key == CurrentConvKey() && IsCurrentRoomBusy();
            if (interrupt)
            {
                if (item.Epoch != CurrentEpoch)
                    throw new InvalidOperationException("上下文已更换，请将待发消息移回输入框后再发送。");
                var cancel = new JsonObject { ["room"] = item.Room, ["session"] = item.Session };
                if (_currentRun?["status"]?.ToString() is "running" or "waiting_pc" &&
                    _currentRun["id"]?.ToString() is string id) cancel["run"] = id;
                await Engine.PostAsync("/api/cancel", cancel);
            }

            string runId;
            var until = DateTime.UtcNow.AddSeconds(4.5);
            while (true)
            {
                if (!StillQueued()) return;
                try
                {
                    runId = await DispatchQueuedItemAsync(item, useCurrentRoomState: key == CurrentConvKey(), queued: true);
                    break;
                }
                catch (Exception ex) when (ex.Message.Contains("对方还在回复"))
                {
                    if (!interrupt)
                    {
                        // A busy response is safe to retry automatically only for a normal queued send.
                        if (explicitSend) Pause("上一条回复还没结束，请稍后重试。");
                        return;
                    }
                    if (DateTime.UtcNow >= until)
                    {
                        Pause("上一条回复还在收尾。消息已保留，请稍后重试。");
                        return;
                    }
                    await Task.Delay(150);
                }
                catch (Exception ex) when (ex.Message.Contains("上一回合包含本机工具结果"))
                {
                    if (!explicitSend || key != CurrentConvKey() || !PromptEnableCloudToolsContinuation())
                    {
                        Pause("需要确认是否带上本机工具结果。消息已保留，点重试继续。");
                        return;
                    }
                    if (!StillQueued() || key != CurrentConvKey() || PermissionsWithdrawn(item))
                    {
                        Pause("发送条件已改变，请检查权限后重试。");
                        return;
                    }
                    runId = await DispatchQueuedItemAsync(item with { AllowCloudTools = true },
                        useCurrentRoomState: key == CurrentConvKey());
                    break;
                }
            }

            if (StillQueued())
            {
                list.RemoveAt(0);
                if (list.Count == 0) _queuedByConv.Remove(key);
            }
            // Acknowledged messages must not go back into the queue if refreshing the view fails.
            try
            {
                if (key == CurrentConvKey())
                {
                    _starfield.TriggerWarp(explicitSend ? 1.05 : .85);
                    await AttachNewlyStartedRunAsync(runId, preserveReadingPosition: !explicitSend);
                }
                else await RefreshSidebarAsync();
            }
            catch
            {
                if (key == CurrentConvKey()) ShowNotice("消息已发送。暂时无法刷新，请重新打开话题。");
            }
        }
        catch (Exception ex)
        {
            if (ReceiptMayBeLost(ex))
            {
                item = item with { ReceiptUncertain = true };
                Pause(ReceiptWarning);
            }
            else Pause("消息已保留。" + ex.Message);
        }
        finally
        {
            _flushingConvKeys.Remove(key);
            RefreshQueueIfCurrent(key);
        }
    }
}
