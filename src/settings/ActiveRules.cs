using System;
using System.Collections.Generic;
using System.IO;

// The rules in use.
static class ActiveRules
{
    static List<Rule> rules = new List<Rule>();
    static List<ProgramEntry> programs = new List<ProgramEntry>();
    static string fileState;

    // For the names of new files
    internal static string NameTemplate = FileNames.Default;

    // Throws a FormatException if there is a mistake in the settings, and then keeps the old rules.
    internal static void Load()
    {
        string observed = StateOfFile();
        Settings settings = Settings.Load();
        rules = settings.Rules.FindAll(delegate(Rule rule) { return rule.Active; });
        programs = settings.Programs;
        NameTemplate = settings.NameTemplate;
        fileState = observed;
    }

    // True if the settings file has changed since the last call of Load.
    internal static bool AreOutdated()
    {
        return StateOfFile() != fileState;
    }

    // With the length, because a file that was restored from a backup can have the same time.
    static string StateOfFile()
    {
        var file = new FileInfo(Settings.FilePath);
        return file.Exists ? file.LastWriteTimeUtc.Ticks + " " + file.Length : "";
    }

    // The conversions that can save what is on the clipboard now, in the order of the settings.
    internal static List<ClipboardToFile> ToFile()
    {
        var result = new List<ClipboardToFile>();
        RunningApp source = RunningApp.OfClipboard();
        foreach (Rule rule in rules)
        {
            if (SavesFrom(rule, source) && IsAvailable((ClipboardToFile)rule.Conversion))
            {
                result.Add((ClipboardToFile)rule.Conversion);
            }
        }
        return result;
    }

    // Whether any conversion is meant for the program that has copied something, without looking at the clipboard's data.
    internal static bool MaySaveFile()
    {
        RunningApp source = RunningApp.OfClipboard();
        return rules.Exists(delegate(Rule rule) { return SavesFrom(rule, source); });
    }

    static bool SavesFrom(Rule rule, RunningApp source)
    {
        return rule.Conversion is ClipboardToFile && RunningApp.IsIn(rule.From, source)
            && rule.To.Exists(delegate(ProgramEntry program)
            {
                return program.Executables.Exists(delegate(Executable e) { return e.Enabled && e.IsExplorer; });
            });
    }

    // One that cannot be checked, for example because another program uses the clipboard, must not stop the others.
    static bool IsAvailable(ClipboardToFile conversion)
    {
        try
        {
            return conversion.IsAvailable();
        }
        catch (Exception)
        {
            return false;
        }
    }

    // The name of a running program for the user: the one in the settings, or else its own. Empty for an unknown program.
    internal static string NameOf(RunningApp running)
    {
        if (running == null)
        {
            return "";
        }
        ProgramEntry entry = programs.Find(delegate(ProgramEntry p) { return RunningApp.IsIn(new List<ProgramEntry> { p }, running); });
        return entry != null ? entry.Name : running.Title;
    }

    // The rules for pasting the contents of a copied file in a program.
    internal static List<Rule> FromFile(RunningApp target)
    {
        return rules.FindAll(delegate(Rule rule)
        {
            return rule.Conversion is FileToClipboard && RunningApp.IsIn(rule.To, target);
        });
    }
}
