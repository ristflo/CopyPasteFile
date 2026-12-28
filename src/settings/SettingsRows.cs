using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Input;

// ---- Rows shown in the lists; the layout refers to their public properties. ----------------------------

abstract class SettingsRow : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler PropertyChanged;

    internal void Update()
    {
        if (PropertyChanged != null)
        {
            PropertyChanged(this, new PropertyChangedEventArgs("")); // All properties
        }
    }

    // The name under which a program is shown.
    internal static string NameOf(ProgramEntry program)
    {
        return program == ProgramEntry.Any ? "Every program" : program == ProgramEntry.Unknown ? "Unknown program" : program.Name;
    }
}

// What a button in a row does; the layout binds the button to it.
class RowCommand : ICommand
{
    readonly Action<object> run;

    internal RowCommand(Action<object> run)
    {
        this.run = run;
    }

    public event EventHandler CanExecuteChanged { add { } remove { } }

    public bool CanExecute(object parameter)
    {
        return true;
    }

    public void Execute(object parameter)
    {
        run(parameter);
    }
}

// ---- The pages in the sidebar --------------------------------------------------------------------------

enum PageKind { PasteToFile, CopyFromFile, Program, App, About, Heading }

class PageRow : SettingsRow
{
    internal readonly PageKind Kind;
    internal readonly ProgramEntry Program; // Also Every program and Unknown program
    readonly string text;

    internal PageRow(PageKind kind, ProgramEntry program, string text)
    {
        Kind = kind;
        Program = program;
        this.text = text;
    }

    public string Name { get { return Kind == PageKind.Program ? NameOf(Program) : text; } }

    public string Glyph
    {
        get
        {
            return Kind == PageKind.PasteToFile ? "\uE77F" : Kind == PageKind.CopyFromFile ? "\uE8C8"
                : Kind == PageKind.App ? "\uE713" : Kind == PageKind.About ? "\uE946" : "";
        }
    }

    // The title of the page of the conversions of a direction
    internal static string TitleOf(bool toFile)
    {
        return toFile ? "Paste to file" : "Copy from file";
    }

    public bool IsPage { get { return Kind != PageKind.Heading; } }

    public bool IsHeading { get { return Kind == PageKind.Heading; } }

    public override string ToString()
    {
        return Name;
    }
}

// ---- The file name -------------------------------------------------------------------------------------

// A placeholder that can be inserted, or the default name.
class PlaceholderChoice : SettingsRow
{
    internal PlaceholderChoice(string text, string meaning, Action insert)
    {
        Text = text;
        Meaning = meaning;
        Insert = new RowCommand(delegate { insert(); });
    }

    public string Text { get; private set; }

    public string Meaning { get; private set; }

    public string Spoken { get { return Text + ", " + Meaning; } }

    public ICommand Insert { get; private set; }
}

// ---- The list of all conversions -----------------------------------------------------------------------

// What the rows of the list of conversions ask of the window.
interface IConversionEditor
{
    void Switched(ConversionRow row);
    void ChangePrograms(ConversionRow row, bool from, FrameworkElement anchor);
    void Move(ConversionRow row, int direction);
    bool CanMove(ConversionRow row, int direction);
    string Describe(List<ProgramEntry> programs);
    string Summarize(List<ProgramEntry> programs);
    bool HasFixedTarget(Rule rule);
}

// A conversion, or the heading above the conversions of one kind of content.
class ConversionRow : SettingsRow
{
    internal readonly Rule Rule; // Null for a heading
    readonly string heading;
    readonly IConversionEditor editor;

    internal ConversionRow(Rule rule, IConversionEditor editor)
    {
        Rule = rule;
        this.editor = editor;
        ChangeFrom = new RowCommand(delegate(object anchor) { editor.ChangePrograms(this, true, (FrameworkElement)anchor); });
        ChangeTo = new RowCommand(delegate(object anchor) { editor.ChangePrograms(this, false, (FrameworkElement)anchor); });
        MoveUp = new RowCommand(delegate { editor.Move(this, -1); });
        MoveDown = new RowCommand(delegate { editor.Move(this, 1); });
    }

    internal ConversionRow(string heading)
    {
        this.heading = heading;
    }

    internal static string TitleOf(ContentKind kind)
    {
        switch (kind)
        {
            case ContentKind.Pictures: return "Pictures";
            case ContentKind.Drawings: return "Drawings and 3D";
            case ContentKind.Tables: return "Tables";
            case ContentKind.FormattedText: return "Formatted text";
            case ContentKind.Equations: return "Equations";
            default: return "Text and links";
        }
    }

