using UnityEngine;
using UnityEngine.Tilemaps;
using System.Collections;
using Cora.Scenario;

public class BridgeTilemapVisualizer : MonoBehaviour
{
    [Header("Tilemaps")]
    public Tilemap groundTilemap;
    public Tilemap roadTilemap;
    public Tilemap bridgeTilemap;

    [Header("Tiles")]
    public TileBase riverTile;
    public TileBase bridgeTile;

    IEnumerator Start()
    {
        Debug.Log("[BridgeTilemapVisualizer] Start called");

        MapConfigApplier applier = FindObjectOfType<MapConfigApplier>();
        if (applier != null)
        {
            Debug.Log("[BridgeTilemapVisualizer] Waiting for MapConfigApplier...");
            float timeout = 10f;
            float elapsed = 0f;
            // A scenario package may take longer than the timeout to download; the applier waits
            // for it, so wait for the applier. With no scenario the status is never "loading".
            while (!applier.hasApplied &&
                   (elapsed < timeout || ScenarioLoader.Status == ScenarioLoader.StatusLoading))
            {
                elapsed += Time.deltaTime;
                yield return null;
            }
            if (!applier.hasApplied)
                Debug.LogWarning("[BridgeTilemapVisualizer] MapConfigApplier timed out — proceeding anyway.");

            if (applier.ScenarioLayers != null)
            {
                PlaceScenarioBridges(applier);
                yield break;
            }
        }
        else
        {
            Debug.Log("[BridgeTilemapVisualizer] No MapConfigApplier found, running immediately.");
        }

        PlaceBridgeTiles();
    }

    /// <summary>A scenario map's bridges come from the package: the road bridges on water tiles
    /// (ScenarioMapLayers). Rail bridges carry no vehicles and aren't drawn. Roads marked on
    /// water without a road bridge were left out of the road layer, so no bridge is guessed there.</summary>
    void PlaceScenarioBridges(MapConfigApplier applier)
    {
        if (roadTilemap == null || bridgeTilemap == null || bridgeTile == null)
        {
            Debug.LogWarning($"[BridgeTilemapVisualizer] Missing reference — road:{roadTilemap} bridge:{bridgeTilemap} bridgeTile:{bridgeTile}");
            return;
        }

        bridgeTilemap.ClearAllTiles();
        var layers = applier.ScenarioLayers;
        foreach (Vector2Int c in layers.BridgesOverWater)
        {
            Vector3Int pos = bridgeTilemap.WorldToCell(applier.GridToWorld(c.x, c.y));
            PlaceBridge(pos);
        }

        Debug.Log($"[BridgeTilemapVisualizer] Scenario: placed {layers.BridgesOverWater.Count} road bridges " +
                  $"from the package; {layers.DroppedWaterRoads} road tiles on water without a bridge were left out.");
    }

    void PlaceBridge(Vector3Int pos)
    {
        bool hasVertical = roadTilemap.GetTile(pos + Vector3Int.up) != null
                        || roadTilemap.GetTile(pos + Vector3Int.down) != null;

        bridgeTilemap.SetTile(pos, bridgeTile);

        if (hasVertical)
            bridgeTilemap.SetTransformMatrix(pos, Matrix4x4.identity);
        else
            bridgeTilemap.SetTransformMatrix(pos, Matrix4x4.TRS(Vector3.zero, Quaternion.Euler(0f, 0f, 90f), Vector3.one));
    }

    void PlaceBridgeTiles()
    {
        if (groundTilemap == null || roadTilemap == null || bridgeTilemap == null || riverTile == null || bridgeTile == null)
        {
            Debug.LogWarning($"[BridgeTilemapVisualizer] Missing reference — ground:{groundTilemap} road:{roadTilemap} bridge:{bridgeTilemap} riverTile:{riverTile} bridgeTile:{bridgeTile}");
            return;
        }

        bridgeTilemap.ClearAllTiles();

        BoundsInt bounds = roadTilemap.cellBounds;
        Debug.Log($"[BridgeTilemapVisualizer] Scanning road bounds {bounds}");

        int roadCount = 0, bridgeCount = 0;

        for (int x = bounds.xMin; x < bounds.xMax; x++)
        {
            for (int y = bounds.yMin; y < bounds.yMax; y++)
            {
                Vector3Int pos = new Vector3Int(x, y, 0);

                TileBase road = roadTilemap.GetTile(pos);
                if (road == null) continue;
                roadCount++;

                TileBase ground = groundTilemap.GetTile(pos);
                Debug.Log($"[BridgeTilemapVisualizer] Road at {pos}, ground tile: {(ground != null ? ground.name : "null")}, riverTile: {riverTile.name}, match: {ground == riverTile}");

                if (ground != riverTile) continue;

                bool hasVertical = roadTilemap.GetTile(pos + Vector3Int.up) != null
                                || roadTilemap.GetTile(pos + Vector3Int.down) != null;

                bridgeTilemap.SetTile(pos, bridgeTile);

                if (hasVertical)
                    bridgeTilemap.SetTransformMatrix(pos, Matrix4x4.identity);
                else
                    bridgeTilemap.SetTransformMatrix(pos, Matrix4x4.TRS(Vector3.zero, Quaternion.Euler(0f, 0f, 90f), Vector3.one));

                bridgeCount++;
            }
        }

        Debug.Log($"[BridgeTilemapVisualizer] Done — {roadCount} road tiles scanned, {bridgeCount} bridges placed.");
    }
}
