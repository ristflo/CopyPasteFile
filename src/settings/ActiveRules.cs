using System;
using System.Collections.Generic;
using System.IO;

// The rules in use.
static class ActiveRules
{
    static List<Rule> rules = new List<Rule>();
    static DateTime fileTime;

    // Throws a FormatException if there is a mistake in the settings, and then keeps the old rules.
    internal static void Load()
    {
        DateTime observed = File.GetLastWriteTimeUtc(Settings.FilePath);
        rules = Settings.Load().Rules.FindAll(delegate(Rule rule) { return rule.Active; });
        fileTime = observed;
    }

    // True if the settings file has changed since the last call of Load.
    internal static bool AreOutdated()
    {
        return File.GetLastWriteTimeUtc(Settings.FilePath) != fileTime;
    }

    // The conversions that can save what is on the clipboard now, in the order of the settings.
    internal static List<ClipboardToFile> ToFile()
    {
        var result = new List<ClipboardToFile>();
        RunningApp source = RunningApp.OfClipboard();
        foreach (Rule rule in rules)
        {
            var conversion = rule.Conversion as ClipboardToFile;
            if (conversion != null && RunningApp.IsIn(rule.From, source)
                && rule.To.Exists(delegate(ProgramEntry program)
                {
                    return program.Executables.Exists(delegate(Executable e) { return e.Enabled && e.IsExplorer; });
                }) && IsAvailable(conversion))
            {
                result.Add(conversion);
            }
        }
        return result;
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

    // The rules for pasting the contents of a copied file in a program.
    internal static List<Rule> FromFile(RunningApp target)
    {
        return rules.FindAll(delegate(Rule rule)
        {
            return rule.Conversion is FileToClipboard && RunningApp.IsIn(rule.To, target);
        });
    }
}
