using System.Text.RegularExpressions;

namespace uNote;

/// <summary>One who takes part in a sequence diagram: a box, or a figure for an actor.</summary>
internal sealed class SequenceActor
{
    public string Id = "";
    public string Text = "";
    public bool IsPerson;
    public int Index;
}

internal enum SequenceKind
{
    /// <summary>A message from one to another, or to itself.</summary>
    Message,
    /// <summary>A note beside one (Side -1 left, 1 right) or over one or two (Side 0).</summary>
    Note,
    /// <summary>The start of a frame (loop, alt, opt, par, critical, break, rect): Text is what it is, Label what stands next to it.</summary>
    Open,
    /// <summary>A line through the frame with a text of its own (else, and, option).</summary>
    Divide,
    /// <summary>The end of the frame.</summary>
    Close,
    Activate,
    Deactivate,
}

/// <summary>One line of a sequence diagram, in the order they are drawn from the top.</summary>
internal sealed class SequenceStep
{
    public SequenceKind Kind;
    public SequenceActor? From, To;
    public string Text = "";
    public string Label = "";
    public bool Dotted;
    public FlowEnd Start, End;
    /// <summary>The message starts an activation of the one it goes to, or ends that of the one it comes from.</summary>
    public bool Activates, Deactivates;
    public int Side;
}

internal sealed class SequenceDiagram
{
    public readonly List<SequenceActor> Actors = [];
    public readonly List<SequenceStep> Steps = [];
}

internal static partial class Mermaid
{
    private const int MostSteps = 2000, MostActors = 100;

    // The longer arrows first, so that "-->>" is not read as "-->" with something after it.
    [GeneratedRegex(@"^(?<from>.+?)\s*(?<arrow><<-->>|<<->>|-->>|->>|--x|-x|--\)|-\)|-->|->)\s*(?<mark>[+-])?\s*(?<to>[^:]+?)\s*(?::(?<text>.*))?$")]
    private static partial Regex SequenceMessage();

    [GeneratedRegex(@"^(?:create\s+)?(?<kind>participant|actor)\s+(?<id>.+?)(?:\s+as\s+(?<text>.+))?$", RegexOptions.IgnoreCase)]
    private static partial Regex SequenceActorLine();

