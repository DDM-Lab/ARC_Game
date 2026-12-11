using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// A canvas for the scenario map's own UI (the round label and the tile tooltip), created on
/// first use, which only happens on a scenario map. It matches MainScene's HUD canvas (rendered
/// through the main camera on the "UI" sorting layer), one step above it, so it also shows in
/// gym frame captures. Nothing on it blocks clicks. (Community task badges live in the HUD
/// canvas instead; see ScenarioCommunities.)
/// </summary>
public static class ScenarioOverlayUI
{
    const string SortingLayer = "UI";
    static Canvas canvas;

    public static Canvas Canvas
    {
        get
        {
            if (canvas == null) canvas = Create();
            return canvas;
        }
    }

    static Canvas Create()
    {
        var go = new GameObject("ScenarioOverlayUI");
        var c = go.AddComponent<Canvas>();
        Camera cam = Camera.main;
        if (cam != null)
        {
            c.renderMode = RenderMode.ScreenSpaceCamera;
            c.worldCamera = cam;
            c.planeDistance = 100f;
        }
        else
        {
            c.renderMode = RenderMode.ScreenSpaceOverlay;
        }
        c.sortingLayerName = SortingLayer;
        c.sortingOrder = 10;

        var scaler = go.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        scaler.matchWidthOrHeight = 0.5f;
        return c;
    }

    /// <summary>A dark panel holding one text (no word wrap), anchored and pivoted as given, on this
    /// canvas or under <paramref name="parent"/>.</summary>
    public static TextMeshProUGUI Panel(string name, Vector2 anchor, Vector2 pivot, out RectTransform panel,
                                        float fontSize = 24f, Transform parent = null)
    {
        var p = new GameObject(name, typeof(RectTransform), typeof(Image));
        p.transform.SetParent(parent != null ? parent : Canvas.transform, false);
        panel = (RectTransform)p.transform;
        panel.anchorMin = panel.anchorMax = anchor;
        panel.pivot = pivot;
        var image = p.GetComponent<Image>();
        image.color = new Color(0.07f, 0.09f, 0.11f, 0.85f);
        image.raycastTarget = false;

        var t = new GameObject("Text", typeof(RectTransform));
        t.transform.SetParent(p.transform, false);
        var rt = (RectTransform)t.transform;
        rt.anchorMin = Vector2.zero;
        rt.anchorMax = Vector2.one;
        rt.offsetMin = new Vector2(PadX, PadY);
        rt.offsetMax = new Vector2(-PadX, -PadY);

        var text = t.AddComponent<TextMeshProUGUI>();
        text.fontSize = fontSize;
        text.color = Color.white;
        text.raycastTarget = false;
        text.enableWordWrapping = false;
        return text;
    }

    const float PadX = 14f, PadY = 8f;

    /// <summary>Sizes a panel to its text plus padding.</summary>
    public static void Fit(RectTransform panel, TextMeshProUGUI text)
    {
        Vector2 size = text.GetPreferredValues(text.text);
        panel.sizeDelta = new Vector2(size.x + 2f * PadX, size.y + 2f * PadY);
    }

    /// <summary>A screen point in the canvas's coordinates (origin at its centre).</summary>
    public static Vector2 ScreenToCanvas(Vector2 screen)
    {
        var rt = (RectTransform)Canvas.transform;
        Camera cam = Canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : Canvas.worldCamera;
        RectTransformUtility.ScreenPointToLocalPointInRectangle(rt, screen, cam, out Vector2 local);
        return local;
    }
}
