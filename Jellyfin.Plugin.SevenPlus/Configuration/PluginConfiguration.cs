using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.SevenPlus.Configuration;

/// <summary>
/// Plugin configuration.
/// </summary>
public class PluginConfiguration : BasePluginConfiguration
{
    /// <summary>
    /// Gets or sets the 7plus device id sent to the playback/location APIs.
    /// Any stable string works; the bundled default comes from the reference client.
    /// </summary>
    public string DeviceId { get; set; } = "5ebd9b40a49ddec86b9143dec5bd1a9e";

    /// <summary>
    /// Gets or sets the postcode sent as the playback "pc" parameter.
    /// Affects regional content/market resolution; the stream itself is geo-restricted to Australia.
    /// </summary>
    public string Postcode { get; set; } = "3804";

    /// <summary>
    /// Gets or sets the market id used for component/guide queries (26 = VIC).
    /// Most endpoints accept any valid AU market id.
    /// </summary>
    public int MarketId { get; set; } = 26;

    /// <summary>
    /// Gets or sets a value indicating whether to show only the main Seven multichannels
    /// (Seven, 7mate, 7Bravo, 7two, 7flix, Racing.com + curated FAST), hiding the
    /// 24/7 Vault/FAST channels.
    /// </summary>
    public bool MainChannelsOnly { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether show card images from the schedule feed
    /// are used as programme artwork in the guide.
    /// </summary>
    public bool ProgrammeArtwork { get; set; } = true;

    /// <summary>
    /// Gets or sets how many hours into the past the generated guide reaches.
    /// </summary>
    public int GuideLookbackHours { get; set; } = 24;

    /// <summary>
    /// Gets or sets how many hours into the future the generated guide reaches.
    /// The 7plus feed only exposes a rolling ~3-hour window per channel; the plugin
    /// accumulates it over time, so a longer lookahead fills in as the poller runs.
    /// </summary>
    public int GuideLookaheadHours { get; set; } = 12;

    /// <summary>
    /// Gets or sets how often (minutes) the plugin samples the 7plus live-tv feed to
    /// refresh the channel list and accumulate EPG history.
    /// </summary>
    public int PollIntervalMinutes { get; set; } = 5;
}