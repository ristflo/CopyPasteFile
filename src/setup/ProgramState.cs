// What the program remembers besides the conversions, in a small file next to them: how to handle updates,
// whether the menu of folders has the entry, and whether to run from this folder without asking to be installed.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;

class ProgramState
{
    internal const string FileName = "CopyPasteFile.state.ini";

    internal bool CheckForUpdates = true, InstallUpdates, RunFromHere;
    internal bool? ShowInMenu; // Null if it was never chosen: off, but an entry of an older version stays.
    internal DateTime? LastCheck; // UTC
    internal string SkippedVersion = "";
    internal bool IsUnreadable; // The file exists, but cannot be read at the moment.

    internal static string Folder { get { return AppDomain.CurrentDomain.BaseDirectory; } }

    // Never fails. While the file cannot be read, nothing happens by itself, because it may say so.
    internal static ProgramState Load(string folder)
    {
        try
        {
            return Read(folder);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return new ProgramState { IsUnreadable = true, CheckForUpdates = false, RunFromHere = true };
    }

    // A value that is missing or not understood has its default.
    static ProgramState Read(string folder)
    {
        var state = new ProgramState();
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string line in ReadLines(Path.Combine(folder, FileName)))
        {
            int split = line.IndexOf('=');
            if (split > 0 && !line.StartsWith("#")) values[line.Substring(0, split).Trim()] = line.Substring(split + 1).Trim();
        }

        string value;
        if (values.TryGetValue("check for updates", out value)) state.CheckForUpdates = value != "no";
        if (values.TryGetValue("install updates", out value)) state.InstallUpdates = value == "yes";
        if (values.TryGetValue("show in menu", out value) && (value == "yes" || value == "no")) state.ShowInMenu = value == "yes";
        if (values.TryGetValue("run from this folder", out value)) state.RunFromHere = value == "yes";
        if (values.TryGetValue("skipped version", out value)) state.SkippedVersion = value;
        DateTime time;
        if (values.TryGetValue("last check", out value) && DateTime.TryParse(value, CultureInfo.InvariantCulture,
            DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out time))
        {
            state.LastCheck = time;
        }
        return state;
    }

    static string[] ReadLines(string file)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                return File.ReadAllLines(file);
            }
            catch (FileNotFoundException)
            {
                return new string[0];
            }
            catch (DirectoryNotFoundException)
            {
                return new string[0];
            }
            catch (IOException)
            {
                if (attempt == 3) throw;
                Thread.Sleep(50); // Another process may just be replacing it.
            }
        }
    }

    // Reads the file again first, because the settings window and the update check can both write to it, one after the
    // other. Fails if the file cannot be read, because its other values would be lost.
    internal static void Change(string folder, Action<ProgramState> change)
    {
        using (var one = new Mutex(false, @"Local\CopyPasteFile.State"))
        {
            bool taken;
            try
            {
                taken = one.WaitOne(5000);
            }
            catch (AbandonedMutexException)
            {
                taken = true; // The file is only ever replaced as a whole.
            }
            if (!taken) throw new IOException("The file " + FileName + " is in use.");
            try
            {
                ProgramState state = Read(folder);
                change(state);
                state.Write(folder);
            }
            finally
            {
                one.ReleaseMutex();
            }
        }
    }

    void Write(string folder)
    {
        var text = new StringBuilder("# Written by CopyPasteFile. The conversions are in conversions.ini.\r\n");
        text.AppendLine("check for updates = " + (CheckForUpdates ? "yes" : "no"));
        text.AppendLine("install updates = " + (InstallUpdates ? "yes" : "no"));
        if (ShowInMenu != null) text.AppendLine("show in menu = " + (ShowInMenu.Value ? "yes" : "no"));
        if (RunFromHere) text.AppendLine("run from this folder = yes");
        if (SkippedVersion != "") text.AppendLine("skipped version = " + SkippedVersion);
        if (LastCheck != null) text.AppendLine("last check = " + LastCheck.Value.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));

        string target = Path.Combine(folder, FileName);
        byte[] data = new UTF8Encoding(false).GetBytes(text.ToString());
        using (var staged = new StagedFile(folder, delegate(FileStream stream) { stream.Write(data, 0, data.Length); }))
        {
            if (File.Exists(target)) File.Replace(staged.FilePath, target, null);
            else File.Move(staged.FilePath, target);
        }
    }
}
