using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using SwarmDesk.Models;

namespace SwarmDesk.Services;

public sealed class LlmService
{
    private sealed class LoopbackBypassProxy : IWebProxy
    {
        private readonly IWebProxy _inner = HttpClient.DefaultProxy;

        public ICredentials? Credentials
        {
            get => _inner.Credentials;
            set => _inner.Credentials = value;
        }

        public Uri? GetProxy(Uri destination) =>
            destination.IsLoopback ? destination : _inner.GetProxy(destination);

        public bool IsBypassed(Uri host) =>
            host.IsLoopback || _inner.IsBypassed(host);
    }

    private static HttpClient CreateHttpClient(TimeSpan timeout) => new(new SocketsHttpHandler
    {
        Proxy = new LoopbackBypassProxy(),
        UseProxy = true
    })
    {
        Timeout = timeout
    };

    private static readonly HttpClient Http = CreateHttpClient(TimeSpan.FromSeconds(50));

    private static readonly HttpClient ProbeHttp = CreateHttpClient(TimeSpan.FromSeconds(2));

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly HeuristicPlanner _heuristic = new();

    public List<InterviewQuestion> GenerateOfflineInterview(List<DesktopItem> items, LlmSettings? settings = null) =>
        _heuristic.GenerateInterview(items, settings);

    public OrganizationPlan GenerateOfflinePlan(List<DesktopItem> items, List<InterviewAnswer> answers, LlmSettings? settings = null) =>
        _heuristic.GeneratePlan(items, answers, settings);

