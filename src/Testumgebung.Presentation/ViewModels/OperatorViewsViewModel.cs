using System.Collections.ObjectModel;
using Testumgebung.Domain.Definitions;
using Testumgebung.Persistence;
using Testumgebung.Presentation.Mvvm;

namespace Testumgebung.Presentation.ViewModels;

public sealed class OperatorViewsViewModel : ObservableObject
{
    private readonly EditorViewModel _editor;
    private OperatorViewDefinition? _selected;
    private string _name = "";
    private string? _status;
    private TestDefinition Definition => _editor.Project.Definition;
    public ObservableCollection<OperatorViewDefinition> Views { get; }
    public IReadOnlyList<string> Names => ["", .. Views.Select(view => view.Name).Order(StringComparer.Ordinal)];
    public IReadOnlyList<OperatorViewFile> Files => Selected?.Files ?? [];
    public IReadOnlyList<OperatorViewDiagnostic> Diagnostics => Selected is null ? [] : OperatorViewValidation.Validate(Selected);
    public OperatorViewDefinition? Selected
    {
        get => _selected;
        set { if (SetProperty(ref _selected, value)) { Name = value?.Name ?? ""; OnPropertiesChanged(nameof(Files), nameof(Diagnostics)); } }
    }
    public string Name { get => _name; set => SetProperty(ref _name, value); }
    public string? Status { get => _status; private set => SetProperty(ref _status, value); }
    public string ProgramView
    {
        get => Names.FirstOrDefault(name => OperatorViewValidation.SameName(name, Definition.ProgramOperatorView)) ?? "";
        set
        {
            if (value is null) return; // A rebinding ItemsSource clears selection transiently; empty string is the explicit clear.
            var next = value.Length == 0 ? null : value;
            if (OperatorViewValidation.SameName(next, Definition.ProgramOperatorView)) return;
            Definition.ProgramOperatorView = next; _editor.MarkChanged(); OnPropertyChanged();
        }
    }
    public bool LiveData
    {
        get => Definition.ProgramOperatorViewLiveData;
        set { if (Definition.ProgramOperatorViewLiveData == value) return; Definition.ProgramOperatorViewLiveData = value; _editor.MarkChanged(); OnPropertyChanged(); }
    }
    public RelayCommand ImportCommand { get; }
    public RelayCommand ReplaceCommand { get; }
    public RelayCommand ExportCommand { get; }
    public RelayCommand RenameCommand { get; }
    public RelayCommand DeleteCommand { get; }

    public OperatorViewsViewModel(EditorViewModel editor)
    {
        _editor = editor;
        Views = new(Definition.OperatorViews);
        ImportCommand = new(() => ChooseFolder("Werkeransicht importieren", path => Import(path)));
        ReplaceCommand = new(() => ChooseFolder("Werkeransicht ersetzen", path => Replace(path)));
        ExportCommand = new(() => ChooseFolder("Werkeransicht exportieren – leeren Ordner wählen", path => Export(path)));
        RenameCommand = new(() => Act(Rename));
        DeleteCommand = new(() => Act(Delete));
    }

    private void ChooseFolder(string title, Action<string> action)
    {
        if (_editor.Dialogs?.OpenFolder(title) is { } directory) Act(() => action(directory));
    }

    private void Act(Action action)
    {
        try { action(); }
        catch (Exception ex) when (ex is ProjectFormatException or IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        { Status = ex.Message; }
    }

    public void Import(string directory)
    {
        var name = string.IsNullOrWhiteSpace(Name) ? Path.GetFileName(Path.TrimEndingDirectorySeparator(directory)) : Name.Trim();
        RequireUnique(name, null);
        var view = OperatorViewFolders.Import(name, directory);
        Definition.OperatorViews.Add(view); Views.Add(view);
        Changed(view, "Ansicht importiert.");
    }

    public void Replace(string directory)
    {
        var old = RequireSelected();
        var view = OperatorViewFolders.Import(old.Name, directory);
        ReplaceView(old, view);
        Changed(view, "Ansicht ersetzt.");
    }

    public void Export(string directory)
    {
        OperatorViewFolders.Export(RequireSelected(), directory);
        Status = "Ansicht exportiert.";
    }

    public void Rename()
    {
        var old = RequireSelected();
        var name = Name.Trim();
        RequireUnique(name, old);
        RejectUses(old);
        var view = old with { Name = name };
        ReplaceView(old, view);
        Changed(view, "Ansicht umbenannt.");
    }

    public void Delete()
    {
        var view = RequireSelected();
        RejectUses(view);
        Definition.OperatorViews.Remove(view); Views.Remove(view);
        Changed(null, "Ansicht entfernt.");
    }

    private OperatorViewDefinition RequireSelected() => Selected ?? throw new InvalidOperationException("Werkeransicht auswählen.");

    private void RequireUnique(string name, OperatorViewDefinition? except)
    {
        if (!OperatorViewValidation.ValidName(name)) throw new ArgumentException("Gültigen Namen eingeben.");
        if (Definition.OperatorViews.Any(view => !ReferenceEquals(view, except) && OperatorViewValidation.SameName(view.Name, name)))
            throw new InvalidOperationException($"Werkeransicht '{name}' existiert bereits.");
    }

    private void RejectUses(OperatorViewDefinition view)
    {
        var uses = OperatorViewValidation.Uses(Definition, view.Name);
        if (uses.Count > 0) throw new InvalidOperationException("Werkeransicht wird verwendet: " + string.Join(", ", uses));
    }

    private void ReplaceView(OperatorViewDefinition old, OperatorViewDefinition next)
    {
        Definition.OperatorViews[Definition.OperatorViews.IndexOf(old)] = next;
        Views[Views.IndexOf(old)] = next;
    }

    private void Changed(OperatorViewDefinition? selected, string message)
    {
        Selected = selected;
        Status = message;
        _editor.MarkStructureChanged();
        OnPropertiesChanged(nameof(Names), nameof(ProgramView), nameof(Diagnostics), nameof(Files));
    }
}
