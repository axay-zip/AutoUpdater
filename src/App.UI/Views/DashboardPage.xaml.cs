using System.Collections.Specialized;
using System.ComponentModel;
using AutoUpdater.UI.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace AutoUpdater.UI.Views;

public sealed partial class DashboardPage : Page, INotifyPropertyChanged
{
    public DashboardPage()
    {
        ViewModel = App.GetService<DashboardViewModel>();
        Shell = App.GetService<ShellViewModel>();
        InitializeComponent();
        ViewModel.PendingRows.CollectionChanged += OnPendingChanged;

        // Gamepad shortcuts (Y = update all, X = scan). VirtualKey.Gamepad* values cannot be parsed from XAML text.
        HandheldUpdateAll.KeyboardAccelerators.Add(new KeyboardAccelerator { Key = VirtualKey.GamepadY });
        HandheldScan.KeyboardAccelerators.Add(new KeyboardAccelerator { Key = VirtualKey.GamepadX });
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public DashboardViewModel ViewModel { get; }

    public ShellViewModel Shell { get; }

    public bool HasPending => ViewModel.PendingRows.Count > 0;

    private void OnPendingChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasPending)));

    private void OnTileClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string target } && App.MainWindowInstance is MainWindow window)
        {
            window.NavigateTo(target);
        }
    }
}
