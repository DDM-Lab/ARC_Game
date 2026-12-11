using UnityEngine;
using System.Collections.Generic;
using System.Collections;

public class BuildingSystem : MonoBehaviour
{
    [Header("Building Prefabs")]
    public GameObject kitchenPrefab;
    public GameObject shelterPrefab;
    public GameObject caseworkSitePrefab;
    
    [Header("Construction Settings")]
    public int constructionRounds = 4;
    public int deconstructionRounds = 2;

    [Header("UI References")]
    public BuildingSelectionUI buildingSelectionUI;
    
    [Header("Worker System")]
    public WorkerSystem workerSystem;

    [Header("Global Button")]
    public GlobalFacilityButton globalFacilityButton;

    [Header("Construction Costs")]
    public int shelterConstructionCost = 1000;
    public int kitchenConstructionCost = 1000;
    public int caseworkSiteConstructionCost = 1000;

    private List<AbandonedSite> registeredSites = new List<AbandonedSite>();
    private AbandonedSite selectedSite;

    private static readonly string[] greekNames =
    {
        "Alpha", "Bravo", "Charlie", "Delta", "Echo", "Foxtrot", "Golf", "Hotel",
        "India", "Juliet", "Kilo", "Lima", "Mike", "November", "Oscar", "Papa",
        "Quebec", "Romeo", "Sierra", "Tango", "Uniform", "Victor", "Whiskey", "X-ray",
        "Yankee", "Zulu"
    };
    private Dictionary<BuildingType, int> buildingNameCounters = new Dictionary<BuildingType, int>();
    public IReadOnlyList<AbandonedSite> RegisteredSites => registeredSites;
    /// <summary>The site chosen for a new building, or null.</summary>
    public AbandonedSite SelectedSite => selectedSite;
    private string GenerateBuildingName(BuildingType type)
    {
        if (!buildingNameCounters.ContainsKey(type))
            buildingNameCounters[type] = 0;
        int index = buildingNameCounters[type]++;
        string typeName = type == BuildingType.CaseworkSite ? "Casework" : type.ToString();
        return $"{typeName} {greekNames[index % greekNames.Length]}";
    }

    public static BuildingSystem Instance { get; private set; }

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
        // Find WorkerSystem if not assigned
        if (workerSystem == null)
        {
            Debug.LogWarning("WorkerSystem not assigned in BuildingSystem, attempting to find in scene...");
            workerSystem = FindObjectOfType<WorkerSystem>();
        }

        if (workerSystem == null)
        {
            Debug.LogError("WorkerSystem not found in BuildingSystem.");
            GameLogPanel.Instance.LogError("WorkerSystem not found in  BuildingSystem.");
        }
        
