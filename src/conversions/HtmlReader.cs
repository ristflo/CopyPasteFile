// Reads HTML copied in a browser, Word, Outlook or OneNote, to turn it into Markdown or a table.
//
// It reads the tags one after the other, without building a document, in time proportional to the
// length, and with limits for the size of the result. Scripts, styles and comments are left out.
// Nothing is loaded. A web page can put any HTML on the clipboard, so nothing in it is trusted.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

class HtmlToken
{
    internal bool IsTag, IsEnd;
    internal string Name = "", Text = "";
    internal Dictionary<string, string> Attributes;

    internal string Attribute(string name)
    {
        string value;
        return Attributes != null && Attributes.TryGetValue(name, out value) ? value : null;
    }
}

static class HtmlReader
{
    const int MaxCells = 1000000, MaxOutput = 32 << 20;

    // The part of "HTML Format" data that was selected, or null if the data is not valid.
    internal static string Fragment(byte[] data)
    {
        if (data == null || !ClipboardFormat.StartsWith(data, "Version:"))
        {
            return null;
        }
        string header = Encoding.ASCII.GetString(data, 0, Math.Min(data.Length, 1024));
        int start = Offset(header, "StartFragment"), end = Offset(header, "EndFragment");
        if (start < 0 || end > data.Length || end <= start)
        {
            return null;
        }
        string html = Encoding.UTF8.GetString(data, start, end - start);
        return html.Trim() == "" ? null : html;
    }

    internal static int Offset(string header, string key)
    {
        Match m = Regex.Match(header, "^" + key + @":(-?\d{1,10})\r?$", RegexOptions.Multiline);
        long value;
        return m.Success && long.TryParse(m.Groups[1].Value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value)
            && value >= 0 && value <= int.MaxValue ? (int)value : -1;
    }

    // False if the HTML has no visible text, for example for a copied picture.
    internal static bool HasText(string html)
    {
        return html != null && Tokens(html).Any(delegate(HtmlToken t) { return !t.IsTag && Visible(t.Text); });
    }

    static bool Visible(string text)
    {
        return text.Trim().Trim('\u00a0') != "";
    }

    // True if the first table holds text and nearly all of the text is in it, as when cells are copied.
    internal static bool FirstTableIsMain(string html)
    {
        long inside = 0, outside = 0;
        int depth = 0;
        bool done = false;
        foreach (HtmlToken token in Tokens(html))
        {
            if (token.IsTag && token.Name == "table" && !done)
            {
                depth = Math.Max(0, depth + (token.IsEnd ? -1 : 1));
                done = depth == 0 && token.IsEnd;
            }
            else if (!token.IsTag)
            {
                int length = token.Text.Trim().Trim('\u00a0').Length;
                if (depth > 0) inside += length; else outside += length;
            }
        }
        return inside > 0 && outside * 4 <= inside;
    }

    // --- Tokens -------------------------------------------------------------------------------------

    internal static IEnumerable<HtmlToken> Tokens(string html)
    {
        int i = 0;
        // Where no further quote of each kind exists, so that unclosed quotes are searched for only once.
        int noDouble = int.MaxValue, noSingle = int.MaxValue;
        while (i < html.Length)
        {
            int open = html.IndexOf('<', i);
            if (open < 0)
            {
                yield return new HtmlToken { Text = WebUtility.HtmlDecode(html.Substring(i)) };
                yield break;
            }
            if (open > i)
            {
                yield return new HtmlToken { Text = WebUtility.HtmlDecode(html.Substring(i, open - i)) };
            }
            if (string.CompareOrdinal(html, open, "<!--", 0, 4) == 0)
            {
                int close = html.IndexOf("-->", open + 4, StringComparison.Ordinal);
                i = close < 0 ? html.Length : close + 3;
                continue;
            }
            int end = TagEnd(html, open, ref noDouble, ref noSingle);
            if (end < 0)
            {
                yield return new HtmlToken { Text = html.Substring(open) };
                yield break;
            }
            string inside = html.Substring(open + 1, end - open - 1);
            i = end + 1;
            bool isEnd = inside.StartsWith("/");
            string rest = isEnd ? inside.Substring(1) : inside;
            int nameEnd = 0;
            while (nameEnd < rest.Length && (char.IsLetterOrDigit(rest[nameEnd]) || rest[nameEnd] == ':' || rest[nameEnd] == '-')) nameEnd++;
            if (nameEnd == 0)
            {
                continue; // <!DOCTYPE>, <?xml?> and the like.
            }
            string name = rest.Substring(0, nameEnd).ToLowerInvariant();
            if (!isEnd && (name == "script" || name == "style" || name == "title" || name == "head" || name == "template"))
            {
                int close = html.IndexOf("</" + name, i, StringComparison.OrdinalIgnoreCase);
                int after = close < 0 ? -1 : html.IndexOf('>', close);
                i = after < 0 ? html.Length : after + 1;
                continue;
            }
            yield return new HtmlToken { IsTag = true, IsEnd = isEnd, Name = name, Attributes = isEnd ? null : Attributes(rest.Substring(nameEnd)) };
        }
    }

