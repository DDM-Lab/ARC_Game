using System.Collections.Generic;
using Cora.Scenario;
using TMPro;
using UnityEngine;
using UnityEngine.Tilemaps;

/// <summary>
/// Draws a scenario map the way the real_flood_sim visualizer (engine/template.html, render())
/// draws it (Phase 6), over the background photo when there is one (<see cref="ScenarioBasemap"/>):
/// <list type="bullet">
/// <item>tile colours: terrain shaded by elevation, permanent water and, in scheduled mode, the
/// flood by depth class. Over the photo they are see-through (<see cref="tileOpacity"/>, the
/// visualizer's "Tile colours"); without one they are opaque;</item>
/// <item>a white bank line around permanent water;</item>
/// <item>community areas, faintly tinted, and their boundaries;</item>
/// <item>roads as lines between tile centres: game roads thick, other roads thin, streets inside
/// river tiles dotted;</item>
/// <item>bridges as bars, red with a cross when closed, rail bridges dashed;</item>
/// <item>a faint tile grid.</item>
/// </list>
/// Sizes follow the visualizer, whose tiles are <c>max(14, 1000 / width)</c> canvas units wide:
/// roads and bridges scale with the map, and the bank lines, boundaries and grid keep one width on
/// screen (rebuilt when the zoom changes), as they do there. Colours are the visualizer's. The game
/// blends see-through colours in linear space and the browser in sRGB, so the opacities over the
/// photo are lower here (0.22 for its 35%, 0.1 for the grid's 0.2), chosen to give the same result
/// on the Cedar Rapids photo and terrain.
///
/// Today's ground, road, forest and bridge tilemaps keep their tiles for pathfinding and the flood
/// rules but aren't drawn. Facility, vehicle and label sprites draw over all of this as before.
/// Added by MapConfigApplier.ApplyScenario; ScenarioClock calls <see cref="ShowRound"/> as rounds
/// pass. <see cref="Instance"/> is null on today's map.
/// </summary>
public class ScenarioMapStyle : MonoBehaviour
{
    public static ScenarioMapStyle Instance { get; private set; }

    [Tooltip("How much the tile colours cover the background photo (the visualizer's \"Tile colours\"). " +
             "0.22 looks like the visualizer's 35%: the game blends colours in linear space, the browser in sRGB. " +
             "Without a photo they are opaque. Can be changed in Play mode.")]
    [Range(0f, 1f)] public float tileOpacity = 0.22f;

    // Sorting orders on the "Map" layer, all below today's tilemaps (0-4, hidden here except
    // FloodSystem's own flood, which procedural mode draws). The visualizer's drawing order, with
    // the game's facility footprints over the terrain, and community states (ScenarioCommunities,
    // Phase 7): the affected tint with the community fills, outlines over everything.
    public const int PhotoOrder = -40, TerrainOrder = -36, FootprintOrder = -35, WaterOrder = -34,
                     FloodOrder = -33, BankOrder = -32, CommunityFillOrder = -31, AffectedFillOrder = -30,
                     CommunityLineOrder = -29, RoadOrder = -28, BridgeOrder = -27, GridOrder = -26,
                     AffectedLineOrder = -25, HoverLineOrder = -24, SelectedFillOrder = -23,
                     SelectedLineOrder = -22, FlashOrder = -21;

    // The visualizer's light theme.
    static readonly Color LandLo = Hex("#e3eae5"), LandHi = Hex("#a3b0a3"), Water = Hex("#2f6f9f");
    static readonly Color32 Road = Hex("#3d4a52"), RoadMinor = Hex("#8a979e"), Bridge = Hex("#2b3940"),
                            Closed = Hex("#c0392b"), Community = Hex("#6b5b95"), Bank = Hex("#ffffff");
    static readonly Color GridLine = Hex("#d3dde0");
    /// <summary>Depth classes 1-3 (--d1 to --d3). Deeper classes, if a package defines more bounds, use the last.</summary>
    public static readonly Color[] FloodColours = { Hex("#a6d6e8"), Hex("#4a98cc"), Hex("#1d3f8f") };
    static readonly int[] CommunityHues = { 265, 200, 330, 40, 160, 15, 290, 100, 230, 60 };
    const float CommunityFillAlpha = 0.13f;
    /// <summary>The visualizer's grid is 0.5 opaque, 0.2 over a photo (0.1 here, as blended in linear space).</summary>
    const float GridAlpha = 0.5f, GridAlphaOverPhoto = 0.1f;
    /// <summary>Screen widths are given in pixels of a 1080-pixel-high screen, like the HUD.</summary>
    const float ReferenceHeight = 1080f;

