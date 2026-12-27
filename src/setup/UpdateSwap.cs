// Puts a prepared update in place while the program runs. Windows lets a running program be renamed, but not
// overwritten: it becomes <name>.old, the new one takes its place and is started, and that one deletes the old file.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

static class UpdateSwap
{
    internal const string OldSuffix = ".old";

    internal static void Apply(string exe, string prepared, bool installFolder)
    {
        string folder = Path.GetDirectoryName(exe), old = exe + OldSuffix;
        List<string> documents = AppFiles.Documents(folder, installFolder); // Decided before anything moves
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
        if (File.Exists(exe + OldSuffix))
        {
            File.Delete(exe);
            File.Move(exe + OldSuffix, exe);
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
