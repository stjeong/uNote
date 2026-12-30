using System.Globalization;
using System.Text;

namespace uNote;

/// <summary>A file that was open when a window was closed, and how it was shown.</summary>
/// <param name="FolderTitle">Whether the tab is named by the folder of the file.</param>
/// <param name="Highlight">Whether the tab stands out by its color.</param>
internal sealed record SessionFile(string Path, bool HexDump, bool Markdown, bool PreviewOn, bool PreviewOnly, bool FolderTitle = false, bool Highlight = false);

/// <summary>
/// The files of the uNote window that was closed last, kept in a small text file so that the next start
/// can open them again. The first line holds the selected tab and the word wrap setting; each line after
/// it holds the view flags of a file, a tab character and its path.
/// When the program is ended with several windows open, each of the others is kept in a file of its
/// own ("session.1.txt" and so on), with its place after the word wrap setting.
/// </summary>
/// <param name="Bounds">Of another window: where it was. Null for the window whose place is kept apart.</param>
/// <param name="Maximized">Of another window: whether it was maximized.</param>
internal sealed record Session(IReadOnlyList<SessionFile> Files, int Selected, bool WordWrap, Rectangle? Bounds = null, bool Maximized = false)
{
    private const string Header = "uNote session 1";

    private static readonly string Folder = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "uNote");

    private static string PathOf(int window) =>
        System.IO.Path.Combine(Folder, window == 0 ? "session.txt" : string.Create(CultureInfo.InvariantCulture, $"session.{window}.txt"));

    /// <summary>The other windows that were open when the program was ended, in their order.</summary>
    public static List<Session> LoadOthers()
    {
        var others = new List<Session>();
        for (int window = 1; Load(window) is { } session; window++)
            others.Add(session);
        return others;
    }

    /// <summary>Forgets the other windows: the program was not ended with them open.</summary>
    public static void ClearOthers()
    {
        try
        {
            for (int window = 1; File.Exists(PathOf(window)); window++)
                File.Delete(PathOf(window));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // What stays is shown again at the next start, which is no harm.
        }
    }

    /// <summary>The saved session, or null if there is none that can be read.</summary>
    public static Session? Load(int window = 0)
    {
        string StorePath = PathOf(window);
        try
        {
            if (!File.Exists(StorePath))
                return null;

            string[] lines = File.ReadAllLines(StorePath, Encoding.UTF8);
            if (lines.Length < 2 || lines[0] != Header)
                return null;

            string[] head = lines[1].Split(',');
            if (head.Length < 2 || !int.TryParse(head[0], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int selected))
                return null;

            Rectangle? bounds = null;
            bool maximized = false;
            if (head.Length >= 7)
            {
                int[] place = new int[4];
                bool read = true;
                for (int i = 0; i < 4; i++)
                    read &= int.TryParse(head[2 + i], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out place[i]);
                if (read && place[2] > 0 && place[3] > 0)
                    bounds = new Rectangle(place[0], place[1], place[2], place[3]);
                maximized = head[6] == "1";
            }

            var files = new List<SessionFile>();
            foreach (string line in lines.Skip(2))
            {
                int tab = line.IndexOf('\t');
                if (tab < 0 || tab == line.Length - 1)
                    continue;

                string flags = line[..tab];
                files.Add(new SessionFile(line[(tab + 1)..], flags.Contains('H'), flags.Contains('M'),
                    flags.Contains('P'), flags.Contains('O'), flags.Contains('D'), flags.Contains('L')));
            }
            return new Session(files, selected, head[1] != "0", bounds, maximized);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public void Save(int window = 0)
    {
        string StorePath = PathOf(window);
        try
        {
            var text = new StringBuilder();
            text.AppendLine(Header);
            text.Append(string.Create(CultureInfo.InvariantCulture, $"{Selected},{(WordWrap ? 1 : 0)}"));
            if (Bounds is { } at)
                text.Append(string.Create(CultureInfo.InvariantCulture, $",{at.X},{at.Y},{at.Width},{at.Height},{(Maximized ? 1 : 0)}"));
            text.AppendLine();
            foreach (SessionFile file in Files)
            {
                string flags = (file.HexDump ? "H" : "") + (file.Markdown ? "M" : "") +
                               (file.PreviewOn ? "P" : "") + (file.PreviewOnly ? "O" : "") + (file.FolderTitle ? "D" : "") + (file.Highlight ? "L" : "");
                text.Append(flags.Length == 0 ? "-" : flags).Append('\t').AppendLine(file.Path);
            }

            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(StorePath)!);
            File.WriteAllText(StorePath, text.ToString(), new UTF8Encoding(false));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Not worth a message: the next start just opens with an empty tab.
        }
    }
}
