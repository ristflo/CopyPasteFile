// The conversions from copied tables, formatted text, equations and special kinds of text to files.
//
// Copied text is usually meant for a rename box, so Ctrl+V leaves it alone. These conversions are used
// with "Paste as file" in the menu, and as further formats beside the file name.

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using System.Xml;

// Shared by the conversions below.
static class CopiedText
{
    internal const int MaxLength = 20 << 20;

    // Returns null if there is no text.
    internal static string Read()
    {
        if (!ClipboardFormat.IsAvailable(ClipboardFormat.UnicodeText))
        {
            return null;
        }
        string text = Clipboard.GetText(TextDataFormat.UnicodeText);
        return text == "" || text.Length > MaxLength ? null : text;
    }

    internal static bool CellsAvailable()
    {
        return ClipboardFormat.IsAvailable("Csv") && ClipboardFormat.IsAvailable(ClipboardFormat.UnicodeText);
    }

    // The cells as Excel puts them on the clipboard: separated by tabs, without the empty last line.
    internal static List<string[]> ReadCells()
    {
        string text = Read();
        if (text == null)
        {
            return null;
        }
        List<string[]> rows = DelimitedTable.Split(text, '\t');
        return rows.Count == 0 ? null : rows;
    }

    // The selected part of copied HTML, or null if there is none or it has no text.
    internal static string HtmlWithText()
    {
        if (!ClipboardFormat.IsAvailable(HtmlClipboard.FormatName))
        {
            return null;
        }
        string html = HtmlReader.Fragment(ReadFormat(HtmlClipboard.FormatName));
        return HtmlReader.HasText(html) ? html : null;
    }

    internal static byte[] Utf8(string text, bool mark)
    {
        byte[] data = new UTF8Encoding(false).GetBytes(text);
        return mark ? Encoding.UTF8.GetPreamble().Concat(data).ToArray() : data;
    }

    // Data of a registered format, without the zeros that some programs add at the end. Returns null if it is missing.
    internal static byte[] ReadFormat(string name)
    {
        byte[] data = ClipboardFormat.ReadBytes(name);
        return data == null ? null : DrawingToSvgFile.TrimPadding(data);
    }
}

class CellsToTsvFile : ClipboardToFile
{
    internal override string Name { get { return "Cells to .tsv file"; } }
    internal override ContentKind Kind { get { return ContentKind.Tables; } }
    internal override bool MenuOnly { get { return true; } }

    internal override string Description
    {
        get { return "Saves cells copied in Excel separated by tabs, with the values as they are shown."; }
    }

    internal override string Reads { get { return "Cells copied in Excel"; } }
    internal override string Creates { get { return "\"Table <date> <time>.tsv\" (UTF-8)"; } }
    internal override string Limits { get { return "Up to one million cells"; } }
    internal override string FileName { get { return "Table"; } }
    internal override string Extension { get { return ".tsv"; } }

    internal override bool IsAvailable()
    {
        return CopiedText.CellsAvailable();
    }

    internal override byte[] Read()
    {
        List<string[]> rows = CopiedText.ReadCells();
        return rows == null ? null : CopiedText.Utf8(DelimitedTable.ToCsv(rows, "\t"), true);
    }
}

// Excel's own format keeps formulas, number formats and merged cells, and Excel opens it as a workbook.
class CellsToXmlFile : ClipboardToFile
{
    const string Namespace = "urn:schemas-microsoft-com:office:spreadsheet";

    internal override string Name { get { return "Cells to .xml spreadsheet"; } }
    internal override ContentKind Kind { get { return ContentKind.Tables; } }
    internal override bool MenuOnly { get { return true; } }

    internal override string Description
    {
        get { return "Saves cells copied in Excel with their formulas, as a file that Excel opens."; }
    }

    internal override string Reads { get { return "Cells copied in Excel (XML Spreadsheet)"; } }
    internal override string Creates { get { return "\"Spreadsheet <date> <time>.xml\""; } }
    internal override string Limits { get { return ""; } }
    internal override string FileName { get { return "Spreadsheet"; } }
    internal override string Extension { get { return ".xml"; } }

    internal override bool IsAvailable()
    {
        return ClipboardFormat.IsAvailable("XML Spreadsheet");
    }

