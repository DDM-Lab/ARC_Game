using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using NUnit.Framework;
using UnityEngine;

namespace Cora.Scenario.Tests
{
    /// <summary>The C# port of real_flood_sim's tile rules (scenario_loader.py): each rule on a
    /// made-up package, then every tile of every round of Cedar Rapids against the Python.</summary>
    public class ScenarioRulesTests
    {
        /// <summary>
        /// The 3 x 2 test package (frames "~0z" / "05a" for steps 0-6, dry at step 7) with:
        ///   bridges: "road-b" (road) on the river tile (0, 1); "rail-b" (rail) on (1, 1);
        ///   game roads on (1, 1) and (0, 0);
        ///   events: rail-b closes at step 1; road-b closes at 2, a disabled reopen at 3 is
        ///   ignored, it reopens at 4; at step 6 "A" opens and "Z" closes it, so it ends closed;
        ///   an unknown bridge id at step 0 is ignored; site-a's status is "closed" at 1, "open" at 5.
        /// </summary>
        static ScenarioRules Rules(double vehicleMaxDepthM = 0.0, double[] bounds = null)
        {
            var p = ScenarioDataTests.Tiny();
            p.settings = new ScenarioPackageSettings
            {
                vehicleMaxDepthM = vehicleMaxDepthM,
                depthClassBoundsM = bounds ?? new[] { 0.5, 1.5 },
            };
            p.bridges = new[]
            {
                new ScenarioPackageBridges { id = "road-b", kind = "road" },
                new ScenarioPackageBridges { id = "rail-b", kind = "rail" },
            };
            foreach (var t in p.tiles) t.bridgeIds = new string[0];
            p.tiles[0].bridgeIds = new[] { "road-b" };   // package row 0 = game y 1: (0, 1)
            p.tiles[1].bridgeIds = new[] { "rail-b" };   // (1, 1)
            p.tiles[1].gameRoad = true;
            p.tiles[3].gameRoad = true;                  // (0, 0)
            p.events = new[]
            {
                Bridge("E5", 0, "closeBridge", "unknown-bridge"),
                Bridge("E1", 1, "closeBridge", "rail-b"),
                Bridge("E2", 2, "closeBridge", "road-b"),
                Bridge("E3", 3, "openBridge", "road-b", enabled: false),
                Bridge("E4", 4, "openBridge", "road-b"),
                Bridge("Z", 6, "closeBridge", "road-b"),
                Bridge("A", 6, "openBridge", "road-b"),
                Status("S1", 1, "site-a", "closed"),
                Status("S2", 5, "site-a", "open"),
            };
            var data = ScenarioData.Parse(JsonUtility.ToJson(p), out string error);
            Assert.IsNull(error);
            return new ScenarioRules(data);
        }

        static ScenarioPackageEvents Bridge(string id, int step, string kind, string bridge, bool enabled = true) =>
            new ScenarioPackageEvents
            {
                id = id, step = step, kind = kind, enabled = enabled,
                location = new ScenarioPackageEventsLocation { bridgeIds = new[] { bridge } },
                effects = new ScenarioPackageEventsEffects[0],
            };

        static ScenarioPackageEvents Status(string id, int step, string target, string value) =>
            new ScenarioPackageEvents
            {
                id = id, step = step, kind = "facilityStatus", enabled = true,
                location = new ScenarioPackageEventsLocation { bridgeIds = new string[0] },
                effects = new[] { new ScenarioPackageEventsEffects { target = target, attribute = "status", value = value } },
            };

        [Test]
        public void DepthClassesCountTheBoundsReached()
        {
            var r = Rules();
            Assert.AreEqual(0, r.DepthClass(0.0));
            Assert.AreEqual(1, r.DepthClass(0.1));
            Assert.AreEqual(2, r.DepthClass(0.5), "a bound counts as reached");
            Assert.AreEqual(2, r.DepthClass(1.4));
            Assert.AreEqual(3, r.DepthClass(1.5));
            Assert.AreEqual(3, r.DepthClass(3.5));
            Assert.AreEqual(2, Rules(bounds: new[] { 1.0 }).DepthClass(2.0));
        }