    ScenarioRules rules;
    ScenarioData data;
    MapConfigApplier applier;
    bool scheduledFlood;
    float cell;
    /// <summary>World size of one visualizer canvas unit.</summary>
    float unit;
    int px;
    Material material;
    Transform root;
    ScenarioBasemap basemap;
    Tilemap terrain, water, flood, communityFill;
    ScenarioLineMesh banks, communityLines, roads, bridges, grid;
    ScenarioRound current;
    bool[] wet;                 // permanent water in the round on show, by package index
    readonly HashSet<string> roadBridgeIds = new HashSet<string>();
    float builtOrtho = -1f;
    TextMeshProUGUI credit;
    float appliedOpacity = -1f;

    public void Init(ScenarioRules scenarioRules, MapConfigApplier mapApplier, bool drawFlood)
    {
        Instance = this;
        rules = scenarioRules;
        data = rules.Data;
        applier = mapApplier;
        scheduledFlood = drawFlood;
        cell = applier.cellWorldSize;
        px = Mathf.Max(14, Mathf.FloorToInt(1000f / data.Width));
        unit = cell / px;
        wet = new bool[data.Width * data.Height];
        foreach (var b in data.Package.bridges ?? new ScenarioPackageBridges[0])
            if (b.kind == "road") roadBridgeIds.Add(b.id);

        var groundRenderer = applier.groundTilemap != null ? applier.groundTilemap.GetComponent<TilemapRenderer>() : null;
        material = groundRenderer != null ? groundRenderer.sharedMaterial : null;
        HideTodaysTilemaps();

        root = new GameObject("ScenarioMapStyle").transform;
        terrain = ScenarioMapOverlay.Create("ScenarioTerrain", applier.groundTilemap, TerrainOrder);
        water = ScenarioMapOverlay.Create("ScenarioWater", applier.groundTilemap, WaterOrder);
        if (scheduledFlood) flood = ScenarioMapOverlay.Create("ScenarioFloodDepth", applier.groundTilemap, FloodOrder);
        communityFill = ScenarioMapOverlay.Create("ScenarioCommunities", applier.groundTilemap, CommunityFillOrder);
        banks = new ScenarioLineMesh("ScenarioRiverBanks", root, BankOrder, material);
        communityLines = new ScenarioLineMesh("ScenarioCommunityBoundaries", root, CommunityLineOrder, material);
        roads = new ScenarioLineMesh("ScenarioRoads", root, RoadOrder, material);
        bridges = new ScenarioLineMesh("ScenarioBridges", root, BridgeOrder, material);
        grid = new ScenarioLineMesh("ScenarioGrid", root, GridOrder, material);

        var clock = System.Diagnostics.Stopwatch.StartNew();
        PaintTerrain();
        PaintCommunities();
        ApplyOpacity();

        basemap = root.gameObject.AddComponent<ScenarioBasemap>();
        basemap.Ready += OnPhotoReady;
        basemap.Init(data, applier, ScenarioLoader.Url, PhotoOrder, material);
        Debug.Log($"[ScenarioMap] Visualizer style: {px} canvas units a tile; terrain and communities drawn in {clock.ElapsedMilliseconds} ms. " +
                  "Today's ground, road, forest and bridge tiles are hidden.");
    }

    void OnDestroy()
    {
        if (Instance == this) Instance = null;
        if (basemap != null) basemap.Ready -= OnPhotoReady;
    }

    /// <summary>Draws what changes with the round: water, the flood (scheduled mode), the river
    /// banks, roads along the banks and bridge states.</summary>
    public void ShowRound(ScenarioRound round)
    {
        if (round == null) return;
        current = round;
        bool waterChanged = false;
        var cells = new List<Vector3Int>();
        var colours = new List<Color>();
        for (int y = 0; y < data.Height; y++)
        for (int x = 0; x < data.Width; x++)
        {
            bool w = round.Tile(x, y).PermanentWater;
            int i = Index(x, y);
            if (wet[i] != w) { wet[i] = w; waterChanged = true; }
            if (!w) continue;
            cells.Add(Cell(water, x, y));
            colours.Add(Water);
        }
        if (waterChanged || builtOrtho < 0f)
        {
            water.ClearAllTiles();
            ScenarioMapOverlay.Fill(water, cells.ToArray(), ScenarioMapOverlay.SolidTile(), colours.ToArray());
            BuildRoads();       // streets inside river tiles are drawn dotted
        }

        if (flood != null)
        {
            cells.Clear();
            colours.Clear();
            for (int y = 0; y < data.Height; y++)
            for (int x = 0; x < data.Width; x++)
            {
                TileState s = round.Tile(x, y);
                if (!s.Flooded) continue;
                cells.Add(Cell(flood, x, y));
                colours.Add(FloodColours[Mathf.Clamp(s.DepthClass, 1, FloodColours.Length) - 1]);
            }
            flood.ClearAllTiles();
            ScenarioMapOverlay.Fill(flood, cells.ToArray(), ScenarioMapOverlay.SolidTile(), colours.ToArray());
        }

        BuildBridges(round);
        BuildScreenLines();
    }

