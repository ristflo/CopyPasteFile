// Rare cases that once went wrong, one method each. All of them run, even if one fails.

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Xml;
using Microsoft.Win32;

static class EdgeCaseTests
{
    static readonly string Folder = AppDomain.CurrentDomain.BaseDirectory;

    static void Check(bool condition, string name)
    {
        RegressionTests.Check(condition, name);
    }

    static string NewFolder(string name)
    {
        return Directory.CreateDirectory(Path.Combine(Folder, "edge", name)).FullName;
    }

    static byte[] Utf8(string text)
    {
        return Encoding.UTF8.GetBytes(text);
    }

    static void Run(params Action[] tests)
    {
        var failures = new List<string>();
        foreach (Action test in tests)
        {
            try
            {
                test();
            }
            catch (Exception e)
            {
                failures.Add(test.Method.Name + ": " + e);
            }
        }
        if (failures.Count > 0) throw new Exception(string.Join("\n\n", failures));
    }

    internal static void EdgeCases()
    {
        Run(Downloads, MissingProgram, DocumentsOfAnUpdate, OtherSettings, FailedInstallations, StateOfTheInstalledCopy, OverlappingChanges, UnreadableState,
            Cleanup, NewCopyDuringARead, SizesOnTheClipboard, OneReadForAllFormats, ReadsInTheBackground, AddedFormats, ProgramsOnServers, SameTimeOfTheSettings,
            LongLines, ProtectedFile, NamesWithAnotherExtension, LargeTables, CutOffMarkdown, WhiteSpaceInCode, Backslashes, QuotesInTables, DamagedPictures,
            CutOffXml, ExternalEntities, NamesInGrasshopper, EncodingsOfPages, DamagedText, BodyOfAPage);
    }

    // Needs an application, as the other tests of windows do.
    internal static void InWindows()
    {
        Run(SwitchesOfThePageApp, SwitchOfTheMenu, CanceledDrag, SmallScreen, MistakeInTheSettings);
    }

    // ---- Installation and updates ----------------------------------------------------------------------

    static void Downloads()
    {
        string folder = NewFolder("loose"), updates = Path.Combine(folder, AppFiles.UpdatesFolder);
        string notes = Path.Combine(Directory.CreateDirectory(Path.Combine(updates, "CopyPasteFile-notes")).FullName, AppFiles.Readme);
        string old = Path.Combine(Directory.CreateDirectory(Path.Combine(updates, "CopyPasteFile-1.12.0")).FullName, AppFiles.Exe);
        string one = AppFiles.NewDownload(folder), two = AppFiles.NewDownload(folder);
        foreach (string file in new[] { notes, old, Path.Combine(one, AppFiles.Exe), Path.Combine(two, AppFiles.DownloadedZip) }) File.WriteAllText(file, "x");
        UpdateSwap.CleanUpDownload(one);
        Check(!Directory.Exists(one) && File.Exists(Path.Combine(two, AppFiles.DownloadedZip)), "another download stays");
        UpdateSwap.CleanUpDownloads(folder);
        Check(File.Exists(notes) && Directory.GetDirectories(updates).Length == 1, "only downloads are removed");
    }

    static void MissingProgram()
    {
        string folder = NewFolder("missing"), exe = Path.Combine(folder, AppFiles.Exe), prepared = NewFolder(@"missing\new");
        File.WriteAllText(exe + ".old", "only copy");
        File.WriteAllText(Path.Combine(prepared, AppFiles.Exe), "new");
        RegressionTests.Throws<FileNotFoundException>(delegate { UpdateSwap.Apply(exe, prepared); }, "update without a program");
        Check(File.ReadAllText(exe + ".old") == "only copy", "the only copy stays");
    }

    static void DocumentsOfAnUpdate()
    {
        string folder = NewFolder("documents"), exe = Path.Combine(folder, AppFiles.Exe), prepared = NewFolder(@"documents\new");
        string readme = Path.Combine(folder, AppFiles.Readme), license = Path.Combine(folder, AppFiles.License);
        File.WriteAllText(exe, "old");
        File.WriteAllText(readme, "# CopyPasteFile");
        File.WriteAllText(license, "MIT License, someone else");
        foreach (string name in AppFiles.Package) File.WriteAllText(Path.Combine(prepared, name), "new");
        UpdateSwap.Apply(exe, prepared);
        UpdateSwap.Undo(exe);
        Check(File.ReadAllText(exe) == "old" && File.ReadAllText(readme) == "# CopyPasteFile", "nothing changes if the new version does not start");
        UpdateSwap.PublishDocuments(folder, prepared, false);
        Check(File.ReadAllText(readme) == "new" && File.ReadAllText(license) == "MIT License, someone else", "the license of another program stays");
    }

