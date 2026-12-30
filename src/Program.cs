using System.Text;

namespace uNote;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        // "/add file": the file goes to a uNote that is already running, if there is one. Otherwise this
        // process opens it, as if it had been started with the file alone.
        if (args.Length > 0 && args[0].ToLowerInvariant() is "/add" or "--add")
        {
            args = args[1..].Select(ToFullPath).ToArray();
            if (Remote.TryAdd(args))
                return;
        }
        else if (args.Length > 0 && args[0] == RestartArgument)
        {
            // Started by the program that has just updated itself and is about to end: not handed to it.
            args = args[1..];
        }
        else
        {
            // The program runs once: started again, it opens another window in the process that runs
            // already, with the files that were named, and this process ends.
            string[] files = args.Where(argument => argument != MainForm.NewWindowArgument).Select(ToFullPath).ToArray();
            if (Remote.TryNewWindow(files))
                return;
        }

        // Needed for ANSI code pages such as CP949.
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

        // Applies PerMonitorV2 (ApplicationHighDpiMode in the csproj) and visual styles.
        ApplicationConfiguration.Initialize();
        Theme.Start();
        EditorFont.Start();
        Updater.RemoveOldFilesLater();
        Extensions.Load();
#if !DEBUG
        // Not from a build for debugging, which would put itself in the place of the installed program.
        FileAssociation.Refresh();
#endif
        // DeskInfo is told that this program runs once its window is known: see MainForm.WndProc.
        try
        {
            Application.Run(new WindowsContext(new MainForm(args)));
        }
        finally
        {
            DeskInfo.DeleteProgram();
        }
    }

    /// <summary>First argument of the process that an update starts in place of the one that runs.</summary>
    public const string RestartArgument = "--restart";

    /// <summary>
    /// The program has several windows of the same standing: it goes on while one of them is open. When
    /// the one that the message loop depends on is closed, another takes its place.
    /// </summary>
    private sealed class WindowsContext(Form main) : ApplicationContext(main)
    {
        protected override void OnMainFormClosed(object? sender, EventArgs e)
        {
            MainForm? next = Application.OpenForms.OfType<MainForm>()
                .FirstOrDefault(window => !ReferenceEquals(window, sender) && window is { IsDisposed: false, IsRoot: true });
            if (next is not null)
            {
                MainForm = next;
                return;
            }
            base.OnMainFormClosed(sender, e);
        }
    }

    /// <summary>The full path, as seen from the folder this process was started in.</summary>
    private static string ToFullPath(string path)
    {
        try
        {
            return Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return path;
        }
    }

    /// <summary>
    /// The program icon in the large icon size. A form derives its small caption icon from the same data.
    /// Null if the resource is missing, which leaves the default icon.
    /// </summary>
    public static Icon? LoadIcon()
    {
        using Stream? stream = typeof(Program).Assembly.GetManifestResourceStream("uNote.ico");
        return stream is null ? null : new Icon(stream, SystemInformation.IconSize);
    }
}
