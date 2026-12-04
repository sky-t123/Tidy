namespace Tidy.Core.Planning;

public static class PlanValidator
{
    private static readonly string[] KnownActions = ["create_folder", "move", "remove", "dedupe", "remove_empty_folders"];

    /// <summary>
    /// Validates a plan against the scan root. Returns the list of validation errors
    /// (empty when the plan is acceptable). Destination checks are purely textual/path
    /// based; zero-match rules are handled by the expander, not here.
    /// </summary>
    public static List<string> Validate(CleanupPlan plan, string rootPath)
    {
        // An empty rules list is valid: it is how the model answers a question
        // without proposing changes.
        var errors = new List<string>();
        var rules = plan.Rules ?? [];
        int moveRules = rules.Count(r => r?.ParsedAction == RuleAction.Move);

        for (int i = 0; i < rules.Count; i++)
        {
            var rule = rules[i];
            if (rule is null)
            {
                errors.Add($"Rule {i + 1} is null.");
                continue;
            }
            var label = $"Rule {i + 1} ({rule.Action})";

            if (!KnownActions.Contains(rule.Action))
            {
                errors.Add($"{label}: unknown action '{rule.Action}'. Allowed: {string.Join(", ", KnownActions)}.");
                continue;
            }

            var action = rule.ParsedAction!.Value;

            // A 'remove' that matches every file is almost never what the user meant,
            // and it is the one action that takes files away. Make the model be explicit.
            if (action is RuleAction.Remove && (rule.Match is null || rule.Match.IsEmpty))
            {
                errors.Add($"{label}: this 'remove' rule has no match criteria, so it would remove EVERY file. " +
                    "Add match criteria (e.g. extensions: ['.tmp']) naming exactly what the user asked to remove.");
            }

            // One catch-all move swallows every file before the other move rules see any
            // (seen live: "organize by type" as six moves with no extensions → all into Images).
            if (action is RuleAction.Move && moveRules > 1 && (rule.Match is null || rule.Match.IsEmpty))
            {
                errors.Add($"{label}: this 'move' to '{rule.Destination}' has no match criteria, so it would take EVERY file " +
                    "and the other move rules would get nothing. Give each move rule the extensions (or other criteria) it is for.");
            }

            if (action is RuleAction.Move or RuleAction.CreateFolder)
            {
                if (string.IsNullOrWhiteSpace(rule.Destination))
                {
                    errors.Add($"{label}: '{rule.Action}' needs a 'destination'.");
                }
                else if (!IsSafeRelativeDestination(rule.Destination, rootPath, out var why))
                {
                    errors.Add($"{label}: destination '{rule.Destination}' is not allowed ({why}).");
                }
                else if (LooksLikeFileName(rule.Destination))
                {
                    // Seen live: "rename the photos to vacation1.jpg" → move into a FOLDER named vacation1.jpg.
                    errors.Add($"{label}: destination '{rule.Destination}' looks like a file name, but destinations are folders. " +
                        "You cannot rename files; if that is what the user wants, return \"rules\": [] and say so.");
                }
                else if (LooksLikeDisposalFolder(rule.Destination))
                {
                    errors.Add($"{label}: do not move files to a folder named '{rule.Destination}'. " +
                        "To get rid of files, use action 'remove' — it sends them to Tidy's real, recoverable quarantine.");
                }
                else if (RepeatsFolderName(rule.Destination) && !Directory.Exists(Path.Combine(rootPath, rule.Destination)))
                {
                    // Seen live: "make folders for each filetype" → 'Source Code Files/Source Code Files (C Files)/
                    // Source Code Files (C Files)', three nested copies of one folder for every type.
                    var first = rule.Destination.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries)[0];
                    errors.Add($"{label}: destination '{rule.Destination}' repeats the same folder name inside itself. " +
                        $"Use one folder, e.g. '{first}'.");
                }
            }
        }

