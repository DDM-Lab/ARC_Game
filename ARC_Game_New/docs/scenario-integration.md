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

- **What is shared.**
  - The owner pushed `feature/scenario-loader` to GitHub on 2026-12-11. DDM-Lab/ARC_Game is public.
  - At the owner's request (2026-12-11) the Cedar Rapids package and its background photo are committed: `Assets/StreamingAssets/Scenarios/cedar-rapids-2008.scenario.json` and `cedar-rapids-2008.basemap/`. The photo's JPEG chunks go through Git LFS, like the repo's other images. Other packages and photo folders stay git-ignored.
  - The photo is Linn County imagery, credited in the game as "Not for sale or resale". Keep the credit line, and don't sell the photo or a build that contains it.
- **Scope:** each phase builds only what the owner asked for. Put borderline extras in a "left out" list and don't build them.
- **The flood repo is separate.**
  - `C:\Users\Shanzhi\Documents\GitHub\real_flood_sim` is the private repo `yuchen-2001/real_flood_sim`. It is a separate project.
  - Change data there only when the owner agrees. Commit only the files you changed, because the owner often has other uncommitted work there.
  - The package is the interface: the game reads `<name>.scenario.json` and follows that repo's `docs/SCHEMA.md` and `engine/lib/scenario_loader.py`.
- **Local files:**
  - This worktree is `C:\Users\Shanzhi\Documents\GitHub\ARC_Game-scenario-loader`.
  - The owner's main checkout `C:\Users\Shanzhi\Documents\GitHub\ARC_Game` is on `feature/flood-gis-tool` and holds uncommitted private flood work. Don't switch or change it.
  - At the owner's request (2026-12-11) the committed `config.json` sets `"scenarioUrl": "Scenarios/cedar-rapids-2008.scenario.json"`, so anyone on this branch plays Cedar Rapids by default. A build or deploy from this branch plays it too. Remove the line for the Talos map, and strip it from the build copy for the no-scenario comparison (see "Phase 2 baseline").

## Phases