    public bool IsHeading { get { return Rule == null; } }

    public bool IsConversion { get { return Rule != null; } }

    public string Heading { get { return heading; } }

    internal bool ToFile { get { return Rule != null && Rule.Conversion is ClipboardToFile; } }

    public string Name { get { return Rule == null ? heading : Rule.Conversion.Name; } }

    public string Description { get { return Rule == null ? "" : Rule.Conversion.Description; } }

    public string Reads { get { return Rule == null ? "" : Rule.Conversion.Reads; } }

    public string Creates { get { return Rule == null ? "" : Rule.Conversion.Creates; } }

    public string Limits { get { return Rule == null ? "" : Rule.Conversion.Limits; } }

    public bool IsActive
    {
        get { return Rule != null && Rule.Active; }
        set
        {
            Rule.Active = value;
            editor.Switched(this);
        }
    }

    // Beside the name: the programs that matter most for the direction.
    public string FullSummary
    {
        get { return Rule == null ? "" : editor.Describe(ToFile ? Rule.From : Rule.To); }
    }

    public string Summary
    {
        get { return Rule == null ? "" : editor.Summarize(ToFile ? Rule.From : Rule.To); }
    }

    public Visibility MenuOnlyVisibility
    {
        get { return ToFile && ((ClipboardToFile)Rule.Conversion).MenuOnly ? Visibility.Visible : Visibility.Collapsed; }
    }

    // Hidden keeps the space, so that the rows of both pages line up.
    public Visibility OrderVisibility { get { return ToFile ? Visibility.Visible : Visibility.Hidden; } }

    public Visibility ArrowsVisibility { get { return ToFile ? Visibility.Visible : Visibility.Collapsed; } }

    public string CreatesLabel { get { return ToFile ? "Creates" : "Pastes"; } }

    public Visibility LimitsVisibility { get { return Limits == "" ? Visibility.Collapsed : Visibility.Visible; } }

