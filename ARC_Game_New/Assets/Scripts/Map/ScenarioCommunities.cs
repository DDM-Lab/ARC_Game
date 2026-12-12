using System.Collections.Generic;
using Cora.Scenario;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.Tilemaps;
using UnityEngine.UI;

/// <summary>
/// Communities on a scenario map as areas with a state (Phase 7). A package community is an area
/// of tiles (1 to 418 in Cedar Rapids), not a building, so:
/// <list type="bullet">
/// <item><b>Quiet</b> (no flooded tiles, no open tasks): only the visualizer's boundary
/// (ScenarioMapStyle). Its marker, collider and label are hidden.</item>
/// <item><b>Affected</b> (flooded tiles this round, by the same count that lets it raise tasks,
/// or open tasks): an orange outline and tint, its marker at a readable size on screen, a badge
/// with its open tasks, and its name when zoomed in. Clicking the badge opens the agent
/// conversation panel on the community's most recent open task and blinks all of its open tasks.</item>
/// <item><b>Hovered</b>: a white outline (ScenarioTileInspector reports the hovered cell).</item>
/// <item><b>Selected</b> (its info panel is open): a bold white outline and a light fill.</item>
/// </list>
/// A click anywhere in a community's area opens its panel, and a second click closes it; on
/// release, never after a drag.
/// Icons with colliders on top (sites, motels, opened buildings, vehicles, affected markers) take
/// their own clicks. FacilityInfoManager's own press-and-radius picking is off on a scenario map.
/// Added by MapConfigApplier.ApplyScenario; <see cref="Instance"/> is null on today's map.
/// </summary>
public class ScenarioCommunities : MonoBehaviour
{
    public static ScenarioCommunities Instance { get; private set; }

    /// <summary>One community on the map and its state this round.</summary>
    public sealed class Community
    {
        public PlacedFacility Placed;
        public ScenarioFacility Facility;
        public PrebuiltBuilding Building;
        public string Name;
        public int Flooded;
        public int OpenTasks;
        public bool Affected;
        internal Vector3 BaseScale;
        internal SpriteRenderer[] Sprites;
        internal Collider2D[] Colliders;
        internal RectTransform BadgePanel;
        internal TextMeshProUGUI BadgeText;
    }

    // The visualizer has no states; orange marks a community that needs attention.
    static readonly Color32 AffectedLine = Hex("#e67e22"), HoverLine = Hex("#ffffff"),
                            SelectedLine = Hex("#ffffff"), FlashLine = Hex("#ffd54a");
    // Faint: affected block groups can be large and mostly dry, and the flood should still read.
    static readonly Color AffectedFill = ScenarioMapOverlay.Hex("#e67e22", 0.06f);
    static readonly Color SelectedFill = ScenarioMapOverlay.Hex("#ffffff", 0.08f);
    const float AffectedLinePx = 2.5f, HoverLinePx = 2f, SelectedLinePx = 3.5f, FlashLinePx = 4.5f;
    /// <summary>An affected community's marker is at least this many pixels (at 1080 p) across.</summary>
    const float MarkerMinPx = 40f;
    const float ReferenceHeight = 1080f;
    const float PollSeconds = 0.5f;
    /// <summary>In HUD canvas units (1440 x 1024, matched on height): 15 px at 1080 p, as before.</summary>
    const float BadgeFontSize = 14.2f;

    readonly List<Community> communities = new List<Community>();
    readonly Dictionary<string, Community> byId = new Dictionary<string, Community>();
    readonly HashSet<Transform> quietTransforms = new HashSet<Transform>();
    Community[] cellOwner;          // by game cell (y * width + x)
    ScenarioData data;
    MapConfigApplier applier;
    Tilemap affectedFill, selectedFill;
    ScenarioLineMesh affectedLines, hoverLines, selectedLines, flashLines;
    Community hovered, selected, flash;
    float flashUntil;
    float builtOrtho = -1f, scaledOrtho = -1f;
    float nextPoll;
    bool dirty = true, linesDirty = true;
    RectTransform badgeLayer;
    Canvas badgeCanvas;

