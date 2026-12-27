using System;
using System.Threading;
using System.Threading.Tasks;
using Windows.Media.Core;
using Windows.Media.MediaProperties;
using HyPlayer.Platform.Playback.MediaSources;
using HyPlayer.UWP.Chopin.Abstractions.Models;

namespace HyPlayer.Features.Settings.Services;

internal static class DolbyDecodeTest
{
    // Use a known DD+ track without the ordinary quality fallback or the playback cache.
    private const string TestSongId = "1936180813";

    internal static async Task<string> RunAsync(NeteaseSongUrlResolver resolver, string deviceId, CancellationToken ct)
    {
        var resolved = await resolver.TryRequestDolbyAsync(TestSongId, ct).ConfigureAwait(false);
        if (resolved is null)
            return "未获取到网易云杜比全景声测试音源。请检查网络、登录状态和会员权益，暂时无法判断解码能力。";

        using var source = MediaSource.CreateFromUri(resolved.Uri);
        var settings = new AudioGraphAudioSetting { DefaultDeviceId = deviceId, AutoFallback = true };
        var track = await AudioGraphPlayer.TestNativePlaybackAsync(source, settings, ct).ConfigureAwait(false);
        if (!string.Equals(track.Subtype, MediaEncodingSubtypes.Eac3, StringComparison.OrdinalIgnoreCase))
            return "测试音源未识别为 Dolby Digital Plus，无法验证解码能力。";

        return $"解码成功 · Dolby Digital Plus（E-AC-3） · {track.SampleRate / 1000d:g} kHz · {track.ChannelCount} 声道";
    }
}
