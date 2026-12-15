using System.Buffers.Text;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AgyWorkbench;

public sealed class EngineClient : IDisposable
{
    private Process? _backendProcess;
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(45) };
    public int Port { get; private set; }
    public string Token { get; private set; } = "";
    public string DataDir { get; }

    public EngineClient(string dataDir)
    {
        DataDir = Path.GetFullPath(dataDir);
        Directory.CreateDirectory(DataDir);
    }

    public async Task StartAsync(CancellationToken cancel = default)
    {
        string engineExe = await Task.Run(ResolveOrExtractEngineExe, cancel).ConfigureAwait(false);
        cancel.ThrowIfCancellationRequested();
        ProcessStartInfo psi;
        if (!string.IsNullOrEmpty(engineExe) && File.Exists(engineExe))
        {
            psi = new ProcessStartInfo
            {
                FileName = engineExe,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
            };
            psi.ArgumentList.Add("--data-dir");
            psi.ArgumentList.Add(DataDir);
        }
        else
        {
            string scriptPath = FindDevNativeEngineScript();
            psi = new ProcessStartInfo
            {
                FileName = "python",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                WorkingDirectory = Path.GetDirectoryName(scriptPath) ?? AppContext.BaseDirectory,
            };
            psi.ArgumentList.Add("-B");
            psi.ArgumentList.Add(scriptPath);
            psi.ArgumentList.Add("--data-dir");
            psi.ArgumentList.Add(DataDir);
        }

        var process = Process.Start(psi) ?? throw new InvalidOperationException("无法启动工作台本地服务进程。");
        _backendProcess = process;
        // Drain stderr before waiting for stdout. Import warnings can fill the Windows pipe at startup.
        var diagnostics = DrainPipeAsync(process.StandardError, keepTail: true);
        try
        {
            string? line = await process.StandardOutput.ReadLineAsync()
                .WaitAsync(TimeSpan.FromSeconds(90), cancel).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(line))
            {
                string tail = await diagnostics.WaitAsync(TimeSpan.FromSeconds(2), cancel).ConfigureAwait(false);
                throw new InvalidOperationException(string.IsNullOrWhiteSpace(tail)
                    ? "本地服务在启动完成前退出，请检查运行文件和磁盘空间。"
                    : $"本地服务启动失败。\n{tail.Trim()}");
            }
            _ = DrainPipeAsync(process.StandardOutput);
            var boot = JsonNode.Parse(line) as JsonObject;
            if (boot?["port"] is not JsonValue portValue || !portValue.TryGetValue<int>(out int port) ||
                port is < 1 or > 65535 || boot["token"] is not JsonValue tokenValue ||
                !tokenValue.TryGetValue<string>(out string? token) || string.IsNullOrWhiteSpace(token))
                throw new InvalidOperationException("本地服务没有返回有效的端口和连接凭据，请重新打开星穹小伴。");
            Port = port;
            Token = token;
            _http.BaseAddress = new Uri($"http://127.0.0.1:{Port}");
            _http.DefaultRequestHeaders.Remove("X-Workbench-Token");
            _http.DefaultRequestHeaders.Add("X-Workbench-Token", Token);
        }
        catch (TimeoutException ex)
        {
            throw new InvalidOperationException("等待本地服务启动超时。请检查磁盘空间和运行文件后重试。", ex);
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException("本地服务返回了无法识别的启动信息。", ex);
        }
    }

    private static async Task<string> DrainPipeAsync(StreamReader reader, bool keepTail = false)
    {
        var buffer = new char[4096];
        var tail = keepTail ? new StringBuilder(1536) : null;
        try
        {
            int n;
            while ((n = await reader.ReadAsync(buffer.AsMemory()).ConfigureAwait(false)) != 0)
            {
                if (tail == null) continue;
                tail.Append(buffer, 0, n);
                if (tail.Length > 1536) tail.Remove(0, tail.Length - 1536);
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }
        return tail?.ToString() ?? "";
    }

    private string ResolveOrExtractEngineExe()
    {
        string sideBySide = Path.Combine(AppContext.BaseDirectory, "agy-engine.exe");
        if (File.Exists(sideBySide)) return sideBySide;

        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("agy-engine.exe");
        if (stream == null) return "";

        using var sha = SHA256.Create();
        byte[] hashBytes = sha.ComputeHash(stream);
        string hashHex = Convert.ToHexString(hashBytes)[..16].ToLowerInvariant();
        stream.Position = 0;

        string binDir = Path.Combine(DataDir, "runtime");
        Directory.CreateDirectory(binDir);
        string target = Path.Combine(binDir, $"agy-engine-{hashHex}.exe");
        if (File.Exists(target))
        {
            using var existing = File.OpenRead(target);
            if (existing.Length == stream.Length && SHA256.HashData(existing).AsSpan().SequenceEqual(hashBytes))
                return target;
        }
        string tempFile = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var fs = File.Create(tempFile)) stream.CopyTo(fs);
            File.Move(tempFile, target, overwrite: true);
        }
        finally
        {
            try { File.Delete(tempFile); } catch (IOException) { }
        }
        return target;
    }

    private static string FindDevNativeEngineScript()
    {
        string? cur = AppContext.BaseDirectory;
        for (int i = 0; i < 7 && !string.IsNullOrEmpty(cur); i++)
        {
            string candidate = Path.Combine(cur, "native_engine.py");
            if (File.Exists(candidate)) return candidate;
            cur = Directory.GetParent(cur)?.FullName;
        }
        throw new FileNotFoundException("找不到 native_engine.py 或内置 agy-engine.exe。");
    }

    public async Task<JsonObject> GetAsync(string path, CancellationToken cancel = default)
    {
        using var resp = await _http.GetAsync(path, cancel).ConfigureAwait(false);
        string raw = await resp.Content.ReadAsStringAsync(cancel).ConfigureAwait(false);
        cancel.ThrowIfCancellationRequested();
        var obj = SafeParseObject(raw);
        if (!resp.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(obj["error"]?.GetValue<string>() ?? $"请求失败 ({(int)resp.StatusCode})");
        }
        return obj;
    }

    public async Task<JsonObject> PostAsync(string path, object payload)
    {
        string json = payload is JsonNode node ? node.ToJsonString() : JsonSerializer.Serialize(payload);
        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        return await SendJsonContentAsync(path, content).ConfigureAwait(false);
    }

    private async Task<JsonObject> SendJsonContentAsync(string path, HttpContent content)
    {
        using var resp = await _http.PostAsync(path, content).ConfigureAwait(false);
        string raw = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
        var obj = SafeParseObject(raw);
        if (!resp.IsSuccessStatusCode)
        {
            string error = obj["error"]?.GetValue<string>() ?? $"操作失败 ({(int)resp.StatusCode})";
            if (path == "/api/runs" && (int)resp.StatusCode >= 500)
                throw new HttpRequestException(error, null, resp.StatusCode);
            throw new InvalidOperationException(error);
        }
        return obj;
    }

    public async Task<byte[]> GetBytesAsync(string path)
    {
        using var resp = await _http.GetAsync(path);
        if (!resp.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"资源读取失败 ({(int)resp.StatusCode})");
        }
        return await resp.Content.ReadAsByteArrayAsync();
    }

    /// <summary>订阅本地引擎的 SSE 实时事件流（用于 P2P 群聊流式回复与在线状态即时刷新）。</summary>
    public async Task StreamSseAsync(string path, Action<JsonObject> onEvent, CancellationToken cancel)
    {
        using var sseHttp = new HttpClient
        {
            BaseAddress = _http.BaseAddress,
            Timeout = Timeout.InfiniteTimeSpan,
        };
        sseHttp.DefaultRequestHeaders.Add("X-Workbench-Token", Token);
        using var req = new HttpRequestMessage(HttpMethod.Get, path);
        using var resp = await sseHttp.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cancel).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        await using var stream = await resp.Content.ReadAsStreamAsync(cancel).ConfigureAwait(false);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        while (!cancel.IsCancellationRequested)
        {
            string? line = await reader.ReadLineAsync(cancel).ConfigureAwait(false);
            if (line == null) break;
            if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
            string payload = line[5..].Trim();
            if (string.IsNullOrEmpty(payload)) continue;
            try
            {
                if (JsonNode.Parse(payload) is JsonObject obj)
                {
                    onEvent(obj);
                }
            }
            catch { }
        }
    }

    public async Task<JsonObject> UploadAttachmentAsync(string fileName, string mime, byte[] rawBytes)
    {
        using var content = new AttachmentContent(fileName, mime, rawBytes);
        var meta = await SendJsonContentAsync("/api/attachments", content).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(meta["id"]?.ToString()))
            throw new IOException("没有收到附件编号，请重新添加这个文件。");
        return meta;
    }

    // Preserve the existing JSON wire format without constructing two large UTF-16 strings
    // and a UTF-8 copy. The local HTTP server requires a known Content-Length.
    private sealed class AttachmentContent : HttpContent
    {
        private const int BlockSize = 48 * 1024; // Multiple of 3, so padding only occurs at EOF.
        private static readonly byte[] Suffix = "\"}"u8.ToArray();
        private readonly byte[] _prefix;
        private readonly byte[] _data;

        internal AttachmentContent(string name, string mime, byte[] data)
        {
            _data = data;
            _prefix = Encoding.UTF8.GetBytes("{\"name\":" + JsonSerializer.Serialize(name) +
                ",\"mime\":" + JsonSerializer.Serialize(mime) + ",\"data_b64\":\"");
            Headers.ContentType = new("application/json") { CharSet = "utf-8" };
        }

        protected override bool TryComputeLength(out long length)
        {
            length = _prefix.Length + ((_data.LongLength + 2) / 3 * 4) + Suffix.Length;
            return true;
        }

        protected override Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context) =>
            SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override async Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context, CancellationToken ct)
        {
            await stream.WriteAsync(_prefix, ct).ConfigureAwait(false);
            byte[] output = new byte[Base64.GetMaxEncodedToUtf8Length(Math.Min(BlockSize, _data.Length))];
            for (int pos = 0; pos < _data.Length; pos += BlockSize)
            {
                int size = Math.Min(BlockSize, _data.Length - pos);
                Base64.EncodeToUtf8(_data.AsSpan(pos, size), output, out _, out int written);
                await stream.WriteAsync(output.AsMemory(0, written), ct).ConfigureAwait(false);
            }
            await stream.WriteAsync(Suffix, ct).ConfigureAwait(false);
        }
    }

    private static JsonObject SafeParseObject(string raw)
    {
        try
        {
            return JsonNode.Parse(raw)?.AsObject() ?? new JsonObject();
        }
        catch
        {
            return new JsonObject { ["error"] = string.IsNullOrWhiteSpace(raw) ? "空响应" : raw };
        }
    }

    public void Dispose()
    {
        try { _http.Dispose(); } catch { }
        if (_backendProcess != null)
        {
            try
            {
                _backendProcess.StandardInput.Close();
                if (!_backendProcess.WaitForExit(2500))
                {
                    _backendProcess.Kill(entireProcessTree: true);
                }
            }
            catch { }
            finally
            {
                _backendProcess.Dispose();
                _backendProcess = null;
            }
        }
    }
}