        [Test]
        public void DepthAndPassability_WithNoVehicleDepth()
        {
            var r = Rules();
            var closed = r.ClosedBridgesAt(0);
            var river = r.TileAt(0, 0, 1, closed);
            Assert.IsTrue(river.PermanentWater);
            Assert.AreEqual(0.0, river.DepthM);
            Assert.IsTrue(river.HasRoadBridge);
            Assert.IsTrue(river.VehiclePassable, "an open road bridge makes the river passable");
            Assert.IsTrue(river.RoadUsable, "a road bridge counts as road");

            var deep = r.TileAt(0, 2, 1, closed);
            Assert.AreEqual(3.5, deep.DepthM);
            Assert.AreEqual(3, deep.DepthClass);
            Assert.IsFalse(deep.VehiclePassable);

            var shallow = r.TileAt(0, 1, 0, closed);
            Assert.AreEqual(0.5, shallow.DepthM);
            Assert.AreEqual(2, shallow.DepthClass);
            Assert.IsFalse(shallow.VehiclePassable, "vehicleMaxDepthM 0: any flood blocks");

            var dryRoad = r.TileAt(0, 0, 0, closed);
            Assert.IsFalse(dryRoad.Flooded);
            Assert.IsTrue(dryRoad.VehiclePassable);
            Assert.IsTrue(dryRoad.RoadUsable);
        }

        [Test]
        public void ShallowFloodIsPassable_UpToTheVehicleDepth()
        {
            var r = Rules(vehicleMaxDepthM: 1.0);
            var closed = r.ClosedBridgesAt(0);
            Assert.IsTrue(r.TileAt(0, 1, 0, closed).VehiclePassable, "0.5 m");
            Assert.IsTrue(r.TileAt(0, 2, 0, closed).VehiclePassable, "1.0 m, the limit itself");
            Assert.IsFalse(r.TileAt(0, 2, 1, closed).VehiclePassable, "3.5 m");
            Assert.IsFalse(r.TileAt(0, 1, 0, closed).RoadUsable, "passable but not a road");
        }

        [Test]
        public void BridgeEventsApplyInOrder()
        {
            var r = Rules();
            CollectionAssert.IsEmpty(r.ClosedBridgesAt(0), "an unknown bridge id changes nothing");
            CollectionAssert.AreEquivalent(new[] { "rail-b" }, r.ClosedBridgesAt(1));
            CollectionAssert.AreEquivalent(new[] { "rail-b", "road-b" }, r.ClosedBridgesAt(2));
            CollectionAssert.AreEquivalent(new[] { "rail-b", "road-b" }, r.ClosedBridgesAt(3), "a disabled event is ignored");
            CollectionAssert.AreEquivalent(new[] { "rail-b" }, r.ClosedBridgesAt(4));
            CollectionAssert.AreEquivalent(new[] { "rail-b", "road-b" }, r.ClosedBridgesAt(6),
                "same step: events apply by id, so 'A' (open) then 'Z' (close)");
        }

        [Test]
        public void AClosedRoadBridgeBlocks_ARailBridgeDoesNot()
        {
            var r = Rules();
            var atTwo = r.TileAt(2, 0, 1, r.ClosedBridgesAt(2));
            Assert.IsTrue(atTwo.BridgeClosed);
            Assert.IsFalse(atTwo.VehiclePassable);
            Assert.IsFalse(atTwo.RoadUsable);
            Assert.IsTrue(r.TileAt(4, 0, 1, r.ClosedBridgesAt(4)).VehiclePassable, "reopened at step 4");

            var railTile = r.TileAt(2, 1, 1, r.ClosedBridgesAt(2));
            Assert.IsFalse(railTile.BridgeClosed, "rail-b is closed, but it is not a road bridge");
            Assert.IsFalse(railTile.HasRoadBridge);
            Assert.IsTrue(railTile.RoadUsable);
        }

        static Cell C(int row, int col) => new Cell { row = row, col = col };

