using System;
using System.Collections.Generic;
using System.Threading;
using HyPlayer.Application.Notifications;
using HyPlayer.Domain.Music;
using HyPlayer.PlayCore.Abstraction.Models.SingleItems;

namespace HyPlayer.Features.Playback.Services;

public sealed class PlaybackRestriction
{
    private static readonly AsyncLocal<bool> _exempt = new();
    private readonly INotificationService _notification;
    private volatile IPlaybackRestrictionPolicy? _policy;

    public PlaybackRestriction(INotificationService notification)
    {
        _notification = notification;
    }

    public event EventHandler? PlayRequested;

    public bool IsActive => _policy is not null;

    public void Apply(IPlaybackRestrictionPolicy? policy)
    {
        _policy = policy;
    }

    public IDisposable Exemption()
    {
        var previous = _exempt.Value;
        _exempt.Value = true;
        return new ExemptionScope(previous);
    }

    public bool Allows(PlaybackRequest request, IReadOnlyList<SingleSongBase>? songs = null)
    {
        if (_exempt.Value) return true;
        if (_policy?.Deny(request, songs) is { } denial)
        {
            if (denial is { ActionText: { } actionText, Action: { } action })
                _notification.ShowAction("正在一起听", denial.Message, actionText, action);
            else
                _notification.ShowMessage("正在一起听", denial.Message);
            return false;
        }

        if (request is not (PlaybackRequest.Seek or PlaybackRequest.ChangePlayMode))
            PlayRequested?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public bool Allows(PlaybackRequest request, SingleSongBase song)
    {
        return Allows(request, [song]);
    }

    public bool Allows(MusicResource resource)
    {
        return Allows(resource is MusicResource.Radio ? PlaybackRequest.PlayPodcast : PlaybackRequest.PlayItems);
    }

    public bool HandlesPlaybackFailure(SingleSongBase? song)
    {
        return _policy?.HandlePlaybackFailure(song) == true;
    }

    /// <summary>Lets the active policy take ownership of natural track completion.</summary>
    /// <param name="song">The completed song.</param>
    /// <returns>True when normal automatic advancement should be suppressed.</returns>
    public bool HandlesTrackCompleted(SingleSongBase song) => _policy?.HandleTrackCompleted(song) == true;

    /// <summary>Routes explicit play/pause intent to the active policy.</summary>
    /// <param name="isPlaying">The requested playback state.</param>
    /// <returns>True when playback is deferred by the policy.</returns>
    public bool HandlesPlaybackIntent(bool isPlaying) => !_exempt.Value && _policy?.HandlePlaybackIntent(isPlaying) == true;

    private sealed class ExemptionScope(bool previous) : IDisposable
    {
        public void Dispose()
        {
            _exempt.Value = previous;
        }
    }
}
