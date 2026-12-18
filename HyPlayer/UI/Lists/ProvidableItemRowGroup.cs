using System;
using System.Collections.Generic;
using CommunityToolkit.Mvvm.ComponentModel;
using ObservableCollections;

namespace HyPlayer.UI.Lists;

public sealed partial class ProvidableItemRowGroup : ObservableObject, IDisposable
{
    public ProvidableItemRowGroup(string key, IEnumerable<ProvidableItemRowViewModel> items)
    {
        Key = key;
        Rows = new ObservableList<ProvidableItemRowViewModel>(items);
        Items = Rows.ToNotifyCollectionChanged();
    }

    public string Key { get; }
    public ObservableList<ProvidableItemRowViewModel> Rows { get; }
    public NotifyCollectionChangedSynchronizedViewList<ProvidableItemRowViewModel> Items { get; }
    [ObservableProperty] public partial bool ShowHeader { get; set; }

    public void Dispose() => Items.Dispose();

    public override string ToString()
    {
        return Key;
    }
}
