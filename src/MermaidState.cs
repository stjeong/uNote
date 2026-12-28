using System.Text.RegularExpressions;

namespace uNote;

/// <summary>
/// Reads the state diagram of a Mermaid diagram (stateDiagram-v2, stateDiagram) into what a flowchart is
/// made of, so that it is laid out and drawn as one: a state is a node, a state with states inside it a
/// subgraph, a transition a link, and a note a node that a dotted line ties to its state.
/// </summary>
internal static partial class Mermaid
{
    [GeneratedRegex(@"^stateDiagram(?:-v2)?\s*;?$")]
    private static partial Regex StateHeader();

    [GeneratedRegex(@"^state\s+(?:""(?<t>[^""]*)""\s+as\s+)?(?<id>[^\s{<:\[]+)\s*(?:<<(?<k>\w+)>>|\[\[(?<k>\w+)\]\])?\s*(?<o>\{)?$")]
    private static partial Regex StateDeclared();

    [GeneratedRegex(@"^(?<a>\[\*\]|[^\s:]+?)(?::::[\w-]+)?\s*-->\s*(?<b>\[\*\]|[^\s:]+)(?::::[\w-]+)?\s*(?::\s*(?<t>.*))?$")]
    private static partial Regex StateTransition();

    [GeneratedRegex(@"^(?<id>[^\s:]+)(?::::[\w-]+)?\s*(?::\s*(?<t>.*))?$")]
    private static partial Regex StateDescribed();

    [GeneratedRegex(@"^note\s+(?:right|left)\s+of\s+(?<id>[^\s:]+)\s*(?::\s*(?<t>.*))?$", RegexOptions.IgnoreCase)]
    private static partial Regex StateNote();

    [GeneratedRegex(@"^end\s+note$", RegexOptions.IgnoreCase)]
    private static partial Regex StateNoteEnd();

    [GeneratedRegex(@"^direction\s+(TB|TD|BT|LR|RL)$", RegexOptions.IgnoreCase)]
    private static partial Regex StateDirection();

    [GeneratedRegex(@"^(?:classDef|class|style|hide|scale|click|accTitle|accDescr|title)\b")]
    private static partial Regex StatePassedOver();

    /// <summary>The state diagram that the text describes, as a flowchart. Null if it is another kind of diagram, or none.</summary>
    public static FlowChart? ParseState(string source)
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
        while (at < lines.Length && (lines[at].Trim().Length == 0 || lines[at].TrimStart().StartsWith("%%", StringComparison.Ordinal)))
            at++;
        if (at >= lines.Length || !StateHeader().IsMatch(lines[at].Trim()))
            return null;

