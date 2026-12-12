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

    public async Task StartAsync()
    {
        string engineExe = ResolveOrExtractEngineExe();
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

        _backendProcess = Process.Start(psi) ?? throw new InvalidOperationException("无法启动工作台本地服务进程。");
        string? line = await _backendProcess.StandardOutput.ReadLineAsync();
        if (string.IsNullOrWhiteSpace(line))
        {
            string err = await _backendProcess.StandardError.ReadToEndAsync();
            throw new InvalidOperationException("本地服务未返回握手信息：" + err);
        }
        _ = Task.Run(async () =>
        {
            try
            {
                while (await _backendProcess.StandardOutput.ReadLineAsync() != null) { }
            }
            catch { }
        });
        // 持续异步排空 StandardError，彻底杜绝长对话期间日志写满 Windows 4KB 管道缓冲导致后端引擎死锁
        _ = Task.Run(async () =>
        {
            try
            {
                while (await _backendProcess.StandardError.ReadLineAsync() != null) { }
            }
            catch { }
        });

        var boot = JsonNode.Parse(line)?.AsObject() ?? throw new InvalidOperationException("本地服务握手格式无效。");
        Port = boot["port"]?.GetValue<int>() ?? throw new InvalidOperationException("端口无效。");
        Token = boot["token"]?.GetValue<string>() ?? "";
        _http.BaseAddress = new Uri($"http://127.0.0.1:{Port}");
        _http.DefaultRequestHeaders.Remove("X-Workbench-Token");
        _http.DefaultRequestHeaders.Add("X-Workbench-Token", Token);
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
        if (!File.Exists(target))
        {
            string tempFile = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
            using (var fs = File.Create(tempFile))
            {
                stream.CopyTo(fs);
            }
            try { File.Move(tempFile, target, overwrite: true); }
            catch { if (File.Exists(tempFile)) File.Delete(tempFile); }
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
        using var resp = await _http.PostAsync(path, content);
        string raw = await resp.Content.ReadAsStringAsync();
        var obj = SafeParseObject(raw);
        if (!resp.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(obj["error"]?.GetValue<string>() ?? $"操作失败 ({(int)resp.StatusCode})");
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

    public Task<JsonObject> UploadAttachmentAsync(string fileName, string mime, byte[] rawBytes)
    {
        return PostAsync("/api/attachments", new JsonObject
        {
            ["name"] = fileName,
            ["mime"] = mime,
            ["data_b64"] = Convert.ToBase64String(rawBytes),
        });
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
