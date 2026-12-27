// The conversions for plain text.

using System;
using System.IO;
using System.Text;
using System.Windows.Forms;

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

    // Returns null if it is not text.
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
            var strict = new UTF8Encoding(false, true);
            using (var reader = new StreamReader(new MemoryStream(data), strict, true))
            {
                text = reader.ReadToEnd();
            }
        }
        catch (DecoderFallbackException)
        {
            text = Encoding.Default.GetString(data);
        }
        return text.IndexOf('\0') >= 0 ? null : text;
    }
}

class TextToTxtFile : ClipboardToFile
{
    internal override string Name { get { return "Text to .txt file"; } }
    internal override ContentKind Kind { get { return ContentKind.Text; } }
    internal override bool MenuOnly { get { return true; } }

    internal override string Description
    {
        get { return "Saves copied text without its formatting."; }
    }

    internal override string Reads { get { return "Text"; } }
    internal override string Creates { get { return "\"Text <date> <time>.txt\" (UTF-8)"; } }
    internal override string Limits { get { return ""; } }
    internal override string FileName { get { return "Text"; } }
    internal override string Extension { get { return ".txt"; } }

    internal override bool IsAvailable()
    {
        return ClipboardFormat.IsAvailable(ClipboardFormat.UnicodeText);
    }

    internal override byte[] Read()
    {
        string text = Clipboard.GetText(TextDataFormat.UnicodeText);
        return text == "" ? null : new UTF8Encoding(false).GetBytes(text);
    }
}
