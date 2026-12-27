using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security;
using System.Text;
using System.Text.RegularExpressions;

static class DelimitedTable
{
    const int MaxCells = 1000000;
    const int MaxXmlLength = 64000000;

    // Rows of fields. A field in quotes can contain separators, line breaks and doubled quotes.
    internal static List<string[]> Split(string text, char separator, int maxRows = int.MaxValue)
    {
        var rows = new List<string[]>();
        var row = new List<string>();
        char[] delimiters = { separator, '\r', '\n' };
        int cells = 0;
        int i = 0;
        while (i < text.Length && rows.Count < maxRows)
        {
            int end = 0;
            string field = text[i] == '"' ? Quoted(text, i, separator, out end) : null;
            if (field == null)
            {
                end = text.IndexOfAny(delimiters, i);
                end = end < 0 ? text.Length : end;
                field = text.Substring(i, end - i);
            }
            else
            {
                end = i + end;
            }
            AddField(row, field, ref cells);
            i = end;
            if (i < text.Length && text[i] == separator)
            {
                i++;
                if (i < text.Length)
                {
                    continue;
                }
                AddField(row, "", ref cells); // The text ends with a separator.
            }
            else if (i < text.Length)
            {
                i += text[i] == '\r' && i + 1 < text.Length && text[i + 1] == '\n' ? 2 : 1;
            }
            rows.Add(row.ToArray());
            row.Clear();
        }
        return rows;
    }

    static void AddField(List<string> row, string field, ref int cells)
    {
        if (++cells > MaxCells)
        {
            throw new InvalidDataException("The table contains more than one million cells.");
        }
        row.Add(field);
    }

    // Returns null if the quote is just a character, as in "A" is a letter.
    static string Quoted(string text, int start, char separator, out int length)
    {
        length = 0;
        var field = new StringBuilder();
        for (int i = start + 1; i < text.Length; i++)
        {
            if (text[i] != '"')
            {
                field.Append(text[i]);
            }
            else if (i + 1 < text.Length && text[i + 1] == '"')
            {
                field.Append('"');
                i++;
            }
            else
            {
                length = i + 1 - start;
                return i + 1 == text.Length || text[i + 1] == separator || text[i + 1] == '\r' || text[i + 1] == '\n'
                    ? field.ToString() : null;
            }
        }
        return null;
    }

    internal static List<string[]> ReadCsv(string text, out char separator, bool tabSeparated = false)
    {
        // Excel's own way to name the separator in the file.
        Match named = Regex.Match(text, @"^sep=(.)\r?\n", RegexOptions.IgnoreCase);
        if (named.Success)
        {
            separator = named.Groups[1].Value[0];
            return Split(text.Substring(named.Length), separator);
        }
        if (tabSeparated || text.Length == 0)
        {
            separator = tabSeparated ? '\t' : ',';
            return Split(text, separator);
        }
        char[] candidates = { ',', ';', '\t' };
        List<List<string[]>> samples = candidates.Select(delegate(char c) { return Split(text, c, 50); }).ToList();
        // How many rows have as many fields as the first one. None if it splits quoted fields.
        List<int> alike = samples.ConvertAll(delegate(List<string[]> sample)
        {
            int fields = sample[0].Length;
            return fields == 1 || sample.Exists(delegate(string[] r) { return r.Any(IsBrokenQuote); })
                ? 0 : sample.Count(delegate(string[] r) { return r.Length == fields; });
        });
        // A comma can also be the decimal sign, as in 1,5;2,5, or belong to a text, as in Miller, Ann;5.
        for (int i = 1; i < candidates.Length; i++)
        {
            if (alike[i] > 0 && alike[i] >= alike[0] && samples[i].TrueForAll(delegate(string[] r) { return r.All(HasNoSeparatingComma); }))
            {
                separator = candidates[i];
                return Split(text, separator);
            }
        }
        // Otherwise the one that splits the most rows into the same number of fields.
        separator = ',';
        int best = 0;
        for (int i = 0; i < candidates.Length; i++)
        {
            int score = alike[i] == 0 ? 0 : alike[i] * 1000 + Math.Min(samples[i][0].Length, 999);
            if (score > best)
            {
                best = score;
                separator = candidates[i];
            }
        }
        return Split(text, separator);
    }

