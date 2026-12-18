using HyPlayer.PlayCore.Abstraction.Models;

namespace HyPlayer.Features.Home;

public sealed class HomeContainerCardViewModel
{
    public required ContainerBase Container { get; init; }
    public string? ActualId { get; init; }
    public string? Name { get; init; }
    public string CoverUrl { get; init; } = string.Empty;
    public string CreatorName { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;

    public override string ToString()
    {
        return Name ?? string.Empty;
    }
}
