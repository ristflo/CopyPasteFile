// The background mode: Ctrl+V in Explorer or on the desktop saves what is on the
// clipboard as a file, if there is a conversion for it; see Conversion.cs.
//
// Ctrl+V is registered as a hotkey only while an Explorer window or the desktop is active and the
// clipboard holds something that Explorer cannot paste itself. If that is or includes text, the list of files must
// also have the keyboard focus, because the text may be meant for a rename box, the address bar or the search box.
// At all other times this program does not see the key. It is woken by window switches and clipboard changes, by
// focus changes in Explorer while there is text on the clipboard, and once an hour to see whether the
// daily check for updates is due. It does not poll, except for a short time after pasting something that can be saved in several formats; see FormatChoice.cs.
// For other programs, it makes the contents of a copied file available; see CopiedFile.cs.
// Its icon in the notification area opens the settings and offers to pause it or to exit.

using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Media;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

class PasteHotkey : NativeWindow
{
    const int HotkeyId = 1;

    readonly WinEventProc onForeground, onFocus; // Kept in fields so that they are not garbage collected.
    readonly NotifyIcon icon;
    readonly CopiedFile copiedFile;
    readonly BackgroundStatus status;
    readonly IntPtr foregroundHook;
    IntPtr focusHook;
    uint focusProcess; // Whose focus changes are followed, or zero
    readonly MenuItem pause;
    readonly System.Windows.Forms.Timer updates; // For the daily check
    readonly System.Windows.Forms.Timer keyReleased; // Takes over Ctrl+V once V is no longer held down
    bool registered;
    bool taken; // Another program has reserved Ctrl+V.
    bool busy;

    internal static int Run()
    {
        bool first;
        using (new Mutex(true, BackgroundProgram.MutexName, out first))
        {
            if (first)
            {
                PasteHotkey hotkey;
                try
                {
                    hotkey = new PasteHotkey();
                }
                catch (Exception e)
                {
                    return Program.Fail("Background mode could not start.\n\n" + e.Message);
                }
                try
                {
                    hotkey.RunUntilExit();
                }
                finally
                {
                    hotkey.ShutDown();
                }
            }
            else
            {
                OpenSettings();
            }
        }
        return 0;
    }

    // Only this background instance can acknowledge an installer request.
    // A settings window or context-menu paste must never be stopped by it.
    void RunUntilExit()
    {
        using (var exitRequest = new EventWaitHandle(false, EventResetMode.AutoReset,
            BackgroundProgram.ExitName + Process.GetCurrentProcess().Id))
        using (var ui = new WindowsFormsSynchronizationContext())
        {
            RegisteredWaitHandle listener = ThreadPool.RegisterWaitForSingleObject(exitRequest, delegate
            {
                ui.Post(delegate { if (!busy && !FormatChoice.IsOpen) Exit(); }, null);
            }, null, Timeout.Infinite, false);
            try
            {
                Application.Run();
            }
            finally
            {
                listener.Unregister(null);
            }
        }
    }

    PasteHotkey()
    {
        CreateHandle(new CreateParams { Parent = new IntPtr(-3) /* HWND_MESSAGE */ });

        onForeground = delegate(IntPtr hook, uint e, IntPtr window, int o, int c, uint t, uint time)
        {
            Update(Program.GetForegroundWindow());
        };
        onFocus = delegate(IntPtr hook, uint e, IntPtr window, int o, int c, uint t, uint time) { FocusChanged(); };
        const uint Foreground = 3; // EVENT_SYSTEM_FOREGROUND
        foregroundHook = SetWinEventHook(Foreground, Foreground, IntPtr.Zero, onForeground, 0, 0, 0);
        if (foregroundHook == IntPtr.Zero || !AddClipboardFormatListener(Handle))
        {
            if (foregroundHook != IntPtr.Zero) UnhookWinEvent(foregroundHook);
            DestroyHandle();
            throw new InvalidOperationException("Windows could not register the clipboard or foreground listener.");
        }

        status = new BackgroundStatus();
        copiedFile = new CopiedFile(ShowProblem);
        pause = new MenuItem("Pause", delegate { TogglePause(); });
        var settings = new MenuItem("Settings", delegate { OpenSettings(); });
        var exit = new MenuItem("Exit", delegate { Exit(); });
        icon = new NotifyIcon
        {
            Icon = LoadIcon(false), Text = Program.NameAndVersion,
            ContextMenu = new ContextMenu(new[] { pause, new MenuItem("-"), settings, exit })
        };
        icon.MouseClick += delegate(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                OpenSettings();
            }
        };
        keyReleased = new System.Windows.Forms.Timer { Interval = 50 };
        keyReleased.Tick += delegate
        {
            if (GetAsyncKeyState(Keys.V) >= 0)
            {
                keyReleased.Stop();
                Update(Program.GetForegroundWindow());
            }
        };
        updates = new System.Windows.Forms.Timer { Interval = (int)Updater.FirstCheck.TotalMilliseconds };
        updates.Tick += delegate
        {
            updates.Interval = (int)Updater.RetryInterval.TotalMilliseconds;
            try
            {
                Updater.StartCheckIfDue();
            }
            catch (Exception)
            {
                // Tried again in an hour.
            }
        };
        updates.Start();
        SystemEvents.UserPreferenceChanged += PreferencesChanged; // The taskbar may have changed its color.
        icon.Visible = true;

