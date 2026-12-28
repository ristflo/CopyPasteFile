// The daily check for a new version and its installation. The background program only starts a short-lived process
// for it (/update), so that it stays small itself; the page App of the settings uses the same steps.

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

    // Held while the installed files are replaced or removed, so that this never happens twice at the same time.
    internal static IDisposable Exclusive()
    {
        var one = new Mutex(false, @"Local\CopyPasteFile.Files");
        try
        {
            if (one.WaitOne(10000)) return new FileLock(one);
        }
        catch (AbandonedMutexException)
        {
            return new FileLock(one);
        }
        one.Dispose();
        throw new IOException("Another update, installation or removal is running.");
    }

    sealed class FileLock : IDisposable
    {
        readonly Mutex one;

        internal FileLock(Mutex one)
        {
            this.one = one;
        }

        public void Dispose()
        {
            one.ReleaseMutex();
            one.Dispose();
        }
    }

    // False if this program was replaced or removed since it started.
    internal static bool IsCurrent(string exe, Version version)
    {
        try
        {
            ReleaseSource.CheckProgram(exe, version);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UpdateException)
        {
            return false;
        }
    }

    // The new program takes over once this process has ended. Returns false if the background program is busy.
    internal static bool Install(string prepared, bool openSettings)
    {
        Thread thread = Thread.CurrentThread;
        bool canEnd = thread.IsBackground;
        thread.IsBackground = false; // From here on, closing the window must not stop it halfway.
        try
        {
            using (Exclusive()) return Replace(prepared, openSettings);
        }
        finally
        {
            thread.IsBackground = canEnd;
        }
    }

    static bool Replace(string prepared, bool openSettings)
    {
        if (!IsCurrent(Program.ExePath, Program.Version)) throw new UpdateException("CopyPasteFile was updated or removed in the meantime.");
        bool background = BackgroundProgram.RunsFrom(Program.ExePath);
        if (background && !BackgroundProgram.Stop()) return false;
        try
        {
            UpdateSwap.Apply(Program.ExePath, prepared);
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
        UpdateSwap.PublishDocuments(Path.GetDirectoryName(Program.ExePath), prepared, Installation.ForCurrentUser().IsInstalled(Program.ExePath));
        return true;
    }

    // The first start of a new version: /after-update <process> [hotkey] [settings]
    internal static int Finish(string[] args)
    {
        if (args.Length > 1) WaitForExit(args[1]);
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
        int id;
        if (!int.TryParse(processId, out id)) return;
        try
        {
            using (Process old = Process.GetProcessById(id)) old.WaitForExit(15000);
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
            if (!first || SettingsWindow.IsOpen || !ProgramState.Load(ProgramState.Folder).CheckForUpdates) return 0;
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
                    InstallWhenIdle(new ReleaseSource().Prepare(release, ProgramState.Folder), delegate
                    {
                        // The choices can change while it waits.
                        ProgramState now = ProgramState.Load(ProgramState.Folder);
                        return now.InstallUpdates && now.SkippedVersion != release.DisplayVersion;
                    });
                    return 0;
                }
                catch (Exception)
                {
                    // Offered below instead, where a failure can be shown.
                }
            }
            while (FullScreenAppRuns()) Thread.Sleep(30000);
            if (!IsCurrent(Program.ExePath, Program.Version)) return 0;
            SettingsWindow.CreateApplication().Run(new UpdatePrompt(release, obstacle).Window);
            return 0;
        }
    }

    // Waits for the settings, which would lose changes, and for a paste. Gives up if it is not wanted any more, or if
    // this program was updated from the settings in the meantime.
    internal static void InstallWhenIdle(string prepared, Func<bool> isWanted)
    {
        while (isWanted() && IsCurrent(Program.ExePath, Program.Version))
        {
            if (!SettingsWindow.IsOpen && Install(prepared, false)) return;
            Thread.Sleep(2000);
        }
        UpdateSwap.CleanUpDownload(prepared);
    }

    internal static void Start(string exe, string arguments)
    {
        // Not started in the current folder, because that would lock it.
        Process.Start(new ProcessStartInfo(exe, arguments) { WorkingDirectory = Path.GetDirectoryName(exe), UseShellExecute = false }).Dispose();
    }

    internal static void OpenPage(string address)
    {
        try
        {
            Process process = Process.Start(new ProcessStartInfo(address) { UseShellExecute = true });
            if (process != null) process.Dispose();
        }
        catch (System.ComponentModel.Win32Exception e)
        {
            Program.Fail("The page " + address + " could not be opened.\n\n" + e.Message);
        }
    }

    static bool FullScreenAppRuns()
    {
        int state;
        return SHQueryUserNotificationState(out state) == 0 && state >= 2 && state <= 4; // Full screen, a game, a presentation
    }

    [DllImport("shell32.dll")]
    static extern int SHQueryUserNotificationState(out int state);
}