    /// <summary>Goes up whenever a community's flooded tiles, open tasks or state change.</summary>
    public int Version { get; private set; }

    public void Init(ScenarioData scenario, MapConfigApplier mapApplier, ScenarioPlacement placement)
    {
        Instance = this;
        data = scenario;
        applier = mapApplier;
        cellOwner = new Community[data.Width * data.Height];

        foreach (var sf in FindObjectsOfType<ScenarioFacility>())
        {
            if (sf.Placed == null || sf.Placed.Kind != PlacedKind.Community) continue;
            var c = new Community
            {
                Placed = sf.Placed,
                Facility = sf,
                Building = sf.GetComponent<PrebuiltBuilding>(),
                Name = sf.gameObject.name,
                BaseScale = sf.transform.localScale,
                Sprites = sf.GetComponentsInChildren<SpriteRenderer>(true),
                Colliders = sf.GetComponentsInChildren<Collider2D>(true),
            };
            communities.Add(c);
            byId[c.Placed.Id] = c;
            foreach (var cell in c.Placed.Cells)
                if (data.InBounds(cell.x, cell.y)) cellOwner[cell.y * data.Width + cell.x] = c;
            SetMarker(c, false);
        }

        var material = applier.groundTilemap != null ? applier.groundTilemap.GetComponent<TilemapRenderer>()?.sharedMaterial : null;
        var root = new GameObject("ScenarioCommunities").transform;
        affectedFill = ScenarioMapOverlay.Create("ScenarioAffectedCommunities", applier.groundTilemap, ScenarioMapStyle.AffectedFillOrder);
        selectedFill = ScenarioMapOverlay.Create("ScenarioSelectedCommunity", applier.groundTilemap, ScenarioMapStyle.SelectedFillOrder);
        affectedLines = new ScenarioLineMesh("ScenarioAffectedOutlines", root, ScenarioMapStyle.AffectedLineOrder, material);
        hoverLines = new ScenarioLineMesh("ScenarioHoverOutline", root, ScenarioMapStyle.HoverLineOrder, material);
        selectedLines = new ScenarioLineMesh("ScenarioSelectedOutline", root, ScenarioMapStyle.SelectedLineOrder, material);
        flashLines = new ScenarioLineMesh("ScenarioFlashOutline", root, ScenarioMapStyle.FlashOrder, material);

        if (TaskSystem.Instance != null)
        {
            TaskSystem.Instance.OnTaskCreated += MarkDirty;
            TaskSystem.Instance.OnTaskCompleted += MarkDirty;
            TaskSystem.Instance.OnTaskExpired += MarkDirty;
        }
        Debug.Log($"[ScenarioMap] Communities as areas: {communities.Count}; markers show only on affected ones.");
    }

    void OnDestroy()
    {
        if (Instance == this) Instance = null;
        if (badgeLayer != null) Destroy(badgeLayer.gameObject);
        if (TaskSystem.Instance != null)
        {
            TaskSystem.Instance.OnTaskCreated -= MarkDirty;
            TaskSystem.Instance.OnTaskCompleted -= MarkDirty;
            TaskSystem.Instance.OnTaskExpired -= MarkDirty;
        }
    }

    void MarkDirty(GameTask _) => dirty = true;

    // ── Queries ───────────────────────────────────────────────────────────────

    /// <summary>The community owning a game cell, or null.</summary>
    public Community At(int x, int y) => data != null && data.InBounds(x, y) ? cellOwner[y * data.Width + x] : null;

    public bool TryGet(string id, out Community community) => byId.TryGetValue(id ?? "", out community);

