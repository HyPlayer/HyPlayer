using System;
using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace HyPlayer.UWP.Chopin.Output;

// WAVEFORMATEXTENSIBLE, with WAVEFORMATEX as the first 18 bytes.
[StructLayout(LayoutKind.Sequential, Pack = 2)]
internal readonly struct WaveFormat
{
    private readonly ushort _tag;
    private readonly ushort _channels;
    private readonly uint _rate;
    private readonly uint _bytesPerSecond;
    private readonly ushort _blockAlign;
    internal readonly ushort ContainerBits;
    private readonly ushort _extra;
    internal readonly ushort ValidBits;
    private readonly uint _mask;
    private readonly Guid _subFormat;
    internal bool Floating => _subFormat == FloatId;
    private static readonly Guid FloatId = new("00000003-0000-0010-8000-00aa00389b71");
    private static readonly Guid PcmId = new("00000001-0000-0010-8000-00aa00389b71");

    internal WaveFormat(uint rate, ushort bits, ushort valid, bool floating = false, bool legacy = false)
    {
        _tag = legacy ? (ushort)(floating ? 3 : 1) : (ushort)0xfffe;
        _channels = 2;
        _rate = rate;
        ContainerBits = bits;
        _blockAlign = (ushort)(bits / 4);
        _bytesPerSecond = rate * _blockAlign;
        _extra = legacy ? (ushort)0 : (ushort)22;
        ValidBits = valid;
        _mask = 3;
        _subFormat = floating ? FloatId : PcmId;
    }

    internal void Encode(ReadOnlySpan<float> samples, Span<byte> output, bool exact = false)
    {
        if (Floating)
        {
            samples.CopyTo(MemoryMarshal.Cast<byte, float>(output));
            return;
        }

        int stride = ContainerBits / 8;
        long scale = 1L << (ValidBits - 1);
        for (int i = 0; i < samples.Length; i++)
        {
            double scaled = (double)samples[i] * scale;
            int value = (int)Math.Clamp(Math.Round(scaled), -scale, scale - 1);
            if (exact && value != scaled)
                throw new COMException("PCM conversion would alter the decoded samples.", unchecked((int)0x88890008));
            var dest = output.Slice(i * stride, stride);
            if (stride == 2)
                BinaryPrimitives.WriteInt16LittleEndian(dest, (short)value);
            else if (stride == 3)
            {
                dest[0] = (byte)value;
                dest[1] = (byte)(value >> 8);
                dest[2] = (byte)(value >> 16);
            }
            else
                BinaryPrimitives.WriteInt32LittleEndian(dest, value << (ContainerBits - ValidBits));
        }
    }
}

internal sealed class ExclusiveStream : IDisposable
{
    private const int Exclusive = 1;
    private const int QueueMilliseconds = 50;
    private const int NotAligned = unchecked((int)0x88890019);
    private const int UnsupportedFormat = unchecked((int)0x88890008);
    private IAudioClient _client;
    private IAudioRenderClient _render;
    private IAudioClock _clock;
    private readonly ulong _frequency;
    private readonly uint _rate;
    private readonly bool _exact;
    private bool _started;
    internal readonly int Frames;
    internal readonly WaveFormat Format;

