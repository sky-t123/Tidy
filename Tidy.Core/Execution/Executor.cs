using Tidy.Core.Planning;

namespace Tidy.Core.Execution;

public sealed record ExecutionFailure(PlannedOperation Operation, string Error);

public sealed class ExecutionResult
{
    public required SessionLog Log { get; init; }
    public required int MovedCount { get; init; }
    public required int QuarantinedCount { get; init; }
    public required int FoldersCreated { get; init; }
    public int FoldersDeleted { get; init; }
    public required IReadOnlyList<ExecutionFailure> Failures { get; init; }
}

/// <summary>
/// Carries out planned operations. Never permanently deletes: "remove" moves files
/// into the quarantine folder. Every operation is logged BEFORE it is performed.
/// </summary>
public sealed class Executor
{
    public async Task<ExecutionResult> ExecuteAsync(
        string rootPath,
        IEnumerable<PlannedOperation> operations,
        IProgress<string>? progress = null,
        CancellationToken ct = default)
    {
        using var _ = await OperationGate.EnterAsync(ct);
        return await Task.Run(() => Execute(rootPath, operations, progress, ct), ct);
    }

    private static ExecutionResult Execute(
        string rootPath, IEnumerable<PlannedOperation> operations, IProgress<string>? progress, CancellationToken ct)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootPath));
        var sessionId = $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}";
        var log = new SessionLog { SessionId = sessionId, RootPath = root, StartedUtc = DateTime.UtcNow };
        var quarantineDir = Path.Combine(TidyPaths.QuarantineRoot, sessionId);

        int moved = 0, quarantined = 0, created = 0, foldersDeleted = 0;
        var failures = new List<ExecutionFailure>();

        foreach (var op in operations)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                switch (op.Type)
                {
                    case OperationType.CreateFolder:
                        created += CreateFolderWithLog(root, op.DestinationRelativePath!, log);
                        break;

                    case OperationType.Move:
                    {
                        var source = Path.Combine(root, op.SourceRelativePath!);
                        if (!File.Exists(source))
                            throw new FileNotFoundException("Source file no longer exists.", source);

                        var destRel = op.DestinationRelativePath!;
                        var destDirRel = Path.GetDirectoryName(destRel) ?? "";
                        if (destDirRel.Length > 0)
                            created += CreateFolderWithLog(root, destDirRel, log);

                        // A move that resolves to where the file already is would only
                        // trigger the auto-rename; treat it as a no-op instead.
                        if (string.Equals(Path.GetFullPath(Path.Combine(root, destRel)),
                                Path.GetFullPath(source), StringComparison.OrdinalIgnoreCase))
                            break;

                        var dest = GetUniquePath(Path.Combine(root, destRel));
                        destRel = Path.GetRelativePath(root, dest);

                        var entry = new LogEntry { Type = "move", Source = op.SourceRelativePath, Destination = destRel };
                        log.Entries.Add(entry);
                        log.Save(); // log before performing

                        File.Move(source, dest);
                        entry.Completed = true;
                        log.Save();
                        moved++;
                        progress?.Report($"Moved {op.SourceRelativePath}");
                        break;
                    }

                    case OperationType.Remove:
                    {
                        var source = Path.Combine(root, op.SourceRelativePath!);
                        if (!File.Exists(source))
                            throw new FileNotFoundException("Source file no longer exists.", source);

                        var dest = GetUniquePath(Path.Combine(quarantineDir, op.SourceRelativePath!));
                        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);

                        var entry = new LogEntry { Type = "quarantine", Source = op.SourceRelativePath, Destination = dest };
                        log.Entries.Add(entry);
                        log.Save(); // log before performing

                        File.Move(source, dest);
                        entry.Completed = true;
                        log.Save();
                        quarantined++;
                        progress?.Report($"Tucked away {op.SourceRelativePath}");
                        break;
                    }

                    case OperationType.DeleteEmptyFolder:
                    {
                        var dir = Path.Combine(root, op.SourceRelativePath!);
                        if (!Directory.Exists(dir))
                            break; // already gone — nothing to do
                        if (Directory.EnumerateFileSystemEntries(dir).Any())
                            throw new IOException("The folder is no longer empty.");

                        var entry = new LogEntry { Type = "delete_folder", Source = op.SourceRelativePath };
                        log.Entries.Add(entry);
                        log.Save(); // log before performing

                        Directory.Delete(dir);
                        entry.Completed = true;
                        log.Save();
                        foldersDeleted++;
                        progress?.Report($"Removed empty folder {op.SourceRelativePath}");
                        break;
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FileNotFoundException)
            {
                var last = log.Entries.LastOrDefault();
                if (last is { Completed: false })
                {
                    last.Error = ex.Message;
                    log.Save();
                }
                failures.Add(new ExecutionFailure(op, ex.Message));
                progress?.Report($"Skipped {op.SourceRelativePath ?? op.DestinationRelativePath}: {ex.Message}");
            }
        }

        if (log.Entries.Count > 0)
            log.Save();

        return new ExecutionResult
        {
            Log = log,
            MovedCount = moved,
            QuarantinedCount = quarantined,
            FoldersCreated = created,
            FoldersDeleted = foldersDeleted,
            Failures = failures,
        };
    }

    /// <summary>Creates a relative folder (with ancestors), logging each folder this session actually created. Returns how many were created.</summary>
    private static int CreateFolderWithLog(string root, string relativeDir, SessionLog log)
    {
        int created = 0;
        var parts = relativeDir.Replace('/', '\\').Split('\\', StringSplitOptions.RemoveEmptyEntries);
        var current = "";
        foreach (var part in parts)
        {
            current = current.Length == 0 ? part : current + "\\" + part;
            var abs = Path.Combine(root, current);
            if (Directory.Exists(abs)) continue;
            // Already logged this session?
            if (log.Entries.Any(e => e.Type == "create_folder" && string.Equals(e.Destination, current, StringComparison.OrdinalIgnoreCase)))
                continue;
            var entry = new LogEntry { Type = "create_folder", Destination = current, DirCreated = true };
            log.Entries.Add(entry);
            log.Save(); // log before performing
            Directory.CreateDirectory(abs);
            entry.Completed = true;
            log.Save();
            created++;
        }
        return created;
    }

    /// <summary>Returns a path that does not exist yet, appending " (2)", " (3)", ... before the extension.</summary>
    public static string GetUniquePath(string path)
    {
        if (!File.Exists(path) && !Directory.Exists(path)) return path;
        var dir = Path.GetDirectoryName(path)!;
        var stem = Path.GetFileNameWithoutExtension(path);
        var ext = Path.GetExtension(path);
        for (int i = 2; ; i++)
        {
            var candidate = Path.Combine(dir, $"{stem} ({i}){ext}");
            if (!File.Exists(candidate) && !Directory.Exists(candidate)) return candidate;
        }
    }
}
