using System.Net;
using System.Text.RegularExpressions;

namespace uNote;

/// <summary>
/// The last four are of a state diagram: the dot of the start, the dot in a ring of the end, the bar of
/// a fork or join, and a note.
/// </summary>
internal enum FlowShape { Rect, Round, Stadium, Circle, Diamond, Hexagon, Dot, DotEnd, Bar, Note }

internal enum FlowLine { Normal, Thick, Dotted, Invisible }

internal enum FlowEnd { None, Arrow, Circle, Cross }

/// <summary>A node of a flowchart, or a subgraph with the nodes and subgraphs inside it.</summary>
internal sealed class FlowNode
{
    public string Id = "";
    public string Text = "";
    public FlowShape Shape;
    public bool IsGroup;
    public FlowNode? Parent;
    public readonly List<FlowNode> Children = [];
    /// <summary>Where the flow goes to: 'B', 'T', 'R' or 'L'. 0: as around it.</summary>
    public char Direction;

    // The size of the text, which the one who draws it measures before the layout.
    public float LabelWidth, LabelHeight;
    public object? Label;

    /// <summary>What the layout finds: the box, in the end in the coordinates of the chart.</summary>
    public float X, Y, Width, Height;
}

internal sealed class FlowEdge(FlowNode from, FlowNode to)
{
    public FlowNode From = from, To = to;
    public string Text = "";
    public FlowLine Line;
    public FlowEnd Start, End = FlowEnd.Arrow;
    /// <summary>How many ranks the edge spans at least.</summary>
    public int Length = 1;

    public float LabelWidth, LabelHeight;
    public object? Label;

    /// <summary>The subgraph whose layout placed the edge.</summary>
    public FlowNode? Owner;
    public List<PointF> Points = [];
    public PointF LabelCenter;
    public bool LabelPlaced;

    /// <summary>
    /// Of a link from a node back to itself: the side of the node that its bow is at (-1: above or at the
    /// left, 1: below or at the right), whether that is above or below, and how far from the node the
    /// bow begins, which is where the bows nearer to the node on that side end.
    /// </summary>
    public int LoopSide = 1;
    public bool LoopVertical;
    public float LoopBase;
}

internal sealed class FlowChart(FlowNode root)
{
    public readonly FlowNode Root = root;
    /// <summary>All nodes and subgraphs, one that is around others before them.</summary>
    public readonly List<FlowNode> Nodes = [];
    public readonly List<FlowEdge> Edges = [];
    public float Width, Height;
}

