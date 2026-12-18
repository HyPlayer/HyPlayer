using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using HyPlayer.UWP.Chopin.Abstractions.Models;
using HyPlayer.UWP.Chopin.Dsp;
using HyPlayer.UWP.Chopin.Output;
using HyPlayer.UWP.Chopin.Utils;
using TUnit.Core;
using Windows.Devices.Enumeration;
using Windows.Media;
using Windows.Media.Audio;
using Windows.Media.Core;
using Windows.Media.Render;
using Windows.Storage.Streams;

namespace HyPlayer.Playback.Tests;

public sealed class SourceFormatTests
{
    [Test]
    [NotInParallel]
    public async Task Native_playback_uses_its_own_clock_and_releases_the_device_for_the_graph()
    {
        using var player = new AudioGraphPlayer();
        await player.InitializePlayer(new AudioGraphAudioSetting { OutputVolume = 0 });
        player.IsMuted = true;
        foreach (var native in new[] { false, true, false })
        {
            using var data = new InMemoryRandomAccessStream();
            await data.WriteAsync(Wave(48000, 16, silent: true, seconds: 3).AsBuffer());
            data.Seek(0);
            using var source = new AudioGraphPlaybackSource(MediaSource.CreateFromStream(data, "audio/wav"))
                { UseNativeMediaPlayer = native };
            await player.ConnectPlaybackSourceAsync(source, new PlaybackOptions { AutoPlay = false });
            Check(player.IsNativePlayback == native && (player.PrimaryAudioInputNode == null) == native,
                "Track attached to the wrong output.");
            Check(player.PrimaryDuration.TotalSeconds > 2 && player.GetConnectedPlaybackSource().Single() == source,
                "Missing track metadata.");
            player.SetPlaybackSourceOutputVolume(0.5, source);
            player.SetPlaybackSourceAudioGain(0.75, source);
            Check(player.GetPlaybackSourceOutputVolume(source) == 0.5 && player.GetPlaybackSourceAudioGain(source) == 0.75,
                "Track gain was lost.");
            player.PlayPlaybackSource(source);
            player.PlayAll();
            for (var i = 0; i < 60 && player.GetPlaybackSourcePosition(source).TotalMilliseconds < 100; i++)
                await Task.Delay(50);
            Check(player.TryGetPrimaryClock(out _, out var time, out _) && time.TotalMilliseconds >= 100,
                "Playback clock stalled.");
            await player.PauseAllAsync(TimeSpan.FromMilliseconds(40)).WaitAsync(TimeSpan.FromSeconds(3));
            player.PausePlaybackSource(source);
            player.SeekPlaybackSource(TimeSpan.FromSeconds(2), source);
            if (native)
            {
                var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                player.OnTrackReachesEnd += track => { if (track == source) ended.TrySetResult(); };
                player.SetUserPlaybackSpeed(1.25, source, true);
                player.PlayPlaybackSource(source);
                player.PlayAll();
                await ended.Task.WaitAsync(TimeSpan.FromSeconds(4));
            }
            player.DisconnectPlaybackSource(source);
            Check(player.ConnectedPlaybackSourceCount == 0 && player.GlobalPlaybackStatus == PlaybackStatus.Closed,
                "Track was not disconnected.");
        }
    }

    [Test]
    public void Rejects_inexact_conversion_and_unsupported_sources()
    {
        Check(new SourceFormat(44100, 1, 16, "PCM").RequiredBits == 0, "Mono requires channel mapping.");
        Check(new SourceFormat(48000, 2, 32, "PCM").RequiredBits == 0, "32-bit integers cannot roundtrip via float.");
        Check(new SourceFormat(44100, 2, 16, "MP3").RequiredBits == 0, "Lossy stream accepted.");
        Check(new SourceFormat(96000, 2, 24, "FLAC").RequiredBits == 24, "24-bit FLAC lost precision.");
        Check(new SourceFormat(48000, 2, 16, "PCM").RequiredBits == 16, "WAV metadata not recognized.");
        var fmt = new WaveFormat(44100, 16, 16);
        try { fmt.Encode([1f / 65536], new byte[2], exact: true); }
        catch (COMException e) when (e.HResult == unchecked((int)0x88890008)) { return; }
        throw new InvalidOperationException("Inexact sample was rounded in strict mode.");
    }

