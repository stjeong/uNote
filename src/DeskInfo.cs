using System.ComponentModel;
using System.Diagnostics;

namespace uNote;

/// <summary>
/// Tells DeskInfo that this program runs, and that it has ended: "DeskInfo.exe --add-program uNote pid"
/// and "DeskInfo.exe --del-program pid". Only where DeskInfo is registered in the Start menu.
/// </summary>
internal static class DeskInfo
{
    private static string? _shortcut;
    private static bool _added;

    /// <summary>Called when the program has started.</summary>
    public static void AddProgram()
    {
        _shortcut = FindShortcut();
        if (_shortcut is null)
            return;

        _added = Run($"--add-program uNote {Environment.ProcessId}");
    }

    /// <summary>Called when the program ends. Nothing to take back if nothing was added.</summary>
    public static void DeleteProgram()
    {
        if (!_added)
            return;

        _added = false;
        Run($"--del-program {Environment.ProcessId}");
    }

    /// <summary>The shortcut of DeskInfo in the Start menu of the user or of all users. Null if there is none.</summary>
    private static string? FindShortcut()
    {
        foreach (Environment.SpecialFolder programs in new[] { Environment.SpecialFolder.Programs, Environment.SpecialFolder.CommonPrograms })
        {
            try
            {
                string folder = Environment.GetFolderPath(programs);
                if (folder.Length > 0 && Directory.Exists(folder) &&
                    Directory.EnumerateFiles(folder, "DeskInfo*.lnk", SearchOption.AllDirectories).FirstOrDefault() is { } shortcut)
                    return shortcut;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A folder that cannot be read counts as not having it.
            }
        }
        return null;
    }

    /// <summary>Starts DeskInfo and does not wait for it. False if it could not be started.</summary>
    private static bool Run(string arguments)
    {
        // DeskInfo.exe as the search path finds it. Not on the path: through its shortcut.
        return Start(new ProcessStartInfo("DeskInfo.exe", arguments) { UseShellExecute = false, CreateNoWindow = true })
            || (_shortcut is not null && Start(new ProcessStartInfo(_shortcut, arguments) { UseShellExecute = true }));
    }

    private static bool Start(ProcessStartInfo info)
    {
        try
        {
            using Process? process = Process.Start(info);
            return true;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
        {
            return false;
        }
    }
}