/// <summary>
/// Reads the flowchart of a Mermaid diagram: nodes in their shapes, the links between them with their
/// texts, and subgraphs. What only changes colors (style, classDef, ...) is passed over.
/// </summary>
internal static partial class Mermaid
{
    [GeneratedRegex(@"^(?:flowchart|graph)(?:-elk)?(?![\w-])(?:\s+(TB|TD|BT|LR|RL)(?![\w-]))?\s*;?(.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex Header();

    [GeneratedRegex(@"\G\s*(?<s>[<ox](?=[-=]))?(?:(?<n>-{2,})|(?<t>={2,})|-(?<d>\.+)-|(?<o>-\.)(?![-.])|(?<i>~{3,}))(?<e>[>ox])?")]
    private static partial Regex Link();

    [GeneratedRegex(@"(?<n>-{2,})(?<e>[>ox])?")]
    private static partial Regex NormalEnd();

    [GeneratedRegex(@"(?<n>={2,})(?<e>[>ox])?")]
    private static partial Regex ThickEnd();

    [GeneratedRegex(@"(?<n>\.+)-(?<e>[>ox])?")]
    private static partial Regex DottedEnd();

    [GeneratedRegex(@"^([^\s\[""]+)\s*\[(.*)\]$")]
    private static partial Regex GroupHeader();

    [GeneratedRegex(@"label\s*:\s*(?:""([^""]*)""|([^,}]+))")]
    private static partial Regex LabelOption();

    [GeneratedRegex(@"<br\s*/?>|\\n", RegexOptions.IgnoreCase)]
    private static partial Regex LineBreak();

    [GeneratedRegex(@"</?[a-zA-Z][^>]*>")]
    private static partial Regex AnyTag();

    [GeneratedRegex(@"#(\w+);")]
    private static partial Regex Entity();

    private static readonly (string Open, string[] Close, FlowShape Shape)[] Shapes =
    [
        ("(((", [")))"], FlowShape.Circle),
        ("((", ["))"], FlowShape.Circle),
        ("([", ["])"], FlowShape.Stadium),
        ("[[", ["]]"], FlowShape.Rect),
        ("[(", [")]"], FlowShape.Round),
        ("[/", ["/]", "\\]"], FlowShape.Rect),
        ("[\\", ["\\]", "/]"], FlowShape.Rect),
        ("{{", ["}}"], FlowShape.Hexagon),
        ("{", ["}"], FlowShape.Diamond),
        ("(", [")"], FlowShape.Round),
        ("[", ["]"], FlowShape.Rect),
        (">", ["]"], FlowShape.Rect),
    ];

    /// <summary>The flowchart that the text describes. Null if it is another kind of diagram, or none.</summary>
    public static FlowChart? Parse(string source)
    {
        string[] lines = source.Replace("\r", "").Split('\n');
        int at = 0;
        while (at < lines.Length && lines[at].Trim().Length == 0)
            at++;
        if (at < lines.Length && lines[at].Trim() == "---")
        {
            // Settings in front of the diagram.
            at++;
            while (at < lines.Length && lines[at].Trim() != "---")
                at++;
            at++;
        }

        Match? header = null;
        for (; at < lines.Length; at++)
        {
            string line = lines[at].Trim();
            if (line.Length == 0 || line.StartsWith("%%", StringComparison.Ordinal))
                continue;
            header = Header().Match(line);
            at++;
            break;
        }
        if (header is not { Success: true })
            return null;

        var reader = new Reader(DirectionOf(header.Groups[1].Value));
        reader.Line(header.Groups[2].Value);
        for (; at < lines.Length; at++)
            reader.Line(lines[at]);
        return reader.Finish();
    }

    /// <summary>The lines of a text of the diagram, without the tags and the quoting it was written with.</summary>
    public static string[] Lines(string text)
    {
        text = LineBreak().Replace(text, "\n");
        text = AnyTag().Replace(text, "");
        text = Entity().Replace(text, match =>
        {
            string name = match.Groups[1].Value;
            return WebUtility.HtmlDecode("&" + (char.IsAsciiDigit(name[0]) ? "#" : "") + name + ";");
        });
        if (text.Contains('&'))
            text = WebUtility.HtmlDecode(text);
        var lines = new List<string>();
        foreach (string line in text.Split('\n'))
            lines.Add(line.Trim());
        while (lines.Count > 0 && lines[^1].Length == 0)
            lines.RemoveAt(lines.Count - 1);
        while (lines.Count > 0 && lines[0].Length == 0)
            lines.RemoveAt(0);
        return [.. lines];
    }

    private static char DirectionOf(string name) => name.ToUpperInvariant() switch
    {
        "BT" => 'T',
        "LR" => 'R',
        "RL" => 'L',
        _ => 'B',
    };

    private static string Clean(string text)
    {
        text = text.Trim();
        if (text.Length >= 2 && text[0] == '"' && text[^1] == '"')
            text = text[1..^1].Trim();
        if (text.Length >= 2 && text[0] == '`' && text[^1] == '`')
            text = text[1..^1].Trim();
        return text;
    }

    private sealed class Reader
    {
        private const int MostNodes = 600, MostEdges = 1200;

        private readonly FlowNode _root;
        private readonly Stack<FlowNode> _open = new();
        private readonly Dictionary<string, FlowNode> _nodes = new(StringComparer.Ordinal);
        private readonly Dictionary<string, FlowNode> _groups = new(StringComparer.Ordinal);
        private readonly List<FlowEdge> _edges = [];
        private int _unnamed;

        public Reader(char direction)
        {
            _root = new FlowNode { IsGroup = true, Direction = direction };
            _open.Push(_root);
        }

        private FlowNode Current => _open.Peek();

        public FlowChart? Finish()
        {
            // A name that was linked before the subgraph of that name was there means the subgraph.
            foreach ((string id, FlowNode group) in _groups)
            {
                if (!_nodes.Remove(id, out FlowNode? node))
                    continue;
                node.Parent?.Children.Remove(node);
                foreach (FlowEdge edge in _edges)
                {
                    if (edge.From == node)
                        edge.From = group;
                    if (edge.To == node)
                        edge.To = group;
                }
            }

            var chart = new FlowChart(_root);
            Gather(_root, chart.Nodes);
            if (chart.Nodes.Count == 0 || chart.Nodes.Count > MostNodes || _edges.Count > MostEdges)
                return null;
            chart.Edges.AddRange(_edges);
            return chart;

            static void Gather(FlowNode group, List<FlowNode> all)
            {
                foreach (FlowNode child in group.Children)
                {
                    all.Add(child);
                    if (child.IsGroup)
                        Gather(child, all);
                }
            }
        }

        public void Line(string line)
        {
            line = line.Trim();
            if (line.Length == 0 || line.StartsWith("%%", StringComparison.Ordinal))
                return;

            // Several statements in a line are apart by ";", which a text in quotes or brackets may hold too.
            int depth = 0, start = 0;
            bool quoted = false;
            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];
                if (c == '"')
                    quoted = !quoted;
                else if (quoted)
                    continue;
                else if (c is '[' or '(' or '{')
                    depth++;
                else if (c is ']' or ')' or '}')
                    depth = Math.Max(0, depth - 1);
                else if (c == ';' && depth == 0)
                {
                    Statement(line[start..i].Trim());
                    start = i + 1;
                }
            }
            Statement(line[start..].Trim());
        }

        private static bool Keyword(string text, string word, out string rest)
        {
            rest = "";
            if (!text.StartsWith(word, StringComparison.Ordinal))
                return false;
            if (text.Length > word.Length && !char.IsWhiteSpace(text[word.Length]))
                return false;
            rest = text[word.Length..].Trim();
            return true;
        }

        private void Statement(string text)
        {
            if (text.Length == 0)
                return;
            if (text == "end")
            {
                if (_open.Count > 1)
                    _open.Pop();
                return;
            }
            if (Keyword(text, "subgraph", out string rest))
            {
                string id, title;
                Match match = GroupHeader().Match(rest);
                if (match.Success)
                    (id, title) = (match.Groups[1].Value, Clean(match.Groups[2].Value));
                else if (rest.Length == 0)
                    (id, title) = ("\0" + _unnamed++, "");
                else
                    (id, title) = (rest, Clean(rest));

                var group = new FlowNode { Id = id, Text = title, IsGroup = true, Parent = Current };
                Current.Children.Add(group);
                _groups.TryAdd(id, group);
                _open.Push(group);
                return;
            }
            if (Keyword(text, "direction", out rest))
            {
                if (rest.Length > 0)
                    Current.Direction = DirectionOf(rest);
                return;
            }
            foreach (string word in (string[])["classDef", "class", "style", "linkStyle", "click", "accTitle", "accDescr"])
            {
                // How things look, and what a click does: not for this view. A bare word is a node of that name.
                if (Keyword(text, word, out rest) && rest.Length > 0 && !LinkFollows(rest))
                    return;
            }
            Links(text);
        }

        private static bool LinkFollows(string text) => Link().Match(text, 0).Success;

        /// <summary>Nodes, and the links from each group of them to the next: A &amp; B --> C --> D.</summary>
        private void Links(string text)
        {
            int at = 0;
            List<FlowNode>? before = null;
            FlowEdge? link = null;
            while (true)
            {
                var group = new List<FlowNode>();
                while (true)
                {
                    FlowNode? node = ReadNode(text, ref at);
                    if (node is null)
                        break;
                    group.Add(node);
                    while (at < text.Length && char.IsWhiteSpace(text[at]))
                        at++;
                    if (at >= text.Length || text[at] != '&')
                        break;
                    at++;
                }
                if (group.Count == 0)
                    return;

                if (before is not null && link is not null)
                {
                    foreach (FlowNode from in before)
                    {
                        foreach (FlowNode to in group)
                        {
                            _edges.Add(new FlowEdge(from, to)
                            {
                                Text = link.Text, Line = link.Line, Start = link.Start, End = link.End, Length = link.Length,
                            });
                        }
                    }
                }
                link = ReadLink(text, ref at);
                if (link is null)
                    return;
                before = group;
            }
        }

        private static bool IsNameChar(string text, int at, int start)
        {
            char c = text[at];
            if (char.IsLetterOrDigit(c) || c == '_')
                return true;
            // A dash or a dot inside a name, and not where a link begins.
            return c is '-' or '.' && at > start && at + 1 < text.Length &&
                   (char.IsLetterOrDigit(text[at + 1]) || text[at + 1] == '_');
        }

        private FlowNode? ReadNode(string text, ref int at)
        {
            while (at < text.Length && char.IsWhiteSpace(text[at]))
                at++;
            int start = at;
            while (at < text.Length && IsNameChar(text, at, start))
                at++;
            if (at == start)
                return null;
            string id = text[start..at];

            string? label = null;
            FlowShape shape = FlowShape.Rect;
            if (at + 1 < text.Length && text[at] == '@' && text[at + 1] == '{')
            {
                int end = text.IndexOf('}', at);
                string options = end < 0 ? text[(at + 2)..] : text[(at + 2)..end];
                at = end < 0 ? text.Length : end + 1;
                Match match = LabelOption().Match(options);
                if (match.Success)
                    label = Clean(match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value);
            }
            else if (at < text.Length)
            {
                foreach ((string open, string[] close, FlowShape kind) in Shapes)
                {
                    if (string.CompareOrdinal(text, at, open, 0, open.Length) != 0)
                        continue;
                    int from = at + open.Length;
                    while (from < text.Length && text[from] == ' ')
                        from++;
                    int search = from;
                    if (from < text.Length && text[from] == '"')
                    {
                        // In quotes the text may hold what would end it otherwise.
                        int quote = text.IndexOf('"', from + 1);
                        search = quote < 0 ? text.Length : quote + 1;
                    }
                    int found = -1, length = 0;
                    foreach (string one in close)
                    {
                        int index = search <= text.Length ? text.IndexOf(one, search, StringComparison.Ordinal) : -1;
                        if (index >= 0 && (found < 0 || index < found))
                            (found, length) = (index, one.Length);
                    }
                    label = Clean(found < 0 ? text[from..] : text[from..found]);
                    at = found < 0 ? text.Length : found + length;
                    shape = kind;
                    break;
                }
            }

            // The class of the node: how it looks.
            if (at + 2 < text.Length && string.CompareOrdinal(text, at, ":::", 0, 3) == 0)
            {
                at += 3;
                while (at < text.Length && (char.IsLetterOrDigit(text[at]) || text[at] is '_' or '-'))
                    at++;
            }
            return Node(id, label, shape);
        }

        private FlowNode Node(string id, string? label, FlowShape shape)
        {
            if (_groups.TryGetValue(id, out FlowNode? group))
                return group;
            if (!_nodes.TryGetValue(id, out FlowNode? node))
            {
                node = new FlowNode { Id = id, Parent = Current };
                Current.Children.Add(node);
                _nodes[id] = node;
            }
            else if (node.Parent == _root && Current != _root)
            {
                // Named in a subgraph later on: it belongs there.
                _root.Children.Remove(node);
                node.Parent = Current;
                Current.Children.Add(node);
            }
            if (label is not null)
                (node.Text, node.Shape) = (label, shape);
            return node;
        }

        private static FlowEnd EndOf(Group group) => !group.Success ? FlowEnd.None : group.Value switch
        {
            "o" => FlowEnd.Circle,
            "x" => FlowEnd.Cross,
            _ => FlowEnd.Arrow,
        };

        private static FlowEdge? ReadLink(string text, ref int at)
        {
            Match match = Link().Match(text, at);
            if (!match.Success)
                return null;
            at = match.Index + match.Length;

            var link = new FlowEdge(null!, null!) { Start = EndOf(match.Groups["s"]), End = EndOf(match.Groups["e"]) };
            bool ended = match.Groups["e"].Success;
            Regex? closing = null;
            if (match.Groups["n"].Success)
            {
                int dashes = match.Groups["n"].Length;
                link.Length = dashes - (ended ? 1 : 2);
                if (dashes == 2 && !ended)
                    closing = NormalEnd();
            }
            else if (match.Groups["t"].Success)
            {
                link.Line = FlowLine.Thick;
                int dashes = match.Groups["t"].Length;
                link.Length = dashes - (ended ? 1 : 2);
                if (dashes == 2 && !ended)
                    closing = ThickEnd();
            }
            else if (match.Groups["d"].Success)
            {
                link.Line = FlowLine.Dotted;
                link.Length = match.Groups["d"].Length;
            }
            else if (match.Groups["o"].Success)
            {
                link.Line = FlowLine.Dotted;
                closing = DottedEnd();
            }
            else
            {
                link.Line = FlowLine.Invisible;
                link.End = FlowEnd.None;
                link.Length = match.Groups["i"].Length - 2;
            }

            if (closing is not null)
            {
                // The text is inside the link: A -- text --> B.
                Match end = closing.Match(text, at);
                if (!end.Success)
                    return null;
                link.Text = Clean(text[at..end.Index]);
                link.End = EndOf(end.Groups["e"]);
                link.Length = link.Line == FlowLine.Dotted
                    ? end.Groups["n"].Length
                    : end.Groups["n"].Length - (end.Groups["e"].Success ? 1 : 2);
                at = end.Index + end.Length;
            }
            link.Length = Math.Clamp(link.Length, 1, 5);

            int bar = at;
            while (bar < text.Length && char.IsWhiteSpace(text[bar]))
                bar++;
            if (bar < text.Length && text[bar] == '|')
            {
                int close = text.IndexOf('|', bar + 1);
                if (close > 0)
                {
                    link.Text = Clean(text[(bar + 1)..close]);
                    at = close + 1;
                }
            }
            return link;
        }
    }
}

