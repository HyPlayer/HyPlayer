using AwesomeAssertions;
using HyPlayer.Features.Playback.Models;
using TUnit.Core;

namespace HyPlayer.Playback.Tests;

public sealed class AutoMixModelDeviceTests
{
    [Test]
    [Arguments(ModelCatalog.VocalId, true, false)]
    [Arguments(ModelCatalog.VocalId, false, false)]
    [Arguments(ModelCatalog.BeatThisId, true, true)]
    [Arguments(ModelCatalog.BeatThisId, false, false)]
    [Arguments(ModelCatalog.SKeyId, true, false)]
    [Arguments(ModelCatalog.SKeyId, false, false)]
    public void Selects_inference_device(string modelId, bool gpuEnabled, bool directML)
    {
        ModelManager.ShouldUseDirectML(modelId, gpuEnabled).Should().Be(directML);
    }
}
