using System.Text;

namespace uNote;

/// <summary>
/// The files opened lately, newest first, kept in a text file that all uNote windows share
/// (each window is its own process).
/// </summary>
internal static class RecentFiles
{
    /// <summary>How many paths are kept. More than the menu shows, because files that no longer exist are left out there.</summary>
    private const int Capacity = 50;

    /// <summary>How many files the menu lists.</summary>
    public const int MenuCount = 25;

    private static readonly string StorePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "uNote", "recent.txt");

    /// <summary>Puts the file at the top of the list.</summary>
    public static void Add(string path)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(StorePath)!);

            // The file stays locked from reading to writing, so that two windows do not lose each other's entry.
            using FileStream stream = OpenStore();
            List<string> paths = Read(stream);
            paths.RemoveAll(other => string.Equals(other, path, StringComparison.OrdinalIgnoreCase));
            paths.Insert(0, path);
            if (paths.Count > Capacity)
                paths.RemoveRange(Capacity, paths.Count - Capacity);

            stream.SetLength(0);
            using var writer = new StreamWriter(stream, new UTF8Encoding(false));
            foreach (string line in paths)
                writer.WriteLine(line);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The list is a convenience: opening the file itself must not fail because of it.
        }
    }

    /// <summary>The newest files that still exist, at most <see cref="MenuCount"/>.</summary>
    public static List<string> ForMenu()
    {
        List<string> paths;
        try
        {
            if (!File.Exists(StorePath))
                return [];
            using var stream = new FileStream(StorePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            paths = Read(stream);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }

        var existing = new List<string>();
        foreach (string path in paths)
        {
            if (existing.Count == MenuCount)
                break;
            if (File.Exists(path))
                existing.Add(path);
        }
        return existing;
    }

    private static FileStream OpenStore()
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                return new FileStream(StorePath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException) when (attempt < 5)
            {
                // Another window is writing its entry.
                Thread.Sleep(20);
            }
        }
    }

    private static List<string> Read(Stream stream)
    {
        var paths = new List<string>();
        var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, bufferSize: 4096, leaveOpen: true);
        while (reader.ReadLine() is { } line)
        {
            if (line.Length > 0)
                paths.Add(line);
        }
        return paths;
    }
}