    static void OtherSettings()
    {
        string folder = NewFolder("portable"), exe = Path.Combine(folder, AppFiles.Exe), settings = Path.Combine(folder, Settings.FileName);
        var installation = new Installation(null, Path.Combine(Folder, "edge", "elsewhere"), folder);
        File.WriteAllText(settings, "[OtherApp]\na=1");
        Check(!installation.PlanRemoval(exe, true).Files.Contains(settings), "settings of another program stay");
        File.WriteAllText(settings, Settings.Defaults().ToText());
        Check(installation.PlanRemoval(exe, true).Files.Contains(settings) && !installation.PlanRemoval(exe, false).Files.Contains(settings), "own settings are removed if wanted");
    }

    static void WithRegistry(Action<RegistryKey> test)
    {
        string name = @"Software\CopyPasteFile.Tests." + Guid.NewGuid().ToString("N");
        using (RegistryKey key = Registry.CurrentUser.CreateSubKey(name))
        {
            try
            {
                test(key);
            }
            finally
            {
                Registry.CurrentUser.DeleteSubKeyTree(name);
            }
        }
    }

    static void FailedInstallations()
    {
        WithRegistry(delegate(RegistryKey root)
        {
            string source = Path.Combine(NewFolder("source"), AppFiles.Exe), target = NewFolder("target");
            File.WriteAllText(source, "new");
            File.WriteAllText(Path.Combine(Path.GetDirectoryName(source), AppFiles.Readme), "# CopyPasteFile");
            // Without the folder, the entry in the Start menu cannot be made.
            var broken = new Installation(root, target, Path.Combine(Folder, "edge", "no menu"));
            Action install = delegate
            {
                try { broken.Install(source); }
                catch (Exception) { return; }
                throw new Exception("installed without a Start menu");
            };
            install();
            Check(!File.Exists(broken.InstalledExe) && root.OpenSubKey(Installation.MenuKey) == null && root.OpenSubKey(Installation.AppKey) == null, "nothing is left of a first installation");
            File.WriteAllText(broken.InstalledExe, "old");
            install();
            Check(File.ReadAllText(broken.InstalledExe) == "old" && !File.Exists(broken.InstalledExe + ".old"), "the previous version is back");

            Directory.CreateDirectory(Path.Combine(target, AppFiles.Readme)); // In the way of the document
            var installation = new Installation(root, target, NewFolder("menu"));
            installation.Install(source);
            Check(File.ReadAllText(installation.InstalledExe) == "new", "installed without the README");
        });
    }

    static void StateOfTheInstalledCopy()
    {
        WithRegistry(delegate(RegistryKey root)
        {
            string target = NewFolder("with state"), source = Path.Combine(NewFolder("other state"), AppFiles.Exe);
            File.WriteAllText(source, "program");
            ProgramState.Change(target, delegate(ProgramState s) { s.CheckForUpdates = false; });
            ProgramState.Change(Path.GetDirectoryName(source), delegate(ProgramState s) { s.RunFromHere = true; });
            new Installation(root, target, NewFolder("menu of state")).Install(source);
            Check(!ProgramState.Load(target).CheckForUpdates && !ProgramState.Load(target).RunFromHere, "the choices of the installed copy stay");
        });
    }

    static void OverlappingChanges()
    {
        string folder = NewFolder("overlap");
        using (var first = new ManualResetEvent(false))
        {
            var other = new Thread(delegate()
            {
                first.WaitOne();
                ProgramState.Change(folder, delegate(ProgramState s) { s.CheckForUpdates = false; });
            });
            other.Start();
            ProgramState.Change(folder, delegate(ProgramState s)
            {
                first.Set();
                Thread.Sleep(200);
                s.SkippedVersion = "9.9.9";
            });
            other.Join();
        }
        ProgramState state = ProgramState.Load(folder);
        Check(!state.CheckForUpdates && state.SkippedVersion == "9.9.9", "both changes are saved");
    }

