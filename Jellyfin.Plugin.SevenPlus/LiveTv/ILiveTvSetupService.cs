using System.Threading;
using System.Threading.Tasks;

namespace Jellyfin.Plugin.SevenPlus.LiveTv;

/// <summary>
/// Registers/removes the 7plus entries in Jellyfin's Live TV configuration.
/// </summary>
public interface ILiveTvSetupService
{
    /// <summary>
    /// Creates or updates the M3U tuner host and XmlTV listing provider pointing at this plugin.
    /// </summary>
    /// <param name="baseUrl">The server base URL reachable by the server itself.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The registration result.</returns>
    Task<SetupResult> RegisterAsync(string baseUrl, CancellationToken cancellationToken);

    /// <summary>Removes all 7plus tuner and EPG provider entries created by this plugin.</summary>
    void Unregister();
}