        static ScenarioPackageEvents Road(string id, int step, string kind, bool enabled, params Cell[] tiles) =>
            new ScenarioPackageEvents
            {
                id = id, step = step, kind = kind, enabled = enabled,
                location = new ScenarioPackageEventsLocation { bridgeIds = new string[0], tiles = tiles },
                effects = new ScenarioPackageEventsEffects[0],
            };

        /// <summary>
        /// The tiny package (rows "~0z" / "05a" for steps 0-6, dry at 7) with road closures and
        /// crossings kept open (schema 2.2). Game roads on (0, 0) and (1, 0).
        ///   R1 closes (0, 0) and (1, 0) at step 1; R2 reopens (1, 0) at 3; a disabled R3 would
        ///   reopen (0, 0) at 4; R4 closes (2, 1) at 5.
        ///   K1 keeps (2, 1) (3.5 m) open at any depth; K2 keeps (2, 0) (1.0 m) open to 0.5 m and,
        ///   with <paramref name="deeper"/>, K3 to 1.0 m, the more permissive limit.
        /// </summary>
        static ScenarioRules RoadRules(bool deeper)
        {
            var p = ScenarioDataTests.Tiny();
            p.settings = new ScenarioPackageSettings { vehicleMaxDepthM = 0, depthClassBoundsM = new[] { 0.5, 1.5 } };
            p.bridges = new ScenarioPackageBridges[0];
            foreach (var t in p.tiles) t.bridgeIds = new string[0];
            p.tiles[3].gameRoad = true;   // package (1, 0) = game (0, 0)
            p.tiles[4].gameRoad = true;   // package (1, 1) = game (1, 0)
            p.events = new[]
            {
                Road("R1", 1, "closeRoad", true, C(1, 0), C(1, 1)),
                Road("R2", 3, "openRoad", true, C(1, 1)),
                Road("R3", 4, "openRoad", false, C(1, 0)),
                Road("R4", 5, "closeRoad", true, C(0, 2)),
            };
            var keep = new List<ScenarioPackageKeepOpen>
            {
                new ScenarioPackageKeepOpen { id = "K1", tiles = new[] { C(0, 2) }, maxDepthM = -1 },
                new ScenarioPackageKeepOpen { id = "K2", tiles = new[] { C(1, 2) }, maxDepthM = 0.5 },
            };
            if (deeper) keep.Add(new ScenarioPackageKeepOpen { id = "K3", tiles = new[] { C(1, 2) }, maxDepthM = 1.0 });
            p.keepOpen = keep.ToArray();
            var data = ScenarioData.Parse(JsonUtility.ToJson(p), out string error);
            Assert.IsNull(error);
            return new ScenarioRules(data);
        }

        [Test]
        public void RoadEventsCloseAndReopenTiles()
        {
            var r = RoadRules(deeper: true);
            CollectionAssert.IsEmpty(r.ClosedRoadTilesAt(0));
            CollectionAssert.AreEquivalent(new[] { 3, 4 }, r.ClosedRoadTilesAt(1), "package indices row * 3 + col");
            CollectionAssert.AreEquivalent(new[] { 3 }, r.ClosedRoadTilesAt(3));
            CollectionAssert.AreEquivalent(new[] { 3 }, r.ClosedRoadTilesAt(4), "a disabled openRoad is ignored");

            Assert.IsTrue(r.TileAt(0, 0, 0, r.ClosedBridgesAt(0)).RoadUsable, "open before R1");
            var closed = r.TileAt(1, 0, 0, r.ClosedBridgesAt(1));
            Assert.IsTrue(closed.RoadClosed);
            Assert.IsFalse(closed.VehiclePassable);
            Assert.IsFalse(closed.RoadUsable);
            Assert.IsFalse(r.TileAt(3, 1, 0, r.ClosedBridgesAt(3)).RoadClosed, "reopened by R2");
            Assert.AreEqual(2, r.Round(1, 2).ClosedRoadTiles);
        }

