using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

// Access to the clipboard by the names of its formats.
static class ClipboardFormat
{
    internal const uint UnicodeText = 13;

    // The most that is read of any format. Some conversions allow less.
    internal const long MaxSize = 500L << 20;

    // The names under which programs offer SVG.
    internal static readonly string[] Svg = { "image/x-inkscape-svg", "image/svg+xml", "Scalable Vector Graphics" };

    internal static uint Id(string name)
    {
        return RegisterClipboardFormat(name);
    }

    internal static bool IsAvailable(string name)
    {
        return IsAvailable(Id(name));
    }

    internal static bool IsAvailable(uint format)
    {
        return IsClipboardFormatAvailable(format);
    }

    // The bytes as the program supplied them, or null if the format is missing or larger than maxSize, or the clipboard
    // is in use. With onlyStart, larger data is cut off instead. The size is checked before anything is copied.
    // Not with Clipboard.GetData: it also accepts a serialized .NET object under any name and would run its code.
    // The clipboard can come from another computer, for example over Remote Desktop.
    internal static byte[] Read(string name, long maxSize = MaxSize, bool onlyStart = false)
    {
        return name == null ? null : Read(Id(name), maxSize, onlyStart);
    }

    internal static byte[] Read(uint format, long maxSize, bool onlyStart = false)
    {
        if (!IsAvailable(format))
        {
            return null;
        }
        for (int attempt = 0; !OpenClipboard(IntPtr.Zero); attempt++)
        {
            if (attempt == 10)
            {
                return null;
            }
            System.Threading.Thread.Sleep(100); // As long as Windows Forms waits, for example for a clipboard manager.
        }
        try
        {
            IntPtr memory = GetClipboardData(format);
            if (memory == IntPtr.Zero)
            {
                return null;
            }
            long size = SizeToRead(GlobalSize(memory).ToUInt64(), maxSize, onlyStart);
            IntPtr address = size <= 0 ? IntPtr.Zero : GlobalLock(memory);
            if (address == IntPtr.Zero)
            {
                return null;
            }
            try
            {
                var data = new byte[size];
                Marshal.Copy(address, data, 0, (int)size);
                return data;
            }
            finally
            {
                GlobalUnlock(memory);
            }
        }
        finally
        {
            CloseClipboard();
        }
    }

    // 0 if nothing can be read. Windows can make the memory a little larger than the data.
    internal static long SizeToRead(ulong available, long maxSize, bool onlyStart)
    {
        const long Padding = 64;
        return onlyStart ? (long)Math.Min(available, (ulong)maxSize) : available <= (ulong)(maxSize + Padding) ? (long)available : 0;
    }

    // The text up to the zero at its end
    internal static string TextIn(byte[] data)
    {
        string text = Encoding.Unicode.GetString(data, 0, data.Length & ~1);
        int end = text.IndexOf('\0');
        return end < 0 ? text : text.Substring(0, end);
    }

    // The copied text, or null if there is none or it has more than maxLength characters.
    internal static string ReadText(int maxLength)
    {
        byte[] data = Read(UnicodeText, 2 * ((long)maxLength + 1));
        string text = data == null ? "" : TextIn(data);
        return text == "" || text.Length > maxLength ? null : text;
    }

    internal static bool StartsWith(byte[] data, string signature)
    {
        return data != null && data.Length >= signature.Length
            && Encoding.ASCII.GetString(data, 0, signature.Length) == signature;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern uint RegisterClipboardFormat(string name);

    [DllImport("user32.dll")]
    static extern bool IsClipboardFormatAvailable(uint format);

    [DllImport("user32.dll")]
    static extern bool OpenClipboard(IntPtr window);

    [DllImport("user32.dll")]
    static extern bool CloseClipboard();

    [DllImport("user32.dll")]
    static extern IntPtr GetClipboardData(uint format);

    [DllImport("kernel32.dll")]
    static extern UIntPtr GlobalSize(IntPtr memory);

    [DllImport("kernel32.dll")]
    static extern IntPtr GlobalLock(IntPtr memory);

    [DllImport("kernel32.dll")]
    static extern bool GlobalUnlock(IntPtr memory);
}
