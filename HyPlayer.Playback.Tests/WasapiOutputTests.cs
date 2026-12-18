using System.Diagnostics;
using System.Runtime.InteropServices.WindowsRuntime;
using HyPlayer.UWP.Chopin.Abstractions.Models;
using HyPlayer.UWP.Chopin.Output;
using TUnit.Core;
using Windows.Devices.Enumeration;
using Windows.Media.Core;
using Windows.Media.Audio;
using Windows.Media.Render;
using Windows.Storage.Streams;

namespace HyPlayer.Playback.Tests;

public sealed class WasapiOutputTests
{
    [Test]
    public void Rejects_a_ten_millisecond_packet_every_fifteen_milliseconds()
    {
        ExclusiveRenderer.CheckPacing(TimeSpan.FromSeconds(1), 48000, 48000);
        try { ExclusiveRenderer.CheckPacing(TimeSpan.FromSeconds(1), 32000, 48000); }
        catch (TimeoutException) { return; }
        throw new InvalidOperationException("A 2/3-speed render loop did not trigger fallback.");
    }

    [Test]
    public void Default_output_is_shared()
    {
        Check(!new AudioGraphAudioSetting().ExclusiveMode, "Exclusive output must be opt-in.");
    }

    [Test]
    [Arguments(16, 16, "008000C000000040FF7F")]
    [Arguments(24, 24, "0000800000C0000000000040FFFF7F")]
    [Arguments(32, 24, "00000080000000C0000000000000004000FFFF7F")]
    [Arguments(32, 32, "00000080000000C00000000000000040FFFFFF7F")]
    public void Encodes_clipped_little_endian_pcm(int container, int valid, string expected)
    {
        var format = new WaveFormat(48000, (ushort)container, (ushort)valid);
        var buffer = new byte[5 * container / 8];
        format.Encode([-1.25f, -0.5f, 0f, 0.5f, 1.25f], buffer);
        Check(Convert.ToHexString(buffer) == expected, $"Incorrect {valid}-in-{container} PCM representation.");
    }

