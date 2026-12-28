// Installs the program for the current user, without administrator rights, and removes it again. It works only with
// the files named in AppFiles and never deletes a folder with its contents, because a copy may be in Downloads or on
// the desktop. The tests pass temporary folders and a registry key of their own.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

static class AppFiles
{
    internal const string Exe = "CopyPasteFile.exe", Readme = "README.md", License = "LICENSE.txt", UpdatesFolder = "updates",
        DownloadedZip = "package.zip";

    internal static readonly string[] Package = { Exe, Readme, License };

    // The documents of this program in the folder. Elsewhere than in the install folder, each may be another program's.
    internal static List<string> Documents(string folder, bool installFolder)
    {
        return new[] { Path.Combine(folder, Readme), Path.Combine(folder, License) }.Where(delegate(string file)
        {
            return File.Exists(file) && (installFolder || IsOurs(file));
        }).ToList();
    }

    // Tells by the contents. A file that cannot be read counts as another program's.
    static bool IsOurs(string file)
    {
        try
        {
            string text = File.ReadAllText(file);
            switch (Path.GetFileName(file))
            {
                case Readme:
                    return text.Split('\n')[0].Trim() == "# CopyPasteFile";
                case License:
                    return text.Contains("MIT License") && text.Contains(Program.Company);
                default:
                    return Settings.IsSettings(text);
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return false;
    }

    // The settings and the state in the folder. conversions.ini is a name that another program could use, too.
    internal static List<string> DataIn(string folder, bool installFolder)
    {
        var files = new List<string> { Path.Combine(folder, ProgramState.FileName) };
        string settings = Path.Combine(folder, Settings.FileName);
        if (installFolder || IsOurs(settings))
        {
            files.Add(settings);
        }
        return files;
    }

    // A new folder for one download, so that two at the same time do not get in each other's way.
    internal static string NewDownload(string dataFolder)
    {
        return Directory.CreateDirectory(Path.Combine(dataFolder, UpdatesFolder, "CopyPasteFile-" + Guid.NewGuid().ToString("N"))).FullName;
    }

    // The names given by NewDownload, and those of versions up to 1.12.0, which contain the version.
    static bool IsDownload(string path)
    {
        return Regex.IsMatch(Path.GetFileName(path), @"^CopyPasteFile-([0-9a-f]{32}|\d+(\.\d+){1,3}(-win-portable\.zip)?)$");
    }

    // What an update leaves in the updates folder. Files first, then the folders that should be empty.
    internal static void Downloads(string dataFolder, List<string> files, List<string> folders)
    {
        string updates = Path.Combine(dataFolder, UpdatesFolder);
        if (!Directory.Exists(updates)) return;
        files.AddRange(Directory.GetFiles(updates, "CopyPasteFile-*-win-portable.zip").Where(IsDownload));
        foreach (string folder in Directory.GetDirectories(updates, "CopyPasteFile-*").Where(IsDownload)) Download(folder, files, folders);
        folders.Add(updates);
    }

    internal static void Download(string folder, List<string> files, List<string> folders)
    {
        files.AddRange(Package.Concat(new[] { DownloadedZip }).Select(delegate(string name) { return Path.Combine(folder, name); }).Where(File.Exists));
        folders.Add(folder);
    }
}

class RemovalPlan
{
    internal readonly List<string> Files = new List<string>();
    internal readonly List<string> Folders = new List<string>(); // Removed only if they are empty then
}

class Installation
{
    // The menus of the empty area in a folder and of a folder itself
    internal const string MenuKey = @"Software\Classes\Directory\Background\shell\CopyPasteFile",
        FolderMenuKey = @"Software\Classes\Directory\shell\CopyPasteFile",
        AppKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\CopyPasteFile";

    internal readonly string Folder;
    readonly RegistryKey root;
    readonly string startMenu;

    internal Installation(RegistryKey root, string folder, string startMenu)
    {
        this.root = root;
        Folder = folder;
        this.startMenu = startMenu;
    }

    internal static Installation ForCurrentUser()
    {
        return new Installation(Registry.CurrentUser,
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\CopyPasteFile"),
            Environment.GetFolderPath(Environment.SpecialFolder.Programs));
    }

    internal string InstalledExe { get { return Path.Combine(Folder, AppFiles.Exe); } }

    internal string Shortcut { get { return Path.Combine(startMenu, "CopyPasteFile.lnk"); } }

    internal bool IsInstalled(string exe)
    {
        return SamePath(Path.GetDirectoryName(exe), Folder);
    }

    // A build of the source code, in its folder or up to five folders below it. It never updates or deletes itself.
    internal static bool IsDevBuild(string folder)
    {
        var parent = new DirectoryInfo(folder);
        for (int level = 0; level <= 5 && parent != null; level++, parent = parent.Parent)
        {
            if (File.Exists(Path.Combine(parent.FullName, @"src\Program.cs"))) return true;
        }
        return false;
    }

    // Copies the program and, if there are none yet, its settings, and returns the installed program. A copy that is
    // running there goes on; the caller restarts the background program. If something fails, the previous program is back.
    internal string Install(string exe)
    {
        string from = Path.GetDirectoryName(exe), old = InstalledExe + UpdateSwap.OldSuffix;
        Directory.CreateDirectory(Folder);
        bool replaces = File.Exists(InstalledExe);
        // As new files, so that Windows does not treat them as downloads and ask before each start.
        using (StagedFile staged = Stage(exe))
        {
            if (replaces)
            {
                File.Delete(old);
                File.Move(InstalledExe, old);
            }
            try
            {
                File.Move(staged.FilePath, InstalledExe);
                CopyData(from);
                Register();
            }
            catch
            {
                if (replaces) UpdateSwap.Undo(InstalledExe);
                else TryRemove();
                throw;
            }
        }
        UpdateSwap.TryDelete(old);
        foreach (string document in AppFiles.Documents(from, false))
        {
            try
            {
                Publish(document, Path.Combine(Folder, Path.GetFileName(document)));
            }
            catch (IOException) { } // It runs without them.
            catch (UnauthorizedAccessException) { }
        }
        return InstalledExe;
    }

    // After a first installation that failed
    void TryRemove()
    {
        UpdateSwap.TryDelete(InstalledExe);
        try
        {
            Unregister(InstalledExe);
        }
        catch (Exception) { } // The reason for the failure is reported, not this one.
    }

    // What is there already stays. The choices for updates are only taken along if nothing was installed before.
    void CopyData(string from)
    {
        List<string> mine = AppFiles.DataIn(from, false);
        if (File.Exists(Path.Combine(Folder, Settings.FileName)))
        {
            return;
        }
        foreach (string file in mine.Where(File.Exists))
        {
            string target = Path.Combine(Folder, Path.GetFileName(file));
            if (!File.Exists(target)) Publish(file, target);
        }
    }

    StagedFile Stage(string source)
    {
        return new StagedFile(Folder, delegate(FileStream stream)
        {
            using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) input.CopyTo(stream);
        });
    }

    void Publish(string source, string target)
    {
        using (StagedFile staged = Stage(source))
        {
            File.Delete(target);
            File.Move(staged.FilePath, target);
        }
    }

    // Whether "Paste as file" is in the menu of folders
    internal bool IsInMenu
    {
        get
        {
            foreach (string key in new[] { MenuKey, FolderMenuKey })
            {
                using (RegistryKey menu = root.OpenSubKey(key))
                {
                    if (menu != null) return true;
                }
            }
            return false;
        }
    }

    // Remembers the choice, so that updates keep it. If the entries can't be changed, the choice stays as it was, too.
    internal void ShowInMenu(bool on)
    {
        bool? before = null;
        ProgramState.Change(Folder, delegate(ProgramState s)
        {
            before = s.ShowInMenu;
            s.ShowInMenu = on;
        });
        try
        {
            UpdateMenu(on);
        }
        catch
        {
            ProgramState.Change(Folder, delegate(ProgramState s) { s.ShowInMenu = before; });
            throw;
        }
    }

    void UpdateMenu(bool on)
    {
        if (on)
        {
            RegisterMenu(MenuKey, "");
            RegisterMenu(FolderMenuKey, "/into ");
        }
        else
        {
            RemoveMenu(InstalledExe);
        }
    }

    // The menu entries if they are wanted, the entry in the Start menu and the one under Installed apps
    internal void Register()
    {
        string exe = InstalledExe;
        UpdateMenu(ProgramState.Load(Folder).ShowInMenu ?? IsInMenu);
        using (RegistryKey app = root.CreateSubKey(AppKey))
        {
            app.SetValue("DisplayName", Program.Name);
            app.SetValue("DisplayVersion", Program.VersionText);
            app.SetValue("Publisher", "ristflo");
            app.SetValue("InstallLocation", Folder);
            app.SetValue("DisplayIcon", exe);
            app.SetValue("UninstallString", "\"" + exe + "\" /uninstall");
            app.SetValue("URLInfoAbout", Program.Repository);
            app.SetValue("NoModify", 1);
            app.SetValue("NoRepair", 1);
            app.SetValue("EstimatedSize", (int)(new FileInfo(exe).Length / 1024));
        }
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true));
        dynamic link = shell.CreateShortcut(Shortcut);
        link.TargetPath = exe;
        link.Arguments = "/settings";
        link.WorkingDirectory = Folder;
        link.Save();
        File.Delete(Path.Combine(startMenu, "CopyPasteFile settings.lnk")); // Its name in 1.8
    }

    void RegisterMenu(string key, string option)
    {
        using (RegistryKey menu = root.CreateSubKey(key))
        using (RegistryKey command = menu.CreateSubKey("command"))
        {
            menu.SetValue("", "Paste as file");
            menu.SetValue("Icon", InstalledExe);
            menu.SetValue("MultiSelectModel", "Single"); // Not for several folders at once
            // "%V\." instead of "%V": for a drive root, "C:\" would end in \" and be parsed as an escaped quote.
            command.SetValue("", "\"" + InstalledExe + "\" " + option + "\"%V\\.\"");
        }
    }

    // Removes what refers to this copy, and leaves what belongs to another one.
    internal void Unregister(string exe)
    {
        BackgroundProgram.SetStartup(root, exe, false);
        RemoveMenu(exe);
        if (IsInstalled(exe))
        {
            root.DeleteSubKeyTree(AppKey, false);
            File.Delete(Shortcut);
            File.Delete(Path.Combine(startMenu, "CopyPasteFile settings.lnk"));
        }
    }

    void RemoveMenu(string exe)
    {
        foreach (string key in new[] { MenuKey, FolderMenuKey })
        {
            using (RegistryKey command = root.OpenSubKey(key + @"\command"))
            {
                if (command != null && (command.GetValue("") as string ?? "").StartsWith("\"" + exe + "\"", StringComparison.OrdinalIgnoreCase))
                {
                    command.Close();
                    root.DeleteSubKeyTree(key, false);
                }
            }
        }
    }

    internal RemovalPlan PlanRemoval(string exe, bool withSettings)
    {
        var plan = new RemovalPlan();
        string folder = Path.GetDirectoryName(exe);
        plan.Files.Add(exe);
        plan.Files.Add(exe + UpdateSwap.OldSuffix);
        plan.Files.AddRange(AppFiles.Documents(folder, IsInstalled(exe)));
        AppFiles.Downloads(folder, plan.Files, plan.Folders);
        if (withSettings) plan.Files.AddRange(AppFiles.DataIn(folder, IsInstalled(exe)));
        // Only a folder of its own, never one such as Downloads that happens to be empty.
        if (IsInstalled(exe) || Path.GetFileName(folder).StartsWith("CopyPasteFile", StringComparison.OrdinalIgnoreCase)) plan.Folders.Add(folder);
        return plan;
    }

    static bool SamePath(string a, string b)
    {
        return Path.GetFullPath(a).TrimEnd('\\').Equals(Path.GetFullPath(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
    }
}

// A running program cannot delete itself, so a small script does it afterwards. It deletes each file by its full name
// and the folders only if they are empty, without wildcards. The Windows tools have full paths, because PATH may lead
// to others with the same names, such as the find of Git.
static class CleanupScript
{
    internal static string Build(int processId, RemovalPlan plan)
    {
        var text = new StringBuilder("@echo off\r\nsetlocal DisableDelayedExpansion\r\nchcp 65001 >NUL\r\nset tries=0\r\nset tools=%SystemRoot%\\System32\r\n:wait\r\n");
        text.AppendLine("\"%tools%\\tasklist.exe\" /FI \"PID eq " + processId + "\" /FO CSV /NH 2>NUL | \"%tools%\\find.exe\" \"\"\"" + processId + "\"\"\" >NUL");
        text.AppendLine("if errorlevel 1 goto remove\r\nset /a tries+=1\r\nif %tries% GEQ 60 goto remove\r\n\"%tools%\\ping.exe\" -n 2 127.0.0.1 >NUL\r\ngoto wait\r\n:remove");
        plan.Files.ForEach(delegate(string file) { text.AppendLine("del /f /q \"" + file.Replace("%", "%%") + "\" 2>NUL"); });
        plan.Folders.ForEach(delegate(string folder) { text.AppendLine("rmdir \"" + folder.Replace("%", "%%") + "\" 2>NUL"); });
        text.AppendLine("(goto) 2>NUL & del /f /q \"%~f0\""); // Ends the script before it deletes itself.
        return text.ToString();
    }

    internal static void Start(RemovalPlan plan)
    {
        string file = Path.Combine(Path.GetTempPath(), "CopyPasteFile-cleanup-" + Guid.NewGuid().ToString("N") + ".cmd");
        File.WriteAllText(file, Build(Process.GetCurrentProcess().Id, plan), new UTF8Encoding(false));
        Process.Start(StartInfo(file)).Dispose();
    }

    // With the full path of cmd.exe: Windows would first look for it next to this program, which may be in Downloads.
    // The script is named without its folder, because cmd.exe would replace %names% in there.
    internal static ProcessStartInfo StartInfo(string script)
    {
        return new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/d /v:off /s /c \"\".\\" + Path.GetFileName(script) + "\"\"")
        {
            // Not in the folder that is removed, because that would lock it.
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(script)
        };
    }
}