    // A file is almost always copied in Explorer, so that is only shown if something else was chosen.
    public Visibility FromVisibility
    {
        get
        {
            return ToFile || Rule == null || Rule.From.Count != 1 || !Rule.From[0].IncludesExplorer
                ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    public string FromText { get { return Rule == null ? "" : editor.Describe(Rule.From); } }

    public string ToText { get { return Rule == null ? "" : editor.Describe(Rule.To); } }

    public string FromProblem { get { return Rule == null ? "" : Rule.FromProblem(); } }

    public string ToProblem { get { return Rule == null ? "" : Rule.ToProblem(); } }

    // Files are pasted in Explorer only, so there is usually nothing to say or change.
    public Visibility ToVisibility
    {
        get { return Rule != null && editor.HasFixedTarget(Rule) ? Visibility.Collapsed : Visibility.Visible; }
    }

    public bool CanMoveUp { get { return Rule != null && editor.CanMove(this, -1); } }

    public bool CanMoveDown { get { return Rule != null && editor.CanMove(this, 1); } }

    public ICommand ChangeFrom { get; private set; }

    public ICommand ChangeTo { get; private set; }

    public ICommand MoveUp { get; private set; }

    public ICommand MoveDown { get; private set; }

    // Read by screen readers
    public override string ToString()
    {
        return Rule == null ? heading : Name + (Rule.Active ? "" : ", off") + ", " + Summary;
    }
}

// ---- The page of a program -----------------------------------------------------------------------------

// Whether a program is in one of the lists of a conversion, as a check box on the page of the program.
class RuleChoice : SettingsRow
{
    internal readonly Rule Rule;
    readonly ProgramEntry program;
    readonly bool from, possible;
    readonly Action changed;

    internal RuleChoice(Rule rule, ProgramEntry program, bool from, bool possible, Action changed)
    {
        Rule = rule;
        this.program = program;
        this.from = from;
        this.possible = possible;
        this.changed = changed;
        TurnOn = new RowCommand(delegate
        {
            Rule.Active = true;
            changed();
        });
    }

    // Offered where the conversion is ticked but does nothing. It applies to all programs.
    public ICommand TurnOn { get; private set; }

    public Visibility TurnOnVisibility { get { return !Rule.Active && IsChosen ? Visibility.Visible : Visibility.Collapsed; } }

    public string TurnOnName { get { return "Turn on " + Name; } }

    List<ProgramEntry> Chosen { get { return from ? Rule.From : Rule.To; } }

    internal bool IsCovered
    {
        get { return program != ProgramEntry.Any && Chosen.Contains(ProgramEntry.Any); }
    }

    public string Name { get { return Rule.Conversion.Name; } }

    public bool IsChosen
    {
        get { return IsCovered || Chosen.Contains(program); }
        set
        {
            Chosen.Remove(program);
            if (value)
            {
                Chosen.Add(program);
            }
            changed();
        }
    }

    // One that is chosen can always be removed.
    public bool IsPossible
    {
        get { return !IsCovered && (possible || Chosen.Contains(program)); }
    }

    public string Note
    {
        get { return Rule.Active || IsChosen ? "" : "off"; }
    }

    public string Help
    {
        get
        {
            string note = !possible ? "Files can only be pasted in Explorer."
                : IsCovered ? "Included in \"Every program\". Change it there."
                : Rule.Active ? "" : "This conversion is off.";
            return Rule.Conversion.Description + (note == "" ? "" : "\n" + note);
        }
    }

    public override string ToString()
    {
        return Name + (Rule.Active ? "" : ", off");
    }
}

// The conversions in which a program takes part in one way, below a heading on its page.
class RoleSection : SettingsRow
{
    internal readonly bool ToFile, From;
    internal readonly bool IsMore; // Under More conversions
    readonly List<RuleChoice> choices = new List<RuleChoice>();

    internal RoleSection(bool toFile, bool from, bool isMore)
    {
        ToFile = toFile;
        From = from;
        IsMore = isMore;
        Shared = "";
    }

    public string Heading { get; set; }

    public List<RuleChoice> Choices { get { return choices; } }

    // Names those that are chosen for every program.
    public string Shared { get; set; }

    public Visibility SharedVisibility { get { return Shared == "" ? Visibility.Collapsed : Visibility.Visible; } }
}

class ExecutableRow : SettingsRow
{
    internal readonly Executable Executable;
    readonly Action changed;

    internal ExecutableRow(Executable executable, Action changed)
    {
        Executable = executable;
        this.changed = changed;
    }

    public string FileName { get { return Executable.FileName; } }

    public string Place
    {
        get
        {
            return (Executable.Folder == "" ? "Any folder" : Executable.Folder)
                + (Executable.Version == "" ? "" : " \u00B7 version " + Executable.Version);
        }
    }

    public string State
    {
        get
        {
            bool isMissing = Executable.Folder != "" && !ProgramFinder.IsOnServer(Executable.Folder) && !System.IO.File.Exists(Executable.FullPath);
            return isMissing ? "not found" : Executable.Enabled ? "" : "off";
        }
    }

    public string Help { get { return Executable.ToString(); } }

    public bool IsEnabled
    {
        get { return Executable.Enabled; }
        set
        {
            Executable.Enabled = value;
            changed();
        }
    }

    public override string ToString()
    {
        return FileName + ", " + Place + (State == "" ? "" : ", " + State);
    }
}

// A check box in the list of programs of a conversion, which opens below its "Change…" button.
class ProgramChoice : SettingsRow
{
    readonly ProgramEntry program;
    readonly List<ProgramEntry> chosen;
    readonly string obstacle;
    readonly bool isMissing; // Not on this computer
    readonly Action changed;

    internal ProgramChoice(ProgramEntry program, List<ProgramEntry> chosen, string obstacle, bool isMissing, Action changed)
    {
        this.isMissing = isMissing;
        this.program = program;
        this.chosen = chosen;
        this.obstacle = obstacle;
        this.changed = changed;
    }

    bool IsCovered
    {
        get { return program != ProgramEntry.Any && chosen.Contains(ProgramEntry.Any); }
    }

    public string Name { get { return NameOf(program) + (isMissing ? " (not found)" : ""); } }

    public bool IsChosen
    {
        get { return IsCovered || chosen.Contains(program); }
        set
        {
            chosen.Remove(program);
            if (value)
            {
                chosen.Add(program);
            }
            changed();
        }
    }

    // One that is chosen can always be removed.
    public bool IsPossible
    {
        get { return !IsCovered && (obstacle == "" || chosen.Contains(program)); }
    }

    public string Help
    {
        get
        {
            return obstacle != "" ? obstacle
                : IsCovered ? "Included in \"Every program\"."
                : program == ProgramEntry.Any ? "Includes programs that are not in this list."
                : program == ProgramEntry.Unknown ? "Windows doesn't know which program copied it, for example because it has been closed since."
                : string.Join("\n", program.Executables);
        }
    }

    public override string ToString()
    {
        return Name;
    }
}
