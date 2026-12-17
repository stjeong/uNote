using System.Text;

namespace uNote;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        // Needed for ANSI code pages such as CP949.
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

        // Applies PerMonitorV2 (ApplicationHighDpiMode in the csproj) and visual styles.
        ApplicationConfiguration.Initialize();
        Theme.Start();
        Updater.RemoveOldFilesLater();
        Application.Run(new MainForm(args));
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
