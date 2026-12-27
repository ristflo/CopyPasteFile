// Part of the background mode: lets programs paste the contents of a file copied in another program,
// usually Explorer. The settings define for which files and programs.
//
// Explorer puts only the file on the clipboard, and many programs cannot paste that. When one of the
// programs chosen for pasting is active, the contents are added to the clipboard. The file stays on it
// as well, so it can still be pasted in Explorer.

using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

sealed class CopiedFile
{
    // Only the message thread accesses this queue. One worker reads a file
    // at a time. A newer event replaces any pending work.
    readonly SynchronizationContext ui = new WindowsFormsSynchronizationContext();
    bool reading;
    Action pending;
    int generation;
    readonly Action<string> report; // Gets the reason why a file could not be converted, or "" if one could.

    internal CopiedFile(Action<string> report)
    {
        this.report = report;
    }

    internal void Cancel()
    {
        generation++;
        pending = null;
    }

    internal void Update(IntPtr activeWindow, IntPtr ownWindow)
    {
        const uint Files = 15;
        if (!ClipboardFormat.IsAvailable(Files))
        {
            return;
        }
        RunningApp target = RunningApp.OfWindow(activeWindow);
        if (target == null)
        {
            return;
        }
        List<Rule> rules = ActiveRules.FromFile(target);
        if (rules.Count == 0)
        {
            return;
        }

        uint state = ClipboardSnapshot.GetClipboardSequenceNumber();
        RunningApp source = RunningApp.OfClipboard();
        var files = Clipboard.GetFileDropList();
        if (files.Count != 1)
        {
            return;
        }
        string path = files[0];
        rules.RemoveAll(delegate(Rule rule)
        {
            var conversion = (FileToClipboard)rule.Conversion;
            return !RunningApp.IsIn(rule.From, source) || !conversion.Accepts(path)
                || ClipboardFormat.IsAvailable(conversion.Format(target));
        });
        if (rules.Count == 0)
        {
            return;
        }

        if (state == 0 || state != ClipboardSnapshot.GetClipboardSequenceNumber()) return;
        int request = generation;
        pending = delegate
        {
            string problem;
            Dictionary<uint, byte[]> contents = ReadContents(path, rules, target, out problem);
            try
            {
                ui.Post(delegate
                {
                    try
                    {
                        if (request == generation)
                        {
                            report(contents.Count > 0 ? "" : problem);
                        }
                        if (request == generation && contents.Count > 0 && Program.GetForegroundWindow() == activeWindow)
                        {
                            Add(contents, state, ownWindow, activeWindow);
                        }
                    }
                    finally
                    {
                        reading = false;
                        StartNext();
                    }
                }, null);
            }
            catch (InvalidOperationException)
            {
                // The message loop was closed during the read.
            }
        };
        StartNext();
    }

    void StartNext()
    {
        if (reading || pending == null)
        {
            return;
        }
        Action work = pending;
        pending = null;
        reading = true;
        ThreadPool.QueueUserWorkItem(delegate { work(); });
    }

    // problem says why the file could not be used, if nothing at all could be read from it.
    internal static Dictionary<uint, byte[]> ReadContents(string path, List<Rule> rules, RunningApp target, out string problem)
    {
        var contents = new Dictionary<uint, byte[]>();
        problem = "";
        foreach (Rule rule in rules)
        {
            try
            {
                var conversion = (FileToClipboard)rule.Conversion;
                uint format = conversion.Format(target);
                if (format == 0)
                {
                    continue; // Not for this program
                }
                if (!contents.ContainsKey(format))
                {
                    foreach (KeyValuePair<uint, byte[]> item in conversion.ReadFormats(path, format))
                    {
                        if (item.Value != null && item.Value.Length > 0 && !contents.ContainsKey(item.Key))
                        {
                            contents.Add(item.Key, item.Value);
                        }
                    }
                }
            }
            catch (Exception)
            {
                // Keep other formats available if one decoder or file read failed.
            }
            if (contents.Count == 0 && problem == "")
            {
                problem = Path.GetFileName(path) + " could not be converted (" + rule.Conversion.Name + "). It may be empty, damaged or outside the limits."
                    + (rule.Conversion.Limits == "" ? "" : " Limits: " + rule.Conversion.Limits + ".");
            }
        }
        return contents;
    }

    // Does nothing if the clipboard has changed since it had the given state.
    static void Add(Dictionary<uint, byte[]> contents, uint state, IntPtr ownWindow, IntPtr activeWindow)
    {
        for (int attempt = 0; !OpenClipboard(ownWindow); attempt++)
        {
            if (attempt == 10)
            {
                return;
            }
            Thread.Sleep(30);
        }
        try
        {
            if (state != 0 && ClipboardSnapshot.GetClipboardSequenceNumber() == state && Program.GetForegroundWindow() == activeWindow)
            {
                foreach (KeyValuePair<uint, byte[]> item in contents)
                {
                    SetData(item.Key, item.Value); // Without EmptyClipboard, this adds to what is there.
                }
            }
        }
        finally
        {
            CloseClipboard();
        }
    }

    static void SetData(uint format, byte[] data)
    {
        const uint Moveable = 2;
        IntPtr memory = GlobalAlloc(Moveable, new UIntPtr((uint)data.Length));
        if (memory == IntPtr.Zero)
        {
            return;
        }
        try
        {
            IntPtr address = GlobalLock(memory);
            if (address == IntPtr.Zero)
            {
                return;
            }
            try
            {
                Marshal.Copy(data, 0, address, data.Length);
            }
            finally
            {
                GlobalUnlock(memory);
            }
            if (SetClipboardData(format, memory) != IntPtr.Zero)
            {
                memory = IntPtr.Zero; // Windows owns the allocation now.
            }
        }
        finally
        {
            if (memory != IntPtr.Zero)
            {
                GlobalFree(memory);
            }
        }
    }

    [DllImport("user32.dll")]
    static extern bool OpenClipboard(IntPtr window);

    [DllImport("user32.dll")]
    static extern bool CloseClipboard();

    [DllImport("user32.dll")]
    static extern IntPtr SetClipboardData(uint format, IntPtr memory);

    [DllImport("kernel32.dll")]
    static extern IntPtr GlobalAlloc(uint flags, UIntPtr size);

    [DllImport("kernel32.dll")]
    static extern IntPtr GlobalLock(IntPtr memory);

    [DllImport("kernel32.dll")]
    static extern bool GlobalUnlock(IntPtr memory);

    [DllImport("kernel32.dll")]
    static extern IntPtr GlobalFree(IntPtr memory);
}
