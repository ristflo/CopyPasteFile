// A small window in which executables are chosen from a list. The layout is in ui\ExecutablePicker.xaml.

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

class ExecutablePicker
{
    internal readonly Window Window;
    readonly ObservableCollection<FileChoice> choices;
    readonly Action refresh;

    // Returns the paths of the chosen files. browse lets the user choose others; without it, there is no such button.
    internal static List<string> Show(Window owner, string heading, string explanation, List<FoundExecutable> files,
        Func<Window, List<FoundExecutable>> browse = null)
    {
        var chooser = new ExecutablePicker(heading, explanation, files, browse);
        chooser.Window.Owner = owner;
        return chooser.Window.ShowDialog() == true ? chooser.Chosen() : new List<string>();
    }

    internal ExecutablePicker(string heading, string explanation, List<FoundExecutable> files,
        Func<Window, List<FoundExecutable>> browse = null)
    {
        Window = (Window)Appearance.LoadXaml("ExecutablePicker.xaml");
        Appearance.Follow(Window);
        ((TextBlock)Window.FindName("heading")).Text = heading;
        ((TextBlock)Window.FindName("explanation")).Text = explanation;

        var add = (Button)Window.FindName("add");
        refresh = delegate { add.IsEnabled = choices.Any(delegate(FileChoice c) { return c.IsChosen; }); };
        choices = new ObservableCollection<FileChoice>();
        Add(files);
        ((ItemsControl)Window.FindName("files")).ItemsSource = choices;
        add.Click += delegate { Window.DialogResult = true; };

        var browseButton = (Button)Window.FindName("browse");
        browseButton.Visibility = browse == null ? Visibility.Collapsed : Visibility.Visible;
        browseButton.Click += delegate
        {
            Add(browse(Window));
            ((ScrollViewer)Window.FindName("scroller")).ScrollToEnd(); // Where the new ones are.
        };
    }

    // One that is in the list already is only ticked.
    internal void Add(List<FoundExecutable> files)
    {
        foreach (FoundExecutable file in files)
        {
            FileChoice known = choices.FirstOrDefault(delegate(FileChoice c) { return c.Path.Equals(file.Path, StringComparison.OrdinalIgnoreCase); });
            if (known == null)
            {
                choices.Add(new FileChoice(file, refresh));
            }
            else if (file.Recommended)
            {
                known.IsChosen = true;
                known.Update();
            }
        }
        refresh();
    }

    internal List<string> Chosen()
    {
        return choices.Where(delegate(FileChoice c) { return c.IsChosen; }).Select(delegate(FileChoice c) { return c.Path; }).ToList();
    }
}

class FileChoice : SettingsRow
{
    readonly FoundExecutable file;
    readonly Action changed;
    bool isChosen;

    internal FileChoice(FoundExecutable file, Action changed)
    {
        this.file = file;
        this.changed = changed;
        isChosen = file.Recommended;
    }

    public string Path { get { return file.Path; } }
    public string Folder { get { return System.IO.Path.GetDirectoryName(file.Path); } }
    public string Label { get { return file.FileName + (file.Reason == "" ? "" : " \u00B7 " + file.Reason); } }

    public bool IsChosen
    {
        get { return isChosen; }
        set
        {
            isChosen = value;
            changed();
        }
    }
}
