// The names of new files, made from the template in the settings, such as "{type} {date} {time}".

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;

// What the placeholders stand for in one paste. What is not known stays empty.
class NameParts
{
    internal string Type = "", Program = "", Text = "", Folder = "";
    internal DateTime Time = DateTime.Now;
}

static class FileNames
{
    internal const string Default = "{type} {date} {time}";

    const int MaxTemplate = 100, MaxPart = 50, MaxName = 150;

    static readonly Regex Placeholder = new Regex(@"\{([A-Za-z]+)(?::([^{}]+))?\}");

    static readonly char[] Separators = { ' ', '-', '_', ',', '.' };

    // ---- The template ----------------------------------------------------------------------------------

    // Empty if it can be used.
    internal static string Problem(string template)
    {
        if (template.Trim() == "")
        {
            return "Enter a name, such as " + Default + ".";
        }
        if (template.Length > MaxTemplate)
        {
            return "Use at most " + MaxTemplate + " characters.";
        }
        foreach (Match match in Placeholder.Matches(template))
        {
            string problem = Problem(match);
            if (problem != "")
            {
                return problem;
            }
        }
        string rest = Placeholder.Replace(template, "");
        return rest.IndexOfAny(new[] { '{', '}' }) >= 0 ? "Write placeholders like {date}, in one pair of { }."
            : HasInvalid(rest) ? "A file name can't contain \\ / : * ? \" < > |" : "";
    }

    static string Problem(Match placeholder)
    {
        string format = placeholder.Groups[2].Value;
        switch (NameOf(placeholder))
        {
            case "date":
            case "time":
                try
                {
                    string value = format == "" ? "" : Format(DateTime.Now, format, "");
                    int wrong = value.IndexOfAny(Path.GetInvalidFileNameChars());
                    return wrong < 0 ? "" : placeholder.Value + " gives a \"" + value[wrong] + "\", which a file name can't contain.";
                }
                catch (FormatException)
                {
                    return placeholder.Value + " has a format that is not understood.";
                }
            case "n":
                return Regex.IsMatch(format, "^0{0,9}$") ? "" : "Write a number with leading zeros like {n:000}.";
            case "type":
            case "program":
            case "text":
            case "folder":
                return format == "" ? "" : "{" + NameOf(placeholder) + "} can't have a format.";
            default:
                return placeholder.Value + " is not a placeholder. Choose one with Insert.";
        }
    }

    internal static bool Uses(string template, string name)
    {
        return Placeholder.Matches(template).Cast<Match>().Any(delegate(Match match) { return NameOf(match) == name; });
    }

    static string NameOf(Match placeholder)
    {
        return placeholder.Groups[1].Value.ToLowerInvariant();
    }

    static string Format(DateTime time, string format, string usual)
    {
        // A single letter would be a standard format, such as d for the short date.
        return time.ToString(format == "" ? usual : format.Length == 1 ? "%" + format : format, CultureInfo.InvariantCulture);
    }

    static bool HasInvalid(string text)
    {
        return text.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0;
    }

    // ---- The name --------------------------------------------------------------------------------------

    // The name without its extension, for what is on the clipboard now.
    internal static string ForPaste(string template, string folder, ClipboardToFile used, List<ClipboardToFile> formats, ClipboardSnapshot clipboard)
    {
        var parts = new NameParts { Type = used.FileName, Folder = Path.GetFileName(folder.TrimEnd('\\')) };
        if (parts.Folder == "")
        {
            parts.Folder = folder; // A drive
        }
        if (Uses(template, "program"))
        {
            string program = ActiveRules.NameOf(RunningApp.OfClipboard());
            parts.Program = clipboard == null || clipboard.IsCurrent ? program : ""; // It may be the one of a newer copy.
        }
        if (Uses(template, "text"))
        {
            parts.Text = CopiedText(clipboard);
        }
        // Windows programs often fail with paths of 260 characters. The extension and a number come after the name.
        int maxLength = Math.Max(20, Math.Min(MaxName, 240 - folder.Length));
        return Fill(template, parts, Uses(template, "n") ? NamesIn(folder) : new HashSet<string>(),
            Extensions(formats), maxLength);
    }

    // All that count as a chosen format when they are at the end of a name
    internal static List<string> Extensions(List<ClipboardToFile> formats)
    {
        return formats.SelectMany(delegate(ClipboardToFile format) { return new[] { format.Extension, format.OtherExtension }; })
            .Where(delegate(string extension) { return extension != null; }).ToList();
    }

    // Only the beginning. Without it, the name is still useful, so a failure does not stop the paste.
    static string CopiedText(ClipboardSnapshot clipboard)
    {
        try
        {
            byte[] data = clipboard.Read(delegate
            {
                return ClipboardFormat.Read(ClipboardFormat.UnicodeText, 8000, true);
            });
            return data == null ? "" : ClipboardFormat.TextIn(data);
        }
        catch (Exception)
        {
            return "";
        }
    }

