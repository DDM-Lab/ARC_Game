using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using System;

public class AbandonedSite : MonoBehaviour
{
    [Header("Site Information")]
    [SerializeField] private int siteId;
    [SerializeField] private bool isAvailable = true;
    
    [Header("Visual Components")]
    public SpriteRenderer siteRenderer;
    
    [Header("Site Colors")]
    public Color normalColor = Color.gray;
    public Color hoverColor = Color.white;
    public Color unavailableColor = Color.red;

    [Header("Selection State")]
    private bool isSelected = false;
    
    public event Action<AbandonedSite> OnSiteSelected;
    
    private bool isMouseOver = false;
    
    void Start()
    {
        if (siteRenderer == null)
            siteRenderer = GetComponent<SpriteRenderer>();
        
        UpdateVisualState();
    }
    
    void OnMouseEnter()
    {
        if (ShouldBlockInteraction()) return;

        if (isAvailable)
        {
            isMouseOver = true;
            UpdateVisualState();
        }
    }
    
    void OnMouseExit()
    {
        isMouseOver = false;
        UpdateVisualState();
    }
    
    void OnMouseDown()
    {
        if (ShouldBlockInteraction()) return;
        
        if (isAvailable)
        {
            AudioManager.Instance.PlayClickSFX();
            OnSiteSelected?.Invoke(this);
            GameLogPanel.Instance?.LogUIInteraction($"Player clicked on Abandoned Site {this.siteId}");
        }
    }

    bool ShouldBlockInteraction()
    {
        if (isInSimulation()) return true;
        
        if (EventSystem.current != null && EventSystem.current.IsPointerOverGameObject())
            return true;
        
        return false;
    }

    bool isInSimulation()
    {
        return GlobalClock.Instance != null && GlobalClock.Instance.IsSimulationRunning();
    }
    
    public void Initialize(int id)
    {
        siteId = id;
        isAvailable = true;
        UpdateVisualState();
    }

    // The site's number drawn inside the house icon; shown only while the site is open.
    GameObject numberLabel;
    // The icon's border exactly as it renders on screen (sampled from the WebGL canvas: #00802D).
    static readonly Color NumberColor = new Color32(0x00, 0x80, 0x2D, 0xFF);

    /// <summary>Writes the site's number, centred on the site's icon (MapConfigApplier).</summary>
    public void ShowNumber(TMP_FontAsset font)
    {
        if (numberLabel != null) Destroy(numberLabel);
        numberLabel = new GameObject("SiteNumber");
        numberLabel.transform.SetParent(transform, false);
        numberLabel.transform.localPosition = Vector3.zero;

        var tmp = numberLabel.AddComponent<TextMeshPro>();
        if (font != null) tmp.font = font;
        tmp.text = siteId.ToString();
        tmp.color = NumberColor;
        tmp.fontStyle = FontStyles.Bold;
        tmp.alignment = TextAlignmentOptions.Center;
        tmp.enableWordWrapping = false;
        // TextMeshPro (world) sets about 0.1 units of line per point; 2.7 pt puts the digits at
        // about 85% of the house body's height (0.22 units of the 0.715-unit icon).
        tmp.rectTransform.sizeDelta = new Vector2(0.4f, 0.3f);
        tmp.enableAutoSizing = false;
        tmp.fontSize = 2.7f;
        tmp.raycastTarget = false;

        var r = tmp.GetComponent<MeshRenderer>();
        if (siteRenderer == null) siteRenderer = GetComponent<SpriteRenderer>();
        if (siteRenderer != null)
        {
            r.sortingLayerID = siteRenderer.sortingLayerID;
            r.sortingOrder = siteRenderer.sortingOrder + 1;
        }
        numberLabel.SetActive(isAvailable);
    }

    public void SetAvailability(bool available)
    {
        isAvailable = available;
        if (numberLabel != null) numberLabel.SetActive(available);
        UpdateVisualState();
    }
    
    void UpdateVisualState()
    {
        if (siteRenderer == null) return;
        
        if (!isAvailable)
        {
            siteRenderer.color = unavailableColor;
        }
        else if (isSelected || isMouseOver)
        {
            siteRenderer.color = hoverColor;
        }
        else
        {
            siteRenderer.color = normalColor;
        }
    }
    
    public void SetSelected(bool selected)
    {
        isSelected = selected;
        UpdateVisualState();
    }
    
    public void ConvertToBuilding()
    {
        isAvailable = false;
        if (numberLabel != null) numberLabel.SetActive(false);

        if (siteRenderer != null)
            siteRenderer.enabled = false;

        Collider2D siteCollider = GetComponent<Collider2D>();
        if (siteCollider != null)
            siteCollider.enabled = false;

        Debug.Log($"Site {siteId} converted to building");
    }
    
    public int GetId() => siteId;
    public bool IsAvailable() => isAvailable;
    
    void OnDrawGizmosSelected()
    {
        Gizmos.color = Color.blue;
        Gizmos.DrawWireCube(transform.position, Vector3.one * 0.5f);
    }
}