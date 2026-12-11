using System;
using System.Collections;
using System.Collections.Generic;
using Cora.Scenario;
using UnityEngine;
using UnityEngine.Networking;

/// <summary>
/// The scenario map's background photo (Phase 6), drawn under the map's colours as the
/// real_flood_sim visualizer draws its background map. tools/bake_scenario_basemap.py bakes it
/// into &lt;name&gt;.basemap/ beside the package: basemap.json and JPEG chunks of the grid.
///
/// It loads in the background after the map is painted. The chunks show together once all have
/// loaded; then <see cref="Shown"/> is set and <see cref="Ready"/> fires, and ScenarioMapStyle
/// makes its tile colours see-through. Without the folder, or if any chunk fails, the map keeps
/// opaque colours and no photo.
/// </summary>
public class ScenarioBasemap : MonoBehaviour
{
    [Serializable] class Manifest
    {
        public int format;
        public string scenarioId;
        public ManifestGrid grid;
        public int pxPerCell;
        public ManifestChunk[] chunks;
        public ManifestSource source;
        public string attribution;
        public string bakedAt;
    }
    [Serializable] class ManifestGrid { public int width, height; public double north, south, west, east; }
    [Serializable] class ManifestChunk { public string file; public int row, col, rows, cols; }
    [Serializable] class ManifestSource { public string name; public int zoom; }

    const int SupportedFormat = 1;
    const int TimeoutSeconds = 60;

    /// <summary>Every chunk has loaded and is showing.</summary>
    public bool Shown { get; private set; }
    /// <summary>The photo's credit line, from basemap.json.</summary>
    public string Attribution { get; private set; } = "";
    public event Action Ready;

    readonly List<SpriteRenderer> chunks = new List<SpriteRenderer>();
    readonly List<Texture2D> textures = new List<Texture2D>();

