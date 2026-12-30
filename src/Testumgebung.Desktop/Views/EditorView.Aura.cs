using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Data;
using Testumgebung.Desktop.Themes;
using Testumgebung.Presentation.ViewModels;

namespace Testumgebung.Desktop.Views;

public partial class EditorView
{
    // Only the arrangement of the existing controls changes. Store the actual
    // normal splitter sizes, not the XAML defaults, before entering Aura.
    private (GridLength Width, double Min)[]? _normalColumns;
    private bool _auraPaletteOpen;
    private bool _auraTreeCollapsed;
    private bool _auraVariablesCollapsed;
    private bool _auraProjectToolbarOpen;
    private BindingBase? _normalToolbarVisibility;

    private void InitializeAuraEditor()
    {
        PropertyChangedEventManager.AddHandler(AuraState.Current, OnAuraEditorChanged, nameof(AuraState.IsActive));
        IsVisibleChanged += (_, _) => { if (!IsVisible) CloseAuraPalette(); else RefreshAuraVariables(); };
        AuraEditorToolbar.AddHandler(Button.ClickEvent, new RoutedEventHandler(OnAuraToolbarClick));
        PalettePanel.AddHandler(Button.ClickEvent, new RoutedEventHandler(OnAuraPanelClick));
        AuraVariablesPanel.AddHandler(Button.ClickEvent, new RoutedEventHandler(OnAuraPanelClick));
        ApplyAuraEditorLayout();
    }

    private Button AuraToolbarButton(string tag) => AuraEditorToolbar.Children.OfType<Button>().Single(button => Equals(button.Tag, tag));

    private void OnAuraToolbarClick(object sender, RoutedEventArgs args)
    {
        if (!AuraState.Current.IsActive || args.OriginalSource is not Button { Tag: string action }) return;
        if (TrySelectAuraMode(action)) return;
        ApplyAuraToolbarAction(action);
    }

    private bool TrySelectAuraMode(string action)
    {
        switch (action)
        {
            case "AuraList": SelectAuraEditorMode(false, false); return true;
            case "AuraBlocks": SelectAuraEditorMode(false, true); return true;
            case "AuraGraph": SelectAuraEditorMode(true, false); return true;
            default: return false;
        }
    }

    private void ApplyAuraToolbarAction(string action)
    {
        switch (action)
        {
            case "AuraPalette": OpenAuraPalette(); break;
            case "AuraProject": ToggleAuraProjectToolbar(); break;
            case "AuraTree": ToggleAuraTree(); break;
            case "AuraVariables": ToggleAuraVariables(); break;
        }
    }

    private void OnAuraPanelClick(object sender, RoutedEventArgs args)
    {
        if (!AuraState.Current.IsActive || args.OriginalSource is not Button button) return;
        if (Equals(button.Tag, "AuraClosePalette")) CloseAuraPalette();
        if (Equals(button.Tag, "AuraDeclareVariable")) OnDeclareVariable(button, args);
    }

    private void OnAuraEditorChanged(object? sender, PropertyChangedEventArgs args)
    {
        _auraPaletteOpen = _auraTreeCollapsed = _auraVariablesCollapsed = _auraProjectToolbarOpen = false;
        ApplyBlockLayout();
        RefreshAuraVariables();
    }

    private void ApplyAuraEditorLayout()
    {
        if (!AuraState.Current.IsActive)
        {
            RestoreEditorLayout();
            return;
        }

        if (_normalColumns is null)
        {
            _normalColumns = EditorLayout.ColumnDefinitions.Select(column => (column.Width, column.MinWidth)).ToArray();
            _normalToolbarVisibility = BindingOperations.GetBindingBase(NormalToolbar, VisibilityProperty);
        }
        var list = Editor is not { GraphView: true } and not { VisualBlocks: true };
        ArrangeAuraColumns(list);
        ArrangeAuraEditorPanels(list);
        RefreshAuraVariables();
    }

    private void ArrangeAuraColumns(bool list)
    {
        SetAuraColumn(0, list && !_auraTreeCollapsed ? 210 : 0);
        SetAuraColumn(1, list && !_auraTreeCollapsed ? 6 : 0);
        EditorLayout.ColumnDefinitions[2].Width = new GridLength(1, GridUnitType.Star);
        SetAuraColumn(3, list && !_auraVariablesCollapsed ? 6 : 0);
        SetAuraColumn(4, list && !_auraVariablesCollapsed ? 280 : 0);
    }

    private void SetAuraColumn(int index, double width)
    {
        var column = EditorLayout.ColumnDefinitions[index];
        column.MinWidth = 0;
        column.Width = new GridLength(width);
    }

    private void ArrangeAuraEditorPanels(bool list)
    {
        MoveFlowToolbar(list);
        NormalToolbar.Visibility = _auraProjectToolbarOpen && Editor is not { GraphView: true } ? Visibility.Visible : Visibility.Collapsed;
        AuraToolbarButton("AuraProject").Visibility = Editor is { GraphView: true } ? Visibility.Collapsed : Visibility.Visible;
        var tree = AuraToolbarButton("AuraTree");
        var variables = AuraToolbarButton("AuraVariables");
        tree.Visibility = variables.Visibility = list ? Visibility.Visible : Visibility.Collapsed;
        tree.Content = _auraTreeCollapsed ? "Baum zeigen" : "Baum ausblenden";
        variables.Content = _auraVariablesCollapsed ? "Variablen zeigen" : "Variablen ausblenden";
        if (list)
        {
            Grid.SetColumn(FlowPanel, 0);
            Grid.SetColumnSpan(FlowPanel, 1);
            FlowPanel.Visibility = _auraTreeCollapsed ? Visibility.Collapsed : Visibility.Visible;
        }
        else ClearFlowPanelPlacement();
        Grid.SetColumn(PropertiesPanel, list ? 2 : 4);
        PropertiesPanel.Visibility = list ? Visibility.Visible : Visibility.Collapsed;
        AuraVariablesPanel.Visibility = list && !_auraVariablesCollapsed ? Visibility.Visible : Visibility.Collapsed;
        // Fixed compact columns make the middle editor usable at 1200×700;
        // the two side panels can independently be hidden for wider field editors.
        PaletteSplitter.Visibility = PropertiesSplitter.Visibility = Visibility.Collapsed;
        ApplyAuraPalette();
    }

