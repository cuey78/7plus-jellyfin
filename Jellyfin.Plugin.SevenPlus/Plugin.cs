using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.SevenPlus.Configuration;
using Jellyfin.Plugin.SevenPlus.LiveTv;
using Jellyfin.Plugin.SevenPlus.Seven;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Controller.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.SevenPlus;

/// <summary>
/// Seven Network (7plus) Live TV plugin: exposes the Seven channels (and the 24/7
/// FAST/Vault channels) as a Jellyfin Live TV service with an EPG guide, channel
/// logos and programme art. Serves an M3U playlist + XMLTV guide to Jellyfin's
/// built-in providers; stream redirects go to the signed YoSpace HLS manifests.
/// </summary>
public class Plugin : BasePlugin<PluginConfiguration>, IHasWebPages
{
    /// <summary>Unique id of the built-in M3U tuner type.</summary>
    public const string M3uTunerType = "m3u";

    /// <summary>Unique id of the built-in XMLTV listings provider type.</summary>
    public const string XmlTvProviderType = "xmltv";

    /// <summary>Friendly name we give our tuner/EPG entries, used to recognise them.</summary>
    public const string FriendlyName = "7Plus";

    public Plugin(MediaBrowser.Controller.IServerApplicationPaths appPaths, IXmlSerializer xmlSerializer)
        : base(appPaths, xmlSerializer)
    {
        Instance = this;
    }

    /// <inheritdoc />
    public override string Name => "Seven Network (7plus)";

    /// <inheritdoc />
    public override string Description =>
        "Adds the Seven Network channels (Seven, 7mate, 7Bravo, 7two, 7flix, Racing.com "
        + "+ 24/7 FAST channels) to Jellyfin Live TV with an electronic programme guide, "
        + "channel logos and artwork. Australian viewers only.";

    /// <summary>
    /// Gets the current plugin instance.
    /// </summary>
    public static Plugin? Instance { get; private set; }

    /// <inheritdoc />
    public override Guid Id => new Guid("57932b81-ca27-4477-9205-9a4967ec9558");

    /// <inheritdoc />
    public IEnumerable<PluginPageInfo> GetPages()
    {
        return new[]
        {
            new PluginPageInfo
            {
                Name = Name,
                EmbeddedResourcePath = GetType().Namespace + ".Configuration.configPage.html"
            }
        };
    }
}

/// <summary>
/// Registers the plugin's long-lived services into the DI container.
/// Jellyfin instantiates this via Activator.CreateInstance, so it must have a
/// parameterless constructor (the Plugin class itself does not).
/// </summary>
public sealed class SevenPlusServiceRegistrator : IPluginServiceRegistrator
{
    /// <inheritdoc />
    public void RegisterServices(IServiceCollection serviceCollection, MediaBrowser.Controller.IServerApplicationHost applicationHost)
    {
        serviceCollection.AddSingleton<ISevenApiClient, SevenApiClient>();
        serviceCollection.AddSingleton<ILiveTvSetupService, LiveTvSetupService>();
        serviceCollection.AddHostedService<EpgPollingService>();
    }
}

/// <summary>
/// Background service: samples the 7plus live-tv feed every few minutes. Each sample
/// refreshes the channel catalogue and merges the rolling 3-programme schedule windows
/// into the in-memory EPG history, which slowly assembles into a real guide
/// (the 7plus API has no full-schedule endpoint).
/// </summary>
public sealed class EpgPollingService : IHostedService
{
    private readonly ISevenApiClient _api;
    private readonly ILogger<EpgPollingService> _logger;
    private Timer? _timer;

    public EpgPollingService(ISevenApiClient api, ILogger<EpgPollingService> logger)
    {
        _api = api;
        _logger = logger;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        var interval = TimeSpan.FromMinutes(Math.Clamp(
            Plugin.Instance?.Configuration?.PollIntervalMinutes ?? 5, 1, 60));
        _timer = new Timer(_ => Poll(), null, TimeSpan.FromSeconds(10), interval);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _timer?.Change(Timeout.Infinite, 0);
        return Task.CompletedTask;
    }

    private void Poll()
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            var rows = _api.PollSampleAsync(cts.Token).GetAwaiter().GetResult();
            _logger.LogDebug("7plus EPG sample: {Rows} schedule rows merged ({Total} total)", rows, _api.EpgRowCount);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not sample the 7plus live feed");
        }
    }
}