// Directional base classes and the registry of supported conversions.
//
// To add a conversion, derive a class from FileToClipboard or ClipboardToFile, add it to
// Conversion.CreateAll and add a section with its name to conversions.ini. The settings window then
// shows it as well.

using System;
using System.Collections.Generic;
using System.IO;

// The kind of content, by which the settings window groups the conversions, in this order.
enum ContentKind { Pictures, Drawings, Tables, FormattedText, Equations, Text }

abstract class Conversion
{
    internal static Conversion[] CreateAll()
    {
        return new Conversion[]
        {
            new ImageFileToPicture(), new ModelFileToRhino(), new SvgFileToDrawing(), new PdfFileToArtwork(), new CsvFileToCells(),
            new CsvFileToTable(), new HtmlFileToFormattedText(), new MarkdownFileToFormattedText(), new RtfFileToText(),
            new MathFileToEquation(), new UrlFileToAddress(), new TextFileToText(), new FilePreviewToPicture(),
            new GrasshopperFileToComponents(),
            new RhinoToModelFile(), new DrawingToSvgFile(), new DrawingToPdfFile(), new DrawingToDwgFile(), new CellsToCsvFile(),
            new CellsToTsvFile(), new CellsToXmlFile(), new CellsToTexFile(), new EquationToMmlFile(), new PictureToPngFile(),
            new PictureToJpgFile(), new PictureToTifFile(), new DrawingToEmfFile(), new FormattedTextToMdFile(),
            new FormattedTextToHtmlFile(), new FormattedTextToRtfFile(), new JsonToJsonFile(), new DiffToPatchFile(),
            new BoardToKicadFile(), new ComponentsToGhFile(), new ComponentsToGhxFile(), new AddressToUrlFile(), new TextToTxtFile()
        };
    }

    // The name in the settings.
    internal abstract string Name { get; }

    internal abstract ContentKind Kind { get; }

    // For the settings window: what the conversion is for, what it reads and creates, and its limits.
    internal abstract string Description { get; }
    internal abstract string Reads { get; }
    internal abstract string Creates { get; }
    internal abstract string Limits { get; }

    // False for programs in which the result can never be pasted.
    internal abstract bool CanPasteIn(ProgramEntry program);
}

// Lets a program paste the contents of a copied file; see CopiedFile.cs.
abstract class FileToClipboard : Conversion
{
    // Decides by the file name only.
    internal abstract bool Accepts(string file);

    // The clipboard format to create for the program in which the contents will be pasted.
    internal abstract uint Format(RunningApp target);

    // Returns null if the file cannot be used.
    internal abstract byte[] Read(string file);

    // The data by its clipboard format, the best one first. Most conversions create only the given format.
    internal virtual Dictionary<uint, byte[]> ReadFormats(string file, uint format)
    {
        return new Dictionary<uint, byte[]> { { format, Read(file) } };
    }

    // The active program is always known.
    internal override bool CanPasteIn(ProgramEntry program)
    {
        return program != ProgramEntry.Unknown;
    }

    protected static bool HasExtension(string file, params string[] extensions)
    {
        return Array.IndexOf(extensions, Path.GetExtension(file).ToLowerInvariant()) >= 0;
    }

    // Works even if the file is open in another program, as far as that program allows it.
    protected static FileStream OpenShared(string file)
    {
        return new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
    }

    // What was read last, while several conversions read the same file
    [ThreadStatic] static bool sharing;
    [ThreadStatic] static string sharedFile;
    [ThreadStatic] static byte[] sharedData;

    // Runs work in which ReadAll reads a file only once, so that all conversions get the same contents, even if a
    // program saves the file in between.
    internal static void ReadingOnce(Action work)
    {
        sharing = true;
        try
        {
            work();
        }
        finally
        {
            sharing = false;
            sharedFile = null;
            sharedData = null;
        }
    }

    // Returns null if the file is too large. The caller must not change the data.
    internal static byte[] ReadAll(string file, long maxSize)
    {
        if (sharing && sharedFile == file)
        {
            return sharedData.Length > maxSize ? null : sharedData;
        }
        using (FileStream stream = OpenShared(file))
        using (var reader = new BinaryReader(stream))
        {
            long length = stream.Length;
            if (length > maxSize || length > int.MaxValue)
            {
                return null;
            }
            byte[] data = reader.ReadBytes((int)length);
            if (data.Length != length || stream.Length != length)
            {
                return null;
            }
            if (sharing)
            {
                sharedFile = file;
                sharedData = data;
            }
            return data;
        }
    }
}

// Saves clipboard data as a new file in an Explorer folder; see Program.cs.
abstract class ClipboardToFile : Conversion
{
    // The {type} in the name of the file; see FileNames.cs.
    internal abstract string FileName { get; }
    internal abstract string Extension { get; }

    // True if the clipboard also holds text, so that only the menu entry offers it, not Ctrl+V.
    internal virtual bool MenuOnly { get { return false; } }

    // Another extension that can be typed for the same format, or null.
    internal virtual string OtherExtension { get { return null; } }

    // Called often, so it only looks at the available formats, or at most at a text.
    internal abstract bool IsAvailable();

    // Returns null if the clipboard holds no usable data.
    internal abstract byte[] Read();

    // Other programs have no folder in which the file could be created.
    internal override bool CanPasteIn(ProgramEntry program)
    {
        return program.IncludesExplorer;
    }
}
