using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.DependencyInjection;
using HyPlayer.NeteaseProvider.Models;
using HyPlayer.PlayCore.Abstraction.Interfaces.ProvidableItem;
using HyPlayer.PlayCore.Abstraction.Interfaces.Provider;
using HyPlayer.PlayCore.Abstraction.Models;
using HyPlayer.PlayCore.Abstraction.Models.Containers;
using HyPlayer.PlayCore.Abstraction.Models.SingleItems;

namespace HyPlayer.UI.Lists;

public sealed class ProvidableItemDisplayResolver
{
    private const int MatchedLyricLineLimit = 2;
    private const int MatchedLyricLineLength = 60;

    private readonly IProviderKnownTypeIds _knownTypeIds;

    public ProvidableItemDisplayResolver(IProviderKnownTypeIds knownTypeIds)
    {
        _knownTypeIds = knownTypeIds;
    }

    public async Task<ProvidableItemRowViewModel> CreateRowAsync(ProvidableItemBase item, int order,
        CancellationToken cancellationToken = default)
    {
        var creators = item is IHasCreators creatorsProvider
            ? await creatorsProvider.GetCreatorsAsync(cancellationToken) ?? []
            : [];
        var aliases = item is IHasAliases aliasProvider ? aliasProvider.Aliases ?? [] : [];
        var translation = item is IHasTranslation translationProvider ? translationProvider.Translation : null;
        var album = item is SingleSongBase sg ? sg.Album?.Name : null;
        var track = item as IHasTrackMetadata;
        var coverUrl = await TryGetCoverUrlAsync(item, cancellationToken);

        return new ProvidableItemRowViewModel
        {
            Item = item,
            Order = order,
            Translation = string.IsNullOrEmpty(translation) ? null : $"({translation})",
            Title = item.Name ?? item.ActualId ?? string.Empty,
            LineOne = string.Join(" / ", creators.Select(t => t.Name) ?? []),
            LineTwo = album,
            LineThree = item is NeteaseLyricSearchItem { MatchedLyrics.Count: > 0 } lyricMatch
                ? SummarizeMatchedLyrics(lyricMatch.MatchedLyrics)
                : string.Join(" / ", aliases),
            CoverUrl = coverUrl,
            CanOpenCreators = creators.Count > 0,
            CanDownload = item.TypeId == _knownTypeIds.SingleSongTypeId,
            IsAvailable = true,
            Creators = creators,
            Album = item is SingleSongBase song ? song.Album : item as AlbumBase,
            GroupKey = string.IsNullOrWhiteSpace(track?.DiscName) ? string.Empty : track.DiscName
        };
    }

    public static ProvidableItemDisplayResolver CreateDefault()
    {
        return new ProvidableItemDisplayResolver(
            Ioc.Default.GetRequiredService<IProviderKnownTypeIds>());
    }

    internal static string SummarizeMatchedLyrics(IReadOnlyList<string> matchedLines)
    {
        return string.Join("   ", matchedLines
            .Select(line => line?.Trim() ?? string.Empty)
            .Where(line => line.Length > 0)
            .Take(MatchedLyricLineLimit)
            .Select(line => line.Length > MatchedLyricLineLength
                ? line[..MatchedLyricLineLength].TrimEnd() + "…"
                : line));
    }

    private static async Task<string?> TryGetCoverUrlAsync(object? item, CancellationToken cancellationToken)
    {
        if (item is not IHasCover coverProvider)
            return null;

        var result = await coverProvider.GetCoverAsync(ctk: cancellationToken);
        return result is IResourceResultOf<Uri?> uriResult
            ? (await uriResult.GetResourceAsync(cancellationToken))?.GetLeftPart(UriPartial.Path)
            : null;
    }
}