    private void MoveFlowToolbar(bool toProperties)
    {
        if (toProperties && ReferenceEquals(FlowToolbar.Parent, FlowDock))
        {
            FlowDock.Children.Remove(FlowToolbar);
            AuraStepActions.Content = FlowToolbar;
        }
        else if (!toProperties && ReferenceEquals(AuraStepActions.Content, FlowToolbar))
        {
            AuraStepActions.Content = null;
            FlowDock.Children.Insert(1, FlowToolbar);
        }
        AuraStepActions.Visibility = toProperties ? Visibility.Visible : Visibility.Collapsed;
        FlowToolbarTitle.Visibility = toProperties ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ClearFlowPanelPlacement()
    {
        FlowPanel.ClearValue(Grid.ColumnProperty);
        FlowPanel.ClearValue(Grid.ColumnSpanProperty);
        FlowPanel.ClearValue(VisibilityProperty);
    }

    private void RestoreEditorLayout()
    {
        if (_normalColumns is not { } columns) return;
        MoveFlowToolbar(false);
        for (var index = 0; index < columns.Length; index++)
        {
            var column = EditorLayout.ColumnDefinitions[index];
            column.MinWidth = columns[index].Min;
            column.Width = columns[index].Width;
        }
        _normalColumns = null;
        ClearFlowPanelPlacement();
        if (_normalToolbarVisibility is { } binding) BindingOperations.SetBinding(NormalToolbar, VisibilityProperty, binding);
        _normalToolbarVisibility = null;
        Grid.SetColumn(PropertiesPanel, 4);
        AuraVariablesPanel.Visibility = Visibility.Collapsed;
        AuraDeclaredVariables.ItemsSource = null;
        PalettePanel.ClearValue(Grid.ColumnSpanProperty);
        PalettePanel.ClearValue(HorizontalAlignmentProperty);
        PalettePanel.ClearValue(WidthProperty);
        PalettePanel.ClearValue(Panel.ZIndexProperty);
        PalettePanel.ClearValue(Border.BackgroundProperty);
        var visibility = Editor is { VisualBlocks: true } or { GraphView: true } ? Visibility.Collapsed : Visibility.Visible;
        foreach (var panel in new FrameworkElement[] { PalettePanel, PropertiesPanel, PaletteSplitter, PropertiesSplitter })
            panel.Visibility = visibility;
    }

    private void RefreshAuraVariables()
    {
        if (!AuraState.Current.IsActive || !IsVisible || Editor is not { } editor) return;
        var definition = editor.Project.Definition;
        var node = editor.SelectedNode;
        AuraScopeName.Text = node is null ? "Hauptablauf · gültige Namen" : $"{node.Name} · gültige Namen";
        AuraDeclaredVariables.ItemsSource = ExpressionVariableChoices.ForNode(definition, node?.Id ?? definition.Root.Id);
    }

    private void ApplyAuraPalette()
    {
        Grid.SetColumnSpan(PalettePanel, 5);
        PalettePanel.HorizontalAlignment = HorizontalAlignment.Left;
        PalettePanel.Width = 340;
        Panel.SetZIndex(PalettePanel, 10);
        PalettePanel.SetResourceReference(Border.BackgroundProperty, "AuraToneFFFFFF");
        PalettePanel.Visibility = _auraPaletteOpen ? Visibility.Visible : Visibility.Collapsed;
    }

    internal bool OpenAuraPalette()
    {
        if (!AuraState.Current.IsActive || !IsVisible || DataContext is not ShellViewModel { IsDeveloper: true }) return false;
        _auraPaletteOpen = true;
        ApplyAuraPalette();
        PaletteSearchBox.Focus();
        PaletteSearchBox.SelectAll();
        return true;
    }

    internal bool CloseAuraPalette()
    {
        if (!_auraPaletteOpen) return false;
        _auraPaletteOpen = false;
        ApplyAuraPalette();
        return true;
    }

    private void ToggleAuraProjectToolbar()
    { _auraProjectToolbarOpen = !_auraProjectToolbarOpen; ApplyAuraEditorLayout(); }
    private void OpenAuraProjectToolbar()
    {
        if (!AuraState.Current.IsActive) return;
        _auraProjectToolbarOpen = true;
        ApplyAuraEditorLayout();
    }
    private void ToggleAuraTree()
    { _auraTreeCollapsed = !_auraTreeCollapsed; ApplyAuraEditorLayout(); }
    private void ToggleAuraVariables()
    { _auraVariablesCollapsed = !_auraVariablesCollapsed; ApplyAuraEditorLayout(); }

    private void SelectAuraEditorMode(bool graph, bool blocks)
    {
        if (Editor is not { } editor || !AuraState.Current.IsActive) return;
        FlushPendingInputs(this);
        CloseAuraPalette();
        editor.GraphView = graph;
        editor.VisualBlocks = blocks;
    }
}
