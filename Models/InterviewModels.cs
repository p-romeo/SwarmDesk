using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;
using SwarmDesk.Services;

namespace SwarmDesk.Models;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum LlmProvider
{
    OfflineSmart,
    Anthropic,
    ClaudeCli,
    Gemini,
    OpenAI,
    Ollama,
    LmStudio,
    OpenAICompatible
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum AppThemePreference
{
    System = 0,
    Light = 1,
    Dark = 2
}

public sealed record DetectedLocalServer(
    string DisplayName,
    LlmProvider Provider,
    string BaseUrl,
    List<string> Models);

public class LlmSettings
{
    public LlmProvider Provider { get; set; } = LlmProvider.OfflineSmart;
    public AppThemePreference Theme { get; set; } = AppThemePreference.System;

    /// <summary>
    /// Display names of desktop icons pinned in place (never moved into folders or repositioned by the swarm).
    /// </summary>
    public List<string> PinnedIcons { get; set; } = new();

    /// <summary>
    /// User-defined sorting rules evaluated before default category heuristics.
    /// </summary>
    public List<OrganizationRule> CustomRules { get; set; } = new();

    /// <summary>
    /// Age threshold (in days) after which desktop installers (.exe/.msi) are flagged as stale.
    /// </summary>
    public int StaleInstallerDays { get; set; } = 14;

    /// <summary>
    /// Automatically group loose desktop files that share a project or YYYY-MM date prefix.
    /// </summary>
    public bool EnableProjectClustering { get; set; } = true;

    /// <summary>
    /// Preferred swarm choreography, speed, cursor palette, and trail rendering style.
    /// </summary>
    public SwarmStyle DefaultSwarmStyle { get; set; } = SwarmStyle.FlockAndSwoop;
    public SwarmSpeed DefaultSwarmSpeed { get; set; } = SwarmSpeed.Balanced;
    public SwarmCursorTheme CursorTheme { get; set; } = SwarmCursorTheme.AuroraNeon;
    public SwarmTrailStyle TrailStyle { get; set; } = SwarmTrailStyle.Ribbon;

    /// <summary>
    /// System tray preferences for daily-driver automation.
    /// </summary>
    public bool EnableSystemTray { get; set; } = false;
    public bool MinimizeToTray { get; set; } = false;

