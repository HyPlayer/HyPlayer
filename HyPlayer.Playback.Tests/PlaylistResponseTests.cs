using System.Net.Http;
using System.Text;
using AwesomeAssertions;
using HyPlayer.NeteaseApi;
using HyPlayer.NeteaseApi.ApiContracts;
using TUnit.Core;

namespace HyPlayer.Playback.Tests;

public sealed class PlaylistResponseTests
{
    [Test]
    public async Task Playlist_response_preserves_unicode_and_numeric_ids()
    {
        const string json = """
            {"code":200,"playlist":[{"id":1234567890123,"name":"音乐 🎵","creator":{"nickname":"歌手"}}]}
            """;
        using var response = new HttpResponseMessage { Content = new ByteArrayContent(Encoding.UTF8.GetBytes(json)) };

        var result = await NeteaseApis.UserPlaylistApi.ProcessResponseAsync(response, new ApiHandlerOption());

        result.IsSuccess.Should().BeTrue();
        var playlist = result.Value!.Playlists!.Single();
        playlist.Id.Should().Be("1234567890123");
        playlist.Name.Should().Be("音乐 🎵");
        playlist.Creator!.Nickname.Should().Be("歌手");
    }

    [Test]
    public async Task Error_response_still_exposes_its_status_and_message()
    {
        using var response = new HttpResponseMessage { Content = new StringContent("""{"code":403,"message":"不可用"}""") };

        var result = await NeteaseApis.UserPlaylistApi.ProcessResponseAsync(response, new ApiHandlerOption());

        result.IsError.Should().BeTrue();
        result.Value!.Code.Should().Be(403);
        result.Value.Message.Should().Be("不可用");
    }
}
