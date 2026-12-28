// The settings: the names of new files, the programs, and for each conversion whether it is used and between which of
// them.
//
// They are stored in conversions.ini next to the program. The file is written by the settings window,
// but can also be edited by hand. The conversions.ini in the source folder holds the defaults and is
// built into the program.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;

// One of the executables a program name stands for: a certain file, or every file with a name.
class Executable
{
    internal string FileName = "";
    internal string Folder = "";  // Empty for all folders
    internal string Version = ""; // The main version, or empty for all versions
    internal bool Enabled = true;

    // Accepts a file name or a full path.
    internal static Executable FromText(string file)
    {
        return IsFullPath(file)
            ? new Executable { FileName = Path.GetFileName(file), Folder = Path.GetDirectoryName(file) }
            : new Executable { FileName = file };
    }

    internal static bool IsFullPath(string file)
    {
        return Regex.IsMatch(file, @"^([a-z]:|\\\\[^\\/:*?""<>|]+\\[^\\/:*?""<>|]+)(\\[^\\/:*?""<>|]+)+\.exe$", RegexOptions.IgnoreCase);
    }

    internal static bool IsFileName(string file)
    {
        return Regex.IsMatch(file, @"^[^\\/:*?""<>|]+\.exe$", RegexOptions.IgnoreCase);
    }

    internal string FullPath
    {
        get { return Folder == "" ? FileName : Path.Combine(Folder, FileName); }
    }

    internal string ProcessName
    {
        get { return Path.GetFileNameWithoutExtension(FileName); }
    }

    internal bool IsExplorer
    {
        get { return FileName.Equals("explorer.exe", StringComparison.OrdinalIgnoreCase); }
    }

    // Whether it stands for this file, on or off.
    internal bool Covers(string path)
    {
        return Path.GetFileName(path).Equals(FileName, StringComparison.OrdinalIgnoreCase)
            && (Folder == "" || path.Equals(FullPath, StringComparison.OrdinalIgnoreCase))
            && (Version == "" || Version == RunningApp.VersionOf(path).ToString());
    }

    internal string VersionProblem()
    {
        return Regex.IsMatch(Version, @"^([1-9][0-9]{0,4})?$")
            ? "" : "The main version must be a whole number or empty.";
    }

    internal Executable Copy()
    {
        return (Executable)MemberwiseClone();
    }

    public override string ToString()
    {
        return FullPath + (Version == "" ? "" : ", version " + Version) + (Enabled ? "" : ", off");
    }
}

// A program that can be used in the lists of a rule.
class ProgramEntry
{
    internal static readonly ProgramEntry Any = new ProgramEntry { Name = "*" };
    internal static readonly ProgramEntry Unknown = new ProgramEntry { Name = "Unknown" };

    internal string Name = "";
    internal readonly List<Executable> Executables = new List<Executable>();

    internal bool IncludesExplorer
    {
        get { return Executables.Exists(delegate(Executable e) { return e.IsExplorer; }); }
    }

    // Whether both have an executable with the same file name, and not for different versions.
    internal bool Overlaps(ProgramEntry other)
    {
        return Executables.Exists(delegate(Executable a)
        {
            return other.Executables.Exists(delegate(Executable b)
            {
                return a.FileName.Equals(b.FileName, StringComparison.OrdinalIgnoreCase)
                    && (a.Version == b.Version || a.Version == "" || b.Version == "");
            });
        });
    }

    internal string NameProblem(List<ProgramEntry> all)
    {
        if (Name.Trim() == "")
        {
            return "Enter a name for the program.";
        }
        if (Name.Any(char.IsControl) || !Regex.IsMatch(Name, @"^[^,=#\[\]]+$"))
        {
            return "The name can't contain control characters or , = # [ ].";
        }
        if (Same(Any.Name) || Same(Unknown.Name) || all.Exists(delegate(ProgramEntry p) { return p != this && Same(p.Name); }))
        {
            return "The name \"" + Name.Trim() + "\" is already in use.";
        }
        return "";
    }

    internal void MakeNameUnique(List<ProgramEntry> all)
    {
        // Suffixes can resolve duplicates only. Start with a valid label.
        string basis = NameProblem(new List<ProgramEntry>()) == "" ? Name.Trim() : "New program";
        Name = basis;
        for (int n = 2; all.Exists(delegate(ProgramEntry p) { return p != this && Same(p.Name); }); n++)
        {
            Name = basis + " " + n;
        }
    }

