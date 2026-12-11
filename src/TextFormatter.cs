using System.Text;
using System.Text.Json;
using System.Xml;

namespace uNote;

/// <summary>Rewrites XML and JSON text with one item per line, indented by depth. Line breaks are '\n'.</summary>
internal static class TextFormatter
{
    private const int IndentSize = 2;

    /// <summary>
    /// Lays the XML out like the preview shows it: each tag on a line of its own, indented by its depth,
    /// and an element that only holds text on one line. Text between tags is not touched.
    /// </summary>
    /// <exception cref="XmlException">The text is not well-formed XML.</exception>
    public static string FormatXml(string xml)
    {
        // XmlTextReader, because it can leave entity references (&name;) as they are written.
        using var reader = new XmlTextReader(new StringReader(xml))
        {
            DtdProcessing = DtdProcessing.Parse,
            XmlResolver = null,
            EntityHandling = EntityHandling.ExpandCharEntities,
            WhitespaceHandling = WhitespaceHandling.Significant,
        };
        reader.Read();

        var settings = new XmlWriterSettings
        {
            Indent = true,
            IndentChars = new string(' ', IndentSize),
            NewLineChars = "\n",
            NewLineHandling = NewLineHandling.None,
            // The declaration is written only if the text has one, and then as it is there.
            OmitXmlDeclaration = reader.NodeType != XmlNodeType.XmlDeclaration,
        };

        var output = new StringBuilder();
        using (XmlWriter writer = XmlWriter.Create(output, settings))
        {
            while (!reader.EOF)
                writer.WriteNode(reader, defattr: false);
        }
        return output.Append('\n').ToString();
    }

    /// <summary>
    /// Lays the JSON out with one member or element per line. Names, strings, numbers and comments are
    /// copied as they are written; only the space between them changes.
    /// </summary>
    /// <exception cref="JsonException">The text is not valid JSON.</exception>
    public static string FormatJson(string json)
    {
        byte[] input = Encoding.UTF8.GetBytes(json);
        var reader = new Utf8JsonReader(input, new JsonReaderOptions
        {
            CommentHandling = JsonCommentHandling.Allow,
            AllowTrailingCommas = true,
            MaxDepth = 1024,
        });

        var output = new StringBuilder(json.Length + json.Length / 2);
        // For each open object or array: where a comma goes if another item follows, or -1 if it has no item yet.
        var commaAt = new Stack<int>();
        bool afterName = false;         // the value belongs on the line of its name
        bool afterLineComment = false;  // whatever comes next has to start a new line
        bool any = false;

        void NewLine(int depth)
        {
            output.Append('\n').Append(' ', depth * IndentSize);
        }

        // Called before a name, a value or a comment is written.
        void Begin(bool comment)
        {
            if (!afterName || afterLineComment)
            {
                if (!comment && !afterName && commaAt.Count > 0 && commaAt.Peek() >= 0)
                    output.Insert(commaAt.Peek(), ',');
                if (any)
                    NewLine(commaAt.Count);
            }
            any = true;
            afterLineComment = false;
            if (!comment)
                afterName = false;
        }

        // Called after a value is complete.
        void End()
        {
            if (commaAt.Count > 0)
            {
                commaAt.Pop();
                commaAt.Push(output.Length);
            }
        }

        while (reader.Read())
        {
            string raw = Encoding.UTF8.GetString(reader.ValueSpan);
            switch (reader.TokenType)
            {
                case JsonTokenType.StartObject:
                case JsonTokenType.StartArray:
                    Begin(comment: false);
                    output.Append(reader.TokenType == JsonTokenType.StartObject ? '{' : '[');
                    commaAt.Push(-1);
                    break;

                case JsonTokenType.EndObject:
                case JsonTokenType.EndArray:
                    // An empty object or array stays on one line, unless a comment is inside.
                    char opener = reader.TokenType == JsonTokenType.EndObject ? '{' : '[';
                    bool empty = commaAt.Pop() < 0 && output[^1] == opener;
                    if (!empty)
                        NewLine(commaAt.Count);
                    output.Append(opener == '{' ? '}' : ']');
                    afterLineComment = false;
                    End();
                    break;

                case JsonTokenType.PropertyName:
                    Begin(comment: false);
                    output.Append('"').Append(raw).Append("\": ");
                    afterName = true;
                    break;

                case JsonTokenType.Comment:
                    Begin(comment: true);
                    bool line = input[(int)reader.TokenStartIndex + 1] == (byte)'/';
                    if (line)
                        output.Append("//").Append(raw.TrimEnd());
                    else
                        output.Append("/*").Append(raw).Append("*/");
                    if (afterName && !line)
                        output.Append(' ');
                    afterLineComment = line;
                    break;

                case JsonTokenType.String:
                    Begin(comment: false);
                    output.Append('"').Append(raw).Append('"');
                    End();
                    break;

                default:
                    // Numbers, true, false and null.
                    Begin(comment: false);
                    output.Append(raw);
                    End();
                    break;
            }
        }
        return output.Append('\n').ToString();
    }
}
