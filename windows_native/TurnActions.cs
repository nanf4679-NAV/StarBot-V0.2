using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Media.Imaging;

namespace AgyWorkbench;

public sealed partial class MainWindow
{
    private readonly HashSet<string> _submitting = new();

    private bool InCurrentContext(JsonObject run) =>
        CurrentView != "machine" && run["room"]?.ToString() == CurrentView &&
        (run["session"]?.ToString() ?? "main") == CurrentSession &&
        (run["epoch"]?.GetValue<int>() ?? 0) == CurrentEpoch;

    private static bool WasInterrupted(JsonObject run) =>
        run["events"] is JsonArray events && events.OfType<JsonObject>().Any(e => e["phase"]?.ToString() == "interrupted");

    // Keep already displayed ancestors in step with the durable link created by Store.finish.
    private void ReflectCompletedRetry(JsonObject run)
    {
        if (run["status"]?.ToString() != "done" || run["deferred_payload"] is not JsonObject meta ||
            meta["retry_member"]?.ToString() is not string member || run["id"]?.ToString() is not string rid)
            return;
        var seen = new HashSet<string> { rid };
        while (meta["retry_of"]?.ToString() is string source && seen.Add(source))
        {
            var parent = _conversationRuns.FirstOrDefault(r => r["id"]?.ToString() == source);
            if (parent?["events"] is not JsonArray events || parent["status"]?.ToString() is not ("failed" or "partial")) break;
            if (events.OfType<JsonObject>().Any(ev => ev["role"]?.ToString() == member &&
                ev["phase"]?.ToString() is "group" or "member_recovered")) break;
            events.Add(new JsonObject { ["phase"] = "member_recovered", ["role"] = member, ["text"] = rid });
            _renderedTurns.Remove(source);
            if (parent["deferred_payload"] is not JsonObject next || next["retry_member"]?.ToString() != member) break;
            meta = next;
        }
        _inboxRefreshAt = DateTime.MinValue;
    }

    private void RestoreTurnDraft(JsonObject run)
    {
        if (!InCurrentContext(run))
        {
            ShowNotice("这条消息属于之前的上下文。可以复制文字后重新编辑。");
            return;
        }
        if (_uploadsInFlight.ContainsKey(PendingAttachments) || _submitting.Contains(CurrentConvKey()))
        {
            ShowNotice("这条消息还在处理，请稍后再恢复草稿。");
            return;
        }
        string text = run["prompt"]?.ToString() ?? "";
        var files = new List<PendingAttachment>();
        if (run["attachments"] is JsonArray attachments)
        {
            foreach (var att in attachments.OfType<JsonObject>())
            {
                string id = att["id"]?.ToString() ?? "";
                if (id.Length == 0 || files.Count >= 4)
                {
                    ShowNotice("原附件无法完整恢复，请复制文字并重新添加附件。");
                    return;
                }
                files.Add(new PendingAttachment(id, att["name"]?.ToString() ?? "附件",
                    att["kind"]?.ToString() ?? "text", att["mime"]?.ToString() ?? "",
                    att["size_label"]?.ToString() ?? "", att["note"]?.ToString() ?? "",
                    _attachmentImageCache.GetValueOrDefault(id), _attachmentBytesCache.GetValueOrDefault(id),
                    att["local_path"]?.ToString() ?? ""));
            }
        }
        if ((_promptInput.Text.Length != 0 || PendingAttachments.Count > 0 || _selectedMentions.Count > 0)
            && !StarryDialogChrome.Confirm(this, "替换当前草稿？",
                "输入框里的文字、附件和点名会被原消息替换。替换后可以继续编辑。", confirmLabel: "替换草稿", isDanger: true))
            return;
        if (!InCurrentContext(run)) return;
        _attachmentsByConversation[CurrentConvKey()] = files;
        _selectedMentions.Clear();
        UpdateHeaderAndMentions();
        _promptInput.Text = text;
        _promptInput.CaretIndex = text.Length;
        RenderPendingAttachments();
        UpdateSendEnabled();
        _promptInput.Focus();
        if (WasInterrupted(run)) ShowNotice("已恢复到输入框。发送前请检查之前的操作，以免重复执行。");
    }

    private async Task RegenerateRunAsync(JsonObject run, bool forceFlagship = false, string? retryMember = null)
    {
        if (!InCurrentContext(run))
        {
            ShowNotice("上下文已更换，请在当前话题中重新提问。");
            return;
        }
        string key = CurrentConvKey();
        if (IsCurrentRoomBusy() || CurrentQueueCount() > 0 || _flushingConvKeys.Contains(key) || !_submitting.Add(key))
        {
            ShowNotice("这个话题还有任务未完成。");
            return;
        }
        try
        {
            var meta = run["deferred_payload"] as JsonObject;
            if ((WasInterrupted(run) || meta?["allow_edits"]?.GetValue<bool>() == true ||
                meta?["computer_use"]?.GetValue<bool>() == true || _allowEditsCheck.IsChecked == true || _computerUseEnabled)
                && !StarryDialogChrome.Confirm(this, "确认重新执行？",
                    "上一次可能已经改过文件或执行过操作。请先核对记录，避免重复执行。"
                    + (retryMember == null ? "" : "\n这次只会请求" + FriendlyRoleName(retryMember) + "回复。"),
                    confirmLabel: "确认重试", isDanger: false))
                return;
            if (!InCurrentContext(run)) return;
            await SubmitRetryAsync(run, false, forceFlagship, retryMember);
        }
        finally
        {
            _submitting.Remove(key);
            if (key == CurrentConvKey()) UpdateSendEnabled();
        }
    }

    // Retain a bounded set of decoded previews. Visible images and unsent drafts own their own references.
    private readonly Queue<string> _imageOrder = new();
    private long _cachedPreviewBytes;
    private const long MaxPreviewBytes = 48 * 1024 * 1024;
    private static long PreviewCost(BitmapImage image, byte[] bytes) =>
        bytes.LongLength + (long)image.PixelWidth * image.PixelHeight * Math.Max(4, (image.Format.BitsPerPixel + 7) / 8);

    private void RememberPreview(string id, BitmapImage image, byte[] bytes)
    {
        if (_attachmentImageCache.ContainsKey(id)) return;
        long size = PreviewCost(image, bytes);
        if (size > MaxPreviewBytes) return;
        while (_imageOrder.Count > 0 && (_imageOrder.Count >= 48 || _cachedPreviewBytes + size > MaxPreviewBytes))
        {
            string old = _imageOrder.Dequeue();
            _cachedPreviewBytes -= PreviewCost(_attachmentImageCache[old], _attachmentBytesCache[old]);
            _attachmentImageCache.Remove(old);
            _attachmentBytesCache.Remove(old);
        }
        _imageOrder.Enqueue(id);
        _attachmentImageCache[id] = image;
        _attachmentBytesCache[id] = bytes;
        _cachedPreviewBytes += size;
    }
}
