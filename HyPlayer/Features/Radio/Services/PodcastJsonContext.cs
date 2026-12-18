using System.Text.Json.Serialization;

namespace HyPlayer.Features.Radio.Services;

[JsonSerializable(typeof(PodcastListActualRequest))]
[JsonSerializable(typeof(PodcastJsonResponse))]
public partial class PodcastJsonContext : JsonSerializerContext
{
}
