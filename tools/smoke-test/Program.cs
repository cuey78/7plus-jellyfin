using System.Reflection;
using System.Text.RegularExpressions;
using Jellyfin.Plugin.SevenPlus;
using Jellyfin.Plugin.SevenPlus.Api;
using Jellyfin.Plugin.SevenPlus.Configuration;
using Jellyfin.Plugin.SevenPlus.LiveTv;
using Jellyfin.Plugin.SevenPlus.Seven;
using MediaBrowser.Controller;
using MediaBrowser.Controller.LiveTv;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

var services = new ServiceCollection();
services.AddLogging(b => b.AddSimpleConsole().SetMinimumLevel(LogLevel.Warning));
services.AddHttpClient();
services.AddSingleton<ISevenApiClient, SevenApiClient>();
var sp = services.BuildServiceProvider();
var api = sp.GetRequiredService<ISevenApiClient>();
var config = new PluginConfiguration();

// --- stubs -------------------------------------------------------------------
var host = DispatchProxy.Create<IServerApplicationHost, StubHost>();
var setup = new StubSetup();
var controller = new SevenPlusController(api, setup, host);

// --- playlist ----------------------------------------------------------------
var playlistResult = await controller.GetPlaylist(default) as ContentResult;
var playlist = playlistResult?.Content ?? "";
Console.WriteLine("=== playlist.m3u ===");
Console.WriteLine(playlist.Split('\n').Take(9).Aggregate("", (a, b) => a + b + "\n"));
var tvgIds = Regex.Matches(playlist, "tvg-id=\"([^\"]+)\"").Select(m => m.Groups[1].Value).ToList();
var streamLines = playlist.Split('\n').Where(l => l.Contains("/SevenPlus/stream/")).ToList();
Console.WriteLine($"tvg-ids: {tvgIds.Count}, stream lines: {streamLines.Count}");
Console.WriteLine($"first stream line: {streamLines.FirstOrDefault()?.Trim()}");
Console.WriteLine($"hyphen slug present: {streamLines.Any(l => l.Contains("All-StarCinema"))}");

// --- epg ---------------------------------------------------------------------
await api.PollSampleAsync(default); // one sample so the guide has content
var epgResult = await controller.GetEpg(default) as ContentResult;
var epg = epgResult?.Content ?? "";
Console.WriteLine();
Console.WriteLine("=== epg.xml ===");
Console.WriteLine($"length: {epg.Length}");
Console.WriteLine("RAW HEAD: " + epg.Substring(0, Math.Min(700, epg.Length)));
var xml = System.Xml.Linq.XDocument.Parse(epg); // throws if invalid
var xmlChannels = xml.Root!.Elements("channel").Select(c => c.Attribute("id")?.Value ?? "").ToList();
var programmes = xml.Root.Elements("programme").ToList();
Console.WriteLine($"channels: {xmlChannels.Count}, programmes: {programmes.Count}");
Console.WriteLine($"channel ids match tvg-ids: {xmlChannels.OrderBy(x => x).SequenceEqual(tvgIds.OrderBy(x => x))}");
var sample = programmes.Take(3).ToList();
foreach (var p in sample)
{
    Console.WriteLine($"  {p.Attribute("start")?.Value} {p.Attribute("channel")?.Value}: {p.Element("title")?.Value}");
}
var withArt = programmes.Count(p => p.Element("image") is not null);
Console.WriteLine($"programmes with artwork: {withArt}");

// --- stream redirect -----------------------------------------------------------
Console.WriteLine();
Console.WriteLine("=== stream/{slug}/master.m3u8 ===");
var streamResult = await controller.GetStream("Seven", default) as RedirectResult;
Console.WriteLine($"Seven -> {streamResult?.Url[..Math.Min(100, streamResult!.Url.Length)]}...");
var ascResult = await controller.GetStream("All-StarCinema", default) as RedirectResult;
Console.WriteLine($"All-StarCinema -> {(ascResult is null ? "NULL" : ascResult.Url[..Math.Min(100, ascResult.Url.Length)] + "...")}");

// --- status --------------------------------------------------------------------
var statusResult = await controller.GetChannels(default) as OkObjectResult;
Console.WriteLine();
Console.WriteLine("=== channels status ===");
Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(statusResult?.Value, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));

Console.WriteLine();
Console.WriteLine("CONTROLLER HARNESS OK");

file class StubHost : DispatchProxy
{
    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        return targetMethod?.Name switch
        {
            nameof(IServerApplicationHost.GetSmartApiUrl) => "http://localhost:8096",
            _ => throw new NotImplementedException(targetMethod?.Name),
        };
    }
}

file sealed class StubSetup : ILiveTvSetupService
{
    public Task<SetupResult> RegisterAsync(string baseUrl, CancellationToken cancellationToken)
        => Task.FromResult(new SetupResult("tuner-1", "epg-1", baseUrl + "/SevenPlus/playlist.m3u", baseUrl + "/SevenPlus/epg.xml"));

    public void Unregister()
    {
    }
}