    static void UnreadableState()
    {
        string folder = NewFolder("locked state"), file = Path.Combine(folder, ProgramState.FileName);
        ProgramState.Change(folder, delegate(ProgramState s) { s.CheckForUpdates = false; });
        using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            ProgramState state = ProgramState.Load(folder);
            Check(state.IsUnreadable && !Updater.IsDue(state, DateTime.UtcNow), "no check while the choice is unknown");
            RegressionTests.Throws<IOException>(delegate { ProgramState.Change(folder, delegate(ProgramState s) { s.SkippedVersion = "1"; }); }, "change without the other values");
        }
        Check(!ProgramState.Load(folder).CheckForUpdates && !ProgramState.Load(folder).IsUnreadable, "the choice is kept");
    }

    static void Cleanup()
    {
        System.Diagnostics.ProcessStartInfo start = CleanupScript.StartInfo(@"C:\100% temp\a.cmd");
        Check(Path.IsPathRooted(start.FileName) && File.Exists(start.FileName) && !start.Arguments.Contains("%"), "cmd.exe by its full path: " + start.Arguments);
    }

    // ---- Clipboard and background ----------------------------------------------------------------------

    class FakeFormat : ClipboardToFile
    {
        internal Func<byte[]> Data;
        internal override string Name { get { return "Fake"; } }
        internal override ContentKind Kind { get { return ContentKind.Text; } }
        internal override string Description { get { return ""; } }
        internal override string Reads { get { return ""; } }
        internal override string Creates { get { return ""; } }
        internal override string Limits { get { return ""; } }
        internal override string FileName { get { return "Fake"; } }
        internal override string Extension { get { return ".fake"; } }
        internal override bool IsAvailable() { return true; }
        internal override byte[] Read() { return Data(); }
    }

    static void NewCopyDuringARead()
    {
        uint number = 10;
        var owner = new IntPtr(1);
        bool otherOwner = true;
        var broken = new FakeFormat();
        broken.Data = delegate
        {
            number++;
            if (otherOwner) owner = new IntPtr(2);
            throw new IOException("no data");
        };
        var next = new FakeFormat { Data = delegate { return new byte[] { 2 }; } };
        byte[] data;
        string problem;
        RegressionTests.Throws<ClipboardChangedException>(delegate
        {
            Program.FirstUsable(new List<ClipboardToFile> { broken, next }, new ClipboardSnapshot(delegate { return number; }, delegate { return owner; }), out data, out problem);
        }, "another program copied something");
        otherOwner = false;
        Check(Program.FirstUsable(new List<ClipboardToFile> { broken, next }, new ClipboardSnapshot(delegate { return number; }, delegate { return owner; }), out data, out problem) == next
            && data[0] == 2, "the next format of the same copy");
    }

    static void SizesOnTheClipboard()
    {
        Check(ClipboardFormat.SizeToRead(100, 100, false) == 100 && ClipboardFormat.SizeToRead(ulong.MaxValue, 100, false) == 0
            && ClipboardFormat.SizeToRead(5000, 100, false) == 0, "too large to read");
        Check(ClipboardFormat.SizeToRead(ulong.MaxValue, 100, true) == 100 && ClipboardFormat.SizeToRead(60, 100, true) == 60, "only the start");
        Check(ClipboardFormat.TextIn(Encoding.Unicode.GetBytes("a\u00E4\0rest")) == "a\u00E4" && ClipboardFormat.TextIn(new byte[] { 65, 0, 66 }) == "A", "text up to its end");
    }

    class ChangingMarkdown : MarkdownFileToFormattedText
    {
        internal override byte[] Read(string file)
        {
            byte[] data = base.Read(file);
            File.WriteAllText(file, "later");
            return data;
        }
    }

    static void OneReadForAllFormats()
    {
        string file = Path.Combine(NewFolder("changing"), "a.md");
        File.WriteAllText(file, "first");
        var rules = new List<Rule> { new Rule { Conversion = new ChangingMarkdown() }, new Rule { Conversion = new TextFileToText() } };
        string problem;
        Dictionary<uint, byte[]> contents = CopiedFile.ReadContents(file, rules, null, out problem);
        Check(contents.Count == 2 && Encoding.Unicode.GetString(contents[ClipboardFormat.UnicodeText]) == "first\0", "both formats of the same contents");
        contents = CopiedFile.ReadContents(file, rules, null, out problem);
        Check(Encoding.Unicode.GetString(contents[ClipboardFormat.UnicodeText]) == "later\0", "the next paste reads the file again");
    }

    static void ReadsInTheBackground()
    {
        // This thread takes the part of the message thread. The queue's timer can still add a message after the test.
        var messages = new BlockingCollection<Action>();
        using (var server = new ManualResetEvent(false))
        {
            var done = new List<string>();
            var queue = new ReadQueue(messages.Add, TimeSpan.FromMilliseconds(300));
            Action<int> handle = delegate(int count)
            {
                Action message;
                while (done.Count < count && messages.TryTake(out message, 5000)) message();
            };
            queue.Add(delegate { }, delegate { done.Add("a"); });
            handle(1);
            queue.Add(delegate { server.WaitOne(); }, delegate { done.Add("stuck"); });
            queue.Add(delegate { }, delegate { done.Add("replaced"); });
            queue.Add(delegate { }, delegate { done.Add("b"); });
            Check(done.SequenceEqual(new[] { "a" }), "one at a time");
            handle(2);
            Check(done.SequenceEqual(new[] { "a", "b" }), "a read that hangs does not stop the next one: " + string.Join(" ", done));
            queue.Add(delegate { server.WaitOne(); }, delegate { done.Add("stuck"); });
            queue.Add(delegate { }, delegate { done.Add("canceled"); }); // Waits, because two are running
            queue.Cancel();
            server.Set();
            handle(4);
            queue.Add(delegate { }, delegate { done.Add("c"); });
            handle(5);
            Check(done.SequenceEqual(new[] { "a", "b", "stuck", "stuck", "c" }), "order of the reads: " + string.Join(" ", done));
        }
    }

    static void AddedFormats()
    {
        Check(CopiedFile.ProblemAfter(2, 2, "a.png") == "" && CopiedFile.ProblemAfter(0, 2, "a.png").StartsWith("a.png could not")
            && CopiedFile.ProblemAfter(1, 2, "a.png").StartsWith("Only a part"), "what was added to the clipboard");
    }

    static void ProgramsOnServers()
    {
        Check(ProgramFinder.IsOnServer(@"\\server\share") && !ProgramFinder.IsOnServer(Folder), "programs on servers");
        Check(new ExecutableRow(new Executable { FileName = "a.exe", Folder = @"\\no-such-server\share", Enabled = true }, null).State == "", "a server is not asked");
    }

    static void SameTimeOfTheSettings()
    {
        Settings settings = Settings.Defaults();
        settings.Save(null);
        try
        {
            ActiveRules.Load();
            DateTime time = File.GetLastWriteTimeUtc(Settings.FilePath);
            Check(!ActiveRules.AreOutdated(), "current settings");
            settings.NameTemplate = "Special";
            settings.Save(File.ReadAllText(Settings.FilePath));
            File.SetLastWriteTimeUtc(Settings.FilePath, time);
            Check(ActiveRules.AreOutdated(), "other settings with the same time");
        }
        finally
        {
            File.Delete(Settings.FilePath);
        }
    }

    static void LongLines()
    {
        try
        {
            Settings.Parse("\n" + new string('x', 5000));
        }
        catch (FormatException e)
        {
            Check(e.Message.StartsWith("Line 2: xxx") && e.Message.Length < 200, "a long line is shortened");
            return;
        }
        throw new Exception("a line without meaning was accepted");
    }

    // ---- New files -------------------------------------------------------------------------------------

    static void ProtectedFile()
    {
        string folder = NewFolder("protected");
        PastedFile pasted = PastedFile.Create(folder, "a", ".txt", new byte[] { 1 }, true);
        File.SetAttributes(pasted.FilePath, FileAttributes.ReadOnly);
        try
        {
            RegressionTests.Throws<IOException>(delegate { pasted.Convert(pasted.FilePath, "a", ".csv", new byte[] { 2 }); }, "convert a write-protected file");
            Check(Directory.GetFiles(folder).Single() == pasted.FilePath, "a write-protected file stays as it is");
        }
        finally
        {
            File.SetAttributes(pasted.FilePath, FileAttributes.Normal);
        }
        PastedFile converted = pasted.Convert(pasted.FilePath, "a", ".csv", new byte[] { 2 });
        Check(converted.Leftover == null && Directory.GetFiles(folder).Single() == converted.FilePath, "nothing is left behind");
    }

    static void NamesWithAnotherExtension()
    {
        var formats = new List<ClipboardToFile> { new PictureToPngFile(), new PictureToJpgFile() };
        foreach (string name in new[] { "plan.jpeg", "plan.jpg", "plan.png.jpeg", "plan .jpeg. " })
        {
            Check(FileNames.ForPaste(name, Folder, formats[0], formats, null) == "plan", "extension in the template " + name);
        }
        Check(FileNames.ForPaste("plan v1.2", Folder, formats[0], formats, null) == "plan v1.2", "a dot in the name");
    }

    // ---- Conversions -----------------------------------------------------------------------------------

    static void LargeTables()
    {
        List<string[]> rows = DelimitedTable.Split(new string('\t', 1000) + string.Concat(Enumerable.Repeat("\nx", 1000)), '\t');
        RegressionTests.Throws<InvalidDataException>(delegate { HtmlClipboard.Table(rows, 0); }, "filled up HTML");
        RegressionTests.Throws<InvalidDataException>(delegate { FormattedTextToMdFile.Table(rows); }, "filled up Markdown");
        RegressionTests.Throws<InvalidDataException>(delegate { CellsToTexFile.ToTex(rows); }, "filled up TeX");
        RegressionTests.Throws<InvalidDataException>(delegate { Markdown.ToHtml("|" + string.Concat(Enumerable.Repeat("a|", 1000)) + "\n|" + string.Concat(Enumerable.Repeat("-|", 1000)) + string.Concat(Enumerable.Repeat("\n|x|", 1000))); }, "filled up table in Markdown");
    }

    static void CutOffMarkdown()
    {
        string html = "<table><tr><td colspan=1000>x" + string.Concat(Enumerable.Repeat("<tr><td>y", 12000)) + "<tr><td>LAST</table><p>END</p>";
        RegressionTests.Throws<InvalidDataException>(delegate { HtmlReader.ToMarkdown(html); }, "a part of a table");
    }

    static void WhiteSpaceInCode()
    {
        Check(HtmlReader.ToMarkdown("<pre>a  \n\n\nb</pre>") == "```\na  \n\n\nb\n```\n", "white space in code");
        string mixed = HtmlReader.ToMarkdown("<p>one</p><pre>```\nx  \n\n\ny</pre><p>two</p><br><br><p>three</p>");
        Check(mixed.Contains("x  \n\n\ny\n") && !mixed.Substring(mixed.IndexOf("two")).Contains("\n\n\n"), "text around code: " + mixed);
        Check(HtmlReader.ToMarkdown("<blockquote><pre>a  \n\nb</pre></blockquote>").Contains("> a  \n"), "code in a quote");
    }

    static void Backslashes()
    {
        Check(Markdown.ToHtml(@"C:\work\\") == @"<p>C:\work\</p>", "an escaped backslash at the end");
        Check(Markdown.ToHtml("a\\\nb") == "<p>a<br>b</p>" && Markdown.ToHtml("a\\\\\nb") == "<p>a\\ b</p>", "a backslash before a new line");
        Check(Markdown.ToHtml("a  \nb") == "<p>a<br>b</p>", "two spaces before a new line");
    }

    static void QuotesInTables()
    {
        char separator;
        List<string[]> rows = DelimitedTable.ReadCsv("Item;Value\n\"\"\"blue\"\"\";1,5\n", out separator);
        Check(separator == ';' && rows[1].SequenceEqual(new[] { "\"blue\"", "1,5" }), "a value that starts with a quote");
    }

    static byte[] Picture(ImageFormat format)
    {
        using (var bitmap = new Bitmap(3, 2))
        using (var stream = new MemoryStream())
        {
            bitmap.Save(stream, format);
            return stream.ToArray();
        }
    }

    static void DamagedPictures()
    {
        byte[] png = Picture(ImageFormat.Png), jpeg = Picture(ImageFormat.Jpeg);
        Check(CopiedPicture.IsPng(png) && CopiedPicture.IsPng(png.Concat(new byte[100]).ToArray()) && !CopiedPicture.IsPng(null), "complete .png");
        Check(!CopiedPicture.IsPng(png.Take(8).ToArray()) && !CopiedPicture.IsPng(png.Take(png.Length - 5).ToArray()), "damaged .png");
        Check(CopiedPicture.IsJpeg(jpeg) && !CopiedPicture.IsJpeg(jpeg.Take(20).ToArray()) && !CopiedPicture.IsJpeg(null), "damaged .jpg");
        using (Image image = CopiedPicture.FirstUsable(new[] { null, png.Take(20).ToArray(), jpeg }))
        {
            Check(image.Width == 3, "the next picture if one is damaged");
        }
        Check(CopiedPicture.FirstUsable(new[] { png.Take(20).ToArray() }) == null, "only damaged pictures");
    }

    static void CutOffXml()
    {
        Check(!DrawingToSvgFile.IsSvg(Utf8("<svg><g>")) && DrawingToSvgFile.IsSvg(Utf8("<svg><g/></svg>")), "cut off SVG");
        Check(!MathFileToEquation.IsMath(Utf8("<math><mi>")) && MathFileToEquation.IsMath(Utf8("<math><mi>&alpha;</mi><mo>&InvisibleTimes;</mo></math>")), "cut off MathML");
        string workbook = "<?xml version='1.0'?><Workbook xmlns='urn:schemas-microsoft-com:office:spreadsheet'><Styles>";
        Check(!CellsToXmlFile.IsWorkbook(Utf8(workbook)) && CellsToXmlFile.IsWorkbook(Utf8(workbook + "</Styles></Workbook>")), "cut off workbook");
    }

    static void ExternalEntities()
    {
        string file = Path.Combine(NewFolder("entity"), "part.txt");
        File.WriteAllText(file, "<not closed>"); // Loading it would make the drawing invalid.
        byte[] svg = Utf8("<!DOCTYPE svg [<!ENTITY f SYSTEM '" + new Uri(file).AbsoluteUri + "'>]><svg><text>&f;</text></svg>");
        Check(DrawingToSvgFile.IsSvg(svg), "nothing is loaded for a drawing");
        XmlReaderSettings loading = Xml.Options();
        loading.XmlResolver = new XmlUrlResolver();
        Check(!Xml.IsComplete(svg, loading), "the test notices when something is loaded");
    }

    static void NamesInGrasshopper()
    {
        const string Start = "<?xml version=\"1.0\"?>\r\n<Archive name=\"Root\">\r\n<!--<chunk name=\"Definition\">-->\n  <chunks count=\"1\">\r\n    ",
            End = "\r\n<items><item name=\"Definition\">Definition</item></items></chunk></chunks></Archive>";
        Check(Grasshopper.Rename(Start + "<chunk name=\"Definition\">" + End, "Definition", "Clipboard") == Start + "<chunk name=\"Clipboard\">" + End, "only the name of the node");
        Check(Grasshopper.Rename(Start + "<chunk id='1' name = 'Definition'>" + End, "Definition", "Clipboard") == Start + "<chunk id='1' name = 'Clipboard'>" + End, "other quotes");
        Check(Grasshopper.Rename(Start + "<chunk name=\"Definition\">", "Definition", "Clipboard") == null && Grasshopper.Rename("text", "a", "b") == null, "cut off or no XML");
    }

    static void EncodingsOfPages()
    {
        const string Mir = "\u041C\u0438\u0440";
        Encoding cyrillic = Encoding.GetEncoding(1251);
        Check(HtmlFileToFormattedText.Decode(cyrillic.GetBytes("<meta charset=windows-1251>" + Mir)).EndsWith(Mir), "encoding that the page names");
        Check(HtmlFileToFormattedText.Decode(cyrillic.GetBytes("<META http-equiv='Content-Type' content='text/html; charset=windows-1251'>" + Mir)).EndsWith(Mir), "encoding in the long form");
        Check(HtmlFileToFormattedText.Decode(Utf8("<meta charset=windows-1251>" + Mir)).EndsWith(Mir), "UTF-8 with another name");
        Check(HtmlFileToFormattedText.Decode(new UnicodeEncoding(false, true).GetPreamble().Concat(Encoding.Unicode.GetBytes("<meta charset=windows-1251>" + Mir)).ToArray()).EndsWith(Mir), "the mark is stronger");
        byte[] western = Encoding.GetEncoding(1252).GetBytes("<!-- <meta charset=windows-1251> --><meta charset='iso-8859-1'>\u20AC\u00E4");
        Check(HtmlFileToFormattedText.Decode(western).EndsWith("\u20AC\u00E4"), "Latin 1 with the characters of Windows, and a name in a comment");
        Check(HtmlFileToFormattedText.Decode(Encoding.GetEncoding(932).GetBytes("<meta charset=shift_jis>\u65E5\u672C")).EndsWith("\u65E5\u672C"), "Japanese");
        Check(HtmlFileToFormattedText.Decode(Utf8("<meta charset=nonsense>a")).EndsWith("a") && HtmlFileToFormattedText.Decode(null) == null, "unknown encoding");
        string file = Path.Combine(NewFolder("pages"), "a.html");
        File.WriteAllBytes(file, cyrillic.GetBytes("<html><head><meta charset=windows-1251></head><body>" + Mir + "</body></html>"));
        byte[] copied = new HtmlFileToFormattedText().Read(file);
        Check(HtmlReader.Fragment(copied) == Mir && !Encoding.UTF8.GetString(copied).Contains("1251"), "a page in another encoding");
    }

    static void DamagedText()
    {
        Check(TextFileToText.Decode(new byte[] { 0xFF, 0xFE, 65, 0, 66 }) == null && TextFileToText.Decode(new byte[] { 0xEF, 0xBB, 0xBF, 0xFF }) == null, "damaged text");
        foreach (Encoding encoding in new Encoding[] { new UTF8Encoding(true), new UnicodeEncoding(false, true), new UnicodeEncoding(true, true), new UTF32Encoding(false, true), new UTF32Encoding(true, true) })
        {
            Check(TextFileToText.Decode(encoding.GetPreamble().Concat(encoding.GetBytes("a\u00E4\u65E5")).ToArray()) == "a\u00E4\u65E5", "text in " + encoding.WebName);
        }
        Check(TextFileToText.Decode(new byte[] { 0xE4 }) == Encoding.Default.GetString(new byte[] { 0xE4 }) && TextFileToText.Decode(new byte[0]) == "", "text without a mark");
    }

    static string BodyOf(string html)
    {
        int start, end;
        HtmlReader.Body(html, out start, out end);
        return html.Substring(start, end - start);
    }

    static void BodyOfAPage()
    {
        Check(BodyOf("<html><body data-x='a > b'>Hello</body></html>") == "Hello", "a > in an attribute");
        Check(BodyOf("<head><script>var a = '<body>';</script><!-- <body> --></head><BODY class=a>Hello<!-- </body> --><style>/* </body> */</style>!</BODY >") == "Hello<!-- </body> --><style>/* </body> */</style>!", "a body in a comment or a script");
        Check(BodyOf("no <b>body</b>") == "no <b>body</b>" && BodyOf("<body>open") == "open" && BodyOf("a < b") == "a < b" && BodyOf("") == "", "parts of a page");
    }

    // ---- Windows, which are never shown ----------------------------------------------------------------

    // Closing one with changes must not open the question about them on the screen, where the test would wait for an answer.
    static SettingsWindow NewWindow()
    {
        return new SettingsWindow { ConfirmDiscard = delegate { return true; } };
    }

    static void SwitchOfTheMenu()
    {
        WithRegistry(delegate(RegistryKey root)
        {
            var installation = new Installation(root, NewFolder("with menu"), NewFolder("menu of the switch"));
            SettingsWindow settings = NewWindow();
            Func<string, string> text = delegate(string name) { return ((System.Windows.Controls.TextBlock)settings.Window.FindName(name)).Text; };
            var section = (System.Windows.UIElement)settings.Window.FindName("menuSection");
            settings.ShowBackground(false, false, null);
            Check(section.Visibility != System.Windows.Visibility.Visible && text("nothingPastes") == "", "no switch for a copy that is not installed");

            settings.App.UseMenu(installation);
            var box = (System.Windows.Controls.CheckBox)settings.Window.FindName("showInMenu");
            settings.ShowBackground(false, false, null);
            Check(section.Visibility == System.Windows.Visibility.Visible && box.IsChecked == false, "the menu entry is off at first");
            Check(text("nothingPastes") != "" && text("backgroundWarning") != "", "both ways to paste are off");
            settings.ShowBackground(true, true, null);
            Check(text("nothingPastes") == "" && text("backgroundWarning") == "", "Ctrl+V is enough");
            Action click = delegate
            {
                box.IsChecked = box.IsChecked != true;
                box.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            };
            click();
            settings.ShowBackground(false, false, null);
            Check(installation.IsInMenu && text("nothingPastes") == "" && text("backgroundWarning") == "", "the menu entry is enough");
            click();
            Check(!installation.IsInMenu && box.IsChecked == false && ProgramState.Load(installation.Folder).ShowInMenu == false, "the menu entry is off again");
            settings.Window.Close();
        });
    }

    static void SwitchesOfThePageApp()
    {
        string file = Path.Combine(ProgramState.Folder, ProgramState.FileName);
        if (File.Exists(file)) File.Delete(file);
        SettingsWindow settings = NewWindow();
        var check = (System.Windows.Controls.CheckBox)settings.Window.FindName("checkForUpdates");
        Action click = delegate
        {
            check.IsChecked = check.IsChecked != true;
            check.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        };
        Check(check.IsChecked == true, "checks are on");
        Directory.CreateDirectory(file); // In the way
        try
        {
            click();
            Check(check.IsChecked == true, "a switch that could not be saved goes back");
        }
        finally
        {
            Directory.Delete(file);
        }
        settings.Window.Close();
    }

    static void Arrange(SettingsWindow settings, System.Windows.Size window)
    {
        var content = (System.Windows.FrameworkElement)settings.Window.Content;
        var size = new System.Windows.Size(window.Width - 16, window.Height - 39); // Without the frame and the title bar
        for (int pass = 0; pass < 2; pass++)
        {
            content.Measure(size);
            content.Arrange(new System.Windows.Rect(size));
            content.UpdateLayout();
        }
    }

    static void CanceledDrag()
    {
        SettingsWindow settings = NewWindow();
        Arrange(settings, new System.Windows.Size(800, 650));
        var list = (System.Windows.Controls.ListBox)settings.Window.FindName("conversionList");
        List<Rule> order = settings.Draft.Rules.ToList();
        string before = settings.Draft.ToText();
        List<object> rows = list.Items.Cast<object>().ToList();
        ((IConversionEditor)settings).Move((ConversionRow)rows[0], 1);
        ((IConversionEditor)settings).Move((ConversionRow)rows[4], -1);
        Check(settings.Draft.ToText() != before && !list.Items.Cast<object>().SequenceEqual(rows), "moved");
        settings.RestoreOrder(order);
        Check(settings.Draft.ToText() == before && list.Items.Cast<object>().SequenceEqual(rows), "the order from before the drag");
        settings.Window.Close();
    }

    static void SmallScreen()
    {
        var area = new System.Windows.Size(1280 / 1.5, (768 - 48) / 1.5);
        SettingsWindow settings = NewWindow();
        settings.FitTo(area);
        Check(settings.Window.MinHeight <= area.Height && settings.Window.Height <= area.Height && settings.Window.MinWidth == 720, "window on a small screen");
        Arrange(settings, area);
        var list = (System.Windows.Controls.ListBox)settings.Window.FindName("conversionList");
        var details = (System.Windows.Controls.ScrollViewer)settings.Window.FindName("details");
        Check(list.ActualHeight >= 90 && details.ActualHeight >= 72, "list on a small screen: " + list.ActualHeight + ", " + details.ActualHeight);
        Arrange(settings, new System.Windows.Size(860, 720));
        Check(details.ActualHeight == 160, "details in a large window: " + details.ActualHeight);
        settings.Window.Close();
    }

    static void MistakeInTheSettings()
    {
        File.WriteAllText(Settings.FilePath, "\n" + new string('x', 5000));
        try
        {
            SettingsWindow settings = NewWindow();
            var text = (System.Windows.Controls.TextBox)settings.Window.FindName("infoText");
            Check(text.Text.StartsWith("Line 2: xxx") && text.Text.Contains("This line is not understood.") && text.IsReadOnly, "the mistake is named first");
            settings.Window.Close();
        }
        finally
        {
            File.Delete(Settings.FilePath);
        }
    }
}
