using Tidy.Core.Scanning;

namespace Tidy.Core.Planning;

/// <summary>
/// Predicts where each chosen move will actually land, so the review panel can show it
/// before Apply. Mirrors the executor: removes run before moves (freeing their names),
/// and a move onto a taken name gets " (2)", " (3)", ... like <c>Executor.GetUniquePath</c>.
/// Only files the scan saw count as taken (hidden/system files are skipped by the scan),
/// so this is a preview, not a promise; the executor re-checks on disk.
/// </summary>
public static class DestinationPreview
{
    /// <summary>Final relative destination for every move in <paramref name="chosen"/> (keyed by operation).</summary>
    public static Dictionary<PlannedOperation, string> Predict(ScanResult scan, IEnumerable<PlannedOperation> chosen)
    {
        var ordered = OperationOrder.ForExecution(chosen.ToList());
        var occupied = new HashSet<string>(scan.Files.Select(f => f.RelativePath), StringComparer.OrdinalIgnoreCase);
        var result = new Dictionary<PlannedOperation, string>();

        // Removes and moves both vacate their source before later moves look for a free name.
        foreach (var op in ordered)
            if (op.Type == OperationType.Remove && op.SourceRelativePath is { } removed)
                occupied.Remove(removed);

        foreach (var op in ordered)
        {
            if (op.Type != OperationType.Move || op.SourceRelativePath is null || op.DestinationRelativePath is null)
                continue;
            occupied.Remove(op.SourceRelativePath);
            var dest = Unique(op.DestinationRelativePath, occupied);
            occupied.Add(dest);
            result[op] = dest;
        }
        return result;
    }

    private static string Unique(string path, HashSet<string> occupied)
    {
        if (!occupied.Contains(path)) return path;
        var dir = Path.GetDirectoryName(path) ?? "";
        var stem = Path.GetFileNameWithoutExtension(path);
        var ext = Path.GetExtension(path);
        for (int i = 2; ; i++)
        {
            var candidate = Path.Combine(dir, $"{stem} ({i}){ext}");
            if (!occupied.Contains(candidate)) return candidate;
        }
    }
}
