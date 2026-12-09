using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using Jellyfin.Plugin.SevenPlus.Configuration;
using Jellyfin.Plugin.SevenPlus.LiveTv;
using Jellyfin.Plugin.SevenPlus.Seven;
using MediaBrowser.Common.Api;
using MediaBrowser.Controller;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.SevenPlus.Api;

/// <summary>
/// Serves the dynamic M3U playlist, XMLTV guide and stream redirects that make the
/// Seven Network available inside Jellyfin's Live TV subsystem.
/// </summary>
[ApiController]
[Route("SevenPlus")]
public class SevenPlusController : ControllerBase
{
    private const string PlaylistPath = "/SevenPlus/playlist.m3u";
    private const string EpgPath = "/SevenPlus/epg.xml";

    /// <summary>
    /// Main Seven multichannels (per the app's channel order); everything else in the
    /// 52-channel feed is a 24/7 FAST/Vault channel. Used by the "main channels only"
    /// filter and to pick the M3U group title.
    /// </summary>
    private static readonly HashSet<string> MainChannelSlugs = new(StringComparer.Ordinal)
    {
        "Seven", "7Two", "7Mate", "7Bravo", "7Flix", "7AFL", "CricketGold",
        "Racing", "RacingWA", "CAS21", "CAS24", "CAS26", "CAS32", "CAS33",
        "CAS39", "CAS41", "ART", "ETC", "WTN", "ausbiz"
    };

    private readonly ISevenApiClient _seven;
    private readonly ILiveTvSetupService _setup;
    private readonly IServerApplicationHost _appHost;

    /// <summary>
    /// Initializes a new instance of the <see cref="SevenPlusController"/> class.
    /// </summary>
    /// <param name="seven">The 7plus API client.</param>
    /// <param name="setup">The Live TV registration service.</param>
    /// <param name="appHost">Instance of the <see cref="IServerApplicationHost"/> interface.</param>
    public SevenPlusController(ISevenApiClient seven, ILiveTvSetupService setup, IServerApplicationHost appHost)
    {
        _seven = seven;
        _setup = setup;
        _appHost = appHost;
    }

    private static PluginConfiguration Config => Plugin.Instance?.Configuration ?? new PluginConfiguration();

    /// <summary>
    /// Gets the dynamic M3U playlist consumed by Jellyfin's built-in M3U tuner.
    /// </summary>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The playlist.</returns>
    [HttpGet("playlist.m3u")]
    [AllowAnonymous]
    [Produces("application/x-mpegURL")]
    public async Task<IActionResult> GetPlaylist(CancellationToken cancellationToken)
    {
        var channels = await GetVisibleChannelsAsync(cancellationToken).ConfigureAwait(false);
        var baseUrl = _appHost.GetSmartApiUrl(Request);

        var sb = new StringBuilder();
        sb.AppendLine("#EXTM3U");

        var number = 1;
        foreach (var channel in channels)
        {
            var isMain = MainChannelSlugs.Contains(channel.Slug);
            var name = SanitizeM3uName(channel.Name);

            sb.Append($"#EXTINF:-1 tvg-id=\"{channel.Slug}\" tvg-name=\"{name}\" tvg-chno=\"{number}\"");
            if (!string.IsNullOrEmpty(channel.LogoUrl))
            {
                sb.Append($" tvg-logo=\"{channel.LogoUrl}\"");
            }

            sb.Append($" group-title=\"{(isMain ? "Seven Network" : "7Plus FAST")}\",{name}");
            sb.AppendLine();
            sb.Append($"{baseUrl}{SevenStreamPath(channel.Slug)}");
            sb.AppendLine();
            number++;
        }

        return Content(sb.ToString(), "application/x-mpegURL", Encoding.UTF8);
    }