    void LateUpdate()
    {
        var cam = Camera.main;
        if (cam == null || builtOrtho <= 0f) return;
        if (Mathf.Abs(cam.orthographicSize - builtOrtho) > 0.02f * builtOrtho) BuildScreenLines();
    }

    void OnValidate()
    {
        if (Application.isPlaying && terrain != null && !Mathf.Approximately(appliedOpacity, Opacity)) ApplyOpacity();
    }

    /// <summary>Shows the photo's credit line at the bottom left, on the map's info layer: over the
    /// community task badges and under every panel (see <see cref="ScenarioOverlayUI.InfoPanel"/>).</summary>
    void OnPhotoReady()
    {
        ApplyOpacity();
        credit = ScenarioOverlayUI.InfoPanel("ScenarioPhotoCredit", Vector2.zero, Vector2.zero, out RectTransform panel,
                                             15f * ScenarioOverlayUI.HudUnit);
        credit.text = basemap.Attribution;
        credit.color = new Color(1f, 1f, 1f, 0.85f);
        panel.GetComponent<UnityEngine.UI.Image>().color = new Color(0.07f, 0.09f, 0.11f, 0.55f);
        ScenarioOverlayUI.Fit(panel, credit);
        panel.anchoredPosition = new Vector2(12f, 100f) * ScenarioOverlayUI.HudUnit;
    }

    // ── Tile colours ───────────────────────────────────────────────────────────

    /// <summary>The visualizer's "fa": tile colours are see-through only over a photo.</summary>
    float Opacity => basemap != null && basemap.Shown ? tileOpacity : 1f;

    void ApplyOpacity()
    {
        float a = Opacity;
        appliedOpacity = a;
        var tint = new Color(1f, 1f, 1f, a);
        terrain.color = tint;
        water.color = tint;
        if (flood != null) flood.color = tint;
        communityFill.color = tint;
        if (builtOrtho > 0f) BuildScreenLines();     // the grid is fainter over a photo
    }

    /// <summary>Elevation from the lowest to the highest tile, eased (t^0.8) from light to dark green-grey.</summary>
    void PaintTerrain()
    {
        var tiles = data.Package.tiles;
        double lo = double.MaxValue, hi = double.MinValue;
        foreach (var t in tiles) { lo = System.Math.Min(lo, t.elevationM); hi = System.Math.Max(hi, t.elevationM); }
        var cells = new Vector3Int[data.Width * data.Height];
        var colours = new Color[cells.Length];
        int k = 0;
        for (int y = 0; y < data.Height; y++)
        for (int x = 0; x < data.Width; x++)
        {
            float t = Mathf.Pow((float)((data.Tile(x, y).elevationM - lo) / System.Math.Max(1e-6, hi - lo)), 0.8f);
            cells[k] = Cell(terrain, x, y);
            colours[k++] = Mix255(LandLo, LandHi, t);
        }
        ScenarioMapOverlay.Fill(terrain, cells, ScenarioMapOverlay.SolidTile(), colours);
    }

    /// <summary>Each community's tiles in one of ten hues, faint (13% of the tile colours).</summary>
    void PaintCommunities()
    {
        var index = new Dictionary<string, int>();
        var list = data.Package.communities ?? new ScenarioPackageCommunities[0];
        for (int i = 0; i < list.Length; i++) index[list[i].id] = i;
        var cells = new List<Vector3Int>();
        var colours = new List<Color>();
        for (int y = 0; y < data.Height; y++)
        for (int x = 0; x < data.Width; x++)
        {
            string id = data.Tile(x, y).communityId;
            if (string.IsNullOrEmpty(id) || !index.TryGetValue(id, out int n)) continue;
            Color c = Hsl(CommunityHues[n % CommunityHues.Length], 0.45f, 0.55f);
            c.a = CommunityFillAlpha;
            cells.Add(Cell(communityFill, x, y));
            colours.Add(c);
        }
        ScenarioMapOverlay.Fill(communityFill, cells.ToArray(), ScenarioMapOverlay.SolidTile(), colours.ToArray());
    }

