using AutoUpdater.UI.ViewModels;
using Microsoft.UI.Xaml.Controls;

namespace AutoUpdater.UI.Views;

public sealed partial class AppsPage : Page
{
    public AppsPage()
    {
        ViewModel = App.GetService<AppsViewModel>();
        InitializeComponent();
    }

    public AppsViewModel ViewModel { get; }
}