    static bool IsBrokenQuote(string field)
    {
        return field.StartsWith("\"");
    }

    static bool HasNoSeparatingComma(string field)
    {
        return field.IndexOf(',') < 0 || !Regex.IsMatch(field, @",(?!\s)")
            || Regex.IsMatch(field, @"^[^0-9,]*[0-9][0-9.' ]*,[0-9]+[^0-9,]*\z");
    }

    internal static string ToCsv(List<string[]> rows, string separator)
    {
        var csv = new StringBuilder();
        foreach (string[] row in rows)
        {
            csv.Append(string.Join(separator, row.Select(delegate(string field)
            {
                bool quote = field.Contains(separator) || field.IndexOfAny(new[] { '"', '\r', '\n' }) >= 0 || field != field.Trim();
                return quote ? "\"" + field.Replace("\"", "\"\"") + "\"" : field;
            }))).Append("\r\n");
        }
        return csv.ToString();
    }

    internal static string ToXmlSpreadsheet(List<string[]> rows, bool decimalComma)
    {
        if (rows.Count == 0)
        {
            throw new InvalidDataException("The table has no rows.");
        }
        var xml = new StringBuilder("<?xml version=\"1.0\"?>\r\n<?mso-application progid=\"Excel.Sheet\"?>\r\n"
            + "<Workbook xmlns=\"urn:schemas-microsoft-com:office:spreadsheet\" xmlns:ss=\"urn:schemas-microsoft-com:office:spreadsheet\">"
            + "<Styles><Style ss:ID=\"Default\"/><Style ss:ID=\"Date\"><NumberFormat ss:Format=\"Short Date\"/></Style></Styles>"
            + "<Worksheet ss:Name=\"Sheet1\">");
        xml.Append("<Table ss:ExpandedColumnCount=\"" + rows.Max(delegate(string[] r) { return r.Length; })
            + "\" ss:ExpandedRowCount=\"" + rows.Count + "\">");
        foreach (string[] row in rows)
        {
            xml.Append("<Row>");
            foreach (string field in row)
            {
                AppendCell(xml, field, decimalComma);
                CheckLength(xml);
            }
            xml.Append("</Row>");
        }
        xml.Append("</Table></Worksheet></Workbook>");
        CheckLength(xml);
        return xml.ToString();
    }

    static void CheckLength(StringBuilder xml)
    {
        if (xml.Length > MaxXmlLength)
        {
            throw new InvalidDataException("The converted table exceeds 64 million XML characters.");
        }
    }

    // Guard against loss of leading zeros, precision, overflow and underflow.
    static bool IsExcelNumber(string number)
    {
        double value;
        return number.Length <= 20 && Regex.IsMatch(number, @"^-?(0|[1-9][0-9]*)(\.[0-9]+)?([eE][+-]?[0-9]{1,3})?\z")
            && number.Count(char.IsDigit) <= 15
            && double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
            && !double.IsInfinity(value) && (value != 0 || !Regex.IsMatch(number, @"[1-9].*[eE]"));
    }

    static void AppendCell(StringBuilder xml, string field, bool decimalComma)
    {
        string number = decimalComma && Regex.IsMatch(field, @"^-?[0-9]+,[0-9]+\z") ? field.Replace(',', '.') : field;
        DateTime date;
        if (field == "")
        {
            xml.Append("<Cell/>");
        }
        else if (IsExcelNumber(number))
        {
            xml.Append("<Cell><Data ss:Type=\"Number\">" + number + "</Data></Cell>");
        }
        else if (DateTime.TryParseExact(field, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date) && date.Year > 1900)
        {
            xml.Append("<Cell ss:StyleID=\"Date\"><Data ss:Type=\"DateTime\">" + field + "T00:00:00.000</Data></Cell>");
        }
        else
        {
            // XML does not allow most control characters.
            string text = SecurityElement.Escape(Regex.Replace(field, @"[\x00-\x08\x0B\x0C\x0E-\x1F\uFFFE\uFFFF]", ""));
            xml.Append("<Cell><Data ss:Type=\"String\">" + text.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", "&#10;") + "</Data></Cell>");
        }
    }
}
