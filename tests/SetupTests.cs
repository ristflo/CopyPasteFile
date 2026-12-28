// Tests of installing, updating and removing. They use temporary folders, a registry key of their own that they
// delete, and prepared answers instead of the network. The cleanup script is only read, never run.

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;

static class SetupTests
{
    static readonly string Folder = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "setup");

    class StubSource : ReleaseSource
    {
        internal readonly Dictionary<string, Func<Reply>> Answers = new Dictionary<string, Func<Reply>>();
        internal readonly List<string> Asked = new List<string>();

        internal void Add(string url, byte[] body)
        {
            Answers[url] = delegate { return new Reply { Status = 200, Body = new MemoryStream(body) }; };
        }

        protected override Reply Get(Uri url)
        {
            Asked.Add(url.AbsoluteUri);
            Func<Reply> answer;
            return Answers.TryGetValue(url.AbsoluteUri, out answer) ? answer() : new Reply { Status = 404 };
        }
    }

    internal static void Setup()
    {
        Directory.CreateDirectory(Folder);
        Versions();
        State();
        ReleaseAnswers();
        Downloads();
        Swap();
        Install();
    }

    static void Check(bool condition, string name)
    {
        RegressionTests.Check(condition, name);
    }

    static string NewFolder(string name)
    {
        return Directory.CreateDirectory(Path.Combine(Folder, name)).FullName;
    }

    static void Versions()
    {
        Check(AppVersions.Display(AppVersions.Parse("v1.10")) == "1.10.0" && AppVersions.Display(AppVersions.Parse("2.1.0")) == "2.1.0", "version display");
        Check(AppVersions.Display(AppVersions.Parse("v2.1.3")) == "2.1.3" && AppVersions.Parse("v1.10.0") > AppVersions.Parse("1.9")
            && AppVersions.Parse("1.10.1") > AppVersions.Parse("1.10.0") && AppVersions.Parse("1.9") == AppVersions.Parse("1.9.0"), "version order");
        Check(System.Text.RegularExpressions.Regex.IsMatch(Program.VersionText, @"^[0-9]+\.[0-9]+\.[0-9]+$"), "the version has three parts");
        foreach (string text in new[] { "", null, "v", "1.2-beta", "1.2.3.4.5", "latest", "-1.0" }) Check(AppVersions.Parse(text) == null, "no version: " + text);
        Check(!Updater.IsNewer(null) && !Updater.IsNewer(new Release { Version = AppVersions.Normalize(Program.Version) }), "the same version is not newer");
        string manifest = File.ReadAllText(Path.Combine(Folder, @"..\..\..\app.manifest"));
        Check(manifest.Contains("version=\"" + Program.Version + "\" name=\"CopyPasteFile\""), "app.manifest repeats the version");
    }

    static void State()
    {
        string folder = NewFolder("state");
        ProgramState state = ProgramState.Load(folder);
        Check(state.CheckForUpdates && !state.InstallUpdates && !state.RunFromHere && state.LastCheck == null && state.SkippedVersion == "", "default state");
        var time = new DateTime(2026, 5, 4, 3, 2, 1, DateTimeKind.Utc);
        ProgramState.Change(folder, delegate(ProgramState s) { s.LastCheck = time; s.SkippedVersion = "2.0"; s.CheckForUpdates = false; });
        ProgramState.Change(folder, delegate(ProgramState s) { s.InstallUpdates = s.RunFromHere = true; });
        state = ProgramState.Load(folder);
        Check(!state.CheckForUpdates && state.InstallUpdates && state.RunFromHere && state.LastCheck == time && state.SkippedVersion == "2.0", "state round trip");
        Check(Directory.GetFiles(folder).Length == 1, "no staging files");
        Check(!Updater.IsDue(state, time.AddDays(9)), "no check when turned off");
        state.CheckForUpdates = true;
        Check(!Updater.IsDue(state, time.AddHours(23)) && Updater.IsDue(state, time.AddHours(24)), "daily check");
        Check(Updater.IsDue(state, time.AddHours(-1)), "clock was changed");
        File.WriteAllText(Path.Combine(folder, ProgramState.FileName), "nonsense\nlast check = never\n=\n");
        Check(ProgramState.Load(folder).CheckForUpdates && ProgramState.Load(folder).LastCheck == null, "damaged state");
    }

    const string Page = Program.Repository + "/releases/tag/", Files = Program.Repository + "/releases/download/";

    static string Json(string tag, string assets, string more = "")
    {
        return "{\"tag_name\":\"" + tag + "\",\"html_url\":\"" + Page + tag + "\",\"draft\":false,\"prerelease\":false" + more + ",\"assets\":[" + assets + "]}";
    }

    static string Asset(string name, string url, string digest = null)
    {
        return "{\"name\":\"" + name + "\",\"size\":5,\"browser_download_url\":\"" + url + "\",\"digest\":" + (digest == null ? "null" : "\"" + digest + "\"") + "}";
    }

    static void ReleaseAnswers()
    {
        string zip = "CopyPasteFile-3.4.0-win-portable.zip";
        Release release = Release.Parse(Json("v3.4.0", Asset(zip + ".sha256", Files + "a") + "," + Asset(zip, Files + "b", "sha256:12") + "," + Asset("other.zip", Files + "c")));
        Check(release.DisplayVersion == "3.4.0" && release.Package.AbsoluteUri == Files + "b" && release.Checksum.AbsoluteUri == Files + "a"
            && release.Digest == "sha256:12" && release.Size == 5, "release answer");
        Check(Release.Parse(Json("v3.4.0", "")).Package == null, "release without files");
        Check(Release.Parse(Json("nightly", "")) == null, "tag without a version");
        Check(Release.Parse(Json("v3.4.0", "").Replace("\"draft\":false", "\"draft\":true")) == null, "draft");
        Check(Release.Parse(Json("v3.4.0", "").Replace("\"prerelease\":false", "\"prerelease\":true")) == null, "prerelease");
        Check(Release.Parse(Json("v3.4.0", "").Replace("https://github.com", "https://example.com")) == null, "page elsewhere");
        foreach (string text in new[] { "", "[]", "{", "<html>" }) RegressionTests.Throws<UpdateException>(delegate { Release.Parse(text); }, "answer " + text);

        string api = "https://api.github.com/repos/ristflo/CopyPasteFile/releases/latest";
        var source = new StubSource();
        Check(source.Latest() == null && source.Asked.Single() == api, "no release yet");
        source.Add(api, Encoding.UTF8.GetBytes(Json("v3.4.0", "")));
        Check(Updater.IsNewer(source.Latest()), "newer release");
        source.Answers[api] = delegate { return new Reply { Status = 403 }; };
        RegressionTests.Throws<UpdateException>(delegate { source.Latest(); }, "rate limit");
        foreach (string url in new[] { "http://github.com/a", "https://github.com:8443/a", "https://example.com/a", "https://github.com.example.com/", "https://me@github.com/a" })
        {
            Check(!ReleaseSource.IsAllowed(new Uri(url)), "not allowed: " + url);
        }
    }

    static byte[] Package(params string[] names)
    {
        using (var data = new MemoryStream())
        {
            using (var zip = new ZipArchive(data, ZipArchiveMode.Create, true))
            {
                foreach (string name in names)
                {
                    // The test program has the name and version of the real one.
                    byte[] content = name == AppFiles.Exe ? File.ReadAllBytes(Program.ExePath) : Encoding.UTF8.GetBytes("new " + name);
                    using (Stream entry = zip.CreateEntry(name).Open()) entry.Write(content, 0, content.Length);
                }
            }
            return data.ToArray();
        }
    }

    static string Hash(byte[] data)
    {
        using (SHA256 hash = SHA256.Create()) return BitConverter.ToString(hash.ComputeHash(data)).Replace("-", "");
    }

    static void Downloads()
    {
        string folder = NewFolder("download"), updates = Path.Combine(folder, AppFiles.UpdatesFolder);
        byte[] zip = Package(AppFiles.Exe, AppFiles.Readme, AppFiles.License);
        var version = AppVersions.Normalize(Program.Version);
        var release = new Release { Version = version, Package = new Uri(Files + "zip"), Checksum = new Uri(Files + "sum"), Digest = "sha256:" + Hash(zip).ToLowerInvariant() };
        var source = new StubSource();
        string cdn = "https://release-assets.githubusercontent.com/zip";
        source.Answers[Files + "zip"] = delegate { return new Reply { Status = 302, Location = cdn }; };
        source.Add(cdn, zip);
        source.Add(Files + "sum", Encoding.UTF8.GetBytes(Hash(zip) + "  file.zip\n"));
        string prepared = source.Prepare(release, folder);
        Check(AppFiles.Package.All(delegate(string name) { return File.Exists(Path.Combine(prepared, name)); }), "prepared update");
        UpdateSwap.CleanUpDownloads(folder);
        Check(!Directory.Exists(updates), "downloads removed");

        Action<string> fails = delegate(string name)
        {
            RegressionTests.Throws<UpdateException>(delegate { source.Prepare(release, folder); }, name);
            Check(!Directory.Exists(updates), "nothing left after " + name);
        };
        release.Version = new Version(99, 0, 0, 0);
        fails("another version in the package");
        release.Version = version;
        release.Digest = "sha256:" + new string('0', 64);
        fails("another digest");
        release.Digest = "";
        source.Add(cdn, zip.Concat(new byte[] { 0 }).ToArray());
        fails("changed package");
        source.Answers[Files + "zip"] = delegate { return new Reply { Status = 302, Location = "https://example.com/zip" }; };
        fails("redirect elsewhere");
        Check(!source.Asked.Any(delegate(string url) { return url.Contains("example.com"); }), "the other host was not asked");
        source.Answers[Files + "zip"] = delegate { return new Reply { Status = 302, Location = Files + "zip" }; };
        fails("endless redirects");
        byte[] incomplete = Package(AppFiles.Exe, @"..\evil.txt");
        source.Add(Files + "zip", incomplete);
        source.Add(Files + "sum", Encoding.UTF8.GetBytes(Hash(incomplete)));
        fails("incomplete package");
        Check(!File.Exists(Path.Combine(folder, "evil.txt")), "nothing unpacked elsewhere");
        source.Add(Files + "sum", Encoding.UTF8.GetBytes("no hash"));
        fails("unreadable checksum");
        release.Checksum = null;
        fails("release without a checksum");
    }

    static void Swap()
    {
        string folder = NewFolder("swap"), prepared = NewFolder(@"swap\new"), exe = Path.Combine(folder, AppFiles.Exe);
        Action prepare = delegate
        {
            foreach (string name in AppFiles.Package) File.WriteAllText(Path.Combine(prepared, name), "new");
        };
        prepare();
        File.WriteAllText(exe, "old");
        File.WriteAllText(Path.Combine(folder, AppFiles.Readme), "# Another program");
        // Like a running program, the file can be renamed but not written.
        using (new FileStream(exe, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
        {
            UpdateSwap.Apply(exe, prepared);
        }
        UpdateSwap.PublishDocuments(folder, prepared, false);
        Check(File.ReadAllText(exe) == "new" && File.ReadAllText(exe + ".old") == "old", "swapped program");
        Check(File.ReadAllText(Path.Combine(folder, AppFiles.Readme)) == "# Another program", "another README is kept");
        Check(File.Exists(Path.Combine(folder, AppFiles.License)), "license added");
        UpdateSwap.Undo(exe);
        Check(File.ReadAllText(exe) == "old" && !File.Exists(exe + ".old"), "undone swap");
        File.WriteAllText(Path.Combine(folder, AppFiles.Readme), "# CopyPasteFile\r\n");
        prepare();
        UpdateSwap.Apply(exe, prepared);
        UpdateSwap.PublishDocuments(folder, prepared, false);
        UpdateSwap.CleanUp(exe);
        Check(File.ReadAllText(Path.Combine(folder, AppFiles.Readme)) == "new" && !File.Exists(exe + ".old"), "own README is replaced");
        RegressionTests.Throws<FileNotFoundException>(delegate { UpdateSwap.Apply(exe, prepared); }, "swap without a new program");
        Check(File.ReadAllText(exe) == "new", "program is back after a failed swap");
    }

    static void Install()
    {
        string from = NewFolder("CopyPasteFile-unpacked"), menu = NewFolder("start menu"), target = Path.Combine(Folder, "Programs", "CopyPasteFile");
        string exe = Path.Combine(from, AppFiles.Exe), testKey = @"Software\CopyPasteFile.Tests." + Guid.NewGuid().ToString("N");
        File.WriteAllText(exe, "1");
        File.WriteAllText(Path.Combine(from, AppFiles.Readme), "# CopyPasteFile");
        File.WriteAllText(Path.Combine(from, AppFiles.License), "MIT License, " + Program.Company);
        File.WriteAllText(Path.Combine(from, Settings.FileName), "[File names]\ntemplate = mine");
        File.WriteAllText(Path.Combine(menu, "CopyPasteFile settings.lnk"), "1.8");
        using (RegistryKey root = Registry.CurrentUser.CreateSubKey(testKey))
        {
            try
            {
                var installation = new Installation(root, target, menu);
                Check(!installation.IsInstalled(exe) && installation.Install(exe) == Path.Combine(target, AppFiles.Exe), "installed");
                string installed = installation.InstalledExe;
                Check(installation.IsInstalled(installed) && Directory.GetFiles(target).Length == 4, "installed files");
                Check(File.Exists(installation.Shortcut) && Directory.GetFiles(menu).Length == 1, "Start menu entry");
                Check(!installation.IsInMenu, "no menu entry at first");
                installation.ShowInMenu(true);
                Check(installation.IsInMenu, "menu entry turned on");
                using (RegistryKey command = root.OpenSubKey(Installation.MenuKey + @"\command"))
                {
                    Check((string)command.GetValue("") == "\"" + installed + "\" \"%V\\.\"", "menu command");
                }
                using (RegistryKey menuOfFolders = root.OpenSubKey(Installation.FolderMenuKey))
                using (RegistryKey command = menuOfFolders.OpenSubKey("command"))
                {
                    Check((string)command.GetValue("") == "\"" + installed + "\" /into \"%V\\.\"" && (string)menuOfFolders.GetValue("") == "Paste as file"
                        && (string)menuOfFolders.GetValue("MultiSelectModel") == "Single", "menu command of a folder");
                }
                // A default value here would change what a double click on a folder does.
                using (RegistryKey verbs = root.OpenSubKey(Path.GetDirectoryName(Installation.FolderMenuKey))) Check(verbs.ValueCount == 0, "the default action of folders stays");
                using (RegistryKey app = root.OpenSubKey(Installation.AppKey))
                {
                    Check((string)app.GetValue("DisplayVersion") == Program.VersionText && (string)app.GetValue("UninstallString") == "\"" + installed + "\" /uninstall", "installed apps entry");
                }

                File.WriteAllText(exe, "2");
                File.WriteAllText(Path.Combine(target, Settings.FileName), "theirs");
                using (new FileStream(installed, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete)) installation.Install(exe);
                Check(File.ReadAllText(installed) == "2" && File.ReadAllText(Path.Combine(target, Settings.FileName)) == "theirs", "update keeps the settings");

                Check(installation.IsInMenu, "update keeps the menu entry");
                installation.ShowInMenu(false);
                Check(root.OpenSubKey(Installation.MenuKey) == null && root.OpenSubKey(Installation.FolderMenuKey) == null && root.OpenSubKey(Installation.AppKey) != null, "menu entry turned off");
                installation.Install(exe);
                Check(!installation.IsInMenu, "update does not bring the menu entry back");
                installation.ShowInMenu(true);
                File.Delete(Path.Combine(target, ProgramState.FileName)); // As in versions before 1.14, which did not store it
                root.DeleteSubKeyTree(Installation.FolderMenuKey);
                installation.Register();
                Check(root.OpenSubKey(Installation.MenuKey) != null && root.OpenSubKey(Installation.FolderMenuKey) != null, "an older version's menu entry stays");
                installation.ShowInMenu(false);
                string state = Path.Combine(target, ProgramState.FileName);
                using (new FileStream(state, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    RegressionTests.Throws<IOException>(delegate { installation.ShowInMenu(true); }, "choice that can't be saved");
                    installation.Register();
                    Check(!installation.IsInMenu, "the menu stays as it is if the choice can't be saved or read");
                }
                installation.ShowInMenu(true);

                BackgroundProgram.SetStartup(root, installed, true);
                installation.Unregister(exe); // Another copy
                Check(root.OpenSubKey(Installation.MenuKey) != null && root.OpenSubKey(Installation.FolderMenuKey) != null && root.OpenSubKey(Installation.AppKey) != null && File.Exists(installation.Shortcut), "entries of the installed copy stay");

                RemovalPlan other = installation.PlanRemoval(exe, false);
                Check(!other.Files.Any(delegate(string f) { return f.StartsWith(target) || f.EndsWith(".ini"); }) && other.Folders.Single() == from, "removal of the unpacked copy");
                RemovalPlan all = installation.PlanRemoval(installed, true);
                Check(all.Files.Contains(Path.Combine(target, Settings.FileName)) && all.Folders.Last() == target, "removal with settings");
                string downloads = NewFolder("Downloads");
                File.WriteAllText(Path.Combine(downloads, AppFiles.Readme), "# Another program");
                RemovalPlan loose = installation.PlanRemoval(Path.Combine(downloads, AppFiles.Exe), true);
                Check(loose.Folders.Count == 0 && !loose.Files.Contains(Path.Combine(downloads, AppFiles.Readme)), "other files and folders stay");

                installation.Unregister(installed);
                Check(root.OpenSubKey(Installation.MenuKey) == null && root.OpenSubKey(Installation.FolderMenuKey) == null && root.OpenSubKey(Installation.AppKey) == null && !File.Exists(installation.Shortcut), "entries removed");
                using (RegistryKey run = root.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run"))
                {
                    Check(run.ValueCount == 0, "sign-in entry removed");
                }
            }
            finally
            {
                Registry.CurrentUser.DeleteSubKeyTree(testKey);
            }
        }

        var plan = new RemovalPlan();
        plan.Files.Add(@"C:\100% mine\CopyPasteFile.exe");
        plan.Folders.Add(@"C:\100% mine");
        string script = CleanupScript.Build(42, plan);
        Check(script.Contains("del /f /q \"C:\\100%% mine\\CopyPasteFile.exe\"") && script.Contains("rmdir \"C:\\100%% mine\"") && script.Contains("PID eq 42"), "cleanup script");
        Check(!script.Contains("| find") && !script.Contains("\ntasklist") && !script.Contains("\nping"), "Windows tools by their full paths");
        Check(!script.Contains("*") && !script.Contains("/s"), "no wildcards or whole folders");
        Check(Installation.IsDevBuild(Folder) && !Installation.IsDevBuild(Path.GetTempPath()), "builds of the source code");
    }
}
