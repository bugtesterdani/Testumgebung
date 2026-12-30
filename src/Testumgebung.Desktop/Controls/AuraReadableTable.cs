using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using Testumgebung.Desktop.Themes;

namespace Testumgebung.Desktop.Controls;

/// <summary>Session-only column sizing for existing WPF DataGrids.</summary>
public static class AuraReadableTable
{
    private static readonly ConditionalWeakTable<DataGrid, Controller> Controllers = new();

    public static readonly DependencyProperty MinimumColumnWidthProperty = DependencyProperty.RegisterAttached(
        "MinimumColumnWidth", typeof(double), typeof(AuraReadableTable), new PropertyMetadata(0d, OnConfigurationChanged));
    public static void SetMinimumColumnWidth(DependencyObject table, double value) => table.SetValue(MinimumColumnWidthProperty, value);
    public static double GetMinimumColumnWidth(DependencyObject table) => (double)table.GetValue(MinimumColumnWidthProperty);

    public static readonly DependencyProperty AutoRowHeightProperty = DependencyProperty.RegisterAttached(
        "AutoRowHeight", typeof(bool), typeof(AuraReadableTable), new PropertyMetadata(false, OnConfigurationChanged));
    public static void SetAutoRowHeight(DependencyObject table, bool value) => table.SetValue(AutoRowHeightProperty, value);
    public static bool GetAutoRowHeight(DependencyObject table) => (bool)table.GetValue(AutoRowHeightProperty);

    private static void OnConfigurationChanged(DependencyObject element, DependencyPropertyChangedEventArgs args)
    {
        if (element is DataGrid grid) Controllers.GetValue(grid, static table => new Controller(table)).Apply();
    }

    private sealed record ColumnLayout(DataGridColumn Column, DataGridLength Width);
    private sealed record NormalLayout(double MinColumnWidth, ScrollBarVisibility Scroll, double RowHeight,
        double MinRowHeight, ColumnLayout[] Columns);

    private sealed class Controller
    {
        private readonly DataGrid _grid;
        private NormalLayout? _normal;

        public Controller(DataGrid grid)
        {
            _grid = grid;
            grid.Loaded += (_, _) => Apply();
            PropertyChangedEventManager.AddHandler(AuraState.Current, OnAuraChanged, nameof(AuraState.IsActive));
        }

        private void OnAuraChanged(object? sender, PropertyChangedEventArgs args) => Apply();

        public void Apply()
        {
            if (AuraState.Current.IsActive)
            {
                if (_normal is null && _grid.IsLoaded) EnterAura();
            }
            else if (_normal is { } normal) RestoreNormal(normal);
        }

        private void EnterAura()
        {
            // Capture before the minimum-width change. WPF's star-column
            // width contains a cached desired/display size, not just its weight.
            _normal = new(_grid.MinColumnWidth, _grid.HorizontalScrollBarVisibility, _grid.RowHeight, _grid.MinRowHeight,
                _grid.Columns.Select(column => new ColumnLayout(column, column.Width)).ToArray());
            _grid.SetCurrentValue(DataGrid.MinColumnWidthProperty, GetMinimumColumnWidth(_grid));
            _grid.SetCurrentValue(DataGrid.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Auto);
            if (!GetAutoRowHeight(_grid)) return;
            _grid.SetCurrentValue(DataGrid.RowHeightProperty, double.NaN);
            _grid.SetCurrentValue(DataGrid.MinRowHeightProperty, 28d);
        }

        private void RestoreNormal(NormalLayout normal)
        {
            _normal = null;
            _grid.SetCurrentValue(DataGrid.MinColumnWidthProperty, normal.MinColumnWidth);
            _grid.SetCurrentValue(DataGrid.HorizontalScrollBarVisibilityProperty, normal.Scroll);
            _grid.SetCurrentValue(DataGrid.RowHeightProperty, normal.RowHeight);
            _grid.SetCurrentValue(DataGrid.MinRowHeightProperty, normal.MinRowHeight);
            foreach (var column in normal.Columns)
            {
                if (!_grid.Columns.Contains(column.Column)) continue;
                // Force a fresh WPF column calculation before restoring the
                // complete original width. Restoring only MinColumnWidth can
                // retain the wider Aura scrollbar and altered star widths.
                column.Column.SetCurrentValue(DataGridColumn.WidthProperty, DataGridLength.Auto);
                column.Column.SetCurrentValue(DataGridColumn.WidthProperty, column.Width);
            }
            _grid.InvalidateMeasure();
        }
    }
}
