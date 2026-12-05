using AutoUpdater.UI.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AutoUpdater.UI.Views;

public sealed partial class SettingsPage : Page
{
    public SettingsPage()
    {
        ViewModel = App.GetService<SettingsViewModel>();
        InitializeComponent();
        Loaded += (_, _) => ViewModel.Reload();
    }

    public SettingsViewModel ViewModel { get; }

    private void OnRemoveExclusion(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string id })
        {
            ViewModel.RemoveExclusionCommand.Execute(id);
        }
    }

    private void OnRemovePin(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string entry })
        {
            ViewModel.RemovePinCommand.Execute(entry);
        }
    }
}
