using System;
using System.Collections.Generic;

namespace Cora.Scenario
{
    /// <summary>The state of one tile at one model step (game coordinates).</summary>
    public struct TileState
    {
        public int X, Y;
        /// <summary>Permanent water (river, lake) in this frame.</summary>
        public bool PermanentWater;
        /// <summary>Flood depth in metres; 0 on dry tiles and on permanent water.</summary>
        public double DepthM;
        public bool Flooded;
        /// <summary>0 dry; then 1 + the number of <c>settings.depthClassBoundsM</c> the depth reaches.</summary>
        public int DepthClass;
        /// <summary>A road bridge on this tile is closed.</summary>
        public bool BridgeClosed;
        /// <summary>A closeRoad event, not yet reopened, closes this tile (schema 2.2).</summary>
        public bool RoadClosed;
        /// <summary>Flooded, but passable because a keepOpen crossing holds it (schema 2.2).</summary>
        public bool KeptOpen;
        /// <summary>The tile carries a road bridge (open or closed).</summary>
        public bool HasRoadBridge;
        public bool VehiclePassable;
        /// <summary>Passable and on the game road network (or on a road bridge).</summary>
        public bool RoadUsable;
    }

    /// <summary>
    /// The package's tile rules: a C# port of real_flood_sim <c>engine/lib/scenario_loader.py</c>
    /// (<c>tile_state</c>, <c>bridge_status</c>, <c>closed_road_tiles</c>, <c>keep_open_tiles</c>,
    /// <c>facility_status</c>, <c>depth_class</c>; schema 2.2), which
    /// that repo calls the normative definition. Results must match it; ScenarioRulesTests checks
    /// every tile of every round of Cedar Rapids against a hash computed with the Python.
    /// </summary>
    public sealed class ScenarioRules
    {
        /// <summary>Used when a package has no <c>settings</c> (the schema's defaults).</summary>
        static readonly double[] DefaultDepthClassBoundsM = { 0.5, 1.5 };

        public ScenarioData Data { get; }
        public double VehicleMaxDepthM { get; }
        public IReadOnlyList<double> DepthClassBoundsM { get; }

        readonly HashSet<string> roadBridgeIds = new HashSet<string>();
        readonly ScenarioPackageEvents[] eventsInOrder;
        /// <summary>keepOpen tiles by package index (row * width + col): the deepest flood that keeps
        /// them passable, or -1 for any depth.</summary>
        readonly Dictionary<int, double> keepOpen = new Dictionary<int, double>();

        public ScenarioRules(ScenarioData data)
        {
            Data = data ?? throw new ArgumentNullException(nameof(data));
            var p = data.Package;
            VehicleMaxDepthM = p.settings != null ? p.settings.vehicleMaxDepthM : 0.0;
            DepthClassBoundsM = p.settings?.depthClassBoundsM != null && p.settings.depthClassBoundsM.Length > 0
                ? p.settings.depthClassBoundsM
                : DefaultDepthClassBoundsM;

            if (p.bridges != null)
                foreach (var b in p.bridges)
                    if (b.kind == ScenarioMapLayers.RoadBridgeKind) roadBridgeIds.Add(b.id);

            // Python: sorted(pkg["events"], key=lambda e: (e["step"], e["id"])); ids compare by code point.
            eventsInOrder = p.events != null ? (ScenarioPackageEvents[])p.events.Clone() : new ScenarioPackageEvents[0];
            Array.Sort(eventsInOrder, (a, b) =>
            {
                int c = a.step.CompareTo(b.step);
                return c != 0 ? c : string.CompareOrdinal(a.id, b.id);
            });

            // Python keep_open_tiles: where entries overlap, the more permissive limit wins.
            if (p.keepOpen != null)
                foreach (var k in p.keepOpen)
                {
                    if (k.tiles == null) continue;
                    foreach (var c in k.tiles)
                    {
                        if (!InGrid(c)) continue;
                        int i = c.row * data.Width + c.col;
                        double m = k.maxDepthM;
                        keepOpen[i] = keepOpen.TryGetValue(i, out double prev)
                            ? (m < 0 || prev < 0 ? -1 : Math.Max(m, prev))
                            : m;
                    }
                }
        }

