using HyPlayer.Application.Loading;
using HyPlayer.Application.Notifications;
using HyPlayer.Domain.Settings;
using HyPlayer.NeteaseApi.Bases;
using HyPlayer.Platform.Playback.MediaSources;
using TUnit.Core;

namespace HyPlayer.Playback.Tests;

public sealed class ErrorDetailsTests
{
    [Test]
    public void Exception_tip_offers_copy_without_showing_inner_error()
    {
        var notification = new TestNotification();
        var exception = new InvalidOperationException("请求失败", new ErrorResultBase(403, "访问受限"));
        notification.ShowException("收藏失败", exception);
        if (notification.Message != "请求失败" || notification.Button != "复制错误详情" ||
            notification.Action is null)
            throw new InvalidOperationException("Expected a short message with a copy action.");
    }

    [Test]
    public void Copy_includes_inner_error_but_hides_links_and_credentials()
    {
        var exception = new InvalidOperationException("请求失败 https://example.org/private",
            new ErrorResultBase(403, "访问受限 Cookie: MUSIC_U=private"));
        var text = ErrorNotification.FormatDetails("收藏失败", exception.Message,
            LoadFailureClassifier.Classify(exception).Detail);
        if (text.Contains("private") || text.Contains("example.org") || !text.Contains("收藏失败") ||
            !text.Contains("403") || !text.Contains("访问受限"))
            throw new InvalidOperationException("Unexpected clipboard text.");
    }

    [Test]
    public void Provider_error_includes_code_and_wrapped_exception()
    {
        var error = new ExceptionedErrorBase(-500, "请求失败", new TimeoutException("请求超时"));
        var failure = LoadFailureClassifier.Classify(new InvalidOperationException("获取失败", error));
        if (failure.Kind != LoadFailureKind.Timeout || !failure.Detail.Contains("-500") ||
            !failure.Detail.Contains("请求失败") || !failure.Detail.Contains("请求超时"))
            throw new InvalidOperationException(failure.Detail);
    }

    [Test]
    [NotInParallel]
    [Arguments("""{"code":403,"message":"访问受限"}""", "403", "访问受限")]
    [Arguments("""{"code":200,"message":"资源不可用","data":[{"id":42,"code":-110}]}""", "-110", "资源不可用")]
    [Arguments("""{"code":200,"message":"没有数据","data":[]}""", "200", "没有数据")]
    [Arguments("""{"code":200,"message":"暂无版权","data":[{"id":42,"code":200,"url":null}]}""", "200", "暂无版权")]
    public async Task Song_url_error_preserves_request_and_response(string json, string code, string message)
    {
        var previous = NeteaseProvider.NeteaseProvider.Instance;
        var provider = new NeteaseProvider.NeteaseProvider();
        using var client = new HttpClient(new ResponseHandler(json));
        try
        {
            provider.Handler.HttpClient.Dispose();
            provider.Handler.HttpClient = client;
            var resolver = new NeteaseSongUrlResolver(provider, new PlaybackSettings(), new ApiSettings());
            try
            {
                await resolver.FetchAsync("42", "standard", false, CancellationToken.None);
            }
            catch (NeteaseSongUrlResolver.SongUrlException ex)
            {
                var detail = ErrorNotification.FormatDetails("歌曲播放失败", "未能获取音源",
                    LoadFailureClassifier.Classify(ex).Detail);
                if (!detail.Contains("ID=42") || !detail.Contains("请求音质=standard") ||
                    !detail.Contains($"code={code}") || !detail.Contains(message))
                    throw new InvalidOperationException(detail);
                return;
            }

            throw new InvalidOperationException("Expected a song URL error.");
        }
        finally
        {
            NeteaseProvider.NeteaseProvider.Instance = previous;
        }
    }

    private sealed class TestNotification : INotificationService
    {
        public string? Message { get; private set; }
        public string? Button { get; private set; }
        public Action? Action { get; private set; }

        public void ShowMessage(string title, string? message = null) => Message = message;
        public void ShowAction(string title, string? message, string actionText, Action action) =>
            (Message, Button, Action) = (message, actionText, action);
    }

    private sealed class ResponseHandler(string json) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage { Content = new StringContent(json) });
    }
}
