using AutoUpdater.UI.ViewModels;
using Microsoft.UI.Xaml.Controls;

namespace AutoUpdater.UI.Views;

public sealed partial class ActivityPage : Page
{
    public ActivityPage()
    {
        ViewModel = App.GetService<ActivityViewModel>();
        InitializeComponent();
    }

    public ActivityViewModel ViewModel { get; }
}
