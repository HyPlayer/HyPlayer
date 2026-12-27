using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using HyPlayer.UWP.Chopin.Utils;
using Windows.Media;
using Windows.Media.Audio;

namespace HyPlayer.UWP.Chopin.Output;

// One lifetime per Play/Resume. Never activate COM or wait for a device on
// the graph thread. A graph without a device sink otherwise decodes at CPU speed.
internal sealed class ExclusiveRenderer : IDisposable
{
    // The decode reserve is independent of the endpoint's queue.
    private const int ReserveMilliseconds = 70;
    private readonly AudioGraph _graph;
    private readonly AudioFrameOutputNode _tap;
    private readonly string _device;
    private readonly int _quantum;
    private readonly uint _rate;
    private readonly uint _requiredBits;
    internal volatile bool Muted;
    private readonly Thread _thread;
    private readonly ManualResetEvent _stop = new(false);
    private readonly object _sync = new();
    private readonly Action<ExclusiveRenderer, Exception> _changed;
    private float[] _ring;
    private int _head;
    private int _count;
    private long _written;
    private long _played;
    private long _starvedFrames;
    internal long StarvedFrames => Interlocked.Read(ref _starvedFrames);
    internal long DeviceFrames => Interlocked.Read(ref _played);
    private volatile bool _stopping;
    private int _grants;
    private int _inFlight;
    private WaveFormat _format;
    private volatile bool _active;
    internal WaveFormat? ActiveFormat => _active ? _format : null;

    internal ExclusiveRenderer(AudioGraph graph, AudioFrameOutputNode tap, string device, uint requiredBits,
        Action<ExclusiveRenderer, Exception> changed)
    {
        _graph = graph;
        _tap = tap;
        _device = device;
        _requiredBits = requiredBits;
        _changed = changed;
        _rate = graph.EncodingProperties.SampleRate;
        _quantum = graph.SamplesPerQuantum;
        _thread = new Thread(Render) { IsBackground = true, Name = "WASAPI exclusive", Priority = ThreadPriority.Highest };
        _thread.SetApartmentState(ApartmentState.MTA);
    }

    internal void Start() => _thread.Start();

    internal TimeSpan Latency
    {
        get
        {
            lock (_sync)
                return TimeSpan.FromSeconds((Math.Max(0, _written - _played) + _count / 2) / (double)_rate);
        }
    }

    internal async Task<bool> DrainAsync()
    {
        // MediaSourceCompleted can precede publication of the last quantum.
        long target;
        lock (_sync) target = _written + _count / 2 + Math.Max(_quantum, _inFlight - _grants * _quantum);
        while (!_stopping && Interlocked.Read(ref _played) < target)
            await Task.Delay(5).ConfigureAwait(false);
        return !_stopping;
    }

    private void OnQuantumStarted(AudioGraph graph, object args)
    {
        lock (_sync)
        {
            while (!_stopping && _grants == 0)
                Monitor.Wait(_sync);
            if (!_stopping) _grants--;
        }
        // Do not let an offline graph race through the remaining track between
        // waking the blocked quantum and Stop acquiring the graph lock.
        if (_stopping) Thread.Sleep(1);
    }

    private void Grant()
    {
        lock (_sync)
        {
            int quanta = (_ring.Length / 2 - _count / 2 - _inFlight) / _quantum;
            if (quanta <= 0) return;
            _inFlight += quanta * _quantum;
            _grants += quanta;
            Monitor.PulseAll(_sync);
        }
    }

    private unsafe void Pull()
    {
        using var frame = _tap.GetFrame();
        using var buffer = frame.LockBuffer(AudioBufferAccessMode.Read);
        if (buffer.Length == 0) return;
        using var reference = buffer.CreateReference();
        Marshal.ThrowExceptionForHR(reference.GetBuffer(out var ptr, out var capacity));
        if (buffer.Length > capacity || buffer.Length % 8 != 0)
            throw new InvalidOperationException("Invalid stereo audio frame.");
        var samples = new ReadOnlySpan<float>(ptr, (int)buffer.Length / sizeof(float));
        lock (_sync)
        {
            if (samples.Length > _ring.Length - _count)
                throw new InvalidOperationException("AudioGraph exceeded its render budget.");
            int tail = (_head + _count) % _ring.Length;
            int first = Math.Min(samples.Length, _ring.Length - tail);
            samples[..first].CopyTo(_ring.AsSpan(tail));
            samples[first..].CopyTo(_ring);
            _count += samples.Length;
            _inFlight -= samples.Length / 2;
        }
    }

