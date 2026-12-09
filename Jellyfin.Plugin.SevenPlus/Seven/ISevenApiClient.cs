using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.SevenPlus.Configuration;

namespace Jellyfin.Plugin.SevenPlus.Seven;

/// <summary>
/// 7plus live API surface used by the plugin: channel discovery, stream resolution
/// and the accumulated rolling-window EPG.
/// </summary>
public interface ISevenApiClient
{
    /// <summary>
    /// Gets the live channel catalogue (52 channels from the live-tv component page),
    /// refreshing it when stale.
    /// </summary>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The channels sorted by rank, or an empty list on failure.</returns>
    Task<IReadOnlyList<SevenChannel>> GetChannelsAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Gets the market (region) info the 7plus location service reports for the
    /// configured device id.
    /// </summary>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The market, or null on failure.</returns>
    Task<SevenMarket?> GetMarketAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Resolves a playable HLS stream URL for a channel via the videoservice playback API.
    /// </summary>
    /// <param name="slug">The channel slug.</param>
    /// <param name="config">The plugin configuration (device id, postcode, market).</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The resolved stream, or null when nothing playable was found.</returns>
    Task<ResolvedStream?> ResolveStreamUrlAsync(
        string slug,
        PluginConfiguration config,
        CancellationToken cancellationToken);

    /// <summary>
    /// Fetches the live-tv component page fresh, refreshes the channel catalogue and
    /// merges the rolling 3-programme schedule windows into the EPG history.
    /// </summary>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>Number of schedule rows seen in this sample.</returns>
    Task<int> PollSampleAsync(CancellationToken cancellationToken);

    /// <summary>Gets all accumulated EPG rows for one channel, oldest first.</summary>
    /// <param name="slug">The channel slug.</param>
    /// <returns>The programme history.</returns>
    IReadOnlyList<SevenProgramme> GetEpgHistory(string slug);

    /// <summary>Gets the total number of accumulated EPG rows across all channels.</summary>
    int EpgRowCount { get; }
}