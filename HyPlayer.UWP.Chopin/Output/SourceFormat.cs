using System;
using System.Threading;
using System.Threading.Tasks;
using Windows.Media.Core;
using Windows.Media.MediaProperties;
using Windows.Media.Playback;

namespace HyPlayer.UWP.Chopin.Output;

// The stream descriptor, not the endpoint or catalog quality label, determines
// the rate. Float32 can represent every integer sample up to 24 significant bits.
internal readonly record struct SourceFormat(uint Rate, uint Channels, uint Bits, string Subtype)
{
    internal static SourceFormat From(AudioEncodingProperties p) =>
        new(p.SampleRate, p.ChannelCount, p.BitsPerSample, p.Subtype);

    internal static async Task<SourceFormat> ReadAsync(MediaSource source, CancellationToken ct)
    {
        try
        {
            var item = new MediaPlaybackItem(source);
            if (!source.IsOpen) await source.OpenAsync().AsTask(ct);
            var tracks = item.AudioTracks;
            if (tracks.Count == 1) return From(tracks[0].GetEncodingProperties());
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            System.Diagnostics.Debug.WriteLine($"Audio stream metadata unavailable: {ex}");
        }
        return default;
    }

    internal uint RequiredBits
    {
        get
        {
            if (Rate == 0 || Channels != 2) return 0;
            if (string.Equals(Subtype, MediaEncodingSubtypes.Float, StringComparison.OrdinalIgnoreCase) && Bits == 32) return 24;
            if (string.Equals(Subtype, MediaEncodingSubtypes.Pcm, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(Subtype, "FLAC", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(Subtype, "ALAC", StringComparison.OrdinalIgnoreCase))
                return Bits switch { > 0 and <= 16 => 16, > 16 and <= 24 => 24, _ => 0 };
            return 0;
        }
    }
}
