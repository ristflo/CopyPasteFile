// The conversions for formatted text, web addresses and equations in copied files.

using System;
using System.IO;
using System.Text;
using System.Xml;

class RtfFileToText : FileToClipboard
{
    const long MaxSize = 50L << 20;

    internal override string Name { get { return "RTF file to formatted text"; } }
    internal override ContentKind Kind { get { return ContentKind.FormattedText; } }

    internal override string Description
    {
        get { return "Pastes the formatted text of a copied .rtf file."; }
    }

    internal override string Reads { get { return "One .rtf file"; } }
    internal override string Creates { get { return "Formatted text"; } }
    internal override string Limits { get { return "Files up to 50 MB; programs that read RTF, such as Word and Outlook"; } }

    internal override bool Accepts(string file)
    {
        return HasExtension(file, ".rtf");
    }

    internal override uint Format(RunningApp target)
    {
        return ClipboardFormat.Id("Rich Text Format");
    }

    internal override byte[] Read(string file)
    {
        byte[] data = ReadAll(file, MaxSize);
        if (!ClipboardFormat.StartsWith(data, @"{\rtf"))
        {
            return null;
        }
        Array.Resize(ref data, data.Length + 1); // Programs expect a zero at the end.
        return data;
    }
}

// An Internet shortcut is a small INI file. Only its web address is pasted.
class UrlFileToAddress : FileToClipboard
{
    const long MaxSize = 64 << 10;

    internal override string Name { get { return "Web shortcut to address"; } }
    internal override ContentKind Kind { get { return ContentKind.Text; } }

    internal override string Description
    {
        get { return "Pastes the web address of a copied Internet shortcut."; }
    }

    internal override string Reads { get { return "One .url file"; } }
    internal override string Creates { get { return "The web address as text"; } }
    internal override string Limits { get { return "Only http and https addresses"; } }

    internal override bool Accepts(string file)
    {
        return HasExtension(file, ".url");
    }

    internal override uint Format(RunningApp target)
    {
        return ClipboardFormat.UnicodeText;
    }

    internal override byte[] Read(string file)
    {
        string address = AddressIn(TextFileToText.Decode(ReadAll(file, MaxSize)));
        return address == null ? null : Encoding.Unicode.GetBytes(address + "\0");
    }

    // Returns null if the text has no usable address. If the address has characters that the old
    // Windows encoding lacks, Windows writes them as ? and keeps the real address, in UTF-7, in a second section.
    internal static string AddressIn(string text)
    {
        if (text == null)
        {
            return null;
        }
        string plain = null, unicode = null, section = "";
        foreach (string raw in text.Split('\n'))
        {
            string line = raw.Trim();
            if (line.StartsWith("["))
            {
                section = line.ToLowerInvariant();
            }
            else if (line.StartsWith("URL=", StringComparison.OrdinalIgnoreCase))
            {
                string value = line.Substring(4).Trim();
                if (section == "[internetshortcut]" && plain == null)
                {
                    plain = value;
                }
                else if (section == "[internetshortcut.w]" && unicode == null)
                {
#pragma warning disable 618 // UTF-7 is outdated, but it is what Windows writes here.
                    unicode = Encoding.UTF7.GetString(Encoding.ASCII.GetBytes(value));
#pragma warning restore 618
                }
            }
        }
        return Usable(unicode) ?? Usable(plain);
    }

    static string Usable(string address)
    {
        Uri uri;
        return address != null && address.Length <= 8192 && Uri.TryCreate(address, UriKind.Absolute, out uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            && address.IndexOfAny(new[] { ' ', '\t', '\r', '\0' }) < 0 ? address : null;
    }
}

// Word, PowerPoint and OneNote turn MathML into an equation that can be edited.
class MathFileToEquation : FileToClipboard
{
    const long MaxSize = 5L << 20;
    internal const string MathNamespace = "http://www.w3.org/1998/Math/MathML";

    internal override string Name { get { return ".mml file to equation"; } }
    internal override ContentKind Kind { get { return ContentKind.Equations; } }

    internal override string Description
    {
        get { return "Pastes the formula of a copied MathML file as an equation."; }
    }

    internal override string Reads { get { return "One .mml file"; } }
    internal override string Creates { get { return "An equation"; } }
    internal override string Limits { get { return "Files up to 5 MB"; } }

    internal override bool Accepts(string file)
    {
        return HasExtension(file, ".mml");
    }

    internal override uint Format(RunningApp target)
    {
        return ClipboardFormat.Id("MathML");
    }

    internal override byte[] Read(string file)
    {
        byte[] data = ReadAll(file, MaxSize);
        return IsMath(data) ? data : null;
    }

    internal static bool IsMath(byte[] data)
    {
        if (data == null || data.Length == 0)
        {
            return false;
        }
        try
        {
            // Unlike other readers, this one accepts the names of characters that MathML defines, such as &InvisibleTimes;,
            // without loading their definitions.
            using (var reader = new XmlTextReader(new MemoryStream(data)) { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null, EntityHandling = EntityHandling.ExpandCharEntities })
            {
                return reader.MoveToContent() == XmlNodeType.Element && reader.LocalName == "math"
                    && (reader.NamespaceURI == "" || reader.NamespaceURI == MathNamespace) && Xml.IsComplete(reader);
            }
        }
        catch (XmlException)
        {
            return false;
        }
    }
}
