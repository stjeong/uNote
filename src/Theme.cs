using System.Runtime.InteropServices;

namespace uNote;

/// <summary>Which theme the user asked for.</summary>
internal enum ThemeMode
{
    Light,
    Dark,
    /// <summary>The one that DeskInfo is set to.</summary>
    Default,
}

/// <summary>
/// The dark theme: whether it is on, kept in a small text file for every uNote window, and the colors
/// of what the program draws itself. Everything else takes the system colors, which Windows Forms
/// turns dark with <see cref="Application.SetColorMode"/>.
/// </summary>
internal static class Theme
{
    private static readonly string StorePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "uNote", "theme.txt");

    /// <summary>Whether the dark theme is on in this process.</summary>
    public static bool Dark { get; private set; }

    /// <summary>What the user chose in the menu.</summary>
    public static ThemeMode Mode { get; private set; }

    /// <summary>
    /// What DeskInfo said last, in this run or an earlier one. It decides in <see cref="ThemeMode.Default"/>,
    /// and is kept so that the program starts in that theme before DeskInfo has answered.
    /// </summary>
    private static bool _deskInfoDark;

    /// <summary>
    /// The messages of DeskInfo, by the names it registers them with. With the first a window asks for
    /// the theme (wParam: its handle). DeskInfo answers with the second, and also sends it to every
    /// window when its setting changes (wParam: 1 dark, 0 light).
    /// </summary>
    public static readonly int GetCurrentThemeMessage = (int)RegisterWindowMessage("sysnet.DeskInfo.GetCurrentTheme");
    public static readonly int SetCurrentThemeMessage = (int)RegisterWindowMessage("sysnet.DeskInfo.SetCurrentTheme");

    /// <summary>Reads the saved choice and applies it. Called once, before the first window is made.</summary>
    public static void Start()
    {
        try
        {
            // First line: the choice. Second line: the theme of DeskInfo, as last heard.
            string[] lines = File.Exists(StorePath) ? File.ReadAllLines(StorePath) : [];
            Mode = lines.Length == 0 ? ThemeMode.Light : lines[0].Trim() switch
            {
                "dark" => ThemeMode.Dark,
                "default" => ThemeMode.Default,
                _ => ThemeMode.Light,
            };
            _deskInfoDark = lines.Length > 1 && lines[1].Trim() == "dark";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Mode = ThemeMode.Light;
        }
        Dark = Mode == ThemeMode.Default ? _deskInfoDark : Mode == ThemeMode.Dark;
        Apply();
    }

    /// <summary>Takes the choice of the user, and remembers it. True if the theme itself is another one now.</summary>
    public static bool SetMode(ThemeMode mode)
    {
        Mode = mode;
        return Update();
    }

    /// <summary>Takes what DeskInfo says its theme is. True if the theme of this program is another one now.</summary>
    public static bool SetDeskInfoTheme(bool dark)
    {
        if (_deskInfoDark == dark)
            return false;

        _deskInfoDark = dark;
        return Update();
    }

    /// <summary>Asks DeskInfo for its theme. It answers the window, if it runs.</summary>
    public static void AskDeskInfo(nint window)
    {
        if (GetCurrentThemeMessage != 0)
            PostMessage(0xFFFF /* HWND_BROADCAST */, GetCurrentThemeMessage, window, 0);
    }

    private static bool Update()
    {
        bool dark = Mode == ThemeMode.Default ? _deskInfoDark : Mode == ThemeMode.Dark;
        bool changed = dark != Dark;
        Dark = dark;
        if (changed)
            Apply();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(StorePath)!);
            string mode = Mode switch { ThemeMode.Dark => "dark", ThemeMode.Default => "default", _ => "light" };
            File.WriteAllLines(StorePath, [mode, _deskInfoDark ? "dark" : "light"]);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Not worth a message: the theme just is not remembered.
        }
        return changed;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessage(string name);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(nint window, int message, nint wParam, nint lParam);

    private static void Apply()
    {
#pragma warning disable WFO5001 // The color mode is marked as experimental in .NET 9.
        Application.SetColorMode(Dark ? SystemColorMode.Dark : SystemColorMode.Classic);
#pragma warning restore WFO5001
        // The menus: in the light theme the item under the mouse gets a paler blue than Windows Forms
        // gives it. The colors are read anew, as those of the dark theme differ.
        ToolStripManager.Renderer = new ToolStripProfessionalRenderer(Dark ? new ProfessionalColorTable() : new LightMenuColors());
    }

    /// <summary>The colors of the menus in the light theme: a pale blue for the item the mouse is on.</summary>
    private sealed class LightMenuColors : ProfessionalColorTable
    {
        private static readonly Color Selected = Color.FromArgb(229, 241, 251);
        private static readonly Color Border = Color.FromArgb(180, 213, 240);

        public override Color MenuItemSelected => Selected;
        public override Color MenuItemSelectedGradientBegin => Selected;
        public override Color MenuItemSelectedGradientEnd => Selected;
        public override Color MenuItemBorder => Border;
    }

    /// <summary>The color for the light theme or the one for the dark theme, whichever is on.</summary>
    public static Color Pick(Color light, Color dark) => Dark ? dark : light;
}
