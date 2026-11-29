using System.Net.Http.Headers;

namespace Tagr.Core.Providers;

/// <summary>All available metadata providers. Deezer is first and is the default.</summary>
public sealed class ProviderRegistry
{
    public const string DefaultProviderId = "deezer";

    public ProviderRegistry(HttpClient http)
    {
        All = [new DeezerProvider(http), new MusicBrainzProvider(http)];
    }

    public IReadOnlyList<IMetadataProvider> All { get; }

    public IMetadataProvider Get(string? id) =>
        All.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase)) ?? All[0];

    /// <summary>
    /// One shared client for the whole app. MusicBrainz requires a descriptive User-Agent.
    /// </summary>
    public static HttpClient CreateHttpClient()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        var version = typeof(ProviderRegistry).Assembly.GetName().Version?.ToString(3) ?? "0.1.0";
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Tagr", version));
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("(+https://github.com/edgeofsanity76/tagr)"));
        http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return http;
    }
}