/// <summary>
/// Finds the places of a flowchart. Each subgraph is laid out by itself, innermost first, and then stands
/// in the layout around it as one box: its nodes in ranks along the direction of the flow, each rank in
/// the order that crosses the fewest links, and each node near the ones it is linked with.
/// </summary>
internal static class FlowLayout
{
    private sealed class Cell
    {
        public FlowNode? Item;
        public FlowEdge? LabelOf;
        /// <summary>Across the flow and along it.</summary>
        public float Width, Height;
        public int Rank, Order;
        /// <summary>The middle, across the flow.</summary>
        public float X;
        public float Top, Band;
        /// <summary>Of a node with links back to itself: the room for their bows before the node, across the flow.</summary>
        public float Before;
        /// <summary>The size of the node itself along the flow, which the cell may be larger than.</summary>
        public float Own;
        public readonly List<Cell> Up = [], Down = [];
    }

    /// <summary>How far the bow of a link from a node back to itself goes from the node, before the scale.</summary>
    private const float LoopReach = 26;

    private sealed class Link(Cell from, Cell to, FlowEdge edge)
    {
        public Cell From = from, To = to;
        public readonly FlowEdge Edge = edge;
        public bool Reversed;
        public readonly List<Cell> Between = [];
    }

    /// <param name="scale">Pixels for a unit of the sizes that the layout sets itself. The texts are measured already.</param>
    public static void Run(FlowChart chart, float scale)
    {
        Size(chart, chart.Root, chart.Root.Direction, scale);
        Absolute(chart.Root, 0, 0);
        Route(chart, scale);
    }

