using System;
using System.Threading;
using System.Threading.Tasks;
using Windows.Media;
using Windows.Media.Audio;
using Windows.Media.Core;
using Windows.Media.MediaProperties;
using Windows.Media.Playback;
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
        var item = new MediaPlaybackItem(source);
        await source.OpenAsync().AsTask(ct).ConfigureAwait(false);
        if (item.AudioTracks.Count != 1 ||
            item.AudioTracks[0].GetEncodingProperties() is not { } track ||
            !string.Equals(track.Subtype, MediaEncodingSubtypes.Eac3, StringComparison.OrdinalIgnoreCase))
            return "测试音源未识别为 Dolby Digital Plus，无法验证解码能力。";

        var settings = new AudioGraphAudioSetting { DefaultDeviceId = deviceId, AutoFallback = true };
        var graphSettings = await settings.GetAudioGraphSettingsAsync().WaitAsync(ct).ConfigureAwait(false);
        var created = await AudioGraph.CreateAsync(graphSettings).AsTask(ct).ConfigureAwait(false);
        if (created.Status != AudioGraphCreationStatus.Success)
            return $"无法初始化音频设备（{created.Status}）。";
        using var graph = created.Graph;
        var input = await graph.CreateMediaSourceAudioInputNodeAsync(source).AsTask(ct).ConfigureAwait(false);
        if (input.Status != MediaSourceAudioInputNodeCreationStatus.Success)
            return $"无法解码 Dolby Digital Plus，请检查系统解码器（{input.Status}）。";

        // A muted output clocks the graph in real time. The independent tap reads decoded frames.
        var output = await graph.CreateDeviceOutputNodeAsync().AsTask(ct).ConfigureAwait(false);
        if (output.Status != AudioDeviceNodeCreationStatus.Success)
            return $"无法打开音频输出设备（{output.Status}）。";
        using var tap = graph.CreateFrameOutputNode();
        input.Node.AddOutgoingConnection(output.DeviceOutputNode, 0);
        input.Node.AddOutgoingConnection(tap);
        graph.Start();
        try
        {
            for (var i = 0; i < 30; i++)
            {
                await Task.Delay(100, ct).ConfigureAwait(false);
                using var frame = tap.GetFrame();
                using var buffer = frame.LockBuffer(AudioBufferAccessMode.Read);
                if (buffer.Length > 0 && input.Node.Position.TotalMilliseconds >= 200)
                    return $"解码成功 · Dolby Digital Plus（E-AC-3） · {track.SampleRate / 1000d:g} kHz · {track.ChannelCount} 声道";
            }
            return "未能确认解码输出，请检查网络和音频设备后重试。";
        }
        finally
        {
            graph.Stop();
        }
    }
}
