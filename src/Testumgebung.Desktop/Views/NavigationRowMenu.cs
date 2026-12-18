using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Testumgebung.Presentation.Mvvm;
using Testumgebung.Presentation.ViewModels;

namespace Testumgebung.Desktop.Views;

internal static class NavigationRowMenu
{
    internal static void Highlight(FrameworkElement element)
    {
        var animation = new System.Windows.Media.Animation.DoubleAnimation(0.45, 1, TimeSpan.FromMilliseconds(500))
        {
            AutoReverse = true, RepeatBehavior = new System.Windows.Media.Animation.RepeatBehavior(2),
            FillBehavior = System.Windows.Media.Animation.FillBehavior.Stop
        };
        element.BeginAnimation(UIElement.OpacityProperty, animation);
    }

    internal static ShellViewModel? Shell(FrameworkElement owner) => Window.GetWindow(owner)?.DataContext as ShellViewModel;

    internal static DataGridRow? Row(DataGrid grid, MouseButtonEventArgs args) =>
        ItemsControl.ContainerFromElement(grid, args.OriginalSource as DependencyObject) as DataGridRow;

    private static bool CanNavigate(ShellViewModel shell, string? id, string? program, string? version)
        => shell.Session.CanDevelop && !string.IsNullOrEmpty(id) && !string.IsNullOrEmpty(program) && !string.IsNullOrEmpty(version);

    internal static bool HandleNode(FrameworkElement target, ShellViewModel shell, MouseButtonEventArgs args,
        string? id, string? program, string? version, string? path, string text, Action? afterNavigate = null)
    {
        if (!shell.Session.CanDevelop) return false;
        var canNavigate = CanNavigate(shell, id, program, version);
        void Navigate()
        {
            if (!CanNavigate(shell, id, program, version)) return;
            shell.ShowNodeInEditor(id, program!, version!, path ?? "");
            afterNavigate?.Invoke();
        }

        if (args.ChangedButton == MouseButton.Right)
        {
            var entries = new List<NodeContextEntry>();
            if (canNavigate) entries.Add(new("Im Ablaufeditor anzeigen", new RelayCommand(Navigate, () => CanNavigate(shell, id, program, version))));
            AddCopyEntries(entries, text, path ?? "");
            NodeContextMenu.OpenEntries(target, entries);
            return true;
        }

        if (args.ChangedButton != MouseButton.Left || args.ClickCount != 2 || !canNavigate) return false;
        Navigate();
        return true;
    }

    private static void AddCopyEntries(List<NodeContextEntry> entries, string text, string path)
    {
        entries.Add(new("Zeile kopieren", new RelayCommand(() => NodeContextMenu.CopyText(text))));
        entries.Add(new("Ablaufpfad kopieren", new RelayCommand(() => NodeContextMenu.CopyText(path), () => !string.IsNullOrEmpty(path))));
    }

    internal static void Open(DataGridRow row, ShellViewModel shell, string? id, string program, string version, string path, string text)
    {
        row.IsSelected = true;
        var entries = new List<NodeContextEntry>();
        if (shell.Session.CanDevelop && !string.IsNullOrEmpty(id))
            entries.Add(new("Im Ablaufeditor anzeigen", new RelayCommand(() => shell.ShowNodeInEditor(id, program, version, path), () => shell.Session.CanDevelop)));
        AddCopyEntries(entries, text, path);
        NodeContextMenu.OpenEntries(row, entries);
    }
}