    private static void Size(FlowChart chart, FlowNode group, char inherited, float s)
    {
        char direction = group.Direction != 0 ? group.Direction : inherited;
        float padX = 16 * s, padY = 11 * s;
        foreach (FlowNode child in group.Children)
        {
            if (child.IsGroup)
            {
                Size(chart, child, direction, s);
                continue;
            }
            float width = child.LabelWidth, height = child.LabelHeight;
            switch (child.Shape)
            {
                case FlowShape.Circle:
                    child.Width = child.Height = MathF.Sqrt(width * width + height * height) + 14 * s;
                    break;
                case FlowShape.Dot:
                    child.Width = child.Height = 14 * s;
                    break;
                case FlowShape.DotEnd:
                    child.Width = child.Height = 18 * s;
                    break;
                case FlowShape.Bar:
                    // Across the flow.
                    (child.Width, child.Height) = direction is 'R' or 'L' ? (8 * s, 70 * s) : (70 * s, 8 * s);
                    break;
                case FlowShape.Diamond when width <= 0:
                    // The choice of a state diagram, without a text.
                    child.Width = child.Height = 28 * s;
                    break;
                case FlowShape.Diamond:
                {
                    float half = height + padY;
                    child.Height = 2 * half;
                    child.Width = width / (1 - height / (2 * half)) + padX;
                    break;
                }
                case FlowShape.Stadium:
                    child.Height = height + 2 * padY;
                    child.Width = width + 2 * padX + child.Height * 0.3f;
                    break;
                case FlowShape.Hexagon:
                    child.Height = height + 2 * padY;
                    child.Width = width + 2 * padX + child.Height * 0.5f;
                    break;
                default:
                    child.Height = height + 2 * padY;
                    child.Width = Math.Max(width + 2 * padX, 36 * s);
                    break;
            }
        }
        Arrange(chart, group, direction, s);
    }