    internal override byte[] Read()
    {
        byte[] data = CopiedText.ReadFormat("XML Spreadsheet");
        if (data == null || !IsWorkbook(data))
        {
            return null;
        }
        // This line makes Windows open the file in Excel.
        string xml = new StreamReader(new MemoryStream(data), true).ReadToEnd();
        string declaration = "";
        Match head = Regex.Match(xml, @"^\uFEFF?\s*<\?xml[^>]*\?>");
        if (head.Success)
        {
            declaration = head.Value;
            xml = xml.Substring(head.Length);
        }
        if (!xml.Contains("<?mso-application"))
        {
            xml = "\r\n<?mso-application progid=\"Excel.Sheet\"?>" + xml;
        }
        return CopiedText.Utf8(Regex.Replace(declaration, "encoding=\"[^\"]*\"", "encoding=\"UTF-8\"") + xml, false);
    }

    internal static bool IsWorkbook(byte[] data)
    {
        var options = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
        try
        {
            using (var reader = XmlReader.Create(new MemoryStream(data), options))
            {
                return reader.MoveToContent() == XmlNodeType.Element && reader.LocalName == "Workbook" && reader.NamespaceURI == Namespace;
            }
        }
        catch (XmlException)
        {
            return false;
        }
    }
}

class CellsToTexFile : ClipboardToFile
{
    internal override string Name { get { return "Cells to .tex table"; } }
    internal override ContentKind Kind { get { return ContentKind.Tables; } }
    internal override bool MenuOnly { get { return true; } }

    internal override string Description
    {
        get { return "Saves cells copied in Excel as a LaTeX table."; }
    }

    internal override string Reads { get { return "Cells copied in Excel"; } }
    internal override string Creates { get { return "\"Table <date> <time>.tex\" with a tabular environment"; } }
    internal override string Limits { get { return "Up to one million cells. Line breaks in cells become spaces"; } }
    internal override string FileName { get { return "Table"; } }
    internal override string Extension { get { return ".tex"; } }

    internal override bool IsAvailable()
    {
        return CopiedText.CellsAvailable();
    }

    internal override byte[] Read()
    {
        List<string[]> rows = CopiedText.ReadCells();
        return rows == null ? null : CopiedText.Utf8(ToTex(rows), false);
    }

    internal static string ToTex(List<string[]> rows)
    {
        int columns = rows.Max(delegate(string[] row) { return row.Length; });
        var tex = new StringBuilder("\\begin{tabular}{").Append(string.Join(" ", Enumerable.Repeat("l", columns).ToArray())).Append("}\n\\hline\n");
        for (int r = 0; r < rows.Count; r++)
        {
            var cells = new string[columns];
            for (int c = 0; c < columns; c++)
            {
                cells[c] = Escape(c < rows[r].Length ? rows[r][c] : "");
            }
            tex.Append(string.Join(" & ", cells)).Append(" \\\\\n");
            if (r == 0)
            {
                tex.Append("\\hline\n");
            }
        }
        return tex.Append("\\hline\n\\end{tabular}\n").ToString();
    }

    static string Escape(string text)
    {
        var tex = new StringBuilder();
        foreach (char c in Regex.Replace(text, @"\s*[\r\n]+\s*", " "))
        {
            switch (c)
            {
                case '\\': tex.Append("\\textbackslash{}"); break;
                case '~': tex.Append("\\textasciitilde{}"); break;
                case '^': tex.Append("\\textasciicircum{}"); break;
                case '&': case '%': case '$': case '#': case '_': case '{': case '}': tex.Append('\\').Append(c); break;
                default: tex.Append(c); break;
            }
        }
        return tex.ToString();
    }
}

// Copied cells become a table, other formatted text becomes Markdown with headings, lists, links and tables.
class FormattedTextToMdFile : ClipboardToFile
{
    internal override string Name { get { return "Formatted text to .md file"; } }
    internal override ContentKind Kind { get { return ContentKind.FormattedText; } }
    internal override bool MenuOnly { get { return true; } }

    internal override string Description
    {
        get { return "Saves text copied in a browser, Word or Outlook, or cells copied in Excel, as Markdown."; }
    }

    internal override string Reads { get { return "HTML, or cells copied in Excel"; } }
    internal override string Creates { get { return "\"Notes <date> <time>.md\" (UTF-8)"; } }
    internal override string Limits { get { return "Pictures stay links to where they were"; } }
    internal override string FileName { get { return "Notes"; } }
    internal override string Extension { get { return ".md"; } }

    internal override bool IsAvailable()
    {
        return CopiedText.CellsAvailable() || CopiedText.HtmlWithText() != null;
    }

