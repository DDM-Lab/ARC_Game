using System.IO;
using NUnit.Framework;
using UnityEngine;

namespace Cora.Scenario.Tests
{
    /// <summary>The package-to-layers rules on six made-up tiles, one per case, and the counts on
    /// the real Cedar Rapids package (computed independently in Python from the same file).</summary>
    public class ScenarioMapLayersTests
    {
        /// <summary>
        /// The 3 x 2 test package with one case per tile:
        ///   north row (game y = 1), all water:
        ///     (0, 1) road bridge          -> river + road, drawn as a bridge
        ///     (1, 1) gameRoad, no bridge  -> river only (dropped)
        ///     (2, 1) gameRoad + rail      -> river only (dropped; rail carries no vehicles)
        ///   south row (game y = 0), land:
        ///     (0, 0) gameRoad             -> road
        ///     (1, 0) road bridge only     -> road, not drawn as a bridge
        ///     (2, 0) treeBlocking, plus a bridge id the package doesn't list -> blocking only
        /// </summary>
        static ScenarioData SixCases()
        {
            var p = ScenarioDataTests.Tiny();
            foreach (var f in p.flood.frames) { f.rows = new[] { "~~~", "000" }; f.floodedTiles = 0; }
            p.bridges = new[]
            {
                new ScenarioPackageBridges { id = "bridge-road", kind = "road" },
                new ScenarioPackageBridges { id = "bridge-rail", kind = "rail" },
            };
            // Package row 0 is the north edge: tiles 0-2 are game y = 1, tiles 3-5 game y = 0.
            Set(p, 0, water: true, bridges: new[] { "bridge-road" });
            Set(p, 1, water: true, gameRoad: true);
            Set(p, 2, water: true, gameRoad: true, bridges: new[] { "bridge-rail" });
            Set(p, 3, gameRoad: true);
            Set(p, 4, bridges: new[] { "bridge-road" });
            Set(p, 5, trees: true, bridges: new[] { "bridge-missing" });

            var data = ScenarioData.Parse(JsonUtility.ToJson(p), out string error);
            Assert.IsNull(error);
            return data;
        }

        static void Set(ScenarioPackage p, int i, bool water = false, bool gameRoad = false, bool trees = false,
                        string[] bridges = null)
        {
            var t = p.tiles[i];
            t.permanentWater = water;
            t.terrain = water ? "water" : "land";
            t.gameRoad = gameRoad;
            t.treeBlocking = trees;
            t.bridgeIds = bridges ?? new string[0];
        }

        [Test]
        public void EachTileFollowsTheRules()
        {
            var L = ScenarioMapLayers.Build(SixCases());
            Assert.AreEqual(3, L.Width);
            Assert.AreEqual(2, L.Height);

            void Expect(int x, int y, bool river, bool road, bool blocking)
            {
                int i = L.Index(x, y);
                Assert.AreEqual(river, L.River[i], $"river at ({x}, {y})");
                Assert.AreEqual(!river, L.Land[i], $"land at ({x}, {y})");
                Assert.AreEqual(road, L.Road[i], $"road at ({x}, {y})");
                Assert.AreEqual(blocking, L.Blocking[i], $"blocking at ({x}, {y})");
            }

            Expect(0, 1, river: true, road: true, blocking: false);
            Expect(1, 1, river: true, road: false, blocking: false);
            Expect(2, 1, river: true, road: false, blocking: false);
            Expect(0, 0, river: false, road: true, blocking: false);
            Expect(1, 0, river: false, road: true, blocking: false);
            Expect(2, 0, river: false, road: false, blocking: true);
        }

        [Test]
        public void OnlyRoadBridgesOverWaterAreDrawn()
        {
            var L = ScenarioMapLayers.Build(SixCases());
            CollectionAssert.AreEqual(new[] { new Vector2Int(0, 1) }, L.BridgesOverWater);
        }

        [Test]
        public void CountsWhatIsLeftOut()
        {
            var L = ScenarioMapLayers.Build(SixCases());
            Assert.AreEqual(2, L.DroppedWaterRoads);
            Assert.AreEqual(1, L.UnknownBridgeRefs);
            StringAssert.Contains("3 river, 3 land, 3 road, 1 blocking, 1 road bridges over water", L.ToString());
        }

        [Test]
        public void LayersUseMapConfigOrder()
        {
            // MapConfig indexes layer[y * gridWidth + x] with y pointing north.
            var L = ScenarioMapLayers.Build(SixCases());
            Assert.AreEqual(0, L.Index(0, 0));
            Assert.AreEqual(3, L.Index(0, 1));
            Assert.AreEqual(5, L.Index(2, 1));
        }

        [Test]
        public void CedarRapidsLayers()
        {
            ScenarioDataTests.IgnoreUnlessCedarPresent();
            var data = ScenarioData.Parse(File.ReadAllText(ScenarioDataTests.CedarPath()), out string error);
            Assert.IsNull(error);
            var L = ScenarioMapLayers.Build(data);
            Debug.Log($"[ScenarioMapLayersTests] Cedar Rapids: {L}");

            // Expected values come from the same rules applied in Python to the same file.
            Assert.AreEqual(181, ScenarioMapLayers.Count(L.River));
            Assert.AreEqual(3890, ScenarioMapLayers.Count(L.Land));
            Assert.AreEqual(1469, ScenarioMapLayers.Count(L.Road));
            Assert.AreEqual(428, ScenarioMapLayers.Count(L.Blocking));
            Assert.AreEqual(13, L.BridgesOverWater.Count);
            Assert.AreEqual(43, L.DroppedWaterRoads);
            Assert.AreEqual(0, L.UnknownBridgeRefs);
            CollectionAssert.Contains(L.BridgesOverWater, new Vector2Int(15, 55), "the Edgewood Road bridge");
        }
    }
}