    /// <summary>The child of the group that the node is, or is in. Null if it is not in the group.</summary>
    private static FlowNode? ChildOf(FlowNode group, FlowNode node)
    {
        FlowNode? at = node;
        while (at is not null && at.Parent != group)
            at = at.Parent;
        return at;
    }

    private static void Arrange(FlowChart chart, FlowNode group, char direction, float s)
    {
        bool horizontal = direction is 'R' or 'L', flipped = direction is 'T' or 'L';
        bool isRoot = group.Parent is null;
        float pad = isRoot ? 6 * s : 18 * s;
        float top = isRoot ? pad : group.LabelHeight > 0 ? group.LabelHeight + 18 * s : pad;

        var cells = new Dictionary<FlowNode, Cell>();
        var items = new List<Cell>();
        foreach (FlowNode child in group.Children)
        {
            var cell = new Cell
            {
                Item = child,
                Width = horizontal ? child.Height : child.Width,
                Height = horizontal ? child.Width : child.Height,
            };
            cell.Own = cell.Height;
            cells[child] = cell;
            items.Add(cell);

            // The links of the node back to itself are bows across the flow, by turns on one side of the
            // node and on the other, each with its text beyond it. The node takes the room of them in the
            // layout, so that they do not lie on its neighbours or on the links that leave it.
            if (child.IsGroup)
                continue;
            float before = 0, after = 0;
            int loops = 0;
            foreach (FlowEdge edge in chart.Edges)
            {
                if (edge.From != child || edge.To != child)
                    continue;
                bool first = loops++ % 2 == 0;
                // The first one is above the node in a flow to the side, and at the right of it otherwise.
                edge.LoopVertical = horizontal;
                edge.LoopSide = first == horizontal ? -1 : 1;
                float room = LoopReach * s + (edge.LabelWidth <= 0 ? 4 * s : horizontal ? edge.LabelHeight + 8 * s : edge.LabelWidth + 12 * s);
                if (edge.LoopSide < 0)
                {
                    edge.LoopBase = before;
                    before += room;
                }
                else
                {
                    edge.LoopBase = after;
                    after += room;
                }
                if (horizontal)
                    cell.Height = Math.Max(cell.Height, edge.LabelWidth + 8 * s);
            }
            cell.Before = before;
            cell.Width += before + after;
        }

        // The links between what is directly in the group; one that goes deeper links the boxes it starts and ends in.
        var links = new List<Link>();
        bool labels = false;
        foreach (FlowEdge edge in chart.Edges)
        {
            if (edge.Owner is not null)
                continue;
            FlowNode? a = ChildOf(group, edge.From), b = ChildOf(group, edge.To);
            if (a is null || b is null || a == b)
                continue;
            edge.Owner = group;
            links.Add(new Link(cells[a], cells[b], edge));
            labels |= edge.LabelWidth > 0;
        }

        // A link that closes a circle is turned round for the layout.
        var outs = new Dictionary<Cell, List<Link>>();
        foreach (Cell cell in items)
            outs[cell] = [];
        foreach (Link link in links)
            outs[link.From].Add(link);
        var state = new Dictionary<Cell, int>();
        foreach (Cell cell in items)
        {
            if (!state.ContainsKey(cell))
                Visit(cell);
        }
        foreach (Link link in links)
        {
            if (link.Reversed)
                (link.From, link.To) = (link.To, link.From);
        }

        void Visit(Cell cell)
        {
            state[cell] = 1;
            foreach (Link link in outs[cell])
            {
                if (!state.TryGetValue(link.To, out int seen))
                    Visit(link.To);
                else if (seen == 1)
                    link.Reversed = true;
            }
            state[cell] = 2;
        }

        // Ranks: each node as far from the start as its longest way there.
        int Span(Link link) => link.Edge.Length * (labels ? 2 : 1);
        var incoming = new Dictionary<Cell, int>();
        foreach (Cell cell in items)
        {
            incoming[cell] = 0;
            outs[cell].Clear();
        }
        foreach (Link link in links)
        {
            outs[link.From].Add(link);
            incoming[link.To]++;
        }
        var queue = new Queue<Cell>();
        foreach (Cell cell in items)
        {
            if (incoming[cell] == 0)
                queue.Enqueue(cell);
        }
        var starts = new List<Cell>(queue);
        while (queue.Count > 0)
        {
            Cell cell = queue.Dequeue();
            foreach (Link link in outs[cell])
            {
                link.To.Rank = Math.Max(link.To.Rank, cell.Rank + Span(link));
                if (--incoming[link.To] == 0)
                    queue.Enqueue(link.To);
            }
        }
        // A node that nothing leads to stands right before what it leads to.
        foreach (Cell cell in starts)
        {
            int rank = int.MaxValue;
            foreach (Link link in outs[cell])
                rank = Math.Min(rank, link.To.Rank - Span(link));
            if (rank != int.MaxValue)
                cell.Rank = Math.Max(cell.Rank, rank);
        }

        int rankCount = 1;
        foreach (Cell cell in items)
            rankCount = Math.Max(rankCount, cell.Rank + 1);
        var ranks = new List<List<Cell>>();
        for (int i = 0; i < rankCount; i++)
            ranks.Add([]);
        foreach (Cell cell in items)
            ranks[cell.Rank].Add(cell);

        // A link over several ranks gets a place in each rank it passes, and its text one in the middle.
        foreach (Link link in links)
        {
            Cell before = link.From;
            int middle = (link.From.Rank + link.To.Rank) / 2;
            for (int rank = link.From.Rank + 1; rank < link.To.Rank; rank++)
            {
                var cell = new Cell { Rank = rank, Width = 1 };
                if (rank == middle && link.Edge.LabelWidth > 0)
                {
                    float width = link.Edge.LabelWidth + 10 * s, height = link.Edge.LabelHeight + 6 * s;
                    cell.LabelOf = link.Edge;
                    (cell.Width, cell.Height) = horizontal ? (height, width) : (width, height);
                }
                ranks[rank].Add(cell);
                link.Between.Add(cell);
                before.Down.Add(cell);
                cell.Up.Add(before);
                before = cell;
            }
            before.Down.Add(link.To);
            link.To.Up.Add(before);
        }

        Order(ranks);
        Place(ranks, 36 * s, 18 * s);

        float gap = (labels ? 26 : 52) * s, along = 0;
        for (int i = 0; i < ranks.Count; i++)
        {
            float band = 0;
            foreach (Cell cell in ranks[i])
                band = Math.Max(band, cell.Height);
            foreach (Cell cell in ranks[i])
                (cell.Top, cell.Band) = (along, band);
            along += band + (i < ranks.Count - 1 ? gap : 0);
        }
        float least = float.MaxValue, most = float.MinValue;
        foreach (List<Cell> rank in ranks)
        {
            foreach (Cell cell in rank)
            {
                least = Math.Min(least, cell.X - cell.Width / 2);
                most = Math.Max(most, cell.X + cell.Width / 2);
            }
        }
        if (least > most)
            (least, most) = (0, 0);
        float across = most - least;

        // From across and along the flow to the coordinates of the group.
        float contentWidth = horizontal ? along : across, contentHeight = horizontal ? across : along;
        float need = group.LabelWidth > 0 ? group.LabelWidth + 2 * pad : 0;
        float left = pad + Math.Max(0, (need - contentWidth - 2 * pad) / 2);
        group.Width = Math.Max(contentWidth + 2 * pad, need);
        group.Height = contentHeight + top + pad;

        PointF Map(float x, float y)
        {
            if (flipped)
                y = along - y;
            return horizontal ? new PointF(left + y, top + x) : new PointF(left + x, top + y);
        }

        foreach (Cell cell in items)
        {
            float x = cell.X - cell.Width / 2 - least + cell.Before, y = cell.Top + (cell.Band - cell.Height) / 2;
            if (flipped)
                y = along - y - cell.Height;
            y += (cell.Height - cell.Own) / 2;
            (cell.Item!.X, cell.Item.Y) = horizontal ? (left + y, top + x) : (left + x, top + y);
        }
        foreach (Link link in links)
        {
            var points = new List<PointF>();
            foreach (Cell cell in link.Between)
            {
                points.Add(Map(cell.X - least, cell.Top));
                points.Add(Map(cell.X - least, cell.Top + cell.Band));
                if (cell.LabelOf is not null)
                {
                    link.Edge.LabelCenter = Map(cell.X - least, cell.Top + cell.Band / 2);
                    link.Edge.LabelPlaced = true;
                }
            }
            if (link.Reversed)
                points.Reverse();
            link.Edge.Points = points;
        }
    }

