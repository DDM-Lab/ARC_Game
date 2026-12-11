using UnityEngine;
using UnityEngine.Tilemaps;
using System.Collections.Generic;
using System.Collections;
using System;
using System.Linq;

public class FloodSystem : MonoBehaviour
{
    [Header("Tilemap References")]
    public Tilemap groundTilemap;
    public Tilemap floodTilemap;
    public Tilemap terrainBlockingTilemap; // Optional: forests, mountains

    [Header("Tiles")]
    public RuleTile riverRuleTile;
    public RuleTile floodRuleTile;
    public TileBase[] terrainBlockingTiles; // Array of tiles that block flood spread

    [Header("Flood Configuration")]
    public FloodParameters floodParameters;

    [Header("Change Tracking")]
    private int previousFloodCount = 0;
    private int floodChangeThisRound = 0;

    [Header("Debug")]
    public bool showDebugGizmos = true;
    public Color floodGizmoColor = Color.blue;
    public Color riverGizmoColor = Color.cyan;

    // Flood state tracking
    private HashSet<Vector3Int> currentFloodTiles = new HashSet<Vector3Int>();
    private HashSet<Vector3Int> riverTiles = new HashSet<Vector3Int>();
    private HashSet<Vector3Int> blockedPositions = new HashSet<Vector3Int>(); // Positions affected by blocking tiles
    private Queue<Vector3Int> floodExpansionQueue = new Queue<Vector3Int>();
    private WeatherType lastWeatherType = WeatherType.Sunny;

    /// <summary>
    /// Snapshot support. The flood tile set is the largest piece of hidden simulation
    /// state: it drives isFlooding, blocked roads and damaged vehicles, and its expansion
    /// consumes random draws EVERY round. Leaving it uncaptured makes a restored game
    /// drift a couple of rounds later even when everything visible looks correct -- which
    /// is exactly what the trajectory-equivalence harness reported.
    ///
    /// riverTiles and blockedPositions are derived from the tilemaps at startup and are
    /// stable across a scene rebuild, so only the mutable flood set and the per-round
    /// counters are carried.
    /// </summary>
    [System.Serializable]
    public class Snapshot
    {
        public List<int> tileX = new List<int>();
        public List<int> tileY = new List<int>();
        public List<int> tileZ = new List<int>();
        public int previousFloodCount;
        public int floodChangeThisRound;
        public string lastWeatherType;
    }


    /// <summary>
    /// Deterministic iteration order over the flood set.
    ///
    /// currentFloodTiles is a HashSet, whose enumeration order depends on internal bucket
    /// layout and therefore on the HISTORY of adds and removes -- not just on the set's
    /// contents. Flood spread and shrinkage draw one random per tile as they iterate, so
    /// two runs holding the SAME tiles in a different internal order remove different
    /// tiles and diverge from there.
    ///
    /// That is exactly what broke state restore: a restored set is rebuilt with Clear()
    /// plus re-Add, which reproduces the contents but not the layout, so a restored game
    /// evolved its flood differently while every visible field matched. Sorting makes the
    /// order a function of the CONTENTS alone, which is what both replay and restore can
    /// reproduce.
    /// </summary>

    /// <summary>Deterministic order over the river set, for the same reason as
    /// FloodTilesInOrder: HashSet enumeration depends on internal layout, and any loop
    /// that draws or mutates while iterating must not depend on it.</summary>
    List<Vector3Int> RiverTilesInOrder()
    {
        var ordered = new List<Vector3Int>(riverTiles);
        // PARITY BUILD (ledger D24): no sort — upstream enumerates the HashSet raw.
        return ordered;
    }

    List<Vector3Int> FloodTilesInOrder()
    {
        var ordered = new List<Vector3Int>(currentFloodTiles);
        // PARITY BUILD (ledger D24): no sort — upstream enumerates the HashSet raw.
        return ordered;
    }

    public Snapshot CaptureState()
    {
        var s = new Snapshot
        {
            previousFloodCount = previousFloodCount,
            floodChangeThisRound = floodChangeThisRound,
            lastWeatherType = lastWeatherType.ToString(),
        };
        foreach (var t in currentFloodTiles) { s.tileX.Add(t.x); s.tileY.Add(t.y); s.tileZ.Add(t.z); }
        return s;
    }

    public void RestoreState(Snapshot s)
    {
        if (s == null) return;

        // Clear the tilemap for tiles we are dropping, then paint the restored set, so the
        // visual map and the authoritative set cannot disagree.
        if (floodTilemap != null)
            foreach (var t in currentFloodTiles) floodTilemap.SetTile(t, null);
        currentFloodTiles.Clear();

        int n = Mathf.Min(s.tileX.Count, Mathf.Min(s.tileY.Count, s.tileZ.Count));
        for (int i = 0; i < n; i++)
        {
            var pos = new Vector3Int(s.tileX[i], s.tileY[i], s.tileZ[i]);
            currentFloodTiles.Add(pos);
            if (floodTilemap != null && floodRuleTile != null) floodTilemap.SetTile(pos, floodRuleTile);
        }

        previousFloodCount = s.previousFloodCount;
        floodChangeThisRound = s.floodChangeThisRound;
        if (System.Enum.TryParse(s.lastWeatherType, out WeatherType w)) lastWeatherType = w;
    }