    internal override byte[] Read()
    {
        if (CopiedText.CellsAvailable())
        {
            List<string[]> rows = CopiedText.ReadCells();
            return rows == null ? null : CopiedText.Utf8(Table(rows), false);
        }
        string html = CopiedText.HtmlWithText();
        return html == null ? null : CopiedText.Utf8(HtmlReader.ToMarkdown(html), false);
    }

    // The first row is the header, as GitHub requires one.
    internal static string Table(List<string[]> rows)
    {
        int columns = rows.Max(delegate(string[] row) { return row.Length; });
        var md = new StringBuilder();
        for (int r = 0; r < rows.Count; r++)
        {
            md.Append('|');
            for (int c = 0; c < columns; c++)
            {
                string cell = c < rows[r].Length ? rows[r][c] : "";
                cell = Regex.Replace(cell.Trim(), @"\r\n|\r|\n", "<br>").Replace("\\", "\\\\").Replace("|", "\\|");
                md.Append(' ').Append(cell).Append(" |");
            }
            md.Append('\n');
            if (r == 0)
            {
                md.Append('|').Append(string.Concat(Enumerable.Repeat(" --- |", columns))).Append('\n');
            }
        }
        return md.ToString();
    }
}

// Word, PowerPoint and OneNote copy an equation also as MathML.
class EquationToMmlFile : ClipboardToFile
{
    static readonly string[] Formats = { "MathML Presentation", "MathML" };

    internal override string Name { get { return "Equation to .mml file"; } }
    internal override ContentKind Kind { get { return ContentKind.Equations; } }
    internal override bool MenuOnly { get { return true; } }

    internal override string Description
    {
        get { return "Saves an equation copied in Word, PowerPoint or OneNote as MathML."; }
    }

    internal override string Reads { get { return "MathML"; } }
    internal override string Creates { get { return "\"Equation <date> <time>.mml\""; } }
    internal override string Limits { get { return ""; } }
    internal override string FileName { get { return "Equation"; } }
    internal override string Extension { get { return ".mml"; } }

    internal override bool IsAvailable()
    {
        return Array.Exists(Formats, ClipboardFormat.IsAvailable);
    }

    internal override byte[] Read()
    {
        foreach (string format in Formats)
        {
            byte[] data = CopiedText.ReadFormat(format);
            if (MathFileToEquation.IsMath(data))
            {
                return data;
            }
        }
        return null;
    }
}

class FormattedTextToHtmlFile : ClipboardToFile
{
    internal override string Name { get { return "Formatted text to .html file"; } }
    internal override ContentKind Kind { get { return ContentKind.FormattedText; } }
    internal override bool MenuOnly { get { return true; } }

    internal override string Description
    {
        get { return "Saves text copied in a browser, Word or Outlook with its formatting, as a web page."; }
    }

    internal override string Reads { get { return "HTML"; } }
    internal override string Creates { get { return "\"Page <date> <time>.html\" (UTF-8)"; } }
    internal override string Limits { get { return "Scripts are turned off. Pictures stay links to where they were"; } }
    internal override string FileName { get { return "Page"; } }
    internal override string Extension { get { return ".html"; } }
    internal override string OtherExtension { get { return ".htm"; } }

    internal override bool IsAvailable()
    {
        return CopiedText.HtmlWithText() != null;
    }

    internal override byte[] Read()
    {
        string html = Document(CopiedText.ReadFormat(HtmlClipboard.FormatName));
        return html == null || !HtmlReader.HasText(html) ? null : CopiedText.Utf8(WithoutScripts(html), true);
    }

    // Browsers obey the policy even for a file opened from disk, also for event attributes and
    // javascript: links. Placed before everything else, a browser moves it into the head, and nothing in
    // the copied HTML, such as a comment or an attribute, can hide it. The rest only removes what would not
    // run anyway.
    internal static string WithoutScripts(string html)
    {
        const string policy = "<meta http-equiv=\"Content-Security-Policy\" content=\"script-src 'none'; object-src 'none'\">";
        try
        {
            html = Regex.Replace(html, @"<script\b.*?</script\s*>|<script\b[^>]*/>", "", RegexOptions.IgnoreCase | RegexOptions.Singleline,
                TimeSpan.FromSeconds(2));
        }
        catch (RegexMatchTimeoutException)
        {
            // The policy still applies.
        }
        html = WithoutEventAttributes(html);
        Match doctype = Regex.Match(html, @"\A\uFEFF?\s*<!DOCTYPE[^<>]{0,500}>", RegexOptions.IgnoreCase);
        return doctype.Success ? html.Insert(doctype.Length, policy) : policy + html;
    }

