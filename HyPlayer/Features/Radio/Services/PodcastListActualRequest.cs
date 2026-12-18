using System.Text.Json.Serialization;
using HyPlayer.NeteaseApi.Bases.EApiContractBases;

namespace HyPlayer.Features.Radio.Services;

public class PodcastListActualRequest : EApiActualRequestBase
{
    [JsonPropertyName("limit")] public int Limit { get; set; }
    [JsonPropertyName("offset")] public int Offset { get; set; }
}
