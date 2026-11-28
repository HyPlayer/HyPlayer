using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using HyPlayer.PlayCore.Abstraction.Models.SingleItems;

namespace HyPlayer.Features.Playback.Services;

/// <summary>
///     播放控制服务，封装底层 IPlayer 操作，协调播放状态更新
/// </summary>
public interface IPlaybackControlService
{
    /// <summary>是否正在播放</summary>
    bool IsPlaying { get; }

    /// <summary>当前播放位置</summary>
    TimeSpan Position { get; }

    /// <summary>
    ///     音量 (0.0 ~ 1.0)
    /// </summary>
    double Volume { get; set; }

    /// <summary>
    ///     Applies or removes per-track audio gain without replacing connected playback sources.
    /// </summary>
    void SetAudioGainEnabled(bool enabled);

    void SetPlaybackSpeed(double speed);

    event EventHandler<SeekRequestedEventArgs>? SeekRequested;

    Task SetTransitionAsync(string transitionId, CancellationToken ct = default);

    Task SetPlayModeAsync(string playModeId, CancellationToken ct = default);

    Task ClearQueueAsync(CancellationToken ct = default);

    /// <summary>Synchronizes queue contents while retaining the active audio ticket and matching song instances.</summary>
    /// <param name="songs">The desired queue in display order.</param>
    /// <param name="ct">Cancellation of the queue update.</param>
    /// <returns>The completion of the update.</returns>
    Task SynchronizeQueueAsync(IReadOnlyList<SingleSongBase> songs, CancellationToken ct = default);

    /// <summary>Opens a song in the paused state for a subsequent synchronized start.</summary>
    /// <param name="song">The queued song to prepare.</param>
    /// <param name="ct">Cancellation of the preparation.</param>
    /// <returns>The preparation generation, or null when the source could not be opened.</returns>
    Task<long?> PrepareSynchronizedTrackAsync(SingleSongBase song, CancellationToken ct = default);

    /// <summary>Positions a prepared source before making it audible, rejecting superseded preparations.</summary>
    /// <param name="preparation">The generation returned by preparation.</param>
    /// <param name="position">Computes the current expected position after asynchronous source preparation.</param>
    /// <param name="isPlaying">Reads the latest play/pause intent after positioning.</param>
    /// <param name="ct">Cancellation of the synchronized start.</param>
    /// <returns>Whether the prepared source was still current and was successfully positioned.</returns>
    Task<bool> CommitSynchronizedTrackAsync(long preparation, Func<TimeSpan> position, Func<bool> isPlaying,
        CancellationToken ct = default);

    /// <summary>
    ///     Replaces the queue without stopping or reloading the currently playing audio source.
    ///     The replacement is rejected if <paramref name="expectedCurrentSong" /> is no longer playing.
    /// </summary>
    Task<bool> ReplaceQueueKeepingPlaybackAsync(
        IReadOnlyList<SingleSongBase> songs,
        SingleSongBase expectedCurrentSong,
        string? playSourceId,
        CancellationToken ct = default);

    /// <summary>跳转到指定位置</summary>
    Task SeekAsync(TimeSpan target);

    /// <summary>播放</summary>
    void Play();

    /// <summary>暂停</summary>
    void Pause();

    /// <summary>停止当前播放</summary>
    Task StopAsync(CancellationToken ct = default);

    /// <summary>切换播放/暂停</summary>
    void TogglePlayPause();

    /// <summary>
    ///     加载 Provider 曲目媒体源并播放
    /// </summary>
    /// <param name="song">要播放的 Provider 曲目</param>
    /// <param name="autoPlay">是否自动开始播放</param>
    /// <param name="removeCurrentSongs">是否移除当前播放的所有曲目</param>
    Task LoadAndPlayAsync(SingleSongBase song, bool autoPlay = true, bool removeCurrentSongs = true);

    Task MoveNextAndPlayAsync(bool userInitiated);

    Task MovePreviousAndPlayAsync();

    /// <summary>
    ///     初始化播放器（AudioGraph 等底层资源）
    /// </summary>
    Task InitializeAsync();

    Task ApplyAudioDeviceAsync();
}
