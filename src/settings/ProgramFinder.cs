// Finds executables for the definition of a program: running ones, and ones that are similar to those
// already chosen, such as other versions of the same program. Also tells which programs are on this computer.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Runtime.InteropServices;
using Microsoft.Win32;

// An executable that can be added.
class FoundExecutable
{
    internal string Path;
    internal string Reason;      // Why it is offered
    internal bool Recommended;   // Whether it is chosen at first

    internal string FileName { get { return System.IO.Path.GetFileName(Path); } }
}

static class ProgramFinder
{
    // Programs that have a window, by name.
    internal static List<FoundExecutable> Running()
    {
        var result = new List<FoundExecutable>();
        foreach (string path in RunningPaths(null, true))
        {
            result.Add(new FoundExecutable { Path = path, Reason = Describe(path) });
        }
        return result.OrderBy(delegate(FoundExecutable f) { return f.FileName; }, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    // The executables that Windows knows on this computer. Takes a few seconds and needs an STA thread, like Similar.
    internal static HashSet<string> Installed(CancellationToken token)
    {
        var installed = new HashSet<string>(RunningPaths(null, false), StringComparer.OrdinalIgnoreCase);
        installed.UnionWith(RegisteredPaths(token));
        installed.UnionWith(ShortcutTargets(token));
        installed.RemoveWhere(delegate(string path) { return !File.Exists(path); }); // Left behind by an uninstaller.
        // Apps from the Microsoft Store, such as Teams, have a link with their file name here.
        string links = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\WindowsApps");
        try
        {
            installed.UnionWith(Directory.EnumerateFiles(links, "*.exe"));
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return installed;
    }

    internal static bool IsInstalled(Executable executable, HashSet<string> installed)
    {
        if (executable.Folder != "")
        {
            return IsOnServer(executable.Folder) || File.Exists(executable.FullPath);
        }
        return installed.Any(executable.Covers)
            || new[] { Environment.SpecialFolder.Windows, Environment.SpecialFolder.System }.Any(delegate(Environment.SpecialFolder folder)
            {
                string path = Path.Combine(Environment.GetFolderPath(folder), executable.FileName);
                return File.Exists(path) && executable.Covers(path);
            });
    }

    // Such a file is not looked for, because a server that does not answer would block the window for long.
    internal static bool IsOnServer(string folder)
    {
        try
        {
            return folder.StartsWith(@"\\") || new DriveInfo(Path.GetPathRoot(folder)).DriveType == DriveType.Network;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    // Takes a few seconds, because it reads all shortcuts in the Start menu. They need an STA thread.
    internal static List<FoundExecutable> Similar(List<Executable> chosen, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var names = new HashSet<string>(chosen.Select(delegate(Executable e) { return e.FileName; }), StringComparer.OrdinalIgnoreCase);
        var installed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        installed.UnionWith(RunningPaths(null, true));
        installed.UnionWith(RegisteredPaths(token));
        installed.UnionWith(ShortcutTargets(token));

        // The files that are already meant, with their full paths.
        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Executable executable in chosen)
        {
            token.ThrowIfCancellationRequested();
            if (executable.Folder != "")
            {
                known.Add(executable.FullPath);
            }
            else
            {
                known.UnionWith(installed.Where(delegate(string path) { return executable.Covers(path); }));
                known.UnionWith(RunningPaths(executable.ProcessName, false));
            }
        }
        foreach (string path in known.ToList())
        {
            token.ThrowIfCancellationRequested();
            installed.UnionWith(InNeighborFolders(path));
        }
        HashSet<string> products = new HashSet<string>(known.Select(new Func<string, string>(Product)));
        products.Remove("");

        var result = new List<FoundExecutable>();
        foreach (string path in installed.OrderBy(delegate(string p) { return p; }, StringComparer.OrdinalIgnoreCase))
        {
            token.ThrowIfCancellationRequested();
            if (!File.Exists(path) || chosen.Exists(delegate(Executable e) { return e.Covers(path); }))
            {
                continue;
            }
            bool sameName = names.Contains(Path.GetFileName(path));
            if (sameName || (products.Contains(Product(path)) && !IsHelper(path)))
            {
                result.Add(new FoundExecutable
                {
                    Path = path, Recommended = sameName,
                    Reason = Describe(path) + (sameName ? "" : " \u00B7 same product")
                });
            }
        }
        return result.OrderByDescending(delegate(FoundExecutable f) { return f.Recommended; }).ToList();
    }

    // True if the program is likely to be in a different folder after its next update.
    internal static bool FolderChangesWithUpdates(string path)
    {
        return path.IndexOf(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase) >= 0
            || Path.GetDirectoryName(path).Split('\\').Any(delegate(string folder)
            {
                return Regex.IsMatch(folder, @"^(app-|v)?\d+(\.\d+)+$", RegexOptions.IgnoreCase);
            });
    }

    // What the program calls itself, or an empty string.
    internal static string Title(string path)
    {
        try
        {
            FileVersionInfo info = FileVersionInfo.GetVersionInfo(path);
            return (string.IsNullOrWhiteSpace(info.FileDescription) ? info.ProductName ?? "" : info.FileDescription).Trim();
        }
        catch (Exception)
        {
            return "";
        }
    }

    internal static FoundExecutable Describe(string path, bool recommended)
    {
        return new FoundExecutable { Path = path, Reason = Describe(path), Recommended = recommended };
    }

    static string Describe(string path)
    {
        try
        {
            int version = FileVersionInfo.GetVersionInfo(path).FileMajorPart;
            return Title(path) + (version == 0 ? "" : " \u00B7 version " + version);
        }
        catch (Exception)
        {
            return "";
        }
    }

    // Company and product without version numbers. Empty if there is none, or for parts of Windows,
    // which all belong to the same product.
    static string Product(string path)
    {
        try
        {
            FileVersionInfo info = FileVersionInfo.GetVersionInfo(path);
            string product = Regex.Replace(info.ProductName ?? "", @"[\d.]+", "").Trim();
            return product == "" || product.Contains("Operating System") ? "" : info.CompanyName + "|" + product;
        }
        catch (Exception)
        {
            return "";
        }
    }

    static bool IsHelper(string path)
    {
        return Regex.IsMatch(Path.GetFileName(path), "unins|setup|install|update|crash|report|helper", RegexOptions.IgnoreCase);
    }

    // The same file in folders next to the ones above it, for example
    // C:\Program Files\Rhino 8\System\Rhino.exe for C:\Program Files\Rhino 9\System\Rhino.exe.
    static IEnumerable<string> InNeighborFolders(string path)
    {
        var result = new List<string>();
        string below = Path.GetFileName(path);
        for (var folder = new DirectoryInfo(Path.GetDirectoryName(path)); folder.Parent != null; folder = folder.Parent)
        {
            try
            {
                foreach (DirectoryInfo neighbor in folder.Parent.GetDirectories())
                {
                    string candidate = Path.Combine(neighbor.FullName, below);
                    if (File.Exists(candidate))
                    {
                        result.Add(candidate);
                    }
                }
            }
            catch (Exception)
            {
                // No access to this folder.
            }
            below = Path.Combine(folder.Name, below);
        }
        return result;
    }

    static IEnumerable<string> RunningPaths(string processName, bool onlyWithWindow)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Process process in processName == null ? Process.GetProcesses() : Process.GetProcessesByName(processName))
        {
            using (process)
            {
                try
                {
                    if (!onlyWithWindow || process.MainWindowHandle != IntPtr.Zero)
                    {
                        result.Add(RunningApp.PathOf(process.Id));
                    }
                }
                catch (Exception)
                {
                    // Closed in the meantime.
                }
            }
        }
        result.Remove("");
        return result;
    }

    // The programs that can be started by name with Win+R.
    static IEnumerable<string> RegisteredPaths(CancellationToken token)
    {
        var result = new List<string>();
        foreach (RegistryHive hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
        {
            foreach (RegistryView view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                using (RegistryKey root = RegistryKey.OpenBaseKey(hive, view))
                using (RegistryKey paths = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths"))
                {
                    foreach (string name in paths == null ? new string[0] : paths.GetSubKeyNames())
                    {
                        token.ThrowIfCancellationRequested();
                        try
                        {
                            using (RegistryKey key = paths.OpenSubKey(name))
                            {
                                if (key != null) AddExecutable(result, key.GetValue("") as string);
                            }
                        }
                        catch (UnauthorizedAccessException) { }
                        catch (System.Security.SecurityException) { }
                        catch (IOException) { } // Removed during enumeration.
                    }
                }
            }
        }
        return result;
    }

    static IEnumerable<string> ShortcutTargets(CancellationToken token)
    {
        var result = new List<string>();
        dynamic shell;
        try
        {
            shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true));
        }
        catch (COMException)
        {
            return result;
        }
        foreach (Environment.SpecialFolder menu in new[] { Environment.SpecialFolder.CommonStartMenu, Environment.SpecialFolder.StartMenu })
        {
            try
            {
                foreach (string file in Directory.EnumerateFiles(Environment.GetFolderPath(menu), "*.lnk", SearchOption.AllDirectories))
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        AddExecutable(result, (string)shell.CreateShortcut(file).TargetPath);
                    }
                    catch (COMException) { } // Ignore one unreadable shortcut.
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception)
            {
                // No access; the other sources remain.
            }
        }
        return result;
    }

    static void AddExecutable(List<string> list, string path)
    {
        path = Environment.ExpandEnvironmentVariables(path ?? "").Trim('"', ' ');
        if (Executable.IsFullPath(path))
        {
            list.Add(path);
        }
    }
}
