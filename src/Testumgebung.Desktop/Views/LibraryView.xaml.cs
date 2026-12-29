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
        LibraryLayout.ColumnDefinitions[0].Width = new GridLength(active ? _auraLibraryCollapsed ? 0 : 225 : 280);
        LibraryLayout.ColumnDefinitions[1].Width = new GridLength(active && _auraLibraryCollapsed ? 0 : 12);
        LibraryLayout.ColumnDefinitions[3].Width = new GridLength(active && _auraInterfaceCollapsed ? 0 : 12);
        LibraryLayout.ColumnDefinitions[4].Width = new GridLength(active ? _auraInterfaceCollapsed ? 0 : 320 : 560);
        LibraryPanel.Visibility = active && _auraLibraryCollapsed ? Visibility.Collapsed : Visibility.Visible;
        CodeInterfacePanel.ClipToBounds = GroupInterfacePanel.ClipToBounds = active;
        CodeInterfacePanel.IsHitTestVisible = GroupInterfacePanel.IsHitTestVisible = !active || !_auraInterfaceCollapsed;
        CodeInterfacePanel.IsEnabled = GroupInterfacePanel.IsEnabled = !active || !_auraInterfaceCollapsed;
        AuraLibraryToggle.Content = _auraLibraryCollapsed ? "Bibliothek zeigen" : "Bibliothek ausblenden";
        AuraInterfaceToggle.Content = _auraInterfaceCollapsed ? "Schnittstelle zeigen" : "Schnittstelle ausblenden";
        DockPanel.SetDock(CodeActions, active ? Dock.Top : Dock.Right);
        SetActionScroll(active);
    }

    private void SetActionScroll(bool active)
    {
        if (active && _actionScroll is null)
        {
            // Keep the list and every import/add command accessible at small heights.
            LibraryDock.Children.Remove(LibraryActions);
            _actionScroll = new ScrollViewer { Content = LibraryActions, MaxHeight = 250, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            DockPanel.SetDock(_actionScroll, Dock.Bottom);
            LibraryDock.Children.Insert(1, _actionScroll);
        }
        else if (!active && _actionScroll is { } scroll)
        {
            scroll.Content = null;
            LibraryDock.Children.Remove(scroll);
            LibraryDock.Children.Insert(1, LibraryActions);
            _actionScroll = null;
        }
    }

    private void OnAuraLibraryToggle(object sender, RoutedEventArgs args)
    { _auraLibraryCollapsed = !_auraLibraryCollapsed; ApplyAuraLibrary(); }

    private void OnAuraInterfaceToggle(object sender, RoutedEventArgs args)
    { _auraInterfaceCollapsed = !_auraInterfaceCollapsed; ApplyAuraLibrary(); }
}
