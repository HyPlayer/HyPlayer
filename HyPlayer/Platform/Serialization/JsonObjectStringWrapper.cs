namespace HyPlayer.Platform.Serialization;

public sealed class JsonObjectStringWrapper(string? value)
{
    public string? Value { get; set; } = value;
}