    // Explicitly opt in with the exact display name of an unused test endpoint.
    [Test]
    [Arguments("HYPLAYER_EXCLUSIVE_DEVICE", true)]
    [Arguments("HYPLAYER_EXCLUSIVE_DISABLED_DEVICE", false)]
    public async Task Switch_live_output_and_resume(string variable, bool supported)
    {
        var name = Environment.GetEnvironmentVariable(variable);
        Skip.Unless(!string.IsNullOrEmpty(name), $"Set {variable} to a test device name.");
        var devices = await DeviceInformation.FindAllAsync(DeviceClass.AudioRender);
        var id = devices.Single(d => d.Name == name).Id;
        var shared = new AudioGraphAudioSetting { DefaultDeviceId = id };
        var exclusive = new AudioGraphAudioSetting { DefaultDeviceId = id, ExclusiveMode = true };
        using var wav = new InMemoryRandomAccessStream();
        await wav.WriteAsync(SilentWave().AsBuffer());
        wav.Seek(0);
        using var source = new AudioGraphPlaybackSource(MediaSource.CreateFromStream(wav, "audio/wav"));
        using var player = new AudioGraphPlayer();
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        player.OnTrackReachesEnd += _ => ended.TrySetResult();
        await player.InitializePlayer(shared);
        await player.ConnectPlaybackSourceAsync(source, new PlaybackOptions { AutoPlay = false });
        player.PlayPlaybackSource(source);
        player.PlayAll();
        await Task.Delay(250);

        await player.ChangePlayerServiceImplementation(exclusive);
        await WaitForOutput(player);
        Check(player.IsExclusiveActive == supported, $"Unexpected mode. HRESULT {player.ExclusiveFailure:X8}");
        if (!supported)
            Check(player.ExclusiveFailure == unchecked((int)0x8889000E), $"Expected exclusive disabled, got {player.ExclusiveFailure:X8}.");
        Check(!supported || player.ExclusiveBitDepth >= 16, "Missing active output format.");
        Check(player.PrimaryPlaybackSource == source, "Mode switch replaced the audio source.");
        var before = player.GetPlaybackSourcePosition(source);
        await Task.Delay(550);
        var delta = player.GetPlaybackSourcePosition(source) - before;
        Check(delta.TotalMilliseconds is > 250 and < 900, $"Unexpected clock advance {delta}.");
        var position = player.GetPlaybackSourcePosition(source);
        player.PauseAll();
        player.PausePlaybackSource(source);
        Check(!player.IsExclusiveActive, "Pause retained exclusive output.");
        var paused = player.GetPlaybackSourcePosition(source);
        Check((paused - position).Duration() < TimeSpan.FromMilliseconds(250), $"Pause jumped from {position} to {paused}.");
        player.PlayPlaybackSource(source);
        player.PlayAll();
        await WaitForOutput(player);
        Check(player.IsExclusiveActive == supported, $"Resume failed. HRESULT {player.ExclusiveFailure:X8}");
        if (supported)
        {
            player.SetOutputSuspended(true);
            Check(!player.IsExclusiveActive, "Suspending retained exclusive output.");
            player.SetOutputSuspended(false);
            await WaitForOutput(player);
            Check(player.IsExclusiveActive, $"Reactivation failed. HRESULT {player.ExclusiveFailure:X8}");
        }
        await player.ChangePlayerServiceImplementation(shared);
        Check(!player.IsExclusiveActive && player.ExclusiveFailure == null, "Shared output did not recover.");
        if (supported)
        {
            await player.ChangePlayerServiceImplementation(exclusive);
            await WaitForOutput(player);
            Check(player.IsExclusiveActive, $"Reopening failed. HRESULT {player.ExclusiveFailure:X8}");
        }
        Check(!ended.Task.IsCompleted, "Premature end during mode switch.");
        var clock = Stopwatch.StartNew();
        player.SeekPlaybackSource(TimeSpan.FromSeconds(4), source);
        await ended.Task.WaitAsync(TimeSpan.FromSeconds(4));
        Check(clock.ElapsedMilliseconds is > 700 and < 2000, $"Unexpected end time {clock.Elapsed}.");
        Check(player.IsExclusiveActive == supported, $"Seek changed the output. HRESULT {player.ExclusiveFailure:X8}");
        player.DisconnectPlaybackSource(source);
        Check(!player.IsExclusiveActive, "Disconnect retained exclusive output.");
        if (supported)
        {
            // A new player must be able to claim the endpoint, even while the
            // original player and graph are still alive.
            using var second = new AudioGraphPlayer();
            using var other = new InMemoryRandomAccessStream();
            await other.WriteAsync(SilentWave().AsBuffer());
            other.Seek(0);
            using var track = new AudioGraphPlaybackSource(MediaSource.CreateFromStream(other, "audio/wav"));
            await second.InitializePlayer(new AudioGraphAudioSetting
            {
                DefaultDeviceId = id, ExclusiveMode = true, EnableFFTProcessing = true
            });
            await second.ConnectPlaybackSourceAsync(track, new PlaybackOptions { AutoPlay = false });
            Check(!second.IsExclusiveActive, "Preloading claimed an exclusive device.");
            second.PlayPlaybackSource(track);
            second.PlayAll();
            await WaitForOutput(second);
            Check(second.IsExclusiveActive, $"Cold startup failed. HRESULT {second.ExclusiveFailure:X8}");
            second.DisconnectPlaybackSource(track);
        }
    }

    private static async Task WaitForOutput(AudioGraphPlayer player)
    {
        for (int i = 0; i < 250; i++)
        {
            if (player.IsExclusiveActive || player.ExclusiveFailure.HasValue) return;
            await Task.Delay(20);
        }
        throw new TimeoutException("Output did not start.");
    }

