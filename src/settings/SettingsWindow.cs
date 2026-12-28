// The settings window. The layout is in ui\SettingsWindow.xaml, the settings themselves in Settings.cs.
//
// It edits a draft. Nothing changes until it is saved; the background program then notices the new file.
// The sidebar chooses a page: Paste to file and Copy from file show the conversions of one direction with
// their programs, the first also sets their order, the page of a program shows the conversions in which that
// program takes part. Both kinds of page edit the same draft. The last two pages stay below that list: App, where the
// background program (see BackgroundProgram.cs), the updates and the installation change at once, and About.

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

class SettingsWindow : IConversionEditor
{
    static readonly string Title = Program.NameAndVersion + " settings";

    const string NewProgram = "New program";

    internal readonly Window Window;
    internal readonly AppPage App;
    readonly ListBox pageList, appPages, conversionList, executableList;
    readonly Button save, cancel, deleteProgram, duplicateProgram, findSimilar;
    readonly CheckBox anyFolder;
    readonly TextBox programName, executableVersion, nameTemplate;
    readonly TextBlock status;
    readonly Expander executables;
    readonly Popup choicePopup, placeholderPopup;

    // Whether to close with unsaved changes. The tests replace it, because they must not open dialogs.
    internal Func<bool> ConfirmDiscard;

    Settings draft;
    string original;    // Verbatim file contents for detecting external edits
    string saved;       // Normalized settings for detecting draft edits
    string message = ""; // The outcome of an action, shown until the next change
    bool messageIsProblem;
    CancellationTokenSource searching;   // The search for similar programs that is running, if any

    // The programs that are not on this computer are listed separately. All are shown until the search has ended.
    readonly CancellationTokenSource closed = new CancellationTokenSource();
    HashSet<string> installed;
    HashSet<ProgramEntry> missing = new HashSet<ProgramEntry>();
    bool missingShown;

    readonly DispatcherTimer backgroundTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
    DateTime backgroundStarted; // When it was last started here

    // The rows shown now
    ObservableCollection<ConversionRow> conversionRows = new ObservableCollection<ConversionRow>();
    List<PageRow> pageRows = new List<PageRow>();
    List<RuleChoice> ruleChoices = new List<RuleChoice>();
    List<RoleSection> roleSections = new List<RoleSection>();
    List<ProgramChoice> programChoices = new List<ProgramChoice>();

    // The folders of executables for which "In any folder" was turned on
    readonly Dictionary<Executable, string> folders = new Dictionary<Executable, string>();

    bool filling;       // The controls are being filled, so their events are not edits.

    // Dragging a conversion to another place in its list
    ConversionRow dragRow, lastTarget;
    Point dragStart;

    // ---- Start -----------------------------------------------------------------------------------------

    const string MutexName = @"Local\CopyPasteFile.Settings";

    internal static bool IsOpen
    {
        get
        {
            Mutex mutex;
            if (!Mutex.TryOpenExisting(MutexName, out mutex))
            {
                return false;
            }
            mutex.Dispose();
            return true;
        }
    }

    // news is shown until the first change.
    internal static int Run(string news = "")
    {
        bool first;
        using (new Mutex(true, MutexName, out first))
        {
            if (!first)
            {
                IntPtr open = FindWindow(null, Title);
                ShowWindow(open, 9 /* SW_RESTORE */);
                SetForegroundWindow(open);
                return 0;
            }
            Application application = CreateApplication();
            var settings = new SettingsWindow();
            if (news != "")
            {
                settings.ShowMessage(news);
            }
            return application.Run(settings.Window);
        }
    }

    internal static Application CreateApplication()
    {
        var application = new Application();
        application.Resources.MergedDictionaries.Add((ResourceDictionary)Appearance.LoadXaml("Theme.xaml"));
        Appearance.Apply(Appearance.Current());
        return application;
    }

    internal SettingsWindow()
    {
        Window = (Window)Appearance.LoadXaml("SettingsWindow.xaml");
        Window.Title = Title;
        IList<BitmapFrame> icon = LoadIcon();
        Window.Icon = icon[0]; // Windows takes the sizes it needs from the same file.
        Find<Image>("aboutIcon").Source = icon.First(delegate(BitmapFrame frame) { return frame.PixelWidth == 128; });
        Appearance.Follow(Window);

        pageList = Find<ListBox>("pageList");
        appPages = Find<ListBox>("appPages");
        appPages.ItemsSource = new List<PageRow> { new PageRow(PageKind.App, null, "App"), new PageRow(PageKind.About, null, "About") };
        conversionList = Find<ListBox>("conversionList");
        save = Find<Button>("save");
        cancel = Find<Button>("cancel");
        deleteProgram = Find<Button>("deleteProgram");
        duplicateProgram = Find<Button>("duplicateProgram");
        programName = Find<TextBox>("programName");
        executables = Find<Expander>("executables");
        executableList = Find<ListBox>("executableList");
        executableVersion = Find<TextBox>("executableVersion");
        anyFolder = Find<CheckBox>("anyFolder");
        findSimilar = Find<Button>("findSimilar");
        status = Find<TextBlock>("status");
        choicePopup = Find<Popup>("choicePopup");
        nameTemplate = Find<TextBox>("nameTemplate");
        placeholderPopup = Find<Popup>("placeholderPopup");
        Find<TextBlock>("version").Text = "Version " + Program.VersionText;
        Find<TextBox>("settingsPath").Text = Settings.FilePath;
        conversionList.ItemsSource = conversionRows;

        FitTo(SystemParameters.WorkArea.Size);
        Find<Grid>("conversionsPage").SizeChanged += delegate { FitDetails(); };
        Find<StackPanel>("conversionsHeader").SizeChanged += delegate { FitDetails(); };
        AddHelp();
        AddBehavior();
        LoadSettings();
        App = new AppPage(Window, delegate { return HasChanges; }, ShowMessage) { MenuChanged = RefreshBackground };
    }

    // On a small screen, or with large text, the bar with Save would otherwise be out of sight.
    internal void FitTo(Size area)
    {
        Window.MinWidth = Math.Min(Window.MinWidth, area.Width);
        Window.MinHeight = Math.Min(Window.MinHeight, area.Height);
        Window.Width = Math.Min(Window.Width, area.Width);
        Window.Height = Math.Min(Window.Height, area.Height);
    }

    // The details of a conversion take less room, and scroll, if the list above them would become too small.
    void FitDetails()
    {
        const double MostDetails = 160, FewestDetails = 72, List = 120, Border = 17;
        var page = Find<Grid>("conversionsPage");
        double left = page.ActualHeight - page.RowDefinitions[0].ActualHeight - page.RowDefinitions[1].ActualHeight - List - Border;
        Find<ScrollViewer>("details").Height = Math.Max(FewestDetails, Math.Min(MostDetails, Math.Floor(left)));
    }

    // For the tests
    internal Settings Draft
    {
        get { return draft; }
    }

    void LoadSettings()
    {
        try
        {
            draft = Settings.Load(out original);
            saved = draft.ToText();
        }
        catch (Exception e)
        {
            draft = Settings.Defaults();
            saved = null; // So that the defaults can be saved.
            Find<TextBox>("infoText").Text = e.Message.Replace("\n", " \u00B7 ")
                + "\nThe settings file can't be used, so the defaults are shown. Saving replaces it.";
            Find<Border>("infoBar").Visibility = Visibility.Visible;
        }
        ShowPages(PageKind.PasteToFile, null);
    }

