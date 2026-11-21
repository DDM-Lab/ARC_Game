# Scenario integration: working notes

> **Private branch notes.** This file lives on `feature/scenario-loader`, which is local only. Remove it, or check it with the owner, before any of this branch goes to the public `DDM-Lab/ARC_Game` repository.

These notes are the hand-off between working sessions. Read them before continuing, and update them at the end of each phase.

## Goal

Play historical flood scenarios built by `real_flood_sim` in the game. Cedar Rapids 2008 comes first.

The same code must also accept:
- other scenarios;
- other map sizes;
- other facility sizes: communities, and the sites that become shelters or kitchens.

Flood tiles must show depth the way the `real_flood_sim` visualizer does.

**With no scenario configured, the game must stay exactly as it is today:** the same random draws, and zero `cora_sim` observation differences.

## Rules for this work

- **Keep it private.**
  - Never push `feature/scenario-loader`, and never use GitHub Desktop's "Publish branch" on it.
  - Scenario packages are private data. Keep them in `Assets/StreamingAssets/Scenarios/`, which git ignores.
  - A WebGL build copies that folder, so test builds stay on this machine.
- **Scope:** each phase builds only what the owner asked for. Put borderline extras in a "left out" list and don't build them.
- **The flood repo is separate.**
  - `C:\Users\Shanzhi\Documents\GitHub\real_flood_sim` is the private repo `yuchen-2001/real_flood_sim`. It is a separate project.
  - Change data there only when the owner agrees. Commit only the files you changed, because the owner often has other uncommitted work there.
  - The package is the interface: the game reads `<name>.scenario.json` and follows that repo's `docs/SCHEMA.md` and `engine/lib/scenario_loader.py`.
- **Local files:**
  - This worktree is `C:\Users\Shanzhi\Documents\GitHub\ARC_Game-scenario-loader`.
  - The owner's main checkout `C:\Users\Shanzhi\Documents\GitHub\ARC_Game` is on `feature/flood-gis-tool` and holds uncommitted private flood work. Don't switch or change it.
  - The local `config.json` line `"scenarioUrl": "Scenarios/cedar-rapids-2008.scenario.json"` is for testing only. Never commit it.

## Phases

