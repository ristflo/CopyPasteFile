// The conversions from copied files to formatted text, through the Windows clipboard format for HTML.
//
// Word, PowerPoint, OneNote and Outlook paste this format as formatted text and tables.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

// The format "HTML Format" starts with a header that gives the positions of the HTML in UTF-8 bytes; see
// https://learn.microsoft.com/windows/win32/dataxchg/html-clipboard-format
static class HtmlClipboard
{
    internal const string FormatName = "HTML Format";
    internal const long MaxSize = 50L << 20; // Of copied HTML, which can contain pictures as text
    internal const string StartMarker = "<!--StartFragment-->", EndMarker = "<!--EndFragment-->";

    // before and after surround the fragment, for example the start and end of the body.
    internal static byte[] Wrap(string before, string fragment, string after, string sourceUrl)
    {
        const string header = "Version:0.9\r\nStartHTML:{0:D10}\r\nEndHTML:{1:D10}\r\nStartFragment:{2:D10}\r\nEndFragment:{3:D10}\r\n";
        string source = sourceUrl == null ? "" : "SourceURL:" + sourceUrl + "\r\n";
        var utf8 = new UTF8Encoding(false);
        int headerLength = utf8.GetByteCount(string.Format(header, 0, 0, 0, 0)) + utf8.GetByteCount(source);
        int startFragment = headerLength + utf8.GetByteCount(before + StartMarker);
        int endFragment = startFragment + utf8.GetByteCount(fragment);
        int endHtml = endFragment + utf8.GetByteCount(EndMarker + after);
        string text = string.Format(header, headerLength, endHtml, startFragment, endFragment) + source
            + before + StartMarker + fragment + EndMarker + after;
        byte[] data = utf8.GetBytes(text + "\0");
        return data;
    }

    internal static byte[] WrapFragment(string fragment, string sourceUrl = null)
    {
        return Wrap("<html><head><meta charset=\"utf-8\"></head><body>", fragment, "</body></html>", sourceUrl);
    }

    // The address that relative links in the file refer to, or null.
    internal static string SourceOf(string file)
    {
        try
        {
            return new Uri(Path.GetFullPath(file)).AbsoluteUri;
        }
        catch (Exception)
        {
            return null;
        }
    }

    internal static string Escape(string text)
    {
        return text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");
    }

    // Each cell keeps its line breaks. The cells stay text, so nothing is turned into a number or date.
    internal static string Table(List<string[]> rows, int headerRows)
    {
        var html = new StringBuilder("<table border=\"1\" cellspacing=\"0\" cellpadding=\"4\" style=\"border-collapse:collapse\">");
        int columns = DelimitedTable.Columns(rows);
        for (int r = 0; r < rows.Count; r++)
        {
            string cell = r < headerRows ? "th" : "td";
            html.Append("<tr>");
            for (int c = 0; c < columns; c++)
            {
                string value = c < rows[r].Length ? rows[r][c] : "";
                html.Append('<').Append(cell).Append('>')
                    .Append(Escape(value).Replace("\r\n", "\n").Replace("\n", "<br>"))
                    .Append("</").Append(cell).Append('>');
            }
            html.Append("</tr>");
        }
        return html.Append("</table>").ToString();
    }
}

class HtmlFileToFormattedText : FileToClipboard
{
    const long MaxSize = 20L << 20;

    internal override string Name { get { return ".html file to formatted text"; } }
    internal override ContentKind Kind { get { return ContentKind.FormattedText; } }

    internal override string Description
    {
        get { return "Pastes a copied web page as formatted text."; }
    }

    internal override string Reads { get { return "One .html or .htm file"; } }
    internal override string Creates { get { return "Formatted text"; } }
    internal override string Limits { get { return "Files up to 20 MB. Pictures next to the file can be included by the program"; } }

    internal override bool Accepts(string file)
    {
        return HasExtension(file, ".html", ".htm");
    }

    internal override uint Format(RunningApp target)
    {
        return ClipboardFormat.Id(HtmlClipboard.FormatName);
    }

