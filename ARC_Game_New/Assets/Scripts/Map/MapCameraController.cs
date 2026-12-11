using System.Collections;
using UnityEngine;
using UnityEngine.EventSystems;

/// <summary>
/// Fit, zoom and pan for a map bigger than the screen (Phase 2, step 7). Added to the main camera
/// at runtime by MapConfigApplier.ApplyScenario and nowhere else, so with no scenario the camera
/// stays where MapSystem puts it (size 10 on (0, 0)), which GymCameraCapture renders.
///
/// Controls: the scroll wheel zooms toward the cursor, between <see cref="minOrthoSize"/> and the
/// fitted view; dragging the map past a small threshold pans it, so a click is still a click; the
/// arrow keys pan. Input over UI is ignored. The view never leaves the map. Uses unscaled time,
/// because the clock keeps Time.timeScale at 0 between rounds.
/// </summary>
[RequireComponent(typeof(Camera))]
public class MapCameraController : MonoBehaviour
{
    [Tooltip("Closest zoom: half the visible height, in world units (cells).")]
    public float minOrthoSize = 4f;
    [Tooltip("Margin around the map in the fitted view, as a fraction of its size.")]
    public float fitMargin = 0.02f;
    [Tooltip("Zoom change per scroll-wheel notch.")]
    public float zoomStep = 0.12f;
    [Tooltip("Screen pixels the pointer must move before a press becomes a drag.")]
    public float dragThresholdPixels = 8f;
    [Tooltip("Arrow-key pan speed, in screen heights per second.")]
    public float keyPanSpeed = 0.8f;
    [Tooltip("Building labels show only when zoomed in to this size or closer (Phase 4).")]
    public float labelMaxOrthoSize = 8f;

    Camera cam;
    Rect map;
    float maxOrthoSize;
    float fittedAspect;

    bool pressed, dragging;
    Vector3 pressScreen, lastScreen;

    public Rect MapRect => map;
    public bool IsDragging => dragging;
    /// <summary>The latest press became a drag. Stays set until the next press.</summary>
    public bool LastPressDragged { get; private set; }
    /// <summary>Zoomed in far enough for building labels.</summary>
    public bool LabelsShown => cam != null && cam.orthographicSize <= labelMaxOrthoSize;
    /// <summary>
    /// Scale for screen-space overlays drawn at a fixed size for today's camera (a built facility's
    /// overlay): 1 at the closest zoom, shrinking with the map as it zooms out, down to
    /// <see cref="MinOverlayScale"/> so its 16-point text stays readable (about 11 px at 1080 p).
    /// At the closest zoom a building here is about as big on screen as on today's map (0.9 cell
    /// at size 4, vs about 2.5 cells at size 10), so the overlay keeps today's proportions there.
    /// Overlays hide with the labels.
    /// </summary>
    public float OverlayScale => cam == null ? 1f : Mathf.Clamp(minOrthoSize / cam.orthographicSize, MinOverlayScale, 1f);
    public const float MinOverlayScale = 0.65f;

    /// <summary>The controller on a scenario map, else null (today's map).</summary>
    public static MapCameraController Active { get; private set; }

    /// <summary>For an object's OnMouseDown: today's map acts on the press. A scenario map
    /// doesn't, because the press may start a drag of the map.</summary>
    public static bool ClickOnPress => Active == null;
    /// <summary>For an object's OnMouseUpAsButton: a scenario map acts on the release, unless the
    /// press became a drag.</summary>
    public static bool ClickOnRelease => Active != null && !Active.LastPressDragged;

    void OnDestroy()
    {
        if (Active == this) Active = null;
    }

    /// <summary>Frames <paramref name="mapRect"/> and limits the view to it.</summary>
    public void Init(Rect mapRect)
    {
        cam = GetComponent<Camera>();
        cam.orthographic = true;
        Active = this;
        map = mapRect;
        FitToMap();
        Debug.Log($"[MapCamera] Map {map.width} x {map.height} at ({map.xMin}, {map.yMin}); " +
                  $"fitted size {maxOrthoSize:F2}, closest {minOrthoSize:F2}");
    }

    public void FitToMap()
    {
        UpdateZoomLimit();
        cam.orthographicSize = maxOrthoSize;
        var p = transform.position;
        transform.position = new Vector3(map.center.x, map.center.y, p.z);
    }

    /// <summary>The farthest zoom shows the whole map; it depends on the window's aspect.</summary>
    void UpdateZoomLimit()
    {
        fittedAspect = cam.aspect;
        float aspect = Mathf.Max(fittedAspect, 0.01f);
        float m = 1f + 2f * fitMargin;
        maxOrthoSize = Mathf.Max(map.height * 0.5f * m, map.width * 0.5f * m / aspect, minOrthoSize);
    }