    // Removes attributes such as onclick, reading each tag as a browser does: a / separates attributes,
    // except inside an unquoted value, and a quoted value can contain < and >. In time proportional to the length.
    static string WithoutEventAttributes(string html)
    {
        var result = new StringBuilder(html.Length);
        int copied = 0, i = 0;
        while ((i = html.IndexOf('<', i)) >= 0)
        {
            i++;
            if (i >= html.Length || !char.IsLetter(html[i]))
            {
                continue;
            }
            while (i < html.Length && !char.IsWhiteSpace(html[i]) && html[i] != '/' && html[i] != '>') i++;
            while (i < html.Length && html[i] != '>')
            {
                if (char.IsWhiteSpace(html[i]) || html[i] == '/')
                {
                    i++;
                    continue;
                }
                int start = i++;
                while (i < html.Length && !char.IsWhiteSpace(html[i]) && html[i] != '/' && html[i] != '>' && html[i] != '=') i++;
                bool isEvent = i - start > 2 && string.Compare(html, start, "on", 0, 2, StringComparison.OrdinalIgnoreCase) == 0;
                int k = i;
                while (k < html.Length && char.IsWhiteSpace(html[k])) k++;
                if (k < html.Length && html[k] == '=')
                {
                    k++;
                    while (k < html.Length && char.IsWhiteSpace(html[k])) k++;
                    if (k < html.Length && (html[k] == '"' || html[k] == '\''))
                    {
                        int close = html.IndexOf(html[k], k + 1);
                        k = close < 0 ? html.Length : close + 1;
                    }
                    else
                    {
                        while (k < html.Length && !char.IsWhiteSpace(html[k]) && html[k] != '>') k++;
                    }
                    i = k;
                }
                if (isEvent)
                {
                    while (start > copied && char.IsWhiteSpace(html[start - 1])) start--;
                    result.Append(html, copied, start - copied);
                    copied = i;
                }
            }
        }
        result.Append(html, copied, html.Length - copied);
        return result.ToString();
    }

    // The HTML without the header, or null if the data is not valid.
    internal static string Document(byte[] data)
    {
        if (data == null || !ClipboardFormat.StartsWith(data, "Version:"))
        {
            return null;
        }
        string header = Encoding.ASCII.GetString(data, 0, Math.Min(data.Length, 1024));
        int start = Offset(header, "StartHTML"), end = Offset(header, "EndHTML");
        if (start < 0 || end > data.Length || end <= start)
        {
            // Some programs give only the fragment, or -1 for StartHTML.
            start = Offset(header, "StartFragment");
            end = Offset(header, "EndFragment");
            if (start < 0 || end > data.Length || end <= start)
            {
                return null;
            }
        }
        string html = Encoding.UTF8.GetString(data, start, end - start);
        return html.Trim() == "" ? null : html;
    }

    static int Offset(string header, string key)
    {
        Match m = Regex.Match(header, "^" + key + @":(-?\d{1,10})\r?$", RegexOptions.Multiline);
        long value;
        return m.Success && long.TryParse(m.Groups[1].Value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value)
            && value >= 0 && value <= int.MaxValue ? (int)value : -1;
    }
}

class FormattedTextToRtfFile : ClipboardToFile
{
    internal override string Name { get { return "Formatted text to .rtf file"; } }
    internal override ContentKind Kind { get { return ContentKind.FormattedText; } }
    internal override bool MenuOnly { get { return true; } }

    internal override string Description
    {
        get { return "Saves text copied in Word or Outlook with its formatting, as an RTF document."; }
    }

    internal override string Reads { get { return "Rich Text Format"; } }
    internal override string Creates { get { return "\"Document <date> <time>.rtf\""; } }
    internal override string Limits { get { return ""; } }
    internal override string FileName { get { return "Document"; } }
    internal override string Extension { get { return ".rtf"; } }

    internal override bool IsAvailable()
    {
        return ClipboardFormat.IsAvailable("Rich Text Format");
    }

    internal override byte[] Read()
    {
        byte[] data = CopiedText.ReadFormat("Rich Text Format");
        return ClipboardFormat.StartsWith(data, @"{\rtf") ? data : null;
    }
}

class JsonToJsonFile : ClipboardToFile
{
    internal override string Name { get { return "JSON to .json file"; } }
    internal override ContentKind Kind { get { return ContentKind.Text; } }
    internal override bool MenuOnly { get { return true; } }

    internal override string Description
    {
        get { return "Saves copied JSON, for example from a browser's developer tools."; }
    }

