using System;
using System.Collections.Generic;
using UnityEngine;

namespace Cora.Scenario
{
    /// <summary>The game object a package object becomes, from its <c>coraType</c>.</summary>
    public enum PlacedKind { Community, Site, Motel }

    /// <summary>The building types a site can be opened as.</summary>
    [Flags]
    public enum SiteUses { None = 0, Shelter = 1, Kitchen = 2, Casework = 4 }

    /// <summary>One package community or facility, as the game places it (game coordinates).</summary>
    public sealed class PlacedFacility
    {
        public PlacedKind Kind;
        /// <summary>The package id, e.g. "site-n354294559" or "comm-kirkwood-estates".</summary>
        public string Id;
        /// <summary>The package's name for it: a community's <c>placeLabel</c> if it has one, else the
        /// <c>displayName</c>, else the id. Communities sharing a name get a compass suffix
        /// ("Cedar Hills North"); any name still shared then gets " (2)", " (3)" and so on.</summary>
        public string Name;
        public string Subtype;
        /// <summary>The position among the objects of its kind, from 0, in package order. The game's
        /// numeric building and site ids.</summary>
        public int Index;
        public Vector2Int Anchor;
        public Vector2Int Access;
        /// <summary>A facility's footprint, or a community's area. Cells outside the grid are dropped.</summary>
        public IReadOnlyList<Vector2Int> Cells;
        /// <summary>Capacity multiplier: min(footprint cells, <see cref="ScenarioPlacement.MaxCapacityMultiplier"/>).
        /// 1 for communities.</summary>
        public int CapacityMultiplier = 1;
        /// <summary>Sites: the building types offered, after the verified-only switch.</summary>
        public SiteUses Uses;
        /// <summary>Sites: the building types in the package's <c>allowedUses</c> alone.</summary>
        public SiteUses VerifiedUses;
        /// <summary>Communities: the package population.</summary>
        public int Population;
        /// <summary>Where it sits among the objects sharing its anchor cell: Slot of SlotCount.</summary>
        public int Slot, SlotCount = 1;
    }

    /// <summary>
    /// Which package communities and facilities become game objects (Phase 4), and their cells,
    /// access cells, uses and capacity multipliers. Facilities follow <c>coraType</c>:
    /// "AbandonedSite" becomes a build site, "Motel" a motel; facilities without one (critical
    /// infrastructure) are not placed.
    /// </summary>
    public sealed class ScenarioPlacement
    {
        public const int MaxCapacityMultiplier = 4;
        public const string SiteCoraType = "AbandonedSite";
        public const string MotelCoraType = "Motel";

        public IReadOnlyList<PlacedFacility> Communities { get; }
        public IReadOnlyList<PlacedFacility> Sites { get; }
        public IReadOnlyList<PlacedFacility> Motels { get; }
        /// <summary>Communities, then sites and motels, in package order.</summary>
        public IReadOnlyList<PlacedFacility> All { get; }
        public bool VerifiedUsesOnly { get; }
        /// <summary>Facilities with no coraType (not placed).</summary>
        public int NotPlaced { get; }
        public int TotalPopulation { get; }
        /// <summary>Things skipped or dropped, one line each (unknown coraTypes and uses, cells
        /// outside the grid).</summary>
        public IReadOnlyList<string> Problems { get; }

        readonly Dictionary<string, PlacedFacility> byId = new Dictionary<string, PlacedFacility>();

        public bool TryGet(string id, out PlacedFacility placed) => byId.TryGetValue(id ?? "", out placed);

        ScenarioPlacement(List<PlacedFacility> ordered, List<PlacedFacility> communities, List<PlacedFacility> sites,
                          List<PlacedFacility> motels, bool verifiedOnly, int notPlaced, List<string> problems)
        {
            All = ordered;
            Communities = communities;
            Sites = sites;
            Motels = motels;
            VerifiedUsesOnly = verifiedOnly;
            NotPlaced = notPlaced;
            Problems = problems;
            foreach (var p in ordered)
            {
                byId[p.Id] = p;
                TotalPopulation += p.Population;
            }
        }