    // The names in the folder with and without their extensions, so that "Image 1.png" is not followed by "Image 1.jpg".
    static HashSet<string> NamesIn(string folder)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (string path in Directory.EnumerateFileSystemEntries(folder))
            {
                names.Add(Path.GetFileName(path));
                names.Add(Path.GetFileNameWithoutExtension(path));
            }
        }
        catch (IOException) { } // An existing file is never overwritten in any case.
        catch (UnauthorizedAccessException) { }
        return names;
    }

    // {n} is the lowest number whose name is not taken.
    internal static string Fill(string template, NameParts parts, HashSet<string> taken, List<string> extensions, int maxLength = MaxName)
    {
        for (int n = 1; ; n++)
        {
            string name = Fill(template, parts, n, extensions, maxLength);
            // One of the first numbers is free, unless the number itself was cut off.
            if (n > taken.Count || !taken.Contains(name))
            {
                return name;
            }
        }
    }

    static string Fill(string template, NameParts parts, int n, List<string> extensions, int maxLength)
    {
        string text = StartOf(parts.Text), name = Compose(template, parts, text, n);
        if (name.Length > maxLength)
        {
            name = Compose(template, parts, Shorten(text, text.Length - (name.Length - maxLength)), n);
        }
        name = Shorten(name, maxLength);
        // "notes.md" would look like a chosen format while the file is renamed.
        name = name.TrimEnd(' ', '.');
        string extension;
        while ((extension = extensions.Find(delegate(string e) { return name.EndsWith(e, StringComparison.OrdinalIgnoreCase); })) != null)
        {
            name = name.Substring(0, name.Length - extension.Length).TrimEnd(' ', '.');
        }
        if (name == "")
        {
            name = Compose(Default, parts, "", n);
        }
        // Names of devices, which Windows does not allow, also with an extension
        return Regex.IsMatch(name, @"^(con|prn|aux|nul|conin\$|conout\$|(com|lpt)[0-9\u00b9\u00b2\u00b3])\s*(\.|$)", RegexOptions.IgnoreCase)
            ? parts.Type + " " + name : name;
    }

    // A placeholder without a value takes the separator before it along, and the brackets around it.
    static string Compose(string template, NameParts parts, string text, int n)
    {
        var name = new StringBuilder();
        bool incomplete = false;
        int position = 0;
        foreach (Match match in Placeholder.Matches(template))
        {
            name.Append(template, position, match.Index - position);
            position = match.Index + match.Length;
            string value = ValueOf(match, parts, text, n);
            if (value == "")
            {
                incomplete = true;
                while (name.Length > 0 && Array.IndexOf(Separators, name[name.Length - 1]) >= 0)
                {
                    name.Length--;
                }
            }
            name.Append(value);
        }
        name.Append(template, position, template.Length - position);
        string result = name.ToString();
        if (incomplete)
        {
            result = Regex.Replace(result, @"\s*(\(\s*\)|\[\s*\])", "").Trim(Separators);
        }
        return Regex.Replace(result, @"\s+", " ").Trim();
    }

    static string ValueOf(Match placeholder, NameParts parts, string text, int n)
    {
        string format = placeholder.Groups[2].Value;
        switch (NameOf(placeholder))
        {
            case "type": return parts.Type;
            case "date": return Format(parts.Time, format, "yyyy-MM-dd");
            case "time": return Format(parts.Time, format, "HH-mm-ss");
            case "program": return Shorten(Clean(parts.Program), MaxPart);
            case "text": return text;
            case "folder": return Shorten(Clean(parts.Folder), MaxPart);
            case "n": return n.ToString(format == "" ? "0" : format, CultureInfo.InvariantCulture);
            default: return "";
        }
    }

    // The first line with a letter or a digit, without marks such as those of a heading or a list. Code says nothing.
    internal static string StartOf(string text)
    {
        text = text.TrimStart();
        if (Regex.IsMatch(text, @"^(<|\{|\(kicad|data:)", RegexOptions.IgnoreCase))
        {
            return "";
        }
        string line = text.Split('\r', '\n').FirstOrDefault(delegate(string l) { return l.Any(char.IsLetterOrDigit); }) ?? "";
        line = Regex.Replace(line.Trim(), @"^https?://(www\.)?", "", RegexOptions.IgnoreCase);
        return Shorten(Clean(line).TrimStart(' ', '#', '-', '*', '\u2022', '\u00b7', '.', '=', '_', '~', '+').TrimEnd(' ', '.', ',', ';', '-', '_'), MaxPart);
    }

    // Without what a file name can't contain, and without invisible characters, which can reverse the text.
    static string Clean(string text)
    {
        char[] invalid = Path.GetInvalidFileNameChars();
        var clean = new StringBuilder();
        foreach (char c in text)
        {
            if (char.GetUnicodeCategory(c) != UnicodeCategory.Format)
            {
                clean.Append(char.IsControl(c) || Array.IndexOf(invalid, c) >= 0 ? ' ' : c);
            }
        }
        return Regex.Replace(clean.ToString(), @"\s+", " ").Trim();
    }

    // At the end of a word, if there is one in the second half
    static string Shorten(string text, int length)
    {
        if (text.Length <= length)
        {
            return text;
        }
        if (length <= 0)
        {
            return "";
        }
        int end = text.LastIndexOf(' ', length);
        if (end < length / 2)
        {
            end = char.IsLowSurrogate(text[length]) ? length - 1 : length;
        }
        return text.Substring(0, end).TrimEnd(Separators);
    }
}
