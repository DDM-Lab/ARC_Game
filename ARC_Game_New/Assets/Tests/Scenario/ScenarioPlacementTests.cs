using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace Cora.Scenario.Tests
{
    /// <summary>Which package objects are placed, and their cells, uses, multipliers, names and
    /// slots (Phase 4), on a made-up package and on Cedar Rapids (counts computed in Python).</summary>
    public class ScenarioPlacementTests
    {
        static Cell C(int row, int col) => new Cell { row = row, col = col };

        /// <summary>
        /// The 3 x 2 tiny package (package row 0 = game y 1) with:
        ///   two communities named "Riverside": c1 at game (1, 1) over tiles (1, 1) and (2, 1); c2 at (0, 0) with no tiles;
        ///   site-a "School" at (2, 0), 2 cells, shelter verified, kitchen and casework unverified;
        ///   site-b "School" at (2, 0) too, one cell outside the grid, unverified shelter, kitchen and an unknown use;
        ///   site-c at (0, 0) with no name, over all 6 tiles; hotel-1 at (1, 1);
        ///   infra-1 with no coraType, and odd-1 with an unknown one.
        /// </summary>
        static ScenarioData Package()
        {
            var p = ScenarioDataTests.Tiny();
            p.tiles[1].communityId = "c1";
            p.tiles[2].communityId = "c1";
            p.communities = new[]
            {
                new ScenarioPackageCommunities { id = "c1", displayName = "Riverside", population = 500, anchor = C(0, 1), accessCell = C(1, 1) },
                new ScenarioPackageCommunities { id = "c2", displayName = "Riverside", population = 40, anchor = C(1, 0), accessCell = C(1, 0) },
            };
            p.facilities = new[]
            {
                new ScenarioPackageFacilities
                {
                    id = "site-a", displayName = "School", coraType = "AbandonedSite", subtype = "school",
                    anchor = C(1, 2), cells = new[] { C(1, 2), C(0, 2) }, accessCell = C(1, 1),
                    allowedUses = new[] { "shelter" }, unverifiedUses = new[] { "kitchen", "casework" },
                },
                new ScenarioPackageFacilities
                {
                    id = "site-b", displayName = "School", coraType = "AbandonedSite",
                    anchor = C(1, 2), cells = new[] { C(1, 2), C(5, 9) }, accessCell = C(1, 2),
                    allowedUses = new string[0], unverifiedUses = new[] { "shelter", "kitchen", "teleport" },
                },
                new ScenarioPackageFacilities
                {
                    id = "site-c", displayName = "", coraType = "AbandonedSite",
                    anchor = C(1, 0), cells = new[] { C(0, 0), C(0, 1), C(0, 2), C(1, 0), C(1, 1), C(1, 2) },
                    accessCell = C(1, 0),
                },
                new ScenarioPackageFacilities
                {
                    id = "hotel-1", displayName = "Inn", coraType = "Motel",
                    anchor = C(0, 1), cells = new[] { C(0, 1) }, accessCell = C(1, 1), allowedUses = new[] { "lodging" },
                },
                new ScenarioPackageFacilities { id = "infra-1", coraType = "", anchor = C(0, 0), cells = new[] { C(0, 0) } },
                new ScenarioPackageFacilities { id = "odd-1", coraType = "Depot", anchor = C(0, 0), cells = new[] { C(0, 0) } },
            };
            var data = ScenarioData.Parse(JsonUtility.ToJson(p), out string error);
            Assert.IsNull(error);
            return data;
        }

        static PlacedFacility Get(ScenarioPlacement placement, string id)
        {
            Assert.IsTrue(placement.TryGet(id, out var p), $"{id} placed");
            return p;
        }

        [Test]
        public void KindsFollowCoraType()
        {
            var placement = ScenarioPlacement.Build(Package(), verifiedUsesOnly: false);
            CollectionAssert.AreEqual(new[] { "c1", "c2" }, placement.Communities.Select(p => p.Id));
            CollectionAssert.AreEqual(new[] { "site-a", "site-b", "site-c" }, placement.Sites.Select(p => p.Id));
            CollectionAssert.AreEqual(new[] { "hotel-1" }, placement.Motels.Select(p => p.Id));
            CollectionAssert.AreEqual(new[] { "c1", "c2", "site-a", "site-b", "site-c", "hotel-1" }, placement.All.Select(p => p.Id));
            Assert.AreEqual(2, placement.NotPlaced);
            Assert.IsFalse(placement.TryGet("infra-1", out _));
            Assert.That(placement.Problems, Has.Some.Contains("unknown coraType 'Depot'"));
            CollectionAssert.AreEqual(new[] { 0, 1, 2 }, placement.Sites.Select(p => p.Index));
            Assert.AreEqual(0, Get(placement, "hotel-1").Index);
            Assert.AreEqual(540, placement.TotalPopulation);
        }

        [Test]
        public void CellsAreInGameCoordinates()
        {
            var placement = ScenarioPlacement.Build(Package(), verifiedUsesOnly: false);
            var c1 = Get(placement, "c1");
            Assert.AreEqual(new Vector2Int(1, 1), c1.Anchor);
            Assert.AreEqual(new Vector2Int(1, 0), c1.Access);
            CollectionAssert.AreEquivalent(new[] { new Vector2Int(1, 1), new Vector2Int(2, 1) }, c1.Cells);
            Assert.AreEqual(500, c1.Population);
            Assert.AreEqual(1, c1.CapacityMultiplier);
            CollectionAssert.AreEqual(new[] { new Vector2Int(0, 0) }, Get(placement, "c2").Cells, "a community with no tiles is its anchor");

            var a = Get(placement, "site-a");
            Assert.AreEqual(new Vector2Int(2, 0), a.Anchor);
            Assert.AreEqual(new Vector2Int(1, 0), a.Access);
            CollectionAssert.AreEqual(new[] { new Vector2Int(2, 0), new Vector2Int(2, 1) }, a.Cells);
            Assert.AreEqual(2, a.CapacityMultiplier);

            var b = Get(placement, "site-b");
            CollectionAssert.AreEqual(new[] { new Vector2Int(2, 0) }, b.Cells);
            Assert.AreEqual(1, b.CapacityMultiplier);
            Assert.That(placement.Problems, Has.Some.Contains("site-b: 1 footprint cells outside the grid dropped"));

            Assert.AreEqual(4, Get(placement, "site-c").CapacityMultiplier, "6 cells, capped at 4");
        }

        [Test]
        public void UnverifiedUsesFollowTheSwitch()
        {
            var open = ScenarioPlacement.Build(Package(), verifiedUsesOnly: false);
            Assert.AreEqual(SiteUses.Shelter | SiteUses.Kitchen | SiteUses.Casework, Get(open, "site-a").Uses);
            Assert.AreEqual(SiteUses.Shelter, Get(open, "site-a").VerifiedUses);
            Assert.AreEqual(SiteUses.Shelter | SiteUses.Kitchen, Get(open, "site-b").Uses);
            Assert.AreEqual(SiteUses.None, Get(open, "site-c").Uses);
            Assert.That(open.Problems, Has.Some.Contains("site-b: unknown use 'teleport' ignored"));
            Assert.That(open.Problems, Has.None.Contains("lodging"));

            var strict = ScenarioPlacement.Build(Package(), verifiedUsesOnly: true);
            Assert.IsTrue(strict.VerifiedUsesOnly);
            Assert.AreEqual(SiteUses.Shelter, Get(strict, "site-a").Uses);
            Assert.AreEqual(SiteUses.None, Get(strict, "site-b").Uses);
        }

        [Test]
        public void NamesAreUniqueAndSharedAnchorsSplit()
        {
            var placement = ScenarioPlacement.Build(Package(), verifiedUsesOnly: false);
            Assert.AreEqual("Riverside North", Get(placement, "c1").Name, "game (1, 1)");
            Assert.AreEqual("Riverside South", Get(placement, "c2").Name, "game (0, 0)");
            Assert.AreEqual("School", Get(placement, "site-a").Name);
            Assert.AreEqual("School (2)", Get(placement, "site-b").Name, "facilities are numbered, not given directions");
            Assert.AreEqual("site-c", Get(placement, "site-c").Name, "no displayName: the id");

            void Slot(string id, int slot, int count)
            {
                var p = Get(placement, id);
                Assert.AreEqual(slot, p.Slot, $"{id} slot");
                Assert.AreEqual(count, p.SlotCount, $"{id} slot count");
            }
            Slot("c1", 0, 2); Slot("hotel-1", 1, 2);     // game (1, 1)
            Slot("site-a", 0, 2); Slot("site-b", 1, 2);  // game (2, 0)
            Slot("c2", 0, 2); Slot("site-c", 1, 2);      // game (0, 0)
        }

        [Test]
        public void PlaceLabelsNameCommunitiesAndSharedOnesGetDirections()
        {
            ScenarioPackageCommunities Bg(string id, string label, string census, Cell anchor) => new ScenarioPackageCommunities
            {
                id = id, displayName = census, placeLabel = label, placeLabelBasis = label == "" ? "" : "subdivision",
                kind = "block_group", population = 10, anchor = anchor, accessCell = anchor,
            };
            var p = ScenarioDataTests.Tiny();
            p.communities = new[]
            {
                Bg("b1", "Cedar Hills", "Block group 1.1", C(1, 0)),   // game (0, 0)
                Bg("b2", "Cedar Hills", "Block group 1.2", C(1, 2)),   // game (2, 0)
                Bg("b3", "Cedar Hills", "Block group 1.3", C(0, 1)),   // game (1, 1)
                Bg("b4", "", "Block group 9", C(0, 0)),
                Bg("t1", "Twin", "Block group 2.1", C(0, 2)),          // same anchor: no direction
                Bg("t2", "Twin", "Block group 2.2", C(0, 2)),
            };
            p.facilities = new ScenarioPackageFacilities[0];
            var data = ScenarioData.Parse(JsonUtility.ToJson(p), out string error);
            Assert.IsNull(error);
            var placement = ScenarioPlacement.Build(data, verifiedUsesOnly: false);
            Assert.AreEqual("Cedar Hills West", Get(placement, "b1").Name);
            Assert.AreEqual("Cedar Hills East", Get(placement, "b2").Name);
            Assert.AreEqual("Cedar Hills North", Get(placement, "b3").Name);
            Assert.AreEqual("Block group 9", Get(placement, "b4").Name, "no placeLabel: the displayName");
            Assert.AreEqual("Twin", Get(placement, "t1").Name);
            Assert.AreEqual("Twin (2)", Get(placement, "t2").Name);
        }

        [Test]
        public void FloodedCellsFollowTheRound()
        {
            var data = Package();
            var placement = ScenarioPlacement.Build(data, verifiedUsesOnly: false);
            var rules = new ScenarioRules(data);
            var first = rules.Round(1, 1);    // "~0z" / "05a"
            var last = rules.Round(2, 4);     // dry apart from the river
            Assert.AreEqual(2, ScenarioPlacement.FloodedCells(Get(placement, "site-a"), first));
            Assert.AreEqual(1, ScenarioPlacement.FloodedCells(Get(placement, "c1"), first));
            Assert.AreEqual(3, ScenarioPlacement.FloodedCells(Get(placement, "site-c"), first), "the river isn't flood");
            Assert.AreEqual(0, ScenarioPlacement.FloodedCells(Get(placement, "site-a"), last));
        }

        [Test]
        public void CedarRapidsPlacement()
        {
            ScenarioDataTests.IgnoreUnlessCedarPresent();
            var data = ScenarioData.Parse(File.ReadAllText(ScenarioDataTests.CedarPath()), out string error);
            Assert.IsNull(error);
            var placement = ScenarioPlacement.Build(data, verifiedUsesOnly: false);
            Debug.Log($"[ScenarioPlacementTests] Cedar Rapids: {placement}");

            Assert.AreEqual(91, placement.Communities.Count);
            Assert.AreEqual(226, placement.Sites.Count);
            Assert.AreEqual(25, placement.Motels.Count);
            Assert.AreEqual(68, placement.NotPlaced);
            Assert.AreEqual(125867, placement.TotalPopulation);
            CollectionAssert.IsEmpty(placement.Problems);

            int Mult(int k) => placement.Sites.Count(s => s.CapacityMultiplier == k);
            Assert.AreEqual(new[] { 208, 3, 7, 8 }, new[] { Mult(1), Mult(2), Mult(3), Mult(4) });
            Assert.IsTrue(placement.Motels.All(m => m.CapacityMultiplier == 1));

            var all3 = SiteUses.Shelter | SiteUses.Kitchen | SiteUses.Casework;
            Assert.IsTrue(placement.Sites.All(s => s.Uses == all3), "unverified uses allowed: every site offers all three");
            var strict = ScenarioPlacement.Build(data, verifiedUsesOnly: true);
            Assert.AreEqual(85, strict.Sites.Count(s => s.Uses == SiteUses.Shelter));
            Assert.AreEqual(141, strict.Sites.Count(s => s.Uses == SiteUses.None));

            Assert.AreEqual(placement.All.Count, placement.All.Select(p => p.Name).Distinct().Count(), "names are unique");
            // place labels (package 23 Nov 2026): every block group is named; shared names get directions
            Assert.AreEqual(0, placement.Communities.Count(c => c.Name.StartsWith("Block group")));
            Assert.AreEqual(0, placement.Communities.Count(c => c.Name.Contains("(")), "no community needs a number");
            string N(string id) => Get(placement, id).Name;
            Assert.AreEqual("Czech Village", N("bg-191130026002"), "OSM place node");
            Assert.AreEqual("Vernon Heights West", N("bg-191130017004"));
            Assert.AreEqual("Vernon Heights East", N("bg-191130016002"));
            Assert.AreEqual("Cedar Hills North", N("bg-191130010022"));
            Assert.AreEqual("Cedar Hills West", N("bg-191130010021"));
            Assert.AreEqual("Cedar Hills East", N("bg-191130010031"));
            Assert.AreEqual("Cedar Rapids North", N("bg-191130008002"));
            Assert.AreEqual("Cedar Rapids", N("bg-191130025001"), "no direction left within 67.5 degrees; still unique");
            Assert.AreEqual("Marion Township West", N("bg-191130005003"));
            Assert.AreEqual(129, placement.All.Count(p => p.SlotCount > 1), "objects sharing an anchor cell");
            Assert.AreEqual(5, placement.All.Max(p => p.SlotCount));

            var first = placement.Communities[0];
            Assert.AreEqual("comm-kirkwood-estates", first.Id);
            Assert.AreEqual(new Vector2Int(33, 14), first.Anchor);
            Assert.AreEqual(new Vector2Int(42, 39), placement.Sites[0].Anchor);
            Assert.AreEqual("All Saints School", placement.Sites[0].Name);
            Assert.AreEqual(3949, placement.Communities.Sum(c => c.Cells.Count), "community areas");

            // The crest, Day 5 Round 3, against Python over the same package.
            var crest = new ScenarioRules(data).Round(5, 3);
            Assert.AreEqual(28, placement.Communities.Count(c => ScenarioPlacement.FloodedCells(c, crest) > 0));
            Assert.AreEqual(33, placement.Sites.Count(s => ScenarioPlacement.FloodedCells(s, crest) > 0));
            Assert.AreEqual(1, placement.Motels.Count(m => ScenarioPlacement.FloodedCells(m, crest) > 0));
        }
    }
}