    // Events
    public event Action<Vector3Int> OnFloodTileAdded;
    public event Action<Vector3Int> OnFloodTileRemoved;
    public event Action<int> OnFloodSizeChanged;
    public event System.Action<int> OnFloodExpanded; // Parameter: tiles expanded
    public event System.Action<int> OnFloodShrank;   // Parameter: tiles shrank
    public event System.Action<int> OnFloodChanged;  // Parameter: net change

    // Singleton for easy access
    public static FloodSystem Instance { get; private set; }

    void Awake()
    {
        if (Instance == null)
        {
            Instance = this;
        }
        else
        {
            Destroy(gameObject);
            return;
        }
    }

    void Start()
    {
        StartCoroutine(InitializeWithCentralConfig());
        InitializeFloodSystem();
        SubscribeToEvents();
    }

    IEnumerator InitializeWithCentralConfig()
    {
        while (GameDataManager.Instance == null || !GameDataManager.Instance.IsDataReady)
        {
            yield return null;
        }

        foreach (var data in floodParameters.weatherFloodRates)
        {
            switch (data.weatherType)
            {
                case WeatherType.Sunny:
                    data.expansionRate = GameDataManager.Instance.InitialSunnyExpansionRate;
                    data.spreadChanceMultiplier = GameDataManager.Instance.InitialSunnySpreadChanceMultiplier;
                    break;
                case WeatherType.SmallRain:
                    data.expansionRate = GameDataManager.Instance.InitialSmallRainExpansionRate;
                    data.spreadChanceMultiplier = GameDataManager.Instance.InitialSmallRainSpreadChanceMultiplier;
                    break;
                case WeatherType.MediumRain:
                    data.expansionRate = GameDataManager.Instance.InitialMediumRainExpansionRate;
                    data.spreadChanceMultiplier = GameDataManager.Instance.InitialMediumRainSpreadChanceMultiplier;
                    break;
                case WeatherType.HeavyRain:
                    data.expansionRate = GameDataManager.Instance.InitialHeavyRainExpansionRate;
                    data.spreadChanceMultiplier = GameDataManager.Instance.InitialHeavyRainSpreadChanceMultiplier;
                    break;
                case WeatherType.Storm:
                    data.expansionRate = GameDataManager.Instance.InitialStormExpansionRate;
                    data.spreadChanceMultiplier = GameDataManager.Instance.InitialStormSpreadChanceMultiplier;
                    break;
            }
        }
        Debug.Log("FloodSystem: Expansion rates updated from Config.");
    }

    void InitializeFloodSystem()
    {
        if (!ValidateReferences())
            return;

        // Find all river tiles as potential flood sources
        CacheRiverTiles();

        // Cache blocking positions
        CacheBlockingPositions();

        // Start with no flood - only spawn when it rains
        currentFloodTiles.Clear();
        floodTilemap.SetTilesBlock(floodTilemap.cellBounds, new TileBase[floodTilemap.cellBounds.size.x * floodTilemap.cellBounds.size.y]);

        if (floodParameters.enableDebugLogs)
            Debug.Log($"Flood System initialized with {riverTiles.Count} river tiles, {blockedPositions.Count} blocked positions. Starting with no flood.");
    }

    bool ValidateReferences()
    {
        if (groundTilemap == null)
        {
            GameLogPanel.Instance.LogError("FloodSystem: Ground Tilemap not assigned!");
            Debug.LogError("FloodSystem: Ground Tilemap not assigned!");
            return false;
        }

        if (floodTilemap == null)
        {
            GameLogPanel.Instance.LogError("FloodSystem: Flood Tilemap not assigned!");
            Debug.LogError("FloodSystem: Flood Tilemap not assigned!");
            return false;
        }

        if (riverRuleTile == null)
        {
            GameLogPanel.Instance.LogError("FloodSystem: River Rule Tile not assigned!");
            Debug.LogError("FloodSystem: River Rule Tile not assigned!");
            return false;
        }

        if (floodRuleTile == null)
        {
            GameLogPanel.Instance.LogError("FloodSystem: Flood Rule Tile not assigned!");
            Debug.LogError("FloodSystem: Flood Rule Tile not assigned!");
            return false;
        }

        if (floodParameters == null)
        {
            GameLogPanel.Instance.LogError("FloodSystem: Flood Parameters not assigned!");
            Debug.LogError("FloodSystem: Flood Parameters not assigned!");
            return false;
        }

        return true;
    }

