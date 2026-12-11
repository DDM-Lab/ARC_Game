using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.UI;
using TMPro;

public class BuildingUIOverlay : MonoBehaviour
{
    [Header("UI Settings")]
    public float uiElementSize = 100f; // Size of UI overlay elements
    public Vector2 uiOffset = Vector2.zero; // Offset from building position
    public float toastDurationTime = 5f; // Duration to show toast messages
    
    [Header("UI Prefab")]
    public GameObject uiOverlayPrefab; // Single prefab with InfoText and worker button children
    
    [Header("UI References")]
    public Transform uiContainer; // Container in Canvas that holds all UI overlays

    public GlobalWorkerManagementUI workerAssignmentUI;
    public Camera mainCamera; // Main camera for world to screen conversion
    
    [Header("Debug")]
    public bool showDebugVisuals = false; // Show colored squares for debugging
    public Color debugColor = new Color(1, 0, 0, 0.3f); // Red semi-transparent
    
    // Dictionary to track building-to-UI mapping
    private Dictionary<Building, GameObject> buildingUIMap = new Dictionary<Building, GameObject>();

    // Whether deconstruct buttons should currently be interactable — false while simulation is
    // running (see SetDeconstructButtonsInteractable, called from GlobalClock). Applied both to
    // existing buttons and to any newly-shown one (see "Show the deconstruct button" below).
    private bool deconstructButtonsInteractable = true;
    
    // Singleton
    public static BuildingUIOverlay Instance { get; private set; }
    
    void Awake()
    {
        if (Instance == null)
        {
            Instance = this;
        }
        else
        {
            Destroy(gameObject);
            return;
        }
    }
    
    void Start()
    {
        if (mainCamera == null)
            mainCamera = Camera.main;

        if (workerAssignmentUI == null)
        {
            workerAssignmentUI = FindObjectOfType<GlobalWorkerManagementUI>();
        }
            
        if (uiContainer == null)
        {
            Debug.LogError("BuildingUIOverlay: UI Container not assigned!");
        }
        
        // Subscribe to building system events if available
        BuildingSystem buildingSystem = FindObjectOfType<BuildingSystem>();
        if (buildingSystem != null)
        {
            // We'll hook into building creation through public methods
        }
    }
    
    // Called when a new building is created
    public void OnBuildingCreated(Building building)
    {
        if (building == null || uiContainer == null) return;
        
        // Create UI overlay for this building
        GameObject uiOverlay = CreateUIOverlay(building);
        
        if (uiOverlay != null)
        {
            buildingUIMap[building] = uiOverlay;
            
            // Position the UI overlay
            UpdateUIPosition(building, uiOverlay);
            
            // Set initial state for construction
            SetConstructionState(uiOverlay, building);
            
            // Subscribe to building status changes
            StartCoroutine(MonitorBuildingStatus(building));
        }
    }
    
