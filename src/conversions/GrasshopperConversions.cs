// The conversions between Grasshopper files and components copied in Grasshopper.
//
// Grasshopper copies components as the XML of a .ghx file, except that the main node is called "Clipboard"
// instead of "Definition". It ignores the text of a file until the node has the other name.
// A .gh file is the same data in a binary form, which the library GH_IO.dll of Rhino reads and writes.

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Xml;
using Microsoft.Win32;

static class Grasshopper
{
    internal const string InFile = "Definition", InClipboard = "Clipboard";
    internal const long MaxSize = 100L << 20; // Of the XML, which is about ten times as large as a .gh file

    static string Node(string name)
    {
        return "<chunk name=\"" + name + "\">";
    }

    internal static bool IsCopied(string text)
    {
        return text != null && text.IndexOf("<Archive name=\"Root\"", 0, Math.Min(text.Length, 1000), StringComparison.Ordinal) >= 0
            && text.Contains(Node(InClipboard));
    }

    // Gives the main node another name. Returns null if the text is not complete or has no such node.
    internal static string Rename(string xml, string from, string to)
    {
        int start = xml == null ? -1 : NameOfNode(xml, from);
        return start < 0 ? null : xml.Substring(0, start) + to + xml.Substring(start + from.Length);
    }

    // The position of the name in <Archive><chunks><chunk name="...">, or -1.
    static int NameOfNode(string xml, string name)
    {
        var options = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, CheckCharacters = false };
        int line = 0, column = 0;
        try
        {
            using (var reader = XmlReader.Create(new StringReader(xml), options))
            {
                if (reader.MoveToContent() != XmlNodeType.Element || reader.LocalName != "Archive")
                {
                    return -1;
                }
                while (reader.Read()) // To the end, so that a text that was cut off is noticed
                {
                    if (line == 0 && reader.Depth == 2 && reader.NodeType == XmlNodeType.Element && reader.LocalName == "chunk"
                        && reader.GetAttribute("name") == name)
                    {
                        reader.MoveToAttribute("name");
                        line = ((IXmlLineInfo)reader).LineNumber;
                        column = ((IXmlLineInfo)reader).LinePosition;
                        reader.MoveToElement();
                    }
                }
            }
        }
        catch (XmlException)
        {
            return -1;
        }
        if (line == 0)
        {
            return -1;
        }
        int at = 0;
        for (int l = 1; l < line; l++)
        {
            at = xml.IndexOfAny(new[] { '\r', '\n' }, at);
            at += xml[at] == '\r' && at + 1 < xml.Length && xml[at + 1] == '\n' ? 2 : 1;
        }
        at = xml.IndexOfAny(new[] { '"', '\'' }, at + column - 1) + 1;
        return string.CompareOrdinal(xml, at, name, 0, name.Length) == 0 ? at : -1;
    }

    // The XML of a .gh file, or null if Rhino is not installed.
    internal static string ToXml(byte[] gh)
    {
        dynamic archive = NewArchive();
        if (archive == null || !Fits(gh) || !archive.Deserialize_Binary(gh))
        {
            return null;
        }
        archive.GetRootNode.RemoveChunk("Thumbnail"); // Only for the file dialog
        return archive.Serialize_Xml();
    }

    // The .gh file for the XML of a .ghx file, or null if Rhino is not installed.
    internal static byte[] ToBinary(string xml)
    {
        dynamic archive = NewArchive();
        return archive == null || !archive.Deserialize_Xml(xml) ? null : archive.Serialize_Binary();
    }

    // A small file can expand to any size, so it is measured first.
    static bool Fits(byte[] gh)
    {
        long size = 0;
        var buffer = new byte[81920];
        using (var stream = new DeflateStream(new MemoryStream(gh), CompressionMode.Decompress))
        {
            int count;
            while (size <= MaxSize / 4 && (count = stream.Read(buffer, 0, buffer.Length)) > 0) // XML needs about four times as much.
            {
                size += count;
            }
        }
        return size > 0 && size <= MaxSize / 4;
    }

    static Type archiveType;

    static object NewArchive()
    {
        if (archiveType == null)
        {
            foreach (string path in Libraries().Where(File.Exists))
            {
                try
                {
                    // From a copy in memory, because an open file would get in the way of an update of Rhino.
                    archiveType = Assembly.Load(File.ReadAllBytes(path)).GetType("GH_IO.Serialization.GH_Archive", true);
                    break;
                }
                catch (Exception)
                {
                    // Not for this version of .NET; another version of Rhino may have one that is.
                }
            }
        }
        return archiveType == null ? null : Activator.CreateInstance(archiveType);
    }

    // In the folders of the installed Rhino versions, the newest first. Only administrators can change this part of the registry.
    static IEnumerable<string> Libraries()
    {
        using (RegistryKey machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
        {
            foreach (int version in Enumerable.Range(6, 15).Reverse())
            {
                using (RegistryKey install = machine.OpenSubKey(@"SOFTWARE\McNeel\Rhinoceros\" + version + @".0\Install"))
                {
                    var folder = install == null ? null : install.GetValue("Default Plug-ins Folder") as string;
                    if (!string.IsNullOrEmpty(folder))
                    {
                        yield return Path.Combine(folder, @"Grasshopper\GH_IO.dll");
                    }
                }
            }
        }
    }
}

class GrasshopperFileToComponents : FileToClipboard
{
    internal override string Name { get { return "Grasshopper file to components"; } }
    internal override ContentKind Kind { get { return ContentKind.Drawings; } }

    internal override string Description
    {
        get { return "Pastes the components and wires of a copied Grasshopper file into the open definition."; }
    }

    internal override string Reads { get { return "One .gh or .ghx file"; } }
    internal override string Creates { get { return "Components for Grasshopper, as text"; } }
    internal override string Limits { get { return "Up to 100 MB as .ghx. Paste in the Grasshopper window, not in the model. Not for Grasshopper 2"; } }

    internal override bool Accepts(string file)
    {
        return HasExtension(file, ".gh", ".ghx");
    }

    internal override uint Format(RunningApp target)
    {
        return ClipboardFormat.UnicodeText;
    }

    internal override byte[] Read(string file)
    {
        byte[] data = ReadAll(file, Grasshopper.MaxSize);
        if (data == null || data.Length == 0)
        {
            return null;
        }
        string xml = HasExtension(file, ".gh") ? Grasshopper.ToXml(data) : TextFileToText.Decode(data);
        return TextFileToText.ToClipboard(Grasshopper.Rename(xml, Grasshopper.InFile, Grasshopper.InClipboard));
    }
}

class ComponentsToGhFile : ClipboardToFile
{
    internal override string Name { get { return "Grasshopper components to .gh file"; } }
    internal override ContentKind Kind { get { return ContentKind.Drawings; } }
    internal override bool MenuOnly { get { return true; } }

    internal override string Description
    {
        get { return "Saves components copied in Grasshopper, with the wires between them, as a new definition."; }
    }

    internal override string Reads { get { return "Text that Grasshopper has copied"; } }
    internal override string Creates { get { return "One .gh file"; } }
    internal override string Limits { get { return "Needs Rhino on this computer. Not for Grasshopper 2"; } }
    internal override string FileName { get { return "Definition"; } }
    internal override string Extension { get { return ".gh"; } }

    internal override bool IsAvailable()
    {
        return Grasshopper.IsCopied(CopiedText.Read());
    }

    internal override byte[] Read()
    {
        string xml = Grasshopper.Rename(CopiedText.Read(), Grasshopper.InClipboard, Grasshopper.InFile);
        return xml == null ? null : Grasshopper.ToBinary(xml);
    }
}

// The same as text, for example to compare versions.
class ComponentsToGhxFile : ClipboardToFile
{
    internal override string Name { get { return "Grasshopper components to .ghx file"; } }
    internal override ContentKind Kind { get { return ContentKind.Drawings; } }
    internal override bool MenuOnly { get { return true; } }

    internal override string Description
    {
        get { return "Saves components copied in Grasshopper as a definition in the form of XML, which is larger but readable."; }
    }

    internal override string Reads { get { return "Text that Grasshopper has copied"; } }
    internal override string Creates { get { return "One .ghx file"; } }
    internal override string Limits { get { return "Not for Grasshopper 2"; } }
    internal override string FileName { get { return "Definition"; } }
    internal override string Extension { get { return ".ghx"; } }

    internal override bool IsAvailable()
    {
        return Grasshopper.IsCopied(CopiedText.Read());
    }

    internal override byte[] Read()
    {
        string xml = Grasshopper.Rename(CopiedText.Read(), Grasshopper.InClipboard, Grasshopper.InFile);
        return xml == null ? null : CopiedText.Utf8(xml, false);
    }
}