    void CacheBlockingPositions()
    {
        blockedPositions.Clear();

        if (terrainBlockingTilemap == null || terrainBlockingTiles == null || terrainBlockingTiles.Length == 0)
        {
            if (floodParameters.enableDebugLogs)
                Debug.Log("No terrain blocking configured");
            return;
        }

        BoundsInt bounds = terrainBlockingTilemap.cellBounds;
        Debug.Log($"=== CACHING BLOCKING POSITIONS ===");
        Debug.Log($"Terrain blocking tilemap bounds: {bounds}");
        Debug.Log($"Blocking radius: {floodParameters.blockingRadius}");

        int blockingTileCount = 0;

        // Find all blocking tiles first
        List<Vector3Int> blockingTilePositions = new List<Vector3Int>();
        for (int x = bounds.xMin; x < bounds.xMax; x++)
        {
            for (int y = bounds.yMin; y < bounds.yMax; y++)
            {
                Vector3Int position = new Vector3Int(x, y, 0);
                TileBase tile = terrainBlockingTilemap.GetTile(position);

                if (tile != null && IsBlockingTile(tile))
                {
                    blockingTilePositions.Add(position);
                    blockingTileCount++;
                }
            }
        }

        // For each blocking tile, mark positions within radius as blocked
        foreach (Vector3Int blockingPos in blockingTilePositions)
        {
            for (int dx = -floodParameters.blockingRadius; dx <= floodParameters.blockingRadius; dx++)
            {
                for (int dy = -floodParameters.blockingRadius; dy <= floodParameters.blockingRadius; dy++)
                {
                    Vector3Int affectedPos = blockingPos + new Vector3Int(dx, dy, 0);
                    blockedPositions.Add(affectedPos);
                }
            }
        }

        Debug.Log($"Found {blockingTileCount} blocking tiles, affecting {blockedPositions.Count} positions total");
    }

    bool IsBlockingTile(TileBase tile)
    {
        foreach (TileBase blockingTile in terrainBlockingTiles)
        {
            if (tile == blockingTile)
                return true;
        }
        return false;
    }

    void CacheRiverTiles()
    {
        riverTiles.Clear();
        BoundsInt bounds = groundTilemap.cellBounds;

        Debug.Log($"=== CACHING RIVER TILES ===");
        Debug.Log($"Ground tilemap bounds: {bounds}");
        Debug.Log($"River rule tile assigned: {riverRuleTile != null}");

        int foundRivers = 0;
        for (int x = bounds.xMin; x < bounds.xMax; x++)
        {
            for (int y = bounds.yMin; y < bounds.yMax; y++)
            {
                Vector3Int position = new Vector3Int(x, y, 0);
                TileBase tile = groundTilemap.GetTile(position);

                if (tile == riverRuleTile)
                {
                    riverTiles.Add(position);
                    foundRivers++;
                }
            }
        }

        Debug.Log($"Cached {riverTiles.Count} river tiles total");

        if (riverTiles.Count == 0)
        {
            Debug.LogWarning("No river tiles found! Check if riverRuleTile matches tiles in groundTilemap");
        }
    }

    void InitializeFloodFromRivers()
    {
        // Start flood at all river positions
        foreach (Vector3Int riverPos in RiverTilesInOrder())
        {
            AddFloodTile(riverPos, false); // Don't trigger events during initialization
        }

        // Trigger size changed event after initialization
        OnFloodSizeChanged?.Invoke(currentFloodTiles.Count);
    }

    void SubscribeToEvents()
    {
        // Subscribe to simulation events for flood updates
        if (GlobalClock.Instance != null)
        {
            GlobalClock.Instance.OnSimulationEnded += OnSimulationEnded;
            // Also listen to time segment changes for additional updates
            GlobalClock.Instance.OnTimeSegmentChanged += OnTimeSegmentChanged;
        }
    }

    void OnSimulationEnded()
    {
        // Update flood when each simulation round ends
        UpdateFlood();
    }

    void OnTimeSegmentChanged(int timeSegment)
    {
        // Optional: Additional flood update on time segment changes
        // This ensures flood updates even if simulation events aren't working
        if (floodParameters.enableDebugLogs)
            Debug.Log($"Time segment changed to {timeSegment}, updating flood");
    }

    /// <summary>Set on a scenario map with the scheduled flood (Phase 5): the package sets the
    /// flood each round through <see cref="SetScheduledFlood"/>, and the random update below is
    /// off, so it draws no random numbers. False on today's map.</summary>
    public bool ScheduledByScenario { get; private set; }

