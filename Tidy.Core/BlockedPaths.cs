namespace Tidy.Core;

/// <summary>
/// The single source of truth for folders Tidy refuses to touch.
/// </summary>
public static class BlockedPaths
{
    /// <summary>Folders blocked along with everything under them.</summary>
    private static IEnumerable<(string Path, string Reason)> BlockedSubtrees()
    {
        static string? Get(Environment.SpecialFolder f)
        {
            var p = Environment.GetFolderPath(f);
            return string.IsNullOrEmpty(p) ? null : p;
        }

        var entries = new (string? Path, string Reason)[]
        {
            (Get(Environment.SpecialFolder.Windows), "That's part of Windows — I'd better not touch it!"),
            (Get(Environment.SpecialFolder.ProgramFiles), "That's where programs live — too risky for me!"),
            (Get(Environment.SpecialFolder.ProgramFilesX86), "That's where programs live — too risky for me!"),
            (Get(Environment.SpecialFolder.CommonApplicationData), "That's app data — programs might get upset!"),
            (Get(Environment.SpecialFolder.ApplicationData), "That's app data — programs might get upset!"),
            (Get(Environment.SpecialFolder.LocalApplicationData), "That's app data — programs might get upset!"),
            // The AppData root itself, which also covers AppData\LocalLow (no SpecialFolder for it).
            (Get(Environment.SpecialFolder.LocalApplicationData) is { } local ? Path.GetDirectoryName(local) : null,
                "That's app data — programs might get upset!"),
        };
        foreach (var (path, reason) in entries)
            if (path is not null)
                yield return (path, reason);
    }

    /// <summary>
    /// Returns true when Tidy must refuse to operate on <paramref name="folder"/>.
    /// </summary>
    public static bool IsBlocked(string folder, out string reason) => IsBlocked(folder, out reason, depth: 0);

    private static bool IsBlocked(string folder, out string reason, int depth)
    {
        reason = string.Empty;
        string full;
        try
        {
            full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        }
        catch (Exception)
        {
            reason = "I can't make sense of that path, sorry!";
            return true;
        }

        // Drive roots (C:\, D:\, \\server\share)
        var root = Path.GetPathRoot(full);
        if (root is not null && string.Equals(Path.TrimEndingDirectorySeparator(root), full, StringComparison.OrdinalIgnoreCase))
        {
            reason = "A whole drive is too much for me — pick a folder inside it!";
            return true;
        }

        // Folders strictly under the temp directory are exempt from the app-data
        // block: they are disposable by nature, and the dev sandbox lives there.
        // (The temp root itself stays blocked.)
        var temp = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));
        if (string.Equals(full, temp, StringComparison.OrdinalIgnoreCase))
        {
            reason = "That's the temp folder — programs are using what's in there!";
            return true;
        }
        bool strictlyUnderTemp = IsSameOrUnder(full, temp);

        if (!strictlyUnderTemp)
        {
            foreach (var (blocked, blockedReason) in BlockedSubtrees())
            {
                if (IsSameOrUnder(full, blocked))
                {
                    reason = blockedReason;
                    return true;
                }
            }
        }

        // The user profile root, or anything above it like C:\Users (subfolders like Documents are fine).
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrEmpty(profile) && IsSameOrUnder(profile, full))
        {
            reason = "Your whole profile is too much — pick a folder inside it!";
            return true;
        }

        // A junction/symlink (the folder or one of its ancestors) may point somewhere
        // blocked: judge the real location too.
        if (TryResolveLinks(full, out var real) &&
            !string.Equals(real, full, StringComparison.OrdinalIgnoreCase))
        {
            if (depth >= 8)
            {
                reason = "That folder is a tangle of links — I'll leave it alone!";
                return true;
            }
            if (IsBlocked(real, out reason, depth + 1))
                return true;
        }

        if (IsOrContainsGitRepo(full, out reason))
            return true;

        return false;
    }

    /// <summary>True when <paramref name="path"/> equals or lies under <paramref name="ancestor"/>.</summary>
    public static bool IsSameOrUnder(string path, string ancestor)
    {
        var a = Path.TrimEndingDirectorySeparator(Path.GetFullPath(ancestor));
        var p = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (string.Equals(p, a, StringComparison.OrdinalIgnoreCase)) return true;
        return p.StartsWith(a + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            || p.StartsWith(a + Path.AltDirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Rewrites <paramref name="full"/> with every linked component replaced by its target.</summary>
    private static bool TryResolveLinks(string full, out string real)
    {
        real = full;
        try
        {
            var root = Path.GetPathRoot(full) ?? "";
            var parts = full[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
            var current = root;
            foreach (var part in parts)
            {
                current = Path.Combine(current, part);
                var info = new DirectoryInfo(current);
                if (info.Exists && info.LinkTarget is not null &&
                    info.ResolveLinkTarget(returnFinalTarget: true) is { } target)
                    current = Path.TrimEndingDirectorySeparator(target.FullName);
            }
            real = current;
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static bool IsOrContainsGitRepo(string full, out string reason)
    {
        reason = string.Empty;

        // The folder itself is a .git folder, or sits inside a repository
        // (some ancestor, itself included, has a .git child).
        for (var dir = full; dir is not null; dir = Path.GetDirectoryName(dir))
        {
            if (string.Equals(Path.GetFileName(dir), ".git", StringComparison.OrdinalIgnoreCase) ||
                Directory.Exists(Path.Combine(dir, ".git")))
            {
                reason = "That's a git repository — git should manage it, not me!";
                return true;
            }
        }

        // The folder contains a repository somewhere beneath it.
        try
        {
            var options = new EnumerationOptions
            {
                IgnoreInaccessible = true,
                RecurseSubdirectories = true,
                AttributesToSkip = 0, // .git is often hidden; do not skip it
            };
            // Junctions are not followed: the scanner never enters them either, and
            // following them risks endless loops on cyclic links.
            var gitDirs = new System.IO.Enumeration.FileSystemEnumerable<string>(full,
                (ref System.IO.Enumeration.FileSystemEntry e) => e.ToFullPath(), options)
            {
                ShouldIncludePredicate = (ref System.IO.Enumeration.FileSystemEntry e) =>
                    e.IsDirectory && e.FileName.Equals(".git", StringComparison.OrdinalIgnoreCase),
                ShouldRecursePredicate = (ref System.IO.Enumeration.FileSystemEntry e) =>
                    (e.Attributes & FileAttributes.ReparsePoint) == 0,
            };
            if (Directory.Exists(full) && gitDirs.Any())
            {
                reason = "There's a git repository in there — git should manage it, not me!";
                return true;
            }
        }
        catch (Exception)
        {
            // If we cannot enumerate, err on the side of caution.
            reason = "I couldn't check that folder safely, so I'll leave it alone!";
            return true;
        }

        return false;
    }
}