    private GameObject CreateUIOverlay(Building building)
    {
        GameObject uiOverlay = null;
        
        if (uiOverlayPrefab != null)
        {
            // Use the prefab
            uiOverlay = Instantiate(uiOverlayPrefab, uiContainer);
            
            if (showDebugVisuals)
            {
                // Turn the color of the prefab's Image component to debug color
                Image img = uiOverlay.GetComponent<Image>();
                if (img != null)
                {
                    img.color = debugColor;
                }
            }
            
            // Find the TextBG > InfoText structure
            Transform textBG = uiOverlay.transform.Find("TextBG");
            if (textBG != null)
            {
                Transform infoText = textBG.Find("InfoText");
                if (infoText != null)
                {
                    infoText.gameObject.SetActive(true);
                }
                textBG.gameObject.SetActive(true);
            }
            
            // Find and hide the worker button initially
            Transform workerButton = uiOverlay.transform.Find("WorkerButton");
            if (workerButton == null)
            {
                // Try other common names
                workerButton = uiOverlay.transform.Find("Worker Button");
                if (workerButton == null)
                    workerButton = uiOverlay.transform.Find("AssignButton");
            }
            
            if (workerButton != null)
            {
                workerButton.gameObject.SetActive(false);
                
                // Set up button click handler
                Button btnComponent = workerButton.GetComponent<Button>();
                if (btnComponent != null)
                {
                    btnComponent.onClick.RemoveAllListeners(); // Clear any existing listeners
                    btnComponent.onClick.AddListener(() => OnAssignWorkerClicked(building));
                }
            }
            
            // Find and hide the deconstruct button initially
            Transform deconstructButton = uiOverlay.transform.Find("DeconstructButton");
            if (deconstructButton != null)
            {
                deconstructButton.gameObject.SetActive(false);
                
                // Set up button click handler
                Button deconstructBtnComponent = deconstructButton.GetComponent<Button>();
                if (deconstructBtnComponent != null)
                {
                    deconstructBtnComponent.onClick.RemoveAllListeners();
                    deconstructBtnComponent.onClick.AddListener(() => OnDeconstructClicked(building));
                }
            }
            
            // Find and hide ToastText initially
            Transform toastText = uiOverlay.transform.Find("ToastText");
            if (toastText != null)
            {
                toastText.gameObject.SetActive(false);
            }

            // Find the label text and set it to the facility's name
            Transform labelText = uiOverlay.transform.Find("BuildingLabelText");
            if (labelText != null)
            {
                TextMeshProUGUI labelTextComponent = labelText.GetComponent<TextMeshProUGUI>();
                if (labelTextComponent != null)
                {
                    labelTextComponent.text = building.GetDisplayName();
                }
            }
        }
        else
        {
            Debug.LogError("BuildingUIOverlay: uiOverlayPrefab is not assigned!");
            return null;
        }
        
        // Ensure proper RectTransform setup
        RectTransform rt = uiOverlay.GetComponent<RectTransform>();
        if (rt != null)
        {
            rt.anchorMin = new Vector2(0.5f, 0.5f);
            rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.localScale = Vector3.one;
        }
        
        // Set the name for easy identification
        uiOverlay.name = $"UI_{building.GetBuildingType()}_{building.GetOriginalSiteId()}";
        
        // Add click handler to the main overlay if it has a button component
        Button overlayButton = uiOverlay.GetComponent<Button>();
        if (overlayButton != null)
        {
            overlayButton.onClick.AddListener(() => OnBuildingUIClicked(building));
        }
        
        return uiOverlay;
    }
    
    private void SetConstructionState(GameObject uiOverlay, Building building)
    {
        UpdateConstructionText(uiOverlay, building.GetRoundsRemaining());
    }

    private void UpdateConstructionText(GameObject uiOverlay, int roundsLeft)
    {
        Transform textBG = uiOverlay.transform.Find("TextBG");
        if (textBG == null) return;
        Transform infoText = textBG.Find("InfoText");
        if (infoText == null) return;
        TextMeshProUGUI textComponent = infoText.GetComponent<TextMeshProUGUI>();
        if (textComponent == null) return;

        string roundText = roundsLeft == 1 ? "1 round left"
                         : roundsLeft > 1  ? $"{roundsLeft} rounds left"
                         : "Almost done...";
        textComponent.text = $"In Progress\n{roundText}";
    }
    
