// Saves what is on the clipboard as a new file in the folder given as the first argument, if there
// is a conversion for it (see Conversion.cs), then selects the file in Explorer with its name
// ready to be edited.
//
// After /into, the folder is not the one in view but one that was right-clicked, so it is opened with the new file.
//
// Other arguments: none (offers to install this copy, or shows the settings), /settings, /hotkey (stays in the
// background and does this on Ctrl+V in Explorer; see PasteHotkey.cs), /install and /install-hotkey (for install.ps1),
// /uninstall, /update (the daily check) and /after-update (the first start of a new version).
//
// Compiled by build.ps1 with the C# 5 compiler included in Windows, so no newer syntax here.

using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyTitle("CopyPasteFile")]
[assembly: AssemblyProduct("CopyPasteFile")]
[assembly: AssemblyDescription("Saves what is on the clipboard as a file, and pastes the contents of files.")]
[assembly: AssemblyCompany("ristflo")]
[assembly: AssemblyCopyright("Copyright \u00A9 2026 ristflo")]
// Major.minor.patch: raise the patch number for fixes, the minor one for new features and the major one for changes
// that break settings or habits. app.manifest repeats it, and the tag of a release is v<version>.
[assembly: AssemblyVersion("1.14.0")]
[assembly: TargetFramework(".NETFramework,Version=v4.8")] // Otherwise .NET imitates older versions.

static class Program
{
    internal const string Name = "CopyPasteFile";

    internal const string Repository = "https://github.com/ristflo/CopyPasteFile";

    // As in LICENSE.txt
    internal static readonly string Company = ((AssemblyCompanyAttribute)Attribute.GetCustomAttribute(
        Assembly.GetExecutingAssembly(), typeof(AssemblyCompanyAttribute))).Company;

    internal static readonly Version Version = Assembly.GetExecutingAssembly().GetName().Version;

    internal static readonly string VersionText = AppVersions.Display(Version), NameAndVersion = Name + " " + VersionText;

    // An update renames the file while it runs, so the path is read once.
    internal static readonly string ExePath = Application.ExecutablePath;

    [STAThread]
    static int Main(string[] args)
    {
        string command = args.Length == 0 ? "" : args[0];
        switch (command)
        {
            case "":
                return Setup.Start();
            case "/settings":
                if (args.Length == 3 && args[1] == "installed")
                {
                    Updater.WaitForExit(args[2]); // Its settings window may still be open.
                    return SettingsWindow.Run(BackgroundProgram.StartsAtSignIn ? "Installed. Copy something, open a folder and press Ctrl+V."
                        : "Installed. Choose under App how to paste.");
                }
                return SettingsWindow.Run();
            case "/install":
            case "/install-hotkey":
                try
                {
                    Setup.InstallQuietly(command == "/install-hotkey");
                    return 0;
                }
                catch (Exception e)
                {
                    return Fail("CopyPasteFile could not be installed.\n\n" + e.Message);
                }
            case "/uninstall":
                return Setup.Uninstall(IntPtr.Zero) ? 0 : 1;
            case "/update":
                return Updater.RunCheck();
            case "/after-update":
                return Updater.Finish(args);
        }
        bool into = command == "/into" && args.Length == 2;
        if (!into && (args.Length != 1 || (command.StartsWith("/") && command != "/hotkey")))
        {
            return Fail("Usage: CopyPasteFile.exe [<folder> | /settings | /hotkey | /uninstall]");
        }
        try
        {
            ActiveRules.Load();
        }
        catch (Exception e)
        {
            return Fail("There is a problem with " + Settings.FileName + ".\n\n" + e.Message
                + "\n\nCorrect it in the settings window or in " + Settings.FilePath);
        }
        if (args[0] == "/hotkey")
        {
            return PasteHotkey.Run();
        }
        int result = PasteInto(args[into ? 1 : 0], null, into);
        FormatChoice.WaitUntilClosed();
        return result;
    }

