using System.Text;
using Cora.Scenario;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.Tilemaps;

/// <summary>
/// The hover tooltip on a scenario map (Phase 3), after the real_flood_sim visualizer's: tile and
/// elevation; water, flood depth and class, or dry; road; bridges; community; facilities; and
/// whether vehicles pass. The flood, bridge-state and vehicle lines describe the round on the
/// scheduled flood's stepper. In procedural mode there is no package round, so only the static
/// tile is described. Hidden over UI and while the camera is being dragged.
/// Phase 4 adds, for placed objects: community population and its area highlighted on the map,
/// a site's uses, a capacity multiplier above 1, and how many of their cells are flooded.
///
/// Phase 7: by default the tooltip is a short summary of what a click there opens: the community
/// (name, residents, flooded tiles, open tasks) and the placed objects on the tile. Holding Alt
/// shows the full tile description above. The hovered community is outlined by
/// ScenarioCommunities instead of filled. Added by MapConfigApplier.ApplyScenario.
/// </summary>
public class ScenarioTileInspector : MonoBehaviour
{
    ScenarioData data;
    MapConfigApplier applier;
    ScenarioFloodView flood;
    MapCameraController cameraControl;
    Camera cam;

    ScenarioPlacement placement;
    TextMeshProUGUI text;
    RectTransform panel;
    Vector2Int shownCell = new Vector2Int(int.MinValue, int.MinValue);
    int shownRound = int.MinValue, shownVersion = int.MinValue;
    bool shownDetails;

    const string DetailsHint = "<size=75%><color=#9fb0b8>Alt: tile details</color></size>";

    public void Init(ScenarioData scenario, MapConfigApplier mapApplier, ScenarioFloodView scheduledFlood,
                     ScenarioPlacement placed)
    {
        data = scenario;
        applier = mapApplier;
        flood = scheduledFlood;
        placement = placed;
        text = ScenarioOverlayUI.Panel("ScenarioTileTooltip", new Vector2(0.5f, 0.5f), new Vector2(0f, 1f), out panel, 20f);
        panel.gameObject.SetActive(false);
    }