    /// <summary>Puts each rank in the order by where its neighbours are, going down and up, and keeps the best.</summary>
    private static void Order(List<List<Cell>> ranks)
    {
        void Number()
        {
            foreach (List<Cell> rank in ranks)
            {
                for (int i = 0; i < rank.Count; i++)
                    rank[i].Order = i;
            }
        }

        int Crossings()
        {
            int count = 0;
            foreach (List<Cell> rank in ranks)
            {
                var ends = new List<(int From, int To)>();
                foreach (Cell cell in rank)
                {
                    foreach (Cell down in cell.Down)
                        ends.Add((cell.Order, down.Order));
                }
                if (ends.Count > 600)
                    return 0;
                for (int i = 0; i < ends.Count; i++)
                {
                    for (int j = i + 1; j < ends.Count; j++)
                    {
                        if ((ends[i].From - ends[j].From) * (ends[i].To - ends[j].To) < 0)
                            count++;
                    }
                }
            }
            return count;
        }

        Number();
        if (ranks.Count < 2)
            return;
        List<List<Cell>> best = ranks.ConvertAll(rank => new List<Cell>(rank));
        int fewest = Crossings();
        for (int round = 0; round < 12 && fewest > 0; round++)
        {
            bool down = round % 2 == 0;
            for (int step = 1; step < ranks.Count; step++)
            {
                int index = down ? step : ranks.Count - 1 - step;
                List<Cell> rank = ranks[index];
                var keys = new Dictionary<Cell, double>();
                foreach (Cell cell in rank)
                {
                    List<Cell> near = down ? cell.Up : cell.Down;
                    double sum = 0;
                    foreach (Cell one in near)
                        sum += one.Order;
                    keys[cell] = near.Count > 0 ? sum / near.Count : cell.Order;
                }
                List<Cell> sorted = [.. rank.OrderBy(cell => keys[cell])];
                rank.Clear();
                rank.AddRange(sorted);
                for (int i = 0; i < rank.Count; i++)
                    rank[i].Order = i;
            }
            int crossings = Crossings();
            if (crossings < fewest)
            {
                fewest = crossings;
                best = ranks.ConvertAll(rank => new List<Cell>(rank));
            }
        }
        for (int i = 0; i < ranks.Count; i++)
        {
            ranks[i].Clear();
            ranks[i].AddRange(best[i]);
        }
        Number();
    }

