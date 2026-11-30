using System;
using System.Collections.Generic;
using System.Linq;
using SwarmDesk.Models;

namespace SwarmDesk.Services;

public sealed class HeuristicPlanner
{
    public List<InterviewQuestion> GenerateInterview(List<DesktopItem> items)
    {
        int docs = items.Count(i => i.Category == ItemCategory.Document);
        int imgs = items.Count(i => i.Category is ItemCategory.Image or ItemCategory.Media);
        int code = items.Count(i => i.Category == ItemCategory.Code);
        int archives = items.Count(i => i.Category == ItemCategory.Archive);
        int shortcuts = items.Count(i => i.Category == ItemCategory.Shortcut);
        int folders = items.Count(i => i.Category == ItemCategory.Folder);
        int movable = items.Count(i => i.CanMoveToFolder);

        var summaryParts = new List<string>();
        if (shortcuts > 0) summaryParts.Add($"{shortcuts} shortcuts");
        if (docs > 0) summaryParts.Add($"{docs} documents");
        if (imgs > 0) summaryParts.Add($"{imgs} media/images");
        if (code > 0) summaryParts.Add($"{code} code files");
        if (archives > 0) summaryParts.Add($"{archives} archives/installers");
        if (folders > 0) summaryParts.Add($"{folders} folders");

        string foundSummary = summaryParts.Count > 0
            ? "Detected on your desktop: " + string.Join(", ", summaryParts) + "."
            : $"Detected {items.Count} items on your desktop.";

        var folderOptions = new List<string>();
        if (docs > 0) folderOptions.Add($"Documents & Notes ({docs})");
        if (imgs > 0) folderOptions.Add($"Media & Screenshots ({imgs})");
        if (code > 0) folderOptions.Add($"Code & Projects ({code})");
        if (archives > 0) folderOptions.Add($"Archives & Installers ({archives})");
        if (movable > docs + imgs + code + archives) folderOptions.Add("Misc Loose Files");
        if (folderOptions.Count == 0) folderOptions.Add("Inbox / Sorted Files");
        folderOptions.Add("Keep App Shortcuts Out on Desktop");

        return new List<InterviewQuestion>
        {
            new()
            {
                Id = "strategy",
                Prompt = $"How should the swarm organize your {items.Count} desktop items?",
                Subtitle = foundSummary,
                QuestionType = "single",
                Options = new List<string>
                {
                    "Folders + Clean Spatial Zones (Recommended)",
                    "Spatial Zones Only (rearrange icons, move zero files)",
                    "Folder Sort Only + Tidy Grid"
                }
            },
            new()
            {
                Id = "layout",
                Prompt = "Which desktop spatial layout feels cleanest to you?",
                Subtitle = "Cursors will swoop icons into distinct visual zones on your screen.",
                QuestionType = "single",
                Options = new List<string>
                {
                    "Studio Quadrants (apps top-left, folders top-right, extras bottom)",
                    "Twin Sidebars (apps on left, folders & files on right)",
                    "Minimalist Top Row (tuck everything cleanly along the top)"
                }
            },
            new()
            {
                Id = "folders",
                Prompt = "Which smart folders and grouping rules should we apply?",
                Subtitle = "Select all categories you want tidied into desktop folders.",
                QuestionType = "multi",
                Options = folderOptions
            },
            new()
            {
                Id = "custom_notes",
                Prompt = "Any specific instructions or items to keep in a favorite spot?",
                Subtitle = "Optional — leave blank to let the swarm handle everything automatically.",
                QuestionType = "text",
                Options = new List<string>()
            }
        };
    }

