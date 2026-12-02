using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;

namespace ServiceBusWorkbench.Presentation.Investigation;

/// <summary>Listed messages that can be replaced with one announcement instead of one per row.</summary>
public sealed class MessageRowList : ObservableCollection<MessageRow>
{
    public void ReplaceAll(IEnumerable<MessageRow> rows)
    {
        CheckReentrancy();
        Items.Clear();
        foreach (var row in rows) Items.Add(row);
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
        OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }
}
