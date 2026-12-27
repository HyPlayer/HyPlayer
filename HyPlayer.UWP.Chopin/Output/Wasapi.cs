using System;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Threading.Tasks;

namespace HyPlayer.UWP.Chopin.Output;

// Only the render thread owns these interfaces. Unique wrappers allow deterministic
// release (particularly important when handing the endpoint back to AudioGraph).
[GeneratedComInterface(Options = ComInterfaceOptions.ComObjectWrapper)]
[Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2")]
internal partial interface IAudioClient
{
    [PreserveSig] int Initialize(int mode, uint flags, long duration, long period, in WaveFormat format, nint session);
    void GetBufferSize(out uint frames);
    void GetStreamLatency(out long latency);
    void GetCurrentPadding(out uint frames);
    [PreserveSig] int IsFormatSupported(int mode, in WaveFormat format, nint closest);
    void GetMixFormat(out nint format);
    void GetDevicePeriod(out long normal, out long minimum);
    void Start();
    void Stop();
    void Reset();
    void SetEventHandle(nint handle);
    void GetService(in Guid id, out nint service);
}

[StructLayout(LayoutKind.Sequential)]
internal struct AudioClientProperties
{
    public uint Size;
    public int Offload;
    public int Category;
    public uint Options;
}

[GeneratedComInterface(Options = ComInterfaceOptions.ComObjectWrapper)]
[Guid("726778CD-F60A-4EDA-82DE-E47610CD78AA")]
internal partial interface IAudioClient2 : IAudioClient
{
    void IsOffloadCapable(int category, out int capable);
    void SetClientProperties(in AudioClientProperties properties);
}

[GeneratedComInterface(Options = ComInterfaceOptions.ComObjectWrapper)]
[Guid("F294ACFC-3146-4483-A7BF-ADDCA7C260E2")]
internal partial interface IAudioRenderClient
{
    void GetBuffer(uint frames, out nint buffer);
    void ReleaseBuffer(uint frames, uint flags);
}

[GeneratedComInterface(Options = ComInterfaceOptions.ComObjectWrapper)]
[Guid("CD63314F-3FBA-4A1B-812C-EF96358728E7")]
internal partial interface IAudioClock
{
    void GetFrequency(out ulong frequency);
    void GetPosition(out ulong position, nint timestamp);
}

[GeneratedComInterface(Options = ComInterfaceOptions.ComObjectWrapper)]
[Guid("72A22D78-CDE4-431D-B8CC-843A71199B6D")]
internal partial interface IActivationOperation
{
    void GetActivateResult(out int result, out nint instance);
}

[GeneratedComInterface(Options = ComInterfaceOptions.ManagedObjectWrapper)]
[Guid("41D949AB-9862-444A-80F6-C261334DA5EB")]
internal partial interface IActivationHandler
{
    void ActivateCompleted(nint operation);
}

[GeneratedComInterface(Options = ComInterfaceOptions.ManagedObjectWrapper)]
[Guid("94EA2B94-E9CC-49E0-C0FF-EE64CA8F5B90")]
internal partial interface IAgileObject { }

[GeneratedComClass]
internal sealed partial class ActivationHandler : IActivationHandler, IAgileObject
{
    internal readonly TaskCompletionSource Ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public void ActivateCompleted(nint operation) => Ready.TrySetResult();
}

internal static partial class Wasapi
{
    [LibraryImport("Mmdevapi.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int ActivateAudioInterfaceAsync(string device, in Guid iid, nint parameters,
        IActivationHandler handler, out nint operation);

    internal static IAudioClient Activate(string device)
    {
        var handler = new ActivationHandler();
        Marshal.ThrowExceptionForHR(ActivateAudioInterfaceAsync(device, typeof(IAudioClient).GUID, 0, handler, out var ptr));
        var operation = Take<IActivationOperation>(ptr);
        try
        {
            if (!handler.Ready.Task.Wait(TimeSpan.FromSeconds(3)))
                throw new TimeoutException("WASAPI activation timed out.");
            operation.GetActivateResult(out var result, out var instance);
            Marshal.ThrowExceptionForHR(result);
            var client = Take<IAudioClient2>(instance);
            try
            {
                const int audioCategoryMedia = 11;
                client.SetClientProperties(new AudioClientProperties
                {
                    Size = (uint)Marshal.SizeOf<AudioClientProperties>(),
                    Category = audioCategoryMedia
                });
                return client;
            }
            catch
            {
                Release(client);
                throw;
            }
        }
        finally
        {
            Release(operation);
        }
    }

    internal static T Service<T>(IAudioClient client) where T : class
    {
        client.GetService(typeof(T).GUID, out var ptr);
        return Take<T>(ptr);
    }

    private static unsafe T Take<T>(nint ptr) where T : class
    {
        try { return UniqueComInterfaceMarshaller<T>.ConvertToManaged((void*)ptr); }
        finally { Marshal.Release(ptr); }
    }

    internal static void Release(object instance) => (instance as ComObject)?.FinalRelease();
}
