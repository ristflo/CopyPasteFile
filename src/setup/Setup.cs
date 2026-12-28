// Installing and removing the program, with the questions it asks. The work itself is in Installation.cs.

using System;
using System.IO;
using System.Windows.Forms;

static class Setup
{
    const string Background = "When installing: also paste with Ctrl+V, and paste copied files into other programs (runs in the notification area)";

    // A start without arguments, such as by a double click on the unpacked program.
    internal static int Start()
    {
        string folder = Path.GetDirectoryName(Program.ExePath);
        if (Installation.ForCurrentUser().IsInstalled(Program.ExePath) || Installation.IsDevBuild(folder) || ProgramState.Load(folder).RunFromHere)
        {
            return SettingsWindow.Run();
        }
        bool background = true;
        int choice = Question.Choose(IntPtr.Zero, "Install CopyPasteFile for this user?",
            "Installing copies it to your own programs folder, adds it to the Start menu and needs no administrator rights. "
                + "Settings of an installed version are kept.\n\nYou can change later how to paste, in the settings under App: with Ctrl+V or, once it is installed, with an entry in the menu of folders.",
            new[] { "Install (recommended)", "Run from this folder" }, 0, Background, ref background);
        if (choice == 0)
        {
            return Install(background);
        }
        if (choice == 1)
        {
            try
            {
                ProgramState.Change(folder, delegate(ProgramState s) { s.RunFromHere = true; });
            }
            catch (Exception) { } // It asks again next time.
            return SettingsWindow.Run();
        }
        return 0;
    }

    // Installs this copy, offers to delete it and opens the settings of the installed one.
    internal static int Install(bool background)
    {
        string installed;
        try
        {
            installed = InstallQuietly(background);
        }
        catch (Exception e)
        {
            return Program.Fail("CopyPasteFile could not be installed.\n\n" + e.Message);
        }
        string folder = Path.GetDirectoryName(Program.ExePath);
        if (!Installation.IsDevBuild(folder) && Question.Ask(IntPtr.Zero, "Delete the copy you started?",
            "CopyPasteFile is installed and no longer needs the files in " + folder + ".", "Delete", "Keep"))
        {
            try
            {
                // Its settings go only if the installed copy has the same ones.
                string mine = Path.Combine(folder, Settings.FileName), theirs = Path.Combine(Path.GetDirectoryName(installed), Settings.FileName);
                bool sameSettings = !File.Exists(mine) || (File.Exists(theirs) && File.ReadAllText(mine) == File.ReadAllText(theirs));
                CleanupScript.Start(Installation.ForCurrentUser().PlanRemoval(Program.ExePath, sameSettings));
            }
            catch (Exception) { } // The copy stays, which does no harm.
        }
        Updater.Start(installed, "/settings installed " + System.Diagnostics.Process.GetCurrentProcess().Id);
        return 0;
    }

    // Also for install.ps1. The background program is started if it is wanted, or was on before.
    internal static string InstallQuietly(bool background)
    {
        Installation installation = Installation.ForCurrentUser();
        if (installation.IsInstalled(Program.ExePath)) throw new InvalidOperationException("This copy is installed already.");
        background |= BackgroundProgram.StartsAtSignIn;
        bool wasRunning = BackgroundProgram.IsRunning;
        string running = Array.Find(new[] { installation.InstalledExe, Program.ExePath }, BackgroundProgram.RunsFrom);
        if (wasRunning && !BackgroundProgram.Stop())
        {
            throw new InvalidOperationException("The background program is busy. Finish the paste or exit it from its icon, then try again.");
        }
        string installed;
        try
        {
            using (Updater.Exclusive()) installed = installation.Install(Program.ExePath);
        }
        catch
        {
            if (wasRunning && running != null && File.Exists(running)) Updater.Start(running, "/hotkey");
            throw;
        }
        if (background) BackgroundProgram.SetStartup(Microsoft.Win32.Registry.CurrentUser, installed, true);
        if (background || wasRunning) Updater.Start(installed, "/hotkey");
        return installed;
    }

    // From Installed apps in Windows, or the settings. owner is the window that asks, or zero.
    internal static bool Uninstall(IntPtr owner)
    {
        Installation installation = Installation.ForCurrentUser();
        bool isInstalled = installation.IsInstalled(Program.ExePath);
        string folder = Path.GetDirectoryName(Program.ExePath);
        if (Installation.IsDevBuild(folder))
        {
            Program.Fail("A build of the source code is not removed by CopyPasteFile.");
            return false;
        }
        bool withSettings = false;
        if (Question.Choose(owner, isInstalled ? "Uninstall CopyPasteFile?" : "Delete this copy of CopyPasteFile?",
            "Its files in " + folder + " are deleted. Files that may belong to something else stay.",
            new[] { isInstalled ? "Uninstall" : "Delete", "Cancel" }, 1, "Delete my settings, too", ref withSettings) != 0)
        {
            return false;
        }
        if (owner == IntPtr.Zero && SettingsWindow.IsOpen)
        {
            Program.Fail("Close the settings window first, then try again.");
            return false;
        }
        try
        {
            if (BackgroundProgram.RunsFrom(Program.ExePath) && !BackgroundProgram.Stop())
            {
                Program.Fail("The background program is busy. Finish the paste, then try again.");
                return false;
            }
            // The script first: if it cannot be started, the program is still registered.
            using (Updater.Exclusive())
            {
                CleanupScript.Start(installation.PlanRemoval(Program.ExePath, withSettings));
                installation.Unregister(Program.ExePath);
            }
        }
        catch (Exception e)
        {
            Program.Fail("CopyPasteFile could not be removed completely.\n\n" + e.Message);
        }
        return true;
    }
}
