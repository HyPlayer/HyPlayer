using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;
using HyPlayer.NeteaseApi.Bases;

namespace HyPlayer.Features.Radio.Services;

public class PodcastJsonResponse : CodedResponseBase
{
    [JsonExtensionData] public Dictionary<string, JsonElement>? Payload { get; set; }
}
