using System.Collections.Specialized;
using System.ComponentModel;
using AutoUpdater.UI.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AutoUpdater.UI.Views;

public sealed partial class SecurityPage : Page, INotifyPropertyChanged
{
    // Links from findings may open web pages, Settings or Windows Security only.
    private static readonly string[] AllowedSchemes = ["https", "ms-settings", "windowsdefender"];

    public SecurityPage()
    {
        ViewModel = App.GetService<SecurityViewModel>();
        InitializeComponent();
        ViewModel.Findings.CollectionChanged += OnFindingsChanged;
        ViewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SecurityViewModel.SelectedFinding))
            {
                Raise(nameof(HasSelection));
                Raise(nameof(CanUpdateSelected));
            }
        };
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public SecurityViewModel ViewModel { get; }

    public bool HasFindings => ViewModel.Findings.Count > 0;

    public bool HasSelection => ViewModel.SelectedFinding is not null;

    public bool CanUpdateSelected => ViewModel.SelectedFinding?.CanUpdate == true;

    private void OnFindingsChanged(object? sender, NotifyCollectionChangedEventArgs e) => Raise(nameof(HasFindings));

    private void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    private void OnSectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args) =>
        ViewModel.SelectedSection = sender.Items.IndexOf(sender.SelectedItem);

    private async void OnLinkClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string uri } && Uri.TryCreate(uri, UriKind.Absolute, out var parsed)
            && AllowedSchemes.Contains(parsed.Scheme, StringComparer.OrdinalIgnoreCase))
        {
            await Windows.System.Launcher.LaunchUriAsync(parsed);
        }
    }
}
