// Compiled by desktop_offline.py only. All HTTP responses are in memory.
using System.IO;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using static AgyWorkbench.OfflineDesktopChecks;

namespace AgyWorkbench;

internal sealed class OfflineDesktopChecks : HttpMessageHandler
{
    internal static OfflineDesktopChecks Handler = null!;
    internal const string Group = "group:team", Private = "role:writer";
    internal readonly List<JsonObject> Posts = new();
    internal readonly TaskCompletionSource Resume = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal string? Block, Unexpected;
    internal bool Waiting, Running;
    internal int StatusReads;
    internal string? Cancelled;
    private string _case = "", _room = Group;
    private int _decisions;

    internal JsonObject Turn(string id = "original") => new()
    {
        ["id"] = id, ["room"] = _room, ["session"] = "main", ["epoch"] = 0,
        ["mode"] = _room == Group ? "group" : "chat", ["roles"] = new JsonArray("writer"),
        ["status"] = Running ? "running" : "done", ["prompt"] = "测试任务",
        ["result"] = Running ? "" : "测试回复", ["events"] = new JsonArray()
    };

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var uri = request.RequestUri!;
        var path = uri.AbsolutePath;
        var query = System.Web.HttpUtility.ParseQueryString(uri.Query);
        var body = request.Content == null ? null : JsonNode.Parse(await request.Content.ReadAsStringAsync(ct))!.AsObject();
        if (Block != null && Block == (body == null ? query["room"] : path))
        {
            Waiting = true;
            await Resume.Task; // Also exercise responses arriving after navigation.
        }
        static HttpResponseMessage Reply(JsonObject obj, int status = 200) =>
            new((HttpStatusCode)status) { Content = new StringContent(obj.ToJsonString(), Encoding.UTF8, "application/json") };
        switch (path)
        {
            case "/api/runs" when body == null:
                _room = query["room"]!;
                return Reply(new() { ["session"] = "main", ["epoch"] = 0, ["runs"] = new JsonArray(Turn()) });
            case "/api/runs":
                Posts.Add(body!);
                if (Posts.Count == 1)
                {
                    if (_case == "lost receipt") throw new HttpRequestException("模拟回执丢失");
                    if (_case == "server error") return Reply(new() { ["error"] = "服务出错" }, 503);
                    if (_case == "rejection") return Reply(new() { ["error"] = "输入有误" }, 400);
                }
                _room = body!["room"]!.ToString();
                Running = true;
                return Reply(new() { ["id"] = "accepted" });
            case "/api/run":
                if (Cancelled != null && query["id"] == Cancelled)
                {
                    if (++StatusReads == 1) return Reply(new() { ["error"] = "请重试" }, 503);
                    Running = false;
                }
                return Reply(Turn(query["id"]!));
            case "/api/cancel":
                Cancelled = body!["run"]?.ToString();
                return Reply(new() { ["ok"] = true });
            case "/api/approval":
                return ++_decisions == 1 ? Reply(new() { ["error"] = "请重试" }, 503) : Reply(new() { ["ok"] = true });
            case "/api/attachments":
                return Reply(new() { ["id"] = "doc", ["name"] = "模拟附件.txt", ["kind"] = "text" });
            case "/api/predict-next": return Reply(new());
            default: throw new InvalidOperationException(Unexpected = "Unexpected endpoint " + path);
        }
    }

    internal static void Expect(bool condition, string label)
    {
        if (!condition) throw new InvalidOperationException(label);
    }

    internal static async Task Until(Func<bool> ready)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!ready()) await Task.Delay(15, timeout.Token);
    }

    [DllImport("kernel32")] private static extern uint GetCurrentThreadId();
    [DllImport("user32")] private static extern IntPtr GetThreadDesktop(uint id);
    [DllImport("user32", CharSet = CharSet.Unicode)]
    private static extern bool GetUserObjectInformation(IntPtr obj, int index, StringBuilder value, int length, out int size);

    // Exercise the actual PCM buffer without opening a recording device.
    private static void CheckPttBuffer()
    {
        using var mic = new ContinuousVadMic();
        var frame = typeof(ContinuousVadMic).GetMethod("ProcessFrame",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .CreateDelegate<Action<byte[]>>(mic);
        var sample = Enumerable.Repeat((byte)31, 9600).ToArray(); // 300 ms mono PCM
        var ready = new List<byte[]>();
        mic.UtteranceReady += (wave, _) => ready.Add(wave);
        mic.Configure(false, true);
        mic.SetPttPressed(true);
        frame(sample);
        mic.ResetSpeechBuffer();
        frame(sample);
        mic.SetPttPressed(false);
        Expect(ready.Count == 0, "cancelled capture must not send");
        mic.SetPttPressed(true);
        frame(sample);
        mic.Configure(true, true);
        mic.Configure(false, true);
        frame(sample);
        mic.SetPttPressed(false);
        Expect(ready.Count == 0, "mute must discard capture");
        mic.SetPttPressed(true);
        frame(sample);
        mic.SetPttPressed(true);
        mic.SetPttPressed(false);
        mic.SetPttPressed(false);
        Expect(ready.Count == 1 && ready[0].Length == 44 + sample.Length &&
               ready[0].AsSpan(44).SequenceEqual(sample), "only a matching release sends one fresh turn");
    }

    [STAThread]
    public static int Main(string[] args)
    {
        var desktop = new StringBuilder(128);
        if (args.Length != 1 || !args[0].StartsWith("StarBotOffline") ||
            !GetUserObjectInformation(GetThreadDesktop(GetCurrentThreadId()), 2, desktop, 256, out _) ||
            desktop.ToString() != args[0]) return 2;
        var app = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.InstallThemeAwareControlTemplates();
        using var report = new StreamWriter("checks.txt") { AutoFlush = true };
        app.Startup += async (_, _) =>
        {
            try
            {
                CheckPttBuffer();
                report.WriteLine("PASS voice push-to-talk buffer");
            }
            catch (Exception e)
            {
                report.WriteLine($"FAIL voice push-to-talk buffer {e}");
                app.Shutdown(1);
                return;
            }
            foreach (var name in new[] { "lost receipt", "server error", "rejection", "permission revoked",
                         "queue collision", "slow upload", "stale switch", "group approval",
                         "quick prompts", "layout", "pending navigation", "motion", "harness hints", "composer permissions",
                         "voice interrupt", "voice stale", "voice hangup" })
            {
                try
                {
                    Handler = new() { _case = name, Running = name is "permission revoked" or "queue collision" or "voice interrupt" };
                    using var engine = new EngineClient(Path.GetFullPath(name));
                    var window = new MainWindow(engine, isAutoTest: true) { ShowActivated = false, Width = 940, Height = 670 };
                    window.Show();
                    await window.CheckOfflineAsync(name, Handler);
                    Expect(Handler.Unexpected == null, Handler.Unexpected ?? "");
                    window.Close();
                    report.WriteLine("PASS " + name);
                }
                catch (Exception e)
                {
                    report.WriteLine($"FAIL {name} {e}");
                    app.Shutdown(1);
                    return;
                }
            }
            app.Shutdown(0);
        };
        return app.Run();
    }
}