    [Test]
    [NotInParallel]
    public async Task Prepare_each_track_at_its_own_rate_or_report_a_mismatch()
    {
        using var player = new AudioGraphPlayer();
        var settings = new AudioGraphAudioSetting { ExclusiveMode = true, BitPerfect = true };
        await player.InitializePlayer(settings);
        player.SetOutputVolume(0.25);
        player.IsMuted = true;
        foreach (var (rate, bits) in new[] { (44100, 16), (48000, 16), (96000, 16), (44100, 16),
                                             (48000, 24), (48000, 24), (44100, 24), (96000, 24), (48000, 24) })
        {
            var supportedRate = ExclusiveStream.ChooseGraphRate(settings.ResolvedDeviceId, (uint)rate);
            using var data = new InMemoryRandomAccessStream();
            await data.WriteAsync(Wave(rate, bits, true).AsBuffer());
            data.Seek(0);
            using var source = new AudioGraphPlaybackSource(MediaSource.CreateFromStream(data, "audio/wav"));
            await player.ConnectPlaybackSourceAsync(source, new PlaybackOptions { AutoPlay = false, Speed = 1.5 });
            Check(player.SourceSampleRate == rate, $"Expected {rate}, detected {player.SourceSampleRate}.");
            Check(player.Volume == 0.25 && player.IsMuted, "Changing rates reset volume or mute.");
            Check(!player.IsBitPerfectActive && !player.IsExclusiveActive, "Preparation claimed the device.");
            if (supportedRate != 0)
                Check(player.SampleRate == supportedRate, $"Expected {supportedRate} Hz for {rate}/{bits}, got {player.SampleRate} Hz.");
            if (player.SampleRate == rate)
                Check(player.BitPerfectConfigured && player.GetPlaybackSourceSpeed(source) == 1,
                    $"Direct path was not configured at {rate} Hz / {bits} bit.");
            else
                Check(!player.BitPerfectConfigured, "Resampling must disqualify Bit-perfect.");
            player.DisconnectPlaybackSource(source);
        }
    }

    [Test]
    // Different graph rates on the same endpoint can conflict with each other
    // (AUDCLNT_E_ENGINE_FORMAT_LOCKED) before a single frame is processed.
    [NotInParallel]
    [Arguments(44100, 16)]
    [Arguments(44100, 24)]
    [Arguments(48000, 24)]
    [Arguments(96000, 24)]
    public async Task Direct_tap_roundtrips_stereo_pcm_without_software_gain(int rate, int bits)
    {
        var wave = Wave(rate, bits, silent: false);
        using var data = new InMemoryRandomAccessStream();
        await data.WriteAsync(wave.AsBuffer());
        data.Seek(0);
        using var media = MediaSource.CreateFromStream(data, "audio/wav");
        var source = await SourceFormat.ReadAsync(media, CancellationToken.None);
        Check(source.Rate == rate && source.RequiredBits == bits, $"Incorrect source format {source}");
        var created = await AudioGraph.CreateAsync(new AudioGraphSettings(AudioRenderCategory.Media)
        {
            EncodingProperties = DecodedVoice.Format((uint)rate)
        });
        Skip.When(created.Status != AudioGraphCreationStatus.Success && created.ExtendedError?.HResult == unchecked((int)0x80070057),
            $"Windows AudioGraph rejected {rate} Hz on the current endpoint.");
        Check(created.Status == AudioGraphCreationStatus.Success, $"Graph {rate} Hz: {created.Status}, {created.ExtendedError}");
        using var graph = created.Graph;
        using var output = new GraphOutput(graph, "", source, true, (_, _, _) => { });
        await output.InitializeAsync(true);
        Check(output.Direct, "Direct output not configured.");
        using var node = (await graph.CreateMediaSourceAudioInputNodeAsync(media)).Node;
        node.AddOutgoingConnection(output.Master);
        output.Master.OutgoingGain = 0;
        output.ConnectDirect(node);

        // Process one second offline. Limit the producer even if the test times out.
        using var ready = new ManualResetEventSlim();
        using var stop = new ManualResetEventSlim();
        int remaining = rate / graph.SamplesPerQuantum + 10;
        graph.QuantumStarted += (_, _) =>
        {
            if (Interlocked.Decrement(ref remaining) >= 0)
            {
                Thread.Sleep(2);
                return;
            }
            ready.Set();
            stop.Wait(TimeSpan.FromSeconds(4));
        };
        try
        {
            graph.Start();
            Check(ready.Wait(TimeSpan.FromSeconds(3)), "Offline graph stalled.");
            using var frame = output.ExclusiveTap.GetFrame();
            VerifySamples(frame, wave, rate, bits);
        }
        finally
        {
            stop.Set();
            graph.Stop();
        }
    }