    /// <summary>The community behind a facility object, or null.</summary>
    public Community Of(MonoBehaviour facility)
    {
        if (facility == null) return null;
        var sf = facility.GetComponent<ScenarioFacility>();
        return sf != null && sf.Placed != null && TryGet(sf.Placed.Id, out var c) ? c : null;
    }

    /// <summary>For PlacedBuildingLabel: a quiet community's label stays hidden.</summary>
    public static bool HidesLabel(Transform target) => Instance != null && target != null && Instance.quietTransforms.Contains(target);

    /// <summary>The hovered community (from ScenarioTileInspector), or null.</summary>
    public void SetHover(Community c)
    {
        if (c == hovered) return;
        hovered = c;
        BuildOutline(hoverLines, hovered, HoverLinePx, HoverLine);
    }

    /// <summary>Outlines a community in yellow for a while (a task's "show on map").</summary>
    public void Flash(Community c, float seconds)
    {
        flash = c;
        flashUntil = Time.realtimeSinceStartup + seconds;
        if (c != null) Debug.Log($"[ScenarioMap] Showing {c.Name} on the map ({c.Placed.Cells.Count} tiles) for {seconds:F1} s");
    }

    /// <summary>Re-reads flooded tiles and open tasks now (ScenarioClock calls it as a round is applied).</summary>
    public void Refresh()
    {
        dirty = false;
        nextPoll = Time.realtimeSinceStartup + PollSeconds;
        var clock = ScenarioClock.Instance;
        var open = new Dictionary<string, int>();
        var tasks = TaskSystem.Instance != null ? TaskSystem.Instance.GetAllActiveTasks() : null;
        if (tasks != null)
            foreach (var t in tasks)
            {
                if (t == null || t.taskType == TaskType.Alert || string.IsNullOrEmpty(t.affectedFacility)) continue;
                open.TryGetValue(t.affectedFacility, out int n);
                open[t.affectedFacility] = n + 1;
            }

        bool statesChanged = false;
        foreach (var c in communities)
        {
            int flooded = clock != null ? clock.FootprintFloodCount(c.Facility) : 0;
            open.TryGetValue(c.Name, out int tasksOpen);
            if (flooded != c.Flooded || tasksOpen != c.OpenTasks)
            {
                c.Flooded = flooded;
                c.OpenTasks = tasksOpen;
                Version++;
            }
            bool affected = flooded > 0 || tasksOpen > 0;
            if (affected != c.Affected)
            {
                c.Affected = affected;
                SetMarker(c, affected);
                statesChanged = true;
                Version++;
            }
            UpdateBadgeText(c);
        }
        if (statesChanged)
        {
            PaintAffected();
            linesDirty = true;
            scaledOrtho = -1f;
        }
    }

    // ── Frame ─────────────────────────────────────────────────────────────────

    void Update()
    {
        if (data == null) return;
        if (dirty || Time.realtimeSinceStartup >= nextPoll) Refresh();
        if (Input.GetMouseButtonUp(0)) OnRelease();
    }

    void LateUpdate()
    {
        if (data == null) return;
        var cam = Camera.main;
        float ortho = cam != null && cam.orthographic ? cam.orthographicSize : 10f;

        // The selected community follows the info panel.
        var fim = FacilityInfoManager.Instance;
        Community sel = fim != null && fim.IsPanelOpen() ? Of(fim.GetCurrentSelectedFacility()) : null;
        if (sel != selected)
        {
            selected = sel;
            PaintSelected();
            BuildOutline(selectedLines, selected, SelectedLinePx, SelectedLine, ortho);
        }

        if (linesDirty || builtOrtho < 0f || Mathf.Abs(ortho - builtOrtho) > 0.02f * builtOrtho)
        {
            builtOrtho = ortho;
            linesDirty = false;
            BuildAffectedLines(ortho);
            BuildOutline(hoverLines, hovered, HoverLinePx, HoverLine, ortho);
            BuildOutline(selectedLines, selected, SelectedLinePx, SelectedLine, ortho);
        }

        if (!Mathf.Approximately(ortho, scaledOrtho))
        {
            scaledOrtho = ortho;
            ScaleMarkers(ortho);
        }
        PlaceBadges(cam);

        if (flash != null)
        {
            if (Time.realtimeSinceStartup >= flashUntil) flash = null;
            // Pulses three times a second between 65% and full, like the sprite pulse on today's map.
            Color32 c = FlashLine;
            c.a = (byte)(255f * (0.825f + 0.175f * Mathf.Sin(Time.realtimeSinceStartup * 3f * Mathf.PI * 2f)));
            BuildOutline(flashLines, flash, FlashLinePx, c, ortho);
        }
        else if (flashLines.Visible)
        {
            BuildOutline(flashLines, null, 0f, FlashLine, ortho);
        }
    }

