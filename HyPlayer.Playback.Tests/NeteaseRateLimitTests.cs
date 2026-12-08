using System.Net;
using System.Net.Http;
using HyPlayer.Domain.Settings;
using HyPlayer.Platform.Network;
using HyPlayer.Platform.Playback.MediaSources;
using TUnit.Core;

namespace HyPlayer.Playback.Tests;

public sealed class NeteaseRateLimitTests
{
    private const string Url = "https://interface.music.163.com/eapi/song/enhance/player/url/v1";

    private sealed class Clock : TimeProvider
    {
        internal DateTimeOffset Now = DateTimeOffset.UnixEpoch.AddDays(1);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Server(Func<int, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(respond(Interlocked.Increment(ref Calls)));
    }

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Retry_after_pauses_only_the_affected_endpoint_and_reports_remaining_time(bool absolute)
    {
        var clock = new Clock();
        var notices = new List<string>();
        var server = new Server(n =>
        {
            if (n != 1) return new(HttpStatusCode.OK);
            var reply = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            reply.Headers.Date = clock.Now.AddHours(-1);
            reply.Headers.RetryAfter = absolute
                ? new(reply.Headers.Date.Value.AddSeconds(75))
                : new(TimeSpan.FromSeconds(75));
            return reply;
        });
        using var http = new HttpClient(new NeteaseRateLimitHandler(server, notices.Add, clock));
        using var first = await http.GetAsync(Url);
        using var same = await http.GetAsync(Url + "?other=1");
        using var unrelated = await http.GetAsync("https://music.163.com/api/song/detail");
        Check(first.StatusCode == HttpStatusCode.TooManyRequests && same.StatusCode == first.StatusCode &&
              unrelated.IsSuccessStatusCode && server.Calls == 2, "The cooldown must not send another song URL request or block other routes.");
        Check(notices.SequenceEqual(new[] { "请在 1 分 15 秒 后重试。" }), "Duplicate or inaccurate initial notice.");
        clock.Now = clock.Now.AddSeconds(70);
        using var almost = await http.GetAsync(Url);
        Check(almost.Headers.RetryAfter?.Delta == TimeSpan.FromSeconds(5) && notices.Last() == "请在 5 秒 后重试。", "Incorrect remaining time.");
        clock.Now = clock.Now.AddSeconds(5);
        using var done = await http.GetAsync(Url);
        Check(done.IsSuccessStatusCode && server.Calls == 3, "Did not resume at expiry.");
    }

    [Test]
    [Arguments("")]
    [Arguments("invalid")]
    [Arguments("0")]
    [Arguments("Thu, 01 Jan 1970 00:00:00 GMT")]
    public async Task Missing_or_unusable_time_only_says_try_later(string value)
    {
        var notes = new List<string>();
        var server = new Server(_ =>
        {
            var reply = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            if (value.Length > 0) reply.Headers.TryAddWithoutValidation("Retry-After", value);
            return reply;
        });
        using var http = new HttpClient(new NeteaseRateLimitHandler(server, notes.Add, new Clock()));
        using var one = await http.GetAsync(Url);
        using var two = await http.GetAsync(Url);
        Check(server.Calls == 2 && notes.SequenceEqual(new[] { "请稍后再试。" }), "Do not invent a server cooldown or flood the UI.");
    }

    [Test]
    public async Task Sharing_keeps_playback_alive_when_prefetch_cancels_and_isolates_keys()
    {
        var requests = new SharedRequest<int>();
        using var prefetch = new CancellationTokenSource();
        var ready = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken network = default;
        var calls = 0;
        Task<int> Fetch(CancellationToken ct) { calls++; network = ct; return ready.Task.WaitAsync(ct); }
        var a = requests.RunAsync("account:track:q", Fetch, prefetch.Token);
        var b = requests.RunAsync("account:track:q", Fetch, default);
        var other = await requests.RunAsync("account:track:q2", _ => Task.FromResult(42), default);
        prefetch.Cancel();
        try { await a; throw new InvalidOperationException("Expected cancellation."); } catch (OperationCanceledException) { }
        Check(!network.IsCancellationRequested && calls == 1 && other == 42, "Wrong request sharing or cancellation.");
        ready.SetResult(7);
        Check(await b == 7, "Playback lost its shared result.");
    }

    [Test]
    public async Task Last_cancelled_waiter_stops_work_and_next_request_can_restart()
    {
        using var caller = new CancellationTokenSource();
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var requests = new SharedRequest<int>();
        var waiting = requests.RunAsync("k", async ct =>
        {
            try { await Task.Delay(Timeout.InfiniteTimeSpan, ct); }
            finally { stopped.TrySetResult(); }
            return 1;
        }, caller.Token);
        caller.Cancel();
        try { await waiting; throw new InvalidOperationException("Expected cancellation."); } catch (OperationCanceledException) { }
        await stopped.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Check(await requests.RunAsync("k", _ => Task.FromResult(2), default) == 2, "Cancelled flight remained cached.");
    }

    [Test]
    public async Task Local_analysis_metadata_miss_does_not_contact_the_provider()
    {
        var server = new Server(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError));
        using var http = new HttpClient(server);
        var provider = new HyPlayer.NeteaseProvider.NeteaseProvider();
        provider.Handler.HttpClient = http;
        var resolver = new NeteaseSongUrlResolver(provider, new PlaybackSettings(), new ApiSettings());
        var result = await resolver.ReadCachedOnlyAsync(Guid.NewGuid().ToString("N"), "standard", default);
        Check(result is null && server.Calls == 0, "Local cache miss must not call the API.");
    }

    [Test]
    [Arguments(403)]
    [Arguments(429)]
    public async Task Neither_retry_policy_replays_a_rejection(int status)
    {
        foreach (var policy in new[] { RetryPolicies.UrlFetchPolicy, RetryPolicies.RelaxedUrlFetchPolicy })
        {
            var calls = 0;
            var outcome = await policy.ExecuteAndCaptureAsync(() =>
            {
                calls++;
                return Task.FromException(new HttpRequestException("rejected", null, (HttpStatusCode)status));
            });
            Check(calls == 1 && outcome.FinalException is HttpRequestException, "A rejected request was replayed.");
        }
    }
}
