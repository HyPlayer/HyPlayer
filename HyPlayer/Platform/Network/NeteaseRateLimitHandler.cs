using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace HyPlayer.Platform.Network;

internal sealed class NeteaseRateLimitHandler(HttpMessageHandler inner, Action<string> notify, TimeProvider clock)
    : DelegatingHandler(inner)
{
    private readonly Dictionary<string, DateTimeOffset> _until = new();
    private readonly object _gate = new();
    private DateTimeOffset _lastNotice;
    private DateTimeOffset _announcedUntil;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var uri = request.RequestUri!;
        if (!(uri.Host.Equals("music.163.com", StringComparison.OrdinalIgnoreCase) ||
              uri.Host.EndsWith(".music.163.com", StringComparison.OrdinalIgnoreCase)) ||
            request.Options.TryGetValue(NetworkWatchHandler.ProbeKey, out var probe) && probe)
            return await base.SendAsync(request, ct).ConfigureAwait(false);

        var key = uri.GetLeftPart(UriPartial.Path);
        var now = clock.GetUtcNow();
        TimeSpan? remaining = null;
        string? reminder = null;
        lock (_gate)
        {
            if (_until.TryGetValue(key, out var end) && end > now)
            {
                remaining = end - now;
                reminder = Notice(now, end);
            }
            else _until.Remove(key);
        }
        if (remaining is { } delay)
        {
            if (reminder is not null) notify(reminder);
            var blocked = new HttpResponseMessage(HttpStatusCode.TooManyRequests) { RequestMessage = request };
            blocked.Headers.RetryAfter = new(TimeSpan.FromSeconds(Math.Ceiling(delay.TotalSeconds)));
            return blocked;
        }

        var response = await base.SendAsync(request, ct).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.TooManyRequests) return response;

        now = clock.GetUtcNow();
        var retry = response.Headers.RetryAfter;
        var wait = retry?.Delta ?? (retry?.Date - (response.Headers.Date ?? now));
        string? message = null;
        lock (_gate)
        {
            var expiry = wait > TimeSpan.Zero
                ? now + TimeSpan.FromTicks(Math.Min(wait.Value.Ticks, (DateTimeOffset.MaxValue - now).Ticks))
                : now;
            if (_until.TryGetValue(key, out var current) && current > expiry) expiry = current;
            if (expiry > now) _until[key] = expiry;
            foreach (var pair in _until)
                if (pair.Value <= now) _until.Remove(pair.Key);
            message = Notice(now, expiry);
        }
        if (message is not null) notify(message);
        return response;
    }

    private string? Notice(DateTimeOffset now, DateTimeOffset expiry)
    {
        if (now - _lastNotice < TimeSpan.FromSeconds(5) && expiry - _announcedUntil < TimeSpan.FromSeconds(2))
            return null;
        _lastNotice = now;
        _announcedUntil = expiry;
        return expiry > now ? $"请在 {FormatWait(expiry - now)} 后重试。" : "请稍后再试。";
    }

    private static string FormatWait(TimeSpan wait)
    {
        var s = (long)Math.Ceiling(wait.TotalSeconds);
        return s < 60 ? $"{s} 秒" : s % 60 == 0 ? $"{s / 60} 分钟" : $"{s / 60} 分 {s % 60} 秒";
    }
}