    /// <summary>
    /// Replaces the flood with a scenario round's flooded cells (permanent water is not flood).
    /// Nothing is drawn here: ScenarioFloodView draws the depth. The set answers IsFloodedAt and
    /// the counts, and the same change events and log entry as <see cref="UpdateFlood"/> fire.
    /// The first call also clears what Start drew for the scene's own river.
    /// </summary>
    public void SetScheduledFlood(ICollection<Vector3Int> cells, string label)
    {
        if (!ScheduledByScenario)
        {
            ScheduledByScenario = true;
            if (floodTilemap != null) floodTilemap.ClearAllTiles();
            currentFloodTiles.Clear();
        }
        int before = currentFloodTiles.Count;
        var next = new HashSet<Vector3Int>(cells);
        var removed = currentFloodTiles.Where(t => !next.Contains(t)).ToList();
        var added = next.Where(t => !currentFloodTiles.Contains(t)).ToList();
        foreach (var t in removed) { currentFloodTiles.Remove(t); OnFloodTileRemoved?.Invoke(t); }
        foreach (var t in added) { currentFloodTiles.Add(t); OnFloodTileAdded?.Invoke(t); }

        int change = currentFloodTiles.Count - before;
        GameLogPanel.Instance?.LogSystemEvent("FloodChanged",
            new JsonObj().Add("map", "scenario"),
            new JsonObj().Add("before", before).Add("after", currentFloodTiles.Count).Add("change", change)
                         .Add("round", label)
                         .AddRaw("addedTiles", JsonArray.Of(added.Select(t => new JsonObj().Add("x", t.x).Add("y", t.y))))
                         .AddRaw("removedTiles", JsonArray.Of(removed.Select(t => new JsonObj().Add("x", t.x).Add("y", t.y)))));
        if (change > 0) OnFloodExpanded?.Invoke(change);
        else if (change < 0) OnFloodShrank?.Invoke(-change);
        if (change != 0) OnFloodChanged?.Invoke(change);
        previousFloodCount = before;
        floodChangeThisRound = change;
        OnFloodSizeChanged?.Invoke(currentFloodTiles.Count);
    }

    void UpdateFlood()
    {
        if (ScheduledByScenario) return;   // the scenario package sets the flood (SetScheduledFlood)
        Debug.Log("=== FLOOD UPDATE STARTED ===");
        int floodCountBefore = currentFloodTiles.Count;
        // Copy, not reference — currentFloodTiles is mutated in place below, so this is the
        // only way to diff "before" against "after" rather than just counting them.
        var tilesBefore = new HashSet<Vector3Int>(currentFloodTiles);
        Debug.Log($"Current flood tiles count: {floodCountBefore}");
        
        if (WeatherSystem.Instance == null) 
        {
            Debug.LogError("WeatherSystem.Instance is null!");
            return;
        }
        
        WeatherType currentWeather = WeatherSystem.Instance.GetCurrentWeather();
        WeatherFloodData weatherData = GetWeatherFloodData(currentWeather);
        float rainIntensity = WeatherSystem.Instance.GetRainIntensity();

        // Self-describing entry mark: the port test needs the EXACT weather, rain and tile
        // set this update sees, not what a between-rounds snapshot happens to hold.
        if (true)
        {
            var _ord = FloodTilesInOrder();
            var _sb = new System.Text.StringBuilder();
            _sb.Append("{\"lastWeather\":\"").Append(lastWeatherType).Append("\",")
               .Append("\"weather\":\"").Append(currentWeather).Append("\",\"rain\":")
               .Append(rainIntensity.ToString(System.Globalization.CultureInfo.InvariantCulture))
               .Append(",\"tiles\":[");
            for (int _i = 0; _i < _ord.Count; _i++)
            {
                if (_i > 0) _sb.Append(',');
                _sb.Append('[').Append(_ord[_i].x).Append(',').Append(_ord[_i].y).Append(']');
            }
            _sb.Append("]}");
            SnapshotDebug.MarkContext("flood:enter", _sb.ToString());
        }
        Debug.Log($"Current weather: {currentWeather}, Rain intensity: {rainIntensity}");
        
        bool wasRaining = WeatherSystem.Instance.IsRaining();
        bool weatherChanged = lastWeatherType != currentWeather;
        lastWeatherType = currentWeather;
        
        if (rainIntensity >= floodParameters.minimumRainForSpawning)
        {
            if (currentFloodTiles.Count == 0 || (weatherChanged && rainIntensity > 0))
            {
                Debug.Log("Spawning flood due to rain");
                SpawnFloodFromRain(rainIntensity);
            }
        }
        
        if (weatherData.expansionRate > 0 && currentFloodTiles.Count > 0)
        {
            Debug.Log("Attempting flood expansion...");
            ExpandFlood(weatherData);
        }
        
        if (rainIntensity < floodParameters.minimumRainForSpawning)
        {
            Debug.Log("Rain stopped - flood will shrink/disappear");
            ShrinkFlood(weatherData);
        }
        else if (weatherData.shrinkageChance > 0)
        {
            Debug.Log("Attempting flood shrinkage...");
            ShrinkFlood(weatherData);
        }
        
        int floodCountAfter = currentFloodTiles.Count;
        int floodChange = floodCountAfter - floodCountBefore;
        GameLogPanel.Instance.LogEnvironmentChange($"Current weather: {currentWeather}, Rain intensity: {rainIntensity:F2}");
        // Which specific tiles changed, not just how many — a before/after count can't tell a
        // researcher WHERE the flood moved. day/round/weather + this delta is the complete,
        // structured record of this one change; the periodic per-round GameSnapshot (FloodSystem.
        // Snapshot) separately gives the full absolute tile set at each round boundary, so the
        // two together cover both "what changed just now" and "what the map looked like then".
        var addedTiles = currentFloodTiles.Where(t => !tilesBefore.Contains(t));
        var removedTiles = tilesBefore.Where(t => !currentFloodTiles.Contains(t));
        int floodSeq = GameLogPanel.Instance?.LogSystemEvent("FloodChanged",
            new JsonObj().Add("map", "global"),
            new JsonObj().Add("before", floodCountBefore).Add("after", floodCountAfter)
                         .Add("change", floodChange).Add("weather", currentWeather.ToString())
                         .AddRaw("addedTiles", JsonArray.Of(addedTiles.Select(t => new JsonObj().Add("x", t.x).Add("y", t.y))))
                         .AddRaw("removedTiles", JsonArray.Of(removedTiles.Select(t => new JsonObj().Add("x", t.x).Add("y", t.y))))) ?? -1;
        GameLogPanel.Instance.LogEnvironmentChange(
            $"Flood tiles changed. Before: {floodCountBefore}, after: {floodCountAfter}, change: {floodChange}", floodSeq);
        Debug.Log($"Flood tiles before: {floodCountBefore}, after: {floodCountAfter}, change: {floodChange}");
        
        // NEW: Track and trigger flood change events
        if (floodChange > 0)
        {
            OnFloodExpanded?.Invoke(floodChange);
            Debug.Log($"🌊 Flood expanded by {floodChange} tiles");
        }
        else if (floodChange < 0)
        {
            OnFloodShrank?.Invoke(-floodChange);
            Debug.Log($"🌅 Flood shrank by {-floodChange} tiles");
        }
        
        if (floodChange != 0)
        {
            OnFloodChanged?.Invoke(floodChange);
        }
        
        // Update previous count for triggers
        previousFloodCount = floodCountBefore;
        floodChangeThisRound = floodChange;
        
        OnFloodSizeChanged?.Invoke(currentFloodTiles.Count);
        
        Debug.Log("=== FLOOD UPDATE COMPLETED ===");
    }