    /// <summary>Where each node is across the flow: near what it is linked with, and in its rank not over another.</summary>
    private static void Place(List<List<Cell>> ranks, float nodeGap, float linkGap)
    {
        float Gap(Cell a, Cell b) => a.Item is null || b.Item is null ? linkGap : nodeGap;
        static float Pull(Cell a, Cell b) => a.Item is null && b.Item is null ? 8 : a.Item is null || b.Item is null ? 2 : 1;

        float widest = 0;
        var widths = new float[ranks.Count];
        for (int r = 0; r < ranks.Count; r++)
        {
            List<Cell> rank = ranks[r];
            float x = 0;
            for (int i = 0; i < rank.Count; i++)
            {
                if (i > 0)
                    x += rank[i - 1].Width / 2 + Gap(rank[i - 1], rank[i]) + rank[i].Width / 2;
                rank[i].X = x;
            }
            widths[r] = x;
            widest = Math.Max(widest, x);
        }
        // To begin with, each rank in the middle.
        for (int r = 0; r < ranks.Count; r++)
        {
            foreach (Cell cell in ranks[r])
                cell.X += (widest - widths[r]) / 2;
        }

        for (int round = 0; round < 16; round++)
        {
            // First by the rank before, down and up in turns; then by both sides.
            int mode = round >= 8 ? 2 : round % 2;
            for (int step = 0; step < ranks.Count; step++)
            {
                List<Cell> rank = ranks[mode == 1 ? ranks.Count - 1 - step : step];
                if (rank.Count == 0)
                    continue;
                var wanted = new float[rank.Count];
                for (int i = 0; i < rank.Count; i++)
                {
                    Cell cell = rank[i];
                    // A link that passes several ranks pulls harder, so that it goes straight.
                    float sum = 0, count = 0;
                    if (mode != 1)
                    {
                        foreach (Cell one in cell.Up)
                        {
                            float weight = Pull(cell, one);
                            sum += one.X * weight;
                            count += weight;
                        }
                    }
                    if (mode != 0)
                    {
                        foreach (Cell one in cell.Down)
                        {
                            float weight = Pull(cell, one);
                            sum += one.X * weight;
                            count += weight;
                        }
                    }
                    wanted[i] = count > 0 ? sum / count : cell.X;
                }
                Settle(rank, wanted);
            }
        }

        // As near to what each one wants as the order and the room between them allow.
        void Settle(List<Cell> rank, float[] wanted)
        {
            int n = rank.Count;
            var offset = new float[n];
            for (int i = 1; i < n; i++)
                offset[i] = offset[i - 1] + rank[i - 1].Width / 2 + Gap(rank[i - 1], rank[i]) + rank[i].Width / 2;
            var sums = new double[n];
            var weights = new double[n];
            var counts = new int[n];
            int blocks = 0;
            for (int i = 0; i < n; i++)
            {
                double weight = rank[i].Item is null ? 3 : 1;
                sums[blocks] = (wanted[i] - offset[i]) * weight;
                weights[blocks] = weight;
                counts[blocks] = 1;
                blocks++;
                while (blocks > 1 && sums[blocks - 2] / weights[blocks - 2] > sums[blocks - 1] / weights[blocks - 1])
                {
                    sums[blocks - 2] += sums[blocks - 1];
                    weights[blocks - 2] += weights[blocks - 1];
                    counts[blocks - 2] += counts[blocks - 1];
                    blocks--;
                }
            }
            int at = 0;
            for (int b = 0; b < blocks; b++)
            {
                float mean = (float)(sums[b] / weights[b]);
                for (int i = 0; i < counts[b]; i++, at++)
                    rank[at].X = mean + offset[at];
            }
        }
    }

    private static void Absolute(FlowNode node, float x, float y)
    {
        node.X += x;
        node.Y += y;
        foreach (FlowNode child in node.Children)
            Absolute(child, node.X, node.Y);
    }