    // view is the Explorer view showing the folder, or null to search for it. If open is true, the folder is opened.
    internal static int PasteInto(string folder, dynamic view, bool open = false)
    {
        PastedFile file = null;
        ClipboardSnapshot clipboard;
        ClipboardToFile used = null;
        List<ClipboardToFile> formats;
        try
        {
            clipboard = new ClipboardSnapshot();
            formats = ActiveRules.ToFile();
            if (!clipboard.IsCurrent)
            {
                // Probing text for SVG can cause delayed rendering.
                clipboard = new ClipboardSnapshot();
                formats = ActiveRules.ToFile();
            }
            byte[] data;
            string problem;
            used = FirstUsable(formats, clipboard, out data, out problem);
            if (used == null)
            {
                return Fail(problem == null ? "There is nothing on the clipboard that can be saved as a file."
                    : "The file could not be saved.\n\n" + problem);
            }
            folder = Path.GetFullPath(folder);
            string name = FileNames.ForPaste(ActiveRules.NameTemplate, folder, used, formats, clipboard);
            file = PastedFile.Create(folder, name, used.Extension, data, formats.Count > 1);
        }
        catch (Exception e)
        {
            return Fail("The file could not be saved.\n\n" + e.Message);
        }

        if (open)
        {
            OpenAndRename(file.FilePath);
        }
        else
        {
            SelectInExplorer(file.FilePath, view, true);
        }
        FormatChoice.Offer(file, used, formats, view, clipboard);
        return 0;
    }

    // All from the same copy: throws a ClipboardChangedException if another program copies something in between.
    internal static ClipboardToFile FirstUsable(List<ClipboardToFile> formats, ClipboardSnapshot clipboard, out byte[] data, out string problem)
    {
        return FirstUsable(formats, delegate(ClipboardToFile conversion)
        {
            try
            {
                return clipboard.Read(conversion.Read);
            }
            catch (ClipboardChangedException)
            {
                throw;
            }
            catch (Exception)
            {
                clipboard.AcceptFailedRead();
                throw;
            }
        }, out data, out problem);
    }

    // Returns the first format that can be read, or null. Those before it, which were announced but are not
    // usable, are removed from the list. problem is the first reason why one could not be read, or null.
    internal static ClipboardToFile FirstUsable(List<ClipboardToFile> formats, Func<ClipboardToFile, byte[]> read,
        out byte[] data, out string problem)
    {
        problem = null;
        foreach (ClipboardToFile conversion in formats.ToArray())
        {
            try
            {
                data = read(conversion);
            }
            catch (ClipboardChangedException)
            {
                throw;
            }
            catch (Exception e)
            {
                problem = problem ?? e.Message;
                data = null;
            }
            if (data != null)
            {
                return conversion;
            }
            formats.Remove(conversion);
        }
        data = null;
        return null;
    }