    // ── Clicks ────────────────────────────────────────────────────────────────

    /// <summary>A release that wasn't a drag of the map, not over UI. Objects with a collider take
    /// their own clicks; elsewhere the community under the pointer opens, or the panel closes.</summary>
    void OnRelease()
    {
        if (!MapCameraController.ClickOnRelease) return;
        if (EventSystem.current != null && EventSystem.current.IsPointerOverGameObject()) return;
        var cam = Camera.main;
        if (cam == null) return;
        Vector3 world = cam.ScreenToWorldPoint(Input.mousePosition);
        var hit = Physics2D.OverlapPoint(world);
        var fim = FacilityInfoManager.Instance;
        if (hit != null)
        {
            bool facility = hit.GetComponentInParent<PrebuiltBuilding>() != null || hit.GetComponentInParent<Building>() != null;
            if (!facility && fim != null && fim.IsPanelOpen()) fim.CloseFacilityPanel();
            return;
        }
        Vector2Int cell = applier.WorldToGrid(world);
        var c = At(cell.x, cell.y);
        if (c != null && c.Building != null && fim != null)
        {
            // A second click on the open community closes it: nearly every tile belongs to one.
            if (fim.IsPanelOpen() && fim.GetCurrentSelectedFacility() == c.Building) fim.CloseFacilityPanel();
            else fim.OnFacilityClick(c.Building);
        }
        else if (fim != null && fim.IsPanelOpen())
        {
            fim.CloseFacilityPanel();
        }
    }

    // ── Markers and badges ────────────────────────────────────────────────────

    void SetMarker(Community c, bool shown)
    {
        foreach (var r in c.Sprites) if (r != null) r.enabled = shown;
        foreach (var col in c.Colliders) if (col != null) col.enabled = shown;
        if (shown) quietTransforms.Remove(c.Facility.transform);
        else quietTransforms.Add(c.Facility.transform);
        if (!shown && c.BadgePanel != null) c.BadgePanel.gameObject.SetActive(false);
    }

    /// <summary>An affected marker keeps at least <see cref="MarkerMinPx"/> on screen, and never
    /// less than the cell size it was fitted to.</summary>
    void ScaleMarkers(float ortho)
    {
        float minWorld = MarkerMinPx * 2f * ortho / ReferenceHeight;
        foreach (var c in communities)
        {
            if (!c.Affected) continue;
            float fit = Mathf.Max(c.Facility.FitSize, 1e-4f);
            c.Facility.transform.localScale = c.BaseScale * (Mathf.Max(fit, minWorld) / fit);
        }
    }

