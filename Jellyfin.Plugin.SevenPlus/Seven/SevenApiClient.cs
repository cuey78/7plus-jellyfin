using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.SevenPlus.Configuration;
using MediaBrowser.Common.Net;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.SevenPlus.Seven;

/// <summary>
/// 7plus live API client: channel discovery (live-tv component page), stream resolution
/// (player template -> videoservice playback -> YoSpace master) and the EPG accumulated
/// from the rolling 3-programme schedule window.
/// Ported from the reverse-engineered reference in ../7plus (extract/FINDINGS.md).
/// </summary>
public sealed class SevenApiClient : ISevenApiClient
{
    private const string ComponentCdnBase = "https://component-cdn.swm.digital";
    private const string ComponentOriginBase = "https://component.swm.digital";
    private const string LocationBase = "https://location.swmdigital.com.au";
    private const string UserAgent = "7plus-jellyfin-plugin/1.0 (okhttp/4.12.0 compatible)";

    private const string LiveTvSlug = "live-tv";
    private const string ApiVersion = "4.11";
    private const string PlayerApiVersion = "4.11.0.0";
    private const string PlatformVersion = "8.0.1";

    private static readonly TimeSpan ChannelCacheTtl = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan PlayerCacheTtl = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan ResolveCacheTtl = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan MarketCacheTtl = TimeSpan.FromHours(6);

    /// <summary>How much EPG history to keep per channel (rows older than this are pruned).</summary>
    private static readonly TimeSpan EpgHistoryRetention = TimeSpan.FromDays(3);

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<SevenApiClient> _logger;
    private readonly ConcurrentDictionary<string, CacheEntry> _cache = new();

    private volatile IReadOnlyList<SevenChannel>? _channels;
    private long _channelsFetchedUtcTicks;
    private volatile SevenMarket? _market;

    /// <summary>Accumulated EPG: channel slug -> (scheduleId -> programme).</summary>
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<long, SevenProgramme>> _epg = new();

