using System.Net;

namespace uNote;

/// <summary>An element or a piece of text of the HTML that the preview draws itself.</summary>
internal sealed class HtmlNode
{
    /// <summary>The name of the element in lower case. Null for text.</summary>
    public string? Tag;
    public string Text = "";
    public Dictionary<string, string>? Attributes;
    public readonly List<HtmlNode> Children = [];
    public HtmlNode? Parent;

    public string? Attr(string name) =>
        Attributes is not null && Attributes.TryGetValue(name, out string? value) ? value : null;

    public bool HasClass(string name)
    {
        string? classes = Attr("class");
        if (classes is null)
            return false;
        if (classes == name)
            return true;
        foreach (string one in classes.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (one == name)
                return true;
        }
        return false;
    }
}

/// <summary>
/// Reads HTML into a tree, the way the preview needs it: what Markdig writes, and the HTML that somebody
/// put into a Markdown file. It forgives what is not closed or closed twice, and leaves out scripts and
/// styles. It is not a browser: what the page would do with CSS or scripts is not known here.
/// </summary>
internal static class HtmlParser
{
    private static readonly HashSet<string> Void =
        ["br", "hr", "img", "input", "meta", "link", "area", "base", "col", "embed", "source", "track", "wbr", "param"];

    /// <summary>Elements whose content is not text of the page.</summary>
    private static readonly HashSet<string> Skipped = ["script", "style", "title", "textarea", "template", "noscript", "head"];

    /// <summary>Elements that end a paragraph that is still open.</summary>
    private static readonly HashSet<string> EndsParagraph =
    [
        "address", "article", "aside", "blockquote", "center", "details", "div", "dl", "fieldset", "figcaption",
        "figure", "footer", "form", "h1", "h2", "h3", "h4", "h5", "h6", "header", "hr", "main", "nav", "ol", "p",
        "pre", "section", "summary", "table", "ul",
    ];

    private const int MaxDepth = 200;

    public static HtmlNode Parse(string html)
    {
        var root = new HtmlNode { Tag = "body" };
        HtmlNode current = root;
        int depth = 0;
        int i = 0;
        while (i < html.Length)
        {
            int open = html.IndexOf('<', i);
            if (open < 0)
            {
                AddText(current, html[i..]);
                break;
            }
            if (open > i)
                AddText(current, html[i..open]);

            if (string.CompareOrdinal(html, open, "<!--", 0, 4) == 0)
            {
                int end = html.IndexOf("-->", open + 4, StringComparison.Ordinal);
                i = end < 0 ? html.Length : end + 3;
                continue;
            }
            char next = open + 1 < html.Length ? html[open + 1] : '\0';
            if (next is '!' or '?')
            {
                int end = html.IndexOf('>', open);
                i = end < 0 ? html.Length : end + 1;
                continue;
            }
            if (next == '/')
            {
                int end = html.IndexOf('>', open);
                if (end < 0)
                {
                    i = html.Length;
                    break;
                }
                string name = html[(open + 2)..end].Trim().ToLowerInvariant();
                i = end + 1;
                // Closes the nearest element of that name, with all that is open inside it. A stray one is ignored.
                for (HtmlNode? node = current; node is not null && node != root; node = node.Parent)
                {
                    if (node.Tag == name)
                    {
                        for (HtmlNode? up = current; up != node.Parent; up = up!.Parent)
                            depth--;
                        current = node.Parent!;
                        break;
                    }
                }
                continue;
            }
            if (!char.IsAsciiLetter(next))
            {
                // A "<" that begins no tag is text.
                AddText(current, "<");
                i = open + 1;
                continue;
            }

            int at = open + 1;
            while (at < html.Length && !char.IsWhiteSpace(html[at]) && html[at] is not ('>' or '/'))
                at++;
            string tag = html[(open + 1)..at].ToLowerInvariant();
            var element = new HtmlNode { Tag = tag };
            bool selfClosed = ReadAttributes(html, ref at, element);
            i = at;

            if (Skipped.Contains(tag))
            {
                if (!selfClosed)
                {
                    int end = html.IndexOf("</" + tag, i, StringComparison.OrdinalIgnoreCase);
                    int close = end < 0 ? -1 : html.IndexOf('>', end);
                    i = close < 0 ? html.Length : close + 1;
                }
                continue;
            }
            // Of a whole page, only what is in the body is shown.
            if (tag is "html" or "body")
                continue;

            // What the new element ends without being told.
            if (EndsParagraph.Contains(tag) && current.Tag == "p")
                Leave(ref current, ref depth, current);
            switch (tag)
            {
                case "li":
                    CloseUpTo(ref current, ref depth, root, ["li"], ["ul", "ol"]);
                    break;
                case "dt" or "dd":
                    CloseUpTo(ref current, ref depth, root, ["dt", "dd"], ["dl"]);
                    break;
                case "tr":
                    CloseUpTo(ref current, ref depth, root, ["tr"], ["table"]);
                    break;
                case "td" or "th":
                    CloseUpTo(ref current, ref depth, root, ["td", "th"], ["tr", "table"]);
                    break;
                case "thead" or "tbody" or "tfoot":
                    CloseUpTo(ref current, ref depth, root, ["thead", "tbody", "tfoot"], ["table"]);
                    break;
            }

            element.Parent = current;
            current.Children.Add(element);
            if (!selfClosed && !Void.Contains(tag) && depth < MaxDepth)
            {
                current = element;
                depth++;
            }
        }
        return root;
    }