    private void UpdateUIPosition(Building building, GameObject uiOverlay)
    {
        if (building == null || uiOverlay == null || mainCamera == null) return;
        
        // Get the building's world position
        Vector3 worldPos = building.transform.position;
        
        // Convert world position to viewport position (0-1 range)
        Vector3 viewportPos = mainCamera.WorldToViewportPoint(worldPos);
        
        // A scenario map zooms: there the overlay scales with the map and hides when zoomed out,
        // with the building labels. Today's map keeps the fixed size.
        MapCameraController mapCamera = MapCameraController.Active;
        float scale = mapCamera != null ? mapCamera.OverlayScale : 1f;

        // Check if building is visible on screen
        if (viewportPos.z > 0 && viewportPos.x >= 0 && viewportPos.x <= 1 && viewportPos.y >= 0 && viewportPos.y <= 1
            && (mapCamera == null || mapCamera.LabelsShown))
        {
            // Make sure overlay is visible
            if (!uiOverlay.activeSelf)
                uiOverlay.SetActive(true);
            
            // Get canvas RectTransform
            Canvas canvas = uiContainer.GetComponentInParent<Canvas>();
            RectTransform canvasRect = canvas.GetComponent<RectTransform>();
            
            // Convert viewport position to canvas position
            Vector2 canvasSize = canvasRect.sizeDelta;
            Vector2 screenPos = new Vector2(
                viewportPos.x * canvasSize.x - canvasSize.x * 0.5f,
                viewportPos.y * canvasSize.y - canvasSize.y * 0.5f
            );
            
            // If canvas is Screen Space - Overlay
            if (canvas.renderMode == RenderMode.ScreenSpaceOverlay)
            {
                screenPos = mainCamera.WorldToScreenPoint(worldPos);
            }
            
            // Apply offset
            screenPos += uiOffset * scale;
            
            // Set position
            RectTransform rectTransform = uiOverlay.GetComponent<RectTransform>();
            if (rectTransform != null)
            {
                rectTransform.anchoredPosition = screenPos;
                if (mapCamera != null) rectTransform.localScale = new Vector3(scale, scale, 1f);
            }
        }
        else
        {
            // Building is off-screen, hide UI
            if (uiOverlay.activeSelf)
                uiOverlay.SetActive(false);
        }
    }
    
    private IEnumerator MonitorBuildingStatus(Building building)
    {
        if (building == null) yield break;
        
        BuildingStatus previousStatus = building.GetCurrentStatus();
        
        while (building != null && buildingUIMap.ContainsKey(building))
        {
            BuildingStatus currentStatus = building.GetCurrentStatus();
            
            // Check if status changed from UnderConstruction to NeedWorker
            if (previousStatus == BuildingStatus.UnderConstruction && 
                currentStatus == BuildingStatus.NeedWorker)
            {
                OnConstructionCompleted(building);
            }
            // Check if workers were assigned
            else if (previousStatus == BuildingStatus.NeedWorker && 
                     currentStatus == BuildingStatus.InUse)
            {
                OnWorkersAssigned(building);
            }
            // Check if building entered deconstructing state
            else if (currentStatus == BuildingStatus.Deconstructing)
            {
                OnDeconstructionStarted(building);
            }
            
            // Refresh rounds-remaining text while under construction
            if (currentStatus == BuildingStatus.UnderConstruction && buildingUIMap.ContainsKey(building))
                UpdateConstructionText(buildingUIMap[building], building.GetRoundsRemaining());

            // Freeze the Manage button once a round has passed since worker assignment —
            // composition is locked for the rest of the game at that point, so there is no
            // swap-only edit left to offer (WorkerAssignmentTracker.IsLockedForRelease).
            if (buildingUIMap.ContainsKey(building))
                UpdateWorkerButtonLockState(building, buildingUIMap[building]);

            previousStatus = currentStatus;

            // Update UI position in case building moved
            if (buildingUIMap.ContainsKey(building))
            {
                UpdateUIPosition(building, buildingUIMap[building]);
            }
            
            // Wait a bit before checking again
            yield return new WaitForSecondsRealtime(0.5f);
        }
    }
    
