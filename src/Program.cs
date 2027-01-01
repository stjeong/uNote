using System.Text;

namespace uNote;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        // After an update: the windows to open besides the first, each with its files.
        var restartWindows = new List<(Rectangle? Bounds, List<string> Files)>();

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
            // The files of each window it had are apart by an argument that says where the window was.
            var first = new List<string>();
            List<string> group = first;
            foreach (string argument in args[1..])
            {
                if (argument.StartsWith(WindowArgument, StringComparison.Ordinal))
                {
                    group = [];
                    restartWindows.Add((BoundsOf(argument), group));
                }
                else
                {
                    group.Add(argument);
                }
            }
            args = [.. first];
        }
        else
        {
            // The program runs once: started again, it opens another window in the process that runs
            // already, with the files that were named, and this process ends.
            // Without files, the new window shows the last session again, as this process would have.
            string[] files = args.Select(argument => argument == MainForm.NewWindowArgument ? argument : ToFullPath(argument)).ToArray();
            if (Remote.TryNewWindow(files))
                return;
        }

        // Needed for ANSI code pages such as CP949.
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

        // Applies PerMonitorV2 (ApplicationHighDpiMode in the csproj) and visual styles.
        ApplicationConfiguration.Initialize();
        Theme.Start();
        Options.Load();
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
            var main = new MainForm(args);
            if (args.Length == 0 && Session.LoadOthers() is { Count: > 0 } others)
            {
                // The program was ended with several windows open: the others come up again too.
                main.Shown += (_, _) =>
                {
                    foreach (Session other in others)
                        main.OpenRootWindow([], other.Bounds, other);
                    main.Activate();
                };
            }
            else if (restartWindows.Count > 0)
            {
                main.Shown += (_, _) =>
                {
                    foreach ((Rectangle? bounds, List<string> files) in restartWindows)
                    {
                        if (files.Count > 0)
                            main.OpenRootWindow([.. files], bounds);
                    }
                    main.Activate();
                };
            }
            Application.Run(new WindowsContext(main));
        }
        finally
        {
            DeskInfo.DeleteProgram();
        }
    }

    /// <summary>First argument of the process that an update starts in place of the one that runs.</summary>
    public const string RestartArgument = "--restart";

    /// <summary>
    /// After <see cref="RestartArgument"/>: the files that follow are for another window, which was at
    /// the place named after "=": left, top, width and height.
    /// </summary>
    public const string WindowArgument = "--window";

    private static Rectangle? BoundsOf(string argument)
    {
        int equals = argument.IndexOf('=');
        if (equals < 0)
            return null;
        string[] parts = argument[(equals + 1)..].Split(',');
        int[] numbers = new int[4];
        if (parts.Length != 4)
            return null;
        for (int i = 0; i < 4; i++)
        {
            if (!int.TryParse(parts[i], System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out numbers[i]))
                return null;
        }
        return numbers[2] > 0 && numbers[3] > 0 ? new Rectangle(numbers[0], numbers[1], numbers[2], numbers[3]) : null;
    }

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
