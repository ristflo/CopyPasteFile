// Conversions that use Windows itself: the preview that Explorer shows for a file, and metafiles.

using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

// For files that other programs cannot show, such as 3D models and videos.
class FilePreviewToPicture : FileToClipboard
{
    const int Size = 1024;

    internal override string Name { get { return "File preview to picture"; } }
    internal override ContentKind Kind { get { return ContentKind.Pictures; } }

    internal override string Description
    {
        get { return "Pastes the preview that Explorer shows for a copied model or video as a picture."; }
    }

    internal override string Reads { get { return "One .3dm, .blend, .stl or video file with a preview in Explorer"; } }
    internal override string Creates { get { return "A picture of the preview"; } }
    internal override string Limits { get { return "Up to 1024 pixels. Only files for which a program has installed a preview"; } }

    internal override bool Accepts(string file)
    {
        return HasExtension(file, ".3dm", ".blend", ".stl", ".mp4", ".m4v", ".mov", ".avi", ".wmv", ".mkv");
    }

    internal override uint Format(RunningApp target)
    {
        return 8; // CF_DIB
    }

    internal override byte[] Read(string file)
    {
        using (Bitmap preview = Preview(file, Size))
        {
            return preview == null ? null : ImageFileToPicture.ToDib(preview);
        }
    }

    // Returns null if Windows has no preview for the file, only its icon.
    internal static Bitmap Preview(string file, int size)
    {
        IShellItemImageFactory factory;
        var id = new Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b");
        if (SHCreateItemFromParsingName(file, IntPtr.Zero, ref id, out factory) != 0 || factory == null)
        {
            return null;
        }
        IntPtr bitmap = IntPtr.Zero;
        try
        {
            const int ThumbnailOnly = 0x8;
            if (factory.GetImage(new NativeSize { Width = size, Height = size }, ThumbnailOnly, out bitmap) != 0
                || bitmap == IntPtr.Zero)
            {
                return null;
            }
            return Copy(bitmap);
        }
        finally
        {
            if (bitmap != IntPtr.Zero) DeleteObject(bitmap);
            Marshal.ReleaseComObject(factory);
        }
    }

