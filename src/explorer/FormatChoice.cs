// Lets the user choose the format of a file that has just been pasted, if the clipboard offers several.
//
// The file is saved in the first format, and Explorer is renaming it. Meanwhile, a small popup below the
// name shows the formats as buttons. Typing one of the extensions does the same as clicking its button.
// The other formats are read from the clipboard only when they are chosen.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

class FormatChoice : Form
{
    const int EnterId = 1;

    // How long to wait for the rename box, and for an answer when Explorer asks whether to change the extension.
    static readonly TimeSpan OpeningTime = TimeSpan.FromSeconds(5), QuestionTime = TimeSpan.FromSeconds(30);

    static FormatChoice current;

    internal static bool IsOpen { get { return current != null; } }

    readonly List<ClipboardToFile> formats;
    readonly List<FormatButton> buttons = new List<FormatButton>();
    readonly ClipboardSnapshot clipboard;
    readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 100 };
    readonly ToolTip hints = new ToolTip { InitialDelay = 400, ShowAlways = true };
    readonly PopupColors colors = PopupColors.Current();
    readonly Stopwatch waiting = Stopwatch.StartNew();
    FileSystemWatcher watcher;
    object view;

    string file;
    ClipboardToFile used;
    PastedFile pasted;
    Font buttonFont;

    IntPtr box; // The rename box, or zero if it is not open.
    uint explorer; // The process of the rename box, or zero before it was open for the first time.
    bool expecting = true; // The next rename box is the one of this file.
    bool enterTaken, busy, roundedByWindows;
    RenamedEventArgs renamed; // What Explorer did during other work, which is handled after it.
    float scale;

    // Returns at once. view is as in Program.PasteInto.
    internal static void Offer(PastedFile saved, ClipboardToFile used, List<ClipboardToFile> formats, object view, ClipboardSnapshot clipboard)
    {
        if (current != null)
        {
            current.Finish();
        }
        if (formats.Count > 1 && saved.CanTrack && File.Exists(saved.FilePath))
        {
            try
            {
                current = new FormatChoice(saved, used, formats, view, clipboard);
            }
            catch (Exception e)
            {
                Program.Fail("The file was saved, but the format chooser could not open.\n\n" + e.Message);
            }
        }
    }

    // For the process started by the menu entry, which would otherwise end too early.
    internal static void WaitUntilClosed()
    {
        if (current != null)
        {
            current.Disposed += delegate { Application.ExitThread(); };
            Application.Run();
        }
    }

    FormatChoice(PastedFile saved, ClipboardToFile used, List<ClipboardToFile> formats, object view, ClipboardSnapshot clipboard)
    {
        this.formats = formats;
        this.view = view;
        this.clipboard = clipboard;
        SetFile(saved, used);

        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        BackColor = colors.Background;
        Text = Program.Name;
        AccessibleName = "File format";
        foreach (ClipboardToFile format in formats)
        {
            ClipboardToFile chosen = format;
            var button = new FormatButton(colors) { Text = format.Extension, AccessibleName = format.Extension };
            button.Click += delegate { Guarded(delegate { Choose(chosen, true); }); };
            buttons.Add(button);
            Controls.Add(button);
        }

        CreateHandle();
        int round = 3; // DWMWCP_ROUNDSMALL
        int border = ColorTranslator.ToWin32(colors.Border);
        roundedByWindows = DwmSetWindowAttribute(Handle, 33 /* DWMWA_WINDOW_CORNER_PREFERENCE */, ref round, 4) == 0
            && DwmSetWindowAttribute(Handle, 34 /* DWMWA_BORDER_COLOR */, ref border, 4) == 0;
        Watch();
        timer.Tick += delegate { Guarded(Follow); };
        timer.Start();
    }

    void Finish()
    {
        if (current == this)
        {
            current = null;
        }
        timer.Dispose();
        hints.Dispose();
        if (watcher != null)
        {
            watcher.Dispose();
        }
        TakeEnter(false);
        view = null;
        Dispose();
        if (buttonFont != null) buttonFont.Dispose();
    }

    // Messages and the work itself let other events through, which must not interfere.
    void Guarded(Action action)
    {
        if (busy || IsDisposed)
        {
            return;
        }
        busy = true;
        try
        {
            action();
        }
        catch (Exception e)
        {
            Program.Fail("The file format could not be changed.\n\n" + e.Message);
            Finish();
        }
        finally
        {
            busy = false;
        }
        if (renamed != null && !IsDisposed)
        {
            RenamedEventArgs e = renamed;
            renamed = null;
            FileRenamed(e);
        }
    }

    void SetFile(PastedFile saved, ClipboardToFile format)
    {
        pasted = saved;
        file = saved.FilePath;
        used = format;
    }

    // --- The popup --------------------------------------------------------------------------------

    protected override bool ShowWithoutActivation
    {
        get { return true; }
    }

    // Taking the focus away from the rename box would end the renaming.
    protected override CreateParams CreateParams
    {
        get
        {
            const int TopMost = 0x8, ToolWindow = 0x80, NoActivate = 0x8000000, DropShadow = 0x20000;
            CreateParams p = base.CreateParams;
            p.ExStyle |= TopMost | ToolWindow | NoActivate;
            p.ClassStyle |= DropShadow;
            return p;
        }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x21 /* WM_MOUSEACTIVATE */)
        {
            m.Result = new IntPtr(3 /* MA_NOACTIVATE */);
            return;
        }
        if (m.Msg == 0x312 /* WM_HOTKEY */)
        {
            Guarded(Confirm);
            return;
        }
        base.WndProc(ref m);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (!roundedByWindows)
        {
            ControlPaint.DrawBorder(e.Graphics, ClientRectangle, colors.Border, ButtonBorderStyle.Solid);
        }
    }

    // Keeps the popup at the rename box and notices when the renaming ends.
    void Follow()
    {
        IntPtr open = PasteHotkey.RenameBox();
        if (open != IntPtr.Zero && (open == box || expecting))
        {
            if (open != box)
            {
                string initial = TypedName(open);
                bool sameName = string.Equals(initial, Path.GetFileName(file), StringComparison.OrdinalIgnoreCase)
                    || string.Equals(initial, Path.GetFileNameWithoutExtension(file), StringComparison.OrdinalIgnoreCase);
                // Another folder can have a file of the same name, and the user may have started typing before the first look.
                if (!(IsRenaming(open) ?? sameName))
                {
                    if (waiting.Elapsed > OpeningTime) Finish();
                    return;
                }
                box = open;
                expecting = false;
                GetWindowThreadProcessId(box, out explorer);
            }
            ClipboardToFile typed = TypedFormat();
            Mark(typed ?? used);
            TakeEnter(typed != null && typed != used);
            PlaceAt(box);
            return;
        }

        TakeEnter(false);
        if (box != IntPtr.Zero)
        {
            box = IntPtr.Zero;
            Visible = false;
            waiting.Restart();
        }
        // The question about the extension is a window of Explorer, too.
        uint active;
        GetWindowThreadProcessId(Program.GetForegroundWindow(), out active);
        if (waiting.Elapsed > (explorer == 0 || expecting ? OpeningTime : QuestionTime) || (explorer != 0 && active != explorer))
        {
            Finish();
        }
    }

    // Whether the Explorer window of the box has the file as its focused item, which is the one being renamed.
    // Null if Explorer does not tell.
    bool? IsRenaming(IntPtr box)
    {
        bool unknown = false, found = false;
        try
        {
            IntPtr root = GetAncestor(box, 2 /* GA_ROOT */);
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application"));
            dynamic windows = shell.Windows();
            var views = new List<object>();
            for (int i = 0; i < windows.Count; i++)
            {
                try
                {
                    dynamic window = windows.Item(i);
                    if (window != null && new IntPtr((long)window.HWND) == root) views.Add(window.Document);
                }
                catch (Exception)
                {
                    // Not a folder window, or it was closed in the meantime.
                }
            }
            if (views.Count == 0)
            {
                dynamic desktop = Program.FindDesktop(windows);
                if (desktop != null) views.Add(desktop.Document);
            }
            found = views.Count > 0;
            foreach (dynamic view in views)
            {
                try
                {
                    dynamic item = view.FocusedItem;
                    string path = item == null ? null : (string)item.Path;
                    if (path != null && IsThisFile(path)) return true;
                    unknown |= path == null;
                }
                catch (Exception)
                {
                    unknown = true; // A tab that shows no folder.
                }
            }
        }
        catch (Exception)
        {
            return null; // Explorer did not respond.
        }
        return unknown || !found ? (bool?)null : false;
    }

    // The same file can have several paths, for example on a mapped drive.
    bool IsThisFile(string path)
    {
        try
        {
            return string.Equals(path, file, StringComparison.OrdinalIgnoreCase)
                || (string.Equals(Path.GetFileName(path), Path.GetFileName(file), StringComparison.OrdinalIgnoreCase) && pasted.Matches(path));
        }
        catch (Exception)
        {
            return false; // It cannot be read, unlike this file.
        }
    }

    void Mark(ClipboardToFile format)
    {
        for (int i = 0; i < formats.Count; i++)
        {
            bool marked = formats[i] == format;
            if (buttons[i].Marked != marked)
            {
                buttons[i].Marked = marked;
                buttons[i].Invalidate();
            }
            string hint = formats[i] == used ? "Saved as " + used.Extension : "Save as " + formats[i].Extension + " instead";
            if (hints.GetToolTip(buttons[i]) != hint)
            {
                hints.SetToolTip(buttons[i], hint);
                buttons[i].AccessibleDescription = hint;
            }
        }
    }

    // Below the box, or above it if there is no room.
    void PlaceAt(IntPtr window)
    {
        NativeRectangle r;
        if (!GetWindowRect(window, out r))
        {
            return;
        }
        Arrange(GetDpiForWindow(window) / 96f);
        Rectangle screen = Screen.FromHandle(window).WorkingArea;
        int gap = (int)(4 * scale);
        int top = r.Bottom + gap + Height <= screen.Bottom ? r.Bottom + gap : r.Top - gap - Height;
        var place = new Point(Math.Max(screen.Left, Math.Min(r.Left, screen.Right - Width)), top);
        if (Location != place)
        {
            Location = place;
        }
        if (!Visible)
        {
            Visible = true;
        }
    }

    internal void Arrange(float newScale)
    {
        if (newScale == scale || newScale <= 0)
        {
            return;
        }
        scale = newScale;
        int gap = (int)Math.Round(4 * scale), height = (int)Math.Round(24 * scale), x = gap;
        var font = new Font("Segoe UI", 12 * scale, GraphicsUnit.Pixel);
        foreach (FormatButton button in buttons)
        {
            button.Font = font;
            button.CornerRadius = 4 * scale;
            int width = TextRenderer.MeasureText(button.Text, font, Size.Empty, TextFormatFlags.NoPadding).Width + 4 * gap;
            button.SetBounds(x, gap, width, height);
            x += width + gap;
        }
        if (buttonFont != null) buttonFont.Dispose();
        buttonFont = font;
        ClientSize = new Size(x, height + 2 * gap);
    }

    // --- Typing an extension ----------------------------------------------------------------------

    static string TypedName(IntPtr box)
    {
        var text = new StringBuilder(1024);
        IntPtr length;
        const uint GetText = 0xD, AbortIfHung = 2;
        SendMessageTimeout(box, GetText, new IntPtr(text.Capacity), text, AbortIfHung, 500, out length);
        return text.ToString().Trim();
    }

    // Returns null if the name does not end with one of the extensions.
    ClipboardToFile FormatOf(string name)
    {
        return formats.Find(delegate(ClipboardToFile format)
        {
            return ExtensionIn(name, format) != "";
        });
    }

    // Returns an empty string if the name does not end with an extension of the format.
    static string ExtensionIn(string name, ClipboardToFile format)
    {
        return name.EndsWith(format.Extension, StringComparison.OrdinalIgnoreCase) ? format.Extension
            : format.OtherExtension != null && name.EndsWith(format.OtherExtension, StringComparison.OrdinalIgnoreCase)
            ? format.OtherExtension : "";
    }

    ClipboardToFile TypedFormat()
    {
        return FormatOf(TypedName(box));
    }

    // While another extension is typed, Enter comes here. Otherwise Explorer would first ask whether to
    // change the extension, and then only rename the file.
    void TakeEnter(bool take)
    {
        const uint NoRepeat = 0x4000;
        if (take && !enterTaken)
        {
            enterTaken = RegisterHotKey(Handle, EnterId, NoRepeat, (uint)Keys.Enter);
        }
        else if (!take && enterTaken)
        {
            UnregisterHotKey(Handle, EnterId);
            enterTaken = false;
        }
    }

    void Confirm()
    {
        if (box == IntPtr.Zero || PasteHotkey.RenameBox() != box)
        {
            return;
        }
        ClipboardToFile typed = TypedFormat();
        if (typed != null && typed != used)
        {
            Choose(typed, false);
        }
        else
        {
            PostKey(Keys.Enter); // The name was changed just before.
        }
    }

    // If Explorer renamed the file itself, for example after a click elsewhere, only the contents are missing.
    void Watch()
    {
        try
        {
            watcher = new FileSystemWatcher(Path.GetDirectoryName(file)) { NotifyFilter = NotifyFilters.FileName, SynchronizingObject = this };
            watcher.Renamed += delegate(object sender, RenamedEventArgs e) { FileRenamed(e); };
            watcher.EnableRaisingEvents = true;
        }
        catch (Exception)
        {
            // Some network folders do not support this. The buttons and Enter still work.
        }
    }

    void FileRenamed(RenamedEventArgs e)
    {
        if (!string.Equals(e.OldFullPath, file, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }
        if (busy)
        {
            renamed = e;
            return;
        }
        Guarded(delegate { Renamed(e.FullPath); });
    }

    void Renamed(string path)
    {
        TakeEnter(false); // Reading can take a while, and the key is meant for other windows, too.
        file = path;
        string name = Path.GetFileName(path);
        // If Explorer hides extensions, a typed one ends up before the real one.
        bool hidden = ExtensionsAreHidden() && name.EndsWith(used.Extension, StringComparison.OrdinalIgnoreCase);
        if (hidden)
        {
            name = name.Substring(0, name.Length - used.Extension.Length);
        }
        ClipboardToFile typed = FormatOf(name);
        if (typed != null && typed != used && pasted.Matches(path))
        {
            byte[] data = Read(typed);
            if (data != null)
            {
                Replace(typed, WithoutExtension(name), data);
            }
            else if (!hidden)
            {
                string back = Path.Combine(Path.GetDirectoryName(path), WithoutExtension(name) + used.Extension);
                if (!File.Exists(back) && pasted.Matches(path))
                {
                    File.Move(path, back);
                }
            }
        }
        Finish();
    }

    static bool ExtensionsAreHidden()
    {
        object value = Registry.GetValue(
            @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "HideFileExt", 1);
        return !(value is int) || (int)value != 0;
    }

    // --- Changing the format ----------------------------------------------------------------------

    // Keeps the name typed so far. If wanted, renaming then goes on with the new file.
    void Choose(ClipboardToFile format, bool goOnRenaming)
    {
        if (box == IntPtr.Zero || PasteHotkey.RenameBox() != box)
        {
            return;
        }
        TakeEnter(false); // Reading can take a while, and the key is meant for other windows, too. See Follow
        string typedName = TypedName(box);
        ClipboardToFile typed = FormatOf(typedName);
        if (format == used && (typed == used || typed == null))
        {
            return;
        }
        string name = WithoutExtension(typedName);
        if (format == used && !pasted.Matches(file))
        {
            Finish();
            return;
        }
        byte[] data = format == used ? File.ReadAllBytes(file) : ReadQuietly(format);
        if (data == null && goOnRenaming)
        {
            Explain(format);
            return;
        }
        if (PasteHotkey.RenameBox() != box || TypedName(box) != typedName)
        {
            return;
        }

        PostKey(Keys.Escape);
        for (int attempt = 0; PasteHotkey.RenameBox() == box; attempt++)
        {
            if (attempt == 50)
            {
                return; // Explorer does not react, so leave everything as it is.
            }
            Thread.Sleep(20);
        }
        Visible = false;
        box = IntPtr.Zero;
        if (data == null)
        {
            Explain(format);
            Finish();
            return;
        }

        Replace(format, name, data);
        Program.SelectInExplorer(file, view, goOnRenaming);
        if (goOnRenaming)
        {
            expecting = true;
            waiting.Restart();
        }
        else
        {
            Finish();
        }
    }

    // Deletes the old file only after the new one is complete, and only if nobody has changed it.
    void Replace(ClipboardToFile format, string name, byte[] data)
    {
        if (name.Trim('.', ' ') == "" || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            name = WithoutExtension(Path.GetFileName(file));
        }
        SetFile(pasted.Convert(file, name, format.Extension, data), format);
        if (pasted.Leftover != null)
        {
            Program.Fail("The file was saved as " + Path.GetFileName(file) + ", but the previous one could not be deleted. It is still there:\n\n" + pasted.Leftover);
        }
    }

    string WithoutExtension(string name)
    {
        ClipboardToFile format = FormatOf(name);
        return format == null ? name : name.Substring(0, name.Length - ExtensionIn(name, format).Length);
    }

    byte[] Read(ClipboardToFile format)
    {
        byte[] data = ReadQuietly(format);
        if (data == null)
        {
            Explain(format);
        }
        return data;
    }

    byte[] ReadQuietly(ClipboardToFile format)
    {
        try
        {
            return clipboard.Read(format.Read, delegate { return pasted.MatchesData(used.Read()); });
        }
        catch (Exception)
        {
            return null; // The clipboard is in use, or the program that filled it does not respond.
        }
    }

    void Explain(ClipboardToFile format)
    {
        Program.Fail((clipboard.IsCurrent
            ? "The program in which this was copied did not supply usable " + format.Extension + " data."
            : "The clipboard has changed since the file was pasted.")
            + "\n\nThe file stays a " + used.Extension + " file.");
    }

    void PostKey(Keys key)
    {
        PostMessage(box, 0x100 /* WM_KEYDOWN */, new IntPtr((int)key), new IntPtr(1));
        PostMessage(box, 0x101 /* WM_KEYUP */, new IntPtr((int)key), new IntPtr(unchecked((int)0xC0000001)));
    }

    [StructLayout(LayoutKind.Sequential)]
    struct NativeRectangle
    {
        public int Left, Top, Right, Bottom;
    }

    [DllImport("user32.dll")]
    static extern bool GetWindowRect(IntPtr window, out NativeRectangle rectangle);

    [DllImport("user32.dll")]
    static extern int GetDpiForWindow(IntPtr window);

    [DllImport("user32.dll")]
    static extern IntPtr GetAncestor(IntPtr window, uint flags);

    [DllImport("user32.dll")]
    static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr SendMessageTimeout(IntPtr window, uint message, IntPtr size, StringBuilder text,
        uint flags, uint milliseconds, out IntPtr result);

    [DllImport("user32.dll")]
    static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);

    [DllImport("user32.dll")]
    static extern bool UnregisterHotKey(IntPtr window, int id);

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
}
