// How the settings window finds out about the background program (see PasteHotkey.cs) and controls it. They are
// separate processes, so they share named objects of the user's session, which end with the background program.

using System;
using System.Diagnostics;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Text;
using System.Threading;
using Microsoft.Win32;

// What the background program tells: whether it is paused, and the last copied file it could not convert.
sealed class BackgroundStatus : IDisposable
{
    const string Name = @"Local\CopyPasteFile.Status";
    const int Size = 4096;

    internal bool Paused;
    internal string Problem = "";

    readonly MemoryMappedFile shared;

    // For the background program, which keeps it open.
    internal BackgroundStatus(string name = Name)
    {
        shared = MemoryMappedFile.CreateOrOpen(name, Size);
        Publish();
    }

    BackgroundStatus(bool paused, string problem)
    {
        Paused = paused;
        Problem = problem;
    }

    internal void Publish()
    {
        byte[] text = Encoding.Unicode.GetBytes(Problem.Length > 1000 ? Problem.Substring(0, 1000) : Problem);
        using (MemoryMappedViewAccessor view = shared.CreateViewAccessor())
        {
            view.Write(4, 0); // No text while it is being replaced
            view.WriteArray(8, text, 0, text.Length);
            view.Write(0, Paused ? 1 : 0);
            view.Write(4, text.Length);
        }
    }

    // Returns null if the background program is not running.
    internal static BackgroundStatus Read(string name = Name)
    {
        try
        {
            using (MemoryMappedFile file = MemoryMappedFile.OpenExisting(name, MemoryMappedFileRights.Read))
            using (MemoryMappedViewAccessor view = file.CreateViewAccessor(0, Size, MemoryMappedFileAccess.Read))
            {
                var text = new byte[Math.Max(0, Math.Min(view.ReadInt32(4), 2000))];
                view.ReadArray(8, text, 0, text.Length);
                return new BackgroundStatus(view.ReadInt32(0) != 0, Encoding.Unicode.GetString(text));
            }
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    public void Dispose()
    {
        if (shared != null) shared.Dispose();
    }
}

static class BackgroundProgram
{
    internal const string MutexName = @"Local\CopyPasteFile.Hotkey",
        ExitName = @"Local\CopyPasteFile.Exit."; // Followed by the process number

    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run", RunName = "CopyPasteFile";

    internal static bool IsRunning
    {
        get
        {
            Mutex mutex;
            if (!Mutex.TryOpenExisting(MutexName, out mutex))
            {
                return false;
            }
            mutex.Dispose();
            return true;
        }
    }

    internal static bool StartsAtSignIn
    {
        get
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKey))
            {
                return key != null && key.GetValue(RunName) != null;
            }
        }
        set { SetStartup(Registry.CurrentUser, Program.ExePath, value); }
    }

    // Turning it off leaves the entry of another copy.
    internal static void SetStartup(RegistryKey root, string exe, bool on)
    {
        using (RegistryKey key = root.CreateSubKey(RunKey))
        {
            if (on)
            {
                key.SetValue(RunName, "\"" + exe + "\" /hotkey");
            }
            else if (IsEntryOf(key, exe))
            {
                key.DeleteValue(RunName, false);
            }
        }
    }

    static bool IsEntryOf(RegistryKey key, string exe)
    {
        return key != null && (key.GetValue(RunName) as string ?? "").StartsWith("\"" + exe + "\"", StringComparison.OrdinalIgnoreCase);
    }

    // Whether it is this copy of the program that is running.
    internal static bool RunsFrom(string exe)
    {
        bool found = false;
        foreach (Process process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe)))
        {
            using (process)
            {
                EventWaitHandle signal;
                if (!EventWaitHandle.TryOpenExisting(ExitName + process.Id, out signal))
                {
                    continue; // Another process of the program, such as the settings
                }
                signal.Dispose();
                try
                {
                    found |= process.MainModule.FileName.Equals(exe, StringComparison.OrdinalIgnoreCase);
                }
                catch (System.ComponentModel.Win32Exception) { } // It is just starting or ending.
                catch (InvalidOperationException) { }
            }
        }
        return found;
    }

    internal static void Start()
    {
        // A second one would only open the settings.
        if (!IsRunning)
        {
            Updater.Start(Program.ExePath, "/hotkey");
        }
    }

    // Asks it to exit. Returns false if it goes on, because it is busy with a paste.
    internal static bool Stop()
    {
        foreach (Process process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(Program.ExePath)))
        {
            using (process)
            {
                if (Signal(ExitName + process.Id))
                {
                    process.WaitForExit(3000);
                }
            }
        }
        return !IsRunning;
    }

    static bool Signal(string name)
    {
        EventWaitHandle signal;
        if (!EventWaitHandle.TryOpenExisting(name, out signal))
        {
            return false;
        }
        using (signal)
        {
            return signal.Set();
        }
    }
}
