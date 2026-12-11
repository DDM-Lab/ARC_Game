using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// Strokes, dots and dashes drawn as one mesh on the "Map" sorting layer (Phase 6): the scenario
/// map's roads, bridges, river banks, community boundaries and grid, stroked the way the
/// real_flood_sim visualizer strokes them on its canvas. Coordinates and widths are in world
/// units. Build with the add methods, then <see cref="Apply"/>; <see cref="Clear"/> starts over.
/// Uses the map's own sprite material, so it is lit like the tilemaps; the colour is per vertex.
/// Colours are given as on screen (sRGB, like the visualizer's CSS). The project renders in linear
/// colour space, where Unity converts sprite and tile colours but not a mesh's vertex colours, so
/// they are converted here.
/// </summary>
public class ScenarioLineMesh
{
    readonly Mesh mesh;
    readonly MeshRenderer renderer;
    readonly List<Vector3> verts = new List<Vector3>();
    readonly List<Color> colours = new List<Color>();
    readonly List<int> tris = new List<int>();
    readonly bool linear;

    public GameObject GameObject { get; }

    public ScenarioLineMesh(string name, Transform parent, int order, Material material)
    {
        linear = QualitySettings.activeColorSpace == ColorSpace.Linear;
        GameObject = new GameObject(name);
        GameObject.transform.SetParent(parent, false);
        mesh = new Mesh { name = name, indexFormat = IndexFormat.UInt32 };
        mesh.MarkDynamic();
        GameObject.AddComponent<MeshFilter>().sharedMesh = mesh;
        renderer = GameObject.AddComponent<MeshRenderer>();
        renderer.sharedMaterial = material;
        renderer.sortingLayerName = "Map";
        renderer.sortingOrder = order;
        renderer.shadowCastingMode = ShadowCastingMode.Off;
        renderer.receiveShadows = false;
    }

    public void Clear()
    {
        verts.Clear();
        colours.Clear();
        tris.Clear();
    }

    /// <summary>A stroke from a to b, square at both ends (the canvas's "butt" cap).</summary>
    public void Segment(Vector2 a, Vector2 b, float width, Color32 c)
    {
        Vector2 d = b - a;
        float len = d.magnitude;
        if (len < 1e-6f || width <= 0f) return;
        Vector2 n = new Vector2(-d.y, d.x) * (0.5f * width / len);
        Quad(a - n, a + n, b + n, b - n, c);
    }

    /// <summary>A stroke from a to b as dashes and gaps, starting with a dash at a. With round
    /// caps each dash also gets a half-disc at both ends, as the canvas draws them.</summary>
    public void Dashed(Vector2 a, Vector2 b, float width, Color32 c, float dash, float gap, bool roundCaps)
    {
        Vector2 d = b - a;
        float len = d.magnitude;
        if (len < 1e-6f || dash + gap <= 0f) return;
        Vector2 dir = d / len;
        for (float s = 0f; s < len; s += dash + gap)
        {
            float e = Mathf.Min(len, s + dash);
            Segment(a + dir * s, a + dir * e, width, c);
            if (roundCaps)
            {
                Disc(a + dir * s, 0.5f * width, c, 8);
                Disc(a + dir * e, 0.5f * width, c, 8);
            }
        }
    }

    /// <summary>A filled disc.</summary>
    public void Disc(Vector2 centre, float radius, Color32 c, int sides = 12)
    {
        if (radius <= 0f) return;
        Color v = Vertex(c);
        int i0 = verts.Count;
        verts.Add(centre);
        colours.Add(v);
        for (int k = 0; k < sides; k++)
        {
            float t = k * Mathf.PI * 2f / sides;
            verts.Add(centre + new Vector2(Mathf.Cos(t), Mathf.Sin(t)) * radius);
            colours.Add(v);
        }
        for (int k = 0; k < sides; k++)
        {
            tris.Add(i0);
            tris.Add(i0 + 1 + (k + 1) % sides);
            tris.Add(i0 + 1 + k);
        }
    }

    /// <summary>A filled axis-aligned rectangle.</summary>
    public void Rect(Vector2 min, Vector2 max, Color32 c) =>
        Quad(min, new Vector2(min.x, max.y), max, new Vector2(max.x, min.y), c);

    /// <summary>A screen colour as the vertex colour that shows it.</summary>
    Color Vertex(Color c) => linear ? c.linear : c;

    void Quad(Vector2 p0, Vector2 p1, Vector2 p2, Vector2 p3, Color32 c)
    {
        Color v = Vertex(c);
        int i = verts.Count;
        verts.Add(p0); verts.Add(p1); verts.Add(p2); verts.Add(p3);
        colours.Add(v); colours.Add(v); colours.Add(v); colours.Add(v);
        tris.Add(i); tris.Add(i + 1); tris.Add(i + 2);
        tris.Add(i); tris.Add(i + 2); tris.Add(i + 3);
    }

    public void Apply()
    {
        mesh.Clear();
        mesh.SetVertices(verts);
        mesh.SetColors(colours);
        mesh.SetTriangles(tris, 0, true);
    }

    public bool Visible
    {
        get => renderer.enabled;
        set => renderer.enabled = value;
    }
}
