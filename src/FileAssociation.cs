using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace uNote;

/// <summary>
/// Registers this program for text files, for the current user: Explorer then offers it under "Open with"
/// for them. A kind of file that no program opens yet is opened with it on a double click as well. What
/// opens a file that has a program already is the user's choice, and Windows lets only the user change it.
/// </summary>
internal static class FileAssociation
{
    /// <summary>For .md files. Older versions registered this one alone, at each start.</summary>
    private const string MarkdownId = "uNote.Markdown";
    /// <summary>For the other files. That it is there says that the user asked for the registration.</summary>
    private const string TextId = "uNote.Text";

    /// <summary>The kinds of file that the program is registered for.</summary>
    public static readonly IReadOnlyList<string> Extensions = [".txt", ".md", ".xml", ".html", ".xsl", ".xslt"];

    private static string IdOf(string extension) => extension == ".md" ? MarkdownId : TextId;

    /// <summary>Whether the program is registered for the files of <see cref="Extensions"/>.</summary>
    public static bool IsRegistered
    {
        get
        {
            try
            {
                using RegistryKey? key = Registry.CurrentUser.OpenSubKey($@"Software\Classes\{TextId}\shell\open\command");
                return key is not null;
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
            {
                return false;
            }
        }
    }

    /// <summary>
    /// Writes again what is registered, if it names another place of the program, as after the program
    /// was moved. Called at each start, and does nothing when all is as it should be, or nothing is registered.
    /// </summary>
    public static void Refresh()
    {
        if (IsRegistered)
        {
            Register();
            return;
        }

        // What an older version registered: .md files alone.
        try
        {
            using RegistryKey? old = Registry.CurrentUser.OpenSubKey($@"Software\Classes\{MarkdownId}");
            if (old is null)
                return;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            return;
        }
        Write([".md"]);
    }

    /// <summary>Registers the program for the files of <see cref="Extensions"/>. False if that could not be written.</summary>
    public static bool Register() => Write(Extensions);

    private static bool Write(IReadOnlyList<string> extensions)
    {
        string? exe = Environment.ProcessPath;
        if (exe is null)
            return false;

        // The file goes to a uNote that already runs, as a tab, if there is one.
        string command = $"\"{exe}\" /add \"%1\"";
        try
        {
            using RegistryKey classes = Registry.CurrentUser.CreateSubKey(@"Software\Classes");
            bool changed = false;
            foreach (string id in extensions.Select(IdOf).Distinct())
            {
                changed |= Set(classes, id, "", id == MarkdownId ? "Markdown 문서" : "텍스트 문서");
                changed |= Set(classes, id + @"\DefaultIcon", "", $"\"{exe}\",0");
                changed |= Set(classes, id + @"\shell\open\command", "", command);
            }
            foreach (string extension in extensions)
            {
                string id = IdOf(extension);
                changed |= Set(classes, extension + @"\OpenWithProgids", id, "");
                // The program of a double click only where there is none: .txt and the like have theirs.
                if (DefaultOf(extension) is null or "")
                    changed |= Set(classes, extension, "", id);
            }
            if (changed)
                SHChangeNotify(0x08000000 /* SHCNE_ASSOCCHANGED */, 0, 0, 0);
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            return false;
        }
    }

    /// <summary>Takes back all that <see cref="Register"/> wrote, also by an older version. False if that could not be done.</summary>
    public static bool Unregister()
    {
        try
        {
            using RegistryKey classes = Registry.CurrentUser.CreateSubKey(@"Software\Classes");
            foreach (string extension in Extensions)
            {
                string id = IdOf(extension);
                using (RegistryKey? open = classes.OpenSubKey(extension + @"\OpenWithProgids", writable: true))
                    open?.DeleteValue(id, throwOnMissingValue: false);
                using RegistryKey? key = classes.OpenSubKey(extension, writable: true);
                if (key?.GetValue("") as string == id)
                    key.DeleteValue("", throwOnMissingValue: false);
            }
            classes.DeleteSubKeyTree(MarkdownId, throwOnMissingSubKey: false);
            classes.DeleteSubKeyTree(TextId, throwOnMissingSubKey: false);
            SHChangeNotify(0x08000000 /* SHCNE_ASSOCCHANGED */, 0, 0, 0);
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            return false;
        }
    }

    /// <summary>What opens the files of the extension on a double click, as registered for the user or for all users.</summary>
    private static string? DefaultOf(string extension)
    {
        using RegistryKey? key = Registry.ClassesRoot.OpenSubKey(extension);
        return key?.GetValue("") as string;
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