    internal ExclusiveStream(string device, uint rate, uint requiredBits)
    {
        try
        {
            _rate = rate;
            _exact = requiredBits != 0;
            _client = Wasapi.Activate(device);
            Format = SelectFormat(_client, rate, requiredBits)
                ?? throw new COMException("No supported stereo format at the graph sample rate.", UnsupportedFormat);
            _client.GetDevicePeriod(out var normal, out var minimum);
            // In event-driven exclusive mode each notification permits exactly
            // one full packet. Late/coalesced USB notifications can then replay
            // stale audio. Use a queued exclusive stream and refill by padding.
            long period = Math.Max(normal, minimum);
            long duration = Math.Max(QueueMilliseconds * TimeSpan.TicksPerMillisecond, 3 * period);
            int result = _client.Initialize(Exclusive, 0, duration, period, Format, 0);
            if (result == NotAligned)
            {
                _client.GetBufferSize(out var aligned);
                duration = (aligned * TimeSpan.TicksPerSecond + rate / 2) / rate;
                Wasapi.Release(_client);
                _client = null;
                _client = Wasapi.Activate(device);
                result = _client.Initialize(Exclusive, 0, duration, period, Format, 0);
            }
            Marshal.ThrowExceptionForHR(result);
            _client.GetBufferSize(out var frames);
            Frames = checked((int)frames);
            _render = Wasapi.Service<IAudioRenderClient>(_client);
            _clock = Wasapi.Service<IAudioClock>(_client);
            _clock.GetFrequency(out _frequency);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    // Probe without opening a stream. Keep the source descriptor intact so a
    // lower graph rate is visible in settings and never qualifies as bit-perfect.
    internal static uint ChooseGraphRate(string device, uint sourceRate)
    {
        IAudioClient client = null;
        try
        {
            client = Wasapi.Activate(device);
            uint rate = sourceRate;
            while (true)
            {
                if (SelectFormat(client, rate, 0).HasValue) return rate;
                if (rate < 88200 || rate % 2 != 0) return 0;
                rate /= 2;
            }
        }
        catch (Exception error) when (error is COMException or TimeoutException)
        {
            // Activation may be temporarily unavailable during preparation.
            // The render thread retries on Play and owns shared-mode fallback.
            return sourceRate;
        }
        finally
        {
            Wasapi.Release(client);
        }
    }

    private static WaveFormat? SelectFormat(IAudioClient client, uint rate, uint requiredBits)
    {
        // Keep the graph rate. Some stereo drivers accept only the shorter WAVEFORMATEX.
        WaveFormat[] choices =
        [
            new(rate, 32, 32, true), new(rate, 32, 32, true, true),
            new(rate, 32, 32), new(rate, 32, 24), new(rate, 24, 24),
            new(rate, 24, 24, legacy: true), new(rate, 16, 16), new(rate, 16, 16, legacy: true)
        ];
        foreach (var format in choices)
        {
            if (format.ValidBits < requiredBits) continue;
            int hr = client.IsFormatSupported(Exclusive, format, 0);
            if (hr == 0) return format;
            if (hr != UnsupportedFormat && hr != unchecked((int)0x80070057))
                Marshal.ThrowExceptionForHR(hr);
        }
        return null;
    }

    internal long PlayedFrames
    {
        get
        {
            _clock.GetPosition(out var position, 0);
            return (long)(position * (double)_rate / _frequency);
        }
    }

    internal int WritableFrames
    {
        get
        {
            if (!_started) return Frames;
            _client.GetCurrentPadding(out var queued);
            if (queued > Frames) throw new InvalidOperationException("Invalid WASAPI buffer padding.");
            return Frames - (int)queued;
        }
    }

    internal unsafe void Write(ReadOnlySpan<float> samples)
    {
        int frames = samples.Length / 2;
        if (frames == 0 || frames > Frames || samples.Length % 2 != 0)
            throw new ArgumentOutOfRangeException(nameof(samples));
        _render.GetBuffer((uint)frames, out var ptr);
        const uint silent = 2;
        uint flags = silent;
        try
        {
            Format.Encode(samples, new Span<byte>((void*)ptr, frames * (Format.ContainerBits / 4)), _exact);
            flags = 0;
        }
        finally
        {
            _render.ReleaseBuffer((uint)frames, flags);
        }
        if (_started) return;
        _client.Start();
        _started = true;
    }

    public void Dispose()
    {
        if (_started)
            try { _client.Stop(); } catch (COMException) { }
        Wasapi.Release(_clock);
        Wasapi.Release(_render);
        Wasapi.Release(_client);
    }
}
