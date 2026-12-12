# Choosing which map the game loads

The game picks its map once, at start-up, from `StreamingAssets/config.json`:

- in the Unity project: `Assets/StreamingAssets/config.json`;
- in a build: `StreamingAssets/config.json` inside the build folder (for WebGL, `<build>/StreamingAssets/config.json`). Edit it there and reload the page; no rebuild is needed.

**The committed `config.json` plays Cedar Rapids:** it sets `scenarioUrl` (see [Real-world map](#real-world-map)), so a checkout of this branch, and any build or deploy from it, shows the real-world map. Remove that line for the Talos map.

## The three maps

| Map | What it is | How to choose it |
|---|---|---|
| **Real-world map** | A scenario package: a real place and its flood, such as Cedar Rapids 2008 | Set `scenarioUrl` |
| **Remote map from Talos** | The map last saved with the instructor map editor, served at `https://cora_game.dev.ddmlab.com/cgi-bin/new_map_config.cgi` | No `scenarioUrl`; `mapConfigUrl` empty (or that URL) |
| **Default map** | The layout built into `MainScene` | No `config.json` setting; see [Default map](#default-map) |

## Which one is used

The game goes down this list and uses the first map that loads:

1. **Real-world map**, if `scenarioUrl` is set and the package loads. A remote map may still be downloaded, but it is not used.
2. **Remote map**, if a map config downloads and is valid. An empty `mapConfigUrl` means the URL stored in `MainScene` (the **Map Config Server Url** field of the `GameConfigLoader` object), which is the Talos URL above. So a build with an empty `mapConfigUrl` loads the Talos map.
3. **Default map**, otherwise.

If a map you asked for can't load, what happens next depends on `strictMap`:

- `strictMap` absent or `false`: the game logs a warning and moves down the list. A failed scenario falls back to the Talos map, and a Talos map that can't be reached falls back to the default map.
- `strictMap: true`: the game refuses to start (it doesn't connect to the agent server) rather than run a different map. **Use this for studies.**

## Recipes

Only the map keys are shown; keep the other keys (`wsUrl`, `logServerUrl` and so on) as they are.

### Real-world map

```json
{
  "scenarioUrl": "Scenarios/cedar-rapids-2008.scenario.json",
  "mapConfigUrl": ""
}
```

- The Cedar Rapids package is in the repository at `Assets/StreamingAssets/Scenarios/cedar-rapids-2008.scenario.json`, with its background photo next to it in `cedar-rapids-2008.basemap/`. Other packages go in the same folder; it is git-ignored apart from these two.
- The package includes OpenStreetMap data, © OpenStreetMap contributors, available under the [Open Database License](https://opendatacommons.org/licenses/odbl/1-0/). Its `sources` list every source.
- A value without `://` is a path inside `StreamingAssets`; a value with `://` is a full URL.
- The background photo is stored with Git LFS, like the repository's other images. Install Git LFS before cloning, or run `git lfs pull` afterwards. Without the real image files, the game logs `Background photo not used` and draws the map in flat colours.
- The photos are Linn County, Iowa GIS 2008 imagery, "Not for sale or resale". The game shows that credit at the bottom left of the map: keep it, and don't sell the photo or a build that contains it.
- To make a photo for another package, use `tools/bake_scenario_basemap.py` (see `docs/scenario-integration.md`).
- Optional settings, used only with a scenario:
  - `floodMode`: `"scheduled"` (default; the package's real flood) or `"procedural"` (the game's random flood, spreading from the package's river);
  - `scenarioVerifiedUsesOnly`: `true` limits build sites to their verified uses;
  - `scenarioVehicleCount`: the number of vehicles (default 3).

### Remote map from Talos

```json
{
  "mapConfigUrl": ""
}
```

- Leave `scenarioUrl` out, or set it to `""`.
- An empty `mapConfigUrl` uses the Talos URL stored in `MainScene`. You can also write the URL out in full.
- The map is whatever the instructor map editor last saved, so it can change between sessions. Check the map hash in the log (see [Checking which map loaded](#checking-which-map-loaded)).
- Another server works the same way: set `mapConfigUrl` to any URL that returns a map config JSON.

### Default map

There is no `config.json` setting for it today. Two ways to get it:

- **For a build that should always use it:** in the Unity editor, open `MainScene` and clear **Map Config Server Url** on the `GameConfigLoader` object. Leave `mapConfigUrl` empty and `scenarioUrl` out, then build.
- **For a quick look without rebuilding:** set `mapConfigUrl` to an address that serves nothing. The game can't load it, logs a warning and falls back to the default map. This is a failure path: the session records the map status as `unreachable` or `invalid`, and `strictMap: true` stops it. Don't use it for studies.

## Checking which map loaded

The Unity log (the browser console for WebGL) says which map loaded:

| Map | Log line |
|---|---|
| Real-world | `[Scenario] Loaded '<id>' ...`, then `[Scenario] Map applied in ... ms`, and a few seconds later `[ScenarioMap] Background photo '...'` |
| Remote | `GameConfigLoader: Map config loaded (schema v2, <n> objects, hash <hash>) from <url>` |
| Default | `MapConfigApplier: No server config — keeping default scene layout.` |

Once the map is fully loaded, every map also prints `[Pathfinding] search cap <N>: <M> road cells (...)`. Route searches for deliveries may visit as many road cells as the map has (at least 1000), so a delivery finds a route whenever one exists, whatever the map's size.

Each session also records its map:

- **Hello message to the agent server:**
  - `map_status`: `loaded` (a remote map was downloaded), `default` (no map URL was set), or `unreachable` / `invalid` (the default map, after a failure);
  - `map_url`, `map_hash`;
  - `scenario_status` (`loaded` when the real-world map was used), `scenario_id`, `scenario_hash`, `scenario_settings`.
- **Exported game log:** `mapFromServer`, `mapConfigHash` and `mapConfigJson`, and `scenarioStatus`, `scenarioId`, `scenarioHash`, `scenarioUrl`, `scenarioSettings`.

On a real-world map the remote map is usually downloaded too, so `map_status` says `loaded` there as well. The scenario status shows which map was played.
