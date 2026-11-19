using TMPro;
using UnityEngine;
using UnityEngine.UI;

public class PlacedBuildingLabel : MonoBehaviour
{
    public Transform target;
    public Vector2   uiOffset = new Vector2(0f, 40f);

    RectTransform _rt;
    Canvas        _canvas;
    Camera        _cam;
    Graphic[]     _graphics;
    bool          _onScreen = true;

    void Awake()
    {
        _rt            = GetComponent<RectTransform>();
        _rt.anchorMin  = new Vector2(0.5f, 0.5f);
        _rt.anchorMax  = new Vector2(0.5f, 0.5f);
        _rt.pivot      = new Vector2(0.5f, 0.5f);
        _rt.localScale = Vector3.one;

        // Only the graphics that start enabled are toggled when the target leaves/enters the view.
        _graphics = System.Array.FindAll(GetComponentsInChildren<Graphic>(true), g => g.enabled);
    }

    void Start()
    {
        _cam    = Camera.main;
        _canvas = GetComponentInParent<Canvas>();
    }

    void LateUpdate()
    {
        if (target == null || _cam == null || _canvas == null) return;

        Vector3 worldPos    = target.position;
        Vector3 viewportPos = _cam.WorldToViewportPoint(worldPos);

        bool visible = viewportPos.z > 0 &&
                       viewportPos.x >= 0 && viewportPos.x <= 1 &&
                       viewportPos.y >= 0 && viewportPos.y <= 1;

        SetOnScreen(visible);
        if (!visible) return;

        RectTransform canvasRect = _canvas.GetComponent<RectTransform>();
        Vector2 canvasSize = canvasRect.sizeDelta;
        Vector2 screenPos = new Vector2(
            viewportPos.x * canvasSize.x - canvasSize.x * 0.5f,
            viewportPos.y * canvasSize.y - canvasSize.y * 0.5f);

        if (_canvas.renderMode == RenderMode.ScreenSpaceOverlay)
            screenPos = _cam.WorldToScreenPoint(worldPos);

        _rt.anchoredPosition = screenPos + uiOffset;
    }

    // Off-screen labels are hidden by disabling their graphics, not the GameObject: an inactive
    // GameObject gets no LateUpdate, so a label panned out of view would never come back.
    void SetOnScreen(bool onScreen)
    {
        if (_onScreen == onScreen) return;
        _onScreen = onScreen;
        foreach (Graphic g in _graphics)
            if (g != null) g.enabled = onScreen;
    }

    public void SetText(string text)
    {
        var tmp = GetComponentInChildren<TextMeshProUGUI>(true);
        if (tmp != null) tmp.text = text;
    }
}