        public static ScenarioPlacement Build(ScenarioData data, bool verifiedUsesOnly)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));
            var pkg = data.Package;
            var problems = new List<string>();
            var communities = new List<PlacedFacility>();
            var sites = new List<PlacedFacility>();
            var motels = new List<PlacedFacility>();
            var ordered = new List<PlacedFacility>();   // package order: communities, then facilities

            // A community's area is every tile naming it.
            var areas = new Dictionary<string, List<Vector2Int>>();
            for (int y = 0; y < data.Height; y++)
            for (int x = 0; x < data.Width; x++)
            {
                string cid = data.Tile(x, y).communityId;
                if (string.IsNullOrEmpty(cid)) continue;
                if (!areas.TryGetValue(cid, out var list)) areas[cid] = list = new List<Vector2Int>();
                list.Add(new Vector2Int(x, y));
            }

            if (pkg.communities != null)
                foreach (var c in pkg.communities)
                {
                    if (!TryCell(data, c.anchor, out var anchor))
                    {
                        problems.Add($"community {c.id}: anchor is outside the grid; not placed");
                        continue;
                    }
                    var p = new PlacedFacility
                    {
                        Kind = PlacedKind.Community,
                        Id = c.id,
                        Name = !string.IsNullOrEmpty(c.placeLabel) ? c.placeLabel
                             : string.IsNullOrEmpty(c.displayName) ? c.id : c.displayName,
                        Subtype = c.kind,
                        Index = communities.Count,
                        Anchor = anchor,
                        Access = TryCell(data, c.accessCell, out var access) ? access : anchor,
                        Cells = areas.TryGetValue(c.id, out var area) ? area : new List<Vector2Int> { anchor },
                        Population = Math.Max(0, c.population),
                    };
                    communities.Add(p);
                    ordered.Add(p);
                }

            int notPlaced = 0;
            if (pkg.facilities != null)
                foreach (var f in pkg.facilities)
                {
                    PlacedKind kind;
                    if (f.coraType == SiteCoraType) kind = PlacedKind.Site;
                    else if (f.coraType == MotelCoraType) kind = PlacedKind.Motel;
                    else
                    {
                        notPlaced++;
                        if (!string.IsNullOrEmpty(f.coraType))
                            problems.Add($"facility {f.id}: unknown coraType '{f.coraType}'; not placed");
                        continue;
                    }
                    if (!TryCell(data, f.anchor, out var anchor))
                    {
                        problems.Add($"facility {f.id}: anchor is outside the grid; not placed");
                        continue;
                    }

                    var cells = new List<Vector2Int>();
                    int dropped = 0;
                    if (f.cells != null)
                        foreach (var cell in f.cells)
                            if (TryCell(data, cell, out var g)) cells.Add(g); else dropped++;
                    if (dropped > 0) problems.Add($"facility {f.id}: {dropped} footprint cells outside the grid dropped");
                    if (cells.Count == 0) cells.Add(anchor);

                    var list = kind == PlacedKind.Site ? sites : motels;
                    var p = new PlacedFacility
                    {
                        Kind = kind,
                        Id = f.id,
                        Name = string.IsNullOrEmpty(f.displayName) ? f.id : f.displayName,
                        Subtype = f.subtype,
                        Index = list.Count,
                        Anchor = anchor,
                        Access = TryCell(data, f.accessCell, out var access) ? access : anchor,
                        Cells = cells,
                        CapacityMultiplier = Math.Min(cells.Count, MaxCapacityMultiplier),
                    };
                    if (kind == PlacedKind.Site)
                    {
                        p.VerifiedUses = ParseUses(f.allowedUses, f.id, problems);
                        p.Uses = verifiedUsesOnly
                            ? p.VerifiedUses
                            : p.VerifiedUses | ParseUses(f.unverifiedUses, f.id, problems);
                    }
                    list.Add(p);
                    ordered.Add(p);
                }

            AddCompassSuffixes(communities);
            MakeNamesUnique(ordered);
            AssignSlots(ordered);
            return new ScenarioPlacement(ordered, communities, sites, motels, verifiedUsesOnly, notPlaced, problems);
        }

        /// <summary>The package's use names as building types. "lodging" (hotels) is not a building
        /// type and is skipped; other unknown names are reported.</summary>
        public static SiteUses ParseUses(string[] uses, string facilityId, List<string> problems)
        {
            var result = SiteUses.None;
            if (uses == null) return result;
            foreach (string u in uses)
            {
                switch (u)
                {
                    case "shelter": result |= SiteUses.Shelter; break;
                    case "kitchen": result |= SiteUses.Kitchen; break;
                    case "casework": result |= SiteUses.Casework; break;
                    case "lodging": break;
                    default: problems?.Add($"facility {facilityId}: unknown use '{u}' ignored"); break;
                }
            }
            return result;
        }

        /// <summary>How many of the object's cells are flooded in a round (permanent water isn't flood).</summary>
        public static int FloodedCells(PlacedFacility placed, ScenarioRound round)
        {
            if (placed == null || round == null) return 0;
            int n = 0;
            foreach (var c in placed.Cells)
                if (round.Tile(c.x, c.y).Flooded) n++;
            return n;
        }

        static bool TryCell(ScenarioData data, Cell cell, out Vector2Int game)
        {
            game = default;
            if (cell == null) return false;
            int x = cell.col, y = data.GameYOf(cell.row);
            if (!data.InBounds(x, y)) return false;
            game = new Vector2Int(x, y);
            return true;
        }

        static readonly string[] Compass = { "East", "Northeast", "North", "Northwest", "West", "Southwest", "South", "Southeast" };

        /// <summary>
        /// Communities sharing a name get a compass suffix from where their anchor lies against the
        /// group's centre (game y points north). Two split along the axis they are further apart on:
        /// North/South or East/West. Three or more take distinct directions of the eight, closest
        /// angle first; one left with no direction within 67.5 degrees of its own keeps the plain
        /// name (<see cref="MakeNamesUnique"/> numbers it only if that is still shared).
        /// </summary>
        public static void AddCompassSuffixes(List<PlacedFacility> communities)
        {
            var groups = new Dictionary<string, List<PlacedFacility>>();
            foreach (var p in communities)
            {
                if (!groups.TryGetValue(p.Name, out var g)) groups[p.Name] = g = new List<PlacedFacility>();
                g.Add(p);
            }
            foreach (var kv in groups)
            {
                var g = kv.Value;
                if (g.Count < 2) continue;
                if (g.Count == 2)
                {
                    Vector2Int a = g[0].Anchor, b = g[1].Anchor;
                    if (a == b) continue;
                    bool northSouth = Math.Abs(a.y - b.y) >= Math.Abs(a.x - b.x);
                    bool firstIsHigher = northSouth ? a.y > b.y : a.x > b.x;
                    string hi = northSouth ? "North" : "East", lo = northSouth ? "South" : "West";
                    g[0].Name = $"{kv.Key} {(firstIsHigher ? hi : lo)}";
                    g[1].Name = $"{kv.Key} {(firstIsHigher ? lo : hi)}";
                    continue;
                }
                float cx = 0, cy = 0;
                foreach (var p in g) { cx += p.Anchor.x; cy += p.Anchor.y; }
                cx /= g.Count; cy /= g.Count;
                var pairs = new List<(float diff, int item, int dir)>();
                for (int i = 0; i < g.Count; i++)
                {
                    float dx = g[i].Anchor.x - cx, dy = g[i].Anchor.y - cy;
                    if (dx * dx + dy * dy < 1e-6f) continue;          // at the centre: no direction
                    float deg = Mathf.Atan2(dy, dx) * Mathf.Rad2Deg;
                    for (int d = 0; d < 8; d++)
                    {
                        float diff = Mathf.Abs(Mathf.DeltaAngle(deg, d * 45f));
                        if (diff <= 67.5f) pairs.Add((diff, i, d));
                    }
                }
                pairs.Sort((x, y) => x.diff != y.diff ? x.diff.CompareTo(y.diff)
                                   : x.item != y.item ? x.item.CompareTo(y.item) : x.dir.CompareTo(y.dir));
                var dirOf = new int[g.Count];
                for (int i = 0; i < dirOf.Length; i++) dirOf[i] = -1;
                var taken = new bool[8];
                foreach (var (_, item, dir) in pairs)
                    if (dirOf[item] < 0 && !taken[dir]) { dirOf[item] = dir; taken[dir] = true; }
                for (int i = 0; i < g.Count; i++)
                    if (dirOf[i] >= 0) g[i].Name = $"{kv.Key} {Compass[dirOf[i]]}";
            }
        }

        static void MakeNamesUnique(List<PlacedFacility> ordered)
        {
            var seen = new Dictionary<string, int>();
            foreach (var p in ordered)
            {
                if (seen.TryGetValue(p.Name, out int n))
                {
                    seen[p.Name] = ++n;
                    p.Name = $"{p.Name} ({n})";
                }
                else seen[p.Name] = 1;
            }
        }

        static void AssignSlots(List<PlacedFacility> ordered)
        {
            var groups = new Dictionary<Vector2Int, List<PlacedFacility>>();
            foreach (var p in ordered)
            {
                if (!groups.TryGetValue(p.Anchor, out var g)) groups[p.Anchor] = g = new List<PlacedFacility>();
                g.Add(p);
            }
            foreach (var g in groups.Values)
                for (int i = 0; i < g.Count; i++)
                {
                    g[i].Slot = i;
                    g[i].SlotCount = g.Count;
                }
        }

        public override string ToString()
        {
            var mult = new int[MaxCapacityMultiplier + 1];
            foreach (var s in Sites) mult[s.CapacityMultiplier]++;
            var parts = new List<string>();
            for (int k = 1; k <= MaxCapacityMultiplier; k++)
                if (mult[k] > 0) parts.Add($"{mult[k]} at {k}x");
            int buildable = 0;
            foreach (var s in Sites) if (s.Uses != SiteUses.None) buildable++;
            return $"{Communities.Count} communities ({TotalPopulation} people), {Sites.Count} sites " +
                   $"({buildable} buildable, {(VerifiedUsesOnly ? "verified uses only" : "unverified uses allowed")}; " +
                   $"capacity {string.Join(", ", parts)}), {Motels.Count} motels; {NotPlaced} facilities not placed" +
                   (Problems.Count > 0 ? $"; {Problems.Count} problems" : "");
        }
    }
}
