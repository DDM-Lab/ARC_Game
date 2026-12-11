using System;
using UnityEngine;

namespace Cora.Scenario
{
    /// <summary>
    /// Where the cells of a map sit in the world. Cell (x, y) counts from 0 with x pointing east
    /// and y pointing north, as in the package's game coordinates and in <c>MapConfig</c>.
    ///
    /// Two layouts:
    /// <list type="bullet">
    /// <item><b>Fixed</b>: cell (0, 0) is centred on a given origin, whatever the map size. This
    /// is how instructor maps are placed today (<c>MapConfigApplier.gridOrigin</c>, (-13.5, -9.5)
    /// in MainScene), and it stays that way so a map that plays today plays the same.</item>
    /// <item><b>Centred</b>: for scenario maps of any size. Cell (0, 0) is centred on
    /// (1/2 - floor(W/2), 1/2 - floor(H/2)) cells, so every cell centre is a half-integer and lands
    /// in the middle of a whole-number tilemap cell, for odd sizes as well as even ones. Even
    /// sizes are centred on the world origin exactly; odd sizes sit half a cell east and north of
    /// it. For today's 28 x 20 map this is the scene's own origin, (-13.5, -9.5).</item>
    /// </list>
    /// </summary>
    public sealed class MapGrid
    {
        public int Width { get; }
        public int Height { get; }
        /// <summary>World position of the centre of cell (0, 0).</summary>
        public Vector3 Origin { get; }
        public float CellSize { get; }
        public bool IsCentred { get; }

        MapGrid(int width, int height, Vector3 origin, float cellSize, bool centred)
        {
            if (width <= 0 || height <= 0)
                throw new ArgumentOutOfRangeException(nameof(width), $"map size {width} x {height} must be positive");
            if (!(cellSize > 0f))
                throw new ArgumentOutOfRangeException(nameof(cellSize), $"cell size {cellSize} must be positive");
            Width = width;
            Height = height;
            Origin = origin;
            CellSize = cellSize;
            IsCentred = centred;
        }

        /// <summary>Today's layout: cell (0, 0) centred on <paramref name="origin"/>.</summary>
        public static MapGrid Fixed(int width, int height, Vector3 origin, float cellSize = 1f) =>
            new MapGrid(width, height, origin, cellSize, false);

        /// <summary>The scenario layout: the map centred on the world origin, cell centres on
        /// half-integers (in cells).</summary>
        public static MapGrid Centred(int width, int height, float cellSize = 1f)
        {
            // width / 2 is integer division, which is floor for positive sizes. Both factors are
            // exact in float for any map size the game can hold.
            var origin = new Vector3((0.5f - width / 2) * cellSize, (0.5f - height / 2) * cellSize, 0f);
            return new MapGrid(width, height, origin, cellSize, true);
        }

        public bool InBounds(int x, int y) => x >= 0 && x < Width && y >= 0 && y < Height;

        /// <summary>World position of the centre of cell (x, y). Cells outside the map follow
        /// the same spacing. Written as MapConfigApplier.GridToWorld always was, so the fixed
        /// layout gives bit-identical positions.</summary>
        public Vector3 CellCentre(int x, int y) =>
            Origin + new Vector3(x * CellSize, y * CellSize, 0f);

        /// <summary>The cell whose square holds world point <paramref name="world"/>. A point on a
        /// shared edge belongs to the cell east or north of it. The result may be outside the map;
        /// check it with <see cref="InBounds"/>.</summary>
        public Vector2Int CellAt(Vector3 world) => new Vector2Int(
            Mathf.FloorToInt((world.x - Origin.x) / CellSize + 0.5f),
            Mathf.FloorToInt((world.y - Origin.y) / CellSize + 0.5f));

        /// <summary>The world rectangle the map's cells cover.</summary>
        public Rect WorldRect => new Rect(
            Origin.x - CellSize * 0.5f, Origin.y - CellSize * 0.5f,
            Width * CellSize, Height * CellSize);

        public override string ToString() =>
            $"{(IsCentred ? "centred" : "fixed")} {Width} x {Height}, cell (0, 0) at ({Origin.x}, {Origin.y}), cell size {CellSize}";
    }
}