    void AddBehavior()
    {
        pageList.SelectionChanged += delegate { PageChosen(pageList, appPages); };
        appPages.SelectionChanged += delegate { PageChosen(appPages, pageList); };

        conversionList.SelectionChanged += delegate
        {
            Find<ScrollViewer>("details").ScrollToTop();
            RefreshName();
        };
        AddFileNames();
        conversionList.PreviewKeyDown += delegate(object sender, KeyEventArgs e)
        {
            var row = conversionList.SelectedItem as ConversionRow;
            if (row != null && Keyboard.Modifiers == ModifierKeys.Alt && (e.SystemKey == Key.Up || e.SystemKey == Key.Down))
            {
                ((IConversionEditor)this).Move(row, e.SystemKey == Key.Up ? -1 : 1);
                e.Handled = true;
            }
        };
        ToggleWithSpace(conversionList, delegate(object row)
        {
            var conversion = (ConversionRow)row;
            if (conversion.IsConversion)
            {
                conversion.IsActive ^= true;
            }
        });
        AddDragging();
        choicePopup.Closed += delegate
        {
            var anchor = choicePopup.PlacementTarget as UIElement;
            if (anchor != null && anchor.IsVisible)
            {
                anchor.Focus();
            }
        };
        choicePopup.PreviewKeyDown += delegate(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                choicePopup.IsOpen = false;
                e.Handled = true;
            }
        };

        Find<Button>("addProgram").Click += delegate { ChooseNewPrograms(); };
        Find<Button>("showMissing").Click += delegate
        {
            missingShown ^= true;
            RefreshSidebar();
            pageList.ScrollIntoView(missingShown ? pageRows.Last() : pageList.SelectedItem ?? pageRows[0]);
        };
        duplicateProgram.Click += delegate
        {
            ProgramEntry original = SelectedProgram;
            var copy = new ProgramEntry { Name = original.Name.Trim() + " copy" };
            copy.Executables.AddRange(original.Executables.ConvertAll(delegate(Executable e) { return e.Copy(); }));
            AddProgram(copy);
        };
        deleteProgram.Click += delegate { DeleteProgram(); };
        programName.TextChanged += delegate
        {
            if (!filling && SelectedProgram != null)
            {
                SelectedProgram.Name = programName.Text;
                ProgramEdited();
            }
        };