        // Subscribe to construction events if needed
    }
    
    public void RegisterAbandonedSites(List<AbandonedSite> sites)
    {
        registeredSites.AddRange(sites);
        foreach (var site in sites)
        {
            site.OnSiteSelected += HandleSiteSelection;
        }
        Debug.Log($"Registered {sites.Count} abandoned sites with BuildingSystem");
    }
    
    void HandleSiteSelection(AbandonedSite site)
    {
        if (site.IsAvailable())
        {
            // Deselect previous site
            if (selectedSite != null)
                selectedSite.SetSelected(false);
                
            selectedSite = site;
            selectedSite.SetSelected(true); // Highlight selected site

            // Show building selection UI
            if (buildingSelectionUI != null)
            {
                buildingSelectionUI.ShowSelectionUI(site.transform.position);
            }
            else
            {
                Debug.LogWarning("BuildingSelectionUI not assigned!");
                GameLogPanel.Instance.LogError("BuildingSelectionUI not assigned in BuildingSystem");
            }
        }
    }

    public void CancelBuildingSelection()
    {
        if (selectedSite != null)
            selectedSite.SetSelected(false); // Clear highlight
        selectedSite = null;
    }

    public void OnBuildingTypeSelected(BuildingType buildingType)
    {
        if (selectedSite != null)
        {
            string siteName = selectedSite.name;
            CreateBuildingImmediately(selectedSite, buildingType);
            // Human direct game action (bypasses ActionExecutor / the agent path).
            GameLogPanel.Instance?.LogUIInteraction("game_action", "construction",
                $"building={buildingType} | site={siteName}");
            // The Build ledger entry is written inside PerformConstruction, once the effects have
            // been applied. The first-construction path defers construction to a popup callback,
            // so logging here would record the decision before its effects existed.
            selectedSite.SetSelected(false); // Clear highlight
            selectedSite = null;
        }
    }

    // Use this to pass in parameter deconstruction roud number
    public void RequestDeconstruction(Building building)
    {
        if (building == null) return;
        // Logged after StartDeconstruction so a state delta attached to this entry includes the change.
        int siteId = building.GetOriginalSiteId();
        string buildingType = building.GetBuildingType().ToString();
        building.StartDeconstruction(deconstructionRounds);
        // This had a ledger entry but no CSV row at all until completion — found via the CSV
        // completeness audit (the mirror image of Build, which has both at the one point it fires).
        int seq = GameLogPanel.Instance?.LogAction("Deconstruct",
            new JsonObj().Add("facility_id", siteId),
            new JsonObj().Add("buildingType", buildingType).Add("rounds", deconstructionRounds)) ?? -1;
        GameLogPanel.Instance?.LogPlayerAction(
            $"Deconstruction started for {buildingType} at AbandonedSite_{siteId} ({deconstructionRounds} round(s))", seq);
    }

    /// <summary>Returns whether construction actually STARTED: a build at a site already
    /// consumed is a silent no-op in the game, and ActionExecutor/GameSnapshot need to tell
    /// the difference (v1_fixes). Upstream's signature is void; the bool is ours and both
    /// callers depend on it.</summary>
    public bool CreateBuildingImmediately(AbandonedSite site, BuildingType buildingType)
    {
        if (!site.IsAvailable())
        {
            Debug.LogWarning($"Site {site.GetId()} is not available for construction");
            GameLogPanel.Instance.LogError($"Site {site.GetId()} is not available for construction but was attempted to build {buildingType}");
            return false;
        }

        // Scenario sites offer only the uses their package lists (Phase 4). Today's sites have no
        // ScenarioFacility and accept every type, as before.
        var facility = site.GetComponent<ScenarioFacility>();
        if (facility != null && !facility.AllowsBuilding(buildingType))
        {
            Debug.LogWarning($"Site {site.GetId()} ({facility.DisplayName}) does not allow a {buildingType}");
            GameLogPanel.Instance.LogError($"Site {site.GetId()} ({facility.DisplayName}) does not allow a {buildingType} but was attempted to build one");
            return false;
        }

        // Check if this is the first time constructing
        if (FirstTimeActionTracker.Instance != null && FirstTimeActionTracker.Instance.IsFirstConstruct())
        {
            // Headless/gym: no popup to confirm — complete the tutorial gate and
            // build synchronously so we can report a real success/failure.
            if (Application.isBatchMode)
            {
                FirstTimeActionTracker.Instance.MarkConstructCompleted();
                return PerformConstruction(site, buildingType);
            }
            if (ConfirmationPopup.Instance != null)
            {
                ConfirmationPopup.Instance.ShowPopup(
                    message: $"Open a {buildingType} here?\n\nIt takes {constructionRounds} rounds to complete. Assign workers once it's opened to make sure it's functional.\n\n(This message won't appear again)",
                    onConfirm: () => {
                        FirstTimeActionTracker.Instance.MarkConstructCompleted();
                        PerformConstruction(site, buildingType);
                    },
                    title: $"Convert into {buildingType}?"
                );
                return true; // interactive UI: construction proceeds on confirm
            }
        }
        return PerformConstruction(site, buildingType);
    }

    // Actual construction logic. Returns true if the building was created.
    private bool PerformConstruction(AbandonedSite site, BuildingType buildingType)
    {
        // No-debt gate (default): reject construction before anything is built or charged
        // if the budget can't cover it. Honors allowNegativeBudget (RL) which permits overspend.
        // This is the single chokepoint for GUI, batchmode-tutorial, and gym/agent construction.
        int plannedCost = buildingType switch
        {
            BuildingType.Kitchen => kitchenConstructionCost,
            BuildingType.Shelter => shelterConstructionCost,
            BuildingType.CaseworkSite => caseworkSiteConstructionCost,
            _ => 0,
        };
        if (SatisfactionAndBudget.Instance != null && plannedCost > 0 &&
            !SatisfactionAndBudget.Instance.WouldAllowSpend(plannedCost))
        {
            GameLogPanel.Instance.LogError($"Cannot afford {buildingType} construction (${plannedCost}) at AbandonedSite_{site.GetId()} — budget ${SatisfactionAndBudget.Instance.GetCurrentBudget()}");
            return false;
        }

        // Get the prefab for the building type
        GameObject buildingPrefab = GetBuildingPrefab(buildingType);

        if (buildingPrefab != null)
        {
            // Create the building at the site location immediately
            Vector3 sitePosition = site.transform.position;
            GameObject newBuilding = Instantiate(buildingPrefab, sitePosition, Quaternion.identity);
            newBuilding.name = $"{buildingType}_{site.GetId()}";

            // Initialize building component (this will start construction automatically)
            Building buildingComponent = newBuilding.GetComponent<Building>();
            if (buildingComponent != null)
            {
                // Assign WorkerSystem reference to the building
                if (workerSystem != null)
                    buildingComponent.workerSystem = workerSystem;

                buildingComponent.Initialize(buildingType, site.GetId(), constructionRounds);
                buildingComponent.SetBuildingName(GenerateBuildingName(buildingType));
            }

            // A scenario site passes on its size, capacity multiplier and road access (Phase 4).
            var scenarioSite = site.GetComponent<ScenarioFacility>();
            if (scenarioSite != null) scenarioSite.ApplyToBuilding(newBuilding);

            // Deduct construction cost
            int constructionCost = buildingType switch
            {
                BuildingType.Kitchen => kitchenConstructionCost,
                BuildingType.Shelter => shelterConstructionCost,
                BuildingType.CaseworkSite => caseworkSiteConstructionCost,
                _ => 0,
            };
            // if (SatisfactionAndBudget.Instance != null && constructionCost > 0)
            // {
            //     SatisfactionAndBudget.Instance.RemoveBudget(constructionCost, $"Construction Cost for {buildingType} at AbandonedSite_{site.GetId()}");
            //     if (DailyReportData.Instance != null)
            //         {
            //             if (buildingType == BuildingType.Kitchen)
            //                 DailyReportData.Instance.RecordFoodSpendCumulative(constructionCost);
            //             else if (buildingType == BuildingType.Shelter)
            //                 DailyReportData.Instance.RecordLodgingSpendCumulative(constructionCost);
            //         }
            //     ToastManager.ShowToast($"Opening cost of {constructionCost} deducted for {buildingType}", ToastType.Info, true);
            //     GameLogPanel.Instance.LogPlayerAction($"Construction cost of {constructionCost} deducted for building {buildingType} at AbandonedSite_{site.GetId()}");
            // }
            if (SatisfactionAndBudget.Instance != null && constructionCost > 0)
            {

                // Kitchens count as food-service spend, shelters as lodging spend.
                var spendCat = buildingType == BuildingType.Kitchen ? SatisfactionAndBudget.SpendCategory.Food
                             : buildingType == BuildingType.Shelter ? SatisfactionAndBudget.SpendCategory.Lodging
                             : buildingType == BuildingType.CaseworkSite ? SatisfactionAndBudget.SpendCategory.Casework
                             : SatisfactionAndBudget.SpendCategory.Other;
                SatisfactionAndBudget.Instance.RemoveBudget(constructionCost, spendCat, $"Construction Cost for {buildingType} at AbandonedSite_{site.GetId()}");

                // SatisfactionAndBudget.Instance.RemoveBudget(constructionCost, $"Construction Cost for {buildingType} at AbandonedSite_{site.GetId()}");
                if (DailyReportData.Instance != null)
                    {
                        if (buildingType == BuildingType.Kitchen)
                        {
                            DailyReportData.Instance.RecordFoodSpendCumulative(constructionCost);
                            DailyReportData.Instance.RecordKitchenOpenCostToday(constructionCost);
                        }
                        else if (buildingType == BuildingType.Shelter)
                        {
                            DailyReportData.Instance.RecordLodgingSpendCumulative(constructionCost);
                            DailyReportData.Instance.RecordShelterOpenCostToday(constructionCost);
                        }
                        else if (buildingType == BuildingType.CaseworkSite)
                        {
                            DailyReportData.Instance.RecordCaseworkSpendCumulative(constructionCost);
                            DailyReportData.Instance.RecordCaseworkOpenCostToday(constructionCost);
                        }
                    }

                ToastManager.ShowToast($"Opening cost of {constructionCost} deducted for {buildingType}", ToastType.Info, true);
                GameLogPanel.Instance.LogPlayerAction($"Construction cost of {constructionCost} deducted for building {buildingType} at AbandonedSite_{site.GetId()}");
            }

            // Notify UI Overlay about new building
            if (BuildingUIOverlay.Instance != null)
            {
                BuildingUIOverlay.Instance.OnBuildingCreated(buildingComponent);
            }

            if (BuildingStatusTableUI.Instance != null)
            {
                BuildingStatusTableUI.Instance.OnBuildingCreated(buildingComponent);
            }

            // Convert abandoned site (disable it)
            site.ConvertToBuilding();

            Debug.Log($"You created {buildingType} at AbandonedSite_{site.GetId()} - construction started");
            int buildSeq = GameLogPanel.Instance?.LogAction("Build",
                new JsonObj().Add("facility_id", site.GetId()),
                new JsonObj().Add("buildingType", buildingType.ToString()).Add("started", true)) ?? -1;
            GameLogPanel.Instance.LogPlayerAction(
                $"You created {buildingType} at AbandonedSite_{site.GetId()} - construction started", buildSeq);
            return true;
        }
        else
        {
            Debug.LogError($"No prefab found for building type: {buildingType}");
            GameLogPanel.Instance.LogError($"No prefab found for building type: {buildingType}");
            return false;
        }
    }

    GameObject GetBuildingPrefab(BuildingType buildingType)
    {
        GameObject prefab = buildingType switch
        {
            BuildingType.Kitchen => kitchenPrefab,
            BuildingType.Shelter => shelterPrefab,
            BuildingType.CaseworkSite => caseworkSitePrefab,
            _ => null,
        };

        if (prefab == null)
        {
            Debug.LogError($"Prefab for {buildingType} is not assigned in BuildingSystem");
            GameLogPanel.Instance.LogError($"Prefab for {buildingType} is not assigned in BuildingSystem");
        }
        return prefab;
    }
    
    public List<Building> GetAllBuildings()
    {
        // Find all buildings in the scene
        return new List<Building>(FindObjectsOfType<Building>());
    }
    
    public List<Building> GetBuildingsUnderConstruction()
    {
        List<Building> buildings = GetAllBuildings();
        return buildings.FindAll(b => b.IsUnderConstruction());
    }
    
    public List<Building> GetBuildingsNeedingWorkers()
    {
        List<Building> buildings = GetAllBuildings();
        return buildings.FindAll(b => b.NeedsWorker());
    }
    
    public List<Building> GetOperationalBuildings()
    {
        List<Building> buildings = GetAllBuildings();
        return buildings.FindAll(b => b.IsOperational());
    }
    
    public BuildingStatistics GetBuildingStatistics()
    {
        List<Building> allBuildings = GetAllBuildings();
        BuildingStatistics stats = new BuildingStatistics();
        
        foreach (Building building in allBuildings)
        {
            BuildingType type = building.GetBuildingType();
            BuildingStatus status = building.GetCurrentStatus();
            
            // Update counts by type
            switch (type)
            {
                case BuildingType.Kitchen:
                    stats.kitchenStats.UpdateCount(status);
                    break;
                case BuildingType.Shelter:
                    stats.shelterStats.UpdateCount(status);
                    break;
                case BuildingType.CaseworkSite:
                    stats.caseworkStats.UpdateCount(status);
                    break;
            }
            
            // Update total counts
            stats.totalStats.UpdateCount(status);
        }
        
        return stats;
    }
    
    public WorkforceStatistics GetWorkforceStatistics()
    {
        if (workerSystem == null)
        {
            Debug.LogWarning("WorkerSystem not available for workforce statistics");
            return new WorkforceStatistics();
        }
        
        WorkforceStatistics stats = new WorkforceStatistics();
        List<Building> allBuildings = GetAllBuildings();
        
        foreach (Building building in allBuildings)
        {
            if (building.IsOperational())
            {
                stats.totalWorkforceInUse += building.GetAssignedWorkforce();
                stats.buildingsWithWorkers++;
            }
            else if (building.NeedsWorker())
            {
                stats.buildingsNeedingWorkers++;
            }
        }
        
        stats.totalAvailableWorkforce = workerSystem.GetTotalAvailableWorkforce();
        stats.totalWorkforce = workerSystem.GetTotalWorkforce();
        
        return stats;
    }
    
    public void PrintBuildingStatistics()
    {
        BuildingStatistics stats = GetBuildingStatistics();
        
        Debug.Log("=== BUILDING STATISTICS ===");
        Debug.Log($"Kitchen - InUse: {stats.kitchenStats.inUse}, UnderConstruction: {stats.kitchenStats.underConstruction}, NeedWorker: {stats.kitchenStats.needWorker}, Disabled: {stats.kitchenStats.disabled}");
        Debug.Log($"Shelter - InUse: {stats.shelterStats.inUse}, UnderConstruction: {stats.shelterStats.underConstruction}, NeedWorker: {stats.shelterStats.needWorker}, Disabled: {stats.shelterStats.disabled}");
        Debug.Log($"Casework - InUse: {stats.caseworkStats.inUse}, UnderConstruction: {stats.caseworkStats.underConstruction}, NeedWorker: {stats.caseworkStats.needWorker}, Disabled: {stats.caseworkStats.disabled}");
        Debug.Log($"TOTAL - InUse: {stats.totalStats.inUse}, UnderConstruction: {stats.totalStats.underConstruction}, NeedWorker: {stats.totalStats.needWorker}, Disabled: {stats.totalStats.disabled}");
        
        if (workerSystem != null)
        {
            WorkforceStatistics workforceStats = GetWorkforceStatistics();
            Debug.Log("=== WORKFORCE STATISTICS ===");
            Debug.Log($"Total Workforce: {workforceStats.totalWorkforce}, Available: {workforceStats.totalAvailableWorkforce}, In Use: {workforceStats.totalWorkforceInUse}");
            Debug.Log($"Buildings with Workers: {workforceStats.buildingsWithWorkers}, Buildings Needing Workers: {workforceStats.buildingsNeedingWorkers}");
        }
    }

    /// <summary>
    /// Deconstruct building and restore abandoned site
    /// </summary>
    public bool DeconstructBuilding(Building building)
    {
        if (building == null) return false;
        
        int siteId = building.GetOriginalSiteId();
        Vector3 buildingPosition = building.transform.position;
        // === ADDED DEBUG BLOCK START ===
        Debug.Log($"[DECONSTRUCT TRACE] Trying to find Site ID: {siteId} for building {building.name}");
        registeredSites.RemoveAll(s => s == null);
        Debug.Log($"[DECONSTRUCT TRACE] Total registered sites currently in list: {registeredSites.Count}");

        foreach (var s in registeredSites)
        {
            if (s == null)
            {
                Debug.LogError("[DECONSTRUCT TRACE] Found a NULL reference inside your registeredSites list!");
            }
            else
            {
                Debug.Log($"[DECONSTRUCT TRACE] Valid site in list has ID: {s.GetId()}");
            }
        }

        // Find the corresponding abandoned site
        //AbandonedSite site = registeredSites.Find(s => s.GetId() == siteId);
        AbandonedSite site = registeredSites.Find(s => s != null && s.gameObject != null && s.GetId() == siteId);

        if (site == null)
        {
            Debug.LogError($"Cannot deconstruct: AbandonedSite {siteId} not found");
            return false;
        }
        
        // Return workers to pool if building has assigned workers -- whatever its status: a
        // partly staffed (NeedWorker) building also holds workers (BUG_REPORTS B20).
        if (workerSystem != null)
        {
            int workforceToReturn = building.GetAssignedWorkforce();
            workerSystem.ReturnWorkersFromBuilding(siteId, workforceToReturn);
        }
        
        // Restore the abandoned site
        site.SetAvailability(true);
        
        // Re-enable site components
        SpriteRenderer siteRenderer = site.GetComponent<SpriteRenderer>();
        if (siteRenderer != null)
            siteRenderer.enabled = true;
            
        Collider2D siteCollider = site.GetComponent<Collider2D>();
        if (siteCollider != null)
            siteCollider.enabled = true;

        // BEFORE destroying the building, notify UI Overlay
        if (BuildingUIOverlay.Instance != null && building != null)
        {
            BuildingUIOverlay.Instance.OnBuildingDestroyed(building);
        }

        if (BuildingStatusTableUI.Instance != null && building != null)
        {
            BuildingStatusTableUI.Instance.OnBuildingDestroyed(building);
        }
        
        // Destroy the building
        string buildingName = building.name;
        string buildingType = building.GetBuildingType().ToString(); // read before Destroy() below
        Destroy(building.gameObject);

        Debug.Log($"Deconstructed {buildingName} at site {siteId}");
        // RequestDeconstruction above logs the ledger entry for the START of deconstruction; this
        // is the completion, N rounds later, and had no ledger entry at all until now — found via
        // the CSV completeness audit.
        int seq = GameLogPanel.Instance?.LogSystemEvent("DeconstructComplete",
            new JsonObj().Add("facility_id", siteId),
            new JsonObj().Add("buildingType", buildingType)) ?? -1;
        GameLogPanel.Instance.LogPlayerAction($"Deconstructed {buildingName}, site restored", seq);

        return true;
    }

    public bool HasSelectedSite()
    {
        return selectedSite != null;
    }

    [ContextMenu("Test Deconstruct First Building")]
    public void TestDeconstructFirstBuilding()
    {
        Building firstBuilding = FindObjectOfType<Building>();
        if (firstBuilding != null)
        {
            DeconstructBuilding(firstBuilding);
        }
    }
    
    // Method to automatically assign workers to buildings that need them (for testing)
    [ContextMenu("Auto Assign Available Workers")]
    public void AutoAssignAvailableWorkers()
    {
        if (workerSystem == null)
        {
            Debug.LogWarning("WorkerSystem not available");
            GameLogPanel.Instance.LogError("WorkerSystem not available for Auto Assign Available Workers");
            return;
        }
        
        List<Building> buildingsNeedingWorkers = GetBuildingsNeedingWorkers();
        
        foreach (Building building in buildingsNeedingWorkers)
        {
            if (workerSystem.GetTotalAvailableWorkforce() >= building.GetRequiredWorkforce())
            {
                bool success = workerSystem.TryAssignWorkersToBuilding(
                    building.GetOriginalSiteId(), 
                    building.GetRequiredWorkforce()
                );

                if (success)
                {
                    building.AssignWorker();
                    Debug.Log($"Auto-assigned workers to {building.GetBuildingType()} at AbandonedSite_{building.GetOriginalSiteId()}");
                    GameLogPanel.Instance.LogBuildingStatus($"Auto-assigned workers to {building.GetBuildingType()} at AbandonedSite_{building.GetOriginalSiteId()}");
                }
            }
        }
    }
}