    internal string ExecutablesProblem()
    {
        return Executables.Count == 0 ? "Add at least one executable." : "";
    }

    // Everything that stops saving
    internal List<string> Problems(List<ProgramEntry> all)
    {
        var problems = new List<string> { NameProblem(all), ExecutablesProblem() };
        problems.AddRange(Executables.ConvertAll(delegate(Executable e) { return e.VersionProblem(); }));
        problems.RemoveAll(delegate(string problem) { return problem == ""; });
        return problems;
    }

    bool Same(string name)
    {
        return Name.Trim().Equals(name.Trim(), StringComparison.OrdinalIgnoreCase);
    }
}

// How one conversion is used.
class Rule
{
    internal Conversion Conversion;
    internal bool Active = true;
    internal List<ProgramEntry> From = new List<ProgramEntry>(), To = new List<ProgramEntry>();

    internal string FromProblem()
    {
        return Active && From.Count == 0 ? "Choose where something is copied, or turn the conversion off." : "";
    }

    internal string ToProblem()
    {
        if (Active && To.Count == 0)
        {
            return "Choose where it is pasted, or turn the conversion off.";
        }
        ProgramEntry impossible = To.Find(delegate(ProgramEntry program) { return !Conversion.CanPasteIn(program); });
        return impossible == null ? "" : "Files can't be pasted in \"" + impossible.Name.Trim() + "\", only in Explorer.";
    }
}

class Settings
{
    internal const string FileName = "conversions.ini";

    internal readonly List<ProgramEntry> Programs = new List<ProgramEntry>();
    internal readonly List<Rule> Rules = new List<Rule>(); // One for each conversion
    internal string NameTemplate = FileNames.Default;      // For new files; see FileNames.cs