    /// <summary>
    /// Initializes a new instance of the <see cref="SevenApiClient"/> class.
    /// </summary>
    /// <param name="httpClientFactory">Instance of the <see cref="IHttpClientFactory"/> interface.</param>
    /// <param name="logger">Instance of the <see cref="ILogger{TCategoryName}"/> interface.</param>
    public SevenApiClient(IHttpClientFactory httpClientFactory, ILogger<SevenApiClient> logger)
    {
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    /// <inheritdoc />
    public int EpgRowCount => _epg.Values.Sum(c => c.Count);

    /// <inheritdoc />
    public async Task<IReadOnlyList<SevenChannel>> GetChannelsAsync(CancellationToken cancellationToken)
    {
        var snapshot = _channels;
        if (snapshot is null || DateTime.UtcNow - new DateTime(Interlocked.Read(ref _channelsFetchedUtcTicks), DateTimeKind.Utc) > ChannelCacheTtl)
        {
            try
            {
                await PollSampleAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException)
            {
                _logger.LogWarning(ex, "7plus catalogue refresh failed");
            }

            snapshot = _channels;
        }

        return snapshot ?? Array.Empty<SevenChannel>();
    }

    /// <inheritdoc />
    public async Task<SevenMarket?> GetMarketAsync(CancellationToken cancellationToken)
    {
        var config = Plugin.Instance?.Configuration ?? new PluginConfiguration();
        return await GetOrFetchAsync("market", MarketCacheTtl, async ct =>
        {
            using var doc = await GetJsonAsync(
                $"{LocationBase}/devices/{config.DeviceId}/location", ct).ConfigureAwait(false);

            var postcode = doc.RootElement.TryGetString("postcode");
            var suburb = doc.RootElement.TryGetString("suburb");
            var marketId = doc.RootElement.TryGetPropertyOrNull("market_id") is JsonElement mid
                && mid.TryGetInt32(out var parsedMarket)
                ? parsedMarket
                : config.MarketId;
            var userMarket = doc.RootElement.TryGetString("user_market");

            _market = new SevenMarket(postcode, suburb, marketId, userMarket);
            return _market;
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<int> PollSampleAsync(CancellationToken cancellationToken)
    {
        using var doc = await GetJsonAsync(LiveTvUrl(Plugin.Instance?.Configuration ?? new PluginConfiguration()), cancellationToken)
            .ConfigureAwait(false);

        var result = new List<SevenChannel>();
        var rows = 0;

        if (!doc.RootElement.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
        {
            return 0;
        }

        foreach (var item in items.EnumerateArray())
        {
            if (!item.TryGetProperty("mediaItems", out var mediaItems) || mediaItems.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (var channel in mediaItems.EnumerateArray())
            {
                var slug = channel.TryGetString("channelName");
                if (string.IsNullOrEmpty(slug))
                {
                    continue;
                }

                var rank = channel.TryGetPropertyOrNull("rank") is JsonElement rankEl && rankEl.TryGetInt32(out var r) ? r : 9999;
                result.Add(new SevenChannel(
                    slug,
                    channel.TryGetString("name") ?? slug,
                    rank,
                    channel.TryGetPropertyOrNull("channelLogo")?.TryGetString("url")
                        ?? channel.TryGetPropertyOrNull("altChannelLogo")?.TryGetString("url"),
                    channel.TryGetString("shelfImage")));

                rows += MergeScheduleRows(slug, channel);
            }
        }

        if (result.Count > 0)
        {
            var ordered = result
                .OrderBy(c => c.Rank)
                .ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
            _channels = ordered;
            Interlocked.Exchange(ref _channelsFetchedUtcTicks, DateTime.UtcNow.Ticks);
            _logger.LogDebug("7plus catalogue refreshed: {Count} channels", ordered.Count);
        }

        PruneEpgHistory();
        return rows;
    }

    private void PruneEpgHistory()
    {
        var cutoff = DateTimeOffset.UtcNow - EpgHistoryRetention;
        foreach (var (_, byId) in _epg)
        {
            foreach (var (id, programme) in byId)
            {
                if (programme.End < cutoff)
                {
                    byId.TryRemove(id, out _);
                }
            }
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<SevenProgramme> GetEpgHistory(string slug)
    {
        if (!_epg.TryGetValue(slug, out var byId))
        {
            return Array.Empty<SevenProgramme>();
        }

        return byId.Values
            .OrderBy(p => p.Start)
            .ThenBy(p => p.ScheduleId)
            .ToList();
    }

    /// <inheritdoc />
    public Task<ResolvedStream?> ResolveStreamUrlAsync(
        string slug,
        PluginConfiguration config,
        CancellationToken cancellationToken)
    {
        return GetOrFetchAsync("resolve:" + slug, ResolveCacheTtl,
            ct => ResolveUncachedAsync(slug, config, ct), cancellationToken);
    }

    private async Task<ResolvedStream?> ResolveUncachedAsync(
        string slug,
        PluginConfiguration config,
        CancellationToken cancellationToken)
    {
        // 1. Per-channel player page carries the videoservice playback template.
        var template = await GetOrFetchAsync("player:" + slug, PlayerCacheTtl, async ct =>
        {
            using var doc = await GetJsonAsync(
                $"{ComponentOriginBase}/player/live/{Uri.EscapeDataString(slug)}"
                + $"?platform-id=Android&market-id={config.MarketId}&api-version={PlayerApiVersion}&signedUp=False",
                ct).ConfigureAwait(false);

            return doc.RootElement
                .TryGetPropertyOrNull("videoPlayer")
                ?.TryGetString("videoUrl");
        }, cancellationToken).ConfigureAwait(false);

        if (string.IsNullOrEmpty(template))
        {
            _logger.LogWarning("No playback template for 7plus channel {Slug}", slug);
            return null;
        }

        // 2. Rewrite the template like the app does and call videoservice.
        var playbackUrl = RewriteTemplate(template, config);
        using var doc2 = await GetJsonAsync(playbackUrl, cancellationToken).ConfigureAwait(false);
        var root = doc2.RootElement;

        // 3. Pick a playable HLS URL: hls_url (legacy shape), then sources, then startover.
        var media = root.TryGetPropertyOrNull("media");
        if (media is null)
        {
            _logger.LogWarning("7plus playback response for {Slug} has no media", slug);
            return null;
        }

        var hlsUrl = media.Value.TryGetString("hls_url");
        if (!string.IsNullOrEmpty(hlsUrl))
        {
            return new ResolvedStream(hlsUrl, "hls_url");
        }

        if (media.Value.TryGetPropertyOrNull("sources") is JsonElement sources
            && PickHlsSource(sources, out var sourceUrl, out var sourceKind))
        {
            return new ResolvedStream(sourceUrl, sourceKind);
        }

        if (media.Value.TryGetPropertyOrNull("startover_sources") is JsonElement startover
            && PickHlsSource(startover, out var startoverUrl, out _))
        {
            return new ResolvedStream(startoverUrl, "startover");
        }

        _logger.LogWarning("No playable stream found for 7plus channel {Slug}", slug);
        return null;
    }

    private static bool PickHlsSource(JsonElement sources, out string url, out string kind)
    {
        url = string.Empty;
        kind = string.Empty;
        if (sources.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        string? fallback = null;
        foreach (var source in sources.EnumerateArray())
        {
            var src = source.TryGetString("src");
            if (string.IsNullOrEmpty(src))
            {
                continue;
            }

            var type = source.TryGetString("type") ?? string.Empty;
            var isHls = type.Contains("mpegurl", StringComparison.OrdinalIgnoreCase)
                || src.Contains(".m3u8", StringComparison.OrdinalIgnoreCase);

            if (isHls)
            {
                url = src;
                kind = "sources";
                return true;
            }

            fallback ??= src;
        }

        if (fallback is not null)
        {
            url = fallback;
            kind = "sources-fallback";
            return true;
        }

        return false;
    }

    /// <summary>
    /// Rewrites a videoservice playback template the way the 7plus app does
    /// (VideoApiManager.buildPlaybackRequestUrl): drop ppId, fill deviceId/pc/advertid,
    /// force deliveryId=ssaisdk, add ozid + sdkverification.
    /// </summary>
    private static string RewriteTemplate(string template, PluginConfiguration config)
    {
        var seenOzid = false;
        var seenSdkVerification = false;
        var parts = new List<string>();

        foreach (var part in template.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = part.IndexOf('=');
            var key = eq >= 0 ? part[..eq] : part;

            switch (key)
            {
                case "ppId":
                    continue;
                case "deviceId":
                    parts.Add("deviceId=" + config.DeviceId);
                    continue;
                case "ozid":
                    seenOzid = true;
                    parts.Add("ozid=" + config.DeviceId);
                    continue;
                case "pc":
                    parts.Add("pc=" + config.Postcode);
                    continue;
                case "advertid":
                    parts.Add("advertid=");
                    continue;
                case "deliveryId":
                    parts.Add("deliveryId=ssaisdk");
                    continue;
                case "sdkverification":
                    seenSdkVerification = true;
                    parts.Add("sdkverification=true");
                    continue;
            }

            parts.Add(part);
        }

        if (!seenOzid)
        {
            parts.Add("ozid=" + config.DeviceId);
        }

        if (!seenSdkVerification)
        {
            parts.Add("sdkverification=true");
        }

        return string.Join("&", parts);
    }

    private int MergeScheduleRows(string slug, JsonElement channel)
    {
        if (channel.TryGetPropertyOrNull("schedules") is not JsonElement schedules)
        {
            return 0;
        }

        if (schedules.TryGetPropertyOrNull("items") is not JsonElement items
            || items.ValueKind != JsonValueKind.Array)
        {
            return 0;
        }

        var byId = _epg.GetOrAdd(slug, _ => new ConcurrentDictionary<long, SevenProgramme>());
        var rows = 0;

        foreach (var item in items.EnumerateArray())
        {
            var programme = ParseProgramme(slug, item);
            if (programme is null)
            {
                continue;
            }

            byId.AddOrUpdate(programme.ScheduleId, programme, (_, _) => programme);
            rows++;
        }

        return rows;
    }

    private static SevenProgramme? ParseProgramme(string slug, JsonElement item)
    {
        var title = item.TryGetString("title");
        if (string.IsNullOrEmpty(title))
        {
            return null;
        }

        // scheduleId is normally an integer; fall back to a stable hash of the title.
        long scheduleId = title.GetHashCode();
        if (item.TryGetPropertyOrNull("scheduleId") is JsonElement idEl)
        {
            if (idEl.ValueKind == JsonValueKind.Number && idEl.TryGetInt64(out var sid))
            {
                scheduleId = sid;
            }
            else if (idEl.ValueKind == JsonValueKind.String && long.TryParse(idEl.GetString(), out var sidStr))
            {
                scheduleId = sidStr;
            }
        }

        if (!DateTimeOffset.TryParse(item.TryGetString("startTime"), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var start)
            || !DateTimeOffset.TryParse(item.TryGetString("endTime"), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var end)
            || end <= start)
        {
            return null;
        }

        return new SevenProgramme(
            slug,
            scheduleId,
            title,
            NullIfEmpty(item.TryGetString("subTitle")),
            NullIfEmpty(item.TryGetString("synopsis")),
            NullIfEmpty(item.TryGetString("genre")),
            NullIfEmpty(item.TryGetString("classification")),
            start,
            end,
            item.TryGetPropertyOrNull("mediaImage")?.TryGetString("url"));
    }

    private static string? NullIfEmpty(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value;

    private string LiveTvUrl(PluginConfiguration config)
        => $"{ComponentCdnBase}/content/{LiveTvSlug}"
           + $"?market-id={config.MarketId}&api-version={ApiVersion}"
           + $"&platform-id=android&platform-version={PlatformVersion}";

    private async Task<JsonDocument> GetJsonAsync(string url, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation("Accept", "application/json");
        request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);

        using var response = await SendAsync(request, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        return JsonDocument.Parse(json);
    }

    private async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            return await _httpClientFactory
                .CreateClient(NamedClient.Default)
                .SendAsync(request, timeout.Token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            request.Dispose();
            throw new HttpRequestException("Request timed out: " + request.RequestUri);
        }
    }

    private async Task<T?> GetOrFetchAsync<T>(
        string key,
        TimeSpan ttl,
        Func<CancellationToken, Task<T?>> fetch,
        CancellationToken cancellationToken)
        where T : class
    {
        if (_cache.TryGetValue(key, out var entry) && entry.ExpiresUtc > DateTime.UtcNow)
        {
            return (T)entry.Value;
        }

        try
        {
            var value = await fetch(cancellationToken).ConfigureAwait(false);
            if (value is not null)
            {
                _cache[key] = new CacheEntry(value, DateTime.UtcNow + ttl);
                return value;
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException)
        {
            _logger.LogWarning(ex, "7plus API call failed for cache key {Key}", key);
        }

        // Stale fallback: rather than failing hard, serve expired data if we have it.
        if (entry.Value is not null)
        {
            _logger.LogDebug("Serving stale 7plus cache entry {Key}", key);
            return (T)entry.Value;
        }

        return null;
    }

    private readonly record struct CacheEntry(object Value, DateTime ExpiresUtc);
}

internal static class JsonElementExtensions
{
    public static string? TryGetString(this JsonElement element, string property)
    {
        return element.TryGetPropertyOrNull(property) is JsonElement value
            && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
    }

    public static JsonElement? TryGetPropertyOrNull(this JsonElement element, string property)
    {
        if (element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value)
            && value.ValueKind != JsonValueKind.Null)
        {
            return value;
        }

        return null;
    }
}