    internal static int Fail(string message)
    {
        MessageBox.Show(message, Name, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        return 1;
    }

    // The file is already saved at this point, so a failure here is not worth an error message.
    // If wanted, Explorer also starts to rename it.
    internal static void SelectInExplorer(string file, dynamic view, bool rename)
    {
        try
        {
            if (SelectInOpenView(file, view ?? FindOpenView(Path.GetDirectoryName(file)), rename))
            {
                return;
            }
        }
        catch (Exception)
        {
            // Explorer did not cooperate; use the fallback.
        }
        OpenFolderAndSelect(file, rename, IsDesktop(Path.GetDirectoryName(file)));
    }

    // Shows the folder in a window, a new one if necessary, and starts to rename the file there.
    static void OpenAndRename(string file)
    {
        try
        {
            string folder = Path.GetDirectoryName(file);
            bool wasOpen = IsOpen(folder);
            // Not on the desktop itself, which the window that was clicked in covers.
            OpenFolderAndSelect(file, true, false);
            // In a window that was open already, Explorer only selects the file.
            for (int attempt = 0; wasOpen && attempt < 20 && PasteHotkey.RenameBox() == IntPtr.Zero; attempt++)
            {
                Thread.Sleep(100);
                dynamic view = PasteHotkey.FocusedView();
                if (view != null && SamePath((string)view.Folder.Self.Path, folder))
                {
                    SelectInOpenView(file, view, true);
                    return;
                }
            }
        }
        catch (Exception)
        {
            // Explorer did not cooperate; the file is saved.
        }
    }

    static bool IsOpen(string folder)
    {
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application"));
        dynamic windows = shell.Windows();
        for (int i = 0; i < windows.Count; i++)
        {
            try
            {
                if (SamePath((string)windows.Item(i).Document.Folder.Self.Path, folder))
                {
                    return true;
                }
            }
            catch (Exception)
            {
                // Not a folder window, or it was closed in the meantime.
            }
        }
        return false;
    }

    static bool SelectInOpenView(string file, dynamic view, bool rename)
    {
        const int Select = 1, Edit = 3, DeselectOthers = 4, EnsureVisible = 8, Focus = 16;

        if (view == null)
        {
            return false;
        }

        // The view learns about the new file with a delay, so repeat until it is really selected.
        SHChangeNotify(0x2 /* SHCNE_CREATE */, 0x1005 /* SHCNF_PATHW | SHCNF_FLUSH */, file, IntPtr.Zero);
        dynamic item = view.Folder.ParseName(Path.GetFileName(file));
        for (int attempt = 0; attempt < 20; attempt++)
        {
            view.SelectItem(item, Select | DeselectOthers | EnsureVisible | Focus);
            dynamic selected = view.SelectedItems();
            if (selected.Count == 1 && SamePath((string)selected.Item(0).Path, file))
            {
                if (rename)
                {
                    view.SelectItem(item, Edit | DeselectOthers | EnsureVisible | Focus);
                }
                return true;
            }
            Thread.Sleep(100);
        }
        return false;
    }

    // Finds the view the user most likely clicked in: the one with the keyboard focus, then the active
    // Explorer window if it shows the folder, then the desktop, then any other window showing the folder.
    static dynamic FindOpenView(string folder)
    {
        // Several tabs of one window can show the same folder, and only one of them is visible.
        dynamic focused = PasteHotkey.FocusedView();
        if (focused != null && SamePath((string)focused.Folder.Self.Path, folder))
        {
            return focused;
        }
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application"));
        dynamic windows = shell.Windows();
        long active = GetForegroundWindow().ToInt64();
        dynamic other = null;

        for (int i = 0; i < windows.Count; i++)
        {
            try
            {
                dynamic window = windows.Item(i);
                dynamic view = window.Document;
                if (SamePath((string)view.Folder.Self.Path, folder))
                {
                    if ((long)window.HWND == active)
                    {
                        return view;
                    }
                    other = view;
                }
            }
            catch (Exception)
            {
                // Not a folder window, or it was closed in the meantime.
            }
        }

        if (IsDesktop(folder))
        {
            dynamic desktop = FindDesktop(windows);
            if (desktop != null)
            {
                return desktop.Document;
            }
        }
        return other;
    }

    internal static dynamic FindDesktop(dynamic windows)
    {
        object location = 0, root = null;
        int handle = 0;
        return windows.FindWindowSW(ref location, ref root, 8 /* SWC_DESKTOP */,
            ref handle, 1 /* SWFO_NEEDDISPATCH */);
    }

    static bool SamePath(string a, string b)
    {
        return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    }

    static bool IsDesktop(string folder)
    {
        return SamePath(folder, Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
    }

    // Starts the rename only if it has to open a new window; otherwise it just selects the file.
    static void OpenFolderAndSelect(string file, bool rename, bool onDesktop)
    {
        const uint OpenDesktop = 2;
        uint edit = rename ? 1u : 0;

        IntPtr item;
        uint attributes;
        if (SHParseDisplayName(file, IntPtr.Zero, out item, 0, out attributes) != 0)
        {
            return;
        }
        try
        {
            SHOpenFolderAndSelectItems(item, 0, IntPtr.Zero, onDesktop ? edit | OpenDesktop : edit);
        }
        finally
        {
            Marshal.FreeCoTaskMem(item);
        }
    }

    [DllImport("user32.dll")]
    internal static extern IntPtr GetForegroundWindow();

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern void SHChangeNotify(int eventId, uint flags, string path, IntPtr unused);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHParseDisplayName(string name, IntPtr bindContext, out IntPtr item,
        uint attributesIn, out uint attributesOut);

    [DllImport("shell32.dll")]
    static extern int SHOpenFolderAndSelectItems(IntPtr item, uint count, IntPtr children, uint flags);
}