    private void OnConstructionCompleted(Building building)
    {
        if (!buildingUIMap.ContainsKey(building)) return;
        
        GameObject uiOverlay = buildingUIMap[building];
        
        // Update InfoText to "Need Worker"
        Transform textBG = uiOverlay.transform.Find("TextBG");
        if (textBG != null)
        {
            Transform infoText = textBG.Find("InfoText");
            if (infoText != null)
            {
                TextMeshProUGUI textComponent = infoText.GetComponent<TextMeshProUGUI>();
                if (textComponent != null)
                {
                    textComponent.text = "Need Worker";
                }
            }
        }
        
        // Show the worker button
        Transform workerButton = uiOverlay.transform.Find("WorkerButton");
        if (workerButton == null)
        {
            workerButton = uiOverlay.transform.Find("Worker Button");
            if (workerButton == null)
                workerButton = uiOverlay.transform.Find("AssignButton");
        }
        
        if (workerButton != null)
        {
            workerButton.gameObject.SetActive(true);
        }
        
        // Show ToastText with fade animation
        Transform toastText = uiOverlay.transform.Find("ToastText");
        if (toastText != null)
        {
            TextMeshProUGUI toastTextComponent = toastText.GetComponent<TextMeshProUGUI>();
            if (toastTextComponent != null)
            {
                toastTextComponent.text = "Construction Complete!";
            }
            StartCoroutine(ShowToastText(toastText.gameObject));
        }

        Debug.Log($"Building {building.name} construction completed - UI updated");
        GameLogPanel.Instance?.LogUIInteraction(
            $"Building overlay UI changed | facility={building.GetDisplayName()} | display=\"Need Worker\" | WorkerButton shown");
    }
    
    private IEnumerator ShowToastText(GameObject toastTextObj)
    {
        if (toastTextObj == null) yield break;
        
        toastTextObj.SetActive(true);
        CanvasGroup canvasGroup = toastTextObj.GetComponent<CanvasGroup>();
        
        // If no CanvasGroup, add one for fade effect
        if (canvasGroup == null)
        {
            canvasGroup = toastTextObj.AddComponent<CanvasGroup>();
        }
        
        // Fade in
        float fadeTime = 0.5f;
        float elapsedTime = 0f;
        while (elapsedTime < fadeTime)
        {
            elapsedTime += Time.unscaledDeltaTime;
            canvasGroup.alpha = Mathf.Lerp(0f, 1f, elapsedTime / fadeTime);
            yield return null;
        }
        canvasGroup.alpha = 1f;
        
        // Wait for a few seconds
        yield return new WaitForSecondsRealtime(toastDurationTime);
        
        // Fade out
        elapsedTime = 0f;
        while (elapsedTime < fadeTime)
        {
            elapsedTime += Time.unscaledDeltaTime;
            canvasGroup.alpha = Mathf.Lerp(1f, 0f, elapsedTime / fadeTime);
            yield return null;
        }
        
        toastTextObj.SetActive(false);
    }
    
    private void OnWorkersAssigned(Building building)
    {
        if (!buildingUIMap.ContainsKey(building)) return;
        
        GameObject uiOverlay = buildingUIMap[building];
        
        // Hide the TextBG (which contains InfoText)
        Transform textBG = uiOverlay.transform.Find("TextBG");
        if (textBG != null)
        {
            textBG.gameObject.SetActive(false);
        }

        // Change the text of worker button to "Manage"
        Transform workerButton = uiOverlay.transform.Find("WorkerButton");
        if (workerButton == null)
        {
            workerButton = uiOverlay.transform.Find("Worker Button");
            if (workerButton == null)
                workerButton = uiOverlay.transform.Find("AssignButton");
        }
        if (workerButton != null)
        {
            TextMeshProUGUI btnText = workerButton.GetComponentInChildren<TextMeshProUGUI>();
            if (btnText != null)
            {
                btnText.text = "Manage";
            }
        }

        // Show the deconstruct button
        Transform deconstructButton = uiOverlay.transform.Find("DeconstructButton");
        if (deconstructButton != null)
        {
            deconstructButton.gameObject.SetActive(true);
            Button deconstructBtnComponent = deconstructButton.GetComponent<Button>();
            if (deconstructBtnComponent != null)
                deconstructBtnComponent.interactable = deconstructButtonsInteractable;
        }

        Debug.Log($"Building {building.name} workers assigned - UI updated");
        GameLogPanel.Instance?.LogUIInteraction(
            $"Building overlay UI changed | facility={building.GetDisplayName()} | WorkerButton text=\"Manage\" | DeconstructButton shown");
    }
    
