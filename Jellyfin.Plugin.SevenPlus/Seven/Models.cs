using System;

namespace Jellyfin.Plugin.SevenPlus.Seven;

/// <summary>A live channel from the 7plus live-tv component page.</summary>
/// <param name="Slug">Channel slug used in /player/live/{slug} (the tvg-id join key).</param>
/// <param name="Name">Display name (e.g. "Racing.com", "7two").</param>
/// <param name="Rank">Feed rank; lower sorts first (main channels 100-900, FAST 1000+).</param>
/// <param name="LogoUrl">Channel logo image URL (M3U tvg-logo / XMLTV channel icon).</param>
/// <param name="ArtworkUrl">Shelf artwork URL, used as logo fallback.</param>
public sealed record SevenChannel(
    string Slug,
    string Name,
    int Rank,
    string? LogoUrl,
    string? ArtworkUrl);

/// <summary>Market (region) info reported by the 7plus location service.</summary>
/// <param name="Postcode">Postcode associated with the configured device.</param>
/// <param name="Suburb">Suburb associated with the configured device.</param>
/// <param name="MarketId">Numeric market id (26 = VIC).</param>
/// <param name="UserMarket">Market state abbreviation.</param>
public sealed record SevenMarket(
    string? Postcode,
    string? Suburb,
    int MarketId,
    string? UserMarket);

/// <summary>One programme row from the rolling 3-item schedule window.</summary>
/// <param name="ChannelSlug">Channel the schedule belongs to.</param>
/// <param name="ScheduleId">Feed schedule id; dedup key together with the channel.</param>
/// <param name="Title">Programme title.</param>
/// <param name="SubTitle">Episode/subtitle, when present.</param>
/// <param name="Synopsis">Description text.</param>
/// <param name="Genre">Feed genre (e.g. "CRICKET").</param>
/// <param name="Classification">ACB classification (E, P, M, AC, MA15+, ...).</param>
/// <param name="Start">Programme start (UTC).</param>
/// <param name="End">Programme end (UTC).</param>
/// <param name="ImageUrl">Show card image URL, used as programme artwork.</param>
public sealed record SevenProgramme(
    string ChannelSlug,
    long ScheduleId,
    string Title,
    string? SubTitle,
    string? Synopsis,
    string? Genre,
    string? Classification,
    DateTimeOffset Start,
    DateTimeOffset End,
    string? ImageUrl);

/// <summary>A resolved, playable HLS stream URL for a live channel.</summary>
/// <param name="Url">The YoSpace master manifest URL (signed, ~24 h validity).</param>
/// <param name="Source">Where the URL came from (hls_url / sources / startover).</param>
public sealed record ResolvedStream(string Url, string Source);