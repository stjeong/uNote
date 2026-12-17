namespace uNote;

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

    /// <summary>Reads the saved choice and applies it. Called once, before the first window is made.</summary>
    public static void Start()
    {
        try
        {
            Dark = File.Exists(StorePath) && File.ReadAllText(StorePath).Trim() == "dark";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Dark = false;
        }
        Apply();
    }

    /// <summary>Turns the dark theme on or off for the windows of this process, and remembers the choice.</summary>
    public static void Set(bool dark)
    {
        Dark = dark;
        Apply();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(StorePath)!);
            File.WriteAllText(StorePath, dark ? "dark" : "light");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Not worth a message: the theme just is not remembered.
        }
    }

    private static void Apply()
    {
#pragma warning disable WFO5001 // The color mode is marked as experimental in .NET 9.
        Application.SetColorMode(Dark ? SystemColorMode.Dark : SystemColorMode.Classic);
#pragma warning restore WFO5001
    }

    /// <summary>The color for the light theme or the one for the dark theme, whichever is on.</summary>
    public static Color Pick(Color light, Color dark) => Dark ? dark : light;
}