    internal override byte[] Read(string file)
    {
        string html = Decode(ReadAll(file, MaxSize));
        if (string.IsNullOrEmpty(html) || html.Trim() == "")
        {
            return null;
        }
        // The fragment is the content of the body, or the whole text if there is no body.
        int start, end;
        HtmlReader.Body(html, out start, out end);
        // The text is passed on as UTF-8, whatever encoding the file names.
        // Without a body, the declaration is at the start of the fragment.
        string head = html.Substring(0, start), fragment = html.Substring(start, end - start);
        if (start == 0)
        {
            int length = Math.Min(fragment.Length, 65536);
            fragment = Utf8Charset(fragment.Substring(0, length)) + fragment.Substring(length);
        }
        return HtmlClipboard.Wrap(Utf8Charset(head), fragment, html.Substring(end), HtmlClipboard.SourceOf(file));
    }

    static string Utf8Charset(string html)
    {
        try
        {
            return Regex.Replace(html, @"(<meta\b[^>]{0,200}?charset\s*=\s*[""']?\s*)[\w.:-]+", "${1}utf-8",
                RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
        }
        catch (RegexMatchTimeoutException)
        {
            return html;
        }
    }

    // Like other text, but with the encoding that the page names, if it is neither marked nor UTF-8.
    internal static string Decode(byte[] data)
    {
        Encoding named = data == null || TextFileToText.HasMark(data) ? null : NamedEncoding(data);
        if (named == null || TextFileToText.IsUtf8(data))
        {
            return TextFileToText.Decode(data);
        }
        string text = named.GetString(data);
        return text.IndexOf('\0') >= 0 ? null : text;
    }

    // Null if the page names none, or one that Windows does not know.
    static Encoding NamedEncoding(byte[] data)
    {
        string head = Regex.Replace(Encoding.ASCII.GetString(data, 0, Math.Min(data.Length, 4096)), @"<!--.*?(-->|\z)|<script\b.*?(</script|\z)", "",
            RegexOptions.IgnoreCase | RegexOptions.Singleline);
        Match m = Regex.Match(head, @"<meta\b[^>]{0,200}?charset\s*=\s*[""']?\s*([\w.:-]+)", RegexOptions.IgnoreCase);
        string name = m.Groups[1].Value.ToLowerInvariant();
        if (!m.Success || name.StartsWith("utf-"))
        {
            return null; // Not UTF-16 or UTF-7 either, or the declaration could not have been read.
        }
        try
        {
            // Browsers read these two as Windows does, which has more characters.
            return Encoding.GetEncoding(name == "iso-8859-1" || name == "us-ascii" ? "windows-1252" : name);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }
}

class MarkdownFileToFormattedText : FileToClipboard
{
    const long MaxSize = 5L << 20;

    internal override string Name { get { return ".md file to formatted text"; } }
    internal override ContentKind Kind { get { return ContentKind.FormattedText; } }

    internal override string Description
    {
        get { return "Pastes a copied Markdown file as formatted text, with headings, lists, links, tables and code."; }
    }

    internal override string Reads { get { return "One .md or .markdown file"; } }
    internal override string Creates { get { return "Formatted text"; } }
    internal override string Limits { get { return "Files up to 5 MB. HTML in the file stays text, pictures become links, and properties at the top are left out"; } }

    internal override bool Accepts(string file)
    {
        return HasExtension(file, ".md", ".markdown");
    }

    internal override uint Format(RunningApp target)
    {
        return ClipboardFormat.Id(HtmlClipboard.FormatName);
    }

    internal override byte[] Read(string file)
    {
        string text = TextFileToText.Decode(ReadAll(file, MaxSize));
        if (string.IsNullOrEmpty(text) || text.Trim() == "")
        {
            return null;
        }
        string html = Markdown.ToHtml(text);
        return html == "" ? null : HtmlClipboard.WrapFragment(html, HtmlClipboard.SourceOf(file));
    }
}

// A small Markdown reader for the common parts of CommonMark and GitHub's tables. HTML in the text is
// shown as text, so the result contains only the tags written here.
static class Markdown
{
    static readonly Regex Rule = new Regex(@"^ {0,3}([-*_])(?:[ \t]*\1){2,}[ \t]*$");
    static readonly Regex Fence = new Regex(@"^ {0,3}(`{3,}|~{3,})");
    static readonly Regex Item = new Regex(@"^( *)([-*+]|\d{1,9}[.)])(?:[ \t]+(.*))?$");

    // Not [^1]:, which is a footnote.
    static readonly Regex Reference = new Regex(@"^ {0,3}\[(?!\^)([^\[\]]+)\]:\s*<?([^\s<>]+)>?(?:\s+(?:""[^""]*""|'[^']*'|\([^()]*\)))?\s*$");

    const int MaxNesting = 32, MaxInlineLength = 4000;

    // Reading within lines can take long for unusual text. After this time, the rest is shown as plain text.
    [ThreadStatic] static DateTime deadline;

    // The addresses of links such as [text][name], by their name as it appears in escaped text.
    [ThreadStatic] static Dictionary<string, string> references;

    internal static string ToHtml(string text)
    {
        deadline = DateTime.UtcNow.AddSeconds(3);
        string[] lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\t", "    ").Split('\n');
        var html = new StringBuilder();
        int start = AfterProperties(lines);
        references = TakeReferences(lines, start);
        Blocks(lines, start, lines.Length, html, 0);
        return html.ToString();
    }

    // The line after the properties that some programs, such as Obsidian, write between two --- at the top.
    static int AfterProperties(string[] lines)
    {
        if (lines[0].TrimEnd() != "---")
        {
            return 0;
        }
        bool hasProperty = false;
        for (int i = 1; i < lines.Length; i++)
        {
            string line = lines[i].TrimEnd();
            if (line == "---" || line == "...")
            {
                return hasProperty ? i + 1 : 0;
            }
            // Between them is only YAML: names with values, lists, comments and indented lines.
            bool property = Regex.IsMatch(line, @"^[\w""'][^:]{0,200}:(\s|$)");
            if (!property && line != "" && !Regex.IsMatch(line, @"^(\s|#|-\s|-$|[\]}])"))
            {
                return 0;
            }
            hasProperty |= property;
        }
        return 0;
    }

    // Lines such as "[name]: https://example.com" only define an address. They are emptied.
    static Dictionary<string, string> TakeReferences(string[] lines, int start)
    {
        var found = new Dictionary<string, string>();
        string fence = null;
        bool canStart = true; // Not within a paragraph
        for (int i = start; i < lines.Length; i++)
        {
            string line = lines[i];
            if (line.Length > MaxInlineLength)
            {
                canStart = false;
                continue;
            }
            Match mark = Fence.Match(line);
            if (fence != null)
            {
                if (line.TrimStart().StartsWith(fence)) { fence = null; canStart = true; }
                continue;
            }
            if (mark.Success)
            {
                fence = mark.Groups[1].Value;
                continue;
            }
            Match m = canStart ? Reference.Match(line) : Match.Empty;
            if (m.Success)
            {
                string name = NameOf(HtmlClipboard.Escape(m.Groups[1].Value));
                if (!found.ContainsKey(name)) found.Add(name, m.Groups[2].Value);
                lines[i] = "";
            }
            else
            {
                canStart = line.Trim() == "";
            }
        }
        return found;
    }

    static string NameOf(string text)
    {
        return Regex.Replace(text.Trim(), @"\s+", " ").ToLowerInvariant();
    }

    // depth limits nested quotes, which are read by calling this again.
    static void Blocks(string[] lines, int start, int end, StringBuilder html, int depth)
    {
        int i = start;
        var paragraph = new List<string>();
        while (i < end)
        {
            string line = lines[i];
            Match m;
            string heading;
            int level;
            if (line.Trim() == "")
            {
                Paragraph(paragraph, html);
                i++;
            }
            else if (line.Length > MaxInlineLength)
            {
                // Too long to be anything but text.
                paragraph.Add(line);
                i++;
            }
            else if (paragraph.Count == 0 && line.StartsWith("    "))
            {
                var code = new StringBuilder();
                int last = i;
                for (int k = i; k < end && (lines[k].StartsWith("    ") || lines[k].Trim() == ""); k++)
                {
                    if (lines[k].Trim() != "") last = k;
                }
                for (; i <= last; i++)
                {
                    code.Append(lines[i].Length >= 4 ? lines[i].Substring(4) : "").Append('\n');
                }
                html.Append("<pre><code>").Append(HtmlClipboard.Escape(code.ToString().TrimEnd('\n'))).Append("</code></pre>");
            }
            else if ((m = Fence.Match(line)).Success)
            {
                Paragraph(paragraph, html);
                string fence = m.Groups[1].Value;
                var code = new StringBuilder();
                for (i++; i < end && !lines[i].TrimStart().StartsWith(fence); i++)
                {
                    code.Append(lines[i]).Append('\n');
                }
                i++;
                html.Append("<pre><code>").Append(HtmlClipboard.Escape(code.ToString().TrimEnd('\n'))).Append("</code></pre>");
            }
            else if (paragraph.Count > 0 && Regex.IsMatch(line, @"^ {0,3}(=+|-+)[ \t]*$"))
            {
                // A line of = or - below a paragraph makes it a heading.
                string setext = line.Trim()[0] == '=' ? "h1" : "h2";
                string title = string.Join(" ", paragraph.ToArray()).Trim();
                paragraph.Clear();
                html.Append('<').Append(setext).Append('>').Append(Inline(title)).Append("</").Append(setext).Append('>');
                i++;
            }
            else if ((heading = HeadingText(line, out level)) != null)
            {
                Paragraph(paragraph, html);
                string tag = "h" + level.ToString(CultureInfo.InvariantCulture);
                html.Append('<').Append(tag).Append('>').Append(Inline(heading)).Append("</").Append(tag).Append('>');
                i++;
            }
            else if (Rule.IsMatch(line))
            {
                Paragraph(paragraph, html);
                html.Append("<hr>");
                i++;
            }
            else if (line.TrimStart().StartsWith(">") && line.Length - line.TrimStart().Length < 4)
            {
                Paragraph(paragraph, html);
                var quoted = new List<string>();
                for (; i < end && lines[i].Trim() != "" ; i++)
                {
                    string q = lines[i].TrimStart();
                    quoted.Add(q.StartsWith(">") ? (q.StartsWith("> ") ? q.Substring(2) : q.Substring(1)) : q);
                }
                html.Append("<blockquote>");
                if (depth < 16)
                {
                    Blocks(quoted.ToArray(), 0, quoted.Count, html, depth + 1);
                }
                else
                {
                    html.Append("<p>").Append(Inline(string.Join(" ", quoted.ToArray()))).Append("</p>");
                }
                html.Append("</blockquote>");
            }
            else if ((m = Item.Match(line)).Success && (paragraph.Count == 0 || !char.IsDigit(m.Groups[2].Value[0])
                || m.Groups[2].Value.TrimStart('0').StartsWith("1.") || m.Groups[2].Value.TrimStart('0').StartsWith("1)")))
            {
                Paragraph(paragraph, html);
                i = List(lines, i, end, html, 0);
            }
            else if (line.Contains("|") && i + 1 < end && IsTableLine(lines[i + 1], Cells(line).Length))
            {
                Paragraph(paragraph, html);
                var rows = new List<string[]> { Cells(line) };
                for (i += 2; i < end && lines[i].Contains("|") && lines[i].Trim() != ""; i++)
                {
                    rows.Add(Cells(lines[i]));
                    DelimitedTable.CheckCells(rows.Count, rows[0].Length);
                }
                var formatted = rows.ConvertAll(delegate(string[] row) { return Array.ConvertAll(row, Inline); });
                html.Append(TableWithMarkup(formatted));
            }
            else
            {
                paragraph.Add(line);
                i++;
            }
        }
        Paragraph(paragraph, html);
    }

    // Returns null if the line is no heading such as "## Title ##".
    static string HeadingText(string line, out int level)
    {
        string text = line.TrimStart(' ');
        level = 0;
        if (line.Length - text.Length > 3)
        {
            return null;
        }
        while (level < text.Length && text[level] == '#') level++;
        if (level == 0 || level > 6 || (level < text.Length && text[level] != ' '))
        {
            return null;
        }
        text = text.Substring(level).Trim();
        string closed = text.TrimEnd('#');
        if (closed.Length < text.Length && (closed == "" || closed.EndsWith(" ")))
        {
            text = closed.Trim();
        }
        return text;
    }

    // The line below the header of a table, such as "|---|:-:|".
    static bool IsTableLine(string line, int columns)
    {
        if (!line.Contains("|") || Cells(line).Length != columns)
        {
            return false;
        }
        string row = line.Trim();
        if (row.StartsWith("|")) row = row.Substring(1);
        if (row.EndsWith("|")) row = row.Substring(0, row.Length - 1);
        if (row == "" || line.Length > MaxInlineLength)
        {
            return false;
        }
        foreach (string cell in row.Split('|'))
        {
            string c = cell.Trim().TrimStart(':').TrimEnd(':');
            if (c == "" || c.Trim('-') != "")
            {
                return false;
            }
        }
        return true;
    }

    static void Paragraph(List<string> lines, StringBuilder html)
    {
        if (lines.Count == 0)
        {
            return;
        }
        html.Append("<p>");
        for (int i = 0; i < lines.Count; i++)
        {
            string line = lines[i];
            bool isLast = i == lines.Count - 1;
            // A pair of backslashes is one that is meant as such. A single one at the end breaks the line.
            bool slash = !isLast && (line.Length - line.TrimEnd('\\').Length) % 2 == 1;
            html.Append(Inline((slash ? line.Substring(0, line.Length - 1) : line).Trim()));
            if (!isLast)
            {
                html.Append(slash || line.EndsWith("  ") ? "<br>" : " ");
            }
        }
        html.Append("</p>");
        lines.Clear();
    }

    // Items that are indented further than the marker of the item above belong to it.
    static int List(string[] lines, int i, int end, StringBuilder html, int depth)
    {
        Match first = Item.Match(lines[i]);
        int indent = first.Groups[1].Length;
        bool ordered = char.IsDigit(first.Groups[2].Value[0]);
        string tag = ordered ? "ol" : "ul";
        html.Append('<').Append(tag);
        if (ordered)
        {
            int number;
            if (int.TryParse(first.Groups[2].Value.TrimEnd('.', ')'), NumberStyles.None, CultureInfo.InvariantCulture, out number) && number != 1)
            {
                html.Append(" start=\"").Append(number.ToString(CultureInfo.InvariantCulture)).Append('"');
            }
        }
        html.Append('>');
        while (i < end)
        {
            // Blank lines between two items of the same list.
            int next = i;
            while (next < end && lines[next].Trim() == "") next++;
            Match m = next < end ? Item.Match(lines[next]) : Match.Empty;
            if (!m.Success || m.Groups[1].Length != indent || char.IsDigit(m.Groups[2].Value[0]) != ordered
                || lines[next].Length > MaxInlineLength)
            {
                break;
            }
            i = next;
            string item = m.Groups[3].Value.Trim();
            Match box = Regex.Match(item, @"^\[([ xX])\]\s+");
            html.Append("<li>");
            if (box.Success)
            {
                html.Append(box.Groups[1].Value == " " ? "\u2610 " : "\u2611 ");
                item = item.Substring(box.Length);
            }
            html.Append(Inline(item));
            for (i++; i < end; )
            {
                string line = lines[i];
                Match nested = Item.Match(line);
                int lineIndent = line.Length - line.TrimStart().Length;
                if (line.Length > MaxInlineLength)
                {
                    break;
                }
                if (line.Trim() == "" && i + 1 < end && lines[i + 1].Length - lines[i + 1].TrimStart().Length > indent && lines[i + 1].Trim() != "")
                {
                    i++; // A blank line inside an item.
                }
                else if (lineIndent > indent && Fence.IsMatch(line.TrimStart()))
                {
                    string fence = Fence.Match(line.TrimStart()).Groups[1].Value;
                    var code = new StringBuilder();
                    for (i++; i < end && !lines[i].TrimStart().StartsWith(fence); i++)
                    {
                        string codeLine = lines[i];
                        int strip = Math.Min(lineIndent, codeLine.Length - codeLine.TrimStart(' ').Length);
                        code.Append(codeLine.Substring(strip)).Append('\n');
                    }
                    i++;
                    html.Append("<pre><code>").Append(HtmlClipboard.Escape(code.ToString().TrimEnd('\n'))).Append("</code></pre>");
                }
                else if (nested.Success && nested.Groups[1].Length > indent && depth < MaxNesting)
                {
                    i = List(lines, i, end, html, depth + 1);
                }
                else if ((!nested.Success || nested.Groups[1].Length > indent) && line.Trim() != "" && lineIndent > indent)
                {
                    html.Append("<br>").Append(Inline(line.Trim()));
                    i++;
                }
                else
                {
                    break;
                }
            }
            html.Append("</li>");
        }
        html.Append("</").Append(tag).Append('>');
        return i;
    }

    static string[] Cells(string line)
    {
        string row = line.Trim();
        if (row.StartsWith("|")) row = row.Substring(1);
        if (row.EndsWith("|") && !row.EndsWith("\\|")) row = row.Substring(0, row.Length - 1);
        var cells = new List<string>();
        var cell = new StringBuilder();
        for (int i = 0; i < row.Length; i++)
        {
            if (row[i] == '\\' && i + 1 < row.Length && row[i + 1] == '|')
            {
                cell.Append('|');
                i++;
            }
            else if (row[i] == '|')
            {
                cells.Add(cell.ToString().Trim());
                cell.Clear();
            }
            else
            {
                cell.Append(row[i]);
            }
        }
        cells.Add(cell.ToString().Trim());
        return cells.ToArray();
    }

    // Like HtmlClipboard.Table, but the cells already contain HTML. The first row is the header.
    static string TableWithMarkup(List<string[]> rows)
    {
        int columns = rows[0].Length;
        var html = new StringBuilder("<table border=\"1\" cellspacing=\"0\" cellpadding=\"4\" style=\"border-collapse:collapse\">");
        for (int r = 0; r < rows.Count; r++)
        {
            string cell = r == 0 ? "th" : "td";
            html.Append("<tr>");
            for (int c = 0; c < columns; c++)
            {
                html.Append('<').Append(cell).Append('>').Append(c < rows[r].Length ? rows[r][c] : "").Append("</").Append(cell).Append('>');
            }
            html.Append("</tr>");
        }
        return html.Append("</table>").ToString();
    }

    // --- Within a line ----------------------------------------------------------------------------

    // Code and escaped characters are set aside first, so that nothing in them is read as Markdown.
    static string Inline(string text)
    {
        if (text.Length > MaxInlineLength || DateTime.UtcNow > deadline)
        {
            return HtmlClipboard.Escape(text);
        }
        var kept = new List<string>();
        Func<string, string> keep = delegate(string html)
        {
            kept.Add(html);
            return "\u0001" + (kept.Count - 1).ToString(CultureInfo.InvariantCulture) + "\u0002";
        };
        text = text.Replace("\u0001", "").Replace("\u0002", "");
        text = Regex.Replace(text, @"(`+)(.+?)\1", delegate(Match m)
        {
            return keep("<code>" + HtmlClipboard.Escape(m.Groups[2].Value.Trim()) + "</code>");
        });
        text = Regex.Replace(text, @"\\([\\`*_{}\[\]()#+\-.!|~<>&=])", delegate(Match m)
        {
            return keep(HtmlClipboard.Escape(m.Groups[1].Value));
        });
        text = Regex.Replace(text, @"<((?:https?|mailto):[^\s<>]+)>", delegate(Match m)
        {
            return keep(Link(m.Groups[1].Value, HtmlClipboard.Escape(m.Groups[1].Value)));
        });
        // Characters written as &copy; or &#169;
        text = Regex.Replace(text, @"&(?:#[0-9]{1,7}|#[xX][0-9a-fA-F]{1,6}|[A-Za-z][A-Za-z0-9]{1,31});", delegate(Match m)
        {
            string decoded = System.Net.WebUtility.HtmlDecode(m.Value);
            return decoded == m.Value || decoded == "\u0001" || decoded == "\u0002" ? m.Value : keep(HtmlClipboard.Escape(decoded));
        });
        text = HtmlClipboard.Escape(text);
        // Pictures are not loaded; their description becomes a link.
        text = Regex.Replace(text, @"(!?)\[([^\[\]]*)\]\(\s*((?:[^\s()]|\([^\s()]*\))+)(?:\s+&quot;.*?&quot;)?\s*\)", delegate(Match m)
        {
            string label = Emphasis(m.Groups[2].Value);
            if (m.Groups[1].Value == "!" && label == "")
            {
                label = "picture";
            }
            return keep(Link(System.Net.WebUtility.HtmlDecode(m.Groups[3].Value), label));
        });
        if (references != null && references.Count > 0)
        {
            text = Regex.Replace(text, @"(!?)\[([^\[\]]+)\](?:\[([^\[\]]*)\])?", delegate(Match m)
            {
                string address;
                string name = m.Groups[3].Length > 0 ? m.Groups[3].Value : m.Groups[2].Value;
                return references.TryGetValue(NameOf(name), out address) ? keep(Link(address, Emphasis(m.Groups[2].Value))) : m.Value;
            });
        }
        // Addresses that are just written in the text, without the punctuation after them
        text = Regex.Replace(text, @"(?<![\w/])https?://(?:(?!&(?:lt|gt|quot);)[^\s\u0001\u0002])+", delegate(Match m)
        {
            string address = m.Value.TrimEnd('.', ',', ':', ';', '!', '?', '*', '_', '~', '\'');
            while (address.EndsWith(")") && address.Split(')').Length > address.Split('(').Length)
            {
                address = address.Substring(0, address.Length - 1).TrimEnd('.', ',', ':', ';', '!', '?', '*', '_', '~', '\'');
            }
            return address.EndsWith("//") ? m.Value
                : keep(Link(System.Net.WebUtility.HtmlDecode(address), address)) + m.Value.Substring(address.Length);
        });
        text = Emphasis(text);
        // Set-aside parts can contain others, for example code in a link.
        for (int pass = 0; pass < 3 && text.IndexOf('\u0001') >= 0; pass++)
        {
            text = Regex.Replace(text, "\u0001(\\d+)\u0002", delegate(Match m)
            {
                int index = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                return index < kept.Count ? kept[index] : "";
            });
        }
        return text;
    }

    // If emphasis that spans other emphasis would give wrongly nested tags, it is only applied where
    // it contains no other tags.
    static string Emphasis(string text)
    {
        string result = Emphasis(text, ".+?");
        return WellNested(result) ? result : Emphasis(text, "[^<]+?");
    }

    static string Emphasis(string text, string content)
    {
        text = Regex.Replace(text, @"(\*\*\*|___)(?=\S)(" + content + @")(?<=\S)\1", "<strong><em>$2</em></strong>");
        text = Regex.Replace(text, @"(\*\*|__)(?=\S)(.+?)(?<=\S)\1", "<strong>$2</strong>");
        text = Regex.Replace(text, @"(?<![\w*])\*(?=[^\s*])(" + content + @")(?<=[^\s*])\*(?!\*)", "<em>$1</em>");
        text = Regex.Replace(text, @"(?<![\w_])_(?=[^\s_])(" + content + @")(?<=[^\s_])_(?![\w_])", "<em>$1</em>");
        return Regex.Replace(text, @"~~(?=\S)(" + content + @")(?<=\S)~~", "<s>$1</s>");
    }

    static bool WellNested(string html)
    {
        var open = new Stack<string>();
        foreach (Match tag in Regex.Matches(html, "<(/?)(strong|em|s)>"))
        {
            if (tag.Groups[1].Value == "")
            {
                open.Push(tag.Groups[2].Value);
            }
            else if (open.Count == 0 || open.Pop() != tag.Groups[2].Value)
            {
                return false;
            }
        }
        return open.Count == 0;
    }

    // Only web and mail addresses, and addresses relative to the file, become links.
    static string Link(string address, string label)
    {
        Uri uri;
        bool absolute = Uri.TryCreate(address, UriKind.Absolute, out uri);
        bool safe = absolute ? uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeMailto
            : !address.Contains(":") && Uri.IsWellFormedUriString(address, UriKind.Relative);
        return safe ? "<a href=\"" + HtmlClipboard.Escape(address) + "\">" + label + "</a>" : label;
    }
}
