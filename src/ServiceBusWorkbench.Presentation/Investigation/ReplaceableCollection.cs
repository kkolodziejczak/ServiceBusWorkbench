using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;

namespace ServiceBusWorkbench.Presentation.Investigation;

/// <summary>A collection whose items can all be replaced with one announcement instead of one per item.</summary>
public sealed class ReplaceableCollection<T> : ObservableCollection<T>
{
    public void ReplaceAll(IReadOnlyList<T> items)
    {
        CheckReentrancy();
        Items.Clear();
        foreach (var item in items) Items.Add(item);
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
        OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }
}
