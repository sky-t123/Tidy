using Microsoft.Win32;

namespace Tidy.App;

/// <summary>The current user's "run at sign-in" list (HKCU\...\CurrentVersion\Run); behind an interface so tests never touch the real one.</summary>
internal interface IRunKey
{
    string? Get(string name);
    void Set(string name, string value);
    void Delete(string name);
}

internal sealed class RegistryRunKey : IRunKey
{
    private const string Path = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public string? Get(string name)
    {
        using var key = Registry.CurrentUser.OpenSubKey(Path);
        return key?.GetValue(name) as string;
    }

    public void Set(string name, string value)
    {
        using var key = Registry.CurrentUser.CreateSubKey(Path);
        key.SetValue(name, value);
    }

    public void Delete(string name)
    {
        using var key = Registry.CurrentUser.OpenSubKey(Path, writable: true);
        key?.DeleteValue(name, throwOnMissingValue: false);
    }
}

/// <summary>
/// "Start with Windows" from the tray. It's on only if the entry points at THIS exe: after moving Tidy (or switching
/// from a dev build to the published one) the box shows unticked, and ticking it points the entry at the new place.
/// </summary>
internal sealed class StartWithWindows(IRunKey key, string exePath)
{
    public const string EntryName = "Tidy";

    public string Command => $"\"{exePath}\"";

    public bool IsEnabled => string.Equals(key.Get(EntryName)?.Trim(), Command, StringComparison.OrdinalIgnoreCase);

    /// <summary>An entry exists but starts a Tidy somewhere else.</summary>
    public string? OtherEntry => key.Get(EntryName) is { } v && !IsEnabled ? v : null;

    public void Set(bool enabled)
    {
        if (enabled) key.Set(EntryName, Command);
        else key.Delete(EntryName);
    }
}