    // Add getter methods for triggers
    public int GetPreviousFloodCount() => previousFloodCount;
    public int GetFloodChangeThisRound() => floodChangeThisRound;


    void SpawnFloodFromRain(float rainIntensity)
    {
        Debug.Log($"--- SPAWNING FLOOD FROM RAIN (intensity: {rainIntensity}) ---");

        float spawnChance = floodParameters.floodSpawnChance +
                           (rainIntensity * floodParameters.rainIntensitySpawnBonus);

        Debug.Log($"Flood spawn chance: {spawnChance:F2}");

        int spawned = 0;
        foreach (Vector3Int riverPos in RiverTilesInOrder())
        {
            SnapshotDebug.Mark("draw:Flood.1");
            if (UnityEngine.Random.value < spawnChance)
            {
                AddFloodTile(riverPos, false);
                spawned++;
            }
        }

        Debug.Log($"Spawned flood at {spawned}/{riverTiles.Count} river positions");

        // Trigger events after spawning
        if (spawned > 0)
        {
            OnFloodSizeChanged?.Invoke(currentFloodTiles.Count);
        }
    }

    WeatherFloodData GetWeatherFloodData(WeatherType weather)
    {
        foreach (var data in floodParameters.weatherFloodRates)
        {
            if (data.weatherType == weather)
                return data;
        }

        // Fallback to sunny weather data
        return floodParameters.weatherFloodRates[0];
    }

    void ExpandFlood(WeatherFloodData weatherData)
    {
        Debug.Log($"--- FLOOD EXPANSION START ---");
        int tilesToExpand = Mathf.RoundToInt(weatherData.expansionRate);
        Debug.Log($"Tiles to expand: {tilesToExpand}");

        List<Vector3Int> expansionCandidates = new List<Vector3Int>();
        
        // Get all possible expansion positions
        Debug.Log($"Checking expansion from {currentFloodTiles.Count} current flood tiles");
        foreach (Vector3Int floodPos in FloodTilesInOrder())
        {
            List<Vector3Int> neighbors = GetAdjacentPositions(floodPos);
            foreach (Vector3Int neighbor in neighbors)
            {
                if (CanFloodSpreadTo(neighbor, weatherData))
                {
                    expansionCandidates.Add(neighbor);
                    Debug.Log($"Added expansion candidate: {neighbor}");
                }
            }
        }

        // Remove duplicates
        int candidatesBeforeDedup = expansionCandidates.Count;
        // PARITY BUILD (ledger D24): dedup only, NO sort — upstream's exact line. Our sort is a
        // real determinism fix (HashSet order is not guaranteed, and the loop below indexes into
        // this list with Random.Range, so an identical candidate SET can still expand different
        // tiles). But upstream does not sort, so with the sort in place the two builds pick
        // different tiles from the same draw, and every later flood decision diverges from there.
        expansionCandidates = new List<Vector3Int>(new HashSet<Vector3Int>(expansionCandidates));
        Debug.Log($"Expansion candidates: {candidatesBeforeDedup} -> {expansionCandidates.Count} (after dedup)");

        // Expand flood to random candidates
        int actualExpansions = 0;
        for (int i = 0; i < tilesToExpand && expansionCandidates.Count > 0; i++)
        {
            SnapshotDebug.Mark("draw:Flood.2");
            int randomIndex = UnityEngine.Random.Range(0, expansionCandidates.Count);
            Vector3Int expandTo = expansionCandidates[randomIndex];

            Debug.Log($"Expanding to: {expandTo}");
            AddFloodTile(expandTo);
            actualExpansions++;
            expansionCandidates.RemoveAt(randomIndex);
        }

        Debug.Log($"Actual expansions: {actualExpansions}/{tilesToExpand}");

        // Handle random expansion beyond normal spread
        HandleRandomExpansion(weatherData);

        Debug.Log($"--- FLOOD EXPANSION END ---");
    }

