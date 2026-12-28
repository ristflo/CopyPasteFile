// The conversions for vector graphics and CAD drawings.
//
// Rhino, for example, puts copied objects on the clipboard not only as objects, but also as finished
// .svg, .pdf and .dwg files, so they only have to be saved.

using System;
using System.IO;
using System.Text;
using System.Xml;
using System.Text.RegularExpressions;

class SvgFileToDrawing : FileToClipboard
{
    const long MaxSize = 50L << 20;

    internal override string Name { get { return ".svg file to drawing"; } }
    internal override ContentKind Kind { get { return ContentKind.Drawings; } }

    internal override string Description
    {
        get { return "Pastes the lines of a copied .svg file as curves."; }
    }

    internal override string Reads { get { return "One .svg file"; } }
    internal override string Creates { get { return "A drawing"; } }
    internal override string Limits { get { return "Files up to 50 MB; programs that read SVG from the clipboard, such as Rhino and Office"; } }

    internal override bool Accepts(string file)
    {
        return HasExtension(file, ".svg");
    }

    // Rhino reads the name that Inkscape introduced, other programs the standard name.
    internal override uint Format(RunningApp target)
    {
        bool rhino = target == null || target.ProcessName.Equals("Rhino", StringComparison.OrdinalIgnoreCase);
        return ClipboardFormat.Id(ClipboardFormat.Svg[rhino ? 0 : 1]);
    }

    internal override byte[] Read(string file)
    {
        byte[] data = ReadAll(file, MaxSize);
        return data != null && DrawingToSvgFile.IsSvg(data) ? data : null;
    }
}

// Illustrator, InDesign and Photoshop read artwork from PDF data. .ai files are left out: one saved
// without PDF content would paste only Adobe's note about it, and that cannot be told reliably.
class PdfFileToArtwork : FileToClipboard
{
    const long MaxSize = 100L << 20;

    internal override string Name { get { return "PDF file to artwork"; } }
    internal override ContentKind Kind { get { return ContentKind.Drawings; } }

    internal override string Description
    {
        get { return "Pastes the artwork of a copied .pdf file."; }
    }

    internal override string Reads { get { return "One .pdf file"; } }
    internal override string Creates { get { return "Artwork"; } }
    internal override string Limits { get { return "Files up to 100 MB; programs that read PDF from the clipboard, such as Illustrator"; } }

    internal override bool Accepts(string file)
    {
        return HasExtension(file, ".pdf");
    }

    internal override uint Format(RunningApp target)
    {
        return ClipboardFormat.Id(DrawingToPdfFile.Format);
    }

    internal override byte[] Read(string file)
    {
        byte[] data = ReadAll(file, MaxSize);
        return ClipboardFormat.StartsWith(data, "%PDF-") ? data : null;
    }
}

class DrawingToSvgFile : ClipboardToFile
{
    internal override string Name { get { return "Drawing to .svg file"; } }
    internal override ContentKind Kind { get { return ContentKind.Drawings; } }

    internal override string Description
    {
        get { return "Saves copied Illustrator artwork, or Rhino objects as seen in the current view, as vector graphics."; }
    }

    internal override string Reads { get { return "SVG data"; } }
    internal override string Creates { get { return "One .svg file"; } }
    internal override string Limits { get { return "In Illustrator, turn on Include SVG Code under Preferences > Clipboard Handling"; } }
    internal override string FileName { get { return "Drawing"; } }
    internal override string Extension { get { return ".svg"; } }

    internal override bool IsAvailable()
    {
        return Array.Exists(ClipboardFormat.Svg, ClipboardFormat.IsAvailable) || ReadCode() != null;
    }

    internal override byte[] Read()
    {
        foreach (string format in ClipboardFormat.Svg)
        {
            byte[] data = ClipboardFormat.Read(format, 100L << 20);
            if (data != null)
            {
                data = TrimPadding(data);
                if (IsSvg(data))
                {
                    return data;
                }
            }
        }
        return ReadCode();
    }

    // Some programs copy the drawing as the text of an .svg file. Returns null if there is no such text.
    static byte[] ReadCode()
    {
        string text = CopiedText.Read();
        return text == null ? null : FromCode(DataAddress.ReadSvg(text) ?? text);
    }

    // Inside a web page, SVG needs no namespaces, but programs cannot open a file without them.
    internal static byte[] FromCode(string code)
    {
        var utf8 = new UTF8Encoding(false);
        byte[] data = utf8.GetBytes(code);
        string space;
        if (!HasSvgRoot(data, out space))
        {
            return null;
        }
        Match root = Regex.Match(code, @"\A(?:\s|\uFEFF|<\?.*?\?>|<!--.*?-->|<!DOCTYPE[^\[>]*(?:\[.*?\]\s*)?>)*<svg", RegexOptions.Singleline);
        if (!root.Success)
        {
            return IsSvg(data) ? data : null;
        }
        string missing = (space == "" ? " xmlns=\"http://www.w3.org/2000/svg\"" : "")
            + (code.Contains("xlink:") && !code.Contains("xmlns:xlink") ? " xmlns:xlink=\"http://www.w3.org/1999/xlink\"" : "");
        byte[] complete = utf8.GetBytes(code.Insert(root.Length, missing));
        return IsSvg(complete) ? complete : IsSvg(data) ? data : null;
    }

