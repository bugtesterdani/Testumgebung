using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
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

    private static TreeViewItem? FindContainer(ItemsControl parent, NodeViewModel node)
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
            () => shell.Page = ShellPage.Editor);
        var entries = NodeContextActions.For(shell.Editor, node, location, services);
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

    private static void CopyText(string text)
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