    void Update()
    {
        if (cam == null) return;
        if (!Mathf.Approximately(cam.aspect, fittedAspect))
        {
            UpdateZoomLimit();
            cam.orthographicSize = Mathf.Min(cam.orthographicSize, maxOrthoSize);
        }
        bool overUI = EventSystem.current != null && EventSystem.current.IsPointerOverGameObject();

        // Zoom toward the cursor: the world point under it stays under it.
        float scroll = Input.mouseScrollDelta.y;
        if (scroll != 0f && !overUI)
        {
            Vector3 before = cam.ScreenToWorldPoint(Input.mousePosition);
            float size = cam.orthographicSize * Mathf.Pow(1f - zoomStep, scroll);
            cam.orthographicSize = Mathf.Clamp(size, minOrthoSize, maxOrthoSize);
            Vector3 after = cam.ScreenToWorldPoint(Input.mousePosition);
            transform.position += new Vector3(before.x - after.x, before.y - after.y, 0f);
        }

        // Drag to pan, once the pointer has moved past the threshold.
        if (Input.GetMouseButtonDown(0) && !overUI)
        {
            pressed = true;
            dragging = LastPressDragged = false;
            pressScreen = lastScreen = Input.mousePosition;
        }
        if (pressed && Input.GetMouseButton(0))
        {
            Vector3 now = Input.mousePosition;
            if (!dragging && (now - pressScreen).magnitude >= dragThresholdPixels) dragging = LastPressDragged = true;
            if (dragging)
            {
                Vector3 delta = cam.ScreenToWorldPoint(lastScreen) - cam.ScreenToWorldPoint(now);
                transform.position += new Vector3(delta.x, delta.y, 0f);
            }
            lastScreen = now;
        }
        if (Input.GetMouseButtonUp(0)) pressed = dragging = false;

        // Arrow keys.
        float kx = (Input.GetKey(KeyCode.RightArrow) ? 1f : 0f) - (Input.GetKey(KeyCode.LeftArrow) ? 1f : 0f);
        float ky = (Input.GetKey(KeyCode.UpArrow) ? 1f : 0f) - (Input.GetKey(KeyCode.DownArrow) ? 1f : 0f);
        if (kx != 0f || ky != 0f)
        {
            float step = keyPanSpeed * 2f * cam.orthographicSize * Time.unscaledDeltaTime;
            transform.position += new Vector3(kx * step, ky * step, 0f);
        }

        Clamp();
    }

    // ── Views (Phase 7: a task's "show on map" zooms to the place, then back) ──────

    /// <summary>A camera centre and orthographic size.</summary>
    public struct View
    {
        public Vector2 Centre;
        public float Size;
    }

    public View Current => new View { Centre = transform.position, Size = cam.orthographicSize };

    /// <summary>The view that frames an area (world units) with a margin, within the zoom limits.</summary>
    public View ViewFor(Rect area, float margin = 1.5f)
    {
        float aspect = Mathf.Max(cam.aspect, 0.01f);
        float size = Mathf.Max(area.height * 0.5f + margin, (area.width * 0.5f + margin) / aspect);
        return new View { Centre = area.center, Size = Mathf.Clamp(size, minOrthoSize, maxOrthoSize) };
    }

    /// <summary>Moves and zooms smoothly to a view, kept on the map (unscaled time).</summary>
    public IEnumerator AnimateTo(View target, float duration)
    {
        View from = Current;
        float elapsed = 0f;
        while (elapsed < duration)
        {
            elapsed += Time.unscaledDeltaTime;
            float t = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(elapsed / Mathf.Max(duration, 1e-4f)));
            Apply(new View { Centre = Vector2.Lerp(from.Centre, target.Centre, t), Size = Mathf.Lerp(from.Size, target.Size, t) });
            yield return null;
        }
        Apply(target);
    }

    void Apply(View v)
    {
        cam.orthographicSize = Mathf.Clamp(v.Size, minOrthoSize, maxOrthoSize);
        var p = transform.position;
        transform.position = new Vector3(v.Centre.x, v.Centre.y, p.z);
        Clamp();
    }

    /// <summary>Keeps the view on the map: centred on an axis where the view is wider than the
    /// map, else no further than the map's edge.</summary>
    void Clamp()
    {
        float halfH = cam.orthographicSize, halfW = halfH * cam.aspect;
        var p = transform.position;
        float x = map.width <= 2f * halfW ? map.center.x : Mathf.Clamp(p.x, map.xMin + halfW, map.xMax - halfW);
        float y = map.height <= 2f * halfH ? map.center.y : Mathf.Clamp(p.y, map.yMin + halfH, map.yMax - halfH);
        transform.position = new Vector3(x, y, p.z);
    }
}
