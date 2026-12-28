using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Xml;

static class RegressionTests
{
    static readonly string Folder = AppDomain.CurrentDomain.BaseDirectory;
    static int checks;

    [STAThread]
    static int Main(string[] args)
    {
        try
        {
            if (!new DirectoryInfo(Folder).Name.StartsWith("tests-") || File.Exists(Settings.FilePath))
            {
                throw new InvalidOperationException("Run in an isolated directory with tests/run.ps1.");
            }
            foreach (Action suite in new Action[] { Configuration, Files, Names, ClipboardChanges, Tables, Conversions, EdgeCaseTests.EdgeCases, Windows, SetupTests.Setup })
            {
                // With arguments, only the suites they name, so that several processes can share the work.
                if (args.Length > 0 && !args.Contains(suite.Method.Name)) continue;
                suite();
                Console.WriteLine("Passed " + suite.Method.Name);
            }
            Console.WriteLine("Passed " + checks + " checks.");
            return 0;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine(e);
            return 1;
        }
    }

    internal static void Check(bool condition, string name)
    {
        if (!condition) throw new Exception("Failed: " + name);
        checks++;
    }

    internal static void Throws<T>(Action action, string name) where T : Exception
    {
        try { action(); }
        catch (T) { checks++; return; }
        throw new Exception("Expected " + typeof(T).Name + ": " + name);
    }

    static void Configuration()
    {
        Settings defaults = Settings.Defaults();
        Check(defaults.Problems().Count == 0 && defaults.Rules.Count == Conversion.CreateAll().Length, "default coverage");
        Check(Settings.Parse(defaults.ToText()).ToText() == defaults.ToText(), "settings round trip");
        Converter<string, int> position = extension => defaults.Rules.FindIndex(r => r.Conversion is ClipboardToFile && ((ClipboardToFile)r.Conversion).Extension == extension);
        Check(new[] { ".md", ".html", ".rtf" }.All(e => position(".txt") < position(e))
            && new[] { ".csv", ".mml", ".png", ".json", ".patch", ".kicad_pcb", ".gh", ".url" }.All(e => position(".txt") > position(e)), "text is saved as .txt, except for special kinds");
        string partial = "[Programs]\nExplorer = other.exe\nWriter = winword.exe\n"
            + "[Text file to text]\nfrom = Writer, writer\nto = Writer, Writer";
        Settings migrated = Settings.Parse(partial);
        Rule text = migrated.Rules.Single(r => r.Conversion is TextFileToText);
        Check(text.From.Count == 1 && text.To.Count == 1, "duplicate programs");
        Check(migrated.Problems().Count == 0, "conflicting default name");
        Check(Settings.Parse(migrated.ToText()).ToText() == migrated.ToText(), "migration round trip");
        Throws<FormatException>(() => Settings.Parse("[Text file to text]\nfrom = *\nto = Unknown"), "unknown target");
        try
        {
            Settings.Parse("\n[Text file to text]\nfrom = *");
            throw new Exception("Missing key accepted");
        }
        catch (FormatException e) { Check(e.Message.Contains("Line 2:"), "missing key line"); }
        var all = new List<ProgramEntry> { new ProgramEntry { Name = "New program" } };
        foreach (string name in new[] { "Bad#Name copy", "Unknown", "bad\nname", "*", "new PROGRAM" })
        {
            var entry = new ProgramEntry { Name = name };
            entry.MakeNameUnique(all);
            Check(entry.NameProblem(all) == "", "valid unique duplicate");
            all.Add(entry);
        }
        Throws<OperationCanceledException>(() => ProgramFinder.Similar(new List<Executable>(), new CancellationToken(true)), "cancelled search");
        defaults.Save(null);
        ActiveRules.Load();
        Check(!ActiveRules.AreOutdated(), "initial rule load");
        string original = File.ReadAllText(Settings.FilePath);
        File.WriteAllText(Settings.FilePath, "[broken]");
        File.SetLastWriteTimeUtc(Settings.FilePath, DateTime.UtcNow.AddMinutes(-1));
        Throws<FormatException>(ActiveRules.Load, "malformed reload");
        Check(ActiveRules.AreOutdated(), "retry failed reload");
        Throws<IOException>(() => defaults.Save(original), "external settings change");
        Check(File.ReadAllText(Settings.FilePath) == "[broken]", "preserve external edit");
        defaults.Save("[broken]");
        Check(Settings.Load().ToText() == original, "replace invalid file after explicit load");
        File.Delete(Settings.FilePath);
    }

    static void Files()
    {
        byte[] bytes = { 1, 2, 3 };
        string existing = Path.Combine(Folder, "plan.txt");
        File.WriteAllText(existing, "keep");
        Directory.CreateDirectory(Path.Combine(Folder, "plan (2).txt"));
        PastedFile saved = PastedFile.Create(Folder, "plan", ".txt", bytes, true);
        Check(Path.GetFileName(saved.FilePath) == "plan (3).txt", "file and directory collisions");
        Check(File.ReadAllText(existing) == "keep" && saved.Matches(saved.FilePath), "original still present");
        string renamed = Path.Combine(Folder, "renamed.csv");
        File.Move(saved.FilePath, renamed);
        Check(saved.Matches(renamed), "identity after rename");
        saved = saved.Convert(renamed, "renamed", ".csv", new byte[] { 4, 5 });
        Check(saved.FilePath == renamed && File.ReadAllBytes(renamed).SequenceEqual(new byte[] { 4, 5 }), "same-path conversion");
        Check(saved.MatchesData(new byte[] { 4, 5 }) && !saved.MatchesData(bytes), "clipboard anchor");
        Throws<IOException>(() => saved.Convert(renamed, @"missing\file", ".txt", bytes), "failed publish");
        Check(saved.Matches(renamed), "rollback after failed publish");
        DateTime timestamp = File.GetLastWriteTimeUtc(renamed);
        File.WriteAllBytes(renamed, new byte[] { 6, 7 });
        File.SetLastWriteTimeUtc(renamed, timestamp);
        Throws<IOException>(() => saved.Convert(renamed, "plan", ".txt", bytes), "same-size edit");
        Check(File.ReadAllBytes(renamed)[0] == 6, "edited bytes survive");
        File.Move(renamed, renamed + ".bak");
        File.WriteAllBytes(renamed, new byte[] { 4, 5 });
        Check(!saved.Matches(renamed), "different file with identical bytes");
        Check(Directory.GetFiles(Folder).Length == 4, "no orphan temporary files");
        Throws<IOException>(() => new StagedFile(Folder, delegate(FileStream stream)
        {
            stream.WriteByte(42);
            throw new IOException("Simulated disk full");
        }), "interrupted output");
        Check(Directory.GetFiles(Folder).Length == 4, "failed write cleaned up");
        Check(FileToClipboard.ReadAll(renamed, 1) == null, "input byte limit");
        Check(FileToClipboard.ReadAll(renamed, 2).Length == 2, "exact input limit");
    }

    static void Names()
    {
        var parts = new NameParts { Type = "Image", Program = "Word", Text = "Plan", Folder = "Site", Time = new DateTime(2026, 3, 4, 5, 6, 7) };
        var none = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var png = new List<string> { ".png", ".md" };
        Func<string, string> fill = delegate(string template)
        {
            Check(FileNames.Problem(template) == "", "valid template " + template + ": " + FileNames.Problem(template));
            return FileNames.Fill(template, parts, none, png);
        };
        Check(fill(FileNames.Default) == "Image 2026-03-04 05-06-07", "the default name is the one of earlier versions");
        Check(fill("{Program}_{TEXT} in {folder}, {type}") == "Word_Plan in Site, Image", "all parts of a name");
        Check(fill("{date:yyMMdd} {time:HHmm} {date:d} {date:MMMM} {time:HH'h'mm} {n:000}") == "260304 0506 4 March 05h06 001", "formats");
        Check(fill("{type}.md") == "Image" && fill("v1.2 {type}...") == "v1.2 Image", "no other format at the end");

        // Without a program and a text
        parts.Program = parts.Text = "";
        Check(fill("{type} - {program} - {date}") == "Image - 2026-03-04" && fill("{program} - {type}") == "Image" && fill("{type}_{text}_{n}") == "Image_1"
            && fill("{type} ({program}) {n}") == "Image 1" && fill("{type} [{text}]") == "Image", "separators of missing parts");
        Check(fill("{text}") == "Image 2026-03-04 05-06-07" && fill("_{type}_") == "_Image_", "a name in any case, and marks at the ends");

        var problems = new Dictionary<string, string>
        {
            { "", "Enter" }, { "  ", "Enter" }, { "a/b", "can't contain" }, { "a:{date}", "can't contain" }, { "{date", "in one pair" }, { "{}", "in one pair" },
            { "{{date}}", "in one pair" }, { "{day}", "not a placeholder" }, { "{time:HH:mm}", "gives a \":\"" }, { "{date:dd/MM}", "gives a \"/\"" }, { "{date:'}", "not understood" },
            { "{n:0a}", "{n:000}" }, { "{type:x}", "can't have a format" }, { new string('a', 101), "at most" }, { "a\nb", "can't contain" }
        };
        foreach (KeyValuePair<string, string> problem in problems)
        {
            Check(FileNames.Problem(problem.Key).Contains(problem.Value), "problem of " + problem.Key + ": " + FileNames.Problem(problem.Key));
        }

        // The number
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "image 1", "Image 2", "Image 4" };
        Check(FileNames.Fill("{type} {n}", parts, taken, png) == "Image 3" && FileNames.Fill("{type} {n:00}", parts, taken, png) == "Image 01", "the lowest free number");
        taken.Add(new string('a', 90));
        Check(FileNames.Fill(new string('a', 90) + " {n}", parts, taken, png, 90) == new string('a', 90), "a number that does not fit ends the search");

        // The beginning of a text
        var starts = new Dictionary<string, string>
        {
            { "\r\n  \n# Meeting: 14:30?\r\nmore", "Meeting 14 30" }, { "---\n- first\n- second", "first" }, { "a\tb\tc", "a b c" }, { "https://www.example.com/a?b=1", "example.com a b=1" },
            { "<svg/>", "" }, { "{\"a\": 1}", "" }, { "data:image/png;base64,AAAA", "" }, { "(kicad_pcb", "" }, { "(a) first", "(a) first" }, { "...", "" }, { "", "" },
            { "abc\u202etxt.exe", "abctxt.exe" }, { "\u00dcbersicht f\u00fcr \u4e2d\u6587", "\u00dcbersicht f\u00fcr \u4e2d\u6587" },
            { "one two three four five six seven eight nine ten eleven", "one two three four five six seven eight nine ten" }, { new string('x', 80), new string('x', 50) },
            { new string('x', 49) + "\ud83d\ude00y", new string('x', 49) }
        };
        foreach (KeyValuePair<string, string> start in starts)
        {
            Check(FileNames.StartOf(start.Key) == start.Value, "beginning of " + start.Key + ": " + FileNames.StartOf(start.Key));
        }
        parts.Text = "notes.md";
        Check(fill("{type} {text}") == "Image notes", "an extension in the text is not a chosen format");
        parts.Text = "con";
        Check(fill("{text}") == "Image con" && fill("{text}.a") == "Image con.a" && fill("{text}tract") == "contract", "names of devices");
        parts.Text = "one two three four five six seven eight nine ten";
        Check(FileNames.Fill("{text} {date}", parts, none, png, 30) == "one two three four 2026-03-04", "a long path shortens the text first");