    public async Task<(List<InterviewQuestion> Questions, bool UsedFallback, string? Notice)> GenerateInterviewAsync(
        List<DesktopItem> items,
        LlmSettings settings,
        IProgress<string>? progress = null,
        CancellationToken ct = default)
    {
        if (settings.Provider == LlmProvider.OfflineSmart)
        {
            return (_heuristic.GenerateInterview(items, settings), false, null);
        }

        string effectiveKey = settings.GetEffectiveApiKey(settings.Provider, out _);
        if (LlmSettings.RequiresApiKey(settings.Provider) && string.IsNullOrWhiteSpace(effectiveKey))
        {
            return (
                _heuristic.GenerateInterview(items, settings),
                true,
                $"No API key configured for {settings.Provider}; using Smart Offline interview.");
        }

        try
        {
            progress?.Report($"Summarizing {items.Count} desktop items...");
            string inventoryJson = BuildInventorySummary(items);
            string systemPrompt = """
                You are SwarmDesk, an intelligent Windows desktop organization assistant.
                Analyze the user's current desktop items and generate a brief, tailored 4-question interview so you can design an ideal folder + spatial layout plan.
                Respond strictly with a JSON object matching this exact schema (no markdown, no prose):
                {
                  "questions": [
                    {
                      "id": "string",
                      "prompt": "string",
                      "subtitle": "string",
                      "questionType": "single" | "multi" | "text",
                      "options": ["string"]
                    }
                  ]
                }
                Rules:
                - Include 3 to 4 questions total.
                - Reference the actual categories/files you observed on their desktop.
                - Include one "single" question about folders vs spatial-only, one "single" about spatial layout zones, one "multi" about specific folders/groups to create, and optionally one "text" question for custom preferences.
                - Keep options concise and actionable.
                """;

            string userPrompt = $"Here is the user's scanned Windows desktop inventory:\n{inventoryJson}";
            string model = settings.GetModel(settings.Provider);
            progress?.Report($"Waiting for {settings.Provider}" + (string.IsNullOrWhiteSpace(model) ? "..." : $" ({model})..."));

            string rawJson = await CallProviderAsync(settings, effectiveKey, systemPrompt, userPrompt, ct);

            progress?.Report("Parsing interview questions...");
            string cleaned = ExtractJsonObject(rawJson);

            var parsed = JsonSerializer.Deserialize<InterviewResponseDto>(cleaned, JsonOptions);
            if (parsed?.Questions is { Count: >= 2 })
            {
                foreach (var q in parsed.Questions)
                {
                    q.QuestionType = q.QuestionType is "single" or "multi" or "text" ? q.QuestionType : "single";
                    q.Options ??= new List<string>();
                }
                return (parsed.Questions.Take(5).ToList(), false, null);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return (
                _heuristic.GenerateInterview(items, settings),
                true,
                $"{settings.Provider} request failed ({ex.Message}); switched to Smart Offline interview.");
        }

        return (
            _heuristic.GenerateInterview(items, settings),
            true,
            $"{settings.Provider} returned an unexpected format; switched to Smart Offline interview.");
    }

    public async Task<OrganizationPlan> GeneratePlanAsync(
        List<DesktopItem> items,
        List<InterviewAnswer> answers,
        LlmSettings settings,
        IProgress<string>? progress = null,
        CancellationToken ct = default)
    {
        if (settings.Provider == LlmProvider.OfflineSmart)
        {
            return _heuristic.GeneratePlan(items, answers, settings);
        }

        string effectiveKey = settings.GetEffectiveApiKey(settings.Provider, out _);
        if (LlmSettings.RequiresApiKey(settings.Provider) && string.IsNullOrWhiteSpace(effectiveKey))
        {
            var fallback = _heuristic.GeneratePlan(items, answers, settings);
            fallback.GeneratedByFallback = true;
            fallback.NoticeMessage = $"No API key configured for {settings.Provider}; generated plan with Smart Offline planner.";
            return fallback;
        }

        try
        {
            progress?.Report($"Preparing layout context for {items.Count} items...");
            string inventoryJson = BuildInventorySummary(items);
            string answersJson = JsonSerializer.Serialize(answers, JsonOptions);

            string systemPrompt = """
                You are SwarmDesk, a Windows desktop organization planner.
                Based on the user's desktop items and their interview answers, create a clean, thoughtful desktop organization plan.
                Valid spatial zone names are ONLY: "top-left", "top-right", "bottom-left", "bottom-right", "left-column", "right-column", "top-row", "center".
                Respond strictly with a JSON object matching this exact schema (no markdown, no prose):
                {
                  "themeName": "string",
                  "summary": "string (1 concise sentence)",
                  "foldersToCreate": [
                    { "name": "string", "zone": "top-right" }
                  ],
                  "fileMoves": [
                    { "iconName": "exact displayName of item", "targetFolderName": "folder name" }
                  ],
                  "iconPlacements": [
                    { "iconName": "exact displayName of item", "zone": "left-column" }
                  ]
                }
                Rules:
                - Only put items with canMove=true and pinned=false into "fileMoves".
                - Never move pinned=true items, SystemIcons, or Folders into another folder; place them in "iconPlacements".
                - Any item not in "fileMoves" MUST appear in "iconPlacements".
                - If staleInstaller=true or brokenShortcut=true, consider grouping them into cleanup folders unless the user asked for spatial-only.
                - If items share a non-null "cluster" value, consider grouping them into a matching project/date folder.
                - If the user asked for spatial-only (no file moves), leave "foldersToCreate" and "fileMoves" empty and put all items in "iconPlacements".
                - Keep folder names clean, Windows-safe, and concise (2-5 folders max).
                """;

            string userPrompt = $"Desktop items:\n{inventoryJson}\n\nUser interview answers:\n{answersJson}";
            string model = settings.GetModel(settings.Provider);
            progress?.Report($"Designing blueprint with {settings.Provider}" + (string.IsNullOrWhiteSpace(model) ? "..." : $" ({model})..."));

            string rawJson = await CallProviderAsync(settings, effectiveKey, systemPrompt, userPrompt, ct);

            progress?.Report("Reconciling spatial zones & grid coordinates...");
            string cleaned = ExtractJsonObject(rawJson);

            var dto = JsonSerializer.Deserialize<PlanResponseDto>(cleaned, JsonOptions);
            if (dto is not null)
            {
                return ReconcilePlan(dto, items, settings);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            var fallback = _heuristic.GeneratePlan(items, answers, settings);
            fallback.GeneratedByFallback = true;
            fallback.NoticeMessage = $"{settings.Provider} failed ({ex.Message}); generated plan with Smart Offline planner.";
            return fallback;
        }

        var fallback2 = _heuristic.GeneratePlan(items, answers, settings);
        fallback2.GeneratedByFallback = true;
        fallback2.NoticeMessage = $"{settings.Provider} returned an invalid plan; used Smart Offline planner.";
        return fallback2;
    }

    public async Task<(List<string> Models, string? ErrorMessage)> FetchModelsAsync(
        LlmSettings settings,
        LlmProvider? overrideProvider = null,
        string? overrideBaseUrl = null,
        string? overrideApiKey = null,
        CancellationToken ct = default)
    {
        var provider = overrideProvider ?? settings.Provider;
        string baseUrl = string.IsNullOrWhiteSpace(overrideBaseUrl)
            ? settings.GetBaseUrl(provider)
            : overrideBaseUrl.Trim();
        baseUrl = baseUrl.TrimEnd('/');

        string apiKey = overrideApiKey is not null
            ? overrideApiKey.Trim()
            : settings.GetEffectiveApiKey(provider, out _);

        if (provider == LlmProvider.OfflineSmart)
            return (new List<string> { "offline-heuristic" }, null);

        if (provider == LlmProvider.ClaudeCli)
        {
            string? cli = ResolveClaudeCliPath(baseUrl);
            if (cli is null)
                return (new List<string>(), "Claude CLI (claude.exe) not found on PATH or %USERPROFILE%\\.local\\bin.");

            return (new List<string>
            {
                "sonnet",
                "opus",
                "haiku",
                "claude-sonnet-4-20250514",
                "claude-opus-4-20250514"
            }, null);
        }

        if (LlmSettings.RequiresApiKey(provider) && string.IsNullOrWhiteSpace(apiKey))
            return (new List<string>(), $"Enter an API key (or set the environment variable) for {provider} first.");

        try
        {
            using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(12));
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);
            return provider switch
            {
                LlmProvider.Anthropic => (await FetchAnthropicModelsAsync(baseUrl, apiKey, linkedCts.Token), null),
                LlmProvider.Gemini => (await FetchGeminiModelsAsync(baseUrl, apiKey, linkedCts.Token), null),
                LlmProvider.OpenAI => (await FetchOpenAiModelsAsync(baseUrl, apiKey, filterChatModels: true, linkedCts.Token), null),
                LlmProvider.Ollama => (await FetchOllamaModelsAsync(baseUrl, linkedCts.Token), null),
                LlmProvider.LmStudio or LlmProvider.OpenAICompatible => (await FetchOpenAiModelsAsync(baseUrl, apiKey, filterChatModels: false, linkedCts.Token), null),
                _ => (new List<string>(), null)
            };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return (new List<string>(), ex.Message);
        }
    }