        Update(Program.GetForegroundWindow());
    }

    // Lasts until the program ends; at the next sign-in, it is active again.
    void TogglePause()
    {
        pause.Checked = !pause.Checked;
        status.Paused = pause.Checked;
        status.Publish();
        UpdateIcon();
        Update(Program.GetForegroundWindow());
    }

    // Told quietly, because it is not known whether the file was meant to be pasted. Empty after a file worked.
    void ShowProblem(string problem)
    {
        status.Problem = problem == "" ? "" : DateTime.Now.ToString("t") + "  " + problem;
        status.Publish();
        icon.Text = Program.NameAndVersion + (problem == "" ? "" : "\nProblem, see Settings > App"); // Up to 63 characters
    }

    // In a separate process, so that this one stays small.
    static void OpenSettings()
    {
        Updater.Start(Program.ExePath, "/settings");
    }

    // Follows changes made in the settings window, which always end with a window switch.
    void ReloadSettings()
    {
        try
        {
            if (ActiveRules.AreOutdated())
            {
                ActiveRules.Load();
            }
        }
        catch (Exception)
        {
            // The settings window tells what is wrong. Until then, the old rules apply.
        }
    }

    void Exit()
    {
        Application.ExitThread();
    }

    void PreferencesChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        UpdateIcon();
    }

    void ShutDown()
    {
        updates.Dispose();
        keyReleased.Dispose();
        copiedFile.Cancel();
        status.Dispose();
        SystemEvents.UserPreferenceChanged -= PreferencesChanged;
        UnhookWinEvent(foregroundHook);
        FollowFocus(0);
        RemoveClipboardFormatListener(Handle);
        Release();
        Icon image = icon.Icon;
        icon.Dispose();
        image.Dispose();
        DestroyHandle();
    }

    // Black lines for a light taskbar, white ones for a dark taskbar, and gray arrows while paused;
    // see icons\make-icons.ps1.
    static Icon LoadIcon(bool paused)
    {
        object light = Registry.GetValue(
            @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "SystemUsesLightTheme", 0);
        string name = "tray" + (light is int && (int)light != 0 ? "" : "-dark") + (paused ? "-paused" : "") + ".ico";
        using (Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
        {
            return new Icon(stream, SystemInformation.SmallIconSize);
        }
    }

    void UpdateIcon()
    {
        Icon old = icon.Icon;
        icon.Icon = LoadIcon(pause.Checked);
        old.Dispose();
    }

    protected override void WndProc(ref Message m)
    {
        switch (m.Msg)
        {
            case 0x031D: // WM_CLIPBOARDUPDATE
                Update(Program.GetForegroundWindow());
                break;
            case 0x0312: // WM_HOTKEY
                Paste();
                break;
        }
        base.WndProc(ref m);
    }

    void Update(IntPtr activeWindow)
    {
        ReloadSettings();
        UpdateHotkey(activeWindow);
        copiedFile.Cancel();
        if (!pause.Checked)
        {
            try
            {
                copiedFile.Update(activeWindow, Handle);
            }
            catch (Exception)
            {
                // The clipboard may be busy or contain an invalid file name.
            }
        }
    }

    void UpdateHotkey(IntPtr activeWindow)
    {
        bool possible = !pause.Checked && IsExplorer(activeWindow) && !HasFiles(), text = possible && HasText();
        uint process = 0;
        if (text) GetWindowThreadProcessId(activeWindow, out process);
        FollowFocus(process); // Before looking at the focus, so that no change is missed.
        // Whether a text can be saved is only known after reading it, which can take long. So that waits for the key.
        bool wanted = possible && !busy
            && (text ? FocusedViewWindow() != IntPtr.Zero && ActiveRules.MaySaveFile() : ActiveRules.ToFile().Count > 0);
        if (wanted && !registered && GetAsyncKeyState(Keys.V) < 0)
        {
            keyReleased.Start(); // Otherwise the key that is still held down could paste again.
        }
        else if (wanted && !registered)
        {
            const uint Control = 0x2, NoRepeat = 0x4000;
            registered = RegisterHotKey(Handle, HotkeyId, Control | NoRepeat, (uint)Keys.V);
            if (registered == taken) // Has changed
            {
                taken = !registered;
                ShowProblem(taken ? "Ctrl+V does not work in Explorer, because another program has reserved it. Paste as file in the menu of folders works without Ctrl+V." : "");
            }
        }
        else if (!wanted)
        {
            Release();
        }
    }

    void FollowFocus(uint process)
    {
        if (process == focusProcess)
        {
            return;
        }
        if (focusHook != IntPtr.Zero) UnhookWinEvent(focusHook);
        const uint Focus = 0x8005; // EVENT_OBJECT_FOCUS
        focusHook = process == 0 ? IntPtr.Zero : SetWinEventHook(Focus, Focus, IntPtr.Zero, onFocus, process, 0, 0);
        focusProcess = focusHook == IntPtr.Zero ? 0 : process;
    }

    // Also called for each file that is selected with the keyboard, so it does nothing if nothing has to change.
    void FocusChanged()
    {
        if (registered != (FocusedViewWindow() != IntPtr.Zero))
        {
            UpdateHotkey(Program.GetForegroundWindow());
        }
    }

    void Release()
    {
        if (registered) UnregisterHotKey(Handle, HotkeyId);
        registered = false;
    }

    void Paste()
    {
        if (busy || !registered || pause.Checked || HasFiles())
        {
            return; // Ignore reentrant or stale hotkey messages.
        }
        if (HasText() && FocusedViewWindow() == IntPtr.Zero)
        {
            // The focus has just moved, for example to a rename box, which gets the key instead.
            Release();
            PressAgain();
            return;
        }
        if (ActiveRules.ToFile().Count == 0)
        {
            return;
        }
        busy = true;
        Release(); // Saving can take a while, and Ctrl+V has to work in other programs meanwhile.
        try
        {
            PasteIntoFocusedView();
        }
        catch (Exception)
        {
            SystemSounds.Beep.Play(); // Explorer did not respond as expected.
        }
        finally
        {
            busy = false;
            Update(Program.GetForegroundWindow());
        }
        // Release the references to Explorer's objects now; the next collection may be days away.
        GC.Collect();
        GC.WaitForPendingFinalizers();
    }

    static void PasteIntoFocusedView()
    {
        IntPtr viewWindow = FocusedViewWindow();
        if (viewWindow == IntPtr.Zero)
        {
            return; // For example in a rename box or the address bar, where neither can be pasted.
        }
        dynamic view = FindView(viewWindow);
        string folder = view == null ? null : (string)view.Folder.Self.Path;
        if (folder == null || !Directory.Exists(folder))
        {
            SystemSounds.Beep.Play(); // Not a real folder, for example "This PC".
            return;
        }
        Program.PasteInto(folder, view);
    }

    static bool IsExplorer(IntPtr window)
    {
        string name = ClassName(window);
        return name == "CabinetWClass" || name == "Progman" || name == "WorkerW";
    }

    // These only look at the available formats, not at the data. Explorer pastes files itself.
    static bool HasFiles()
    {
        const uint Files = 15;
        return Has(Files) || Has("Shell IDList Array") || Has("FileGroupDescriptorW") || Has("FileGroupDescriptor");
    }

    static bool HasText()
    {
        const uint Text = 1, UnicodeText = 13;
        return Has(Text) || Has(UnicodeText);
    }

    // Only while Ctrl is still held down; otherwise it would type a letter.
    static void PressAgain()
    {
        const uint Up = 2;
        if (GetAsyncKeyState(Keys.ControlKey) < 0)
        {
            keybd_event((byte)Keys.V, 0, 0, UIntPtr.Zero);
            keybd_event((byte)Keys.V, 0, Up, UIntPtr.Zero);
        }
    }

    static bool Has(uint format)
    {
        return ClipboardFormat.IsAvailable(format);
    }

    static bool Has(string format)
    {
        return ClipboardFormat.IsAvailable(format);
    }

    // The view of the file list that has the keyboard focus, or null.
    internal static dynamic FocusedView()
    {
        IntPtr window = FocusedViewWindow();
        return window == IntPtr.Zero ? null : FindView(window);
    }

    // The window of the file list that has the keyboard focus, or zero if something else has it.
    static IntPtr FocusedViewWindow()
    {
        IntPtr focus = FocusInExplorer();
        return ClassName(focus) == "Edit" ? IntPtr.Zero : ViewWindowAround(focus);
    }

    // The box in which a file name is being edited, or zero.
    internal static IntPtr RenameBox()
    {
        IntPtr focus = FocusInExplorer();
        return ClassName(focus) == "Edit" && ViewWindowAround(focus) != IntPtr.Zero ? focus : IntPtr.Zero;
    }

    static IntPtr FocusInExplorer()
    {
        IntPtr active = Program.GetForegroundWindow();
        uint process;
        var info = new GuiThreadInfo { Size = Marshal.SizeOf(typeof(GuiThreadInfo)) };
        return IsExplorer(active) && GetGUIThreadInfo(GetWindowThreadProcessId(active, out process), ref info)
            ? info.Focus : IntPtr.Zero;
    }

    static IntPtr ViewWindowAround(IntPtr window)
    {
        while (window != IntPtr.Zero && ClassName(window) != "SHELLDLL_DefView")
        {
            window = GetAncestor(window, 1 /* GA_PARENT */);
        }
        return window;
    }

    // Compares window handles instead of folders, because each tab is a separate view and several
    // tabs or windows can show the same folder.
    static dynamic FindView(IntPtr viewWindow)
    {
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application"));
        dynamic windows = shell.Windows();
        for (int i = 0; i < windows.Count; i++)
        {
            dynamic window = windows.Item(i);
            if (ViewWindowOf(window) == viewWindow)
            {
                return window.Document;
            }
        }
        dynamic desktop = Program.FindDesktop(windows);
        return ViewWindowOf(desktop) == viewWindow ? desktop.Document : null;
    }

    static IntPtr ViewWindowOf(object explorerWindow)
    {
        try
        {
            Guid service = new Guid("4C96BE40-915C-11CF-99D3-00AA004AE837"); // SID_STopLevelBrowser
            Guid type = typeof(IShellBrowser).GUID;
            object browser;
            ((IOleServiceProvider)explorerWindow).QueryService(ref service, ref type, out browser);
            IShellView view;
            ((IShellBrowser)browser).QueryActiveShellView(out view);
            IntPtr handle;
            view.GetWindow(out handle);
            return handle;
        }
        catch (Exception)
        {
            return IntPtr.Zero; // Not a folder window, or it was closed in the meantime.
        }
    }

    static string ClassName(IntPtr window)
    {
        var name = new StringBuilder(256);
        GetClassName(window, name, name.Capacity);
        return name.ToString();
    }

    [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IOleServiceProvider
    {
        void QueryService(ref Guid service, ref Guid type, [MarshalAs(UnmanagedType.IUnknown)] out object result);
    }

    // Declared up to the only method used. (Explorer does not offer this as IOleWindow.)
    [ComImport, Guid("000214E3-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellView
    {
        void GetWindow(out IntPtr window);
    }

    // Only QueryActiveShellView is used; the others keep its position in the interface.
    [ComImport, Guid("000214E2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellBrowser
    {
        void GetWindow();
        void ContextSensitiveHelp();
        void InsertMenusSB();
        void SetMenuSB();
        void RemoveMenusSB();
        void SetStatusTextSB();
        void EnableModelessSB();
        void TranslateAcceleratorSB();
        void BrowseObject();
        void GetViewStateStream();
        void GetControlWindow();
        void SendControlMsg();
        void QueryActiveShellView(out IShellView view);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct GuiThreadInfo
    {
        public int Size, Flags;
        public IntPtr Active, Focus, Capture, MenuOwner, MoveSize, Caret;
        public int Left, Top, Right, Bottom;
    }

    delegate void WinEventProc(IntPtr hook, uint e, IntPtr window, int objectId, int childId,
        uint thread, uint time);

    [DllImport("user32.dll")]
    static extern IntPtr SetWinEventHook(uint first, uint last, IntPtr module, WinEventProc callback,
        uint process, uint thread, uint flags);

    [DllImport("user32.dll")]
    static extern bool AddClipboardFormatListener(IntPtr window);

    [DllImport("user32.dll")]
    static extern bool RemoveClipboardFormatListener(IntPtr window);

    [DllImport("user32.dll")]
    static extern bool UnhookWinEvent(IntPtr hook);

    [DllImport("user32.dll")]
    static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);

    [DllImport("user32.dll")]
    static extern bool UnregisterHotKey(IntPtr window, int id);

    // Negative while the key is held down
    [DllImport("user32.dll")]
    static extern short GetAsyncKeyState(Keys key);

    [DllImport("user32.dll")]
    static extern void keybd_event(byte key, byte scan, uint flags, UIntPtr extra);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int GetClassName(IntPtr window, StringBuilder name, int size);

    [DllImport("user32.dll")]
    static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);

    [DllImport("user32.dll")]
    static extern bool GetGUIThreadInfo(uint thread, ref GuiThreadInfo info);

    [DllImport("user32.dll")]
    static extern IntPtr GetAncestor(IntPtr window, uint kind);
}