        // Saving with it, without the clipboard's owner and text
        string folder = Path.Combine(Folder, "names");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "names Text 1.jpg"), "");
        Directory.CreateDirectory(Path.Combine(folder, "names Text 2"));
        var text = new TextToTxtFile();
        Check(FileNames.ForPaste("{folder} {type} {n}", folder, text, new List<ClipboardToFile> { text }, null) == "names Text 3", "numbers across file types and folders");
        Check(FileNames.ForPaste("{folder}", @"C:\", text, new List<ClipboardToFile> { text }, null) == "C", "name of a drive");

        // In the settings
        Settings settings = Settings.Defaults();
        Check(settings.NameTemplate == FileNames.Default && Settings.Parse("[Programs]\nExplorer = explorer.exe").NameTemplate == FileNames.Default, "default name in older settings");
        settings.NameTemplate = " {date:yyMMdd} [{type}] = # {n} ";
        Check(settings.Problems().Count == 0 && Settings.Parse(settings.ToText()).NameTemplate == "{date:yyMMdd} [{type}] = # {n}", "name in the settings file");
        settings.NameTemplate = "{x}";
        Check(settings.Problems().Single().StartsWith("File name: {x}"), "problem of the name");
        try
        {
            Settings.Parse("[File names]\ntemplate = {x}");
            throw new Exception("Wrong template accepted");
        }
        catch (FormatException e) { Check(e.Message.StartsWith("Line 2:"), "line of a wrong name"); }
        Throws<FormatException>(() => Settings.Parse("[File names]\nname = a"), "unknown key for names");
        using (var form = new System.Windows.Forms.Form())
        {
            ActiveRules.Load();
            // The handle creates the window without showing it.
            Check(ActiveRules.NameOf(RunningApp.OfWindow(form.Handle)) == "CopyPasteFile" && ActiveRules.NameOf(null) == "", "a program that is not in the settings");
        }
    }

    static void ClipboardChanges()
    {
        uint sequence = 10;
        IntPtr owner = new IntPtr(5);
        var clipboard = new ClipboardSnapshot(() => sequence, () => owner);
        Check(clipboard.Read(() => new byte[] { 8 })[0] == 8, "stable clipboard");
        sequence++;
        Throws<IOException>(() => clipboard.Read(() => new byte[] { 9 }), "same application copied again");
        clipboard = new ClipboardSnapshot(() => sequence, () => owner);
        bool rendered = false;
        clipboard.Read(delegate
        {
            if (!rendered) sequence++;
            rendered = true;
            return new byte[] { 10 };
        });
        Check(clipboard.IsCurrent, "delayed rendering");
        rendered = false;
        Throws<IOException>(() => clipboard.Read(delegate
        {
            if (!rendered) sequence++;
            rendered = true;
            return new byte[] { 12 };
        }, () => false), "new contents during a format switch");
        clipboard = new ClipboardSnapshot(() => sequence, () => owner);
        Throws<IOException>(() => clipboard.Read(delegate { sequence++; return new byte[] { 11 }; }), "unstable rendering");
        clipboard = new ClipboardSnapshot(() => sequence, () => owner);
        owner = IntPtr.Zero;
        Check(!clipboard.IsCurrent, "owner changed");
    }

    static void Tables()
    {
        char separator;
        var rows = DelimitedTable.ReadCsv("a,b,c\td\r\n", out separator, true);
        Check(separator == '\t' && rows[0].Length == 2 && rows[0][0] == "a,b,c", "TSV priority");
        rows = DelimitedTable.ReadCsv("sep=;\n1,5;003;\"a;\r\nb\";\"\"\"\";\n", out separator);
        Check(separator == ';' && rows[0].Length == 5 && rows[0][3] == "\"" && rows[0][4] == "", "quoted cells");
        string xml = DelimitedTable.ToXmlSpreadsheet(rows, true);
        Check(xml.Contains("\"Number\">1.5<") && xml.Contains("\"String\">003<") && xml.Contains("a;&#10;b"), "decimal comma and multiline");
        string csv = DelimitedTable.ToCsv(rows, ";");
        Check(DelimitedTable.Split(csv, ';')[0].SequenceEqual(rows[0]), "CSV round trip");
        var separators = new Dictionary<string, char>
        {
            { "1,5;2,5;3,5\n4,5;5,5;6,5\n", ';' }, { "1,5\t2,5\t3,5\n4,5\t5,5\t6,5\n", '\t' }, { "1.234,50 \u20ac;-2,5\n", ';' },
            { "Huber, A;1\nMeier, B;2\n", ';' }, { "\"Huber,A\";1\n\"Meier,B\";2\n", ';' }, { "x;y;z\n1,5;2,5;3,5\n", ';' },
            { "A,x;y\nB,z;w\n", ',' }, { "a,b\n\"1;2\",3\n", ',' }, { "1,2,3\n4,5,6\n", ',' }, { "\"\"\"q\"\" a\",b\nc,d\n", ',' }, { "one\ntwo\n", ',' }
        };
        foreach (KeyValuePair<string, char> example in separators)
        {
            DelimitedTable.ReadCsv(example.Key, out separator);
            Check(separator == example.Value, "separator of " + example.Key);
        }
        Check(DelimitedTable.ReadCsv("", out separator).Count == 0, "empty CSV");
        string file = Path.Combine(Folder, "empty.csv");
        File.WriteAllText(file, "sep=,\r\n");
        Check(new CsvFileToCells().Read(file) == null, "directive only");
        rows = new List<string[]> { new[] { "1234567890123456", "1\n", "1e999", "1\u0661", "2024-02-29", "A&B<>\u0001", "=1+1" } };
        xml = DelimitedTable.ToXmlSpreadsheet(rows, false);
        new XmlDocument().LoadXml(xml);
        Check(!xml.Contains("\"Number\"") && xml.Contains("\"DateTime\"") && xml.Contains("A&amp;B&lt;&gt;"), "safe XML cell types");
        Throws<InvalidDataException>(() => DelimitedTable.Split(new string(',', 1000000), ','), "cell limit");
    }

    static void Conversions()
    {
        Check(DrawingToSvgFile.IsSvg(Encoding.UTF8.GetBytes("<!-- note --><svg xmlns='http://www.w3.org/2000/svg'/>")), "SVG root");
        // Illustrator writes the namespaces like this if its editing data is kept.
        const string doctype = "<?xml version='1.0' encoding='utf-8'?>\n<!DOCTYPE svg PUBLIC '-//W3C//DTD SVG 1.1//EN' "
            + "'http://www.w3.org/Graphics/SVG/1.1/DTD/svg11.dtd' [\n";
        Check(DrawingToSvgFile.IsSvg(Encoding.UTF8.GetBytes(doctype + "<!ENTITY ns_extend 'http://ns.adobe.com/Extensibility/1.0/'>\n"
            + "<!ENTITY ns_svg 'http://www.w3.org/2000/svg'>\n]>\n<svg xmlns:x='&ns_extend;' xmlns='&ns_svg;'/>")), "Illustrator SVG with entities");
        string bomb = "<!ENTITY e0 '0123456789'>";
        for (int i = 1; i <= 9; i++)
        {
            bomb += "<!ENTITY e" + i + " '" + string.Concat(Enumerable.Repeat("&e" + (i - 1) + ";", 10)) + "'>";
        }
        Check(!DrawingToSvgFile.IsSvg(Encoding.UTF8.GetBytes(doctype + bomb + "]>\n<svg id='&e9;'/>")), "limit expanding entities");
        // SVG code from a web page has no namespaces, without which programs cannot open the file.
        Func<string, string> code = delegate(string s) { byte[] d = DrawingToSvgFile.FromCode(s); return d == null ? null : Encoding.UTF8.GetString(d); };
        const string space = " xmlns=\"http://www.w3.org/2000/svg\"", links = " xmlns:xlink=\"http://www.w3.org/1999/xlink\"";
        Check(code("<svg width='1'/>") == "<svg" + space + " width='1'/>", "add the SVG namespace");
        Check(code("<!-- <svg> -->\n<?a <svg?>\r\n<svg><use xlink:href='#a'/></svg>") == "<!-- <svg> -->\n<?a <svg?>\r\n<svg" + space + links
            + "><use xlink:href='#a'/></svg>", "add both namespaces to the right place");
        string finished = "<?xml version='1.0'?><svg" + space + links + "><use xlink:href='#a'/></svg>";
        Check(code(finished) == finished && code("<html/>") == null && code("text") == null, "complete SVG code stays as it is");
        string secret = Path.Combine(Folder, "secret.txt");
        File.WriteAllText(secret, "http://www.w3.org/2000/svg");
        Check(!DrawingToSvgFile.IsSvg(Encoding.UTF8.GetBytes("<!DOCTYPE x [<!ENTITY f SYSTEM '" + new Uri(secret).AbsoluteUri
            + "'>]><x>&f;</x>")), "external entity");
        foreach (string invalid in new[] { "<html><svg/></html>", "<svgSomething/>", "<!-- <svg/> -->", "plain" })
        {
            Check(!DrawingToSvgFile.IsSvg(Encoding.UTF8.GetBytes(invalid)), "reject non-SVG");
        }
        byte[] utf16 = Encoding.Unicode.GetBytes("\uFEFF<svg/>\0");
        Check(DrawingToSvgFile.IsSvg(DrawingToSvgFile.TrimPadding(utf16)), "UTF-16 SVG");
        Check(RhinoGeometry.Is3dm(Encoding.ASCII.GetBytes("3D Geometry File Format 80")), "Rhino header");
        Check(!RhinoGeometry.Is3dm(null), "absent Rhino data");
        Check(TextFileToText.Decode(Encoding.UTF8.GetBytes("a\0b")) == null, "reject embedded zero");
        string path = Path.Combine(Folder, "notes.txt");
        File.WriteAllText(path, "one\ntwo\rthree", Encoding.Unicode);
        var rules = new List<Rule> { new Rule { Conversion = new BrokenReader() }, new Rule { Conversion = new TextFileToText() } };
        string reason;
        var contents = CopiedFile.ReadContents(path, rules, null, out reason);
        Check(Encoding.Unicode.GetString(contents[13]) == "one\r\ntwo\r\nthree\0", "failed reader isolated, line endings");
        File.WriteAllText(path, "");
        Check(CopiedFile.ReadContents(path, rules, null, out reason).Count == 0 && reason.StartsWith("notes.txt") && reason.Contains("Files up to 20 MB"),
            "the reason why a file could not be converted");
        string channel = @"Local\CopyPasteFile.Test." + System.Diagnostics.Process.GetCurrentProcess().Id;
        Check(BackgroundStatus.Read(channel) == null, "no status without the background program");
        using (var status = new BackgroundStatus(channel) { Paused = true, Problem = "a \u00e4 " + new string('x', 3000) })
        {
            Check(!BackgroundStatus.Read(channel).Paused, "first status");
            status.Publish();
            BackgroundStatus read = BackgroundStatus.Read(channel);
            Check(read.Paused && read.Problem.Length == 1000 && read.Problem.StartsWith("a \u00e4 x"), "status of the background program");
        }
        Check(!ImageFileToPicture.Fits(int.MaxValue, 3) && ImageFileToPicture.Fits(8000, 8000), "pixel limits");
        string png = Path.Combine(Folder, "test.png");
        using (var image = new Bitmap(4, 3))
        {
            image.Save(png, ImageFormat.Png);
            byte[] jpeg = PictureToJpgFile.ToJpg(image);
            using (var stream = new MemoryStream(jpeg))
            using (var decoded = new Bitmap(stream))
            {
                Check(decoded.GetPixel(0, 0).R > 245, "white JPEG background");
            }
        }
        byte[] dib = new ImageFileToPicture().Read(png);
        Check(dib.Length == 40 + 4 * 3 * 4 && BitConverter.ToInt32(dib, 4) == 4, "DIB size and width");
        using (var image = new Bitmap(2, 1))
        {
            image.SetPixel(1, 0, Color.FromArgb(128, 0, 0, 0));
            byte[] flat = ImageFileToPicture.ToDib(image);
            Check(flat.Skip(40).Take(4).All(b => b == 255) && flat[44] == 127 && flat[47] == 255, "transparent areas become white");
        }
        Pictures();
        Components();
        var broken = new FakeFormat { Data = delegate { throw new InvalidDataException("Too many cells"); } };
        var empty = new FakeFormat { Data = delegate { return null; } };
        var good = new FakeFormat { Data = delegate { return new byte[] { 1 }; } };
        byte[] bytes;
        string problem;
        var offered = new List<ClipboardToFile> { broken, empty, good };
        Check(Program.FirstUsable(offered, c => c.Read(), out bytes, out problem) == good && bytes.Length == 1 && offered.Count == 1,
            "the next format is used if one fails");
        Check(Program.FirstUsable(new List<ClipboardToFile> { empty, broken }, c => c.Read(), out bytes, out problem) == null
            && problem == "Too many cells", "the reason is kept if no format works");
        Throws<ClipboardChangedException>(() => Program.FirstUsable(new List<ClipboardToFile> { good },
            delegate { throw new ClipboardChangedException(); }, out bytes, out problem), "a changed clipboard stops the paste");
        int orientation;
        using (var decoded = PictureDecoder.Read(File.ReadAllBytes(png), out orientation))
        {
            Check(decoded.Width == 4 && decoded.Height == 3, "Windows image decoder");
        }
        FileConversions();
    }

    // The readers for copied files: a normal, an empty, a damaged and a too large input.
    static void FileConversions()
    {
        Func<string, byte[], string> write = delegate(string name, byte[] data)
        {
            string file = Path.Combine(Folder, name);
            File.WriteAllBytes(file, data);
            return file;
        };
        Func<string, string, string> text = delegate(string name, string data) { return write(name, Encoding.UTF8.GetBytes(data)); };
        Check(FileToClipboard.ReadAll(text("large.txt", "12345"), 4) == null, "too large file");

        var pdf = new PdfFileToArtwork();
        Check(pdf.Accepts("a.PDF") && !pdf.Accepts("a.ai") && !pdf.Accepts("a.svg"), "PDF extensions");
        Check(pdf.Read(text("art.pdf", "%PDF-1.6\n%%EOF")) != null, "PDF file");
        Check(pdf.Read(text("fake.pdf", "%!PS-Adobe-3.0")) == null && pdf.Read(text("empty.pdf", "")) == null, "reject damaged and empty PDF");

        var rtf = new RtfFileToText();
        byte[] formatted = rtf.Read(text("note.rtf", @"{\rtf1\ansi {\b bold} text}"));
        Check(formatted != null && formatted[formatted.Length - 1] == 0 && formatted[0] == (byte)'{', "RTF with a zero at the end");
        Check(rtf.Read(text("fake.rtf", "plain")) == null && rtf.Read(text("none.rtf", "")) == null, "reject text without RTF header");

        Check(UrlFileToAddress.AddressIn("[InternetShortcut]\r\nURL=https://example.com/a?b=1\r\nIconIndex=0") == "https://example.com/a?b=1", "web address");
        Check(UrlFileToAddress.AddressIn("[Other]\nURL=https://example.com\n[InternetShortcut]\nURL=http://example.org") == "http://example.org", "address section");
        Check(UrlFileToAddress.AddressIn("[InternetShortcut]\nURL=https://ja.wikipedia.org/wiki/??\n[InternetShortcut.W]\nURL=https://ja.wikipedia.org/wiki/+ZeVnLA-")
            == "https://ja.wikipedia.org/wiki/\u65e5\u672c", "Unicode address"); 
        foreach (string bad in new[] { "", "[InternetShortcut]\nURL=javascript:alert(1)", "[InternetShortcut]\nURL=file:///C:/secret.txt",
            "URL=https://example.com", "[InternetShortcut]\nURL=https://exa mple.com", "[InternetShortcut]\nURL=" })
        {
            Check(UrlFileToAddress.AddressIn(bad) == null, "reject address " + bad.Replace("\n", " "));
        }
        byte[] address = new UrlFileToAddress().Read(text("site.url", "[InternetShortcut]\nURL=https://example.com/\u00e4"));
        Check(address != null && Encoding.Unicode.GetString(address) == "https://example.com/\u00e4\0", "address as text");

        const string math = "<math xmlns='http://www.w3.org/1998/Math/MathML'><mi>x</mi><mo>=</mo><mn>2</mn></math>";
        Check(MathFileToEquation.IsMath(Encoding.UTF8.GetBytes(math)), "MathML");
        Check(MathFileToEquation.IsMath(Encoding.UTF8.GetBytes("<?xml version='1.0'?><!DOCTYPE math PUBLIC '-//W3C//DTD MathML 2.0//EN' "
            + "'http://www.w3.org/Math/DTD/mathml2/mathml2.dtd'><math><mi>&InvisibleTimes;</mi></math>")), "MathML with DOCTYPE");
        foreach (string bad in new[] { "", "<svg/>", "<math xmlns='urn:other'/>", "<math", "x = 2" })
        {
            Check(!MathFileToEquation.IsMath(Encoding.UTF8.GetBytes(bad)), "reject MathML " + bad);
        }
        Check(new MathFileToEquation().Read(text("formula.mml", math)) != null, "MathML file");

        var svg = new SvgFileToDrawing();
        using (var form = new System.Windows.Forms.Form())
        {
            RunningApp self = RunningApp.OfWindow(form.Handle);
            Check(svg.Format(null) == ClipboardFormat.Id("image/x-inkscape-svg") && svg.Format(self) == ClipboardFormat.Id("image/svg+xml"),
                "SVG format for Rhino and others");
        }

        var picture = new ImageFileToPicture();
        Check(picture.Accepts("photo.JXR") && picture.Accepts("photo.wdp") && picture.Accepts("logo.ico"), "more picture extensions");
        // An icon file with a 16 and a 48 pixel picture, both stored as PNG.
        var pngs = new List<byte[]>();
        foreach (int size in new[] { 16, 48 })
        {
            using (var image = new Bitmap(size, size))
            using (var stream = new MemoryStream())
            {
                image.Save(stream, ImageFormat.Png);
                pngs.Add(stream.ToArray());
            }
        }
        string ico = Path.Combine(Folder, "logo.ico");
        using (var writer = new BinaryWriter(File.Create(ico)))
        {
            writer.Write((short)0); writer.Write((short)1); writer.Write((short)2);
            int offset = 6 + 16 * 2;
            for (int i = 0; i < 2; i++)
            {
                writer.Write((byte)(i == 0 ? 16 : 48)); writer.Write((byte)(i == 0 ? 16 : 48)); writer.Write((byte)0); writer.Write((byte)0);
                writer.Write((short)1); writer.Write((short)32); writer.Write(pngs[i].Length); writer.Write(offset);
                offset += pngs[i].Length;
            }
            writer.Write(pngs[0]); writer.Write(pngs[1]);
        }
        byte[] icoDib = picture.Read(ico);
        Check(icoDib != null && BitConverter.ToInt32(icoDib, 4) == 48, "largest picture of an icon");
        Throws<Exception>(() => picture.Read(text("broken.jxr", "not a picture")), "damaged JPEG XR file");
        var encoder = new System.Windows.Media.Imaging.WmpBitmapEncoder();
        var pixels = System.Windows.Media.Imaging.BitmapSource.Create(5, 2, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null, new byte[5 * 2 * 4], 5 * 4);
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(pixels));
        string jxr = Path.Combine(Folder, "test.jxr");
        using (var stream = File.Create(jxr))
        {
            encoder.Save(stream);
        }
        byte[] jxrDib = picture.Read(jxr);
        Check(jxrDib != null && BitConverter.ToInt32(jxrDib, 4) == 5 && BitConverter.ToInt32(jxrDib, 8) == 2, "JPEG XR as picture");

        HtmlConversions(text);
        CopiedTextConversions();

        var header = new byte[88];
        BitConverter.GetBytes(1).CopyTo(header, 0);
        BitConverter.GetBytes(0x464D4520).CopyTo(header, 40);
        Check(DrawingToEmfFile.IsMetafile(header) && !DrawingToEmfFile.IsMetafile(new byte[88]) && !DrawingToEmfFile.IsMetafile(null), "metafile header");
        var preview = new FilePreviewToPicture();
        Check(preview.Accepts("part.STL") && preview.Accepts("clip.mp4") && !preview.Accepts("photo.png") && !preview.Accepts("notes.docx"), "preview extensions");
        Check(preview.Read(text("empty.blend", "x")) == null, "no preview for a damaged file");
        byte[] stl = preview.Read(text("part.stl", "solid t\nfacet normal 0 0 1\nouter loop\nvertex 0 0 0\nvertex 10 0 0\nvertex 0 10 0\nendloop\nendfacet\nendsolid t\n"));
        if (stl == null)
        {
            Console.WriteLine("Skipped preview: Windows has no preview for .stl files here.");
        }
        else
        {
            Check(BitConverter.ToInt32(stl, 4) > 16 && BitConverter.ToInt32(stl, 4) <= 1024, "preview of an .stl file");
        }

        var textFile = new TextFileToText();
        Check(textFile.Accepts("board.kicad_mod") && textFile.Accepts("fix.patch") && !textFile.Accepts("board.kicad_pcb.bak"), "more text extensions");
    }

    // Returns the fragment of "HTML Format" data after checking the offsets in its header.
    static string Fragment(byte[] data)
    {
        string all = Encoding.UTF8.GetString(data);
        Func<string, int> offset = delegate(string key)
        {
            int at = all.IndexOf(key + ":", StringComparison.Ordinal);
            return int.Parse(all.Substring(at + key.Length + 1, 10));
        };
        int start = offset("StartFragment"), end = offset("EndFragment");
        Check(data[data.Length - 1] == 0 && offset("EndHTML") == data.Length - 1 && offset("StartHTML") < start, "HTML header offsets");
        string before = Encoding.UTF8.GetString(data, 0, start);
        Check(before.EndsWith(HtmlClipboard.StartMarker) && Encoding.UTF8.GetString(data, end, data.Length - 1 - end).StartsWith(HtmlClipboard.EndMarker), "fragment markers");
        return Encoding.UTF8.GetString(data, start, end - start);
    }

    static void HtmlConversions(Func<string, string, string> text)
    {
        string table = Fragment(new CsvFileToTable().Read(text("table.csv", "Name,Größe\n\"a <b>\",\"two\nlines\"\n007,")));
        Check(table.Contains("<td>Größe</td>") && table.Contains("<td>a &lt;b&gt;</td>") && table.Contains("<td>two<br>lines</td>")
            && table.Contains("<td>007</td><td></td>"), "CSV as HTML table");
        Check(new CsvFileToTable().Read(text("empty.csv", "")) == null, "empty CSV table");

        string page = Fragment(new HtmlFileToFormattedText().Read(text("page.html", "<html><body class='x'><h1>Title</h1></body></html>")));
        Check(page == "<h1>Title</h1>", "HTML body as fragment");
        Check(Fragment(new HtmlFileToFormattedText().Read(text("part.htm", "<b>bold</b>"))) == "<b>bold</b>", "HTML without body");
        Check(new HtmlFileToFormattedText().Read(text("blank.html", "  \n")) == null, "empty HTML");

        var markdown = new MarkdownFileToFormattedText();
        string md = Fragment(markdown.Read(text("notes.md", "# Title\n\nSome **bold**, *italic* and `<code>` text.\n\n"
            + "- one\n  - nested [link](https://example.com)\n- two\n\n1. first\n2. second\n\n"
            + "```\nif (a < b) { }\n```\n\n| A | B |\n|---|:-:|\n| 1 | x \\| y |\n\n> quoted\n\n<script>x</script> [bad](javascript:alert) ![logo](logo.png)")));
        foreach (string expected in new[] { "<h1>Title</h1>", "<strong>bold</strong>", "<em>italic</em>", "<code>&lt;code&gt;</code>",
            "<ul><li>one<ul><li>nested <a href=\"https://example.com\">link</a></li></ul></li><li>two</li></ul>",
            "<ol><li>first</li><li>second</li></ol>", "<pre><code>if (a &lt; b) { }</code></pre>", "<th>A</th><th>B</th>",
            "<td>x | y</td>", "<blockquote><p>quoted</p></blockquote>", "&lt;script&gt;x&lt;/script&gt; bad", "<a href=\"logo.png\">logo</a>" })
        {
            Check(md.Contains(expected), "Markdown " + expected);
        }
        Check(!md.Contains("<script") && !md.Contains("href=\"javascript"), "Markdown keeps HTML as text");
        Check(markdown.Read(text("empty.md", "")) == null && markdown.Read(write0("zero.md")) == null, "empty and binary Markdown");
        string deep = string.Concat(Enumerable.Range(0, 3000).Select(n => new string(' ', n) + "- item\n"));
        Check(Fragment(markdown.Read(text("deep.md", deep))).Contains("item"), "deeply nested list");
        Func<string, string> render = delegate(string source) { return HtmlClipboard.StartMarker + Fragment(markdown.Read(text("case.md", source))); };
        Check(markdown.Read(text("properties.md", "---\ntitle: X\n---\n")) == null, "Markdown with nothing but properties");
        var cases = new Dictionary<string, string>
        {
            { "***bi***", "<strong><em>bi</em></strong>" },
            { "[**Download**](http://x.com)", "<a href=\"http://x.com\"><strong>Download</strong></a>" },
            { "Steps:\n1. one\n2. two", "<p>Steps:</p><ol><li>one</li><li>two</li></ol>" },
            { "1. a\n\n2. b", "<ol><li>a</li><li>b</li></ol>" },
            { "- a\n\n- b", "<ul><li>a</li><li>b</li></ul>" },
            { "1. Run:\n   ```\n   npm *install*\n   - y\n   ```\n2. Next", "<ol><li>Run:<pre><code>npm *install*\n- y</code></pre></li><li>Next</li></ol>" },
            { "    code *x*\n    - y", "<pre><code>code *x*\n- y</code></pre>" },
            { "[w](https://en.wikipedia.org/wiki/A_(b))", "<a href=\"https://en.wikipedia.org/wiki/A_(b)\">w</a>" },
            { "[t](http://x \"a & b\")", "<a href=\"http://x\">t</a>" },
            { "## Title ##", "<h2>Title</h2>" },
            { "#hashtag", "<p>#hashtag</p>" },
            { "Title\n===", "<h1>Title</h1>" },
            { "a\n\n---", "<p>a</p><hr>" },
            { "Home | About\n---", "<h2>Home | About</h2>" },
            { "a | b\n|---|", "<p>a | b |---|</p>" },
            { "*italic with **bold** inside*", "<em>italic with <strong>bold</strong> inside</em>" },
            { "~~*a*~~", "<s><em>a</em></s>" },
            { "***a** b*", "<strong>*a</strong> b*" },
            { "---\ntitle: X\ntags:\n  - a\n- b\n---\n# H", "<!--StartFragment--><h1>H</h1>" },
            { "---\n\nText\n\n---", "<hr><p>Text</p><hr>" },
            { "See https://example.com/a_b_c?x=1&y=2, and (http://e.com/x).", "See <a href=\"https://example.com/a_b_c?x=1&amp;y=2\">https://example.com/a_b_c?x=1&amp;y=2</a>, and (<a href=\"http://e.com/x\">http://e.com/x</a>)." },
            { "[https://e.com](https://e.com)", "<p><a href=\"https://e.com\">https://e.com</a></p>" },
            { "`https://e.com`", "<p><code>https://e.com</code></p>" },
            { "[a][R], [r] and [b][]\n\n[r]: https://e.com \"T\"\n[b]: <x.md>", "<p><a href=\"https://e.com\">a</a>, <a href=\"https://e.com\">r</a> and <a href=\"x.md\">b</a></p>" },
            { "[a][r]\n\n[r]: javascript:x", "<p>a</p>" },
            { "```\n[r]: https://e.com\n```", "<pre><code>[r]: https://e.com</code></pre>" },
            { "Note[^1] [no]\n\n[^1]: text", "<p>Note[^1] [no]</p><p>[^1]: text</p>" },
            { "- [ ] open\n- [x] done", "<ul><li>\u2610 open</li><li>\u2611 done</li></ul>" },
            { "R&amp;D &copy; &lt;b&gt; \\&copy; &unknown;", "<p>R&amp;D \u00a9 &lt;b&gt; &amp;copy; &amp;unknown;</p>" },
        };
        foreach (KeyValuePair<string, string> example in cases)
        {
            string result = render(example.Key);
            Check(result.Contains(example.Value), "Markdown " + example.Key.Replace("\n", " ") + " gave " + result);
        }
        Check(Encoding.UTF8.GetString(markdown.Read(text("linked.md", "[spec](docs/spec.md)"))).Contains("SourceURL:file:///"), "Markdown links relative to the file");
        byte[] latin = Encoding.GetEncoding(1252).GetBytes("<html><head><meta charset=\"windows-1252\"></head><body>caf\u00e9</body></html>");
        string latinFile = Path.Combine(Folder, "latin.html");
        File.WriteAllBytes(latinFile, latin);
        string page1252 = Encoding.UTF8.GetString(new HtmlFileToFormattedText().Read(latinFile));
        Check(page1252.Contains("charset=\"utf-8\"") && page1252.Contains("caf\u00e9"), "HTML in another encoding");
        File.WriteAllBytes(latinFile, Encoding.GetEncoding(1252).GetBytes("<html><head><meta charset=windows-1252></head><p>\u00e9</p></html>"));
        Check(Encoding.UTF8.GetString(new HtmlFileToFormattedText().Read(latinFile)).Contains("charset=utf-8>"), "HTML without body in another encoding");
        var watch = System.Diagnostics.Stopwatch.StartNew();
        render("# a" + new string(' ', 20000) + "b");
        render("a|b\n|---|---" + new string(' ', 20000) + "x");
        new HtmlFileToFormattedText().Read(text("bodies.html", string.Concat(Enumerable.Repeat("<body", 20000))));
        Check(watch.Elapsed.TotalSeconds < 2, "long lines stay fast: " + watch.Elapsed.TotalSeconds);
        watch.Restart();
        string stars = string.Concat(Enumerable.Repeat("*a ", 1300)) + "\n";
        markdown.Read(text("stars.md", string.Concat(Enumerable.Repeat(stars, 400))));
        Check(watch.Elapsed.TotalSeconds < 6, "unusual Markdown stays fast");
    }

    // The parts of the clipboard conversions that do not need the clipboard.
    static void CopiedTextConversions()
    {
        var cells = new List<string[]> { new[] { "Name", "50% & $5" }, new[] { "a_b", "x\r\ny" }, new[] { "c\\d" } };
        string tex = CellsToTexFile.ToTex(cells);
        Check(tex.StartsWith("\\begin{tabular}{l l}") && tex.Contains("Name & 50\\% \\& \\$5 \\\\\n\\hline")
            && tex.Contains("a\\_b & x y") && tex.Contains("c\\textbackslash{}d & "), "LaTeX table");
        string md = FormattedTextToMdFile.Table(new List<string[]> { new[] { "A", "B|C" }, new[] { "1" }, new[] { "two\nlines", "x" } });
        Check(md == "| A | B\\|C |\n| --- | --- |\n| 1 |  |\n| two<br>lines | x |\n", "Markdown table from cells");
        Check(DelimitedTable.ToCsv(new List<string[]> { new[] { "a", "b\tc" } }, "\t").StartsWith("a\t\"b\tc\""), "TSV quotes tabs");

        string workbook = "<?xml version=\"1.0\"?><Workbook xmlns=\"urn:schemas-microsoft-com:office:spreadsheet\"/>";
        Check(CellsToXmlFile.IsWorkbook(Encoding.UTF8.GetBytes(workbook)) && !CellsToXmlFile.IsWorkbook(Encoding.UTF8.GetBytes("<Workbook/>"))
            && !CellsToXmlFile.IsWorkbook(new byte[0]), "XML spreadsheet root");

        byte[] html = HtmlClipboard.Wrap("<html><body>", "Gr\u00f6\u00dfe", "</body></html>", null);
        Check(FormattedTextToHtmlFile.Document(DrawingToSvgFile.TrimPadding(html)) == "<html><body><!--StartFragment-->Gr\u00f6\u00dfe<!--EndFragment--></body></html>",
            "HTML document from the clipboard");
        string onlyFragment = "Version:0.9\r\nStartHTML:-1\r\nEndHTML:-1\r\nStartFragment:{0:D10}\r\nEndFragment:{1:D10}\r\n";
        int fragmentStart = string.Format(onlyFragment, 0, 0).Length;
        Check(FormattedTextToHtmlFile.Document(Encoding.ASCII.GetBytes(string.Format(onlyFragment, fragmentStart, fragmentStart + 8) + "<b>x</b>"))
            == "<b>x</b>", "HTML with only a fragment");
        foreach (string bad in new[] { "", "<b>x</b>", "Version:0.9\r\nStartHTML:0000000999\r\nEndHTML:0000009999\r\n" })
        {
            Check(FormattedTextToHtmlFile.Document(Encoding.ASCII.GetBytes(bad)) == null, "reject HTML data " + bad.Length);
        }

        foreach (string good in new[] { "{}", "[]", " {\"a\": [1, -2.5e3, true, null, \"x\\u00e4\\n\"], \"b\": {}} ", "[[[]]]" })
        {
            Check(Json.IsValid(good), "JSON " + good);
        }
        foreach (string bad in new[] { "", "1", "\"x\"", "{", "[1,]", "{\"a\":1,}", "{a:1}", "[01]", "[1] x", "[\"\\q\"]", "['a']", "[NaN]", "[\"\t\"]" })
        {
            Check(!Json.IsValid(bad), "reject JSON " + bad);
        }
        Check(!Json.IsValid(new string('[', 600) + new string(']', 600)) && Json.IsValid(new string('[', 500) + new string(']', 500)), "JSON depth");

        Check(DiffToPatchFile.IsDiff("diff --git a/x b/x\nindex 1..2\n") && DiffToPatchFile.IsDiff("--- a/x\r\n+++ b/x\r\n@@ -1 +1 @@\r\n")
            && !DiffToPatchFile.IsDiff("--- notes\nnot a diff") && !DiffToPatchFile.IsDiff(null), "code changes");
        Check(AddressToUrlFile.Address(" https://example.com/\u00e4?q=1 ") == "https://example.com/%C3%A4?q=1"
            && AddressToUrlFile.Address("https://b\u00fccher.example/") == "https://xn--bcher-kva.example/", "web address in ASCII");
        Check(AddressToUrlFile.Address("http://[::1]:8080/a") == "http://[::1]:8080/a", "IPv6 address");
        string safe = FormattedTextToHtmlFile.WithoutScripts("<html><head><title>t</title></head><body><img src=x onerror=\"alert(1)\"><b ONCLICK='x'>b</b>"
            + "<script>alert(2)</script><a href=\"javascript:alert(3)\">a</a></body></html>");
        Check(safe.StartsWith("<meta http-equiv=\"Content-Security-Policy\" content=\"script-src 'none'") && !safe.Contains("onerror")
            && !safe.Contains("ONCLICK") && !safe.Contains("alert(2)") && safe.Contains("<b>b</b>"), "scripts turned off in saved HTML");
        Check(FormattedTextToHtmlFile.WithoutScripts("<p>x</p>").StartsWith("<meta http-equiv=\"Content-Security-Policy\""), "policy without head");
        Check(!HtmlReader.HasText("<img src=\"https://example.com/a.png\">&nbsp; ") && HtmlReader.HasText("<p>x</p>"), "HTML with or without text");
        foreach (string hidden in new[] { "<!--<head>--><p>hi</p><img src=\"x\"/onerror=\"alert(1)\">", "<html><body><img alt=\"<head>\" src=x onerror=alert(1)>" })
        {
            string cleaned = FormattedTextToHtmlFile.WithoutScripts(hidden);
            Check(cleaned.StartsWith("<meta http-equiv=\"Content-Security-Policy\"") && !cleaned.Contains("onerror"), "policy cannot be hidden");
        }
        Check(FormattedTextToHtmlFile.WithoutScripts("<!DOCTYPE html><p>x</p>").StartsWith("<!DOCTYPE html><meta http-equiv"), "policy after the doctype");
        Check(HtmlReader.FirstTableIsMain("<table><tr><td>a</td><td>b</td></tr></table>") && !HtmlReader.FirstTableIsMain("<table><tr><td><img src=x></td></tr></table>")
            && !HtmlReader.FirstTableIsMain("<p>A long paragraph of text around</p><table><tr><td>x</td></tr></table><p>more text after it</p>"), "table is what was copied");
        var reviewCases = new Dictionary<string, string>
        {
            { "<img alt=\"a > b\" src=\"https://e.com/x.png\">", "![a \\> b](https://e.com/x.png)" },
            { "<ul><li><p>a</p></li><li><p>b</p></li></ul>", "- a\n- b\n" },
            { "<table><tr><td><table><tr><td>a</td></tr></table></td><td>b</td></tr><tr><td>c</td><td>d</td></tr></table>", "| a | b |\n| --- | --- |\n| c | d |" },
            { "<b>bold </b>next", "**bold** next" },
            { "x<i> </i>y", "x y" },
            { "<i></i>Hello <b>World</b>", "Hello **World**" },
            { "<pre>/****/ x ~~~~</pre><code>a****b</code>", "```\n/****/ x ~~~~\n```\n\n`a****b`" },
            { "<ul><li>one<ul><li>two</li></ul>more</li></ul>", "- one\n   - two\n\n   more" },
            { "<ul><li>a<ul><li>b</li></ul></li><li>d</li></ul>", "- a\n   - b\n- d" },
            { "<ol><li><p>two</p><p>more</p></li></ol>", "1. two\n\n   more" },
            { "<table><tr><td><code>a|b</code></td><td><a href=\"http://x.com/a|b\">t</a></td><td><img alt=\"p|q\" src=\"http://x.com/i.png\"></td></tr><tr><td>1</td><td>2</td><td>3</td></tr></table>",
              "| `a\\|b` | [t](http://x.com/a\\|b) | ![p\\|q](http://x.com/i.png) |" },
            { "<b>Name<br></b>next", "**Name**\\\nnext" },
            { "<b><h2>Title</h2></b>", "## Title" },
            { "<strong><ul><li>a</li><li>b</li></ul></strong>", "- a\n- b" },
            { "<b><pre>code</pre></b>", "```\ncode\n```" },
            { "<table><tr><td>a</td><td rowspan=2>b</td></tr><tr><td>c</td></tr><tr><td>d</td><td>e</td></tr></table>", "| c |  |\n| d | e |" },
        };
        var exact = new Dictionary<string, string>
        {
            { "<p># no heading</p><p>#tag</p>", "\\# no heading\n\n#tag\n" },
            { "<p>- 5 degrees</p><p>+ x</p><p>-5</p><p>---</p>", "\\- 5 degrees\n\n\\+ x\n\n-5\n\n\\---\n" },
            { "<p>1. Januar</p><p><span>2026</span>. A</p><p>1.5 m</p>", "1\\. Januar\n\n2026\\. A\n\n1.5 m\n" },
            { "<p>a<br>- b</p>", "a\\\n\\- b\n" },
            { "<ul><li># a</li></ul>", "- \\# a\n" },
            { "<p>&amp;copy; R&amp;D</p>", "\\&copy; R&D\n" },
            { "<ol start=9><li>a</li><li>b<ul><li>c</li></ul></li><li>d</li></ol>", "9. a\n10. b\n    - c\n11. d\n" },
            { "<code>a`b</code> <code>x</code> <code>``</code>", "`` a`b `` `x` ``` `` ```\n" },
            { "<pre>x\n```\ny</pre>", "````\nx\n```\ny\n````\n" },
            { "<table><tr><td>- a</td><td><code>a`b</code></td></tr></table>", "| - a | `` a`b `` |\n| --- | --- |\n" },
        };
        foreach (KeyValuePair<string, string> example in exact)
        {
            string result = HtmlReader.ToMarkdown(example.Key);
            Check(result == example.Value, "Markdown from " + example.Key + " gave " + result);
        }
        foreach (KeyValuePair<string, string> example in reviewCases)
        {
            string result = HtmlReader.ToMarkdown(example.Key);
            Check(result.Contains(example.Value), "Markdown from " + example.Key + " gave " + result);
        }
        List<string[]> spanned = HtmlReader.FirstTable("<table><tr><td>a</td><td rowspan=2>b</td></tr><tr><td>c</td></tr><tr><td>d</td><td>e</td></tr></table>");
        Check(string.Join("|", spanned[2]) == "d|e", "row after a cell spanning down in the last column");
        var timer = System.Diagnostics.Stopwatch.StartNew();
        Check(!HtmlReader.HasText("<a " + new string('x', 200000) + ">"), "long attribute name");
        string wide = "<table><tr><td colspan=1000>x" + string.Concat(Enumerable.Repeat("<tr><td>", 20000));
        Throws<InvalidDataException>(() => HtmlReader.ToMarkdown(wide), "size limit of Markdown tables");
        Check(HtmlReader.FirstTable(string.Concat(Enumerable.Repeat("<tr><td rowspan=1000 colspan=1000>", 20)) .Insert(0, "<table>")
            + string.Concat(Enumerable.Repeat("<tr><td>", 999))) == null, "cell limit with merged cells");
        foreach (string bad in new[] { "<b><h2>Title</h2></b>", "<strong><ul><li>a</li></ul></strong>", "<b><pre>code</pre></b>" })
        {
            Check(!HtmlReader.ToMarkdown(bad).Contains("**"), "no emphasis around blocks: " + bad);
        }
        Check(FormattedTextToHtmlFile.WithoutScripts("<a href=https://example.com/one=1>x</a>").EndsWith("<a href=https://example.com/one=1>x</a>"), "unquoted address with a slash");
        Check(FormattedTextToHtmlFile.WithoutScripts("<a title=\"x onclick=y\" onclick='z' href=/on>x</a>").EndsWith("<a title=\"x onclick=y\" href=/on>x</a>"), "event attributes only outside values");
        string quoted = "<p>" + new string('x', 2100000) + "</p>";
        for (int q = 0; q < 16; q++) quoted = "<blockquote>" + quoted + "</blockquote>";
        Check(HtmlReader.ToMarkdown(quoted + "<p>end</p>").TrimEnd().EndsWith("end"), "nested quotes count their text once");
        Check(HtmlReader.ToMarkdown(string.Concat(Enumerable.Repeat("<b>", 40000)) + "x" + string.Concat(Enumerable.Repeat("</i>", 40000))).Length > 0
            && HtmlReader.ToMarkdown(string.Concat(Enumerable.Repeat("<b>", 300000)) + "x" + string.Concat(Enumerable.Repeat("</b>", 300000))).Contains("x"), "deep emphasis");
        Check(HtmlReader.FirstTable("<table><tr><td>" + new string(' ', 100000) + "x</td></tr></table>")[0][0] == "x", "long spaces in a cell");
        Check(HtmlReader.ToMarkdown("<pre>" + new string(' ', 200000) + "x</pre>").Contains("x"), "long spaces in code");
        Check(timer.Elapsed.TotalSeconds < 10, "HTML limits stay fast: " + timer.Elapsed.TotalSeconds);
        string markdown = HtmlReader.ToMarkdown("<h2>T</h2><p>a <b>b</b> <code>x*y</code> <a href=\"https://e.com\">l</a> <a href=\"javascript:x\">j</a></p>"
            + "<ul><li>one<ul><li>two</li></ul></li></ul><pre><code>a &lt; b</code></pre><table><tr><td rowspan=2>r</td><td>1</td></tr><tr><td>2</td></tr></table>"
            + "<p>end<br>line</p><script>bad()</script>");
        foreach (string expected in new[] { "## T\n", "a **b** `x*y` [l](https://e.com) j", "- one\n   - two", "```\na < b\n```", "| r | 1 |\n| --- | --- |\n|  | 2 |", "end\\\nline" })
        {
            Check(markdown.Contains(expected), "Markdown from HTML: " + expected);
        }
        Check(!markdown.Contains("bad()") && !markdown.Contains("javascript"), "Markdown from HTML without scripts");
        List<string[]> htmlTable = HtmlReader.FirstTable("<p>x</p><table><tr><th>A</th><th>B</th></tr><tr><td colspan=\"2\">wide</td></tr>"
            + "<tr><td rowspan=2>tall</td><td>1</td></tr><tr><td>2 <br>lines</td></tr></table><table><tr><td>second</td></tr></table>");
        Check(htmlTable.Count == 4 && string.Join("|", htmlTable[1]) == "wide|" && string.Join("|", htmlTable[3]) == "|2\nlines", "table from HTML with merged cells");
        Check(HtmlReader.FirstTable("<p>no table</p>") == null && HtmlReader.Fragment(new byte[0]) == null, "no table in HTML");
        foreach (string bad in new[] { "example.com", "ftp://example.com", "https://a.com https://b.com", "javascript:alert(1)", "" })
        {
            Check(AddressToUrlFile.Address(bad) == null, "reject address " + bad);
        }
    }

    static string write0(string name)
    {
        string file = Path.Combine(Folder, name);
        File.WriteAllBytes(file, new byte[] { 0x23, 0, 0x41 });
        return file;
    }

    static void Pictures()
    {
        // Pictures with transparent areas are also offered as PNG.
        var conversion = new ImageFileToPicture();
        uint pngFormat = ClipboardFormat.Id("PNG");
        string file = Path.Combine(Folder, "logo.png"), photo = Path.Combine(Folder, "photo.jpg");
        byte[] jpeg;
        using (var image = new Bitmap(3, 2))
        {
            image.SetPixel(0, 0, Color.FromArgb(128, 10, 20, 30));
            image.SetPixel(2, 1, Color.Red);
            image.Save(file, ImageFormat.Png);
            jpeg = PictureToJpgFile.ToJpg(image);
            File.WriteAllBytes(photo, jpeg);
        }
        Dictionary<uint, byte[]> formats = conversion.ReadFormats(file, 8);
        Check(formats.Count == 2 && formats.Keys.First() == pngFormat && formats[8].SequenceEqual(conversion.Read(file)), "transparent picture as PNG and bitmap");
        using (var copy = new Bitmap(new MemoryStream(formats[pngFormat])))
        {
            Check(copy.GetPixel(0, 0) == Color.FromArgb(128, 10, 20, 30) && copy.GetPixel(1, 0).A == 0 && copy.GetPixel(2, 1).ToArgb() == Color.Red.ToArgb(),
                "the PNG keeps the transparency");
        }
        Check(conversion.ReadFormats(photo, 8).Count == 1, "only a bitmap without transparency");
        File.Delete(file); // Not kept open
        string reason;
        File.WriteAllBytes(file, new byte[] { 1, 2, 3 });
        var rules = new List<Rule> { new Rule { Conversion = conversion } };
        Check(CopiedFile.ReadContents(file, rules, null, out reason).Count == 0 && reason.StartsWith("logo.png"), "damaged picture");
        Check(CopiedFile.ReadContents(photo, rules, null, out reason).Keys.Single() == 8 && reason == "", "contents of a photo");

        // A photo stored sideways, with the note in a TIFF tag
        string tif = Path.Combine(Folder, "sideways.tif");
        using (var image = new Bitmap(5, 2))
        {
            var note = (PropertyItem)System.Runtime.Serialization.FormatterServices.GetUninitializedObject(typeof(PropertyItem));
            note.Id = 0x112; note.Type = 3; note.Len = 2; note.Value = new byte[] { 6, 0 };
            image.SetPropertyItem(note);
            image.Save(tif, ImageFormat.Tiff);
        }
        Dictionary<uint, byte[]> turned = conversion.ReadFormats(tif, 8);
        Check(BitConverter.ToInt32(turned[8], 4) == 2 && BitConverter.ToInt32(turned[8], 8) == 5, "sideways photo is turned");
        using (var copy = new Bitmap(new MemoryStream(turned[pngFormat])))
        {
            Check(copy.Width == 2 && Array.IndexOf(copy.PropertyIdList, 0x112) < 0, "and not turned twice");
        }

        // Pictures as text
        string base64 = Convert.ToBase64String(jpeg);
        Check(DataAddress.Read(" data:image/jpeg;base64," + base64 + "\r\n").SequenceEqual(jpeg), "data address");
        Check(DataAddress.Read("DATA:image/jpeg;charset=x;BASE64," + base64.Replace("+", "%2B").Replace("/", "%2F")).SequenceEqual(jpeg), "escaped data address");
        foreach (string other in new[] { null, "", "text", "data:text/plain,abc", "data:image/png", "see data:image/png;base64,AAAA", "data:image/png;base64,A" })
        {
            Check(DataAddress.Read(other) == null && DataAddress.ReadSvg(other) == null, "not a picture as text: " + other);
        }
        const string svg = "<svg xmlns='http://www.w3.org/2000/svg'/>";
        Check(DataAddress.ReadSvg("data:image/svg+xml," + Uri.EscapeDataString(svg)) == svg && !DataAddress.IsPicture("data:image/svg+xml," + svg)
            && DataAddress.ReadSvg("data:image/svg+xml;base64," + Convert.ToBase64String(Encoding.UTF8.GetBytes(svg))) == svg, "drawing as text");
        using (Image decoded = CopiedPicture.Decode(jpeg)) Check(decoded.Width == 3, "decode picture data");
        using (Image decoded = CopiedPicture.Decode(File.ReadAllBytes(tif))) Check(decoded.Width == 2 && decoded.Height == 5, "sideways picture on the clipboard is turned");

        // A drawing of 100 x 50 mm with a black left half
        byte[] emf = Metafile(10000, 5000);
        Check(DrawingToEmfFile.IsMetafile(emf), "test metafile");
        using (Bitmap drawn = DrawingToEmfFile.Draw(emf))
        {
            Check(Math.Abs(drawn.Width - 1181) < 15 && Math.Abs(drawn.Height - 591) < 10 && Math.Abs(drawn.HorizontalResolution - 300) < 1, "size of a drawing: " + drawn.Size);
            Check(drawn.GetPixel(drawn.Width / 4, drawn.Height / 2).R < 20 && drawn.GetPixel(drawn.Width * 3 / 4, drawn.Height / 2).R > 235, "contents of a drawing");
        }
        using (Bitmap large = DrawingToEmfFile.Draw(Metafile(300000, 300000)))
        {
            Check(large.Width * (long)large.Height <= 32100000 && large.Width > 5000, "large drawing is limited: " + large.Size);
        }
        Check(DrawingToEmfFile.Draw(null) == null && DrawingToEmfFile.Draw(new byte[100]) == null, "no drawing");
    }

    // The size is in hundredths of a millimeter.
    static byte[] Metafile(int width, int height)
    {
        using (var stream = new MemoryStream())
        using (var bitmap = new Bitmap(1, 1))
        using (Graphics screen = Graphics.FromImage(bitmap))
        {
            IntPtr dc = screen.GetHdc();
            using (var metafile = new Metafile(stream, dc, new RectangleF(0, 0, width, height), MetafileFrameUnit.GdiCompatible, EmfType.EmfOnly))
            {
                screen.ReleaseHdc(dc);
                using (Graphics graphics = Graphics.FromImage(metafile))
                {
                    graphics.PageUnit = GraphicsUnit.Millimeter;
                    graphics.FillRectangle(Brushes.Black, 0, 0, width / 200f, height / 100f);
                }
            }
            return stream.ToArray();
        }
    }

    static void Components()
    {
        const string start = "<?xml version=\"1.0\" encoding=\"utf-8\" standalone=\"yes\"?>\r\n<Archive name=\"Root\">\r\n  <chunks count=\"1\">\r\n    <chunk name=\"",
            rest = "\">\r\n      <chunks><chunk name=\"Definition\"><items><item name=\"a\" type_name=\"gh_string\" type_code=\"10\">\u00e4 &lt;chunk name=\"Clipboard\"&gt;</item></items></chunk></chunks>\r\n    </chunk>\r\n  </chunks>\r\n</Archive>";
        string copied = start + "Clipboard" + rest, file = start + "Definition" + rest;
        Check(Grasshopper.IsCopied(copied) && !Grasshopper.IsCopied(file) && !Grasshopper.IsCopied("<chunk name=\"Clipboard\">") && !Grasshopper.IsCopied(null), "recognize copied components");
        Check(Grasshopper.Rename(copied, "Clipboard", "Definition") == file && Grasshopper.Rename(file, "Definition", "Clipboard") == copied, "only the main node is renamed");
        foreach (string wrong in new[] { null, "", "text", file, copied.Substring(0, copied.Length - 20), copied.Replace("Archive", "Other"), "<!DOCTYPE a []>" + copied })
        {
            Check(Grasshopper.Rename(wrong, "Clipboard", "Definition") == null, "not copied components");
        }
        string path = Path.Combine(Folder, "part.ghx");
        File.WriteAllText(path, file);
        var conversion = new GrasshopperFileToComponents();
        Check(Encoding.Unicode.GetString(conversion.Read(path)) == copied + "\0", ".ghx file for Grasshopper");
        File.WriteAllText(path, "<Archive/>");
        Check(conversion.Read(path) == null, ".ghx file without a definition");

        // With the library and an example of Rhino, if it is installed
        string example = @"C:\Program Files\Rhino 8\Plug-ins\Grasshopper\Tutorials\01 Simple Input and Maths.gh";
        if (!File.Exists(example))
        {
            return;
        }
        string text = Encoding.Unicode.GetString(conversion.Read(example)).TrimEnd('\0');
        Check(Grasshopper.IsCopied(text) && !text.Contains("Thumbnail") && text.Contains("ObjectCount\" type_name=\"gh_int32\" type_code=\"3\">14<"), ".gh file for Grasshopper");
        byte[] gh = Grasshopper.ToBinary(Grasshopper.Rename(text, "Clipboard", "Definition"));
        Check(Grasshopper.Rename(Grasshopper.ToXml(gh), "Definition", "Clipboard") == text, "and back without a loss");
        string damaged = Path.Combine(Folder, "damaged.gh"), reason;
        var rules = new List<Rule> { new Rule { Conversion = conversion } };
        foreach (byte[] data in new[] { gh.Take(gh.Length / 2).ToArray(), new byte[] { 1, 2, 3 }, new byte[5000] })
        {
            File.WriteAllBytes(damaged, data);
            Check(CopiedFile.ReadContents(damaged, rules, null, out reason).Count == 0 && reason.StartsWith("damaged.gh"), "damaged .gh file");
        }
        // 30 MB of zeros
        using (var output = File.Create(damaged))
        using (var deflate = new System.IO.Compression.DeflateStream(output, System.IO.Compression.CompressionMode.Compress))
        {
            deflate.Write(new byte[30 << 20], 0, 30 << 20);
        }
        Check(conversion.Read(damaged) == null, ".gh file that expands too much");
    }

    class FakeFormat : TextToTxtFile
    {
        internal Func<byte[]> Data;
        internal override byte[] Read() { return Data(); }
    }

    class BrokenReader : TextFileToText
    {
        internal override byte[] Read(string file) { throw new IOException("Simulated read failure"); }
    }

    // Copy from file offers no order, which is only right while no two conversions can give a file the same format.
    static void FormatsFromFiles()
    {
        string[] extensions = ("png jpg jpeg bmp gif tif tiff webp heic heif avif jxr wdp ico 3dm blend stl mp4 m4v mov avi wmv mkv "
            + "svg pdf csv tsv html htm md markdown rtf mml url txt json xml kicad_pcb kicad_mod gh ghx").Split(' ');
        FileToClipboard[] conversions = Conversion.CreateAll().OfType<FileToClipboard>().ToArray();
        foreach (string extension in extensions)
        {
            // The formats of Rhino objects and drawings depend on the program, so they are left to their own extensions.
            var formats = conversions.Where(delegate(FileToClipboard c) { return c.Accepts("file." + extension); })
                .Select(delegate(FileToClipboard c) { return c is ModelFileToRhino ? 0 : c.Format(null); }).ToList();
            Check(formats.Distinct().Count() == formats.Count, "one conversion for each format of a ." + extension + " file");
        }
        var text = new TextFileToText();
        Check(text.Accepts("selection.kicad_pcb"), "a saved KiCad board can be pasted back");
        Check(text.Accepts(@"C:\repo\LICENSE") && text.Accepts(@"C:\repo\.gitignore") && text.Accepts("a.ICS") && !text.Accepts(@"C:\repo\folder"),
            "text files without an extension");
    }

    static void Windows()
    {
        FormatsFromFiles();
        foreach (string name in new[] { "tray", "tray-dark", "tray-paused", "tray-dark-paused" })
        {
            using (var stream = typeof(Program).Assembly.GetManifestResourceStream(name + ".ico"))
            using (var icon = new Icon(stream, 16, 16))
            {
                Check(icon.Width == 16, "embedded " + name);
            }
        }
        var app = SettingsWindow.CreateApplication();
        app.ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown;
        foreach (string palette in new[] { "Light", "Dark", "HighContrast" })
        {
            Appearance.Apply(palette);
            var settings = new SettingsWindow();
            int questions = 0;
            bool discard = false, isClosed = false;
            settings.ConfirmDiscard = delegate { questions++; return discard; }; // Without the dialog
            settings.Window.Closed += delegate { isClosed = true; };
            var picker = new ExecutablePicker("Choose", "Explanation", new List<FoundExecutable>
            {
                new FoundExecutable { Path = @"C:\Example.exe", Recommended = true, Reason = "Test" }
            });
            Check(settings.Window.Icon != null && picker.Chosen().Count == 1, "WPF windows " + palette);

            // The pages App and About
            Func<string, System.Windows.FrameworkElement> find = delegate(string element) { return (System.Windows.FrameworkElement)settings.Window.FindName(element); };
            Func<string, string> textOf = delegate(string element) { return ((System.Windows.Controls.TextBlock)find(element)).Text; };
            var pages = (System.Windows.Controls.ListBox)find("pageList");
            var appPages = (System.Windows.Controls.ListBox)find("appPages");
            Func<string, bool> isShown = delegate(string page) { return find(page).Visibility == System.Windows.Visibility.Visible; };
            Check(((PageRow)pages.SelectedItem).Kind == PageKind.PasteToFile && isShown("conversionsPage") && !isShown("appPage") && !isShown("aboutPage"),
                "Paste to file is shown first in " + palette);
            Check(string.Join(", ", appPages.Items.Cast<PageRow>()) == "App, About", "App and About are the last pages in " + palette);
            appPages.SelectedIndex = 1;
            Check(pages.SelectedItem == null && isShown("aboutPage") && !isShown("conversionsPage") && textOf("version") == "Version " + Program.VersionText, "About in " + palette);
            appPages.SelectedIndex = 0;
            Check(isShown("appPage") && !isShown("aboutPage"), "App in " + palette);
            Func<bool> isOn = delegate { return ((System.Windows.Controls.CheckBox)find("backgroundOn")).IsChecked == true; };
            using (var status = new BackgroundStatus(@"Local\CopyPasteFile.Test." + System.Diagnostics.Process.GetCurrentProcess().Id) { Problem = "x.png is damaged." })
            {
                settings.ShowBackground(true, true, status);
                Check(isOn() && textOf("backgroundStatus") == "" && textOf("lastProblem").Contains("x.png is damaged."), "background program is running in " + palette);
                status.Paused = true;
                settings.ShowBackground(true, true, status);
                Check(isOn() && textOf("backgroundStatus").StartsWith("Paused"), "background program is paused in " + palette);
            }
            settings.ShowBackground(true, true, null);
            Check(isOn() && textOf("backgroundStatus") == "", "older background program in " + palette);
            settings.ShowBackground(false, true, null);
            Check(isOn() && textOf("backgroundStatus") != "", "background program does not start at sign-in in " + palette);
            settings.ShowBackground(true, false, null);
            Check(!isOn() && textOf("backgroundStatus") != "", "background program was closed in " + palette);
            settings.ShowBackground(false, false, null);
            Check(!isOn() && textOf("backgroundStatus") == "" && textOf("lastProblem") == "" && textOf("backgroundWarning") == "",
                "background program is off in " + palette);
            ShowPage(settings, delegate(PageRow page) { return page.Kind == PageKind.CopyFromFile; });
            settings.ShowBackground(false, false, null);
            Check(textOf("backgroundWarning") != "", "Copy from file tells that the background program is off, in " + palette);

            // Programs that are not on this computer
            var showMissing = (System.Windows.Controls.Button)find("showMissing");
            Check(showMissing.Visibility == System.Windows.Visibility.Collapsed && pages.Items.Cast<PageRow>().Any(delegate(PageRow r) { return r.Name == "InDesign"; }),
                "all programs are listed until the search ends in " + palette);
            settings.ShowInstalled(new HashSet<string>(StringComparer.OrdinalIgnoreCase) { @"C:\Office\WINWORD.EXE" });
            Func<string[]> names = delegate { return pages.Items.Cast<PageRow>().Select(delegate(PageRow r) { return r.Name; }).ToArray(); };
            Check(names().Contains("Word") && names().Contains("Explorer") && names().Contains("Every program") && !names().Contains("InDesign")
                && showMissing.Visibility == System.Windows.Visibility.Visible, "only programs that were found are listed in " + palette);
            Check(((PageRow)pages.SelectedItem).Kind == PageKind.CopyFromFile, "the page stays when the search ends in " + palette);
            var conversions = (System.Windows.Controls.ListBox)find("conversionList");
            ConversionRow markdownRow = conversions.Items.Cast<ConversionRow>().First(delegate(ConversionRow r) { return r.Name == ".md file to formatted text"; });
            Check(markdownRow.Summary == "Word" && markdownRow.ToText.StartsWith("Word \u00B7 not found: PowerPoint"), "found programs are named first in " + palette);
            Click(settings, "showMissing");
            Check(names().Contains("InDesign") && Array.IndexOf(names(), "InDesign") > Array.IndexOf(names(), "Not found on this computer"),
                "show the programs that were not found in " + palette);
            Click(settings, "showMissing");
            Check(!names().Contains("InDesign"), "hide them again in " + palette);

            // Adding programs
            int count = settings.Draft.Programs.Count;
            settings.AddPrograms(new List<string>());
            Check(settings.Draft.Programs.Count == count, "cancel adding a program in " + palette);
            settings.AddPrograms(new List<string> { @"C:\A\Sketcher.exe", @"C:\B\sketcher.exe", @"C:\A\Other.exe" });
            ProgramEntry sketcher = settings.Draft.Programs.Find(delegate(ProgramEntry p) { return p.Name == "Sketcher"; });
            Check(settings.Draft.Programs.Count == count + 2 && sketcher != null && sketcher.Executables.Count == 2
                && ((PageRow)pages.SelectedItem).Program == sketcher && settings.Draft.Problems().Count == 0 && textOf("status") == "",
                "a new program is complete from the start in " + palette);
            var sections = ((System.Windows.Controls.ItemsControl)find("roleList")).Items.Cast<RoleSection>()
                .Concat(((System.Windows.Controls.ItemsControl)find("moreList")).Items.Cast<RoleSection>()).ToList();
            Check(sections.Select(delegate(RoleSection s) { return s.Heading; }).Distinct().Count() == sections.Count, "no heading twice in " + palette);
            settings.AddPrograms(new List<string> { @"C:\C\Sketcher.exe" });
            Check(settings.Draft.Programs.Exists(delegate(ProgramEntry p) { return p.Name == "Sketcher 2"; }), "a second program with the same name in " + palette);
            Click(settings, "restoreDefaults");
            Check(((PageRow)appPages.SelectedItem).Kind == PageKind.App && pages.SelectedItem == null, "the page stays when the defaults are restored in " + palette);
            settings.ShowInstalled(new HashSet<string>());
            Check(isShown("appPage") && pages.SelectedItem == null, "App stays when the sidebar is filled again in " + palette);
            picker.Add(new List<FoundExecutable> { new FoundExecutable { Path = @"c:\example.exe", Recommended = true, Reason = "" },
                new FoundExecutable { Path = @"C:\Second.exe", Recommended = true, Reason = "" } });
            Check(picker.Chosen().Count == 2, "browse for programs in " + palette);

            // The page of a program edits the same rules as the list of conversions.
            ShowPage(settings, delegate(PageRow page) { return page.Kind == PageKind.Program && page.Program.Name == "Word"; });
            var name = (System.Windows.Controls.TextBox)settings.Window.FindName("programName");
            Check(name.Text == "Word", "program page shows its name in " + palette);
            Rule csv = settings.Draft.Rules.Find(delegate(Rule r) { return r.Conversion.Name == "Cells to .csv file"; });
            var shown = (System.Windows.Controls.ItemsControl)settings.Window.FindName("roleList");
            var more = (System.Windows.Controls.ItemsControl)settings.Window.FindName("moreList");
            var expander = (System.Windows.Controls.Expander)settings.Window.FindName("moreConversions");
            RoleSection copied = shown.Items.Cast<RoleSection>().First(delegate(RoleSection s) { return s.ToFile && s.From; });
            RuleChoice csvChoice = copied.Choices.Find(delegate(RuleChoice c) { return c.Rule == csv; });
            Check(csvChoice != null && csvChoice.IsChosen, "program page lists the conversions it takes part in, in " + palette);
            csvChoice.IsChosen = false;
            Check(!csv.From.Exists(delegate(ProgramEntry p) { return p.Name == "Word"; }), "untick a conversion on a program page in " + palette);
            Check(!expander.IsExpanded && more.Items.Cast<RoleSection>().Any(delegate(RoleSection s)
                { return s.ToFile && s.From && s.Choices.Exists(delegate(RuleChoice c) { return c.Name == "Rhino objects to .3dm file"; }); }),
                "other conversions are under More conversions in " + palette);
            Check(copied.Shared.Contains("Picture to .png file,") && copied.Shared.Contains("Picture to .tif file (off)")
                && !copied.Choices.Exists(delegate(RuleChoice c) { return c.IsCovered; }),
                "conversions for every program are only named, with those that are off, in " + palette);
            Check(shown.Items.Cast<RoleSection>().All(delegate(RoleSection s) { return s.From == s.ToFile; }),
                "files copied or saved in Word are not shown at first in " + palette);
            RuleChoice tif = null;
            ShowPage(settings, delegate(PageRow page) { return page.Program == ProgramEntry.Any; });
            foreach (RoleSection section in shown.Items)
            {
                tif = tif ?? section.Choices.Find(delegate(RuleChoice c) { return c.Name == "Picture to .tif file"; });
            }
            Check(tif.TurnOnVisibility == System.Windows.Visibility.Visible && !tif.Rule.Active, "offer to turn on a conversion in " + palette);
            tif.TurnOn.Execute(null);
            Check(tif.Rule.Active && tif.TurnOnVisibility == System.Windows.Visibility.Collapsed, "turn on a conversion on a program page in " + palette);

            // Save stays visible, and so does the window.
            var saveButton = (System.Windows.Controls.Button)find("save");
            Check(saveButton.IsEnabled && saveButton.Visibility == System.Windows.Visibility.Visible, "Save is possible in " + palette);
            Click(settings, "save");
            Check(!saveButton.IsEnabled && textOf("status").StartsWith("Saved") && Settings.Load().Rules.Find(delegate(Rule r) { return r.Conversion.Name == "Picture to .tif file"; }).Active,
                "save and stay open in " + palette);
            tif.IsChosen = false;
            tif.IsChosen = true;
            tif.Rule.Active = false;
            tif.TurnOn.Execute(null);
            Check(!saveButton.IsEnabled, "nothing to save after going back in " + palette);
            tif.Rule.Active = false;
            ShowPage(settings, delegate(PageRow page) { return page.Kind == PageKind.Program && page.Program.Name == "Word"; });
            Click(settings, "save");
            Check(textOf("status").StartsWith("Saved"), "save a second time in " + palette);
            File.Delete(Settings.FilePath);

            name.Text = "Bad#Name";
            Click(settings, "duplicateProgram");
            Check(name.Text == "New program", "duplicate invalid program in " + palette);

            ShowPage(settings, delegate(PageRow page) { return page.Kind == PageKind.Program && page.Program.Name == "Explorer"; });
            RoleSection saved = shown.Items.Cast<RoleSection>().First();
            Check(saved.ToFile && !saved.From && saved.Choices.Count > 0 && saved.Choices.All(delegate(RuleChoice c) { return c.IsChosen; }),
                "Explorer's page shows the files saved in it first in " + palette);

            ShowPage(settings, delegate(PageRow page) { return page.Program == ProgramEntry.Unknown; });
            Check(shown.Items.Cast<RoleSection>().Concat(more.Items.Cast<RoleSection>()).All(delegate(RoleSection s) { return s.ToFile || s.From; }),
                "nothing is pasted in an unknown program, in " + palette);

            Click(settings, "restoreDefaults");
            ShowPage(settings, delegate(PageRow page) { return page.Kind == PageKind.PasteToFile; });
            var list = (System.Windows.Controls.ListBox)settings.Window.FindName("conversionList");
            Check(list.Items.Cast<ConversionRow>().All(delegate(ConversionRow r) { return r.IsHeading || r.ToFile; }),
                "Paste to file shows only conversions to files in " + palette);
            List<ConversionRow> rows = list.Items.Cast<ConversionRow>().ToList();
            ConversionRow first = rows.First(delegate(ConversionRow r) { return r.IsConversion; });
            Check(!first.CanMoveUp && first.CanMoveDown, "first conversion moves only down in " + palette);
            first.MoveDown.Execute(null);
            List<Rule> toFile = settings.Draft.Rules.FindAll(delegate(Rule r) { return r.Conversion is ClipboardToFile; });
            Check(toFile[1] == first.Rule && list.Items.IndexOf(first) == 1, "move a conversion down in " + palette);
            ConversionRow lastToFile = list.Items.Cast<ConversionRow>().Last(delegate(ConversionRow r) { return r.ToFile; });
            Check(!lastToFile.CanMoveDown, "the last conversion doesn't move further in " + palette);
            ShowPage(settings, delegate(PageRow page) { return page.Kind == PageKind.CopyFromFile; });
            List<ConversionRow> fromFile = list.Items.Cast<ConversionRow>().Where(delegate(ConversionRow r) { return r.IsConversion; }).ToList();
            Check(fromFile.All(delegate(ConversionRow r) { return !r.ToFile && !r.CanMoveUp && !r.CanMoveDown; })
                && fromFile.Count == Conversion.CreateAll().Count(delegate(Conversion c) { return c is FileToClipboard; }),
                "Copy from file shows only conversions from files, which have no order, in " + palette);
            string[] headings = list.Items.Cast<ConversionRow>().Where(delegate(ConversionRow r) { return r.IsHeading; })
                .Select(delegate(ConversionRow r) { return r.Heading; }).ToArray();
            Check(headings.Length > 1 && headings.Distinct().Count() == headings.Length, "one heading for each kind in " + palette);
            Click(settings, "restoreDefaults");
            NamesInSettings(settings, palette);
            DetailsFit(settings, palette);
            picker.Window.Close();
            // A real click, which also does what WPF adds to a Cancel button.
            Action clickCancel = delegate
            {
                typeof(System.Windows.Controls.Button).GetMethod("OnClick", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                    .Invoke(settings.Window.FindName("cancel"), null);
            };
            clickCancel();
            Check(questions == 1 && !isClosed, "Cancel asks once about unsaved changes, and the window can stay open, in " + palette);
            discard = true;
            clickCancel();
            Check(questions == 2 && isClosed, "discard the changes in " + palette);
        }
        EdgeCaseTests.InWindows();
        app.Shutdown();
    }

    static void NamesInSettings(SettingsWindow settings, string palette)
    {
        Func<string, System.Windows.FrameworkElement> find = delegate(string element) { return (System.Windows.FrameworkElement)settings.Window.FindName(element); };
        Func<string> example = delegate { return ((System.Windows.Controls.TextBlock)find("nameExample")).Text; };
        var template = (System.Windows.Controls.TextBox)find("nameTemplate");
        var save = (System.Windows.Controls.Button)find("save");
        var list = (System.Windows.Controls.ListBox)find("conversionList");
        Action<string> insert = delegate(string text)
        {
            ((System.Windows.Controls.ItemsControl)find("placeholderList")).Items.Cast<PlaceholderChoice>().Single(delegate(PlaceholderChoice c) { return c.Text == text; }).Insert.Execute(null);
        };
        ShowPage(settings, delegate(PageRow page) { return page.Kind == PageKind.CopyFromFile; });
        Check(find("fileNames").Visibility == System.Windows.Visibility.Collapsed, "no file name on Copy from file in " + palette);
        ShowPage(settings, delegate(PageRow page) { return page.Kind == PageKind.PasteToFile; });
        list.SelectedItem = list.Items.Cast<ConversionRow>().First(delegate(ConversionRow r) { return r.Name == "Text to .txt file"; });
        Check(find("fileNames").Visibility == System.Windows.Visibility.Visible && template.Text == FileNames.Default
            && System.Text.RegularExpressions.Regex.IsMatch(example(), @"^Example: Text \d{4}-\d\d-\d\d \d\d-\d\d-\d\d\.txt$"), "file name in " + palette);
        bool before = save.IsEnabled;
        template.Text = "{type}";
        template.CaretIndex = 6;
        insert("{text}");
        insert("{n}");
        Check(template.Text == "{type} {text} {n}" && settings.Draft.NameTemplate == template.Text && example() == "Example: Text Notes on the plan 1.txt", "insert placeholders in " + palette);
        template.Select(7, 6);
        insert("{folder}");
        template.CaretIndex = 0;
        insert("{program}");
        Check(template.Text == "{program} {type} {folder} {n}", "replace the selection in " + palette + ": " + template.Text);
        list.SelectedItem = list.Items.Cast<ConversionRow>().First(delegate(ConversionRow r) { return r.Name == "Rhino objects to .3dm file"; });
        Check(example().EndsWith(" Rhino Documents 1.3dm"), "example for the selected conversion in " + palette + ": " + example());
        template.Text = "{typ}";
        Check(!save.IsEnabled && example().StartsWith("{typ}") && settings.Draft.Problems().Count == 1, "wrong file name in " + palette);
        insert("Default");
        Check(template.Text == FileNames.Default && example().StartsWith("Example: ") && save.IsEnabled == before, "default file name in " + palette);
        foreach (string text in ((System.Windows.Controls.ItemsControl)find("placeholderList")).Items.Cast<PlaceholderChoice>().Select(delegate(PlaceholderChoice c) { return c.Text; }))
        {
            Check(text == "Default" || FileNames.Problem(text) == "", "placeholder " + text + " in " + palette);
        }
    }

    static void ShowPage(SettingsWindow settings, Predicate<PageRow> which)
    {
        var pages = (System.Windows.Controls.ListBox)settings.Window.FindName("pageList");
        pages.SelectedItem = pages.Items.Cast<PageRow>().First(delegate(PageRow page) { return which(page); });
        SettingsWindowPagesAgree(settings);
    }

    static void SettingsWindowPagesAgree(SettingsWindow settings)
    {
        Check(((System.Windows.Controls.ListBox)settings.Window.FindName("appPages")).SelectedItem == null, "only one page is selected");
    }

    // At the smallest window size, without its frame, the details of every conversion should fit below the list,
    // also if they name all programs, and the list should still show some rows.
    static void DetailsFit(SettingsWindow settings, string palette)
    {
        var content = (System.Windows.FrameworkElement)settings.Window.Content;
        var list = (System.Windows.Controls.ListBox)settings.Window.FindName("conversionList");
        var details = (System.Windows.Controls.ScrollViewer)settings.Window.FindName("details");
        var size = new System.Windows.Size(settings.Window.MinWidth - 16, settings.Window.MinHeight - 39);
        int shown = 0;
        var tooLong = new List<string>();
        foreach (PageKind kind in new[] { PageKind.PasteToFile, PageKind.CopyFromFile })
        {
            ShowPage(settings, delegate(PageRow page) { return page.Kind == kind; });
            foreach (ConversionRow row in list.Items.Cast<ConversionRow>().Where(delegate(ConversionRow r) { return r.IsConversion; }).ToList())
            {
                list.SelectedItem = row;
                content.Measure(size);
                content.Arrange(new System.Windows.Rect(size));
                content.UpdateLayout();
                shown++;
                if (details.ExtentHeight <= 28 || details.ExtentHeight > details.ViewportHeight)
                {
                    tooLong.Add(row.Name + " (" + details.ExtentHeight + " of " + details.ViewportHeight + ")");
                }
            }
            Check(list.ActualHeight >= 120, "the list shows some rows in " + palette + ": " + list.ActualHeight);
        }
        Check(shown == Conversion.CreateAll().Length && tooLong.Count == 0, "the details fit in " + palette + ": " + string.Join(", ", tooLong));
    }

    static void Click(SettingsWindow settings, string control)
    {
        var button = (System.Windows.Controls.Button)settings.Window.FindName(control);
        button.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
    }
}
