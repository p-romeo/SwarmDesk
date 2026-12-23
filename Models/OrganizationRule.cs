using System;
using System.Linq;
using System.Text.Json.Serialization;

namespace SwarmDesk.Models;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum RuleMatchType
{
    Extension,
    NameContains,
    NamePrefix,
    OlderThanDays,
    StaleInstaller,
    BrokenShortcut
}

public sealed class OrganizationRule
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = string.Empty;
    public RuleMatchType MatchType { get; set; } = RuleMatchType.Extension;
    public string Pattern { get; set; } = string.Empty;
    public string TargetFolder { get; set; } = string.Empty;
    public string TargetZone { get; set; } = "top-right";
    public bool Enabled { get; set; } = true;

    public bool Matches(DesktopItem item)
    {
        if (!Enabled || item.IsPinned || item.IsSystemIcon)
            return false;

        switch (MatchType)
        {
            case RuleMatchType.Extension:
            {
                if (item.IsFolder || string.IsNullOrWhiteSpace(item.Extension) || string.IsNullOrWhiteSpace(Pattern))
                    return false;
                var exts = Pattern.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries);
                return exts.Any(raw =>
                {
                    string normalized = raw.Trim();
                    if (!normalized.StartsWith('.'))
                        normalized = "." + normalized;
                    return item.Extension.Equals(normalized, StringComparison.OrdinalIgnoreCase);
                });
            }

            case RuleMatchType.NameContains:
            {
                if (string.IsNullOrWhiteSpace(Pattern))
                    return false;
                var tokens = Pattern.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries);
                return tokens.Any(t =>
                    item.DisplayName.Contains(t.Trim(), StringComparison.OrdinalIgnoreCase));
            }

            case RuleMatchType.NamePrefix:
            {
                if (string.IsNullOrWhiteSpace(Pattern))
                    return false;
                var prefixes = Pattern.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries);
                return prefixes.Any(p =>
                    item.DisplayName.StartsWith(p.Trim(), StringComparison.OrdinalIgnoreCase));
            }

            case RuleMatchType.OlderThanDays:
            {
                if (item.LastModified <= DateTime.MinValue)
                    return false;
                if (!int.TryParse(Pattern.Trim(), out int minDays) || minDays <= 0)
                    return false;
                return item.AgeDays >= minDays;
            }

            case RuleMatchType.StaleInstaller:
                return item.IsStaleInstaller;

            case RuleMatchType.BrokenShortcut:
                return item.IsBrokenShortcut;

            default:
                return false;
        }
    }

    [JsonIgnore]
    public string SummaryLabel
    {
        get
        {
            string condition = MatchType switch
            {
                RuleMatchType.Extension => $"Ext: {Pattern}",
                RuleMatchType.NameContains => $"Name contains \"{Pattern}\"",
                RuleMatchType.NamePrefix => $"Starts with \"{Pattern}\"",
                RuleMatchType.OlderThanDays => $"Older than {Pattern}d",
                RuleMatchType.StaleInstaller => "Stale installers",
                RuleMatchType.BrokenShortcut => "Broken shortcuts",
                _ => Pattern
            };
            string action = !string.IsNullOrWhiteSpace(TargetFolder)
                ? $"→ Folder \"{TargetFolder}\""
                : $"→ Zone {TargetZone}";
            return $"{condition} {action}";
        }
    }
}