    internal override string Reads { get { return "Text that is a complete JSON object or list"; } }
    internal override string Creates { get { return "\"Data <date> <time>.json\" (UTF-8)"; } }
    internal override string Limits { get { return ""; } }
    internal override string FileName { get { return "Data"; } }
    internal override string Extension { get { return ".json"; } }

    internal override bool IsAvailable()
    {
        return Json.IsValid(CopiedText.Read());
    }

    internal override byte[] Read()
    {
        string text = CopiedText.Read();
        return Json.IsValid(text) ? CopiedText.Utf8(text, false) : null;
    }
}

// Checks JSON as defined in RFC 8259, without building any objects.
static class Json
{
    const int MaxDepth = 512;

    internal static bool IsValid(string text)
    {
        if (text == null)
        {
            return false;
        }
        int i = Skip(text, 0);
        if (i >= text.Length || (text[i] != '{' && text[i] != '['))
        {
            return false;
        }
        var open = new Stack<char>();
        bool expectValue = true;
        while (true)
        {
            i = Skip(text, i);
            if (i >= text.Length)
            {
                return false;
            }
            char c = text[i];
            if (expectValue)
            {
                if (c == '{' || c == '[')
                {
                    if (open.Count == MaxDepth) return false;
                    open.Push(c);
                    i = Skip(text, i + 1);
                    if (i < text.Length && text[i] == (c == '{' ? '}' : ']'))
                    {
                        open.Pop();
                        i++;
                        if (open.Count == 0)
                        {
                            return Skip(text, i) == text.Length;
                        }
                        expectValue = false;
                    }
                    else if (c == '{')
                    {
                        if (!Key(text, ref i)) return false;
                    }
                    continue;
                }
                if (!Value(text, ref i)) return false;
                expectValue = false;
                continue;
            }
            if (open.Count == 0)
            {
                return false;
            }
            if (c == ',')
            {
                i++;
                if (open.Peek() == '{')
                {
                    i = Skip(text, i);
                    if (!Key(text, ref i)) return false;
                }
                expectValue = true;
            }
            else if (c == (open.Peek() == '{' ? '}' : ']'))
            {
                open.Pop();
                i++;
                if (open.Count == 0)
                {
                    return Skip(text, i) == text.Length;
                }
            }
            else
            {
                return false;
            }
        }
    }

    // A key and its colon; leaves i at the value.
    static bool Key(string text, ref int i)
    {
        if (i >= text.Length || text[i] != '"' || !String(text, ref i)) return false;
        i = Skip(text, i);
        if (i >= text.Length || text[i] != ':') return false;
        i++;
        return true;
    }

    static bool Value(string text, ref int i)
    {
        char c = text[i];
        if (c == '"') return String(text, ref i);
        foreach (string word in new[] { "true", "false", "null" })
        {
            if (string.CompareOrdinal(text, i, word, 0, word.Length) == 0)
            {
                i += word.Length;
                return true;
            }
        }
        int start = i;
        if (i < text.Length && text[i] == '-') i++;
        if (i < text.Length && text[i] == '0') i++;
        else if (!Digits(text, ref i)) return false;
        if (i < text.Length && text[i] == '.')
        {
            i++;
            if (!Digits(text, ref i)) return false;
        }
        if (i < text.Length && (text[i] == 'e' || text[i] == 'E'))
        {
            i++;
            if (i < text.Length && (text[i] == '+' || text[i] == '-')) i++;
            if (!Digits(text, ref i)) return false;
        }
        return i > start;
    }

    static bool Digits(string text, ref int i)
    {
        int start = i;
        while (i < text.Length && text[i] >= '0' && text[i] <= '9') i++;
        return i > start;
    }

    static bool String(string text, ref int i)
    {
        for (i++; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '"')
            {
                i++;
                return true;
            }
            if (c < ' ') return false;
            if (c == '\\')
            {
                if (++i >= text.Length) return false;
                char e = text[i];
                if (e == 'u')
                {
                    for (int k = 1; k <= 4; k++)
                    {
                        if (i + k >= text.Length || Uri.IsHexDigit(text[i + k]) == false) return false;
                    }
                    i += 4;
                }
                else if ("\"\\/bfnrt".IndexOf(e) < 0)
                {
                    return false;
                }
            }
        }
        return false;
    }

    static int Skip(string text, int i)
    {
        while (i < text.Length && (text[i] == ' ' || text[i] == '\t' || text[i] == '\r' || text[i] == '\n')) i++;
        return i;
    }
}

