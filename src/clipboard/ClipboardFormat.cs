using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

// Access to the clipboard by the names of its formats.
static class ClipboardFormat
{
    internal const uint UnicodeText = 13;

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

    // The bytes as the program supplied them, or null if the format is missing or the clipboard is in use.
    // Not with Clipboard.GetData: it also accepts a serialized .NET object under any name and would run its code.
    // The clipboard can come from another computer, for example over Remote Desktop.
    internal static byte[] Read(string name)
    {
        if (name == null)
        {
            return null;
        }
        uint format = Id(name);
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
            long size = GlobalSize(memory).ToUInt64() > int.MaxValue ? -1 : (long)GlobalSize(memory).ToUInt64();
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