[System.Serializable]
public class BuildingTypeStats
{
    public int inUse = 0;
    public int underConstruction = 0;
    public int needWorker = 0;
    public int disabled = 0;
    
    public void UpdateCount(BuildingStatus status)
    {
        switch (status)
        {
            case BuildingStatus.InUse:
                inUse++;
                break;
            case BuildingStatus.UnderConstruction:
                underConstruction++;
                break;
            case BuildingStatus.NeedWorker:
                needWorker++;
                break;
            case BuildingStatus.Disabled:
                disabled++;
                break;
        }
    }
    
    public int GetTotal()
    {
        return inUse + underConstruction + needWorker + disabled;
    }
}

[System.Serializable]
public class BuildingStatistics
{
    public BuildingTypeStats kitchenStats = new BuildingTypeStats();
    public BuildingTypeStats shelterStats = new BuildingTypeStats();
    public BuildingTypeStats caseworkStats = new BuildingTypeStats();
    public BuildingTypeStats totalStats = new BuildingTypeStats();
    
    public int GetTotalBuildings()
    {
        return totalStats.GetTotal();
    }
    
    public float GetOperationalPercentage()
    {
        int total = GetTotalBuildings();
        return total > 0 ? (float)totalStats.inUse / total * 100f : 0f;
    }
}

[System.Serializable]
public class WorkforceStatistics
{
    public int totalWorkforce = 0;
    public int totalAvailableWorkforce = 0;
    public int totalWorkforceInUse = 0;
    public int buildingsWithWorkers = 0;
    public int buildingsNeedingWorkers = 0;
    
    public float GetWorkforceUtilization()
    {
        return totalWorkforce > 0 ? (float)totalWorkforceInUse / totalWorkforce * 100f : 0f;
    }
}