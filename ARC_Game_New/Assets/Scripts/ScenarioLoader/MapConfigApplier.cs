using System.Collections;
using System.Collections.Generic;
using Cora.Scenario;
using UnityEngine;
using UnityEngine.Tilemaps;

public class MapConfigApplier : MonoBehaviour
{
    [Header("Grid → World Mapping")]
    [Tooltip("World centre of cell (0, 0) for instructor maps (the fixed layout). MainScene sets (-13.5, -9.5).")]
    public Vector3 gridOrigin    = new Vector3(-14.5f, -9.5f, 0f);
    public float   cellWorldSize = 1f;

    /// <summary>The layout of the map being applied, set at the start of <see cref="ApplyConfig"/>
    /// or <see cref="ApplyScenario"/>. Null until a map is applied (the default scene layout has none).</summary>
    public MapGrid Layout { get; private set; }

    /// <summary>The scenario map's layers when the applied map came from a scenario package,
    /// else null. BridgeTilemapVisualizer draws its bridges from them.</summary>
    public ScenarioMapLayers ScenarioLayers { get; private set; }

    [Header("Road Tilemap")]
    public Tilemap  roadTilemap;
    public TileBase roadTile;

    [Header("Ground Tilemap")]
    public Tilemap  groundTilemap;
    public TileBase landTile;
    public TileBase riverTile;

    [Header("Blocking Tilemap")]
    public Tilemap  blockingTilemap;
    public TileBase blockingTile;

    [Header("Parents to Clear on Config Load")]
    public Transform treesParent;
    public Transform prebuiltParent;

    [Header("Prefabs")]
    public GameObject communityPrefab;
    public GameObject motelPrefab;
    public GameObject abandonedSitePrefab;
    public GameObject vehiclePrefab;
    public GameObject forestPrefab;

    [Header("Building Labels")]
    public Transform  labelContainer;
    public GameObject buildingLabelPrefab;

    [Header("Debug")]
    public bool showDebugInfo = true;

    static readonly string[] CommunityNames =
    {
        "Trinity", "Amherst", "Charleston", "Riverside", "Oakdale",
        "Maplewood", "Fairview", "Westbrook", "Lakewood", "Pinecrest"
    };
    const int MaxCommunities = 10;

    static readonly string[] TodaysMapDecor = { "DefaultBuildingsLabel", "GameTopMask_Left", "GameTopMask_Right" };

    public bool hasApplied = false;

    IEnumerator Start()
    {
        // A configured scenario package downloads alongside the map config: wait for both.
        // GameConfigLoader starts the scenario load before it marks the map config loaded, and
        // with no scenario ScenarioLoader.IsDone is already true, so this waits exactly as before.
        yield return new WaitUntil(() =>
            GameConfigLoader.Instance != null &&
            GameConfigLoader.Instance.IsMapConfigLoaded() &&
            ScenarioLoader.IsDone);

        if (ScenarioLoader.Status == ScenarioLoader.StatusLoaded && ScenarioLoader.Data != null)
        {
            // The map config URL defaults to the lab server's (serialized in MainScene) when
            // config.json leaves mapConfigUrl empty, so both are usually loaded.
            if (GameConfigLoader.Instance.HasServerMapConfig())
                Debug.Log("MapConfigApplier: a map config was also loaded; the scenario map is used instead.");
            ApplyScenario(ScenarioLoader.Data);
            hasApplied = true;
            yield break;
        }

        if (!GameConfigLoader.Instance.HasServerMapConfig())
        {
            if (showDebugInfo)
                Debug.Log("MapConfigApplier: No server config — keeping default scene layout.");
            hasApplied = true;
            yield break;
        }

        MapConfig cfg = GameConfigLoader.Instance.GetMapConfig();
        ApplyConfig(cfg);
        hasApplied = true;
    }

    public void ApplyConfig(MapConfig cfg)
    {
        // Instructor maps keep today's fixed placement whatever their size.
        Layout = MapGrid.Fixed(cfg.gridWidth, cfg.gridHeight, gridOrigin, cellWorldSize);
        if (showDebugInfo) Debug.Log($"MapConfigApplier: layout {Layout}");

        ApplyTileLayers(cfg);
        ApplyForests(cfg);
        ApplyPrebuiltObjects(cfg);
        ApplyParameters(cfg);

        // Refresh FloodSystem river tile cache to match the new ground tilemap
        if (FloodSystem.Instance != null)
            FloodSystem.Instance.ReinitializeAfterMapApplied();
        else
            Debug.LogWarning("MapConfigApplier: FloodSystem.Instance not found — flood river cache not refreshed.");
    }

