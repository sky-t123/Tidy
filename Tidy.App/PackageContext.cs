using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace Tidy.App;

/// <summary>
/// Guards against Tidy being started by a packaged (MSIX) app, such as a launcher or a dev tool. Such a child
/// process inherits the package's identity, and Windows then silently redirects everything Tidy writes under
/// %LOCALAPPDATA% (logs, quarantine) into that other app's private storage: Explorer can't open the quarantine,
/// and a normally started Tidy can't see those cleanups to undo them. So, if packaged, relaunch through Explorer
/// (which starts it as an ordinary app) and quit.
/// </summary>
internal static class PackageContext
{
    private const int AppModelErrorNoPackage = 15700;

    /// <summary>True if this process is running with some package's identity.</summary>
    public static bool IsPackaged()
    {
        try
        {
            int length = 0;
            return GetCurrentPackageFullName(ref length, null) != AppModelErrorNoPackage;
        }
        catch (EntryPointNotFoundException)
        {
            return false;   // Windows without package support
        }
    }

    /// <summary>Starts this exe again via Explorer. Returns false if that couldn't be done (then just carry on).</summary>
    public static bool TryRelaunchUnpackaged()
    {
        var exe = Environment.ProcessPath;
        if (exe is null || !File.Exists(exe)) return false;
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{exe}\"") { UseShellExecute = false });
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetCurrentPackageFullName(ref int packageFullNameLength, char[]? packageFullName);
}
