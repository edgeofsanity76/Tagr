using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;

namespace Tagr.App.ViewModels;

/// <summary>One heading in the grouped Match &amp; update list, for example an artist or an album.</summary>
public sealed class MatchGroup(string key, string sortKey) : ObservableCollection<MatchRow>
{
    public string Key { get; } = key;

    /// <summary>Groups are kept in this order (status groups follow the workflow, the rest are alphabetical).</summary>
    public string SortKey { get; } = sortKey;

    public string HeaderText => $"{Key}  ({Count:N0})";

    protected override void OnCollectionChanged(NotifyCollectionChangedEventArgs e)
    {
        base.OnCollectionChanged(e);
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(HeaderText)));
    }
}
