/**
 * @file
 * @brief WPF-Anbindung für Anwendungseinstellungen. Ereignisse und Bindings verbinden diese Ansicht mit ihrem Datenkontext.
 */

using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using Testumgebung.Presentation.ViewModels;

namespace Testumgebung.Desktop.Views;

public partial class SettingsView : UserControl
{
    private async void TestShutdownClick(object sender, RoutedEventArgs eventArgs)
    {
        if (sender is not FrameworkElement { DataContext: StationsViewModel vm }) return;
        vm.ConfirmRealShutdownTest = () => MessageBox.Show(Window.GetWindow(this), "Die Sequenz schaltet reale Ausgänge. Fortfahren?",
            "Abschaltsequenz testen", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
        try { await vm.TestShutdownAsync(); }
        finally { vm.ConfirmRealShutdownTest = null; }
    }
    private void OnSetLocalPassword(object sender, RoutedEventArgs eventArgs)
    {
        if ((DataContext as ShellViewModel)?.Session.CanDevelop != true || sender is not FrameworkElement { DataContext: RightsEditRow row }) return;
        new LocalPasswordWindow(row) { Owner = Window.GetWindow(this) }.ShowDialog();
    }

    private bool _syncing;
    private SettingsViewModel? _attached;

    public SettingsView()
    {
        InitializeComponent();
        // PasswordBox lässt sich nicht binden: aus dem ViewModel füllen (Anzeigen, Verwerfen) und Änderungen zurückschreiben.
        IsVisibleChanged += (_, _) => SyncPassword();
        DataContextChanged += (_, _) => Attach();
    }

    private SettingsViewModel? Settings => (DataContext as ShellViewModel)?.SettingsPage;

    private void Attach()
    {
        if (_attached is not null) _attached.PropertyChanged -= OnSettingsChanged;
        _attached = Settings;
        if (_attached is not null) _attached.PropertyChanged += OnSettingsChanged;
        SyncPassword();
    }

    private void OnSettingsChanged(object? sender, PropertyChangedEventArgs eventArgs)
    {
        if (eventArgs.PropertyName is null or "" or nameof(SettingsViewModel.MqttPassword) or nameof(SettingsViewModel.HttpHeaderValue)
            or nameof(SettingsViewModel.OpcUaPassword)) SyncPassword();
    }

    private void SyncPassword()
    {
        if (_syncing || Settings is not { } vm) return;
        _syncing = true;
        if (MqttPasswordBox.Password != vm.MqttPassword) MqttPasswordBox.Password = vm.MqttPassword;
        if (HttpHeaderBox.Password != vm.HttpHeaderValue) HttpHeaderBox.Password = vm.HttpHeaderValue;
        if (OpcUaPasswordBox.Password != vm.OpcUaPassword) OpcUaPasswordBox.Password = vm.OpcUaPassword;
        SmtpPasswordBox.Password = vm.Alarms.SmtpPassword ?? "";
        TeamsUrlBox.Password = vm.Alarms.TeamsUrl ?? "";
        _syncing = false;
    }

    private void SmtpPasswordChanged(object sender, RoutedEventArgs eventArgs)
    {
        if (!_syncing && Settings is { } vm) vm.Alarms.SmtpPassword = SmtpPasswordBox.Password;
    }

    private void TeamsUrlChanged(object sender, RoutedEventArgs eventArgs)
    {
        if (!_syncing && Settings is { } vm) vm.Alarms.TeamsUrl = TeamsUrlBox.Password;
    }

    private void MqttPasswordChanged(object sender, RoutedEventArgs eventArgs)
    {
        if (_syncing || Settings is not { } vm) return;
        _syncing = true;
        vm.MqttPassword = MqttPasswordBox.Password;
        _syncing = false;
    }

    private void HttpHeaderChanged(object sender, RoutedEventArgs eventArgs)
    {
        if (_syncing || Settings is not { } vm) return;
        _syncing = true;
        vm.HttpHeaderValue = HttpHeaderBox.Password;
        _syncing = false;
    }

    private void OpcUaPasswordChanged(object sender, RoutedEventArgs eventArgs)
    {
        if (_syncing || Settings is not { } vm) return;
        _syncing = true;
        vm.OpcUaPassword = OpcUaPasswordBox.Password;
        _syncing = false;
    }
}