        bool InGrid(Cell c) => c != null && c.row >= 0 && c.row < Data.Height && c.col >= 0 && c.col < Data.Width;

        /// <summary>Whether a keepOpen entry holds tile (x, y), whatever its depth now.</summary>
        public bool HasKeepOpen(int x, int y) => keepOpen.ContainsKey(Data.RowOf(y) * Data.Width + x);

        /// <summary>Package indices (row * width + col) of the tiles closed at a step: enabled
        /// closeRoad events add their location tiles and openRoad events remove them, in (step, id)
        /// order for events with step &lt;= this one. Roads start open.</summary>
        public HashSet<int> ClosedRoadTilesAt(int step)
        {
            var closed = new HashSet<int>();
            foreach (var ev in eventsInOrder)
            {
                if (ev.step > step || !ev.enabled) continue;
                bool close = ev.kind == "closeRoad";
                if (!close && ev.kind != "openRoad") continue;
                var tiles = ev.location?.tiles;
                if (tiles == null) continue;
                foreach (var c in tiles)
                {
                    if (!InGrid(c)) continue;
                    int i = c.row * Data.Width + c.col;
                    if (close) closed.Add(i); else closed.Remove(i);
                }
            }
            return closed;
        }

        /// <summary>Bridges that carry vehicles. A rail bridge neither makes water drivable nor
        /// blocks the road when closed.</summary>
        public bool IsRoadBridge(string id) => id != null && roadBridgeIds.Contains(id);

        public int DepthClass(double depthM)
        {
            if (depthM <= 0) return 0;
            int c = 1;
            foreach (double bound in DepthClassBoundsM)
                if (depthM >= bound) c++;
            return c;
        }

        /// <summary>The bridges closed at a step: bridges start open, then enabled closeBridge /
        /// openBridge events with step &lt;= this one apply in (step, id) order. Ids the package
        /// doesn't list are ignored.</summary>
        public HashSet<string> ClosedBridgesAt(int step)
        {
            var closed = new HashSet<string>();
            foreach (var ev in eventsInOrder)
            {
                if (ev.step > step || !ev.enabled) continue;
                bool close = ev.kind == "closeBridge";
                if (!close && ev.kind != "openBridge") continue;
                var ids = ev.location?.bridgeIds;
                if (ids == null) continue;
                foreach (string id in ids)
                {
                    if (!Data.TryGetBridge(id, out _)) continue;
                    if (close) closed.Add(id); else closed.Remove(id);
                }
            }
            return closed;
        }

        /// <summary>Facility status at a step: for each target, the value of the last enabled
        /// <c>status</c> effect with step &lt;= this one. Targets with no such effect are absent.</summary>
        public Dictionary<string, string> FacilityStatusAt(int step)
        {
            var status = new Dictionary<string, string>();
            foreach (var ev in eventsInOrder)
            {
                if (ev.step > step || !ev.enabled || ev.effects == null) continue;
                foreach (var ef in ev.effects)
                    if (ef.attribute == "status") status[ef.target] = ef.value;
            }
            return status;
        }

        /// <summary>The state of tile (x, y) at a step, given the bridges closed at that step; the
        /// road closures are worked out here, as the Python does when they aren't passed.</summary>
        public TileState TileAt(int step, int x, int y, ICollection<string> closedBridges) =>
            TileAt(step, x, y, closedBridges, ClosedRoadTilesAt(step));

