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
using Timer = System.Threading.Timer;

sealed class CopiedFile
{
    readonly SynchronizationContext ui = new WindowsFormsSynchronizationContext();
    readonly ReadQueue queue;
    int generation;
    readonly Action<string> report; // Gets the reason why a file could not be converted, or "" if one could.

    internal CopiedFile(Action<string> report)
    {
        this.report = report;
        queue = new ReadQueue(delegate(Action work)
        {
            try
            {
                ui.Post(delegate { work(); }, null);
            }
            catch (InvalidOperationException)
            {
                // The message loop was closed during the read.
            }
        });
    }

    internal void Cancel()
    {
        generation++;
        queue.Cancel();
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
        string problem = "";
        Dictionary<uint, byte[]> contents = null;
        queue.Add(delegate { contents = ReadContents(path, rules, target, out problem); }, delegate
        {
            if (request != generation) return;
            if (contents.Count == 0)
            {
                report(problem);
            }
            else if (Program.GetForegroundWindow() == activeWindow)
            {
                int added = Add(contents, state, ownWindow, activeWindow);
                if (added >= 0) report(ProblemAfter(added, contents.Count, Path.GetFileName(path)));
            }
        });
    }

    internal static string ProblemAfter(int added, int wanted, string file)
    {
        return added == wanted ? ""
            : added == 0 ? file + " could not be added to the clipboard, because it was in use. Copy the file again."
            : "Only a part of the formats of " + file + " could be added to the clipboard.";
    }

    // problem says why the file could not be used, if nothing at all could be read from it.
    internal static Dictionary<uint, byte[]> ReadContents(string path, List<Rule> rules, RunningApp target, out string problem)
    {
        Dictionary<uint, byte[]> contents = null;
        string reason = "";
        FileToClipboard.ReadingOnce(delegate { contents = ReadEach(path, rules, target, out reason); });
        problem = reason;
        return contents;
    }

    static Dictionary<uint, byte[]> ReadEach(string path, List<Rule> rules, RunningApp target, out string problem)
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

    // Returns how many formats were added, or -1 if nothing had to be done, because the clipboard has changed since it had
    // the given state or another window is active.
    static int Add(Dictionary<uint, byte[]> contents, uint state, IntPtr ownWindow, IntPtr activeWindow)
    {
        for (int attempt = 0; !OpenClipboard(ownWindow); attempt++)
        {
            if (attempt == 10)
            {
                return 0;
            }
            Thread.Sleep(30);
        }
        try
        {
            if (state == 0 || ClipboardSnapshot.GetClipboardSequenceNumber() != state || Program.GetForegroundWindow() != activeWindow)
            {
                return -1;
            }
            int added = 0;
            foreach (KeyValuePair<uint, byte[]> item in contents)
            {
                if (SetData(item.Key, item.Value)) added++; // Without EmptyClipboard, this adds to what is there.
            }
            return added;
        }
        finally
        {
            CloseClipboard();
        }
    }

    static bool SetData(uint format, byte[] data)
    {
        const uint Moveable = 2;
        IntPtr memory = GlobalAlloc(Moveable, new UIntPtr((uint)data.Length));
        if (memory == IntPtr.Zero)
        {
            return false;
        }
        try
        {
            IntPtr address = GlobalLock(memory);
            if (address == IntPtr.Zero)
            {
                return false;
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
            return memory == IntPtr.Zero;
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

// Reads one file at a time in the background. A newer request replaces the one that waits. A read that is no longer
// wanted cannot be stopped, for example if a network drive does not answer, so after a while it no longer holds up the
// next one. There are never more than two at the same time. All methods are called on the message thread.
sealed class ReadQueue
{
    sealed class Request
    {
        internal Action Read, Done;
        internal DateTime Started;
    }

    readonly Action<Action> post; // Runs something on the message thread
    readonly TimeSpan patience;
    readonly List<Request> running = new List<Request>();
    Request waiting;
    Timer retry; // Kept in a field so that it is not garbage collected.

    internal ReadQueue(Action<Action> post) : this(post, TimeSpan.FromSeconds(3)) { }

    internal ReadQueue(Action<Action> post, TimeSpan patience)
    {
        this.post = post;
        this.patience = patience;
    }

    internal void Cancel()
    {
        waiting = null;
    }

    // done is called on the message thread after the read.
    internal void Add(Action read, Action done)
    {
        waiting = new Request { Read = read, Done = done };
        Next();
    }

    void Next()
    {
        if (waiting == null || running.Count == 2)
        {
            return;
        }
        if (running.Count == 1)
        {
            TimeSpan left = running[0].Started + patience - DateTime.UtcNow;
            if (left > TimeSpan.Zero)
            {
                if (retry != null) retry.Dispose();
                retry = new Timer(delegate { post(Next); }, null, (int)left.TotalMilliseconds + 20, Timeout.Infinite);
                return;
            }
        }
        Request request = waiting;
        waiting = null;
        request.Started = DateTime.UtcNow;
        running.Add(request);
        ThreadPool.QueueUserWorkItem(delegate
        {
            try
            {
                request.Read();
            }
            finally
            {
                post(delegate
                {
                    running.Remove(request);
                    try
                    {
                        request.Done();
                    }
                    finally
                    {
                        Next();
                    }
                });
            }
        });
    }
}
