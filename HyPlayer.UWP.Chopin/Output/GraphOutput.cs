using System;
using System.Threading;
using System.Threading.Tasks;
using HyPlayer.UWP.Chopin.Dsp;
using Windows.Media.Audio;

namespace HyPlayer.UWP.Chopin.Output;

internal sealed class GraphOutput : IDisposable
{
    private readonly AudioGraph _graph;
    private readonly object _sync = new();
    private readonly Action<GraphOutput, ExclusiveRenderer, Exception> _changed;
    private AudioSubmixNode _master;
    private AudioDeviceOutputNode _shared;
    private AudioFrameOutputNode _tap;
    private MediaSourceAudioInputNode _direct;
    private bool _muted;
    private bool _playing;
    private bool _switching;
    private bool _suspended;
    private bool _disposed;
    internal IAudioNode Master => (IAudioNode)_master ?? _shared;
    internal AudioFrameOutputNode ExclusiveTap => _tap;
    internal string DeviceId { get; }
    internal bool ExclusiveRequested => _tap != null || Failure.HasValue;
    internal SourceFormat Source { get; }
    internal bool UsedDefaultFormatFallback { get; init; }
    internal bool BitPerfectRequested { get; }
    private readonly bool _canRouteDirect;
    internal bool Direct => _canRouteDirect && _tap != null;
    internal int? Failure { get; private set; }
    internal ExclusiveRenderer Renderer { get; private set; }

    internal GraphOutput(AudioGraph graph, string deviceId, SourceFormat source, bool bitPerfect,
        Action<GraphOutput, ExclusiveRenderer, Exception> changed)
    {
        _graph = graph;
        DeviceId = deviceId;
        Source = source;
        BitPerfectRequested = bitPerfect;
        _canRouteDirect = bitPerfect && source.RequiredBits != 0 &&
            graph.EncodingProperties.SampleRate == source.Rate && graph.EncodingProperties.ChannelCount == 2;
        _changed = changed;
    }

    internal Task InitializeAsync(bool exclusive)
    {
        if (!exclusive) return UseSharedAsync();
        try
        {
            // A submix keeps the master gain upstream of GetFrame. It also lets a
            // failed exclusive stream switch to a device node without reopening media.
            _master = _graph.CreateSubmixNode();
            _tap = _graph.CreateFrameOutputNode(DecodedVoice.Format(_graph.EncodingProperties.SampleRate));
            if (!Direct) _master.AddOutgoingConnection(_tap);
            return Task.CompletedTask;
        }
        catch (Exception error)
        {
            _tap?.Dispose();
            _tap = null;
            return UseSharedAsync(error);
        }
    }

    // Keep the ordinary gain/FFT branch connected for analysis and fallback.
    // Only the unprocessed source is connected to the exclusive device tap.
    internal void ConnectDirect(MediaSourceAudioInputNode node)
    {
        if (!Direct) return;
        node.AddOutgoingConnection(_tap);
        _direct = node;
    }

    internal void DisconnectDirect(MediaSourceAudioInputNode node)
    {
        if (_direct != node) return;
        _direct = null;
        node.RemoveOutgoingConnection(_tap);
    }

    internal void SetMuted(bool muted)
    {
        _muted = muted;
        if (Renderer is { } renderer) renderer.Muted = muted;
    }

    internal async Task UseSharedAsync(Exception failure = null)
    {
        lock (_sync)
        {
            if (_disposed) return;
            if (_shared != null)
            {
                Failure = null;
                return;
            }
            _switching = true;
            StopCore();
        }

        try
        {
            var result = await _graph.CreateDeviceOutputNodeAsync();
            if (result.Status != AudioDeviceNodeCreationStatus.Success)
                throw result.ExtendedError ?? new InvalidOperationException(result.Status.ToString());
            _shared = result.DeviceOutputNode;
            _master?.AddOutgoingConnection(_shared);
            if (_tap != null)
            {
                if (_direct != null) _direct.RemoveOutgoingConnection(_tap);
                else if (!Direct) _master.RemoveOutgoingConnection(_tap);
                _direct = null;
                _tap.Dispose();
                _tap = null;
            }
            Failure = failure?.HResult;
        }
        finally
        {
            lock (_sync)
            {
                _switching = false;
                if (_playing && !_disposed && (_shared != null || failure == null)) StartCore();
            }
        }
    }

    internal void Start()
    {
        lock (_sync)
        {
            if (_playing || _disposed) return;
            _playing = true;
            if (!_switching) StartCore();
        }
    }

    private void StartCore()
    {
        if (_shared != null)
        {
            _graph.Start();
            return;
        }
        if (_suspended) return;
        Renderer = new ExclusiveRenderer(_graph, _tap, DeviceId, Direct ? Source.RequiredBits : 0, OnRendererChanged)
        {
            Muted = _muted
        };
        Renderer.Start();
    }

    private void OnRendererChanged(ExclusiveRenderer renderer, Exception failure) =>
        ThreadPool.QueueUserWorkItem(_ => _changed(this, renderer, failure));

    internal void SetSuspended(bool suspended)
    {
        lock (_sync)
        {
            if (_disposed || _suspended == suspended) return;
            _suspended = suspended;
            if (_switching || !_playing || _shared != null) return;
            if (suspended) StopCore();
            else StartCore();
        }
    }

    // Seek can wait for the graph processing lock while QuantumStarted is throttled.
    // Stop first to release that lock and discard all device-side pre-seek samples.
    internal void Seek(Action seek)
    {
        lock (_sync)
        {
            var restart = Renderer != null;
            if (restart) StopCore();
            try { seek(); }
            finally { if (restart) StartCore(); }
        }
    }

    internal void Stop()
    {
        lock (_sync)
        {
            _playing = false;
            if (!_switching && !_disposed) StopCore();
        }
    }

    private void StopCore()
    {
        Renderer?.Dispose();
        Renderer = null;
        if (_shared != null) _graph.Stop();
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            Renderer?.Dispose();
            Renderer = null;
            // The owner closes the graph and all its nodes.
        }
    }
}
