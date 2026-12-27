// Reads picture formats that .NET's Bitmap does not know, with the decoders installed in Windows (WIC).
// WPF could do this too, but would make the background program much larger.

using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

static class PictureDecoder
{
    // Fails if the extension for this format is not installed in Windows.
    // orientation is the value of the tag with the same name, or 1 if the picture is already upright.
    // largest chooses the largest of several pictures, as in an icon file; otherwise the first is used.
    internal static Bitmap Read(byte[] file, out int orientation, bool largest = false)
    {
        var bgra = new Guid("6FDDC324-4E03-4BFE-B185-3D77768DC90F"); // GUID_WICPixelFormat32bppBGRA
        var factory = (IFactory)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("CACAF262-9370-4615-A13B-9F5539DA4C0A")));
        IStream stream = null;
        IDecoder decoder = null;
        IFrame frame = null;
        ISource pixels = null;
        try
        {
            stream = SHCreateMemStream(file, file.Length);
            factory.CreateDecoderFromStream(stream, IntPtr.Zero, 0 /* read metadata on demand */, out decoder);
            decoder.GetFrame(0, out frame);
            if (largest)
            {
                frame = Largest(decoder, frame);
            }
            WICConvertBitmapSource(ref bgra, frame, out pixels);
            int width, height;
            pixels.GetSize(out width, out height);

            if (!ImageFileToPicture.Fits(width, height))
            {
                throw new InvalidDataException("The image exceeds 64 megapixels or has invalid dimensions.");
            }
            var image = new Bitmap(width, height, PixelFormat.Format32bppArgb);
            try
            {
                BitmapData data = image.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, image.PixelFormat);
                try
                {
                    pixels.CopyPixels(IntPtr.Zero, data.Stride, checked(data.Stride * height), data.Scan0);
                }
                finally
                {
                    image.UnlockBits(data);
                }
                orientation = ReadOrientation(frame);
                return image;
            }
            catch
            {
                image.Dispose();
                throw;
            }
        }
        finally
        {
            // The memory can be large, and the next garbage collection may be days away.
            foreach (object o in new object[] { pixels, frame, decoder, stream, factory })
            {
                if (o != null)
                {
                    Marshal.ReleaseComObject(o);
                }
            }
        }
    }

    static int ReadOrientation(IFrame frame)
    {
        IMetadata metadata = null;
        try
        {
            object value;
            frame.GetMetadataQueryReader(out metadata);
            metadata.GetMetadataByName("System.Photo.Orientation", out value);
            return Convert.ToInt32(value);
        }
        catch (Exception)
        {
            return 1; // Most pictures do not have it.
        }
        finally
        {
            if (metadata != null)
            {
                Marshal.ReleaseComObject(metadata);
            }
        }
    }

    // Releases the frames that are not chosen.
    static IFrame Largest(IDecoder decoder, IFrame first)
    {
        int count, width, height;
        decoder.GetFrameCount(out count);
        first.GetSize(out width, out height);
        IFrame best = first;
        long bestSize = (long)width * height;
        for (int i = 1; i < Math.Min(count, 64); i++)
        {
            IFrame other;
            decoder.GetFrame(i, out other);
            other.GetSize(out width, out height);
            if ((long)width * height > bestSize)
            {
                Marshal.ReleaseComObject(best);
                best = other;
                bestSize = (long)width * height;
            }
            else
            {
                Marshal.ReleaseComObject(other);
            }
        }
        return best;
    }

    // The interfaces are declared up to the last method used. Unused methods only keep the positions.

    [ComImport, Guid("EC5EC8A9-C395-4314-9C77-54D7A935FF70"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IFactory
    {
        void CreateDecoderFromFilename();
        void CreateDecoderFromStream(IStream stream, IntPtr vendor, int options, out IDecoder decoder);
    }

    [ComImport, Guid("9EDDE9E7-8DEE-47EA-99DF-E6FAF2ED44BF"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDecoder
    {
        void QueryCapability();
        void Initialize();
        void GetContainerFormat();
        void GetDecoderInfo();
        void CopyPalette();
        void GetMetadataQueryReader();
        void GetPreview();
        void GetColorContexts();
        void GetThumbnail();
        void GetFrameCount(out int count);
        void GetFrame(int index, out IFrame frame);
    }

    [ComImport, Guid("00000120-A8F2-4877-BA0A-FD2B6645FB94"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ISource
    {
        void GetSize(out int width, out int height);
        void GetPixelFormat();
        void GetResolution();
        void CopyPalette();
        void CopyPixels(IntPtr rectangle, int stride, int size, IntPtr pixels);
    }

    // Starts with the methods of ISource.
    [ComImport, Guid("3B16811B-6A43-4EC9-A813-3D930C13B940"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IFrame
    {
        void GetSize(out int width, out int height);
        void GetPixelFormat();
        void GetResolution();
        void CopyPalette();
        void CopyPixels();
        void GetMetadataQueryReader(out IMetadata metadata);
    }

    [ComImport, Guid("30989668-E1C9-4597-B395-458EEDB808DF"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMetadata
    {
        void GetContainerFormat();
        void GetLocation();
        void GetMetadataByName([MarshalAs(UnmanagedType.LPWStr)] string name, [MarshalAs(UnmanagedType.Struct)] out object value);
    }

    [DllImport("windowscodecs.dll", PreserveSig = false)]
    static extern void WICConvertBitmapSource(ref Guid format, IFrame source, out ISource result);

    [DllImport("shlwapi.dll")]
    static extern IStream SHCreateMemStream(byte[] data, int size);
}
