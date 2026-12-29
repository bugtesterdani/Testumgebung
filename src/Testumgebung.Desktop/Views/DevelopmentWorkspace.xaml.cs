/**
 * @file
 * @brief WPF-Anbindung für Entwicklungsarbeitsplatz. Ereignisse und Bindings verbinden diese Ansicht mit ihrem Datenkontext.
 */

using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Testumgebung.Desktop.Themes;
using Testumgebung.Presentation.ViewModels;

namespace Testumgebung.Desktop.Views;

public partial class DevelopmentWorkspace : UserControl
{
    private (GridLength Height, double Min)[]? _normalRows;
    private bool _auraDebuggerCollapsed;

    public DevelopmentWorkspace()
    {
        InitializeComponent();
        PropertyChangedEventManager.AddHandler(AuraState.Current, OnAuraChanged, nameof(AuraState.IsActive));
        ApplyAuraWorkspace();
    }

    private void OnAuraChanged(object? sender, PropertyChangedEventArgs args)
    {
        _auraDebuggerCollapsed = false;
        ApplyAuraWorkspace();
    }

    private void ApplyAuraWorkspace()
    {
        if (!AuraState.Current.IsActive)
        {
            RestoreWorkspaceRows();
            return;
        }
        _normalRows ??= WorkspaceLayout.RowDefinitions.Select(row => (row.Height, row.MinHeight)).ToArray();
        WorkspaceLayout.RowDefinitions[0].Height = new GridLength(1, GridUnitType.Star);
        WorkspaceLayout.RowDefinitions[2].MinHeight = 0;
        WorkspaceLayout.RowDefinitions[2].Height = _auraDebuggerCollapsed ? GridLength.Auto : new GridLength(170);
        WorkspaceTabs.Visibility = _auraDebuggerCollapsed ? Visibility.Collapsed : Visibility.Visible;
        AuraDebuggerToggle.Content = _auraDebuggerCollapsed ? "Details zeigen" : "Details ausblenden";
        WorkspaceSplitter.Visibility = _auraDebuggerCollapsed ? Visibility.Collapsed : Visibility.Visible;
    }

    private void RestoreWorkspaceRows()
    {
        if (_normalRows is not { } rows) return;
        for (var index = 0; index < rows.Length; index++)
        {
            WorkspaceLayout.RowDefinitions[index].MinHeight = rows[index].Min;
            WorkspaceLayout.RowDefinitions[index].Height = rows[index].Height;
        }
        _normalRows = null;
        WorkspaceTabs.Visibility = WorkspaceSplitter.Visibility = Visibility.Visible;
    }

    private void OnAuraDebuggerToggle(object sender, RoutedEventArgs args)
    {
        _auraDebuggerCollapsed = !_auraDebuggerCollapsed;
        ApplyAuraWorkspace();
    }

    private bool AuraKeysAvailable => AuraState.Current.IsActive && IsVisible && DataContext is ShellViewModel { IsDeveloper: true };

    internal bool TryHandleAuraKey(Key key, ModifierKeys modifiers)
    {
        if (!AuraKeysAvailable) return false;
        if (key == Key.K && modifiers == ModifierKeys.Control) return FlowEditor.OpenAuraPalette();
        return TryExecuteAuraDebugKey(((ShellViewModel)DataContext).SelectedStation.Debug, key, modifiers);
    }

    private static bool TryExecuteAuraDebugKey(DebugViewModel debug, Key key, ModifierKeys modifiers)
    {
        var command = AuraDebugKey(debug, key, modifiers);
        if (command is null || !command.CanExecute(null)) return false;
        command.Execute(null);
        return true;
    }

    private static ICommand? AuraDebugKey(DebugViewModel debug, Key key, ModifierKeys modifiers)
    {
        if (modifiers == ModifierKeys.Shift && key == Key.F11) return debug.StepOutCommand;
        if (modifiers != ModifierKeys.None) return null;
        return key switch
        {
            Key.F5 => debug.ContinueCommand,
            Key.F10 => debug.StepOverCommand,
            Key.F11 => debug.StepIntoCommand,
            _ => null
        };
    }
}
