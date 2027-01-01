namespace uNote;

/// <summary>
/// The choices of the settings window that are kept in a file of the program: one line for each, a name
/// and a value.
/// </summary>
internal static class Options
{
    private static readonly string StorePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "uNote", "options.txt");

    /// <summary>
    /// Whether the editors put the input method back to half width when it is at full width. On, unless
    /// the user turned it off.
    /// </summary>
    public static bool NoFullWidth { get; private set; } = true;

    /// <summary>Reads the saved choices. Called once, before the first window is made.</summary>
    public static void Load()
    {
        try
        {
            if (!File.Exists(StorePath))
                return;
            foreach (string line in File.ReadAllLines(StorePath))
            {
                if (line.Trim() is "NoFullWidth=0")
                    NoFullWidth = false;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The choices are as they are without the file.
        }
    }

    /// <summary>Takes the choice, and remembers it.</summary>
    public static void SetNoFullWidth(bool on)
    {
        NoFullWidth = on;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(StorePath)!);
            File.WriteAllLines(StorePath, [$"NoFullWidth={(on ? 1 : 0)}"]);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Not worth a message: the choice just is not remembered.
        }
    }
}
