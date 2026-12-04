using System.Text.Json.Serialization;

namespace Tidy.Core.Planning;

public enum RuleAction
{
    CreateFolder,
    Move,
    Remove,
    Dedupe,
    RemoveEmptyFolders,
}

public sealed class RuleMatch
{
    [JsonPropertyName("extensions")]
    public List<string>? Extensions { get; set; }

    [JsonPropertyName("nameContains")]
    public string? NameContains { get; set; }

    [JsonPropertyName("olderThanDays")]
    public int? OlderThanDays { get; set; }

    [JsonPropertyName("largerThanMB")]
    public double? LargerThanMB { get; set; }

    [JsonPropertyName("pathPrefix")]
    public string? PathPrefix { get; set; }

    /// <summary>
    /// True when the criteria would match every file: no fields, or only fields that
    /// filter nothing (wildcards, a root path prefix like ".", zero day/size limits).
    /// </summary>
    [JsonIgnore]
    public bool IsEmpty =>
        (Extensions is null || Extensions.Count == 0 || Extensions.All(e => (e ?? "").Trim('*', '?', '.', ' ').Length == 0))
        && (NameContains ?? "").Trim('*', '?', '.', ' ').Length == 0
        && OlderThanDays is null or <= 0
        && LargerThanMB is null or <= 0
        && NormalizePathPrefix(PathPrefix).Length == 0;

    /// <summary>"Docs/Old/", ".\Docs", "\Docs" → "Docs\Old" / "Docs"; ".", "./", "\" → "" (the root).</summary>
    public static string NormalizePathPrefix(string? prefix)
    {
        var p = (prefix ?? "").Replace('/', '\\').Trim();
        while (p.StartsWith(@".\", StringComparison.Ordinal)) p = p[2..];
        p = p.Trim('\\');
        return p == "." ? "" : p;
    }
}

public sealed class CleanupRule
{
    [JsonPropertyName("action")]
    public string Action { get; set; } = "";

    [JsonPropertyName("match")]
    public RuleMatch? Match { get; set; }

    [JsonPropertyName("destination")]
    public string? Destination { get; set; }

    /// <summary>For dedupe: which copy survives — "oldest" (default) or "newest".</summary>
    [JsonPropertyName("keep")]
    public string? Keep { get; set; }

    [JsonPropertyName("reason")]
    public string Reason { get; set; } = "";

    [JsonIgnore]
    public RuleAction? ParsedAction => Action switch
    {
        "create_folder" => RuleAction.CreateFolder,
        "move" => RuleAction.Move,
        "remove" => RuleAction.Remove,
        "dedupe" => RuleAction.Dedupe,
        "remove_empty_folders" => RuleAction.RemoveEmptyFolders,
        _ => null,
    };
}

public sealed class CleanupPlan
{
    [JsonPropertyName("rules")]
    public List<CleanupRule> Rules { get; set; } = [];

    [JsonPropertyName("message")]
    public string Message { get; set; } = "";

    /// <summary>Tidy's own notes for the user (not from the model): skipped types, stripped rules, caveats.</summary>
    [JsonIgnore]
    public List<string> Notes { get; set; } = [];

    /// <summary>
    /// Tidy's own setting (never from the model): 'move' rules without a pathPrefix take only loose
    /// top-level files, so sorting doesn't pull apart folders that already exist (seen live:
    /// "organize by file type" took 5 of 6 files out of a "Lab5 Project" subfolder).
    /// </summary>
    [JsonIgnore]
    public bool LooseFilesOnly { get; set; }

    /// <summary>Repairs nulls a model can emit ("rules": null, [null], "extensions": [null]).</summary>
    public CleanupPlan Normalized()
    {
        Rules = (Rules ?? []).Where(r => r is not null).ToList();
        Message ??= "";
        foreach (var r in Rules)
        {
            r.Action ??= "";
            r.Reason ??= "";
            if (r.Match?.Extensions is { } exts)
                r.Match.Extensions = exts.Where(e => !string.IsNullOrWhiteSpace(e)).ToList();
        }
        return this;
    }
}
