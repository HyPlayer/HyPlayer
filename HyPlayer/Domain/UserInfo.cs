namespace HyPlayer.Domain;

public sealed class UserInfo
{
    public string ActualId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? AvatarUrl { get; set; }
    public string? Description { get; set; }
}
