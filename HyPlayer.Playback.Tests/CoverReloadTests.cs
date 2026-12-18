using AwesomeAssertions;
using HyPlayer.Domain;
using HyPlayer.Features.Playback.Services;
using HyPlayer.NeteaseProvider.Models;
using HyPlayer.PlayCore.Abstraction.Interfaces.ProvidableItem;
using HyPlayer.PlayCore.Abstraction.Models;
using HyPlayer.PlayCore.Abstraction.Models.Resources;
using TUnit.Core;

namespace HyPlayer.Playback.Tests;

public sealed class CoverReloadTests
{
    private readonly PlaybackStateService _state = new();

    private PlaybackNotificationService CreateService() => new(_state, null!, action =>
    {
        action();
        return Task.CompletedTask;
    });

    [Test]
    public void Background_choices_match_the_settings_list_and_keep_stored_ids()
    {
        var choices = Enum.GetValues<BackgroundType>();
        choices.Should().Equal(BackgroundType.CoverBlur, BackgroundType.Isolation);
        choices.Select(choice => (int)choice).Should().Equal(0, 3);
    }

    [Test]
    public async Task Unloaded_page_cancels_pending_color_work_before_opening_the_image()
    {
        var cancelled = new CancellationToken(true);
        Func<Task> load = () => Platform.Imaging.ColorHelper.ExtractCoverAsync(
            new Uri("https://cover.invalid/a"), default, true, true, cancelled);
        await load.Should().ThrowAsync<OperationCanceledException>();
    }

    [Test]
    public async Task Delayed_cover_cannot_replace_same_song_after_return_or_retry()
    {
        var pending = new TaskCompletionSource<ResourceResultBase>(TaskCreationOptions.RunContinuationsAsynchronously);
        var song = new DeferredSong { ActualId = "a", Artists = [], Result = pending.Task };
        var service = CreateService();
        _state.SetNowPlaying(song);
        var first = service.OnTrackChangedAsync(song);
        _state.SetNowPlaying(new NeteaseSong { ActualId = "b", Artists = [] });
        _state.SetNowPlaying(song);
        pending.SetResult(NeteaseImageResourceResult.FromUrl("https://cover.invalid/old"));
        await first;
        _state.CoverUri.Should().BeNull();

        pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        song.Result = pending.Task;
        var second = service.OnTrackChangedAsync(song);
        song.Result = Task.FromResult<ResourceResultBase>(NeteaseImageResourceResult.FromUrl("https://cover.invalid/new"));
        await service.OnTrackChangedAsync(song);
        pending.SetResult(NeteaseImageResourceResult.FromUrl("https://cover.invalid/old"));
        await second;
        _state.CoverUri.Should().Be(new Uri("https://cover.invalid/new"));
    }

    [Test]
    public async Task Missing_and_failed_covers_can_be_retried_and_cleared()
    {
        var service = CreateService();
        var song = new DeferredSong { ActualId = "a", Artists = [],
            Result = Task.FromResult<ResourceResultBase>(NeteaseImageResourceResult.FromUrl(null)) };
        _state.SetNowPlaying(song);
        await service.OnTrackChangedAsync(song);
        _state.CoverUri.Should().BeNull();
        song.Result = Task.FromException<ResourceResultBase>(new HttpRequestException());
        await service.OnTrackChangedAsync(song);
        _state.CoverUri.Should().BeNull();
        song.Result = Task.FromResult<ResourceResultBase>(NeteaseImageResourceResult.FromUrl("https://cover.invalid/a"));
        await service.OnTrackChangedAsync(song);
        _state.CoverUri.Should().NotBeNull();
        _state.ClearNowPlaying();
        await service.OnTrackChangedAsync(song);
        _state.CoverUri.Should().BeNull();
    }

    private sealed class DeferredSong : NeteaseSong, IHasCover
    {
        public required Task<ResourceResultBase> Result { get; set; }

        Task<ResourceResultBase> IHasCover.GetCoverAsync(ImageResourceQualityTag? qualityTag, CancellationToken ctk)
            => Result;
    }
}
