using System.Net.Http;
using System.Threading.Tasks;
using HyPlayer.NeteaseApi;
using HyPlayer.NeteaseApi.ApiContracts.Song;
using HyPlayer.NeteaseApi.Bases;
using HyPlayer.NeteaseApi.Bases.EApiContractBases;

namespace HyPlayer.Platform.Playback.MediaSources;

// Keep the desktop client identity local to this request. The shared provider
// may be resolving ordinary playback and download URLs at the same time.
internal sealed class DesktopSongUrlApi : DesktopEApiContractBase<SongUrlRequest, SongUrlResponse,
    ErrorResultBase, SongUrlActualRequest>
{
    private readonly SongUrlApi _songUrl = new();

    public DesktopSongUrlApi()
    {
        Url = _songUrl.Url;
        ApiPath = _songUrl.ApiPath;
    }

    public override string IdentifyRoute => _songUrl.IdentifyRoute;
    public override HttpMethod Method => _songUrl.Method;
    public override string Url { get; protected set; }
    public override string ApiPath { get; protected set; }

    public override async Task MapRequest(ApiHandlerOption option)
    {
        _songUrl.Request = Request;
        await _songUrl.MapRequest(option).ConfigureAwait(false);
        ActualRequest = _songUrl.ActualRequest;
    }
}