    private void Read(Span<float> period)
    {
        lock (_sync)
        {
            int take = Math.Min(_count, period.Length);
            if (take < period.Length) Interlocked.Add(ref _starvedFrames, (period.Length - take) / 2);
            int first = Math.Min(take, _ring.Length - _head);
            _ring.AsSpan(_head, first).CopyTo(period);
            _ring.AsSpan(0, take - first).CopyTo(period[first..]);
            period[take..].Clear();
            _head = (_head + take) % _ring.Length;
            _count -= take;
            _written += period.Length / 2;
        }
    }

    private void Render()
    {
        Exception failure = null;
        bool attached = false;
        ExclusiveStream stream = null;
        try
        {
            stream = new ExclusiveStream(_device, _rate, _requiredBits);
            if (_stopping) return;
            var period = new float[stream.Frames * 2];
            int reserve = Math.Max(stream.Frames, checked((int)(_rate * ReserveMilliseconds / 1000)));
            // Leave room for a full final quantum even when the two block sizes differ.
            _ring = new float[2 * (reserve + _quantum)];
            using (_tap.GetFrame()) { }
            _graph.QuantumStarted += OnQuantumStarted;
            attached = true;
            Grant();
            _graph.Start();
            long deadline = Environment.TickCount64 + 2000;
            while (!_stopping && _count / 2 < reserve)
            {
                Pull();
                if (_count / 2 >= reserve) break;
                if (Environment.TickCount64 >= deadline) throw new TimeoutException("AudioGraph did not produce PCM.");
                Thread.Sleep(1);
            }

            long started = 0, baseline = 0;
            while (!_stopping)
            {
                // A late wake-up must catch up by the full amount the device
                // consumed, not just one quantum. Never submit stale samples.
                int writable = stream.WritableFrames;
                if (writable > 0)
                {
                    var packet = period.AsSpan(0, writable * 2);
                    if (_count < packet.Length) Pull();
                    Read(packet);
                    if (Muted) packet.Clear();
                    stream.Write(packet);
                    Grant();
                }
                Pull();
                if (!_active)
                {
                    started = Stopwatch.GetTimestamp();
                    baseline = _written;
                    _format = stream.Format;
                    _active = true;
                    _changed(this, null);
                }
                if (_stop.WaitOne(6)) break;
                Interlocked.Exchange(ref _played, stream.PlayedFrames);
                var elapsed = Stopwatch.GetElapsedTime(started);
                if (elapsed.TotalSeconds >= 1)
                {
                    CheckPacing(elapsed, _written - baseline, _rate);
                    started = Stopwatch.GetTimestamp();
                    baseline = _written;
                }
            }
        }
        catch (Exception error)
        {
            if (!_stopping) failure = error;
        }
        finally
        {
            _active = false;
            SignalStop();
            if (attached)
            {
                try
                {
                    _graph.Stop();
                    _graph.QuantumStarted -= OnQuantumStarted;
                }
                catch (Exception error) { failure ??= error; }
            }

            stream?.Dispose();
            if (failure != null) _changed(this, failure);
        }
    }

    internal static void CheckPacing(TimeSpan elapsed, long submitted, uint rate)
    {
        // Back off to shared audio rather than repeatedly replaying a short
        // device buffer when the driver stops consuming at the negotiated rate.
        if (Math.Abs(submitted / (double)rate - elapsed.TotalSeconds) > 0.15)
            throw new TimeoutException("WASAPI output clock diverged from real time.");
    }

    private void SignalStop()
    {
        lock (_sync)
        {
            _stopping = true;
            Monitor.PulseAll(_sync);
        }
        _stop.Set();
    }

    public void Dispose()
    {
        SignalStop();
        _thread.Join();
        _stop.Dispose();
    }
}