    private static unsafe void VerifySamples(AudioFrame frame, byte[] wave, int rate, int bits)
    {
        using var buffer = frame.LockBuffer(AudioBufferAccessMode.Read);
        using var reference = buffer.CreateReference();
        Marshal.ThrowExceptionForHR(reference.GetBuffer(out var ptr, out var capacity));
        Check(capacity >= buffer.Length && buffer.Length >= rate * 8, $"Missing samples: {buffer.Length} bytes.");
        var actual = new byte[buffer.Length / sizeof(float) * bits / 8];
        var format = new WaveFormat((uint)rate, (ushort)bits, (ushort)bits);
        format.Encode(new ReadOnlySpan<float>(ptr, (int)buffer.Length / sizeof(float)), actual, exact: true);
        var expected = wave.AsSpan(44);
        var offset = actual.AsSpan().IndexOf(expected);
        Check(offset >= 0 && offset % (bits / 4) == 0, $"Sample mismatch at {rate} Hz / {bits} bit.");
        Check(!actual.AsSpan(0, offset).ContainsAnyExcept((byte)0) &&
              !actual.AsSpan(offset + expected.Length).ContainsAnyExcept((byte)0), "Unexpected non-silent padding.");
    }

    [Test]
    public async Task Toggle_modes_while_paused_preserves_source_and_position()
    {
        using var data = new InMemoryRandomAccessStream();
        await data.WriteAsync(Wave(44100, 16, true).AsBuffer());
        data.Seek(0);
        using var source = new AudioGraphPlaybackSource(MediaSource.CreateFromStream(data, "audio/wav"));
        using var player = new AudioGraphPlayer();
        await player.InitializePlayer(new AudioGraphAudioSetting());
        await player.ConnectPlaybackSourceAsync(source, new PlaybackOptions { AutoPlay = false });
        player.SeekPlaybackSource(TimeSpan.FromMilliseconds(300), source);
        var follow = new AudioGraphAudioSetting { ExclusiveMode = true, FollowSourceRate = true };
        var exact = new AudioGraphAudioSetting { ExclusiveMode = true, BitPerfect = true };
        foreach (var mode in new[] { follow, exact, follow, new AudioGraphAudioSetting() })
        {
            await player.ChangePlayerServiceImplementation(mode);
            Check(player.BitPerfectConfigured == (mode.BitPerfect && player.SampleRate == 44100),
                "Wrong processing path after mode change.");
            Check(player.PrimaryPlaybackSource == source && !player.IsExclusiveActive, "Paused track restarted.");
            Check(Math.Abs(player.GetPlaybackSourcePosition(source).TotalMilliseconds - 300) < 60,
                "Mode change lost the paused position.");
        }
        player.DisconnectPlaybackSource(source);
    }