        executableList.SelectionChanged += delegate { ShowExecutable(); };
        Find<Button>("addFiles").Click += delegate { AddFiles(); };
        Find<Button>("addRunning").Click += delegate { AddRunning(); };
        findSimilar.Click += delegate { FindSimilar(true); };
        Find<Button>("removeExecutable").Click += delegate { RemoveExecutable(); };
        executableList.KeyDown += delegate(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Delete)
            {
                RemoveExecutable();
                e.Handled = true;
            }
        };
        ToggleWithSpace(executableList, delegate(object row) { ((ExecutableRow)row).IsEnabled ^= true; });
        anyFolder.Click += delegate
        {
            // The folder is remembered, so that the choice can be undone.
            Executable executable = SelectedExecutable;
            if (anyFolder.IsChecked == true)
            {
                folders[executable] = executable.Folder;
                executable.Folder = "";
            }
            else
            {
                executable.Folder = folders[executable];
            }
            ProgramEdited();
        };
        executableVersion.TextChanged += delegate
        {
            if (!filling && SelectedExecutable != null)
            {
                SelectedExecutable.Version = executableVersion.Text.Trim();
                ProgramEdited();
            }
        };

        Find<Button>("openFolder").Click += delegate
        {
            string explorer = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            try
            {
                Process.Start(new ProcessStartInfo(explorer, "\"" + AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\') + "\"") { UseShellExecute = false }).Dispose();
            }
            catch (Win32Exception e)
            {
                ShowProblem("The folder could not be opened. " + e.Message);
            }
        };
        Find<Button>("restoreDefaults").Click += delegate
        {
            draft = Settings.Defaults();
            ShowPages(PageKind.App, null);
            message = "The defaults are filled in. Nothing changes until you save.";
            messageIsProblem = false;
            Refresh();
        };

        Find<CheckBox>("backgroundOn").Click += delegate { SwitchBackground(Find<CheckBox>("backgroundOn").IsChecked == true); };
        backgroundTimer.Tick += delegate { RefreshBackground(); };
        Window.Loaded += delegate
        {
            RefreshBackground();
            backgroundTimer.Start();
            FindInstalled();
        };

        save.Click += delegate { Save(); };
        cancel.Click += delegate { Window.Close(); };
        Window.InputBindings.Add(new KeyBinding(ApplicationCommands.Save, Key.S, ModifierKeys.Control));
        Window.CommandBindings.Add(new CommandBinding(ApplicationCommands.Save, delegate { Save(); }));
        ConfirmDiscard = delegate
        {
            return Question.Ask(new WindowInteropHelper(Window).Handle,
                "Discard your changes?", "The settings stay as they were.", "Discard", "Keep editing");
        };
        Window.Closing += delegate(object sender, CancelEventArgs e)
        {
            e.Cancel = HasChanges && !ConfirmDiscard();
        };
        Window.Closed += delegate
        {
            CancelSearch(); // Its result is no longer wanted.
            closed.Cancel();
            backgroundTimer.Stop();
        };
    }

    // The space bar switches the check box of the focused row, because Tab does not reach it.
    static void ToggleWithSpace(ListBox list, Action<object> toggle)
    {
        list.PreviewKeyDown += delegate(object sender, KeyEventArgs e)
        {
            var item = e.OriginalSource as ListBoxItem;
            if (e.Key == Key.Space && Keyboard.Modifiers == ModifierKeys.None && item != null)
            {
                toggle(item.DataContext);
                e.Handled = true;
            }
        };
    }

    // ---- Draft and saving ------------------------------------------------------------------------------

    bool HasChanges
    {
        // A program without executables is missing in the text.
        get { return draft.ToText() != saved || draft.Programs.Exists(delegate(ProgramEntry p) { return p.Executables.Count == 0; }); }
    }

    // After every edit
    void Edited()
    {
        message = "";
        Refresh();
    }

    // Enables Save only while it can work, and otherwise shows what has to be corrected.
    void Refresh()
    {
        bool changed = HasChanges;
        List<string> problems = draft.Problems();
        bool canSave = changed && problems.Count == 0;
        if (!canSave && save.IsKeyboardFocused)
        {
            cancel.Focus(); // A disabled button would lose it.
        }
        save.IsEnabled = canSave;
        cancel.Content = changed ? "Cancel" : "Close";

        bool isProblem = message == "" || messageIsProblem;
        status.Text = message != "" ? message : changed ? string.Join("\n", problems.Distinct()) : "";
        status.ToolTip = status.Text == "" ? null : status.Text;
        status.SetResourceReference(TextBlock.ForegroundProperty, isProblem ? "ErrorText" : "SubtleText");

        foreach (ConversionRow row in conversionRows)
        {
            row.Update();
        }
        pageRows.ForEach(delegate(PageRow row) { row.Update(); });
        ruleChoices.ForEach(delegate(RuleChoice choice) { choice.Update(); });
        programChoices.ForEach(delegate(ProgramChoice choice) { choice.Update(); });
        RefreshProgram();
        RefreshName();
    }

    void Save()
    {
        if (!HasChanges)
        {
            return;
        }
        if (draft.Problems().Count > 0)
        {
            Edited(); // Shows what has to be corrected.
            return;
        }
        try
        {
            draft.Save(original);
        }
        catch (Exception e)
        {
            ShowProblem("Nothing was saved. " + e.Message);
            return;
        }
        original = saved = draft.ToText();
        Find<Border>("infoBar").Visibility = Visibility.Collapsed;
        ShowMessage("Saved. The changes already apply.");
    }

    // ---- The background program ------------------------------------------------------------------------

    void RefreshBackground()
    {
        bool atSignIn = false;
        try
        {
            atSignIn = BackgroundProgram.StartsAtSignIn;
        }
        catch (Exception)
        {
            // No access to this part of the registry.
        }
        ShowBackground(atSignIn, BackgroundProgram.IsRunning, BackgroundStatus.Read());
    }

    // current is null if it is not running, and for an older version, which does not tell.
    internal void ShowBackground(bool atSignIn, bool running, BackgroundStatus current)
    {
        bool starting = !running && DateTime.UtcNow - backgroundStarted < TimeSpan.FromSeconds(5);
        bool paused = running && current != null && current.Paused;
        Find<CheckBox>("backgroundOn").IsChecked = running || starting;
        // Only what the check box does not say. Pausing and exiting are in the menu of its icon.
        SetText("backgroundStatus", starting ? "" : paused ? "Paused from its icon in the notification area. Resume it there."
            : running && !atSignIn ? "It doesn't start when you sign in. To change that, turn it off and on again."
            : !running && atSignIn ? "It was closed, and starts again when you sign in." : "");
        SetText("lastProblem", current == null || current.Problem == "" ? "" : "Last problem:  " + current.Problem);

        bool nothingPastes = !running && !starting && App.IsMenuOff;
        SetText("nothingPastes", nothingPastes ? "Nothing can be pasted as a file now. Turn on the menu entry or Ctrl+V." : "");

        bool fromFile = SelectedPage != null && SelectedPage.Kind == PageKind.CopyFromFile;
        SetText("backgroundWarning", !fromFile ? (nothingPastes ? "Nothing can be pasted as a file now. Turn on Ctrl+V or the menu entry under App." : "")
            : starting ? "" : paused ? "The background program is paused, so these conversions do nothing now. Resume it from its icon in the notification area."
            : running ? "" : "These conversions need the background program, which is not running. Turn it on under App.");
    }

    // Only if it is different, so that screen readers do not repeat it.
    void SetText(string name, string text)
    {
        TextBlock block = Find<TextBlock>(name);
        if (block.Text != text)
        {
            block.Text = text;
        }
    }

    void SwitchBackground(bool on)
    {
        try
        {
            if (on)
            {
                BackgroundProgram.StartsAtSignIn = true;
                if (!BackgroundProgram.IsRunning)
                {
                    BackgroundProgram.Start();
                    backgroundStarted = DateTime.UtcNow;
                }
            }
            else if (BackgroundProgram.Stop())
            {
                BackgroundProgram.StartsAtSignIn = false;
                backgroundStarted = DateTime.MinValue;
            }
            else
            {
                ShowMessage("The background program is busy. Finish the paste, then try again.");
            }
        }
        catch (Exception e)
        {
            ShowProblem("The background program could not be switched. " + e.Message);
        }
        RefreshBackground();
    }

    void SetProblem(string name, string text)
    {
        Find<TextBlock>(name).Text = text;
    }

    // ---- Pages -----------------------------------------------------------------------------------------

    PageRow SelectedPage
    {
        get { return (pageList.SelectedItem ?? appPages.SelectedItem) as PageRow; }
    }

    // The two lists are one to the user, so only one page is selected in both.
    void PageChosen(ListBox list, ListBox other)
    {
        if (filling || list.SelectedItem == null)
        {
            return;
        }
        filling = true;
        other.SelectedItem = null;
        filling = false;
        ShowPage();
    }

    // A program of the settings, not Every program or Unknown program
    ProgramEntry SelectedProgram
    {
        get
        {
            PageRow page = SelectedPage;
            return page == null || page.Kind != PageKind.Program || IsSpecial(page.Program) ? null : page.Program;
        }
    }

    static bool IsSpecial(ProgramEntry program)
    {
        return program == ProgramEntry.Any || program == ProgramEntry.Unknown;
    }

    // Selects the page of the program, if there is one, or else the first page of the kind.
    void ShowPages(PageKind kind, ProgramEntry program)
    {
        FindMissing();
        FillSidebar(kind, program);
        ShowPage();
    }

    // Keeps the page as it is, with what is being typed there.
    void RefreshSidebar()
    {
        PageRow page = SelectedPage;
        bool focused = pageList.IsKeyboardFocusWithin;
        FillSidebar(page == null ? PageKind.PasteToFile : page.Kind, page == null ? null : page.Program);
        if (focused)
        {
            pageList.UpdateLayout();
            var item = pageList.ItemContainerGenerator.ContainerFromItem(pageList.SelectedItem) as ListBoxItem;
            if (item != null) item.Focus();
        }
    }

    void FillSidebar(PageKind kind, ProgramEntry program)
    {
        var rows = new List<PageRow>
        {
            new PageRow(PageKind.PasteToFile, null, PageRow.TitleOf(true)), new PageRow(PageKind.CopyFromFile, null, PageRow.TitleOf(false)),
            new PageRow(PageKind.Heading, null, "Programs")
        };
        // The page that is open stays where it is.
        List<ProgramEntry> apart = draft.Programs.FindAll(delegate(ProgramEntry p) { return missing.Contains(p) && p != program; });
        rows.AddRange(draft.Programs.Except(apart).Select(delegate(ProgramEntry p) { return new PageRow(PageKind.Program, p, ""); }));
        rows.Add(new PageRow(PageKind.Program, ProgramEntry.Any, ""));
        rows.Add(new PageRow(PageKind.Program, ProgramEntry.Unknown, ""));
        if (missingShown && apart.Count > 0)
        {
            rows.Add(new PageRow(PageKind.Heading, null, "Not found on this computer"));
            rows.AddRange(apart.ConvertAll(delegate(ProgramEntry p) { return new PageRow(PageKind.Program, p, ""); }));
        }
        pageRows = rows;
        var toggle = Find<Button>("showMissing");
        toggle.Visibility = apart.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        toggle.Content = missingShown ? "Hide programs not found" : "Show " + apart.Count + " not found";

        filling = true;
        pageList.ItemsSource = rows;
        appPages.SelectedItem = appPages.Items.Cast<PageRow>().FirstOrDefault(delegate(PageRow row) { return program == null && row.Kind == kind; });
        pageList.SelectedItem = appPages.SelectedItem != null ? null
            : rows.Find(delegate(PageRow row) { return program != null && row.Program == program; })
                ?? rows.Find(delegate(PageRow row) { return row.Kind == kind; }) ?? rows[0];
        filling = false;
    }

    // Programs without executables, or with a mistake to correct, are never put apart.
    void FindMissing()
    {
        missing = new HashSet<ProgramEntry>(installed == null ? new List<ProgramEntry>() : draft.Programs.FindAll(delegate(ProgramEntry p)
        {
            return p.Problems(draft.Programs).Count == 0
                && !p.Executables.Exists(delegate(Executable e) { return ProgramFinder.IsInstalled(e, installed); });
        }));
    }

    void FindInstalled()
    {
        var thread = new Thread(delegate()
        {
            HashSet<string> found;
            try
            {
                found = ProgramFinder.Installed(closed.Token);
            }
            catch (Exception)
            {
                return; // All programs stay in the list.
            }
            Window.Dispatcher.BeginInvoke(new Action(delegate { if (!closed.IsCancellationRequested) ShowInstalled(found); }));
        });
        thread.SetApartmentState(ApartmentState.STA); // For the shortcuts
        thread.IsBackground = true;
        thread.Start();
    }

    internal void ShowInstalled(HashSet<string> found)
    {
        if (installed != null)
        {
            found.UnionWith(installed); // What was added in the meantime
        }
        installed = found;
        FindMissing();
        RefreshSidebar();
        Refresh(); // The programs named beside the conversions
    }

    void ShowPage()
    {
        PageRow page = SelectedPage;
        if (filling || page == null)
        {
            return;
        }
        choicePopup.IsOpen = placeholderPopup.IsOpen = false;
        bool conversions = page.Kind == PageKind.PasteToFile || page.Kind == PageKind.CopyFromFile;
        Find<Grid>("conversionsPage").Visibility = conversions ? Visibility.Visible : Visibility.Collapsed;
        Find<ScrollViewer>("programPage").Visibility = page.Kind == PageKind.Program ? Visibility.Visible : Visibility.Collapsed;
        Find<ScrollViewer>("appPage").Visibility = page.Kind == PageKind.App ? Visibility.Visible : Visibility.Collapsed;
        Find<ScrollViewer>("aboutPage").Visibility = page.Kind == PageKind.About ? Visibility.Visible : Visibility.Collapsed;
        if (Window.IsLoaded)
        {
            RefreshBackground();
        }
        if (conversions)
        {
            ShowConversions(page.Kind == PageKind.PasteToFile);
        }
        if (page.Kind == PageKind.Program)
        {
            ShowProgram(page.Program);
        }
        else
        {
            ruleChoices = new List<RuleChoice>();
            roleSections = new List<RoleSection>();
        }
        Refresh();
    }

    // ---- Conversions -----------------------------------------------------------------------------------

    // The conversions of one direction: to files in the order in which they are tried, from files, where the
    // order makes no difference, grouped by the kind of content.
    void ShowConversions(bool toFile)
    {
        Find<TextBlock>("conversionsTitle").Text = PageRow.TitleOf(toFile);
        Find<TextBlock>("conversionsHint").Text = toFile
            ? "What you copied is saved in the first format below that fits. Drag a row, or press Alt+Up or Alt+Down, to change the order."
            : "Copy a file in Explorer and paste its contents into a program. The file stays on the clipboard, too.";
        Find<TextBlock>("programColumn").Text = toFile ? "Copied in" : "Pasted in";
        AutomationProperties.SetName(conversionList, PageRow.TitleOf(toFile));

        filling = true;
        Find<Grid>("fileNames").Visibility = toFile ? Visibility.Visible : Visibility.Collapsed;
        nameTemplate.Text = draft.NameTemplate;
        nameTemplate.CaretIndex = nameTemplate.Text.Length;
        conversionRows.Clear();
        List<Rule> rules = draft.Rules.FindAll(delegate(Rule rule) { return (rule.Conversion is ClipboardToFile) == toFile; });
        if (!toFile)
        {
            rules = rules.OrderBy(delegate(Rule rule) { return rule.Conversion.Kind; }).ToList(); // A stable sort
        }
        foreach (Rule rule in rules)
        {
            if (!toFile && (conversionRows.Count == 0 || conversionRows.Last().Rule.Conversion.Kind != rule.Conversion.Kind))
            {
                conversionRows.Add(new ConversionRow(ConversionRow.TitleOf(rule.Conversion.Kind)));
            }
            conversionRows.Add(new ConversionRow(rule, this));
        }
        filling = false;
        conversionList.SelectedItem = conversionRows.First(delegate(ConversionRow row) { return row.IsConversion; });
        conversionList.ScrollIntoView(conversionRows[0]);
    }

    // Selects it, too, so that a problem with its programs can be seen.
    void IConversionEditor.Switched(ConversionRow row)
    {
        conversionList.SelectedItem = row;
        Edited();
    }

    // Every program first, and those that are not on this computer last.
    string IConversionEditor.Describe(List<ProgramEntry> programs)
    {
        string found = string.Join(", ", NamesOf(programs, false)), apart = string.Join(", ", NamesOf(programs, true));
        return found == "" && apart == "" ? "Nowhere" : apart == "" ? found
            : found == "" ? "Not found: " + apart : found + " \u00B7 not found: " + apart;
    }

    // Short enough not to be cut off in the middle of a name.
    string IConversionEditor.Summarize(List<ProgramEntry> programs)
    {
        List<string> names = NamesOf(programs, false);
        return programs.Count == 0 ? "Nowhere" : names.Count == 0 ? "Programs not found" : names.Count <= 3 ? string.Join(", ", names)
            : names[0] + ", " + names[1] + " + " + (names.Count - 2) + " more";
    }

    List<string> NamesOf(List<ProgramEntry> programs, bool areMissing)
    {
        var all = new List<ProgramEntry> { ProgramEntry.Any };
        all.AddRange(draft.Programs);
        all.Add(ProgramEntry.Unknown);
        return all.FindAll(delegate(ProgramEntry p) { return programs.Contains(p) && missing.Contains(p) == areMissing; })
            .ConvertAll(delegate(ProgramEntry p) { return SettingsRow.NameOf(p).Trim(); });
    }

    // Whether the only possible program is chosen already, such as Explorer for a file that is created.
    bool IConversionEditor.HasFixedTarget(Rule rule)
    {
        List<ProgramEntry> possible = draft.Programs.FindAll(rule.Conversion.CanPasteIn);
        if (rule.Conversion.CanPasteIn(ProgramEntry.Any))
        {
            possible.Add(ProgramEntry.Any);
        }
        return possible.Count == 1 && rule.To.Count == 1 && rule.To[0] == possible[0];
    }

    void IConversionEditor.ChangePrograms(ConversionRow row, bool from, FrameworkElement anchor)
    {
        conversionList.SelectedItem = row;
        programChoices = CreateChoices(row.Rule, from ? row.Rule.From : row.Rule.To, from);
        ItemsControl list = Find<ItemsControl>("choiceList");
        list.ItemsSource = programChoices;
        choicePopup.PlacementTarget = anchor;
        choicePopup.IsOpen = true;
        AutomationProperties.SetName(list, from ? "Copied in" : "Pasted in");
        Window.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(delegate
        {
            list.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
        }));
    }

    List<ProgramChoice> CreateChoices(Rule rule, List<ProgramEntry> chosen, bool from)
    {
        var programs = new List<ProgramEntry> { ProgramEntry.Any };
        programs.AddRange(draft.Programs.Where(delegate(ProgramEntry p) { return !missing.Contains(p); }));
        if (from)
        {
            programs.Add(ProgramEntry.Unknown);
        }
        programs.AddRange(draft.Programs.Where(missing.Contains));

        var choices = new List<ProgramChoice>();
        Action changed = delegate
        {
            choices.ForEach(delegate(ProgramChoice choice) { choice.Update(); });
            Edited();
        };
        foreach (ProgramEntry program in programs)
        {
            string obstacle = from || rule.Conversion.CanPasteIn(program) ? "" : "Files can only be pasted in Explorer.";
            choices.Add(new ProgramChoice(program, chosen, obstacle, missing.Contains(program), changed));
        }
        return choices;
    }

    // The row next to it, or null. Only conversions to files have an order.
    ConversionRow Neighbor(ConversionRow row, int direction)
    {
        if (!row.ToFile)
        {
            return null;
        }
        int index = conversionRows.IndexOf(row) + direction;
        if (index < 0 || index >= conversionRows.Count)
        {
            return null;
        }
        ConversionRow other = conversionRows[index];
        return other.IsConversion && other.ToFile == row.ToFile ? other : null;
    }

    bool IConversionEditor.CanMove(ConversionRow row, int direction)
    {
        return Neighbor(row, direction) != null;
    }

    void IConversionEditor.Move(ConversionRow row, int direction)
    {
        ConversionRow other = Neighbor(row, direction);
        if (other != null)
        {
            MoveTo(row, other);
            conversionList.SelectedItem = row;
            conversionList.ScrollIntoView(row);
            var item = conversionList.ItemContainerGenerator.ContainerFromItem(row) as ListBoxItem;
            if (item != null && conversionList.IsKeyboardFocusWithin)
            {
                item.Focus();
            }
        }
    }

    // Puts the conversion where the other one is, among the conversions of the same direction.
    void MoveTo(ConversionRow row, ConversionRow target)
    {
        List<int> places = new List<int>();
        for (int i = 0; i < draft.Rules.Count; i++)
        {
            if ((draft.Rules[i].Conversion is ClipboardToFile) == row.ToFile)
            {
                places.Add(i);
            }
        }
        List<Rule> order = places.ConvertAll(delegate(int i) { return draft.Rules[i]; });
        int to = order.IndexOf(target.Rule);
        order.Remove(row.Rule);
        order.Insert(to, row.Rule);
        for (int i = 0; i < places.Count; i++)
        {
            draft.Rules[places[i]] = order[i];
        }
        conversionRows.Move(conversionRows.IndexOf(row), conversionRows.IndexOf(target));
        Edited();
    }

    // The row follows the mouse while it is dragged, within the conversions of its direction. Only dropping it keeps the order.
    void AddDragging()
    {
        conversionList.PreviewMouseLeftButtonDown += delegate(object sender, MouseButtonEventArgs e)
        {
            dragRow = null;
            var source = e.OriginalSource as DependencyObject;
            if (Ancestor<ButtonBase>(source) == null)
            {
                ListBoxItem item = Ancestor<ListBoxItem>(source);
                var row = item == null ? null : item.DataContext as ConversionRow;
                if (row != null && row.ToFile)
                {
                    dragRow = row;
                    dragStart = e.GetPosition(conversionList);
                }
            }
        };
        conversionList.PreviewMouseMove += delegate(object sender, MouseEventArgs e)
        {
            if (dragRow == null || e.LeftButton != MouseButtonState.Pressed)
            {
                return;
            }
            Vector distance = e.GetPosition(conversionList) - dragStart;
            if (Math.Abs(distance.X) < SystemParameters.MinimumHorizontalDragDistance
                && Math.Abs(distance.Y) < SystemParameters.MinimumVerticalDragDistance)
            {
                return;
            }
            ConversionRow row = dragRow;
            dragRow = lastTarget = null;
            List<Rule> order = draft.Rules.ToList();
            if (DragDrop.DoDragDrop(conversionList, row, DragDropEffects.Move) == DragDropEffects.None)
            {
                RestoreOrder(order); // Canceled with Escape, or dropped somewhere else
            }
            conversionList.SelectedItem = row;
        };
        conversionList.DragOver += delegate(object sender, DragEventArgs e)
        {
            var row = e.Data.GetData(typeof(ConversionRow)) as ConversionRow;
            ListBoxItem item = Ancestor<ListBoxItem>(e.OriginalSource as DependencyObject);
            var target = item == null ? null : item.DataContext as ConversionRow;
            e.Effects = row != null && conversionRows.Contains(row) ? DragDropEffects.Move : DragDropEffects.None;
            if (row != null && target != null && target.IsConversion && target.ToFile == row.ToFile && conversionRows.Contains(row))
            {
                if (target == row)
                {
                    lastTarget = null;
                }
                else if (target != lastTarget)
                {
                    lastTarget = target;
                    MoveTo(row, target);
                }
            }
            e.Handled = true;
        };
        conversionList.Drop += delegate(object sender, DragEventArgs e) { e.Handled = true; };
    }

    internal void RestoreOrder(List<Rule> order)
    {
        if (draft.Rules.SequenceEqual(order))
        {
            return;
        }
        draft.Rules.Clear();
        draft.Rules.AddRange(order);
        List<ConversionRow> rows = conversionRows.OrderBy(delegate(ConversionRow r) { return order.IndexOf(r.Rule); }).ToList();
        for (int i = 0; i < rows.Count; i++)
        {
            conversionRows.Move(conversionRows.IndexOf(rows[i]), i);
        }
        Edited();
    }

    static T Ancestor<T>(DependencyObject element) where T : DependencyObject
    {
        while (element != null && !(element is T))
        {
            element = element is Visual ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element);
        }
        return (T)element;
    }

    // ---- The names of new files ------------------------------------------------------------------------

    void AddFileNames()
    {
        nameTemplate.TextChanged += delegate
        {
            if (!filling)
            {
                draft.NameTemplate = nameTemplate.Text;
                Edited();
            }
        };
        var choices = new List<PlaceholderChoice>();
        foreach (string[] placeholder in new[]
        {
            new[] { "{type}", "Kind of content, such as Image or Table" }, new[] { "{date}", "2026-12-31" }, new[] { "{time}", "23-59-59" },
            new[] { "{program}", "Where it was copied, such as Word" }, new[] { "{text}", "Beginning of the copied text, if there is any" },
            new[] { "{folder}", "Folder in which it is saved" }, new[] { "{n}", "Number that is not used yet: 1, 2, 3" }
        })
        {
            string text = placeholder[0];
            choices.Add(new PlaceholderChoice(text, placeholder[1], delegate { InsertPlaceholder(text); }));
        }
        choices.Add(new PlaceholderChoice("Default", FileNames.Default, delegate
        {
            placeholderPopup.IsOpen = false;
            nameTemplate.Text = FileNames.Default;
            nameTemplate.CaretIndex = nameTemplate.Text.Length;
        }));
        ItemsControl list = Find<ItemsControl>("placeholderList");
        list.ItemsSource = choices;
        Find<Button>("insertPlaceholder").Click += delegate
        {
            placeholderPopup.IsOpen = true;
            Window.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(delegate
            {
                list.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
            }));
        };
        placeholderPopup.Closed += delegate { if (nameTemplate.IsVisible) nameTemplate.Focus(); };
        placeholderPopup.PreviewKeyDown += delegate(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                placeholderPopup.IsOpen = false;
                e.Handled = true;
            }
        };
    }

    // In place of the selected text, and apart from the words and placeholders beside it
    void InsertPlaceholder(string text)
    {
        placeholderPopup.IsOpen = false;
        string all = nameTemplate.Text;
        int start = nameTemplate.SelectionStart, end = start + nameTemplate.SelectionLength;
        string before = start > 0 && (all[start - 1] == '}' || char.IsLetterOrDigit(all[start - 1])) ? " " : "",
            after = end < all.Length && (all[end] == '{' || char.IsLetterOrDigit(all[end])) ? " " : "";
        nameTemplate.SelectedText = before + text + after;
        nameTemplate.CaretIndex = start + before.Length + text.Length;
    }

    // An example for the selected conversion, or what is wrong with the name
    void RefreshName()
    {
        var row = conversionList.SelectedItem as ConversionRow;
        if (row == null || !row.ToFile)
        {
            return;
        }
        var example = Find<TextBlock>("nameExample");
        string problem = FileNames.Problem(draft.NameTemplate);
        if (problem == "")
        {
            var conversion = (ClipboardToFile)row.Rule.Conversion;
            ProgramEntry program = row.Rule.From.Find(delegate(ProgramEntry p) { return !IsSpecial(p) && !missing.Contains(p); });
            var parts = new NameParts
            {
                Type = conversion.FileName, Program = program == null ? "Word" : program.Name, Folder = "Documents",
                Text = conversion.WithText ? "Notes on the plan" : "" // Without text on the clipboard, there is none.
            };
            example.Text = "Example: " + FileNames.Fill(draft.NameTemplate.Trim(), parts, new HashSet<string>(),
                FileNames.Extensions(new List<ClipboardToFile> { conversion }))
                + conversion.Extension;
        }
        else
        {
            example.Text = problem;
        }
        example.ToolTip = example.Text;
        example.SetResourceReference(TextBlock.ForegroundProperty, problem == "" ? "SubtleText" : "ErrorText");
    }

    // ---- Programs --------------------------------------------------------------------------------------

    // Fills the page of a program.
    void ShowProgram(ProgramEntry program)
    {
        bool special = IsSpecial(program);
        filling = true;
        programName.Text = special ? "" : program.Name;
        filling = false;
        programName.Visibility = special ? Visibility.Collapsed : Visibility.Visible;
        Find<TextBlock>("programTitle").Visibility = special ? Visibility.Visible : Visibility.Collapsed;
        Find<TextBlock>("programTitle").Text = SettingsRow.NameOf(program);
        Find<StackPanel>("programActions").Visibility = special ? Visibility.Collapsed : Visibility.Visible;
        executables.Visibility = special ? Visibility.Collapsed : Visibility.Visible;
        executables.IsExpanded = !special && program.Executables.Count == 0;
        Find<ScrollViewer>("programPage").ScrollToTop();
        ShowExecutables(null);
        ShowRuleChoices(program);
    }

    // Every conversion that is possible for the program, by its role: what is copied in the program and saved as
    // a file, what is pasted into it, and for file managers and Explorer the files copied or saved in it. What is
    // ticked, or ticked in the default settings, is shown; the rest is under More conversions. What is chosen for
    // every program is only named. The rows stay where they are until the page is shown again.
    void ShowRuleChoices(ProgramEntry program)
    {
        ruleChoices = new List<RuleChoice>();
        roleSections = new List<RoleSection>();
        var shown = new List<RoleSection>();
        var more = new List<RoleSection>();
        Settings defaults = Settings.Defaults();
        Action changed = delegate
        {
            ruleChoices.ForEach(delegate(RuleChoice choice) { choice.Update(); });
            Edited();
        };
        // The roles as pairs of direction and list. For a program with Explorer, its files come first.
        var roles = new List<Tuple<bool, bool>>
        {
            Tuple.Create(true, true), Tuple.Create(false, false), Tuple.Create(false, true), Tuple.Create(true, false)
        };
        if (program.IncludesExplorer)
        {
            roles.Reverse();
        }

        foreach (Tuple<bool, bool> role in roles)
        {
            bool toFile = role.Item1, from = role.Item2;
            var usual = new RoleSection(toFile, from, false);
            var other = new RoleSection(toFile, from, true);
            var shared = new List<string>();
            IEnumerable<Rule> rules = draft.Rules.Where(delegate(Rule rule) { return (rule.Conversion is ClipboardToFile) == toFile; });
            if (!toFile)
            {
                rules = rules.OrderBy(delegate(Rule rule) { return rule.Conversion.Kind; });
            }
            foreach (Rule rule in rules)
            {
                List<ProgramEntry> chosen = from ? rule.From : rule.To;
                bool possible = from || rule.Conversion.CanPasteIn(program);
                if (!possible && !chosen.Contains(program))
                {
                    continue;
                }
                var choice = new RuleChoice(rule, program, from, possible, changed);
                if (choice.IsCovered)
                {
                    shared.Add(rule.Conversion.Name + (rule.Active ? "" : " (off)"));
                    continue;
                }
                (choice.IsChosen || IsUsual(defaults, rule.Conversion, program, from) ? usual : other).Choices.Add(choice);
                ruleChoices.Add(choice);
            }
            usual.Shared = shared.Count == 0 ? "" : "Also, as for every program: " + string.Join(", ", shared) + ".";
            if (usual.Choices.Count > 0 || shared.Count > 0)
            {
                shown.Add(usual);
            }
            if (other.Choices.Count > 0)
            {
                more.Add(other);
            }
        }
        roleSections.AddRange(shown);
        roleSections.AddRange(more);
        ShowRuleHeadings(program);
        Find<ItemsControl>("roleList").ItemsSource = shown;
        Find<ItemsControl>("moreList").ItemsSource = more;
        var expander = Find<Expander>("moreConversions");
        expander.Visibility = more.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        // Open for a program with nothing of its own yet, such as a new one.
        expander.IsExpanded = !shown.Exists(delegate(RoleSection section) { return section.Choices.Count > 0; });
    }

    // Whether the default settings choose the conversion for this program, under this or another name.
    static bool IsUsual(Settings defaults, Conversion conversion, ProgramEntry program, bool from)
    {
        Rule rule = defaults.Rules.Find(delegate(Rule r) { return r.Conversion.Name == conversion.Name; });
        return (from ? rule.From : rule.To).Exists(delegate(ProgramEntry p) { return p == program || p.Overlaps(program); });
    }

    void ShowRuleHeadings(ProgramEntry program)
    {
        string name = program == ProgramEntry.Any ? "any program" : program == ProgramEntry.Unknown ? "an unknown program"
            : SettingsRow.NameOf(program).Trim();
        foreach (RoleSection section in roleSections)
        {
            section.Heading = section.IsMore
                ? (section.ToFile
                    ? (section.From ? "More formats for saving what is copied in " + name : "More files that can be saved in " + name)
                    : (section.From ? "More files copied in " + name + ", for other programs" : "More files that can be pasted in " + name))
                : section.ToFile
                ? (section.From ? PageRow.TitleOf(true) + ": copied in " + name : "Files saved in " + name)
                : (section.From ? "Files copied in " + name + ", pasted into other programs" : PageRow.TitleOf(false) + ": pasted in " + name);
            section.Update();
        }
    }

    void RefreshProgram()
    {
        PageRow page = SelectedPage;
        if (page == null || page.Kind != PageKind.Program)
        {
            return;
        }
        ProgramEntry program = page.Program;
        ShowRuleHeadings(program);
        Find<TextBlock>("programHint").Text = program == ProgramEntry.Any
            ? "What is chosen here applies to every program, also to those that are not in the list."
            : program == ProgramEntry.Unknown
            ? "Windows doesn't know which program copied something, for example because it has been closed since."
            : program.Executables.Count > 0 && !program.Executables.Exists(delegate(Executable e) { return e.Enabled; })
            ? "All executables are off, so conversions ignore this program." : "";
        Find<TextBlock>("programHint").SetResourceReference(TextBlock.ForegroundProperty, IsSpecial(program) ? "SubtleText" : "WarningText");
        if (IsSpecial(program))
        {
            SetProblem("nameProblem", "");
            return;
        }

        SetProblem("nameProblem", program.NameProblem(draft.Programs));
        SetProblem("executablesProblem", program.ExecutablesProblem());
        findSimilar.IsEnabled = program.Executables.Count > 0 && searching == null;
        findSimilar.Content = searching == null ? "Find similar\u2026" : "Searching\u2026";
        // A single _ in the header would be taken as the mark of an access key.
        executables.Header = "Executables: " + (program.Executables.Count == 0 ? "none yet"
            : string.Join(", ", program.Executables.ConvertAll(delegate(Executable e) { return e.FileName; })
                .Distinct(StringComparer.OrdinalIgnoreCase)).Replace("_", "__"));
        if (program.Problems(draft.Programs).Exists(delegate(string problem) { return problem != program.NameProblem(draft.Programs); }))
        {
            executables.IsExpanded = true; // So that the problem can be seen.
        }

        foreach (ExecutableRow row in executableList.Items)
        {
            row.Update();
        }
        Executable executable = SelectedExecutable;
        Find<StackPanel>("executableEditor").Visibility = executable == null ? Visibility.Collapsed : Visibility.Visible;
        Find<Button>("removeExecutable").IsEnabled = executable != null;
        SetProblem("versionProblem", executable == null ? "" : executable.VersionProblem());
        if (executable != null)
        {
            anyFolder.IsChecked = executable.Folder == "";
            // Without a known folder, there is nothing to go back to.
            anyFolder.IsEnabled = executable.Folder != "" || folders.ContainsKey(executable);
        }
    }

    List<string> UsersOf(ProgramEntry program)
    {
        return draft.Rules.FindAll(delegate(Rule rule) { return rule.From.Contains(program) || rule.To.Contains(program); })
            .ConvertAll(delegate(Rule rule) { return rule.Conversion.Name; });
    }

    // The name and the executables are shown on all pages.
    void ProgramEdited()
    {
        Edited();
    }

    // First the choice of the programs, then the page of the new one.
    void ChooseNewPrograms()
    {
        List<FoundExecutable> running = ProgramFinder.Running();
        running.RemoveAll(delegate(FoundExecutable found)
        {
            return found.Path.Equals(Program.ExePath, StringComparison.OrdinalIgnoreCase)
                || draft.Programs.Exists(delegate(ProgramEntry p) { return IsCovered(p, found); });
        });
        AddPrograms(ExecutablePicker.Show(Window, "Which program do you want to add?",
            (running.Count == 0 ? "No other program has a window open now. Choose one with Browse."
                : "These programs have a window open now and are not in the list yet. Choose others with Browse.")
                + " Nothing changes until you save.", running, delegate(Window owner)
            {
                bool others;
                List<FoundExecutable> files = ChooseFiles(owner, "Choose the program", "", out others)
                    .ConvertAll(delegate(string file) { return ProgramFinder.Describe(file, true); });
                if (others)
                {
                    ShowMessage("Some files were not added, because they are not programs.");
                }
                return files;
            }));
    }

    // One program for each file name, such as Rhino.exe in two folders.
    internal void AddPrograms(List<string> files)
    {
        var added = new List<ProgramEntry>();
        foreach (IGrouping<string, string> group in files.GroupBy(new Func<string, string>(System.IO.Path.GetFileName), StringComparer.OrdinalIgnoreCase))
        {
            var program = new ProgramEntry { Name = NewProgram };
            Insert(program, added.LastOrDefault() ?? SelectedProgram);
            AddFilesTo(program, group.ToList());
            added.Add(program);
        }
        if (added.Count > 0)
        {
            ShowAdded(added[0]);
        }
        if (added.Count == 1 && Window.IsLoaded)
        {
            FindSimilar(false);
        }
    }

    void AddProgram(ProgramEntry program)
    {
        Insert(program, SelectedProgram);
        ShowAdded(program);
    }

    // At the end if previous is null
    void Insert(ProgramEntry program, ProgramEntry previous)
    {
        program.MakeNameUnique(draft.Programs);
        draft.Programs.Insert(previous == null ? draft.Programs.Count : draft.Programs.IndexOf(previous) + 1, program);
    }

    // Selects its name for typing.
    void ShowAdded(ProgramEntry program)
    {
        ShowPages(PageKind.Program, program);
        Edited();
        pageList.ScrollIntoView(pageList.SelectedItem);
        programName.Focus();
        programName.SelectAll();
    }

    void DeleteProgram()
    {
        ProgramEntry program = SelectedProgram;
        List<string> users = UsersOf(program);
        if (!Question.Ask(new WindowInteropHelper(Window).Handle, "Delete \"" + program.Name.Trim() + "\"?",
            (users.Count == 0 ? "No conversion uses it." : "It's also removed from: " + string.Join(", ", users) + ".")
                + " Nothing changes until you save.", "Delete", "Keep"))
        {
            return;
        }
        // The one that follows in the sidebar, or the last one
        List<ProgramEntry> shown = draft.Programs.FindAll(delegate(ProgramEntry p) { return p == program || !missing.Contains(p); });
        int index = shown.IndexOf(program);
        shown.Remove(program);
        draft.Programs.Remove(program);
        foreach (Rule rule in draft.Rules)
        {
            rule.From.Remove(program);
            rule.To.Remove(program);
        }
        ShowPages(PageKind.PasteToFile, shown.Count == 0 ? null : shown[Math.Min(index, shown.Count - 1)]);
        Edited();
    }

    // ---- Executables -----------------------------------------------------------------------------------

    Executable SelectedExecutable
    {
        get { return executableList.SelectedItem == null ? null : ((ExecutableRow)executableList.SelectedItem).Executable; }
    }

    void ShowExecutables(Executable select)
    {
        ProgramEntry program = SelectedProgram;
        List<Executable> list = program == null ? new List<Executable>() : program.Executables;
        List<ExecutableRow> rows = list.ConvertAll(delegate(Executable e) { return new ExecutableRow(e, ProgramEdited); });
        filling = true;
        executableList.ItemsSource = rows;
        filling = false;
        executableList.SelectedItem = rows.Find(delegate(ExecutableRow row) { return row.Executable == select; }) ?? rows.FirstOrDefault();
        ShowExecutable();
    }

    void ShowExecutable()
    {
        if (filling)
        {
            return;
        }
        filling = true;
        executableVersion.Text = SelectedExecutable == null ? "" : SelectedExecutable.Version;
        filling = false;
        RefreshProgram();
    }

    void AddFiles()
    {
        bool others;
        List<string> files = ChooseFiles(Window, "Choose the executables of " + SelectedProgram.Name.Trim(),
            SelectedExecutable == null ? "" : SelectedExecutable.Folder, out others);
        AddExecutables(SelectedProgram, files);
        if (files.Count > 0)
        {
            FindSimilar(false);
        }
        if (others)
        {
            ShowMessage("Some files were not added, because they are not programs.");
        }
    }

    // others tells whether some of the chosen files are something else than programs.
    static List<string> ChooseFiles(Window owner, string title, string folder, out bool others)
    {
        var dialog = new OpenFileDialog
        {
            Title = title, Filter = "Programs and shortcuts (*.exe, *.lnk)|*.exe;*.lnk", Multiselect = true, CheckFileExists = true,
            InitialDirectory = folder != "" ? folder : Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)
        };
        bool chosen = dialog.ShowDialog(owner) == true;
        // Shortcuts come back as the files they point to.
        List<string> files = chosen ? dialog.FileNames.Where(Executable.IsFullPath).ToList() : new List<string>();
        others = chosen && files.Count < dialog.FileNames.Length;
        return files;
    }

    void ShowMessage(string text)
    {
        message = text;
        messageIsProblem = false;
        Refresh();
    }

    void ShowProblem(string text)
    {
        message = text;
        messageIsProblem = true;
        Refresh();
    }

    void AddRunning()
    {
        ProgramEntry program = SelectedProgram;
        List<FoundExecutable> running = ProgramFinder.Running();
        running.RemoveAll(delegate(FoundExecutable found) { return IsCovered(program, found); });
        MarkUsed(program, running);
        if (running.Count == 0)
        {
            ShowMessage("No other running programs found.");
            return;
        }
        AddExecutables(program, ExecutablePicker.Show(Window, "Which running programs belong to \"" + program.Name.Trim() + "\"?",
            "These programs have a window open now. Nothing changes until you save.", running));
    }

    static bool IsCovered(ProgramEntry program, FoundExecutable found)
    {
        return program.Executables.Exists(delegate(Executable e) { return e.Covers(found.Path); });
    }

    // Files of another program are probably separate on purpose, such as Rhino 8 and Rhino 9.
    internal void MarkUsed(ProgramEntry program, List<FoundExecutable> files)
    {
        foreach (FoundExecutable found in files)
        {
            ProgramEntry other = draft.Programs.Find(delegate(ProgramEntry p) { return p != program && IsCovered(p, found); });
            if (other != null)
            {
                found.Recommended = false;
                found.Reason += (found.Reason == "" ? "" : " \u00B7 ") + "already in \"" + other.Name.Trim() + "\"";
            }
        }
    }

    // If the user has not asked for it, it only speaks up if it is likely to have found something useful.
    void FindSimilar(bool asked)
    {
        CancelSearch();
        ProgramEntry program = SelectedProgram;
        List<Executable> chosen = program.Executables.ConvertAll(delegate(Executable e) { return e.Copy(); });
        var search = new CancellationTokenSource();
        CancellationToken token = search.Token;
        searching = search;
        Edited();

        // A drive that does not answer could make it take very long.
        var limit = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
        limit.Tick += delegate
        {
            limit.Stop();
            if (searching == search)
            {
                CancelSearch();
                ShowMessage("The search timed out. Pending results will be ignored.");
            }
        };
        limit.Start();

        var thread = new Thread(delegate()
        {
            var found = new List<FoundExecutable>();
            string error = "";
            try
            {
                found = ProgramFinder.Similar(chosen, token);
            }
            catch (Exception e)
            {
                error = e.Message;
            }
            if (token.IsCancellationRequested) return;
            Window.Dispatcher.BeginInvoke(new Action(delegate
            {
                limit.Stop();
                if (searching == search)
                {
                    searching = null;
                    search.Dispose();
                    RefreshProgram();
                    OfferSimilar(program, found, asked, error);
                }
            }));
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
    }

    void CancelSearch()
    {
        if (searching != null)
        {
            searching.Cancel();
            searching.Dispose();
            searching = null;
        }
    }

    void OfferSimilar(ProgramEntry program, List<FoundExecutable> found, bool asked, string error)
    {
        // Not if the user has gone on to another page or opened another dialog, which disables the window.
        if (SelectedProgram != program || !IsWindowEnabled(new WindowInteropHelper(Window).Handle))
        {
            return;
        }
        found.RemoveAll(delegate(FoundExecutable f) { return IsCovered(program, f); });
        MarkUsed(program, found);
        if (asked && found.Count == 0)
        {
            ShowMessage(error == "" ? "No similar programs found." : "The search for similar programs failed. " + error);
        }
        else if (asked || found.Exists(delegate(FoundExecutable f) { return f.Recommended; }))
        {
            AddExecutables(program, ExecutablePicker.Show(Window, "Include similar programs in \"" + program.Name.Trim() + "\"?",
                "Files with the same name are already ticked, unless another program uses them. Nothing changes until you save.",
                found));
        }
    }

    // To the program whose page is shown
    internal void AddExecutables(ProgramEntry program, List<string> files)
    {
        bool isFirst = program.Executables.Count == 0;
        Executable last = AddFilesTo(program, files);
        if (last == null)
        {
            return;
        }
        filling = true;
        programName.Text = program.Name;
        filling = false;
        ShowExecutables(last);
        if (isFirst)
        {
            ShowRuleChoices(program); // What is usual for it is known only now.
        }
        ProgramEdited();
    }

    // Returns the last one added, or null if the program has them all.
    Executable AddFilesTo(ProgramEntry program, List<string> files)
    {
        bool isFirst = program.Executables.Count == 0;
        Executable last = null;
        foreach (string file in files)
        {
            Executable executable = Executable.FromText(file);
            if (program.Executables.Exists(delegate(Executable e) { return e.Covers(file); }))
            {
                continue;
            }
            if (ProgramFinder.FolderChangesWithUpdates(file))
            {
                folders[executable] = executable.Folder;
                executable.Folder = "";
            }
            program.Executables.Add(executable);
            last = executable;
        }
        if (installed != null)
        {
            installed.UnionWith(files);
        }
        // A new program is named after its first file.
        if (last != null && isFirst && Regex.IsMatch(program.Name, @"^New program( [0-9]+)?$"))
        {
            string name = Regex.Replace(ProgramFinder.Title(files[0]), @"[,=#\[\]]", " ").Trim();
            program.Name = name != "" ? name : System.IO.Path.GetFileNameWithoutExtension(files[0]);
            program.MakeNameUnique(draft.Programs);
        }
        return last;
    }

    void RemoveExecutable()
    {
        if (SelectedExecutable == null)
        {
            return;
        }
        List<Executable> list = SelectedProgram.Executables;
        int index = list.IndexOf(SelectedExecutable);
        list.RemoveAt(index);
        ShowExecutables(list.Count == 0 ? null : list[Math.Min(index, list.Count - 1)]);
        ProgramEdited();
    }

    // ---- Hover help ------------------------------------------------------------------------------------

    void AddHelp()
    {
        SetHelp("backgroundOn", "Turns the background program on or off, now and at every sign-in.");
        SetHelp("showInMenu", "Shows or hides Paste as file when you right-click a folder, an empty area in one, or the desktop.");
        SetHelp("checkForUpdates", "Asks GitHub once a day whether there is a new version, while the background program runs or when this window opens. Nothing about you is sent.");
        SetHelp("installUpdates", "Installs a new version without asking, once these settings are closed and nothing is being pasted.");
        SetHelp("installUpdate", "Downloads the new version, checks it and restarts CopyPasteFile. Your settings are kept.");
        SetHelp("skipVersion", "Doesn't offer this version again, only newer ones.");
        SetHelp("uninstall", "Removes CopyPasteFile. It asks first, and whether to delete your settings, too.");
        SetHelp("showMissing", "Shows or hides the programs of the settings that Windows doesn't find on this computer. They stay in the settings.");
        SetHelp("pageList", "Paste to file and Copy from file show the conversions of each direction, the page of a program what happens with it.");
        SetHelp("appPages", "App has the menu entry, the background program, the updates, the installation and the settings file. About has the version and the license.");
        SetHelp("addProgram", "Choose a program that is running, or its file. Its page then shows what is possible with it.");
        SetHelp("duplicateProgram", "Adds a copy, for example for another version of the same program.");
        SetHelp("deleteProgram", "Deletes the program and removes it from the conversions.");
        SetHelp("programName", "The name shown in the lists. You can choose any name.");
        SetHelp("addFiles", "Adds executables to this program. Choose one or more program files or shortcuts. Afterwards, similar programs are offered, such as other versions.");
        SetHelp("addRunning", "Choose from the programs that have a window open now.");
        SetHelp("findSimilar", "Looks for the same file in other folders, and for other programs of the same product. You choose which to add.");
        SetHelp("removeExecutable", "Removes the selected executable. To keep it but not use it, clear its check box.");
        SetHelp("anyFolder", "Covers every file with this name, also after an update to another folder. Can only be turned off for files that were chosen just now.");
        SetHelp("executableVersion", "Only this main version is used, such as 8 for Rhino 8. Leave it empty for all versions.");
        SetHelp("settingsPath", "Your settings are stored in this file. Without it, the defaults apply.");
        SetHelp("openFolder", "Opens the folder of the settings file in Explorer.");
        SetHelp("nameTemplate", "The name of every new file, without its extension. The parts in { } are replaced when you paste. You can still change the name of each file then.");
        SetHelp("insertPlaceholder", "Inserts a part that is replaced when you paste, such as the date or the program.");
        SetHelp("restoreDefaults", "Fills in the default file name, programs and conversions. Nothing changes until you save.");
        SetHelp("save", "Saves all changes (Ctrl+S). They apply at once.");
        SetHelp("cancel", "Closes the window. If there are unsaved changes, it asks first.");
    }

    void SetHelp(string name, string text)
    {
        var element = Find<FrameworkElement>(name);
        element.ToolTip = text;
        ToolTipService.SetInitialShowDelay(element, 400);
        ToolTipService.SetShowDuration(element, 60000);
        ToolTipService.SetShowOnDisabled(element, true);
        AutomationProperties.SetHelpText(element, text);
    }

    // ---- Helpers ---------------------------------------------------------------------------------------

    T Find<T>(string name) where T : class
    {
        var element = Window.FindName(name) as T;
        if (element == null)
        {
            throw new InvalidOperationException("SettingsWindow.xaml has no " + typeof(T).Name + " named " + name + ".");
        }
        return element;
    }

    // The program icon in all its sizes; see icons\make-icons.ps1.
    static IList<BitmapFrame> LoadIcon()
    {
        using (System.IO.Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("app.ico"))
        {
            return BitmapDecoder.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames;
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr FindWindow(string className, string title);

    [DllImport("user32.dll")]
    static extern bool IsWindowEnabled(IntPtr window);

    [DllImport("user32.dll")]
    static extern bool ShowWindow(IntPtr window, int command);

    [DllImport("user32.dll")]
    static extern bool SetForegroundWindow(IntPtr window);
}