    internal static byte[] TrimPadding(byte[] data)
    {
        int length = data.Length;
        while (length > 0 && data[length - 1] == 0)
        {
            length--;
        }
        // A UTF-16LE document normally ends in 3E 00.
        if (length > 1 && (length & 1) != 0 && length < data.Length
            && ((data[0] == 0xff && data[1] == 0xfe) || data[1] == 0))
        {
            length++;
        }
        Array.Resize(ref data, length);
        return data;
    }

    // The whole text has to be well-formed XML, because other programs reject it otherwise.
    internal static bool IsSvg(byte[] data)
    {
        string space;
        return HasSvgRoot(data, out space) && Xml.IsComplete(data, Xml.Options());
    }

    static bool HasSvgRoot(byte[] data, out string space)
    {
        space = "";
        try
        {
            using (var reader = XmlReader.Create(new MemoryStream(data), Xml.Options()))
            {
                bool isSvg = reader.MoveToContent() == XmlNodeType.Element && reader.LocalName == "svg";
                space = reader.NamespaceURI;
                return isSvg && (space == "" || space == "http://www.w3.org/2000/svg");
            }
        }
        catch (XmlException)
        {
            return false;
        }
    }
}

static class Xml
{
    // Illustrator can define entities in a DOCTYPE and use them for its namespaces. Nothing is loaded from outside,
    // and the limit stops entities that expand endlessly.
    internal static XmlReaderSettings Options()
    {
        return new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Parse, XmlResolver = null, MaxCharactersFromEntities = 10000000, CheckCharacters = false
        };
    }

    // True if it can be read to the end.
    internal static bool IsComplete(byte[] data, XmlReaderSettings options)
    {
        using (var stream = new MemoryStream(data))
        using (var reader = XmlReader.Create(stream, options))
        {
            return IsComplete(reader);
        }
    }

    internal static bool IsComplete(XmlReader reader)
    {
        try
        {
            while (reader.Read()) { }
            return true;
        }
        catch (XmlException)
        {
            return false;
        }
    }
}

class DrawingToPdfFile : ClipboardToFile
{
    internal const string Format = "Portable Document Format";

    internal override string Name { get { return "Drawing to .pdf file"; } }
    internal override ContentKind Kind { get { return ContentKind.Drawings; } }

    internal override string Description
    {
        get { return "Saves copied Illustrator artwork, or Rhino objects as seen in the current view, as a PDF page."; }
    }

    internal override string Reads { get { return "PDF data"; } }
    internal override string Creates { get { return "One .pdf file"; } }
    internal override string Limits { get { return "In Illustrator, PDF must be turned on under Preferences > Clipboard Handling"; } }
    internal override string FileName { get { return "Drawing"; } }
    internal override string Extension { get { return ".pdf"; } }

    internal override bool IsAvailable()
    {
        return ClipboardFormat.IsAvailable(Format);
    }

    internal override byte[] Read()
    {
        byte[] data = ClipboardFormat.Read(Format);
        return ClipboardFormat.StartsWith(data, "%PDF") ? data : null;
    }
}

class DrawingToDwgFile : ClipboardToFile
{
    internal override string Name { get { return "Drawing to .dwg file"; } }
    internal override ContentKind Kind { get { return ContentKind.Drawings; } }

    internal override string Description
    {
        get { return "Saves objects copied in Rhino or AutoCAD as a DWG drawing."; }
    }

    internal override string Reads { get { return "A temporary DWG file named on the clipboard"; } }
    internal override string Creates { get { return "One .dwg file"; } }
    internal override string Limits { get { return "Up to 500 MB on a drive-letter path. The source chooses the DWG version"; } }
    internal override string FileName { get { return "Drawing"; } }
    internal override string Extension { get { return ".dwg"; } }

    internal override bool IsAvailable()
    {
        return FindFormat() != null;
    }

    // The clipboard holds only the path of a file that the program has saved for this purpose.
    internal override byte[] Read()
    {
        byte[] data = ClipboardFormat.Read(FindFormat(), 520, true);
        if (data == null)
        {
            return null;
        }
        string path = ClipboardFormat.TextIn(data);
        if (!Regex.IsMatch(path, @"^[a-zA-Z]:\\[^:*?""<>|\x00-\x1f]+\z")
            || !File.Exists(path))
        {
            return null;
        }
        byte[] drawing = FileToClipboard.ReadAll(path, 500L << 20);
        return ClipboardFormat.StartsWith(drawing, "AC10") ? drawing : null;
    }

    // The name contains the version, for example AutoCAD.r22. Upper and lower case make no difference.
    static string FindFormat()
    {
        for (int version = 30; version >= 15; version--)
        {
            if (ClipboardFormat.IsAvailable("AutoCAD.r" + version))
            {
                return "AutoCAD.r" + version;
            }
        }
        return null;
    }
}