        /// <summary>The state of tile (x, y) at a step, given the bridges and road tiles closed at
        /// that step (<see cref="ClosedBridgesAt"/>, <see cref="ClosedRoadTilesAt"/>).</summary>
        public TileState TileAt(int step, int x, int y, ICollection<string> closedBridges, ICollection<int> closedRoads)
        {
            var t = Data.Tile(x, y);
            if (step < 0 || step >= Data.FrameCount)
                throw new ArgumentOutOfRangeException(nameof(step), $"step {step} is outside 0-{Data.FrameCount - 1}");
            int row = Data.RowOf(y), index = row * Data.Width + x;
            char ch = Data.Package.flood.frames[step].rows[row][x];
            bool perm = ch == ScenarioData.PermanentWaterChar;
            // Python: DEC[ch] / 10.0, in double.
            double d = perm ? 0.0 : ScenarioData.DepthChars.IndexOf(ch) / 10.0;

            bool hasBridge = false, closed = false;
            if (t.bridgeIds != null)
                foreach (string id in t.bridgeIds)
                {
                    if (!IsRoadBridge(id)) continue;
                    hasBridge = true;
                    if (closedBridges != null && closedBridges.Contains(id)) closed = true;
                }

            bool flooded = d > 0;
            bool roadClosed = closedRoads != null && closedRoads.Contains(index);
            bool keptOpen = keepOpen.TryGetValue(index, out double keep) && !perm && flooded && (keep < 0 || d <= keep);
            bool passable;
            if (closed || roadClosed) passable = false;
            else if (perm) passable = hasBridge;            // open road bridge over permanent water
            else if (keptOpen) passable = true;             // a crossing that stayed open (keepOpen)
            else passable = !flooded || (d <= VehicleMaxDepthM && VehicleMaxDepthM > 0);

            return new TileState
            {
                X = x, Y = y,
                PermanentWater = perm,
                DepthM = d,
                Flooded = flooded,
                DepthClass = DepthClass(d),
                BridgeClosed = closed,
                RoadClosed = roadClosed,
                KeptOpen = keptOpen,
                HasRoadBridge = hasBridge,
                VehiclePassable = passable,
                RoadUsable = passable && (t.gameRoad || hasBridge),
            };
        }

        /// <summary>Every tile at a game round (day and round count from 1).</summary>
        public ScenarioRound Round(int day, int round)
        {
            int step = Data.StepForRound(day, round);
            if (step < 0)
                throw new ArgumentOutOfRangeException(nameof(day), $"day {day}, round {round} is outside the game window");
            return new ScenarioRound(this, day, round, step);
        }
    }

    /// <summary>The state of the whole map at one game round.</summary>
    public sealed class ScenarioRound
    {
        public int Day { get; }
        public int RoundOfDay { get; }
        public int Step { get; }
        /// <summary>The round's time from the package, e.g. "2008-06-09T00:00".</summary>
        public string Time { get; }
        public IReadOnlyCollection<string> ClosedBridges { get; }
        /// <summary>Tiles closed by closeRoad events in this round.</summary>
        public int ClosedRoadTiles { get; }
        public IReadOnlyDictionary<string, string> FacilityStatus { get; }
        public int FloodedTiles { get; }
        /// <summary>Tiles per depth class; index 0 holds the dry tiles.</summary>
        public int[] ClassCounts { get; }

        readonly TileState[] tiles;   // y * width + x
        readonly int width;
        readonly HashSet<string> closedBridges;

        /// <summary>Whether a bridge (road or rail) is closed in this round.</summary>
        public bool IsBridgeClosed(string id) => id != null && closedBridges.Contains(id);

        internal ScenarioRound(ScenarioRules rules, int day, int round, int step)
        {
            var data = rules.Data;
            Day = day;
            RoundOfDay = round;
            Step = step;
            Time = data.Package.time.rounds[(day - 1) * data.RoundsPerDay + (round - 1)].time ?? "";
            var closed = rules.ClosedBridgesAt(step);
            closedBridges = closed;
            ClosedBridges = closed;
            var closedRoads = rules.ClosedRoadTilesAt(step);
            ClosedRoadTiles = closedRoads.Count;
            FacilityStatus = rules.FacilityStatusAt(step);

            width = data.Width;
            tiles = new TileState[data.Width * data.Height];
            int maxClass = 1 + rules.DepthClassBoundsM.Count;
            var counts = new int[maxClass + 1];
            int flooded = 0;
            for (int y = 0; y < data.Height; y++)
            for (int x = 0; x < data.Width; x++)
            {
                var s = rules.TileAt(step, x, y, closed, closedRoads);
                tiles[y * width + x] = s;
                counts[s.DepthClass]++;
                if (s.Flooded) flooded++;
            }
            FloodedTiles = flooded;
            ClassCounts = counts;
        }

        public TileState Tile(int x, int y) => tiles[y * width + x];
    }
}
