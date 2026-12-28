using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

// A rename changes the path, but the volume and file index follow the file.
// Also compare the contents, since editors can preserve both size and timestamp.
sealed class PastedFile
{
    readonly FileInformation identity;
    readonly byte[] digest;

    internal string FilePath { get; private set; }

    // The previous file, if it could not be deleted after Convert. Null otherwise.
    internal string Leftover { get; private set; }

    PastedFile(FileStream stream, byte[] data, bool track)
    {
        if (track && GetFileInformationByHandle(stream.SafeFileHandle, out identity)
            && (identity.IndexHigh != 0 || identity.IndexLow != 0))
        {
            using (var hash = SHA256.Create())
            {
                digest = hash.ComputeHash(data);
            }
        }
    }

    internal bool CanTrack { get { return digest != null; } }

    internal bool MatchesData(byte[] data)
    {
        using (var hash = SHA256.Create())
        {
            return CanTrack && data != null && hash.ComputeHash(data).SequenceEqual(digest);
        }
    }

    internal bool Matches(string path)
    {
        if (!CanTrack || !File.Exists(path))
        {
            return false;
        }
        using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        using (var hash = SHA256.Create())
        {
            FileInformation info;
            return GetFileInformationByHandle(stream.SafeFileHandle, out info)
                && info.Volume == identity.Volume && info.IndexHigh == identity.IndexHigh
                && info.IndexLow == identity.IndexLow && info.Links == 1
                && stream.Length == ((long)identity.SizeHigh << 32 | identity.SizeLow)
                && hash.ComputeHash(stream).SequenceEqual(digest);
        }
    }

    internal static PastedFile Create(string folder, string name, string extension, byte[] data, bool track)
    {
        return Publish(folder, name, extension, data, track, null, null);
    }

    internal PastedFile Convert(string path, string name, string extension, byte[] data)
    {
        return Publish(Path.GetDirectoryName(path), name, extension, data, true, this, path);
    }

    static PastedFile Publish(string folder, string name, string extension, byte[] data, bool track,
        PastedFile original, string oldPath)
    {
        PastedFile result = null;
        using (var staged = new StagedFile(folder, delegate(FileStream stream)
        {
            stream.Write(data, 0, data.Length);
            stream.Flush(); // Capture the size from the file handle after flushing buffered writes.
            result = new PastedFile(stream, data, track);
        }))
        {
            string leftover = null;
            result.FilePath = original == null
                ? PublishNew(staged.FilePath, folder, name, extension)
                : original.Switch(staged.FilePath, oldPath, folder, name, extension, out leftover);
            result.Leftover = leftover;
            return result;
        }
    }

    string Switch(string staged, string oldPath, string folder, string name, string extension, out string leftover)
    {
        leftover = null;
        const string changed = "The pasted file was changed or replaced. Its contents were left alone.";
        if (!Matches(oldPath))
        {
            throw new IOException(changed);
        }
        if ((File.GetAttributes(oldPath) & FileAttributes.ReadOnly) != 0)
        {
            throw new IOException("The pasted file is write-protected now.");
        }

        // Claim the old name by moving the file aside. Verify what we actually
        // moved before deleting it. This also works for an Explorer rename
        // where oldPath already has the requested extension.
        // The name tells what the file is, should it ever be left behind.
        string random = Path.GetRandomFileName();
        string backup = Path.Combine(folder, "Previous " + Path.GetFileNameWithoutExtension(random) + Path.GetExtension(oldPath));
        if (backup.Length >= 260)
        {
            backup = Path.Combine(folder, random);
        }
        File.Move(oldPath, backup);
        string published;
        try
        {
            if (!Matches(backup))
            {
                throw new IOException(changed);
            }
            published = PublishNew(staged, folder, name, extension);
        }
        catch
        {
            try
            {
                File.Move(backup, oldPath);
            }
            catch (Exception e)
            {
                throw new IOException("The previous file is still available at " + backup, e);
            }
            throw;
        }
        try
        {
            File.Delete(backup);
        }
        catch (Exception)
        {
            // For example open in another program now. The new file is complete, so both stay.
            leftover = backup;
            try
            {
                File.Move(backup, oldPath);
                leftover = oldPath;
            }
            catch (Exception)
            {
                // The old name is taken, or the file cannot be moved either.
            }
        }
        return published;
    }

    static string PublishNew(string staged, string folder, string name, string extension)
    {
        for (int n = 1; ; n++)
        {
            string path = Path.Combine(folder, name + (n == 1 ? "" : " (" + n + ")") + extension);
            if (Directory.Exists(path))
            {
                continue;
            }
            try
            {
                File.Move(staged, path);
                return path;
            }
            catch (IOException)
            {
                if (!File.Exists(path) && !Directory.Exists(path))
                {
                    throw;
                }
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct FileInformation
    {
        public uint Attributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME Created, Accessed, Written;
        public uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }

    [DllImport("kernel32.dll")]
    static extern bool GetFileInformationByHandle(SafeFileHandle handle, out FileInformation info);
}
