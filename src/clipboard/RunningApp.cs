// The running programs that the settings are compared with.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

// A program that is currently running.
class RunningApp
{
    readonly string processName; // Without ".exe"
    readonly int id;
    string path;
    int? version;

    RunningApp(string processName, int id)
    {
        this.processName = processName;
        this.id = id;
    }

    // The name of the program file without ".exe".
    internal string ProcessName
    {
        get { return processName; }
    }

    // The full path, or empty if it is not known. Like the version only read when needed.
    string Path
    {
        get { return path ?? (path = PathOf(id)); }
    }

    // The name in the program file, or else the name of that file.
    internal string Title
    {
        get
        {
            string title = Path == "" ? "" : ProgramFinder.Title(Path);
            return title != "" ? title : processName;
        }
    }

    // The main version, or zero if it is not known.
    internal int Version
    {
        get
        {
            if (version == null)
            {
                version = VersionOf(Path);
            }
            return version.Value;
        }
    }

    // Returns null if there is no such window.
    internal static RunningApp OfWindow(IntPtr window)
    {
        try
        {
            uint id;
            if (GetWindowThreadProcessId(window, out id) == 0)
            {
                return null;
            }
            using (Process process = Process.GetProcessById((int)id))
            {
                return new RunningApp(process.ProcessName, (int)id);
            }
        }
        catch (Exception)
        {
            return null; // Closed in the meantime.
        }
    }

    // The program that filled the clipboard, or null if Windows does not know it.
    internal static RunningApp OfClipboard()
    {
        return OfWindow(GetClipboardOwner());
    }

    // running is null for an unknown program.
    internal static bool IsIn(List<ProgramEntry> list, RunningApp running)
    {
        return list.Exists(delegate(ProgramEntry program)
        {
            if (program == ProgramEntry.Any)
            {
                return true;
            }
            if (program == ProgramEntry.Unknown || running == null)
            {
                return program == ProgramEntry.Unknown && running == null;
            }
            return program.Executables.Exists(running.Is);
        });
    }

    bool Is(Executable executable)
    {
        return executable.Enabled
            && processName.Equals(executable.ProcessName, StringComparison.OrdinalIgnoreCase)
            && (executable.Folder == "" || Path.Equals(executable.FullPath, StringComparison.OrdinalIgnoreCase))
            && (executable.Version == "" || executable.Version == Version.ToString());
    }

    // Returns an empty string if it is not known. Also works for programs running as administrator.
    internal static string PathOf(int processId)
    {
        const uint QueryLimitedInformation = 0x1000;
        IntPtr process = OpenProcess(QueryLimitedInformation, false, processId);
        if (process == IntPtr.Zero)
        {
            return "";
        }
        try
        {
            var result = new StringBuilder(32768);
            int length = result.Capacity;
            return QueryFullProcessImageName(process, 0, result, ref length) ? result.ToString() : "";
        }
        finally
        {
            CloseHandle(process);
        }
    }

    // The main version of a program file, or zero if it is not known.
    internal static int VersionOf(string path)
    {
        try
        {
            return FileVersionInfo.GetVersionInfo(path).FileMajorPart;
        }
        catch (Exception)
        {
            return 0;
        }
    }

    [DllImport("kernel32.dll")]
    static extern IntPtr OpenProcess(uint access, bool inherit, int id);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern bool QueryFullProcessImageName(IntPtr process, uint flags, StringBuilder path, ref int length);

    [DllImport("kernel32.dll")]
    static extern bool CloseHandle(IntPtr handle);

    [DllImport("user32.dll")]
    static extern IntPtr GetClipboardOwner();

    [DllImport("user32.dll")]
    static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
}