    // The positions of the content of the body, or of the whole text if there is no body. Skips comments, scripts and
    // styles, in which a tag is only text.
    internal static void Body(string html, out int start, out int end)
    {
        start = 0;
        end = html.Length;
        int noDouble = int.MaxValue, noSingle = int.MaxValue;
        bool found = false;
        for (int i = html.IndexOf('<'); i >= 0 && i < html.Length; i = html.IndexOf('<', i))
        {
            if (string.CompareOrdinal(html, i, "<!--", 0, 4) == 0)
            {
                i = html.IndexOf("-->", i + 4, StringComparison.Ordinal);
                if (i < 0) return;
                continue;
            }
            int close = TagEnd(html, i, ref noDouble, ref noSingle);
            if (close < 0) return;
            string name = Regex.Match(html.Substring(i + 1, Math.Min(close - i - 1, 10)), @"^/?[a-zA-Z][a-zA-Z0-9:-]*").Value.ToLowerInvariant();
            if (name == "script" || name == "style")
            {
                close = html.IndexOf("</" + name, close, StringComparison.OrdinalIgnoreCase);
                if (close < 0) return;
            }
            else if (name == "body" && !found)
            {
                start = close + 1;
                found = true;
            }
            else if (name == "/body" && found)
            {
                end = i;
            }
            i = name == "script" || name == "style" ? close : close + 1;
        }
    }

    // The position of the > that ends the tag, which can be inside a quoted value. Returns -1 if there is none.
    static int TagEnd(string html, int open, ref int noDouble, ref int noSingle)
    {
        for (int j = open + 1; j < html.Length; j++)
        {
            char c = html[j];
            if (c == '>')
            {
                return j;
            }
            if ((c == '"' || c == '\'') && PreviousIsEquals(html, j, open))
            {
                int limit = c == '"' ? noDouble : noSingle;
                int close = j + 1 >= limit ? -1 : html.IndexOf(c, j + 1);
                if (close < 0)
                {
                    if (c == '"') noDouble = Math.Min(noDouble, j + 1); else noSingle = Math.Min(noSingle, j + 1);
                    return html.IndexOf('>', j); // An unclosed quote: end at the next >.
                }
                j = close;
            }
        }
        return -1;
    }

    static bool PreviousIsEquals(string html, int j, int open)
    {
        int k = j - 1;
        while (k > open && char.IsWhiteSpace(html[k])) k--;
        return k > open && html[k] == '=';
    }

    static Dictionary<string, string> Attributes(string text)
    {
        var attributes = new Dictionary<string, string>();
        int i = 0;
        while (i < text.Length)
        {
            while (i < text.Length && (char.IsWhiteSpace(text[i]) || text[i] == '/')) i++;
            int start = i;
            while (i < text.Length && !char.IsWhiteSpace(text[i]) && text[i] != '=' && text[i] != '/') i++;
            if (i == start)
            {
                i++;
                continue;
            }
            string key = text.Substring(start, i - start).ToLowerInvariant();
            while (i < text.Length && char.IsWhiteSpace(text[i])) i++;
            string value = "";
            if (i < text.Length && text[i] == '=')
            {
                i++;
                while (i < text.Length && char.IsWhiteSpace(text[i])) i++;
                if (i < text.Length && (text[i] == '"' || text[i] == '\''))
                {
                    int close = text.IndexOf(text[i], i + 1);
                    if (close < 0) close = text.Length;
                    value = text.Substring(i + 1, close - i - 1);
                    i = close + 1;
                }
                else
                {
                    start = i;
                    while (i < text.Length && !char.IsWhiteSpace(text[i])) i++;
                    value = text.Substring(start, i - start);
                }
            }
            if (!attributes.ContainsKey(key))
            {
                attributes.Add(key, WebUtility.HtmlDecode(value));
            }
        }
        return attributes;
    }

