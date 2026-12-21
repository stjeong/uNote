using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace uNote;

/// <summary>
/// Registers this program for .md files, for the current user: Explorer then offers it under "Open with",
/// and opens the file with it on a double click, unless the user chose another program for .md files.
/// That choice is the user's, and Windows lets only the user change it.
/// </summary>
internal static class FileAssociation
{
    private const string ProgId = "uNote.Markdown";
    private const string Extension = ".md";

    /// <summary>
    /// Writes the registration, if it is not there or names another place of the program, as after the
    /// program was moved. Called at each start, and does nothing when all is as it should be.
    /// </summary>
    public static void Register()
    {
        string? exe = Environment.ProcessPath;
        if (exe is null)
            return;

        // The file goes to a uNote that already runs, as a tab, if there is one.
        string command = $"\"{exe}\" /add \"%1\"";
        try
        {
            using RegistryKey classes = Registry.CurrentUser.CreateSubKey(@"Software\Classes");
            bool changed = false;
            changed |= Set(classes, ProgId, "", "Markdown 문서");
            changed |= Set(classes, ProgId + @"\DefaultIcon", "", $"\"{exe}\",0");
            changed |= Set(classes, ProgId + @"\shell\open\command", "", command);
            changed |= Set(classes, Extension + @"\OpenWithProgids", ProgId, "");
            changed |= Set(classes, Extension, "", ProgId);
            if (changed)
                SHChangeNotify(0x08000000 /* SHCNE_ASSOCCHANGED */, 0, 0, 0);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            // Not worth a message: the program works without it.
        }
    }

    /// <summary>True if the value was not that already.</summary>
    private static bool Set(RegistryKey classes, string subKey, string name, string value)
    {
        using RegistryKey key = classes.CreateSubKey(subKey);
        if (key.GetValue(name) is string current && current == value)
            return false;

        key.SetValue(name, value);
        return true;
    }

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int eventId, uint flags, nint item1, nint item2);
}