    public async Task<List<DetectedLocalServer>> DetectLocalServersAsync()
    {
        var detected = new List<DetectedLocalServer>();

        // 1. Check installed Claude Code CLI
        string? claudePath = ResolveClaudeCliPath(null);
        if (!string.IsNullOrWhiteSpace(claudePath))
        {
            detected.Add(new DetectedLocalServer(
                "Claude Code CLI",
                LlmProvider.ClaudeCli,
                claudePath,
                new List<string> { "sonnet", "opus", "haiku" }));
        }

        // 2. Probe local LLM servers concurrently
        var candidates = new (string Name, LlmProvider Provider, string BaseUrl)[]
        {
            ("Ollama", LlmProvider.Ollama, "http://localhost:11434"),
            ("LM Studio", LlmProvider.LmStudio, "http://localhost:1234/v1"),
            ("llama.cpp", LlmProvider.OpenAICompatible, "http://localhost:8080/v1"),
            ("Jan", LlmProvider.OpenAICompatible, "http://localhost:1337/v1"),
            ("GPT4All", LlmProvider.OpenAICompatible, "http://localhost:4891/v1"),
            ("KoboldCpp", LlmProvider.OpenAICompatible, "http://localhost:5001/v1"),
            ("Text Gen WebUI", LlmProvider.OpenAICompatible, "http://localhost:5000/v1")
        };

        var tasks = candidates.Select(async c =>
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(1500));
                var models = c.Provider == LlmProvider.Ollama
                    ? await FetchOllamaModelsAsync(c.BaseUrl, cts.Token, useProbeClient: true).ConfigureAwait(false)
                    : await FetchOpenAiModelsAsync(c.BaseUrl, string.Empty, filterChatModels: false, cts.Token, useProbeClient: true).ConfigureAwait(false);

                return new DetectedLocalServer(c.Name, c.Provider, c.BaseUrl, models);
            }
            catch
            {
                return null;
            }
        });

        var results = await Task.WhenAll(tasks).ConfigureAwait(false);
        foreach (var item in results)
        {
            if (item is not null)
                detected.Add(item);
        }

        return detected;
    }

    public static string? ResolveClaudeCliPath(string? configuredPath)
    {
        if (!string.IsNullOrWhiteSpace(configuredPath) && File.Exists(configuredPath.Trim()))
            return configuredPath.Trim();

        string userLocal = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".local",
            "bin",
            "claude.exe");
        if (File.Exists(userLocal))
            return userLocal;

        string? pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(pathEnv))
        {
            foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                try
                {
                    string candidate = Path.Combine(dir.Trim(), "claude.exe");
                    if (File.Exists(candidate))
                        return candidate;
                    string candidateCmd = Path.Combine(dir.Trim(), "claude.cmd");
                    if (File.Exists(candidateCmd))
                        return candidateCmd;
                }
                catch { }
            }
        }

        return null;
    }

    private static async Task<List<string>> FetchAnthropicModelsAsync(string baseUrl, string apiKey, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/models");
        req.Headers.Add("x-api-key", apiKey);
        req.Headers.Add("anthropic-version", "2023-06-01");

        using var resp = await Http.SendAsync(req, ct);
        string body = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
            throw new HttpRequestException($"HTTP {(int)resp.StatusCode}: {Truncate(body, 150)}");

        using var doc = JsonDocument.Parse(body);
        var list = new List<string>();
        if (doc.RootElement.TryGetProperty("data", out var dataArr) && dataArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in dataArr.EnumerateArray())
            {
                if (item.TryGetProperty("id", out var idProp) && idProp.GetString() is { Length: > 0 } id)
                    list.Add(id);
            }
        }
        return list.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static async Task<List<string>> FetchGeminiModelsAsync(string baseUrl, string apiKey, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/models?key={Uri.EscapeDataString(apiKey)}");
        using var resp = await Http.SendAsync(req, ct);
        string body = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
            throw new HttpRequestException($"HTTP {(int)resp.StatusCode}: {Truncate(body, 150)}");

        using var doc = JsonDocument.Parse(body);
        var list = new List<string>();
        if (doc.RootElement.TryGetProperty("models", out var modelsArr) && modelsArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in modelsArr.EnumerateArray())
            {
                bool supportsGenerate = false;
                if (item.TryGetProperty("supportedGenerationMethods", out var methods) && methods.ValueKind == JsonValueKind.Array)
                {
                    foreach (var m in methods.EnumerateArray())
                    {
                        if (string.Equals(m.GetString(), "generateContent", StringComparison.OrdinalIgnoreCase))
                        {
                            supportsGenerate = true;
                            break;
                        }
                    }
                }
                if (!supportsGenerate) continue;

                if (item.TryGetProperty("name", out var nameProp) && nameProp.GetString() is { Length: > 0 } name)
                {
                    string clean = name.StartsWith("models/", StringComparison.OrdinalIgnoreCase)
                        ? name.Substring("models/".Length)
                        : name;
                    list.Add(clean);
                }
            }
        }

        return list
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(m => m.StartsWith("gemini-", StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(m => m, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static async Task<List<string>> FetchOpenAiModelsAsync(
        string baseUrl,
        string apiKey,
        bool filterChatModels,
        CancellationToken ct,
        bool useProbeClient = false)
    {
        var client = useProbeClient ? ProbeHttp : Http;
        using var req = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/models");
        if (!string.IsNullOrWhiteSpace(apiKey))
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

        using var resp = await client.SendAsync(req, ct).ConfigureAwait(false);
        string body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
            throw new HttpRequestException($"HTTP {(int)resp.StatusCode}: {Truncate(body, 150)}");

        using var doc = JsonDocument.Parse(body);
        var list = new List<string>();
        if (doc.RootElement.TryGetProperty("data", out var dataArr) && dataArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in dataArr.EnumerateArray())
            {
                if (item.TryGetProperty("id", out var idProp) && idProp.GetString() is { Length: > 0 } id)
                    list.Add(id);
            }
        }
        else if (doc.RootElement.TryGetProperty("models", out var modelsArr) && modelsArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in modelsArr.EnumerateArray())
            {
                if (item.TryGetProperty("name", out var nameProp) && nameProp.GetString() is { Length: > 0 } name)
                    list.Add(name);
            }
        }

        var distinct = list.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (filterChatModels)
        {
            var chat = distinct.Where(id =>
                id.StartsWith("gpt-", StringComparison.OrdinalIgnoreCase) ||
                id.StartsWith("o1", StringComparison.OrdinalIgnoreCase) ||
                id.StartsWith("o3", StringComparison.OrdinalIgnoreCase) ||
                id.StartsWith("o4", StringComparison.OrdinalIgnoreCase) ||
                id.StartsWith("chatgpt-", StringComparison.OrdinalIgnoreCase)).ToList();
            if (chat.Count > 0)
                return chat.OrderByDescending(m => m, StringComparer.OrdinalIgnoreCase).ToList();
        }

        return distinct;
    }

    private static async Task<List<string>> FetchOllamaModelsAsync(string baseUrl, CancellationToken ct, bool useProbeClient = false)
    {
        var client = useProbeClient ? ProbeHttp : Http;
        using var req = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/api/tags");
        using var resp = await client.SendAsync(req, ct).ConfigureAwait(false);
        string body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
            throw new HttpRequestException($"HTTP {(int)resp.StatusCode}: {Truncate(body, 150)}");

        using var doc = JsonDocument.Parse(body);
        var list = new List<string>();
        if (doc.RootElement.TryGetProperty("models", out var modelsArr) && modelsArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in modelsArr.EnumerateArray())
            {
                if (item.TryGetProperty("name", out var nameProp) && nameProp.GetString() is { Length: > 0 } name)
                    list.Add(name);
            }
        }
        return list.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private async Task<string> CallProviderAsync(LlmSettings settings, string apiKey, string systemPrompt, string userPrompt, CancellationToken ct)
    {
        string model = settings.GetModel(settings.Provider);
        string baseUrl = settings.GetBaseUrl(settings.Provider).TrimEnd('/');

        // Auto-resolve first loaded model for local OpenAI-compatible servers if user left model blank
        if (string.IsNullOrWhiteSpace(model) && settings.Provider is LlmProvider.LmStudio or LlmProvider.OpenAICompatible)
        {
            var (models, _) = await FetchModelsAsync(settings, settings.Provider, baseUrl, apiKey, ct);
            model = models.FirstOrDefault() ?? "local-model";
        }

        return settings.Provider switch
        {
            LlmProvider.Anthropic => await CallAnthropicAsync(baseUrl, model, apiKey, systemPrompt, userPrompt, ct),
            LlmProvider.ClaudeCli => await CallClaudeCliAsync(baseUrl, model, systemPrompt, userPrompt, ct),
            LlmProvider.Gemini => await CallGeminiAsync(baseUrl, model, apiKey, systemPrompt, userPrompt, ct),
            LlmProvider.OpenAI => await CallOpenAiCompatibleAsync(baseUrl, model, apiKey, systemPrompt, userPrompt, useJsonResponseFormat: true, ct),
            LlmProvider.LmStudio or LlmProvider.OpenAICompatible => await CallOpenAiCompatibleAsync(baseUrl, model, apiKey, systemPrompt, userPrompt, useJsonResponseFormat: false, ct),
            LlmProvider.Ollama => await CallOllamaAsync(baseUrl, model, systemPrompt, userPrompt, ct),
            _ => throw new InvalidOperationException("Unsupported provider")
        };
    }

    private static async Task<string> CallAnthropicAsync(string baseUrl, string model, string apiKey, string systemPrompt, string userPrompt, CancellationToken ct)
    {
        string url = $"{baseUrl}/messages";
        var payload = new
        {
            model,
            max_tokens = 4096,
            system = systemPrompt,
            messages = new[]
            {
                new { role = "user", content = userPrompt }
            }
        };

        using var req = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
        };
        req.Headers.Add("x-api-key", apiKey);
        req.Headers.Add("anthropic-version", "2023-06-01");

        using var resp = await Http.SendAsync(req, ct);
        string body = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
            throw new HttpRequestException($"HTTP {(int)resp.StatusCode}: {Truncate(body, 180)}");

        using var doc = JsonDocument.Parse(body);
        if (doc.RootElement.TryGetProperty("content", out var contentArr) && contentArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var block in contentArr.EnumerateArray())
            {
                if (block.TryGetProperty("text", out var textProp) && textProp.GetString() is { Length: > 0 } text)
                    return text;
            }
        }

        throw new InvalidOperationException("Empty Anthropic response.");
    }

    private static async Task<string> CallClaudeCliAsync(string configuredPath, string model, string systemPrompt, string userPrompt, CancellationToken ct)
    {
        string? exe = ResolveClaudeCliPath(configuredPath);
        if (exe is null)
            throw new FileNotFoundException("Claude Code CLI (claude.exe) was not found.");

        string modelArg = string.IsNullOrWhiteSpace(model)
            ? string.Empty
            : $" --model \"{model.Replace("\"", string.Empty)}\"";

        // Fast flags skip MCP servers, hooks, plugins, CLAUDE.md, session persistence, tools, and heavy thinking
        string fastArgs = $"-p --output-format text{modelArg} --safe-mode --tools \"\" --no-session-persistence --effort low --disable-slash-commands --no-chrome";
        string fallbackArgs = $"-p --output-format text{modelArg}";

        string combinedPrompt = $"{systemPrompt}\n\n{userPrompt}";
        var (exitCode, stdout, stderr) = await RunClaudeCliProcessAsync(exe, fastArgs, combinedPrompt, ct);

        if (exitCode != 0 && string.IsNullOrWhiteSpace(stdout) &&
            (stderr.Contains("unknown option", StringComparison.OrdinalIgnoreCase) ||
             stderr.Contains("unrecognized", StringComparison.OrdinalIgnoreCase)))
        {
            (exitCode, stdout, stderr) = await RunClaudeCliProcessAsync(exe, fallbackArgs, combinedPrompt, ct);
        }

        if (exitCode != 0 && string.IsNullOrWhiteSpace(stdout))
            throw new InvalidOperationException($"Claude CLI exited with {exitCode}: {Truncate(stderr, 160)}");

        return stdout;
    }

    private static async Task<(int ExitCode, string Stdout, string Stderr)> RunClaudeCliProcessAsync(
        string exe,
        string arguments,
        string stdinPrompt,
        CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = exe,
            Arguments = arguments,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardInputEncoding = Encoding.UTF8,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start Claude CLI.");
        using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);

        try
        {
            await proc.StandardInput.WriteAsync(stdinPrompt.AsMemory(), linkedCts.Token);
            proc.StandardInput.Close();

            Task<string> stdoutTask = proc.StandardOutput.ReadToEndAsync(linkedCts.Token);
            Task<string> stderrTask = proc.StandardError.ReadToEndAsync(linkedCts.Token);
            await proc.WaitForExitAsync(linkedCts.Token);

            return (proc.ExitCode, await stdoutTask, await stderrTask);
        }
        catch (OperationCanceledException)
        {
            try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
            throw;
        }
    }

    private static async Task<string> CallGeminiAsync(string baseUrl, string model, string apiKey, string systemPrompt, string userPrompt, CancellationToken ct)
    {
        string url = $"{baseUrl}/models/{Uri.EscapeDataString(model)}:generateContent?key={Uri.EscapeDataString(apiKey)}";
        var payload = new
        {
            systemInstruction = new { parts = new[] { new { text = systemPrompt } } },
            contents = new[]
            {
                new { role = "user", parts = new[] { new { text = userPrompt } } }
            },
            generationConfig = new
            {
                temperature = 0.4,
                responseMimeType = "application/json"
            }
        };

        using var req = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
        };

        using var resp = await Http.SendAsync(req, ct);
        string body = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
            throw new HttpRequestException($"HTTP {(int)resp.StatusCode}: {Truncate(body, 180)}");

        using var doc = JsonDocument.Parse(body);
        var text = doc.RootElement
            .GetProperty("candidates")[0]
            .GetProperty("content")
            .GetProperty("parts")[0]
            .GetProperty("text")
            .GetString();

        return text ?? throw new InvalidOperationException("Empty Gemini response.");
    }

    private static async Task<string> CallOpenAiCompatibleAsync(
        string baseUrl,
        string model,
        string apiKey,
        string systemPrompt,
        string userPrompt,
        bool useJsonResponseFormat,
        CancellationToken ct)
    {
        string url = $"{baseUrl}/chat/completions";
        object payload = useJsonResponseFormat
            ? new
            {
                model,
                temperature = 0.4,
                response_format = new { type = "json_object" },
                messages = new[]
                {
                    new { role = "system", content = systemPrompt },
                    new { role = "user", content = userPrompt }
                }
            }
            : new
            {
                model,
                temperature = 0.4,
                messages = new[]
                {
                    new { role = "system", content = systemPrompt },
                    new { role = "user", content = userPrompt }
                }
            };

        using var req = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
        };
        if (!string.IsNullOrWhiteSpace(apiKey))
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

        using var resp = await Http.SendAsync(req, ct);
        string body = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
            throw new HttpRequestException($"HTTP {(int)resp.StatusCode}: {Truncate(body, 180)}");

        using var doc = JsonDocument.Parse(body);
        var text = doc.RootElement
            .GetProperty("choices")[0]
            .GetProperty("message")
            .GetProperty("content")
            .GetString();

        return text ?? throw new InvalidOperationException("Empty OpenAI-compatible response.");
    }

    private static async Task<string> CallOllamaAsync(string baseUrl, string model, string systemPrompt, string userPrompt, CancellationToken ct)
    {
        string url = $"{baseUrl}/api/chat";
        var payload = new
        {
            model,
            stream = false,
            format = "json",
            messages = new[]
            {
                new { role = "system", content = systemPrompt },
                new { role = "user", content = userPrompt }
            }
        };

        using var req = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
        };

        using var resp = await Http.SendAsync(req, ct);
        string body = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
            throw new HttpRequestException($"HTTP {(int)resp.StatusCode}: {Truncate(body, 180)}");

        using var doc = JsonDocument.Parse(body);
        var text = doc.RootElement
            .GetProperty("message")
            .GetProperty("content")
            .GetString();

        return text ?? throw new InvalidOperationException("Empty Ollama response.");
    }

    private static OrganizationPlan ReconcilePlan(PlanResponseDto dto, List<DesktopItem> items, LlmSettings? settings = null)
    {
        var plan = new OrganizationPlan
        {
            ThemeName = string.IsNullOrWhiteSpace(dto.ThemeName) ? "Custom AI Layout" : dto.ThemeName,
            Summary = string.IsNullOrWhiteSpace(dto.Summary) ? "AI-tailored desktop folder and zone organization." : dto.Summary
        };

        // Group items by DisplayName so duplicate names (e.g. a folder and a file sharing the same display name)
        // are both preserved and matched to their intended operation.
        var itemsByName = new Dictionary<string, List<DesktopItem>>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in items)
        {
            if (!itemsByName.TryGetValue(item.DisplayName, out var list))
            {
                list = new List<DesktopItem>();
                itemsByName[item.DisplayName] = list;
            }
            list.Add(item);
        }

        var assignedItems = new HashSet<DesktopItem>(ReferenceEqualityComparer.Instance);
        var requiredFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Lock all pinned items first so cloud LLMs can never move or relocate them
        foreach (var item in items)
        {
            if (item.IsPinned || (settings?.IsIconPinned(item.DisplayName) ?? false))
            {
                assignedItems.Add(item);
                plan.IconPlacements.Add(new PlannedIconPlacement
                {
                    IconName = item.DisplayName,
                    ListViewIndex = item.ListViewIndex,
                    Zone = "pinned",
                    IsPinned = true,
                    TargetMonitorIndex = item.MonitorIndex,
                    SourceX = item.X,
                    SourceY = item.Y,
                    TargetX = item.X,
                    TargetY = item.Y
                });
            }
        }

        if (dto.FoldersToCreate is not null)
        {
            foreach (var f in dto.FoldersToCreate)
            {
                string safeName = SanitizeFolderName(f.Name);
                if (string.IsNullOrWhiteSpace(safeName)) continue;
                if (plan.FoldersToCreate.Any(x => x.Name.Equals(safeName, StringComparison.OrdinalIgnoreCase))) continue;

                plan.FoldersToCreate.Add(new PlannedFolder
                {
                    Name = safeName,
                    Zone = LayoutSolver.NormalizeZone(f.Zone)
                });
                requiredFolders.Add(safeName);
            }
        }

        if (dto.FileMoves is not null)
        {
            foreach (var m in dto.FileMoves)
            {
                if (string.IsNullOrWhiteSpace(m.IconName) || string.IsNullOrWhiteSpace(m.TargetFolderName)) continue;
                if (!itemsByName.TryGetValue(m.IconName, out var candidates)) continue;
                var item = candidates.FirstOrDefault(c =>
                    !assignedItems.Contains(c) &&
                    c.CanMoveToFolder &&
                    !string.IsNullOrWhiteSpace(c.FullPath));
                if (item is null || !assignedItems.Add(item)) continue;

                string safeFolder = SanitizeFolderName(m.TargetFolderName);
                if (string.IsNullOrWhiteSpace(safeFolder)) continue;

                if (!requiredFolders.Contains(safeFolder) && !items.Any(i => i.IsFolder && i.DisplayName.Equals(safeFolder, StringComparison.OrdinalIgnoreCase)))
                {
                    plan.FoldersToCreate.Add(new PlannedFolder { Name = safeFolder, Zone = "top-right" });
                    requiredFolders.Add(safeFolder);
                }

                plan.FileMoves.Add(new PlannedFileMove
                {
                    IconName = item.DisplayName,
                    ListViewIndex = item.ListViewIndex,
                    SourcePath = item.FullPath!,
                    TargetFolderName = safeFolder,
                    SourceX = item.X,
                    SourceY = item.Y
                });
            }
        }

        if (dto.IconPlacements is not null)
        {
            foreach (var p in dto.IconPlacements)
            {
                if (string.IsNullOrWhiteSpace(p.IconName)) continue;
                if (!itemsByName.TryGetValue(p.IconName, out var candidates)) continue;
                var item = candidates.FirstOrDefault(c => !assignedItems.Contains(c));
                if (item is null || !assignedItems.Add(item)) continue;

                plan.IconPlacements.Add(new PlannedIconPlacement
                {
                    IconName = item.DisplayName,
                    ListViewIndex = item.ListViewIndex,
                    Zone = LayoutSolver.NormalizeZone(p.Zone),
                    SourceX = item.X,
                    SourceY = item.Y
                });
            }
        }

        foreach (var item in items)
        {
            if (assignedItems.Add(item))
            {
                string zone = item.Category switch
                {
                    ItemCategory.SystemIcon => "bottom-left",
                    ItemCategory.Folder => "top-right",
                    ItemCategory.Shortcut => "top-left",
                    _ => "bottom-right"
                };

                plan.IconPlacements.Add(new PlannedIconPlacement
                {
                    IconName = item.DisplayName,
                    ListViewIndex = item.ListViewIndex,
                    Zone = zone,
                    SourceX = item.X,
                    SourceY = item.Y
                });
            }
        }

        var existingFolders = items.Where(i => i.IsFolder).Select(i => i.DisplayName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        plan.FoldersToCreate.RemoveAll(f => existingFolders.Contains(f.Name));

        return plan;
    }

    private static string SanitizeFolderName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return string.Empty;
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(name.Trim().Where(c => !invalid.Contains(c)).ToArray());
        return cleaned.Trim('.', ' ');
    }

    private static string BuildInventorySummary(List<DesktopItem> items)
    {
        var compact = items.Take(120).Select(i => new
        {
            name = i.DisplayName,
            cat = i.Category.ToString(),
            canMove = i.CanMoveToFolder,
            sizeKB = i.SizeBytes > 0 ? Math.Round(i.SizeBytes / 1024.0, 1) : 0,
            ageDays = i.AgeDays,
            pinned = i.IsPinned,
            staleInstaller = i.IsStaleInstaller,
            brokenShortcut = i.IsBrokenShortcut,
            cluster = i.ProjectCluster
        });

        var summary = new
        {
            total = items.Count,
            counts = items.GroupBy(i => i.Category.ToString()).ToDictionary(g => g.Key, g => g.Count()),
            staleInstallers = items.Count(i => i.IsStaleInstaller),
            brokenShortcuts = items.Count(i => i.IsBrokenShortcut),
            pinned = items.Count(i => i.IsPinned),
            items = compact
        };

        return JsonSerializer.Serialize(summary, JsonOptions);
    }

    private static string ExtractJsonObject(string raw)
    {
        string s = raw.Trim();
        int first = s.IndexOf('{');
        int last = s.LastIndexOf('}');
        if (first >= 0 && last > first)
            return s.Substring(first, last - first + 1);
        return s;
    }

    private static string Truncate(string s, int max) =>
        s.Length <= max ? s : s.Substring(0, max) + "...";

    private sealed class InterviewResponseDto
    {
        public List<InterviewQuestion>? Questions { get; set; }
    }

    private sealed class PlanResponseDto
    {
        public string? ThemeName { get; set; }
        public string? Summary { get; set; }
        public List<FolderDto>? FoldersToCreate { get; set; }
        public List<FileMoveDto>? FileMoves { get; set; }
        public List<PlacementDto>? IconPlacements { get; set; }
    }

    private sealed class FolderDto
    {
        public string? Name { get; set; }
        public string? Zone { get; set; }
    }

    private sealed class FileMoveDto
    {
        public string? IconName { get; set; }
        public string? TargetFolderName { get; set; }
    }

    private sealed class PlacementDto
    {
        public string? IconName { get; set; }
        public string? Zone { get; set; }
    }
}