    // ── Lines ─────────────────────────────────────────────────────────────────

    /// <summary>Roads, in the visualizer's order (rows north to south): each road tile joins its
    /// east and south road neighbours centre to centre, then gets a dot. Game roads (both tiles)
    /// are thick and dark, other roads thin and grey. A street inside a river tile without a road
    /// bridge is dotted and gets no dot: it isn't a crossing, and vehicles can't use it.</summary>
    void BuildRoads()
    {
        roads.Clear();
        int w = data.Width, h = data.Height;
        float big = Mathf.Max(2f, px / 6f) * unit, soft = 1.5f * unit, minor = 1f * unit;
        float dotMajor = Mathf.Max(1.5f, px / 10f) * unit, dotMinor = 1f * unit;
        for (int row = 0; row < h; row++)
        for (int col = 0; col < w; col++)
        {
            int x = col, y = h - 1 - row;
            var t = data.Tile(x, y);
            if (string.IsNullOrEmpty(t.roadClass)) continue;
            bool tb = BankStreet(x, y, t);
            Vector2 a = Centre(x, y);
            for (int k = 0; k < 2; k++)
            {
                int nx = k == 0 ? x + 1 : x, ny = k == 0 ? y : y - 1;      // east, then south
                if (nx >= w || ny < 0) continue;
                var n = data.Tile(nx, ny);
                if (string.IsNullOrEmpty(n.roadClass)) continue;
                bool isSoft = tb || BankStreet(nx, ny, n) || (wet[Index(x, y)] && wet[Index(nx, ny)] && !ShareRoadBridge(t, n));
                bool isBig = t.gameRoad && n.gameRoad && !isSoft;
                Color32 c = isBig || isSoft ? Road : RoadMinor;
                Vector2 b = Centre(nx, ny);
                if (isSoft) roads.Dashed(a, b, soft, c, 1f * unit, 5f * unit, true);
                else roads.Segment(a, b, isBig ? big : minor, c);
            }
            if (!tb) roads.Disc(a, t.gameRoad ? dotMajor : dotMinor, t.gameRoad ? Road : RoadMinor);
        }
        roads.Apply();
    }

    /// <summary>Bridges as bars, per the visualizer: each tile joins its bridge neighbours (a
    /// diagonal only where no square neighbour links them); an end on a water tile runs on to the
    /// tile's far edge; a one-tile bridge lies across the water toward the banks, else along the
    /// road. Closed: red with a cross on its middle tile. Rail: dashed.</summary>
    void BuildBridges(ScenarioRound round)
    {
        bridges.Clear();
        var closed = round.ClosedBridges;
        float width = Mathf.Max(3f, px / 4f) * unit, half = 0.5f * cell;
        foreach (var b in data.Package.bridges ?? new ScenarioPackageBridges[0])
        {
            if (b.cells == null || b.cells.Length == 0) continue;
            bool isClosed = closed != null && Contains(closed, b.id);
            bool rail = b.kind == "rail";
            Color32 c = isClosed ? Closed : Bridge;
            var set = new HashSet<long>();
            foreach (var p in b.cells) set.Add(Key(p.row, p.col));
            bool Has(int r, int cc) => set.Contains(Key(r, cc));

            foreach (var p in b.cells)
            {
                int r = p.row, col = p.col;
                Vector2 centre = Centre(col, data.GameYOf(r));
                var dirs = new List<Vector2Int>();         // (dc, dr): canvas directions, rows down
                foreach (var d in Square) if (Has(r + d.y, col + d.x)) dirs.Add(d);
                foreach (var d in Diagonal)
                    if (Has(r + d.y, col + d.x) && !Has(r, col + d.x) && !Has(r + d.y, col)) dirs.Add(d);
                foreach (var d in dirs) Bar(centre, centre + Down(d) * half, width, c, rail);
                if (dirs.Count == 1 && WetRow(r, col)) Bar(centre, centre - Down(dirs[0]) * half, width, c, rail);
                if (dirs.Count == 0)
                {
                    bool banksH = !WetRow(r, col - 1) && !WetRow(r, col + 1), banksV = !WetRow(r - 1, col) && !WetRow(r + 1, col);
                    bool horiz = banksH != banksV ? banksH
                               : RoadRow(r, col - 1) + RoadRow(r, col + 1) >= RoadRow(r - 1, col) + RoadRow(r + 1, col);
                    float len = WetRow(r, col) ? 0.5f * cell : 0.3f * cell;
                    Vector2 off = horiz ? new Vector2(len, 0f) : new Vector2(0f, len);
                    Bar(centre - off, centre + off, width, c, rail);
                }
            }
            if (isClosed)
            {
                var m = b.cells[b.cells.Length / 2];
                Vector2 x0 = Centre(m.col, data.GameYOf(m.row));
                float s = 0.35f * cell, lw = 3f * unit;
                bridges.Segment(x0 + new Vector2(-s, s), x0 + new Vector2(s, -s), lw, Closed);
                bridges.Segment(x0 + new Vector2(s, s), x0 + new Vector2(-s, -s), lw, Closed);
            }
        }
        bridges.Apply();
    }

