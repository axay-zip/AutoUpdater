using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AutoUpdater.UI.ViewModels;

/// <summary>
/// Tri-state "Select all" for a list of rows. Only rows that can actually be updated are affected
/// (problems, manual-only apps and offers for absent hardware are never selected).
/// Checked = all selectable rows selected, unchecked = none, indeterminate = some.
/// </summary>
public sealed partial class SelectAllTracker : ObservableObject
{
    private readonly ObservableCollection<UpdateRowViewModel> rows;
    private bool updating;

    public SelectAllTracker(ObservableCollection<UpdateRowViewModel> rows)
    {
        this.rows = rows;
        rows.CollectionChanged += OnCollectionChanged;
        OnCollectionChanged(this, new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }

    /// <summary>Bound two-way to the "Select all" CheckBox.</summary>
    public bool? IsAllSelected
    {
        get
        {
            var selectable = rows.Where(r => r.CanUpdate).ToList();
            var selected = selectable.Count(r => r.IsSelected);
            return selected == 0 ? false : selected == selectable.Count ? true : null;
        }
        set
        {
            // The CheckBox binding is two-way, so every state the tracker publishes (e.g. "indeterminate" right after
            // the user ticks one row) is written straight back here. Those echoes must be ignored; otherwise ticking a
            // single row was read as "deselect all" and immediately unticked it again.
            var current = IsAllSelected;
            if (value is null || value == current)
            {
                return;
            }

            // A real click: unchecked -> select all, checked -> deselect all. A click on the indeterminate box arrives
            // as false (the CheckBox is not three-state); like File Explorer, that selects everything.
            var select = value == true || current is null;
            updating = true;
            foreach (var r in rows.Where(r => r.CanUpdate))
            {
                r.IsSelected = select;
            }

            updating = false;
            Raise();
        }
    }

    public bool HasSelectable => rows.Any(r => r.CanUpdate);

    public int SelectedCount => rows.Count(r => r.CanUpdate && r.IsSelected);

    public string SummaryText => HasSelectable ? $"{SelectedCount} of {rows.Count(r => r.CanUpdate)} selected" : "Nothing to select";

    public IReadOnlyList<UpdateRowViewModel> SelectedRows => rows.Where(r => r.CanUpdate && r.IsSelected).ToList();

    private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        // Rows are shared between pages and lists are rebuilt with Clear(), which does not report removed items,
        // so keep the subscription set in sync with the collection instead of trusting the event args.
        var current = rows.ToHashSet();
        foreach (var r in subscribed.Where(r => !current.Contains(r)).ToList())
        {
            r.PropertyChanged -= OnRowChanged;
            subscribed.Remove(r);
        }

        foreach (var r in current.Where(subscribed.Add))
        {
            r.PropertyChanged += OnRowChanged;
        }

        Raise();
    }

    private readonly HashSet<UpdateRowViewModel> subscribed = [];

    private void OnRowChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!updating && e.PropertyName == nameof(UpdateRowViewModel.IsSelected))
        {
            Raise();
        }
    }

    private void Raise()
    {
        OnPropertyChanged(nameof(IsAllSelected));
        OnPropertyChanged(nameof(HasSelectable));
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(SummaryText));
        OnPropertyChanged(nameof(SelectedRows));
    }
}
