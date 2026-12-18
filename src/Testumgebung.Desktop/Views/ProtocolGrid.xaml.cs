/**
 * @file
 * @brief WPF-Anbindung für Protokolltabelle. Ereignisse und Bindings verbinden diese Ansicht mit ihrem Datenkontext.
 */

using System.Collections.Specialized;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Testumgebung.Presentation.ViewModels;

namespace Testumgebung.Desktop.Views;

/// <summary>Protokolltabelle eines Prüfplatzes; scrollt automatisch zum neuesten Eintrag.</summary>
public partial class ProtocolGrid : UserControl
{
    private INotifyCollectionChanged? _source;
    public bool EnableDeveloperNavigation { get; set; }

    private void OnRowMouse(object sender, MouseButtonEventArgs args)
    {
        if (!EnableDeveloperNavigation || NavigationRowMenu.Shell(this) is not { } shell ||
            NavigationRowMenu.Row(ProtocolTable, args) is not { DataContext: ProtocolEntry entry } row) return;
        if (args.ChangedButton == MouseButton.Right)
        {
            NavigationRowMenu.Open(row, shell, entry.NodeId, entry.Program, entry.Version, entry.NodePath,
                string.Join("\t", entry.TimeText, entry.Text, entry.Value, entry.Unit, entry.Limits, entry.RatingText, entry.StatusText));
            args.Handled = true;
        }
        else if (args.ClickCount == 2 && shell.Session.CanDevelop && entry.NodeId is not null)
        {
            shell.ShowNodeInEditor(entry.NodeId, entry.Program, entry.Version, entry.NodePath);
            args.Handled = true;
        }
    }

    public ProtocolGrid()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Attach();
    }

    private void Attach()
    {
        if (_source is not null) _source.CollectionChanged -= OnChanged;
        _source = (DataContext as StationViewModel)?.Protocol;
        if (_source is not null) _source.CollectionChanged += OnChanged;
    }

    private void OnChanged(object? sender, NotifyCollectionChangedEventArgs eventArgs)
    {
        if (eventArgs.Action != NotifyCollectionChangedAction.Add || !IsVisible) return;
        Dispatcher.InvokeAsync(() =>
        {
            var count = ProtocolTable.Items.Count;
            if (count > 0) ProtocolTable.ScrollIntoView(ProtocolTable.Items[count - 1]);
        }, DispatcherPriority.Background);
    }
}
