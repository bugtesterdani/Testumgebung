/**
 * @file
 * @brief WPF-Anbindung für Bausteinbibliothek. Ereignisse und Bindings verbinden diese Ansicht mit ihrem Datenkontext.
 */

using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using Testumgebung.Desktop.Themes;

namespace Testumgebung.Desktop.Views;

public partial class LibraryView : UserControl
{
    private bool _auraLibraryCollapsed;
    private bool _auraInterfaceCollapsed;
    private ScrollViewer? _actionScroll;

    public LibraryView()
    {
        InitializeComponent();
        PropertyChangedEventManager.AddHandler(AuraState.Current, OnAuraChanged, nameof(AuraState.IsActive));
        ApplyAuraLibrary();
    }

    private void OnAuraChanged(object? sender, PropertyChangedEventArgs args)
    {
        _auraLibraryCollapsed = _auraInterfaceCollapsed = false;
        ApplyAuraLibrary();
    }

    private void ApplyAuraLibrary()
    {
        var active = AuraState.Current.IsActive;
        ApplyLibraryColumns(active);
        ApplyInterfaceColumns(active);
        DockPanel.SetDock(CodeActions, active ? Dock.Top : Dock.Right);
        SetActionScroll(active);
    }

    private void ApplyLibraryColumns(bool active)
    {
        var collapsed = active && _auraLibraryCollapsed;
        LibraryLayout.ColumnDefinitions[0].Width = new GridLength(collapsed ? 0 : active ? 225 : 280);
        LibraryLayout.ColumnDefinitions[1].Width = new GridLength(collapsed ? 0 : 12);
        LibraryPanel.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        AuraLibraryToggle.Content = collapsed ? "Bibliothek zeigen" : "Bibliothek ausblenden";
    }

    private void ApplyInterfaceColumns(bool active)
    {
        var collapsed = active && _auraInterfaceCollapsed;
        LibraryLayout.ColumnDefinitions[3].Width = new GridLength(collapsed ? 0 : 12);
        LibraryLayout.ColumnDefinitions[4].Width = new GridLength(collapsed ? 0 : active ? 320 : 560);
        CodeInterfacePanel.ClipToBounds = GroupInterfacePanel.ClipToBounds = active;
        CodeInterfacePanel.IsHitTestVisible = GroupInterfacePanel.IsHitTestVisible = !collapsed;
        CodeInterfacePanel.IsEnabled = GroupInterfacePanel.IsEnabled = !collapsed;
        AuraInterfaceToggle.Content = collapsed ? "Schnittstelle zeigen" : "Schnittstelle ausblenden";
        foreach (var ports in new[] { CodePorts, GroupPorts })
        {
            if (active) ports.Columns[0].MinWidth = 105;
            else ports.Columns[0].ClearValue(DataGridColumn.MinWidthProperty);
        }
    }

    private void SetActionScroll(bool active)
    {
        if (active && _actionScroll is null)
        {
            // Keep the list and every import/add command accessible at small heights.
            LibraryDock.Children.Remove(LibraryActions);
            // Horizontal scrolling measures the long help paragraph without
            // a width constraint, making centered button labels disappear.
            _actionScroll = new ScrollViewer { Content = LibraryActions, MaxHeight = 250, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
            SetCompactActionLabels(true);
            DockPanel.SetDock(_actionScroll, Dock.Bottom);
            LibraryDock.Children.Insert(1, _actionScroll);
        }
        else if (!active && _actionScroll is { } scroll)
        {
            scroll.Content = null;
            LibraryDock.Children.Remove(scroll);
            LibraryDock.Children.Insert(1, LibraryActions);
            _actionScroll = null;
            SetCompactActionLabels(false);
        }
    }

    private void SetCompactActionLabels(bool active)
    {
        foreach (var button in LibraryActions.Children.OfType<Button>())
        {
            if (active)
            {
                button.HorizontalContentAlignment = HorizontalAlignment.Left;
                button.Padding = new Thickness(8, 4, 8, 4);
                if (button.Content is string label)
                    button.Content = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap };
                else if (button.Content is StackPanel row)
                    SetCompactIconLabel(row, true);
            }
            else RestoreActionLabel(button);
        }
    }

    private static void RestoreActionLabel(Button button)
    {
        button.ClearValue(HorizontalContentAlignmentProperty);
        button.ClearValue(PaddingProperty);
        if (button.Content is TextBlock label) button.Content = label.Text;
        else if (button.Content is StackPanel row) SetCompactIconLabel(row, false);
    }

    private static void SetCompactIconLabel(StackPanel row, bool active)
    {
        // The last child is the existing command label, the first is its icon.
        if (row.Children[^1] is not TextBlock label) return;
        if (active)
        {
            label.MaxWidth = 140;
            label.TextWrapping = TextWrapping.Wrap;
        }
        else
        {
            label.ClearValue(MaxWidthProperty);
            label.ClearValue(TextBlock.TextWrappingProperty);
        }
    }

    private void OnAuraLibraryToggle(object sender, RoutedEventArgs args)
    { _auraLibraryCollapsed = !_auraLibraryCollapsed; ApplyAuraLibrary(); }

    private void OnAuraInterfaceToggle(object sender, RoutedEventArgs args)
    { _auraInterfaceCollapsed = !_auraInterfaceCollapsed; ApplyAuraLibrary(); }
}
