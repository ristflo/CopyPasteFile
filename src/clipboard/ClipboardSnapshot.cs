using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

sealed class ClipboardChangedException : IOException
{
    internal ClipboardChangedException() : base("The clipboard changed during this paste. Please paste again.") { }
}

// One paste can read several formats, minutes apart. An application can
// replace the clipboard without changing the owner window or format list.
sealed class ClipboardSnapshot
{
    readonly Func<uint> sequence;
    readonly Func<IntPtr> owner;
    readonly IntPtr source;
    uint expected;

    internal ClipboardSnapshot() : this(GetClipboardSequenceNumber, GetClipboardOwner) { }

    internal ClipboardSnapshot(Func<uint> sequence, Func<IntPtr> owner)
    {
        this.sequence = sequence;
        this.owner = owner;
        expected = sequence();
        source = owner();
    }

    internal bool IsCurrent
    {
        get { return expected != 0 && sequence() == expected && owner() == source; }
    }

    internal byte[] Read(Func<byte[]> read, Func<bool> originalMatches = null)
    {
        if (!IsCurrent)
        {
            throw new ClipboardChangedException();
        }
        byte[] data = read();
        uint after = sequence();
        if (after != expected)
        {
            // Delayed rendering can advance the sequence during GetData.
            // Only accept a stable repeat from the original owner.
            if (source == IntPtr.Zero || owner() != source)
            {
                throw new ClipboardChangedException();
            }
            byte[] repeat = read();
            bool same = data == null ? repeat == null : repeat != null && data.SequenceEqual(repeat);
            if (!same || (originalMatches != null && !originalMatches()) || after != sequence() || owner() != source)
            {
                throw new ClipboardChangedException();
            }
            expected = after;
        }
        return data;
    }

    // After a read that failed and before anything was saved: it may have made the program supply its data, which counts
    // as a change. Another owner means that something else was copied, which this paste must not save.
    internal void AcceptFailedRead()
    {
        if (IsCurrent)
        {
            return;
        }
        uint now = sequence();
        if (now == 0 || source == IntPtr.Zero || owner() != source)
        {
            throw new ClipboardChangedException();
        }
        expected = now;
    }

    [DllImport("user32.dll")]
    internal static extern uint GetClipboardSequenceNumber();

    [DllImport("user32.dll")]
    static extern IntPtr GetClipboardOwner();
}