    /// <summary>The lines of the links, from the edge of one box to the edge of the other.</summary>
    private static void Route(FlowChart chart, float s)
    {
        float right = chart.Root.Width, bottom = chart.Root.Height;
        foreach (FlowEdge edge in chart.Edges)
        {
            FlowNode from = edge.From, to = edge.To;
            var points = new List<PointF>();
            if (from == to)
            {
                // Back to itself: a bow at a side of the node, with the text beyond it. A bow that is
                // farther out than another one on its side is wider too, and goes around it.
                int side = edge.LoopSide;
                float depth = edge.LoopBase + LoopReach * s;
                float wider = 1 + edge.LoopBase / (LoopReach * s) * 0.5f;
                if (edge.LoopVertical)
                {
                    float x = from.X + from.Width / 2, y = side < 0 ? from.Y : from.Y + from.Height;
                    float half = Math.Min(from.Width * 0.2f, 22 * s) * wider;
                    points.Add(new PointF(x - half, y));
                    points.Add(new PointF(x - half * 1.5f, y + side * depth));
                    points.Add(new PointF(x + half * 1.5f, y + side * depth));
                    points.Add(new PointF(x + half, y));
                    edge.LabelCenter = new PointF(x, y + side * (depth + 4 * s + edge.LabelHeight / 2));
                }
                else
                {
                    float x = side < 0 ? from.X : from.X + from.Width, y = from.Y + from.Height / 2;
                    float half = from.Height * 0.2f * wider;
                    points.Add(new PointF(x, y - half));
                    points.Add(new PointF(x + side * depth, y - half * 1.5f));
                    points.Add(new PointF(x + side * depth, y + half * 1.5f));
                    points.Add(new PointF(x, y + half));
                    edge.LabelCenter = new PointF(x + side * (depth + 6 * s + edge.LabelWidth / 2), y);
                }
            }
            else
            {
                PointF start = new(from.X + from.Width / 2, from.Y + from.Height / 2);
                PointF end = new(to.X + to.Width / 2, to.Y + to.Height / 2);
                var between = new List<PointF>();
                if (edge.Owner is { } owner)
                {
                    foreach (PointF point in edge.Points)
                        between.Add(new PointF(point.X + owner.X, point.Y + owner.Y));
                }
                else
                {
                    edge.LabelPlaced = false;
                }
                Add(Clip(from, start, between.Count > 0 ? between[0] : end));
                foreach (PointF point in between)
                    Add(point);
                Add(Clip(to, end, between.Count > 0 ? between[^1] : start));
                if (edge.LabelPlaced && edge.Owner is { } group)
                    edge.LabelCenter = new PointF(edge.LabelCenter.X + group.X, edge.LabelCenter.Y + group.Y);
                else
                    edge.LabelCenter = Middle(points);

                void Add(PointF point)
                {
                    if (points.Count == 0 || Math.Abs(points[^1].X - point.X) > 0.5f || Math.Abs(points[^1].Y - point.Y) > 0.5f)
                        points.Add(point);
                }
            }
            edge.Points = points;

            foreach (PointF point in points)
            {
                right = Math.Max(right, point.X + 8 * s);
                bottom = Math.Max(bottom, point.Y + 8 * s);
            }
            if (edge.LabelWidth > 0)
            {
                right = Math.Max(right, edge.LabelCenter.X + edge.LabelWidth / 2 + 6 * s);
                bottom = Math.Max(bottom, edge.LabelCenter.Y + edge.LabelHeight / 2 + 6 * s);
            }
        }
        chart.Width = right;
        chart.Height = bottom;
    }

    /// <summary>Where the way from the middle of the box to the point leaves the box.</summary>
    private static PointF Clip(FlowNode node, PointF center, PointF toward)
    {
        float dx = toward.X - center.X, dy = toward.Y - center.Y;
        float halfWidth = node.Width / 2, halfHeight = node.Height / 2;
        if ((Math.Abs(dx) < 0.01f && Math.Abs(dy) < 0.01f) || halfWidth <= 0 || halfHeight <= 0)
            return center;
        float ax = Math.Abs(dx) / halfWidth, ay = Math.Abs(dy) / halfHeight;
        float t = node.IsGroup ? 1 / Math.Max(ax, ay) : node.Shape switch
        {
            FlowShape.Diamond => 1 / (ax + ay),
            FlowShape.Circle or FlowShape.Dot or FlowShape.DotEnd => 1 / MathF.Sqrt(ax * ax + ay * ay),
            _ => 1 / Math.Max(ax, ay),
        };
        t = Math.Min(t, 1);
        return new PointF(center.X + dx * t, center.Y + dy * t);
    }

    /// <summary>The point half the way along the line.</summary>
    private static PointF Middle(List<PointF> points)
    {
        if (points.Count == 0)
            return default;
        float total = 0;
        for (int i = 1; i < points.Count; i++)
            total += Distance(points[i - 1], points[i]);
        float half = total / 2;
        for (int i = 1; i < points.Count; i++)
        {
            float length = Distance(points[i - 1], points[i]);
            if (half <= length && length > 0)
            {
                float part = half / length;
                return new PointF(points[i - 1].X + (points[i].X - points[i - 1].X) * part,
                    points[i - 1].Y + (points[i].Y - points[i - 1].Y) * part);
            }
            half -= length;
        }
        return points[^1];

        static float Distance(PointF a, PointF b) => MathF.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
    }
}