        return errors;
    }

    /// <summary>
    /// Cross-checks the plan against the user's own words for mismatches a small
    /// model keeps making. Returns errors for the planner's retry loop.
    /// </summary>
    /// <param name="recentContext">Recent conversation text, so "yes, do it" can confirm a removal the assistant proposed.</param>
    public static List<string> CheckAgainstRequest(string userRequest, CleanupPlan plan, string? recentContext = null)
    {
        var errors = new List<string>();

        // Removal the user never asked for (seen live: "organize into folders by year" →
        // quarantine every .txt). Files only leave when the conversation is about removing.
        string[] removalWords = ["remove", "delete", "get rid", "trash", "junk", "garbage", "clean", "clear out", "dup",
            "purge", "erase", "discard", "throw", "wipe", "declutter", "prune", "quarantine", "unwanted", "unneeded",
            "don't need", "dont need", "do not need", "not needed", "useless", "tmp", "temp"];
        // Per-year/per-month grouping is impossible (match fields can't see each file's
        // year). Seen live: moves into "2023/2024/2025/2026" while claiming yearly folders.
        string[] byDateWords = ["by year", "by month", "by date", "per year", "per month", "each year", "each month",
            "yearly", "monthly", "by the year", "by the month", "into years", "into months"];
        if (byDateWords.Any(w => userRequest.Contains(w, StringComparison.OrdinalIgnoreCase)) &&
            (plan.Rules ?? []).Any(r => r?.ParsedAction is RuleAction.Move))
            errors.Add("The user asked to group files by year or month. You cannot do that: match fields cannot see each file's date. " +
                "Do not move files into a date-named or combined folder. Return \"rules\": [] and explain in 'message'.");

        // Recent / small files can't be picked: the only age and size fields mean OLDER and BIGGER.
        // Seen live: "files from this week" → olderThanDays 0 (every file); "the small files" → move all.
        foreach (var (words, butAlso, field, meaning) in new[]
        {
            (RecentWords, OldWords, "olderThanDays", "recent or new"),
            (SmallWords, BigWords, "largerThanMB", "small"),
        })
        {
            // "Move files older than a year into Old, keep the recent ones" is fine: they asked for old files.
            if (!words.IsMatch(userRequest) || butAlso.IsMatch(userRequest)) continue;
            // A rule that uses the opposite field, or picks files by nothing but age/size, is a guess.
            bool guesses = (plan.Rules ?? []).Any(r =>
            {
                if (r?.ParsedAction is not (RuleAction.Move or RuleAction.Remove)) return false;
                bool usesOpposite = field == "olderThanDays" ? r.Match?.OlderThanDays is not null : r.Match?.LargerThanMB is not null;
                return usesOpposite || !NarrowsByWhatFilesAre(r.Match);
            });
            if (guesses)
                errors.Add($"The user asked for {meaning} files. You cannot pick those: '{field}' selects the OPPOSITE " +
                    "(older / bigger files), and there is no field for newer or smaller. Return \"rules\": [] and, in 'message', " +
                    "tell the user in plain everyday words (no field names) that you can only pick files older than an age or " +
                    "bigger than a size, and suggest asking the other way round.");
        }

        // "Organize by type/extension" that just moves everything into one folder. Seen live:
        // "organize by file extension" → all 8 files (8 different extensions) into one new 'Extensions'.
        var single = SingleFolderForEveryType(userRequest, plan);
        if (single is not null)
            errors.Add($"The user asked to organize by file type/extension, but every moved file goes into the one folder '{single}', " +
                "so nothing is organized. Give each extension (or each kind of file, e.g. Images for .jpg and .png) its own " +
                "'move' rule with its own destination: a single folder name named after what goes in it (e.g. 'Hex Files'), " +
                $"not a folder inside '{single}'.");

        var intentText = userRequest + "\n" + (recentContext ?? "");
        bool removalIntended = removalWords.Any(w => intentText.Contains(w, StringComparison.OrdinalIgnoreCase));
        if (!removalIntended && (plan.Rules ?? []).Any(r => r?.ParsedAction is RuleAction.Remove or RuleAction.Dedupe))
            errors.Add("The user did not ask to remove anything. Do not use 'remove' or 'dedupe'. " +
                "If the request cannot be done with moves, return \"rules\": [] and explain in 'message'.");
        string[] unzipWords = ["unzip", "extract", "decompress", "unpack"];
        string[] archiveExts = [".zip", ".rar", ".7z", ".tar", ".gz", ".tgz"];

        if (unzipWords.Any(w => userRequest.Contains(w, StringComparison.OrdinalIgnoreCase)))
        {
            foreach (var rule in plan.Rules ?? [])
            {
                if (rule?.ParsedAction is not (RuleAction.Remove or RuleAction.Move or RuleAction.Dedupe))
                    continue;
                bool targetsArchive =
                    (rule.Match?.Extensions ?? []).Any(e =>
                        archiveExts.Contains(e.TrimStart('*').StartsWith('.') ? e.TrimStart('*').ToLowerInvariant() : "." + e.TrimStart('*').ToLowerInvariant()))
                    || archiveExts.Any(ext => rule.Match?.NameContains?.EndsWith(ext, StringComparison.OrdinalIgnoreCase) == true);
                if (targetsArchive)
                    errors.Add("The user asked to unzip/extract an archive. You cannot unzip; " +
                        "do not remove or move the archive as a substitute. Return \"rules\": [] and explain in 'message'.");
            }
        }

        return errors;
    }

    private static readonly System.Text.RegularExpressions.Regex RecentWords = new(
        @"\b(this|last|past)\s+(week|month|few\s+days)\b|\btoday\b|\byesterday\b|\brecent(ly)?\b|\bnew(er|est)\b|\blatest\b|\bnew\s+files\b",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

    private static readonly System.Text.RegularExpressions.Regex SmallWords = new(
        @"\b(small(er|est)?|tiny|little)\b|\b(under|less\s+than|below|smaller\s+than)\s+\d",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

    private static readonly System.Text.RegularExpressions.Regex OldWords = new(
        @"\b(old|older|oldest)\b|\b(over|more\s+than)\s+(a|an|\d+)\s+(day|week|month|year)",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

    private static readonly System.Text.RegularExpressions.Regex BigWords = new(
        @"\b(big|bigger|biggest|large|larger|largest|huge)\b|\b(over|more\s+than|above)\s+\d",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>Tidy's own answer for recent/small requests: the model's wording suggested things it can't do either.</summary>
    public const string RecentOrSmallAnswer =
        "I can only pick files that are OLDER than an age or BIGGER than a size, not newer or smaller ones, sorry! " +
        "Try it the other way round, e.g. \"move files older than a week into Old\" leaves just this week's files behind.";

    /// <summary>True for a request about recent or small files that doesn't also ask for old or big ones.</summary>
    public static bool AsksForRecentOrSmall(string userRequest) =>
        ActionVerbs.IsMatch(userRequest) &&
        ((RecentWords.IsMatch(userRequest) && !OldWords.IsMatch(userRequest)) ||
         (SmallWords.IsMatch(userRequest) && !BigWords.IsMatch(userRequest)));

    // Asking to change something (not "how many small files are there?").
    private static readonly System.Text.RegularExpressions.Regex ActionVerbs = new(
        @"\b(move|put|place|remove|delete|get\s+rid|send|sort|organi[sz]e|group|tidy|clean|archive|stash|quarantine)\b",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>True when the match narrows by what the files are (type, name or folder), not just by age or size.</summary>
    private static bool NarrowsByWhatFilesAre(RuleMatch? m) =>
        m is not null && ((m.Extensions?.Count ?? 0) > 0 || !string.IsNullOrWhiteSpace(m.NameContains?.Replace("*", "").Replace("?", ""))
            || RuleMatch.NormalizePathPrefix(m.PathPrefix).Length > 0);

    private static readonly System.Text.RegularExpressions.Regex ByTypeRequest = new(
        @"\b(by|each|per|every)\s+(file[\s-]?)?(type|extension|ext|format|kind)s?\b",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>True when the request asks to sort by file type or extension ("by file type", "each filetype", "per extension").</summary>
    public static bool AsksByType(string userRequest) => ByTypeRequest.IsMatch(userRequest);

    /// <summary>
    /// For a by-type request: the one destination folder when every move goes there and it takes more
    /// than one type (several extensions, or no criteria at all). Null when the plan really sorts.
    /// </summary>
    public static string? SingleFolderForEveryType(string userRequest, CleanupPlan plan)
    {
        if (!AsksByType(userRequest)) return null;
        var moves = (plan.Rules ?? []).Where(r => r?.ParsedAction is RuleAction.Move && !string.IsNullOrWhiteSpace(r.Destination)).ToList();
        var folders = moves.Select(r => r.Destination!.Replace('/', '\\').Trim('\\', ' ')).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (folders.Count != 1 || folders[0] is "" or ".") return null;
        bool manyTypes = moves.Any(r => r.Match is null || r.Match.IsEmpty) ||
            moves.SelectMany(r => r.Match?.Extensions ?? []).Select(RuleExpander.NormalizeExtension)
                 .Distinct(StringComparer.OrdinalIgnoreCase).Count() >= 2;
        return manyTypes ? folders[0] : null;
    }

    /// <summary>
    /// When the final plan failed for a reason the user can act on, a specific, honest
    /// refusal instead of the generic one. Null when nothing specific applies.
    /// </summary>
    private static readonly System.Text.RegularExpressions.Regex AbsolutePathInRequest =
        new(@"(?<![A-Za-z])[A-Za-z]:[\\/]|\\\\[^\\\s]+\\", System.Text.RegularExpressions.RegexOptions.Compiled);

    public static string? FriendlyRefusal(IEnumerable<string> errors, string? userRequest = null)
    {
        var all = string.Join("\n", errors);
        var request = userRequest ?? "";
        if (all.Contains("group files by year or month"))
            return "I can't sort files into per-year or per-month folders — I can't see each file's date that way. " +
                "I can move files older than a certain age into one folder, if that helps (e.g. \"move files older than a year into Old\").";
        if (all.Contains("unzip/extract"))
            return "I can't open or unzip archives, sorry! I can move them into an Archives folder if you like.";
        // Seen live: "move my documents to C:\Backup" → the retry tried a file-name destination,
        // and the user got the rename refusal for a request that never mentioned renaming.
        if (AbsolutePathInRequest.IsMatch(request) || all.Contains("absolute paths are not allowed") || all.Contains("outside the dropped folder"))
            return "I can only move files into folders inside the folder you gave me, not to other places on your computer. " +
                "I could put them in a folder in here instead (e.g. \"move my documents into a Backup folder\").";
        if (all.Contains("looks like a file name") && (userRequest is null || request.Contains("name", StringComparison.OrdinalIgnoreCase)))
            return "I can't rename files, sorry — I can only move them into folders or tuck them away in quarantine.";
        if (all.Contains("there is no field for newer or smaller"))
            return RecentOrSmallAnswer;
        if (all.Contains("so nothing is organized"))
            return "I kept trying to put everything into one folder, which wouldn't organize anything, so I stopped. " +
                "Try naming the groups you want, e.g. \"put the .hex and .map files in Build Output and the .o files in Objects\".";
        if (all.Contains("did not ask to remove"))
            return "I couldn't find a way to do that without removing files you didn't mention, so I stopped. " +
                "Could you say exactly which files to move (or remove)?";
        return null;
    }

    /// <summary>
    /// True when a move destination is really an attempt to dispose of files
    /// (the model should use 'remove' for that, which goes to the real quarantine).
    /// </summary>
    public static bool LooksLikeDisposalFolder(string destination)
    {
        var name = destination.Replace('/', '\\').Split('\\', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? "";
        string[] disposalNames = ["quarantine", "trash", "recycle", "recycle bin", "deleted", "to delete", "delete"];
        return disposalNames.Any(d => string.Equals(name, d, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>True when the destination's last folder name ends in a common file extension (e.g. "vacation1.jpg").</summary>
    /// <summary>True when a later path segment is an earlier one again, ignoring a "(...)" suffix: 'A/A (x)/A (x)'.</summary>
    public static bool RepeatsFolderName(string destination)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var segment in destination.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            var core = System.Text.RegularExpressions.Regex.Replace(segment, @"\s*\([^)]*\)\s*$", "").Trim();
            if (core.Length == 0 || core == ".") continue;
            if (!seen.Add(core)) return true;
        }
        return false;
    }

    public static bool LooksLikeFileName(string destination)
    {
        var name = destination.Replace('/', '\\').Split('\\', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? "";
        string[] fileExts = [".jpg", ".jpeg", ".png", ".gif", ".bmp", ".webp", ".heic", ".tif", ".tiff", ".svg",
            ".pdf", ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".txt", ".md", ".rtf", ".csv", ".json", ".xml",
            ".mp3", ".wav", ".flac", ".m4a", ".ogg", ".mp4", ".mov", ".avi", ".mkv", ".wmv",
            ".zip", ".rar", ".7z", ".tar", ".gz", ".exe", ".msi", ".iso", ".log", ".tmp", ".bak", ".html", ".htm"];
        return fileExts.Contains(Path.GetExtension(name).ToLowerInvariant());
    }

    public static bool IsSafeRelativeDestination(string destination, string rootPath, out string why)
    {
        why = "";
        if (Path.IsPathRooted(destination))
        {
            why = "absolute paths are not allowed; use a path relative to the dropped folder";
            return false;
        }
        var segments = destination.Split('/', '\\');
        if (segments.Contains(".."))
        {
            why = "'..' is not allowed";
            return false;
        }
        var invalid = Path.GetInvalidFileNameChars();
        string[] reserved = ["CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
            "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"];
        foreach (var seg in segments.Where(s => s.Length > 0 && s != "."))
        {
            if (seg.IndexOfAny(invalid) >= 0)
            {
                why = $"folder name '{seg}' contains a character Windows does not allow (\\ / : * ? \" < > |)";
                return false;
            }
            if (seg.EndsWith('.') || seg.EndsWith(' ') || seg.StartsWith(' '))
            {
                why = $"folder name '{seg}' starts or ends with a space or dot";
                return false;
            }
            if (reserved.Contains(Path.GetFileNameWithoutExtension(seg).ToUpperInvariant()))
            {
                why = $"'{seg}' is a reserved Windows name";
                return false;
            }
        }
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootPath));
        string resolved;
        try
        {
            resolved = Path.GetFullPath(Path.Combine(root, destination));
        }
        catch (Exception)
        {
            why = "the path could not be resolved";
            return false;
        }
        if (!BlockedPaths.IsSameOrUnder(resolved, root))
        {
            why = "it resolves outside the dropped folder";
            return false;
        }
        // An existing junction/symlink along the way would carry files outside the folder.
        for (var dir = resolved; dir is not null && dir.Length > root.Length; dir = Path.GetDirectoryName(dir))
        {
            try
            {
                if (Directory.Exists(dir) && new DirectoryInfo(dir).Attributes.HasFlag(FileAttributes.ReparsePoint))
                {
                    why = $"'{Path.GetRelativePath(root, dir)}' is a link to another location";
                    return false;
                }
            }
            catch (Exception)
            {
                why = "the path could not be checked";
                return false;
            }
        }
        return true;
    }
}