| # | Phase | Scope | State |
|---|---|---|---|
| 1 | Load the package | `scenarioUrl` in config.json. Download, checks, read-only lookups, provenance in the logs, strict mode | **Done** (`78f463f8`) |
| 2 | Any map size | One `MapGrid` (scenario origin = (−⌊W/2⌋ + ½, −⌊H/2⌋ + ½); instructor maps keep the scene's `gridOrigin`, (−13.5, −9.5) in MainScene). Batched tile painting from the package. Bridges from `bridges[]`. Camera fit, zoom and pan | **In progress**: steps 1–7 built and tested; the owner checked zoom, pan and the disabled Proceed button in the editor. WebGL load and fps left (decision 3) |
| 3 | Flood depth | Procedural and scheduled flood modes. Depth per tile, 3 classes as in the visualizer (bounds 0.5 / 1.5 m; #a6d6e8, #4a98cc, #1d3f8f) drawn with per-cell tint. Hover inspector. C# port of the tile rules | **In progress**: built and tested headless; the owner checked the `[` / `]` stepper in the editor. The tooltip and procedural mode are left to check |
| 4 | Facilities of any size | Ids and names, no 10-community cap. Footprint cells. Communities as areas with scaled population. `allowedUses` and an allow-unverified switch. Capacity from size. `accessCell`. Flood checks over footprints. Labels hide when zoomed out, with the `PlacedBuildingLabel` fix (moved from Phase 2) | **In progress**: built and tested headless (70/70 tests; no-scenario 14/14 identical); editor check left |
| 5 | The Cedar Rapids story | Clock from the package window. Events routed to officers. Forecasts as issued. Bridge and facility state | **In progress**: built; the story runs 32 rounds headless (72/72 tests; no-scenario 14/14 identical). Late-game speed is open, and the editor check is left |
| 6 | The visualizer's look | The map drawn as the `real_flood_sim` visualizer draws it, over Linn County's 2008 aerial photos, baked once by `tools/bake_scenario_basemap.py` | **In progress**: built and checked in headless frames (no-scenario 14/14 identical); the editor check is left |
| 7 | Communities as areas | Quiet / affected / hovered / selected states drawn on the area. Markers only on affected communities. Click anywhere in an area. Short hover summary, tile details on Alt. Task links zoom to the place. Real place names (Linn County subdivisions, cities and townships; compass suffixes for shared names) | **In progress**: game side built and checked in headless frames (no-scenario 13/14, the 14th today's budget race and identical alone); names built in `real_flood_sim` (all 87 block groups) and in the game; task badges under the HUD and clickable (2026-12-10); the editor check is left |

**Data fixes in `real_flood_sim` needed before Phase 5 plays well (owner to approve):**
- I-380 stays open: without it, no road crosses the river for 16 of 32 rounds.
- `closeRoad` events in the tile rules.
- Date-only events are placed at midnight, so 11 of them appear up to 23 hours early.
- A game-only file with the selection, population scale and parameters, in `integrations/cora/`.
- A parity fixture for the C# port of the tile rules. (Phase 3 covers this without touching `real_flood_sim`: `ScenarioRulesTests` holds a hash computed with `scenario_loader.py`. A fixture in that repo would still help other consumers.)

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
- ~~The `cora_sim` no-scenario comparison.~~ Done in Phase 2 with `cora_sim/runs/phase2/drive.py`, because the `cora_sim` replay inputs aren't on this machine. See "Phase 2 baseline".

## Phase 2: plan (agreed 2026-11-21)

**Decisions:**
1. **Objects before Phase 4.** A scenario map shows only terrain, river, roads and bridges. Today's communities, motel, sites and vehicles are cleared, and the clock and the flood don't start. The map can be viewed but not played.
2. **One painting path.** The package becomes a `MapConfig` in memory and `MapConfigApplier` paints it. The `MapConfig` format doesn't change. Layers:
   - river = `permanentWater`; land = every other tile;
   - road = `gameRoad` tiles that aren't water, plus every tile of a `kind: road` bridge;
   - blocking = `treeBlocking`.
   - Bridges are drawn from `bridges[]`, not inferred from road over river.
3. **Frame-rate target and test machine: still open.** Proposal: 60 fps in the editor and 30 fps in WebGL on the machine the owner names. Measure before building the 480 m fallback (35 × 30, in `real_flood_sim`).
4. **"Labels hide when zoomed out" moved to Phase 4.** A scenario map has no labels before then. The label fix also touches today's game: `PlacedBuildingLabel` turns its own object off, so a label that leaves the view never comes back.

**Defaults:**
- The scenario origin keeps odd sizes on cell centres; −(W−1)/2 would put them on cell edges. For today's 28 × 20 map it equals the scene's own origin, (−13.5, −9.5).
- Instructor `MapConfig`s keep the fixed origin, the serialized `MapConfigApplier.gridOrigin`, whatever their size, because the loader accepts any size today. MainScene sets (−13.5, −9.5); the code default is (−14.5, −9.5).
- With both `scenarioUrl` and `mapConfigUrl` set, the scenario wins and a warning is logged. A failed, non-strict scenario load falls back to today's path.
- Rail bridges aren't drawn: they don't carry vehicles.
- Camera fit, zoom and pan run only on a scenario map. With none, the camera stays at size 10 on (0, 0), because `GymCameraCapture` renders it.

**Steps**, each with its own check:
1. No-scenario baseline (see below).
2. `MapGrid` in `ARC.Scenario` (`Scripts/Scenario/MapGrid.cs`), with a fixed layout and a centred layout. `MapConfigApplier` sets `Layout` at the start of `ApplyConfig` (fixed, for instructor maps), and `GridToWorld` and `WorldToGrid` use it.
   - `WorldToGrid` now rounds to the nearest cell centre. Before, it floored from the centre, giving the west and south halves of each cell to the neighbour. Nothing called it.
   - Tests: `Tests/Scenario/MapGridTests.cs`. They check the fixed layout bit for bit against the old `GridToWorld` and against the gym's 28 × 20 cells, the centred layout for odd, even and tiny sizes, and round trips.
3. Package layers: `ScenarioMapLayers` in `ARC.Scenario` holds the rules and lists the road bridges over water. `ScenarioMapConfig` (game assembly) copies the layers into a `MapConfig` with no objects. Tests: `Tests/Scenario/ScenarioMapLayersTests.cs`.
   - Bridges are found through each tile's `bridgeIds`, so the planned row/col helper wasn't needed. On Cedar Rapids, `bridgeIds` and `bridges[].cells` list the same 221 cells.
   - Cedar Rapids, counted independently in Python: 181 river, 3,890 land, 1,469 road, 428 blocking tiles; 13 road bridges over water. The bridges are 100 road and 27 rail.
   - 43 `gameRoad` tiles on water have no road bridge and are left out. 40 are river-channel cells, mostly tertiary roads along the banks; only 2 have road on both opposite sides. The road network stays one piece: its largest connected part has 1,427 of the 1,469 tiles and crosses the river by the bridges. Keeping those tiles would add 43 river tiles the tile rules make impassable.
4. Load order and the view-only map:
   - `MapConfigApplier.Start` waits for `ScenarioLoader.IsDone` as part of its existing wait. That condition is already true with no scenario.
   - With a loaded scenario, `ApplyScenario` paints the map with the centred layout. It then clears today's objects: `Trees` and `PrebuiltBuildings` (which holds the 3 communities, the motel, all 15 sites and the 3 vehicles). It also hides the scene objects made for today's map: `DefaultBuildingsLabel` (4 static UI labels with no target) and `GameTopMask_Left` / `GameTopMask_Right`. Those masks are black sprites covering the world just left and right of the 28 × 20 map, at x ±15.9, and on the fitted scenario view they showed as two bars across it. It registers empty site and vehicle lists and calls `GlobalClock.SetViewOnly`.
   - `GlobalClock.ViewOnly` blocks the Execute button and `GymAdvanceRound`, and keeps Execute disabled.
   - `BridgeTilemapVisualizer` keeps waiting while a scenario is loading. Its 10 s timeout counts `Time.deltaTime`, which is 0 while the clock is paused, so it never fired anyway.
5. Batched painting: `PaintLayer` makes one `SetTiles` call per layer, with the same tiles and cells as before. This is also used on the instructor-map path.
6. Bridges: on a scenario map, `BridgeTilemapVisualizer.PlaceScenarioBridges` draws `ScenarioLayers.BridgesOverWater`, oriented as today, and logs the count. The per-road-tile log line doesn't run on this path.
7. Camera: `Scripts/Map/MapCameraController.cs`, added to the main camera only by `ApplyScenario`.
   - It fits the map on load. Scroll zooms toward the cursor, from orthographic size 4 out to the fitted view. Dragging past 8 px, or the arrow keys, pans. The view is clamped to the map, input over the UI is ignored, and it uses unscaled time.
   - Waiting on `FacilityHighlightSystem` is left to Phase 4: it has no busy flag, and a Phase 2 scenario map has no facilities to highlight.

**Status (2026-11-21):**
- **EditMode:** 53 of 53 pass (37 earlier, 11 `MapGrid`, 5 `ScenarioMapLayers`). On Cedar Rapids the C# layers match the Python count.
- **No scenario: passed.** The final build (`Build/phase2-candidate`, run `cora_sim/runs/phase2/candidate`) is 14 of 14 seeds identical to both baseline runs: every field of every round, `map_grid`, the final state, and the frames outside the UI noise. That includes the lab server's instructor map (hash `5366b6a17d03`), so the fixed layout and batched painting are covered too. The first candidate (`candidate_1`) also matched.
- **Scenario, headless render build** (`view_scenario.py`, output in `cora_sim/runs/phase2/scenario_view`):
  - The package loads and is checked in 79 ms, and the map is applied in 59 ms. `map_grid` covers cells −34…34 by −29…29, the camera fits at size 30.68, the clock goes view-only, and 13 bridges are placed.
  - The log has no exceptions. The frame shows the whole Cedar Rapids map with none of today's objects. The opening "Food Services" alert still appears.
- **Editor, checked by the owner (2026-11-21):** zoom and pan work, and the Proceed button (`GlobalClock.executeButton`) is disabled, so the round can't advance. There are no sites to build on. Both are decision 1, not faults: rounds run from Phase 5, and sites come in Phase 4.
- **Still to do:** WebGL load time and fps (decision 3).

**Problems in today's instructor-map path (left alone; they need the owner's call):**
- `ApplyPrebuiltObjects` destroys the old objects, then re-registers sites with `FindObjectsOfType<AbandonedSite>()` in the same frame. That still returns the 15 destroyed scene sites. **Confirmed in today's game** with the server map: the log says "Re-registered 27 AbandonedSites", the map's 12 plus the 15 being destroyed. So `BuildingSystem` holds 15 stale sites on `main`.
- The 4 `DefaultBuildingsLabel` labels stay at today's positions, whatever the instructor map places.
8. Exit checks: EditMode tests; the no-scenario comparison against the baseline; the scenario map in the editor; WebGL load time and fps on the owner's machine.

**Left out:** bridge and landmark name labels; forest objects from `canopyPct`; minimap, zoom buttons and touch; the A* limit of 1,000 iterations (`PathfindingSystem`), which matters once there are deliveries (Phase 4).

**Found while planning:**
- The scenario downloads alongside the map config, but `MapConfigApplier` waits only for the map config.
- `BridgeTilemapVisualizer` stops waiting for the applier after 10 s and logs one line per road tile.
- `FloodSystem` draws random numbers per river tile it finds, so it must not start on a scenario map.
- The gym's `map_grid` and the flood and road caches read the tilemaps' bounds, so they already handle any size.

## Phase 2 baseline (step 1)

`validate_plan --replay` can't be used here: its inputs (`cora_sim/runs/validate*`, `evo14.jsonl`) aren't on this machine. Instead:

- **Driver:** `cora_sim/runs/phase2/drive.py`. It is git-ignored, so it stays local.
  - `run <exe> <out>` drives one build through the 14 seeds (5501, 5502, 5503, 5504, 5601, 5701, 5801, 5802, 5901, 6001, 6101, 7001, 7002, 7003) for 32 rounds with a fixed policy that depends only on the game state. Each round it takes up to 3 menu actions (the first of each type, never deconstruct) and answers each task with its first choice.
  - It records every round's full game state, menu and actions, plus `map_grid` and a camera frame at the start and end.
  - It refuses a build whose `config.json` sets `scenarioUrl`.
  - `compare <a> <b>` reports, per seed, the first differing round and field.
- **Build:** the Windows Dedicated Server module isn't installed, so use the Player build `HeadlessBuildScript.BuildWindowsRender` (`Build/HeadlessRender/Windows/ARC_HeadlessRender.exe`). The driver sets `ARC_KEEP_GRAPHICS=1`, without which a Player build doesn't open the gym port. Then copy the build out of that folder, because the next build overwrites it. In the copy, remove `scenarioUrl` from `StreamingAssets/config.json` and delete `StreamingAssets/Scenarios/`.
- **After every build:** the build clears the dynamic glyph table in `Assets/TextMesh Pro/Examples & Extras/Resources/Fonts & Materials/Oswald Bold SDF.asset`. Restore that file with `git checkout --`. The build doesn't change the editor's active platform, and takes about a minute.
- **Python:** `ARC_Game_New/.venv` (git-ignored) with `gymnasium==1.0.0` and `numpy`. `gymnasium` 1.4.0 fails to import on Python 3.10.8.
- **Order:** run the baseline build twice and compare the runs; any difference is noise to ignore. Then run the Phase 2 build once and compare it with the first baseline run.
- **Menu actions don't run in the gym (a `main` bug, outside this work):**
  - In the committed `MainScene` the `WebSocketManager` GameObject is inactive (`m_IsActive: 0`), on `main` since at least `e9ad15f0` (2026-09-18). `ActionExecutor` sits on that object, so `ActionExecutor.Instance` is null and every gym `execute_action` returns "ActionExecutor not found".
  - Task choices go through `TaskDetailUI` and do work. So the baseline covers the map, flood, tasks, task choices (with the deliveries they start), satisfaction and the camera, but not build, hire or staff actions.
  - The driver records the failed menu attempts. If actions ever start working, the change shows in the comparison.
- **Windows:** `ARCGameGymEnv.close()` calls `os.getpgid`, which Windows lacks, and leaves Unity running. The driver shuts Unity down itself (`taskkill /T`).
- **Today's game loads an instructor map from the lab server.** With `mapConfigUrl` empty in `config.json`, `GameConfigLoader` uses the URL serialized in MainScene: `https://cora_game.dev.ddmlab.com/cgi-bin/new_map_config.cgi`. Every run loaded the same map: hash `5366b6a17d03`, 28 × 20, 67 objects.
  - So the no-scenario comparison also covers the instructor-map path, including `MapGrid`'s fixed layout and `PaintLayer`.
  - It depends on that server map, and the game-parameters Google Sheet, staying the same between runs. Check the hash in each `unity.log`.
- **Baseline result (2026-11-21):** the baseline build of `61a05116` is at `Build/phase2-baseline/`, with no `scenarioUrl` and no `Scenarios/` folder. Runs `cora_sim/runs/phase2/baseline_a` and `baseline_b` took 82–108 s per seed.
  - The game state is fully reproducible. All 14 seeds × 32 rounds match field for field between A and B, as do `map_grid` and the final state.
  - Only frames vary, in three UI regions that follow wall-clock time, not the game: the opening alert's text, which types out letter by letter; the bottom bar's rotating tip; and a strip of the top HUD. `compare` masks them (`NOISE_BOXES`) and counts only changes outside, so the map and camera stay checked. With the masks, A vs B is 14 of 14 identical.
  - Each seed ends with game over after Day 8 Round 4. Every menu action fails (see above), and each seed makes about 236 task-choice attempts.
  - `ARCGameGymEnv.step()` also reports `terminated` whenever satisfaction ≤ 0, and satisfaction now starts at 0 (`6a8bef2e`). So the driver stops only on Unity's `isGameOver`.

## Phase 3: flood depth (decided 2026-11-21)

**Decisions:**
1. **Rounds: a stepper.** On a scenario map, `[` and `]` change the round shown. A label gives the day, round, time, flooded tiles and closed road bridges. The game clock stays view-only until Phase 5 ties it to the package window.
2. **The scheduled flood has its own overlay, display only.** Today's `FloodSystem` is untouched, so pathfinding, tasks and the gym's `map_grid` don't see the scheduled flood until Phases 4–5 route them through the tile rules.
3. **`floodMode` in config.json.** `"scheduled"` (the default) draws the package's frames. `"procedural"` is today's random flood, re-cached to spread from the package's river; it moves only once rounds run. The setting is ignored without a scenario, and an unknown value warns and falls back to scheduled.
4. **Flood over roads.** It uses today's flood tile (`FloodSystem.floodRuleTile`) and sorting order (`Map` layer, order 4), tinted per class in the visualizer's colours. *Since Phase 6 the flood is drawn in solid class colours under the roads, as the visualizer draws it.*

**What exists:**
- **`Scripts/Scenario/ScenarioRules.cs`** (`ARC.Scenario`) is the port of `scenario_loader.py`.
  - `DepthClass`, `ClosedBridgesAt`, `FacilityStatusAt`, and `TileAt`, which returns a `TileState`.
  - `Round(day, round)` returns a `ScenarioRound` with every tile, the class counts, closed bridges, facility status and time.
  - Events apply in (step, id) order with ordinal ids, as in the Python. A package without settings gets the schema defaults: bounds 0.5 / 1.5 and vehicle depth 0.
- **`Scripts/Flood/ScenarioFloodView.cs`:** the `ScenarioFloodDepth` overlay tilemap, in the same Grid as the ground, plus the stepper and its label. *Since Phase 6 it keeps only the round and its label; `ScenarioMapStyle` draws the flood.*
- **`Scripts/Map/ScenarioTileInspector.cs`:** the hover tooltip, with the visualizer's tooltip lines. Its flood, bridge-state and vehicle lines follow the round on the stepper.
- **`Scripts/Map/ScenarioOverlayUI.cs`:** the canvas for both, rendered through the camera on the `UI` sorting layer at order 10, so it shows in frame captures.
- **Config:** `AppConfig.floodMode` is exposed as `GameConfigLoader.ScenarioFloodMode`.
- **`MapConfigApplier.ApplyScenario`** adds the flood view (scheduled) or re-caches `FloodSystem` (procedural), and adds the inspector in both modes.

**Checks (2026-11-21):**
- **EditMode:** 64 of 64 pass, 11 of them new in `ScenarioRulesTests`. There is one case per rule on a made-up package. On Cedar Rapids:
  - every tile of all 32 rounds matches the Python (hash `064a194f…4bcb95`);
  - class, passable, road-usable and closed-bridge counts match at Day 1 Round 1, Day 2 Round 1, Day 5 Round 3 and Day 8 Round 4;
  - the Edgewood Road bridge closes on Day 2 Round 1;
  - the facility status at Day 8 Round 4 matches.
- **Headless render build:**
  - Scheduled mode draws Day 1 Round 1 (31 flooded tiles, 8 ms). The frame shows tinted flood cells beside the river and the round label.
  - Procedural mode re-caches `FloodSystem` to the package's 181 river tiles and draws no flood.
  - Neither log has an exception. Output is in `cora_sim/runs/phase3/`.
- **No scenario:** the Phase 3 build (`Build/phase3-candidate`, run `cora_sim/runs/phase3/candidate`) is 14 of 14 seeds identical to `baseline_a`, with the same server map (hash `5366b6a17d03`).
- **Editor, checked by the owner (2026-11-21):** `[` and `]` step the rounds.
- **Still to check in the editor:** the tooltip, and procedural mode.

**For Phase 5:**
- In scheduled mode, `FloodSystem` keeps today's river cache (it isn't re-cached), and the clock drives its random spread. When the clock runs on a scenario map, scheduled mode must stop `FloodSystem` from flooding.
- Record `floodMode` with the scenario provenance (hello, session record, log export) once a scenario can be played.

**Left out:**
- The visualizer's click-to-pin tile panel, hydrograph and gauge readings.
- Marking unusable roads on the map.
- On-screen stepper buttons.
- Showing the package's flood in procedural mode.

## Phase 4: facilities (decided 2026-11-21)

**Decisions (the owner's answers):**
1. **Objects by package type** (`coraType`): 91 communities, 226 build sites (`AbandonedSite`), 25 hotels as motels. The 68 infrastructure sites (no `coraType`) stay in the tooltip only.
2. **Real population:** each community holds its package population (40 to 4,175; 125,867 in all). Shelters of 100 are far too small for that; balancing is left to Phase 5.
3. **Unverified uses are allowed by default.** A site offers every use it lists, `allowedUses` and `unverifiedUses`. `"scenarioVerifiedUsesOnly": true` in config.json limits sites to `allowedUses`: shelter on the 85 schools, and nothing on the other 141 sites.
4. **Capacity: today's times footprint cells, at most 4×.** A building opened on a site gets today's prefab capacities times min(cells, 4). Hotels follow the same rule, and all 25 are 1 cell. Sites: 208 at 1×, 3 at 2×, 7 at 3×, 8 at 4×.

**Defaults (not asked; the owner can change them):**
- **Look:**
  - Each object sits on its anchor cell, its sprite scaled to fit the cell. Where 2 to 5 objects share an anchor (54 cells), they split it into a small grid.
  - Facility footprints are tinted on their own tilemap, so campuses show their extent.
  - A community's area is highlighted while the pointer is over it.
- **Names:** every placed object uses the package's `displayName`, with " (2)" and so on added to repeated names (46 in Cedar Rapids, all sites and motels). Since Phase 7, communities use `placeLabel` first and shared community names get a compass suffix.
  - Communities and hotels use it as their object name and label.
  - Sites keep today's `AbandonedSite_<n>` object names, because systems and logs use them. They carry the package id and name on a `ScenarioFacility` component.
- **Labels:** as today, communities and motels have labels. On a scenario map they show only when zoomed in. `PlacedBuildingLabel` no longer turns itself off, so a label that leaves the view comes back.
- **Road access:** each object's `RoadConnection` uses the package's `accessCell`. If that cell isn't a game road, the nearest-road search is used, as today.
- **Clicks on a scenario map** act on release, and not after a drag, so dragging the map from a site doesn't open the build menu. Today's map still acts on press.
- **Flood over footprints:** the tooltip shows how many of a facility's cells, and a community's tiles, are flooded in the round shown. Task and weather flood checks still use `FloodSystem` around the object's position; they move to footprints in Phase 5, when rounds run.
- **Still view-only**, as decided in Phase 3. A site can be chosen and a building opened, but its construction never advances.

**Left out:** vehicles (the package has none; Phase 5); a population-scale setting; flood rules for building on a site; infrastructure objects; site labels; the instructor path's 10-community cap, which stays as it is.

**What exists:**
- **`Scripts/Scenario/ScenarioPlacement.cs`** (`ARC.Scenario`) decides what is placed: kind from `coraType`, game-coordinate anchor, access cell and cells (a community's cells are its tiles), uses after the switch, capacity multiplier, unique names, and slots on shared anchors. `FloodedCells(placed, round)` counts flooded cells. Tests: `Tests/Scenario/ScenarioPlacementTests.cs`.
- **`MapConfigApplier.ApplyScenarioObjects`** instantiates today's community, site and motel prefabs from it. It sets population, ids, names and labels, registers the sites with `MapSystem`, and paints the `ScenarioFootprints` tilemap. `Placement` holds the result.
- **`Scripts/Map/ScenarioFacility.cs`** is on every placed object. It provides `AllowsBuilding(type)`, and `ApplyToBuilding`, which gives a building opened on the site the site's size, the multiplied capacities and the access cell.
- **`Scripts/Map/ScenarioMapOverlay.cs`** creates and fills overlay tilemaps. The flood view now uses it too.
- **Changes to today's scripts.** Each does nothing without a scenario:
  - `BuildingSystem` refuses a use the site doesn't allow and calls `ApplyToBuilding`. It also gains a `SelectedSite` getter.
  - `BuildingSelectionUI` disables the buttons for uses a site doesn't offer.
  - `RoadConnection.SetAccessCell` sets a fixed road cell.
  - `AbandonedSite`, `PrebuiltBuilding` and `Building` act on release when a `MapCameraController` is active (`ClickOnPress` / `ClickOnRelease`).
  - `PlacedBuildingLabel` hides through a `CanvasGroup` and checks `MapCameraController.LabelsShown` (orthographic size 8 or closer).
- **Config:** `AppConfig.scenarioVerifiedUsesOnly`, exposed as `GameConfigLoader.ScenarioVerifiedUsesOnly`.
- **Tooltip:** community population and flooded tiles; each placed facility's site uses or "motel", a capacity multiplier above 1, and flooded cells. The hovered community's area is highlighted (`ScenarioCommunityArea`).

**Checks (2026-11-21):**
- **Running checks while the editor is open.** The owner's editor had this project open, so batch Unity couldn't use it.
  - Compiles were checked first with Unity's own Roslyn against the generated `.csproj` files (`scratchpad/csc_check.py`).
  - Tests and builds ran on a full copy of the project (Assets, Packages, ProjectSettings, Library and `tests/`) in the scratchpad.
- **EditMode:** 70 of 70 pass, 6 of them new in `ScenarioPlacementTests`. On Cedar Rapids they check:
  - 91 communities with 125,867 people, 226 sites and 25 motels; 68 facilities not placed, and no problems;
  - multipliers 208 / 3 / 7 / 8;
  - all three uses on every site, or, verified-only, 85 shelter and 141 none;
  - unique names; 129 objects on shared anchors, at most 5 to a cell;
  - flooded objects at the crest: 28 communities, 33 sites and 1 motel, matching Python.
- **Headless render build, scenario** (`cora_sim/runs/phase4/scenario_view`, 4K frame in `scenario_big`):
  - The objects are placed in 25 ms, the map is applied in 83 ms, and every access cell is on a game road.
  - 226 sites are registered. No exceptions.
  - The frame shows site, community and motel icons on their cells, with shared cells split into a grid.
- **No scenario:** the Phase 4 build (`Build/phase4-candidate`, run `cora_sim/runs/phase4/candidate`) is 14 of 14 seeds identical to `baseline_a`, with the same server map (hash `5366b6a17d03`). That covers the changes to today's scripts: build checks, click handling, labels and road connection.
- **Still to check in the editor:** see "How to test", step 6.

## Phase 5: the Cedar Rapids story (decided 2026-11-21)

**Decisions (the owner's answers):**
1. **Only flooded communities raise community tasks.** In a round, a community raises tasks only if its area has flooded tiles: 6 at Day 1 Round 1, 28 at the crest, 15 by Day 8 Round 4. They follow today's rules.
2. **Vehicles: today's count (3), set by config.json `scenarioVehicleCount`.**
   - They are placed at random on road cells anywhere on the map, never on bridges.
   - Default added here: never on a cell flooded at the start.
   - The draw is seeded from the episode seed with its own generator, so the game's own random draws don't change.
3. **Data fixes in `real_flood_sim`, all approved:**
   - I-380 stays open.
   - `closeRoad` is added to the tile rules, in `scenario_loader.py` and in the C# port.
   - Date-only events are moved later in their day.
   - Only the files involved are changed there, and nothing is committed without asking.
4. **Events become alerts to officers.** At its round, each event in the window becomes an Alert task for each officer in its `audience`; the audience names are the game's `TaskOfficer` values. Forecasts, and events with no audience, go to the Disaster Officer.

**Defaults:**
- **Clock:** the clock runs on a scenario map (view-only ends). Day d, round r of the game is the package's round (d, r), and the round label shows its date and time. The `[` / `]` stepper goes, because the flood follows the clock. Today's Day 1 behaviour is unchanged.
- **Scheduled flood drives `FloodSystem`.**
  - Each round, its flood set becomes the package's flooded tiles. Permanent water isn't flood.
  - Its random spread is off, and it doesn't draw: the depth overlay does.
  - So pathfinding, flood triggers and the gym's `map_grid` see the package's flood.
  - The stale 28 × 20 river cells it kept from the scene are cleared.
- **Procedural flood:** `FloodSystem` is reset to spread from the package's river.
- **Roads:** on a scenario map, pathfinding blocks closed road bridges and closed roads. An open road bridge over permanent water stays passable even where `FloodSystem` counts the river as flooded.
- **Flood checks over footprints:** the per-facility flood trigger behind community tasks counts flooded cells in a placed object's footprint (a community's whole area) instead of a radius around its icon.
- **Provenance:** `floodMode`, `scenarioVerifiedUsesOnly` and the vehicle count are recorded with the scenario fields.

**Data fixes done in `real_flood_sim` (uncommitted there; that repo's DECISIONS.md C34–C36, STATUS.md and SCHEMA.md updated):**
- **Schema 2.2.**
  - `keepOpen[]` holds crossings that stayed open. History entry K01 names I-380 by `\bI 380\b`, resolving to its bridge and road group (12 tiles), passable at any depth.
  - `closeRoad` / `openRoad` now close and reopen their location tiles.
  - A date alone becomes 23:00. That moves 11 events: Edgewood Road now closes at Day 3 Round 1, and Ellis Boulevard (19 tiles) at Day 2 Round 1.
- **Rules changed together:** `scenario_loader.py`, `step21_validate.py`, `template.html` and the game's `ScenarioRules`. Location resolution in step 11 is now a function shared by events and keepOpen.
- **Checks:**
  - real_flood_sim tests: 121 pass (10 new).
  - Cedar Rapids rebuilt `--offline`: flood frames and tiles identical; only the intended changes differ. Validation: 0 errors.
  - The page was checked headless, with no script errors.
  - River crossings: before, none from Day 4 Round 3 to Day 6 Round 2; now one in every round.
- **New package:** sha256 `a3fe0e39…deefb6f8`, copied into `StreamingAssets/Scenarios/`. `ScenarioPackage.cs` was regenerated.

**What exists in the game:**
- **`ScenarioRules`:** road closures, keepOpen, `TileState.RoadClosed` / `KeptOpen`, `ScenarioRound.ClosedRoadTiles`. Tests: 2 new; parity hash `978a29a4…cce5d68e` with the R/K codes; counts recomputed with the Python.
- **`Scripts/Map/ScenarioClock.cs`:** applies the round on `GlobalClock.OnRoundEnd` (the next round of the day) and `OnDayChanged` (round 1). It draws the flood, feeds `FloodSystem`, works out closed road cells (and, in procedural mode, crossing cells), and fires event alerts. It also answers `BlocksRoad`, `RaisesTasks` and `FootprintFloodCount`, and sets `GlobalClock.lastDay` / `roundsPerDay` from the package.
- **Hooks in today's scripts.** All check `ScenarioClock.Instance` (null without a scenario):
  - `FloodSystem.SetScheduledFlood` and `ScheduledByScenario`. `UpdateFlood` returns early when it is set.
  - `PathfindingSystem.GetFloodAwareNeighbors` and `FloodSystem.IsPathClearOfFlood` call `BlocksRoad`.
  - `TaskDatabases`: community filter, plus the footprint flood count in the per-facility flood trigger.
  - `CommunityFoodDepletionManager` skips communities with no flooded tiles.
  - `TaskSystem.CreateTask` takes an optional officer (default `DisasterOfficer`, as before) and optional agent messages (default none, as before). Both are set before `OnTaskCreated`, because the alert popup reads them at once.
  - Each event alert carries one message: the event's title, description and time. The popup shows only an alert's messages.
  - `TaskSystem.FindFacilityByName` matches exact names first on a scenario map ("Motel 6" vs "Motel 6 Cedar Rapids") and skips its per-object log.
  - `GameLogPanel.AddLedgerEntry` skips per-entry state captures on a scenario map; round keyframes still capture (see below).
- **Removed:** `GlobalClock`'s view-only mode (the file is back to `HEAD`), and the `[` / `]` stepper (`ScenarioFloodView.Show` is driven by the clock).
- **Vehicles:** `MapConfigApplier.ApplyScenarioVehicles`. Config `scenarioVehicleCount` is exposed as `GameConfigLoader.ScenarioVehicleCount`.
- **Provenance:** `GameConfigLoader.ScenarioSettingsSummary()` (`floodMode=…;verifiedUsesOnly=…;vehicles=…`, empty without a scenario). It is sent as `scenario_settings` in the hello, recorded by `agent_router.py` under `scenario.settings`, and exported as `scenarioSettings`, which `save_game_logs.py` keeps.

**Performance on a scenario map (found 2026-11-21):**
- **The problem:** a headless Cedar Rapids game stalled at Day 4–5. A round took 18 s, then a state request timed out (10 s).
- **How it was found:** timers around every `Update` and the suspect handlers, in a scratch copy only (`scratchpad/diag_wrap.py`).
- **The cause:** the replay ledger captures and diffs the whole game state on every logged action. With 342 placed objects that is 70–160 ms an entry, and many entries are logged per round.
- **The fix:** on a scenario map only the round keyframes capture. The delta chain stays whole at round granularity, and `captureError` says so on the other entries.
- **Ruled out:** pathfinding (under 0.2 s a round) and log volume.
- **Still costly (today's code):** `AgentConversationUI.RefreshHistoricalTasks` rebuilds every task button on each task change.
- **After the fix** (timed copy, seed 5503, `drive.py`'s policy; run `cora_sim/runs/phase5/diag4`):
  - All 32 rounds complete with no exceptions.
  - Advancing a round takes 1–2 s on Days 1–3, then grows: 4.7 s at the start of Day 4, then 9.5, 20.7, 31.0 and 41.9 s for Days 5–8, and up to 25 s for other late rounds. State requests stay under 1.4 s.
  - The time goes to today's per-task code, multiplied by about ten times today's task volume:
    - task choices: about 230 ms each through the gym, and the driver makes up to 208 a round;
    - task expiry: about 120 ms each, and 84 expire at one day change;
    - `RefreshHistoricalTasks`: about 27 ms per task change;
    - `FindTriggeringFacility`: about 13 ms each, two full `FindObjectsOfType` scans over every object;
    - `CommunityFoodDepletionManager` request end: about 50 ms each.
  - Tasks created in the game: 532 food requests, 276 follow-up food requests and 260 relocation requests. The 25 hotels raise food requests once relocated people fill them; the flooded-community rule doesn't cover them.
- **The clean final build** (`Build/phase5c-candidate-scenario`, run `cora_sim/runs/phase5/scenario_c`): it reached Day 8 Round 3, then a state request timed out (10 s). It ran alongside the 14-seed comparison, so the CPU was shared. Late-game speed is the open Phase 5 problem.
- **Story in that run:**
  - All 31 events in the window fire, each when it becomes known: for example, E01 at Day 2 Round 1, E02 at Day 3 Round 1, and the date-only E09–E16 at Day 6 Round 1.
  - The flood goes 31 → 348 (Day 5 Round 3) → 142 tiles. Flooded communities go 6 → 28 → 15. Road cells closed: 19 from Day 2, 21 from Day 3.

**Checks (2026-11-21):**
- **EditMode:** 72 of 72 pass.
- **No scenario:**
  - The first Phase 5 build (`Build/phase5-candidate`) was 14 of 14 identical to `baseline_a`.
  - The final build (`Build/phase5c-candidate`, run `cora_sim/runs/phase5/candidate_c`) was 13 of 14 in that run. Seed 5601 started with a budget of 7,500 instead of 8,000 because of a race in today's game (see the list below), not this work. Rerun alone (`candidate_c_5601`), it is identical. Same server map hash in every log.
- **Scenario:** see "Performance on a scenario map" above.

**Bug found in the editor (fixed 2026-11-22):** the game was stuck after the Day 2 morning report, and the Console said `Alert task has no messages`.
- **Cause:** event alerts were created with no agent messages, and the popup shows only an alert's messages.
  - At first it passed over them.
  - When the morning report closed, `AlertUIController.CompleteAlert` queued every open alert again. It reached an event alert and returned with the dimmed panel up and the game's input off.
- **Fix:** each event alert carries one message (title, description, time), passed to `CreateTask` so it is set before `OnTaskCreated` (see "Hooks" above).
- **Why the headless checks missed it:** nobody clicks the popup in the gym, so it never goes back to the queue.
- **Check:** a scratch build only, with a test-only script that clicks through popups at a player's pace and reports a panel left up with no alert. The script is `scratchpad/AlertProbe.cs`, driven by `alert_probe.py`, which waits for the popup to clear before advancing.
  - Run `cora_sim/runs/phase5/alertprobe`, seed 5503, through Day 6 Round 3: all 31 events in reach, all 39 alert tasks (one per officer) shown and clicked through. No stalls, no exceptions.
  - Control (`alertprobe_control`), the same build without the fix: stuck at Day 2 Round 1, as in the editor.
  - In the gym only, the probe keeps alerts from expiring. The gym's step at a day change also starts the new round, which a player can't do with the popup up. Alerts live 2 rounds and the day change uses one, so the day's first alerts expired unseen behind the morning report (run `alertprobe_v2`).
  - Run `alertprobe_v1` clicked Next instantly, during the fade-in, and stalled on today's popup weakness (below). Not a player's pace.

**Found in today's game (left alone):**
- **Starting budget:** it has two sources that download in parallel: the game-parameters sheet (`initialBudget` 8,000, `GameConfigLoader.ParseCSV`) and the instructor map's `parameters.initialBudget` (7,500, `MapConfigApplier.ApplyParameters`). Whichever arrives last wins. In every baseline run the sheet arrived last.
- **Alert popup (`AlertUIController`):**
  - An Alert task with no messages leaves the popup stuck once the queue comes back to it (the bug above).
  - The morning report, "Clients Departed" and other alerts are created empty and filled a moment later. Each logs `Alert task has no messages` once, harmlessly.
  - Alerts created in the same frame all start showing at once (`alertActive` is set after a frame). The last one shows, and the others come back after it, so the day's events follow the morning report. With two or more events in a later round, the last one shows first.
  - A click on Next during the 0.2 s fade-in completes the alert unseen. The fade-out then fights the fade-in and the panel stays up. A player is unlikely to click that fast; the probe's first version did (`alertprobe_v1`, stall 1: E21 completed before it showed).

**Left out:** `FacilityInfoPanel.IsTaskSpecificToFacility` still matches names partly both ways (a motel's panel may list another motel's task); balancing of real population, shelter capacity and food; facility status effects on game objects (alerts and tooltip only).

## Phase 6: the visualizer's look (decided 2026-11-22)

The owner asked for the map to look like the `real_flood_sim` visualizer's (`engine/template.html`, `render()`).

**Decisions (the owner's answers):**
1. **Background: Linn County's 2008 aerial photos at normal river level.** This is the visualizer's "2008 aerial photos, normal river level" (`photos2008`). Its default, the flood photos, shows the flood near its crest from Day 1. The flood comes only from the game's depth tiles.
2. **The visualizer's layers over the photo.** Today's ground, road, forest and bridge tiles are hidden but stay in place for pathfinding and the flood rules. Facility, vehicle and label sprites don't change.
3. **The photo is baked once, by a script in this repo:** `tools/bake_scenario_basemap.py`. It reads the package's bounds and takes the tile service as an argument. `real_flood_sim` is untouched.

**Defaults (not asked; the owner can change them):**
- **Photo size:** 64 px per cell (3.75 m a pixel, from zoom-15 tiles at 3.55 m). 20 JPEG chunks of 16 × 16 cells, 4.4 MB in all, from 340 tiles with none missing. In the game the chunks are DXT1 with mipmaps, about 11 MB on the GPU. At the closest zoom the photo is a little soft; 128 px per cell would be sharp at four times the size.
- **Where the game looks:** next to the package. `Scenarios/<name>.scenario.json` → `Scenarios/<name>.basemap/basemap.json`. There is no config key.
  - Without the folder the map is drawn opaque in the visualizer's colours, with no photo.
  - A photo baked for another grid size or other bounds is refused with a warning.
- **The photo shows once all its chunks have loaded** (2.5 s in the headless build). Until then the colours are opaque. A credit line (from `basemap.json`) then shows at the bottom left. It is on the map's info layer (`ScenarioMapInfo`, in the HUD canvas right after the community task badges, made by `ScenarioOverlayUI.InfoPanel`), with the round label, so both draw over the badges and under every panel, such as the daily report. The hide-UI button hides and shows the layer with the rest of the UI (`UIToggleButton.AddTarget`).
- **Opacity over the photo: 0.22 for the tile colours and 0.1 for the grid,** where the visualizer uses 35% and 0.2.
  - The game blends see-through colours in linear colour space, the browser in sRGB, so equal numbers look lighter in the game.
  - These values give the visualizer's result on the Cedar Rapids photo and terrain: per-pixel difference about 4 of 255 for terrain and the lighter flood classes.
  - `ScenarioMapStyle.tileOpacity` can be changed in Play mode (on the `MapConfigApplier` object).
- **Sizes as in the visualizer.** Its tile is max(14, 1000 / width) canvas units. Roads, bridges and dots scale with the map; bank lines (2 px), community boundaries (2 px) and the grid (1 px, at 1080 p) keep their screen width, rebuilt as the zoom changes.
- **Layer order** (`Map` sorting layer, all below today's tilemaps at 0–4):
  - photo −40;
  - terrain −36;
  - facility footprints and the hovered community area −35;
  - water −34;
  - flood −33;
  - bank lines −32;
  - community fill −31 and boundaries −30;
  - roads −29;
  - bridges −28;
  - grid −27.

  *Phase 7 renumbered from the community fill up, to fit the community states: fill −31, affected tint −30, boundaries −29, roads −28, bridges −27, grid −26, then the affected (−25), hovered (−24), selected (−23, −22) and "show on map" (−21) outlines.*

  Footprints were above roads before (order 2). Now the flood shows over campuses, and roads over footprints.
- **Community boundaries:** the visualizer draws only the right and bottom edges of community tiles, so some outer edges are missing there. The game draws every edge between different communities, or between a community and no community.
- **Procedural mode:** `FloodSystem` still draws today's flood tiles (order 4) over the new layers. They have no depth to colour by.

**What exists:**
- **`tools/bake_scenario_basemap.py`:** downloads the tiles once (cached in the system temp folder), places each output pixel by its longitude and latitude as the visualizer does, and writes the chunks and `basemap.json` (bounds, chunk list, source, zoom, credit, bake time). `--preview` writes a small whole-map JPEG for checking; keep it out of StreamingAssets.
- **`Scripts/Map/ScenarioBasemap.cs`:** loads the folder, checks it against the package, and decodes each chunk to RGB, compresses it to DXT1 and frees the CPU copy. It places one sprite per chunk.
- **`Scripts/Map/ScenarioMapStyle.cs`:** the visualizer's layers, in its colours and order:
  - terrain by elevation, water, the flood (scheduled mode) and community fills, on tilemaps;
  - bank lines, community boundaries, roads (with dots, and dotted streets inside river tiles), bridges (dashed rail, red with a cross when closed) and the grid, as meshes;
  - it also hides today's tilemap renderers.
  - `ShowRound` redraws water, flood, bridges and, if the water changed, roads.
- **`Scripts/Map/ScenarioLineMesh.cs`:** the mesh builder. The project renders in linear colour space, so it converts colours itself: Unity converts sprite and tile colours, but not mesh vertex colours. (The first frames had light grey roads because of this.)
- **Changes:**
  - `ScenarioFloodView` keeps only the round and its label.
  - `ScenarioClock.ApplyRound` calls `ShowRound` in both flood modes.
  - `MapConfigApplier.ApplyScenario` adds the style before the clock.
  - The footprint and hovered-area orders use `ScenarioMapStyle.FootprintOrder`.
  - `ScenarioLoader.Resolve` is public, so the basemap resolves like the package.
- **In the repository:** `Assets/StreamingAssets/Scenarios/cedar-rapids-2008.basemap/`, baked 2026-11-22 and committed 2026-12-11 (JPEGs in Git LFS).

**Checks (2026-11-22):**
- **Compile:** Roslyn against the project files: no errors.
- **Headless render build (scratch copy only):** a test-only `LookProbe.cs` hides the HUD canvases and moves the camera.
  - Frames at Day 1 Round 1 and Day 4 Round 1, fitted and at two zooms, are in `cora_sim/runs/phase6/look_v3`. They match the visualizer page opened with the same photo.
  - The closed Edgewood Road bridge shows red with its cross.
  - No exceptions.
  - `look_v1` and `look_v2` are the frames before the two colour fixes.
- **Procedural mode** (`look_procedural`, Day 2 Round 1): the photo and layers are drawn, with today's flood tiles on top, and no exceptions.
- **No scenario:** the Phase 6 build (`Build/phase6-candidate`, run `cora_sim/runs/phase6/candidate`) is 14 of 14 seeds identical to `baseline_a`, with the same server map (hash `5366b6a17d03`) and no exceptions.
- **Not rerun:** the EditMode tests. The only change in `ARC.Scenario` makes `ScenarioLoader.Resolve` public.
- **Still to check in the editor:** see "How to test", step 8.

**Left out:**
- From the visualizer:
  - site and infrastructure letter markers;
  - historical facility circles;
  - event tiles;
  - landmarks and labels;
  - tree canopy (off by default there);
  - the pinned-tile panel;
  - the documented 2008 flood outline, which would show the flood's final extent from Day 1.
- In-game controls for the photo or opacity.
- Other backgrounds: the script can bake the flood photos or the USGS topo map, and the game draws whichever folder is there.
- Restyling procedural mode's flood tiles.
- A sharper photo.

**Things to know:**
- **Photo terms:** Linn County's credit says "Not for sale or resale". The folder is committed, and every build copies StreamingAssets: keep the credit line on screen, and don't sell the photo or a build that contains it.
- **WebGL:**
  - the download grows by 4.4 MB;
  - DXT1 needs the browser's S3TC support; without it the chunks stay uncompressed (about 8 times the GPU memory);
  - part of the open WebGL check (Phase 2, decision 3).

## Phase 7: communities as areas (decided 2026-11-22)

The owner found the community display and interaction weird. The cause: a package community is an area (1 to 418 tiles, median 14; 97% of the map's tiles belong to one), but the game showed and clicked it like one of today's buildings:
- each of the 91 had a house sprite one cell wide at its anchor (about 15 px at the whole-map view), with nothing to tell the flooded ones, which alone raise tasks;
- hovering filled the area under the pointer, so the fill followed the pointer everywhere, and an 8-line tile tooltip came with it;
- only the small icon opened the panel. `FacilityInfoManager` also opened a panel on mouse *press* for the first community or motel (not the nearest) within `clickRadius` (1 cell) of the pointer, including at the start of a drag of the map;
- the panel said "Clients: 4,175/4,175, Full", and its "Flood Status" is a placeholder that always says "Clear" (today's code);
- a task's facility link panned to the icon without zooming, and at the whole-map view the camera's clamp undid the pan during the pulse;
- 84 of the 91 names are census names like "Block group 10.03.3".

**Decisions (the owner's answers):**
1. **Markers only on affected communities.** Affected = flooded tiles this round (the count that lets a community raise tasks, `ScenarioClock.FootprintFloodCount`) or open tasks. The others show only the visualizer's boundary.
2. **Click anywhere in a community's area** to open its panel.
3. **Hover: a short summary; the full tile tooltip while Alt is held.**
4. **Real place names**, worked out in `real_flood_sim` (data work there; the source is not chosen yet, see below).

**Defaults (not asked; the owner can change them):**
- **Affected:** an orange outline (#e67e22, 2.5 px) and a faint orange tint (6%); the marker at least 40 px across (at 1080 p) or its cell size, whichever is larger; an orange badge with the open task count just right of the marker (clickable since 2026-12-10, see "Task badges"); the name label when zoomed in (as before).
- **Hovered:** a white outline (2 px). **Selected** (its panel is open): a white outline (3.5 px) and an 8% white fill.
- **Clicks:** on release, never after a drag, not over UI. A collider under the pointer (site, motel, opened building, vehicle, affected marker) takes its own click; on a site or vehicle the facility panel closes. Elsewhere the community owning the cell opens; a second click on the open community, or a click with no community under it, closes the panel. `FacilityInfoManager` does no picking of its own on a scenario map (it used to open the first object within one cell on press). Clicking HUD elsewhere no longer closes the panel there; its close button and map clicks do.
- **Tooltip:** community name, residents, flooded tiles and open tasks, then the placed objects on the tile (up to 3), and "Alt: tile details". Over river with no community it says "River"; elsewhere with nothing to say it hides.
- **Panel** (scenario communities): "Residents: N" (or "N of M" once people have left) instead of "Clients … Full", no status line, and a real flood line for every placed object: "Flood: 5 of 33 tiles flooded" / "Flood: none". On a scenario map a task belongs to the facility it names exactly ("Block group 1.3" no longer matches "Block group 1.32").
- **"Show on map" (a task's facility link):** zooms to frame the community's area (or a placed object's cells), outlines a community in pulsing yellow for `highlightDuration` (2 s), then returns to the earlier view. Same total time as today's pan.
- **Refresh:** after each round is applied, on task created / completed / expired, and every 0.5 s.

**What exists:**
- **`Scripts/Map/ScenarioCommunities.cs`:** the states, outlines (screen-width meshes, rebuilt on zoom), tints, markers (sprites and colliders on or off, scaled), badges (in the HUD canvas right after the Building UI Overlay since 2026-12-10), area clicks, `SetHover`, `Flash`, `At`, `Of`, `HidesLabel`.
- **`MapCameraController`:** `View`, `Current`, `ViewFor(rect)`, `AnimateTo(view, duration)`.
- **Changes to today's scripts, each a no-op without a scenario:**
  - `FacilityInfoManager.Update` returns early when `MapCameraController.Active` is set;
  - `FacilityHighlightSystem.RunHighlight` takes the scenario path when `MapCameraController.Active` is set;
  - `FacilityInfoPanel`: the community lines and flood line for objects with `ScenarioFacility`; exact task matching and re-showing the status line only when `ScenarioClock.Instance` is set;
  - `PlacedBuildingLabel` hides a quiet community's label (`ScenarioCommunities.Instance` is null on today's map).
- **Scenario scripts:** `ScenarioTileInspector` (summary, Alt, hover outline instead of the area fill), `ScenarioClock.ApplyRound` (refreshes the states), `MapConfigApplier.ApplyScenario` (adds the component after the objects are placed), `ScenarioMapStyle` (sorting orders).

**Checks (2026-11-22):**
- **Compile:** Roslyn: no errors.
- **Headless (scratch only):** `LookProbe.cs` (test-only) now also keeps building labels, logs community states and drives hover, select and "show on map". Run `cora_sim/runs/phase7/communities_v2`, seed 5503:
  - Day 1 Round 1: 6 affected, 6 markers (the 6 flooded communities); Day 4 Round 1: 24 affected, 24 markers.
  - Selecting Block group 107.3: white outline and fill; panel "Residents: 2,416", "Flood: 46 of 372 tiles flooded".
  - Hovering Block group 28.3: white outline.
  - "Show on map" for Block group 19.1: zoomed to its 10 tiles, yellow outline, back to the whole map after.
  - No exceptions. `communities_v1` was before the tints were lightened and the badge moved off the label.
- **No scenario:** the Phase 7 build (`Build/phase7-candidate`, run `cora_sim/runs/phase7/candidate`) is 13 of 14 identical to `baseline_a`, same server map, no exceptions.
  - Seed 6001 started with a budget of 7,500 instead of 8,000: today's starting-budget race (its log: "Using config initialBudget = 7500"), as seed 5601 did in Phase 5.
  - Rerun alone (`candidate_6001`), it is identical.
  - The toggle (a second click closes the panel) was added after this build; it is in `ScenarioCommunities`, which doesn't exist without a scenario.
- **Not checkable headless:** real pointer hover and clicks, Alt. See "How to test", step 9.

**Names: what the data offers (2026-11-22).**
- **OSM as downloaded** (`raw/osm_grid.json`) has 13 place names and 38 schools in the grid, and no parks. The existing rule (`step11`: an OSM place node inside a block group) names 7. A wider rule (place within 1.2 km, else a school inside) would name 47 of 87, some poorly ("Brendelwood Village Condominiums", "College Community School District"), and leave 40 unnamed.
- **No official neighbourhood layer found.** The city recognises 14 neighbourhood associations that cover only parts of the city.
- **Candidate sources:** Linn County GIS's subdivision (plat) names; Census county subdivisions (township names) for rural block groups; a wider OSM download with parks and named residential areas.
- **Owner's choice (2026-11-22):**
  - **Source:** Linn County's recorded subdivisions (`gis.linncountyiowa.gov`, `RealEstate/mapLandRecords`, layer "Subdivision", field `SUBDIVISIONNAME`). Each block group takes the subdivision covering most of it, cleaned of "Addition", "1st" and the like. An OSM neighbourhood inside wins. Rural block groups fall back to their township (Census).
  - **Duplicates:** a compass suffix ("Wellington Heights North / South").
- **Owner's choice for the block groups the strict rule leaves unnamed (2026-11-23):** name every community. Below 10%, city block groups take their largest usable subdivision, rural ones their township.

**Names: what was built (2026-11-23).**
- **`real_flood_sim`** (uncommitted, like the rest of that repo's 2.2 work; its DECISIONS.md C37–C40, SOURCES.md S31–S32):
  - **Source moved:** the `RealEstate/mapLandRecords` address is gone (404). The county publishes the same 3,440 plats as the public item "Real Estate Subdivision" (ArcGIS Online `6a2d72d6…`), with the same disclaimer as the photos: not for sale or resale. Its dates match the staff map service's (3,439 of 3,440 by name).
  - **New step 09** (`step09_fetch_place_names.py`) downloads the plats and the Census 2010 cities and townships (TIGERweb). It runs only when `layers.communities.place_names` is set (Cedar Rapids only).
  - **Rules** (`engine/lib/place_names.py`, used by step 11): an OSM place node inside the block group (condominiums skipped); else the subdivision covering the most of its own tiles, if at least 10%; else, in a city, the largest one of at least 1%; else the township; else the city. Plat names are cleaned (units, additions and ordinals dropped; surveys, outlots, replats, plats named after people, business parks and one-word surnames left out); 905 of 3,440 plats under 372 names remain.
  - **Result:** all 87 block groups named: 6 OSM place, 40 subdivision, 25 largest subdivision (1–10%), 9 township, 7 city. 67 distinct names.
  - **Package fields** (schema 2.2, not bumped: additive): `placeLabelBasis` is now a code, plus `placeLabelSource` and `placeLabelShare`. Tests 136/136; the offline rebuild changes only those fields and the two new sources (tiles, frames, events and the MapConfig identical; validation unchanged).
- **Game:**
  - `ScenarioPackage.cs` regenerated (the two new fields).
  - `ScenarioPlacement`: a community's name is its `placeLabel`, else its `displayName`. `AddCompassSuffixes` runs before the " (2)" numbering: two sharing a name split along their wider axis (North/South or East/West); three or more take distinct directions of eight, closest angle first; one with no direction left within 67.5° keeps the plain name. Cedar Rapids: 91 distinct community names, none numbered (e.g. Cedar Hills North / West / East; Cedar Rapids North … Southeast, and one plain "Cedar Rapids", 25.1).
  - The Alt tile details add the census name: "Cedar Hills North (Block group 10.02.2): …".
  - The package in `StreamingAssets/Scenarios/` is the 23 Nov 2026 build.
- **Checks (2026-11-23):**
  - EditMode tests on the scratch copy: 73/73, including the new `PlaceLabelsNameCommunitiesAndSharedOnesGetDirections` and the Cedar Rapids names (they match a Python preview of the same rule).
  - Headless (scratch only, `LookProbe.cs` build `Build/phase7-names-look-scenario`, run `cora_sim/runs/phase7/names_v1`, seed 5503): the states list, panel, map labels and task log use the new names ("Putnam Township": "Residents: 2,416", "Flood: 46 of 372 tiles flooded"; "Task triggered for Otis"; "Show on map" found "Central Park South"). No exceptions.
  - No-scenario comparison not rerun: every game change here runs only with a scenario (`ScenarioPlacement`, `ScenarioTileInspector`), plus a comment in `FacilityInfoPanel` and two new fields in `ScenarioPackage.cs`.

**Task badges: layering and click (2026-12-10).** The owner's request: the badges should sit behind the facility info panel and all other UI, above only the map, facilities and the Building UI Overlay; and clicking one should open the agent conversation panel on the community's most recent task and blink all of its existing tasks.
- **Layer:** the badges were on the scenario overlay canvas (sorting order 10), so they drew over every panel. They now live in a `CommunityTaskBadges` container that `ScenarioCommunities` creates in MainScene's HUD `Canvas` as the child right after `BuildingUIOverlay` (found through `BuildingUIOverlay.Instance.uiContainer`). Within one canvas, UI draws in child order, so the badges draw over the map, facilities and building overlays and under `VehicleUIOverlay` and every later panel. Those panels also take the clicks where they cover a badge. Without a `BuildingUIOverlay` (a test scene) the badges stay on the overlay canvas. The tile tooltip stays on the overlay canvas, above everything. (The round label and photo credit moved under the panels on 2026-12-12, in `ScenarioMapInfo` right after the badges.)
  - The HUD canvas scales from 1440 × 1024 matched on height, so the font is 14.2 (15 px at 1080 p, as before). Positions come from `RectTransformUtility` against the HUD canvas and its camera.
- **Click:** each badge is a `Button` (its image is a raycast target; navigation off, since the arrow keys pan the map). A press on UI never starts a map drag (`MapCameraController` already checks), and `ScenarioCommunities.OnRelease` already ignores releases over UI.
  - It calls the new `AgentConversationUI.ShowFacilityTasks(name)`. The facility's open tasks are the ones the badge counts: active, not alerts, `affectedFacility` equal to the community's name. The newest (by `timeCreated`, then `taskId`) decides the officer. The panel expands on that officer (or refreshes if already open), selects and shows that task, and scrolls the task list to it.
  - Then, for 4 s, every open task of the community blinks orange (#e67e22, a 0.8 s pulse): its rows in the list, and the tabs of other officers holding some. Rows are found every frame, so they still blink if the list is rebuilt meanwhile. After the blink the usual colours come back.
  - It does nothing if the panel is hidden or locked for the simulation (`SetInteractable(false)`), or the community has no open task.
  - Logged as `community_badge clicked` and `agent_info facility_tasks_shown` in the game log.
- **Changes to today's scripts:** `AgentConversationUI` gains `ShowFacilityTasks` and private helpers; no existing method changes. Only `ScenarioCommunities` calls it, so it never runs without a scenario. `ScenarioOverlayUI.Panel` takes an optional parent.
- **Checks (2026-12-10):**
  - Compile: Roslyn, no errors (the owner's editor had the worktree open).
  - EditMode tests on the scratch copy: 73/73.
  - Headless (scratch only, `LookProbe.cs` with new `badges`, `click`, `convo`, `cover` and test-only `clear` commands; run `cora_sim/runs/phase7/badges_v2`, seed 5503, Day 4 Round 2):
    - Layer: `Canvas` child 1 of 33, after `BuildingUIOverlay`, before `VehicleUIOverlay`; 17 badges, each a raycast target with a button.
    - Under the round-result popup (`badges_v1`), the popup took the raycast, not the badge. After the test-only `clear` hid the popups, a UI raycast at Putnam Township's badge hit only the badge, and a click on it opened the panel on Lodging, task 97 "Putnam Township Relocation Request" (the newest of its 2 open tasks; 84 is Food's). The list scrolled to it (0.92).
    - Blink: row 97 #DE7F2D at 0.6 s, #A48A81 at 1.6 s, back to the selected blue #4C99FF after; the Food tab #E7852D, then #F1B581, then white.
    - Cover: with Otis's info panel open and the camera moved so Putnam's badge sat under it, the raycast order is `FacilityInfoPanel/FoodPacks` > `FacilityInfoPanel` > the badge; the frame shows the panel over it.
    - No exceptions.
  - Not checked headless: real mouse input, and the two game-log lines (the game log doesn't print to the Unity log).
  - No-scenario comparison not rerun: the new code runs only from `ScenarioCommunities`.

**Built facilities' overlay scales with the zoom (2026-12-10).** The owner found a built facility's overlay (its name above; "In Progress / N rounds left" or "Need Workers" below; the Workers and close buttons) too large, and fixed in size. It is a screen-space prefab (`BuildingUIOverlayPrefab`, a 100-unit frame, 130-unit texts, 16-point font) sized for today's fixed camera, where a kitchen is about 2.5 cells (378 px at 300 px per unit, ×2) at size 10: about 129 canvas units. On the scenario map a building is fitted to 0.9 cell and the camera zooms from 4 to 30.7, so the overlay was 2–10 times the building.
- **Rule** (scenario map only): `MapCameraController.OverlayScale` = closest zoom ÷ current zoom, between 0.65 and 1. At the closest zoom (4) a building is about as big on screen as on today's map (0.9 cell, about 115 canvas units), so the overlay keeps today's proportions there, and it shrinks with the map from there. 0.65 keeps the 16-point text readable (about 11 px at 1080 p). The overlay hides when zoomed out past the labels' threshold (8), like the building labels; the building's own sprites (construction bar, worker pips) still show its state, and clicking the building still works.
- **Change to today's script:** `BuildingUIOverlay.UpdateUIPosition` reads `MapCameraController.Active`. Without it (today's map) the scale is 1, the visibility test is unchanged, the offset is multiplied by exactly 1 and `localScale` isn't touched.
- **Checks (2026-12-10):** compile clean. Headless (scratch only, run `cora_sim/runs/phase7/overlay_v2`, a shelter built by the probe on site 112): the overlay frame is 141 px at zoom 4 (2854 × 1440 window), 94 at 6, 91 at 8 (the floor), hidden at 9 and at the fitted view (30.7). Frames `overlay_ortho4.png` … `overlay_fit.png`. No exceptions. `overlay_v1` was with a floor of 0.5, where the text at zoom 8 was too small to read.
- No-scenario comparison not rerun: the change is a no-op without `MapCameraController`, and the gym's build actions don't run (`ActionExecutor` is inactive), so no overlay exists in those runs anyway.

**Route search covers the whole road network (2026-12-11).** `PathfindingSystem`'s two A* searches (`FindPath`, and `FindFloodAwarePath`, which deliveries, vehicles, task estimates and the gym use) gave up after a fixed 1000 expanded cells. Cedar Rapids has 1,469 road cells; replayed on every round and every pair of its 342 delivery endpoints, every reachable pair fitted, but the worst (Day 1 Round 1, site w162762079 to block group 191130006001, a 96-cell route) needed 972. Failure looks exactly like a flood blocking the route ("no route available").
- **Rule:** once `MapConfigApplier.hasApplied` (the default layout, a remote map or a scenario; roads never change after), `PathfindingSystem.SearchCap` = the number of road cells, never below 1000 (`FitSearchCapToRoads`, logged as `[Pathfinding] search cap N: M road cells (...)`). A search expands each cell at most once, so it can always try every road it can reach. Maps with up to 1000 road cells keep 1000 (today's layout has 106 road cells, the Talos map 85), so they behave exactly as before.
- **Cost:** counting the roads takes 0.5–1.9 ms. On Cedar Rapids, 58,311 searches took 24.6 s with the new cap and 23.8 s with 1000 (about 3% more, all from searches with no route, which now explore their whole network); the slowest search was 11.8 ms against 10.2.
- **Checks (2026-12-11, scratch build only, probe `PathProbe.cs`):** after the map loaded, every pair of communities, motels, sites and buildings went through `FindFloodAwarePath` from the points `DeliverySystem` uses, and each result was compared with a breadth-first search over the same open roads; then one real community-to-motel delivery ran through `DeliverySystem.CreateDeliveryTask`.
  - default layout (map URL unreachable): cap 1000, 171 of 171 pairs found, delivery done in round 1;
  - Talos map: cap 1000, 120 of 120, delivery done in round 1;
  - Cedar Rapids: cap 1469, 57,970 of 57,970 reachable pairs found (also with 1000 on Day 1), a 101-cell delivery done on Day 2;
  - a test map with one 1,172-cell winding road: cap 1172, 6 of 6; with 1000, 4 of 6 reachable pairs reported no route. The vehicle got the full 1,172-cell route but can't finish it within the game: vehicles move at most one cell per frame, only while a round runs;
  - a "comb" test map (1,449 road cells; a 115-cell route around dead-end roads that point at the motel): cap 1449, 6 of 6; with 1000, 3 of 6 reported no route. The delivery that needs every one of the 1,449 expansions (a community to the motel, 128 cells) was made and done on Day 2.
  - No paths found where none exists, no invalid paths, no exceptions.

**Left out:**
- sites: 226 site icons still show at all zooms (the same clutter; the same rule could apply to them);
- route previews (two places) still pan without zooming;
- a list of affected communities in the HUD;
- the tile tooltip is still on the overlay canvas, so it draws over every panel and popup, though it hides while the pointer is over UI. (The round label moved under the panels on 2026-12-12.)
- vehicle overlays (`VehicleUIOverlay`) are screen-space at a fixed size too, and probably need the same scaling;
- motels sharing a cell pile their name labels on top of each other at close zoom (south of downtown: Red Roof Inn, Residence Inn, Home2 Suites …).

## Facts about the Cedar Rapids package

**Grid and time:**
- 69 × 59 tiles of 240 m, 4,071 in all. Today's map is 28 × 20 = 560 (cells −14…13 by −10…9, from the gym's `map_grid`).
- 336 hourly frames from 8 June 2008.
- Default window: Day 1 = 9 June, 8 days, 4 rounds of 6 hours.
- Flooded tiles: 31 at Day 1 Round 1, 348 at the crest (Day 5 Round 3), 142 at Day 8 Round 4.

**Objects:**
- 91 communities (census block groups, 40–4,175 people each).
- 226 candidate sites and 25 hotels, 233 of them 1 cell. On every site, kitchen and casework are only "unverified" uses; shelter is verified on the 85 schools. No site has a known capacity.
- 68 infrastructure sites, including Mercy Medical Center and St. Luke's Hospital.

**Events:**
- 36 events, 31 of them in the default window. 17 of these are NWS crest forecasts as issued.
- **Bridges:** `E02` closes the Edgewood Road bridge at step 48 (Day 2 Round 1). `E15` is a `closeBridge` with no resolved bridge, so it changes nothing. `E17` reopens 12 bridges at step 240, after the window ends.
- **Facility status:** 9 status effects. By Day 8 Round 4, 8 historical facilities (`H01`–`H08`) have one; for example, `H01` Mercy Medical Center is "closed".
- **Settings:** `vehicleMaxDepthM` is 0, so any flood blocks vehicles. Depth-class bounds are 0.5 and 1.5 m.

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
2. Filter the Console for `[Scenario]`. A good load prints one `Loaded '<id>' …` line with size, timings and hash, then a `Map applied …` line with the layer counts.
3. **Phase 2:** the whole map is fitted on screen, with none of today's buildings, trees, labels or side masks.
   - The scroll wheel zooms toward the cursor.
   - Dragging the map, or the arrow keys, pans it, and the view stops at the map's edges.
   - The Proceed button is greyed out, so the round can't advance (view-only until Phase 5). There are no sites to build on (they come in Phase 4).
4. **Phase 3, scheduled (the default):** a label above the bottom bar shows "Day 1, round 1 - 2008-06-09 00:00" and 31 flooded tiles.
   - Since Phase 5 the clock moves the label (the `[` / `]` stepper is gone). The flood grows to 348 tiles at Day 5 Round 3. From Day 2 Round 1 the label lists 19 closed road tiles (Ellis Boulevard), and from Day 3 Round 1 one closed road bridge (Edgewood Road; Day 2 before the date fix).
   - Hovering a tile shows its tooltip. The Edgewood Road bridge tile is game (15, 55).
5. **Phase 3, procedural:** add `"floodMode": "procedural"`. No flood or label appears, and the Console says `FloodSystem: Re-cached river tiles (181) …`.
6. **Phase 4:** the Console has an `Objects placed …` line: 91 communities, 226 sites, 25 motels.
   - Zoomed out, the icons sit on their cells with no labels. Zoom in (orthographic size 8 or closer) and community and motel names appear; pan away and back, and they come back.
   - Hovering a community tile lights up its area, and the tooltip gives its population. All Saints School, game (42, 39), says "site: shelter, kitchen, casework". Kirkwood Community College is tinted over its 47 cells, and its tooltip says "capacity 4x".
   - Clicking a site, without dragging, opens the build menu with all three types. Dragging the map from a site pans it and opens nothing.
   - With `"scenarioVerifiedUsesOnly": true`, a school offers only Shelter, and a place of worship offers nothing.
   - Opening a building works, and since Phase 5 its construction advances with the rounds.
7. **Phase 5:** Proceed runs rounds.
   - The Console prints one `[ScenarioClock] Day d round r …` line per round, and the round label follows the clock (the `[` / `]` keys no longer do anything).
   - Officer alerts appear when their event becomes known: the first forecast (E21) at Day 1 Round 2; Ellis Boulevard closed (E01) at Day 2 Round 1; the Edgewood Road bridge (E02) at Day 3 Round 1.
   - Each alert shows the event's title, description and time, and clicking Next closes it. On a day's first round the morning report comes first, then that day's events.
   - On Day 1, E21 and E22 pop up while the clock runs through the day.
   - One `Alert task has no messages` warning each morning is today's morning report, and harmless (see "Found in today's game").
   - Hovering a closed tile says "blocked (road closed)" or "(bridge closed)". An I-380 tile in flood says "pass (kept open)".
   - Three vehicles start on dry roads, at different places for different seeds.
   - Late in the game, expect pauses of several seconds at round and day changes (see "Performance on a scenario map").
8. **Phase 6:** the map looks like the visualizer's.
   - A few seconds after the map appears, the aerial photo shows under it, and the Console has `[ScenarioMap] Background photo … DXT1 with 11 mip levels; loaded in … ms`. The credit line sits at the bottom left, and the daily report covers it.
   - Today's grass, beige road and forest tiles are gone.
   - Game roads are dark lines and other roads thin grey ones. Streets inside river tiles are dotted, and the river has a white bank line.
   - Communities have purple boundaries, and the grid is faint.
   - From Day 3 Round 1 the Edgewood Road bridge (game (15, 55)) is red with a cross.
   - The flood is drawn in the three blue classes, under the roads.
   - Zooming keeps bank lines, boundaries and the grid thin.
   - In Play mode, `tileOpacity` on the `ScenarioMapStyle` component (on the `MapConfigApplier` object) changes how much the colours cover the photo.
   - Rename `Scenarios/cedar-rapids-2008.basemap` and the map is drawn opaque with no photo; the Console says `No background photo`.
9. **Phase 7:** communities are areas.
   - At Day 1 Round 1 only 6 communities have a marker, each with an orange outline; by Day 4 Round 1, 24. The others show only their purple boundary and no label.
   - Affected markers stay readable at the whole-map view; a badge beside each gives its open tasks.
   - A built facility's overlay (name, "In Progress …", Workers button) is today's size at the closest zoom and shrinks with the map down to about two thirds; zoomed out past the labels it hides. Today's map is unchanged.
   - Badges draw under every panel (facility info, conversation, task list, top and bottom bars) and over the map, facilities and building overlays. Clicking one opens the agent conversation panel on the officer with that community's newest open task, shows that task, and blinks the community's open tasks orange for 4 s (rows in the list, and the tabs of other officers holding some). Pressing a badge never starts a map drag. During the simulation, when the panel is locked, a click does nothing.
   - Moving the pointer outlines the community under it in white, and a short tooltip gives its name, residents, flooded tiles and open tasks. Hold Alt for the full tile tooltip.
   - Clicking anywhere in a community (not on an icon) opens its panel and outlines it in bold white: "Residents: …", "Flood: … of … tiles flooded" and its tasks. Clicking it again, or a site or vehicle, closes it. Dragging the map never opens a panel.
   - In a task, clicking the community's name zooms to it, outlines it in yellow for 2 s, then returns.
   - Names are place names, not "Block group …": for example the three Cedar Hills block groups on the west edge read "Cedar Hills North", "Cedar Hills West" and "Cedar Hills East". With Alt held, the tooltip adds the census name in brackets.

**No-scenario comparison (headless):** `cora_sim/runs/phase2/drive.py` (see "Phase 2 baseline"). Build with `HeadlessBuildScript.BuildWindowsRender`, strip `scenarioUrl` from the copy, then run `drive.py run` and `drive.py compare` against `cora_sim/runs/phase2/baseline_a`. To look at a scenario map headless, use `cora_sim/runs/phase2/view_scenario.py`.

**The Cedar Rapids package itself:** `real_flood_sim/scenarios/cedar-rapids-2008/out/package/cedar-rapids-2008.scenario.json`. The committed copy is that file as built on 2026-11-23 (SHA-256 `e21c06e6…`). After rebuilding it, copy it into `Assets/StreamingAssets/Scenarios/`, run the tests and commit it.

**Its background photo (Phase 6):** the committed folder was baked on 2026-11-22. The game refuses a photo whose grid or bounds don't match the package, so rebake it if a rebuilt package changes them, and commit the folder. Run this from `ARC_Game_New`. It downloads 340 tiles once (about 15 s) and writes `Scenarios/cedar-rapids-2008.basemap/`:

```
.venv\Scripts\python.exe tools/bake_scenario_basemap.py Assets/StreamingAssets/Scenarios/cedar-rapids-2008.scenario.json ^
  --tiles "https://tiles.arcgis.com/tiles/i14SLLmXo7Hn9vNc/arcgis/rest/services/Imagery2008/MapServer/tile/{z}/{y}/{x}" ^
  --name "2008 aerial photos, normal river level" ^
  --attribution "Aerial photos: Linn County, Iowa GIS, 2008 imagery. Not for sale or resale."
```

The tile address and credit are the `photos2008` entry in `real_flood_sim/scenarios/cedar-rapids-2008/scenario.json` (`visualizer.basemaps`).
