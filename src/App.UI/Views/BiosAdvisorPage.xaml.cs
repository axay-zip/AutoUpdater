using AutoUpdater.UI.ViewModels;
using Microsoft.UI.Xaml.Controls;

namespace AutoUpdater.UI.Views;

public sealed partial class BiosAdvisorPage : Page
{
    public BiosAdvisorPage()
    {
        ViewModel = App.GetService<BiosAdvisorViewModel>();
        InitializeComponent();
    }

    public BiosAdvisorViewModel ViewModel { get; }
}
