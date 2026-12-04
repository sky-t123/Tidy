namespace Tidy.Core.Scanning;

public sealed record FileRecord(
    int Id,
    string RelativePath,
    string Name,
    string Extension,
    long SizeBytes,
    DateTime CreatedUtc,
    DateTime ModifiedUtc);

public sealed record DuplicateGroup(string Sha256, long SizeBytes, IReadOnlyList<FileRecord> Files);

public sealed record ExtensionStat(string Extension, int Count, long SizeBytes);

public sealed class FolderSummary
{
    public required int TotalCount { get; init; }
    public required long TotalSizeBytes { get; init; }
    public required IReadOnlyList<ExtensionStat> ByExtension { get; init; }
    public DateTime? OldestModifiedUtc { get; init; }
    public DateTime? NewestModifiedUtc { get; init; }
    public required IReadOnlyList<FileRecord> TopLargest { get; init; }
    public required IReadOnlyList<DuplicateGroup> DuplicateGroups { get; init; }
    public required IReadOnlyList<string> EmptyFolders { get; init; }

    /// <summary>All folders (relative paths) under the root, empty or not.</summary>
    public IReadOnlyList<string> Folders { get; init; } = [];
}

public sealed class ScanResult
{
    public required string RootPath { get; init; }
    public required IReadOnlyList<FileRecord> Files { get; init; }
    public required FolderSummary Summary { get; init; }
}

public sealed record ScanProgress(string Phase, int Processed);
