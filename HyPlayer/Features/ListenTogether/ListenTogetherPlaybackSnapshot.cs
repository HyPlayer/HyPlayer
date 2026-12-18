using System;

namespace HyPlayer.Features.ListenTogether;

internal readonly record struct ListenTogetherPlaybackSnapshot(string SongId, bool IsPlaying, TimeSpan Position, long SeekVersion);