    /// <summary>
    /// Resolves the current playable HLS URL for a channel and redirects to it.
    /// The YoSpace manifests are URL-signed (~24 h validity) and need no cookies or
    /// special headers, so a plain redirect is enough for Jellyfin's ffmpeg.
    /// </summary>
    /// <param name="slug">The 7plus channel slug.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A redirect to the resolved manifest.</returns>
    [HttpGet("stream/{slug}/master.m3u8")]
    [AllowAnonymous]
    public async Task<IActionResult> GetStream(string slug, CancellationToken cancellationToken)
    {
        var resolved = await _seven.ResolveStreamUrlAsync(slug, Config, cancellationToken).ConfigureAwait(false);
        if (resolved is null)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, "Could not resolve a stream for this channel right now.");
        }

        return Redirect(resolved.Url);
    }

    /// <summary>
    /// Gets the XMLTV guide built from the accumulated 7plus schedule history.
    /// </summary>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The XMLTV document.</returns>
    [HttpGet("epg.xml")]
    [AllowAnonymous]
    [Produces("application/xml")]
    public async Task<IActionResult> GetEpg(CancellationToken cancellationToken)
    {
        var config = Config;
        var channels = await GetVisibleChannelsAsync(cancellationToken).ConfigureAwait(false);

        var now = DateTimeOffset.UtcNow;
        var windowStart = now.AddHours(-config.GuideLookbackHours);
        var windowEnd = now.AddHours(config.GuideLookaheadHours);

        var settings = new XmlWriterSettings
        {
            Encoding = new UTF8Encoding(false),
            Indent = false,
            Async = true
        };

        using var ms = new System.IO.MemoryStream();
        using (var writer = XmlWriter.Create(ms, settings))
        {
            writer.WriteStartDocument();
            writer.WriteStartElement("tv");
            writer.WriteAttributeString("generator-info-name", "Jellyfin.Plugin.SevenPlus");

            foreach (var channel in channels)
            {
                writer.WriteStartElement("channel");
                writer.WriteAttributeString("id", channel.Slug);
                writer.WriteElementString("display-name", channel.Name);
                if (!string.IsNullOrEmpty(channel.LogoUrl))
                {
                    writer.WriteStartElement("icon");
                    writer.WriteAttributeString("src", channel.LogoUrl);
                    writer.WriteEndElement();
                }

                writer.WriteEndElement();
            }

            foreach (var channel in channels)
            {
                foreach (var programme in _seven.GetEpgHistory(channel.Slug))
                {
                    if (programme.End <= windowStart || programme.Start >= windowEnd)
                    {
                        continue;
                    }

                    writer.WriteStartElement("programme");
                    writer.WriteAttributeString("start", FormatXmlTvDate(programme.Start));
                    writer.WriteAttributeString("stop", FormatXmlTvDate(programme.End));
                    writer.WriteAttributeString("channel", channel.Slug);

                    var title = string.IsNullOrEmpty(programme.SubTitle)
                        ? programme.Title
                        : $"{programme.Title}: {programme.SubTitle}";
                    writer.WriteElementString("title", title);

                    if (!string.IsNullOrEmpty(programme.Synopsis))
                    {
                        writer.WriteElementString("desc", programme.Synopsis);
                    }

                    if (!string.IsNullOrEmpty(programme.Genre))
                    {
                        writer.WriteElementString("category", programme.Genre);
                    }

                    if (!string.IsNullOrEmpty(programme.Classification))
                    {
                        writer.WriteStartElement("rating");
                        writer.WriteAttributeString("system", "ACB");
                        writer.WriteElementString("value", programme.Classification);
                        writer.WriteEndElement();
                    }

                    if (config.ProgrammeArtwork && !string.IsNullOrEmpty(programme.ImageUrl))
                    {
                        writer.WriteStartElement("icon");
                        writer.WriteAttributeString("src", programme.ImageUrl);
                        writer.WriteEndElement();

                        // Jellyfin's extended XMLTV: still -> guide cell thumb, backdrop -> detail backdrop.
                        WriteImageElement(writer, "still", programme.ImageUrl);
                        WriteImageElement(writer, "backdrop", programme.ImageUrl);
                    }

                    writer.WriteEndElement();
                }
            }

            writer.WriteEndElement();
            writer.WriteEndDocument();
        }

        return Content(Encoding.UTF8.GetString(ms.ToArray()), "application/xml", Encoding.UTF8);
    }

    /// <summary>
    /// Gets current 7plus API status (market, channel counts) for the config page.
    /// </summary>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>Status information.</returns>
    [HttpGet("channels")]
    [Authorize(Policy = Policies.LiveTvManagement)]
    public async Task<IActionResult> GetChannels(CancellationToken cancellationToken)
    {
        var channels = await GetVisibleChannelsAsync(cancellationToken).ConfigureAwait(false);
        var market = await _seven.GetMarketAsync(cancellationToken).ConfigureAwait(false);
        return Ok(new
        {
            market = market is null ? null : new
            {
                postcode = market.Postcode,
                suburb = market.Suburb,
                marketId = market.MarketId,
                state = market.UserMarket
            },
            channels = channels.Count,
            epgRows = _seven.EpgRowCount,
            entry = new
            {
                playlist = $"{_appHost.GetSmartApiUrl(Request)}{PlaylistPath}",
                epg = $"{_appHost.GetSmartApiUrl(Request)}{EpgPath}"
            }
        });
    }

    /// <summary>
    /// Registers (or updates) the 7plus M3U tuner and XmlTV EPG provider in Jellyfin's Live TV settings.
    /// </summary>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>Registration result.</returns>
    [HttpPost("setup")]
    [Authorize(Policy = Policies.LiveTvManagement)]
    public async Task<IActionResult> Setup(CancellationToken cancellationToken)
    {
        var baseUrl = _appHost.GetSmartApiUrl(Request);
        try
        {
            var result = await _setup.RegisterAsync(baseUrl, cancellationToken).ConfigureAwait(false);
            return Ok(result);
        }
        catch (Exception ex)
        {
            return StatusCode(StatusCodes.Status502BadGateway, new { error = ex.Message });
        }
    }

    /// <summary>
    /// Removes the 7plus tuner and EPG provider entries from Jellyfin's Live TV settings.
    /// </summary>
    /// <returns>Removal result.</returns>
    [HttpPost("unregister")]
    [Authorize(Policy = Policies.LiveTvManagement)]
    public IActionResult Unregister()
    {
        _setup.Unregister();
        return Ok(new { removed = true });
    }

    private async Task<IReadOnlyList<SevenChannel>> GetVisibleChannelsAsync(CancellationToken cancellationToken)
    {
        var channels = await _seven.GetChannelsAsync(cancellationToken).ConfigureAwait(false);
        if (!Config.MainChannelsOnly)
        {
            return channels;
        }

        return channels.Where(c => MainChannelSlugs.Contains(c.Slug)).ToList();
    }

    private static string SevenStreamPath(string slug)
        => $"/SevenPlus/stream/{Uri.EscapeDataString(slug)}/master.m3u8";

    private static string SanitizeM3uName(string name)
        => name.Replace("\"", "'").Replace(",", "\\,");

    private static void WriteImageElement(XmlWriter writer, string type, string url)
    {
        // Jellyfin.XmlTv reads the image path from element text; the url attribute is for DTD compatibility.
        writer.WriteStartElement("image");
        writer.WriteAttributeString("type", type);
        writer.WriteAttributeString("url", url);
        writer.WriteString(url);
        writer.WriteEndElement();
    }

    private static string FormatXmlTvDate(DateTimeOffset value)
        => value.ToUniversalTime().ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture) + " +0000";
}