        var reader = new StateReader();
        for (at++; at < lines.Length; at++)
            reader.Line(lines[at]);
        return reader.Finish();
    }

    private sealed class StateReader
    {
        private const int MostNodes = 600, MostEdges = 1200;

        private readonly FlowNode _root = new() { IsGroup = true, Direction = 'B' };
        private readonly Stack<FlowNode> _open = new();
        private readonly Dictionary<string, FlowNode> _states = new(StringComparer.Ordinal);
        /// <summary>The states that have a text of their own, which further descriptions are added to.</summary>
        private readonly HashSet<FlowNode> _described = [];
        /// <summary>The start and the end of each state that has states inside it, and of the diagram.</summary>
        private readonly Dictionary<(FlowNode Scope, bool End), FlowNode> _marks = [];
        private readonly List<FlowEdge> _edges = [];
        private int _unnamed;
        /// <summary>The note that is being read, over several lines, and its lines so far.</summary>
        private FlowNode? _note;
        private readonly List<string> _noteLines = [];

        public StateReader() => _open.Push(_root);

        private FlowNode Current => _open.Peek();

        public FlowChart? Finish()
        {
            EndNote();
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
                    // Braces with nothing between them: a state like any other.
                    if (child.IsGroup && child.Children.Count == 0)
                        child.IsGroup = false;
                    all.Add(child);
                    if (child.IsGroup)
                        Gather(child, all);
                }
            }
        }

        public void Line(string line)
        {
            line = line.Trim();
            if (_note is not null)
            {
                if (StateNoteEnd().IsMatch(line))
                    EndNote();
                else
                    _noteLines.Add(line);
                return;
            }
            if (line.Length == 0 || line.StartsWith("%%", StringComparison.Ordinal))
                return;
            if (line.EndsWith(';'))
                line = line[..^1].TrimEnd();

            if (line == "}")
            {
                if (_open.Count > 1)
                    _open.Pop();
                return;
            }
            // "--" parts a state into regions that run side by side: they are drawn as one here.
            if (line == "--" || StatePassedOver().IsMatch(line))
                return;

            if (StateDirection().Match(line) is { Success: true } direction)
            {
                Current.Direction = DirectionOf(direction.Groups[1].Value);
                return;
            }

            if (StateNote().Match(line) is { Success: true } note)
            {
                FlowNode about = State(note.Groups["id"].Value);
                var box = new FlowNode { Id = "\0note" + _unnamed++, Shape = FlowShape.Note, Parent = about.Parent };
                about.Parent!.Children.Add(box);
                _edges.Add(new FlowEdge(about, box) { Line = FlowLine.Dotted, End = FlowEnd.None });
                if (note.Groups["t"].Success)
                    box.Text = note.Groups["t"].Value.Trim();
                else
                    _note = box;
                return;
            }

            if (StateDeclared().Match(line) is { Success: true } declared)
            {
                FlowNode state = State(declared.Groups["id"].Value);
                if (declared.Groups["t"].Success)
                {
                    state.Text = declared.Groups["t"].Value.Trim();
                    _described.Add(state);
                }
                switch (declared.Groups["k"].Value.ToLowerInvariant())
                {
                    case "choice":
                        (state.Shape, state.Text) = (FlowShape.Diamond, " ");
                        break;
                    case "fork" or "join":
                        (state.Shape, state.Text) = (FlowShape.Bar, " ");
                        break;
                }
                if (declared.Groups["o"].Success)
                {
                    state.IsGroup = true;
                    _open.Push(state);
                }
                return;
            }

            if (StateTransition().Match(line) is { Success: true } transition)
            {
                FlowNode from = End(transition.Groups["a"].Value, end: false);
                FlowNode to = End(transition.Groups["b"].Value, end: true);
                _edges.Add(new FlowEdge(from, to) { Text = transition.Groups["t"].Success ? transition.Groups["t"].Value.Trim() : "" });
                return;
            }

            if (StateDescribed().Match(line) is { Success: true } described && described.Groups["id"].Value != "[*]")
            {
                FlowNode state = State(described.Groups["id"].Value);
                string text = described.Groups["t"].Success ? described.Groups["t"].Value.Trim() : "";
                if (text.Length == 0)
                    return;
                // The first description stands in place of the name; the next ones are lines below it.
                state.Text = _described.Add(state) ? text : state.Text + "\n" + text;
            }
        }

        private void EndNote()
        {
            if (_note is null)
                return;
            _note.Text = string.Join("\n", _noteLines);
            if (_note.Text.Trim().Length == 0)
                _note.Text = " ";
            _note = null;
            _noteLines.Clear();
        }

        /// <summary>The state of the name. One that is named for the first time belongs to the state that is open.</summary>
        private FlowNode State(string id)
        {
            if (!_states.TryGetValue(id, out FlowNode? state))
            {
                state = new FlowNode { Id = id, Text = id, Shape = FlowShape.Round, Parent = Current };
                Current.Children.Add(state);
                _states[id] = state;
            }
            return state;
        }

        /// <summary>An end of a transition: a state, or for "[*]" the start or the end of the state that is open.</summary>
        private FlowNode End(string id, bool end)
        {
            if (id != "[*]")
                return State(id);
            if (!_marks.TryGetValue((Current, end), out FlowNode? mark))
            {
                mark = new FlowNode
                {
                    Id = "\0mark" + _unnamed++, Text = " ", Shape = end ? FlowShape.DotEnd : FlowShape.Dot, Parent = Current,
                };
                Current.Children.Add(mark);
                _marks[(Current, end)] = mark;
            }
            return mark;
        }
    }
}
