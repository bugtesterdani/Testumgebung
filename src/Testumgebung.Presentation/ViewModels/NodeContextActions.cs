using System.Windows.Input;
using Testumgebung.Presentation.Mvvm;

namespace Testumgebung.Presentation.ViewModels;

public enum NodeContextLocation { Baum, Grafik, Block, Debug }
public enum NodeInsertPosition { Danach, Davor, InGruppe }

/// <summary>Presentation-only menu entry; desktop adapters supply dialogs and clipboard services.</summary>
public sealed record NodeContextEntry(string Text, ICommand? Command = null, string Shortcut = "",
    IReadOnlyList<NodeContextEntry>? Children = null, bool IsSeparator = false)
{
    public bool Enabled => Command?.CanExecute(null) ?? Children?.Any(entry => entry.Enabled) == true;
    public static NodeContextEntry Separator { get; } = new("", IsSeparator: true);
}

public sealed record NodeContextServices(Func<bool> IsRunning, ICommand? ExecuteSelected = null,
    Action<NodeViewModel>? ShowHistory = null, Action<string>? CopyText = null, Action? NavigateToEditor = null);

/// <summary>One menu definition for every editor surface. Existing commands remain the authority for their actions.</summary>
public sealed class NodeContextActions
{
    private readonly EditorViewModel _editor;
    private readonly NodeViewModel _node;
    private readonly NodeContextLocation _location;
    private readonly NodeContextServices _services;

    private NodeContextActions(EditorViewModel editor, NodeViewModel node, NodeContextLocation location, NodeContextServices services)
    {
        _editor = editor;
        _node = node;
        _location = location;
        _services = services;
    }

    public static IReadOnlyList<NodeContextEntry> For(EditorViewModel editor, NodeViewModel node,
        NodeContextLocation location, NodeContextServices services)
    {
        if (!ReferenceEquals(editor.FindNode(node.Id), node)) return [];
        editor.SelectedNode = node;
        return new NodeContextActions(editor, node, location, services).Build();
    }

    private bool Current => ReferenceEquals(_editor.FindNode(_node.Id), _node) && ReferenceEquals(_editor.SelectedNode, _node);
    private bool CanEdit => Current && !_services.IsRunning();
    private bool Debug => _location == NodeContextLocation.Debug;

    private NodeContextEntry Existing(string text, ICommand command, bool changes = false, string shortcut = "", object? parameter = null)
        => new(text, new RelayCommand(() => command.Execute(parameter),
            () => (changes ? CanEdit : Current) && command.CanExecute(parameter)), shortcut);

    private NodeContextEntry Action(string text, Action action, Func<bool>? allowed = null, string shortcut = "")
        => new(text, new RelayCommand(action, () => Current && (allowed?.Invoke() ?? true)), shortcut);

    private IReadOnlyList<NodeContextEntry> Build()
    {
        var entries = new List<NodeContextEntry>();
        if (Debug) entries.Add(Existing("Kopieren", _editor.CopyCommand, shortcut: "Strg+C"));
        else AddEditing(entries);
        entries.Add(NodeContextEntry.Separator);
        if (!Debug) entries.Add(Existing("Aktiv / inaktiv", _editor.ToggleEnabledCommand, changes: true));
        entries.Add(Existing(_node.HasBreakpoint ? "Haltepunkt entfernen" : "Haltepunkt setzen",
            _editor.ToggleBreakpointCommand, shortcut: "F9", parameter: _node));
        if (!Debug && _services.ExecuteSelected is { } execute)
        {
            entries.Add(NodeContextEntry.Separator);
            entries.Add(Existing("Gezielt ausführen", execute));
        }
        entries.Add(NodeContextEntry.Separator);
        AddView(entries);
        entries.Add(NodeContextEntry.Separator);
        entries.Add(Action("ID kopieren", () => _services.CopyText?.Invoke(_node.Id), () => _services.CopyText is not null));
        entries.Add(Action("Ablaufpfad kopieren", () => _services.CopyText?.Invoke(PathOf(_node)), () => _services.CopyText is not null));
        if (!Debug)
        {
            entries.Add(NodeContextEntry.Separator);
            entries.Add(Existing("Löschen", _editor.DeleteCommand, changes: true, shortcut: "Entf"));
        }
        return entries;
    }

