using System.IO.Enumeration;
using System.Security.Cryptography;

namespace Tidy.Core.Scanning;

public sealed class FolderScanner
{
    public async Task<ScanResult> ScanAsync(
        string rootPath,
        IProgress<ScanProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        return await Task.Run(() => Scan(rootPath, progress, cancellationToken), cancellationToken);
    }

    private static ScanResult Scan(string rootPath, IProgress<ScanProgress>? progress, CancellationToken ct)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootPath));

        var enumOptions = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.Hidden | FileAttributes.System,
        };

        var files = new List<FileRecord>();
        var fullPaths = new List<string>();
        int id = 0;
        foreach (var path in Enumerate(root, enumOptions, directories: false))
        {
            ct.ThrowIfCancellationRequested();
            FileInfo info;
            try
            {
                info = new FileInfo(path);
                if (!info.Exists) continue;
            }
            catch (Exception)
            {
                continue; // inaccessible
            }

            var relative = Path.GetRelativePath(root, path);
            files.Add(new FileRecord(
                Id: ++id,
                RelativePath: relative,
                Name: info.Name,
                Extension: info.Extension.ToLowerInvariant(),
                SizeBytes: info.Length,
                CreatedUtc: info.CreationTimeUtc,
                ModifiedUtc: info.LastWriteTimeUtc));
            fullPaths.Add(path);

            if (files.Count % 50 == 0)
                progress?.Report(new ScanProgress("Scanning files", files.Count));
        }
        progress?.Report(new ScanProgress("Scanning files", files.Count));

        var duplicates = FindDuplicates(root, files, progress, ct);

        var emptyFolders = new List<string>();
        var allFolders = new List<string>();
        foreach (var dir in Enumerate(root, enumOptions, directories: true))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                allFolders.Add(Path.GetRelativePath(root, dir));
                if (!Directory.EnumerateFileSystemEntries(dir).Any())
                    emptyFolders.Add(Path.GetRelativePath(root, dir));
            }
            catch (Exception)
            {
                // inaccessible — skip
            }
        }

        var byExtension = files
            .GroupBy(f => string.IsNullOrEmpty(f.Extension) ? "(none)" : f.Extension)
            .Select(g => new ExtensionStat(g.Key, g.Count(), g.Sum(f => f.SizeBytes)))
            .OrderByDescending(s => s.SizeBytes)
            .ToList();

        var summary = new FolderSummary
        {
            TotalCount = files.Count,
            TotalSizeBytes = files.Sum(f => f.SizeBytes),
            ByExtension = byExtension,
            OldestModifiedUtc = files.Count > 0 ? files.Min(f => f.ModifiedUtc) : null,
            NewestModifiedUtc = files.Count > 0 ? files.Max(f => f.ModifiedUtc) : null,
            TopLargest = files.OrderByDescending(f => f.SizeBytes).Take(10).ToList(),
            DuplicateGroups = duplicates,
            EmptyFolders = emptyFolders,
            Folders = allFolders,
        };

        return new ScanResult { RootPath = root, Files = files, Summary = summary };
    }

    /// <summary>
    /// Recursive enumeration that never enters (or lists) junctions and directory symlinks:
    /// their contents live outside the dropped folder, so Tidy must not touch them.
    /// </summary>
    private static IEnumerable<string> Enumerate(string root, EnumerationOptions options, bool directories) =>
        new FileSystemEnumerable<string>(root, (ref FileSystemEntry e) => e.ToFullPath(), options)
        {
            ShouldIncludePredicate = (ref FileSystemEntry e) =>
                directories ? e.IsDirectory && (e.Attributes & FileAttributes.ReparsePoint) == 0 : !e.IsDirectory,
            ShouldRecursePredicate = (ref FileSystemEntry e) => (e.Attributes & FileAttributes.ReparsePoint) == 0,
        };

    private static List<DuplicateGroup> FindDuplicates(
        string root, List<FileRecord> files, IProgress<ScanProgress>? progress, CancellationToken ct)
    {
        var groups = new List<DuplicateGroup>();
        var sameSize = files.Where(f => f.SizeBytes > 0).GroupBy(f => f.SizeBytes).Where(g => g.Count() > 1);

        int hashed = 0;
        foreach (var sizeGroup in sameSize)
        {
            var byHash = new Dictionary<string, List<FileRecord>>();
            foreach (var file in sizeGroup)
            {
                ct.ThrowIfCancellationRequested();
                string hash;
                try
                {
                    using var stream = File.OpenRead(Path.Combine(root, file.RelativePath));
                    hash = Convert.ToHexString(SHA256.HashData(stream));
                }
                catch (Exception)
                {
                    continue; // unreadable — leave out of duplicate detection
                }
                if (!byHash.TryGetValue(hash, out var list))
                    byHash[hash] = list = [];
                list.Add(file);
                progress?.Report(new ScanProgress("Checking for duplicates", ++hashed));
            }

            foreach (var (hash, list) in byHash)
                if (list.Count > 1)
                    groups.Add(new DuplicateGroup(hash, list[0].SizeBytes, list));
        }

        return groups;
    }
}
