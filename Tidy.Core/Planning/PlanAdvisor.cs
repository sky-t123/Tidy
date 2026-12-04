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
            issues.Add("These destinations put a new folder inside another new folder, which the user did not ask for: " +
                string.Join(", ", nested.Select(d => $"'{d}'")) + ". Use a single folder name for each (e.g. '" +
                FirstSegment(nested[0]) + "').");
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

        var echo = NamedAfterRoot(userRequest, plan, scan, recentContext);
        if (echo is not null)
            plan.Notes.Add($"(Heads up: this makes a new folder called \"{echo}\" inside \"{echo}\", the folder you're tidying. " +
                "Untick that step, or tell me what to call it, if that's confusing.)");

        bool removes = plan.Rules.Any(r => r.ParsedAction is RuleAction.Remove or RuleAction.Dedupe);
        if (removes && plan.Message.Contains("permanent", StringComparison.OrdinalIgnoreCase))
            plan.Notes.Add("(To be clear: nothing is ever permanently deleted. Removed files go to Tidy's quarantine, and Undo brings them back.)");

        return plan;
    }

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
            var parent = string.Join("\\", parts[..^1]);
            if (existing.Contains(parent)) continue;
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
