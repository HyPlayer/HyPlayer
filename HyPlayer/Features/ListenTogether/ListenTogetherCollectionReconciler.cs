using System;
using System.Collections.Generic;
using System.Linq;
using ObservableCollections;

namespace HyPlayer.Features.ListenTogether;

internal static class ListenTogetherCollectionReconciler
{
    internal static void Apply<T>(ObservableList<T> items, IReadOnlyList<T> snapshot,
        Func<T, string> key, Func<T, T, bool> sameContent)
    {
        var retained = snapshot.Select(key).ToHashSet(StringComparer.Ordinal);
        for (var i = items.Count - 1; i >= 0; i--)
            if (!retained.Contains(key(items[i]))) items.RemoveAt(i);

        for (var i = 0; i < snapshot.Count; i++)
        {
            var incoming = snapshot[i];
            if (i >= items.Count || key(items[i]) != key(incoming))
            {
                var existing = -1;
                for (var j = i + 1; j < items.Count; j++)
                    if (key(items[j]) == key(incoming)) { existing = j; break; }
                if (existing < 0) items.Insert(i, incoming);
                else items.Move(existing, i);
            }
            if (!sameContent(items[i], incoming)) items[i] = incoming;
        }
    }
}