    public OrganizationPlan GeneratePlan(List<DesktopItem> items, List<InterviewAnswer> answers)
    {
        string strategy = GetSingle(answers, "strategy", "Folders + Clean Spatial Zones");
        string layout = GetSingle(answers, "layout", "Studio Quadrants");
        var folderChoices = GetMulti(answers, "folders");
        string customNotes = GetText(answers, "custom_notes");

        bool spatialOnly = strategy.Contains("Spatial Zones Only", StringComparison.OrdinalIgnoreCase);
        bool twinSidebars = layout.Contains("Twin Sidebars", StringComparison.OrdinalIgnoreCase);
        bool topRow = layout.Contains("Minimalist Top Row", StringComparison.OrdinalIgnoreCase);

        string zoneApps = topRow ? "top-row" : "left-column";
        string zoneFolders = twinSidebars ? "right-column" : (topRow ? "top-row" : "top-right");
        string zoneSystem = twinSidebars ? "bottom-left" : (topRow ? "top-left" : "bottom-left");
        string zoneLoose = twinSidebars ? "right-column" : (topRow ? "top-row" : "bottom-right");

        if (!twinSidebars && !topRow)
        {
            zoneApps = "top-left";
        }

        var plan = new OrganizationPlan
        {
            ThemeName = twinSidebars ? "Twin Sidebars" : (topRow ? "Minimalist Top Dock" : "Studio Quadrants"),
            Summary = spatialOnly
                ? $"Spatial arrangement of {items.Count} icons into clean non-overlapping zones without moving files into folders."
                : $"Clean folder grouping + spatial zone arrangement across {items.Count} desktop items."
        };

        bool allowDocs = folderChoices.Count == 0 || folderChoices.Any(o => o.Contains("Documents", StringComparison.OrdinalIgnoreCase));
        bool allowImgs = folderChoices.Count == 0 || folderChoices.Any(o => o.Contains("Media", StringComparison.OrdinalIgnoreCase));
        bool allowCode = folderChoices.Count == 0 || folderChoices.Any(o => o.Contains("Code", StringComparison.OrdinalIgnoreCase));
        bool allowArch = folderChoices.Count == 0 || folderChoices.Any(o => o.Contains("Archives", StringComparison.OrdinalIgnoreCase));
        bool allowMisc = folderChoices.Count == 0 || folderChoices.Any(o => o.Contains("Misc", StringComparison.OrdinalIgnoreCase) || o.Contains("Inbox", StringComparison.OrdinalIgnoreCase));
        bool keepShortcutsOut = folderChoices.Count == 0 || folderChoices.Any(o => o.Contains("Shortcuts", StringComparison.OrdinalIgnoreCase));

        var foldersNeeded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var item in items)
        {
            string? targetFolder = null;
            if (!spatialOnly && item.CanMoveToFolder && !string.IsNullOrWhiteSpace(item.FullPath))
            {
                bool mentionedKeep = !string.IsNullOrWhiteSpace(customNotes) &&
                                     customNotes.Contains(item.DisplayName, StringComparison.OrdinalIgnoreCase) &&
                                     customNotes.Contains("keep", StringComparison.OrdinalIgnoreCase);

                if (!mentionedKeep)
                {
                    targetFolder = item.Category switch
                    {
                        ItemCategory.Document when allowDocs => "Documents & Notes",
                        ItemCategory.Image or ItemCategory.Media when allowImgs => "Media & Screenshots",
                        ItemCategory.Code when allowCode => "Code & Projects",
                        ItemCategory.Archive when allowArch => "Archives & Installers",
                        ItemCategory.Shortcut when !keepShortcutsOut => "App Shortcuts",
                        ItemCategory.Other when allowMisc => "Desktop Inbox",
                        _ => null
                    };
                }
            }

            if (targetFolder is not null)
            {
                foldersNeeded.Add(targetFolder);
                plan.FileMoves.Add(new PlannedFileMove
                {
                    IconName = item.DisplayName,
                    ListViewIndex = item.ListViewIndex,
                    SourcePath = item.FullPath!,
                    TargetFolderName = targetFolder,
                    SourceX = item.X,
                    SourceY = item.Y
                });
            }
            else
            {
                string zone = item.Category switch
                {
                    ItemCategory.SystemIcon => zoneSystem,
                    ItemCategory.Folder => zoneFolders,
                    ItemCategory.Shortcut => zoneApps,
                    _ => zoneLoose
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

        // Only create folders that don't already exist as desktop icons
        var existingFolders = items
            .Where(i => i.IsFolder)
            .Select(i => i.DisplayName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var folderName in foldersNeeded.OrderBy(n => n))
        {
            if (!existingFolders.Contains(folderName))
            {
                plan.FoldersToCreate.Add(new PlannedFolder
                {
                    Name = folderName,
                    Zone = zoneFolders
                });
            }
            else if (!plan.IconPlacements.Any(p => p.IconName.Equals(folderName, StringComparison.OrdinalIgnoreCase)))
            {
                var existing = items.First(i => i.IsFolder && i.DisplayName.Equals(folderName, StringComparison.OrdinalIgnoreCase));
                plan.IconPlacements.Add(new PlannedIconPlacement
                {
                    IconName = existing.DisplayName,
                    ListViewIndex = existing.ListViewIndex,
                    Zone = zoneFolders,
                    SourceX = existing.X,
                    SourceY = existing.Y
                });
            }
        }

        return plan;
    }

    private static string GetSingle(List<InterviewAnswer> answers, string id, string fallback)
    {
        var ans = answers.FirstOrDefault(a => a.QuestionId == id);
        if (ans is null) return fallback;
        return ans.SelectedOptions.FirstOrDefault() ?? (string.IsNullOrWhiteSpace(ans.CustomText) ? fallback : ans.CustomText);
    }

    private static List<string> GetMulti(List<InterviewAnswer> answers, string id)
    {
        var ans = answers.FirstOrDefault(a => a.QuestionId == id);
        return ans?.SelectedOptions ?? new List<string>();
    }

    private static string GetText(List<InterviewAnswer> answers, string id)
    {
        var ans = answers.FirstOrDefault(a => a.QuestionId == id);
        return ans?.CustomText ?? string.Empty;
    }
}
