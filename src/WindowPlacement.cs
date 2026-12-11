using System.Globalization;

namespace uNote;

/// <summary>Where the main window was when a uNote window was last closed, kept in a small text file.</summary>
internal sealed record WindowPlacement(Rectangle Bounds, bool Maximized)
{
    private static readonly string StorePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "uNote", "window.txt");

    /// <summary>The saved placement, or null if there is none that can be read.</summary>
    public static WindowPlacement? Load()
    {
        try
        {
            if (!File.Exists(StorePath))
                return null;

            string[] parts = File.ReadAllText(StorePath).Trim().Split(',');
            if (parts.Length != 5)
                return null;

            var numbers = new int[5];
            for (int i = 0; i < numbers.Length; i++)
            {
                if (!int.TryParse(parts[i], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out numbers[i]))
                    return null;
            }
            if (numbers[2] <= 0 || numbers[3] <= 0)
                return null;
            return new WindowPlacement(new Rectangle(numbers[0], numbers[1], numbers[2], numbers[3]), numbers[4] != 0);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(StorePath)!);
            File.WriteAllText(StorePath, string.Create(CultureInfo.InvariantCulture,
                $"{Bounds.X},{Bounds.Y},{Bounds.Width},{Bounds.Height},{(Maximized ? 1 : 0)}"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Not worth a message: the window just opens at the default place next time.
        }
    }
}