    [GeneratedRegex(@"^note\s+(?<side>right\s+of|left\s+of|over)\s+(?<who>[^:]+?)\s*:(?<text>.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex SequenceNote();

    [GeneratedRegex(@"^(?<word>loop|alt|opt|par|critical|break|rect|else|and|option|box|activate|deactivate|destroy|autonumber|end)(?![\w-])\s*(?<rest>.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex SequenceWord();

    /// <summary>The sequence diagram that the text describes. Null if it is another kind of diagram, or none.</summary>
    public static SequenceDiagram? ParseSequence(string source)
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
        if (at >= lines.Length)
            return null;
        string head = lines[at++].Trim().TrimEnd(';').TrimEnd();
        if (!head.Equals("sequenceDiagram", StringComparison.OrdinalIgnoreCase))
            return null;

        var diagram = new SequenceDiagram();
        var byId = new Dictionary<string, SequenceActor>(StringComparer.Ordinal);
        // What is open: true for a frame that is drawn, false for a box around participants, which is not.
        var open = new Stack<bool>();
        bool numbered = false;
        int number = 1;

        SequenceActor? Actor(string id, string? text = null, bool? person = null)
        {
            id = id.Trim();
            if (id.Length == 0)
                return null;
            if (!byId.TryGetValue(id, out SequenceActor? actor))
            {
                if (diagram.Actors.Count >= MostActors)
                    return null;
                actor = new SequenceActor { Id = id, Text = id, Index = diagram.Actors.Count };
                byId[id] = actor;
                diagram.Actors.Add(actor);
            }
            if (text is not null)
                actor.Text = Clean(text);
            if (person is { } isPerson)
                actor.IsPerson = isPerson;
            return actor;
        }

        for (; at < lines.Length && diagram.Steps.Count < MostSteps; at++)
        {
            string line = lines[at].Trim();
            if (line.EndsWith(';'))
                line = line[..^1].TrimEnd();
            if (line.Length == 0 || line.StartsWith("%%", StringComparison.Ordinal))
                continue;

            if (SequenceActorLine().Match(line) is { Success: true } declared)
            {
                Actor(declared.Groups["id"].Value, declared.Groups["text"].Success ? declared.Groups["text"].Value : null,
                    declared.Groups["kind"].Value.Equals("actor", StringComparison.OrdinalIgnoreCase));
                continue;
            }

            if (SequenceNote().Match(line) is { Success: true } note)
            {
                string side = note.Groups["side"].Value.ToLowerInvariant();
                string[] who = note.Groups["who"].Value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
                if (who.Length == 0 || Actor(who[0]) is not { } first)
                    continue;
                SequenceActor second = who.Length > 1 && side == "over" ? Actor(who[1]) ?? first : first;
                if (second.Index < first.Index)
                    (first, second) = (second, first);
                diagram.Steps.Add(new SequenceStep
                {
                    Kind = SequenceKind.Note, From = first, To = second, Text = note.Groups["text"].Value.Trim(),
                    Side = side.StartsWith('r') ? 1 : side.StartsWith('l') ? -1 : 0,
                });
                continue;
            }

            // Not a line that starts with one of the words: "loop every minute -> twice" is a frame.
            if (SequenceMessage().Match(line) is { Success: true } message && !SequenceWord().IsMatch(line))
            {
                if (Actor(message.Groups["from"].Value) is not { } from || Actor(message.Groups["to"].Value) is not { } to)
                    continue;
                string arrow = message.Groups["arrow"].Value;
                string text = message.Groups["text"].Value.Trim();
                if (numbered)
                    text = text.Length > 0 ? $"{number++}. {text}" : $"{number++}.";
                FlowEnd end = arrow.EndsWith('x') ? FlowEnd.Cross : arrow.EndsWith(">>") || arrow.EndsWith(')') ? FlowEnd.Arrow : FlowEnd.None;
                diagram.Steps.Add(new SequenceStep
                {
                    Kind = SequenceKind.Message, From = from, To = to, Text = text,
                    Dotted = arrow.Contains("--", StringComparison.Ordinal),
                    Start = arrow.StartsWith("<<", StringComparison.Ordinal) ? FlowEnd.Arrow : FlowEnd.None, End = end,
                    Activates = message.Groups["mark"].Value == "+", Deactivates = message.Groups["mark"].Value == "-",
                });
                continue;
            }

            if (SequenceWord().Match(line) is not { Success: true } word)
                continue; // title, links and what else is not drawn

            string rest = word.Groups["rest"].Value.Trim();
            switch (word.Groups["word"].Value.ToLowerInvariant())
            {
                case "autonumber":
                    numbered = !rest.Equals("off", StringComparison.OrdinalIgnoreCase);
                    break;
                case "activate" or "deactivate":
                    if (Actor(rest) is { } who)
                    {
                        bool on = char.ToLowerInvariant(line[0]) == 'a';
                        diagram.Steps.Add(new SequenceStep { Kind = on ? SequenceKind.Activate : SequenceKind.Deactivate, From = who });
                    }
                    break;
                case "destroy":
                    break;
                case "box":
                    open.Push(false);
                    break;
                case "end":
                    if (open.Count > 0 && open.Pop())
                        diagram.Steps.Add(new SequenceStep { Kind = SequenceKind.Close });
                    break;
                case "else" or "and" or "option":
                    if (open.Count > 0 && open.Peek())
                        diagram.Steps.Add(new SequenceStep { Kind = SequenceKind.Divide, Label = rest });
                    break;
                case var kind:
                    open.Push(true);
                    // What follows "rect" is a color, not a text.
                    diagram.Steps.Add(new SequenceStep { Kind = SequenceKind.Open, Text = kind, Label = kind == "rect" ? "" : rest });
                    break;
            }
        }

        // Frames that were not ended are ended here.
        while (open.Count > 0)
        {
            if (open.Pop())
                diagram.Steps.Add(new SequenceStep { Kind = SequenceKind.Close });
        }
        return diagram.Actors.Count == 0 ? null : diagram;
    }
}
