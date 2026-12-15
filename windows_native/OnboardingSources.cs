using System.IO;
using System.Net.Http;
using System.Text.Json.Nodes;

namespace AgyWorkbench;

// Only file discovery and the loopback model list belong here. Never launch a CLI,
// inspect login data, or make a paid request while the welcome screen is open.
internal static class OnboardingSources
{
    internal sealed record Cli(string Id, string Name, string Site, string Install, string Login);
    internal static readonly Cli[] Tools =
    {
        new("deepseek_harness", "DeepSeek Harness", "https://github.com/deepseek-ai/deepseek-harness",
            "npm install -g @deepseek-ai/dsh", "npx @deepseek-ai/dsh web"),
        new("claude_code", "Claude Code", "https://docs.anthropic.com/en/docs/claude-code/overview",
            "npm install -g @anthropic-ai/claude-code", "claude login"),
        new("codex", "OpenAI Codex", "https://github.com/openai/codex",
            "npm install -g @openai/codex", "codex login"),
        new("acp", "Antigravity", "https://antigravity.google", "", "agy login"),
    };

    internal sealed record Api(string Id, string Name, string Endpoint, string Model, string Site, string KeyEnv);
    internal static readonly Api[] Platforms =
    {
        new("siliconflow", "硅基流动", "https://api.siliconflow.cn/v1", "deepseek-ai/DeepSeek-V3",
            "https://cloud.siliconflow.cn/i/DeG8SDq5", "SILICONFLOW_API_KEY"),
        new("zhipu", "智谱 AI", "https://open.bigmodel.cn/api/paas/v4", "glm-4-flash",
            "https://open.bigmodel.cn/usercenter/apikeys", "ZHIPUAI_API_KEY"),
        new("deepseek", "DeepSeek", "https://api.deepseek.com/v1", "deepseek-chat",
            "https://platform.deepseek.com/api_keys", "DEEPSEEK_API_KEY"),
        new("bailian", "阿里云百炼", "https://dashscope.aliyuncs.com/compatible-mode/v1", "qwen-plus",
            "https://bailian.console.aliyun.com/?apiKey=1", "DASHSCOPE_API_KEY"),
        new("volcengine", "火山方舟 · 豆包", "https://ark.cn-beijing.volces.com/api/v3", "doubao-1-5-pro-32k-250115",
            "https://console.volcengine.com/ark/region:ark+cn-beijing/apiKey", "ARK_API_KEY"),
        new("moonshot", "月之暗面 · Kimi", "https://api.moonshot.cn/v1", "kimi-k2-0905-preview",
            "https://platform.moonshot.cn/console/api-keys", "MOONSHOT_API_KEY"),
        new("gemini_official", "Google Gemini", "https://generativelanguage.googleapis.com/v1beta/openai", "gemini-2.5-flash",
            "https://aistudio.google.com/apikey", "GEMINI_API_KEY"),
        new("openai_official", "OpenAI", "https://api.openai.com/v1", "gpt-4.1-mini",
            "https://platform.openai.com/api-keys", "OPENAI_API_KEY"),
    };

    private static readonly string[] Extensions = { ".exe", ".cmd", ".bat", ".com" };

    internal static bool IsInstalled(string provider)
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var paths = (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(p => p.Trim('"')).Where(IsLocalPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var extra = new[] { Path.Combine(roaming, "npm"), Path.Combine(home, ".local", "bin"),
            Path.Combine(local, "Programs", "claude-code") }.Where(IsLocalPath);

        bool Present(string name, IEnumerable<string> directories)
        {
            if (name.Length == 0) return false;
            var extension = Path.GetExtension(name);
            if (extension.Length != 0 && !Extensions.Contains(extension, StringComparer.OrdinalIgnoreCase))
                return false;
            string[] suffixes = extension.Length == 0 ? Extensions : new[] { "" };
            if (Path.IsPathFullyQualified(name))
                return IsLocalPath(name) && suffixes.Any(ext => File.Exists(name + ext));
            if (name.IndexOfAny(Path.GetInvalidFileNameChars()) != -1) return false;
            return directories.Any(dir => suffixes.Any(ext => File.Exists(Path.Combine(dir, name + ext))));
        }
        string Setting(string key) => Environment.GetEnvironmentVariable(key)?.Trim().Trim('"') ?? "";

        switch (provider)
        {
            case "codex":
                var path = Setting("AGY_CODEX_CLI");
                if (path.Length == 0) path = Setting("CODEX_CLI");
                if (path.Length > 0) return Present(path, paths);
                if (Present("codex.exe", paths)) return true;
                var bin = Path.Combine(local, "OpenAI", "Codex", "bin");
                try
                {
                    if (IsLocalPath(bin) && Directory.Exists(bin) &&
                        Present("codex.exe", Directory.EnumerateDirectories(bin))) return true;
                }
                catch (Exception ex) when (ex is UnauthorizedAccessException or IOException) { }
                return Present("codex.cmd", paths.Append(Path.Combine(roaming, "npm")).Where(IsLocalPath));
            case "acp":
                var agy = Setting("AGY_CLI");
                if (agy.Length > 0) return Present(agy, paths);
                // The ACP process is launched by the agy command. An editor alone is insufficient.
                return Present("agy", paths);
            case "claude_code":
                var claude = Setting("CLAUDE_CLI");
                return claude.Length > 0 ? Present(claude, paths) : Present("claude", paths.Concat(extra));
            case "deepseek_harness":
                var headless = Setting("DSH_HEADLESS_CLI");
                if (headless.Length > 0) return Present(headless, paths);
                var dsh = Setting("DSH_CLI");
                if (dsh.Length > 0) return Present(dsh, paths);
                if (Present("dsh", paths.Concat(extra))) return true;
                // The desktop distribution can include its own CLI without adding it to PATH.
                var localData = Setting("LOCALAPPDATA");
                if (localData.Length == 0) localData = local;
                if (!IsLocalPath(localData)) return false;
                var desktop = Path.Combine(localData, "Programs", "DeepSeek Harness");
                return File.Exists(Path.Combine(desktop, "DeepSeek Harness.exe"))
                    && File.Exists(Path.Combine(desktop, "resources", "app.asar"))
                    && File.Exists(Path.Combine(desktop, "resources", "runtime", "cli", "bin", "dsh.cmd"));
            default:
                return false;
        }
    }

    private static bool IsLocalPath(string path) => Path.IsPathFullyQualified(path) &&
        !path.StartsWith(@"\\", StringComparison.Ordinal) && !path.StartsWith("//", StringComparison.Ordinal);

    internal const string OllamaEndpoint = "http://127.0.0.1:11434";

    internal static async Task<string[]?> ListOllamaModelsAsync(CancellationToken cancel)
    {
        try
        {
            using var http = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
            {
                Timeout = TimeSpan.FromMilliseconds(1000),
                MaxResponseContentBufferSize = 1024 * 1024,
            };
            string json = await http.GetStringAsync(OllamaEndpoint + "/api/tags", cancel).ConfigureAwait(false);
            if (JsonNode.Parse(json)?["models"] is not JsonArray models) return null;
            return models.OfType<JsonObject>().Select(model => model["name"]?.ToString().Trim())
                .OfType<string>().Where(name => name.Length is > 0 and <= 256 && !name.Any(char.IsControl))
                .Distinct(StringComparer.Ordinal).ToArray();
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or
            System.Text.Json.JsonException or InvalidOperationException or IOException)
        {
            return null;
        }
    }
}
