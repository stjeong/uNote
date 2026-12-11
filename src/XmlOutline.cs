using System.Net;
using System.Text;
using System.Xml;

namespace uNote;

/// <summary>Turns XML text into HTML that shows each tag indented by its depth.</summary>
internal static class XmlOutline
{
    /// <summary>
    /// Returns the HTML for the preview. If the text is not well-formed, the part before the error is
    /// still shown, under a message that says where the error is.
    /// </summary>
    public static string ToHtml(string xml)
    {
        var html = new StringBuilder();
        int depth = 0;
        string? error = null;

        var settings = new XmlReaderSettings
        {
            // A DTD inside the file is read (for its entities), but nothing is fetched from outside.
            DtdProcessing = DtdProcessing.Parse,
            XmlResolver = null,
            MaxCharactersFromEntities = 1_000_000,
            IgnoreWhitespace = true,
        };

        try
        {
            using var reader = XmlReader.Create(new StringReader(xml), settings);
            var position = (IXmlLineInfo)reader;
            // The line in the text each tag comes from, counted from 0, for scrolling the preview with the editor.
            string Line() => $" data-line=\"{Math.Max(0, position.LineNumber - 1)}\"";
            while (reader.Read())
            {
                switch (reader.NodeType)
                {
                    case XmlNodeType.Element:
                        bool empty = reader.IsEmptyElement;
                        html.Append("<div class=\"x-e\"").Append(Line()).Append("><span class=\"x-p\">&lt;</span><span class=\"x-n\">")
                            .Append(Encode(reader.Name)).Append("</span>");
                        while (reader.MoveToNextAttribute())
                        {
                            html.Append(" <span class=\"x-a\">").Append(Encode(reader.Name))
                                .Append("</span><span class=\"x-p\">=</span><span class=\"x-v\">\"")
                                .Append(Encode(reader.Value)).Append("\"</span>");
                        }
                        reader.MoveToElement();
                        if (empty)
                        {
                            html.Append("<span class=\"x-p\"> /&gt;</span></div>");
                        }
                        else
                        {
                            html.Append("<span class=\"x-p\">&gt;</span>");
                            depth++;
                        }
                        break;

                    case XmlNodeType.EndElement:
                        html.Append("<span class=\"x-p\"").Append(Line()).Append(">&lt;/</span><span class=\"x-n\">").Append(Encode(reader.Name))
                            .Append("</span><span class=\"x-p\">&gt;</span></div>");
                        depth--;
                        break;

                    case XmlNodeType.Text:
                    case XmlNodeType.SignificantWhitespace:
                        html.Append("<span class=\"x-t\">").Append(Encode(reader.Value)).Append("</span>");
                        break;

                    case XmlNodeType.CDATA:
                        html.Append("<span class=\"x-d\">&lt;![CDATA[").Append(Encode(reader.Value)).Append("]]&gt;</span>");
                        break;

                    case XmlNodeType.Comment:
                        html.Append("<div class=\"x-c\"").Append(Line()).Append(">&lt;!--").Append(Encode(reader.Value)).Append("--&gt;</div>");
                        break;

                    case XmlNodeType.XmlDeclaration:
                    case XmlNodeType.ProcessingInstruction:
                        html.Append("<div class=\"x-i\"").Append(Line()).Append(">&lt;?").Append(Encode(reader.Name)).Append(' ')
                            .Append(Encode(reader.Value)).Append("?&gt;</div>");
                        break;

                    case XmlNodeType.DocumentType:
                        html.Append("<div class=\"x-i\">&lt;!DOCTYPE ").Append(Encode(reader.Name)).Append("&gt;</div>");
                        break;
                }
            }
        }
        catch (XmlException ex)
        {
            error = ex.Message;
        }

        // Close what the error left open, so that the message is not drawn inside a tag.
        for (; depth > 0; depth--)
            html.Append("</div>");

        string message = error is null ? "" : $"<div class=\"x-err\">XML 오류: {Encode(error)}</div>";
        return $"{message}<div class=\"xml\">{html}</div>";
    }

    private static string Encode(string text) => WebUtility.HtmlEncode(text);
}