    void Update()
    {
        if (data == null) return;
        if (cam == null)
        {
            cam = Camera.main;
            if (cam == null) return;
            cam.TryGetComponent(out cameraControl);
        }

        var communities = ScenarioCommunities.Instance;
        bool overUI = EventSystem.current != null && EventSystem.current.IsPointerOverGameObject();
        bool dragging = cameraControl != null && cameraControl.IsDragging;
        Vector2Int cell = applier.WorldToGrid(cam.ScreenToWorldPoint(Input.mousePosition));
        if (overUI || dragging || !data.InBounds(cell.x, cell.y))
        {
            if (panel.gameObject.activeSelf) panel.gameObject.SetActive(false);
            if (communities != null) communities.SetHover(null);
            return;
        }
        if (communities != null) communities.SetHover(communities.At(cell.x, cell.y));

        bool details = Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt);
        int round = flood != null ? flood.RoundIndex : -1;
        int version = communities != null ? communities.Version : 0;
        if (cell != shownCell || round != shownRound || details != shownDetails || version != shownVersion)
        {
            text.text = details ? Describe(cell.x, cell.y) : Summary(cell.x, cell.y);
            ScenarioOverlayUI.Fit(panel, text);
            shownCell = cell;
            shownRound = round;
            shownDetails = details;
            shownVersion = version;
        }
        bool any = !string.IsNullOrEmpty(text.text);
        if (panel.gameObject.activeSelf != any) panel.gameObject.SetActive(any);
        if (any) Place(Input.mousePosition);
    }

    /// <summary>What a click here opens, in a few lines: the community and the objects on the tile.</summary>
    string Summary(int x, int y)
    {
        var t = data.Tile(x, y);
        var sb = new StringBuilder();
        var c = ScenarioCommunities.Instance != null ? ScenarioCommunities.Instance.At(x, y) : null;
        if (c != null)
        {
            int residents = c.Building != null ? c.Building.GetCurrentPopulation() : c.Placed.Population;
            sb.Append("<b>").Append(c.Name).Append("</b>");
            sb.Append($"\n{residents:N0} residents · ")
              .Append(c.Flooded == 0 ? "not flooded" : $"{c.Flooded} of {c.Placed.Cells.Count} tiles flooded");
            if (c.OpenTasks > 0) sb.Append($"\n{c.OpenTasks} open task{(c.OpenTasks == 1 ? "" : "s")}");
        }
        else if (t.permanentWater)
        {
            sb.Append("River");
        }

        if (t.facilityIds != null && placement != null)
        {
            int shown = 0, more = 0;
            foreach (string id in t.facilityIds)
            {
                if (!placement.TryGet(id, out var pf) || pf.Kind == PlacedKind.Community) continue;
                if (shown == 3) { more++; continue; }
                string kind = pf.Kind == PlacedKind.Motel ? "motel" : $"site: {Uses(pf.Uses)}";
                sb.Append(sb.Length > 0 ? "\n" : "").Append($"{pf.Name} ({kind})");
                shown++;
            }
            if (more > 0) sb.Append($"\nand {more} more");
        }

        if (sb.Length == 0) return "";
        return sb.Append('\n').Append(DetailsHint).ToString();
    }

    string Describe(int x, int y)
    {
        var t = data.Tile(x, y);
        ScenarioRound round = flood != null ? flood.Current : null;
        TileState? s = round != null ? round.Tile(x, y) : (TileState?)null;

        var sb = new StringBuilder();
        sb.Append($"Tile ({x}, {y})   {t.elevationM:F1} m");
        if (s.HasValue)
        {
            var v = s.Value;
            sb.Append('\n').Append(v.PermanentWater ? "river / water"
                : v.Flooded ? $"flooded {v.DepthM:F1} m (class {v.DepthClass})" : "dry");
        }
        else if (t.permanentWater)
        {
            sb.Append("\nriver / water");
        }

        if (!string.IsNullOrEmpty(t.roadClass))
            sb.Append($"\nroad: {t.roadClass}{(t.gameRoad ? "" : " (not a game road)")}");

        if (t.bridgeIds != null)
            foreach (string id in t.bridgeIds)
            {
                if (!data.TryGetBridge(id, out var b)) continue;
                string name = string.IsNullOrEmpty(b.name) ? id : b.name;
                string state = round == null ? "" : round.IsBridgeClosed(id) ? ", closed" : ", open";
                sb.Append($"\nbridge: {name} ({b.kind}{state})");
            }

        if (!string.IsNullOrEmpty(t.communityId) && data.TryGetCommunity(t.communityId, out var community))
        {
            if (placement != null && placement.TryGet(t.communityId, out var pc))
            {
                // a block group named after a place: keep its census name in sight
                string census = !string.IsNullOrEmpty(community.placeLabel) && community.displayName != pc.Name
                    ? $" ({community.displayName})" : "";
                sb.Append($"\n{pc.Name}{census}: {pc.Population:N0} people{Flooded(pc, round, "tiles")}");
            }
            else
                sb.Append('\n').Append(string.IsNullOrEmpty(community.displayName) ? t.communityId : community.displayName);
        }

        if (t.facilityIds != null)
            foreach (string id in t.facilityIds)
            {
                if (!data.TryGetFacility(id, out var f)) continue;
                PlacedFacility pf = null;
                bool placed = placement != null && placement.TryGet(id, out pf);
                sb.Append('\n').Append(placed ? pf.Name : string.IsNullOrEmpty(f.displayName) ? id : f.displayName);
                if (round != null && !string.IsNullOrEmpty(f.historicalRef) &&
                    round.FacilityStatus.TryGetValue(f.historicalRef, out string status))
                    sb.Append($" (now {status.Replace('_', ' ')})");
                if (!placed) continue;
                if (pf.Kind == PlacedKind.Site) sb.Append($"\n  site: {Uses(pf.Uses)}");
                else if (pf.Kind == PlacedKind.Motel) sb.Append("\n  motel");
                if (pf.CapacityMultiplier > 1) sb.Append($", capacity {pf.CapacityMultiplier}x");
                sb.Append(Flooded(pf, round, "cells"));
            }

        if (s.HasValue)
        {
            var v = s.Value;
            string why = v.RoadClosed ? " (road closed)" : v.BridgeClosed ? " (bridge closed)"
                       : v.KeptOpen ? " (kept open)" : "";
            sb.Append($"\nvehicles: {(v.VehiclePassable ? "pass" : "blocked")}{why}");
        }
        return sb.ToString();
    }

    /// <summary>", 3 of 12 tiles flooded" in the round shown, or nothing.</summary>
    static string Flooded(PlacedFacility p, ScenarioRound round, string unit)
    {
        int n = ScenarioPlacement.FloodedCells(p, round);
        return n == 0 ? "" : $", {n} of {p.Cells.Count} {unit} flooded";
    }

    static string Uses(SiteUses uses)
    {
        if (uses == SiteUses.None) return "nothing can be opened here";
        var names = new System.Collections.Generic.List<string>();
        if ((uses & SiteUses.Shelter) != 0) names.Add("shelter");
        if ((uses & SiteUses.Kitchen) != 0) names.Add("kitchen");
        if ((uses & SiteUses.Casework) != 0) names.Add("casework");
        return string.Join(", ", names);
    }

    /// <summary>Below and right of the pointer, flipped to stay on screen.</summary>
    void Place(Vector2 screen)
    {
        Vector2 p = ScenarioOverlayUI.ScreenToCanvas(screen) + new Vector2(18f, -18f);
        Rect area = ((RectTransform)ScenarioOverlayUI.Canvas.transform).rect;
        Vector2 size = panel.sizeDelta;
        if (p.x + size.x > area.xMax) p.x -= size.x + 36f;
        if (p.y - size.y < area.yMin) p.y += size.y + 36f;
        panel.anchoredPosition = p;
    }
}