    /// <summary>The badges' layer, created on first use. In MainScene it is in the HUD canvas right
    /// after the Building UI Overlay, so badges draw over the map, facilities and building overlays
    /// and under every other panel, which also take the clicks where they cover a badge. Without that
    /// overlay (a test scene) it is on the scenario overlay canvas. The map's info panels (photo
    /// credit, round label) go right after it, on ScenarioOverlayUI's info layer.</summary>
    public RectTransform BadgeLayer()
    {
        if (badgeLayer != null) return badgeLayer;
        Transform overlay = BuildingUIOverlay.Instance != null ? BuildingUIOverlay.Instance.uiContainer : null;
        Canvas hud = overlay != null ? overlay.GetComponentInParent<Canvas>() : null;
        if (hud != null) hud = hud.rootCanvas;
        badgeLayer = (RectTransform)new GameObject("CommunityTaskBadges", typeof(RectTransform)).transform;
        if (hud != null)
        {
            Transform child = overlay;
            while (child != null && child.parent != hud.transform) child = child.parent;
            badgeLayer.SetParent(hud.transform, false);
            badgeLayer.SetSiblingIndex(child != null ? child.GetSiblingIndex() + 1 : 0);
            badgeCanvas = hud;
        }
        else
        {
            badgeCanvas = ScenarioOverlayUI.Canvas;
            badgeLayer.SetParent(badgeCanvas.transform, false);
        }
        badgeLayer.anchorMin = Vector2.zero;
        badgeLayer.anchorMax = Vector2.one;
        badgeLayer.offsetMin = badgeLayer.offsetMax = Vector2.zero;
        Debug.Log($"[ScenarioMap] Community task badges in {badgeCanvas.name}, after " +
                  $"{(badgeLayer.GetSiblingIndex() > 0 ? badgeCanvas.transform.GetChild(badgeLayer.GetSiblingIndex() - 1).name : "nothing")}");
        return badgeLayer;
    }

    void UpdateBadgeText(Community c)
    {
        if (!c.Affected || c.OpenTasks <= 0)
        {
            if (c.BadgePanel != null) c.BadgePanel.gameObject.SetActive(false);
            return;
        }
        if (c.BadgePanel == null)
        {
            c.BadgeText = ScenarioOverlayUI.Panel("CommunityTasks " + c.Name, new Vector2(0.5f, 0.5f), new Vector2(0f, 0.5f),
                                                  out c.BadgePanel, BadgeFontSize, BadgeLayer());
            var image = c.BadgePanel.GetComponent<Image>();
            image.color = ScenarioMapOverlay.Hex("#e67e22", 0.95f);
            image.raycastTarget = true;
            var button = c.BadgePanel.gameObject.AddComponent<Button>();
            button.targetGraphic = image;
            // The arrow keys pan the map; they must not move UI focus from a clicked badge.
            button.navigation = new Navigation { mode = Navigation.Mode.None };
            var community = c;
            button.onClick.AddListener(() => OnBadgeClick(community));
            c.BadgeText.fontStyle = FontStyles.Bold;
        }
        string text = c.OpenTasks.ToString();
        if (c.BadgeText.text != text)
        {
            c.BadgeText.text = text;
            ScenarioOverlayUI.Fit(c.BadgePanel, c.BadgeText);
        }
    }

    /// <summary>A badge click opens the agent conversation panel on the community's most recent open
    /// task and blinks all of its open tasks.</summary>
    void OnBadgeClick(Community c)
    {
        var conversation = AgentConversationUI.Instance;
        bool shown = conversation != null && conversation.ShowFacilityTasks(c.Name);
        GameLogPanel.Instance?.LogUIInteraction("community_badge", "clicked",
            $"community={c.Name} | open_tasks={c.OpenTasks} | shown={(shown ? "yes" : "no")}");
    }

    /// <summary>Each badge sits just right of its marker (the name label is above it), hidden off screen.</summary>
    void PlaceBadges(Camera cam)
    {
        if (cam == null || badgeLayer == null) return;
        Camera uiCam = badgeCanvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : badgeCanvas.worldCamera;
        foreach (var c in communities)
        {
            if (c.BadgePanel == null) continue;
            bool want = c.Affected && c.OpenTasks > 0;
            if (want)
            {
                Vector3 p = c.Facility.transform.position;
                float half = 0.5f * Mathf.Max(c.Facility.FitSize, MarkerMinPx * 2f * cam.orthographicSize / ReferenceHeight);
                Vector3 vp = cam.WorldToViewportPoint(p + new Vector3(half, 0f, 0f));
                want = vp.z > 0f && vp.x >= 0f && vp.x <= 1f && vp.y >= 0f && vp.y <= 1f;
                if (want && RectTransformUtility.ScreenPointToLocalPointInRectangle(badgeLayer, cam.ViewportToScreenPoint(vp), uiCam, out Vector2 local))
                    c.BadgePanel.anchoredPosition = local + new Vector2(2f, 0f);
            }
            if (c.BadgePanel.gameObject.activeSelf != want) c.BadgePanel.gameObject.SetActive(want);
        }
    }