    static readonly Vector2Int[] Square = { new Vector2Int(1, 0), new Vector2Int(0, 1), new Vector2Int(-1, 0), new Vector2Int(0, -1) };
    static readonly Vector2Int[] Diagonal = { new Vector2Int(1, 1), new Vector2Int(-1, 1), new Vector2Int(1, -1), new Vector2Int(-1, -1) };

    /// <summary>A canvas direction (columns right, rows down) in world terms (y up).</summary>
    static Vector2 Down(Vector2Int d) => new Vector2(d.x, -d.y);

    void Bar(Vector2 a, Vector2 b, float width, Color32 c, bool rail)
    {
        // The canvas restarts its dash pattern on each piece; dashes are px/4 with gaps of px/6.
        if (rail) bridges.Dashed(a, b, width, c, 0.25f * cell, cell / 6f, false);
        else bridges.Segment(a, b, width, c);
    }

    /// <summary>The lines that keep one width on screen: river banks (2 px), community
    /// boundaries (2 px) and the grid (1 px, fainter over a photo).</summary>
    void BuildScreenLines()
    {
        var cam = Camera.main;
        float ortho = cam != null && cam.orthographic ? cam.orthographicSize : 10f;
        builtOrtho = ortho;
        float pixel = 2f * ortho / ReferenceHeight;
        float half = 0.5f * cell;
        int w = data.Width, h = data.Height;

        banks.Clear();
        float bw = 2f * pixel;
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            if (!wet[Index(x, y)]) continue;
            Vector2 c = Centre(x, y);
            if (x + 1 < w && !wet[Index(x + 1, y)]) banks.Segment(c + new Vector2(half, -half), c + new Vector2(half, half), bw, Bank);
            if (x > 0 && !wet[Index(x - 1, y)]) banks.Segment(c + new Vector2(-half, -half), c + new Vector2(-half, half), bw, Bank);
            if (y + 1 < h && !wet[Index(x, y + 1)]) banks.Segment(c + new Vector2(-half, half), c + new Vector2(half, half), bw, Bank);
            if (y > 0 && !wet[Index(x, y - 1)]) banks.Segment(c + new Vector2(-half, -half), c + new Vector2(half, -half), bw, Bank);
        }
        banks.Apply();

