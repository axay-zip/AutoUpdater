using AutoUpdater.UI.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AutoUpdater.UI.Controls;

public sealed partial class UpdateRowView : UserControl
{
    public static readonly DependencyProperty RowProperty = DependencyProperty.Register(
        nameof(Row), typeof(UpdateRowViewModel), typeof(UpdateRowView), new PropertyMetadata(null, (d, _) => ((UpdateRowView)d).Bindings.Update()));

    public UpdateRowView()
    {
        InitializeComponent();
    }

    public UpdateRowViewModel? Row
    {
        get => (UpdateRowViewModel?)GetValue(RowProperty);
        set => SetValue(RowProperty, value);
    }
}
