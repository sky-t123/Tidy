using Tidy.Core.Scanning;

namespace Tidy.Core.Planning;

/// <summary>
/// "Soft" problems: plans that are safe but not quite what was asked. They feed the
/// planner's retry like validation errors, but if they survive the retry the plan is
/// still offered — corrected where that is safe, and with a note the user can see.
/// (Hard safety problems stay in <see cref="PlanValidator"/> and refuse the plan.)
/// </summary>
public static class PlanAdvisor
{
    private static readonly string[] EmptyFolderWords = ["empty", "blank folder", "unused folder", "leftover folder"];

    /// <summary>Problems to quote back to the model on the retry.</summary>
    public static List<string> SoftIssues(string userRequest, CleanupPlan plan, ScanResult scan, string? recentContext = null)
    {
        var issues = new List<string>();
        if (HasUnaskedEmptyFolderCleanup(userRequest, plan, recentContext))
            issues.Add("The user did not ask about empty folders. Remove the 'remove_empty_folders' rule.");
        var skipped = SkippedTypes(plan, scan);
        if (skipped.Count > 0)
            issues.Add("You are organizing by type but left these loose file types out: " + Describe(skipped) +
                ". Give each of them a 'move' rule too (for example .exe → Programs, .txt → Documents).");
        var nested = UnaskedNesting(userRequest, plan, scan, recentContext);
        if (nested.Count > 0)
        {
            var existing = scan.Summary.Folders.Select(f => f.Replace('/', '\\').Trim('\\')).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var underExisting = nested.Where(d => existing.Contains(FirstSegment(d))).ToList();
            var allNew = nested.Except(underExisting).ToList();
            if (allNew.Count > 0)
                issues.Add("These destinations put a new folder inside another new folder, which the user did not ask for: " +
                    string.Join(", ", allNew.Select(d => $"'{d}'")) + ". Use a single folder name for each (e.g. '" +
                    FirstSegment(allNew[0]) + "').");
            if (underExisting.Count > 0)
                issues.Add("These destinations make a new folder inside an existing folder, which the user did not ask for: " +
                    string.Join(", ", underExisting.Select(d => $"'{d}'")) + ". Move files that belong in the existing folder " +
                    $"straight into it (e.g. '{FirstSegment(underExisting[0])}'), and give other files their own top-level folder " +
                    $"(e.g. '{LastSegment(underExisting[0])}').");
        }
        foreach (var (made, existing) in SameMeaningAsExisting(plan, scan))
            issues.Add($"A '{existing}' folder already exists. Move those files into '{existing}' instead of making a new '{made}' folder.");
        var echo = NamedAfterRoot(userRequest, plan, scan, recentContext);
        if (echo is not null)
            issues.Add($"'{echo}' is the name of the folder being tidied, so this would make '{echo}\\{echo}'. " +
                "Name each new folder after what goes in it instead.");
        return issues;
    }

