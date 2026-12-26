using System;
using System.Collections.Generic;
using System.Text.Json;
using HyPlayer.Platform.Serialization;

namespace HyPlayer.Features.History.Services;

internal sealed class SearchHistoryStore(Func<string?> read, Action<string> write, Action<Exception> report)
{
    private const int MaxJsonLength = 8 * 1024 / sizeof(char) - 1;

    public List<string> GetItems() => ReadItems() ?? [];

    private List<string>? ReadItems()
    {
        try
        {
            return JsonDefaults.Deserialize<List<string>>(read() ?? "[]") ?? [];
        }
        catch (JsonException error)
        {
            report(error);
            return [];
        }
        catch (Exception error)
        {
            report(error);
            return null;
        }
    }

    public void Add(string text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > MaxJsonLength) return;
        var items = ReadItems();
        if (items is null) return;

        try
        {
            items.RemoveAll(item => item == text);
            items.Insert(0, text);
            var json = JsonDefaults.Serialize(items);
            if (json.Length > MaxJsonLength)
            {
                var low = 1;
                var high = items.Count - 1;
                string? best = null;
                while (low <= high)
                {
                    var count = low + (high - low) / 2;
                    var candidate = JsonDefaults.Serialize(items.GetRange(0, count));
                    if (candidate.Length <= MaxJsonLength)
                    {
                        best = candidate;
                        low = count + 1;
                    }
                    else
                    {
                        high = count - 1;
                    }
                }

                if (best is null) return;
                json = best;
            }

            write(json);
        }
        catch (Exception error)
        {
            report(error);
        }
    }
}
