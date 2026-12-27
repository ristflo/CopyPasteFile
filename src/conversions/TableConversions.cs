// The conversions between .csv files and copied cells, for example in Excel.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Windows.Forms;

class CsvFileToCells : FileToClipboard
{
    const long MaxSize = 20L << 20;

    internal override string Name { get { return ".csv file to cells"; } }
    internal override ContentKind Kind { get { return ContentKind.Tables; } }

    internal override string Description
    {
        get { return "Pastes the table in a copied .csv file as cells."; }
    }

    internal override string Reads { get { return "One .csv or .tsv file"; } }
    internal override string Creates { get { return "Cells"; } }
    internal override string Limits { get { return "Up to 20 MB, one million cells and 64 million XML characters. Leading zeros stay text"; } }

    internal override bool Accepts(string file)
    {
        return HasExtension(file, ".csv", ".tsv");
    }

    // Unlike plain text, this format says which cells are numbers. Excel would otherwise turn 1.5 into
    // a date in some regions, and remove leading zeros.
    internal override uint Format(RunningApp target)
    {
        return ClipboardFormat.Id("XML Spreadsheet");
    }

    internal override byte[] Read(string file)
    {
        string text = TextFileToText.Decode(ReadAll(file, MaxSize));
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }
        char separator;
        List<string[]> rows = DelimitedTable.ReadCsv(text, out separator, HasExtension(file, ".tsv"));
        if (rows.Count == 0)
        {
            return null;
        }
        return Encoding.UTF8.GetBytes(DelimitedTable.ToXmlSpreadsheet(rows, separator == ';') + "\0");
    }
}

class CsvFileToTable : FileToClipboard
{
    const long MaxSize = 5L << 20;

    internal override string Name { get { return ".csv file to table"; } }
    internal override ContentKind Kind { get { return ContentKind.Tables; } }

    internal override string Description
    {
        get { return "Pastes the rows of a copied .csv file as a formatted table."; }
    }

    internal override string Reads { get { return "One .csv or .tsv file"; } }
    internal override string Creates { get { return "A formatted table"; } }
    internal override string Limits { get { return "Files up to 5 MB. Programs that read HTML, such as Word and PowerPoint"; } }

    internal override bool Accepts(string file)
    {
        return HasExtension(file, ".csv", ".tsv");
    }

    internal override uint Format(RunningApp target)
    {
        return ClipboardFormat.Id(HtmlClipboard.FormatName);
    }

    internal override byte[] Read(string file)
    {
        string text = TextFileToText.Decode(ReadAll(file, MaxSize));
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }
        char separator;
        List<string[]> rows = DelimitedTable.ReadCsv(text, out separator, HasExtension(file, ".tsv"));
        return rows.Count == 0 ? null : HtmlClipboard.WrapFragment(HtmlClipboard.Table(rows, 0));
    }
}

class CellsToCsvFile : ClipboardToFile
{
    // The first table in copied HTML, or null.
    internal static List<string[]> CopiedTable()
    {
        if (!ClipboardFormat.IsAvailable(HtmlClipboard.FormatName))
        {
            return null;
        }
        string html = HtmlReader.Fragment(ClipboardFormat.ReadBytes(HtmlClipboard.FormatName));
        // Only if the table is what was copied, not a layout table around a picture or a few lines of text.
        return html == null || html.IndexOf("<table", StringComparison.OrdinalIgnoreCase) < 0 || !HtmlReader.FirstTableIsMain(html)
            ? null : HtmlReader.FirstTable(html);
    }

    internal override string Name { get { return "Cells to .csv file"; } }
    internal override ContentKind Kind { get { return ContentKind.Tables; } }
    internal override bool MenuOnly { get { return true; } }

    internal override string Description
    {
        get { return "Saves cells copied in Excel, or the first table copied in a browser or Word, with the values as they are shown."; }
    }

    internal override string Reads { get { return "Cells copied in Excel, or a table in HTML"; } }
    internal override string Creates { get { return "\"Table <date> <time>.csv\" (UTF-8)"; } }
    internal override string Limits { get { return "Up to one million cells"; } }
    internal override string FileName { get { return "Table"; } }
    internal override string Extension { get { return ".csv"; } }

    // Tells cells from other text.
    internal override bool IsAvailable()
    {
        return ClipboardFormat.IsAvailable("Csv") && ClipboardFormat.IsAvailable(ClipboardFormat.UnicodeText)
            || CopiedTable() != null;
    }

    // The format "Csv" itself does not contain all characters.
    internal override byte[] Read()
    {
        List<string[]> rows;
        if (ClipboardFormat.IsAvailable("Csv"))
        {
            string text = Clipboard.GetText(TextDataFormat.UnicodeText);
            rows = text == "" ? null : DelimitedTable.Split(text, '\t');
        }
        else
        {
            rows = CopiedTable();
        }
        if (rows == null || rows.Count == 0)
        {
            return null;
        }
        string csv = DelimitedTable.ToCsv(rows, CultureInfo.CurrentCulture.TextInfo.ListSeparator);
        // Excel recognizes UTF-8 only by the mark at the start.
        return Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(csv)).ToArray();
    }
}