    /// <summary>
    /// Paints a scenario package's map, centred, through the same tile painting as instructor maps.
    /// Today's trees, communities, motel, sites and vehicles are cleared. The package's
    /// communities, sites and hotels are placed (Phase 4), and vehicles at random on dry roads
    /// (Phase 5). No parameters are applied. The flood follows config.json floodMode (Phase 3), the
    /// rounds follow the package through ScenarioClock (Phase 5), and a hover inspector describes
    /// each tile. The painted tiles stay for the game's rules, but the map is drawn as the
    /// real_flood_sim visualizer draws it, over a background photo if one was baked (Phase 6).
    /// </summary>
    public void ApplyScenario(ScenarioData data)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        MapConfig cfg = ScenarioMapConfig.Build(data, out ScenarioMapLayers layers);
        ScenarioLayers = layers;
        Layout = MapGrid.Centred(cfg.gridWidth, cfg.gridHeight, cellWorldSize);
        var rules = new ScenarioRules(data);

        ApplyTileLayers(cfg);
        ClearTodaysObjects();
        ApplyScenarioObjects(data);
        ApplyScenarioVehicles(cfg, rules);

        // Fit, zoom and pan exist only on a scenario map; today's camera is left alone.
        Camera cam = Camera.main;
        if (cam != null)
        {
            if (!cam.TryGetComponent(out MapCameraController mapCamera))
                mapCamera = cam.gameObject.AddComponent<MapCameraController>();
            mapCamera.Init(Layout.WorldRect);
        }
        else
            Debug.LogWarning("MapConfigApplier: no main camera — the scenario map can't be fitted.");

        // Flood (Phase 3). Scheduled: the package's depth per round, drawn by ScenarioMapStyle,
        // and in FloodSystem (Phase 5). Procedural: today's random flood, reset to spread from the
        // package's river; until now it held the scene's own 28 x 20 river cells.
        bool procedural = GameConfigLoader.ScenarioFloodMode == GameConfigLoader.FloodModeProcedural;

        // The map drawn as the real_flood_sim visualizer draws it, over the background photo (Phase 6),
        // and communities as areas with a state, clicked anywhere in their area (Phase 7).
        var style = gameObject.AddComponent<ScenarioMapStyle>();
        style.Init(rules, this, !procedural);
        gameObject.AddComponent<ScenarioCommunities>().Init(data, this, Placement);

        ScenarioFloodView floodView = null;
        if (procedural)
        {
            if (FloodSystem.Instance != null)
            {
                FloodSystem.Instance.ReinitializeAfterMapApplied();
                FloodSystem.Instance.ResetFloodToRivers();
            }
            Debug.Log("[Scenario] Flood mode: procedural — today's random flood from the package's river.");
        }
        else
        {
            floodView = gameObject.AddComponent<ScenarioFloodView>();
            floodView.Init(rules);
        }

        // Rounds follow the package (Phase 5): flood, closures, events and community tasks.
        gameObject.AddComponent<ScenarioClock>().Init(rules, this, floodView, style, Placement, procedural);
        gameObject.AddComponent<ScenarioTileInspector>().Init(data, this, floodView, Placement);

