using System;
using System.IO;
using System.Text.Json;
using SwarmDesk.Models;

namespace SwarmDesk.Services;

public sealed class SettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private static string SettingsPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "SwarmDesk",
        "settings.json");

    public LlmSettings Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                string json = File.ReadAllText(SettingsPath);
                var loaded = JsonSerializer.Deserialize<LlmSettings>(json, JsonOptions);
                if (loaded is not null)
                {
                    loaded.EncryptedApiKeys ??= new(StringComparer.OrdinalIgnoreCase);
                    loaded.ProviderModels ??= new(StringComparer.OrdinalIgnoreCase);
                    loaded.ProviderBaseUrls ??= new(StringComparer.OrdinalIgnoreCase);
                    loaded.PinnedIcons ??= new();
                    loaded.CustomRules ??= new();
                    if (loaded.StaleInstallerDays <= 0)
                        loaded.StaleInstallerDays = 14;
                    loaded.DecryptedApiKeys = new(StringComparer.OrdinalIgnoreCase);

                    foreach (var kvp in loaded.EncryptedApiKeys)
                    {
                        string plain = SecretStore.Unprotect(kvp.Value);
                        if (!string.IsNullOrEmpty(plain))
                            loaded.DecryptedApiKeys[kvp.Key] = plain;
                    }

                    bool needsResave = false;

                    // Migrate any legacy plaintext ApiKey into DPAPI EncryptedApiKeys
                    if (!string.IsNullOrWhiteSpace(loaded.LegacyPlaintextApiKey))
                    {
                        loaded.SetApiKey(loaded.Provider, loaded.LegacyPlaintextApiKey);
                        loaded.LegacyPlaintextApiKey = null;
                        needsResave = true;
                    }

                    if (!string.IsNullOrWhiteSpace(loaded.Model))
                    {
                        loaded.SetModel(loaded.Provider, loaded.Model);
                        loaded.Model = null;
                        needsResave = true;
                    }

                    if (!string.IsNullOrWhiteSpace(loaded.BaseUrl))
                    {
                        loaded.SetBaseUrl(loaded.Provider, loaded.BaseUrl);
                        loaded.BaseUrl = null;
                        needsResave = true;
                    }

                    if (needsResave)
                        Save(loaded);

                    return loaded;
                }
            }
        }
        catch
        {
            // Return defaults if unreadable
        }

        return new LlmSettings();
    }

    public void Save(LlmSettings settings)
    {
        string? dir = Path.GetDirectoryName(SettingsPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        settings.EncryptedApiKeys.Clear();
        foreach (var kvp in settings.DecryptedApiKeys)
        {
            if (!string.IsNullOrWhiteSpace(kvp.Value))
                settings.EncryptedApiKeys[kvp.Key] = SecretStore.Protect(kvp.Value);
        }

        settings.LegacyPlaintextApiKey = null;
        settings.Model = null;
        settings.BaseUrl = null;

        File.WriteAllText(SettingsPath, JsonSerializer.Serialize(settings, JsonOptions));
    }
}
