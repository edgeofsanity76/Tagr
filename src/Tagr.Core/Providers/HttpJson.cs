using System.Net;
using System.Text.Json;

namespace Tagr.Core.Providers;

internal static class HttpJson
{
    /// <summary>GETs JSON, waiting on the throttle and retrying briefly on rate limits or server errors.</summary>
    public static async Task<JsonDocument?> GetAsync(
        HttpClient http,
        RequestThrottle throttle,
        string url,
        CancellationToken ct,
        Func<JsonDocument, bool>? isRateLimited = null)
    {
        for (var attempt = 0; attempt < 4; attempt++)
        {
            await throttle.WaitAsync(ct).ConfigureAwait(false);
            using var response = await http.GetAsync(url, ct).ConfigureAwait(false);

            if (response.StatusCode == HttpStatusCode.TooManyRequests || (int)response.StatusCode >= 500)
            {
                await Task.Delay(TimeSpan.FromSeconds(1 << attempt), ct).ConfigureAwait(false);
                continue;
            }

            if (!response.IsSuccessStatusCode)
                return null;

            await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);

            if (isRateLimited?.Invoke(doc) == true)
            {
                doc.Dispose();
                await Task.Delay(TimeSpan.FromSeconds(1 << attempt), ct).ConfigureAwait(false);
                continue;
            }

            return doc;
        }

        return null;
    }
}
