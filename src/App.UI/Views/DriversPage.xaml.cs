using System.Diagnostics;
using AutoUpdater.UI.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AutoUpdater.UI.Views;

public sealed partial class DriversPage : Page
{
    public DriversPage()
    {
        ViewModel = App.GetService<DriversViewModel>();
        InitializeComponent();
    }

    public DriversViewModel ViewModel { get; }

    /// <summary>Explicit confirmation before restarting; Windows gives a 60-second warning that can be cancelled with "shutdown /a".</summary>
    private async void OnRestartClick(object sender, RoutedEventArgs e)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Restart Windows?",
            Content = "Save your work first. Windows will restart in 60 seconds (run \"shutdown /a\" to abort).",
            PrimaryButtonText = "Restart in 60 s",
            CloseButtonText = "Not now",
            DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            var shutdown = Path.Combine(Environment.SystemDirectory, "shutdown.exe");
            Process.Start(new ProcessStartInfo(shutdown) { ArgumentList = { "/r", "/t", "60" }, UseShellExecute = false, CreateNoWindow = true });
        }
    }
}
