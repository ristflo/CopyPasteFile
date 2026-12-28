// The parts of the page App for the menu entry, updates and the installation. What they change applies at once.

using System;
using System.Diagnostics;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;

class AppPage
{
    readonly Window window;
    readonly Func<bool> hasChanges;
    readonly Action<string> showMessage;
    readonly CheckBox check, automatic, inMenu;
    readonly Button checkNow, install, notes, skip, installHere, remove;
    readonly TextBlock status;
    Release release; // The newer version that is offered, if any
    bool working;
    ProgramState choices; // As they are saved
    Installation installation; // Null if this copy is not installed, and so has no menu entry

    // After the menu entry was turned on or off
    internal Action MenuChanged = delegate { };

    internal AppPage(Window window, Func<bool> hasChanges, Action<string> showMessage)
    {
        this.window = window;
        this.hasChanges = hasChanges;
        this.showMessage = showMessage;
        check = Find<CheckBox>("checkForUpdates");
        automatic = Find<CheckBox>("installUpdates");
        inMenu = Find<CheckBox>("showInMenu");
        checkNow = Find<Button>("checkNow");
        install = Find<Button>("installUpdate");
        notes = Find<Button>("releaseNotes");
        skip = Find<Button>("skipVersion");
        status = Find<TextBlock>("updateStatus");
        installHere = Find<Button>("installHere");
        remove = Find<Button>("uninstall");

        ProgramState state = ProgramState.Load(ProgramState.Folder);
        ShowChoices(state);
        check.Click += delegate { Change(delegate(ProgramState s) { s.CheckForUpdates = check.IsChecked == true; }); };
        automatic.Click += delegate { Change(delegate(ProgramState s) { s.InstallUpdates = automatic.IsChecked == true; }); };
        checkNow.Click += delegate { Check(true); };
        install.Click += delegate { Install(); };
        notes.Click += delegate { Updater.OpenPage(release.Page); };
        skip.Click += delegate
        {
            string version = release.DisplayVersion;
            if (Change(delegate(ProgramState s) { s.SkippedVersion = version; })) Show("Version " + version + " is skipped.", null);
        };
        Find<Button>("projectPage").Click += delegate { Updater.OpenPage(Program.Repository); };

        inMenu.Click += delegate { SwitchMenu(inMenu.IsChecked == true); };
        bool isInstalled = Installation.ForCurrentUser().IsInstalled(Program.ExePath), isBuild = Installation.IsDevBuild(ProgramState.Folder);
        Find<TextBlock>("installation").Text = isInstalled ? "Installed for this user."
            : isBuild ? "This is a build of the source code. Install it with install.ps1."
            : "Runs from its folder. Only an installed copy can add Paste as file to the menu of folders.";
        if (isInstalled) UseMenu(Installation.ForCurrentUser());
        installHere.Visibility = isInstalled || isBuild ? Visibility.Collapsed : Visibility.Visible;
        remove.Visibility = isBuild ? Visibility.Collapsed : Visibility.Visible;
        remove.Content = isInstalled ? "Uninstall\u2026" : "Delete this copy\u2026";
        installHere.Click += delegate
        {
            if (MayClose() && Setup.Install(BackgroundProgram.IsRunning) == 0) window.Close();
        };
        remove.Click += delegate
        {
            if (MayClose() && Setup.Uninstall(new WindowInteropHelper(window).Handle)) window.Close();
        };
        Show(state.IsUnreadable ? "The choices for updates can't be read, so CopyPasteFile doesn't check by itself now."
            : state.LastCheck == null ? "Not checked yet." : "Last check: " + state.LastCheck.Value.ToLocalTime().ToString("g") + ".", null);
        window.Loaded += delegate
        {
            if (!isBuild && Updater.IsDue(ProgramState.Load(ProgramState.Folder), DateTime.UtcNow)) Check(false);
        };
    }

    // Shows the switch for the menu entry.
    internal void UseMenu(Installation installed)
    {
        installation = installed;
        inMenu.IsChecked = installation.IsInMenu;
        Find<StackPanel>("menuSection").Visibility = Visibility.Visible;
    }

