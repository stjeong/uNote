using System.Globalization;
using System.Runtime.InteropServices;

namespace uNote;

/// <summary>
/// The font of the editors, kept in a small text file for every uNote window: one font for the text as
/// a whole (Latin letters, digits, signs), and one for Hangul, which the first font usually does not have.
/// </summary>
internal static class EditorFont
{
    public const string DefaultWestern = "Consolas";
    public const float DefaultSize = 11f;
    public const float MinSize = 6f;
    public const float MaxSize = 72f;

    /// <summary>What Windows itself shows Hangul in, where no font is chosen for it.</summary>
    public const string SystemHangul = "Malgun Gothic";

    private static readonly string StorePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "uNote", "font.txt");

    public static string Western { get; private set; } = DefaultWestern;

    /// <summary>The font for Hangul. Empty: left to the editor, which picks one by itself.</summary>
    public static string Hangul { get; private set; } = "";

    /// <summary>In points.</summary>
    public static float Size { get; private set; } = DefaultSize;

    /// <summary>Reads the saved choice. Called once, before the first window is made.</summary>
    public static void Start()
    {
        try
        {
            if (!File.Exists(StorePath))
                return;

            // Three lines: the font, the font for Hangul (may be empty), the size.
            string[] lines = File.ReadAllLines(StorePath);
            if (lines.Length > 0 && lines[0].Trim() is { Length: > 0 } western)
                Western = western;
            if (lines.Length > 1)
                Hangul = lines[1].Trim();
            if (lines.Length > 2 && float.TryParse(lines[2].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float size))
                Size = Math.Clamp(size, MinSize, MaxSize);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The fonts stay what they are without a choice.
        }
    }

    /// <summary>Changes the choice and remembers it. The editors that are open are told by the caller.</summary>
    public static void Set(string western, string hangul, float size)
    {
        Western = western.Trim().Length > 0 ? western.Trim() : DefaultWestern;
        Hangul = hangul.Trim();
        Size = Math.Clamp(size, MinSize, MaxSize);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(StorePath)!);
            File.WriteAllLines(StorePath, [Western, Hangul, Size.ToString(CultureInfo.InvariantCulture)]);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Not worth a message: the fonts just are not remembered.
        }
    }

    /// <summary>Whether the letters of the font all have one width, as those of Consolas have.</summary>
    public static bool IsFixedWidth(Font font)
    {
        const TextFormatFlags Flags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
        return TextRenderer.MeasureText("iiiiiiii", font, System.Drawing.Size.Empty, Flags).Width ==
               TextRenderer.MeasureText("WWWWWWWW", font, System.Drawing.Size.Empty, Flags).Width;
    }

    /// <summary>The names of the installed fonts.</summary>
    public static List<string> AllFonts()
    {
        using var installed = new System.Drawing.Text.InstalledFontCollection();
        return installed.Families.Select(family => family.Name).Where(name => name.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(name => name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>The names of the installed fonts that have Hangul.</summary>
    public static List<string> HangulFonts()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        IntPtr screen = GetDC(IntPtr.Zero);
        try
        {
            var filter = new LOGFONT { lfCharSet = HANGEUL_CHARSET, lfFaceName = "" };
            EnumFontFamiliesEx(screen, ref filter, (font, _, _, _) =>
            {
                string name = Marshal.PtrToStructure<LOGFONT>(font).lfFaceName;
                // "@name" is the same font turned for vertical writing.
                if (name.Length > 0 && !name.StartsWith('@'))
                    names.Add(name);
                return 1;
            }, IntPtr.Zero, 0);
        }
        finally
        {
            ReleaseDC(IntPtr.Zero, screen);
        }
        return names.OrderBy(name => name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    private const byte HANGEUL_CHARSET = 129;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct LOGFONT
    {
        public int lfHeight, lfWidth, lfEscapement, lfOrientation, lfWeight;
        public byte lfItalic, lfUnderline, lfStrikeOut, lfCharSet, lfOutPrecision, lfClipPrecision, lfQuality, lfPitchAndFamily;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string lfFaceName;
    }

    private delegate int EnumFontProc(IntPtr font, IntPtr metrics, uint type, IntPtr lParam);

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode, EntryPoint = "EnumFontFamiliesExW")]
    private static extern int EnumFontFamiliesEx(IntPtr dc, ref LOGFONT filter, EnumFontProc callback, IntPtr lParam, uint flags);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr window);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr window, IntPtr dc);
}