    /// <summary>Closes the nearest open element with one of the names, unless one of the limits comes first.</summary>
    private static void CloseUpTo(ref HtmlNode current, ref int depth, HtmlNode root, string[] names, string[] limits)
    {
        for (HtmlNode? node = current; node is not null && node != root; node = node.Parent)
        {
            if (Array.IndexOf(limits, node.Tag) >= 0)
                return;
            if (Array.IndexOf(names, node.Tag) >= 0)
            {
                Leave(ref current, ref depth, node);
                return;
            }
        }
    }

    /// <summary>Goes up to the parent of the element, which is the current one or one around it.</summary>
    private static void Leave(ref HtmlNode current, ref int depth, HtmlNode element)
    {
        for (HtmlNode? up = current; up != element.Parent; up = up!.Parent)
            depth--;
        current = element.Parent!;
    }

    private static void AddText(HtmlNode parent, string raw)
    {
        if (raw.Length == 0)
            return;
        string text = raw.Contains('&') ? WebUtility.HtmlDecode(raw) : raw;
        parent.Children.Add(new HtmlNode { Text = text, Parent = parent });
    }

    /// <summary>Reads up to and over the ">" of the tag. True if the tag ends with "/>".</summary>
    private static bool ReadAttributes(string html, ref int at, HtmlNode element)
    {
        while (at < html.Length)
        {
            while (at < html.Length && char.IsWhiteSpace(html[at]))
                at++;
            if (at >= html.Length)
                return false;
            if (html[at] == '>')
            {
                at++;
                return false;
            }
            if (html[at] == '/')
            {
                at++;
                if (at < html.Length && html[at] == '>')
                {
                    at++;
                    return true;
                }
                continue;
            }

            int before = at;
            int start = at;
            while (at < html.Length && !char.IsWhiteSpace(html[at]) && html[at] is not ('=' or '>' or '/'))
                at++;
            string name = html[start..at].ToLowerInvariant();
            while (at < html.Length && char.IsWhiteSpace(html[at]))
                at++;
            string value = "";
            if (at < html.Length && html[at] == '=')
            {
                at++;
                while (at < html.Length && char.IsWhiteSpace(html[at]))
                    at++;
                if (at < html.Length && html[at] is '"' or '\'')
                {
                    char quote = html[at];
                    int end = html.IndexOf(quote, at + 1);
                    if (end < 0)
                        end = html.Length;
                    value = html[(at + 1)..end];
                    at = Math.Min(end + 1, html.Length);
                }
                else
                {
                    start = at;
                    while (at < html.Length && !char.IsWhiteSpace(html[at]) && html[at] != '>')
                        at++;
                    value = html[start..at];
                }
            }
            if (name.Length == 0)
            {
                // Something that is no name: passed over, so that the reading goes on.
                if (at == before)
                    at++;
                continue;
            }
            element.Attributes ??= new Dictionary<string, string>(StringComparer.Ordinal);
            element.Attributes.TryAdd(name, value.Contains('&') ? WebUtility.HtmlDecode(value) : value);
        }
        return false;
    }
}
