using HyPlayer.Domain.Settings;
using HyPlayer.Features.Playback.Services;
using HyPlayer.Platform.Playback.MediaSources;
using HyPlayer.UI.Playback.PlayBar;
using TUnit.Core;

namespace HyPlayer.Playback.Tests;

public sealed class DolbyPlaybackTests
{
    [Test]
    [NotInParallel]
    [Arguments(false, "dolby", "mp4", false, "standard", 1)]
    [Arguments(true, "dolby", "mp4", false, "dolby", 1)]
    [Arguments(true, "vivid", "av3a", false, "standard", 2)]
    [Arguments(true, "lossless", "flac", false, "standard", 2)]
    [Arguments(true, "dolby", "mp3", false, "standard", 2)]
    [Arguments(true, "dolby", "mp4", true, "standard", 2)]
    public async Task Dolby_is_optional_and_does_not_change_normal_requests(
        bool enabled, string level, string type, bool trial, string expected, int requestCount)
    {
        var previous = NeteaseProvider.NeteaseProvider.Instance;
        var provider = new NeteaseProvider.NeteaseProvider();
        using var handler = new SongUrlHandler(level, type, trial);
        using var client = new HttpClient(handler);
        try
        {
            provider.Handler.HttpClient.Dispose();
            provider.Handler.HttpClient = client;
            provider.SetRuntimeCookie("os", "android");
            var resolver = new NeteaseSongUrlResolver(provider, new PlaybackSettings(), new ApiSettings());
            var result = await resolver.FetchAsync("42", "standard", enabled, CancellationToken.None);
            if (result.Item.Level != expected || handler.Requests != requestCount ||
                provider.Handler.Option.Cookies["os"] != "android")
                throw new InvalidOperationException($"Received {result.Item.Level} after {handler.Requests} requests.");
        }
        finally
        {
            NeteaseProvider.NeteaseProvider.Instance = previous;
        }
    }

    [Test]
    public void Quality_badge_uses_the_delivered_level()
    {
        var level = PlaybackQualityLevel.Resolve("dolby", "768000", false);
        if (PlayBarViewModel.GetQualityTagText(null, level, "standard") != "Dolby Atmos" ||
            PlayBarViewModel.GetQualityTagText(null, "lossless", "standard") != "无损")
            throw new InvalidOperationException("Expected the actual stream quality.");
    }

    private sealed class SongUrlHandler(string level, string type, bool trial) : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests++;
            var desktop = request.Headers.UserAgent.ToString().Contains("NeteaseMusicDesktop/");
            var sample = desktop && trial ? """{"start":0,"end":30}""" : "null";
            var json = $$"""
                {"code":200,"data":[{"id":42,"code":200,"url":"https://example.com/audio",
                "level":"{{(desktop ? level : "standard")}}","type":"{{(desktop ? type : "mp3")}}",
                "encodeType":"mp3","freeTrialInfo":{{sample}}}]}
                """;
            return Task.FromResult(new HttpResponseMessage { Content = new StringContent(json) });
        }
    }
}