    [Test]
    public async Task Incompatible_device_falls_back_without_claiming_bit_perfect()
    {
        var name = Environment.GetEnvironmentVariable("HYPLAYER_EXCLUSIVE_UNSUPPORTED_DEVICE");
        Skip.Unless(!string.IsNullOrEmpty(name), "Select an endpoint without exclusive PCM support.");
        var devices = await DeviceInformation.FindAllAsync(DeviceClass.AudioRender);
        string id = devices.SingleOrDefault(d => d.Name == name)?.Id ??
            throw new InvalidOperationException($"Test endpoint missing. Available: {string.Join(", ", devices.Select(d => d.Name))}");
        using var data = new InMemoryRandomAccessStream();
        await data.WriteAsync(Wave(44100, 16, true).AsBuffer());
        data.Seek(0);
        using var source = new AudioGraphPlaybackSource(MediaSource.CreateFromStream(data, "audio/wav"));
        using var player = new AudioGraphPlayer();
        await player.InitializePlayer(new AudioGraphAudioSetting { DefaultDeviceId = id, ExclusiveMode = true, BitPerfect = true });
        await player.ConnectPlaybackSourceAsync(source);
        for (int i = 0; i < 150 && !player.ExclusiveFailure.HasValue; i++) await Task.Delay(20);
        Check(player.ExclusiveFailure.HasValue && !player.IsBitPerfectActive && !player.BitPerfectConfigured,
            "Failed exclusive activation still claims Bit-perfect.");
        await Task.Delay(300);
        Check(player.GetPlaybackSourcePosition(source) > TimeSpan.Zero, "Shared playback did not resume.");
        player.DisconnectPlaybackSource(source);
    }

    [Test]
    [NotInParallel]
    public async Task Toggle_source_rate_during_exclusive_playback_releases_the_same_endpoint()
    {
        var name = Environment.GetEnvironmentVariable("HYPLAYER_EXCLUSIVE_DEVICE");
        Skip.Unless(!string.IsNullOrEmpty(name), "Select an unused WASAPI test endpoint.");
        var devices = await DeviceInformation.FindAllAsync(DeviceClass.AudioRender);
        var id = devices.Single(d => d.Name == name).Id;
        var fixedRate = new AudioGraphAudioSetting { DefaultDeviceId = id, ExclusiveMode = true };
        var follow = new AudioGraphAudioSetting { DefaultDeviceId = id, ExclusiveMode = true, FollowSourceRate = true };
        // Set to 96000 on a 96 kHz endpoint to exercise the downsampling path.
        uint expected = uint.Parse(Environment.GetEnvironmentVariable("HYPLAYER_EXPECTED_RATE_FOR_192K") ?? "192000");
        using var data = new InMemoryRandomAccessStream();
        await data.WriteAsync(Wave(192000, 24, silent: true, seconds: 8).AsBuffer());
        data.Seek(0);
        using var source = new AudioGraphPlaybackSource(MediaSource.CreateFromStream(data, "audio/wav"));
        using var player = new AudioGraphPlayer();
        await player.InitializePlayer(fixedRate);
        var defaultRate = player.SampleRate;
        await player.ConnectPlaybackSourceAsync(source);
        await CheckOutput(player, false);
        await Task.Delay(400);

        foreach (var mode in new[] { follow, fixedRate, follow })
        {
            var before = player.GetPlaybackSourcePosition(source);
            await player.ChangePlayerServiceImplementation(mode);
            await CheckOutput(player, false);
            Check(player.SampleRate == (mode.FollowSourceRate ? expected : defaultRate),
                $"Unexpected output rate {player.SampleRate} Hz.");
            Check(player.SourceSampleRate == 192000, $"Lost source rate: {player.SourceSampleRate} Hz.");
            Check(player.PrimaryPlaybackSource == source, "Mode switch replaced the track.");
            await Task.Delay(250);
            var advance = player.GetPlaybackSourcePosition(source) - before;
            Check(advance.TotalMilliseconds is > 50 and < 650, $"Position jumped or stalled: {advance}.");
        }
        if (expected != 192000)
        {
            await player.ChangePlayerServiceImplementation(new AudioGraphAudioSetting
                { DefaultDeviceId = id, ExclusiveMode = true, BitPerfect = true });
            await CheckOutput(player, false);
            Check(player.SourceSampleRate == 192000 && player.SampleRate == expected && !player.BitPerfectConfigured,
                "A resampled track must not claim Bit-perfect.");
        }
        player.DisconnectPlaybackSource(source);
    }

