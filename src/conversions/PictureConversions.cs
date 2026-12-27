// The conversions between image files and pictures on the clipboard.

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;

class ImageFileToPicture : FileToClipboard
{
    const long MaxFileSize = 256L << 20;

    internal static bool Fits(int width, int height)
    {
        return width > 0 && height > 0 && (long)width * height <= 64000000;
    }

    internal override string Name { get { return "Image file to picture"; } }
    internal override ContentKind Kind { get { return ContentKind.Pictures; } }

    internal override string Description
    {
        get { return "Pastes a copied image file as a picture."; }
    }

    internal override string Reads { get { return "One picture file, such as PNG, JPEG, WebP, HEIC or an icon"; } }
    internal override string Creates { get { return "A picture"; } }
    internal override string Limits { get { return "First image only, up to 256 MB and 64 megapixels. Transparent areas become white in programs that do not read PNG. Some formats need a Windows extension"; } }

    internal override bool Accepts(string file)
    {
        return HasExtension(file, ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".tif", ".tiff") || NeedsDecoder(file);
    }

    static bool NeedsDecoder(string file)
    {
        return HasExtension(file, ".webp", ".heic", ".heif", ".avif", ".jxr", ".wdp", ".ico");
    }

    internal override uint Format(RunningApp target)
    {
        return 8; // CF_DIB
    }

    internal override byte[] Read(string file)
    {
        using (Bitmap image = Load(file))
        {
            return image == null ? null : ToDib(image);
        }
    }

    // The plain bitmap has no transparency that programs agree on. If the picture has some, PNG is added, which
    // Office and image editors read.
    internal override Dictionary<uint, byte[]> ReadFormats(string file, uint format)
    {
        var formats = new Dictionary<uint, byte[]>();
        using (Bitmap image = Load(file))
        {
            if (image != null)
            {
                bool transparent;
                byte[] dib = ToDib(image, out transparent);
                if (transparent)
                {
                    formats.Add(ClipboardFormat.Id("PNG"), PictureToPngFile.ToPng(image));
                }
                formats.Add(format, dib);
            }
        }
        return formats;
    }

    // The upright picture, or null if it exceeds the limits.
    static Bitmap Load(string file)
    {
        byte[] data = ReadAll(file, MaxFileSize);
        if (data == null || data.Length == 0)
        {
            return null;
        }
        if (NeedsDecoder(file))
        {
            int orientation;
            Bitmap decoded = PictureDecoder.Read(data, out orientation, HasExtension(file, ".ico"));
            Turn(decoded, orientation);
            return decoded;
        }
        var image = new Bitmap(new MemoryStream(data)); // The image needs the stream as long as it exists.
        if (!Fits(image.Width, image.Height))
        {
            image.Dispose();
            return null;
        }
        ApplyOrientation(image);
        return image;
    }

    // Cameras and phones often store photos sideways, with a note on how to turn them.
    internal static void ApplyOrientation(Image image)
    {
        const int Orientation = 0x112;
        if (Array.IndexOf(image.PropertyIdList, Orientation) >= 0)
        {
            Turn(image, BitConverter.ToUInt16(image.GetPropertyItem(Orientation).Value, 0));
            image.RemovePropertyItem(Orientation); // It must not be applied again.
        }
    }

    internal static void Turn(Image image, int orientation)
    {
        RotateFlipType[] turns =
        {
            RotateFlipType.RotateNoneFlipNone, RotateFlipType.RotateNoneFlipX,
            RotateFlipType.Rotate180FlipNone, RotateFlipType.Rotate180FlipX,
            RotateFlipType.Rotate90FlipX, RotateFlipType.Rotate90FlipNone,
            RotateFlipType.Rotate270FlipX, RotateFlipType.Rotate270FlipNone
        };
        if (orientation > 1 && orientation <= turns.Length)
        {
            image.RotateFlip(turns[orientation - 1]);
        }
    }

    // The clipboard format CF_DIB: a BITMAPINFOHEADER and the pixels, starting with the bottom row.
    // Transparent areas become white, because many programs ignore transparency here and would show them black.
    internal static byte[] ToDib(Bitmap image)
    {
        bool transparent;
        return ToDib(image, out transparent);
    }

    static byte[] ToDib(Bitmap image, out bool transparent)
    {
        transparent = false;
        const int HeaderSize = 40;
        int width = image.Width, height = image.Height, row = checked(width * 4);
        var dib = new byte[checked(HeaderSize + row * height)];
        using (var writer = new BinaryWriter(new MemoryStream(dib)))
        {
            writer.Write(HeaderSize);
            writer.Write(width);
            writer.Write(height);
            writer.Write((short)1);  // Planes
            writer.Write((short)32); // Bits per pixel
            writer.Write(0);         // Not compressed
            writer.Write(row * height);
        }

        BitmapData data = image.LockBits(new Rectangle(0, 0, width, height),
            ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            for (int y = 0; y < height; y++)
            {
                Marshal.Copy(new IntPtr(data.Scan0.ToInt64() + (long)y * data.Stride), dib,
                    HeaderSize + (height - 1 - y) * row, row);
            }
        }
        finally
        {
            image.UnlockBits(data);
        }
        for (int i = HeaderSize; i < dib.Length; i += 4)
        {
            int alpha = dib[i + 3];
            if (alpha != 255)
            {
                transparent = true;
                for (int k = i; k < i + 3; k++)
                {
                    dib[k] = (byte)((dib[k] * alpha + 255 * (255 - alpha) + 127) / 255);
                }
                dib[i + 3] = 255;
            }
        }
        return dib;
    }
}

