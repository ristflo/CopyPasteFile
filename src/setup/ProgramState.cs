// What the program remembers besides the conversions, in a small file next to them: how to handle updates, and
// whether to run from this folder without asking to be installed.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

class ProgramState
{
    internal const string FileName = "CopyPasteFile.state.ini";

    internal bool CheckForUpdates = true, InstallUpdates, RunFromHere;
    internal DateTime? LastCheck; // UTC
    internal string SkippedVersion = "";

    internal static string Folder { get { return AppDomain.CurrentDomain.BaseDirectory; } }

    // Never fails: what cannot be read has its default.
    internal static ProgramState Load(string folder)
    {
        var state = new ProgramState();
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (string line in File.ReadAllLines(Path.Combine(folder, FileName)))
            {
                int split = line.IndexOf('=');
                if (split > 0 && !line.StartsWith("#")) values[line.Substring(0, split).Trim()] = line.Substring(split + 1).Trim();
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }

        string value;
        if (values.TryGetValue("check for updates", out value)) state.CheckForUpdates = value != "no";
        if (values.TryGetValue("install updates", out value)) state.InstallUpdates = value == "yes";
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

    // Reads the file again first, because the settings window and the update check can both write to it.
    internal static void Change(string folder, Action<ProgramState> change)
    {
        ProgramState state = Load(folder);
        change(state);
        var text = new StringBuilder("# Written by CopyPasteFile. The conversions are in conversions.ini.\r\n");
        text.AppendLine("check for updates = " + (state.CheckForUpdates ? "yes" : "no"));
        text.AppendLine("install updates = " + (state.InstallUpdates ? "yes" : "no"));
        if (state.RunFromHere) text.AppendLine("run from this folder = yes");
        if (state.SkippedVersion != "") text.AppendLine("skipped version = " + state.SkippedVersion);
        if (state.LastCheck != null) text.AppendLine("last check = " + state.LastCheck.Value.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));

        string target = Path.Combine(folder, FileName);
        byte[] data = new UTF8Encoding(false).GetBytes(text.ToString());
        using (var staged = new StagedFile(folder, delegate(FileStream stream) { stream.Write(data, 0, data.Length); }))
        {
            if (File.Exists(target)) File.Replace(staged.FilePath, target, null);
            else File.Move(staged.FilePath, target);
        }
    }
}
