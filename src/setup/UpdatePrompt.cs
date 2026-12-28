// The small window in the corner of the screen that offers a new version. It does not take the keyboard focus, so it
// cannot catch what is being typed elsewhere. The layout is in ui\UpdatePrompt.xaml.

using System;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;

class UpdatePrompt
{
    internal readonly Window Window;
    readonly Button install, skip, later;
    readonly TextBlock detail;
    readonly Release release;

    // obstacle is why this copy cannot install it, or null.
    internal UpdatePrompt(Release release, string obstacle)
    {
        this.release = release;
        Window = (Window)Appearance.LoadXaml("UpdatePrompt.xaml");
        Appearance.Follow(Window);
        install = (Button)Window.FindName("install");
        skip = (Button)Window.FindName("skip");
        later = (Button)Window.FindName("later");
        detail = (TextBlock)Window.FindName("detail");
        ((TextBlock)Window.FindName("heading")).Text = "CopyPasteFile " + release.DisplayVersion + " is available";
        detail.Text = "You have version " + Program.VersionText + ". " + (obstacle ?? "The new version is downloaded from GitHub and checked. Your settings are kept.");
        install.Content = obstacle == null ? "Download and install" : "Open the download page";

        ((Button)Window.FindName("notes")).Click += delegate { Updater.OpenPage(release.Page); };
        install.Click += delegate
        {
            if (obstacle == null)
            {
                Install();
            }
            else
            {
                Updater.OpenPage(release.Page);
                Window.Close();
            }
        };
        skip.Click += delegate
        {
            try
            {
                ProgramState.Change(ProgramState.Folder, delegate(ProgramState s) { s.SkippedVersion = release.DisplayVersion; });
            }
            catch (IOException) { } // It is offered again tomorrow.
            catch (UnauthorizedAccessException) { }
            Window.Close();
        };
        later.Click += delegate { Window.Close(); };
        Window.Loaded += delegate
        {
            Rect area = SystemParameters.WorkArea;
            Window.Left = area.Right - Window.ActualWidth - 12;
            Window.Top = area.Bottom - Window.ActualHeight - 12;
        };
    }

    void Install()
    {
        install.IsEnabled = skip.IsEnabled = later.IsEnabled = false;
        detail.Text = "Downloading and installing\u2026 If the settings are open, this waits until you close them.";
        var thread = new Thread(delegate()
        {
            string problem = null;
            try
            {
                Updater.InstallWhenIdle(new ReleaseSource().Prepare(release, ProgramState.Folder), delegate { return true; });
            }
            catch (Exception e)
            {
                problem = e.Message;
            }
            Window.Dispatcher.BeginInvoke(new Action(delegate
            {
                if (problem == null)
                {
                    Window.Close();
                    return;
                }
                detail.Text = problem + " Nothing was installed. You can download it from the release page.";
                install.IsEnabled = later.IsEnabled = true;
                install.Content = "Try again";
            }));
        });
        thread.IsBackground = true; // Closing the window ends the download, but not the installation itself.
        thread.Start();
    }
}
