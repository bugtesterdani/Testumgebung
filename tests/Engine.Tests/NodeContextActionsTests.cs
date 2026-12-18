using Testumgebung.Engine.Blocks;
using Testumgebung.Persistence;
using Testumgebung.Presentation.Mvvm;
using Testumgebung.Presentation.ViewModels;

namespace Testumgebung.Engine.Tests;

public sealed class NodeContextActionsTests
{
    private static EditorViewModel Editor() => new(SampleProjects.AcPruefung()) { Breakpoints = new DebugController() };

    private static NodeContextEntry Find(IReadOnlyList<NodeContextEntry> entries, string text)
        => Assert.Single(entries, entry => entry.Text == text);

    private static void Execute(NodeContextEntry entry)
    {
        Assert.True(entry.Enabled);
        Assert.NotNull(entry.Command);
        entry.Command!.Execute(null);
    }

    private static NodeContextEntry PaletteEntry(IReadOnlyList<NodeContextEntry> entries, string menu, PaletteItem item, EditorViewModel editor)
    {
        var category = Assert.Single(editor.ContextPalette, group => group.Items.Contains(item));
        return Find(Find(Find(entries, menu).Children!, category.Name).Children!, item.DisplayName);
    }

    [Theory]
    [InlineData(NodeContextLocation.Baum)]
    [InlineData(NodeContextLocation.Grafik)]
    [InlineData(NodeContextLocation.Block)]
    public void Full_editor_menu_uses_unfiltered_palette_and_existing_commands(NodeContextLocation location)
    {
        var editor = Editor();
        editor.PaletteSearch = "keine Treffer";
        var node = editor.FindNode("spannung")!;
        var executed = false;
        var history = "";
        var text = "";
        var services = new NodeContextServices(() => false, new RelayCommand(() => executed = true),
            selected => history = selected.Id, copy => text = copy);
        var entries = NodeContextActions.For(editor, node, location, services);
        Assert.Same(node, editor.SelectedNode);
        Assert.Equal(new[] { "Danach einfügen", "Davor einfügen" }, entries.Take(2).Select(entry => entry.Text));
        Assert.DoesNotContain(entries, entry => entry.Text == "In Gruppe einfügen");
        Assert.Equal("Zuletzt verwendet", entries[0].Children![0].Text);
        Assert.Contains(entries[0].Children!, entry => entry.Text == "Struktur");
        Assert.Contains(entries[0].Children!, entry => entry.Text == "Steuerung");
        Assert.Equal("Strg+X", Find(entries, "Ausschneiden").Shortcut);
        Assert.Equal("Strg+C", Find(entries, "Kopieren").Shortcut);
        Assert.Equal("Strg+V", Find(entries, "Einfügen").Shortcut);
        Assert.Equal("Strg+D", Find(entries, "Duplizieren").Shortcut);
        Assert.Equal("Entf", entries[^1].Shortcut);
        Assert.True(entries[^2].IsSeparator);
        Execute(Find(entries, "Gezielt ausführen"));
        Assert.True(executed);
        Execute(Find(entries, "Änderungshistorie"));
        Assert.Equal(node.Id, history);
        Execute(Find(entries, "ID kopieren"));
        Assert.Equal(node.Id, text);
        Execute(Find(entries, "Ablaufpfad kopieren"));
        Assert.Contains("Prüfling > Messung Spannung", text);
        Execute(Find(entries, "Kopieren"));
        Assert.True(editor.HasClipboard);
        Assert.True(Find(entries, "Einfügen").Enabled);
        Execute(Find(entries, "Haltepunkt setzen"));
        Assert.True(node.HasBreakpoint);
        entries = NodeContextActions.For(editor, node, location, services);
        Execute(Find(entries, "Haltepunkt entfernen"));
        Assert.False(node.HasBreakpoint);
    }

    [Fact]
    public void Sections_exit_groups_and_groups_keep_fixed_positions_and_command_rules()
    {
        var editor = Editor();
        var services = new NodeContextServices(() => false);
        var section = editor.FindNode("loop")!;
        var entries = NodeContextActions.For(editor, section, NodeContextLocation.Baum, services);
        Assert.False(Find(entries, "Danach einfügen").Enabled);
        Assert.False(Find(entries, "Davor einfügen").Enabled);
        Assert.True(Find(entries, "In Gruppe einfügen").Enabled);
        Assert.False(Find(entries, "Löschen").Enabled);
        Assert.False(Find(entries, "Nach oben").Enabled);
        Assert.False(Find(entries, "Haltepunkt setzen").Enabled);
        Assert.False(Find(entries, "Ausschneiden").Enabled);
        var exit = editor.FindNode("belastung.exit")!;
        entries = NodeContextActions.For(editor, exit, NodeContextLocation.Baum, services);
        Assert.False(Find(entries, "Danach einfügen").Enabled);
        Assert.True(Find(entries, "Davor einfügen").Enabled);
        Assert.True(Find(entries, "In Gruppe einfügen").Enabled);
        Assert.False(Find(entries, "Duplizieren").Enabled);
        Assert.False(Find(entries, "Ausrücken").Enabled);
        Assert.True(Find(entries, "Löschen").Enabled);
        var group = editor.FindNode("belastung")!;
        entries = NodeContextActions.For(editor, group, NodeContextLocation.Baum, services);
        Assert.True(Find(entries, "In Gruppe einfügen").Enabled);
        Execute(Find(entries, "Alle zuklappen"));
        Assert.All(group.SelfAndDescendants().Where(node => node.IsGroup), node => Assert.False(node.IsExpanded));
        Execute(Find(entries, "Alle aufklappen"));
        Assert.All(group.SelfAndDescendants().Where(node => node.IsGroup), node => Assert.True(node.IsExpanded));
        Execute(Find(entries, "In Grafikansicht anzeigen"));
        Assert.True(editor.GraphView);
        entries = NodeContextActions.For(editor, group, NodeContextLocation.Grafik, services);
        Execute(Find(entries, "In Baumansicht anzeigen"));
        Assert.False(editor.GraphView);
        Assert.False(editor.VisualBlocks);
    }