| # | Phase | Scope | State |
|---|---|---|---|
| 1 | Load the package | `scenarioUrl` in config.json. Download, checks, read-only lookups, provenance in the logs, strict mode | **Done** (`78f463f8`) |
| 2 | Any map size | One `MapGrid` (origin = (−(W−1)/2, −(H−1)/2)). Batched tile painting from the package. Bridges from `bridges[]`. Camera fit, zoom and pan. Labels hide when zoomed out | Next |
| 3 | Flood depth | Procedural and scheduled flood modes. Depth per tile, 3 classes as in the visualizer (bounds 0.5 / 1.5 m; #a6d6e8, #4a98cc, #1d3f8f) drawn with per-cell tint. Hover inspector. C# port of the tile rules | |
| 4 | Facilities of any size | Ids and names, no 10-community cap. Footprint cells. Communities as areas with scaled population. `allowedUses` and an allow-unverified switch. Capacity from size. `accessCell`. Flood checks over footprints | |
| 5 | The Cedar Rapids story | Clock from the package window. Events routed to officers. Forecasts as issued. Bridge and facility state | |

**Data fixes in `real_flood_sim` needed before Phase 5 plays well (owner to approve):**
- I-380 stays open: without it, no road crosses the river for 16 of 32 rounds.
- `closeRoad` events in the tile rules.
- Date-only events are placed at midnight, so 11 of them appear up to 23 hours early.
- A game-only file with the selection, population scale and parameters, in `integrations/cora/`.
- A parity fixture for the C# port of the tile rules.

## Phase 1: what exists

- **`Assets/Scripts/Scenario/`** (assembly `ARC.Scenario`, namespace `Cora.Scenario`):
  - `ScenarioPackage.cs`: generated. Don't edit it; regenerate with `real_flood_sim/schema/build_csharp.py` and copy it here.
  - `ScenarioData.cs`: `Parse` and `Validate`, plus lookups. The lookups use game coordinates, with y pointing north: `Tile(x, y)`, `DepthAtRound(day, round, x, y, out perm)`, `StepForRound`, and `TryGet*` by id.
  - `ScenarioLoader.cs`: static. It holds `Status`, `Url`, `Id`, `Hash` (SHA-256), `Error`, `Fatal` and `Data`. Its `Load(url, timeout, strict)` coroutine is started by `GameConfigLoader` when `scenarioUrl` is set.
- **Provenance:**
  - `WebSocketManager` sends `scenario_*` in the hello message. The status may still say `loading` there.
  - `agent_router.py` records `"scenario"` in `session_start`.
  - The log export (`GameLogPanel`) and `save_game_logs.py` include the scenario fields in the replay sidecar.
- **Strict mode:** with `strictMap` on, a failed scenario load stops the router connection.
- **Not yet built:** nothing in the game uses `ScenarioLoader.Data` yet. Phase 2 starts that.

**Checks done:**
- 37 of 37 EditMode tests pass: `ARC.Scenario.Tests` (32) and `ARC.Replay.Tests` (5).
- In the editor, the Cedar Rapids package loads in 59 ms (parse and check) and adds about 4.6 MB of managed heap. Its SHA-256 is `fd584ac3…749d6b`.
- The owner confirmed loading in the Unity editor.
- The `real_flood_sim` generator fix is commit `07d62f1` in that repo.

**Not done yet:**
- The WebGL browser load test (the go/no-go for one 4.5 MB file).
- The `cora_sim` no-scenario comparison. It is planned for the end of Phase 2, which is the first phase to change code that runs in today's game.

## Phase 2: open decisions (ask the owner)

1. **Objects on a scenario map before Phase 4.** Proposal: show only terrain, river, roads and bridges, and hide today's 3 communities, motel and sites. The map can be viewed but not played.
2. **One painting path.** Proposal: turn the package into a `MapConfig` in memory and reuse `MapConfigApplier`.
3. **Frame-rate target and test machine** for the 69 × 59 map. Fallback: 480 m tiles (35 × 30), built in `real_flood_sim`.

## Facts about the Cedar Rapids package

**Grid and time:**
- 69 × 59 tiles of 240 m, 4,071 in all; today's map has 600.
- 336 hourly frames from 8 June 2008.
- Default window: Day 1 = 9 June, 8 days, 4 rounds of 6 hours.
- Flooded tiles: 31 at Day 1 Round 1, 348 at the crest (Day 5 Round 3), 142 at Day 8 Round 4.

**Objects:**
- 91 communities (census block groups, 40–4,175 people each).
- 226 candidate sites and 25 hotels, 233 of them 1 cell. On every site, kitchen and casework are only "unverified" uses; shelter is verified on the 85 schools. No site has a known capacity.
- 68 infrastructure sites, including Mercy Medical Center and St. Luke's Hospital.

**Events:**
- 36 events, 31 of them in the default window. 17 of these are NWS crest forecasts as issued.

## How to test

**EditMode tests in batch mode.** Close the project in the editor first:

```
"C:/Program Files/Unity 2022.3.62f3/Editor/Unity.exe" -batchmode -nographics ^
  -projectPath "C:/Users/Shanzhi/Documents/GitHub/ARC_Game-scenario-loader/ARC_Game_New" ^
  -runTests -testPlatform EditMode -assemblyNames "ARC.Scenario.Tests;ARC.Replay.Tests" ^
  -testResults <results.xml> -logFile <log.txt>
```

**In the editor:**
1. Set `scenarioUrl` in config.json, then press Play in `MainScene`.
2. Filter the Console for `[Scenario]`. A good load prints one `Loaded '<id>' …` line with size, timings and hash.

**The Cedar Rapids package itself:** `real_flood_sim/scenarios/cedar-rapids-2008/out/package/cedar-rapids-2008.scenario.json`. Copy it into `Assets/StreamingAssets/Scenarios/`.
