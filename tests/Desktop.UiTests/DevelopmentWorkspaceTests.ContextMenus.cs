using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Testumgebung.Desktop.Views;
using Testumgebung.Persistence;
using Testumgebung.Persistence.Results;
using Testumgebung.Contracts;
using Testumgebung.Engine;
using Testumgebung.Presentation.ViewModels;

namespace Testumgebung.Desktop.UiTests;

public sealed partial class DevelopmentWorkspaceTests
{
    private static void VerifyNodeContextMenus(Dispatcher dispatcher)
    {
        var shell = new ShellViewModel(project: SampleProjects.AcPruefung());
        shell.Login();
        var editor = shell.Editor;
        var view = new EditorView { DataContext = shell };
        var host = new Window { Content = view, Width = 1600, Height = 1000, ShowActivated = false,
            ShowInTaskbar = false, Left = -10000, Top = -10000, WindowStyle = WindowStyle.None };
        host.Show();
        try
        {
            Layout(view, dispatcher);
            var tree = (TreeView)view.FindName("FlowTree");
            var node = editor.FindNode("init.auftrag")!;
            editor.SelectedNode = editor.FindNode("init");
            var item = FindTreeItem(tree, node);
            Assert.False(item.IsSelected);
            var menu = RightClickTree(view, tree, item);
            Assert.Same(node, editor.SelectedNode);
            Assert.True(item.IsSelected);
            var treeHeaders = MenuHeaders(menu);
            Assert.Contains("Danach einfügen", treeHeaders);
            Assert.Contains("Davor einfügen", treeHeaders);
            Assert.Equal("Strg+C", menu.Items.OfType<MenuItem>().Single(entry => Equals(entry.Header, "Kopieren")).InputGestureText);
            menu.IsOpen = false;
            Sta.Flush(dispatcher);

            Assert.True(view.TryOpenContextKey(Key.F10, ModifierKeys.Shift, item));
            menu = item.ContextMenu!;
            Assert.True(menu.IsOpen);
            VerifyContextEscape(host, item, menu, dispatcher);
            Assert.False(view.TryOpenContextKey(Key.F10, ModifierKeys.None, item));
            // Routed menu key and keyboard fallback from the TreeView itself.
            Assert.True(MenuKey(item).Handled);
            Assert.True(item.ContextMenu!.IsOpen);
            item.ContextMenu!.IsOpen = false;
            Sta.Flush(dispatcher);
            Assert.True(view.TryOpenContextKey(Key.Apps, ModifierKeys.None, tree));
            Assert.True(item.ContextMenu!.IsOpen);
            item.ContextMenu!.IsOpen = false;
            Sta.Flush(dispatcher);
            Assert.False(NodeContextMenu.ShowTree(view, tree, tree, NodeContextLocation.Baum, keyboard: false));

            editor.VisualBlocks = true;
            Layout(view, dispatcher);
            item = FindTreeItem(tree, node);
            menu = RightClickTree(view, tree, item);
            Assert.Equal(treeHeaders, MenuHeaders(menu));
            menu.IsOpen = false;
            Sta.Flush(dispatcher);
            var field = Descendants(item).OfType<TextBox>().First(box => box.DataContext is ParameterRowViewModel);
            var textMenu = field.ContextMenu;
            var inputArgs = RightMouse(field);
            typeof(EditorView).GetMethod("OnTreeContextMouse", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(view, [tree, inputArgs]);
            Assert.False(inputArgs.Handled);
            Assert.Same(textMenu, field.ContextMenu);
            Assert.False(view.TryOpenContextKey(Key.F10, ModifierKeys.Shift, field));

            editor.GraphView = true;
            editor.VisualBlocks = false;
            Layout(view, dispatcher);
            var graph = Descendants(view).OfType<FlowGraphView>().Single();
            graph.RefreshScene(); Sta.Flush(dispatcher);
            var canvas = (Canvas)graph.FindName("World");
            var card = canvas.Children.OfType<Border>().Single(border => border.Tag is GraphCard graphCard && graphCard.Id == "node:init.auftrag");
            editor.SelectedNode = editor.FindNode("init");
            var right = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Right)
                { RoutedEvent = UIElement.MouseRightButtonUpEvent, Source = card };
            card.RaiseEvent(right);
            menu = card.ContextMenu!;
            Assert.True(menu.IsOpen);
            Assert.Same(node, editor.SelectedNode);
            Assert.Equal(treeHeaders, MenuHeaders(menu));
            menu.IsOpen = false;
            Sta.Flush(dispatcher);
            Assert.False(MenuKey(card, Key.Enter).Handled);
            var graphInput = Descendants(card).OfType<TextBox>().First();
            var inputKey = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(graphInput)!, 0, Key.Apps)
                { RoutedEvent = Keyboard.PreviewKeyDownEvent, Source = graphInput };
            typeof(FlowGraphView).GetMethod("OnGraphContextKey", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(graph, [graph, inputKey]);
            Assert.False(inputKey.Handled);
            Assert.True(MenuKey(card).Handled);
            menu = card.ContextMenu!;
            Assert.True(menu.IsOpen);
            Assert.Equal(treeHeaders, MenuHeaders(menu));
            var showTree = menu.Items.OfType<MenuItem>().Single(entry => Equals(entry.Header, "In Baumansicht anzeigen"));
            showTree.Command!.Execute(null);
            menu.IsOpen = false;
            Layout(view, dispatcher);
            Assert.False(editor.GraphView);
            Assert.Same(node, editor.SelectedNode);
            item = FindTreeItem(tree, node);
            menu = RightClickTree(view, tree, item);
            var showGraph = menu.Items.OfType<MenuItem>().Single(entry => Equals(entry.Header, "In Grafikansicht anzeigen"));
            showGraph.Command!.Execute(null);
            menu.IsOpen = false;
            Layout(view, dispatcher);
            Assert.True(editor.GraphView);
            Assert.Same(node, editor.SelectedNode);

            var debug = new DebugView { DataContext = shell };
            host.Content = debug;
            Layout(debug, dispatcher);
            var debugTree = (TreeView)debug.FindName("DebugTree");
            item = FindTreeItem(debugTree, node);
            editor.SelectedNode = editor.FindNode("init");
            var debugArgs = RightMouse(item);
            typeof(DebugView).GetMethod("OnTreeContextMouse", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(debug, [debugTree, debugArgs]);
            Assert.True(debugArgs.Handled);
            menu = item.ContextMenu!;
            Assert.True(menu.IsOpen);
            Assert.Same(node, editor.SelectedNode);
            menu.IsOpen = false;
            Sta.Flush(dispatcher);
            Assert.False(MenuKey(item, Key.Enter).Handled);
            Assert.True(MenuKey(item).Handled);
            menu = item.ContextMenu!;
            Assert.True(menu.IsOpen);
            Assert.Contains(menu.Items.OfType<MenuItem>(), entry => Equals(entry.Header, "Im Ablaufeditor anzeigen"));
            Assert.DoesNotContain(menu.Items.OfType<MenuItem>(), entry => Equals(entry.Header, "Löschen") || Equals(entry.Header, "Danach einfügen"));
            shell.Page = ShellPage.Debug;
            // A finished run retains its own project identity, while the debug tree displays the editor's project.
            var station = shell.SelectedStation;
            var projectField = typeof(StationViewModel).GetField("_runningProject", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var versionField = typeof(StationViewModel).GetField("_runningVersion", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var previous = new TestProject(new Testumgebung.Domain.Definitions.TestDefinition("Vorheriges Programm", "9.0",
                new("old-init", "Start"), new("old-loop", "Prüfen"), new("old-exit", "Ende")));
            projectField.SetValue(station, previous);
            versionField.SetValue(station, "9.0");
            Assert.Equal("Vorheriges Programm", station.RunningProgram);
            try
            {
                menu.Items.OfType<MenuItem>().Single(entry => Equals(entry.Header, "Im Ablaufeditor anzeigen")).Command!.Execute(null);
                Assert.Null(editor.Notice);
                Assert.Equal(node.Id, shell.PendingEditorNodeId);
                shell.ShowDebugNodeInEditor(node.Id, node.Name);
                Assert.Contains("Vorheriges Programm", editor.Notice);
                Assert.Null(shell.PendingEditorNodeId);
            }
            finally
            {
                projectField.SetValue(station, null);
                versionField.SetValue(station, "");
            }
            shell.ShowDebugTreeNodeInEditor(node.Id, node.Name);
            menu.IsOpen = false;
            Sta.Flush(dispatcher);
            Assert.Equal(ShellPage.Editor, shell.Page);
            Assert.Same(node, editor.SelectedNode);
            VerifyProtocolNavigation(host, shell, node, dispatcher);
            VerifyAdditionalNavigation(host, shell, node, dispatcher);
            VerifyResultNavigation(host, shell, node, dispatcher);
            VerifyDebugPositionNavigation(host, shell, node, dispatcher);
            host.Content = view;
            Layout(view, dispatcher);
            Assert.Null(shell.PendingEditorNodeId);
            editor.GraphView = false;
            shell.ShowNodeInEditor(node.Id, editor.ProjectName, editor.Version, node.Name);
            Layout(view, dispatcher);
            Assert.Null(shell.PendingEditorNodeId);
        }
        finally { host.Close(); Sta.Flush(dispatcher); }
    }

    private static void VerifyProtocolNavigation(Window host, ShellViewModel shell, NodeViewModel node, Dispatcher dispatcher)
    {
        host.DataContext = shell;
        var station = shell.SelectedStation;
        var entry = new ProtocolEntry(DateTimeOffset.Now, ProtocolKind.Step, node.Name, "-", "", "", null, "OK")
        {
            NodeId = node.Id, NodePath = NodeContextActions.PathOf(node), Program = shell.Editor.ProjectName, Version = shell.Editor.Version
        };
        station.Protocol.Add(entry);
        var protocol = new ProtocolGrid { DataContext = station, EnableDeveloperNavigation = true };
        host.Content = protocol;
        Layout(protocol, dispatcher);
        var grid = (DataGrid)protocol.FindName("ProtocolTable");
        var row = Assert.IsType<DataGridRow>(grid.ItemContainerGenerator.ContainerFromItem(entry));
        shell.Page = ShellPage.Protocol;
        shell.Editor.SelectedNode = shell.Editor.FindNode("init");
        var right = RightMouse(row);
        typeof(ProtocolGrid).GetMethod("OnRowMouse", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(protocol, [grid, right]);
        Assert.True(right.Handled);
        var menu = Assert.IsType<ContextMenu>(row.ContextMenu);
        Assert.True(menu.IsOpen);
        menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "Im Ablaufeditor anzeigen")).Command!.Execute(null);
        menu.IsOpen = false;
        Sta.Flush(dispatcher);
        Assert.Equal(ShellPage.Editor, shell.Page);
        Assert.Same(node, shell.Editor.SelectedNode);

        shell.Page = ShellPage.Protocol;
        var twice = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
            { RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent, Source = row };
        typeof(MouseButtonEventArgs).GetProperty(nameof(MouseButtonEventArgs.ClickCount))!.SetValue(twice, 2);
        typeof(ProtocolGrid).GetMethod("OnRowMouse", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(protocol, [grid, twice]);
        Assert.True(twice.Handled);
        Assert.Equal(ShellPage.Editor, shell.Page);
        protocol.EnableDeveloperNavigation = false;
        shell.Page = ShellPage.Operator;
        twice.Handled = false;
        typeof(ProtocolGrid).GetMethod("OnRowMouse", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(protocol, [grid, twice]);
        Assert.False(twice.Handled);
        Assert.Equal(ShellPage.Operator, shell.Page);
    }

    private static void VerifyAdditionalNavigation(Window host, ShellViewModel shell, NodeViewModel node, Dispatcher dispatcher)
    {
        var releases = new ReleasesView { DataContext = shell };
        var difference = new Border { DataContext = new DiffEntry(DiffKind.Changed, "Schritt", node.Name, "Name")
            { NodeId = node.Id, Program = shell.Editor.ProjectName, Version = shell.Editor.Version, NodePath = node.Name } };
        releases.Content = difference; host.Content = releases; Layout(releases, dispatcher);
        var args = RightMouse(difference);
        typeof(ReleasesView).GetMethod("OnDifferenceMenu", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(releases, [difference, args]);
        Assert.True(args.Handled);
        InvokeNavigationMenu(difference, shell, node, dispatcher);
        var editor = new EditorView { DataContext = shell };
        var diagnostic = new TextBlock { DataContext = new Testumgebung.Domain.Definitions.DefinitionDiagnostic("Prüfmeldung", node.Id) };
        editor.Content = diagnostic; host.Content = editor; Layout(editor, dispatcher);
        args = RightMouse(diagnostic);
        typeof(EditorView).GetMethod("OnDiagnosticMenu", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(editor, [diagnostic, args]);
        Assert.True(args.Handled);
        InvokeNavigationMenu(diagnostic, shell, node, dispatcher);
        diagnostic.DataContext = new Testumgebung.Domain.Definitions.DefinitionDiagnostic("Allgemeine Meldung");
        args = RightMouse(diagnostic);
        typeof(EditorView).GetMethod("OnDiagnosticMenu", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(editor, [diagnostic, args]);
        Assert.True(args.Handled);
        var general = Assert.IsType<ContextMenu>(diagnostic.ContextMenu);
        Assert.DoesNotContain(general.Items.OfType<MenuItem>(), item => Equals(item.Header, "Im Ablaufeditor anzeigen"));
        Assert.Contains(general.Items.OfType<MenuItem>(), item => Equals(item.Header, "Zeile kopieren"));
        general.IsOpen = false; Sta.Flush(dispatcher);
        var twice = DoubleMouse(diagnostic);
        Assert.False(NavigationRowMenu.HandleNode(diagnostic, shell, twice, null, shell.Editor.ProjectName, shell.Editor.Version, null, "Allgemeine Meldung"));
    }

    private static void InvokeNavigationMenu(FrameworkElement target, ShellViewModel shell, NodeViewModel node, Dispatcher dispatcher)
    {
        var menu = Assert.IsType<ContextMenu>(target.ContextMenu);
        Assert.Contains(menu.Items.OfType<MenuItem>(), item => Equals(item.Header, "Zeile kopieren"));
        Assert.Contains(menu.Items.OfType<MenuItem>(), item => Equals(item.Header, "Ablaufpfad kopieren"));
        menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "Im Ablaufeditor anzeigen")).Command!.Execute(null);
        menu.IsOpen = false; Sta.Flush(dispatcher);
        Assert.Equal(ShellPage.Editor, shell.Page);
        Assert.Same(node, shell.Editor.SelectedNode);
    }

    private static MouseButtonEventArgs DoubleMouse(DependencyObject source)
    {
        var args = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
            { RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent, Source = source };
        typeof(MouseButtonEventArgs).GetProperty(nameof(MouseButtonEventArgs.ClickCount))!.SetValue(args, 2);
        return args;
    }

    private static void VerifyResultNavigation(Window host, ShellViewModel shell, NodeViewModel node, Dispatcher dispatcher)
    {
        var document = new ResultDocumentViewModel(new ResultRun
        {
            RunId = "navigation", TestName = shell.Editor.ProjectName, TestVersion = shell.Editor.Version,
            Events = [new(1, ResultEventKind.Step, node.Id, node.Name, 1, DateTimeOffset.UnixEpoch),
                new(2, ResultEventKind.Diagnostic, null, "", 1, DateTimeOffset.UnixEpoch)]
        });
        var grid = new DataGrid { DataContext = document, ItemsSource = document.Events };
        var view = new ResultsView { DataContext = shell, Content = grid };
        host.Content = view; Layout(view, dispatcher);
        var row = Assert.IsType<DataGridRow>(grid.ItemContainerGenerator.ContainerFromItem(document.Events[0]));
        var handle = typeof(ResultsView).GetMethod("OnEventMouse", BindingFlags.Instance | BindingFlags.NonPublic)!;
        shell.Page = ShellPage.Results;
        var right = RightMouse(row);
        handle.Invoke(view, [grid, right]);
        Assert.True(right.Handled);
        var menu = Assert.IsType<ContextMenu>(row.ContextMenu);
        menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "Im Ablaufeditor anzeigen")).Command!.Execute(null);
        menu.IsOpen = false; Sta.Flush(dispatcher);
        Assert.Equal(ShellPage.Editor, shell.Page);
        Assert.Same(node, shell.Editor.SelectedNode);
        shell.Page = ShellPage.Results;
        var twice = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
            { RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent, Source = row };
        typeof(MouseButtonEventArgs).GetProperty(nameof(MouseButtonEventArgs.ClickCount))!.SetValue(twice, 2);
        handle.Invoke(view, [grid, twice]);
        Assert.True(twice.Handled);
        Assert.Equal(ShellPage.Editor, shell.Page);
        var general = Assert.IsType<DataGridRow>(grid.ItemContainerGenerator.ContainerFromItem(document.Events[1]));
        right = RightMouse(general);
        handle.Invoke(view, [grid, right]);
        menu = Assert.IsType<ContextMenu>(general.ContextMenu);
        Assert.DoesNotContain(menu.Items.OfType<MenuItem>(), item => Equals(item.Header, "Im Ablaufeditor anzeigen"));
        menu.IsOpen = false; Sta.Flush(dispatcher);
    }

    private static void VerifyDebugPositionNavigation(Window host, ShellViewModel shell, NodeViewModel node, Dispatcher dispatcher)
    {
        var debug = new DebugView { DataContext = shell };
        host.Content = debug; Layout(debug, dispatcher);
        var model = shell.SelectedStation.Debug;
        var method = typeof(DebugView).GetMethod("OnShowPosition", BindingFlags.Instance | BindingFlags.NonPublic)!;
        shell.Page = ShellPage.Debug;
        method.Invoke(debug, [debug, new RoutedEventArgs()]);
        Assert.Equal(ShellPage.Debug, shell.Page);
        var handle = typeof(DebugViewModel).GetMethod("Handle", BindingFlags.Instance | BindingFlags.NonPublic)!;
        handle.Invoke(model, [new Paused(new PauseInfo(node.Id, node.Name, node.Name, 1, false,
            ResultRating.Pass, ResultRating.Pass, 1, null)) { Time = DateTimeOffset.UnixEpoch, RunId = "navigation" }]);
        method.Invoke(debug, [debug, new RoutedEventArgs()]);
        Assert.Equal(ShellPage.Editor, shell.Page);
        Assert.Same(node, shell.Editor.SelectedNode);
        handle.Invoke(model, [new Resumed(DebugCommand.Continue) { Time = DateTimeOffset.UnixEpoch, RunId = "navigation" }]);
    }

    private static void Layout(FrameworkElement element, Dispatcher dispatcher)
    {
        Sta.Flush(dispatcher);
        element.UpdateLayout();
        Sta.Flush(dispatcher);
    }

    private static TreeViewItem FindTreeItem(TreeView tree, NodeViewModel node)
        => Descendants(tree).OfType<TreeViewItem>().First(item => ReferenceEquals(item.DataContext, node));

    private static KeyEventArgs MenuKey(UIElement source, Key key = Key.Apps)
    {
        var args = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(source)!, Environment.TickCount, key)
            { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        source.RaiseEvent(args);
        return args;
    }

    private static MouseButtonEventArgs RightMouse(DependencyObject source)
        => new(Mouse.PrimaryDevice, 0, MouseButton.Right) { RoutedEvent = UIElement.PreviewMouseRightButtonUpEvent, Source = source };

    private static ContextMenu RightClickTree(EditorView view, TreeView tree, TreeViewItem item)
    {
        var args = RightMouse(item);
        typeof(EditorView).GetMethod("OnTreeContextMouse", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(view, [tree, args]);
        Assert.True(args.Handled);
        var menu = Assert.IsType<ContextMenu>(item.ContextMenu);
        Assert.True(menu.IsOpen);
        return menu;
    }

    private static string[] MenuHeaders(ContextMenu menu)
        => menu.Items.OfType<MenuItem>().Select(item => item.Header?.ToString() ?? "")
            .Select(label => label is "In Baumansicht anzeigen" or "In Grafikansicht anzeigen" ? "Ansicht wechseln" : label).ToArray();

    private static void VerifyContextEscape(Window host, TreeViewItem item, ContextMenu menu, Dispatcher dispatcher)
    {
        var aborts = 0;
        using var escape = new EscapeAbortBehavior(host, () => () => aborts++, () => true);
        Assert.True(EscapeAbortBehavior.HasPopupAncestor(item));
        var timestamp = Environment.TickCount;
        var preview = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(item)!, timestamp, Key.Escape)
            { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        item.RaiseEvent(preview);
        var menuPreview = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(menu)!, timestamp, Key.Escape)
            { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        menu.RaiseEvent(menuPreview);
        Assert.True(menuPreview.Handled);
        item.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(item)!, timestamp, Key.Escape)
            { RoutedEvent = Keyboard.KeyDownEvent });
        Sta.Flush(dispatcher);
        Assert.False(menu.IsOpen);
        Assert.Equal(0, aborts);
    }
}