        Debug.Log($"[Scenario] Map applied in {clock.ElapsedMilliseconds} ms: {layers}; layout {Layout}");
    }

    /// <summary>Removes the scene's trees, communities, motel, sites and vehicles, hides the
    /// labels and masks made for today's map, and clears the registrations. Registers empty lists directly: Destroy takes
    /// effect at the end of the frame, so a FindObjectsOfType here would still return the
    /// objects being removed.</summary>
    void ClearTodaysObjects()
    {
        if (treesParent != null) ClearChildren(treesParent);
        if (prebuiltParent != null) ClearChildren(prebuiltParent);

        // Scene objects made for today's 28 x 20 map: four building labels (static UI text with
        // no target) and two black masks covering the world just left and right of it, which
        // the fixed camera shows at 16:9. On another map they would sit over the wrong places.
        foreach (string name in TodaysMapDecor)
        {
            var go = GameObject.Find(name);
            if (go != null) go.SetActive(false);
        }

        var mapSystem = FindObjectOfType<MapSystem>();
        if (mapSystem != null) mapSystem.SetAbandonedSites(new List<AbandonedSite>());
        if (DeliverySystem.Instance != null) DeliverySystem.Instance.availableVehicles.Clear();
    }

    /// <summary>The scenario's placed communities, sites and motels, else null.</summary>
    public ScenarioPlacement Placement { get; private set; }

    /// <summary>Footprint tints, light enough to show the ground: sites sand, motels lilac.</summary>
    static readonly Color SiteFootprint = ScenarioMapOverlay.Hex("#e0c070", 0.45f);
    static readonly Color MotelFootprint = ScenarioMapOverlay.Hex("#c39bd3", 0.45f);
    /// <summary>An object's sprite fills this share of its cell (or of its slot, when several share it).</summary>
    const float ObjectCellFraction = 0.9f;
    /// <summary>Footprint tilemap order on the Map layer (Phase 6): over the terrain colours, below
    /// water, the flood, roads and bridges.</summary>
    const int FootprintOrder = ScenarioMapStyle.FootprintOrder;

    /// <summary>
    /// Places the package's communities, sites and motels (Phase 4) from <see cref="ScenarioPlacement"/>:
    /// today's prefabs on each anchor cell, sprites fitted to the cell, split into a grid where
    /// several share it. Communities get their package population, motels and buildings opened on
    /// sites today's capacities times the footprint multiplier, and each RoadConnection the
    /// package's access cell. Footprints are tinted on their own tilemap.
    /// </summary>
    void ApplyScenarioObjects(ScenarioData data)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Placement = ScenarioPlacement.Build(data, GameConfigLoader.ScenarioVerifiedUsesOnly);
        foreach (string problem in Placement.Problems) Debug.LogWarning($"[Scenario] {problem}");

        Transform parent = prebuiltParent != null ? prebuiltParent : transform;
        var sites = new List<AbandonedSite>();
        int offRoadAccess = 0, missingPrefab = 0;
        foreach (var p in Placement.All)
        {
            GameObject prefab = p.Kind == PlacedKind.Community ? communityPrefab
                              : p.Kind == PlacedKind.Site ? abandonedSitePrefab
                              : motelPrefab;
            if (prefab == null) { missingPrefab++; continue; }

            int n = Mathf.CeilToInt(Mathf.Sqrt(p.SlotCount));
            Vector3 slot = new Vector3((p.Slot % n + 0.5f) / n - 0.5f, 0.5f - (p.Slot / n + 0.5f) / n, 0f) * cellWorldSize;
            GameObject go = Instantiate(prefab, GridToWorld(p.Anchor.x, p.Anchor.y) + slot, Quaternion.identity, parent);
            float fit = cellWorldSize * ObjectCellFraction / n;
            ScenarioFacility.FitSprites(go, fit);

            var pb = go.GetComponent<PrebuiltBuilding>();
            switch (p.Kind)
            {
                case PlacedKind.Community:
                    go.name = p.Name;
                    SetPopulation(go.GetComponent<BuildingResourceStorage>(), p.Population);
                    break;
                case PlacedKind.Motel:
                    go.name = p.Name;
                    ScenarioFacility.MultiplyCapacities(go.GetComponent<BuildingResourceStorage>(), p.CapacityMultiplier);
                    break;
                default:
                    go.name = $"AbandonedSite_{p.Index}";
                    var site = go.GetComponent<AbandonedSite>();
                    if (site != null) { site.Initialize(p.Index); sites.Add(site); }
                    break;
            }
            if (pb != null)
            {
                pb.SetBuildingId(p.Index);
                pb.SetBuildingName(p.Name);
                CreateLabel(go.transform, p.Name);
            }

            Vector3Int access = roadTilemap.WorldToCell(GridToWorld(p.Access.x, p.Access.y));
            if (!roadTilemap.HasTile(access)) offRoadAccess++;
            go.AddComponent<ScenarioFacility>().Init(p, fit, access);
        }

        var mapSystem = FindObjectOfType<MapSystem>();
        if (mapSystem != null) mapSystem.SetAbandonedSites(sites);
        else Debug.LogWarning("MapConfigApplier: MapSystem not found — the scenario's sites can't be built on.");

        PaintFootprints();
        if (missingPrefab > 0) Debug.LogWarning($"[Scenario] {missingPrefab} objects not placed: a prefab isn't assigned.");
        Debug.Log($"[Scenario] Objects placed in {clock.ElapsedMilliseconds} ms: {Placement}; " +
                  $"{offRoadAccess} access cells off the game roads (nearest road used)");
    }

    /// <summary>Sets a community's population, capacity and starting count alike. Call before the
    /// storage's Start, which reads them.</summary>
    static void SetPopulation(BuildingResourceStorage storage, int people)
    {
        if (storage == null) return;
        var cap = storage.resourceCapacities.Find(c => c.resourceType == ResourceType.Population);
        if (cap == null) storage.resourceCapacities.Add(cap = new ResourceCapacity { resourceType = ResourceType.Population });
        cap.maxCapacity = people;
        var start = storage.startingResources.Find(r => r.type == ResourceType.Population);
        if (start == null) storage.startingResources.Add(start = new ResourceAmount { type = ResourceType.Population });
        start.amount = people;
    }

    /// <summary>
    /// The package has no vehicles, so a scenario map places config.json scenarioVehicleCount of
    /// them (today's 3 by default) on road cells drawn at random from the whole map (Phase 5): never
    /// a bridge or water cell, nor one flooded or closed in the first round. The draw uses its own
    /// generator, seeded from the episode seed, so the game's own random draws don't change.
    /// </summary>
    void ApplyScenarioVehicles(MapConfig cfg, ScenarioRules rules)
    {
        if (vehiclePrefab == null)
        {
            Debug.LogWarning("[Scenario] vehiclePrefab not assigned — no vehicles placed.");
            return;
        }
        var data = rules.Data;
        var first = rules.Round(1, 1);
        var cells = new List<Vector2Int>();
        for (int y = 0; y < data.Height; y++)
        for (int x = 0; x < data.Width; x++)
        {
            var t = data.Tile(x, y);
            if (!cfg.GetRoad(x, y) || t.permanentWater || (t.bridgeIds != null && t.bridgeIds.Length > 0)) continue;
            var s = first.Tile(x, y);
            if (s.Flooded || s.RoadClosed) continue;
            cells.Add(new Vector2Int(x, y));
        }

        int want = GameConfigLoader.ScenarioVehicleCount;
        int seed = unchecked(EpisodeSeed.Seed * 1000003 + 0x56E1);
        var rng = new System.Random(seed);
        var spawned = new List<Vehicle>();
        var placed = new List<string>();
        for (int i = 0; i < want && i < cells.Count; i++)
        {
            int j = i + rng.Next(cells.Count - i);   // partial Fisher-Yates: distinct cells
            (cells[i], cells[j]) = (cells[j], cells[i]);
            Vector2Int c = cells[i];

            GameObject go = Instantiate(vehiclePrefab, GridToWorld(c.x, c.y), Quaternion.identity,
                prebuiltParent != null ? prebuiltParent : transform);
            go.name = $"Vehicle_{i + 1}";
            var pb = go.GetComponent<PrebuiltBuilding>();
            if (pb != null)
            {
                pb.SetBuildingId(i + 1);
                pb.SetBuildingName($"Vehicle {i + 1}");
            }
            var v = go.GetComponent<Vehicle>();
            if (v == null) continue;
            v.vehicleId = i + 1;
            v.vehicleName = $"Vehicle {i + 1}";
            // Facing along the road, as SpawnVehicle does on instructor maps.
            bool vertical = cfg.GetRoad(c.x, c.y + 1) || cfg.GetRoad(c.x, c.y - 1);
            bool horizontal = cfg.GetRoad(c.x - 1, c.y) || cfg.GetRoad(c.x + 1, c.y);
            if (vertical && !horizontal)
                go.transform.rotation = Quaternion.AngleAxis(v.defaultAngle + 90f, Vector3.forward);
            spawned.Add(v);
            placed.Add($"({c.x}, {c.y})");
        }
        ReregisterVehicles(spawned);
        if (spawned.Count < want)
            Debug.LogWarning($"[Scenario] Only {spawned.Count} of {want} vehicles placed: {cells.Count} dry road cells.");
        Debug.Log($"[Scenario] Vehicles: {spawned.Count} at {string.Join(", ", placed)} " +
                  $"(random among {cells.Count} dry road cells, seed {seed} from episode seed {EpisodeSeed.Seed})");
    }

    void PaintFootprints()
    {
        var map = ScenarioMapOverlay.Create("ScenarioFootprints", groundTilemap, FootprintOrder);
        var cells = new List<Vector3Int>();
        var colours = new List<Color>();
        foreach (var p in Placement.All)
        {
            if (p.Kind == PlacedKind.Community) continue;
            foreach (var c in p.Cells)
            {
                cells.Add(map.WorldToCell(GridToWorld(c.x, c.y)));
                colours.Add(p.Kind == PlacedKind.Motel ? MotelFootprint : SiteFootprint);
            }
        }
        ScenarioMapOverlay.Fill(map, cells.ToArray(), ScenarioMapOverlay.SolidTile(), colours.ToArray());
    }

    void ApplyTileLayers(MapConfig cfg)
    {
        ApplyGroundTilemap(cfg);
        ApplyBlockingTilemap(cfg);
        ApplyRoadTilemap(cfg);
    }

    void ApplyGroundTilemap(MapConfig cfg)
    {
        if (groundTilemap == null) return;
        groundTilemap.ClearAllTiles();

        PaintLayer(groundTilemap, cfg, (x, y) =>
            cfg.GetRiver(x, y) && riverTile != null ? riverTile :
            cfg.GetLand(x, y) && landTile != null ? landTile : null);

        if (showDebugInfo) Debug.Log("MapConfigApplier: Ground tilemap applied.");
    }

    void ApplyBlockingTilemap(MapConfig cfg)
    {
        if (blockingTilemap == null || blockingTile == null) return;
        blockingTilemap.ClearAllTiles();

        PaintLayer(blockingTilemap, cfg, (x, y) => cfg.GetBlocking(x, y) ? blockingTile : null);

        if (showDebugInfo) Debug.Log("MapConfigApplier: Blocking tilemap applied.");
    }

    void ApplyRoadTilemap(MapConfig cfg)
    {
        if (roadTilemap == null || roadTile == null)
        {
            Debug.LogWarning("MapConfigApplier: roadTilemap or roadTile not assigned — skipping roads.");
            return;
        }

        roadTilemap.ClearAllTiles();

        PaintLayer(roadTilemap, cfg, (x, y) => cfg.GetRoad(x, y) ? roadTile : null);

        var rtm = FindObjectOfType<RoadTilemapManager>();
        if (rtm != null) rtm.RefreshRoadCache();

        if (showDebugInfo) Debug.Log("MapConfigApplier: Road tilemap applied.");
    }

    /// <summary>Sets every map cell for which <paramref name="tileAt"/> returns a tile, in one
    /// SetTiles call: the same tiles in the same cells as one SetTile per cell, without a
    /// tilemap refresh per call (4,071 cells on the Cedar Rapids map).</summary>
    void PaintLayer(Tilemap map, MapConfig cfg, System.Func<int, int, TileBase> tileAt)
    {
        var cells = new List<Vector3Int>(cfg.gridWidth * cfg.gridHeight);
        var tiles = new List<TileBase>(cells.Capacity);
        for (int y = 0; y < cfg.gridHeight; y++)
        for (int x = 0; x < cfg.gridWidth;  x++)
        {
            TileBase tile = tileAt(x, y);
            if (tile == null) continue;
            cells.Add(map.WorldToCell(GridToWorld(x, y)));
            tiles.Add(tile);
        }
        map.SetTiles(cells.ToArray(), tiles.ToArray());
    }

    void ApplyForests(MapConfig cfg)
    {
        if (treesParent != null)
            ClearChildren(treesParent);

        if (forestPrefab == null)
        {
            Debug.LogWarning("MapConfigApplier: forestPrefab not assigned — skipping forest placement.");
            return;
        }

        int count = 0;
        foreach (var obj in cfg.objects)
        {
            if (obj.type != PlacedObjectType.Forest) continue;

            Vector3 pos = FootprintCentre(obj);
            GameObject go = Instantiate(forestPrefab, pos, Quaternion.identity,
                treesParent != null ? treesParent : transform);
            go.name = $"Forest_{count}";
            count++;
        }

        if (showDebugInfo) Debug.Log($"MapConfigApplier: Spawned {count} forests.");
    }

    void ApplyPrebuiltObjects(MapConfig cfg)
    {
        if (prebuiltParent != null)
            ClearChildren(prebuiltParent);

        int communityIndex = 0;
        int abandonedIndex = 0;
        int vehicleIndex   = 0;
        var spawnedVehicles = new List<Vehicle>();

        foreach (var obj in cfg.objects)
        {
            Vector3 pos = FootprintCentre(obj);

            switch (obj.type)
            {
                case PlacedObjectType.Community:
                    SpawnCommunity(pos, ref communityIndex);
                    break;

                case PlacedObjectType.Motel:
                    SpawnMotel(pos);
                    break;

                case PlacedObjectType.AbandonedSite:
                    SpawnAbandonedSite(pos, abandonedIndex);
                    abandonedIndex++;
                    break;

                case PlacedObjectType.Vehicle:
                    SpawnVehicle(pos, vehicleIndex, spawnedVehicles, obj.gridX, obj.gridY, cfg);
                    vehicleIndex++;
                    break;

                case PlacedObjectType.Forest:
                    break;
            }
        }

        if (showDebugInfo)
            Debug.Log($"MapConfigApplier: Spawned {communityIndex} communities, " +
                      $"1 motel (if placed), {abandonedIndex} abandoned sites, " +
                      $"{vehicleIndex} vehicles.");

        ReregisterAbandonedSites();
        ReregisterVehicles(spawnedVehicles);
    }

    void SpawnCommunity(Vector3 pos, ref int index)
    {
        if (index >= MaxCommunities)
        {
            Debug.LogWarning($"MapConfigApplier: Community limit ({MaxCommunities}) reached — skipping.");
            return;
        }

        if (communityPrefab == null)
        {
            Debug.LogWarning("MapConfigApplier: communityPrefab not assigned.");
            return;
        }

        string communityName = $"Community {CommunityNames[index]}";

        GameObject go = Instantiate(communityPrefab, pos, Quaternion.identity,
            prebuiltParent != null ? prebuiltParent : transform);
        go.name = communityName;

        var pb = go.GetComponent<PrebuiltBuilding>();
        if (pb != null)
        {
            pb.SetBuildingId(index);
            pb.SetBuildingName(communityName);
        }

        CreateLabel(go.transform, communityName);
        index++;
    }

    void SpawnMotel(Vector3 pos)
    {
        if (motelPrefab == null)
        {
            Debug.LogWarning("MapConfigApplier: motelPrefab not assigned.");
            return;
        }

        GameObject go = Instantiate(motelPrefab, pos, Quaternion.identity,
            prebuiltParent != null ? prebuiltParent : transform);
        go.name = "Motel";

        var pb = go.GetComponent<PrebuiltBuilding>();
        if (pb != null) pb.SetBuildingName("Motel");

        CreateLabel(go.transform, "Motel");
    }

    void SpawnAbandonedSite(Vector3 pos, int index)
    {
        if (abandonedSitePrefab == null)
        {
            Debug.LogWarning("MapConfigApplier: abandonedSitePrefab not assigned.");
            return;
        }

        GameObject go = Instantiate(abandonedSitePrefab, pos, Quaternion.identity,
            prebuiltParent != null ? prebuiltParent : transform);
        go.name = $"AbandonedSite_{index}";

        var site = go.GetComponent<AbandonedSite>();
        if (site != null) site.Initialize(index);
    }

    void SpawnVehicle(Vector3 pos, int index, List<Vehicle> spawnedVehicles, int gridX, int gridY, MapConfig cfg)
    {
        if (vehiclePrefab == null)
        {
            Debug.LogWarning("MapConfigApplier: vehiclePrefab not assigned.");
            return;
        }

        Vector3 vehiclePos = pos + new Vector3(0f, -0.5f, 0f);

        GameObject go = Instantiate(vehiclePrefab, vehiclePos, Quaternion.identity,
            prebuiltParent != null ? prebuiltParent : transform);

        go.name = $"Vehicle_{index + 1}";

        var pb = go.GetComponent<PrebuiltBuilding>();
        if (pb != null)
        {
            pb.SetBuildingId(index + 1);
            pb.SetBuildingName($"Vehicle {index + 1}");
        }

        var v = go.GetComponent<Vehicle>();
        if (v != null)
        {
            v.vehicleId   = index + 1;
            v.vehicleName = $"Vehicle {index + 1}";

            bool hasVertical   = cfg.GetRoad(gridX, gridY + 1) || cfg.GetRoad(gridX, gridY - 1);
            bool hasHorizontal = cfg.GetRoad(gridX - 1, gridY) || cfg.GetRoad(gridX + 1, gridY);
            if (hasVertical && !hasHorizontal)
            {
                go.transform.rotation = Quaternion.AngleAxis(v.defaultAngle + 90f, Vector3.forward);
                go.transform.position += new Vector3(-0.5f, 0f, 0f);
            }

            spawnedVehicles.Add(v);
        }
    }

    void ReregisterAbandonedSites()
    {
        var mapSystem = FindObjectOfType<MapSystem>();
        if (mapSystem == null)
        {
            Debug.LogWarning("MapConfigApplier: MapSystem not found — AbandonedSites not registered.");
            return;
        }

        var sites = new List<AbandonedSite>();
        AbandonedSite[] all = FindObjectsOfType<AbandonedSite>();
        foreach (var s in all) sites.Add(s);

        mapSystem.SetAbandonedSites(sites);

        if (showDebugInfo)
            Debug.Log($"MapConfigApplier: Re-registered {sites.Count} AbandonedSites with MapSystem.");
    }

    void ReregisterVehicles(List<Vehicle> vehicles)
    {
        var deliverySystem = DeliverySystem.Instance;
        if (deliverySystem == null)
        {
            Debug.LogWarning("MapConfigApplier: DeliverySystem not found — vehicles not registered.");
            return;
        }

        deliverySystem.availableVehicles.Clear();

        foreach (var v in vehicles)
            deliverySystem.AddVehicle(v);

        if (showDebugInfo)
            Debug.Log($"MapConfigApplier: Registered {vehicles.Count} vehicles with DeliverySystem.");
    }

    static void ApplyParameters(MapConfig cfg)
    {
        if (cfg.parameters == null) return;

        var loader = GameConfigLoader.Instance;
        if (loader == null) return;

        loader.loadedInitialBudget       = cfg.parameters.initialBudget;
        // Initial satisfaction is intentionally never applied from instructor config —
        // it always starts at 0 (see GameConfigLoader.GetInitialSatisfaction).
    }

    void CreateLabel(Transform buildingTransform, string text)
    {
        if (buildingLabelPrefab == null || labelContainer == null)
        {
            if (showDebugInfo)
                Debug.LogWarning($"MapConfigApplier: Cannot create label '{text}' — " +
                    $"buildingLabelPrefab={(buildingLabelPrefab == null ? "NULL" : "ok")}, " +
                    $"labelContainer={(labelContainer == null ? "NULL" : "ok")}");
            return;
        }

        GameObject label = Instantiate(buildingLabelPrefab, labelContainer);
        label.name = $"Label_{text}";

        var lbl = label.GetComponent<PlacedBuildingLabel>();
        if (lbl != null)
        {
            lbl.target = buildingTransform;
            lbl.SetText(text);
        }
    }

    Vector3 FootprintCentre(PlacedObjectData obj)
    {
        Vector3 origin = GridToWorld(obj.gridX, obj.gridY);
        return origin + new Vector3(
            obj.width  * cellWorldSize * 0.5f,
            obj.height * cellWorldSize * 0.5f,
            0f);
    }

    static void ClearChildren(Transform parent)
    {
        for (int i = parent.childCount - 1; i >= 0; i--)
            Destroy(parent.GetChild(i).gameObject);
    }

    /// <summary>World centre of map cell (gx, gy).</summary>
    public Vector3 GridToWorld(int gx, int gy) => RequireGrid().CellCentre(gx, gy);

    /// <summary>The map cell holding a world point. Before MapGrid this floored from the cell
    /// centre, so the west and south halves of a cell went to the neighbour; nothing called it.</summary>
    public Vector2Int WorldToGrid(Vector3 world) => RequireGrid().CellAt(world);

    MapGrid RequireGrid() => Layout ?? throw new System.InvalidOperationException(
        "MapConfigApplier: no map has been applied, so there is no grid");
}
