using Tidy.Core.Scanning;

namespace Tidy.Core.Planning;

public enum OperationType
{
    CreateFolder,
    Move,
    Remove,
    DeleteEmptyFolder,
}

/// <summary>One concrete file operation derived from a rule.</summary>
public sealed record PlannedOperation(OperationType Type, string? SourceRelativePath, string? DestinationRelativePath);

/// <summary>A rule with the concrete files it matched.</summary>
public sealed class ExpandedRule
{
    public required CleanupRule Rule { get; init; }
    public required IReadOnlyList<FileRecord> MatchedFiles { get; init; }
    public required IReadOnlyList<PlannedOperation> Operations { get; init; }
    public long TotalSizeBytes => MatchedFiles.Sum(f => f.SizeBytes);
}

public sealed class ExpandedPlan
{
    public required string Message { get; init; }
    public required IReadOnlyList<ExpandedRule> Rules { get; init; }
}

public static class RuleExpander
{
    /// <summary>
    /// Turns the model's rules into concrete per-file operations.
    /// Rules that match zero files are dropped (create_folder is kept — it has no match).
    /// </summary>
    public static ExpandedPlan Expand(CleanupPlan plan, ScanResult scan)
    {
        var expanded = new List<ExpandedRule>();
        // A file claimed by an earlier rule is invisible to later rules,
        // so two rules never operate on the same file.
        var consumed = new HashSet<int>();

        foreach (var rule in plan.Rules ?? [])
        {
            var action = rule.ParsedAction
                ?? throw new InvalidOperationException($"Unknown action '{rule.Action}' — validate the plan first.");

            switch (action)
            {
                case RuleAction.CreateFolder:
                    expanded.Add(new ExpandedRule
                    {
                        Rule = rule,
                        MatchedFiles = [],
                        Operations = [new PlannedOperation(OperationType.CreateFolder, null, Normalize(rule.Destination!))],
                    });
                    break;

                case RuleAction.Move:
                {
                    var dest = Normalize(rule.Destination!);
                    bool looseOnly = plan.LooseFilesOnly && RuleMatch.NormalizePathPrefix(rule.Match?.PathPrefix).Length == 0;
                    var matched = Filter(scan.Files, rule.Match)
                        .Where(f => !consumed.Contains(f.Id))
                        .Where(f => !looseOnly || GetDirectory(f.RelativePath).Length == 0)
                        .Where(f => !string.Equals(GetDirectory(f.RelativePath), dest, StringComparison.OrdinalIgnoreCase))
                        .ToList();
                    if (matched.Count == 0) break;
                    consumed.UnionWith(matched.Select(f => f.Id));
                    expanded.Add(new ExpandedRule
                    {
                        Rule = rule,
                        MatchedFiles = matched,
                        Operations = matched
                            .Select(f => new PlannedOperation(OperationType.Move, f.RelativePath, Combine(dest, f.Name)))
                            .ToList(),
                    });
                    break;
                }

                case RuleAction.Remove:
                {
                    var matched = Filter(scan.Files, rule.Match)
                        .Where(f => !consumed.Contains(f.Id))
                        .ToList();
                    if (matched.Count == 0) break;
                    consumed.UnionWith(matched.Select(f => f.Id));
                    expanded.Add(new ExpandedRule
                    {
                        Rule = rule,
                        MatchedFiles = matched,
                        Operations = matched
                            .Select(f => new PlannedOperation(OperationType.Remove, f.RelativePath, null))
                            .ToList(),
                    });
                    break;
                }

                case RuleAction.RemoveEmptyFolders:
                {
                    // Folders that were empty at scan time; the executor re-checks
                    // emptiness before deleting, so this can never take files away.
                    if (scan.Summary.EmptyFolders.Count == 0) break;
                    expanded.Add(new ExpandedRule
                    {
                        Rule = rule,
                        MatchedFiles = [],
                        Operations = scan.Summary.EmptyFolders
                            .Select(f => new PlannedOperation(OperationType.DeleteEmptyFolder, f, null))
                            .ToList(),
                    });
                    break;
                }

                case RuleAction.Dedupe:
                {
                    var removals = new List<FileRecord>();
                    foreach (var group in scan.Summary.DuplicateGroups)
                    {
                        var candidates = Filter(group.Files, rule.Match)
                            .Where(f => !consumed.Contains(f.Id))
                            .ToList();
                        if (candidates.Count < 2) continue;
                        bool keepNewest = string.Equals(rule.Keep, "newest", StringComparison.OrdinalIgnoreCase);
                        var ordered = candidates.OrderBy(f => f.CreatedUtc).ThenBy(f => f.ModifiedUtc);
                        var keep = keepNewest ? ordered.Last() : ordered.First();
                        removals.AddRange(candidates.Where(f => f.Id != keep.Id));
                    }
                    if (removals.Count == 0) break;
                    consumed.UnionWith(removals.Select(f => f.Id));
                    expanded.Add(new ExpandedRule
                    {
                        Rule = rule,
                        MatchedFiles = removals,
                        Operations = removals
                            .Select(f => new PlannedOperation(OperationType.Remove, f.RelativePath, null))
                            .ToList(),
                    });
                    break;
                }
            }
        }

        return new ExpandedPlan { Message = plan.Message, Rules = expanded };
    }

