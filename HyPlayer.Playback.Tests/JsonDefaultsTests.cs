using System.Text.Json;
using HyPlayer.Features.Playback.Services;
using HyPlayer.Platform.Serialization;
using TUnit.Core;

namespace HyPlayer.Playback.Tests;

public sealed class JsonDefaultsTests
{
    [Test]
    public void PlaybackState_ShouldPreserveQueueIdentityAndOptionalFields()
    {
        var identity = new PlaybackItemIdentity("ncm", "song", "123");
        var original = new PlaybackMemoryState(1, [identity], identity,
            0, 43210);
        var restored = JsonDefaults.Deserialize<PlaybackMemoryState>(JsonDefaults.Serialize(original));
        if (restored is null || restored.CurrentItem != identity || restored.Queue.Single() != identity ||
            restored.PositionMilliseconds != original.PositionMilliseconds)
            throw new Exception("Playback persistence lost queue, position or current track data.");
    }

    [Test]
    public void UnregisteredType_ShouldFailWithoutReflectionFallback()
    {
        try
        {
            JsonDefaults.TypeInfo<UnregisteredPayload>();
            throw new Exception("Unregistered payload unexpectedly resolved via reflection.");
        }
        catch (NotSupportedException)
        {
        }
    }

    private sealed record UnregisteredPayload(string Value);
}
