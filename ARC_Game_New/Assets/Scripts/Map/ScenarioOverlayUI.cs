using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// A canvas for the scenario map's own UI (the tile tooltip), created on first use, which only
/// happens on a scenario map. It matches MainScene's HUD canvas (rendered through the main camera
/// on the "UI" sorting layer), one step above it, so it also shows in gym frame captures. Nothing
/// on it blocks clicks. (Community task badges and the map's info panels live in the HUD canvas
/// instead, under its panels; see ScenarioCommunities and <see cref="InfoLayer"/>.)
/// </summary>
public static class ScenarioOverlayUI
{
    const string SortingLayer = "UI";
    static Canvas canvas;
    static RectTransform infoLayer;

    /// <summary>One pixel at 1080 p in HUD canvas units (1440 x 1024, matched on height).</summary>
    public const float HudUnit = 1024f / 1080f;

    /// <summary>The layer for the map's info panels (the photo credit and the round label), created
    /// on first use: in the community task badges' canvas right after the badges, so the panels draw
    /// over the map, the building overlays and the badges, and under every panel (the daily report,
    /// task panels, popups). Without ScenarioCommunities it is on this canvas. The hide-UI button
    /// (UIToggleButton) hides and shows it with the rest of the UI.</summary>
    static RectTransform InfoLayer()
    {
        if (infoLayer != null) return infoLayer;
        RectTransform badges = ScenarioCommunities.Instance != null ? ScenarioCommunities.Instance.BadgeLayer() : null;
        infoLayer = (RectTransform)new GameObject("ScenarioMapInfo", typeof(RectTransform)).transform;
        infoLayer.SetParent(badges != null ? badges.parent : Canvas.transform, false);
        if (badges != null) infoLayer.SetSiblingIndex(badges.GetSiblingIndex() + 1);
        infoLayer.anchorMin = Vector2.zero;
        infoLayer.anchorMax = Vector2.one;
        infoLayer.offsetMin = infoLayer.offsetMax = Vector2.zero;
        if (UIToggleButton.Instance != null) UIToggleButton.Instance.AddTarget(infoLayer.gameObject);
        return infoLayer;
    }

    /// <summary>A <see cref="Panel"/> on the info layer. If the UI is hidden, the layer is shown
    /// while the panel is made: TextMeshPro loads its font in Awake, which an inactive object skips,
    /// and without it <see cref="Fit"/> would size the panel to nothing.</summary>
    public static TextMeshProUGUI InfoPanel(string name, Vector2 anchor, Vector2 pivot, out RectTransform panel, float fontSize)
    {
        GameObject layer = InfoLayer().gameObject;
        bool shown = layer.activeSelf;
        layer.SetActive(true);
        TextMeshProUGUI text = Panel(name, anchor, pivot, out panel, fontSize, layer.transform);
        layer.SetActive(shown);
        return text;
    }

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