        [Test]
        public void KeptOpenCrossingsStayPassableWhileFlooded()
        {
            var r = RoadRules(deeper: true);
            var deep = r.TileAt(0, 2, 1, r.ClosedBridgesAt(0));
            Assert.IsTrue(deep.Flooded && deep.KeptOpen && deep.VehiclePassable, "K1: any depth");
            Assert.IsTrue(r.TileAt(0, 2, 0, r.ClosedBridgesAt(0)).VehiclePassable, "K3's 1.0 m beats K2's 0.5 m");
            Assert.IsFalse(RoadRules(deeper: false).TileAt(0, 2, 0, new string[0]).VehiclePassable, "1.0 m is past K2's 0.5 m");
            Assert.IsFalse(r.TileAt(0, 0, 1, r.ClosedBridgesAt(0)).KeptOpen, "the river isn't held by keepOpen");

            var closedToo = r.TileAt(5, 2, 1, r.ClosedBridgesAt(5));
            Assert.IsTrue(closedToo.RoadClosed);
            Assert.IsFalse(closedToo.VehiclePassable, "a closed road beats keepOpen");
            var dry = r.TileAt(7, 2, 0, r.ClosedBridgesAt(7));
            Assert.IsFalse(dry.KeptOpen, "kept open only while flooded");
            Assert.IsTrue(dry.VehiclePassable);
        }

        [Test]
        public void FacilityStatusIsTheLastStatusEffect()
        {
            var r = Rules();
            CollectionAssert.IsEmpty(r.FacilityStatusAt(0));
            Assert.AreEqual("closed", r.FacilityStatusAt(1)["site-a"]);
            Assert.AreEqual("closed", r.FacilityStatusAt(4)["site-a"]);
            Assert.AreEqual("open", r.FacilityStatusAt(5)["site-a"]);
        }

        [Test]
        public void ARoundHoldsEveryTile()
        {
            var r = Rules();
            var first = r.Round(1, 1);
            Assert.AreEqual(0, first.Step);
            Assert.AreEqual(3, first.FloodedTiles);
            CollectionAssert.AreEqual(new[] { 3, 0, 2, 1 }, first.ClassCounts, "dry, then classes 1-3");
            Assert.AreEqual(3.5, first.Tile(2, 1).DepthM);
            Assert.AreEqual(0, r.Round(2, 4).FloodedTiles, "the last frame is dry");
            Assert.Throws<System.ArgumentOutOfRangeException>(() => r.Round(3, 1));
        }

        // ── Cedar Rapids against the Python ─────────────────────────────────────

        /// <summary>
        /// Every tile of every round, coded per tile as depth class, P/p (vehicle passable), U/u
        /// (road usable), C/c (road bridge closed), ~/. (permanent water), R/r (road closed), K/k
        /// (kept open), in package row order, one line per round, each followed by "\n". The hash
        /// was computed on 2026-11-21 with real_flood_sim engine/lib/scenario_loader.py (schema 2.2:
        /// tile_state with closed_road_tiles and keep_open_tiles) on the package with sha256
        /// a3fe0e39...deefb6f8.
        /// </summary>
        const string CedarParitySha256 = "978a29a4ded6f34d1a88631fa378f8dd19c2164889af47afb2c08792cce5d68e";

        static ScenarioRules Cedar()
        {
            ScenarioDataTests.IgnoreUnlessCedarPresent();
            var data = ScenarioData.Parse(File.ReadAllText(ScenarioDataTests.CedarPath()), out string error);
            Assert.IsNull(error);
            return new ScenarioRules(data);
        }