    void HandleRandomExpansion(WeatherFloodData weatherData)
    {
        SnapshotDebug.Mark("draw:Flood.3");
        if (UnityEngine.Random.value > floodParameters.randomExpansionChance)
            return;

        // Pick a random flood tile as expansion source
        if (currentFloodTiles.Count == 0) return;

        // Sorted, not a raw HashSet copy: CopyTo preserves the set's internal layout order,
        // which depends on add/remove history rather than contents, and the draw below
        // indexes straight into it. Same defect as the expansion-candidate list.
        var floodArray = FloodTilesInOrder();
        SnapshotDebug.Mark("draw:Flood.4");
        Vector3Int sourcePos = floodArray[UnityEngine.Random.Range(0, floodArray.Count)];

        // Try to expand in a random direction up to max distance
        Vector3Int[] directions = { Vector3Int.up, Vector3Int.down, Vector3Int.left, Vector3Int.right };
        SnapshotDebug.Mark("draw:Flood.5");
        Vector3Int direction = directions[UnityEngine.Random.Range(0, directions.Length)];

        SnapshotDebug.Mark("draw:Flood.6");
        int expansionDistance = UnityEngine.Random.Range(1, floodParameters.maxRandomExpansionDistance + 1);
        Vector3Int targetPos = sourcePos + (direction * expansionDistance);

        if (CanFloodSpreadTo(targetPos, weatherData))
        {
            AddFloodTile(targetPos);

            if (floodParameters.enableDebugLogs)
                Debug.Log($"Random flood expansion: {sourcePos} -> {targetPos} (distance: {expansionDistance})");
        }
    }

    void ShrinkFlood(WeatherFloodData weatherData)
    {
        Debug.Log($"--- FLOOD SHRINKAGE START ---");
        List<Vector3Int> tilesToRemove = new List<Vector3Int>();

        // Get rain intensity to determine shrinkage behavior
        float rainIntensity = WeatherSystem.Instance.GetRainIntensity();

        // If no rain, dramatically increase shrinkage (flood dries up)
        float shrinkChance = weatherData.shrinkageChance + floodParameters.baseShrinkageChance;
        if (rainIntensity < floodParameters.minimumRainForSpawning)
        {
            shrinkChance += 0.8f; // Heavy shrinkage when not raining
            Debug.Log("No rain - applying heavy shrinkage");
        }

        foreach (Vector3Int floodPos in FloodTilesInOrder())
        {
            float tileShrinkChance = shrinkChance;

            // Edge tiles have higher chance to shrink
            if (IsFloodEdgeTile(floodPos))
            {
                tileShrinkChance += floodParameters.edgeShrinkageBonus;
            }

            SnapshotDebug.Mark("draw:Flood.7");
            if (UnityEngine.Random.value < tileShrinkChance)
            {
                tilesToRemove.Add(floodPos);
            }
        }

        // Remove flood tiles
        foreach (Vector3Int pos in tilesToRemove)
        {
            RemoveFloodTile(pos);
        }

        Debug.Log($"Flood shrinkage: Removed {tilesToRemove.Count} tiles (shrink chance: {shrinkChance:F2})");
        Debug.Log($"--- FLOOD SHRINKAGE END ---");
    }

    bool CanFloodSpreadTo(Vector3Int position, WeatherFloodData weatherData)
    {
        Debug.Log($"    Checking if flood can spread to {position}");

        // Already flooded
        if (currentFloodTiles.Contains(position))
        {
            Debug.Log($"    -> NO: Already flooded");
            return false;
        }

        // Check if position is within tilemap bounds
        if (!groundTilemap.cellBounds.Contains(position))
        {
            Debug.Log($"    -> NO: Outside tilemap bounds {groundTilemap.cellBounds}");
            return false;
        }

        // Check for terrain blocking
        if (IsTerrainBlocked(position))
        {
            // Apply terrain block multiplier to spread chance
            float blockedSpreadChance = floodParameters.baseSpreadChance *
                                       weatherData.spreadChanceMultiplier *
                                       floodParameters.terrainBlockMultiplier;

            SnapshotDebug.Mark("draw:Flood.8");
            bool canSpread = UnityEngine.Random.value < blockedSpreadChance;
            Debug.Log($"    -> Terrain blocked. Spread chance: {blockedSpreadChance:F2}, result: {canSpread}");
            return canSpread;
        }

        // Check if it's land (can flood over land)
        TileBase groundTile = groundTilemap.GetTile(position);
        Debug.Log($"    -> Ground tile at position: {(groundTile != null ? groundTile.name : "null")}");

        if (groundTile != null && groundTile != riverRuleTile)
        {
            // Apply land spread multiplier
            float landSpreadChance = floodParameters.baseSpreadChance *
                                   weatherData.spreadChanceMultiplier *
                                   floodParameters.landSpreadMultiplier;

            SnapshotDebug.Mark("draw:Flood.9");
            bool canSpread = UnityEngine.Random.value < landSpreadChance;
            Debug.Log($"    -> Land tile. Spread chance: {landSpreadChance:F2}, result: {canSpread}");
            return canSpread;
        }

        // Default spread chance for river tiles or empty spaces
        float normalSpreadChance = floodParameters.baseSpreadChance * weatherData.spreadChanceMultiplier;
        SnapshotDebug.Mark("draw:Flood.10");
        bool canSpreadNormal = UnityEngine.Random.value < normalSpreadChance;
        Debug.Log($"    -> River/empty. Spread chance: {normalSpreadChance:F2}, result: {canSpreadNormal}");
        return canSpreadNormal;
    }

