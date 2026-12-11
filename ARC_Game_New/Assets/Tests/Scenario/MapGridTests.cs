using System;
using NUnit.Framework;
using UnityEngine;

namespace Cora.Scenario.Tests
{
    /// <summary>The two map layouts: the fixed one must reproduce today's placement exactly, and
    /// the centred one must put every cell centre in the middle of a whole-number tilemap cell.</summary>
    public class MapGridTests
    {
        // MapConfigApplier.gridOrigin as serialized in MainScene, and the code default.
        static readonly Vector3 SceneOrigin = new Vector3(-13.5f, -9.5f, 0f);
        static readonly Vector3 CodeDefaultOrigin = new Vector3(-14.5f, -9.5f, 0f);

        // ── Fixed: today's instructor maps ───────────────────────────────────

        [Test]
        public void Fixed_MatchesTodaysGridToWorld_BitForBit()
        {
            foreach (var origin in new[] { SceneOrigin, CodeDefaultOrigin })
            foreach (var (w, h) in new[] { (28, 20), (30, 20), (69, 59) })
            {
                var g = MapGrid.Fixed(w, h, origin);
                for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    // The expression MapConfigApplier.GridToWorld used before MapGrid.
                    Vector3 today = origin + new Vector3(x * 1f, y * 1f, 0f);
                    Vector3 now = g.CellCentre(x, y);
                    Assert.IsTrue(today.x == now.x && today.y == now.y && today.z == now.z,
                        $"{w} x {h} at {origin}: cell ({x}, {y}) moved from {today} to {now}");
                }
            }
        }

        [Test]
        public void Fixed_SceneOrigin_CoversTheTilemapCellsTheGymReports()
        {
            // The gym's map_grid for MainScene: cells x -14..13, y -10..9 (28 x 20).
            var g = MapGrid.Fixed(28, 20, SceneOrigin);
            Assert.AreEqual(new Vector2Int(-14, -10), TilemapCell(g.CellCentre(0, 0)));
            Assert.AreEqual(new Vector2Int(13, 9), TilemapCell(g.CellCentre(27, 19)));
            Assert.AreEqual(new Rect(-14f, -10f, 28f, 20f), g.WorldRect);
            Assert.IsFalse(g.IsCentred);
        }

        // ── Centred: scenario maps ───────────────────────────────────────────

        static readonly (int w, int h)[] Sizes = { (69, 59), (35, 30), (30, 20), (28, 20), (1, 1), (2, 3), (3, 2) };