    [Test]
    [NotInParallel]
    public async Task Exclusive_pause_with_fades_keeps_advancing()
    {
        var name = Environment.GetEnvironmentVariable("HYPLAYER_EXCLUSIVE_DEVICE");
        Skip.Unless(!string.IsNullOrEmpty(name), "Select a test endpoint.");
        var device = (await DeviceInformation.FindAllAsync(DeviceClass.AudioRender)).Single(d => d.Name == name);
        using var wav = new InMemoryRandomAccessStream();
        await wav.WriteAsync(SilentWave(18).AsBuffer());
        wav.Seek(0);
        using var source = new AudioGraphPlaybackSource(HyPlayer.Platform.Playback.MediaSources.RechunkedAudioSource.TryCreate(wav)
            ?? throw new InvalidOperationException("Could not create the chunked media stream."));
        using var player = new AudioGraphPlayer();
        await player.InitializePlayer(new AudioGraphAudioSetting { DefaultDeviceId = device.Id, ExclusiveMode = true, OutputVolume = 0.3 });
        await player.ConnectPlaybackSourceAsync(source, new PlaybackOptions { AutoPlay = false });
        for (int i = 0; i < 3; i++)
        {
            player.PlayPlaybackSource(source);
            player.PlayAll(TimeSpan.FromMilliseconds(220));
            await WaitForOutput(player);
            Check(player.IsExclusiveActive, $"Failed activation {player.ExclusiveFailure:X8}.");
            var start = player.GetPlaybackSourcePosition(source);
            await Task.Delay(2000);
            var now = player.GetPlaybackSourcePosition(source);
            Check((now - start).TotalSeconds is > 1.7 and < 2.3, $"Playback clock stalled: {start} to {now}.");
            await player.PauseAllAsync(TimeSpan.FromMilliseconds(180)).WaitAsync(TimeSpan.FromSeconds(2));
            player.PausePlaybackSource(source);
            Check(!player.IsExclusiveActive, "Pause did not release device.");
        }
        player.DisconnectPlaybackSource(source);
    }

    [Test]
    [NotInParallel]
    public async Task Continuous_exclusive_output_tolerates_periodic_decoder_stalls()
    {
        var name = Environment.GetEnvironmentVariable("HYPLAYER_EXCLUSIVE_DEVICE");
        Skip.Unless(!string.IsNullOrEmpty(name), "Select a test endpoint.");
        var device = (await DeviceInformation.FindAllAsync(DeviceClass.AudioRender)).Single(d => d.Name == name);
        using var wav = new InMemoryRandomAccessStream();
        await wav.WriteAsync(SilentWave(12).AsBuffer());
        wav.Seek(0);
        using var media = MediaSource.CreateFromStream(wav, "audio/wav");
        var result = await AudioGraph.CreateAsync(new AudioGraphSettings(AudioRenderCategory.Media)
            { PrimaryRenderDevice = device });
        Check(result.Status == AudioGraphCreationStatus.Success, $"Graph unavailable: {result.Status} {result.ExtendedError}");
        using var graph = result.Graph;
        using var node = (await graph.CreateMediaSourceAudioInputNodeAsync(media)).Node;
        using var bus = graph.CreateSubmixNode();
        using var master = graph.CreateSubmixNode();
        using var tap = graph.CreateFrameOutputNode(HyPlayer.UWP.Chopin.Dsp.DecodedVoice.Format(graph.EncodingProperties.SampleRate));
        node.AddOutgoingConnection(bus);
        bus.AddOutgoingConnection(master);
        master.AddOutgoingConnection(tap);
        var rate = graph.EncodingProperties.SampleRate;
        int quantum = graph.SamplesPerQuantum;
        int n = 0;
        graph.QuantumStarted += (_, _) =>
        {
            // Stall the producer once per second, leaving the real WASAPI clock running.
            if (++n % (rate / quantum) == 0) Thread.Sleep(35);
        };
        var failure = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var renderer = new ExclusiveRenderer(graph, tap, device.Id, 0, (_, error) =>
        {
            if (error != null) failure.TrySetResult(error);
        });
        renderer.Start();
        if (await Task.WhenAny(failure.Task, Task.Delay(7500)) == failure.Task) throw await failure.Task;
        Check(renderer.DeviceFrames > rate * 6 && renderer.StarvedFrames == 0,
            $"At {rate} Hz, played {renderer.DeviceFrames} frames, missing {renderer.StarvedFrames} frames.");
    }

    private static byte[] SilentWave(int seconds = 5)
    {
        int bytes = 48000 * 2 * 2 * seconds;
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write("RIFF"u8); writer.Write(36 + bytes); writer.Write("WAVEfmt "u8);
        writer.Write(16); writer.Write((short)1); writer.Write((short)2); writer.Write(48000);
        writer.Write(48000 * 4); writer.Write((short)4); writer.Write((short)16);
        writer.Write("data"u8); writer.Write(bytes); writer.Write(new byte[bytes]);
        return stream.ToArray();
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
