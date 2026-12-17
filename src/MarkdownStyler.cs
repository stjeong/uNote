using System.Text.RegularExpressions;

namespace uNote;

/// <summary>Character attributes to change. Anything left unset keeps what is already there.</summary>
internal sealed record TextStyle
{
    public bool? Bold { get; init; }
    public bool? Italic { get; init; }
    public bool? Underline { get; init; }
    public bool? Strike { get; init; }
    public bool Mono { get; init; }
    /// <summary>Font size as a multiple of the base size. 0 keeps the size.</summary>
    public float Scale { get; init; }
    public Color? Fore { get; init; }
    public Color? Back { get; init; }
}

internal readonly record struct StyleSpan(int Start, int Length, TextStyle Style);

/// <summary>
/// Finds the Markdown formatting in a text. The text itself is not changed: the markers
/// stay in place (dimmed), so the styled text is still the Markdown source.
/// </summary>
internal static class MarkdownStyler
{
    private static readonly TextStyle Bold = new() { Bold = true };
    private static readonly TextStyle Italic = new() { Italic = true };
    private static readonly TextStyle Strike = new() { Strike = true };
    private static readonly TextStyle Table = new() { Mono = true };

    /// <summary>The styles that have colors, which differ between the light and the dark theme.</summary>
    private sealed class Palette(Color dim, Color link, Color code, Color codeBack, Color blockBack, Color quote, Color marker, Color heading)
    {
        public readonly TextStyle Dim = new() { Fore = dim };
        public readonly TextStyle Link = new() { Fore = link, Underline = true };
        public readonly TextStyle InlineCode = new() { Mono = true, Fore = code, Back = codeBack };
        public readonly TextStyle CodeBlock = new() { Mono = true, Back = blockBack };
        public readonly TextStyle Quote = new() { Fore = quote };
        public readonly TextStyle ListMarker = new() { Fore = marker, Bold = true };
        public readonly TextStyle[] Headings =
            new[] { 2.0f, 1.6f, 1.3f, 1.15f, 1.05f, 1.0f }
                .Select(scale => new TextStyle { Bold = true, Scale = scale, Fore = heading })
                .ToArray();
    }

    private static readonly Palette Light = new(
        Color.FromArgb(165, 165, 165), Color.FromArgb(0, 102, 204), Color.FromArgb(190, 40, 80), Color.FromArgb(238, 238, 238),
        Color.FromArgb(243, 243, 243), Color.FromArgb(100, 110, 120), Color.FromArgb(200, 90, 0), Color.FromArgb(25, 70, 130));
    private static readonly Palette Dark = new(
        Color.FromArgb(120, 120, 120), Color.FromArgb(90, 170, 255), Color.FromArgb(240, 130, 160), Color.FromArgb(70, 70, 70),
        Color.FromArgb(62, 62, 62), Color.FromArgb(160, 170, 180), Color.FromArgb(240, 150, 70), Color.FromArgb(130, 180, 250));

    private static Palette Colors => Theme.Dark ? Dark : Light;
    private static TextStyle Dim => Colors.Dim;
    private static TextStyle Link => Colors.Link;
    private static TextStyle InlineCode => Colors.InlineCode;
    private static TextStyle CodeBlock => Colors.CodeBlock;
    private static TextStyle Quote => Colors.Quote;
    private static TextStyle ListMarker => Colors.ListMarker;
    private static TextStyle[] Headings => Colors.Headings;

    private const RegexOptions Options = RegexOptions.Compiled | RegexOptions.CultureInvariant;
    private static readonly Regex HrRegex = new(@"^ {0,3}([-*_])(?: *\1){2,} *$", Options);
    private static readonly Regex QuoteRegex = new(@"^(?: {0,3}> ?)+", Options);
    private static readonly Regex ListRegex = new(@"\G(\s*)([-*+]|\d{1,9}[.)])(\s+)(\[[ xX]\](?=\s))?", Options);
    private static readonly Regex CodeRegex = new(@"(?<!`)(`+)(?!`)(.+?)(?<!`)\1(?!`)", Options);
    private static readonly Regex LinkRegex = new(@"!?\[([^\]]+)\]\(([^)\s]+)(?:\s+""[^""]*"")?\)", Options);
    private static readonly Regex UrlRegex = new(@"<https?://[^>\s]+>|https?://[^\s<>)\]]+", Options);
    private static readonly Regex BoldRegex = new(@"(\*\*|__)(?=\S)(.+?)(?<=\S)\1", Options);
    private static readonly Regex ItalicRegex = new(
        @"(?<![*\\])\*(?=[^\s*])([^*]+?)(?<=\S)\*(?!\*)|(?<![\w\\])_(?=[^\s_])([^_]+?)(?<=\S)_(?!\w)", Options);
    private static readonly Regex StrikeRegex = new(@"~~(?=\S)(.+?)(?<=\S)~~", Options);

    /// <summary>Stands in for text that later inline rules must not look into.</summary>
    private const char Masked = '￼';

