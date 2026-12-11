using System.Net;
using System.Text;
using System.Text.Json;

namespace uNote;

/// <summary>Turns JSON text into HTML that shows each member and element on a line, indented by its depth.</summary>
internal static class JsonOutline
{
    /// <summary>
    /// Returns the HTML for the preview. If the text is not valid JSON, the part before the error is
    /// still shown, under a message that says where the error is.
    /// </summary>
    public static string ToHtml(string json)
    {
        byte[] input = Encoding.UTF8.GetBytes(json);
        var html = new StringBuilder();
        // For each open object or array: where a comma goes if another item follows, or -1 if it has no item yet.
        var commaAt = new Stack<int>();
        bool afterName = false;
        string? error = null;

        // The line in the text a token starts on, counted from 0, for scrolling the preview with the editor.
        int line = 0, counted = 0;
        int LineOf(long index)
        {
            for (; counted < index; counted++)
            {
                if (input[counted] == (byte)'\n')
                    line++;
            }
            return line;
        }

        // Opens the line of a member, an element or a comment, unless it is the value after a name.
        void Begin(long index, bool comment)
        {
            if (afterName)
                return;
            if (!comment && commaAt.Count > 0 && commaAt.Peek() >= 0)
                html.Insert(commaAt.Peek(), "<span class=\"x-p\">,</span>");
            html.Append("<div class=\"").Append(comment ? "x-c" : "x-e").Append("\" data-line=\"").Append(LineOf(index)).Append("\">");
        }

        // Closes the line of a value that is complete.
        void End()
        {
            afterName = false;
            if (commaAt.Count > 0)
            {
                commaAt.Pop();
                commaAt.Push(html.Length);
            }
            html.Append("</div>");
        }

        try
        {
            var reader = new Utf8JsonReader(input, new JsonReaderOptions
            {
                CommentHandling = JsonCommentHandling.Allow,
                AllowTrailingCommas = true,
                MaxDepth = 1024,
            });

            while (reader.Read())
            {
                string raw = WebUtility.HtmlEncode(Encoding.UTF8.GetString(reader.ValueSpan));
                switch (reader.TokenType)
                {
                    case JsonTokenType.StartObject:
                    case JsonTokenType.StartArray:
                        Begin(reader.TokenStartIndex, comment: false);
                        html.Append("<span class=\"x-p\">").Append(reader.TokenType == JsonTokenType.StartObject ? '{' : '[').Append("</span>");
                        afterName = false;
                        commaAt.Push(-1);
                        break;

                    case JsonTokenType.EndObject:
                    case JsonTokenType.EndArray:
                        commaAt.Pop();
                        html.Append("<span class=\"x-p\" data-line=\"").Append(LineOf(reader.TokenStartIndex)).Append("\">")
                            .Append(reader.TokenType == JsonTokenType.EndObject ? '}' : ']').Append("</span>");
                        End();
                        break;

                    case JsonTokenType.PropertyName:
                        Begin(reader.TokenStartIndex, comment: false);
                        html.Append("<span class=\"j-k\">\"").Append(raw).Append("\"</span><span class=\"x-p\">: </span>");
                        afterName = true;
                        break;

                    case JsonTokenType.Comment:
                        bool lineComment = input[(int)reader.TokenStartIndex + 1] == (byte)'/';
                        string text = lineComment ? "//" + raw.TrimEnd() : "/*" + raw + "*/";
                        if (afterName)
                            html.Append("<span class=\"j-c\">").Append(text).Append(" </span>");
                        else
                        {
                            Begin(reader.TokenStartIndex, comment: true);
                            html.Append(text).Append("</div>");
                        }
                        break;

                    case JsonTokenType.String:
                        Begin(reader.TokenStartIndex, comment: false);
                        html.Append("<span class=\"j-s\">\"").Append(raw).Append("\"</span>");
                        End();
                        break;

                    case JsonTokenType.Number:
                        Begin(reader.TokenStartIndex, comment: false);
                        html.Append("<span class=\"j-n\">").Append(raw).Append("</span>");
                        End();
                        break;

                    default:
                        // true, false and null.
                        Begin(reader.TokenStartIndex, comment: false);
                        html.Append("<span class=\"j-b\">").Append(raw).Append("</span>");
                        End();
                        break;
                }
            }
        }
        catch (JsonException ex)
        {
            error = ex.Message;
        }

        // Close what the error left open, so that the message is not drawn inside an item.
        if (afterName)
            html.Append("</div>");
        for (int depth = commaAt.Count; depth > 0; depth--)
            html.Append("</div>");

        string message = error is null ? "" : $"<div class=\"x-err\">JSON 오류: {WebUtility.HtmlEncode(error)}</div>";
        return $"{message}<div class=\"xml\">{html}</div>";
    }
}