class PictureToPngFile : ClipboardToFile
{
    internal override string Name { get { return "Picture to .png file"; } }
    internal override ContentKind Kind { get { return ContentKind.Pictures; } }

    internal override string Description
    {
        get { return "Saves a copied picture, such as a screenshot, as a new file."; }
    }

    internal override string Reads { get { return "A picture, or a drawing if there is neither a picture nor text"; } }
    internal override string Creates { get { return "\"Image <date> <time>.png\""; } }
    internal override string Limits { get { return "Transparency is kept only if the source provides PNG data"; } }
    internal override string FileName { get { return "Image"; } }
    internal override string Extension { get { return ".png"; } }

    internal override bool IsAvailable()
    {
        return CopiedPicture.IsAvailable();
    }

    internal override byte[] Read()
    {
        byte[] png = CopiedPicture.ReadPng();
        if (png != null)
        {
            return png;
        }
        using (Image image = CopiedPicture.Read())
        {
            return image == null ? null : ToPng(image);
        }
    }

    internal static byte[] ToPng(Image image)
    {
        using (var output = new MemoryStream())
        {
            image.Save(output, ImageFormat.Png);
            return output.ToArray();
        }
    }
}

class PictureToJpgFile : ClipboardToFile
{
    internal override string Name { get { return "Picture to .jpg file"; } }
    internal override ContentKind Kind { get { return ContentKind.Pictures; } }

    internal override string Description
    {
        get { return "Saves a copied picture as a smaller file. Best for photos; text and lines get slightly blurred."; }
    }

    internal override string Reads { get { return "A picture, or a drawing if there is neither a picture nor text"; } }
    internal override string Creates { get { return "\"Image <date> <time>.jpg\" (quality 90 %, or the original JPEG data)"; } }
    internal override string Limits { get { return "Up to 64 megapixels. Transparent areas become white"; } }
    internal override string FileName { get { return "Image"; } }
    internal override string Extension { get { return ".jpg"; } }
    internal override string OtherExtension { get { return ".jpeg"; } }

    internal override bool IsAvailable()
    {
        return CopiedPicture.IsAvailable();
    }

    internal override byte[] Read()
    {
        return CopiedPicture.ReadJpeg() ?? Convert(CopiedPicture.Read());
    }

    static byte[] Convert(Image copied)
    {
        using (copied)
        {
            return copied == null ? null : ToJpg(copied);
        }
    }

    internal static byte[] ToJpg(Image image)
    {
        if (!ImageFileToPicture.Fits(image.Width, image.Height))
        {
            return null;
        }
        ImageCodecInfo codec = Array.Find(ImageCodecInfo.GetImageEncoders(),
            delegate(ImageCodecInfo c) { return c.FormatID == ImageFormat.Jpeg.Guid; });
        using (var opaque = new Bitmap(image.Width, image.Height, PixelFormat.Format24bppRgb))
        using (var parameters = new EncoderParameters(1))
        using (var output = new MemoryStream())
        {
            if (image.HorizontalResolution > 0 && image.VerticalResolution > 0)
            {
                opaque.SetResolution(image.HorizontalResolution, image.VerticalResolution);
            }
            using (Graphics graphics = Graphics.FromImage(opaque))
            {
                graphics.Clear(Color.White);
                graphics.DrawImage(image, new Rectangle(0, 0, image.Width, image.Height),
                    0, 0, image.Width, image.Height, GraphicsUnit.Pixel);
            }
            parameters.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 90L);
            opaque.Save(output, codec, parameters);
            return output.ToArray();
        }
    }
}

// Without loss, for printing and for programs such as InDesign.
class PictureToTifFile : ClipboardToFile
{
    internal override string Name { get { return "Picture to .tif file"; } }
    internal override ContentKind Kind { get { return ContentKind.Pictures; } }

    internal override string Description
    {
        get { return "Saves a copied picture without loss, for example a screenshot."; }
    }

    internal override string Reads { get { return "A picture, or a drawing if there is neither a picture nor text"; } }
    internal override string Creates { get { return "\"Picture <date> <time>.tif\""; } }
    internal override string Limits { get { return "Up to 64 megapixels"; } }
    internal override string FileName { get { return "Picture"; } }
    internal override string Extension { get { return ".tif"; } }
    internal override string OtherExtension { get { return ".tiff"; } }

    internal override bool IsAvailable()
    {
        return CopiedPicture.IsAvailable();
    }

    internal override byte[] Read()
    {
        using (Image image = CopiedPicture.Read())
        {
            if (image == null || !ImageFileToPicture.Fits(image.Width, image.Height))
            {
                return null;
            }
            using (var output = new MemoryStream())
            {
                image.Save(output, ImageFormat.Tiff);
                return output.ToArray();
            }
        }
    }
}

