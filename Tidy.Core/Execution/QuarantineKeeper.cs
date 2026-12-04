namespace Tidy.Core.Execution;

/// <summary>Sends a folder to the Windows Recycle Bin. Injected so Tidy.Core stays UI-free and tests never touch the real bin.</summary>
public interface IRecycler
{
    void RecycleDirectory(string path);
}

/// <summary>One cleanup's quarantine folder.</summary>
public sealed record QuarantineSession(string SessionId, string Directory, DateTime StartedUtc, string? RootPath, int FileCount, long Bytes);

public sealed record ReleaseResult(int SessionsReleased, int FilesReleased, long BytesReleased, IReadOnlyList<string> Failures);

/// <summary>
/// Quarantine housekeeping. Tidy never deletes files itself: releasing a quarantine moves it to
/// the Recycle Bin (the user empties that), and the session's log is stamped so undo can say
/// where those files went instead of silently skipping them.
/// </summary>
public static class QuarantineKeeper
{
    public static IReadOnlyList<QuarantineSession> List()
    {
        var root = TidyPaths.QuarantineRoot;
        if (!System.IO.Directory.Exists(root)) return [];
        var sessions = new List<QuarantineSession>();
        foreach (var dir in new DirectoryInfo(root).EnumerateDirectories())
        {
            if (dir.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue; // never ours
            int count = 0;
            long bytes = 0;
            try
            {
                foreach (var f in dir.EnumerateFiles("*", new EnumerationOptions
                         { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true }))
                {
                    count++;
                    bytes += f.Length;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }
            var log = SessionLog.Load(Path.Combine(TidyPaths.LogsRoot, dir.Name + ".json"));
            var started = log?.StartedUtc is { } s && s != default ? s : dir.CreationTimeUtc;
            sessions.Add(new QuarantineSession(dir.Name, dir.FullName, started, log?.RootPath, count, bytes));
        }
        return sessions.OrderBy(s => s.StartedUtc).ToList();
    }

    public static IReadOnlyList<QuarantineSession> OlderThan(IEnumerable<QuarantineSession> sessions, TimeSpan age, DateTime? nowUtc = null)
    {
        var cutoff = (nowUtc ?? DateTime.UtcNow) - age;
        return sessions.Where(s => s.StartedUtc < cutoff).ToList();
    }

    /// <summary>Move these quarantine folders to the Recycle Bin. Waits for any cleanup/undo in progress.</summary>
    public static async Task<ReleaseResult> ReleaseAsync(IEnumerable<QuarantineSession> sessions, IRecycler recycler, CancellationToken ct = default)
    {
        using var _ = await OperationGate.EnterAsync(ct);
        return await Task.Run(() => Release(sessions.ToList(), recycler), ct);
    }

    private static ReleaseResult Release(List<QuarantineSession> sessions, IRecycler recycler)
    {
        int released = 0, files = 0;
        long bytes = 0;
        var failures = new List<string>();
        var quarantineRoot = Path.GetFullPath(TidyPaths.QuarantineRoot).TrimEnd('\\') + "\\";

        foreach (var s in sessions)
        {
            var dir = Path.GetFullPath(s.Directory);
            // Only ever a direct child of our quarantine root.
            if (!dir.StartsWith(quarantineRoot, StringComparison.OrdinalIgnoreCase) ||
                Path.GetDirectoryName(dir.TrimEnd('\\'))!.TrimEnd('\\') + "\\" != quarantineRoot)
            {
                failures.Add($"{s.SessionId}: not inside the quarantine folder");
                continue;
            }
            if (!System.IO.Directory.Exists(dir)) continue;

            // Stamp the log first: if recycling half-works, undo still knows to point at the bin.
            var logPath = Path.Combine(TidyPaths.LogsRoot, s.SessionId + ".json");
            var log = SessionLog.Load(logPath);
            if (log is not null)
            {
                log.QuarantineReleasedUtc = DateTime.UtcNow;
                log.Save();
            }

            try
            {
                recycler.RecycleDirectory(dir);
            }
            catch (Exception ex)
            {
                failures.Add($"{s.SessionId}: {ex.Message}");
                continue;
            }
            if (System.IO.Directory.Exists(dir))
            {
                // e.g. the user said No to a "delete permanently?" prompt, or a file was locked.
                failures.Add($"{s.SessionId}: the folder is still there (cancelled or in use)");
                continue;
            }
            released++;
            files += s.FileCount;
            bytes += s.Bytes;
        }
        return new ReleaseResult(released, files, bytes, failures);
    }

    /// <summary>
    /// Delete Tidy's own log files for cleanups that were fully undone more than <paramref name="age"/> ago:
    /// they can never be replayed again. Logs that could still undo something are always kept.
    /// </summary>
    public static int PruneUndoneLogs(TimeSpan age, DateTime? nowUtc = null)
    {
        if (!System.IO.Directory.Exists(TidyPaths.LogsRoot)) return 0;
        var cutoff = (nowUtc ?? DateTime.UtcNow) - age;
        int pruned = 0;
        foreach (var path in System.IO.Directory.EnumerateFiles(TidyPaths.LogsRoot, "*.json"))
        {
            try
            {
                if (File.GetLastWriteTimeUtc(path) >= cutoff) continue;
                if (SessionLog.Load(path) is not { Undone: true } log) continue;
                if (System.IO.Directory.Exists(Path.Combine(TidyPaths.QuarantineRoot, log.SessionId))) continue;
                File.Delete(path);
                pruned++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // try again next start
            }
        }
        return pruned;
    }
}