    /// <summary>The basemap folder for a configured scenarioUrl: "…/x.scenario.json" → "…/x.basemap/".</summary>
    public static string FolderFor(string scenarioUrl)
    {
        if (string.IsNullOrEmpty(scenarioUrl)) return null;
        string url = scenarioUrl;
        int query = url.IndexOf('?');
        if (query >= 0) url = url.Substring(0, query);
        const string suffix = ".scenario.json";
        string stem = url.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)
            ? url.Substring(0, url.Length - suffix.Length)
            : url;
        return stem + ".basemap/";
    }

    public void Init(ScenarioData data, MapConfigApplier applier, string scenarioUrl, int sortingOrder, Material material)
    {
        string folder = FolderFor(scenarioUrl);
        if (folder == null) return;
        StartCoroutine(Load(data, applier, folder, sortingOrder, material));
    }

    IEnumerator Load(ScenarioData data, MapConfigApplier applier, string folder, int order, Material material)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        string manifestUrl = ScenarioLoader.Resolve(folder + "basemap.json");
        Manifest m = null;
        using (var req = UnityWebRequest.Get(manifestUrl))
        {
            req.timeout = TimeoutSeconds;
            yield return req.SendWebRequest();
            if (req.result != UnityWebRequest.Result.Success)
            {
                Debug.Log($"[ScenarioMap] No background photo ({manifestUrl}: {req.error}); the map is drawn without one.");
                yield break;
            }
            try { m = JsonUtility.FromJson<Manifest>(req.downloadHandler.text); }
            catch (Exception e) { Debug.LogWarning($"[ScenarioMap] {manifestUrl} is not a basemap manifest: {e.Message}"); yield break; }
        }

        string problem = Check(m, data);
        if (problem != null)
        {
            Debug.LogWarning($"[ScenarioMap] Background photo not used: {problem}. Rebake it with tools/bake_scenario_basemap.py.");
            yield break;
        }

        // DXT1 keeps the photo at 4 bits a pixel on the GPU (a JPEG loaded into a DXT texture
        // comes out as DXT5, twice the size, so it is decoded to RGB and compressed after).
        bool compress = SystemInfo.SupportsTextureFormat(TextureFormat.DXT1);
        var root = new GameObject("ScenarioBasemap").transform;
        root.SetParent(transform, false);
        float cell = applier.cellWorldSize;
        long bytes = 0;
        int width = 0, height = 0;

        foreach (var c in m.chunks)
        {
            string url = ScenarioLoader.Resolve(folder + c.file);
            byte[] jpeg;
            using (var req = UnityWebRequest.Get(url))
            {
                req.timeout = TimeoutSeconds;
                yield return req.SendWebRequest();
                if (req.result != UnityWebRequest.Result.Success)
                {
                    Debug.LogWarning($"[ScenarioMap] Background photo not used: {url}: {req.error}.");
                    Discard(root);
                    yield break;
                }
                jpeg = req.downloadHandler.data;
            }

            var tex = new Texture2D(4, 4, TextureFormat.RGB24, true) { name = "Basemap " + c.file };
            if (!tex.LoadImage(jpeg, false))
            {
                Debug.LogWarning($"[ScenarioMap] Background photo not used: {c.file} is not an image.");
                Destroy(tex);
                Discard(root);
                yield break;
            }
            if (compress) tex.Compress(false);
            tex.Apply(false, true);      // frees the CPU copy
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Trilinear;
            textures.Add(tex);
            bytes += jpeg.Length;
            if (c.row == 0) width += tex.width;
            if (c.col == 0) height += tex.height;

            // Package rows run north to south; the chunk's south-west corner is its lowest game row.
            int gameYBottom = data.Height - c.row - c.rows;
            Vector3 centre = applier.GridToWorld(c.col, gameYBottom);
            var sprite = Sprite.Create(tex, new Rect(0, 0, tex.width, tex.height), Vector2.zero,
                                       tex.width / (c.cols * cell), 0, SpriteMeshType.FullRect);
            sprite.name = tex.name;
            var go = new GameObject(c.file);
            go.transform.SetParent(root, false);
            go.transform.position = new Vector3(centre.x - 0.5f * cell, centre.y - 0.5f * cell, 0f);
            var sr = go.AddComponent<SpriteRenderer>();
            sr.sprite = sprite;
            if (material != null) sr.sharedMaterial = material;
            sr.sortingLayerName = "Map";
            sr.sortingOrder = order;
            sr.enabled = false;
            chunks.Add(sr);
        }

        foreach (var sr in chunks) sr.enabled = true;
        Attribution = m.attribution ?? "";
        Shown = true;
        var first = textures[0];
        Debug.Log($"[ScenarioMap] Background photo '{m.source?.name}' (zoom {m.source?.zoom}, baked {m.bakedAt}): " +
                  $"{m.chunks.Length} chunks, {width} x {height} px, {bytes / 1e6:F1} MB, " +
                  $"{first.format} with {first.mipmapCount} mip levels; loaded in {clock.ElapsedMilliseconds} ms");
        Ready?.Invoke();
    }

    /// <summary>Why the manifest can't be drawn on this package's grid, or null.</summary>
    static string Check(Manifest m, ScenarioData data)
    {
        if (m == null || m.grid == null || m.chunks == null || m.chunks.Length == 0) return "basemap.json lists no chunks";
        if (m.format != SupportedFormat) return $"basemap.json format {m.format}, expected {SupportedFormat}";
        var g = data.Package.grid;
        if (m.grid.width != data.Width || m.grid.height != data.Height)
            return $"it was baked for a {m.grid.width} x {m.grid.height} grid, the package is {data.Width} x {data.Height}";
        const double tol = 1e-6;
        if (Math.Abs(m.grid.north - g.north) > tol || Math.Abs(m.grid.south - g.south) > tol ||
            Math.Abs(m.grid.west - g.west) > tol || Math.Abs(m.grid.east - g.east) > tol)
            return "its bounds differ from the package's grid";
        foreach (var c in m.chunks)
            if (c.rows <= 0 || c.cols <= 0 || c.row < 0 || c.col < 0 || c.row + c.rows > data.Height || c.col + c.cols > data.Width)
                return $"chunk {c.file} lies outside the grid";
        return null;
    }

    void Discard(Transform root)
    {
        foreach (var t in textures) Destroy(t);
        textures.Clear();
        chunks.Clear();
        Destroy(root.gameObject);
    }

    void OnDestroy()
    {
        foreach (var t in textures) if (t != null) Destroy(t);
    }
}
