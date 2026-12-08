using System.ComponentModel;
using AutoUpdater.UI.Services;
using AutoUpdater.UI.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;

namespace AutoUpdater.UI.Controls;

/// <summary>Inline failure-diagnosis and manual-remediation drawer bound to one <see cref="UpdateRowViewModel"/>.</summary>
public sealed partial class RemediationPanel : UserControl, INotifyPropertyChanged
{
    public static readonly DependencyProperty RowProperty = DependencyProperty.Register(
        nameof(Row), typeof(UpdateRowViewModel), typeof(RemediationPanel), new PropertyMetadata(null, OnRowChanged));

    // Only these URI schemes may be opened from remediation links.
    private static readonly string[] AllowedSchemes = ["https", "ms-settings", "ms-windows-store"];

    public RemediationPanel()
    {
        InitializeComponent();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public UpdateRowViewModel? Row
    {
        get => (UpdateRowViewModel?)GetValue(RowProperty);
        set => SetValue(RowProperty, value);
    }

    public bool HasRow => Row is not null;

    public int DetailCount => Row?.Details.Count ?? 0;

    /// <summary>Main action ("Update now", "Install driver", or "Retry …" after a failure); hidden while queued, updating or done.</summary>
    public bool CanRunAction => Row is { CanUpdate: true } r && r.State is RowState.Failed or RowState.Ready or RowState.Skipped;

    public bool CanRetryInteractive => Row is { CanUpdate: true, IsDriver: false, IsFailed: true };

    private static void OnRowChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var panel = (RemediationPanel)d;
        if (e.OldValue is UpdateRowViewModel oldRow)
        {
            oldRow.PropertyChanged -= panel.OnRowPropertyChanged;
        }

        if (e.NewValue is UpdateRowViewModel newRow)
        {
            newRow.PropertyChanged += panel.OnRowPropertyChanged;
        }

        panel.RaiseAll();
    }

    private void OnRowPropertyChanged(object? sender, PropertyChangedEventArgs e) => RaiseAll();

    private void RaiseAll()
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasRow)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DetailCount)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CanRunAction)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CanRetryInteractive)));
    }

    private async void OnActionClick(object sender, RoutedEventArgs e)
    {
        if (Row is not { } row)
        {
            return;
        }

        var updater = App.GetService<UpdateCoordinator>();
        if (row.IsDriver)
        {
            await updater.InstallDriversAsync([row], App.GetService<DriversViewModel>().CreateRestorePoint);
        }
        else
        {
            await updater.UpdateAppsAsync([row]);
        }
    }

    private async void OnInteractiveClick(object sender, RoutedEventArgs e)
    {
        if (Row is { } row)
        {
            await App.GetService<UpdateCoordinator>().UpdateAppsAsync([row], interactive: true);
        }
    }

    private void OnExplainClick(object sender, RoutedEventArgs e)
    {
        if (Row is { } row)
        {
            App.GetService<UpdateCoordinator>().ExplainManual(row);
        }
    }

    private void OnCopyClick(object sender, RoutedEventArgs e)
    {
        if (Row is { } row)
        {
            var package = new DataPackage();
            package.SetText(UpdateCoordinator.BuildDiagnosticsText(row));
            Clipboard.SetContent(package);
        }
    }

    private async void OnLinkClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string uri } && Uri.TryCreate(uri, UriKind.Absolute, out var parsed)
            && AllowedSchemes.Contains(parsed.Scheme, StringComparer.OrdinalIgnoreCase))
        {
            await Windows.System.Launcher.LaunchUriAsync(parsed);
        }
    }
}