    [Fact]
    public void In_running_and_debug_context_mutations_are_disabled_but_reading_and_breakpoints_remain()
    {
        var editor = Editor();
        var node = editor.FindNode("spannung")!;
        var running = false;
        var allowTargeted = false;
        var navigated = false;
        var services = new NodeContextServices(() => running, new RelayCommand(() => { }, () => allowTargeted),
            _ => { }, _ => { }, () => navigated = true);
        var entries = NodeContextActions.For(editor, node, NodeContextLocation.Baum, services);
        var delete = Find(entries, "Löschen");
        Assert.True(delete.Enabled);
        running = true;
        Assert.False(delete.Enabled);
        delete.Command!.Execute(null);
        Assert.Same(node, editor.FindNode(node.Id));
        foreach (var label in new[] { "Danach einfügen", "Davor einfügen", "Ausschneiden", "Einfügen", "Duplizieren",
            "Nach oben", "Nach unten", "Einrücken", "Ausrücken", "Aktiv / inaktiv", "Löschen" })
            Assert.False(Find(entries, label).Enabled);
        Assert.True(Find(entries, "Kopieren").Enabled);
        Assert.True(Find(entries, "Haltepunkt setzen").Enabled);
        Assert.True(Find(entries, "Änderungshistorie").Enabled);
        Assert.False(Find(entries, "Gezielt ausführen").Enabled);
        allowTargeted = true;
        Assert.True(Find(entries, "Gezielt ausführen").Enabled);
        entries = NodeContextActions.For(editor, node, NodeContextLocation.Debug, services);
        Assert.DoesNotContain(entries, entry => entry.Text is "Löschen" or "Danach einfügen" or "Gezielt ausführen" or "Aktiv / inaktiv");
        Execute(Find(entries, "Im Ablaufeditor anzeigen"));
        Assert.True(navigated);
        Assert.True(Find(entries, "ID kopieren").Enabled);
        editor.SelectedNode = editor.FindNode("temperatur");
        Assert.False(Find(entries, "Kopieren").Enabled);
    }

    [Theory]
    [InlineData("spannung", "Davor einfügen", "pruefling", false)]
    [InlineData("spannung", "Danach einfügen", "pruefling", false)]
    [InlineData("belastung", "In Gruppe einfügen", "belastung", true)]
    [InlineData("belastung.exit", "Davor einfügen", "belastung", false)]
    [InlineData("loop", "In Gruppe einfügen", "loop", false)]
    public void Insertion_uses_correct_position_new_id_and_one_undo(string target, string menu, string parentId, bool insertGroup)
    {
        var editor = Editor();
        var node = editor.FindNode(target)!;
        var parent = editor.FindNode(parentId)!;
        var original = parent.Group!.Children.Select(child => child.Id).ToArray();
        var index = menu == "In Gruppe einfügen" || node.IsExit ? original.Length
            : Array.IndexOf(original, target) + (menu == "Danach einfügen" ? 1 : 0);
        var allIds = editor.AllNodes().Select(item => item.Id).ToHashSet();
        var palette = editor.ContextPalette.SelectMany(category => category.Items)
            .First(item => insertGroup ? item.BlockType is null : item.BlockType == BlockCatalog.Wait);
        var entries = NodeContextActions.For(editor, node, NodeContextLocation.Baum, new(() => false));
        Execute(PaletteEntry(entries, menu, palette, editor));
        var added = editor.SelectedNode!;
        Assert.DoesNotContain(added.Id, allIds);
        var expected = original.ToList();
        expected.Insert(index, added.Id);
        Assert.Equal(expected, editor.FindNode(parentId)!.Group!.Children.Select(child => child.Id));
        Assert.True(editor.UndoCommand.CanExecute(null));
        editor.UndoCommand.Execute(null);
        Assert.Null(editor.FindNode(added.Id));
        Assert.Equal(original, editor.FindNode(parentId)!.Group!.Children.Select(child => child.Id));
        Assert.False(editor.UndoCommand.CanExecute(null));
        Assert.Empty(NodeContextActions.For(editor, added, NodeContextLocation.Baum, new(() => false)));
    }

    [Fact]
    public void Recent_five_are_shared_across_views_and_reuse_moves_to_front()
    {
        var editor = Editor();
        foreach (var item in EditorViewModel.ControlBlocks)
        {
            var loop = editor.FindNode("loop")!;
            editor.InsertAt(item, loop, loop.Group!.Children.Count);
        }
        Assert.Equal(EditorViewModel.ControlBlocks.Reverse().Take(5), editor.RecentPaletteItems);
        var recent = EditorViewModel.ControlBlocks[2];
        var node = editor.FindNode("spannung")!;
        var entries = NodeContextActions.For(editor, node, NodeContextLocation.Grafik, new(() => false));
        var branch = Find(Find(entries, "Danach einfügen").Children!, "Zuletzt verwendet");
        Assert.Equal(5, branch.Children!.Count);
        Execute(Find(branch.Children, recent.DisplayName));
        Assert.Equal(recent, editor.RecentPaletteItems[0]);
        Assert.Equal(5, editor.RecentPaletteItems.Count);
        Assert.Equal(5, editor.RecentPaletteItems.Distinct().Count());
    }
}
