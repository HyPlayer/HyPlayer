using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Windows.Media;
using Windows.Media.Audio;
using Windows.Media.Devices;
using AsyncAwaitBestPractices;
using Depository.Abstraction.Interfaces;
using Depository.Abstraction.Interfaces.NotificationHub;
using HyPlayer.Application.Loading;
using HyPlayer.Application.Notifications;
using HyPlayer.Application.Threading;
using HyPlayer.Domain;
using HyPlayer.Domain.Settings;
using HyPlayer.Features.Lyrics.Services;
using HyPlayer.Features.Netease.Legacy;
using HyPlayer.Features.Playback.Transitions;
using HyPlayer.Features.Settings.Services;
using HyPlayer.NeteaseProvider.Models;
using HyPlayer.Platform.Network;
using HyPlayer.Platform.Playback.AudioServices;
using HyPlayer.Platform.Playback.MediaSources;
using HyPlayer.Platform.Runtime;
using HyPlayer.Platform.Runtime.Background;
using HyPlayer.PlayCore.Abstraction;
using HyPlayer.PlayCore.Abstraction.Interfaces.Provider;
using HyPlayer.PlayCore.Abstraction.Models.AudioServiceComponents;
using HyPlayer.PlayCore.Abstraction.Models.Notifications;
using HyPlayer.PlayCore.Abstraction.Models.SingleItems;
using HyPlayer.UWP.Chopin;
using HyPlayer.UWP.Chopin.Abstractions.Interfaces;
using HyPlayer.UWP.Chopin.Abstractions.Models;
using LocalPlaybackProvider = HyPlayer.Platform.Playback.LocalProvider.LocalProvider;

namespace HyPlayer.Features.Playback.Services;

