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
/// </summary>
internal sealed record Session(IReadOnlyList<SessionFile> Files, int Selected, bool WordWrap)
{
    private const string Header = "uNote session 1";

    private static readonly string StorePath = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "uNote", "session.txt");

    /// <summary>The saved session, or null if there is none that can be read.</summary>
    public static Session? Load()
    {
        try
        {
            if (!File.Exists(StorePath))
                return null;

            string[] lines = File.ReadAllLines(StorePath, Encoding.UTF8);
            if (lines.Length < 2 || lines[0] != Header)
                return null;

            string[] head = lines[1].Split(',');
            if (head.Length != 2 || !int.TryParse(head[0], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int selected))
                return null;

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
            return new Session(files, selected, head[1] != "0");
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
            var text = new StringBuilder();
            text.AppendLine(Header);
            text.AppendLine(string.Create(CultureInfo.InvariantCulture, $"{Selected},{(WordWrap ? 1 : 0)}"));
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
