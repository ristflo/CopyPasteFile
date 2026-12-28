// Puts a prepared update in place while the program runs. Windows lets a running program be renamed, but not
// overwritten: it becomes <name>.old, the new one takes its place and is started, and that one deletes the old file.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

static class UpdateSwap
{
    internal const string OldSuffix = ".old";

    internal static void Apply(string exe, string prepared)
    {
        string old = exe + OldSuffix;
        // Without the program, the old file is the only copy, which a second update at the same time must not delete.
        if (!File.Exists(exe)) throw new FileNotFoundException(exe + " is missing. Another update may be running.");
        if (!File.Exists(Path.Combine(prepared, AppFiles.Exe))) throw new FileNotFoundException("The downloaded files are missing.");
        File.Delete(old);
        File.Move(exe, old);
        try
        {
            File.Move(Path.Combine(prepared, AppFiles.Exe), exe);
        }
        catch
        {
            File.Move(old, exe);
            throw;
        }
    }

    // After the new program has started, so that there is nothing to undo.
    internal static void PublishDocuments(string folder, string prepared, bool installFolder)
    {
        List<string> documents = AppFiles.Documents(folder, installFolder);
        foreach (string name in new[] { AppFiles.Readme, AppFiles.License })
        {
            string target = Path.Combine(folder, name);
            if (File.Exists(target) && !documents.Contains(target)) continue; // Belongs to another program
            try
            {
                File.Copy(Path.Combine(prepared, name), target, true);
            }
            catch (IOException) { } // It runs without them.
            catch (UnauthorizedAccessException) { }
        }
    }

    // If the new program could not be started
    internal static void Undo(string exe)
    {
        string old = exe + OldSuffix;
        if (!File.Exists(old))
        {
            return;
        }
        try
        {
            File.Delete(exe);
            File.Move(old, exe);
        }
        catch (Exception e)
        {
            if (!(e is IOException || e is UnauthorizedAccessException)) throw;
            throw new IOException("The previous version could not be put back. It is still there as " + old + ".", e);
        }
    }

    internal static void CleanUp(string exe)
    {
        TryDelete(exe + OldSuffix);
        CleanUpDownloads(Path.GetDirectoryName(exe));
    }

    internal static void CleanUpDownloads(string dataFolder)
    {
        var files = new List<string>();
        var folders = new List<string>();
        AppFiles.Downloads(dataFolder, files, folders);
        Remove(files, folders);
    }

    // Only what belongs to this download; another one may be running.
    internal static void CleanUpDownload(string prepared)
    {
        var files = new List<string>();
        var folders = new List<string>();
        AppFiles.Download(prepared, files, folders);
        folders.Add(Path.GetDirectoryName(prepared));
        Remove(files, folders);
    }

    static void Remove(List<string> files, List<string> folders)
    {
        files.ForEach(TryDelete);
        foreach (string folder in folders)
        {
            try
            {
                if (!Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
            }
            catch (IOException) { } // The next update tries again.
            catch (UnauthorizedAccessException) { }
        }
    }

    internal static void TryDelete(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
