using HyPlayer.Features.History.Services;
using HyPlayer.Platform.Serialization;
using TUnit.Core;

namespace HyPlayer.Playback.Tests;

public sealed class HistoryServiceTests
{
    [Test]
    public void Stored_song_history_ids_are_normalized_for_provider_range_lookup()
    {
        var providerIds = HistoryService.BuildProviderSongIds(
            new[] { "123", "sg456", "", "789" },
            "sg");

        Ensure(providerIds.SequenceEqual(new[] { "sg123", "sg456", "sg789" }),
            "Raw and already-prefixed history IDs must produce valid provider song IDs without duplication.");
    }

    [Test]
    public void Search_history_evicts_only_the_oldest_items_needed_for_the_new_query()
    {
        const string query = "Mystic Light Quest";
        var items = Enumerable.Range(0, 148).Select(i => $"track{i:D3}").ToList();
        items[0] += new string('x', 4091 - JsonDefaults.Serialize(items).Length);
        var json = JsonDefaults.Serialize(items);
        Ensure(json.Length == 4091, "Expected an 8182-byte history.");
        var store = new SearchHistoryStore(() => json, value => json = value, error => throw error);
        store.Add(query);
        var saved = store.GetItems();
        Ensure(saved.SequenceEqual(items.Prepend(query).Take(147)), "Only the two oldest entries should be removed.");
        Ensure(json.Length < 4096, "The stored string must include space for the terminator.");
        store.Add(items[3]);
        Ensure(store.GetItems().SequenceEqual(saved.Where(item => item != items[3]).Prepend(items[3])),
            "Repeating a query should only move it to the front.");
    }

    [Test]
    public void Search_history_respects_serialized_size_and_preserves_history_for_oversized_queries()
    {
        var json = "[]";
        var store = new SearchHistoryStore(() => json, value => json = value, error => throw error);
        store.Add("oldest");
        var text = new string('a', 4095 - JsonDefaults.Serialize(new List<string> { "" }).Length);
        store.Add(text);
        Ensure(json.Length == 4095 && store.GetItems().SequenceEqual(new[] { text }), "Exact fit was discarded.");
        var before = json;
        store.Add(text + "x");
        store.Add(new string('曲', 1000));
        Ensure(json == before, "An oversized query must not wipe the previous history.");
    }

    [Test]
    public void Search_history_storage_failures_do_not_abort_search_or_overwrite_unread_history()
    {
        var errors = new List<Exception>();
        var writes = 0;
        var store = new SearchHistoryStore(() => throw new IOException(), _ => writes++, errors.Add);
        Ensure(store.GetItems().Count == 0, "Unreadable history should not break page initialization.");
        store.Add("Mystic Light Quest");
        Ensure(writes == 0 && errors.Count == 2, "Read failures should be reported without replacing history.");
        store = new SearchHistoryStore(() => "[]", _ => throw new UnauthorizedAccessException(), errors.Add);
        store.Add("Mystic Light Quest");
        Ensure(errors.Count == 3 && errors[^1] is UnauthorizedAccessException, "Write failure was not isolated.");
        var json = "[broken";
        store = new SearchHistoryStore(() => json, value => json = value, errors.Add);
        store.Add("Mystic Light Quest");
        Ensure(store.GetItems().SequenceEqual(new[] { "Mystic Light Quest" }), "Malformed JSON should recover.");
    }

    private static void Ensure(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
