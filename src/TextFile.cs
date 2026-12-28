using System.Globalization;
using System.Text;

namespace uNote;

/// <summary>Text of a file with line breaks normalized to '\n', plus what is needed to save it back unchanged.</summary>
internal sealed record LoadedText(string Text, Encoding Encoding, string NewLine);

internal static class TextFile
{
    public static Encoding DefaultEncoding { get; } = new UTF8Encoding(false);

    private static Encoding AnsiEncoding =>
        Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.ANSICodePage);

    /// <summary>Reads a file as text. Returns null if the file does not look like a text file.</summary>
    public static LoadedText? Load(string path)
    {
        // Most binary files show in their first bytes, so they are not read in full.
        if (StartsLikeBinary(path))
            return null;

        byte[] bytes = File.ReadAllBytes(path);
        Encoding encoding;
        int skip = 0;

        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            encoding = new UTF8Encoding(true);
            skip = 3;
        }
        else if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
        {
            encoding = new UnicodeEncoding(false, true);
            skip = 2;
        }
        else if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
        {
            encoding = new UnicodeEncoding(true, true);
            skip = 2;
        }
        else
        {
            // Without a BOM, a NUL byte means binary data.
            if (Array.IndexOf(bytes, (byte)0) >= 0)
                return null;

            try
            {
                new UTF8Encoding(false, true).GetCharCount(bytes);
                encoding = DefaultEncoding;
            }
            catch (DecoderFallbackException)
            {
                encoding = AnsiEncoding;
            }
        }

        string text = encoding.GetString(bytes, skip, bytes.Length - skip);
        string newLine = text.Contains("\r\n") || !text.Contains('\n') ? "\r\n" : "\n";
        text = text.Replace("\r\n", "\n").Replace('\r', '\n');
        return new LoadedText(text, encoding, newLine);
    }

    private static bool StartsLikeBinary(string path)
    {
        var head = new byte[64 * 1024];
        int count;
        using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            count = stream.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);

        // UTF-16 text is full of NUL bytes, but starts with a byte order mark.
        bool utf16 = count >= 2 && ((head[0] == 0xFF && head[1] == 0xFE) || (head[0] == 0xFE && head[1] == 0xFF));
        return !utf16 && head.AsSpan(0, count).Contains((byte)0);
    }

    /// <summary>
    /// Writes the text. If the encoding cannot represent it, UTF-8 is used instead.
    /// Returns the encoding that was actually written.
    /// </summary>
    public static Encoding Save(string path, string text, Encoding encoding, string newLine)
    {
        text = text.Replace("\r\n", "\n").Replace('\r', '\n');
        if (newLine != "\n")
            text = text.Replace("\n", newLine);

        byte[] body = encoding.GetBytes(text);
        if (encoding.GetString(body) != text)
        {
            encoding = DefaultEncoding;
            body = encoding.GetBytes(text);
        }

        byte[] preamble = encoding.GetPreamble();
        // Not FileMode.Create: replacing a file that has the hidden or system attribute that way is refused
        // with "access denied". The file is opened as it is and emptied instead, which keeps its attributes.
        using var stream = new FileStream(path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read);
        stream.SetLength(0);
        stream.Write(preamble);
        stream.Write(body);
        return encoding;
    }

    public static string DisplayName(Encoding encoding) => encoding switch
    {
        UTF8Encoding => encoding.GetPreamble().Length > 0 ? "UTF-8 (with signature)" : "UTF-8",
        UnicodeEncoding => encoding.CodePage == 1201 ? "UTF-16 (BE)" : "UTF-16 (LE)",
        _ => "ANSI",
    };

    /// <summary>
    /// The encodings that a document can be saved with, by the names of <see cref="DisplayName"/>.
    /// UTF-16 is written with its byte order mark, without which it would not be read as text again.
    /// </summary>
    public static IReadOnlyList<Encoding> Choices =>
    [
        AnsiEncoding, DefaultEncoding, new UTF8Encoding(true), new UnicodeEncoding(false, true), new UnicodeEncoding(true, true),
    ];

    /// <summary>Whether the encoding has every character of the text, so that it is read back the same.</summary>
    public static bool CanWrite(string text, Encoding encoding) => encoding.GetString(encoding.GetBytes(text)) == text;
}