    /// <summary>
    /// DPAPI-encrypted Base64 keys indexed by LlmProvider name.
    /// </summary>
    public Dictionary<string, string> EncryptedApiKeys { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Per-provider selected model name.
    /// </summary>
    public Dictionary<string, string> ProviderModels { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Per-provider custom endpoint URL (or executable path for ClaudeCli).
    /// </summary>
    public Dictionary<string, string> ProviderBaseUrls { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Legacy plaintext key field; auto-migrated into DPAPI EncryptedApiKeys on load and cleared.
    /// </summary>
    [JsonPropertyName("ApiKey")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? LegacyPlaintextApiKey { get; set; }

    /// <summary>
    /// Legacy single-model field for backward-compatible reading.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Model { get; set; }

    /// <summary>
    /// Legacy single-URL field for backward-compatible reading.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? BaseUrl { get; set; }

    [JsonIgnore]
    public Dictionary<string, string> DecryptedApiKeys { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public bool IsIconPinned(string? displayName)
    {
        if (string.IsNullOrWhiteSpace(displayName) || PinnedIcons is null)
            return false;
        return PinnedIcons.Exists(p => p.Equals(displayName.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    public void SetIconPinned(string displayName, bool pinned)
    {
        if (string.IsNullOrWhiteSpace(displayName))
            return;
        PinnedIcons ??= new List<string>();
        string trimmed = displayName.Trim();
        PinnedIcons.RemoveAll(p => p.Equals(trimmed, StringComparison.OrdinalIgnoreCase));
        if (pinned)
            PinnedIcons.Add(trimmed);
    }

    public string GetApiKey(LlmProvider provider) =>
        DecryptedApiKeys.TryGetValue(provider.ToString(), out var key) ? key : string.Empty;

    public void SetApiKey(LlmProvider provider, string? key)
    {
        string k = provider.ToString();
        if (string.IsNullOrWhiteSpace(key))
            DecryptedApiKeys.Remove(k);
        else
            DecryptedApiKeys[k] = key.Trim();
    }

    public string GetEffectiveApiKey(LlmProvider provider, out string source)
    {
        string stored = GetApiKey(provider);
        if (!string.IsNullOrWhiteSpace(stored))
        {
            source = "dpapi";
            return stored;
        }

        string? envKey = SecretStore.GetEnvironmentApiKey(provider, out string? envName);
        if (!string.IsNullOrWhiteSpace(envKey))
        {
            source = envName ?? "env";
            return envKey;
        }

        source = "none";
        return string.Empty;
    }

    public string GetModel(LlmProvider provider)
    {
        if (ProviderModels.TryGetValue(provider.ToString(), out var m) && !string.IsNullOrWhiteSpace(m))
            return m;
        if (provider == Provider && !string.IsNullOrWhiteSpace(Model))
            return Model;
        return GetDefaultModel(provider);
    }

    public void SetModel(LlmProvider provider, string? model)
    {
        string k = provider.ToString();
        if (string.IsNullOrWhiteSpace(model))
            ProviderModels.Remove(k);
        else
            ProviderModels[k] = model.Trim();

        if (provider == Provider)
            Model = null;
    }

    public string GetBaseUrl(LlmProvider provider)
    {
        if (ProviderBaseUrls.TryGetValue(provider.ToString(), out var u) && !string.IsNullOrWhiteSpace(u))
            return u;
        if (provider == Provider && !string.IsNullOrWhiteSpace(BaseUrl))
            return BaseUrl;
        return GetDefaultBaseUrl(provider);
    }

    public void SetBaseUrl(LlmProvider provider, string? url)
    {
        string k = provider.ToString();
        if (string.IsNullOrWhiteSpace(url))
            ProviderBaseUrls.Remove(k);
        else
            ProviderBaseUrls[k] = url.Trim();

        if (provider == Provider)
            BaseUrl = null;
    }

    public static bool RequiresApiKey(LlmProvider provider) => provider switch
    {
        LlmProvider.Anthropic => true,
        LlmProvider.Gemini => true,
        LlmProvider.OpenAI => true,
        _ => false
    };

    public static string GetDefaultModel(LlmProvider provider) => provider switch
    {
        LlmProvider.Anthropic => "claude-sonnet-4-20250514",
        LlmProvider.ClaudeCli => "sonnet",
        LlmProvider.Gemini => "gemini-2.5-flash",
        LlmProvider.OpenAI => "gpt-4o-mini",
        LlmProvider.Ollama => "llama3.1",
        LlmProvider.LmStudio => string.Empty,
        LlmProvider.OpenAICompatible => string.Empty,
        _ => "offline-heuristic"
    };

    public static string GetDefaultBaseUrl(LlmProvider provider) => provider switch
    {
        LlmProvider.Anthropic => "https://api.anthropic.com/v1",
        LlmProvider.ClaudeCli => string.Empty,
        LlmProvider.Gemini => "https://generativelanguage.googleapis.com/v1beta",
        LlmProvider.OpenAI => "https://api.openai.com/v1",
        LlmProvider.Ollama => "http://localhost:11434",
        LlmProvider.LmStudio => "http://localhost:1234/v1",
        LlmProvider.OpenAICompatible => "http://localhost:8080/v1",
        _ => string.Empty
    };
}

public class InterviewQuestion
{
    public string Id { get; set; } = string.Empty;
    public string Prompt { get; set; } = string.Empty;
    public string Subtitle { get; set; } = string.Empty;
    /// <summary>
    /// "single", "multi", or "text"
    /// </summary>
    public string QuestionType { get; set; } = "single";
    public List<string> Options { get; set; } = new();
}

public class InterviewAnswer
{
    public string QuestionId { get; set; } = string.Empty;
    public string QuestionPrompt { get; set; } = string.Empty;
    public List<string> SelectedOptions { get; set; } = new();
    public string CustomText { get; set; } = string.Empty;
}