    private void AddEditing(List<NodeContextEntry> entries)
    {
        entries.Add(InsertMenu("Danach einfügen", NodeInsertPosition.Danach));
        entries.Add(InsertMenu("Davor einfügen", NodeInsertPosition.Davor));
        if (_node.IsGroup) entries.Add(InsertMenu("In Gruppe einfügen", NodeInsertPosition.InGruppe));
        entries.Add(NodeContextEntry.Separator);
        entries.Add(Existing("Ausschneiden", _editor.CutCommand, changes: true, shortcut: "Strg+X"));
        entries.Add(Existing("Kopieren", _editor.CopyCommand, shortcut: "Strg+C"));
        entries.Add(Existing("Einfügen", _editor.PasteCommand, changes: true, shortcut: "Strg+V"));
        entries.Add(Existing("Duplizieren", _editor.DuplicateCommand, changes: true, shortcut: "Strg+D"));
        entries.Add(NodeContextEntry.Separator);
        entries.Add(Existing("Nach oben", _editor.MoveUpCommand, changes: true));
        entries.Add(Existing("Nach unten", _editor.MoveDownCommand, changes: true));
        entries.Add(Existing("Einrücken", _editor.IndentCommand, changes: true));
        entries.Add(Existing("Ausrücken", _editor.OutdentCommand, changes: true));
    }

    private NodeContextEntry InsertMenu(string text, NodeInsertPosition position)
    {
        NodeContextEntry Item(PaletteItem item) => Action(item.DisplayName,
            () => Insert(item, position), () => CanEdit && TryPosition(position, out _, out _));
        var entries = new List<NodeContextEntry>
        {
            new("Zuletzt verwendet", Children: _editor.RecentPaletteItems.Select(Item).ToArray())
        };
        entries.AddRange(_editor.ContextPalette.Select(category =>
            new NodeContextEntry(category.Name, Children: category.Items.Select(Item).ToArray())));
        return new(text, Children: entries);
    }

    private bool TryPosition(NodeInsertPosition position, out NodeViewModel parent, out int index)
    {
        parent = null!;
        index = 0;
        if (position == NodeInsertPosition.InGruppe)
        {
            if (_node.Group is null) return false;
            parent = _node;
            index = parent.Group!.Children.Count;
            return _editor.CanInsertAt(parent, index);
        }
        if (_node.IsSection || _node.Parent?.Group is not { } group) return false;
        parent = _node.Parent;
        if (_node.IsExit)
        {
            if (position != NodeInsertPosition.Davor) return false;
            index = group.Children.Count;
        }
        else
        {
            index = group.Children.IndexOf(_node.Definition);
            if (index < 0) return false;
            if (position == NodeInsertPosition.Danach) index++;
        }
        return _editor.CanInsertAt(parent, index);
    }

    private void Insert(PaletteItem item, NodeInsertPosition position)
    {
        if (TryPosition(position, out var parent, out var index)) _editor.InsertAt(item, parent, index);
    }

    private void AddView(List<NodeContextEntry> entries)
    {
        if (Debug) entries.Add(Action("Im Ablaufeditor anzeigen", NavigateToEditor, () => _services.NavigateToEditor is not null));
        entries.Add(Action("Änderungshistorie", () => _services.ShowHistory?.Invoke(_node), () => _services.ShowHistory is not null));
        var showGraph = !_editor.GraphView && !_editor.VisualBlocks;
        entries.Add(Action(showGraph ? "In Grafikansicht anzeigen" : "In Baumansicht anzeigen", () => SelectView(showGraph)));
        if (_node.IsGroup)
        {
            entries.Add(Action("Alle aufklappen", () => Expand(true)));
            entries.Add(Action("Alle zuklappen", () => Expand(false)));
        }
    }

    private void SelectView(bool graph)
    {
        _editor.GraphView = graph;
        _editor.VisualBlocks = false;
        NavigateToEditor();
    }

    private void NavigateToEditor()
    {
        for (var parent = _node.Parent; parent is not null; parent = parent.Parent) parent.IsExpanded = true;
        _editor.SelectedNode = _node;
        _services.NavigateToEditor?.Invoke();
    }

    private void Expand(bool expanded)
    {
        foreach (var node in _node.SelfAndDescendants().Where(node => node.IsGroup)) node.IsExpanded = expanded;
    }

    public static string PathOf(NodeViewModel node)
    {
        var names = new Stack<string>();
        for (NodeViewModel? current = node; current is not null; current = current.Parent) names.Push(current.Name);
        return string.Join(" > ", names);
    }
}

