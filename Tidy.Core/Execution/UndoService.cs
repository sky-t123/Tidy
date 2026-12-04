namespace Tidy.Core.Execution;

public sealed class UndoResult
{
    public required int RestoredCount { get; init; }
    public required int FoldersRemoved { get; init; }
    public int FoldersRecreated { get; init; }

    /// <summary>Quarantined files that housekeeping already sent to the Recycle Bin; undo can't reach them.</summary>
    public int InRecycleBin { get; init; }

    public DateTime? RecycledUtc { get; init; }

    /// <summary>One sentence for the user when some files are in the Recycle Bin, else null.</summary>
    public string? RecycleBinNote => InRecycleBin == 0 ? null :
        $"{Words.Count(InRecycleBin, "tucked-away file")} {Words.WasWere(InRecycleBin)} already sent to the Recycle Bin" +
        (RecycledUtc is { } d ? $" on {d.ToLocalTime():yyyy-MM-dd}" : "") +
        " — restore them from there if you still have them.";
    public required IReadOnlyList<string> Failures { get; init; }
}

/// <summary>Replays a session log in reverse, restoring every file the session touched.</summary>
public sealed class UndoService
{
    public async Task<UndoResult> UndoAsync(SessionLog log, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        using var _ = await OperationGate.EnterAsync(ct);
        return await Task.Run(() => Undo(log, progress, ct), ct);
    }

    private static UndoResult Undo(SessionLog log, IProgress<string>? progress, CancellationToken ct)
    {
        int restored = 0, foldersRemoved = 0, foldersRecreated = 0, inRecycleBin = 0;
        var failures = new List<string>();
        var root = log.RootPath;

        for (int i = log.Entries.Count - 1; i >= 0; i--)
        {
            ct.ThrowIfCancellationRequested();
            var entry = log.Entries[i];
            if (entry.Undone) continue; // reversed by an earlier (partly failed) undo
            try
            {
                switch (entry.Type)
                {
                    case "move":
                    {
                        var current = Path.Combine(root, entry.Destination!);
                        var original = Path.Combine(root, entry.Source!);
                        if (!File.Exists(current))
                            break; // logged but never performed, or moved away since
                        Directory.CreateDirectory(Path.GetDirectoryName(original)!);
                        File.Move(current, Executor.GetUniquePath(original));
                        restored++;
                        progress?.Report($"Restored {entry.Source}");
                        break;
                    }
                    case "quarantine":
                    {
                        var current = entry.Destination!; // absolute, inside quarantine
                        var original = Path.Combine(root, entry.Source!);
                        if (!File.Exists(current))
                        {
                            // Sent to the Recycle Bin by housekeeping: say so rather than skip silently.
                            if (entry.Completed && log.QuarantineReleasedUtc is not null) inRecycleBin++;
                            break;
                        }
                        Directory.CreateDirectory(Path.GetDirectoryName(original)!);
                        File.Move(current, Executor.GetUniquePath(original));
                        restored++;
                        progress?.Report($"Restored {entry.Source}");
                        break;
                    }
                    case "delete_folder":
                    {
                        var dir = Path.Combine(root, entry.Source!);
                        if (!Directory.Exists(dir))
                        {
                            Directory.CreateDirectory(dir);
                            foldersRecreated++;
                        }
                        break;
                    }
                    case "create_folder":
                    {
                        if (!entry.DirCreated) break;
                        var dir = Path.Combine(root, entry.Destination!);
                        if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any())
                        {
                            Directory.Delete(dir);
                            foldersRemoved++;
                        }
                        break;
                    }
                }
                entry.Undone = true;
                log.Save();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                failures.Add($"{entry.Source ?? entry.Destination}: {ex.Message}");
            }
        }

        // Only a complete undo retires the log; otherwise it stays on offer so the
        // user can retry once whatever blocked it (a locked file, say) is gone.
        log.Undone = failures.Count == 0;
        log.Save();

        // Tidy up the session's quarantine folder if nothing is left in it.
        var quarantineDir = Path.Combine(TidyPaths.QuarantineRoot, log.SessionId);
        try
        {
            if (Directory.Exists(quarantineDir) && !Directory.EnumerateFiles(quarantineDir, "*", SearchOption.AllDirectories).Any())
                Directory.Delete(quarantineDir, recursive: true);
        }
        catch (Exception)
        {
            // best effort
        }

        return new UndoResult
        {
            RestoredCount = restored,
            FoldersRemoved = foldersRemoved,
            FoldersRecreated = foldersRecreated,
            InRecycleBin = inRecycleBin,
            RecycledUtc = log.QuarantineReleasedUtc,
            Failures = failures,
        };
    }
}