        [Test]
        public void CedarRapids_EveryTileOfEveryRoundMatchesThePython()
        {
            var r = Cedar();
            var d = r.Data;
            var sb = new StringBuilder(d.Width * d.Height * 7 * d.RoundCount + d.RoundCount);
            for (int day = 1; day <= d.GameDays; day++)
            for (int round = 1; round <= d.RoundsPerDay; round++)
            {
                var state = r.Round(day, round);
                for (int row = 0; row < d.Height; row++)
                for (int x = 0; x < d.Width; x++)
                {
                    var s = state.Tile(x, d.GameYOf(row));
                    sb.Append(s.DepthClass)
                      .Append(s.VehiclePassable ? 'P' : 'p')
                      .Append(s.RoadUsable ? 'U' : 'u')
                      .Append(s.BridgeClosed ? 'C' : 'c')
                      .Append(s.PermanentWater ? '~' : '.')
                      .Append(s.RoadClosed ? 'R' : 'r')
                      .Append(s.KeptOpen ? 'K' : 'k');
                }
                sb.Append('\n');
            }
            using (var sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.ASCII.GetBytes(sb.ToString()));
                string hex = string.Concat(hash.Select(b => b.ToString("x2")));
                Assert.AreEqual(CedarParitySha256, hex);
            }
        }

        [Test]
        public void CedarRapids_RoundCounts()
        {
            var r = Cedar();
            // day, round, class 1, class 2, class 3, passable, road usable, closed bridges, closed
            // road tiles, kept-open tiles (Python, schema 2.2 package).
            var expected = new[]
            {
                (1, 1, 20, 10, 1, 3872, 1462, 0, 0, 0),
                (2, 1, 14, 39, 33, 3803, 1426, 0, 19, 0),
                (3, 1, 17, 40, 57, 3774, 1419, 1, 19, 0),
                (5, 3, 16, 57, 275, 3560, 1323, 1, 19, 8),
                (8, 4, 18, 47, 77, 3746, 1410, 1, 19, 0),
            };
            foreach (var (day, round, c1, c2, c3, passable, usable, closed, roadsClosed, keptOpen) in expected)
            {
                var s = r.Round(day, round);
                string at = $"day {day}, round {round}";
                Assert.AreEqual(c1, s.ClassCounts[1], at);
                Assert.AreEqual(c2, s.ClassCounts[2], at);
                Assert.AreEqual(c3, s.ClassCounts[3], at);
                Assert.AreEqual(c1 + c2 + c3, s.FloodedTiles, at);
                int p = 0, u = 0, k = 0;
                for (int y = 0; y < r.Data.Height; y++)
                for (int x = 0; x < r.Data.Width; x++)
                {
                    var t = s.Tile(x, y);
                    if (t.VehiclePassable) p++;
                    if (t.RoadUsable) u++;
                    if (t.KeptOpen) k++;
                }
                Assert.AreEqual(passable, p, at);
                Assert.AreEqual(usable, u, at);
                Assert.AreEqual(closed, s.ClosedBridges.Count, at);
                Assert.AreEqual(roadsClosed, s.ClosedRoadTiles, at);
                Assert.AreEqual(keptOpen, k, at);
            }
            Assert.AreEqual("2008-06-09T00:00", r.Round(1, 1).Time);
        }

        /// <summary>E02 is dated 10 June with no time, so it sits at 23:00 (schema 2.2) and takes
        /// effect at the next round, Day 3 Round 1.</summary>
        [Test]
        public void CedarRapids_EdgewoodRoadBridgeClosesOnDay3()
        {
            var r = Cedar();
            var before = r.Round(2, 4).Tile(15, 55);
            var after = r.Round(3, 1).Tile(15, 55);
            Assert.IsTrue(before.PermanentWater && before.HasRoadBridge && before.VehiclePassable && before.RoadUsable);
            Assert.IsTrue(after.BridgeClosed);
            Assert.IsFalse(after.VehiclePassable);
            CollectionAssert.AreEquivalent(new[] { "bridge-edgewood-road" }, r.Round(3, 1).ClosedBridges);
        }

        [Test]
        public void CedarRapids_FacilityStatusAtTheEnd()
        {
            var r = Cedar();
            var status = r.Round(8, 4).FacilityStatus;
            Assert.AreEqual(8, status.Count);
            Assert.AreEqual("closed", status["H01"]);
            Assert.AreEqual("receiving_patients", status["H02"]);
            Assert.AreEqual("shelter_open", status["H03"]);
            Assert.AreEqual("flooded", status["H08"]);
            CollectionAssert.IsEmpty(r.Round(1, 1).FacilityStatus);
        }
    }
}
