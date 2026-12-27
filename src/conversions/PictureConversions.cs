// The conversions between image files and pictures on the clipboard.

using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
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
    internal override string Limits { get { return "First image only, up to 256 MB and 64 megapixels. Transparent areas become white. Some formats need a Windows extension"; } }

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
        if (NeedsDecoder(file))
        {
            int orientation;
            byte[] data = ReadAll(file, MaxFileSize);
            if (data == null || data.Length == 0)
            {
                return null;
            }
            using (Bitmap image = PictureDecoder.Read(data, out orientation, HasExtension(file, ".ico")))
            {
                Turn(image, orientation);
                return ToDib(image);
            }
        }
        using (var stream = OpenShared(file))
        {
            if (stream.Length > MaxFileSize)
            {
                return null;
            }
            using (var image = new Bitmap(stream))
            {
                if (!Fits(image.Width, image.Height))
                {
                    return null;
                }
                ApplyOrientation(image);
                return ToDib(image);
            }
        }
    }

    // Cameras and phones often store photos sideways, with a note on how to turn them.
    static void ApplyOrientation(Image image)
    {
        const int Orientation = 0x112;
        if (Array.IndexOf(image.PropertyIdList, Orientation) >= 0)
        {
            Turn(image, BitConverter.ToUInt16(image.GetPropertyItem(Orientation).Value, 0));
        }
    }

    static void Turn(Image image, int orientation)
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

    internal override string Reads { get { return "A picture (PNG, DIB or bitmap)"; } }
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
        using (Image image = Clipboard.GetImage())
        {
            if (image == null)
            {
                return null;
            }
            using (var output = new MemoryStream())
            {
                image.Save(output, ImageFormat.Png);
                return output.ToArray();
            }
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

    internal override string Reads { get { return "A picture (PNG, DIB or bitmap)"; } }
    internal override string Creates { get { return "\"Image <date> <time>.jpg\" (quality 90 %)"; } }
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
        byte[] png = CopiedPicture.ReadPng();
        using (var stream = png == null ? null : new MemoryStream(png))
        using (Image image = stream == null ? Clipboard.GetImage() : Image.FromStream(stream))
        {
            return image == null ? null : ToJpg(image);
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

    internal override string Reads { get { return "A picture (PNG, DIB or bitmap)"; } }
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
        byte[] png = CopiedPicture.ReadPng();
        using (Image image = png != null ? Image.FromStream(new MemoryStream(png)) : Clipboard.GetImage())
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

static class CopiedPicture
{
    internal static bool IsAvailable()
    {
        const uint Bitmap = 2, Dib = 8, DibV5 = 17;
        return ClipboardFormat.IsAvailable(Bitmap) || ClipboardFormat.IsAvailable(Dib)
            || ClipboardFormat.IsAvailable(DibV5) || ClipboardFormat.IsAvailable("PNG");
    }

    // Browsers and many image editors also offer the original PNG data. It is preferred, because the plain
    // bitmap format loses transparency. Returns null if there is none.
    internal static byte[] ReadPng()
    {
        byte[] signature = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
        byte[] data = ClipboardFormat.Read("PNG");
        return data != null && data.Take(signature.Length).SequenceEqual(signature) ? data : null;
    }
}