    /// <summary>Tolerates glob-style spellings the model may produce: "*.tmp", "tmp", ".TMP" → ".tmp".</summary>
    public static string NormalizeExtension(string e)
    {
        var t = e.Trim().TrimStart('*');
        return t.StartsWith('.') ? t.ToLowerInvariant() : "." + t.ToLowerInvariant();
    }

    public static IEnumerable<FileRecord> Filter(IEnumerable<FileRecord> files, RuleMatch? match)
    {
        if (match is null) return files;
        var result = files;

        if (match.Extensions is { Count: > 0 })
        {
            var exts = match.Extensions.Select(NormalizeExtension).ToHashSet();
            result = result.Where(f => exts.Contains(f.Extension));
        }
        if (!string.IsNullOrEmpty(match.NameContains))
        {
            // "*.tmp" meant as a glob becomes a plain ".tmp" contains-match.
            var needle = match.NameContains.Replace("*", "").Replace("?", "");
            if (needle.Length > 0)
                result = result.Where(f => f.Name.Contains(needle, StringComparison.OrdinalIgnoreCase));
        }
        if (match.OlderThanDays is { } days)
        {
            var cutoff = DateTime.UtcNow.AddDays(-days);
            result = result.Where(f => f.ModifiedUtc < cutoff);
        }
        if (match.LargerThanMB is { } mb)
        {
            var bytes = (long)(mb * 1024 * 1024);
            result = result.Where(f => f.SizeBytes > bytes);
        }
        var prefix = RuleMatch.NormalizePathPrefix(match.PathPrefix);
        if (prefix.Length > 0)
        {
            // A folder ("Docs" matches "Docs\a.txt", never "Docs2\b.txt" or "Docs.txt"),
            // or one exact file path (the model sometimes names a single file this way).
            result = result.Where(f =>
            {
                var rel = f.RelativePath.Replace('/', '\\');
                return rel.StartsWith(prefix + "\\", StringComparison.OrdinalIgnoreCase)
                    || rel.Equals(prefix, StringComparison.OrdinalIgnoreCase);
            });
        }
        return result;
    }

    private static string Normalize(string relative)
    {
        var norm = Path.TrimEndingDirectorySeparator(relative.Replace('/', '\\').Trim());
        // "." and ".\" mean the root itself (e.g. "flatten this folder").
        if (norm == ".") return "";
        if (norm.StartsWith(@".\", StringComparison.Ordinal)) norm = norm[2..];
        return norm;
    }

    private static string Combine(string dir, string name) => string.IsNullOrEmpty(dir) ? name : dir + "\\" + name;

    private static string GetDirectory(string relativePath)
    {
        var dir = Path.GetDirectoryName(relativePath.Replace('/', '\\'));
        return dir ?? "";
    }
}
