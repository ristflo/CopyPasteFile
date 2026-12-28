// The conversions for plain text.

using System;
using System.IO;
using System.Text;

class TextFileToText : FileToClipboard
{
    const long MaxSize = 20L << 20;

    static readonly string[] Extensions =
    {
        ".txt", ".md", ".log", ".csv", ".tsv", ".json", ".xml", ".yaml", ".yml", ".ini", ".cfg", ".toml", ".svg", ".html", ".htm",
        ".css", ".js", ".ts", ".py", ".cs", ".xaml", ".cpp", ".c", ".h", ".java", ".sql", ".ps1", ".bat", ".sh", ".tex", ".mod",
        ".hpp", ".ino", ".patch", ".diff", ".rs", ".go", ".kt", ".kts", ".swift", ".rb", ".php", ".lua", ".r", ".m", ".vb",
        ".fs", ".psm1", ".cmd", ".bib", ".sty", ".scad", ".gcode", ".nc", ".kicad_mod", ".kicad_pcb",
        ".text", ".rst", ".adoc", ".srt", ".vtt", ".ics", ".vcf", ".jsonl", ".geojson", ".gpx", ".kml", ".xsd", ".xsl", ".xslt",
        ".jsx", ".tsx", ".mjs", ".vue", ".scss", ".less", ".ipynb", ".cc", ".cxx", ".hh", ".hxx", ".pl", ".jl", ".dart", ".scala",
        ".gradle", ".hs", ".f90", ".pas", ".asm", ".vbs", ".ahk", ".bash", ".zsh", ".conf", ".config", ".properties", ".env",
        ".reg", ".inf", ".csproj", ".sln", ".props", ".targets", ".resx", ".gitignore", ".gitattributes", ".editorconfig"
    };

    // Usual text files without an extension
    static readonly string[] Names = { "README", "LICENSE", "COPYING", "AUTHORS", "CHANGELOG", "NOTICE", "Makefile", "Dockerfile" };

    internal override string Name { get { return "Text file to text"; } }
    internal override ContentKind Kind { get { return ContentKind.Text; } }

    internal override string Description
    {
        get { return "Pastes the text of a copied text file."; }
    }

    internal override string Reads { get { return "One text file, such as .txt, .md, .csv, .json or source code"; } }
    internal override string Creates { get { return "Plain text"; } }
    internal override string Limits { get { return "Files up to 20 MB"; } }

    internal override bool Accepts(string file)
    {
        return HasExtension(file, Extensions) || Array.Exists(Names, Path.GetFileName(file).Equals);
    }

    internal override uint Format(RunningApp target)
    {
        return ClipboardFormat.UnicodeText;
    }

    internal override byte[] Read(string file)
    {
        return ToClipboard(Decode(ReadAll(file, MaxSize)));
    }

    // Returns null if there is no text.
    internal static byte[] ToClipboard(string text)
    {
        // Windows programs expect both characters at the end of a line, and a zero at the end of the text.
        return string.IsNullOrEmpty(text) ? null
            : Encoding.Unicode.GetBytes(text.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", "\r\n") + "\0");
    }

    // UTF-32 first, because its mark starts with the one of UTF-16.
    static readonly Encoding[] Marked =
    {
        new UTF32Encoding(false, true, true), new UTF32Encoding(true, true, true), new UnicodeEncoding(false, true, true),
        new UnicodeEncoding(true, true, true), new UTF8Encoding(true, true)
    };

    static bool StartsWith(byte[] data, byte[] mark)
    {
        for (int i = 0; i < mark.Length; i++)
        {
            if (i >= data.Length || data[i] != mark[i]) return false;
        }
        return true;
    }

    internal static bool HasMark(byte[] data)
    {
        return Array.Exists(Marked, delegate(Encoding e) { return StartsWith(data, e.GetPreamble()); });
    }

    // False also for text without any special characters if it switches between character sets, as in Japanese e-mails.
    internal static bool IsUtf8(byte[] data)
    {
        try
        {
            new UTF8Encoding(false, true).GetCharCount(data);
            return Array.IndexOf(data, (byte)0x1B) < 0;
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
    }

    // Returns null if it is not text, or damaged.
    internal static string Decode(byte[] data)
    {
        if (data == null)
        {
            return null;
        }
        string text;
        try
        {
            // Without a mark at the start that tells the encoding, it is UTF-8 or else an old Windows encoding.
            Encoding marked = Array.Find(Marked, delegate(Encoding e) { return StartsWith(data, e.GetPreamble()); });
            int mark = marked == null ? 0 : marked.GetPreamble().Length;
            text = marked != null ? marked.GetString(data, mark, data.Length - mark)
                : IsUtf8(data) ? Encoding.UTF8.GetString(data) : Encoding.Default.GetString(data);
        }
        catch (DecoderFallbackException)
        {
            return null; // Damaged. Without this, characters would be missing.
        }
        return text.IndexOf('\0') >= 0 ? null : text;
    }
}

class TextToTxtFile : ClipboardToFile
{
    const int MaxLength = 200000000;

    internal override string Name { get { return "Text to .txt file"; } }
    internal override ContentKind Kind { get { return ContentKind.Text; } }
    internal override bool WithText { get { return true; } }

    internal override string Description
    {
        get { return "Saves copied text without its formatting."; }
    }

    internal override string Reads { get { return "Text"; } }
    internal override string Creates { get { return "One .txt file (UTF-8)"; } }
    internal override string Limits { get { return "Up to 200 million characters"; } }
    internal override string FileName { get { return "Text"; } }
    internal override string Extension { get { return ".txt"; } }

    internal override bool IsAvailable()
    {
        return ClipboardFormat.IsAvailable(ClipboardFormat.UnicodeText);
    }

    internal override byte[] Read()
    {
        string text = ClipboardFormat.ReadText(MaxLength);
        return text == null ? null : new UTF8Encoding(false).GetBytes(text);
    }
}