    /// <summary>
    /// Returns the spans to apply, in order: a later span overrides an earlier one where they overlap.
    /// Line breaks in <paramref name="text"/> must be single '\n' characters.
    /// </summary>
    public static List<StyleSpan> Parse(string text)
    {
        var spans = new List<StyleSpan>();
        int pos = 0;
        char fence = '\0';
        int fenceLength = 0;

        while (pos < text.Length)
        {
            int nl = text.IndexOf('\n', pos);
            int end = nl < 0 ? text.Length : nl;
            int next = nl < 0 ? text.Length : nl + 1;
            string line = text.Substring(pos, end - pos);

            int indent = 0;
            while (indent < line.Length && line[indent] == ' ')
                indent++;
            int run = FenceRun(line, indent, out char fenceChar);

            if (fence != '\0')
            {
                Add(spans, pos, next - pos, CodeBlock);
                if (fenceChar == fence && run >= fenceLength && indent <= 3 &&
                    line.AsSpan(indent + run).Trim().IsEmpty)
                {
                    Add(spans, pos, end - pos, Dim);
                    fence = '\0';
                }
            }
            else if (run >= 3 && indent <= 3)
            {
                fence = fenceChar;
                fenceLength = run;
                Add(spans, pos, next - pos, CodeBlock);
                Add(spans, pos, end - pos, Dim);
            }
            else
            {
                StyleLine(spans, line, indent, pos);
            }

            pos = next;
        }

        return spans;
    }

    private static int FenceRun(string line, int at, out char fenceChar)
    {
        fenceChar = at < line.Length ? line[at] : '\0';
        if (fenceChar != '`' && fenceChar != '~')
            return 0;
        int run = 0;
        while (at + run < line.Length && line[at + run] == fenceChar)
            run++;
        return run;
    }

    private static void StyleLine(List<StyleSpan> spans, string line, int indent, int offset)
    {
        if (line.AsSpan().Trim().IsEmpty)
            return;

        if (indent <= 3)
        {
            int level = 0;
            while (indent + level < line.Length && line[indent + level] == '#')
                level++;
            if (level is >= 1 and <= 6 &&
                (indent + level == line.Length || line[indent + level] is ' ' or '\t'))
            {
                Add(spans, offset, line.Length, Headings[level - 1]);
                Add(spans, offset + indent, level, Dim);
                StyleInline(spans, line, indent + level, offset);
                return;
            }

            if (HrRegex.IsMatch(line))
            {
                Add(spans, offset, line.Length, Dim);
                return;
            }
        }

        int start = 0;

        Match quote = QuoteRegex.Match(line);
        if (quote.Success)
        {
            Add(spans, offset, line.Length, Quote);
            Add(spans, offset, quote.Length, Dim);
            start = quote.Length;
        }

        Match list = ListRegex.Match(line, start);
        if (list.Success)
        {
            Add(spans, offset + list.Groups[2].Index, list.Groups[2].Length, ListMarker);
            if (list.Groups[4].Success)
                Add(spans, offset + list.Groups[4].Index, list.Groups[4].Length, ListMarker);
            start = list.Index + list.Length;
        }

        bool table = line.AsSpan(start).TrimStart().StartsWith("|");
        if (table)
            Add(spans, offset + start, line.Length - start, Table);

        StyleInline(spans, line, start, offset);

        if (table)
        {
            for (int i = start; i < line.Length; i++)
            {
                if (line[i] == '|')
                    Add(spans, offset + i, 1, Dim);
            }
        }
    }

    private static void StyleInline(List<StyleSpan> spans, string line, int start, int offset)
    {
        if (start >= line.Length || line.AsSpan(start).IndexOfAny("`*_~[:") < 0)
            return;

        char[] buffer = line.ToCharArray();
        string s = line;

        void Mask(int index, int length)
        {
            Array.Fill(buffer, Masked, index, length);
        }

        for (Match m = CodeRegex.Match(s, start); m.Success; m = m.NextMatch())
        {
            int ticks = m.Groups[1].Length;
            Add(spans, offset + m.Index, m.Length, InlineCode);
            Add(spans, offset + m.Index, ticks, Dim);
            Add(spans, offset + m.Index + m.Length - ticks, ticks, Dim);
            Mask(m.Index, m.Length);
        }
        s = new string(buffer);

        for (Match m = LinkRegex.Match(s, start); m.Success; m = m.NextMatch())
        {
            Group label = m.Groups[1];
            int labelEnd = label.Index + label.Length;
            int matchEnd = m.Index + m.Length;
            Add(spans, offset + m.Index, label.Index - m.Index, Dim);
            Add(spans, offset + label.Index, label.Length, Link);
            Add(spans, offset + labelEnd, matchEnd - labelEnd, Dim);
            Mask(m.Index, label.Index - m.Index);
            Mask(labelEnd, matchEnd - labelEnd);
        }
        s = new string(buffer);

        for (Match m = UrlRegex.Match(s, start); m.Success; m = m.NextMatch())
        {
            Add(spans, offset + m.Index, m.Length, Link);
            Mask(m.Index, m.Length);
        }
        s = new string(buffer);

        for (Match m = BoldRegex.Match(s, start); m.Success; m = m.NextMatch())
        {
            Add(spans, offset + m.Groups[2].Index, m.Groups[2].Length, Bold);
            Add(spans, offset + m.Index, 2, Dim);
            Add(spans, offset + m.Index + m.Length - 2, 2, Dim);
            Mask(m.Index, 2);
            Mask(m.Index + m.Length - 2, 2);
        }
        s = new string(buffer);

        for (Match m = ItalicRegex.Match(s, start); m.Success; m = m.NextMatch())
        {
            Add(spans, offset + m.Index + 1, m.Length - 2, Italic);
            Add(spans, offset + m.Index, 1, Dim);
            Add(spans, offset + m.Index + m.Length - 1, 1, Dim);
        }

        for (Match m = StrikeRegex.Match(s, start); m.Success; m = m.NextMatch())
        {
            Add(spans, offset + m.Groups[1].Index, m.Groups[1].Length, Strike);
            Add(spans, offset + m.Index, 2, Dim);
            Add(spans, offset + m.Index + m.Length - 2, 2, Dim);
        }
    }

    private static void Add(List<StyleSpan> spans, int start, int length, TextStyle style)
    {
        if (length > 0)
            spans.Add(new StyleSpan(start, length, style));
    }
}