    static int Span(string value)
    {
        int n;
        return int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out n) && n > 1 ? Math.Min(n, 1000) : 1;
    }

    // --- Tables -------------------------------------------------------------------------------------

    // Places cells in rows and columns. A cell spanning several columns or rows is followed by empty ones.
    sealed class TableBuilder
    {
        readonly List<List<string>> rows = new List<List<string>>();
        readonly Dictionary<int, int> spans = new Dictionary<int, int>(); // Column, and how many more rows a cell covers.
        List<string> row;
        int cells, colspan = 1, rowspan = 1;

        internal bool Full { get { return cells > MaxCells; } }

        internal void StartRow()
        {
            EndRow();
            row = new List<string>();
            rows.Add(row);
        }

        // A cell from above that reaches into a row which ends before its column is used up all the same.
        internal void EndRow()
        {
            if (row == null)
            {
                return;
            }
            foreach (int column in spans.Keys.Where(delegate(int k) { return k >= row.Count; }).ToList())
            {
                Use(column);
            }
            row = null;
        }

        internal void StartCell(int columns, int rowsDown)
        {
            if (row == null) StartRow();
            while (!Full && spans.ContainsKey(row.Count))
            {
                Use(row.Count);
                row.Add("");
            }
            colspan = columns;
            rowspan = rowsDown;
        }

        internal void EndCell(string text)
        {
            if (row == null || Full)
            {
                return;
            }
            for (int c = 0; c < colspan; c++)
            {
                if (rowspan > 1) spans[row.Count] = rowspan - 1;
                row.Add(c == 0 ? text : "");
                cells++;
            }
            colspan = rowspan = 1;
        }

        void Use(int column)
        {
            int left = spans[column] - 1;
            if (left > 0) spans[column] = left; else spans.Remove(column);
            cells++;
        }

        internal List<string[]> Result()
        {
            EndRow();
            List<string[]> result = rows.Where(delegate(List<string> r) { return r.Count > 0; })
                .Select(delegate(List<string> r) { return r.ToArray(); }).ToList();
            return result.Count == 0 || Full ? null : result;
        }
    }

    // The cells of the first table. Returns null if there is none, or if it is too large.
    internal static List<string[]> FirstTable(string html)
    {
        var table = new TableBuilder();
        StringBuilder cell = null;
        int depth = 0;
        foreach (HtmlToken token in Tokens(html))
        {
            if (token.IsTag && token.Name == "table")
            {
                if (!token.IsEnd) depth++;
                else if (depth > 0 && --depth == 0) break;
                if (cell != null) cell.Append(' ');
                continue;
            }
            if (depth == 0)
            {
                continue;
            }
            if (depth > 1)
            {
                // A table inside a cell only adds its text.
                if (cell != null) cell.Append(!token.IsTag ? token.Text : token.Name == "td" || token.Name == "th" || token.Name == "tr" ? " " : "");
            }
            else if (token.IsTag && token.Name == "tr")
            {
                if (cell != null) { table.EndCell(Clean(cell)); cell = null; }
                if (token.IsEnd) table.EndRow(); else table.StartRow();
            }
            else if (token.IsTag && (token.Name == "td" || token.Name == "th"))
            {
                if (cell != null) { table.EndCell(Clean(cell)); cell = null; }
                if (!token.IsEnd)
                {
                    table.StartCell(Span(token.Attribute("colspan")), Span(token.Attribute("rowspan")));
                    cell = new StringBuilder();
                }
            }
            else if (cell != null && token.IsTag && (token.Name == "br" || (token.IsEnd && (token.Name == "p" || token.Name == "div"))))
            {
                cell.Append('\n');
            }
            else if (cell != null && !token.IsTag)
            {
                cell.Append(token.Text);
            }
            if (table.Full || (cell != null && cell.Length > MaxOutput))
            {
                return null;
            }
        }
        if (cell != null) table.EndCell(Clean(cell));
        return table.Result();
    }

    // Spaces become one space and line breaks one line break, without spaces around them.
    static string Clean(StringBuilder cell)
    {
        var text = new StringBuilder(cell.Length);
        bool space = false, line = false;
        for (int k = 0; k < cell.Length; k++)
        {
            char c = cell[k];
            if (c == '\n') line = true;
            else if (c == ' ' || c == '\t' || c == '\r' || c == '\f' || c == '\u00a0') space = true;
            else
            {
                if (text.Length > 0 && (line || space)) text.Append(line ? '\n' : ' ');
                text.Append(c);
                space = line = false;
            }
        }
        return text.ToString();
    }

    // --- Markdown -----------------------------------------------------------------------------------

    internal static string ToMarkdown(string html)
    {
        var writer = new MarkdownWriter();
        foreach (HtmlToken token in Tokens(html))
        {
            writer.Add(token);
            writer.CheckSize();
        }
        string text = writer.Result();
        writer.CheckSize();
        return text;
    }

    sealed class MarkdownWriter
    {
        // An emphasis marker that has been written and waits for its end.
        sealed class Mark
        {
            internal StringBuilder Target;
            internal int Position;
            internal string Text;
        }

        readonly Stack<StringBuilder> quotes = new Stack<StringBuilder>();
        readonly Stack<int> lists = new Stack<int>(); // -1 for bullets, otherwise the next number.
        readonly List<int> indents = new List<int>(); // For each list, how far the text of its items is indented.
        readonly Stack<string> links = new Stack<string>();
        readonly List<Mark> marks = new List<Mark>();
        StringBuilder output = new StringBuilder();
        TableBuilder table;
        StringBuilder cell;
        int pre, code, skip, tables, written;
        Mark codeStart, preStart; // The content of the code that is open
        bool continueItem; // Text after a nested list starts a new paragraph of the item above.

        bool Full { get { return written > MaxOutput || (table != null && table.Full); } }

        // A part of the text would look like all of it.
        internal void CheckSize()
        {
            if (Full) throw new InvalidDataException("The copied text is too large for Markdown. Copy a smaller part of it.");
        }

        internal void Add(HtmlToken token)
        {
            if (!token.IsTag)
            {
                Text(token.Text);
                return;
            }
            string name = token.Name;
            bool end = token.IsEnd;
            if (name == "select" || name == "button")
            {
                skip = Math.Max(0, skip + (end ? -1 : 1));
                return;
            }
            if (skip > 0)
            {
                return;
            }
            if (tables > 1 && name != "table")
            {
                // A table inside a cell only adds its text.
                if (name == "td" || name == "th" || name == "tr" || name == "br") Write(" ");
                return;
            }
            switch (name)
            {
                case "h1": case "h2": case "h3": case "h4": case "h5": case "h6":
                    if (cell != null) { Write(" "); break; }
                    Block();
                    if (!end) Write(new string('#', name[1] - '0') + " ");
                    break;
                case "p": case "div": case "section": case "article": case "header": case "footer":
                    if (cell != null) Write(" ");
                    else if (lists.Count > 0) { if (!end && !AtItemStart()) { Block(); Write(Indent()); } }
                    else Block();
                    break;
                case "br":
                    if (pre > 0) Write("\n");
                    else if (cell != null) Write(" ");
                    else Write("\\\n" + Indent());
                    break;
                case "hr": if (cell == null) { Block(); Write("---"); Block(); } break;
                case "strong": case "b": Emphasis("**", end); break;
                case "em": case "i": Emphasis("*", end); break;
                case "s": case "del": case "strike": Emphasis("~~", end); break;
                case "code":
                    if (pre > 0 || (end ? code == 0 : code > 0)) break;
                    code += end ? -1 : 1;
                    Write("`");
                    if (!end) codeStart = new Mark { Target = cell ?? output, Position = (cell ?? output).Length, Text = "`" };
                    else FenceCode();
                    break;
                case "pre":
                    if (cell != null) break;
                    if (end)
                    {
                        if (pre > 0 && --pre == 0)
                        {
                            if (output.Length > 0 && output[output.Length - 1] != '\n') output.Append('\n');
                            Write(FencePre());
                            Block();
                        }
                    }
                    else if (pre++ == 0)
                    {
                        Block();
                        Write("```\n");
                        preStart = new Mark { Target = output, Position = output.Length, Text = "```\n" };
                    }
                    break;
                case "a":
                    if (end)
                    {
                        string href = links.Count > 0 ? links.Pop() : null;
                        if (href != null) Write("](" + InCell(href) + ")");
                    }
                    else
                    {
                        string href = pre > 0 || code > 0 ? null : SafeAddress(token.Attribute("href"));
                        links.Push(href);
                        if (href != null) Write("[");
                    }
                    break;
                case "img":
                    if (!end && pre == 0 && code == 0)
                    {
                        string alt = (token.Attribute("alt") ?? "").Replace("[", "").Replace("]", "").Trim();
                        string src = SafeAddress(token.Attribute("src"));
                        if (src != null && src.StartsWith("http", StringComparison.OrdinalIgnoreCase)) Write("![" + EscapeText(alt) + "](" + InCell(src) + ")");
                        else if (alt != "") Write(EscapeText(alt));
                    }
                    break;
                case "ul": case "ol":
                    if (cell != null) { Write(" "); break; }
                    if (end)
                    {
                        if (lists.Count > 0) { lists.Pop(); indents.RemoveAt(indents.Count - 1); }
                        continueItem = false;
                        if (lists.Count == 0) Block();
                        else { Line(); continueItem = true; }
                    }
                    else { continueItem = false; Line(); if (lists.Count < 32) { lists.Push(name == "ol" ? FirstNumber(token) : -1); indents.Add(3); } }
                    break;
                case "li":
                    if (cell != null) { Write(" "); break; }
                    if (!end)
                    {
                        continueItem = false;
                        Line();
                        int number = lists.Count == 0 ? -1 : lists.Pop();
                        string marker = number < 0 ? "- " : number.ToString(CultureInfo.InvariantCulture) + ". ";
                        if (indents.Count > lists.Count) indents.RemoveAt(indents.Count - 1);
                        lists.Push(number < 0 ? -1 : number + 1);
                        Write(new string(' ', indents.Sum()) + marker);
                        indents.Add(Math.Max(3, marker.Length)); // What follows has to start below the text.
                    }
                    break;
                case "blockquote":
                    if (cell != null) { Write(" "); break; }
                    if (end)
                    {
                        if (quotes.Count > 0)
                        {
                            string inner = output.ToString().Trim('\n');
                            output = quotes.Pop();
                            Block();
                            string[] lines = inner.Split('\n');
                            written += 2 * lines.Length; // The text itself was counted when it was written.
                            output.Append(string.Join("\n", lines.Select(delegate(string l) { return l == "" ? ">" : "> " + l; }).ToArray()));
                            Block();
                        }
                    }
                    else if (quotes.Count < 16)
                    {
                        Block();
                        quotes.Push(output);
                        output = new StringBuilder();
                    }
                    break;
                case "table":
                    if (end)
                    {
                        if (tables == 1) { tables = 0; EndCell(); WriteTable(); }
                        else if (tables > 1) { tables--; Write(" "); }
                    }
                    else if (tables++ == 0) { Block(); table = new TableBuilder(); }
                    else Write(" ");
                    break;
                case "tr":
                    if (table != null) { EndCell(); if (end) table.EndRow(); else table.StartRow(); }
                    break;
                case "td": case "th":
                    if (table != null)
                    {
                        EndCell();
                        if (!end)
                        {
                            table.StartCell(Span(token.Attribute("colspan")), Span(token.Attribute("rowspan")));
                            cell = new StringBuilder();
                        }
                    }
                    break;
            }
        }

        static int FirstNumber(HtmlToken list)
        {
            int number;
            return int.TryParse(list.Attribute("start"), NumberStyles.None, CultureInfo.InvariantCulture, out number)
                && number < 100000000 ? number : 1;
        }

        static int LongestBackticks(string text)
        {
            int longest = 0, run = 0;
            foreach (char c in text)
            {
                run = c == '`' ? run + 1 : 0;
                longest = Math.Max(longest, run);
            }
            return longest;
        }

        static bool IsIntact(Mark start)
        {
            int at = start == null ? -1 : start.Position - start.Text.Length;
            return at >= 0 && start.Position <= start.Target.Length && start.Target.ToString(at, start.Text.Length) == start.Text;
        }

        // Code that contains backticks needs more of them around it.
        void FenceCode()
        {
            StringBuilder target = cell ?? output;
            if (!IsIntact(codeStart) || codeStart.Target != target || codeStart.Position >= target.Length)
            {
                return;
            }
            int longest = LongestBackticks(target.ToString(codeStart.Position, target.Length - 1 - codeStart.Position));
            if (longest > 0)
            {
                string more = new string('`', longest);
                target.Append(more).Insert(target.Length - longest - 1, " ");
                target.Insert(codeStart.Position, more + " ");
            }
        }

        // Returns the line that ends the block, and makes the one that starts it as long.
        string FencePre()
        {
            if (!IsIntact(preStart) || preStart.Target != output)
            {
                return "```";
            }
            int longest = LongestBackticks(output.ToString(preStart.Position, output.Length - preStart.Position));
            string fence = new string('`', Math.Max(3, longest + 1));
            output.Insert(preStart.Position - 1, fence.Substring(3));
            return fence;
        }

        // Markers go around the text, not around spaces, and are left out around nothing.
        void Emphasis(string marker, bool end)
        {
            if (pre > 0 || code > 0)
            {
                return;
            }
            StringBuilder target = cell ?? output;
            if (!end)
            {
                // Deeper emphasis is left out, so that each end tag looks at a few markers only.
                if (marks.Count >= 64) return;
                Write(marker);
                marks.Add(new Mark { Target = target, Position = target.Length, Text = marker });
                return;
            }
            int index = marks.FindLastIndex(delegate(Mark m) { return m.Text == marker && m.Target == target; });
            if (index < 0)
            {
                return;
            }
            Mark mark = marks[index];
            marks.RemoveRange(index, marks.Count - index);
            int markerStart = mark.Position - marker.Length;
            if (mark.Position > target.Length || markerStart < 0 || target.ToString(markerStart, marker.Length) != marker)
            {
                return; // The text has changed in between, for example by a quote.
            }
            string content = target.ToString(mark.Position, target.Length - mark.Position);
            int first = -1, last = -1;
            bool block = false;
            for (int k = 0; k < content.Length; k++)
            {
                if (content[k] == '\n' && !Escaped(content, k)) block = true; // A heading, list or table inside.
                if (!char.IsWhiteSpace(content[k])) { if (first < 0) first = k; last = k; }
            }
            if (first < 0 || block)
            {
                target.Remove(markerStart, marker.Length);
                return;
            }
            if (first > 0)
            {
                target.Remove(markerStart, marker.Length);
                target.Insert(markerStart + first, marker);
            }
            // The end marker goes after the text, and before the \ of a line break at its end.
            int textEnd = last + 1;
            if (Escaped(content, textEnd) && content.IndexOf('\n', textEnd) >= 0) textEnd--;
            target.Insert(mark.Position + textEnd, marker);
        }

        // True if an odd number of backslashes comes right before the position.
        static bool Escaped(string text, int position)
        {
            int count = 0;
            while (position - count > 0 && text[position - count - 1] == '\\') count++;
            return count % 2 == 1;
        }

        string InCell(string text)
        {
            return cell != null ? text.Replace("|", "\\|") : text;
        }

        static string EscapeText(string text)
        {
            return Regex.Replace(text, @"[\\`*_\[\]<>~|]|&(?=#?\w+;)", @"\$0");
        }

        // Text at the start of a line must not look like a heading, a list or a rule.
        string EscapeStart(string text)
        {
            int k = output.Length;
            while (k > 0 && output[k - 1] != '\n')
            {
                if (output.Length - k == 256) return text;
                k--;
            }
            Match line = Regex.Match(output.ToString(k, output.Length - k), @"^\s*(?:(?:-|\d+\.)\s+)?(\d{0,9})$");
            if (!line.Success)
            {
                return text;
            }
            if (line.Groups[1].Length > 0)
            {
                return text[0] == '.' || text[0] == ')' ? "\\" + text : text; // The number came just before.
            }
            text = Regex.Replace(text, @"^(\d{1,9})([.)])(?=\s|$)", @"$1\$2");
            return Regex.Replace(text, @"^(#{1,6}(?=\s|$)|[-+](?=\s|$)|-{2,}|={2,})", @"\$1");
        }

        void Text(string text)
        {
            if (skip > 0)
            {
                return;
            }
            if (pre > 0)
            {
                Write(text);
                return;
            }
            text = Regex.Replace(text.Replace('\u00a0', ' '), @"\s+", " ");
            StringBuilder target = cell ?? output;
            if (target.Length == 0 || char.IsWhiteSpace(target[target.Length - 1]))
            {
                text = text.TrimStart();
            }
            if (text == "")
            {
                return;
            }
            if (code > 0) Write(InCell(text));
            else Write(cell == null ? EscapeStart(EscapeText(text)) : EscapeText(text));
        }

        void Write(string text)
        {
            if (Full)
            {
                return;
            }
            if (continueItem && cell == null && text.Trim() != "")
            {
                continueItem = false;
                Block();
                output.Append(Indent());
            }
            written += text.Length;
            (cell ?? output).Append(text);
        }

        string Indent()
        {
            return new string(' ', indents.Sum());
        }

        // True if the line so far is only the marker of a list item.
        bool AtItemStart()
        {
            int k = output.Length;
            while (k > 0 && output[k - 1] != '\n' && output.Length - k < 64) k--;
            return Regex.IsMatch(output.ToString(k, output.Length - k), @"^\s*(-|\d+\.)\s*$");
        }

        // Ends the line, for list items.
        void Line()
        {
            if (cell != null) return;
            TrimSpaces();
            if (output.Length > 0 && output[output.Length - 1] != '\n') output.Append('\n');
        }

        // An empty line between blocks.
        void Block()
        {
            if (cell != null) return;
            TrimSpaces();
            if (output.Length == 0) return;
            if (output[output.Length - 1] != '\n') output.Append('\n');
            if (output.Length < 2 || output[output.Length - 2] != '\n') output.Append('\n');
        }

        void TrimSpaces()
        {
            int length = output.Length;
            while (length > 0 && output[length - 1] == ' ') length--;
            output.Length = length;
        }

        void EndCell()
        {
            if (cell != null && table != null)
            {
                table.EndCell(cell.ToString().Trim().Replace("\n", " "));
            }
            cell = null;
        }

        void WriteTable()
        {
            List<string[]> rows = table.Result();
            table = null;
            if (rows != null)
            {
                // The cells are already Markdown, so only the layout is added here.
                int columns = rows.Max(delegate(string[] r) { return r.Length; });
                var text = new StringBuilder();
                for (int r = 0; r < rows.Count; r++)
                {
                    if (text.Length > MaxOutput) { written = text.Length; return; } // See CheckSize
                    text.Append('|');
                    for (int c = 0; c < columns; c++) text.Append(' ').Append(c < rows[r].Length ? rows[r][c] : "").Append(" |");
                    text.Append('\n');
                    if (r == 0) text.Append('|').Append(string.Concat(Enumerable.Repeat(" --- |", columns))).Append('\n');
                }
                Write(text.ToString());
            }
            Block();
        }

        internal string Result()
        {
            while (quotes.Count > 0)
            {
                string inner = output.ToString();
                output = quotes.Pop();
                output.Append(inner);
            }
            if (table != null)
            {
                EndCell();
                WriteTable();
            }
            return Tidy(output.ToString()).Trim('\n', ' ') + "\n";
        }

        // Without spaces at the ends of lines and with one empty line at most, except in code. In other text, backticks have
        // a \ before them, so a line of them is always the start or the end of code.
        static string Tidy(string markdown)
        {
            var text = new StringBuilder(markdown.Length);
            string fence = null;
            bool empty = false;
            foreach (string line in markdown.Split('\n'))
            {
                Match mark = Regex.Match(line, "^(?:> ?)*(`{3,})$");
                bool isFence = mark.Success && (fence == null || mark.Groups[1].Value == fence);
                string tidy = fence == null ? line.TrimEnd(' ', '\t') : line;
                if (isFence)
                {
                    fence = fence == null ? mark.Groups[1].Value : null;
                }
                if (tidy != "" || !empty || fence != null)
                {
                    text.Append(tidy).Append('\n');
                }
                empty = tidy == "" && fence == null;
            }
            return text.ToString();
        }
    }

    // Only web and mail addresses, and addresses without a scheme, are kept.
    static string SafeAddress(string address)
    {
        if (string.IsNullOrWhiteSpace(address))
        {
            return null;
        }
        address = address.Trim();
        Uri uri;
        if (Uri.TryCreate(address, UriKind.Absolute, out uri))
        {
            return uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeMailto
                ? Escape(address) : null;
        }
        return address.Contains(":") || address.StartsWith("#") ? null : Escape(address);
    }

    static string Escape(string address)
    {
        return address.Replace(" ", "%20").Replace("(", "%28").Replace(")", "%29").Replace("<", "%3C").Replace(">", "%3E");
    }
}