    /// <summary>
    /// Last pass before the plan is shown: strips an unasked empty-folder cleanup and
    /// records notes (skipped types, quarantine caveat) on <see cref="CleanupPlan.Notes"/>.
    /// </summary>
    public static CleanupPlan Finalize(string userRequest, CleanupPlan plan, ScanResult scan, string? recentContext = null)
    {
        if (!AsksForSubfolders(userRequest, recentContext))
        {
            plan.LooseFilesOnly = true;
            var kept = FoldersLeftAlone(plan, scan);
            if (kept.Count > 0)
                plan.Notes.Add($"(I left the files inside your existing folders alone ({Folders(kept)}). " +
                    "Say \"including subfolders\" if you want those sorted too.)");
        }

        if (HasUnaskedEmptyFolderCleanup(userRequest, plan, recentContext))
        {
            plan.Rules = plan.Rules.Where(r => r.ParsedAction != RuleAction.RemoveEmptyFolders).ToList();
            plan.Notes.Add("(I left the empty folders alone, since you didn't ask about them — just say so if you want them gone.)");
        }

        var skipped = SkippedTypes(plan, scan);
        if (skipped.Count > 0)
            plan.Notes.Add($"(Heads up: this plan doesn't sort {Describe(skipped)} — they'll stay where they are. Ask me if you want them moved too.)");

        var nested = UnaskedNesting(userRequest, plan, scan, recentContext);
        if (nested.Count > 0)
            plan.Notes.Add($"(Heads up: some files would go into a folder inside a folder: {string.Join(", ", nested.Select(d => $"\"{d}\""))}. " +
                "Untick that step, or ask me for one folder per type, if you'd rather.)");

        // Safe to correct: point the plan at the folder that already exists.
        var twins = SameMeaningAsExisting(plan, scan);
        foreach (var (made, existing) in twins)
            foreach (var rule in plan.Rules.Where(r => r.ParsedAction is RuleAction.Move or RuleAction.CreateFolder && r.Destination is not null))
            {
                var parts = rule.Destination!.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries).Where(p => p != ".").ToArray();
                if (parts.Length > 0 && parts[0].Equals(made, StringComparison.OrdinalIgnoreCase))
                    rule.Destination = string.Join("/", [existing, .. parts[1..]]);
            }
        if (twins.Count > 0)
        {
            // "Create Pictures" is now a no-op for a folder that's already there.
            plan.Rules = plan.Rules.Where(r => !(r.ParsedAction == RuleAction.CreateFolder &&
                twins.Any(t => (r.Destination ?? "").Replace('\\', '/').Trim('/', ' ').Equals(t.Existing, StringComparison.OrdinalIgnoreCase)))).ToList();
            plan.Notes.Add("(" + string.Join(" ", twins.Select(t => $"I used your existing \"{t.Existing}\" folder instead of making a new \"{t.Made}\"."))
                + " Tell me if you wanted a new folder after all.)");
        }

        // The model's own wording for these suggested things it can't do either.
        if (plan.Rules.Count == 0 && PlanValidator.AsksForRecentOrSmall(userRequest))
            plan.Message = PlanValidator.RecentOrSmallAnswer;

        var echo = NamedAfterRoot(userRequest, plan, scan, recentContext);
        if (echo is not null)
            plan.Notes.Add($"(Heads up: this makes a new folder called \"{echo}\" inside \"{echo}\", the folder you're tidying. " +
                "Untick that step, or tell me what to call it, if that's confusing.)");

        bool removes = plan.Rules.Any(r => r.ParsedAction is RuleAction.Remove or RuleAction.Dedupe);
        if (removes && plan.Message.Contains("permanent", StringComparison.OrdinalIgnoreCase))
            plan.Notes.Add("(To be clear: nothing is ever permanently deleted. Removed files go to Tidy's quarantine, and Undo brings them back.)");

        return plan;
    }

    private static readonly string[] SubfolderWords =
        ["subfolder", "sub-folder", "sub folder", "flatten", "everywhere", "all folders", "all the folders", "every folder",
         "each folder", "nested", "recursive", "inside the folders", "inside folders", "in the folders", "in folders", "deep"];

    /// <summary>True when the request (or the last reply) is about files inside subfolders too.</summary>
    public static bool AsksForSubfolders(string userRequest, string? recentContext = null)
    {
        var text = userRequest + "\n" + (recentContext ?? "");
        return SubfolderWords.Any(w => text.Contains(w, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Top-level folders whose files the plan's moves would have taken without <see cref="CleanupPlan.LooseFilesOnly"/>.</summary>
    private static List<string> FoldersLeftAlone(CleanupPlan plan, ScanResult scan)
    {
        try
        {
            bool was = plan.LooseFilesOnly;
            plan.LooseFilesOnly = false;
            var deep = Moved(RuleExpander.Expand(plan, scan));
            plan.LooseFilesOnly = was;
            var loose = Moved(RuleExpander.Expand(plan, scan));
            return deep.Except(loose, StringComparer.OrdinalIgnoreCase)
                .Select(p => p.Replace('/', '\\').Split('\\')[0])
                .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(f => f).ToList();
        }
        catch (InvalidOperationException) { return []; } // invalid plan: the validator reports it

        static IEnumerable<string> Moved(ExpandedPlan e) => e.Rules.Where(r => r.Rule.ParsedAction == RuleAction.Move)
            .SelectMany(r => r.Operations).Select(o => o.SourceRelativePath).OfType<string>();
    }

    private static string Folders(List<string> folders) =>
        folders.Count <= 3 ? string.Join(", ", folders) : string.Join(", ", folders.Take(3)) + $" and {folders.Count - 3} more";

    private static readonly string[] NestingWords =
        ["/", "\\", "inside", "within", "subfolder", "sub-folder", "sub folder", "nested", "under ", "in a folder in"];

    /// <summary>
    /// Move/create destinations two or more levels deep whose parent doesn't exist yet, when neither the
    /// request nor the last reply talks about nesting (seen live: "Source Code/Code Files" for an
    /// organize-by-type request). Existing nested folders ("Documents/Work") are fine to reuse.
    /// </summary>
    public static List<string> UnaskedNesting(string userRequest, CleanupPlan plan, ScanResult scan, string? recentContext = null)
    {
        var text = userRequest + "\n" + (recentContext ?? "");
        if (NestingWords.Any(w => text.Contains(w, StringComparison.OrdinalIgnoreCase))) return [];
        var existing = new HashSet<string>(scan.Summary.Folders.Select(f => f.Replace('/', '\\').Trim('\\')), StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();
        foreach (var rule in plan.Rules)
        {
            if (rule.ParsedAction is not (RuleAction.Move or RuleAction.CreateFolder) || string.IsNullOrWhiteSpace(rule.Destination)) continue;
            var parts = rule.Destination.Replace('/', '\\').Split('\\', StringSplitOptions.RemoveEmptyEntries)
                .Where(p => p != ".").ToArray();
            if (parts.Length < 2) continue;
            // Reusing a folder that already exists is fine; a NEW folder inside an existing one is not
            // (seen live: "organize by file type" with a Pictures folder → Pictures/Images and Pictures/Documents).
            if (existing.Contains(string.Join("\\", parts))) continue;
            if (!result.Contains(rule.Destination, StringComparer.OrdinalIgnoreCase)) result.Add(rule.Destination);
        }
        return result;
    }

    /// <summary>
    /// A new move/create destination whose top folder has the dropped folder's own name, when that
    /// folder doesn't exist yet and nobody asked for it by name (seen live: in "Source Code",
    /// "organize by file extension" → everything into a new "Source Code\Source Code").
    /// </summary>
    public static string? NamedAfterRoot(string userRequest, CleanupPlan plan, ScanResult scan, string? recentContext = null)
    {
        var rootName = Path.GetFileName(scan.RootPath.TrimEnd('\\', '/'));
        if (string.IsNullOrWhiteSpace(rootName)) return null;
        var text = userRequest + "\n" + (recentContext ?? "");
        if (text.Contains(rootName, StringComparison.OrdinalIgnoreCase)) return null;
        var existing = new HashSet<string>(scan.Summary.Folders.Select(f => f.Replace('/', '\\').Trim('\\')), StringComparer.OrdinalIgnoreCase);
        foreach (var rule in plan.Rules)
        {
            if (rule.ParsedAction is not (RuleAction.Move or RuleAction.CreateFolder) || string.IsNullOrWhiteSpace(rule.Destination)) continue;
            var top = FirstSegment(rule.Destination);
            if (top.Equals(rootName, StringComparison.OrdinalIgnoreCase) && !existing.Contains(top)) return rootName;
        }
        return null;
    }

    private static readonly string[][] SameMeaning =
    [
        ["Images", "Pictures", "Photos", "Pics", "Photographs"],
        ["Documents", "Docs", "Document Files"],
        ["Videos", "Movies", "Video", "Clips"],
        ["Music", "Audio", "Songs", "Sound"],
        ["Programs", "Installers", "Apps", "Applications", "Setup Files"],
        ["Archives", "Zips", "Compressed", "Zip Files"],
        ["Spreadsheets", "Sheets", "Excel"],
        ["Presentations", "Slides", "PowerPoint"],
    ];

    /// <summary>
    /// New top-level destinations that mean the same as a top-level folder that already exists
    /// (seen live: with a "Pictures" folder present, the images went to a new "Images" or "Photos").
    /// </summary>
    public static List<(string Made, string Existing)> SameMeaningAsExisting(CleanupPlan plan, ScanResult scan)
    {
        var topFolders = scan.Summary.Folders.Select(f => f.Replace('/', '\\').Trim('\\'))
            .Where(f => f.Length > 0 && !f.Contains('\\')).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var result = new List<(string, string)>();
        foreach (var rule in plan.Rules)
        {
            if (rule.ParsedAction is not (RuleAction.Move or RuleAction.CreateFolder) || string.IsNullOrWhiteSpace(rule.Destination)) continue;
            var made = FirstSegment(rule.Destination);
            if (topFolders.Contains(made) || result.Any(r => r.Item1.Equals(made, StringComparison.OrdinalIgnoreCase))) continue;
            var group = SameMeaning.FirstOrDefault(g => g.Contains(made, StringComparer.OrdinalIgnoreCase));
            var existing = group is null ? null : topFolders.FirstOrDefault(t => group.Contains(t, StringComparer.OrdinalIgnoreCase));
            if (existing is not null) result.Add((made, existing));
        }
        return result;
    }

    private static string LastSegment(string destination) =>
        destination.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault(p => p != ".") ?? destination;

    private static string FirstSegment(string destination) =>
        destination.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault(p => p != ".") ?? destination;

    private static bool HasUnaskedEmptyFolderCleanup(string userRequest, CleanupPlan plan, string? recentContext)
    {
        if (!plan.Rules.Any(r => r.ParsedAction == RuleAction.RemoveEmptyFolders)) return false;
        var text = userRequest + "\n" + (recentContext ?? "");
        return !EmptyFolderWords.Any(w => text.Contains(w, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// When the plan sorts by type (two or more move rules with extensions), the loose
    /// top-level file types that no rule mentions and no rule touched. Returns ext → count.
    /// </summary>
    public static Dictionary<string, int> SkippedTypes(CleanupPlan plan, ScanResult scan)
    {
        var result = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var typeMoves = plan.Rules.Count(r => r.ParsedAction == RuleAction.Move && r.Match?.Extensions is { Count: > 0 });
        if (typeMoves < 2) return result;

        var mentioned = plan.Rules
            .SelectMany(r => r.Match?.Extensions ?? [])
            .Select(RuleExpander.NormalizeExtension)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        ExpandedPlan expanded;
        try { expanded = RuleExpander.Expand(plan, scan); }
        catch (InvalidOperationException) { return result; } // invalid plan: the validator reports it
        var touched = expanded.Rules.SelectMany(r => r.MatchedFiles).Select(f => f.Id).ToHashSet();

        foreach (var f in scan.Files)
        {
            bool loose = !f.RelativePath.Contains('\\') && !f.RelativePath.Contains('/');
            if (!loose || f.Extension.Length == 0 || touched.Contains(f.Id) || mentioned.Contains(f.Extension)) continue;
            result[f.Extension] = result.GetValueOrDefault(f.Extension) + 1;
        }
        return result;
    }

    private static string Describe(Dictionary<string, int> skipped) =>
        string.Join(", ", skipped.OrderBy(kv => kv.Key).Select(kv => $"{kv.Key} ({kv.Value} file{(kv.Value == 1 ? "" : "s")})"));
}
