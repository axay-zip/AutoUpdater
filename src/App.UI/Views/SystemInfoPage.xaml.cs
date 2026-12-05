using AutoUpdater.UI.ViewModels;
using Microsoft.UI.Xaml.Controls;

namespace AutoUpdater.UI.Views;

public sealed partial class SystemInfoPage : Page
{
    public SystemInfoPage()
    {
        ViewModel = App.GetService<SystemInfoViewModel>();
        InitializeComponent();
    }

    public SystemInfoViewModel ViewModel { get; }
}