        [Test]
        public void Centred_EveryCellCentreIsInTheMiddleOfATilemapCell()
        {
            foreach (var (w, h) in Sizes)
            {
                var g = MapGrid.Centred(w, h);
                for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    Vector3 c = g.CellCentre(x, y);
                    Assert.AreEqual(0.5f, c.x - Mathf.Floor(c.x), $"{w} x {h}: cell ({x}, {y}) x = {c.x}");
                    Assert.AreEqual(0.5f, c.y - Mathf.Floor(c.y), $"{w} x {h}: cell ({x}, {y}) y = {c.y}");
                }
            }
        }

        [Test]
        public void Centred_NeighbouringCellsLandInNeighbouringTilemapCells()
        {
            var g = MapGrid.Centred(69, 59);
            Vector2Int first = TilemapCell(g.CellCentre(0, 0));
            for (int y = 0; y < 59; y++)
            for (int x = 0; x < 69; x++)
                Assert.AreEqual(first + new Vector2Int(x, y), TilemapCell(g.CellCentre(x, y)), $"cell ({x}, {y})");
        }

        [Test]
        public void Centred_CedarRapidsSize_Placement()
        {
            var g = MapGrid.Centred(69, 59);
            Assert.AreEqual(new Vector3(-33.5f, -28.5f, 0f), g.Origin);
            Assert.AreEqual(new Vector2Int(-34, -29), TilemapCell(g.CellCentre(0, 0)));
            Assert.AreEqual(new Vector2Int(34, 29), TilemapCell(g.CellCentre(68, 58)));
            // Odd sizes sit half a cell east and north of the world origin.
            Assert.AreEqual(new Rect(-34f, -29f, 69f, 59f), g.WorldRect);
            Assert.IsTrue(g.IsCentred);
        }

        [Test]
        public void Centred_EvenSizesAreCentredOnTheWorldOrigin()
        {
            Assert.AreEqual(new Rect(-15f, -10f, 30f, 20f), MapGrid.Centred(30, 20).WorldRect);
            Assert.AreEqual(new Rect(-14f, -10f, 28f, 20f), MapGrid.Centred(28, 20).WorldRect);
        }

        [Test]
        public void Centred_TodaysMapSize_GivesTheScenesOwnOrigin()
        {
            Assert.AreEqual(SceneOrigin, MapGrid.Centred(28, 20).Origin);
        }

        [Test]
        public void Centred_LargerCells_StaySymmetric()
        {
            var g = MapGrid.Centred(4, 4, 2f);
            Assert.AreEqual(new Vector3(-3f, -3f, 0f), g.Origin);
            Assert.AreEqual(new Vector3(3f, 3f, 0f), g.CellCentre(3, 3));
            Assert.AreEqual(new Rect(-4f, -4f, 8f, 8f), g.WorldRect);
        }

        // ── CellAt ───────────────────────────────────────────────────────────

        [Test]
        public void CellAt_RoundTripsEveryCell_FromCentreAndNearItsCorners()
        {
            foreach (var g in new[] { MapGrid.Centred(69, 59), MapGrid.Fixed(28, 20, SceneOrigin), MapGrid.Centred(4, 4, 2f) })
            {
                float d = g.CellSize * 0.49f;
                for (int y = 0; y < g.Height; y++)
                for (int x = 0; x < g.Width; x++)
                {
                    Vector3 c = g.CellCentre(x, y);
                    var want = new Vector2Int(x, y);
                    Assert.AreEqual(want, g.CellAt(c), $"{g}: centre of ({x}, {y})");
                    Assert.AreEqual(want, g.CellAt(c + new Vector3(-d, -d, 0f)), $"{g}: south-west of ({x}, {y})");
                    Assert.AreEqual(want, g.CellAt(c + new Vector3(d, d, 0f)), $"{g}: north-east of ({x}, {y})");
                }
            }
        }

        [Test]
        public void CellAt_OutsideTheMap_IsOutOfBounds()
        {
            var g = MapGrid.Centred(69, 59);
            Rect r = g.WorldRect;
            Vector2Int west = g.CellAt(new Vector3(r.xMin - 0.1f, 0f, 0f));
            Vector2Int north = g.CellAt(new Vector3(0f, r.yMax + 0.1f, 0f));
            Assert.AreEqual(-1, west.x);
            Assert.AreEqual(59, north.y);
            Assert.IsFalse(g.InBounds(west.x, west.y));
            Assert.IsFalse(g.InBounds(north.x, north.y));
            Assert.IsTrue(g.InBounds(0, 0));
            Assert.IsTrue(g.InBounds(68, 58));
        }

        // ── Arguments ────────────────────────────────────────────────────────

        [Test]
        public void RejectsEmptySizesAndCells()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => MapGrid.Centred(0, 5));
            Assert.Throws<ArgumentOutOfRangeException>(() => MapGrid.Centred(5, -1));
            Assert.Throws<ArgumentOutOfRangeException>(() => MapGrid.Centred(5, 5, 0f));
            Assert.Throws<ArgumentOutOfRangeException>(() => MapGrid.Fixed(5, 5, SceneOrigin, float.NaN));
        }

        /// <summary>The tilemap cell holding a world point, for a Grid at the world origin with
        /// 1-unit cells (MainScene's).</summary>
        static Vector2Int TilemapCell(Vector3 world) =>
            new Vector2Int(Mathf.FloorToInt(world.x), Mathf.FloorToInt(world.y));
    }
}
