# Jellyfin Plugin — Seven Network (7plus)

Adds the Seven Network channels (Seven, 7mate, 7Bravo, 7two, 7flix,
Racing.com + the 24/7 FAST/Vault channels such as NCIS, Judge Judy,
Border Security, Kitchen Nightmares, ...) to Jellyfin's Live TV UI:
channel list with logos, an electronic programme guide, programme
artwork, live playback, and DVR/timers.

Channels, stream URLs, EPG and artwork are all pulled **live from the
7plus service** — nothing is hardcoded.

Target: **Jellyfin 12.x** (built against `Jellyfin.Controller 12.0.0`,
`net10.0`). Playback requires an **Australian** egress IP (the 7plus
live CDN is geo-restricted; the guide/channels API works from anywhere).

## How it works

The plugin exposes three plain HTTP endpoints on the Jellyfin host and
lets Jellyfin's own built-in Live TV machinery consume them:

| Endpoint | Purpose |
| --- | --- |
| `GET /SevenPlus/playlist.m3u` | M3U playlist of all channels (with `tvg-id`, `tvg-logo`) |
| `GET /SevenPlus/epg.xml` | XMLTV guide (titles, episode subtitles, ACB ratings, show cards) |
| `GET /SevenPlus/stream/{slug}/master.m3u8` | Live HLS stream for a channel |

Clicking **Register 7plus tuner & guide** on the plugin's config page
creates the matching entries through Jellyfin's own `ITunerHostManager` /
`IListingsManager` — an M3U tuner named "7Plus" and an XmlTV listings
provider — exactly as if you had added them by hand. The join key
between tuner and EPG is the 7plus channel slug (`tvg-id`).

Stream resolution follows the reverse-engineered 7plus Android client:
the `live-tv` component page carries the channel list (52 channels with
logos and rolling schedules); each channel's `player/live/{slug}` page
carries a videoservice playback **template** which the plugin rewrites
exactly like the app does (drop `ppId`, fill `deviceId`/`pc`/`advertid`,
force `deliveryId=ssaisdk`, add `ozid`+`sdkverification`). The playback
response's HLS URL (YoSpace `csm-e-*.yospace.com` master, or amagi.tv
for AMG-plated channels) is URL-signed with ~24 h validity and needs no
cookies or special headers, so the stream endpoint is a plain redirect —
Jellyfin's ffmpeg follows it straight through, including YoSpace's
302 host rotation.

### EPG: the rolling-window trick

The 7plus API has **no full-schedule endpoint** — every channel exposes
exactly 3 schedule items (now / next / then, `validFor: 60 s`). A hosted
service samples the `live-tv` feed every few minutes and merges the
windows into an in-memory history keyed by `(channel, scheduleId)`, so
overlapping samples merge and the guide slowly assembles into hours and
days of real programme data. One sample already covers ~3 hours ahead on
all channels; let the plugin run for a while for a fuller guide.

## Install

### From a plugin repository (recommended)

Add this repository URL in Jellyfin under **Dashboard → Plugins →
Repositories** — "Seven Network (7plus)" shows up in the plugin catalog,
and updates flow through Jellyfin's normal plugin-update mechanism:

```
https://raw.githubusercontent.com/cuey78/7plus-jellyfin/main/dist/repo.json
```

To host your own fork, serve `dist/repo.json` + the zips next to it from
any HTTPS location and rebuild the feed after bumping the version in the
`.csproj`:

```sh
./packaging/build-release.sh https://raw.githubusercontent.com/cuey78/7plus-jellyfin/main/dist
```

This writes `dist/seven-network_<version>.zip` and regenerates
`dist/repo.json` (v12 format: camelCase `versions[]` entries with MD5
checksums, `targetAbi` matching the `Jellyfin.Controller` package version).

### Manual

Copy `Jellyfin.Plugin.SevenPlus.dll` into Jellyfin's `plugins/`
subfolder (create one, e.g. `plugins/seven-network/`) and restart the
server.

### Then, either way

1. In the web UI: **Dashboard → Plugins** — the plugin should be active.
2. Open its **Settings** page. It shows whether the 7plus API is
   reachable, your market, and how many channels it sees.
3. Press **Register 7plus tuner & guide in Live TV settings**.
4. Live TV should show the channels within a minute or two; the guide
   fills in as the poller accumulates samples (keep Jellyfin's guide
   refresh interval at 6–12 h).

Use **Remove 7plus entries** to unregister; it deletes only the entries
the plugin created.

## Options

- **Main channels only** — hide the 24/7 FAST/Vault channels (the feed
  groups them under "7Plus FAST" in the M3U).
- **Programme artwork** — use show card images from the schedule feed as
  guide cell art / backdrops.
- **Device id / postcode / market id** — identity sent to the 7plus
  playback + location APIs (defaults from the reference client; any
  stable device id works).
- **Guide lookback/lookahead hours** — XMLTV window.
- **Feed poll interval** — how often the plugin samples the live feed
  (default 5 min; also refreshes the channel list).

## Build

```sh
cd Jellyfin.Plugin.SevenPlus
~/.dotnet/dotnet build -c Release      # net10.0, produces the plugin dll
```

Bump `<Version>/<AssemblyVersion>/<FileVersion>` in the `.csproj` when
you change the config page — jellyfin-web HTTP-caches the page by
assembly version.

## Repo layout

- `Jellyfin.Plugin.SevenPlus/` — plugin source (`Seven/` API client +
  models, `LiveTv/` setup service + interfaces, `Api/SevenPlusController.cs`,
  embedded config page).
- `packaging/build-release.sh` — builds the plugin and generates the
  repository feed (`zip` + `repo.json`) for a given hosting base URL.
- `tools/smoke-test/` — console harness that exercises the API client
  and controller (playlist, XMLTV, stream redirect, status) against the
  live 7plus API without a running Jellyfin server.
- `dist/` — generated release artifacts.

## Disclaimer

Unofficial. Interacting with the 7plus service this way may violate
Seven's terms of service; DRM-free live HLS is personal-use only.
Australia-only.