using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using Testumgebung.Desktop.Controls;
using Testumgebung.Presentation.ViewModels;

namespace Testumgebung.Desktop.Views;

/// <summary>Single WPF adapter for the presentation action list; leaves text input context menus alone.</summary>
internal static class NodeContextMenu
{
    internal static bool IsMenuKey(KeyEventArgs args)
        => IsMenuKey(args.Key == Key.System ? args.SystemKey : args.Key, Keyboard.Modifiers);

    internal static bool IsMenuKey(Key key, ModifierKeys modifiers)
        => key == Key.Apps || key == Key.F10 && modifiers == ModifierKeys.Shift;

    private static DependencyObject? Parent(DependencyObject node)
        => node is Visual or Visual3D ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node);

    internal static bool IsInput(DependencyObject? source)
    {
        for (var node = source; node is not null && node is not TreeViewItem; node = Parent(node))
            if (node is TextBoxBase or ComboBox or ButtonBase or NumberedCodeEditor or ScrollBar) return true;
        return false;
    }

    private static TreeViewItem? TreeItem(DependencyObject? source)
    {
        for (var node = source; node is not null; node = Parent(node))
            if (node is TreeViewItem item) return item;
        return null;
    }

    internal static bool ShowTree(FrameworkElement owner, TreeView tree, DependencyObject? source,
        NodeContextLocation location, bool keyboard)
    {
        if (owner.DataContext is not ShellViewModel shell || IsInput(source)) return false;
        var item = TreeItem(source);
        var node = keyboard ? tree.SelectedItem as NodeViewModel ?? shell.Editor.SelectedNode : item?.DataContext as NodeViewModel;
        if (node is null) return false;
        if (keyboard && !ReferenceEquals(item?.DataContext, node)) item = FindContainer(tree, node);
        if (item is not null)
        {
            item.IsSelected = true;
            item.Focus();
        }
        Open((FrameworkElement?)item ?? tree, shell, node, location, keyboard);
        return true;
    }

    internal static TreeViewItem? FindContainer(ItemsControl parent, NodeViewModel node)
    {
        if (parent.ItemContainerGenerator.ContainerFromItem(node) is TreeViewItem direct) return direct;
        foreach (var child in parent.Items)
            if (parent.ItemContainerGenerator.ContainerFromItem(child) is TreeViewItem item &&
                FindContainer(item, node) is { } found) return found;
        return null;
    }

    internal static ContextMenu Open(FrameworkElement target, ShellViewModel shell, NodeViewModel node,
        NodeContextLocation location, bool keyboard)
    {
        var services = new NodeContextServices(
            () => shell.Stations.Any(station => station.IsRunning),
            shell.ExecuteSelectedCommand,
            selected => ShowHistory(target, shell, selected.Id, selected.Name),
            CopyText,
            () => { if (location == NodeContextLocation.Debug) shell.ShowDebugNodeInEditor(node.Id, NodeContextActions.PathOf(node)); else RevealEditorNode(target, shell, node.Id); });
        var entries = NodeContextActions.For(shell.Editor, node, location, services);
        return OpenEntries(target, entries, keyboard);
    }

    internal static ContextMenu OpenEntries(FrameworkElement target, IReadOnlyList<NodeContextEntry> entries, bool keyboard = false)
    {
        var menu = Create(entries);
        var previous = target.ContextMenu;
        target.ContextMenu = menu;
        menu.PlacementTarget = target;
        menu.Placement = keyboard ? PlacementMode.Bottom : PlacementMode.MousePoint;
        menu.Closed += (_, _) =>
        {
            if (ReferenceEquals(target.ContextMenu, menu)) target.ContextMenu = previous;
        };
        menu.PreviewKeyDown += (_, args) =>
        {
            if (args.Key != Key.Escape) return;
            args.Handled = true;
            menu.IsOpen = false;
        };
        menu.IsOpen = true;
        return menu;
    }

    private static void RevealEditorNode(FrameworkElement target, ShellViewModel shell, string nodeId)
    {
        var window = Window.GetWindow(target);
        shell.Page = ShellPage.Editor;
        if (window is null) return;
        window.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            FindVisibleEditor(window)?.RevealNode(nodeId);
        }));
    }

    private static EditorView? FindVisibleEditor(DependencyObject root)
    {
        if (root is EditorView { IsVisible: true } view) return view;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (FindVisibleEditor(VisualTreeHelper.GetChild(root, i)) is { } found) return found;
        return null;
    }

    internal static ContextMenu Create(IReadOnlyList<NodeContextEntry> entries)
    {
        var menu = new ContextMenu();
        foreach (var entry in entries) menu.Items.Add(Build(entry));
        return menu;
    }

    private static Control Build(NodeContextEntry entry)
    {
        if (entry.IsSeparator) return new Separator();
        var item = new MenuItem { Header = entry.Text, InputGestureText = entry.Shortcut,
            Command = entry.Command, IsEnabled = entry.Enabled };
        foreach (var child in entry.Children ?? []) item.Items.Add(Build(child));
        return item;
    }

    internal static void CopyText(string text)
    {
        try { Clipboard.SetText(text); }
        catch (System.Runtime.InteropServices.ExternalException ex) { MessageBox.Show(ex.Message, "Zwischenablage"); }
    }

    internal static void ShowHistory(FrameworkElement owner, ShellViewModel shell, string id, string name)
    {
        var model = new NodeHistoryViewModel(shell.Releases?.Service, shell.Editor.Project.Definition.Name, id, name);
        new NodeHistoryWindow(model) { Owner = Window.GetWindow(owner) }.Show();
    }
}