    internal static string FilePath
    {
        get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, FileName); }
    }

    // Throws a FormatException that names the line if there is a mistake in the file.
    internal static Settings Load()
    {
        string text;
        return Load(out text);
    }

    internal static Settings Load(out string text)
    {
        text = ReadFile();
        return text == null ? Defaults() : Parse(text);
    }

    static string ReadFile()
    {
        try
        {
            return File.ReadAllText(FilePath);
        }
        catch (FileNotFoundException)
        {
            return null;
        }
    }

    internal static Settings Defaults()
    {
        using (var reader = new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream(FileName)))
        {
            Settings settings = Read(reader.ReadToEnd());
            if (settings.Rules.Count != Conversion.CreateAll().Length)
            {
                throw new FormatException("The default settings don't contain every conversion.");
            }
            return settings;
        }
    }

    // Conversions that are missing, because they are newer than the text, get their defaults and are placed
    // after the conversion they follow there.
    internal static Settings Parse(string text)
    {
        Settings settings = Read(text);
        int position = 0;
        foreach (Rule rule in Defaults().Rules)
        {
            int index = settings.Rules.FindIndex(delegate(Rule r) { return r.Conversion.Name == rule.Conversion.Name; });
            if (index < 0)
            {
                rule.From = rule.From.ConvertAll(new Converter<ProgramEntry, ProgramEntry>(settings.FindOrAdd)).Distinct().ToList();
                rule.To = rule.To.ConvertAll(new Converter<ProgramEntry, ProgramEntry>(settings.FindOrAdd)).Distinct().ToList();
                index = position;
                settings.Rules.Insert(index, rule);
            }
            position = index + 1;
        }
        return settings;
    }

    // Whether the text of a conversions.ini belongs to this program: it can be read and has a section of it.
    internal static bool IsSettings(string text)
    {
        try
        {
            Read(text);
        }
        catch (FormatException)
        {
            return false;
        }
        return text.Split('\n').Any(delegate(string line) { return line.TrimStart().StartsWith("["); }); // Read knows all sections.
    }

    // Saves everything or nothing.
    internal void Save(string original)
    {
        string text = ToText();
        Parse(text); // Never publish settings that cannot be reopened.
        using (var staged = new StagedFile(Path.GetDirectoryName(FilePath), delegate(FileStream stream)
        {
            using (var writer = new StreamWriter(stream, Encoding.UTF8, 1024, true))
            {
                writer.Write(text);
            }
        }))
        {
            if (ReadFile() != original)
            {
                throw new IOException("The settings changed on disk. Reopen the window to load the changes.");
            }
            if (original == null)
            {
                File.Move(staged.FilePath, FilePath);
            }
            else
            {
                File.Replace(staged.FilePath, FilePath, null);
            }
        }
    }

    // All problems, each naming the program or the conversion.
    internal List<string> Problems()
    {
        var problems = new List<string>();
        if (FileNames.Problem(NameTemplate) != "")
        {
            problems.Add("File name: " + FileNames.Problem(NameTemplate));
        }
        foreach (ProgramEntry program in Programs)
        {
            foreach (string problem in program.Problems(Programs))
            {
                problems.Add(program.Name.Trim() == "" ? problem : program.Name.Trim() + ": " + problem);
            }
        }
        foreach (Rule rule in Rules)
        {
            foreach (string problem in new[] { rule.FromProblem(), rule.ToProblem() })
            {
                if (problem != "")
                {
                    problems.Add(rule.Conversion.Name + ": " + problem);
                }
            }
        }
        return problems;
    }

    internal string ToText()
    {
        var text = new StringBuilder();
        text.AppendLine("# The settings of CopyPasteFile, written by its settings window. It replaces the whole file,");
        text.AppendLine("# including any comments you add. The README explains how to edit it by hand.");
        text.AppendLine();
        text.AppendLine("[File names]");
        text.AppendLine("template = " + NameTemplate.Trim());
        text.AppendLine();
        text.AppendLine("[Programs]");
        foreach (ProgramEntry program in Programs)
        {
            foreach (Executable executable in program.Executables)
            {
                text.AppendLine(program.Name.Trim() + " = " + executable);
            }
        }
        foreach (Rule rule in Rules)
        {
            text.AppendLine();
            text.AppendLine("[" + rule.Conversion.Name + "]");
            text.AppendLine("active = " + (rule.Active ? "yes" : "no"));
            text.AppendLine("from = " + Names(rule.From));
            text.AppendLine("to = " + Names(rule.To));
        }
        return text.ToString();
    }

    // In the order of the programs, so that the order of clicks makes no difference.
    string Names(List<ProgramEntry> list)
    {
        var all = new List<ProgramEntry> { ProgramEntry.Any };
        all.AddRange(Programs);
        all.Add(ProgramEntry.Unknown);
        return string.Join(", ", all.FindAll(list.Contains).ConvertAll(delegate(ProgramEntry p) { return p.Name.Trim(); }));
    }

    ProgramEntry FindOrAdd(ProgramEntry program)
    {
        if (program == ProgramEntry.Any || program == ProgramEntry.Unknown)
        {
            return program;
        }
        // The same program can have another name in these settings.
        ProgramEntry found = Find(program.Name);
        if (found == null || !found.Overlaps(program))
        {
            found = Programs.Find(delegate(ProgramEntry p) { return p.Overlaps(program); });
        }
        if (found == null)
        {
            program.MakeNameUnique(Programs);
            found = program;
            Programs.Add(program);
        }
        return found;
    }

    ProgramEntry Find(string name)
    {
        return Programs.Find(delegate(ProgramEntry p) { return p.Name.Equals(name, StringComparison.OrdinalIgnoreCase); });
    }

    static Settings Read(string text)
    {
        var settings = new Settings();
        var unused = new List<Conversion>(Conversion.CreateAll());
        string[] lines = text.Replace("\r\n", "\n").Split('\n');
        bool programs = false, names = false;
        Rule rule = null;
        var seen = new List<string>();
        int sectionLine = 0;

        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i].Trim();
            if (line == "" || line[0] == '#')
            {
                continue;
            }
            bool heading = line[0] == '[' && line[line.Length - 1] == ']';
            if (heading)
            {
                CheckComplete(rule, seen, sectionLine);
                sectionLine = i + 1;
            }
            try
            {
                if (heading)
                {
                    string section = line.Substring(1, line.Length - 2).Trim();
                    programs = section.Equals("Programs", StringComparison.OrdinalIgnoreCase);
                    names = section.Equals("File names", StringComparison.OrdinalIgnoreCase);
                    rule = programs || names ? null : new Rule { Conversion = Take(unused, section) };
                    seen.Clear();
                    if (rule != null)
                    {
                        settings.Rules.Add(rule);
                    }
                    continue;
                }
                int equals = line.IndexOf('=');
                if (equals < 0 || (!programs && !names && rule == null))
                {
                    throw new FormatException("This line is not understood.");
                }
                string key = line.Substring(0, equals).Trim(), value = line.Substring(equals + 1).Trim();
                if (programs)
                {
                    settings.ReadProgram(key, value);
                }
                else if (names)
                {
                    settings.ReadTemplate(key, value);
                }
                else
                {
                    settings.ReadRule(rule, key.ToLowerInvariant(), value, seen);
                }
            }
            catch (FormatException e)
            {
                throw new FormatException("Line " + (i + 1) + ": " + (line.Length > 80 ? line.Substring(0, 80) + "\u2026" : line) + "\n" + e.Message);
            }
        }
        CheckComplete(rule, seen, sectionLine);
        return settings;
    }

    static void CheckComplete(Rule rule, List<string> seen, int sectionLine)
    {
        if (rule != null && !(seen.Contains("from") && seen.Contains("to")))
        {
            throw new FormatException("Line " + sectionLine + ": [" + rule.Conversion.Name + "] needs a \"from\" and a \"to\" line.");
        }
        if (rule != null && (rule.From.Count == 0 || rule.To.Count == 0))
        {
            rule.Active = false;
        }
    }

    void ReadTemplate(string key, string value)
    {
        if (!key.Equals("template", StringComparison.OrdinalIgnoreCase))
        {
            throw new FormatException("Expected a \"template\" line.");
        }
        if (FileNames.Problem(value) != "")
        {
            throw new FormatException(FileNames.Problem(value));
        }
        NameTemplate = value;
    }

    // Several lines with the same name are the executables of one program.
    void ReadProgram(string name, string value)
    {
        Match match = Regex.Match(value, @"^(.+?\.exe)(\s*,\s*version\s+(\S+?))?(\s*,\s*(off))?$", RegexOptions.IgnoreCase);
        string file = match.Groups[1].Value;
        if (!match.Success || !(Executable.IsFullPath(file) || Executable.IsFileName(file)))
        {
            throw new FormatException("Expected a program file such as \"Rhino.exe\" or its full path.");
        }
        Executable executable = Executable.FromText(file);
        executable.Version = match.Groups[3].Value;
        executable.Enabled = !match.Groups[5].Success;

        ProgramEntry program = Find(name) ?? new ProgramEntry { Name = name };
        program.Executables.Add(executable);
        List<string> problems = program.Problems(Programs);
        if (problems.Count > 0)
        {
            throw new FormatException(problems[0]);
        }
        if (!Programs.Contains(program))
        {
            Programs.Add(program);
        }
    }

    void ReadRule(Rule rule, string key, string value, List<string> seen)
    {
        if (seen.Contains(key) || (key != "active" && key != "from" && key != "to"))
        {
            throw new FormatException("Expected one \"from\", one \"to\" and at most one \"active\" line.");
        }
        seen.Add(key);
        if (key == "active")
        {
            if (value.ToLowerInvariant() != "yes" && value.ToLowerInvariant() != "no")
            {
                throw new FormatException("Expected \"yes\" or \"no\".");
            }
            rule.Active = value.ToLowerInvariant() == "yes";
            return;
        }

        foreach (string part in value.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
        {
            string name = part.Trim();
            ProgramEntry program = name == ProgramEntry.Any.Name ? ProgramEntry.Any
                : name.Equals(ProgramEntry.Unknown.Name, StringComparison.OrdinalIgnoreCase) ? ProgramEntry.Unknown
                : Find(name);
            if (program == null)
            {
                throw new FormatException("\"" + name + "\" is not defined under [Programs] above.");
            }
            if (key == "to" && !rule.Conversion.CanPasteIn(program))
            {
                throw new FormatException(rule.Conversion is ClipboardToFile
                    ? "Files can only be pasted in Explorer." : "\"Unknown\" is only possible in a \"from\" line.");
            }
            List<ProgramEntry> programs = key == "from" ? rule.From : rule.To;
            if (!programs.Contains(program))
            {
                programs.Add(program);
            }
        }
    }

    static Conversion Take(List<Conversion> unused, string name)
    {
        Conversion conversion = unused.Find(delegate(Conversion c)
        {
            return c.Name.Equals(name, StringComparison.OrdinalIgnoreCase);
        });
        if (conversion == null)
        {
            throw new FormatException("There is no such conversion, or it is listed twice.");
        }
        unused.Remove(conversion);
        return conversion;
    }
}