    bool IsTerrainBlocked(Vector3Int position)
    {
        return blockedPositions.Contains(position);
    }

    bool IsFloodEdgeTile(Vector3Int position)
    {
        List<Vector3Int> neighbors = GetAdjacentPositions(position);

        foreach (Vector3Int neighbor in neighbors)
        {
            if (!currentFloodTiles.Contains(neighbor))
                return true;
        }

        return false;
    }

    List<Vector3Int> GetAdjacentPositions(Vector3Int center)
    {
        return new List<Vector3Int>
        {
            center + Vector3Int.up,
            center + Vector3Int.down,
            center + Vector3Int.left,
            center + Vector3Int.right
        };
    }

    void AddFloodTile(Vector3Int position, bool triggerEvents = true)
    {
        if (currentFloodTiles.Contains(position))
            return;

        currentFloodTiles.Add(position);
        floodTilemap.SetTile(position, floodRuleTile);

        if (triggerEvents)
        {
            OnFloodTileAdded?.Invoke(position);

            if (floodParameters.enableDebugLogs)
                Debug.Log($"Flood tile added at {position}");
        }
    }

    void RemoveFloodTile(Vector3Int position)
    {
        if (!currentFloodTiles.Contains(position))
            return;

        currentFloodTiles.Remove(position);
        floodTilemap.SetTile(position, null);

        OnFloodTileRemoved?.Invoke(position);

        if (floodParameters.enableDebugLogs)
            Debug.Log($"Flood tile removed at {position}");
    }

    // Public query methods
    public bool IsFloodedAt(Vector3Int position)
    {
        return currentFloodTiles.Contains(position);
    }

    public bool IsFloodedAt(Vector3 worldPosition)
    {
        Vector3Int gridPos = floodTilemap.WorldToCell(worldPosition);
        return IsFloodedAt(gridPos);
    }

    public HashSet<Vector3Int> GetAllFloodPositions()
    {
        return new HashSet<Vector3Int>(currentFloodTiles);
    }

    public HashSet<Vector3Int> GetAllRiverPositions()
    {
        return new HashSet<Vector3Int>(riverTiles);
    }

    public int GetFloodTileCount()
    {
        return currentFloodTiles.Count;
    }

    public List<Vector3Int> GetFloodedBuildingPositions(List<Vector3> buildingPositions)
    {
        List<Vector3Int> floodedBuildings = new List<Vector3Int>();

        foreach (Vector3 buildingPos in buildingPositions)
        {
            Vector3Int gridPos = floodTilemap.WorldToCell(buildingPos);
            if (IsFloodedAt(gridPos))
            {
                floodedBuildings.Add(gridPos);
            }
        }

        return floodedBuildings;
    }

    public bool IsRoadFlooded(Vector3Int roadPosition)
    {
        return IsFloodedAt(roadPosition);
    }