    // ── Areas ─────────────────────────────────────────────────────────────────

    void PaintAffected()
    {
        affectedFill.ClearAllTiles();
        var cells = new List<Vector3Int>();
        foreach (var c in communities)
        {
            if (!c.Affected) continue;
            foreach (var cell in c.Placed.Cells) cells.Add(affectedFill.WorldToCell(applier.GridToWorld(cell.x, cell.y)));
        }
        var colours = new Color[cells.Count];
        for (int i = 0; i < colours.Length; i++) colours[i] = AffectedFill;
        ScenarioMapOverlay.Fill(affectedFill, cells.ToArray(), ScenarioMapOverlay.SolidTile(), colours);
    }

    void PaintSelected()
    {
        selectedFill.ClearAllTiles();
        if (selected == null) return;
        var cells = new Vector3Int[selected.Placed.Cells.Count];
        var colours = new Color[cells.Length];
        for (int i = 0; i < cells.Length; i++)
        {
            var cell = selected.Placed.Cells[i];
            cells[i] = selectedFill.WorldToCell(applier.GridToWorld(cell.x, cell.y));
            colours[i] = SelectedFill;
        }
        ScenarioMapOverlay.Fill(selectedFill, cells, ScenarioMapOverlay.SolidTile(), colours);
    }

    void BuildAffectedLines(float ortho)
    {
        affectedLines.Clear();
        float w = AffectedLinePx * 2f * ortho / ReferenceHeight;
        foreach (var c in communities)
            if (c.Affected) AddOutline(affectedLines, c, w, AffectedLine);
        affectedLines.Apply();
    }

    void BuildOutline(ScenarioLineMesh mesh, Community c, float px, Color32 colour, float ortho = -1f)
    {
        if (ortho <= 0f)
        {
            var cam = Camera.main;
            ortho = cam != null && cam.orthographic ? cam.orthographicSize : 10f;
        }
        mesh.Clear();
        if (c != null) AddOutline(mesh, c, px * 2f * ortho / ReferenceHeight, colour);
        mesh.Apply();
        mesh.Visible = c != null;
    }

    /// <summary>The edges between a community's cells and any other cell, including the map's edge.</summary>
    void AddOutline(ScenarioLineMesh mesh, Community c, float width, Color32 colour)
    {
        float half = 0.5f * applier.cellWorldSize;
        foreach (var cell in c.Placed.Cells)
        {
            int x = cell.x, y = cell.y;
            Vector2 m = applier.GridToWorld(x, y);
            if (At(x + 1, y) != c) mesh.Segment(m + new Vector2(half, -half - width / 2f), m + new Vector2(half, half + width / 2f), width, colour);
            if (At(x - 1, y) != c) mesh.Segment(m + new Vector2(-half, -half - width / 2f), m + new Vector2(-half, half + width / 2f), width, colour);
            if (At(x, y + 1) != c) mesh.Segment(m + new Vector2(-half - width / 2f, half), m + new Vector2(half + width / 2f, half), width, colour);
            if (At(x, y - 1) != c) mesh.Segment(m + new Vector2(-half - width / 2f, -half), m + new Vector2(half + width / 2f, -half), width, colour);
        }
    }

    static Color32 Hex(string html) => ScenarioMapOverlay.Hex(html);
}