class DiffToPatchFile : ClipboardToFile
{
    internal override string Name { get { return "Code changes to .patch file"; } }
    internal override ContentKind Kind { get { return ContentKind.Text; } }
    internal override bool MenuOnly { get { return true; } }

    internal override string Description
    {
        get { return "Saves code changes copied from Git, for example the output of git diff."; }
    }

    internal override string Reads { get { return "Text that starts like the output of git diff"; } }
    internal override string Creates { get { return "\"Changes <date> <time>.patch\" (UTF-8)"; } }
    internal override string Limits { get { return "The line endings stay as they were copied"; } }
    internal override string FileName { get { return "Changes"; } }
    internal override string Extension { get { return ".patch"; } }

    internal override bool IsAvailable()
    {
        return IsDiff(CopiedText.Read());
    }

    internal override byte[] Read()
    {
        string text = CopiedText.Read();
        return IsDiff(text) ? CopiedText.Utf8(text, false) : null;
    }

    internal static bool IsDiff(string text)
    {
        return text != null && (text.StartsWith("diff --git ") || Regex.IsMatch(text, @"\A--- [^\r\n]+\r?\n\+\+\+ [^\r\n]+\r?\n@@ "));
    }
}

// KiCad copies parts of a board as the text of a complete board file.
class BoardToKicadFile : ClipboardToFile
{
    internal override string Name { get { return "KiCad board to .kicad_pcb file"; } }
    internal override ContentKind Kind { get { return ContentKind.Text; } }
    internal override bool MenuOnly { get { return true; } }

    internal override string Description
    {
        get { return "Saves a selection copied in KiCad's board editor as a board file."; }
    }

    internal override string Reads { get { return "Text from KiCad's board editor"; } }
    internal override string Creates { get { return "\"Board <date> <time>.kicad_pcb\""; } }
    internal override string Limits { get { return "Nets are not kept"; } }
    internal override string FileName { get { return "Board"; } }
    internal override string Extension { get { return ".kicad_pcb"; } }

    internal override bool IsAvailable()
    {
        string text = CopiedText.Read();
        return text != null && text.TrimStart().StartsWith("(kicad_pcb");
    }

    internal override byte[] Read()
    {
        return IsAvailable() ? CopiedText.Utf8(CopiedText.Read(), false) : null;
    }
}

class AddressToUrlFile : ClipboardToFile
{
    internal override string Name { get { return "Web address to .url file"; } }
    internal override ContentKind Kind { get { return ContentKind.Text; } }
    internal override bool MenuOnly { get { return true; } }

    internal override string Description
    {
        get { return "Saves a copied web address as a shortcut that opens it in the browser."; }
    }

    internal override string Reads { get { return "Text that is one http or https address"; } }
    internal override string Creates { get { return "\"Link <date> <time>.url\""; } }
    internal override string Limits { get { return ""; } }
    internal override string FileName { get { return "Link"; } }
    internal override string Extension { get { return ".url"; } }

    internal override bool IsAvailable()
    {
        return Address(CopiedText.Read()) != null;
    }

    internal override byte[] Read()
    {
        string address = Address(CopiedText.Read());
        return address == null ? null : Encoding.ASCII.GetBytes("[InternetShortcut]\r\nURL=" + address + "\r\n");
    }

    // The address in a form that has only ASCII characters, or null.
    internal static string Address(string text)
    {
        if (text == null || text.Length > 8192)
        {
            return null;
        }
        text = text.Trim();
        Uri uri;
        if (text.IndexOfAny(new[] { ' ', '\t', '\r', '\n' }) >= 0 || !Uri.TryCreate(text, UriKind.Absolute, out uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) || uri.Host == "")
        {
            return null;
        }
        string host = uri.HostNameType == UriHostNameType.IPv6 ? "[" + uri.IdnHost + "]" : uri.IdnHost;
        string address = uri.Scheme + "://" + (uri.UserInfo == "" ? "" : uri.UserInfo + "@") + host
            + (uri.IsDefaultPort ? "" : ":" + uri.Port.ToString(CultureInfo.InvariantCulture))
            + uri.GetComponents(UriComponents.PathAndQuery | UriComponents.Fragment, UriFormat.UriEscaped);
        var ascii = new StringBuilder();
        foreach (byte b in Encoding.UTF8.GetBytes(address))
        {
            ascii.Append(b < 128 ? ((char)b).ToString() : "%" + b.ToString("X2", CultureInfo.InvariantCulture));
        }
        return ascii.ToString();
    }
}