    [Test]
    [NotInParallel]
    public async Task Switch_rate_between_tracks_and_toggle_bit_perfect()
    {
        var name = Environment.GetEnvironmentVariable("HYPLAYER_EXCLUSIVE_DEVICE");
        Skip.Unless(!string.IsNullOrEmpty(name), "Select an unused WASAPI test endpoint.");
        var devices = await DeviceInformation.FindAllAsync(DeviceClass.AudioRender);
        string id = devices.Single(d => d.Name == name).Id;
        var follow = new AudioGraphAudioSetting { DefaultDeviceId = id, ExclusiveMode = true, FollowSourceRate = true };
        var exact = new AudioGraphAudioSetting { DefaultDeviceId = id, ExclusiveMode = true, BitPerfect = true };
        using var player = new AudioGraphPlayer();
        await player.InitializePlayer(follow);
        foreach (int rate in new[] { 44100, 96000, 48000 })
        {
            using var data = new InMemoryRandomAccessStream();
            await data.WriteAsync(Wave(rate, 16, silent: true).AsBuffer());
            data.Seek(0);
            using var source = new AudioGraphPlaybackSource(MediaSource.CreateFromStream(data, "audio/wav"));
            await player.ConnectPlaybackSourceAsync(source, new PlaybackOptions { AutoPlay = false, AudioGain = 0.3 });
            Check(player.SourceSampleRate == rate && player.SampleRate == rate, $"Wrong graph rate at {rate} Hz.");
            player.PlayPlaybackSource(source);
            player.PlayAll();
            await CheckOutput(player, false);
            player.PauseAll();
            await player.ChangePlayerServiceImplementation(exact);
            player.PlayAll();
            await CheckOutput(player, true);
            player.SetUserPlaybackSpeed(1.5, source, false);
            Check(player.GetPlaybackSourceSpeed(source) == 1, "Bit-perfect playback changed speed.");
            player.PauseAll();
            await player.ChangePlayerServiceImplementation(follow);
            Check(!player.BitPerfectRequested && player.SampleRate == rate, "Independent follow setting was lost.");
            player.DisconnectPlaybackSource(source);
        }
    }

    private static async Task CheckOutput(AudioGraphPlayer player, bool exact)
    {
        for (int i = 0; i < 250 && !player.IsExclusiveActive && !player.ExclusiveFailure.HasValue; i++)
            await Task.Delay(20);
        Check(player.IsExclusiveActive && player.IsBitPerfectActive == exact,
            $"Unexpected output at {player.SampleRate} Hz, expected bit-perfect={exact}, HRESULT {player.ExclusiveFailure:X8}.");
    }

    private static byte[] Wave(int rate, int bits, bool silent, int seconds = 1)
    {
        int stride = bits / 8;
        int bytes = rate * 2 * stride * seconds;
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write("RIFF"u8); writer.Write(36 + bytes); writer.Write("WAVEfmt "u8);
        writer.Write(16); writer.Write((short)1); writer.Write((short)2); writer.Write(rate);
        writer.Write(rate * 2 * stride); writer.Write((short)(stride * 2)); writer.Write((short)bits);
        writer.Write("data"u8); writer.Write(bytes);
        var samples = new byte[bytes];
        if (!silent) new Random(784).NextBytes(samples);
        writer.Write(samples);
        return stream.ToArray();
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
