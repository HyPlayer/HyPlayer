using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Windows.Storage;
using ALRC.Converters;
using ALRC.Converters.Enhancers;
using HyPlayer.Domain.Lyrics;
using HyPlayer.Domain.Lyrics.LyricParser.Abstraction;
using HyPlayer.Domain.Settings;
using HyPlayer.Features.Lyrics.Services.ThirdParty;
using HyPlayer.Features.Playback.Services;
using HyPlayer.NeteaseProvider.Models;
using HyPlayer.Platform.Runtime.Background;
using HyPlayer.PlayCore.Abstraction.Interfaces.Provider;
using HyPlayer.PlayCore.Abstraction.Models;
using HyPlayer.PlayCore.Abstraction.Models.Lyric;
using HyPlayer.PlayCore.Abstraction.Models.SingleItems;
using LrcConverter = ALRC.Converters.LrcConverter;

namespace HyPlayer.Features.Lyrics.Services;

/// <summary>
///     歌词服务 — 负责歌词加载和逐行同步。
/// </summary>
public sealed partial class LyricService(
    ILyricProvidable lyricProvider,
    PlaybackStateService state,
    LyricSettings setting,
    IBackgroundTaskRunner taskRunner,
    IKawazuStateService kawazuState,
    System.Net.Http.HttpClient http,
    LyricSourcePreferences sourcePreferences) : ILyricService
{
    /// <inheritdoc />
    public HyLyricInfo CurrentLyricInfo => state.LyricInfo;

    /// <inheritdoc />
    public int CurrentLyricIndex => state.LyricIndex;

    /// <inheritdoc />
    public TimeSpan LyricOffset { get; set; }

    private readonly object _loadSync = new();
    private LyricLoad? _currentLoad;
    private readonly AmllLyricClient _amll = new(http, setting);

    /// <inheritdoc />
    public Task LoadLyricsAsync(SingleSongBase providerItem, CancellationToken ct = default) =>
        LoadLyricsAsync(providerItem, false, ct);

    public Task ReloadLyricsAsync(SingleSongBase providerItem, CancellationToken ct = default) =>
        LoadLyricsAsync(providerItem, true, ct);

    private async Task LoadLyricsAsync(SingleSongBase providerItem, bool forceRefresh, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        LyricLoad load;
        int version;
        lock (_loadSync)
        {
            if (forceRefresh && !ReferenceEquals(state.NowPlayingProviderItem, providerItem)) return;
            if (_currentLoad is { } current && (forceRefresh || !current.Reusable || !current.Matches(providerItem)))
            {
                current.Cancel();
                _currentLoad = null;
            }

            load = _currentLoad ??= StartLoad(providerItem);
            bool IsCurrent() => state.NowPlayingProviderItem is { } song && load.Matches(song);
            version = load.Attach(info =>
            {
                if (IsCurrent()) PublishLyrics(info);
            }, () =>
            {
                if (IsCurrent()) PublishPendingLyrics();
            });
        }

        try
        {
            await load.Completion.WaitAsync(ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            load.Detach(version);
            throw;
        }
    }

    private LyricLoad StartLoad(SingleSongBase providerItem)
    {
        var load = new LyricLoad(providerItem, (owner, token) => ResolveLyricsAsync(providerItem, owner, token));
        taskRunner.Forget(load.Completion);
        return load;
    }

    private void PublishLyrics(HyLyricInfo lyricInfo)
    {
        if (!ReferenceEquals(state.LyricInfo, lyricInfo))
        {
            state.LyricInfo = lyricInfo;
            state.LyricIndex = 0;
            Tick(state.Position);
        }

        state.IsLyricPending = false;
    }

    private void PublishPendingLyrics()
    {
        state.IsLyricPending = true;
        state.LyricInfo = new HyLyricInfo();
        state.LyricIndex = 0;
    }

    private const string NoLyricText = "无歌词 请欣赏";
    private const string NeteaseNoLyricText = "暂无歌词";
    private const string AmllSourceName = "amll-ttml-db";
    private const string LyricFailedText = "歌词获取失败";

    private sealed record ProviderLyric(PureLyricInfo Info, bool Missing);

    private async Task ResolveLyricsAsync(SingleSongBase providerItem, LyricLoad load, CancellationToken ct)
    {
        var providerLyric = await LoadProviderLyricAsync(providerItem, ct, load);
        var lyricInfo = await ConvertPureLyricInfoAsync(providerLyric.Info, GetArtistText(providerItem));

        ct.ThrowIfCancellationRequested();
        if (!providerLyric.Missing && HasDisplayableLyrics(lyricInfo, providerItem) && !IsNoLyricPlaceholder(lyricInfo))
            load.Original = lyricInfo;
        load.Report(lyricInfo);

        if (!setting.EnableAmllTtmlDb || Platform.Playback.MediaSources.NeteaseTrack.IdOf(providerItem) is not { Length: > 0 } id)
            return;
        load.Amll = await _amll.FetchByNcmIdAsync(id, ct);
        ct.ThrowIfCancellationRequested();
        if (load.Amll is not null && (load.Original is null || sourcePreferences.Get(providerItem) != LyricSourceKind.Own))
            load.Report(load.Amll);

    }

    public void Tick(TimeSpan position)
    {
        var lyrics = state.LyricInfo.Lyrics;
        if (lyrics == null || lyrics.Count == 0)
        {
            state.LyricIndex = 0;
            return;
        }

        var idx = state.LyricIndex;
        if (idx >= lyrics.Count || idx < 0) idx = 0;

        var realPos = position - LyricOffset;
        var changed = false;

        // 进度回溯
        if (lyrics[idx].LyricLine.StartTime > realPos)
        {
            idx = lyrics.FindLastIndex(t => t.LyricLine.StartTime <= realPos) - 1;
            if (idx == -2) idx = -1;
            changed = true;
        }

        // 正常滚动
        try
        {
            if (idx == 0 && lyrics.Count != 1) changed = false;
            while (lyrics.Count > idx + 1 && lyrics[idx + 1].LyricLine.StartTime <= realPos)
            {
                idx++;
                changed = true;
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Lyric error: {ex.Message}");
        }

        if (changed) state.LyricIndex = idx;
    }

    public async Task<HyLyricInfo?> ImportLyricsAsync(StorageFile lyricFile, SingleSongBase? currentSong,
        CancellationToken ct = default)
    {
        var content = await FileIO.ReadTextAsync(lyricFile).AsTask(ct);
        var lyricInfo = await ConvertAlrcLyricAsync(content, lyricFile.FileType, "本地歌词", lyricFile.Path);
        lock (_loadSync)
        {
            if (!ReferenceEquals(currentSong, state.NowPlayingProviderItem)) return null;
            if (currentSong is not null && _currentLoad is { } current && current.Matches(currentSong))
                current.Override(lyricInfo);
        }

        return lyricInfo;
    }

    public LyricSourceKind GetLyricSourceChoice(SingleSongBase song) => sourcePreferences.Get(song);

    public LyricSourceKind? CurrentLyricSource => IsLyricSource(state.LyricInfo, AmllSourceName)
        ? LyricSourceKind.Amll : LyricSourceKind.Own;

    public async Task<LyricSourceOption> CheckLyricSourceAsync(SingleSongBase song, LyricSourceKind kind,
        CancellationToken ct = default)
    {
        var load = _currentLoad;
        if (load is null || !load.Matches(song)) return new(kind, LyricSourceState.Unavailable, false);
        await load.Completion.WaitAsync(ct);
        var info = kind == LyricSourceKind.Own ? load.Original : load.Amll;
        return new(kind, info is null ? LyricSourceState.Unavailable : LyricSourceState.Available,
            LyricWordTiming.IsWordLevel(info?.PureLyricInfo));
    }

    public Task SelectLyricSourceAsync(SingleSongBase song, LyricSourceKind kind, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        lock (_loadSync)
        {
            if (_currentLoad is { } load && load.Matches(song) && ReferenceEquals(song, state.NowPlayingProviderItem)
                && (kind == LyricSourceKind.Own ? load.Original : load.Amll) is { } info)
            {
                sourcePreferences.Set(song, kind);
                load.Override(info);
            }
        }
        return Task.CompletedTask;
    }

    private async Task<ProviderLyric> LoadProviderLyricAsync(SingleSongBase providerItem, CancellationToken ct,
        LyricLoad? load = null)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(providerItem.ActualId))
                return MissingProviderLyric(providerItem);

            var lyricResult = await lyricProvider.GetLyricInfoAsync(providerItem, ct);

            if (lyricResult is null)
            {
                load?.MarkDegraded();
                return new ProviderLyric(new PureLyricInfo { PureLyrics = $"[00:00.000] {LyricFailedText}" }, false);
            }

            if (lyricResult.Count == 0)
                return MissingProviderLyric(providerItem);

            return new ProviderLyric(await ConvertProviderLyricsAsync(lyricResult, ct), false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Lyric error: {ex.Message}");
            load?.MarkDegraded();
            return new ProviderLyric(new PureLyricInfo(), false);
        }
    }

    private static ProviderLyric MissingProviderLyric(SingleSongBase providerItem)
    {
        return new ProviderLyric(
            providerItem is NeteaseRadioProgram
                ? new PureLyricInfo()
                : new PureLyricInfo { PureLyrics = $"[00:00.000] {NoLyricText}" },
            true);
    }

    private async Task<HyLyricInfo> ConvertPureLyricInfoAsync(PureLyricInfo pureLyricInfo, string artistText)
    {
        var lyricInfo = new HyLyricInfo();
        var sourceLyricInfo = pureLyricInfo;
        var karaokeLyricInfo = pureLyricInfo as KaraokLyricInfo;
        var hasKaraokeLyrics = !string.IsNullOrWhiteSpace(karaokeLyricInfo?.KaraokLyric);

        if (hasKaraokeLyrics)
            lyricInfo.Lyrics = Utils.ConvertKaraok(pureLyricInfo, setting.MigrateLyrics);
        else
            lyricInfo.Lyrics = Utils.ConvertPureLyric(pureLyricInfo.PureLyrics);

        if (lyricInfo.Lyrics.Count == 0)
        {
            if (setting.ShowComposerInLyric)
                lyricInfo.Lyrics.Add(new SongLyric
                {
                    LyricLine = new LrcLyricsLine(artistText, TimeSpan.Zero)
                });
        }
        else
        {
            if (karaokeLyricInfo is null)
                Utils.ConvertTranslation(pureLyricInfo.TrLyrics, lyricInfo.Lyrics);
            else
                Utils.ConvertYrcTranslation(karaokeLyricInfo, lyricInfo.Lyrics, setting.MigrateLyrics);

            await Utils.ConvertRomaji(
                pureLyricInfo,
                lyricInfo.Lyrics,
                new Utils.LyricConversionOptions(
                    setting.MigrateLyrics,
                    setting.LyricRomajiSource,
                    kawazuState.Converter));

            if (lyricInfo.Lyrics.Count != 0 && lyricInfo.Lyrics[0].LyricLine.StartTime != TimeSpan.Zero)
                lyricInfo.Lyrics.Insert(0,
                    new SongLyric { LyricLine = new LrcLyricsLine(string.Empty, TimeSpan.Zero) });
        }

        lyricInfo.LyricMetadata = pureLyricInfo.LyricMetadata;
        lyricInfo.SongMetadata = pureLyricInfo.SongMetadata;
        lyricInfo.PureLyricInfo = sourceLyricInfo;
        return lyricInfo;
    }

    private static string GetArtistText(SingleSongBase providerItem)
    {
        return providerItem.CreatorList is { Count: > 0 } creators
            ? string.Join("; ", creators)
            : string.Empty;
    }

    private static async Task<PureLyricInfo> ConvertProviderLyricsAsync(IEnumerable<RawLyricInfo> lyrics,
        CancellationToken ct)
    {
        static string CleanLyric(string? text)
        {
            return string.IsNullOrWhiteSpace(text)
                ? string.Empty
                : string.Join('\n',
                    text.Replace("\r\n", "\n")
                        .Split('\n')
                        .Select(line => line.TrimEnd('\r'))
                        .Where(line => !string.IsNullOrWhiteSpace(line))
                        .Where(line => !line.TrimStart().StartsWith('{')));
        }

        ProviderLyricText? original = null;
        ProviderLyricText? translation = null;
        ProviderLyricText? romaji = null;
        ProviderLyricText? wordOriginal = null;
        ProviderLyricText? wordTranslation = null;
        ProviderLyricText? wordRomaji = null;

        foreach (var lyric in lyrics)
        {
            var resource = await lyric.GetResourceAsync(ctk: ct);
            var text = resource is IResourceResultOf<string> textResource
                ? await textResource.GetResourceAsync(ct)
                : null;

            if (string.IsNullOrWhiteSpace(text))
                continue;

            var lyricText = new ProviderLyricText(lyric, text);
            var isWordLyric = lyric.Source?.Contains("yrc", StringComparison.OrdinalIgnoreCase) is true;
            switch (lyric.LyricType)
            {
                case LyricType.Original when isWordLyric && wordOriginal is null:
                    wordOriginal = lyricText;
                    break;
                case LyricType.Translation when isWordLyric && wordTranslation is null:
                    wordTranslation = lyricText;
                    break;
                case LyricType.Romaji when isWordLyric && wordRomaji is null:
                    wordRomaji = lyricText;
                    break;
                case LyricType.Original when original is null:
                    original = lyricText;
                    break;
                case LyricType.Translation when translation is null:
                    translation = lyricText;
                    break;
                case LyricType.Romaji when romaji is null:
                    romaji = lyricText;
                    break;
            }
        }

        var result = wordOriginal is null
            ? new PureLyricInfo
            {
                PureLyrics = CleanLyric(original?.Text),
                TrLyrics = CleanLyric(translation?.Text),
                NeteaseRomaji = CleanLyric(romaji?.Text)
            }
            : new KaraokLyricInfo
            {
                PureLyrics = CleanLyric(original?.Text),
                TrLyrics = CleanLyric(translation?.Text),
                NeteaseRomaji = CleanLyric(romaji?.Text),
                KaraokLyric = CleanLyric(wordOriginal.Text),
                YrTrLyrics = CleanLyric(wordTranslation?.Text),
                YrNeteaseRomaji = CleanLyric(wordRomaji?.Text)
            };

        var displayedOriginal = wordOriginal ?? original;
        var displayedTranslation = wordTranslation ?? translation;
        AddProviderContributorMetadata(result, displayedOriginal?.Info, "lyric_user", "歌词贡献者");
        AddProviderContributorMetadata(result, displayedTranslation?.Info, "translation_user", "翻译贡献者");

        if (result.LyricMetadata.Count == 0)
            AddLyricMetadata(
                result,
                displayedOriginal?.Info.Source ??
                displayedTranslation?.Info.Source ?? wordRomaji?.Info.Source ?? romaji?.Info.Source,
                "source",
                "歌词来源");

        return result;
    }

    private static void AddProviderContributorMetadata(PureLyricInfo result, RawLyricInfo? lyric, string key,
        string displayName)
    {
        if (lyric is not NeteaseRawLyricInfo { Author: { } author } ||
            string.IsNullOrWhiteSpace(author.Name))
            return;

        var actionUri = string.IsNullOrWhiteSpace(author.ActualId)
            ? null
            : $"us{author.ActualId}";
        AddLyricMetadata(result, author.Name, key, displayName, actionUri);
    }

    private static void AddLyricMetadata(PureLyricInfo result, string? value, string key, string displayName,
        string? actionUri = null)
    {
        if (string.IsNullOrWhiteSpace(value)) return;
        result.LyricMetadata.Add(new LyricInfoMetadata
        {
            Key = key,
            Value = value,
            DisplayName = displayName,
            ActionUri = actionUri
        });
    }

    private sealed record ProviderLyricText(RawLyricInfo Info, string Text);

    internal static int CountEffectiveLines(HyLyricInfo lyricInfo)
    {
        return lyricInfo.Lyrics.Count(t => !string.IsNullOrWhiteSpace(t.LyricLine?.CurrentLyric));
    }

    internal static async Task<HyLyricInfo?> ConvertAmllAsync(string ttml, string? sourceUri)
    {
        try
        {
            return await ConvertAlrcLyricAsync(ttml, ".ttml", AmllSourceName, sourceUri, true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Debug.WriteLine($"AMLL lyric conversion failed: {ex.Message}");
            return null;
        }
    }

    private static Task<HyLyricInfo> ConvertAlrcLyricAsync(
        string lyricText,
        string fileType,
        string sourceName,
        string? sourceUri,
        bool includeAuthorMetadata = false)
    {
        var converter = CreateAlrcConverter(fileType);
        var lrcConverter = new LrcConverter();
        var lrcTranslationConverter = new LrcTranslationEnhancer();
        var alrc = converter.Convert(lyricText);
        var lrc = lrcConverter.ConvertBack(alrc);
        var trLrc = lrcTranslationConverter.Extract(alrc);
        var metadata = new List<LyricInfoMetadata>();

        if (includeAuthorMetadata && !string.IsNullOrWhiteSpace(alrc.LyricInfo?.Author))
            metadata.Add(new LyricInfoMetadata
            {
                Key = "lyric_user",
                Value = alrc.LyricInfo.Author,
                DisplayName = "歌词作者",
                ActionUri = $"https://github.com/{alrc.LyricInfo.Author}"
            });

        metadata.Add(new LyricInfoMetadata
        {
            Key = "source",
            Value = sourceName,
            DisplayName = "歌词来源",
            ActionUri = sourceUri
        });

        var pureLyricInfo = new HyALRCLyricInfo
        {
            PureLyrics = lrc,
            TrLyrics = trLrc,
            ALRC = alrc,
            LyricMetadata = metadata,
            SongMetadata = []
        };

        var lyricInfo = new HyLyricInfo
        {
            LyricMetadata = pureLyricInfo.LyricMetadata,
            PureLyricInfo = pureLyricInfo,
            SongMetadata = pureLyricInfo.SongMetadata,
            Lyrics = Utils.ConvertPureLyric(pureLyricInfo.PureLyrics)
        };
        Utils.ConvertTranslation(pureLyricInfo.TrLyrics, lyricInfo.Lyrics);
        return Task.FromResult(lyricInfo);
    }

    private static ILyricConverter<string> CreateAlrcConverter(string fileType)
    {
        return fileType switch
        {
            ".qrc" => new QQLyricConverter(),
            ".yrc" => new NeteaseYrcConverter(),
            ".lrc" => new LrcConverter(),
            ".alrc" => new ALRCConverter(),
            ".ttml" => new AppleSyllableConverter(),
            ".lys" => new LyricifySyllableConverter(),
            _ => throw new NotImplementedException()
        };
    }

    private static bool HasDisplayableLyrics(HyLyricInfo lyricInfo, SingleSongBase providerItem)
    {
        var artistText = GetArtistText(providerItem);
        return lyricInfo.Lyrics.Any(t =>
            !string.IsNullOrWhiteSpace(t.LyricLine.CurrentLyric) &&
            !string.Equals(t.LyricLine.CurrentLyric, artistText, StringComparison.Ordinal));
    }

    private static bool IsLyricSource(HyLyricInfo lyricInfo, string source)
    {
        return lyricInfo.LyricMetadata.Any(t =>
            string.Equals(t.Key, "source", StringComparison.Ordinal) &&
            string.Equals(t.Value, source, StringComparison.Ordinal));
    }

    internal static bool IsNoLyricPlaceholder(HyLyricInfo lyricInfo)
    {
        var lines = lyricInfo.Lyrics
            .Where(t => !string.IsNullOrWhiteSpace(t.LyricLine.CurrentLyric))
            .Take(2)
            .ToList();
        return lines.Count == 1 &&
               lines[0].LyricLine.CurrentLyric.Trim() is NoLyricText or NeteaseNoLyricText or LyricFailedText;
    }

}