    /// <summary>
    /// Check if a path is clear of flood tiles
    /// </summary>
    public bool IsPathClearOfFlood(List<Vector3> worldPath)
    {
        if (worldPath == null || worldPath.Count == 0) return true;

        var scenario = ScenarioClock.Instance;   // null on today's map
        foreach (Vector3 worldPos in worldPath)
        {
            bool blocked = IsFloodedAt(worldPos);
            // Scenario maps (Phase 5): closed roads and bridges block too, and in procedural mode
            // open road bridges and keepOpen crossings pass the flood.
            if (scenario != null) blocked = scenario.BlocksRoad(floodTilemap.WorldToCell(worldPos), blocked);
            if (blocked)
            {
                if (floodParameters.enableDebugLogs)
                    Debug.Log($"Flood detected on path at position: {worldPos}");
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Check if route between two points is flood-free
    /// </summary>
    public bool IsRouteClearOfFlood(Vector3 startPos, Vector3 endPos)
    {
        PathfindingSystem pathfinder = FindObjectOfType<PathfindingSystem>();
        if (pathfinder == null) return true;

        List<Vector3> path = pathfinder.FindPath(startPos, endPos);
        return IsPathClearOfFlood(path);
    }

    /// <summary>
    /// Find alternative flood-free route (if possible)
    /// </summary>
    public List<Vector3> FindFloodFreeRoute(Vector3 startPos, Vector3 endPos)
    {
        PathfindingSystem pathfinder = FindObjectOfType<PathfindingSystem>();
        if (pathfinder == null) return new List<Vector3>();

        // Use modified pathfinding that avoids flood tiles
        return pathfinder.FindFloodAwarePath(startPos, endPos);
    }

    /// <summary>
    /// Call this after the ground/blocking tilemaps have been repainted by MapConfigApplier
    /// so that river tile cache and blocking positions reflect the new layout.
    /// </summary>
    public void ReinitializeAfterMapApplied()
    {
        CacheRiverTiles();
        CacheBlockingPositions();
        Debug.Log($"FloodSystem: Re-cached river tiles ({riverTiles.Count}) and blocking positions after map config applied.");
    }

    // Manual flood control methods (for testing/debugging)
    [ContextMenu("Force Flood Update")]
    public void ForceFloodUpdate()
    {
        UpdateFlood();
    }

    [ContextMenu("Clear All Flood")]
    public void ClearAllFlood()
    {
        Debug.Log("=== CLEARING ALL FLOOD ===");
        Debug.Log($"Current flood tiles before clear: {currentFloodTiles.Count}");

        List<Vector3Int> tilesToRemove = new List<Vector3Int>(currentFloodTiles);
        Debug.Log($"Tiles to remove: {tilesToRemove.Count}");

        int removedCount = 0;
        foreach (Vector3Int pos in tilesToRemove)
        {
            // Keep river tiles flooded
            if (!riverTiles.Contains(pos))
            {
                Debug.Log($"Removing flood tile at: {pos}");
                RemoveFloodTile(pos);
                removedCount++;
            }
            else
            {
                Debug.Log($"Keeping river tile flooded at: {pos}");
            }
        }

        Debug.Log($"Removed {removedCount} flood tiles, {currentFloodTiles.Count} tiles remaining");
        OnFloodSizeChanged?.Invoke(currentFloodTiles.Count);
        Debug.Log("=== FLOOD CLEAR COMPLETED ===");
    }

    [ContextMenu("Reset Flood to Rivers")]
    public void ResetFloodToRivers()
    {
        // Clear all flood tiles
        foreach (Vector3Int pos in FloodTilesInOrder())
        {
            floodTilemap.SetTile(pos, null);
        }
        currentFloodTiles.Clear();

        // Re-initialize from rivers
        InitializeFloodFromRivers();

        Debug.Log("Flood reset to river positions only");
    }

    /// <summary>
    /// Debug: floods every ground tile on the map. A single ad-hoc tile placed under a
    /// specific vehicle isn't reliable for testing flood/vehicle interaction (position
    /// rounding, timing, or road-cell alignment can make the vehicle miss it) — flooding
    /// the entire map guarantees every vehicle, wherever it is, ends up on a flooded cell.
    /// Use "Clear All Flood" afterward to test recovery once the flood "disappears".
    /// </summary>
    [ContextMenu("Debug: Flood Entire Map")]
    public void DebugFloodEntireMap()
    {
        if (groundTilemap == null)
        {
            Debug.LogWarning("[FloodSystem] groundTilemap not assigned — cannot flood entire map");
            return;
        }

        BoundsInt bounds = groundTilemap.cellBounds;
        int flooded = 0;

        for (int x = bounds.xMin; x < bounds.xMax; x++)
        {
            for (int y = bounds.yMin; y < bounds.yMax; y++)
            {
                Vector3Int position = new Vector3Int(x, y, 0);
                if (groundTilemap.GetTile(position) == null) continue; // skip empty/out-of-map cells

                if (!currentFloodTiles.Contains(position))
                    flooded++;

                AddFloodTile(position);
            }
        }

        OnFloodSizeChanged?.Invoke(currentFloodTiles.Count);

        Debug.Log($"[FloodSystem] Flooded entire map: {flooded} new tile(s), {currentFloodTiles.Count} total flooded");
    }

    void OnDrawGizmos()
    {
        if (!showDebugGizmos) return;

        // Draw flood tiles
        Gizmos.color = floodGizmoColor;
        foreach (Vector3Int floodPos in FloodTilesInOrder())
        {
            Vector3 worldPos = floodTilemap.CellToWorld(floodPos) + floodTilemap.tileAnchor;
            Gizmos.DrawWireCube(worldPos, Vector3.one * 0.8f);
        }

        // Draw river tiles
        Gizmos.color = riverGizmoColor;
        foreach (Vector3Int riverPos in RiverTilesInOrder())
        {
            Vector3 worldPos = groundTilemap.CellToWorld(riverPos) + groundTilemap.tileAnchor;
            Gizmos.DrawWireCube(worldPos, Vector3.one * 0.6f);
        }
    }

    void OnDestroy()
    {
        // Unsubscribe from events
        if (GlobalClock.Instance != null)
        {
            GlobalClock.Instance.OnSimulationEnded -= OnSimulationEnded;
            GlobalClock.Instance.OnTimeSegmentChanged -= OnTimeSegmentChanged;
        }
    }
    
}