public sealed partial class MainWindow
{
    internal async Task CheckOfflineAsync(string test, OfflineDesktopChecks server)
    {
        static IEnumerable<T> Find<T>(DependencyObject root) where T : DependencyObject
        {
            if (root is T value) yield return value;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
                foreach (var child in Find<T>(VisualTreeHelper.GetChild(root, i))) yield return child;
        }
        Button ActionButton(string label)
        {
            UpdateLayout();
            return Find<Button>(this).Single(b => b.IsVisible && b.Content?.ToString() == label);
        }
        void Click(string label)
        {
            var button = ActionButton(label);
            Expect(button.IsEnabled, label);
            button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        }

        _roles = new JsonArray(new JsonObject { ["id"] = "writer", ["name"] = "写作", ["provider"] = "demo" });
        _groups = new JsonArray(new JsonObject { ["id"] = "team", ["name"] = "测试组", ["members"] = new JsonArray("writer") });
        bool voice = test.StartsWith("voice ");
        string room = voice ? Private : Group;
        Expect(await TryOpenConversationAsync(room), "initial room");
        _promptInput.Text = "待发草稿";
        if (test == "composer permissions")
        {
            Expect(!_webSearchEnabled && !_computerUseEnabled, "permissions start disabled");
            string hint = _promptPlaceholder.Text;
            foreach (bool web in new[] { true, false })
            foreach (bool computer in new[] { true, false })
            {
                _webSearchEnabled = web;
                _computerUseEnabled = computer;
                UpdateScopeUi();
                Expect(_activeCapsRow.Visibility == Visibility.Collapsed && _activeCapsRow.Children.Count == 0,
                    "no permission chips or blank line");
                Expect(_promptPlaceholder.Text == hint && _promptInput.Text == "待发草稿", "stable composer");
                Expect(_webSearchEnabled == web && _computerUseEnabled == computer, "permissions unchanged");
            }
            _webSearchEnabled = _computerUseEnabled = true;
            await OpenConversationAsync(Private);
            Expect(_activeCapsRow.Visibility == Visibility.Collapsed && _webSearchEnabled && _computerUseEnabled,
                "permissions survive navigation without chips");
            ActiveMode = "fanout";
            UpdateScopeUi();
            Expect(_activeCapsRow.Visibility == Visibility.Visible && _activeCapsRow.Children.Count == 1,
                "retain the collaboration mode control");
            Expect(server.Posts.Count == 0, "never submit on permission change");
            return;
        }
        if (test == "harness hints")
        {
            Expect(HarnessHistoryHint("DeepSeek Harness 需要登录，请先在官方客户端登录，再重试本轮。")?.Contains("误判") == true,
                "explain legacy sign-in failure");
            Expect(HarnessHistoryHint("当前 DeepSeek Harness 入口不支持指定工作区。")?.Contains("工作区") == true,
                "explain legacy workspace failure");
            Expect(HarnessHistoryHint("DeepSeek Harness 本地服务返回 HTTP 401。")?.Contains("服务") == true,
                "separate local service authorization");
            Expect(HarnessHistoryHint("DeepSeek Harness 未能使用已保存的账号授权。") == null, "avoid stale hints");
            return;
        }
        if (test == "quick prompts")
        {
            FillHeroQuickPrompt("审查：");
            FillHeroQuickPrompt("调研：");
            Expect(_promptInput.Text == "调研：待发草稿", "replace prefix only");
            _promptInput.Undo();
            Expect(_promptInput.Text == "审查：待发草稿", "undo prompt");
            await OpenConversationAsync(Private);
            _promptInput.Text = "另一条";
            FillHeroQuickPrompt("检查：");
            await OpenConversationAsync(Group);
            FillHeroQuickPrompt("阅读：");
            Expect(_promptInput.Text == "阅读：待发草稿", "preserve group draft");
            await OpenConversationAsync(Private);
            FillHeroQuickPrompt("对比：");
            Expect(_promptInput.Text == "对比：另一条" && _promptInput.CaretIndex == _promptInput.Text.Length,
                "preserve private draft");
            Expect(server.Posts.Count == 0, "prompt must not submit");
            return;
        }
        if (test == "layout")
        {
            Expect(_directoryTab == "groups", "active group directory");
            for (int i = 0; i < 31; ++i) ToggleSidebar();
            Expect(!_sidebarSurface.IsHitTestVisible && _sidebarCol.Width.Value == 0, "collapsed sidebar");
            ToggleSidebar();
            Expect(_sidebarSurface.IsHitTestVisible && _sidebarCol.Width.Value == SidebarWidth, "restore sidebar");
            _cloudPcMode = true;
            FitCloudWorkspace();
            Expect(_floatingSidebar && _sidebarCol.Width.Value == 0 && _sidebarVisible, "narrow split");
            ToggleSidebar();
            Expect(_sidebarSurface.IsHitTestVisible && _sidebarCol.Width.Value == 0, "overlay sidebar");
            _cloudPcMode = false;
            FitCloudWorkspace();
            Expect(!_floatingSidebar && _sidebarCol.Width.Value == SidebarWidth, "exit split");
            return;
        }
        if (test == "pending navigation")
        {
            server.Block = Private;
            var navigation = OpenConversationAsync(Private);
            await Until(() => server.Waiting && _openingRoom.Visibility == Visibility.Visible);
            await SendCurrentAsync();
            Expect(server.Posts.Count == 0 && _promptInput.Text == "待发草稿", "prevent wrong room");
            server.Resume.SetResult();
            await navigation;
            Expect(CurrentView == Private && _openingRoom.Visibility == Visibility.Collapsed, "settled navigation");
            await OpenConversationAsync(Group);
            Expect(_promptInput.Text == "待发草稿", "draft after navigation");
            return;
        }
        if (test == "motion")
        {
            var block = new TextBlock();
            UiMotion.AttachShimmerText(block);
            for (int i = 0; i < 100; ++i) UiMotion.SetShimmer(block, true);
            UiMotion.SetShimmer(block, false);
            Expect(ReferenceEquals(block.Foreground, UiTheme.InkMuted), "finished thought");
            var box = UiTheme.CreateInputBox("搜索");
            box.ApplyTemplate();
            var hint = (TextBlock)box.Template.FindName("ph", box);
            Expect(hint.Text == "搜索" && hint.Visibility == Visibility.Visible, "input hint");
            box.Text = "文档";
            Expect(hint.Visibility == Visibility.Collapsed, "no overlapping hint");
            return;
        }
        if (voice)
        {
            Expect(VoiceEngine == null && _micRecorder == null, "audio must be absent");
            var caller = ResolveVoiceCallerProfileOnUi();
            if (test == "voice stale") await OpenConversationAsync(Group);
            bool stopped = false;
            try
            {
                await SubmitNativeVoiceTurnOnUiAsync(caller, "合成文字", true, new CancellationToken(test == "voice hangup"));
            }
            catch (InvalidOperationException) when (test == "voice stale") { stopped = true; }
            catch (OperationCanceledException) when (test == "voice hangup") { stopped = true; }
            if (test == "voice interrupt")
                Expect(server.Cancelled == "original" && server.StatusReads == 2 &&
                       server.Posts.Single()["voice_mode"]?.GetValue<bool>() == true, "wait for terminal state");
            else Expect(stopped && server.Posts.Count == 0 && server.Cancelled == null, "stale voice action");
            return;
        }
        if (test == "group approval")
        {
            server.Running = true;
            var run = server.Turn();
            run["approval"] = new JsonObject { ["id"] = "ask", ["label"] = "模拟操作" };
            SimulateStreamRunUpdateForTest(run);
            server.Block = "/api/approval";
            Click("批准一次");
            await Until(() => server.Waiting);
            SimulateStreamRunUpdateForTest((JsonObject)run.DeepClone());
            Expect(!ActionButton("批准一次").IsEnabled, "approval duplicate");
            server.Resume.SetResult();
            await Until(() => ActionButton("批准一次").IsEnabled);
            Click("批准一次");
            await Until(() => _currentRun?["approval"] == null);
            UpdateLayout();
            Expect(!Find<Button>(this).Any(b => b.IsVisible && b.Content?.ToString() == "批准一次"), "stale approval");
            return;
        }
        _selectedMentions.Add("writer");
        if (test == "slow upload") server.Block = "/api/attachments";
        var upload = UploadAndStageAttachmentAsync("模拟附件.txt", "text/plain", new byte[] { 65 }, PendingAttachments);
        if (test == "slow upload")
        {
            await Until(() => server.Waiting);
            await SendCurrentAsync();
            Expect(server.Posts.Count == 0, "sent without file");
            await OpenConversationAsync(Private);
            _promptInput.Text = "独立提问";
            await SendCurrentAsync();
            Expect(server.Posts.Single()["room"]?.ToString() == Private, "unrelated room blocked");
            server.Resume.SetResult();
            await upload;
            Expect(PendingAttachments.Count == 0, "file crossed rooms");
            await OpenConversationAsync(Group);
        }
        await upload;
        if (test == "stale switch")
        {
            server.Block = "role:other";
            var stale = OpenConversationAsync(server.Block);
            await Until(() => server.Waiting);
            await OpenConversationAsync(Private);
            server.Resume.SetResult();
            await stale;
            Expect(CurrentView == Private && _promptInput.Text == "" && PendingAttachments.Count == 0, "stale room");
            await OpenConversationAsync(Group);
        }
        bool DraftIntact() => _promptInput.Text == "待发草稿" && _selectedMentions.Contains("writer") &&
                              PendingAttachments.Single().Id == "doc";
        if (test is "slow upload" or "stale switch")
        {
            Expect(DraftIntact(), "draft, mention or file lost");
            return;
        }
        var edit = Find<CheckBox>(_toolsHubPopup.Child).Single(c => AutomationProperties.GetName(c) == "允许读写工作目录");
        if (test == "permission revoked") edit.IsChecked = true;
        await SendCurrentAsync();
        if (test == "rejection")
        {
            Expect(server.Posts.Count == 1 && CurrentQueueCount() == 0 && DraftIntact() &&
                   _sendBtn.IsEnabled, "400 must keep editable draft");
            return;
        }
        Expect(CurrentQueueCount() == 1 && PendingAttachments.Count == 0, "missing queued item");
        if (test is "queue collision" or "permission revoked")
        {
            server.Running = false;
            await OpenConversationAsync(Group);
            if (test == "queue collision")
            {
                server.Block = "/api/runs";
                var flush = TryFlushQueuedMessagesAsync();
                await Until(() => server.Waiting);
                _promptInput.Text = "第二条";
                await SendCurrentAsync(interrupt: true);
                server.Resume.SetResult();
                await flush;
                Expect(server.Posts.Count == 1 && _promptInput.Text == "第二条", "second draft lost");
                return;
            }
            edit.IsChecked = false;
            await TryFlushQueuedMessagesAsync();
            Click("重试");
            Expect(server.Posts.Count == 0, "revoked permissions reused");
            Click("改字");
            await SendCurrentAsync();
            Expect(server.Posts.Single()["allow_workspace_edits"]?.GetValue<bool>() == false, "edit still enabled");
            return;
        }
        await TryFlushQueuedMessagesAsync();
        Expect(server.Posts.Count == 1, "uncertain message automatically repeated");
        Click("重试");
        await Until(() => CurrentQueueCount() == 0);
        Expect(server.Posts.Count == 2 && server.Posts[0]["request_id"] is JsonValue id &&
               id.ToString() == server.Posts[1]["request_id"]?.ToString() &&
               server.Posts[1]["attachments"]?[0]?.ToString() == "doc", "retry changed identity or attachment");
    }
}