/// <summary>
///     播放控制服务 — 封装底层 <see cref="IPlayer" /> 操作，协调播放状态更新。
///     <para>
///         通过 <see cref="PlaybackStateService" /> 写入播放状态，并通过 owner service events 发布业务事件。
///     </para>
/// </summary>
public sealed partial class PlaybackControlService : IPlaybackControlService,
    INotificationSubscriber<PlaybackRequestFailedNotification>,
    IDisposable,
    IAsyncDisposable
{
    private readonly ChopinAudioService _audioService;

    private static readonly TimeSpan _progressiveSeekWait = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan _resumeFadeIn = TimeSpan.FromMilliseconds(220);
    private static readonly TimeSpan _pauseFadeOut = TimeSpan.FromMilliseconds(180);
    private static readonly TimeSpan _switchFadeIn = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan _switchFadeOut = TimeSpan.FromMilliseconds(140);
    private static readonly TimeSpan _switchFadeOutLimit = TimeSpan.FromMilliseconds(400);
    private static readonly TimeSpan _loadTimeout = TimeSpan.FromSeconds(25);
    private static readonly TimeSpan _preloadTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan _relaxedLoadTimeout = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan _abandonGrace = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan _minimumPreloadDuration = TimeSpan.FromSeconds(10);

    private readonly SemaphoreSlim _autoSkipLock = new(1, 1);
    private readonly SemaphoreSlim _initializeGate = new(1, 1);
    private readonly ILyricService _lyricService;
    private readonly IMediaSourceService _mediaSourceService;
    private readonly IReadOnlyList<IMusicResourceProvidable> _musicResourceProviders;
    private readonly INotificationService _notification;
    private readonly IPlaybackNotificationService _playbackNotification;
    private readonly PlaybackRestriction _restriction;
    private readonly PlayCoreBase _playCore;
    private readonly INotificationHub _playCoreNotificationHub;

    private readonly IPlayer _player;
    private readonly PlaybackSettings _playbackSettings;
    private readonly LastFMSettings _lastFmSettings;
    private readonly SmtcPlaybackCommandDispatcher _smtcCommandDispatcher;
    private readonly SmtcTimelineSynchronizer? _smtcTimelineSynchronizer;
    private readonly IGlobalTimerService _globalTimer;
    private readonly PlaybackStateService _state;
    private readonly IBackgroundTaskRunner _taskRunner;
    private readonly SemaphoreSlim _transitionGate = new(1, 1);
    private readonly SemaphoreSlim _prepareGate = new(1, 1);
    private readonly IReadOnlyDictionary<string, ITrackTransition> _transitions;
    private readonly IUIThreadDispatcher _uiThreadDispatcher;
    private ITrackTransition _activeTransition;
    private IPlaybackSource? _currentSource;
    private SingleSongBase? _loadedSong;
    private volatile bool _disposed;
    private readonly Lock _disposeGate = new();
    private TaskCompletionSource? _disposeCompletion;
    private readonly List<Task> _ownedJobs = [];
    private bool _initialized;
    private long _lastScrobbledGeneration = -1;
    private OwnedCancellation? _deviceRefreshCts;
    private CancellationTokenSource? _lyricCts;
    private OwnedCancellation? _playbackCts;
    private OwnedCancellation? _prefetchCts;
    private long _playbackGeneration;
    private (long Generation, int Revision)? _directNext;
    private const long PrepareRetryDelayMilliseconds = 8000;
    private long _prepareRetryAfter;
    private bool _loadTimedOut;
    private int _trackLoadingDepth;
    private SystemMediaTransportControls? _smtc;
    private bool _smtcSubscribed;

    /// <summary>
    ///     创建 <see cref="PlaybackControlService" /> 实例。
    /// </summary>
    /// <param name="player">底层音频播放器（AudioGraphPlayer）</param>
    /// <param name="mediaSourceService">媒体源路由服务</param>
    /// <param name="state">播放状态中心</param>
    /// <param name="setting">应用设置</param>
    public PlaybackControlService(
        IPlayer player,
        PlayCoreBase playCore,
        INotificationHub playCoreNotificationHub,
        PlaybackStateService state,
        PlaybackSettings playbackSettings,
        LastFMSettings lastFmSettings,
        ILyricService lyricService,
        IUIThreadDispatcher uiThreadDispatcher,
        IPlaybackNotificationService playbackNotification,
        IBackgroundTaskRunner taskRunner,
        IEnumerable<IMusicResourceProvidable> musicResourceProviders,
        ChopinAudioService audioService,
        IEnumerable<ITrackTransition> transitions,
        IMediaSourceService mediaSourceService,
        INotificationService notification,
        PlaybackRestriction restriction,
        IGlobalTimerService globalTimer)
    {
        _globalTimer = globalTimer ?? throw new ArgumentNullException(nameof(globalTimer));
        _restriction = restriction ?? throw new ArgumentNullException(nameof(restriction));
        _mediaSourceService = mediaSourceService ?? throw new ArgumentNullException(nameof(mediaSourceService));
        _notification = notification ?? throw new ArgumentNullException(nameof(notification));
        _player = player ?? throw new ArgumentNullException(nameof(player));
        _playCore = playCore ?? throw new ArgumentNullException(nameof(playCore));
        _playCoreNotificationHub =
            playCoreNotificationHub ?? throw new ArgumentNullException(nameof(playCoreNotificationHub));
        _state = state ?? throw new ArgumentNullException(nameof(state));
        _playbackSettings = playbackSettings ?? throw new ArgumentNullException(nameof(playbackSettings));
        _lastFmSettings = lastFmSettings ?? throw new ArgumentNullException(nameof(lastFmSettings));
        _lyricService = lyricService ?? throw new ArgumentNullException(nameof(lyricService));
        _uiThreadDispatcher = uiThreadDispatcher ?? throw new ArgumentNullException(nameof(uiThreadDispatcher));
        _playbackNotification = playbackNotification ?? throw new ArgumentNullException(nameof(playbackNotification));
        _taskRunner = taskRunner ?? throw new ArgumentNullException(nameof(taskRunner));
        _musicResourceProviders = musicResourceProviders?.ToList() ??
                                  throw new ArgumentNullException(nameof(musicResourceProviders));
        _audioService = audioService ?? throw new ArgumentNullException(nameof(audioService));
        _transitions = transitions?.ToDictionary(transition => transition.Id)
                       ?? throw new ArgumentNullException(nameof(transitions));
        _activeTransition = _transitions.TryGetValue(EffectiveTransitionId, out var transition)
            ? transition
            : _transitions["dir"];
        _smtcCommandDispatcher = new SmtcPlaybackCommandDispatcher(
            PlayWithIntentAsync,
            PauseWithIntentAsync,
            () => MoveNextAndPlayAsync(true),
            MovePreviousAndPlayAsync);
        _state.ActiveTransitionId = _activeTransition.Id;

        if (_player is AudioGraphPlayer graphPlayer)
        {
            graphPlayer.AutoUpdateSmtcTimeline = !_playbackSettings.LowPrecisionSmtcTimelineSync;
            _smtcTimelineSynchronizer = new SmtcTimelineSynchronizer(
                () => !_disposed && _playbackSettings.LowPrecisionSmtcTimelineSync &&
                      graphPlayer.GlobalPlaybackStatus == PlaybackStatus.Playing,
                graphPlayer.UpdateSmtcTimeline);
            _globalTimer.SecondTick += OnGlobalTimerSecondTick;
            _playbackSettings.PropertyChanged += OnPlaybackSettingsPropertyChanged;
            graphPlayer.OnTrackReachesEnd += OnTrackReachesEnd;
            graphPlayer.OnPlaybackSourceFailed += OnPlaybackSourceFailed;
            graphPlayer.OnGlobalPlaybackStatusChanged += OnGlobalPlaybackStatusChanged;
            graphPlayer.OnPositionChanged += OnPositionChanged;
            graphPlayer.OnIdlePositionChanged += OnIdlePositionChanged;
            graphPlayer.OnPrimaryPlaybackSourceChanged += OnPrimaryPlaybackSourceChanged;
            graphPlayer.OnDeviceLost += OnAudioDeviceLost;
        }

        _state.PropertyChanged += OnPlaybackStatePropertyChanged;
    }

    public event EventHandler<SeekRequestedEventArgs>? SeekRequested;

    public async Task MoveNextAndPlayAsync(bool userInitiated)
    {
        if (userInitiated && !_restriction.Allows(PlaybackRequest.SkipTrack)) return;
        var operation = BeginPlaybackOperation();
        try
        {
            await MoveNextAndPlayAsync(
                    userInitiated,
                    true,
                    operation.Token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (operation.Token.IsCancellationRequested)
        {
        }
        finally
        {
            CompletePlaybackOperation(operation);
        }
    }

    public async Task MovePreviousAndPlayAsync()
    {
        if (!_restriction.Allows(PlaybackRequest.SkipTrack)) return;
        var operation = BeginPlaybackOperation();
        try
        {
            await _transitionGate.WaitAsync(operation.Token).ConfigureAwait(false);
            try
            {
                await _activeTransition.CancelAsync(CancellationToken.None).ConfigureAwait(false);
                if ((await _playCore.GetPlaylistAsync(operation.Token).ConfigureAwait(false)).Count == 0)
                    return;

                await _playCore.MovePreviousAsync(operation.Token).ConfigureAwait(false);
                if (_playCore.CurrentSong is { } song)
                    await LoadAndPlayCoreAsync(song, true, false, operation.Token, true).ConfigureAwait(false);
            }
            finally
            {
                _transitionGate.Release();
            }
        }
        catch (OperationCanceledException) when (operation.Token.IsCancellationRequested)
        {
        }
        finally
        {
            CompletePlaybackOperation(operation);
        }
    }

    private async Task MoveNextAndPlayAsync(
        bool userInitiated,
        bool repeatSingleOnAutoAdvance,
        CancellationToken ct)
    {
        await _transitionGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _activeTransition.CancelAsync(CancellationToken.None).ConfigureAwait(false);
            await MoveNextAndPlayCoreAsync(
                    userInitiated,
                    repeatSingleOnAutoAdvance,
                    ct)
                .ConfigureAwait(false);
        }
        finally
        {
            _transitionGate.Release();
        }
    }

    private async Task MoveNextAndPlayCoreAsync(
        bool userInitiated,
        bool repeatSingleOnAutoAdvance,
        CancellationToken ct)
    {
        var queue = await _playCore.GetPlaylistAsync(ct).ConfigureAwait(false);
        if (queue.Count == 0)
            return;

        if (_playCore.ActivePlayModeId == "pfm")
        {
            var currentIndex = _state.NowPlayingIndex >= 0
                ? _state.NowPlayingIndex
                : await _playCore.GetCurrentIndexAsync(ct).ConfigureAwait(false);
            if (currentIndex + 1 >= queue.Count)
            {
                ct.ThrowIfCancellationRequested();
                await PersonalFM.AppendMoreTracksAsync().ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
            }
        }

        if (repeatSingleOnAutoAdvance
                 && _playCore.ActivePlayModeId == "sgl"
                 && _state.NowPlayingProviderItem is not null
                 && !userInitiated)
        {
            await RestartCurrentSongAsync(ct).ConfigureAwait(false);
            return;
        }
        else
        {
            var previous = _playCore.CurrentSong;
            await _playCore.MoveNextAsync(ct).ConfigureAwait(false);
            if (queue.Count == 1
                && _state.NowPlayingProviderItem is not null
                && _playCore.CurrentPlayingTicket is not null
                && SameSong(previous, _playCore.CurrentSong))
            {
                await RestartCurrentSongAsync(ct).ConfigureAwait(false);
                return;
            }
        }

        if (_playCore.CurrentSong is { } song)
            await LoadAndPlayCoreAsync(song, true, false, ct, userInitiated).ConfigureAwait(false);
    }

    private async Task RestartCurrentSongAsync(CancellationToken ct)
    {
        await _playCore.SeekAsync(0, ct).ConfigureAwait(false);
        SeekRequested?.Invoke(this, new SeekRequestedEventArgs(TimeSpan.Zero));
        await _playCore.PlayAsync(ct).ConfigureAwait(false);
        CaptureCurrentPlaybackIdentity();
    }

    private async Task<TransitionPreparedTrack?> PrepareNextCoreAsync(
        TrackTransitionContext context,
        CancellationToken ct)
    {
        if (!IsCurrentGeneration(context.Source, context.Generation)
            || !context.CanPreload
            || _directNext == (context.Generation, _state.QueueRevision)
            || Environment.TickCount64 < Interlocked.Read(ref _prepareRetryAfter))
            return null;

        try
        {
            return await PrepareNextTrackAsync(context, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            DeferPrepareRetry();
            throw;
        }
    }

    private void DeferPrepareRetry()
    {
        Interlocked.Exchange(ref _prepareRetryAfter, Environment.TickCount64 + PrepareRetryDelayMilliseconds);
    }

    private async Task<TransitionPreparedTrack?> PrepareNextTrackAsync(
        TrackTransitionContext context,
        CancellationToken ct)
    {
        var queue = await _playCore.GetOrderedPlaylistAsync(ct).ConfigureAwait(false);
        var currentIndex = await _playCore.GetCurrentIndexAsync(ct).ConfigureAwait(false);
        if (_playCore.ActivePlayModeId == "pfm" && currentIndex + 1 >= queue.Count)
        {
            await PersonalFM.AppendMoreTracksAsync().ConfigureAwait(false);
            queue = await _playCore.GetOrderedPlaylistAsync(ct).ConfigureAwait(false);
        }

        if (queue.Count == 0 || currentIndex < 0)
        {
            DeferPrepareRetry();
            return null;
        }

        var queueRevision = _state.QueueRevision;
        var nextIndex = (currentIndex + 1) % queue.Count;
        var nextSong = await _playCore.GetSongAtAsync(nextIndex, ct).ConfigureAwait(false);
        if (nextSong is null)
        {
            DeferPrepareRetry();
            return null;
        }

        if (nextIndex == currentIndex || SameSong(nextSong, context.Song))
        {
            DeferPrepareRetry();
            return null;
        }

        _lyricService.PreloadLyrics(nextSong);
        _playbackNotification.PreloadCover(nextSong);
        PreparedPlaybackTicket? ticket = null;
        IPlaybackSource? incomingSource;
        bool loaded;
        var timeout = GetLoadTimeout(nextSong, true);
        await _prepareGate.WaitAsync(ct).ConfigureAwait(false);
        var loadStarted = Stopwatch.GetTimestamp();
        try
        {
            _audioService.TakeLastPreparedSource();
            loaded = await TryLoadWithinAsync(
                    async token => ticket = await _playCore.PreparePlaybackAsync(nextSong, token).ConfigureAwait(false),
                    timeout,
                    ct)
                .ConfigureAwait(false);
            incomingSource = _audioService.TakeLastPreparedSource();
        }
        catch (DirectPlaybackRequiredException)
        {
            _directNext = (context.Generation, queueRevision);
            return null;
        }
        finally
        {
            _prepareGate.Release();
        }

        if (!loaded)
            ResourceSaver.ReportLoad(timeout);
        else if (ticket is not null && nextSong.ProviderId != LocalPlaybackProvider.ProviderIdValue)
            ResourceSaver.ReportLoad(Stopwatch.GetElapsedTime(loadStarted));
        if (!loaded || ticket is null)
        {
            DeferPrepareRetry();
            return null;
        }

        if (queueRevision != _state.QueueRevision
            || !IsCurrentGeneration(context.Source, context.Generation))
        {
            await ticket.DisposeAsync().ConfigureAwait(false);
            return null;
        }

        return new TransitionPreparedTrack
        {
            Song = nextSong,
            Ticket = ticket,
            Generation = context.Generation,
            Source = context.Source,
            IncomingSource = incomingSource,
            CurrentIndex = currentIndex,
            QueueRevision = queueRevision
        };
    }

    private async Task<SingleSongBase?> PeekNextCoreAsync(TrackTransitionContext context, CancellationToken ct)
    {
        if (!IsCurrentGeneration(context.Source, context.Generation) || !context.CanPreload)
            return null;

        var queue = await _playCore.GetOrderedPlaylistAsync(ct).ConfigureAwait(false);
        var currentIndex = await _playCore.GetCurrentIndexAsync(ct).ConfigureAwait(false);
        if (queue.Count < 2 || currentIndex < 0)
            return null;

        return await _playCore.GetSongAtAsync((currentIndex + 1) % queue.Count, ct).ConfigureAwait(false);
    }

    private async Task<PreparedPlaybackPromotion?> PromoteCoreAsync(
        TransitionPreparedTrack prepared,
        CancellationToken ct)
    {
        if (!IsCurrentGeneration(prepared.Source, prepared.Generation)
            || prepared.QueueRevision != _state.QueueRevision
            || await _playCore.GetCurrentIndexAsync(ct).ConfigureAwait(false) != prepared.CurrentIndex)
            return null;

        var queue = await _playCore.GetOrderedPlaylistAsync(ct).ConfigureAwait(false);
        if (queue.Count == 0)
            return null;

        var nextIndex = (prepared.CurrentIndex + 1) % queue.Count;
        var nextSong = await _playCore.GetSongAtAsync(nextIndex, ct).ConfigureAwait(false);
        if (!SameSong(nextSong, prepared.Song))
            return null;

        var oldSong = _state.NowPlayingProviderItem;
        await _playCore.MoveNextAsync(ct).ConfigureAwait(false);
        if (!SameSong(_playCore.CurrentSong, prepared.Song))
        {
            await _playCore.MovePointerToIndexAsync(prepared.CurrentIndex, ct).ConfigureAwait(false);
            return null;
        }

        await SetCurrentSongAsync(prepared.Song, ct).ConfigureAwait(false);
        PreparedPlaybackPromotion? promotion;
        try
        {
            promotion = await _playCore
                .PromotePreparedPlaybackAsync(prepared.Ticket, ct)
                .ConfigureAwait(false);
        }
        catch
        {
            promotion = null;
        }

        if (promotion is null)
        {
            await _playCore.MovePointerToIndexAsync(prepared.CurrentIndex, ct).ConfigureAwait(false);
            if (oldSong is not null)
                await SetCurrentSongAsync(oldSong, ct).ConfigureAwait(false);
            return null;
        }

        CaptureCurrentPlaybackIdentity();
        _state.IsPlaying = true;

        if (_lastFmSettings.LastFMScrobble
            && oldSong is not null
            && _lastScrobbledGeneration != prepared.Generation)
        {
            _lastScrobbledGeneration = prepared.Generation;
            _taskRunner.Forget(
                ScrobbleSafeAsync(oldSong),
                "scrobble cross-faded track");
        }

        return promotion;
    }

    private async Task ScrobbleSafeAsync(SingleSongBase song)
    {
        try
        {
            await _playbackNotification.ScrobbleAsync(song).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Debug.WriteLine($"Last.fm scrobble failed: {ex}");
        }
    }

    private static bool SameSong(SingleSongBase? left, SingleSongBase? right)
    {
        return ReferenceEquals(left, right)
               || (left is not null
                   && right is not null
                   && left.ProviderId == right.ProviderId
                   && left.TypeId == right.TypeId
                   && left.ActualId == right.ActualId);
    }

    private static int FindSongIndex(IReadOnlyList<SingleSongBase> songs, SingleSongBase targetSong)
    {
        for (var i = 0; i < songs.Count; i++)
            if (SameSong(songs[i], targetSong))
                return i;

        return -1;
    }

    internal static bool CanReplaceQueueForCurrentSong(
        SingleSongBase? nowPlayingSong,
        SingleSongBase? currentQueueSong,
        SingleSongBase expectedCurrentSong)
    {
        return SameSong(nowPlayingSong, expectedCurrentSong)
               && SameSong(currentQueueSong, expectedCurrentSong);
    }

    internal static List<SingleSongBase> CreateQueuePreservingCurrentSong(
        IReadOnlyList<SingleSongBase> songs,
        SingleSongBase currentSong)
    {
        var replacementSongs = songs.ToList();
        var currentIndex = FindSongIndex(replacementSongs, currentSong);
        if (currentIndex >= 0)
            replacementSongs[currentIndex] = currentSong;

        return replacementSongs;
    }

    private sealed class TransitionHost : ITrackTransitionHost
    {
        private readonly PlaybackControlService _owner;

        public TransitionHost(PlaybackControlService owner)
        {
            _owner = owner;
        }

        public Task<TransitionPreparedTrack?> PrepareNextAsync(
            TrackTransitionContext context,
            CancellationToken ct)
        {
            return _owner.PrepareNextCoreAsync(context, ct);
        }

        public Task<PreparedPlaybackPromotion?> PromoteAsync(
            TransitionPreparedTrack prepared,
            CancellationToken ct)
        {
            return _owner.PromoteCoreAsync(prepared, ct);
        }

        public Task AdvanceDirectAsync(TrackTransitionContext context, CancellationToken ct)
        {
            if (!_owner.IsCurrentGeneration(context.Source, context.Generation))
                return Task.CompletedTask;

            return _owner.MoveNextAndPlayCoreAsync(
                false,
                true,
                ct);
        }

        public Task<bool> RampVolumeAsync(IPlaybackSource source, double targetVolume, TimeSpan duration)
        {
            return _owner._audioService.RampVolumeAsync(source, targetVolume, duration);
        }

        public double GetVolume(IPlaybackSource source)
        {
            return _owner._audioService.GetVolume(source);
        }

        public Task<SingleSongBase?> PeekNextAsync(TrackTransitionContext context, CancellationToken ct)
        {
            return _owner.PeekNextCoreAsync(context, ct);
        }

        public void SetTransitioning(bool transitioning)
        {
            _owner._state.IsTransitioning = transitioning;
        }

        public async Task<bool> TryRunExclusiveAsync(Func<Task> work)
        {
            if (!await _owner._transitionGate.WaitAsync(0).ConfigureAwait(false))
                return false;
            try
            {
                await work().ConfigureAwait(false);
                return true;
            }
            finally
            {
                _owner._transitionGate.Release();
            }
        }
    }

    #region IPlaybackControlService

    /// <inheritdoc />
    public bool IsPlaying => _state.IsPlaying;

    /// <inheritdoc />
    public TimeSpan Position => _state.Position;

    private string EffectiveTransitionId => _playbackSettings.MatchSourceRate ? "dir" : _playbackSettings.TransitionId;

    public async Task SetTransitionAsync(string transitionId, CancellationToken ct = default)
    {
        if (!_transitions.TryGetValue(transitionId, out var transition))
            throw new ArgumentOutOfRangeException(nameof(transitionId));

        await _transitionGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _activeTransition.CancelAsync(CancellationToken.None).ConfigureAwait(false);
            _activeTransition = _playbackSettings.MatchSourceRate ? _transitions["dir"] : transition;
            _state.ActiveTransitionId = _activeTransition.Id;
        }
        finally
        {
            _transitionGate.Release();
        }
    }

    public async Task SetPlayModeAsync(string playModeId, CancellationToken ct = default)
    {
        if (!_restriction.Allows(PlaybackRequest.ChangePlayMode)) return;
        await _transitionGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _activeTransition.CancelAsync(CancellationToken.None).ConfigureAwait(false);
            await _playCore.SetPlayModeAsync(playModeId, ct).ConfigureAwait(false);
            _state.ActiveStrategyId = _playCore.ActivePlayModeId;
        }
        finally
        {
            _transitionGate.Release();
        }
    }

    public async Task ClearQueueAsync(CancellationToken ct = default)
    {
        await _transitionGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _activeTransition.CancelAsync(CancellationToken.None).ConfigureAwait(false);
            await _playCore.RemoveAllSongAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _transitionGate.Release();
        }
    }

    public async Task<bool> ReplaceQueueKeepingPlaybackAsync(
        IReadOnlyList<SingleSongBase> songs,
        SingleSongBase expectedCurrentSong,
        string? playSourceId,
        CancellationToken ct = default)
    {
        if (songs.Count == 0 || _playCore.CurrentPlayList is null)
            return false;

        if (FindSongIndex(songs, expectedCurrentSong) < 0)
            return false;

        await _transitionGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // On a cold start the first PlayAsync can complete before AudioGraph publishes
            // PrimaryPlaybackSource. The queue itself is already safe to complete at that
            // point, so validate the logical current item instead of asynchronous player
            // status/source mirrors. Both identities must still match to prevent an older
            // background build from replacing a queue after the user selected another song.
            if (!CanReplaceQueueForCurrentSong(
                    _state.NowPlayingProviderItem,
                    _playCore.CurrentSong,
                    expectedCurrentSong))
                return false;

            await _activeTransition.CancelAsync(CancellationToken.None).ConfigureAwait(false);
            var currentSong = _playCore.CurrentSong!;
            var replacementSongs = CreateQueuePreservingCurrentSong(songs, currentSong);
            await _playCore.CurrentPlayList
                .SetSongListAsync(replacementSongs, ct)
                .ConfigureAwait(false);
            // SetSongListAsync may rebuild an ordered/shuffled projection. Locate by identity
            // in that projection instead of applying an index from the source-order list.
            // Keeping the exact current-song instance is also essential: PlayCore associates
            // its active audio ticket with that reference, and changing it would make Seek
            // dispose the playing ticket and create a paused replacement source.
            await _playCore.MovePointerToAsync(currentSong, ct).ConfigureAwait(false);
            _playCore.PlaySourceId = playSourceId ?? string.Empty;
            return true;
        }
        finally
        {
            _transitionGate.Release();
        }
    }

    /// <inheritdoc />
    public double Volume
    {
        get => _state.Volume;
        set
        {
            var clamped = Math.Clamp(value, 0.0, 1.0);
            _player.SetOutputVolume(clamped);
            _playbackSettings.Volume = (int)(clamped * 100);
            _state.Volume = clamped;
        }
    }

    public void SetAudioGainEnabled(bool enabled)
    {
        _audioService.SetAudioGainEnabled(enabled);
    }

    internal static double NormalizePlaybackSpeed(double speed)
    {
        return Math.Round(Math.Clamp(speed, 0.5, 2.0), 1);
    }

    public void SetPlaybackSpeed(double speed)
    {
        speed = _playbackSettings.UseBitPerfect ? 1 : NormalizePlaybackSpeed(speed);
        if (Math.Abs(speed - 1d) > 0.001 && !_restriction.Allows(PlaybackRequest.ChangeSpeed)) return;
        var changed = Math.Abs(_state.PlaybackSpeed - speed) > 0.001;
        _state.PlaybackSpeed = speed;
        _audioService.PlaybackSpeed = speed;
        if (!changed && Math.Abs(speed - 1) <= 0.001)
            return;

        _taskRunner.Forget(ApplyPlaybackSpeedAsync(changed), "apply playback speed");
    }

    private async Task ApplyPlaybackSpeedAsync(bool changed)
    {
        await _transitionGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (changed)
                await _activeTransition.OnPlaybackRateChangedAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
        }
        finally
        {
            _audioService.ApplyPlaybackSpeedToAll(_state.PlaybackSpeed);
            _transitionGate.Release();
        }
    }

    /// <inheritdoc />
    public async Task InitializeAsync()
    {
        if (_initialized)
            return;

        await _initializeGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_initialized)
                return;

            await _player.InitializePlayer(CreateAudioSetting()).ConfigureAwait(false);

            if (_player is AudioGraphPlayer graphPlayer)
            {
                SystemMediaTransportControls? smtc = null;
                var uiInitialized = await _uiThreadDispatcher.TryRunAsync(() =>
                {
                    smtc = SystemMediaTransportControls.GetForCurrentView();
                    smtc.IsPlayEnabled = true;
                    smtc.IsPauseEnabled = true;
                    smtc.IsNextEnabled = true;
                    smtc.IsPreviousEnabled = true;
                    smtc.IsEnabled = true;
                    smtc.DisplayUpdater.Type = MediaPlaybackType.Music;
                    smtc.PlaybackStatus = MediaPlaybackStatus.Closed;
                    graphPlayer.SMTCManager = new SMTCManager(smtc);
                    _smtc = smtc;

                    if (!_smtcSubscribed)
                    {
                        smtc.ButtonPressed += SMTC_ButtonPressed;
                        smtc.PlaybackPositionChangeRequested += SMTC_PlaybackPositionChangeRequested;
                        _smtcSubscribed = true;
                    }
                });
                if (!uiInitialized)
                    throw new InvalidOperationException("SMTC initialization requires an active UI view.");
                if (smtc is null)
                    throw new InvalidOperationException("SMTC initialization did not return a control instance.");
            }

            _state.Volume = _playbackSettings.Volume / 100d;
            MediaDevice.DefaultAudioRenderDeviceChanged += OnDefaultAudioRenderDeviceChanged;
            _initialized = true;
        }
        finally
        {
            _initializeGate.Release();
        }
    }

    private AudioGraphAudioSetting CreateAudioSetting()
    {
        return new AudioGraphAudioSetting
        {
            DefaultDeviceId = _playbackSettings.AudioRenderDevice,
            ExclusiveMode = _playbackSettings.WasapiExclusive,
            FollowSourceRate = _playbackSettings.FollowSourceRate,
            BitPerfect = _playbackSettings.BitPerfect,
            OutputVolume = _playbackSettings.Volume / 100d,
            AutoFallback = true,
            EnableFFTProcessing = _playbackSettings.EnableFFT || _playbackSettings.ShowSpectrum
        };
    }

    public async Task ApplyAudioDeviceAsync()
    {
        await _transitionGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_activeTransition.Id != EffectiveTransitionId && _transitions.TryGetValue(EffectiveTransitionId, out var next))
            {
                await _activeTransition.CancelAsync(CancellationToken.None).ConfigureAwait(false);
                _activeTransition = next;
                _state.ActiveTransitionId = next.Id;
            }
            if (_player is not AudioGraphPlayer { PlayerCreated: true } graph) return;
            if (_playbackSettings.UseBitPerfect && !graph.BitPerfectRequested)
            {
                // Opting into unity gain must never turn a quiet live session into
                // full-scale playback without an explicit Play action.
                if (graph.GlobalPlaybackStatus == PlaybackStatus.Playing)
                {
                    await _playCore.PauseAsync().ConfigureAwait(false);
                    _state.IsPlaying = false;
                }
                _state.PlaybackSpeed = _audioService.PlaybackSpeed = 1;
            }
            await _player.ChangePlayerServiceImplementation(CreateAudioSetting()).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _notification.ShowException("切换音频设备失败", ex);
        }
        finally
        {
            _transitionGate.Release();
        }
    }

    private void OnDefaultAudioRenderDeviceChanged(object? sender, DefaultAudioRenderDeviceChangedEventArgs args)
    {
        if (args.Role != AudioDeviceRole.Default || !string.IsNullOrEmpty(_playbackSettings.AudioRenderDevice))
            return;

        ScheduleAudioDeviceRefresh();
    }

    private void OnAudioDeviceLost(AudioGraphUnrecoverableError error)
    {
        ScheduleAudioDeviceRefresh();
    }

    private void ScheduleAudioDeviceRefresh()
    {
        OwnedCancellation? previous;
        lock (_disposeGate)
        {
            if (_disposed) return;
            previous = _deviceRefreshCts;
            var cts = new OwnedCancellation();
            _deviceRefreshCts = cts;
            var task = RunOwnedJobAsync(cts, RefreshAudioDeviceAsync, false);
            _ownedJobs.RemoveAll(static job => job.IsCompleted);
            _ownedJobs.Add(task);
            _taskRunner.Forget(task, "refresh audio render device");
        }
        CancelPrevious(previous);
    }

    private async Task RefreshAudioDeviceAsync(CancellationToken ct)
    {
        await Task.Delay(300, ct).ConfigureAwait(false);
        await ApplyAudioDeviceAsync().ConfigureAwait(false);
    }

    private void SMTC_PlaybackPositionChangeRequested(SystemMediaTransportControls sender,
        PlaybackPositionChangeRequestedEventArgs args)
    {
        SeekAsync(args.RequestedPlaybackPosition).SafeFireAndForget();
    }

    private void SMTC_ButtonPressed(SystemMediaTransportControls sender,
        SystemMediaTransportControlsButtonPressedEventArgs args)
    {
        var button = args.Button;
        _taskRunner.Forget(
            Task.Run(() => _smtcCommandDispatcher.DispatchAsync(button)),
            $"SMTC {button}");
    }

    /// <inheritdoc />
    public void Play()
    {
        _taskRunner.Forget(PlayWithIntentAsync(), "play via PlayCore");
    }

    private Task PlayWithIntentAsync() => _restriction.HandlesPlaybackIntent(true)
        ? Task.CompletedTask : PlayCoreAfterInitializationAsync();

    private async Task PlayCoreAfterInitializationAsync()
    {
        await InitializeAsync().ConfigureAwait(false);
        await _transitionGate.WaitAsync().ConfigureAwait(false);
        var opensSource = false;
        try
        {
            var resuming = IsCurrentTicketSource(_currentSource);
            if (!resuming)
                await _activeTransition.CancelAsync(CancellationToken.None).ConfigureAwait(false);
            if (_playbackSettings.PlaybackFade && !_playbackSettings.UseBitPerfect)
                _audioService.FadeInNextPlay(_resumeFadeIn);
            var song = _playCore.CurrentSong;
            var timeout = song is null ? Timeout.InfiniteTimeSpan : GetLoadTimeout(song, false);
            opensSource = song is not null && _playCore.CurrentPlayingTicket is null;
            bool loaded;
            if (opensSource) BeginTrackLoading();
            try
            {
                loaded = await TryLoadWithinAsync(
                        token => _playCore.PlayAsync(token),
                        timeout,
                        CancellationToken.None)
                    .ConfigureAwait(false);
            }
            catch (Exception ex) when (opensSource && ex is not OperationCanceledException)
            {
                await PublishOpenFailureAsync(song!, ex).ConfigureAwait(false);
                return;
            }
            finally
            {
                _audioService.FadeInNextPlay(TimeSpan.Zero);
            }

            if (resuming && !IsCurrentTicketSource(_currentSource))
            {
                resuming = false;
                await _activeTransition.CancelAsync(CancellationToken.None).ConfigureAwait(false);
            }

            if (!loaded && song is not null)
            {
                await HandleLoadTimeoutAsync(song, timeout).ConfigureAwait(false);
                return;
            }

            if (_playCore.CurrentPlayingTicket is null)
            {
                _state.IsPlaying = false;
                return;
            }

            // Playback-memory restore intentionally loads the startup song with
            // autoPlay:false. The later Play command creates its first audio ticket here,
            // so this path must establish the same source/generation identity as a normal
            // LoadAndPlay call; otherwise the first track-end event is rejected as stale.
            if (!resuming)
                CaptureCurrentPlaybackIdentity();
            _state.IsPlaying = true;
        }
        finally
        {
            if (opensSource) EndTrackLoading();
            _transitionGate.Release();
        }
    }

    /// <inheritdoc />
    public void Pause()
    {
        _taskRunner.Forget(PauseWithIntentAsync(), "pause via PlayCore");
    }

    private Task PauseWithIntentAsync() => _restriction.HandlesPlaybackIntent(false)
        ? Task.CompletedTask : PauseCoreAsync();

    private async Task PauseCoreAsync()
    {
        await _transitionGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_playbackSettings.PlaybackFade && !_playbackSettings.UseBitPerfect)
            {
                _state.IsPlaying = false;
                await _player.PauseAllAsync(_pauseFadeOut).ConfigureAwait(false);
            }

            await _playCore.PauseAsync().ConfigureAwait(false);
            _state.IsPlaying = false;
        }
        finally
        {
            _transitionGate.Release();
        }
    }

    /// <inheritdoc />
    public async Task StopAsync(CancellationToken ct = default)
    {
        CancelPlaybackOperation();
        await _transitionGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _activeTransition.CancelAsync(CancellationToken.None).ConfigureAwait(false);
            await StopCoreAsync(CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            _transitionGate.Release();
        }
    }

    private async Task StopCoreAsync(CancellationToken ct)
    {
        await _playCore.StopAsync(ct).ConfigureAwait(false);
        _currentSource = null;
        _playbackGeneration++;
        _state.IsPlaying = false;
    }

    /// <inheritdoc />
    public void TogglePlayPause()
    {
        if (IsPlaying)
            Pause();
        else
            Play();
    }

    /// <inheritdoc />
    public async Task SeekAsync(TimeSpan target)
    {
        if (!_restriction.Allows(PlaybackRequest.Seek)) return;
        try
        {
            if (!await EnsureSeekableAsync().ConfigureAwait(false))
                return;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return;
        }

        await _transitionGate.WaitAsync().ConfigureAwait(false);
        try
        {
            var reload = FindIdleProgressiveTicket() is not null;
            await NotifyTransitionOfSeekAsync(target, reload).ConfigureAwait(false);
            try
            {
                if (reload)
                    await StopCoreAsync(CancellationToken.None).ConfigureAwait(false);

                await _playCore.SeekAsync((long)target.TotalMilliseconds);
                if (reload)
                    CaptureCurrentPlaybackIdentity();
                else if (_playCore.CurrentPlayingTicket is not null)
                    PublishQualityTag();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return;
            }

            SeekRequested?.Invoke(this, new SeekRequestedEventArgs(target));

            // 与原始实现一致，等待 seek 稳定
            await Task.Delay(500);
        }
        finally
        {
            _transitionGate.Release();
        }
    }

    /// <inheritdoc />
    public async Task LoadAndPlayAsync(SingleSongBase song, bool autoPlay = true, bool removeCurrentSongs = true)
    {
        if (!_restriction.Allows(PlaybackRequest.PlayItems, song)) return;
        var operation = BeginPlaybackOperation();
        var ct = operation.Token;

        try
        {
            await InitializeAsync().ConfigureAwait(false);
            await _transitionGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                await _activeTransition.CancelAsync(CancellationToken.None).ConfigureAwait(false);
                await LoadAndPlayCoreAsync(song, autoPlay, removeCurrentSongs, ct, autoPlay).ConfigureAwait(false);
            }
            finally
            {
                _transitionGate.Release();
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            CompletePlaybackOperation(operation);
        }
    }

    private OwnedCancellation BeginPlaybackOperation()
    {
        OwnedCancellation? previous;
        OwnedCancellation current;
        lock (_disposeGate)
        {
            if (_disposed)
                throw new ObjectDisposedException(nameof(PlaybackControlService));

            previous = _playbackCts;
            current = new OwnedCancellation();
            _playbackCts = current;
        }

        CancelPrevious(previous);
        return current;
    }

    private void CompletePlaybackOperation(OwnedCancellation operation)
    {
        lock (_disposeGate)
        {
            if (ReferenceEquals(_playbackCts, operation))
                _playbackCts = null;
        }

        operation.Complete();
    }

    private void CancelPlaybackOperation()
    {
        OwnedCancellation? current;
        lock (_disposeGate) current = _playbackCts;
        CancelPrevious(current);
    }

    private async Task SetCurrentSongAsync(SingleSongBase song, CancellationToken ct)
    {
        _state.SetNowPlaying(song);
        _state.Duration = TimeSpan.FromMilliseconds(Math.Max(0, song.Duration));
        _lyricCts?.Cancel();
        _lyricCts?.Dispose();
        _lyricCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _taskRunner.Forget(LoadLyricsSafeAsync(song, _lyricCts.Token), "load lyrics for current song");

        await _playCoreNotificationHub.PublishNotificationAsync(
            new CurrentSongChangedNotification { CurrentPlayingSong = song },
            ct);
    }

    #endregion

    #region Player Event Handlers

    private void OnGlobalTimerSecondTick(object? sender, EventArgs e)
    {
        if (!_disposed && _smtcTimelineSynchronizer is { } synchronizer)
            _taskRunner.Forget(synchronizer.OnSecondTickAsync(), "synchronize SMTC timeline");
    }

    private void OnPlaybackSettingsPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PlaybackSettings.LowPrecisionSmtcTimelineSync) &&
            _player is AudioGraphPlayer graphPlayer)
            graphPlayer.AutoUpdateSmtcTimeline = !_playbackSettings.LowPrecisionSmtcTimelineSync;
    }

    /// <summary>
    ///     播放位置更新回调
    /// </summary>
    private void OnPositionChanged(TimeSpan position)
    {
        if (_state.IsLoadingTrack || !SameSong(_loadedSong, _state.NowPlayingProviderItem))
            return;

        _state.Position = position;
        _lyricService.Tick(position);
        if (_currentSource is { } source and not AudioGraphPlaybackSource { UseNativeMediaPlayer: true })
        {
            var generation = _playbackGeneration;
            _taskRunner.Forget(
                HandleTransitionPositionAsync(source, generation, position),
                "update track transition");
        }
    }

    private void OnIdlePositionChanged(TimeSpan position)
    {
        _state.Position = position;
        _lyricService.Tick(position);
    }

    /// <summary>
    ///     全局播放状态变化回调
    /// </summary>
    private void OnGlobalPlaybackStatusChanged(PlaybackStatus status)
    {
        var playing = status == PlaybackStatus.Playing;
        _taskRunner.Forget(_uiThreadDispatcher.TryRunAsync(() => { _state.IsPlaying = playing; }),
            "publish playback status changed");
    }

    /// <summary>
    ///     曲目自然播放结束回调
    /// </summary>
    private void OnTrackReachesEnd(IPlaybackSource source)
    {
        if (!ReferenceEquals(source, _currentSource))
            return;

        _taskRunner.Forget(
            HandleTrackEndedSafeAsync(source, _playbackGeneration),
            "handle track ended");
    }

    private void OnPlaybackSourceFailed(IPlaybackSource source, Exception error)
    {
        _taskRunner.Forget(HandleSourceFailureAsync(source, error), "handle media playback failure");
    }

    private async Task HandleSourceFailureAsync(IPlaybackSource source, Exception error)
    {
        await _transitionGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed || !ReferenceEquals(source, _currentSource)) return;
            var song = _state.NowPlayingProviderItem;
            await StopCoreAsync(CancellationToken.None).ConfigureAwait(false);
            await HandleNotificationAsync(new PlaybackRequestFailedNotification
            {
                Song = song,
                Reason = "MediaPlayer playback failed",
                Exception = error
            }).ConfigureAwait(false);
        }
        finally
        {
            _transitionGate.Release();
        }
    }

    private void OnPlaybackStatePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(PlaybackStateService.QueueRevision))
            return;

        _taskRunner.Forget(
            CancelTransitionForQueueChangeAsync(),
            "cancel transition after queue change");
    }

    private async Task CancelTransitionForQueueChangeAsync()
    {
        await _transitionGate.WaitAsync().ConfigureAwait(false);
        try
        {
            await _activeTransition.OnQueueChangedAsync(CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            _transitionGate.Release();
        }
    }

    /// <summary>
    ///     主播放源切换回调
    /// </summary>
    private void OnPrimaryPlaybackSourceChanged(IPlaybackSource source)
    {
        if (source is AudioGraphPlaybackSource agSource)
        {
            _loadedSong = _state.NowPlayingProviderItem;
            if (_state.NowPlayingProviderItem is null) return;

            _state.Duration = agSource.PlaybackSource.Duration ?? TimeSpan.Zero;
            _lyricCts?.Cancel();
            _lyricCts?.Dispose();
            _lyricCts = new CancellationTokenSource();
            _taskRunner.Forget(LoadLyricsSafeAsync(_state.NowPlayingProviderItem, _lyricCts.Token),
                "load lyrics for primary source");

            if (_state.NowPlayingProviderItem is not null)
                _taskRunner.Forget(_playbackNotification.OnTrackChangedAsync(_state.NowPlayingProviderItem),
                    "update playback notification on track changed");

            SchedulePrefetch(_state.NowPlayingProviderItem);
        }
    }

    private void SchedulePrefetch(SingleSongBase? current)
    {
        OwnedCancellation? previous;
        lock (_disposeGate)
        {
        if (_disposed) return;
        previous = _prefetchCts;
        _prefetchCts = null;
        if (current is null
            || _playCore.ActivePlayModeId is "sgl" or "ltg")
        {
            // Cancellation is performed outside the lifecycle lock below.
        }
        else
        {
        var cts = new OwnedCancellation();
        _prefetchCts = cts;
        var prefetchAudio = _activeTransition.Id != "dir" && _playbackSettings.EnableCache;
        var task = RunOwnedJobAsync(cts, ct => PrefetchNextAsync(current, prefetchAudio, ct), true);
        _ownedJobs.RemoveAll(static job => job.IsCompleted);
        _ownedJobs.Add(task);
        _taskRunner.Forget(task, "prefetch next track");
        }
        }
        CancelPrevious(previous);
    }

    private async Task RunOwnedJobAsync(OwnedCancellation source, Func<CancellationToken, Task> run, bool prefetch)
    {
        try { await run(source.Token).ConfigureAwait(false); }
        finally
        {
            lock (_disposeGate)
            {
                if (prefetch) { if (ReferenceEquals(_prefetchCts, source)) _prefetchCts = null; }
                else if (ReferenceEquals(_deviceRefreshCts, source)) _deviceRefreshCts = null;
                source.Complete();
            }
        }
    }

    private async Task PrefetchNextAsync(SingleSongBase current, bool prefetchAudio, CancellationToken ct)
    {
        await Task.Delay(TimeSpan.FromSeconds(8), ct).ConfigureAwait(false);
        while (_mediaSourceService.IsTransferring(current))
            await Task.Delay(TimeSpan.FromSeconds(1), ct).ConfigureAwait(false);

        if (!ReferenceEquals(_state.NowPlayingProviderItem, current))
            return;

        var queue = await _playCore.GetOrderedPlaylistAsync(ct).ConfigureAwait(false);
        var currentIndex = await _playCore.GetCurrentIndexAsync(ct).ConfigureAwait(false);
        if (queue.Count < 2 || currentIndex < 0)
            return;

        var next = await _playCore.GetSongAtAsync((currentIndex + 1) % queue.Count, ct).ConfigureAwait(false);
        if (next is null || SameSong(next, current))
            return;

        _lyricService.PreloadLyrics(next);
        _playbackNotification.PreloadCover(next);
        if (prefetchAudio)
            await _mediaSourceService.PrefetchAsync(next, ct).ConfigureAwait(false);
    }

    private async Task LoadLyricsSafeAsync(SingleSongBase? providerItem, CancellationToken ct)
    {
        try
        {
            if (providerItem is not null)
                await _lyricService.LoadLyricsAsync(providerItem, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Debug.WriteLine($"Load lyrics failed: {ex.Message}");
        }
    }

    private async Task HandleTransitionPositionAsync(
        IPlaybackSource source,
        long generation,
        TimeSpan position)
    {
        await _transitionGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!IsCurrentGeneration(source, generation))
                return;

            await _activeTransition
                .OnPositionChangedAsync(
                    CreateTransitionContext(source, generation, position),
                    CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Debug.WriteLine($"Track transition update failed: {ex}");
        }
        finally
        {
            _transitionGate.Release();
        }
    }

    private async Task HandleTrackEndedSafeAsync(IPlaybackSource endedSource, long generation)
    {
        await _transitionGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!IsCurrentGeneration(endedSource, generation)
                || _state.NowPlayingProviderItem is null
                || _playCore.ActivePlayModeId == "ltg")
                return;

            if (_lastFmSettings.LastFMScrobble
                && _lastScrobbledGeneration != generation)
            {
                _lastScrobbledGeneration = generation;
                _taskRunner.Forget(
                    ScrobbleSafeAsync(_state.NowPlayingProviderItem),
                    "scrobble naturally completed track");
            }

            if (_restriction.HandlesTrackCompleted(_state.NowPlayingProviderItem)) return;

            if (endedSource is AudioGraphPlaybackSource { UseNativeMediaPlayer: true })
            {
                await MoveNextAndPlayCoreAsync(false, true, CancellationToken.None).ConfigureAwait(false);
                return;
            }

            await _activeTransition
                .OnTrackCompletedAsync(
                    CreateTransitionContext(endedSource, generation, _state.Position),
                    CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Debug.WriteLine($"Track end handling failed: {ex}");
        }
        finally
        {
            _transitionGate.Release();
        }
    }

    private async Task LoadAndPlayCoreAsync(
        SingleSongBase song,
        bool autoPlay,
        bool removeCurrentSongs,
        CancellationToken ct,
        bool fade = false)
    {
        if (autoPlay)
        {
            BeginTrackLoading();
            if (!SameSong(_loadedSong, song))
                _state.QualityTag = string.Empty;
        }

        try
        {
            await LoadTrackAsync(song, autoPlay, removeCurrentSongs, ct, fade).ConfigureAwait(false);
        }
        finally
        {
            if (autoPlay)
                EndTrackLoading();
        }
    }

    private async Task LoadTrackAsync(
        SingleSongBase song,
        bool autoPlay,
        bool removeCurrentSongs,
        CancellationToken ct,
        bool fade)
    {
        fade = fade && _playbackSettings.PlaybackFade && !_playbackSettings.UseBitPerfect;
        if (fade)
            await FadeOutCurrentAsync(ct).ConfigureAwait(false);

        if (removeCurrentSongs)
            await StopCoreAsync(ct).ConfigureAwait(false);

        _mediaSourceService.CancelTransfersExcept(song);
        await SetCurrentSongAsync(song, ct).ConfigureAwait(false);
        if (!autoPlay)
            return;

        if (fade)
            _audioService.FadeInNextPlay(_switchFadeIn);
        var loadStarted = Stopwatch.GetTimestamp();
        var timeout = GetLoadTimeout(song, false);
        bool loaded;
        _loadTimedOut = false;
        _state.Position = TimeSpan.Zero;
        try
        {
            loaded = await TryLoadWithinAsync(token => _playCore.PlayAsync(token), timeout, ct)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (!ct.IsCancellationRequested)
                await PublishOpenFailureAsync(song, ex, ct).ConfigureAwait(false);
            return;
        }
        finally
        {
            _audioService.FadeInNextPlay(TimeSpan.Zero);
        }

        if (!loaded)
        {
            ct.ThrowIfCancellationRequested();
            await HandleLoadTimeoutAsync(song, timeout, ct).ConfigureAwait(false);
            return;
        }

        ct.ThrowIfCancellationRequested();

        if (song.ProviderId != LocalPlaybackProvider.ProviderIdValue)
            ResourceSaver.ReportLoad(Stopwatch.GetElapsedTime(loadStarted));

        _state.IsPlaying = _playCore.CurrentPlayingTicket is not null;
        CaptureCurrentPlaybackIdentity();
    }

    private async Task PublishOpenFailureAsync(
        SingleSongBase song,
        Exception ex,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        _currentSource = null;
        _playbackGeneration++;
        _state.IsPlaying = false;
        await _playCoreNotificationHub.PublishNotificationAsync(
            new PlaybackRequestFailedNotification
            {
                Song = song,
                Reason = ex.Message,
                Exception = ex
            },
            ct).ConfigureAwait(false);
    }

    private void BeginTrackLoading()
    {
        if (Interlocked.Increment(ref _trackLoadingDepth) == 1)
            _state.IsLoadingTrack = true;
    }

    private void EndTrackLoading()
    {
        if (Interlocked.Decrement(ref _trackLoadingDepth) == 0)
            _state.IsLoadingTrack = false;
    }

    private static TimeSpan GetLoadTimeout(SingleSongBase song, bool preload)
    {
        if (song.ProviderId == LocalPlaybackProvider.ProviderIdValue)
            return Timeout.InfiniteTimeSpan;

        if (RetryPolicies.RelaxedNetwork)
            return _relaxedLoadTimeout;

        return preload ? _preloadTimeout : _loadTimeout;
    }

    private static async Task ReleaseAbandonedLoadAsync(Task loading, CancellationTokenSource deadline)
    {
        try
        {
            await loading.ConfigureAwait(false);
        }
        finally
        {
            deadline.Dispose();
        }
    }

    private async Task<bool> TryLoadWithinAsync(
        Func<CancellationToken, Task> load,
        TimeSpan timeout,
        CancellationToken ct)
    {
        var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var abandoned = false;
        try
        {
            var loading = load(deadline.Token);
            var expired = Task.Delay(timeout, timer.Token);
            if (await Task.WhenAny(loading, expired).ConfigureAwait(false) != loading)
            {
                var timedOut = !ct.IsCancellationRequested;
                deadline.Cancel();
                if (await Task.WhenAny(loading, Task.Delay(_abandonGrace)).ConfigureAwait(false) != loading)
                {
                    abandoned = true;
                    _taskRunner.Forget(ReleaseAbandonedLoadAsync(loading, deadline), "finish abandoned track load");
                    if (timedOut)
                        return false;

                    throw new OperationCanceledException(ct);
                }
            }

            await loading.ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            return false;
        }
        finally
        {
            timer.Cancel();
            if (!abandoned)
                deadline.Dispose();
        }
    }

    private async Task HandleLoadTimeoutAsync(
        SingleSongBase song,
        TimeSpan timeout,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        _loadTimedOut = true;
        await StopCoreAsync(CancellationToken.None).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        ResourceSaver.ReportLoad(timeout);
        _notification.ShowErrorDetails(
            "加载超时",
            $"网络较慢，{song.Name} 未能在 {timeout.TotalSeconds:0} 秒内加载完成。点击播放可重试，或切换到下一首",
            DescribePlaybackSource(song));
    }

    private ChopinAudioTicket? FindIdleProgressiveTicket()
    {
        return _playCore.CurrentPlayingTicket is ChopinAudioTicket
        {
            PlaybackSource: AudioGraphPlaybackSource
            {
                PlaybackStatus: not PlaybackStatus.Playing
            } source
        } ticket && MediaSourceTraits.IsProgressive(source.PlaybackSource)
            ? ticket
            : null;
    }

    private async Task<bool> EnsureSeekableAsync(CancellationToken ct = default)
    {
        SingleSongBase? song;
        var ticket = _playCore.CurrentPlayingTicket;
        if (ticket is null)
        {
            song = _playCore.CurrentSong ?? _state.NowPlayingProviderItem;
            if (song is null
                || await _mediaSourceService
                    .CanSeekBeforePlaybackAsync(song, ct)
                    .ConfigureAwait(false))
                return true;

            await _mediaSourceService.PrefetchAsync(song, ct).ConfigureAwait(false);
        }
        else
        {
            if (FindIdleProgressiveTicket() is not { } idle)
                return true;
            if (idle.MusicResource is not NeteaseMediaResource resource)
                return false;

            song = resource.Song;
        }

        var deadline = Stopwatch.GetTimestamp() + _progressiveSeekWait.Ticks * Stopwatch.Frequency / TimeSpan.TicksPerSecond;
        while (_mediaSourceService.IsTransferring(song))
        {
            if (Stopwatch.GetTimestamp() > deadline)
                return false;

            await Task.Delay(250, ct).ConfigureAwait(false);
            var current = _playCore.CurrentPlayingTicket;
            if (ticket is not null && !ReferenceEquals(current, ticket))
                return false;
            if (current is ChopinAudioTicket { PlaybackSource.PlaybackStatus: PlaybackStatus.Playing })
                return true;
        }

        return await _mediaSourceService
            .CanSeekBeforePlaybackAsync(song, ct)
            .ConfigureAwait(false);
    }

    private bool IsCurrentTicketSource(IPlaybackSource? source)
    {
        return source is not null
               && _playCore.CurrentPlayingTicket is ChopinAudioTicket ticket
               && ReferenceEquals(ticket.PlaybackSource, source);
    }

    private async Task NotifyTransitionOfSeekAsync(TimeSpan target, bool reload)
    {
        if (!reload
            && _currentSource is { } source
            && IsCurrentTicketSource(source)
            && ReferenceEquals(source, _player.PrimaryPlaybackSource))
        {
            try
            {
                await _activeTransition
                    .OnSeekAsync(
                        CreateTransitionContext(source, _playbackGeneration, _state.Position),
                        target,
                        CancellationToken.None)
                    .ConfigureAwait(false);
                return;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
            }
        }

        await _activeTransition.CancelAsync(CancellationToken.None).ConfigureAwait(false);
    }

    private async Task FadeOutCurrentAsync(CancellationToken ct = default)
    {
        if (_player.PrimaryPlaybackSource is not { } current
            || _player.GlobalPlaybackStatus != PlaybackStatus.Playing)
            return;

        var fadeOut = _audioService.RampVolumeAsync(current, 0, _switchFadeOut);
        var timeout = Task.Delay(_switchFadeOutLimit, ct);
        await Task.WhenAny(fadeOut, timeout).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
    }

    private bool IsCurrentGeneration(IPlaybackSource source, long generation)
    {
        return generation == _playbackGeneration
               && ReferenceEquals(source, _currentSource)
               && ReferenceEquals(source, _player.PrimaryPlaybackSource);
    }

    private void CaptureCurrentPlaybackIdentity()
    {
        _currentSource = _playCore.CurrentPlayingTicket is ChopinAudioTicket ticket
            ? ticket.PlaybackSource
            : _player.PrimaryPlaybackSource;
        _loadedSong = _state.NowPlayingProviderItem;
        _playbackGeneration++;
        PublishQualityTag();
    }

    private void PublishQualityTag()
    {
        _state.QualityTag = PlaybackQualityLevel.Of(_playCore.CurrentPlayingTicket?.MusicResource);
    }

    private TrackTransitionContext CreateTransitionContext(
        IPlaybackSource source,
        long generation,
        TimeSpan position)
    {
        var duration = _player is AudioGraphPlayer graph ? graph.PrimaryDuration : TimeSpan.Zero;
        return new TrackTransitionContext
        {
            Host = new TransitionHost(this),
            Source = source,
            Generation = generation,
            Position = position,
            Duration = duration,
            CanPreload = source is not AudioGraphPlaybackSource { UseNativeMediaPlayer: true }
                         && _playCore.ActivePlayModeId is not ("sgl" or "ltg")
                         && duration > _minimumPreloadDuration,
            PlaybackRate = _player.GetPlaybackSourceSpeed(source),
            CrossFadeDuration = TimeSpan.FromSeconds(Math.Clamp(_playbackSettings.CrossFadeTime, 2d, 10d)),
            Song = _state.NowPlayingProviderItem
        };
    }

    public Task HandleNotificationAsync(PlaybackRequestFailedNotification notification, CancellationToken ctk = new())
    {
        if (!IsCurrentPlaybackFailure(notification.Song))
            return Task.CompletedTask;

        _taskRunner.Forget(HandlePlaybackFailureAsync(notification), "handle failed playback request");
        return Task.CompletedTask;
    }

    private async Task HandlePlaybackFailureAsync(PlaybackRequestFailedNotification notification)
    {
        if (!await _autoSkipLock.WaitAsync(0).ConfigureAwait(false))
            return;

        try
        {
            if (!IsCurrentPlaybackFailure(notification.Song))
                return;

            AnnouncePlaybackFailure(notification.Song, notification.Exception, notification.Reason);
            if (_restriction.HandlesPlaybackFailure(notification.Song))
            {
                _state.IsPlaying = false;
                return;
            }

            if (StopsOnPlaybackFailure)
            {
                await StopFailedPlaybackAsync(notification.Song).ConfigureAwait(false);
                return;
            }

            var queue = await _playCore.GetPlaylistAsync().ConfigureAwait(false);
            if (queue.Count == 0)
            {
                _state.IsPlaying = false;
                return;
            }

            var skipLimit = new PlaybackFailureSkipLimit(queue.Count);
            while (skipLimit.CanSkip(queue.Count))
            {
                await MoveNextAndPlayAsync(false, false, CancellationToken.None).ConfigureAwait(false);

                if (_playCore.CurrentPlayingTicket is not null || _loadTimedOut)
                    return;

                if (StopsOnPlaybackFailure)
                {
                    var stoppedAt = _state.NowPlayingProviderItem;
                    AnnouncePlaybackFailure(stoppedAt, null);
                    await StopFailedPlaybackAsync(stoppedAt).ConfigureAwait(false);
                    return;
                }

                skipLimit.RecordFailure();
                queue = await _playCore.GetPlaylistAsync().ConfigureAwait(false);
                if (queue.Count == 0)
                {
                    _state.IsPlaying = false;
                    return;
                }
            }

            _state.IsPlaying = false;
            Debug.WriteLine("Playback auto-skip stopped because every queued song failed to resolve.");
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Playback failure auto-skip failed: {ex.Message}");
        }
        finally
        {
            _autoSkipLock.Release();
        }
    }

    private bool StopsOnPlaybackFailure => _playbackSettings.PlaybackFailureAction == PlaybackFailureAction.Stop;

    private string DescribePlaybackSource(SingleSongBase? song)
    {
        return song?.ProviderId == "ncm"
            ? $"网易云音乐，歌曲 ID={NeteaseTrack.IdOf(song)}，设置音质={_playbackSettings.AudioRate}"
            : $"音源={song?.ProviderId}，类型={song?.TypeId}";
    }

    private void AnnouncePlaybackFailure(SingleSongBase? failedSong, Exception? failure, string? reason = null)
    {
        var source = DescribePlaybackSource(failedSong);
        var unavailable = $"未能获取 {failedSong?.Name} 的音源";
        if (failure is null)
        {
            _notification.ShowErrorDetails("歌曲无法播放", unavailable,
                string.IsNullOrWhiteSpace(reason) ? source : $"{source}\r\n{reason}");
            return;
        }

        var message = failure is NeteaseSongUrlResolver.SongUrlException
            ? unavailable
            : $"{failedSong?.Name}: {failure.Message}";
        _notification.ShowErrorDetails("歌曲播放失败", message,
            $"{source}\r\n{LoadFailureClassifier.Describe(failure)}");
    }

    private async Task StopFailedPlaybackAsync(SingleSongBase? failedSong)
    {
        await _transitionGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!IsCurrentPlaybackFailure(failedSong) || IsCurrentTicketSource(_currentSource))
                return;

            await _activeTransition.CancelAsync(CancellationToken.None).ConfigureAwait(false);
            await StopCoreAsync(CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            _transitionGate.Release();
        }
    }

    private bool IsCurrentPlaybackFailure(SingleSongBase? failedSong)
    {
        if (failedSong is null || _state.NowPlayingProviderItem is not { } currentSong)
            return false;

        return ReferenceEquals(failedSong, currentSong)
               || (failedSong.ProviderId == currentSong.ProviderId
                   && failedSong.TypeId == currentSong.TypeId
                   && failedSong.ActualId == currentSong.ActualId);
    }

    #endregion

    #region IDisposable

    /// <summary>
    ///     释放资源，取消订阅播放器事件
    /// </summary>
    public void Dispose()
    {
        lock (_disposeGate) StopSynchronousResources();
        CancelOwnedWork();
    }

    public ValueTask DisposeAsync()
    {
        TaskCompletionSource completion;
        lock (_disposeGate)
        {
            StopSynchronousResources();
            if (_disposeCompletion is not null) return new ValueTask(_disposeCompletion.Task);
            completion = _disposeCompletion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        CancelOwnedWork();
        // Completion is shared by all callers; the worker catches failures into the TCS.
        _ = FinishDisposalAsync(completion);
        return new ValueTask(completion.Task);
    }

    private void StopSynchronousResources()
    {
        if (_disposed)
            return;

        _disposed = true;
        _globalTimer.SecondTick -= OnGlobalTimerSecondTick;
        _playbackSettings.PropertyChanged -= OnPlaybackSettingsPropertyChanged;
        if (_player is AudioGraphPlayer graphPlayer)
        {
            graphPlayer.OnTrackReachesEnd -= OnTrackReachesEnd;
            graphPlayer.OnPlaybackSourceFailed -= OnPlaybackSourceFailed;
            graphPlayer.OnGlobalPlaybackStatusChanged -= OnGlobalPlaybackStatusChanged;
            graphPlayer.OnPositionChanged -= OnPositionChanged;
            graphPlayer.OnIdlePositionChanged -= OnIdlePositionChanged;
            graphPlayer.OnPrimaryPlaybackSourceChanged -= OnPrimaryPlaybackSourceChanged;
            graphPlayer.OnDeviceLost -= OnAudioDeviceLost;
        }

        if (_initialized)
            MediaDevice.DefaultAudioRenderDeviceChanged -= OnDefaultAudioRenderDeviceChanged;
        _state.PropertyChanged -= OnPlaybackStatePropertyChanged;
        _smtc?.ButtonPressed -= SMTC_ButtonPressed;
        _smtc?.PlaybackPositionChangeRequested -= SMTC_PlaybackPositionChangeRequested;

    }

    private void CancelOwnedWork()
    {
        // Cancellation callbacks run outside the lifecycle lock; completed sources
        // may already have detached from their owning operation.
        try { _deviceRefreshCts?.Cancel(); }
        catch (Exception ex) { System.Diagnostics.Trace.WriteLine(ex); }
        try { _prefetchCts?.Cancel(); }
        catch (Exception ex) { System.Diagnostics.Trace.WriteLine(ex); }
        try { _playbackCts?.Cancel(); }
        catch (ObjectDisposedException) { }
        catch (Exception ex) { System.Diagnostics.Trace.WriteLine(ex); }
        try { _lyricCts?.Cancel(); }
        catch (ObjectDisposedException) { }
        catch (Exception ex) { System.Diagnostics.Trace.WriteLine(ex); }
    }

    private static void CancelPrevious(OwnedCancellation? source)
    {
        try { source?.Cancel(); }
        catch (Exception ex) { System.Diagnostics.Trace.WriteLine($"Playback cancellation callback failed: {ex}"); }
    }

    private async Task FinishDisposalAsync(TaskCompletionSource completion)
    {
        Exception? failure = null;
        try
        {
            Task[] jobs;
            lock (_disposeGate) jobs = _ownedJobs.ToArray();
            try { await Task.WhenAll(jobs).ConfigureAwait(false); }
            catch (OperationCanceledException) { }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"Background playback cleanup failed: {ex}"); }
            await _transitionGate.WaitAsync().ConfigureAwait(false);
            try { await _activeTransition.CancelAsync(CancellationToken.None).ConfigureAwait(false); }
            finally { _transitionGate.Release(); }
        }
        catch (Exception ex) { failure = ex; }
        finally
        {
            _playbackCts?.Complete();
            _lyricCts?.Dispose();
            // Managed gates stay valid for canceled callers unwinding their finally blocks.
        }
        if (failure is null) completion.TrySetResult();
        else completion.TrySetException(failure);
    }
    #endregion
}