    // Whether the menu entry could be used, but is off
    internal bool IsMenuOff { get { return installation != null && inMenu.IsChecked != true; } }

    void SwitchMenu(bool on)
    {
        try
        {
            installation.ShowInMenu(on);
        }
        catch (Exception e)
        {
            showMessage("The menu could not be changed. " + e.Message);
        }
        inMenu.IsChecked = installation.IsInMenu;
        MenuChanged();
    }

    bool MayClose()
    {
        if (hasChanges())
        {
            showMessage("Save or cancel your changes first, because this closes the window.");
            return false;
        }
        return true;
    }

    // As they are saved. Clicks on them raise their events, this does not.
    void ShowChoices(ProgramState state)
    {
        check.IsChecked = state.CheckForUpdates;
        automatic.IsChecked = state.InstallUpdates;
        automatic.IsEnabled = state.CheckForUpdates; // It would never happen without the checks.
        choices = state;
    }

    bool Change(Action<ProgramState> change)
    {
        try
        {
            ProgramState changed = null;
            ProgramState.Change(ProgramState.Folder, delegate(ProgramState s)
            {
                change(s);
                changed = s;
            });
            ShowChoices(changed);
            return true;
        }
        catch (Exception e)
        {
            ShowChoices(choices);
            showMessage("This could not be saved, so nothing changed. " + e.Message);
            return false;
        }
    }

    internal void Show(string text, Release offered)
    {
        release = offered;
        status.Text = text;
        install.Visibility = notes.Visibility = skip.Visibility = offered == null ? Visibility.Collapsed : Visibility.Visible;
        install.IsEnabled = skip.IsEnabled = checkNow.IsEnabled = !working;
    }

    // An automatic check says nothing about a failure or a skipped version.
    void Check(bool asked)
    {
        string before = status.Text;
        working = true;
        Show("Checking\u2026", null);
        Run(delegate { return Updater.Check(); }, delegate(object result, string problem)
        {
            var found = (Release)result;
            bool skipped = !asked && found != null && ProgramState.Load(ProgramState.Folder).SkippedVersion == found.DisplayVersion;
            Show(problem != null ? (asked ? problem : before)
                : found == null ? "CopyPasteFile is up to date."
                : skipped ? "Version " + found.DisplayVersion + " is skipped."
                : "Version " + found.DisplayVersion + " is available.", skipped ? null : found);
            if (!asked && found != null && !skipped)
            {
                showMessage("Version " + found.DisplayVersion + " is available. Install it on the page App."); // Another page may be open.
            }
        });
    }

    void Install()
    {
        string obstacle = Updater.CannotInstall();
        if (obstacle != null)
        {
            Show(obstacle + " Download the new version from its release page.", release);
            return;
        }
        if (!MayClose()) return;
        Release chosen = release;
        working = true;
        Show("Downloading version " + chosen.DisplayVersion + "\u2026", chosen);
        Run(delegate { return new ReleaseSource().Prepare(chosen, ProgramState.Folder); }, delegate(object prepared, string problem)
        {
            if (problem == null && hasChanges())
            {
                problem = "There are changes that are not saved.";
            }
            try
            {
                if (problem == null && Updater.Install((string)prepared, true))
                {
                    window.Close(); // The new version opens the settings again.
                    return;
                }
            }
            catch (Exception e)
            {
                problem = e.Message;
            }
            if (prepared != null) UpdateSwap.CleanUpDownload((string)prepared);
            Show((problem ?? "The background program is busy. Finish the paste, then try again.") + " Nothing was installed.", chosen);
        });
    }

    void Run(Func<object> work, Action<object, string> done)
    {
        var thread = new Thread(delegate()
        {
            object result = null;
            string problem = null;
            try
            {
                result = work();
            }
            catch (Exception e)
            {
                problem = e.Message;
            }
            window.Dispatcher.BeginInvoke(new Action(delegate
            {
                working = false;
                done(result, problem);
            }));
        });
        thread.IsBackground = true;
        thread.Start();
    }

    T Find<T>(string name) where T : class
    {
        return (T)window.FindName(name);
    }
}
