using AwesomeAssertions;
using HyPlayer.Domain.Settings;
using HyPlayer.Features.Playback.Models;
using TUnit.Core;

namespace HyPlayer.Playback.Tests;

public sealed class VocalThreadSettingsTests
{
    [Test]
    [Arguments(0, "", 8, 3)]
    [Arguments(0, "", 2, 2)]
    [Arguments(0, "3|6:200", 8, 6)]
    [Arguments(4, "1|3:120", 8, 4)]
    [Arguments(0, "invalid", 8, 3)]
    [Arguments(0, "3|8:0", 4, 4)]
    [Arguments(0, "3|-1:120", 8, 3)]
    public void Reads_saved_value_or_previous_thread_count(int saved, string previous, int max, int expected)
    {
        AutoMixSettings.ResolveVocalThreads(saved, previous, max).Should().Be(expected);
    }

    [Test]
    [Arguments(1)]
    [Arguments(3)]
    [Arguments(6)]
    public void Only_the_vocal_session_uses_the_slider_value(int threads)
    {
        foreach (var descriptor in ModelCatalog.All)
        {
            using var options = ModelManager.CreateOptions(false, descriptor, 0, threads);
            options.IntraOpNumThreads.Should().Be(descriptor.Id == ModelCatalog.VocalId
                ? threads : Math.Clamp(Environment.ProcessorCount / 8, 1, 2));
        }
    }
}
