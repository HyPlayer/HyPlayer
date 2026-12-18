using HyPlayer.NeteaseApi.Bases;

namespace HyPlayer.Features.Radio.Services;

public class PodcastListRequest : RequestBase
{
    public int Limit { get; set; } = 200;
    public int Offset { get; set; }
}