    private void UpdateWorkerButtonLockState(Building building, GameObject uiOverlay)
    {
        Transform workerButton = uiOverlay.transform.Find("WorkerButton");
        if (workerButton == null)
        {
            workerButton = uiOverlay.transform.Find("Worker Button");
            if (workerButton == null)
                workerButton = uiOverlay.transform.Find("AssignButton");
        }
        if (workerButton == null || !workerButton.gameObject.activeSelf) return;

        bool isLocked = WorkerAssignmentTracker.Instance != null
            && WorkerAssignmentTracker.Instance.IsLockedForRelease(building.GetOriginalSiteId());

        // Text is left unchanged when locked — only interactable reflects the lock; a "Locked"
        // label read as confusing in practice.
        Button btnComponent = workerButton.GetComponent<Button>();
        if (btnComponent != null)
            btnComponent.interactable = !isLocked;
    }

    private void OnDeconstructionStarted(Building building)
    {
        if (!buildingUIMap.ContainsKey(building)) return;
        
        GameObject uiOverlay = buildingUIMap[building];
        
        // Show TextBG with "Deconstructing" message
        Transform textBG = uiOverlay.transform.Find("TextBG");
        if (textBG != null)
        {
            textBG.gameObject.SetActive(true);
            Transform infoText = textBG.Find("InfoText");
            if (infoText != null)
            {
                TextMeshProUGUI textComponent = infoText.GetComponent<TextMeshProUGUI>();
                if (textComponent != null)
                {
                    textComponent.text = "Closing...";
                }
            }
        }
        
        // Hide worker button
        Transform workerButton = uiOverlay.transform.Find("WorkerButton");
        if (workerButton == null)
        {
            workerButton = uiOverlay.transform.Find("Worker Button");
            if (workerButton == null)
                workerButton = uiOverlay.transform.Find("AssignButton");
        }
        if (workerButton != null)
        {
            workerButton.gameObject.SetActive(false);
        }
        
        // Hide deconstruct button
        Transform deconstructButton = uiOverlay.transform.Find("DeconstructButton");
        if (deconstructButton != null)
        {
            deconstructButton.gameObject.SetActive(false);
        }

        Debug.Log($"Building {building.name} deconstruction started - UI updated");
        GameLogPanel.Instance?.LogUIInteraction(
            $"Building overlay UI changed | facility={building.GetDisplayName()} | display=\"Closing...\" | WorkerButton/DeconstructButton hidden");
    }
    
    private void OnAssignWorkerClicked(Building building)
    {
        GameLogPanel.Instance?.LogUIInteraction(
            $"WorkerButton clicked | facility={building.GetDisplayName()} at site {building.GetOriginalSiteId()} | status={building.GetCurrentStatus()}");

        // Open worker assignment UI
        WorkerSystem workerSystem = FindObjectOfType<WorkerSystem>();
        if (workerSystem != null)
        {
            Debug.Log($"Opening worker assignment for building {building.name}");

            if (workerAssignmentUI != null)
            {
                workerAssignmentUI.OnManageButtonClicked(building);
            }
        }
    }

