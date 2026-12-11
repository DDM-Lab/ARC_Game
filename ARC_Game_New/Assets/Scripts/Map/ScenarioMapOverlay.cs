using UnityEngine;
using UnityEngine.Tilemaps;

/// <summary>
/// Tilemaps drawn over a scenario map: the scheduled flood (Phase 3), facility footprints and the
/// hovered community's area (Phase 4). Each sits in the same Grid as a given tilemap, so cells
/// line up, on the "Map" sorting layer.
/// </summary>
public static class ScenarioMapOverlay
{
    static Tile solid;

    /// <summary>A tilemap beside <paramref name="like"/>. With <paramref name="rendererLike"/> it
    /// copies that renderer's sorting, material and mode; otherwise it uses "Map" and <paramref name="order"/>.</summary>
    public static Tilemap Create(string name, Tilemap like, int order, TilemapRenderer rendererLike = null)
    {
        var go = new GameObject(name);
        go.transform.SetParent(like.transform.parent, false);
        go.transform.localPosition = like.transform.localPosition;
        go.transform.localRotation = like.transform.localRotation;
        go.transform.localScale = like.transform.localScale;

        var map = go.AddComponent<Tilemap>();
        map.tileAnchor = like.tileAnchor;
        map.orientation = like.orientation;
        var renderer = go.AddComponent<TilemapRenderer>();
        if (rendererLike != null)
        {
            renderer.sortingLayerID = rendererLike.sortingLayerID;
            renderer.sortingOrder = rendererLike.sortingOrder;
            renderer.sharedMaterial = rendererLike.sharedMaterial;
            renderer.mode = rendererLike.mode;
        }
        else
        {
            renderer.sortingLayerName = "Map";
            renderer.sortingOrder = order;
        }
        return map;
    }

    /// <summary>A plain white tile filling one cell, to be tinted per cell.</summary>
    public static TileBase SolidTile()
    {
        if (solid != null) return solid;
        var tex = Texture2D.whiteTexture;
        solid = ScriptableObject.CreateInstance<Tile>();
        solid.name = "ScenarioSolid";
        solid.sprite = Sprite.Create(tex, new Rect(0, 0, tex.width, tex.height), new Vector2(0.5f, 0.5f), tex.width);
        solid.flags = TileFlags.None;
        solid.colliderType = Tile.ColliderType.None;
        return solid;
    }

    /// <summary>Fills cells with one tile, tinted per cell. Tints after placing every tile: placing
    /// a rule tile refreshes its neighbours, and a tile's own flags would otherwise lock its colour.</summary>
    public static void Fill(Tilemap map, Vector3Int[] cells, TileBase tile, Color[] colours)
    {
        var tiles = new TileBase[cells.Length];
        for (int i = 0; i < tiles.Length; i++) tiles[i] = tile;
        map.SetTiles(cells, tiles);
        for (int i = 0; i < cells.Length; i++)
        {
            map.SetTileFlags(cells[i], TileFlags.None);
            map.SetColor(cells[i], colours[i]);
        }
    }

    public static Color Hex(string html, float alpha = 1f)
    {
        ColorUtility.TryParseHtmlString(html, out Color c);
        c.a = alpha;
        return c;
    }
}