// The picture on the clipboard, in the best form that the program offers.
static class CopiedPicture
{
    // The names under which programs offer picture files. JFIF is the one of Office.
    static readonly string[] Png = { "PNG", "image/png" }, Jpeg = { "image/jpeg", "image/jpg", "JFIF" },
        Others = { "image/webp", "image/tiff", "image/bmp", "image/gif", "GIF" };

    internal static bool IsAvailable()
    {
        return HasBitmap() || Png.Concat(Jpeg).Concat(Others).Any(ClipboardFormat.IsAvailable) || HasOnlyDrawing()
            || DataAddress.IsPicture(CopiedText.Read());
    }

    static bool HasBitmap()
    {
        const uint Bitmap = 2, Dib = 8, DibV5 = 17;
        return ClipboardFormat.IsAvailable(Bitmap) || ClipboardFormat.IsAvailable(Dib) || ClipboardFormat.IsAvailable(DibV5);
    }

    // Word also copies text as a drawing. Then the text is what was meant.
    static bool HasOnlyDrawing()
    {
        return ClipboardFormat.IsAvailable(DrawingToEmfFile.EnhancedMetafile) && !ClipboardFormat.IsAvailable(ClipboardFormat.UnicodeText);
    }

    // Browsers and many image editors also offer the original PNG data. It is preferred, because the plain
    // bitmap format loses transparency. Returns null if there is none.
    internal static byte[] ReadPng()
    {
        return ReadFile(Png, IsPng);
    }

    // JPEG data can be saved without losing quality once more. Null if there is none, or PNG data, which is better.
    internal static byte[] ReadJpeg()
    {
        return ReadPng() != null ? null : ReadFile(Jpeg, IsJpeg);
    }

    static byte[] ReadFile(string[] names, Predicate<byte[]> isValid)
    {
        byte[] data = names.Select<string, byte[]>(ClipboardFormat.Read).FirstOrDefault(delegate(byte[] d) { return isValid(d); });
        if (data == null && !HasBitmap())
        {
            data = DataAddress.Read(CopiedText.Read());
        }
        return isValid(data) ? data : null;
    }

    // Returns null if there is none.
    internal static Image Read()
    {
        byte[] file = ReadPng();
        if (file == null && HasBitmap())
        {
            Image image = Clipboard.GetImage();
            if (image != null)
            {
                return image;
            }
        }
        foreach (string name in Jpeg.Concat(Others))
        {
            file = file ?? ClipboardFormat.Read(name);
        }
        file = file ?? DataAddress.Read(CopiedText.Read());
        return file != null ? Decode(file) : HasOnlyDrawing() ? DrawingToEmfFile.Draw(new DrawingToEmfFile().Read()) : null;
    }

    // The upright picture
    internal static Image Decode(byte[] file)
    {
        Image image;
        try
        {
            image = Image.FromStream(new MemoryStream(file)); // The image needs the stream as long as it exists.
        }
        catch (ArgumentException)
        {
            int orientation;
            image = PictureDecoder.Read(file, out orientation); // For example WebP
            ImageFileToPicture.Turn(image, orientation);
            return image;
        }
        ImageFileToPicture.ApplyOrientation(image);
        return image;
    }

    static bool IsPng(byte[] data)
    {
        return StartsWith(data, 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A);
    }

    static bool IsJpeg(byte[] data)
    {
        return StartsWith(data, 0xFF, 0xD8, 0xFF);
    }

    static bool StartsWith(byte[] data, params byte[] signature)
    {
        return data != null && data.Take(signature.Length).SequenceEqual(signature);
    }
}

// Web pages and style sheets can hold a small picture as text, such as data:image/png;base64,iVBORw0...
static class DataAddress
{
    const string Svg = "image/svg+xml";

    static Match Start(string text)
    {
        return Regex.Match(text ?? "", @"\A\s*data:(image/[a-z0-9.+-]+)((?:;[^,;]*)*),", RegexOptions.IgnoreCase);
    }

    internal static bool IsPicture(string text)
    {
        Match start = Start(text);
        return start.Success && !start.Groups[1].Value.Equals(Svg, StringComparison.OrdinalIgnoreCase);
    }

    // The picture file, or null if the text is something else or damaged.
    internal static byte[] Read(string text)
    {
        return IsPicture(text) ? Decode(text) : null;
    }

    // The code of an .svg file, or null.
    internal static string ReadSvg(string text)
    {
        byte[] data = Start(text).Success && !IsPicture(text) ? Decode(text) : null;
        return data == null ? null : TextFileToText.Decode(data);
    }

    static byte[] Decode(string text)
    {
        Match start = Start(text);
        string data = Uri.UnescapeDataString(text.Substring(start.Length).Trim());
        if (!start.Groups[2].Value.EndsWith(";base64", StringComparison.OrdinalIgnoreCase))
        {
            return Encoding.UTF8.GetBytes(data);
        }
        try
        {
            return System.Convert.FromBase64String(data);
        }
        catch (FormatException)
        {
            return null;
        }
    }
}
