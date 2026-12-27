// The daily check for a new version and its installation. The background program only starts a short-lived process
// for it (/update), so that it stays small itself; the General page of the settings uses the same steps.

using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;

static class Updater
{
    internal static readonly TimeSpan FirstCheck = TimeSpan.FromMinutes(2), RetryInterval = TimeSpan.FromHours(1), CheckInterval = TimeSpan.FromHours(24);

    internal static bool IsDue(ProgramState state, DateTime now)
    {
        // A last check in the future, after the clock was changed, does not stop the checks.
        return state.CheckForUpdates && (state.LastCheck == null || state.LastCheck > now || now - state.LastCheck >= CheckInterval);
    }

    // Why this copy cannot replace itself, or null.
    internal static string CannotInstall()
    {
        string folder = Path.GetDirectoryName(Program.ExePath);
        if (Installation.IsDevBuild(folder)) return "A build of the source code doesn't update itself.";
        try
        {
            using (new StagedFile(folder, delegate { })) return null;
        }
        catch (Exception)
        {
            return "CopyPasteFile can't write to its folder, so it can't update itself.";
        }
    }

    internal static bool IsNewer(Release release)
    {
        return release != null && release.Version > AppVersions.Normalize(Program.Version);
    }

    // Asks GitHub and remembers the time. Null if there is no newer version.
    internal static Release Check()
    {
        Release release = new ReleaseSource().Latest();
        try
        {
            ProgramState.Change(ProgramState.Folder, delegate(ProgramState s) { s.LastCheck = DateTime.UtcNow; });
        }
        catch (IOException) { } // It checks again sooner.
        catch (UnauthorizedAccessException) { }
        return IsNewer(release) ? release : null;
    }

    // Called by the background program every hour.
    internal static void StartCheckIfDue()
    {
        if (IsDue(ProgramState.Load(ProgramState.Folder), DateTime.UtcNow) && !Installation.IsDevBuild(ProgramState.Folder))
        {
            Start(Program.ExePath, "/update");
        }
    }

    // The new program takes over once this process has ended. Returns false if the background program is busy.
    internal static bool Install(string prepared, bool openSettings)
    {
        bool background = BackgroundProgram.RunsFrom(Program.ExePath);
        if (background && !BackgroundProgram.Stop()) return false;
        try
        {
            UpdateSwap.Apply(Program.ExePath, prepared, Installation.ForCurrentUser().IsInstalled(Program.ExePath));
            try
            {
                Start(Program.ExePath, "/after-update " + Process.GetCurrentProcess().Id + (background ? " hotkey" : "") + (openSettings ? " settings" : ""));
            }
            catch
            {
                UpdateSwap.Undo(Program.ExePath);
                throw;
            }
        }
        catch
        {
            if (background) BackgroundProgram.Start();
            throw;
        }
        return true;
    }

    // The first start of a new version: /after-update <process> [hotkey] [settings]
    internal static int Finish(string[] args)
    {
        WaitForExit(args[1]);
        UpdateSwap.CleanUp(Program.ExePath);
        Installation installation = Installation.ForCurrentUser();
        if (installation.IsInstalled(Program.ExePath))
        {
            try
            {
                installation.Register();
            }
            catch (Exception) { } // The entries of the previous version still work.
        }
        if (Array.IndexOf(args, "hotkey") > 0) BackgroundProgram.Start();
        return Array.IndexOf(args, "settings") > 0 ? SettingsWindow.Run("Updated to version " + Program.VersionText + ".") : 0;
    }

    // Waits until the program that started this one has ended.
    internal static void WaitForExit(string processId)
    {
        try
        {
            using (Process old = Process.GetProcessById(int.Parse(processId))) old.WaitForExit(15000);
        }
        catch (ArgumentException) { } // It has ended already.
    }

    // The process that the background program starts.
    internal static int RunCheck()
    {
        bool first;
        using (new Mutex(true, @"Local\CopyPasteFile.Update", out first))
        {
            // The settings window shows new versions itself.
            if (!first || SettingsWindow.IsOpen) return 0;
            Release release;
            try
            {
                release = Check();
            }
            catch (Exception)
            {
                return 1; // Offline, for example. The next try is in an hour.
            }
            ProgramState state = ProgramState.Load(ProgramState.Folder);
            if (release == null || state.SkippedVersion == release.DisplayVersion) return 0;
            string obstacle = CannotInstall();
            if (state.InstallUpdates && obstacle == null)
            {
                try
                {
                    InstallWhenIdle(new ReleaseSource().Prepare(release, ProgramState.Folder));
                    return 0;
                }
                catch (Exception)
                {
                    // Offered below instead, where a failure can be shown.
                }
            }
            while (FullScreenAppRuns()) Thread.Sleep(30000);
            SettingsWindow.CreateApplication().Run(new UpdatePrompt(release, obstacle).Window);
            return 0;
        }
    }

    // Waits for the settings, which would lose changes, and for a paste.
    internal static void InstallWhenIdle(string prepared)
    {
        while (SettingsWindow.IsOpen || !Install(prepared, false)) Thread.Sleep(2000);
    }

    internal static void Start(string exe, string arguments)
    {
        // Not started in the current folder, because that would lock it.
        Process.Start(new ProcessStartInfo(exe, arguments) { WorkingDirectory = Path.GetDirectoryName(exe), UseShellExecute = false }).Dispose();
    }

    internal static void OpenPage(string address)
    {
        Process process = Process.Start(new ProcessStartInfo(address) { UseShellExecute = true });
        if (process != null) process.Dispose();
    }

    static bool FullScreenAppRuns()
    {
        int state;
        return SHQueryUserNotificationState(out state) == 0 && state >= 2 && state <= 4; // Full screen, a game, a presentation
    }

    [DllImport("shell32.dll")]
    static extern int SHQueryUserNotificationState(out int state);
}
