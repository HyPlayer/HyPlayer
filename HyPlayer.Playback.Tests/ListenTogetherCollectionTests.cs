using System.Collections.Specialized;
using HyPlayer.Features.ListenTogether;
using HyPlayer.PlayCore.Abstraction.Models;
using ObservableCollections;
using TUnit.Core;

namespace HyPlayer.Playback.Tests;

public sealed class ListenTogetherCollectionTests
{
    [Test]
    public void Identical_room_snapshot_preserves_rows_and_emits_no_notifications()
    {
        var items = new ObservableList<ProviderMultiListenTogetherQueueItem>(new[] { Item("a"), Item("b") });
        var original = items.ToArray();
        using var view = items.ToNotifyCollectionChanged();
        var notifications = 0;
        view.CollectionChanged += (_, _) => notifications++;

        Apply(items, [Item("a"), Item("b")]);

        Check(notifications == 0, "An unchanged room snapshot refreshed rows.");
        Check(ReferenceEquals(items[0], original[0]) && ReferenceEquals(items[1], original[1]), "Unchanged rows were recreated.");
    }

    [Test]
    public void Add_remove_move_and_metadata_change_update_only_affected_rows()
    {
        var items = new ObservableList<ProviderMultiListenTogetherQueueItem>(new[] { Item("a"), Item("b"), Item("c") });
        var a = items[0];
        var c = items[2];
        using var view = items.ToNotifyCollectionChanged();
        var actions = new List<NotifyCollectionChangedAction>();
        view.CollectionChanged += (_, e) => actions.Add(e.Action);

        Apply(items, [Item("c"), Item("d"), Item("a")]);
        Check(items.Select(i => i.EntryId).SequenceEqual(new[] { "c", "d", "a" }), "The queue order is incorrect.");
        Check(ReferenceEquals(items[0], c) && ReferenceEquals(items[2], a), "Moving recreated retained rows.");
        Check(actions.SequenceEqual(new[] { NotifyCollectionChangedAction.Remove, NotifyCollectionChangedAction.Move,
            NotifyCollectionChangedAction.Add }), "The update changed unaffected rows.");
        actions.Clear();
        Apply(items, [Item("c", true), Item("d"), Item("a")]);
        Check(actions.SequenceEqual(new[] { NotifyCollectionChangedAction.Replace }), "Playing status should replace just one row.");
        Check(ReferenceEquals(items[2], a), "Metadata update recreated an unrelated row.");
        Apply(items, []);
        Check(items.Count == 0 && !actions.Contains(NotifyCollectionChangedAction.Reset), "Empty snapshots reset the collection.");
    }

    [Test]
    public void Repeated_songs_remain_distinct_recommendations()
    {
        var items = new ObservableList<ProviderMultiListenTogetherQueueItem>(new[] { Item("first"), Item("second") });
        var first = items[0];
        var second = items[1];
        Apply(items, [Item("second"), Item("first"), Item("third")]);
        Check(items.Count == 3 && ReferenceEquals(items[0], second) && ReferenceEquals(items[1], first),
            "Matching by song ID merged separate recommendations.");
    }

    [Test]
    public void Member_metadata_changes_preserve_other_members()
    {
        var a = new ProviderListenTogetherUser { UserId = "a", Nickname = "A", AvatarUrl = "first" };
        var b = new ProviderListenTogetherUser { UserId = "b", Nickname = "B", AvatarUrl = "second" };
        var items = new ObservableList<ProviderListenTogetherUser>(new[] { a, b });
        var changed = new ProviderListenTogetherUser { UserId = "b", Nickname = "New name", AvatarUrl = "new avatar" };
        ListenTogetherCollectionReconciler.Apply(items, new[] { a, changed }, i => i.UserId,
            (x, y) => x.Nickname == y.Nickname && x.AvatarUrl == y.AvatarUrl);
        Check(ReferenceEquals(items[0], a) && ReferenceEquals(items[1], changed), "Member changes affected unrelated members.");
    }

    private static ProviderMultiListenTogetherQueueItem Item(string entry, bool playing = false) => new()
        { EntryId = entry, ItemId = "same-song", Title = "Song", IsPlaying = playing };

    private static void Apply(ObservableList<ProviderMultiListenTogetherQueueItem> items,
        ProviderMultiListenTogetherQueueItem[] snapshot) =>
        ListenTogetherCollectionReconciler.Apply(items, snapshot, i => i.EntryId,
            (a, b) => a.Title == b.Title && a.IsPlaying == b.IsPlaying);

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
