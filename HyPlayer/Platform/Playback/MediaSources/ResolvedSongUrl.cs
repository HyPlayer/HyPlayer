using System;
using HyPlayer.NeteaseApi.ApiContracts.Song;

namespace HyPlayer.Platform.Playback.MediaSources;

public sealed record ResolvedSongUrl(Uri Uri, SongUrlResponse.SongUrlItem Item);
