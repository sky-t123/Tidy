namespace Tidy.Core;

/// <summary>Well-known data locations for Tidy.</summary>
public static class TidyPaths
{
    private static string? _overrideDataRoot;

    public static string DataRoot => _overrideDataRoot ??
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Tidy");

    public static string QuarantineRoot => Path.Combine(DataRoot, "Quarantine");

    public static string LogsRoot => Path.Combine(DataRoot, "Logs");

    /// <summary>For tests: redirect quarantine/logs to a sandbox. Pass null to restore the default.</summary>
    public static void OverrideDataRoot(string? root) => _overrideDataRoot = root;
}