    private void OnDeconstructClicked(Building building)
    {
        Debug.Log($"Deconstruct button clicked for building {building.name}");
        GameLogPanel.Instance?.LogUIInteraction(
            $"DeconstructButton clicked | facility={building.GetDisplayName()} at site {building.GetOriginalSiteId()} | status={building.GetCurrentStatus()}");

        if (building != null && building.IsOperational())
        {
            BuildingType type = building.GetBuildingType();
            BuildingResourceStorage storage = building.GetComponent<BuildingResourceStorage>();

            // Shelter/CaseworkSite: block if anyone is currently there or scheduled to arrive
            // (vehicle deliveries reserved via DeliverySystem, or self-walk relocations already
            // in flight via ClientRelocationHandler — see PendingRelocation).
            if (type == BuildingType.Shelter || type == BuildingType.CaseworkSite)
            {
                int currentPopulation = storage != null ? storage.GetResourceAmount(ResourceType.Population) : 0;
                int incomingReserved = DeliverySystem.Instance != null
                    ? DeliverySystem.Instance.GetReservedIncomingQuantity(building, ResourceType.Population) : 0;
                bool incomingWalking = ClientRelocationHandler.Instance != null
                    && ClientRelocationHandler.Instance.GetPendingRelocations().Any(r => r.destination == building);

                if (currentPopulation > 0 || incomingReserved > 0 || incomingWalking)
                {
                    ToastManager.ShowToast("You cannot close a facility if it has scheduled arrivals, scheduled deliveries, or people currently present.", ToastType.Warning, true);
                    GameLogPanel.Instance?.LogUIInteraction(
                        $"Deconstruction blocked | facility={building.GetDisplayName()} | reason=people present or arriving");
                    return;
                }
            }
            // Kitchen: block if meals are currently scheduled for delivery; otherwise, if leftover
            // food remains, confirm that it will be counted as waste before closing.
            else if (type == BuildingType.Kitchen)
            {
                int outgoingReserved = DeliverySystem.Instance != null
                    ? DeliverySystem.Instance.GetReservedOutgoingQuantity(building, ResourceType.FoodPacks) : 0;

                if (outgoingReserved > 0)
                {
                    ToastManager.ShowToast("You cannot close this kitchen because meals are scheduled for delivery.", ToastType.Warning, true);
                    GameLogPanel.Instance?.LogUIInteraction(
                        $"Deconstruction blocked | facility={building.GetDisplayName()} | reason=meals scheduled for delivery");
                    return;
                }

                int leftoverFood = storage != null ? storage.GetResourceAmount(ResourceType.FoodPacks) : 0;
                if (leftoverFood > 0)
                {
                    if (ConfirmationPopup.Instance != null)
                    {
                        ConfirmationPopup.Instance.ShowPopup(
                            message: $"This kitchen still has {leftoverFood} meals remaining. Closing it now will count them as food waste.\n",
                            onConfirm: () => {
                                DailyReportData.Instance?.RecordFoodWasted(leftoverFood);
                                DailyReportData.Instance?.RecordFoodWasteCumulative(leftoverFood);
                                if (BuildingSystem.Instance != null) BuildingSystem.Instance.RequestDeconstruction(building);
                                else building.StartDeconstruction();
                                Debug.Log($"User confirmed deconstruction of {building.name} — {leftoverFood} meals counted as waste");
                                GameLogPanel.Instance?.LogUIInteraction(
                                    $"Deconstruction confirmed | facility={building.GetDisplayName()} at site {building.GetOriginalSiteId()} | foodWasted={leftoverFood}");
                                GameLogPanel.Instance?.LogResourceChange(
                                    $"{leftoverFood} meals wasted — {building.GetDisplayName()} closed with food remaining");
                            },
                            onCancel: () => {
                                Debug.Log($"User cancelled deconstruction of {building.name}");
                                GameLogPanel.Instance?.LogUIInteraction(
                                    $"Deconstruction cancelled | facility={building.GetDisplayName()} at site {building.GetOriginalSiteId()}");
                            },
                            title: "Close Kitchen?"
                        );
                    }
                    else
                    {
                        Debug.LogError("ConfirmationPopup not found in scene!");
                        // Fallback: same pattern as the generic path below — close immediately if
                        // the popup system isn't available, still recording the waste correctly.
                        DailyReportData.Instance?.RecordFoodWasted(leftoverFood);
                        DailyReportData.Instance?.RecordFoodWasteCumulative(leftoverFood);
                        if (BuildingSystem.Instance != null) BuildingSystem.Instance.RequestDeconstruction(building);
                        else building.StartDeconstruction();
                        GameLogPanel.Instance?.LogUIInteraction(
                            $"Deconstruction auto-confirmed (no ConfirmationPopup in scene) | facility={building.GetDisplayName()} at site {building.GetOriginalSiteId()} | foodWasted={leftoverFood}");
                        GameLogPanel.Instance?.LogResourceChange(
                            $"{leftoverFood} meals wasted — {building.GetDisplayName()} closed with food remaining");
                    }
                    return;
                }
            }

            // Show confirmation popup instead of immediately deconstructing
            if (ConfirmationPopup.Instance != null)
            {
                string message = $"Are you sure you want to close this {building.GetBuildingType()} at site {building.GetOriginalSiteId()}?\n";

                ConfirmationPopup.Instance.ShowPopup(
                    message: message,
                    onConfirm: () => {
                        // This executes when user clicks Confirm
                        if (BuildingSystem.Instance != null) BuildingSystem.Instance.RequestDeconstruction(building);
                        else building.StartDeconstruction();
                        //building.StartDeconstruction();
                        Debug.Log($"User confirmed deconstruction of {building.name}");
                        GameLogPanel.Instance?.LogUIInteraction(
                            $"Deconstruction confirmed | facility={building.GetDisplayName()} at site {building.GetOriginalSiteId()}");
                    },
                    onCancel: () => {
                        // This executes when user clicks Cancel (optional)
                        Debug.Log($"User cancelled deconstruction of {building.name}");
                        GameLogPanel.Instance?.LogUIInteraction(
                            $"Deconstruction cancelled | facility={building.GetDisplayName()} at site {building.GetOriginalSiteId()}");
                    },
                    title: "Close Facility"
                );
            }
            else
            {
                Debug.LogError("ConfirmationPopup not found in scene!");
                // Fallback: deconstruct immediately if popup system not available
                if (BuildingSystem.Instance != null) BuildingSystem.Instance.RequestDeconstruction(building);
                else building.StartDeconstruction();
                //building.StartDeconstruction();
                GameLogPanel.Instance?.LogUIInteraction(
                    $"Deconstruction auto-confirmed (no ConfirmationPopup in scene) | facility={building.GetDisplayName()} at site {building.GetOriginalSiteId()}");
            }
        }
    }
    