    // Windows gives the preview with premultiplied transparency, which Image.FromHbitmap would lose.
    static Bitmap Copy(IntPtr handle)
    {
        NativeBitmap info;
        if (GetObject(handle, Marshal.SizeOf(typeof(NativeBitmap)), out info) == 0 || info.Width <= 0 || info.Height <= 0
            || !ImageFileToPicture.Fits(info.Width, info.Height))
        {
            return null;
        }
        if (info.BitsPixel != 32 || info.Bits == IntPtr.Zero)
        {
            return Image.FromHbitmap(handle);
        }
        int height = Math.Abs(info.Height);
        using (var source = new Bitmap(info.Width, height, info.WidthBytes, PixelFormat.Format32bppPArgb, info.Bits))
        {
            var result = new Bitmap(info.Width, height, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(result))
            {
                g.DrawImage(source, 0, 0, info.Width, height);
            }
            // A bitmap from GetImage starts with the top row; older handlers may give it upside down.
            if (info.Height < 0) result.RotateFlip(RotateFlipType.RotateNoneFlipY);
            return result;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct NativeSize
    {
        public int Width, Height;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct NativeBitmap
    {
        public int Type, Width, Height, WidthBytes;
        public ushort Planes, BitsPixel;
        public IntPtr Bits;
    }

    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItemImageFactory
    {
        [PreserveSig]
        int GetImage(NativeSize size, int flags, out IntPtr bitmap);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHCreateItemFromParsingName(string path, IntPtr context, ref Guid id, out IShellItemImageFactory item);

    [DllImport("gdi32.dll")]
    static extern int GetObject(IntPtr handle, int size, out NativeBitmap info);

    [DllImport("gdi32.dll")]
    static extern bool DeleteObject(IntPtr handle);
}

// Office copies charts and shapes also as a metafile, which programs that cannot read .svg often can.
class DrawingToEmfFile : ClipboardToFile
{
    internal const uint EnhancedMetafile = 14;
    const uint MaxSize = 256u << 20;

    internal override string Name { get { return "Drawing to .emf file"; } }
    internal override ContentKind Kind { get { return ContentKind.Drawings; } }

    internal override string Description
    {
        get { return "Saves a chart, shape or drawing copied in Office or Visio as a scalable Windows metafile."; }
    }

    internal override string Reads { get { return "An enhanced metafile"; } }
    internal override string Creates { get { return "\"Drawing <date> <time>.emf\""; } }
    internal override string Limits { get { return "Up to 256 MB. Some programs put only a bitmap inside"; } }
    internal override string FileName { get { return "Drawing"; } }
    internal override string Extension { get { return ".emf"; } }

    internal override bool IsAvailable()
    {
        return ClipboardFormat.IsAvailable(EnhancedMetafile);
    }

    // The clipboard holds a handle, not the data itself.
    internal override byte[] Read()
    {
        if (!IsAvailable())
        {
            return null;
        }
        for (int attempt = 0; !OpenClipboard(IntPtr.Zero); attempt++)
        {
            if (attempt == 10) return null;
            System.Threading.Thread.Sleep(30);
        }
        try
        {
            IntPtr metafile = GetClipboardData(EnhancedMetafile); // Owned by the clipboard.
            uint size = metafile == IntPtr.Zero ? 0 : GetEnhMetaFileBits(metafile, 0, null);
            if (size == 0 || size > MaxSize)
            {
                return null;
            }
            var data = new byte[size];
            return GetEnhMetaFileBits(metafile, size, data) == size && IsMetafile(data) ? data : null;
        }
        finally
        {
            CloseClipboard();
        }
    }

    // The drawing as a picture on white, for programs that copy nothing else. 300 dots per inch, or fewer if it is large.
    internal static Bitmap Draw(byte[] data)
    {
        const double Dots = 300, MaxSide = 10000, MaxPixels = 32000000;
        if (!IsMetafile(data))
        {
            return null;
        }
        using (var stream = new MemoryStream(data))
        using (var metafile = new Metafile(stream))
        {
            // In hundredths of a millimeter
            double width = metafile.PhysicalDimension.Width * Dots / 2540, height = metafile.PhysicalDimension.Height * Dots / 2540;
            if (!(width > 0 && height > 0))
            {
                return null;
            }
            double scale = Math.Min(1, Math.Min(MaxSide / Math.Max(width, height), Math.Sqrt(MaxPixels / (width * height))));
            var image = new Bitmap(Math.Max(1, (int)Math.Round(width * scale)), Math.Max(1, (int)Math.Round(height * scale)), PixelFormat.Format24bppRgb);
            image.SetResolution((float)(Dots * scale), (float)(Dots * scale));
            using (Graphics graphics = Graphics.FromImage(image))
            {
                graphics.Clear(Color.White);
                graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                graphics.DrawImage(metafile, new Rectangle(0, 0, image.Width, image.Height));
            }
            return image;
        }
    }

    // The first record is the header, with " EMF" at offset 40.
    internal static bool IsMetafile(byte[] data)
    {
        return data != null && data.Length >= 88 && BitConverter.ToInt32(data, 0) == 1 && BitConverter.ToInt32(data, 40) == 0x464D4520;
    }

    [DllImport("user32.dll")]
    static extern bool OpenClipboard(IntPtr window);

    [DllImport("user32.dll")]
    static extern bool CloseClipboard();

    [DllImport("user32.dll")]
    static extern IntPtr GetClipboardData(uint format);

    [DllImport("gdi32.dll")]
    static extern uint GetEnhMetaFileBits(IntPtr metafile, uint size, byte[] data);
}
