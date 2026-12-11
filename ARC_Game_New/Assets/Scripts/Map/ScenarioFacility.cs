using Cora.Scenario;
using UnityEngine;

/// <summary>
/// The package object behind a community, site or motel on a scenario map (Phase 4): its id,
/// name, cells, uses and capacity multiplier. Added by MapConfigApplier.ApplyScenario. Today's
/// objects don't have one, so every check against it leaves today's game unchanged.
/// </summary>
public class ScenarioFacility : MonoBehaviour
{
    public PlacedFacility Placed { get; private set; }
    /// <summary>The world size the object's sprites were fitted to; a building opened on the
    /// site is fitted to the same.</summary>
    public float FitSize { get; private set; }
    /// <summary>The access cell in tilemap cells, for RoadConnection.</summary>
    public Vector3Int AccessCell { get; private set; }

    public string Id => Placed?.Id;
    public string DisplayName => Placed?.Name;

    public void Init(PlacedFacility placed, float fitSize, Vector3Int accessCell)
    {
        Placed = placed;
        FitSize = fitSize;
        AccessCell = accessCell;
        var road = GetComponent<RoadConnection>();
        if (road != null) road.SetAccessCell(accessCell);
    }

    public static SiteUses UseOf(BuildingType type) => type switch
    {
        BuildingType.Shelter => SiteUses.Shelter,
        BuildingType.Kitchen => SiteUses.Kitchen,
        BuildingType.CaseworkSite => SiteUses.Casework,
        _ => SiteUses.None,
    };

    /// <summary>Whether a building of this type can be opened here (sites only).</summary>
    public bool AllowsBuilding(BuildingType type)
    {
        if (Placed == null || Placed.Kind != PlacedKind.Site) return false;
        SiteUses use = UseOf(type);
        return use != SiteUses.None && (Placed.Uses & use) != 0;
    }

    /// <summary>Gives a building just opened on this site (before its Start) the site's size,
    /// capacity multiplier and access cell.</summary>
    public void ApplyToBuilding(GameObject building)
    {
        if (building == null || Placed == null) return;
        FitSprites(building, FitSize);
        MultiplyCapacities(building.GetComponent<BuildingResourceStorage>(), Placed.CapacityMultiplier);
        var road = building.GetComponent<RoadConnection>();
        if (road != null) road.SetAccessCell(AccessCell);
    }

    /// <summary>Multiplies a storage's authored capacities. Call before the storage's Start, which
    /// reads them.</summary>
    public static void MultiplyCapacities(BuildingResourceStorage storage, int multiplier)
    {
        if (storage == null || multiplier == 1) return;
        foreach (var c in storage.resourceCapacities) c.maxCapacity *= multiplier;
    }

    /// <summary>Scales an object so its largest sprite (the building itself; the others are
    /// small status icons) fits a square of the given world size.</summary>
    public static void FitSprites(GameObject go, float size)
    {
        if (size <= 0f) return;
        float extent = 0f;
        foreach (var r in go.GetComponentsInChildren<SpriteRenderer>(true))
            extent = Mathf.Max(extent, r.bounds.size.x, r.bounds.size.y);
        if (extent <= 0f) return;
        go.transform.localScale *= size / extent;
    }
}