    private void OnBuildingUIClicked(Building building)
    {
        // Handle general building UI click
        Debug.Log($"Building UI clicked: {building.name}");
        
        // You can open building info panel or other interactions here
        FacilityInfoManager facilityManager = FindObjectOfType<FacilityInfoManager>();
        if (facilityManager != null)
        {
            facilityManager.OnFacilityClick(building);
        }
    }
    
    // Called when a building is destroyed
    public void OnBuildingDestroyed(Building building)
    {
        if (building == null) return;
        
        // Clean up UI element
        if (buildingUIMap.ContainsKey(building))
        {
            Destroy(buildingUIMap[building]);
            buildingUIMap.Remove(building);
        }
    }
    
    void Update()
    {
        // Update all UI positions each frame to handle camera movement
        foreach (var kvp in buildingUIMap)
        {
            if (kvp.Key != null && kvp.Value != null)
            {
                UpdateUIPosition(kvp.Key, kvp.Value);
            }
        }
    }
    
    // Helper method to get UI overlay for a specific building
    public GameObject GetUIOverlayForBuilding(Building building)
    {
        if (buildingUIMap.ContainsKey(building))
        {
            return buildingUIMap[building];
        }
        return null;
    }

    /// <summary>
    /// Called by GlobalClock to disable every building's deconstruct button while simulation is
    /// running, and re-enable them once the round ends and the player can act again. Applies to
    /// every overlay currently tracked, and is remembered so any deconstruct button shown later
    /// (see "Show the deconstruct button" above) starts in the correct state too.
    /// </summary>
    public void SetDeconstructButtonsInteractable(bool interactable)
    {
        deconstructButtonsInteractable = interactable;

        foreach (GameObject uiOverlay in buildingUIMap.Values)
        {
            if (uiOverlay == null) continue;

            Transform deconstructButton = uiOverlay.transform.Find("DeconstructButton");
            Button deconstructBtnComponent = deconstructButton?.GetComponent<Button>();
            if (deconstructBtnComponent != null)
                deconstructBtnComponent.interactable = interactable;
        }
    }
}