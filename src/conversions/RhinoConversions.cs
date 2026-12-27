// The conversions between .3dm files and copied Rhino objects.
//
// Rhino puts copied objects on the clipboard as a complete .3dm file (openNURBS), so nothing has to
// be converted; only the clipboard format has to be the one of the right version.

static class RhinoGeometry
{
    // Rhino 6 and later use this name.
    internal static string FormatName(int version)
    {
        return "Rhino " + version + " 3DM Geometry";
    }

    internal static bool Is3dm(byte[] data)
    {
        const string signature = "3D Geometry File Format";
        return ClipboardFormat.StartsWith(data, signature) && data.Length > signature.Length;
    }
}

class ModelFileToRhino : FileToClipboard
{
    const long MaxSize = 500L << 20; // The whole file has to fit into memory, twice for a moment.

    internal override string Name { get { return ".3dm file to Rhino objects"; } }
    internal override ContentKind Kind { get { return ContentKind.Drawings; } }

    internal override string Description
    {
        get { return "Pastes the objects of a copied Rhino file into the open model."; }
    }

    internal override string Reads { get { return "One .3dm file"; } }
    internal override string Creates { get { return "Objects for the Rhino version in use"; } }
    internal override string Limits { get { return "Files up to 500 MB, Rhino 6 or later"; } }

    internal override bool Accepts(string file)
    {
        return HasExtension(file, ".3dm");
    }

    internal override uint Format(RunningApp target)
    {
        return ClipboardFormat.Id(RhinoGeometry.FormatName(target.Version));
    }

    internal override byte[] Read(string file)
    {
        byte[] data = ReadAll(file, MaxSize);
        return RhinoGeometry.Is3dm(data) ? data : null;
    }
}

class RhinoToModelFile : ClipboardToFile
{
    static readonly int[] Versions = { 9, 8 }; // Newest first, because it loses the least.

    internal override string Name { get { return "Rhino objects to .3dm file"; } }
    internal override ContentKind Kind { get { return ContentKind.Drawings; } }

    internal override string Description
    {
        get { return "Saves objects copied in Rhino as a new Rhino file, without any conversion."; }
    }

    internal override string Reads { get { return "Objects copied in Rhino 8 or 9"; } }
    internal override string Creates { get { return "\"Rhino <date> <time>.3dm\""; } }
    internal override string Limits { get { return "Other Rhino versions are not supported"; } }
    internal override string FileName { get { return "Rhino"; } }
    internal override string Extension { get { return ".3dm"; } }

    internal override bool IsAvailable()
    {
        foreach (int version in Versions)
        {
            if (ClipboardFormat.IsAvailable(RhinoGeometry.FormatName(version)))
            {
                return true;
            }
        }
        return false;
    }

    internal override byte[] Read()
    {
        foreach (int version in Versions)
        {
            // Rhino 9 can advertise older versions with unusable data.
            byte[] data = ClipboardFormat.Read(RhinoGeometry.FormatName(version));
            if (RhinoGeometry.Is3dm(data))
            {
                return data;
            }
        }
        return null;
    }
}
