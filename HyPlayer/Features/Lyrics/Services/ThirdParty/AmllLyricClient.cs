using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using HyPlayer.Domain.Settings;

namespace HyPlayer.Features.Lyrics.Services.ThirdParty;

internal sealed class AmllLyricClient(HttpClient httpClient, LyricSettings setting)
{
    private const string RepositoryUrl = "https://github.com/amll-dev/amll-ttml-db";
    private static readonly TimeSpan _mirrorTimeout = TimeSpan.FromSeconds(8);

    private static readonly string[] _fallbackMirrors =
    [
        LyricSettings.DefaultAmllTtmlMirrorUrl,
        "https://gcore.jsdelivr.net/gh/amll-dev/amll-ttml-db@main/ncm-lyrics/[NCM_ID].ttml",
        "https://amll-ttml-db.stevexmh.net/ncm/[NCM_ID]"
    ];

    public static string NcmLyricUri(string id) => $"{RepositoryUrl}/blob/main/ncm-lyrics/{id}.ttml";

    public async Task<Domain.Lyrics.HyLyricInfo?> FetchByNcmIdAsync(string id, CancellationToken ct)
    {
        var mirrors = new List<string> { setting.AmllTtmlMirrorUrl };
        foreach (var mirror in _fallbackMirrors)
            if (!mirrors.Contains(mirror))
                mirrors.Add(mirror);

        foreach (var mirror in mirrors)
        {
            if (string.IsNullOrWhiteSpace(mirror) || !mirror.Contains("[NCM_ID]")) continue;
            var url = mirror.Replace("[NCM_ID]", id);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(_mirrorTimeout);
            try
            {
                using var message = new HttpRequestMessage(HttpMethod.Get, url);
                message.Headers.TryAddWithoutValidation("User-Agent", "HyPlayer");
                using var response = await httpClient.SendAsync(message, timeout.Token);
                if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden) continue;
                if (!response.IsSuccessStatusCode) continue;
                var content = await response.Content.ReadAsStringAsync(timeout.Token);
                var document = XDocument.Parse(content, LoadOptions.PreserveWhitespace);
                if (document.Root?.Name.LocalName != "tt") continue;
                // Indentation becomes a line break in the converted LRC. Keep spaces between words.
                foreach (var text in document.DescendantNodes().OfType<XText>().ToArray())
                    if (text.Value.Contains('\n') && string.IsNullOrWhiteSpace(text.Value))
                        text.Remove();
                content = document.ToString(SaveOptions.DisableFormatting);
                var info = await LyricService.ConvertAmllAsync(content, NcmLyricUri(id));
                if (info is not null && LyricService.CountEffectiveLines(info) > 0) return info;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or System.Xml.XmlException or FormatException or InvalidOperationException)
            {
                Debug.WriteLine($"AMLL mirror request failed: {url} {ex.Message}");
            }
        }

        return null;
    }
}
