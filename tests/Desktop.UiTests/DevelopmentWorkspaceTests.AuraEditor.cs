using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Testumgebung.Contracts;
using Testumgebung.Desktop.Views;
using Testumgebung.Presentation.ViewModels;

namespace Testumgebung.Desktop.UiTests;

public sealed partial class DevelopmentWorkspaceTests
{
    private static void VerifyAuraEditor(MainWindow window, Dispatcher dispatcher, Action activate, Action deactivate, string output)
    {
        var shell = window.Shell;
        var editor = shell.Editor;
        var project = editor.Project;
        editor.VisualBlocks = false;
        editor.GraphView = false;
        shell.Page = ShellPage.Editor;
        shell.WorkspaceToolTab = 0;
        Assert.Null(editor.DeclareVisualVariable(project.Definition.Root.Id, "AuraAuftrag", VarType.String, "A123"));
        editor.SelectedNode = editor.FindNode("voltage");
        var selected = Assert.IsType<NodeViewModel>(editor.SelectedNode);
        var properties = editor.Properties;
        Sta.Flush(dispatcher);

        var workspace = Assert.IsType<DevelopmentWorkspace>(window.FindName("AuraWorkspace"));
        var view = Assert.IsType<EditorView>(workspace.FindName("FlowEditor"));
        var tree = Assert.IsType<TreeView>(view.FindName("FlowTree"));
        var propertyEditor = Assert.IsType<ContentControl>(view.FindName("PropertyEditor"));
        var flow = Assert.IsType<Border>(view.FindName("FlowPanel"));
        var propertyPanel = Assert.IsType<Border>(view.FindName("PropertiesPanel"));
        var vars = Assert.IsType<Border>(view.FindName("AuraVariablesPanel"));
        var palette = Assert.IsType<Border>(view.FindName("PalettePanel"));
        var search = Assert.IsType<TextBox>(view.FindName("PaletteSearchBox"));
        var grid = Assert.IsType<Grid>(view.FindName("EditorLayout"));
        var rows = Assert.IsType<Grid>(workspace.FindName("WorkspaceLayout"));
        var normalColumns = grid.ColumnDefinitions.Select(column => (column.Width, column.MinWidth)).ToArray();
        var normalRows = rows.RowDefinitions.Select(row => (row.Height, row.MinHeight)).ToArray();
        Keyboard.ClearFocus();
        Sta.Flush(dispatcher);
        var normal = RenderAura(window, dispatcher, output, "12-editor-normal-vorher");

        activate();
        Assert.True(workspace.IsVisible);
        Assert.Equal(4, Descendants(window).OfType<RadioButton>().Count(button => button.GroupName == "TabsEditor" && button.IsVisible));
        Assert.True(tree.IsVisible);
        Assert.Same(editor.Nodes, tree.ItemsSource);
        Assert.Same(properties, propertyEditor.Content);
        Assert.Same(selected, editor.SelectedNode);
        Assert.Equal(0, Grid.GetColumn(flow));
        Assert.Equal(2, Grid.GetColumn(propertyPanel));
        Assert.True(vars.IsVisible);
        Assert.Contains(((DataGrid)view.FindName("AuraDeclaredVariables")).Items.Cast<ExpressionVariable>(), variable => variable.Path == "AuraAuftrag");
        Assert.Same(shell.SelectedStation.Debug.Variables, ((DataGrid)view.FindName("AuraRuntimeVariables")).ItemsSource);
        Assert.False(palette.IsVisible);
        RenderAura(window, dispatcher, output, "13-aura-editor-liste");
        deactivate();
        Keyboard.ClearFocus();
        Sta.Flush(dispatcher);
        var restored = RenderAura(window, dispatcher, output, "18-editor-normal-nachher");
        Assert.True(normal.SequenceEqual(restored), "Normaler Editor muss nach Aura pixelgleich sein.");
        activate();

        Assert.True(workspace.TryHandleAuraKey(Key.K, ModifierKeys.Control));
        Sta.Flush(dispatcher);
        Assert.True(palette.IsVisible);
        search.Text = "Modbus";
        Sta.Flush(dispatcher);
        Assert.Equal("Modbus", editor.PaletteSearch);
        Assert.Single(editor.Palette);
        RenderAura(window, dispatcher, output, "14-aura-editor-bausteinsuche");
        search.Text = "";
        Sta.Flush(dispatcher);
        Assert.True(view.CloseAuraPalette());
        Assert.False(palette.IsVisible);

        void Click(string name) => ((Button)view.FindName(name)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Click("AuraTreeToggle");
        Click("AuraVariablesToggle");
        Sta.Flush(dispatcher);
        Assert.False(tree.IsVisible);
        Assert.False(vars.IsVisible);
        Assert.True(propertyPanel.IsVisible);
        Click("AuraTreeToggle");
        Click("AuraVariablesToggle");

        Button Mode(string label) => Descendants((WrapPanel)view.FindName("AuraEditorToolbar")).OfType<Button>().Single(button => Equals(button.Content, label));
        Mode("Blöcke").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Sta.Flush(dispatcher);
        Assert.True(editor.VisualBlocks);
        Assert.True(tree.IsVisible);
        RenderAura(window, dispatcher, output, "15-aura-editor-bloecke");
        Mode("Knoten").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Sta.Flush(dispatcher);
        Assert.True(editor.GraphView);
        Assert.True(((FlowGraphView)view.FindName("FlowGraph")).IsVisible);
        Assert.True(workspace.TryHandleAuraKey(Key.K, ModifierKeys.Control));
        Assert.True(view.CloseAuraPalette());
        RenderAura(window, dispatcher, output, "16-aura-editor-knoten");
        Mode("Liste").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Sta.Flush(dispatcher);
        Assert.False(editor.GraphView);
        Assert.False(editor.VisualBlocks);
        Assert.Same(selected, editor.SelectedNode);
        Assert.Same(properties, propertyEditor.Content);

        shell.Page = ShellPage.Debug;
        Sta.Flush(dispatcher);
        Assert.True(workspace.IsVisible);
        Assert.True(((WrapPanel)workspace.FindName("AuraDebuggerToolbar")).IsVisible);
        Assert.Contains(Descendants(workspace).OfType<Button>(), button => button.IsVisible && ReferenceEquals(button.Command, shell.SelectedStation.Debug.StepIntoCommand));
        RenderAura(window, dispatcher, output, "17-aura-editor-debug");
        ((Button)workspace.FindName("AuraDebuggerToggle")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Sta.Flush(dispatcher);
        Assert.False(((TabControl)workspace.FindName("WorkspaceTabs")).IsVisible);
        ((Button)workspace.FindName("AuraDebuggerToggle")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        shell.Page = ShellPage.Editor;
        deactivate();
        Keyboard.ClearFocus();
        Sta.Flush(dispatcher);
        Assert.Equal(normalColumns, grid.ColumnDefinitions.Select(column => (column.Width, column.MinWidth)).ToArray());
        Assert.Equal(normalRows, rows.RowDefinitions.Select(row => (row.Height, row.MinHeight)).ToArray());
        Assert.Equal(2, Grid.GetColumn(flow));
        Assert.Equal(4, Grid.GetColumn(propertyPanel));
        Assert.True(palette.IsVisible);
        Assert.False(vars.IsVisible);
        Assert.False(workspace.TryHandleAuraKey(Key.K, ModifierKeys.Control));
        Assert.Same(project, editor.Project);
        Assert.Same(selected, editor.SelectedNode);
        VerifyAuraPausedEditor(window, dispatcher, activate, deactivate, output);
    }

    private static void VerifyAuraPausedEditor(MainWindow window, Dispatcher dispatcher, Action activate, Action deactivate, string output)
    {
        var shell = window.Shell;
        var station = shell.SelectedStation;
        var editor = shell.Editor;
        var selected = editor.FindNode("voltage")!;
        editor.ToggleBreakpoint(selected);
        var running = station.StartSimulationAsync();
        try
        {
            Wait(() => station.Debug.IsPaused, dispatcher, "Aura-Editor: Haltepunkt fehlt.");
            Assert.Equal("voltage", station.Debug.Pause!.NodeId);
            var run = station.Run;
            Assert.NotNull(run);
            shell.Page = ShellPage.Debug;
            shell.WorkspaceToolTab = 0;
            Sta.Flush(dispatcher);
            activate();
            Assert.Same(run, station.Run);
            Assert.True(station.Debug.IsPaused);
            RenderAura(window, dispatcher, output, "22-aura-debug-haltepunkte");
            deactivate();
            Assert.Same(run, station.Run);
            Assert.True(station.Debug.IsPaused);
            editor.ToggleBreakpoint(selected);
            station.Debug.ContinueCommand.Execute(null);
            Wait(() => station.ActiveContent?.IsAwaiting == true, dispatcher);
            station.ActiveContent!.Confirm();
            Wait(() => running.IsCompleted, dispatcher);
            running.GetAwaiter().GetResult();
            Assert.Equal(ResultRating.Pass, station.LastStatus!.Value.Rating);
        }
        finally
        {
            if (Testumgebung.Desktop.Themes.AuraState.Current.IsActive) deactivate();
            if (station.Debug.Controller.HasBreakpoint(selected.Id)) editor.ToggleBreakpoint(selected);
            if (!running.IsCompleted) { station.RequestAbort(); Wait(() => running.IsCompleted, dispatcher); }
            shell.Page = ShellPage.Editor;
            shell.WorkspaceToolTab = 0;
        }
    }

    private static void VerifyAuraLibrary(MainWindow window, Dispatcher dispatcher, Action activate, Action deactivate, string output)
    {
        var shell = window.Shell;
        shell.Page = ShellPage.Library;
        shell.Library.AddCSharpCommand.Execute(null);
        var block = Assert.IsType<LibraryBlockViewModel>(shell.Library.Selected);
        block.Name = "Auftragsauswertung";
        Sta.Flush(dispatcher);
        var view = Assert.Single(Descendants(window).OfType<LibraryView>());
        var grid = Assert.IsType<Grid>(view.FindName("LibraryLayout"));
        var code = Assert.Single(Descendants(view).OfType<Testumgebung.Desktop.Controls.NumberedCodeEditor>());
        var before = grid.ColumnDefinitions.Select(column => column.Width).ToArray();
        Keyboard.ClearFocus();
        Sta.Flush(dispatcher);
        var normal = RenderAura(window, dispatcher, output, "19-codeblocks-normal-vorher");
        activate();
        Assert.Same(block, shell.Library.Selected);
        Assert.Same(code, Assert.Single(Descendants(view).OfType<Testumgebung.Desktop.Controls.NumberedCodeEditor>()));
        Assert.True(code.IsVisible);
        Assert.Contains(Descendants(view).OfType<Button>(), button => button.IsVisible && ReferenceEquals(button.Command, block.BuildCommand));
        RenderAura(window, dispatcher, output, "20-aura-codeblocks");
        deactivate();
        Keyboard.ClearFocus();
        Sta.Flush(dispatcher);
        var restored = RenderAura(window, dispatcher, output, "21-codeblocks-normal-nachher");
        Assert.True(normal.SequenceEqual(restored), "Normale CodeBlock-Bibliothek muss nach Aura pixelgleich sein.");
        activate();
        var toggle = Assert.IsType<Button>(view.FindName("AuraInterfaceToggle"));
        toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Sta.Flush(dispatcher);
        Assert.Equal(0, grid.ColumnDefinitions[4].ActualWidth);
        toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var libraryToggle = Assert.IsType<Button>(view.FindName("AuraLibraryToggle"));
        libraryToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Sta.Flush(dispatcher);
        Assert.Equal(0, grid.ColumnDefinitions[0].ActualWidth);
        libraryToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        deactivate();
        Keyboard.ClearFocus();
        Sta.Flush(dispatcher);
        Assert.Equal(before, grid.ColumnDefinitions.Select(column => column.Width).ToArray());
        Assert.Same(block, shell.Library.Selected);
    }
}