        communityLines.Clear();
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            string id = data.Tile(x, y).communityId ?? "";
            Vector2 c = Centre(x, y);
            if (x + 1 < w && Differ(id, data.Tile(x + 1, y).communityId))
                communityLines.Segment(c + new Vector2(half, -half), c + new Vector2(half, half), bw, Community);
            if (y + 1 < h && Differ(id, data.Tile(x, y + 1).communityId))
                communityLines.Segment(c + new Vector2(-half, half), c + new Vector2(half, half), bw, Community);
        }
        communityLines.Apply();

        // Horizontal lines whole, vertical ones between them, so crossings aren't blended twice.
        grid.Clear();
        Color g = GridLine;
        g.a = basemap != null && basemap.Shown ? GridAlphaOverPhoto : GridAlpha;
        float gw = pixel;
        Vector2 sw = Centre(0, 0) - new Vector2(half, half);
        float right = sw.x + w * cell, top = sw.y + h * cell;
        for (int r = 0; r <= h; r++)
        {
            float y = sw.y + r * cell;
            grid.Rect(new Vector2(sw.x, y - 0.5f * gw), new Vector2(right, y + 0.5f * gw), g);
        }
        for (int col = 0; col <= w; col++)
        {
            float x = sw.x + col * cell;
            for (int r = 0; r < h; r++)
            {
                float y0 = sw.y + r * cell + 0.5f * gw, y1 = sw.y + (r + 1) * cell - 0.5f * gw;
                if (y1 > y0) grid.Rect(new Vector2(x - 0.5f * gw, y0), new Vector2(x + 0.5f * gw, y1), g);
            }
        }
        grid.Apply();
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    /// <summary>A street drawn inside a river tile: water in this round and no road bridge.</summary>
    bool BankStreet(int x, int y, ScenarioPackageTiles t) => wet[Index(x, y)] && !HasRoadBridge(t);

    bool HasRoadBridge(ScenarioPackageTiles t)
    {
        if (t.bridgeIds == null) return false;
        foreach (string id in t.bridgeIds) if (roadBridgeIds.Contains(id)) return true;
        return false;
    }

    /// <summary>Two river tiles side by side are joined only on the same road bridge.</summary>
    bool ShareRoadBridge(ScenarioPackageTiles a, ScenarioPackageTiles b)
    {
        if (a.bridgeIds == null || b.bridgeIds == null) return false;
        foreach (string id in a.bridgeIds)
            if (roadBridgeIds.Contains(id) && System.Array.IndexOf(b.bridgeIds, id) >= 0) return true;
        return false;
    }

    static bool Differ(string a, string b) => (a ?? "") != (b ?? "") && (!string.IsNullOrEmpty(a) || !string.IsNullOrEmpty(b));

    static bool Contains(IReadOnlyCollection<string> set, string id)
    {
        if (set is HashSet<string> hs) return hs.Contains(id);
        foreach (string s in set) if (s == id) return true;
        return false;
    }

    /// <summary>Water at a package row and column (false off the map).</summary>
    bool WetRow(int row, int col) => row >= 0 && col >= 0 && row < data.Height && col < data.Width && wet[Index(col, data.GameYOf(row))];

    int RoadRow(int row, int col) =>
        row >= 0 && col >= 0 && row < data.Height && col < data.Width &&
        !string.IsNullOrEmpty(data.Tile(col, data.GameYOf(row)).roadClass) ? 1 : 0;

    int Index(int x, int y) => y * data.Width + x;
    static long Key(int row, int col) => ((long)row << 32) ^ (uint)col;
    Vector2 Centre(int x, int y) => applier.GridToWorld(x, y);
    Vector3Int Cell(Tilemap map, int x, int y) => map.WorldToCell(applier.GridToWorld(x, y));

    void HideTodaysTilemaps()
    {
        Hide(applier.groundTilemap);
        Hide(applier.roadTilemap);
        Hide(applier.blockingTilemap);
        var bridgeVisualizer = FindObjectOfType<BridgeTilemapVisualizer>();
        if (bridgeVisualizer != null) Hide(bridgeVisualizer.bridgeTilemap);
    }

    static void Hide(Tilemap map)
    {
        var r = map != null ? map.GetComponent<TilemapRenderer>() : null;
        if (r != null) r.enabled = false;
    }

    /// <summary>The canvas's rgb(mix(lo, hi, t)): each channel rounded to a whole 0-255 value.</summary>
    static Color Mix255(Color a, Color b, float t)
    {
        float Ch(float u, float v) => Mathf.Round((u + (v - u) * t) * 255f) / 255f;
        return new Color(Ch(a.r, b.r), Ch(a.g, b.g), Ch(a.b, b.b), 1f);
    }

    /// <summary>CSS hsl(): hue in degrees, saturation and lightness 0-1.</summary>
    static Color Hsl(float hue, float s, float l)
    {
        float c = (1f - Mathf.Abs(2f * l - 1f)) * s;
        float hp = hue / 60f;
        float x = c * (1f - Mathf.Abs(hp % 2f - 1f));
        float r = 0, g = 0, b = 0;
        if (hp < 1) { r = c; g = x; } else if (hp < 2) { r = x; g = c; } else if (hp < 3) { g = c; b = x; }
        else if (hp < 4) { g = x; b = c; } else if (hp < 5) { r = x; b = c; } else { r = c; b = x; }
        float m = l - c / 2f;
        return new Color(r + m, g + m, b + m, 1f);
    }

    static Color Hex(string html) => ScenarioMapOverlay.Hex(html);
}
