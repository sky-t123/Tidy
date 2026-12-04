namespace Tidy.Core.Execution;

public enum CleanupStatus
{
    /// <summary>Can be undone now.</summary>
    Undoable,
    /// <summary>An earlier undo got part of the way; it can be retried.</summary>
    PartlyUndone,
    /// <summary>Fully undone.</summary>
    Undone,
    /// <summary>A newer cleanup of the same (or an overlapping) folder must be undone first.</summary>
    Blocked,
    /// <summary>The folder it cleaned no longer exists, so there is nothing to put back into.</summary>
    FolderGone,
}

public sealed record CleanupRecord(
    SessionLog Log, int Moved, int Quarantined, int FoldersCreated, int FoldersDeleted,
    CleanupStatus Status, SessionLog? BlockedBy)
{
    public bool CanUndo => Status is CleanupStatus.Undoable or CleanupStatus.PartlyUndone;

    /// <summary>e.g. "Dec 3, 14:02 — TidySandbox: moved 23, tucked away 1".</summary>
    public string Label
    {
        get
        {
            var name = Path.GetFileName(Log.RootPath.TrimEnd('\\', '/'));
            if (name.Length == 0) name = Log.RootPath;
            var bits = new List<string>();
            if (Moved > 0) bits.Add($"moved {Moved}");
            if (Quarantined > 0) bits.Add($"tucked away {Quarantined}");
            if (FoldersDeleted > 0) bits.Add($"deleted {Words.Count(FoldersDeleted, "empty folder")}");
            if (bits.Count == 0 && FoldersCreated > 0) bits.Add($"created {Words.Count(FoldersCreated, "folder")}");
            var what = bits.Count > 0 ? string.Join(", ", bits) : "no changes";
            return $"{Log.StartedUtc.ToLocalTime():MMM d, HH:mm} — {name}: {what}";
        }
    }
}

/// <summary>
/// Every recorded cleanup, newest first, with whether it can be undone. Undo must go newest-first
/// per folder: undoing an older cleanup while a newer one of the same files is still in place would
/// put files back "around" the newer one's changes. Overlap is judged by folder (same, inside, or
/// containing), since a cleanup of a parent folder may have moved files in a child and vice versa.
/// </summary>
public static class CleanupHistory
{
    public static IReadOnlyList<CleanupRecord> List()
    {
        if (!Directory.Exists(TidyPaths.LogsRoot)) return [];
        var logs = Directory.EnumerateFiles(TidyPaths.LogsRoot, "*.json")
            .Select(path => (Path: path, Log: SessionLog.Load(path)))
            // A cleanup where nothing was actually done has nothing to undo; leave it out.
            .Where(x => x.Log is { Entries.Count: > 0 } && x.Log.Entries.Any(e => e.Completed))
            // Order by when the cleanup ran, never by file time: undo and quarantine housekeeping rewrite logs.
            .OrderByDescending(x => x.Log!.StartedUtc != default ? x.Log.StartedUtc : File.GetCreationTimeUtc(x.Path))
            .Select(x => x.Log!)
            .ToList();

        var records = new List<CleanupRecord>(logs.Count);
        for (int i = 0; i < logs.Count; i++)
        {
            var log = logs[i];
            CleanupStatus status;
            SessionLog? blockedBy = null;
            if (log.Undone)
                status = CleanupStatus.Undone;
            else if (!Directory.Exists(log.RootPath))
                status = CleanupStatus.FolderGone;
            else
            {
                // Logs before i are newer; the nearest live overlapping one blocks this.
                for (int j = i - 1; j >= 0 && blockedBy is null; j--)
                    // A cleanup that can't be undone (done, or its folder is gone) must not block older ones forever.
                    if (!logs[j].Undone && Directory.Exists(logs[j].RootPath) && Overlaps(logs[j].RootPath, log.RootPath))
                        blockedBy = logs[j];
                status = blockedBy is not null ? CleanupStatus.Blocked
                    : log.Entries.Any(e => e.Undone) ? CleanupStatus.PartlyUndone
                    : CleanupStatus.Undoable;
            }

            var done = log.Entries.Where(e => e.Completed).ToList();
            records.Add(new CleanupRecord(log,
                Moved: done.Count(e => e.Type == "move"),
                Quarantined: done.Count(e => e.Type == "quarantine"),
                FoldersCreated: done.Count(e => e.Type == "create_folder" && e.DirCreated),
                FoldersDeleted: done.Count(e => e.Type == "delete_folder"),
                status, blockedBy));
        }
        return records;
    }

    /// <summary>The newest cleanup that can still be undone (never blocked, by construction).</summary>
    public static SessionLog? Latest() => List().FirstOrDefault(r => r.CanUndo)?.Log;

    public static bool Overlaps(string a, string b)
    {
        var x = Normalize(a);
        var y = Normalize(b);
        return x.StartsWith(y, StringComparison.OrdinalIgnoreCase) || y.StartsWith(x, StringComparison.OrdinalIgnoreCase);
    }

    private static string Normalize(string path)
    {
        try { path = Path.GetFullPath(path); } catch (Exception) { /* keep as given */ }
        return path.TrimEnd('\\', '/') + "\\";
    }
}
