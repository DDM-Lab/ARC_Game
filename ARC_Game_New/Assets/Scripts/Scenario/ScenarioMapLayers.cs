using System.Collections.Generic;
using UnityEngine;

namespace Cora.Scenario
{
    /// <summary>
    /// The game's four tile layers for a scenario map, plus the road bridges to draw over water.
    /// Layers are indexed y * Width + x in game coordinates (y pointing north), the order
    /// <c>MapConfig</c> uses, so they can be copied straight into one.
    ///
    /// Rules (Phase 2, decision 2):
    /// <list type="bullet">
    /// <item>river = <c>permanentWater</c>; land = every other tile;</item>
    /// <item>road = <c>gameRoad</c> tiles that aren't water, plus every tile that carries a road bridge;</item>
    /// <item>blocking = <c>treeBlocking</c>.</item>
    /// </list>
    /// A <c>gameRoad</c> tile on water without a road bridge is left out of the road layer: the
    /// package's tile rules make permanent water passable only over a road bridge. Rail bridges
    /// carry no vehicles, so they make no road and are not drawn. Bridges are found through each
    /// tile's <c>bridgeIds</c>, which list the same cells as <c>bridges[].cells</c>.
    /// </summary>
    public sealed class ScenarioMapLayers
    {
        public const string RoadBridgeKind = "road";

        public int Width { get; }
        public int Height { get; }
        public bool[] Land { get; }
        public bool[] River { get; }
        public bool[] Road { get; }
        public bool[] Blocking { get; }

        /// <summary>Tiles that are water and carry a road bridge: where a bridge is drawn.
        /// Game coordinates, south to north and west to east.</summary>
        public IReadOnlyList<Vector2Int> BridgesOverWater { get; }

        /// <summary>Tiles marked <c>gameRoad</c> that are water with no road bridge, left out of the road layer.</summary>
        public int DroppedWaterRoads { get; }

        /// <summary>Bridge ids named by tiles but missing from <c>bridges[]</c>. They make no road.</summary>
        public int UnknownBridgeRefs { get; }

        ScenarioMapLayers(int width, int height, bool[] land, bool[] river, bool[] road, bool[] blocking,
                          List<Vector2Int> bridgesOverWater, int droppedWaterRoads, int unknownBridgeRefs)
        {
            Width = width;
            Height = height;
            Land = land;
            River = river;
            Road = road;
            Blocking = blocking;
            BridgesOverWater = bridgesOverWater;
            DroppedWaterRoads = droppedWaterRoads;
            UnknownBridgeRefs = unknownBridgeRefs;
        }

        public int Index(int x, int y) => y * Width + x;

        public static ScenarioMapLayers Build(ScenarioData data)
        {
            int w = data.Width, h = data.Height, n = w * h;
            var land = new bool[n];
            var river = new bool[n];
            var road = new bool[n];
            var blocking = new bool[n];
            var bridges = new List<Vector2Int>();
            int dropped = 0, unknown = 0;

            for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                var t = data.Tile(x, y);
                int i = y * w + x;

                bool roadBridge = false;
                if (t.bridgeIds != null)
                    foreach (string id in t.bridgeIds)
                    {
                        if (!data.TryGetBridge(id, out var b)) { unknown++; continue; }
                        if (b.kind == RoadBridgeKind) roadBridge = true;
                    }

                bool water = t.permanentWater;
                river[i] = water;
                land[i] = !water;
                blocking[i] = t.treeBlocking;
                road[i] = (t.gameRoad && !water) || roadBridge;

                if (water && roadBridge) bridges.Add(new Vector2Int(x, y));
                if (water && t.gameRoad && !roadBridge) dropped++;
            }

            return new ScenarioMapLayers(w, h, land, river, road, blocking, bridges, dropped, unknown);
        }

        public static int Count(bool[] layer)
        {
            int c = 0;
            foreach (bool v in layer) if (v) c++;
            return c;
        }

        public override string ToString() =>
            $"{Width} x {Height}: {Count(River)} river, {Count(Land)} land, {Count(Road)} road, " +
            $"{Count(Blocking)} blocking, {BridgesOverWater.Count} road bridges over water, " +
            $"{DroppedWaterRoads} roads on water without a bridge left out" +
            (UnknownBridgeRefs > 0 ? $", {UnknownBridgeRefs} unknown bridge ids" : "");
    }
}
