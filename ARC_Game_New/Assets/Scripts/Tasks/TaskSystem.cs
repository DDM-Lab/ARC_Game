using UnityEngine;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System;

public enum TaskType
{
    Emergency,
    Demand, 
    Advisory,
    Alert,
    Other // Won't display in task center. For example, worker management tasks
}

public enum TaskStatus
{
    Active, // Task is currently active
    InProgress, // Task is being worked on
    Incomplete, // Task failed to complete (e.g., lack of resource, didn't deliver on time)
    Expired, // Task expired without being completed (e.g., no action taken)
    Completed // Task completed successfully
}

public enum ImpactType
{
    Satisfaction,
    Budget,
    FoodPacks,
    Clients,
    Workforce,
    TotalTime,
    TrainingTime,
    TotalCosts,
    TotalLodging
}

public enum DeliverySourceType
{
    AutoFind,
    SpecificBuilding,
    SpecificPrebuilt,
    RequestingFacility,
    ManualAssignment
}

public enum DeliveryQuantityType
{
    Fixed,          // Use deliveryQuantity value
    Percentage,     // Use deliveryPercentage of available resources
    All,            // Move all available resources
    PopulationBased // Use the destination's current need (population x consumption rate, minus what it already has) — FoodPacks only
}

public enum DeliveryDestinationType
{
    AutoFind,
    SpecificBuilding,
    SpecificPrebuilt,
    RequestingFacility,
    ManualAssignment
}

public enum TaskOfficer
{
    DisasterOfficer,    // Default
    WorkforceService,
    LodgingMassCare,
    ExternalRelationship,
    FoodMassCare
}

public enum NumericalInputType
{
    Budget,           // Money/cost input
    Clients,          // Population/people count
    UntrainedWorkers, // Untrained staff
    TrainedWorkers,   // Trained/skilled staff
    FoodPacks        // Food resource count
}

/// <summary>
/// Manual classification tag for tasks. Set in TaskData ScriptableObject.
/// Used by DailyReportData to categorize tasks instead of unreliable keyword matching.
/// </summary>
public enum TaskTag
{
    None,           // Default - not classified
    Food,           // Food delivery, food shortage, meal distribution
    Lodging,        // Relocation, shelter assignment, housing
    BackToHome,     // Return home tasks
}

[System.Serializable]
public class TaskImpact
{
    public ImpactType impactType;
    public int value;
    public bool isCountdown = false;
    public string customLabel = "";
    
    public TaskImpact(ImpactType type, int val, bool countdown = false, string label = "")
    {
        impactType = type;
        value = val;
        isCountdown = countdown;
        customLabel = label;
    }
}

[System.Serializable]
public class GameTask
{
    public int taskId;
    // Stable cross-regeneration id from TaskData.taskId; the transient int taskId is
    // reassigned each round for recurring tasks (e.g. "Daily Budget Allocation").
    public string stableTaskId;
    public string taskTitle;
    public TaskType taskType;
    public TaskStatus status;
    public string affectedFacility;      // GameObject name — used for delivery lookup
    public string facilityDisplayName;   // Human-readable name — used for UI display only
    public int foodAmount;               // Facility's food need — for [food_amount] display only. Kept live by TaskSystem.RefreshTaskAgainstLiveState, not just a creation-time snapshot.
    public int populationAmount;         // Facility's population — for [population_amount] display only. Same live refresh as foodAmount.
    public string description;
    public Sprite taskImage;

    [Header("Task Officer")]
    public TaskOfficer taskOfficer = TaskOfficer.DisasterOfficer;
    [Header("Task Classification")]
    public bool isGlobalTask = false;
    
    [Tooltip("Classification tag for daily report. Set via TaskData or programmatically.")]
    public TaskTag taskTag = TaskTag.None;
    
    [Header("Timing")]
    public int roundsRemaining = 3; // Rounds until expiry
    public float realTimeRemaining = 300f; // Real-time countdown in seconds
    public bool hasRealTimeLimit = false;
    
    [Header("Impacts")]
    public List<TaskImpact> impacts = new List<TaskImpact>();
    
    [Header("Agent Conversation")]
    public List<AgentMessage> agentMessages = new List<AgentMessage>();
    public List<AgentChoice> agentChoices = new List<AgentChoice>();
    public List<AgentNumericalInput> numericalInputs = new List<AgentNumericalInput>();
    public int selectedChoiceId = -1;

    [Header("Multi-Agent Proposal")]
    [System.NonSerialized]
    public ChoicesProposalMessage multiAgentProposal; // Stores the router's choices_proposal data

    [Header("Delivery Link")]
    public float deliveryTimeLimit = 300f;
    public float deliveryFailureSatisfactionPenalty = 10f;
    public List<int> linkedDeliveryTaskIds = new List<int>(); // support multiple linked delivery tasks

    [Header("Demand / Fulfillment accounting (people-based)")]
    // demandQuantity = number of people this Food/Lodging task needs served (set at creation).
    // deliveredQuantity = number actually delivered/housed so far (accumulated by the immediate
    // and deferred relocation/delivery paths). RewardMetricsTracker credits resolved/fulfilled
    // by these counts so the metric reflects PEOPLE HOUSED, not choices clicked. See B1/B2.
    public int demandQuantity = 0;
    public int deliveredQuantity = 0;

    public float timeCreated;
    public bool isExpired 
    { 
        get 
        {
            // rounds remaining check
            if (roundsRemaining <= 0) return true;
            
            // realtime check, only if has real-time limit and is in simulation
            if (hasRealTimeLimit && GlobalClock.Instance != null && 
                GlobalClock.Instance.IsSimulationRunning() && realTimeRemaining <= 0)
            {
                return true;
            }
            
            return false;
        }
    }

    // Stable, never-reused identity. taskId is reassigned every round for recurring tasks and
    // stableTaskId is not guaranteed unique (tasks created directly by the worker systems), so
    // state deltas key tasks by uid. Restored tasks keep theirs; see TaskSystem.RestoreState.
    public int uid;
    static int nextUidCounter = 1;
    public static int NewUid() => nextUidCounter++;
    public static void ReserveUid(int id) { if (id >= nextUidCounter) nextUidCounter = id + 1; }

    public GameTask(int id, string title, TaskType type, string facility)
    {
        uid = NewUid();
        taskId = id;
        taskTitle = title;
        taskType = type;
        affectedFacility = facility;
        status = TaskStatus.Active;
        timeCreated = Time.time;
    }

    /// <summary>
    /// Substitutes task-data placeholders — [facility_name], [facility_name_plain],
    /// [relocation_rounds], [food_amount], and [population_amount] — with their live values. Use
    /// this everywhere a task's title, description, or agent messages are displayed.
    ///
    /// [facility_name] renders as a clickable blue link that highlights the facility on the map.
    /// [facility_name_plain] renders the same name as plain text, no link/color — use it wherever
    /// the surrounding UI already applies its own text color (e.g. status-colored buttons/rows),
    /// since a hardcoded link color would clash with it.
    /// Pass plainFacilityName: true to render [facility_name] itself as plain for a given call,
    /// without having to change the underlying task data.
    /// [food_amount] and [population_amount] read foodAmount/populationAmount, which
    /// TaskSystem.RefreshTaskAgainstLiveState keeps in sync with the facility's actual current
    /// need/population — not frozen at whatever they were when the task was created.
    /// </summary>
    /// foodAmountOverride replaces foodAmount for [food_amount] (the agent export passes the live
    /// need, since it cannot run RefreshTaskAgainstLiveState's auto-resolve side effects).
    public string ResolvePlaceholders(string text, bool plainFacilityName = false, int? foodAmountOverride = null)
    {
        if (string.IsNullOrEmpty(text)) return text;

        string plainName = !string.IsNullOrEmpty(facilityDisplayName) ? facilityDisplayName : affectedFacility;

        if (text.Contains("[facility_name]"))
        {
            if (plainFacilityName || string.IsNullOrEmpty(affectedFacility))
            {
                text = text.Replace("[facility_name]", plainName);
            }
            else
            {
                string linked = $"<link=\"{affectedFacility}\"><u><color=#5B9BD5>{plainName}</color></u></link>";
                text = text.Replace("[facility_name]", linked);
            }
        }

        if (text.Contains("[facility_name_plain]"))
        {
            text = text.Replace("[facility_name_plain]", plainName);
        }

        if (text.Contains("[relocation_rounds]"))
        {
            int rounds = ClientRelocationHandler.Instance != null ? ClientRelocationHandler.Instance.relocationDelayRounds : 0;
            text = text.Replace("[relocation_rounds]", rounds.ToString());
        }

        if (text.Contains("[food_amount]"))
        {
            text = text.Replace("[food_amount]", (foodAmountOverride ?? foodAmount).ToString());
        }

        if (text.Contains("[population_amount]"))
        {
            text = text.Replace("[population_amount]", populationAmount.ToString());
        }

        return text;
    }
}

[System.Serializable]
public class AgentMessage
{
    public string messageText;
    public Sprite agentAvatar;
    public bool useTypingEffect = true;
    public float typingSpeed = 0.5f;
    
    public AgentMessage(string text, Sprite avatar = null)
    {
        messageText = text;
        agentAvatar = avatar;
    }
}

[System.Serializable]
public class AgentChoice
{
    public int choiceId;
    public string choiceText;
    public string agentReasoning = ""; // Description of what actions will be taken and their effects
    public List<TaskImpact> choiceImpacts = new List<TaskImpact>();
    public bool isSelected = false;
    
    [Header("Delivery Configuration")]
    public bool triggersDelivery = false;
    public bool immediateDelivery = false;
    public ResourceType deliveryCargoType = ResourceType.Population;

    [Header("Multi-Delivery Options")]
    public bool enableMultipleDeliveries = false;
    public MultiDeliveryType multiDeliveryType = MultiDeliveryType.SingleSourceMultiDest;
    public enum MultiDeliveryType
    {
        SingleSourceSingleDest,     // Current behavior
        SingleSourceMultiDest,      // One source → Multiple destinations  
        MultiSourceSingleDest,      // Multiple sources → One destination
        MultiSourceMultiDest        // Multiple sources → Multiple destinations
    }

    [Header("Dynamic Delivery Quantity")]
    public DeliveryQuantityType quantityType = DeliveryQuantityType.Fixed;
    public int deliveryQuantity = 5; // Keep existing field for fixed amounts
    public float deliveryPercentage = 100f; // For percentage-based
    public bool deliverAll = false; // For "all available" option

    [Header("Dynamic Cost (optional)")]
    [Tooltip("FoodPacks choices only. If > 0, this choice's Budget cost is computed as costPerUnit × the actual resolved delivery quantity (e.g. the population-based need, see quantityType) instead of using the fixed value authored in choiceImpacts. Lets a choice like an emergency fast-food delivery scale its cost with facility population instead of always charging for a flat 100 meals. Leave 0 to keep the fixed cost exactly as authored.")]
    public float costPerUnit = 0f;

    /// <summary>
    /// The Budget impact this choice actually charges: costPerUnit × the resolved delivery quantity
    /// for a priced FoodPacks choice, otherwise the authored value. Only costs (negative values) are
    /// rescaled. The GUI charges with this and the agent export reports it, so both show one price.
    /// </summary>
    public float ChargedBudget(float authoredValue, int? resolvedDeliveryQuantity)
    {
        if (costPerUnit > 0 && deliveryCargoType == ResourceType.FoodPacks
            && resolvedDeliveryQuantity.HasValue && authoredValue < 0)
            return -(costPerUnit * resolvedDeliveryQuantity.Value);
        return authoredValue;
    }

    [Header("Validation")]
    [Tooltip("Queued (non-immediate) FoodPacks choices only. If true, this choice is only selectable when the effective food across all kitchens (stock minus what's already reserved/outbound for other deliveries) can fully cover the resolved quantity — otherwise AgentChoiceUI's validationText shows why and the choice can't be confirmed. If false (default), the choice stays selectable as long as kitchens can at least partially help, same as before.")]
    public bool requireFullQuantity = false;

    [Header("Delivery Source")]
    public DeliverySourceType sourceType = DeliverySourceType.RequestingFacility;
    public BuildingType sourceBuilding = BuildingType.Community;
    public PrebuiltBuildingType sourcePrebuilt = PrebuiltBuildingType.Community;
    public string specificSourceName = ""; // Use name instead of direct reference
    
    [Header("Delivery Destination")]
    public DeliveryDestinationType destinationType = DeliveryDestinationType.SpecificPrebuilt;
    public BuildingType destinationBuilding = BuildingType.Shelter;
    public PrebuiltBuildingType destinationPrebuilt = PrebuiltBuildingType.Motel;
    public string specificDestinationName = ""; // Use name instead of direct reference

    [Header("Delayed Budget")]
    [Tooltip("If > 0, any Budget impact on this choice is delayed this many rounds instead of applied immediately")]
    public int budgetDelayRounds = 0;
    
    [Header("Distance Priority")]
    public bool prioritizeNearestSource = true;
    public bool prioritizeNearestDestination = true;
    
    public AgentChoice(int id, string text)
    {
        choiceId = id;
        choiceText = text;
    }
}

[System.Serializable]
public class AgentNumericalInput
{
    public int inputId;
    public string inputLabel;
    public int currentValue;
    public int minValue;
    public int maxValue;
    public int stepSize = 1;
    
    [Header("Input Type Configuration")]
    public NumericalInputType inputType = NumericalInputType.Budget;
    public string customDescription = ""; // Optional custom description override

    public AgentNumericalInput(int id, string label, int current, int min, int max)
    {
        inputId = id;
        inputLabel = label;
        currentValue = current;
        minValue = min;
        maxValue = max;
    }
    
    // New constructor with type
    public AgentNumericalInput(int id, NumericalInputType type, int current, int min, int max)
    {
        inputId = id;
        inputType = type;
        inputLabel = GetDefaultLabel(type);
        currentValue = current;
        minValue = min;
        maxValue = max;
        stepSize = GetDefaultStepSize(type);
    }
    
    // Helper to get default label based on type
    private string GetDefaultLabel(NumericalInputType type)
    {
        switch (type)
        {
            case NumericalInputType.Budget:
                return "Budget Allocation";
            case NumericalInputType.Clients:
                return "Number of Clients";
            case NumericalInputType.UntrainedWorkers:
                return "Untrained Workers";
            case NumericalInputType.TrainedWorkers:
                return "Trained Workers";
            case NumericalInputType.FoodPacks:
                return "mealss";
            default:
                return "Value";
        }
    }
    
    // Helper to get default step size based on type
    private int GetDefaultStepSize(NumericalInputType type)
    {
        switch (type)
        {
            case NumericalInputType.Budget:
                return 100; // Step by $100
            case NumericalInputType.FoodPacks:
                return 5;   // Step by 5 packs
            default:
                return 1;   // Step by 1 for people/workers
        }
    }
}

[System.Serializable]
public class PlayerMessage
{
    public string messageText;
    public float timeStamp;
    
    public PlayerMessage(string text)
    {
        messageText = text;
        timeStamp = Time.time;
    }
}

public class TaskSystem : MonoBehaviour
{
    [Header("Task Management")]
    public List<GameTask> activeTasks = new List<GameTask>();
    public List<GameTask> completedTasks = new List<GameTask>();

    [Header("UI References")]
    public TaskCenterUI taskCenterUI;
    public TaskDetailUI taskDetailUI;

    [Header("Default Assets")]
    public Sprite defaultTaskImage;

    [Header("Agent Icons")]
    public Sprite defaultAgentSprite;
    public Sprite workforceServiceSprite;
    public Sprite lodgingMassCareSprite;
    public Sprite externalRelationshipSprite;
    public Sprite foodMassCareSprite;

    [Header("Task Database")]
    public TaskDatabase taskDatabase;

    [Header("Auto Task Generation")]
    public bool enableAutoTaskGeneration = true;

    [Header("Debug")]
    public bool showDebugInfo = true;

    // Task ID counter
    private int nextTaskId = 1;

    /// <summary>
    /// Snapshot support. GameTask is [System.Serializable] with public fields and its one
    /// unserialisable member (multiAgentProposal) is already [NonSerialized], so the task
    /// lists round-trip through JsonUtility via a wrapper.
    ///
    /// CAVEAT: GameTask.taskImage is a Sprite, i.e. a UnityEngine.Object reference. It does
    /// not survive serialisation across a scene reload and comes back null. That is
    /// cosmetic (UI art only, never read by the gym or the scoring), but it is a real gap
    /// rather than something the tests happen to miss.
    /// </summary>
    [System.Serializable]
    public class Snapshot
    {
        public List<GameTask> activeTasks = new List<GameTask>();
        public List<GameTask> completedTasks = new List<GameTask>();
        public int nextTaskId;
        public List<int> deliveryIds = new List<int>();
        public List<int> deliveryTaskIds = new List<int>();

        // GENERATION-GATING STATE. Not part of any task object, and reset by a scene
        // rebuild, so without it a restored game re-fires Alerts that had already been
        // shown and re-frontloads Emergencies. This is what made a restored game grow an
        // extra "Workforce Optimization Alert" two rounds after load while every visible
        // field matched.
        public List<string> shownAlertIds = new List<string>();
        public int currEmergencyTaskCount;
        public int lastEmergencyTaskRound;
        public int currExternalRelationCount;
    }

    public Snapshot CaptureState()
    {
        var s = new Snapshot
        {
            nextTaskId = nextTaskId,
            currEmergencyTaskCount = currEmergencyTaskCount,
            lastEmergencyTaskRound = lastEmergencyTaskRound,
            currExternalRelationCount = currExternalRelationCount,
        };
        s.shownAlertIds.AddRange(shownAlertIds);
        s.activeTasks.AddRange(activeTasks);
        s.completedTasks.AddRange(completedTasks);
        foreach (var kv in deliveryToTaskMap) { s.deliveryIds.Add(kv.Key); s.deliveryTaskIds.Add(kv.Value); }
        return s;
    }

    static void EnsureUid(GameTask t)
    {
        if (t.uid > 0) GameTask.ReserveUid(t.uid);
        else t.uid = GameTask.NewUid();
    }

    public void RestoreState(Snapshot s)
    {
        if (s == null) return;
        activeTasks.Clear(); activeTasks.AddRange(s.activeTasks);
        completedTasks.Clear(); completedTasks.AddRange(s.completedTasks);
        // Snapshots from before uids existed carry 0 for every task; give each one a fresh uid so
        // none share one. Restored uids keep their values and push the counter past them.
        foreach (var t in activeTasks) if (t != null) EnsureUid(t);
        foreach (var t in completedTasks) if (t != null) EnsureUid(t);
        nextTaskId = s.nextTaskId;
        currEmergencyTaskCount = s.currEmergencyTaskCount;
        lastEmergencyTaskRound = s.lastEmergencyTaskRound;
        currExternalRelationCount = s.currExternalRelationCount;
        shownAlertIds.Clear();
        foreach (var id in s.shownAlertIds) shownAlertIds.Add(id);
        deliveryToTaskMap.Clear();
        for (int i = 0; i < s.deliveryIds.Count && i < s.deliveryTaskIds.Count; i++)
            deliveryToTaskMap[s.deliveryIds[i]] = s.deliveryTaskIds[i];
    }

    public int numEmergencyTasks = 4;
    public int currEmergencyTaskCount = 0;
    public int lastEmergencyTaskRound = 0;
    // initialExternalRelationFrequency: total external-relation contacts per game (Storm Funding
    // Advisory + Emergency Budget Crisis; the sheet's own text excludes the daily allocation). BUG_REPORTS B35.
    public int numExternalRelationTasks = 3;
    public int currExternalRelationCount = 0;

    // Events
    public event Action<GameTask> OnTaskCreated;
    public event Action<GameTask> OnTaskCompleted;
    public event Action<GameTask> OnTaskExpired;

    // Singleton
    public static TaskSystem Instance { get; private set; }

    private HashSet<string> shownAlertIds = new HashSet<string>();
    
    /// <summary>
    /// Maps delivery task IDs → parent GameTask IDs.
    /// Populated by LinkDeliveriesToTask / CreateAndLinkDelivery.
    /// Used by OnDeliveryTaskCompleted to find the parent task when delivery finishes.
    /// </summary>
    private Dictionary<int, int> deliveryToTaskMap = new Dictionary<int, int>();

    void Awake()
    {
        if (Instance == null)
        {
            Instance = this;
            DontDestroyOnLoad(gameObject);
        }
        else
        {
            Destroy(gameObject);
            return;
        }
    }

    void Start()
    {
        
        StartCoroutine(InitializeWithCentralConfig());
        // Subscribe to global clock for round-based countdown
        if (GlobalClock.Instance != null)
        {
            GlobalClock.Instance.OnTimeSegmentChanged += OnTimeSegmentAdvanced;
        }
        // Subscribe to round changes for task generation
        if (GlobalClock.Instance != null)
        {
            GlobalClock.Instance.OnTimeSegmentChanged += OnRoundChanged;
            GlobalClock.Instance.OnSimulationEnded += OnSimulationEndedCheckDayComplete;
        }

        // Round-end sweep for tasks stranded by an emptied facility (see SweepStalePopulationTasks)
        GlobalClock.OnRoundEnd += SweepStalePopulationTasks;

        // Listen for delivery task completion events
        DeliverySystem deliverySystem = FindObjectOfType<DeliverySystem>();
        if (deliverySystem != null)
        {
            deliverySystem.OnTaskCompleted += OnDeliveryTaskCompleted;
            deliverySystem.OnTaskCancelled += OnDeliveryTaskCancelled;
            Debug.Log("TaskSystem subscribed to DeliverySystem events");
        }
        else
        {
            GameLogPanel.Instance.LogError("DeliverySystem not found! Delivery tasks will not be tracked.");
            Debug.LogError("DeliverySystem not found! Delivery tasks will not be tracked.");
        }

        if (showDebugInfo)
            Debug.Log("Task System initialized");
    }
    

    IEnumerator InitializeWithCentralConfig()
    {
        while (GameDataManager.Instance == null || !GameDataManager.Instance.IsDataReady)
        {
            yield return null;
        }
        numEmergencyTasks = GameDataManager.Instance.InitialEmergencyTaskFrequency;
        numExternalRelationTasks = GameDataManager.Instance.InitialExternalRelationFrequency;
    }

    private int CalculateEmergencyInterval()
    {
        int totalRounds = GlobalClock.Instance.lastDay * GlobalClock.Instance.roundsPerDay;
        if (numEmergencyTasks <= 0) return 999;
        int interval = totalRounds / numEmergencyTasks;
        return Mathf.Max(2, interval);
    }

    void Update()
    {
        // Update real-time countdowns
        UpdateRealTimeCountdowns();

        // Check for expired tasks
        CheckExpiredTasks();
    }

    void UpdateRealTimeCountdowns()
    {
        foreach (GameTask task in activeTasks)
        {
            if (task.hasRealTimeLimit && task.realTimeRemaining > 0)
            {
                // Only countdown when game is not paused
                if (GlobalClock.Instance != null && GlobalClock.Instance.IsSimulationRunning())
                {
                    task.realTimeRemaining -= Time.unscaledDeltaTime;
                }
            }
        }
    }

    void CheckExpiredTasks()
    {
        List<GameTask> expiredTasks = activeTasks.Where(t => t.roundsRemaining <= 0 ||
            (t.hasRealTimeLimit && t.realTimeRemaining <= 0)).ToList();

        foreach (GameTask task in expiredTasks)
        {
            // check if task has delivery unfinished
            if (task.status == TaskStatus.InProgress)
            {
                // ***cancel related delivery tasks (deleted after 9.4)
                // CancelTaskDeliveries(task);

                // mark as incomplete (has delivery but not finished)
                SetTaskIncomplete(task);
            }
            else
            {
                // regular expiration handling
                ExpireTask(task);
            }
        }
    }

    /// <summary>
    /// Cancel all delivery tasks related to a game task
    /// </summary>
    void CancelTaskDeliveries(GameTask task)
    {
        if (task.linkedDeliveryTaskIds == null || task.linkedDeliveryTaskIds.Count == 0)
            return;

        DeliverySystem deliverySystem = FindObjectOfType<DeliverySystem>();
        if (deliverySystem == null) return;

        int cancelledCount = 0;
        foreach (int taskId in task.linkedDeliveryTaskIds)
        {
            if (deliverySystem.CancelDeliveryTask(taskId))
            {
                cancelledCount++;
            }
        }

        if (showDebugInfo)
            Debug.Log($"Cancelled {cancelledCount} delivery tasks for expired game task: {task.taskTitle}");
        ToastManager.ShowToast($"Cancelled {cancelledCount} delivery tasks for expired game task: {task.taskTitle}", ToastType.Warning, true);
        GameLogPanel.Instance.LogTaskEvent($"Cancelled {cancelledCount} delivery tasks for expired game task: {task.taskTitle}");
    }

    void OnTimeSegmentAdvanced(int newSegment)
    {
        // Reduce rounds remaining for all active tasks
        foreach (GameTask task in activeTasks)
        {
            if (task.roundsRemaining > 0)
            {
                task.roundsRemaining--;

                if (showDebugInfo)
                    Debug.Log($"Task '{task.taskTitle}' rounds remaining: {task.roundsRemaining}");
                GameLogPanel.Instance.LogTaskEvent($"Task '{task.taskTitle}' rounds remaining: {task.roundsRemaining}");
                //ToastManager.ShowToast($"Task '{task.taskTitle}' rounds remaining: {task.roundsRemaining}", ToastType.Info, true);
            }
        }
        CheckForUnrepairedVehicles();
    }

    /// <summary>
    /// Check for damaged vehicles that don't have repair tasks and create them
    /// </summary>
    void CheckForUnrepairedVehicles()
    {
        Vehicle[] vehicles = FindObjectsOfType<Vehicle>();

        foreach (Vehicle vehicle in vehicles)
        {
            if (vehicle.GetCurrentStatus() == VehicleStatus.Damaged)
            {
                // Check if this vehicle already has a repair task
                bool hasRepairTask = HasVehicleRepairTask(vehicle);

                if (!hasRepairTask)
                {
                    // Create repair task for this vehicle
                    if (FloodTaskGenerator.Instance != null)
                    {
                        FloodTaskGenerator.Instance.CreateVehicleRepairTask(vehicle);

                        if (showDebugInfo)
                            Debug.Log($"Created repair task for damaged vehicle: {vehicle.GetVehicleName()}");
                        //ToastManager.ShowToast($"Created repair task for damaged vehicle: {vehicle.GetVehicleName()}", ToastType.Info, true);
                        GameLogPanel.Instance.LogTaskEvent($"Created repair task for damaged vehicle: {vehicle.GetVehicleName()}");
                    }
                }
            }
        }
    }

    /// <summary>
    /// Check if a vehicle already has an active repair task
    /// </summary>
    bool HasVehicleRepairTask(Vehicle vehicle)
    {
        foreach (GameTask task in activeTasks)
        {
            if (task.taskTitle.Contains("Vehicle Repair") &&
                task.description.Contains(vehicle.GetVehicleName()))
            {
                return true;
            }
        }

        return false;
    }

    void OnDeliveryTaskCompleted(DeliveryTask deliveryTask)
    {
        // Search active tasks first
        GameTask parentTask = activeTasks.FirstOrDefault(t =>
            t.linkedDeliveryTaskIds != null &&
            t.linkedDeliveryTaskIds.Contains(deliveryTask.taskId));

        // Fall back to completed tasks — delivery finished after task expired/was completed early
        bool wasAlreadyCompleted = false;
        if (parentTask == null)
        {
            parentTask = completedTasks.FirstOrDefault(t =>
                t.linkedDeliveryTaskIds != null &&
                t.linkedDeliveryTaskIds.Contains(deliveryTask.taskId));
            wasAlreadyCompleted = parentTask != null;
        }

        if (parentTask == null)
        {
            if (showDebugInfo)
                Debug.LogWarning($"[TaskSystem] No parent task found for delivery {deliveryTask.taskId} — ignoring");
            return;
        }

        if (showDebugInfo)
            Debug.Log($"[TaskSystem] Delivery {deliveryTask.taskId} completed for task '{parentTask.taskTitle}'" +
                    (wasAlreadyCompleted ? " (task was already closed)" : ""));

        // People-based fulfillment (B2/D4): a completed population delivery housed deliveryTask.quantity
        // people — credit it to the parent task even if the task was already closed (late delivery still
        // physically relocated people; RecordTaskResolution already ran, so also credit the tracker directly).
        // Credit what LANDED (Vehicle.UnloadCargo sets deliveredQuantity), never the nominal load:
        // cargo that did not fit went back to the source (BUG_REPORTS B1).
        int landed = deliveryTask.deliveredQuantity;
        if (deliveryTask.cargoType == ResourceType.Population && landed > 0)
        {
            parentTask.deliveredQuantity += landed;
            if (wasAlreadyCompleted)
                RewardMetricsTracker.Instance?.AddLateDelivery(parentTask, landed);
        }

        // If the parent task is still in progress, check if all its deliveries are done
        if (!wasAlreadyCompleted && parentTask.status == TaskStatus.InProgress)
        {
            bool allDone = AreAllLinkedDeliveriesComplete(parentTask);
            if (allDone)
                CompleteTask(parentTask);
            // else: still waiting on other deliveries — do nothing
        }

        // If the task was already closed (expired/completed early), the physical resource
        // transfer already happened on the Vehicle layer — just log it and move on.
        if (wasAlreadyCompleted)
        {
            GameLogPanel.Instance?.LogTaskEvent(
                $"Late delivery {deliveryTask.taskId} arrived for closed task '{parentTask.taskTitle}'");

            // Fix 2a: a food delivery that lands after its task closed UNFULFILLED still fed people —
            // credit it retroactively. Population (lodging) already gets this via deliveredQuantity +
            // AddLateDelivery above; food had no late-credit path, so a delivery completing after the
            // task's short window expired was silently lost. Gate on: FoodPacks cargo, all linked
            // deliveries now done (fires once, on the last one), and the task closed unfulfilled
            // (Incomplete/Expired) — NOT Completed, so this can never double-credit a task that Fix 1
            // already completed on time (which sets status Completed).
            if (deliveryTask.cargoType == ResourceType.FoodPacks
                && (parentTask.status == TaskStatus.Incomplete || parentTask.status == TaskStatus.Expired)
                && AreAllLinkedDeliveriesComplete(parentTask))
            {
                RewardMetricsTracker.Instance?.AddLateFoodTask(parentTask);
                if (showDebugInfo)
                    Debug.Log($"[TaskSystem] Late food delivery credited for closed task '{parentTask.taskTitle}'");
            }
        }
    }

    /// <summary>
    /// A lodging task replaced by an emergency task for the same facility. It is closed properly
    /// (status, completedTasks, OnTaskExpired) so its linked deliveries and the UI see it end. Its
    /// demand is not recorded -- the emergency task now carries this facility's demand -- and no
    /// penalty applies (BUG_REPORTS A5).
    /// </summary>
    void SupersedeTask(GameTask stale)
    {
        // The stale task's "requested" count was already recorded permanently when IT was
        // created (TaskSystem.CreateTaskFromData) — undo exactly that amount now, since the
        // caller is about to create a replacement task for the same facility that will record
        // its own, and the population being evacuated hasn't changed between the two (neither
        // task has executed yet). Without this, one facility's demand would be counted twice for
        // what only one relocation will ever satisfy. Read from the same choice the original
        // recording used, not a fresh live re-resolve, so this always undoes the exact amount
        // that was added, not whatever the population happens to be right now.
        if (stale.taskTag == TaskTag.Lodging)
        {
            int requested = stale.agentChoices?.FirstOrDefault(c => c.deliveryCargoType == ResourceType.Population)?.deliveryQuantity ?? 0;
            DailyReportData.Instance?.ReverseLodgingRequested(requested);
        }

        stale.status = TaskStatus.Expired;
        activeTasks.Remove(stale);
        completedTasks.Add(stale);
        OnTaskExpired?.Invoke(stale);
    }

    /// <summary>The active or closed task that owns this delivery, or null.</summary>
    public GameTask FindTaskLinkedToDelivery(int deliveryTaskId)
    {
        return activeTasks.Concat(completedTasks).FirstOrDefault(t =>
            t.linkedDeliveryTaskIds != null && t.linkedDeliveryTaskIds.Contains(deliveryTaskId));
    }

    /// <summary>
    /// A linked delivery ended without landing cargo (empty source, cancel, flood). Unlink it; if
    /// nothing else is in flight the parent either completes on what earlier trips landed or fails.
    /// </summary>
    void OnDeliveryTaskCancelled(DeliveryTask deliveryTask, string reason)
    {
        GameTask parentTask = activeTasks.FirstOrDefault(t =>
            t.linkedDeliveryTaskIds != null &&
            t.linkedDeliveryTaskIds.Contains(deliveryTask.taskId));
        if (parentTask == null) return;
        parentTask.linkedDeliveryTaskIds.Remove(deliveryTask.taskId);
        if (showDebugInfo)
            Debug.Log($"[TaskSystem] Delivery {deliveryTask.taskId} cancelled ({reason}) for task '{parentTask.taskTitle}'");
        if (parentTask.status != TaskStatus.InProgress) return;
        if (parentTask.linkedDeliveryTaskIds.Count == 0)
        {
            if (parentTask.deliveredQuantity > 0)
                CompleteTask(parentTask);   // earlier trips landed people; resolution credits min(delivered, demand)
            else
                HandleDeliveryFailure(parentTask, $"Delivery cancelled: {reason}");
        }
        else if (AreAllLinkedDeliveriesComplete(parentTask))
        {
            CompleteTask(parentTask);
        }
    }

    bool AreAllLinkedDeliveriesComplete(GameTask task)
    {
        if (task.linkedDeliveryTaskIds == null || task.linkedDeliveryTaskIds.Count == 0)
            return true;

        DeliverySystem ds = DeliverySystem.Instance;
        if (ds == null) return false;

        var completed = ds.GetCompletedTasks();
        return task.linkedDeliveryTaskIds.All(id => completed.Any(d => d.taskId == id));
    }

    public void HandleDeliveryFailure(GameTask task, string reason = "")
    {
        if (task == null)
        {
            if (showDebugInfo)
                Debug.LogWarning("HandleDeliveryFailure called with null task - skipping");
            GameLogPanel.Instance.LogError("HandleDeliveryFailure called with null task - skipping");
            return;
        }

        if (task.status == TaskStatus.InProgress)
        {
            task.status = TaskStatus.Incomplete;
            activeTasks.Remove(task);
            completedTasks.Add(task);

            // The demand this task carried is resolved (unfulfilled) -- it must be counted, not dropped.
            RewardMetricsTracker.Instance?.RecordTaskResolution(task, fulfilled: false);

            // Delivery-failure satisfaction penalty disabled game-wide (main-bugfixes
            // aa423cad) -- this is the single shared path every delivery failure
            // (flood-blocked vehicle, overnight food cancellation, ...) goes through, so
            // disabling it here covers all of them. deliveryFailureSatisfactionPenalty is
            // left intact on GameTask/TaskData so it can be restored by re-enabling this.
            //
            // if (SatisfactionAndBudget.Instance != null && task.deliveryFailureSatisfactionPenalty > 0)
            // {
            //     SatisfactionAndBudget.Instance.RemoveSatisfaction(task.deliveryFailureSatisfactionPenalty, $"Delivery Failure Penalty from [{task.taskTitle}]");
            // }

            OnTaskCompleted?.Invoke(task);

            if (showDebugInfo)
                Debug.Log($"Task marked incomplete due to delivery failure: {task.taskTitle}");
            GameLogPanel.Instance.LogTaskEvent($"Task marked incomplete due to delivery failure: {task.taskTitle}");

            // Show task result popup with delivery failure reason
            if (TaskResultManager.Instance != null && (task.taskType != TaskType.Alert) && (task.taskType != TaskType.Other))
            {
                if (string.IsNullOrEmpty(reason))
                    reason = $"Delivery failed for task: {task.taskTitle}.";
                TaskResultManager.Instance.ShowTaskResult(task, reason);
            }
        }
    }

    /// <summary>
    /// Fires after every round transition. Only acts when the round that just ended was the
    /// last one of the day (GlobalClock.isWaitingForReport becomes true) — i.e. the moment the
    /// "Proceed" button turns into "End Today". Food spoils overnight, so any delivery still
    /// queued or in transit at that point can never arrive and is cancelled outright.
    /// </summary>
    void OnSimulationEndedCheckDayComplete()
    {
        if (GlobalClock.Instance != null && GlobalClock.Instance.isWaitingForReport)
        {
            CancelIncompleteFoodDeliveries();
        }
    }

    void CancelIncompleteFoodDeliveries()
    {
        DeliverySystem ds = DeliverySystem.Instance;
        if (ds == null) return;

        // A delivery whose cargo has already landed (Vehicle.UnloadCargo sets deliveredQuantity
        // before its unload wait finishes) is not "incomplete": the round can end inside that
        // window, and cancelling it would fail the parent task for food that was delivered (B38).
        var incompleteFoodDeliveries = ds.GetPendingTasks()
            .Concat(ds.GetActiveTasks())
            .Where(t => t.cargoType == ResourceType.FoodPacks && t.deliveredQuantity <= 0)
            .ToList();

        foreach (DeliveryTask delivery in incompleteFoodDeliveries)
        {
            ds.CancelDeliveryTask(delivery.taskId);

            GameTask parentTask = activeTasks.FirstOrDefault(t =>
                t.linkedDeliveryTaskIds != null && t.linkedDeliveryTaskIds.Contains(delivery.taskId));

            if (parentTask != null)
            {
                string reason = $"The day ended before this delivery could arrive — {delivery.quantity} meals from " +
                    $"{delivery.sourceBuilding?.name ?? "the source"} to {delivery.destinationBuilding?.name ?? "the destination"} " +
                    "were not delivered in time and the request has failed. Food cannot be delivered overnight.";
                HandleDeliveryFailure(parentTask, reason);
            }

            if (showDebugInfo)
                Debug.Log($"[TaskSystem] Cancelled incomplete food delivery {delivery.taskId} at end of day ({delivery.quantity} meals {delivery.sourceBuilding?.name} -> {delivery.destinationBuilding?.name})");
            GameLogPanel.Instance?.LogTaskEvent($"Cancelled incomplete food delivery {delivery.taskId} at end of day ({delivery.quantity} meals {delivery.sourceBuilding?.name} -> {delivery.destinationBuilding?.name})");
        }
    }

    void OnDestroy()
    {
        // OnRoundEnd is STATIC: it outlives this component, the scene, and GlobalClock itself.
        // Without this, a destroyed TaskSystem keeps sweeping its OLD activeTasks every round —
        // and because RewardMetricsTracker survives a gym reset, a task from the previous
        // episode can credit reward to the current one. The NREs are swallowed by
        // SafeInvokeStatic, so nothing surfaces.
        GlobalClock.OnRoundEnd -= SweepStalePopulationTasks;
        if (GlobalClock.Instance != null)
        {
            GlobalClock.Instance.OnTimeSegmentChanged -= OnRoundChanged;
            GlobalClock.Instance.OnSimulationEnded -= OnSimulationEndedCheckDayComplete;
        }
    }

    void OnRoundChanged(int newSegment)
    {
        Debug.Log($"OnRoundChanged called in Task System: segment {newSegment}, auto generation: {enableAutoTaskGeneration}. (We skip generation when newSegment == 3)");
        if (enableAutoTaskGeneration && newSegment != 3)
        {
            Debug.Log("Attempting to generate tasks from database...");
            GenerateTasksFromDatabase();
        }

        // (Background auto-housing removed: the agent/player must make every relocation decision
        // itself. GeneratePopulationTransportTasks is no longer invoked from the round loop.)
    }

    static bool IsExternalRelationContact(TaskData taskData) =>
        taskData.taskOfficer == TaskOfficer.ExternalRelationship && taskData.taskId != "Budget_Allocation";

    /// <summary>
    /// initialDailyBudgetAdditions -> the Daily Budget Allocation task (BUG_REPORTS B35). Applied to the
    /// task instance's own copies, never to the ScriptableObject.
    /// </summary>
    void ApplyConfiguredAllocation(GameTask task, TaskData taskData)
    {
        return;
#pragma warning disable 0162
        if (taskData.taskId != "Budget_Allocation" || GameDataManager.Instance == null) return;
        int amount = GameDataManager.Instance.InitialDailyBudgetAddition;
        if (amount <= 0) return;
        string shown = "$" + amount.ToString("N0", System.Globalization.CultureInfo.InvariantCulture);
        foreach (var impact in task.impacts)
            if (impact.impactType == ImpactType.Budget) impact.value = amount;
        foreach (var choice in task.agentChoices)
        {
            bool budgetChoice = false;
            foreach (var impact in choice.choiceImpacts)
                if (impact.impactType == ImpactType.Budget) { impact.value = amount; budgetChoice = true; }
            if (budgetChoice) choice.choiceText = $"Receive {shown} Budget";
        }
        foreach (var message in task.agentMessages)
            if (!string.IsNullOrEmpty(message.messageText))
                message.messageText = System.Text.RegularExpressions.Regex.Replace(
                    message.messageText, @"\$[\d,]+", shown.Replace("$", "$$"));
#pragma warning restore 0162
    }

    /// <summary>Start-of-day generation pass (was the segment-0 event before the A1 clock fix).
    /// Round triggers with targetRound 0 are evaluated here and only here.</summary>
    void OnDayStarted(int day)
    {
        if (enableAutoTaskGeneration)
        {
            Debug.Log($"OnDayStarted called in Task System: day {day}; generating tasks from database...");
            GenerateTasksFromDatabase();
        }
    }

    void GenerateTasksFromDatabase()
    {
        if (taskDatabase == null)
        {
            Debug.LogError("TaskDatabase is null! Cannot generate tasks.");
            GameLogPanel.Instance.LogError("TaskDatabase is null! Cannot generate tasks.");
            return;
        }

        Debug.Log("Checking for triggered tasks per facility...");

        // WHEN generation runs, relative to the round's deliveries. The port creates tasks
        // before its delivery tick; Unity re-requests a relocation inside the round its
        // predecessor delivered. Moving the port's creation after the tick took two exact
        // traces to zero, so the ordering is not the simple one -- this makes Unity's
        // actual position observable instead of inferred.
        SnapshotDebug.MarkContext("gen:pass", "{\"active\":" + activeTasks.Count + "}");

        // Get tasks with their specific facilities
        List<(TaskData taskData, MonoBehaviour facility)> triggeredTasksWithFacilities =
            taskDatabase.CheckTriggeredTasksPerFacility();

        Debug.Log($"Found {triggeredTasksWithFacilities.Count} triggered task-facility combinations");

        // Elapsed rounds so far (the spacing gate below compares against this). It used to be
        // lastDay * roundsPerDay, a constant, which let exactly one global emergency fire per game.
        int currentRound = GlobalClock.Instance != null
            ? (GlobalClock.Instance.GetCurrentDay() - 1) * GlobalClock.Instance.roundsPerDay + GlobalClock.Instance.GetCurrentTimeSegment()
            : 0;
        int dynamicInterval = CalculateEmergencyInterval();

        foreach (var (taskData, facility) in triggeredTasksWithFacilities)
        {
            if (taskData == null)
            {
                Debug.LogWarning("Found null TaskData in triggered results");
                GameLogPanel.Instance.LogError("Found null TaskData in triggered results");
                continue;
            }

            if (taskData.taskType == TaskType.Emergency)
            {
                // Gate 1: Total Game Limit
                if (currEmergencyTaskCount >= numEmergencyTasks)
                {
                    if (showDebugInfo) Debug.Log($"[Limit] Skipping {taskData.taskTitle}: Max emergencies reached.");
                    continue;
                }

                // Gate 2: Dynamic Round Spacing (Anti-Frontload)
                if (currentRound < lastEmergencyTaskRound + dynamicInterval)
                {
                    if (showDebugInfo) Debug.Log($"[Spacing] Skipping {taskData.taskTitle}: Too soon since last emergency.");
                    continue;
                }
            }

            // PARITY BUILD (ledger D6): the external-relation CAP is removed. Upstream has no
            // equivalent -- its own scheme (ApplyInitExternalRelationFrequency, which splits the
            // frequency into two day-intervals) never runs, because budgetAdvisoryER and
            // budgetEmergencyER are null in every scene that ships. So upstream places no limit
            // on external-relation contacts at all, and a cap here would suppress task
            // generation this build is supposed to match -- changing task counts, and with them
            // the number of draws taken from the shared Random stream.

            // Handle alert tasks (global check for duplicates)
            if (taskData.taskType == TaskType.Alert)
            {
                if (shownAlertIds.Contains(taskData.taskId))
                {
                    Debug.Log($"Alert {taskData.taskTitle} already shown, skipping");
                    continue;
                }
                else
                {
                    shownAlertIds.Add(taskData.taskId);
                }
            }

            // For global tasks (facility is null)
            if (facility == null)
            {
                // Check if global task already exists to avoid duplicates
                if (activeTasks.Any(t => t.taskTitle == taskData.taskTitle && t.isGlobalTask))
                {
                    Debug.Log($"Global task {taskData.taskTitle} already exists, skipping");
                    continue;
                }

                Debug.Log($"Creating global task: {taskData.taskTitle}");
                GameTask newTask = CreateTaskFromDatabase(taskData);
                if (newTask != null && IsExternalRelationContact(taskData))
                    currExternalRelationCount++;
                if (newTask != null && newTask.taskType == TaskType.Emergency)
                {
                    currEmergencyTaskCount++;
                    lastEmergencyTaskRound = currentRound;
                }
            }
            else
            {
                // For facility-specific tasks
                string facilityName = facility.name;

                // Check if task already exists for this specific facility
                if (activeTasks.Any(t => t.taskTitle == taskData.taskTitle && t.affectedFacility == facilityName))
                {
                    Debug.Log($"Task {taskData.taskTitle} already exists for {facilityName}, skipping");
                    GameLogPanel.Instance.LogTaskEvent($"Task {taskData.taskTitle} already exists for {facilityName}, skipping");
                    continue;
                }

                // Per-facility lodging dedup: only one lodging task per facility at a time.
                // Emergency tasks take priority — they evict any existing non-emergency lodging task.
                if (taskData.taskTag == TaskTag.Lodging)
                {
                    var existingLodging = activeTasks
                        .Where(t => t.taskTag == TaskTag.Lodging && t.affectedFacility == facilityName)
                        .ToList();

                    if (existingLodging.Count > 0)
                    {
                        if (taskData.taskType == TaskType.Emergency)
                        {
                            // Evict non-emergency lodging tasks to make room for the emergency one
                            foreach (var stale in existingLodging.Where(t => t.taskType != TaskType.Emergency))
                            {
                                SupersedeTask(stale);
                                Debug.Log($"Emergency lodging supersedes existing task for {facilityName} — removed '{stale.taskTitle}'");
                                GameLogPanel.Instance.LogTaskEvent($"Emergency lodging supersedes '{stale.taskTitle}' for {facilityName}");
                            }
                            // If an emergency lodging task already exists, still skip
                            if (activeTasks.Any(t => t.taskTag == TaskTag.Lodging && t.affectedFacility == facilityName))
                            {
                                Debug.Log($"Emergency lodging already active for {facilityName} — skipping {taskData.taskTitle}");
                                continue;
                            }
                        }
                        else
                        {
                            Debug.Log($"Lodging task already active for {facilityName} — skipping {taskData.taskTitle}");
                            GameLogPanel.Instance.LogTaskEvent($"Lodging task already active for {facilityName} — skipping {taskData.taskTitle}");
                            continue;
                        }
                    }
                }

                Debug.Log($"Creating task: {taskData.taskTitle} for facility: {facilityName}");
                GameTask createdForFacility = CreateTaskFromDatabase(taskData, facility);
                if (createdForFacility != null && createdForFacility.taskType == TaskType.Emergency)
                {
                    // Facility emergencies count toward the cap and the spacing like global ones.
                    currEmergencyTaskCount++;
                    lastEmergencyTaskRound = currentRound;
                }
            }
        }
    }



    public GameTask CreateTaskFromDatabase(TaskData taskData)
    {
        if (taskData == null)
        {
            Debug.LogError("TaskData is null in CreateTaskFromDatabase");
            GameLogPanel.Instance.LogError("TaskData is null in CreateTaskFromDatabase");
            return null;
        }

        // Find suitable facility that triggered the task
        MonoBehaviour triggeringFacility = taskDatabase.FindSuitableFacility(taskData);
        string facilityName = triggeringFacility?.name ?? taskData.targetFacilityType.ToString();
        string displayName = triggeringFacility is PrebuiltBuilding pb ? pb.GetBuildingName() :
                             triggeringFacility is Building bld ? bld.GetDisplayName() : facilityName;

        GameTask newTask = CreateTaskFromData(taskData);
        if (newTask == null)
        {
            if (showDebugInfo)
                Debug.LogWarning($"Failed to create task from database: {taskData.taskTitle} - insufficient resources or other validation failure");
            return null;
        }

        newTask.affectedFacility = facilityName;
        newTask.facilityDisplayName = displayName;

        if (showDebugInfo)
            Debug.Log($"Generated task from database: {taskData.taskId} for facility {facilityName}");

        return newTask;
    }

    // Enhanced facility finding methods
    MonoBehaviour FindNearestBuilding(BuildingType buildingType, Vector3? referencePosition,
                                ResourceType cargoType, bool isSource)
    {
        Debug.Log($"=== FIND NEAREST BUILDING DEBUG ===");
        Debug.Log($"Looking for: {buildingType}, Cargo: {cargoType}, IsSource: {isSource}");

        Building[] buildings = FindObjectsOfType<Building>().Where(b =>
            b.GetBuildingType() == buildingType && b.IsOperational()).ToArray();

        Debug.Log($"Found {buildings.Length} operational {buildingType} buildings");

        Building bestBuilding = null;
        float closestDistance = float.MaxValue;

        foreach (Building building in buildings)
        {
            Debug.Log($"Checking building: {building.name}");

            // Check if building can provide/accept the cargo
            bool canHandle = CanBuildingHandleCargo(building, cargoType, isSource);
            Debug.Log($"  Can handle cargo: {canHandle}");

            if (!canHandle)
                continue;

            if (referencePosition.HasValue)
            {
                float distance = Vector3.Distance(building.transform.position, referencePosition.Value);
                Debug.Log($"  Distance: {distance}");
                if (distance < closestDistance)
                {
                    closestDistance = distance;
                    bestBuilding = building;
                    Debug.Log($"  New best building: {building.name}");
                }
            }
            else
            {
                Debug.Log($"  No reference position, returning first suitable: {building.name}");
                return building;
            }
        }

        Debug.Log($"Final result: {bestBuilding?.name}");
        return bestBuilding;
    }

    MonoBehaviour FindNearestPrebuiltBuilding(PrebuiltBuildingType prebuiltType, Vector3? referencePosition,
                                            ResourceType cargoType, bool isSource)
    {
        PrebuiltBuilding[] prebuilts = FindObjectsOfType<PrebuiltBuilding>().Where(pb =>
            pb.GetPrebuiltType() == prebuiltType).ToArray();

        PrebuiltBuilding bestPrebuilt = null;
        float closestDistance = float.MaxValue;

        foreach (PrebuiltBuilding prebuilt in prebuilts)
        {
            // Check if prebuilt can provide/accept the cargo
            if (!CanPrebuiltHandleCargo(prebuilt, cargoType, isSource))
                continue;

            if (referencePosition.HasValue)
            {
                float distance = Vector3.Distance(prebuilt.transform.position, referencePosition.Value);
                if (distance < closestDistance)
                {
                    closestDistance = distance;
                    bestPrebuilt = prebuilt;
                }
            }
            else
            {
                return prebuilt; // Return first suitable if no reference position
            }
        }

        return bestPrebuilt;
    }

    bool CanBuildingHandleCargo(Building building, ResourceType cargoType, bool isSource)
    {
        Debug.Log($"=== CAN HANDLE CARGO DEBUG ===");
        Debug.Log($"Building: {building.name}, Cargo: {cargoType}, IsSource: {isSource}");

        BuildingResourceStorage storage = building.GetComponent<BuildingResourceStorage>();
        if (storage == null)
        {
            Debug.Log($"❌ No BuildingResourceStorage component on {building.name}");
            return false;
        }

        if (isSource)
        {
            int available = storage.GetResourceAmount(cargoType);
            Debug.Log($"📦 {building.name} has {available} {cargoType} available (need > 0)");
            return available > 0;
        }
        else
        {
            int space = storage.GetAvailableSpace(cargoType);
            int capacity = storage.GetResourceCapacity(cargoType);
            int current = storage.GetResourceAmount(cargoType);
            Debug.Log($"🏠 {building.name} space check: Current={current}, Capacity={capacity}, Available={space} (need > 0)");
            return space > 0;
        }
    }

    bool CanPrebuiltHandleCargo(PrebuiltBuilding prebuilt, ResourceType cargoType, bool isSource)
    {
        if (cargoType == ResourceType.Population)
        {
            if (isSource)
            {
                return prebuilt.GetCurrentPopulation() > 0;
            }
            else
            {
                return prebuilt.CanAcceptPopulation(1);
            }
        }

        // For other resource types, check storage
        BuildingResourceStorage storage = prebuilt.GetResourceStorage();
        if (storage == null) return false;

        if (isSource)
        {
            return storage.GetResourceAmount(cargoType) > 0;
        }
        else
        {
            return storage.GetAvailableSpace(cargoType) > 0;
        }
    }

    // Improved auto-find methods
    MonoBehaviour FindBestDeliverySource(ResourceType cargoType, Vector3? referencePosition)
    {
        switch (cargoType)
        {
            case ResourceType.FoodPacks:
                return FindNearestBuilding(BuildingType.Kitchen, referencePosition, cargoType, true);

            case ResourceType.Population:
                // Prefer communities, then shelters with people
                MonoBehaviour communitySource = FindNearestPrebuiltBuilding(PrebuiltBuildingType.Community,
                                                                        referencePosition, cargoType, true);
                if (communitySource != null) return communitySource;

                return FindNearestBuilding(BuildingType.Shelter, referencePosition, cargoType, true);

            default:
                return null;
        }
    }

    MonoBehaviour FindBestDeliveryDestination(ResourceType cargoType, Vector3? referencePosition)
    {
        switch (cargoType)
        {
            case ResourceType.FoodPacks:
                return FindNearestBuilding(BuildingType.Shelter, referencePosition, cargoType, false);

            case ResourceType.Population:
                // Prefer shelters, then motels
                MonoBehaviour shelterDest = FindNearestBuilding(BuildingType.Shelter, referencePosition, cargoType, false);
                if (shelterDest != null) return shelterDest;

                return FindNearestPrebuiltBuilding(PrebuiltBuildingType.Motel, referencePosition, cargoType, false);

            default:
                return null;
        }
    }

    // Helper methods for auto delivery setup
    MonoBehaviour FindDeliverySource(ResourceType cargoType)
    {
        if (cargoType == ResourceType.FoodPacks)
        {
            // Find kitchen with food
            Building[] kitchens = FindObjectsOfType<Building>().Where(b =>
                b.GetBuildingType() == BuildingType.Kitchen && b.IsOperational()).ToArray();

            foreach (Building kitchen in kitchens)
            {
                BuildingResourceStorage storage = kitchen.GetComponent<BuildingResourceStorage>();
                if (storage != null && storage.GetResourceAmount(ResourceType.FoodPacks) > 0)
                    return kitchen;
            }
        }
        else if (cargoType == ResourceType.Population)
        {
            // Find community with people
            PrebuiltBuilding[] communities = FindObjectsOfType<PrebuiltBuilding>().Where(pb =>
                pb.GetPrebuiltType() == PrebuiltBuildingType.Community).ToArray();

            foreach (PrebuiltBuilding community in communities)
            {
                if (community.GetCurrentPopulation() > 0)
                    return community;
            }
        }

        return null;
    }

    MonoBehaviour FindDeliveryDestination(ResourceType cargoType)
    {
        if (cargoType == ResourceType.FoodPacks)
        {
            // Find shelter with space
            Building[] shelters = FindObjectsOfType<Building>().Where(b =>
                b.GetBuildingType() == BuildingType.Shelter && b.IsOperational()).ToArray();

            foreach (Building shelter in shelters)
            {
                BuildingResourceStorage storage = shelter.GetComponent<BuildingResourceStorage>();
                if (storage != null && storage.GetAvailableSpace(ResourceType.FoodPacks) > 0)
                    return shelter;
            }
        }
        else if (cargoType == ResourceType.Population)
        {
            // Find shelter with space, then motel
            Building[] shelters = FindObjectsOfType<Building>().Where(b =>
                b.GetBuildingType() == BuildingType.Shelter && b.IsOperational()).ToArray();

            foreach (Building shelter in shelters)
            {
                BuildingResourceStorage storage = shelter.GetComponent<BuildingResourceStorage>();
                if (storage != null && storage.GetAvailableSpace(ResourceType.Population) > 0)
                    return shelter;
            }

            // Fallback to motel
            PrebuiltBuilding[] motels = FindObjectsOfType<PrebuiltBuilding>().Where(pb =>
                pb.GetPrebuiltType() == PrebuiltBuildingType.Motel).ToArray();

            foreach (PrebuiltBuilding motel in motels)
            {
                if (motel.CanAcceptPopulation(1))
                    return motel;
            }
        }

        return null;
    }

    public GameTask CreateTask(string title, TaskType type, string facility, string description)
    {
        GameTask newTask = new GameTask(nextTaskId++, title, type, facility);
        newTask.description = description;
        newTask.taskImage = defaultTaskImage;

        // Set default timing based on task type
        switch (type)
        {
            case TaskType.Emergency:
                newTask.roundsRemaining = 1;
                newTask.hasRealTimeLimit = false;
                break;
            case TaskType.Demand:
                newTask.roundsRemaining = 2;
                newTask.hasRealTimeLimit = false;
                break;
            case TaskType.Advisory:
                newTask.roundsRemaining = 3;
                newTask.hasRealTimeLimit = false;
                break;
            case TaskType.Alert:
                newTask.roundsRemaining = 2;
                newTask.hasRealTimeLimit = false;
                break;
        }

        // Paired with task:resolved. The port resolves one lodging task where Unity resolves
        // two, and both agree on what was delivered -- so the difference is WHEN Unity gives
        // up on a task, which is creation round plus roundsRemaining. This makes the
        // lifetime readable instead of inferred.
        SnapshotDebug.MarkContext("task:created", "{\"id\":" + newTask.taskId
            + ",\"title\":\"" + newTask.taskTitle
            + "\",\"rounds\":" + newTask.roundsRemaining
            + ",\"type\":\"" + type + "\"}");
        activeTasks.Add(newTask);
        OnTaskCreated?.Invoke(newTask);

        if (showDebugInfo)
            Debug.Log($"Created task: {title} ({type}) for {facility}");
        GameLogPanel.Instance.LogTaskEvent($"Created task: {title} ({type}) for {facility}");
        //ToastManager.ShowToast($"New Task: {title} ({type})", ToastType.Info, true);

        return newTask;
    }

    public void CompleteTask(GameTask task)
    {
        if (activeTasks.Contains(task))
        {
            task.status = TaskStatus.Completed;
            activeTasks.Remove(task);
            completedTasks.Add(task);

            RewardMetricsTracker.Instance?.RecordTaskResolution(task, fulfilled: true);
            OnTaskCompleted?.Invoke(task);

            if (taskCenterUI != null && taskCenterUI.taskCenterPanel.activeInHierarchy)
            {
                taskCenterUI.RefreshTaskList();
            }

            if (showDebugInfo)
                Debug.Log($"Completed task: {task.taskTitle}");
            GameLogPanel.Instance.LogTaskEvent($"Completed task: {task.taskTitle}");
            // ToastManager.ShowToast($"Completed task: {task.taskTitle}", ToastType.Success, true);

            // Show task result popup. Multi-agent recommendation tasks (those that
            // carry a multiAgentProposal — the choices-agent flow) are silent on
            // completion; the conversation panel is their UI surface.
            if (TaskResultManager.Instance != null
                && task.taskType != TaskType.Alert
                && task.taskType != TaskType.Other
                && task.multiAgentProposal == null)
            {
                TaskResultManager.Instance.ShowTaskResult(task);
            }

            // This decision may have just drained the facility another task depends on (e.g. a
            // shelter relocation confirmed here can empty a shelter a food/casework request is
            // still waiting on). Don't wait for the player to happen to open that other task, or
            // for the next round-end sweep — check everyone else right now.
            SweepStalePopulationTasks();
        }
    }

    /// <summary>
    /// Auto-resolves an active task whose remaining choices depend on clients being present at a
    /// facility that's now empty — relocated away or fed by a different task earlier in the same
    /// round (e.g. a shelter relocation task moved the same clients away before a pending casework
    /// task could act on them). Left alone, the task's choice would fail validation forever, or
    /// worse, pass validation and only fail at execution with a misleading error — this resolves
    /// it immediately as Completed with an explanatory reason instead, since there was nothing
    /// left for the player to do and it isn't a result of anything they did wrong.
    /// </summary>
    public void ResolveTaskClientsAlreadyRelocated(GameTask task, string reason = null)
    {
        if (task == null || !activeTasks.Contains(task)) return;

        task.status = TaskStatus.Completed;
        activeTasks.Remove(task);
        completedTasks.Add(task);

        OnTaskCompleted?.Invoke(task);

        if (taskCenterUI != null && taskCenterUI.taskCenterPanel.activeInHierarchy)
        {
            taskCenterUI.RefreshTaskList();
        }

        if (reason == null)
        {
            string facilityLabel = !string.IsNullOrEmpty(task.facilityDisplayName) ? task.facilityDisplayName : task.affectedFacility;
            reason = $"This task has been automatically canceled — there are no longer any people at {facilityLabel} to act on. They were already relocated elsewhere before this task could be resolved.";
        }

        if (showDebugInfo)
            Debug.Log($"Auto-resolved task (clients already relocated): {task.taskTitle}");
        int autoResolvedSeq = GameLogPanel.Instance?.LogSystemEvent("TaskAutoResolved",
            new JsonObj().Add("task_id", task.stableTaskId),
            new JsonObj().Add("reason", reason)) ?? -1;
        GameLogPanel.Instance.LogTaskEvent($"Auto-resolved task '{task.taskTitle}': {reason}", autoResolvedSeq, task.stableTaskId);

        if (TaskResultManager.Instance != null && (task.taskType != TaskType.Alert) && (task.taskType != TaskType.Other))
        {
            TaskResultManager.Instance.ShowTaskResult(task, reason);
        }
    }

    /// <summary>
    /// Runs once per round (GlobalClock.OnRoundEnd) as a safety net over every active task — see
    /// RefreshTaskAgainstLiveState for what it actually checks/fixes per task.
    ///
    /// The per-round cadence deliberately doesn't care HOW a facility emptied out — relocated by
    /// another task, left naturally (ClientStayTracker.TriggerNonCaseworkDeparture removes
    /// population directly, with no event this system could hook), flood damage, etc. An earlier
    /// version tried hooking every population-draining code path individually and missed cases
    /// like that; checking actual state instead can't miss a path that hasn't been found yet.
    /// TaskDetailUI additionally calls RefreshTaskAgainstLiveState directly when a task is opened,
    /// so staleness within the same round doesn't have to wait for the next sweep.
    /// </summary>
    void SweepStalePopulationTasks()
    {
        if (activeTasks.Count == 0) return;

        foreach (GameTask task in activeTasks.ToList())
            RefreshTaskAgainstLiveState(task);
    }

    /// <summary>
    /// Re-validates one task's client/food-dependent choices against LIVE facility state. Called
    /// both by the round-end sweep above and by TaskDetailUI.ShowTaskDetail right before a task is
    /// displayed, since a task can go stale — or its displayed numbers can drift from what
    /// execution will actually do — within the same round it's opened, before the next sweep runs.
    ///
    /// Two things can happen, per delivery choice on the task:
    ///  - Population choices: if the facility's population has dropped to zero, there's nothing
    ///    left to relocate — the whole task is auto-resolved via ResolveTaskClientsAlreadyRelocated
    ///    and this returns false. The caller should treat that as "nothing to show." Otherwise,
    ///    populationAmount (what [population_amount] placeholders render) is refreshed to the live
    ///    count, so choice text like "Send N clients..." can't drift from how many will actually
    ///    move once ClientRelocationHandler clamps the request to what's actually there.
    ///  - PopulationBased FoodPacks choices: foodAmount (the [food_amount] placeholder) would
    ///    otherwise stay frozen at whatever the facility needed at task creation, but
    ///    FoodDeliveryHandler.ResolveQuantity always computes the LIVE need at cost/execution time —
    ///    so if population dropped after creation (e.g. residents relocated away mid-round), the
    ///    displayed meal count and the actual cost/delivery could silently disagree. This refreshes
    ///    foodAmount to match, or auto-resolves the task if the live need has dropped to zero.
    ///
    /// Returns true if the task is still valid (whether or not anything needed refreshing).
    /// </summary>
    /// <summary>
    /// The one ledger of which tasks may still be answered, for every actor: the human detail
    /// panel, the officer conversation panel, and the agent/gym path (TaskDetailUI.ResolveChoice).
    /// A task can be answered once: it must still be in activeTasks and still Active. An answered
    /// task is either Completed (off activeTasks) or InProgress (its delivery is under way) — the
    /// latter used to stay answerable, and a stale panel could also re-confirm a completed task,
    /// so the same choice (e.g. +$50,000 Storm Funding) could be booked twice.
    /// </summary>
    public bool CanAnswer(GameTask task, out string reason)
    {
        reason = null;
        if (task == null) { reason = "No task selected."; return false; }
        if (task.taskId == -1) return true;   // router proposal pseudo-task, not in activeTasks
        if (!activeTasks.Contains(task) || task.status == TaskStatus.Completed)
        {
            reason = "This task has already been answered or closed.";
            return false;
        }
        if (task.status == TaskStatus.InProgress)
        {
            reason = "This task has already been answered; its delivery is under way.";
            return false;
        }
        if (task.isExpired || task.status != TaskStatus.Active)
        {
            reason = "This task has expired and can no longer be completed.";
            return false;
        }
        return true;
    }

    public bool RefreshTaskAgainstLiveState(GameTask task)
    {
        if (task == null || !activeTasks.Contains(task) || task.agentChoices == null) return task != null;

        // Once a choice has been confirmed and its delivery dispatched (status InProgress), the
        // task is committed — this method's "is the need/population already gone" checks below are
        // for a task still awaiting a choice (Active), where dropping to zero really does mean
        // there's nothing left to act on. Applied to an already-dispatched delivery instead, they
        // read the SAME live facility state a normal, on-time arrival is busy driving toward zero,
        // and can auto-resolve the task via ResolveTaskClientsAlreadyRelocated ("need already met")
        // while its delivery is still physically in transit — wrongly closing a food request whose
        // vehicle just hasn't landed yet. Population relocation choices never hit this because
        // ClientRelocationHandler.Execute/ExecuteImmediate already call CompleteTask at the moment
        // they're queued, removing the task from activeTasks before the next sweep could see it;
        // food's InProgress window has no such immunity, so give it the same guard explicitly. An
        // in-flight delivery's own success/failure is already handled by OnDeliveryTaskCompleted,
        // HandleDeliveryFailure and the end-of-day CancelIncompleteFoodDeliveries sweep — this
        // method has nothing useful left to check once InProgress.
        if (task.status != TaskStatus.Active) return true;

        MonoBehaviour facility = FindTriggeringFacility(task);
        if (facility == null) return true;

        foreach (AgentChoice choice in task.agentChoices)
        {
            if (!(choice.triggersDelivery || choice.immediateDelivery)) continue;

            if (choice.deliveryCargoType == ResourceType.Population)
            {
                // Casework tasks are about a specific ClientGroup (a subset of the facility's
                // residents — e.g. 100 people at a motel, only 30 of whom actually requested
                // casework), not the facility's total occupancy. ClientStayTracker tracks that
                // group's live headcount via the |CLIENT_GROUP_ID marker GenerateCaseworkTask
                // embeds in the task description; only fall back to total facility population
                // (correct for whole-population tasks like Community_TransportRequest or
                // Shelter_Flood_Damage evacuation) when this task has no such marker at all.
                int? caseworkNeed = ClientStayTracker.Instance?.GetClientsWithCaseworkNeedForTask(task);
                int population = caseworkNeed
                    ?? (ClientRelocationHandler.Instance != null ? ClientRelocationHandler.Instance.GetPopulation(facility) : 0);

                if (population <= 0)
                {
                    // caseworkNeed.HasValue means the facility itself may still hold plenty of
                    // other residents — it's specifically this task's clients who are gone, so say
                    // that rather than the generic "no one left at this facility" wording.
                    string reason = caseworkNeed.HasValue
                        ? "This casework request has been automatically canceled — the clients it was for have already been relocated elsewhere."
                        : null;
                    ResolveTaskClientsAlreadyRelocated(task, reason);
                    return false;
                }

                if (population != task.populationAmount)
                {
                    if (showDebugInfo)
                        Debug.Log($"Refreshed live population for '{task.taskTitle}': {task.populationAmount} -> {population}");
                    task.populationAmount = population;
                }

                // TaskItemUI's task-list "N people" line reads impact.value directly (not
                // populationAmount/[population_amount]) — without this, it keeps showing the
                // creation-time headcount forever, even though the actual relocation always uses
                // live population and populationAmount above is already correct.
                foreach (TaskImpact impact in task.impacts)
                {
                    if (impact.impactType == ImpactType.Clients && impact.value != population)
                        impact.value = population;
                }
            }
            else if (choice.deliveryCargoType == ResourceType.FoodPacks
                     && choice.quantityType == DeliveryQuantityType.PopulationBased)
            {
                BuildingResourceStorage storage = PopulationFoodStorage(facility);
                if (storage == null) continue;

                int liveNeed = storage.GetFoodNeed();
                if (liveNeed <= 0)
                {
                    string facilityLabel = !string.IsNullOrEmpty(task.facilityDisplayName) ? task.facilityDisplayName : task.affectedFacility;
                    ResolveTaskClientsAlreadyRelocated(task,
                        $"This request has been automatically canceled — {facilityLabel}'s food need has already been met and no longer applies.");
                    return false;
                }

                if (liveNeed != task.foodAmount)
                {
                    if (showDebugInfo)
                        Debug.Log($"Refreshed live food need for '{task.taskTitle}': {task.foodAmount} -> {liveNeed}");
                    task.foodAmount = liveNeed;
                }
            }
        }

        return true;
    }

    /// The facility storage whose population-based food need drives [food_amount], or null.
    static BuildingResourceStorage PopulationFoodStorage(MonoBehaviour facility)
    {
        BuildingResourceStorage storage = facility.GetComponent<BuildingResourceStorage>()
            ?? facility.GetComponent<PrebuiltBuilding>()?.GetResourceStorage();
        return storage != null && storage.enablePopulationBasedConsumption ? storage : null;
    }

    /// <summary>
    /// The live food need behind a population-based food task's [food_amount] — what
    /// RefreshTaskAgainstLiveState would set foodAmount to — without its side effects (it may
    /// auto-resolve the task). Null when the task has no population-based food choice.
    /// </summary>
    public int? LiveFoodNeed(GameTask task)
    {
        if (task?.agentChoices == null) return null;
        bool populationFood = task.agentChoices.Exists(c => c.deliveryCargoType == ResourceType.FoodPacks
                                                           && c.quantityType == DeliveryQuantityType.PopulationBased);
        if (!populationFood) return null;
        MonoBehaviour facility = FindTriggeringFacility(task);
        BuildingResourceStorage storage = facility != null ? PopulationFoodStorage(facility) : null;
        return storage?.GetFoodNeed();
    }

    // =========================================================================
    // DELIVERY ↔ TASK LINKING
    // Call these methods when creating deliveries from player choices.
    // Without linking, OnDeliveryTaskCompleted cannot find the parent task.
    // =========================================================================
    
    /// <summary>
    /// Link delivery tasks to their parent GameTask.
    /// Call this AFTER creating deliveries via DeliverySystem.CreateDeliveryTask().
    /// Both linkedDeliveryTaskIds and the internal map are populated.
    /// </summary>
    public void LinkDeliveriesToTask(GameTask parentTask, List<DeliveryTask> deliveries)
    {
        if (parentTask == null || deliveries == null) return;
        
        foreach (var delivery in deliveries)
        {
            parentTask.linkedDeliveryTaskIds.Add(delivery.taskId);
            deliveryToTaskMap[delivery.taskId] = parentTask.taskId;
            
            if (showDebugInfo)
                Debug.Log($"Linked delivery {delivery.taskId} → task '{parentTask.taskTitle}' (taskId={parentTask.taskId})");
        }
    }
    
    /// <summary>
    /// Link a single delivery task to its parent GameTask.
    /// </summary>
    public void LinkDeliveryToTask(GameTask parentTask, DeliveryTask delivery)
    {
        if (parentTask == null || delivery == null) return;
        
        parentTask.linkedDeliveryTaskIds.Add(delivery.taskId);
        deliveryToTaskMap[delivery.taskId] = parentTask.taskId;
        
        if (showDebugInfo)
            Debug.Log($"Linked delivery {delivery.taskId} → task '{parentTask.taskTitle}' (taskId={parentTask.taskId})");
    }
    
    /// <summary>
    /// Convenience: Create deliveries via DeliverySystem AND link them to the parent task in one call.
    /// Returns the created delivery tasks (empty list if creation failed).
    /// </summary>
    public List<DeliveryTask> CreateAndLinkDelivery(GameTask parentTask, MonoBehaviour source, MonoBehaviour destination, ResourceType cargoType, int quantity, int priority = 1)
    {
        DeliverySystem ds = FindObjectOfType<DeliverySystem>();
        if (ds == null)
        {
            Debug.LogError("CreateAndLinkDelivery: DeliverySystem not found!");
            return new List<DeliveryTask>();
        }
        
        List<DeliveryTask> deliveries = ds.CreateDeliveryTask(source, destination, cargoType, quantity, priority);
        LinkDeliveriesToTask(parentTask, deliveries);
        return deliveries;
    }

    public void ExpireTask(GameTask task)
    {
        if (activeTasks.Contains(task))
        {
            task.status = task.taskType == TaskType.Emergency || task.taskType == TaskType.Demand
                ? TaskStatus.Incomplete : TaskStatus.Expired;

            activeTasks.Remove(task);
            completedTasks.Add(task);

            // Apply penalties for incomplete emergency/demand tasks.
            // OPEN DESIGN QUESTION (ledger D22): ApplyTaskPenalties(task) is deliberately not
            // called. Letting an unfulfilled task expire currently costs the player nothing;
            // enabling it costs 1-3 satisfaction per expiry. Which is correct is a design
            // call for the team, not a bug fix, so the behaviour is left as-is.
            if (task.status == TaskStatus.Incomplete)
            {
            }

            RewardMetricsTracker.Instance?.RecordTaskResolution(task, fulfilled: false);
            OnTaskExpired?.Invoke(task);

            if (showDebugInfo)
                Debug.Log($"Expired task: {task.taskTitle} (Status: {task.status})");
            int expiredSeq = GameLogPanel.Instance?.LogSystemEvent("TaskExpired",
                new JsonObj().Add("task_id", task.stableTaskId),
                new JsonObj().Add("status", task.status.ToString())) ?? -1;
            GameLogPanel.Instance.LogTaskEvent($"Expired task: {task.taskTitle} (Status: {task.status})", expiredSeq, task.stableTaskId);
            //ToastManager.ShowToast($"Expired task: {task.taskTitle} (Status: {task.status})", ToastType.Warning, true);

            // Show task result popup
            if (TaskResultManager.Instance != null && (task.taskType != TaskType.Alert) && (task.taskType != TaskType.Other) && (task.taskType != TaskType.Advisory))
            {
                // If the task had choices but the player never acted (status was never set to InProgress),
                // make it explicit that inaction caused the failure.
                bool noActionTaken = task.agentChoices != null && task.agentChoices.Count > 0
                                     && task.status != TaskStatus.InProgress;
                string reason = noActionTaken
                    ? "No action was taken. The task expired before you responded."
                    : "";
                TaskResultManager.Instance.ShowTaskResult(task, reason);
            }
        }
    }

    void ApplyTaskPenalties(GameTask task)
    {
        // Resolve once — task.taskTitle is the raw authored template (e.g.
        // "[facility_name_plain] Flood Damage Relocation"); every message built from it below
        // should show the actual facility name, not the literal placeholder text.
        string resolvedTaskTitle = task.ResolvePlaceholders(task.taskTitle, plainFacilityName: true);

        // Apply penalties based on task impacts
        foreach (TaskImpact impact in task.impacts)
        {
            switch (impact.impactType)
            {
                case ImpactType.Satisfaction:
                    // No flat penalty: an unmet need already lowers the cumulative scoring formula
                    // (its demand stays in the denominator), so satisfaction comes only from there.
                    break;
                case ImpactType.Budget:
                    if (SatisfactionAndBudget.Instance != null)
                        SatisfactionAndBudget.Instance.RemoveBudget(impact.value, $"Task Incomplete Penalty from [{resolvedTaskTitle}]");
                    ToastManager.ShowToast($"Removed budget: {impact.value} from task: {resolvedTaskTitle} due to incomplete task", ToastType.Warning, true);
                    GameLogPanel.Instance.LogTaskEvent($"Removed budget: {impact.value} from task: {resolvedTaskTitle} due to incomplete task");
                    break;
            }
        }

        if (showDebugInfo)
            Debug.Log($"Applied penalties for incomplete task: {task.taskTitle}");
        
    }

    public void IgnoreTask(GameTask task)
    {
        // For advisory tasks, this removes them without penalty
        if (task.taskType == TaskType.Advisory)
        {
            task.status = TaskStatus.Completed;
            activeTasks.Remove(task);
            completedTasks.Add(task);

            if (showDebugInfo)
                Debug.Log($"Ignored advisory task: {task.taskTitle}");
        }
    }

    public void SetTaskInProgress(GameTask task)
    {
        if (activeTasks.Contains(task))
        {
            task.status = TaskStatus.InProgress;

            if (showDebugInfo)
                Debug.Log($"Task set to in progress: {task.taskTitle}");
        }
    }

    public void SetTaskIncomplete(GameTask task)
    {
        if (activeTasks.Contains(task))
        {
            task.status = TaskStatus.Incomplete;
            activeTasks.Remove(task);
            completedTasks.Add(task);

            // Second ApplyTaskPenalties site; see the note in ExpireTask (ledger D22).
            RewardMetricsTracker.Instance?.RecordTaskResolution(task, fulfilled: false);
            OnTaskCompleted?.Invoke(task);

            if (showDebugInfo)
                Debug.Log($"Task marked as incomplete: {task.taskTitle}");
            GameLogPanel.Instance.LogTaskEvent($"Task marked as incomplete: {task.taskTitle}");

            // Show task result popup with incompletion reason
            if (TaskResultManager.Instance != null && (task.taskType != TaskType.Alert) && (task.taskType != TaskType.Other))
            {
                TaskResultManager.Instance.ShowTaskResult(task);
            }
        }
    }

    // Methods for getting filtered task lists
    public List<GameTask> GetTasksByType(TaskType type)
    {
        return activeTasks.Where(t => t.taskType == type).ToList();
    }

    public List<GameTask> GetTasksByStatus(TaskStatus status)
    {
        return completedTasks.Where(t => t.status == status).ToList();
    }

    public List<GameTask> GetAllActiveTasks()
    {
        return new List<GameTask>(activeTasks);
    }

    public List<GameTask> GetAllActiveNonAlertTasks()
    {
        return new List<GameTask>(activeTasks.Where(t => t.taskType != TaskType.Alert));
    }

    public GameTask GetTaskById(int taskId)
    {
        GameTask task = activeTasks.FirstOrDefault(t => t.taskId == taskId);
        if (task == null)
            task = completedTasks.FirstOrDefault(t => t.taskId == taskId);
        return task;
    }

    /// <summary>
    /// Get or create a special task for multi-agent choice proposals.
    /// Uses taskId = -1 and creates one per officer type.
    /// </summary>
    public GameTask GetOrCreateMultiAgentTask(string talkingheadEndpoint, string agentName)
    {
        // Parse talkinghead string to TaskOfficer enum
        TaskOfficer officer = TaskOfficer.DisasterOfficer;
        if (System.Enum.TryParse(talkingheadEndpoint, out TaskOfficer parsed))
        {
            officer = parsed;
        }

        // Look for existing multi-agent task for this officer
        GameTask existingTask = activeTasks.FirstOrDefault(t =>
            t.taskId == -1 && t.taskOfficer == officer);

        if (existingTask != null)
        {
            // Clear previous choices to make room for new proposal
            existingTask.agentMessages.Clear();
            existingTask.agentChoices.Clear();
            existingTask.numericalInputs.Clear();
            return existingTask;
        }

        // Create new multi-agent task
        GameTask newTask = new GameTask(
            id: -1,
            title: $"{agentName} Recommendations",
            type: TaskType.Advisory,
            facility: ""
        );
        newTask.taskOfficer = officer;
        newTask.status = TaskStatus.Active;
        newTask.roundsRemaining = 999; // Never expires
        newTask.description = $"Action recommendations from {agentName}";
        newTask.isGlobalTask = true;

        SnapshotDebug.MarkContext("task:created", "{\"id\":" + newTask.taskId
            + ",\"title\":\"" + newTask.taskTitle
            + "\",\"rounds\":" + newTask.roundsRemaining + "}");
        activeTasks.Add(newTask);
        return newTask;
    }

    public int GetAvailableResourceAmount(MonoBehaviour source, ResourceType resourceType)
    {
        int amount = source.GetComponent<BuildingResourceStorage>()?.GetResourceAmount(resourceType) ?? 0;
        return amount;
    }

    public int CalculateDeliveryQuantity(AgentChoice choice, MonoBehaviour source)
    {
        switch (choice.quantityType)
        {
            case DeliveryQuantityType.Fixed:
                return choice.deliveryQuantity;

            case DeliveryQuantityType.All:
                return GetAvailableResourceAmount(source, choice.deliveryCargoType);

            case DeliveryQuantityType.Percentage:
                int available = GetAvailableResourceAmount(source, choice.deliveryCargoType);
                return Mathf.RoundToInt(available * (choice.deliveryPercentage / 100f));

            default:
                return choice.deliveryQuantity;
        }
    }

    /// <summary>
    /// Full content of a task as displayed to the player — title, description, every agent
    /// message, and every available choice (not just the one eventually selected) with its own
    /// text and reasoning. Logged once at generation (this content doesn't change afterward
    /// except foodAmount/populationAmount, which are live-refreshed display numbers, not part
    /// of the decision itself) so a replay/analysis pass can show exactly what the participant
    /// saw on screen, not just which choiceId they picked.
    /// </summary>
    public static JsonObj BuildTaskContentJson(GameTask task)
    {
        var choices = task.agentChoices.Select(c => new JsonObj()
            .Add("choiceId", c.choiceId)
            .Add("choiceText", c.choiceText)
            .Add("agentReasoning", c.agentReasoning));
        var messages = task.agentMessages.Select(m => new JsonObj().Add("text", m.messageText));
        // Numerical inputs' DEFINITIONS (label/range), not their value — value is set later by
        // the player and belongs on the resolution event (TaskDetailUI's TaskNumericalInput
        // action), not here. Without this, a task like "Assign Workers: X" logged no content at
        // all, since it has no agentChoices — found via the Day 1 cross-check.
        var inputDefs = task.numericalInputs.Select(i => new JsonObj()
            .Add("inputId", i.inputId).Add("label", i.inputLabel)
            .Add("min", i.minValue).Add("max", i.maxValue).Add("step", i.stepSize));
        return new JsonObj()
            .Add("title", task.taskTitle)
            .Add("description", task.description)
            .Add("taskType", task.taskType.ToString())
            .Add("taskTag", task.taskTag.ToString())
            .AddRaw("agentMessages", JsonArray.Of(messages))
            .AddRaw("choices", JsonArray.Of(choices))
            .AddRaw("numericalInputs", JsonArray.Of(inputDefs));
    }

    public GameTask CreateTaskFromData(TaskData taskData, MonoBehaviour facility = null)
    {
        GameTask newTask = new GameTask(nextTaskId++, taskData.taskTitle, taskData.taskType, taskData.targetFacilityType.ToString());
        // The facility that raised the task must be known BEFORE the choice loop below sizes the
        // deliveries; with only the type string, FindTriggeringFacility matched the first building
        // of that type (BUG_REPORTS B9).
        if (facility != null) newTask.affectedFacility = facility.name;

        // Copy basic info
        newTask.stableTaskId = taskData.taskId;
        newTask.description = taskData.description;
        newTask.taskImage = taskData.taskImage;
        newTask.taskOfficer = taskData.taskOfficer;
        newTask.isGlobalTask = taskData.isGlobalTask;
        newTask.taskTag = taskData.taskTag;

        // Copy time settings
        newTask.roundsRemaining = taskData.roundsRemaining;
        newTask.realTimeRemaining = taskData.realTimeRemaining;
        newTask.hasRealTimeLimit = taskData.hasRealTimeLimit;

        // Copy impact list
        newTask.impacts = new List<TaskImpact>();
        foreach (TaskImpact impact in taskData.impacts)
        {
            newTask.impacts.Add(new TaskImpact(impact.impactType, impact.value, impact.isCountdown, impact.customLabel));
        }

        // Copy agent messages
        newTask.agentMessages = new List<AgentMessage>();
        foreach (AgentMessage message in taskData.agentMessages)
        {
            Sprite agentIcon = GetOfficerAvatar(taskData.taskOfficer);
            newTask.agentMessages.Add(new AgentMessage(message.messageText, agentIcon)
            {
                useTypingEffect = message.useTypingEffect,
                typingSpeed = message.typingSpeed
            });
        }

        // Copy choices with delivery configuration
        newTask.agentChoices = new List<AgentChoice>();
        foreach (AgentChoice choice in taskData.agentChoices)
        {
            AgentChoice newChoice = new AgentChoice(choice.choiceId, choice.choiceText);

            // Copy choice impacts
            newChoice.choiceImpacts = new List<TaskImpact>();
            foreach (TaskImpact impact in choice.choiceImpacts)
            {
                newChoice.choiceImpacts.Add(new TaskImpact(impact.impactType, impact.value, impact.isCountdown, impact.customLabel));
            }

            // Only validate delivery choices that actually trigger delivery
            if (choice.triggersDelivery || choice.immediateDelivery)
            {
                MonoBehaviour source = FindTriggeringFacility(newTask);
                if (source == null)
                {
                    Debug.LogWarning($"No triggering facility found for task: {newTask.taskTitle}");
                    // Don't return null, continue creating the task
                }

                // Calculate dynamic quantity according to type
                int actualQuantity = CalculateDeliveryQuantity(choice, source);
                if (actualQuantity <= 0)
                {
                    Debug.LogWarning($"No resources available for delivery from {source.name} for choice: {choice.choiceText}");
                    // Don't return null, but set a minimum delivery quantity
                    newChoice.deliveryQuantity = 1; // Or keep original quantity
                }
                else
                {
                    newChoice.deliveryQuantity = actualQuantity;
                }

                // Use calculated quantity for delivery choices
                newChoice.deliveryQuantity = actualQuantity;
            }

            // Copy delivery configuration
            newChoice.triggersDelivery = choice.triggersDelivery;
            newChoice.immediateDelivery = choice.immediateDelivery; // New
            newChoice.enableMultipleDeliveries = choice.enableMultipleDeliveries; // New
            newChoice.multiDeliveryType = choice.multiDeliveryType; // ADDED
            newChoice.deliveryCargoType = choice.deliveryCargoType;
            newChoice.quantityType = choice.quantityType; // NEW: Copy quantity type
            newChoice.deliveryPercentage = choice.deliveryPercentage; // NEW: Copy percentage
            newChoice.sourceType = choice.sourceType;
            newChoice.sourceBuilding = choice.sourceBuilding;
            newChoice.sourcePrebuilt = choice.sourcePrebuilt;
            newChoice.specificSourceName = choice.specificSourceName;
            newChoice.destinationType = choice.destinationType;
            newChoice.destinationBuilding = choice.destinationBuilding;
            newChoice.destinationPrebuilt = choice.destinationPrebuilt;
            newChoice.specificDestinationName = choice.specificDestinationName;
            newChoice.prioritizeNearestSource = choice.prioritizeNearestSource;
            newChoice.prioritizeNearestDestination = choice.prioritizeNearestDestination;
            newChoice.budgetDelayRounds = choice.budgetDelayRounds;
            newChoice.costPerUnit = choice.costPerUnit;
            newChoice.requireFullQuantity = choice.requireFullQuantity;

            newTask.agentChoices.Add(newChoice);
        }

        // Copy numerical inputs
        newTask.numericalInputs = new List<AgentNumericalInput>();
        foreach (AgentNumericalInput input in taskData.numericalInputs)
        {
            newTask.numericalInputs.Add(new AgentNumericalInput(input.inputId, input.inputLabel, input.currentValue, input.minValue, input.maxValue)
            {
                stepSize = input.stepSize
            });
        }

        // Set delivery time limit from task data
        newTask.deliveryTimeLimit = taskData.deliveryTimeLimit;
        newTask.deliveryFailureSatisfactionPenalty = taskData.deliveryFailureSatisfactionPenalty;

        // Demand quantity for people-based fulfillment (B2). Scoped to LODGING (relocation): demand =
        // the largest delivery quantity among its delivery choices = the people to be housed.
        // RewardMetricsTracker then credits resolved/fulfilled by PEOPLE for lodging. Food is left on
        // the legacy per-task path (we don't track food delivered quantity, and food fulfillment
        // already works), so demandQuantity stays 0 for food and the tracker falls back accordingly.
        if (newTask.taskTag == TaskTag.Lodging)
        {
            int demand = 0;
            foreach (AgentChoice c in newTask.agentChoices)
                if (c.triggersDelivery || c.immediateDelivery)
                    demand = Mathf.Max(demand, c.deliveryQuantity);
            newTask.demandQuantity = demand;
        }

        SnapshotDebug.MarkContext("task:created", "{\"id\":" + newTask.taskId
            + ",\"title\":\"" + newTask.taskTitle
            + "\",\"rounds\":" + newTask.roundsRemaining + "}");
        if (newTask.taskTag == TaskTag.Lodging)
        {
            // The task's own `impacts` Clients value is a static authored template (e.g.
            // Community_TransportRequest's is 200) and is NOT adjusted to what this specific
            // instance actually requests — the agent choices above already resolved that live,
            // from the real source facility's population, moments ago (CalculateDeliveryQuantity).
            // Reading the first Population-cargo choice gives the true, live requested count;
            // every alternative choice on the same task (e.g. "Send to Shelters" vs "Send to
            // Motel") resolves to the same quantity from the same source, so picking one is not
            // a double count.
            int clients = newTask.agentChoices.FirstOrDefault(c => c.deliveryCargoType == ResourceType.Population)?.deliveryQuantity ?? 0;
            DailyReportData.Instance?.RecordLodgingRequestedToday(clients);
        }

        activeTasks.Add(newTask);
        OnTaskCreated?.Invoke(newTask);

        if (showDebugInfo)
            Debug.Log($"Created task from data: {taskData.taskTitle} ({taskData.taskType})");
        int taskGeneratedSeq1 = GameLogPanel.Instance?.LogSystemEvent("TaskGenerated",
            new JsonObj().Add("task_id", newTask.stableTaskId).Add("facility", facility?.name),
            BuildTaskContentJson(newTask)) ?? -1;
        GameLogPanel.Instance.LogTaskEvent($"Created task from data: {taskData.taskTitle} ({taskData.taskType})", taskGeneratedSeq1, newTask.stableTaskId);
        // Don't show alert tasks as toasts
        /*if (taskData.taskType != TaskType.Alert)
            ToastManager.ShowToast($"New task: {taskData.taskTitle} ({taskData.taskType})", ToastType.Info, true);*/

        // 🤖 LLM CONTENT GENERATION DISABLED
        // All tasks use pre-scripted choices from TaskData ScriptableObjects
        // LLM infrastructure remains available but is not called
        // To re-enable: uncomment the WebSocketManager.Instance.RequestTaskContent() call below

        // if (WebSocketManager.Instance != null && WebSocketManager.Instance.IsConnected())
        // {
        //     Debug.Log($"🤖 Requesting LLM content for task: {newTask.taskTitle} (ID: {newTask.taskId})");
        //     WebSocketManager.Instance.RequestTaskContent(newTask.taskId);
        // }

        ApplyConfiguredAllocation(newTask, taskData);
        return newTask;
    }

    Sprite GetOfficerAvatar(TaskOfficer officer)
    {
        switch (officer)
        {
            case TaskOfficer.DisasterOfficer: return defaultAgentSprite;
            case TaskOfficer.WorkforceService: return workforceServiceSprite;
            case TaskOfficer.LodgingMassCare: return lodgingMassCareSprite;
            case TaskOfficer.ExternalRelationship: return externalRelationshipSprite;
            case TaskOfficer.FoodMassCare: return foodMassCareSprite;
            default: return defaultAgentSprite;
        }
    }

    public MonoBehaviour FindTriggeringFacility(GameTask task)
    {
        Debug.Log("=== FIND TRIGGERING FACILITY ===");
        Debug.Log($"Task affected facility: {task.affectedFacility}");

        if (string.IsNullOrEmpty(task.affectedFacility))
        {
            Debug.Log("Affected facility is null or empty");
            return null;
        }

        MonoBehaviour result = FindFacilityByName(task.affectedFacility);
        Debug.Log($"FindFacilityByName result: {(result != null ? result.name : "NULL")}");
        return result;
    }


    MonoBehaviour FindFacilityByName(string facilityName)
    {
        Debug.Log($"=== FIND FACILITY BY NAME ===");
        Debug.Log($"Looking for: '{facilityName}'");

        if (string.IsNullOrEmpty(facilityName)) return null;

        // Search in Buildings
        Building[] buildings = FindObjectsOfType<Building>();
        Debug.Log($"Found {buildings.Length} buildings:");

        // An EXACT name match decides on its own: that building if it is operational, else none.
        // The substring match below used to let "Shelter_1" resolve to Shelter_10/Shelter_11
        // (newest first), so a request for one shelter read, refreshed and delivered against
        // another. It now only serves generic names no building carries exactly ("Shelter").
        // The study rules (RuntimeConfig.StudyRules) keep the human-study build's substring-only
        // match.
        if (!RuntimeConfig.StudyRules)
        {
            foreach (Building building in buildings)
            {
                if (building.name == facilityName)
                    return building.IsOperational() ? building : null;
            }
            foreach (PrebuiltBuilding prebuilt in FindObjectsOfType<PrebuiltBuilding>())
            {
                if (prebuilt.name == facilityName)
                    return prebuilt;
            }
        }

        foreach (Building building in buildings)
        {
            Debug.Log($"  Building: {building.name}");
            if ((building.name.Contains(facilityName) || building.name == facilityName) && building.IsOperational())
            {
                Debug.Log($"  ✅ MATCH: {building.name} and it's operational");
                return building;
            }
        }

        // Search in PrebuiltBuildings
        PrebuiltBuilding[] prebuilts = FindObjectsOfType<PrebuiltBuilding>();
        Debug.Log($"Found {prebuilts.Length} prebuilt buildings:");
        foreach (PrebuiltBuilding prebuilt in prebuilts)
        {
            Debug.Log($"  Prebuilt: {prebuilt.name}");
            if (prebuilt.name.Contains(facilityName) || prebuilt.name == facilityName)
            {
                Debug.Log($"  ✅ MATCH: {prebuilt.name}");
                return prebuilt;
            }
        }

        Debug.Log("❌ No facility found");
        return null;
    }

    public MonoBehaviour DetermineChoiceDeliverySource(AgentChoice choice, MonoBehaviour triggeringFacility)
    {
        Debug.Log($"Determining source: Type={choice.sourceType}");

        switch (choice.sourceType)
        {
            case DeliverySourceType.RequestingFacility:
                Debug.Log($"Using requesting facility as source: {triggeringFacility?.name}");
                return triggeringFacility;

            case DeliverySourceType.ManualAssignment:
                Debug.Log($"Looking for facility by name: {choice.specificSourceName}");
                return FindFacilityByName(choice.specificSourceName);

            case DeliverySourceType.SpecificBuilding:
                /*Debug.Log($"Looking for specific building type: {choice.sourceBuilding}");
                MonoBehaviour foundBuilding = FindNearestBuilding(choice.sourceBuilding, triggeringFacility?.transform.position, 
                                        choice.deliveryCargoType, true);
                Debug.Log($"Found building: {foundBuilding?.name}");
                return foundBuilding;*/

                // NEW: Exclude the triggering facility if it's also the destination
                Building[] buildings = FindObjectsOfType<Building>()
                    .Where(b => b.GetBuildingType() == choice.sourceBuilding)
                    .Where(b => b != triggeringFacility || choice.destinationType != DeliveryDestinationType.RequestingFacility) // Conditional exclude
                    .Where(b => IsValidDeliverySource(b, choice.deliveryCargoType))
                    .ToArray();

                if (buildings.Length == 0) return null;

                if (choice.prioritizeNearestSource && triggeringFacility != null)
                {
                    return buildings
                    .OrderBy(b => Vector3.Distance(b.transform.position, triggeringFacility.transform.position))
                    .FirstOrDefault();
                }
                return buildings.FirstOrDefault();


            case DeliverySourceType.SpecificPrebuilt:
                /*Debug.Log($"Looking for specific prebuilt type: {choice.sourcePrebuilt}");
                return FindNearestPrebuiltBuilding(choice.sourcePrebuilt, triggeringFacility?.transform.position,
                                                choice.deliveryCargoType, true);*/
                // NEW: Exclude the triggering facility from prebuilt search
                PrebuiltBuilding[] prebuilts = FindObjectsOfType<PrebuiltBuilding>()
                .Where(p => p.GetPrebuiltType() == choice.sourcePrebuilt)
                .Where(p => p != triggeringFacility || choice.destinationType != DeliveryDestinationType.RequestingFacility)
                .Where(b => IsValidDeliverySource(b, choice.deliveryCargoType))
                .ToArray();

                if (prebuilts.Length == 0) return null;

                if (choice.prioritizeNearestSource && triggeringFacility != null)
                {
                    return prebuilts
                    .OrderBy(b => Vector3.Distance(b.transform.position, triggeringFacility.transform.position))
                    .FirstOrDefault();
                }
                return prebuilts.FirstOrDefault();


            case DeliverySourceType.AutoFind:
            default:
                Debug.Log($"Auto-finding source for cargo type: {choice.deliveryCargoType}");
                return FindBestDeliverySource(choice.deliveryCargoType, triggeringFacility?.transform.position);
        }
    }

    public MonoBehaviour DetermineChoiceDeliveryDestination(AgentChoice choice, MonoBehaviour triggeringFacility)
    {
        Debug.Log($"=== DESTINATION DEBUG ===");
        Debug.Log($"Destination Type: {choice.destinationType}");
        Debug.Log($"Destination Building: {choice.destinationBuilding}");
        Debug.Log($"Cargo Type: {choice.deliveryCargoType}");

        switch (choice.destinationType)
        {
            case DeliveryDestinationType.RequestingFacility:
                Debug.Log($"Using requesting facility as destination: {triggeringFacility?.name}");
                return triggeringFacility;

            case DeliveryDestinationType.ManualAssignment:
                Debug.Log($"Looking for facility by name: {choice.specificDestinationName}");
                return FindFacilityByName(choice.specificDestinationName);

            case DeliveryDestinationType.SpecificBuilding:
                // For Population cargo, a destination must have room for the FULL amount this
                // choice would actually send — not just some room — so this agrees with
                // TaskDetailUI.ValidateChoiceDelivery's confirm-time check and with
                // ClientRelocationHandler.ExecuteToSpecificDestination's own toSend calculation.
                // Other cargo types are unaffected (defaults to requiring just 1, same as before).
                int requiredQuantity = 1;
                if (choice.deliveryCargoType == ResourceType.Population
                    && triggeringFacility != null && ClientRelocationHandler.Instance != null)
                {
                    int sourcePopulation = ClientRelocationHandler.Instance.GetPopulation(triggeringFacility);
                    requiredQuantity = choice.deliveryQuantity > 0
                        ? Mathf.Min(choice.deliveryQuantity, sourcePopulation) : sourcePopulation;
                }

                // Exclude the triggering facility from destination search
                Building[] buildings = FindObjectsOfType<Building>()
                .Where(b => b.GetBuildingType() == choice.destinationBuilding)
                .Where(b => b.IsOperational()) // Only operational buildings
                .Where(b => b != triggeringFacility) // Exclude source facility
                .Where(b => IsValidDeliveryDestination(b, choice.deliveryCargoType, requiredQuantity))
                .ToArray();

                if (buildings.Length == 0)
                {
                    if (showDebugInfo)
                        Debug.LogWarning($"No available {choice.destinationBuilding} buildings found (excluding source)");
                    return null;
                }

                if (choice.prioritizeNearestDestination && triggeringFacility != null)
                {
                    //return FindNearestBuilding(choice.destinationBuilding, triggeringFacility?.transform.position,
                    //                    choice.deliveryCargoType, false);
                    return buildings
                    .OrderBy(b => Vector3.Distance(b.transform.position, triggeringFacility.transform.position))
                    .FirstOrDefault();
                }
                //return buildings[0];
                return buildings.FirstOrDefault();



            case DeliveryDestinationType.SpecificPrebuilt:
                // Exclude the triggering facility from prebuilt search
                PrebuiltBuilding[] prebuilts = FindObjectsOfType<PrebuiltBuilding>()
                    .Where(p => p.GetPrebuiltType() == choice.destinationPrebuilt)
                    .Where(p => p != triggeringFacility) // Exclude source facility
                    .Where(p => IsValidDeliveryDestination(p, choice.deliveryCargoType))
                    .ToArray();

                if (prebuilts.Length == 0)
                {
                    if (showDebugInfo)
                        Debug.LogWarning($"No available {choice.destinationPrebuilt} prebuilts found (excluding source)");
                    return null;
                }

                if (choice.prioritizeNearestDestination && triggeringFacility != null)
                {
                    //return FindNearestPrebuiltBuilding(choice.destinationPrebuilt, triggeringFacility?.transform.position,
                    //                        choice.deliveryCargoType, false);
                    return prebuilts
                    .OrderBy(p => Vector3.Distance(p.transform.position, triggeringFacility.transform.position))
                    .FirstOrDefault();
                }
                return prebuilts.FirstOrDefault();


            case DeliveryDestinationType.AutoFind:
            default:
                Debug.Log($"Auto-finding destination for cargo type: {choice.deliveryCargoType}");
                return FindBestDeliveryDestination(choice.deliveryCargoType, triggeringFacility?.transform.position);
        }
    }

    /// <summary>
    /// Validates a facility as a source for a cargo type
    /// </summary>
    private bool IsValidDeliverySource(MonoBehaviour facility, ResourceType cargo)
    {
        if (facility == null) return false;
        if (facility is Building building && !building.IsOperational()) return false;
        BuildingResourceStorage storage = facility.GetComponent<BuildingResourceStorage>();
        if (storage != null)
        {
            int availableStock = storage.GetResourceAmount(cargo);
            int reservedOutbound = DeliverySystem.Instance != null
                ? DeliverySystem.Instance.GetReservedOutgoingQuantity(facility, cargo) : 0;
            if (availableStock - reservedOutbound <= 0) return false; // source must have cargo not already spoken for
        }

        return true;
    }

    /// <summary>
    /// Validates a facility as a destination for a cargo type. requiredQuantity is how many units
    /// must actually fit — default 1 preserves the original "not already totally full" behavior
    /// for callers that don't know/care about an exact amount.
    /// </summary>
    private bool IsValidDeliveryDestination(MonoBehaviour facility, ResourceType cargo, int requiredQuantity = 1)
    {
        if (facility == null) return false;
        if (facility is Building building && !building.IsOperational()) return false;

        // Population destinations (e.g. CaseworkSite) can also be filled by in-flight self-walk
        // relocations tracked in ClientRelocationHandler, which never show up as DeliverySystem
        // reservations — the generic check below only sees currentAmount + reservedInbound, so a
        // site with a full round's worth of people already walking toward it (but not yet arrived)
        // still looks empty and keeps getting picked as a destination for round after round, until
        // those arrivals finally land and currentAmount catches up. GetEffectiveSpace already
        // accounts for that on top of reserved-inbound deliveries — reuse it here instead so this
        // matches the same capacity accounting TaskDetailUI's validation and Shelter/Motel routing
        // already use. Must fit the full requiredQuantity, not just be non-zero — otherwise a site
        // with only a couple of slots left still passes here and gets chosen over a genuinely empty
        // second site (whichever sorts first/nearest), silently sending far more people than it can
        // actually hold instead of routing them to the site that actually has room.
        if (cargo == ResourceType.Population && ClientRelocationHandler.Instance != null)
            return ClientRelocationHandler.Instance.GetEffectiveSpace(facility) >= Mathf.Max(1, requiredQuantity);

        BuildingResourceStorage storage = facility.GetComponent<BuildingResourceStorage>();
        if (storage != null)
        {
            int currentAmount = storage.GetResourceAmount(cargo);
            int capacity = storage.GetResourceCapacity(cargo);
            int reservedInbound = DeliverySystem.Instance != null
                ? DeliverySystem.Instance.GetReservedIncomingQuantity(facility, cargo) : 0;

            if (currentAmount + reservedInbound >= capacity) return false; // no room left once inbound arrives
        }

        return true;
    }


    public void CompleteAlertTask(GameTask alertTask)
    {
        if (alertTask == null) return;

        // Mark as completed
        alertTask.status = TaskStatus.Completed;

        // Remove from active tasks
        if (activeTasks.Contains(alertTask))
        {
            activeTasks.Remove(alertTask);
            completedTasks.Add(alertTask);

            OnTaskCompleted?.Invoke(alertTask);

            if (showDebugInfo)
                Debug.Log($"Alert task completed: {alertTask.taskTitle}");
        }
    }

    public static string GetImpactLabel(ImpactType type)
    {
        switch (type)
        {
            case ImpactType.Satisfaction: return "Satisfaction";
            case ImpactType.Budget: return "Budget";
            case ImpactType.FoodPacks: return "mealss Amount";
            case ImpactType.Clients: return "Clients Amount";
            case ImpactType.Workforce: return "Workforce Required";
            case ImpactType.TotalTime: return "Estimated Time";
            case ImpactType.TrainingTime: return "Training Time";
            case ImpactType.TotalCosts: return "Total Costs";
            case ImpactType.TotalLodging: return "Total Lodging";
            default: return "Unknown";
        }
    }

    // <summary>
    /// Create task from database with specific facility
    /// </summary>
    public GameTask CreateTaskFromDatabase(TaskData taskData, MonoBehaviour specificFacility)
    {
        if (taskData == null)
        {
            Debug.LogError("TaskData is null in CreateTaskFromDatabase");
            return null;
        }

        // Use the specific facility provided
        string facilityName = specificFacility?.name ?? taskData.targetFacilityType.ToString();
        string displayName = specificFacility is PrebuiltBuilding pb ? pb.GetBuildingName() :
                             specificFacility is Building bld ? bld.GetDisplayName() : facilityName;

        GameTask newTask = CreateTaskFromData(taskData, specificFacility);
        if (newTask == null)
        {
            if (showDebugInfo)
                Debug.LogWarning($"Failed to create task from database: {taskData.taskTitle} - insufficient resources or other validation failure");
            return null;
        }

        newTask.affectedFacility = facilityName;
        newTask.facilityDisplayName = displayName;

        BuildingResourceStorage destStorage = specificFacility?.GetComponent<BuildingResourceStorage>();
        if (destStorage != null)
        {
            if (destStorage.enablePopulationBasedConsumption)
            {
                // Facility actually consumes food over time (Shelter, Motel) — need is derived
                // from population x consumption rate, same as the normal per-round feeding.
                newTask.foodAmount = destStorage.GetFoodNeed();
            }
            else
            {
                // No consumption rate (e.g. Community) — this facility is never fed by the
                // per-round cycle, so its "need" is whatever this specific task's choices
                // actually ask for, not a population formula. Recording this facility's food
                // demand for the day is the caller's responsibility (see
                // CommunityFoodDepletionManager), since only the caller knows whether this
                // particular quantity is the definitive, final amount for the day.
                newTask.foodAmount = GetPrimaryFoodRequestAmount(newTask);
            }
        }

        if (showDebugInfo)
            Debug.Log($"Generated task from database: {taskData.taskId} for facility {facilityName}");
        int taskGeneratedSeq2 = GameLogPanel.Instance?.LogSystemEvent("TaskGenerated",
            new JsonObj().Add("task_id", newTask.stableTaskId).Add("facility", facilityName),
            BuildTaskContentJson(newTask)) ?? -1;
        GameLogPanel.Instance.LogTaskEvent($"Generated task from database: {taskData.taskId} for facility {facilityName}", taskGeneratedSeq2, newTask.stableTaskId);
        return newTask;
    }

    /// <summary>
    /// The fixed/authored quantity this task's primary food-delivery choice asks for — used as
    /// the "amount requested" for facilities with no consumption rate (see CreateTaskFromDatabase).
    /// </summary>
    int GetPrimaryFoodRequestAmount(GameTask task)
    {
        AgentChoice foodChoice = task.agentChoices.FirstOrDefault(c => c.deliveryCargoType == ResourceType.FoodPacks);
        return foodChoice?.deliveryQuantity ?? 0;
    }

    [ContextMenu("Create Test Food Demand Task")]
    public void CreateTestFoodDemandTask()
    {
        GameTask foodTask = CreateTask("Food Shortage", TaskType.Demand, "Shelter Complex",
            "Multiple families have reported running out of food supplies. Immediate food distribution is required.");

        // Add impacts
        foodTask.impacts.Add(new TaskImpact(ImpactType.FoodPacks, 50));
        foodTask.impacts.Add(new TaskImpact(ImpactType.Budget, 2000));
        foodTask.impacts.Add(new TaskImpact(ImpactType.Satisfaction, -10));

        // Add agent messages
        foodTask.agentMessages.Add(new AgentMessage("Hello! We have an urgent food shortage situation.", defaultAgentSprite));
        foodTask.agentMessages.Add(new AgentMessage("Several families in our shelter have completely run out of food supplies."));
        foodTask.agentMessages.Add(new AgentMessage("We need to decide how to respond quickly. What would you like to do?"));

        // Add agent choices with delivery options
        AgentChoice choice1 = new AgentChoice(1, "Emergency food distribution from nearby kitchen (50 meals, $2000)");
        choice1.triggersDelivery = true;
        choice1.deliveryCargoType = ResourceType.FoodPacks;
        choice1.deliveryQuantity = 50;
        choice1.sourceType = DeliverySourceType.SpecificBuilding;
        choice1.sourceBuilding = BuildingType.Kitchen;
        choice1.destinationType = DeliveryDestinationType.AutoFind;
        choice1.choiceImpacts.Add(new TaskImpact(ImpactType.FoodPacks, -50));
        choice1.choiceImpacts.Add(new TaskImpact(ImpactType.Budget, -2000));
        foodTask.agentChoices.Add(choice1);

        AgentChoice choice2 = new AgentChoice(2, "Limited food distribution (10 meals, $1000)");
        choice2.triggersDelivery = true;
        choice2.deliveryCargoType = ResourceType.FoodPacks;
        choice2.deliveryQuantity = 10;
        choice2.sourceType = DeliverySourceType.SpecificBuilding;
        choice2.sourceBuilding = BuildingType.Kitchen;
        choice2.destinationType = DeliveryDestinationType.RequestingFacility;
        choice2.choiceImpacts.Add(new TaskImpact(ImpactType.FoodPacks, -10));
        choice2.choiceImpacts.Add(new TaskImpact(ImpactType.Budget, -1000));
        foodTask.agentChoices.Add(choice2);

        AgentChoice choice3 = new AgentChoice(3, "Delay until next shipment arrives (no delivery)");
        choice3.triggersDelivery = false;
        foodTask.agentChoices.Add(choice3);
    }

    [ContextMenu("Create Test Advisory Task")]
    public void CreateTestAdvisoryTask()
    {
        GameTask advisoryTask = CreateTask("Equipment Upgrade", TaskType.Advisory, "Kitchen Operations",
            "Kitchen equipment could be upgraded to improve efficiency. This is not urgent but would provide long-term benefits.");

        advisoryTask.impacts.Add(new TaskImpact(ImpactType.Budget, 5000));
        advisoryTask.impacts.Add(new TaskImpact(ImpactType.Satisfaction, 25));

        advisoryTask.agentMessages.Add(new AgentMessage("I've been reviewing our kitchen operations.", defaultAgentSprite));
        advisoryTask.agentMessages.Add(new AgentMessage("We could upgrade our equipment to serve more people efficiently."));
        advisoryTask.agentMessages.Add(new AgentMessage("This would cost $5000 but improve long-term satisfaction."));

        // Add choices without delivery
        AgentChoice upgradeChoice = new AgentChoice(1, "Approve equipment upgrade ($5000)");
        upgradeChoice.triggersDelivery = false;
        upgradeChoice.choiceImpacts.Add(new TaskImpact(ImpactType.Budget, -5000));
        advisoryTask.agentChoices.Add(upgradeChoice);

        AgentChoice delayChoice = new AgentChoice(2, "Delay upgrade for now");
        delayChoice.triggersDelivery = false;
        advisoryTask.agentChoices.Add(delayChoice);
    }

    [ContextMenu("Create Test Numerical Task")]
    public void CreateTestNumericalTask()
    {
        GameTask numericalTask = CreateTask("Worker Assignment", TaskType.Advisory, "Kitchen Operations",
            "We need to assign workers to this facility. Please specify how many workers to assign.");

        // Add numerical inputs
        AgentNumericalInput workerInput = new AgentNumericalInput(1, "Workers to Assign", 2, 0, 8);
        numericalTask.numericalInputs.Add(workerInput);

        AgentNumericalInput budgetInput = new AgentNumericalInput(2, "Budget Allocation", 1000, 500, 5000);
        budgetInput.stepSize = 500;
        numericalTask.numericalInputs.Add(budgetInput);

        // Add agent messages
        numericalTask.agentMessages.Add(new AgentMessage("We need to configure this facility.", defaultAgentSprite));
        numericalTask.agentMessages.Add(new AgentMessage("Please use the controls below to set the parameters."));
        numericalTask.agentMessages.Add(new AgentMessage("Confirm your settings when ready."));

        // Add impacts
        numericalTask.impacts.Add(new TaskImpact(ImpactType.Workforce, 0, false, "Workers to Assign"));
        numericalTask.impacts.Add(new TaskImpact(ImpactType.Budget, 0, false, "Budget Allocation"));

        // Add simple confirmation choice
        AgentChoice confirmChoice = new AgentChoice(1, "Confirm worker assignment");
        confirmChoice.triggersDelivery = false;
        numericalTask.agentChoices.Add(confirmChoice);
    }

    [ContextMenu("Create Test Population Transport Task")]
    public void CreateTestPopulationTransportTask()
    {
        PrebuiltBuilding community = null;
        PrebuiltBuilding motel = null;

        PrebuiltBuilding[] prebuilts = FindObjectsOfType<PrebuiltBuilding>();
        foreach (var pb in prebuilts)
        {
            if (pb.GetPrebuiltType() == PrebuiltBuildingType.Community && pb.GetCurrentPopulation() > 0)
                community = pb;
            else if (pb.GetPrebuiltType() == PrebuiltBuildingType.Motel)
                motel = pb;
        }

        if (community == null || motel == null)
        {
            Debug.LogError("Cannot create transport task - missing Community with population or Motel");
            return;
        }

        // Check vehicle capacity and available resources
        Vehicle[] vehicles = FindObjectsOfType<Vehicle>();
        int maxVehicleCapacity = vehicles.Length > 0 ? vehicles.Max(v => v.GetMaxCapacity()) : 10;

        int availablePopulation = community.GetCurrentPopulation();
        int motelSpace = motel.GetPopulationCapacity() - motel.GetCurrentPopulation();
        int transportAmount = Mathf.Min(availablePopulation, motelSpace, maxVehicleCapacity, 3);

        if (transportAmount <= 0)
        {
            Debug.LogError("Cannot create transport task - no available population or space");
            return;
        }

        GameTask transportTask = CreateTask("Emergency Population Transport", TaskType.Emergency, community.name,
            $"We have {transportAmount} displaced families that need immediate transport to temporary housing.");

        // Set timing
        transportTask.roundsRemaining = 2;
        transportTask.hasRealTimeLimit = false;
        transportTask.deliveryTimeLimit = 300f;
        transportTask.deliveryFailureSatisfactionPenalty = 15f;

        // Add impacts
        transportTask.impacts.Add(new TaskImpact(ImpactType.Clients, transportAmount, false, "People to Transport"));
        transportTask.impacts.Add(new TaskImpact(ImpactType.TotalTime, 2, false, "Rounds Remaining"));
        transportTask.impacts.Add(new TaskImpact(ImpactType.Satisfaction, -15, false, "Failure Penalty"));

        // Add agent messages
        transportTask.agentMessages.Add(new AgentMessage("We have an urgent situation!", defaultAgentSprite));
        transportTask.agentMessages.Add(new AgentMessage($"{transportAmount} families at {community.name} need immediate transport."));
        transportTask.agentMessages.Add(new AgentMessage("We must get them relocated within 2 rounds or they'll lose faith in our response."));
        transportTask.agentMessages.Add(new AgentMessage("Where should we send them?"));

        // Add transport choices
        AgentChoice shelterChoice = new AgentChoice(1, "Send to Shelter (Free, but limited space)");
        shelterChoice.triggersDelivery = true;
        shelterChoice.deliveryCargoType = ResourceType.Population;
        shelterChoice.deliveryQuantity = transportAmount;
        shelterChoice.sourceType = DeliverySourceType.RequestingFacility;
        shelterChoice.destinationType = DeliveryDestinationType.SpecificBuilding;
        shelterChoice.destinationBuilding = BuildingType.Shelter;
        transportTask.agentChoices.Add(shelterChoice);

        AgentChoice motelChoice = new AgentChoice(2, "Send to Motel ($200, always available)");
        motelChoice.triggersDelivery = true;
        motelChoice.deliveryCargoType = ResourceType.Population;
        motelChoice.deliveryQuantity = transportAmount;
        motelChoice.sourceType = DeliverySourceType.RequestingFacility;
        motelChoice.destinationType = DeliveryDestinationType.SpecificPrebuilt;
        motelChoice.destinationPrebuilt = PrebuiltBuildingType.Motel;
        motelChoice.choiceImpacts.Add(new TaskImpact(ImpactType.Budget, -200));
        transportTask.agentChoices.Add(motelChoice);

        AgentChoice airDrop = new AgentChoice(2, "Emergency airdrop to Motel(instant)");
        airDrop.immediateDelivery = true;
        airDrop.deliveryCargoType = ResourceType.Population;
        airDrop.deliveryQuantity = transportAmount;
        airDrop.sourceType = DeliverySourceType.RequestingFacility;
        airDrop.destinationType = DeliveryDestinationType.SpecificPrebuilt;
        airDrop.destinationPrebuilt = PrebuiltBuildingType.Motel;
        airDrop.choiceImpacts.Add(new TaskImpact(ImpactType.Budget, -1000, false, "Airdrop Cost"));
        transportTask.agentChoices.Add(airDrop);

        AgentChoice delayChoice = new AgentChoice(3, "Wait for better options");
        delayChoice.triggersDelivery = false;
        transportTask.agentChoices.Add(delayChoice);

        if (showDebugInfo)
            Debug.Log($"Created test population transport task: {transportAmount} people from {community.name}. " +
                    $"Max vehicle capacity: {maxVehicleCapacity}");
    }

    [ContextMenu("Create Test Delivery Choice Task")]
    public void CreateTestDeliveryChoiceTask()
    {
        GameTask choiceTask = CreateTask("Population Relocation Decision", TaskType.Demand, "Community Center",
            "A family needs relocation. Choose where to send them based on available options and budget.");

        // Add impacts to show the stakes
        choiceTask.impacts.Add(new TaskImpact(ImpactType.Clients, 2, false, "Family Members"));
        choiceTask.impacts.Add(new TaskImpact(ImpactType.TotalTime, 2, false, "Rounds Remaining"));

        // Add agent messages
        choiceTask.agentMessages.Add(new AgentMessage("We have a family that needs immediate relocation.", defaultAgentSprite));
        choiceTask.agentMessages.Add(new AgentMessage("They've been displaced and need somewhere to stay tonight."));
        choiceTask.agentMessages.Add(new AgentMessage("We have several options available. Where would you like to send them?"));

        // Choice 1: Send to Shelter
        AgentChoice shelterChoice = new AgentChoice(1, "Send to Shelter (Free, limited space)");
        shelterChoice.triggersDelivery = true;
        shelterChoice.deliveryCargoType = ResourceType.Population;
        shelterChoice.deliveryQuantity = 2;
        shelterChoice.sourceType = DeliverySourceType.SpecificPrebuilt;
        shelterChoice.sourcePrebuilt = PrebuiltBuildingType.Community;
        shelterChoice.destinationType = DeliveryDestinationType.SpecificBuilding;
        shelterChoice.destinationBuilding = BuildingType.Shelter;
        choiceTask.agentChoices.Add(shelterChoice);

        // Choice 2: Send to Motel
        AgentChoice motelChoice = new AgentChoice(2, "Send to Motel ($500, always available)");
        motelChoice.triggersDelivery = true;
        motelChoice.deliveryCargoType = ResourceType.Population;
        motelChoice.deliveryQuantity = 2;
        motelChoice.sourceType = DeliverySourceType.SpecificPrebuilt;
        motelChoice.sourcePrebuilt = PrebuiltBuildingType.Community;
        motelChoice.destinationType = DeliveryDestinationType.SpecificPrebuilt;
        motelChoice.destinationPrebuilt = PrebuiltBuildingType.Motel;
        motelChoice.choiceImpacts.Add(new TaskImpact(ImpactType.Budget, -500));
        choiceTask.agentChoices.Add(motelChoice);

        // Choice 3: Keep them (no delivery)
        AgentChoice keepChoice = new AgentChoice(3, "Keep them here for now (overcrowding risk)");
        keepChoice.triggersDelivery = false;
        choiceTask.agentChoices.Add(keepChoice);

        if (showDebugInfo)
            Debug.Log("Created test delivery choice task with multiple transport options");
    }

    [ContextMenu("Test: Simple Road Blockage (No GameTask)")]
    public void TestSimpleRoadBlockage()
    {
        Vehicle testVehicle = FindObjectOfType<Vehicle>();
        if (testVehicle == null)
        {
            Debug.LogWarning("No vehicle found");
            return;
        }

        // Create simple fake delivery without GameTask
        Building[] buildings = FindObjectsOfType<Building>();
        if (buildings.Length < 2)
        {
            Debug.LogWarning("Need at least 2 buildings");
            return;
        }

        DeliveryTask fakeDelivery = new DeliveryTask(
            buildings[0], buildings[1],
            ResourceType.FoodPacks, 5, 999);

        // Assign to vehicle for testing
        testVehicle.currentTask = fakeDelivery;
        testVehicle.SetStatus(VehicleStatus.InTransit);

        // Force flood stop - this should create road blockage task only
        testVehicle.StopVehicleDueToFlood();

        Debug.Log("Created simple road blockage test (no GameTask failure)");
    }

    [ContextMenu("Test Multi-Shelter Delivery")]
    public void TestMultiShelterDelivery()
    {
        GameTask evacTask = TaskSystem.Instance.CreateTask("Multi-Shelter Test", TaskType.Emergency, "Community", "Test multiple shelter delivery");
        evacTask.roundsRemaining = 1;
        AgentChoice multiChoice = new AgentChoice(1, "Evacuate to all available shelters");
        multiChoice.enableMultipleDeliveries = true;
        multiChoice.multiDeliveryType = AgentChoice.MultiDeliveryType.SingleSourceMultiDest;
        multiChoice.triggersDelivery = true;
        multiChoice.deliveryCargoType = ResourceType.Population;
        multiChoice.quantityType = DeliveryQuantityType.Fixed;
        multiChoice.deliveryQuantity = 30;
        multiChoice.sourceType = DeliverySourceType.SpecificPrebuilt;
        multiChoice.sourcePrebuilt = PrebuiltBuildingType.Community;
        multiChoice.destinationType = DeliveryDestinationType.SpecificBuilding;
        multiChoice.destinationBuilding = BuildingType.Shelter;

        evacTask.agentChoices.Add(multiChoice);

        Debug.Log("Created test multi-shelter delivery task");
    }


    [ContextMenu("Print Task Statistics")]
    public void PrintTaskStatistics()
    {
        Debug.Log("=== TASK STATISTICS ===");
        Debug.Log($"Active Tasks: {activeTasks.Count}");
        Debug.Log($"Completed Tasks: {completedTasks.Count}");

        foreach (TaskType type in Enum.GetValues(typeof(TaskType)))
        {
            int count = GetTasksByType(type).Count;
            Debug.Log($"{type} Tasks: {count}");
        }
    }

    /// <summary>
    /// NEW: Debug method to test community task generation
    /// </summary>
    [ContextMenu("Debug: Test Community Task Generation")]
    public void DebugTestCommunityTasks()
    {
        PrebuiltBuilding[] communities = FindObjectsOfType<PrebuiltBuilding>()
            .Where(pb => pb.GetPrebuiltType() == PrebuiltBuildingType.Community).ToArray();

        Debug.Log($"Found {communities.Length} communities:");

        foreach (PrebuiltBuilding community in communities)
        {
            Debug.Log($"  - {community.name} (Population: {community.GetCurrentPopulation()})");

            // Create a test task for each community
            GameTask testTask = CreateTask($"Test Transport from {community.name}",
                                         TaskType.Demand,
                                         community.name,
                                         $"Test task specifically for {community.name}");

            testTask.roundsRemaining = 3;

            // Add simple transport choice for testing
            AgentChoice transportChoice = new AgentChoice(1, "Transport people to shelter");
            transportChoice.triggersDelivery = true;
            transportChoice.deliveryCargoType = ResourceType.Population;
            transportChoice.deliveryQuantity = 2;
            transportChoice.sourceType = DeliverySourceType.RequestingFacility;
            transportChoice.destinationType = DeliveryDestinationType.SpecificBuilding;
            transportChoice.destinationBuilding = BuildingType.Shelter;
            testTask.agentChoices.Add(transportChoice);
        }

        Debug.Log($"Created {communities.Length} test tasks");
    }

    /// <summary>
    /// NEW: Debug method to test per-facility probability triggers
    /// </summary>
    [ContextMenu("Debug: Test Per-Facility Probability")]
    public void DebugTestPerFacilityProbability()
    {
        PrebuiltBuilding[] communities = FindObjectsOfType<PrebuiltBuilding>()
            .Where(pb => pb.GetPrebuiltType() == PrebuiltBuildingType.Community).ToArray();
        
        Debug.Log($"=== TESTING PER-FACILITY PROBABILITY ===");
        Debug.Log($"Found {communities.Length} communities for testing");
        
        // Simulate probability triggers for each community
        for (int round = 1; round <= 3; round++)
        {
            Debug.Log($"\n--- Round {round} ---");
            
            foreach (PrebuiltBuilding community in communities)
            {
                // Simulate 50% probability for each community independently
                SnapshotDebug.Mark("draw:TaskSystem.coinflip");
                SnapshotDebug.Mark("draw:Task.coinflip");
                bool triggered = UnityEngine.Random.Range(0f, 1f) < 0.5f;
                
                if (triggered)
                {
                    Debug.Log($"✅ {community.name}: TRIGGERED (creating task)");
                    
                    GameTask testTask = CreateTask($"Transport Request R{round}", 
                                                TaskType.Demand, 
                                                community.name, 
                                                $"Round {round} transport request from {community.name}");
                    testTask.roundsRemaining = 2;
                }
                else
                {
                    Debug.Log($"❌ {community.name}: NOT triggered");
                }
            }
        }
    }

    /// <summary>
    /// NEW: Debug method to test resource triggers per facility
    /// </summary>
    [ContextMenu("Debug: Test Per-Facility Resource Triggers")]
    public void DebugTestPerFacilityResourceTriggers()
    {
        PrebuiltBuilding[] communities = FindObjectsOfType<PrebuiltBuilding>()
            .Where(pb => pb.GetPrebuiltType() == PrebuiltBuildingType.Community).ToArray();

        Debug.Log($"=== TESTING PER-FACILITY RESOURCE TRIGGERS ===");

        foreach (PrebuiltBuilding community in communities)
        {
            int population = community.GetCurrentPopulation();
            int capacity = community.GetPopulationCapacity();

            Debug.Log($"{community.name}: Population {population}/{capacity}");

            // Test different resource conditions
            bool isEmpty = (population == 0);
            bool isFull = (population >= capacity);
            bool hasMany = (population > 5);
            bool hasFew = (population < 3);

            Debug.Log($"  - Empty: {isEmpty}");
            Debug.Log($"  - Full: {isFull}");
            Debug.Log($"  - Has Many (>5): {hasMany}");
            Debug.Log($"  - Has Few (<3): {hasFew}");

            // Create tasks based on conditions (for testing)
            if (hasMany)
            {
                GameTask task = CreateTask($"Overcrowding at {community.name}",
                                        TaskType.Emergency,
                                        community.name,
                                        $"{community.name} has {population} people - needs evacuation");
                task.roundsRemaining = 1;
            }
        }
    }

    // ============================================================================
    // LLM INTEGRATION METHODS
    // ============================================================================

    /// <summary>
    /// Get comprehensive game state for LLM decision making
    /// </summary>
    public GameStatePayload GetCurrentGameState(int taskId = -1)
    {
        GameStatePayload state = new GameStatePayload();

        // Backstop: get_game_state must never throw (a throw makes the gym return an
        // error and abort the episode). If any sub-builder hits a stray NRE despite
        // its own guards, return the partially-populated state instead.
        try
        {

        // Session Info
        state.sessionInfo = GetSessionInfo();

        // Satisfaction and Budget
        state.satisfactionAndBudget = GetSatisfactionAndBudgetState();

        // Task Context (if specific task requested)
        if (taskId >= 0)
        {
            GameTask task = GetTaskById(taskId);
            if (task != null)
            {
                state.taskContext = GetTaskContextFromTask(task);
            }
        }

        // All Active Tasks
        state.allActiveTasks = GetAllActiveTaskContexts();

        // Reward metrics (raw cumulative quantities; Python computes the score)
        state.rewardMetrics = RewardMetricsTracker.Instance?.BuildPayload();

        // Map State
        state.mapState = GetMapState();

        // Environmental Conditions
        state.environmentalConditions = GetEnvironmentalConditions();

        // Distributed Resources
        state.distributedResources = GetDistributedResources();

        // Logistics
        state.logistics = GetLogisticsState();

        // Pending effects, finished-day summaries and the motel rate (LLM observation; read-only).
        state.pendingEffects = GetPendingEffects();
        state.dailyReports = GetDailyReportSummaries();
        var motelCost = FindObjectOfType<MotelCostManager>();
        state.motelCostPerPersonPerDay = motelCost != null ? motelCost.costPerPersonPerDay : 0f;
        state.scenario = new ScenarioInfo
        {
            mapHash = GameConfigLoader.MapHash ?? "",
            mapStatus = GameConfigLoader.MapStatus ?? "",
            mapUrl = GameConfigLoader.MapUrl ?? "",
            paramSource = GameConfigLoader.Instance != null ? GameConfigLoader.Instance.ConfigSource : "",
            seed = GymServerManager.ActiveSeed,
        };

        // Daily Metrics
        state.dailyMetrics = GetDailyMetrics();

        // Workforce State
        state.workforceState = GetWorkforceState();

        // Construction State
        state.constructionState = GetConstructionState();

        }
        catch (System.Exception e)
        {
            Debug.LogWarning($"[TaskSystem] GetCurrentGameState hit an error; returning partial state: {e.Message}");
        }

        return state;
    }

    private SessionInfo GetSessionInfo()
    {
        SessionInfo info = new SessionInfo();

        if (GlobalClock.Instance != null)
        {
            info.currentDay = GlobalClock.Instance.GetCurrentDay();
            info.currentRound = GlobalClock.Instance.GetCurrentTimeSegment();
            // GetFormattedTime may not exist, use fallback
            info.currentGameTime = $"Day {info.currentDay}, Round {info.currentRound}";
            info.simulationSpeed = GlobalClock.Instance.IsSimulationRunning() ? 1.0f : 0.0f;
            info.isPaused = !GlobalClock.Instance.IsSimulationRunning();

            // Finite-horizon terminal: game is over once the last round of finalDay
            // has run (EndGamePanel condition is Day finalDay, segment >= 4) or the
            // clock has already rolled past finalDay.
            int finalDay = GlobalClock.Instance.lastDay;   // the configured horizon (BUG_REPORTS B33)
            info.finalDay = finalDay;
            info.roundsPerDay = GlobalClock.Instance.roundsPerDay;
            info.isGameOver = info.currentDay > finalDay
                              || (info.currentDay == finalDay && info.currentRound >= GlobalClock.Instance.roundsPerDay);
        }

        return info;
    }

    

    private SatisfactionAndBudgetState GetSatisfactionAndBudgetState()
    {
        SatisfactionAndBudgetState state = new SatisfactionAndBudgetState();

        if (SatisfactionAndBudget.Instance != null)
        {
            state.satisfaction = (int)SatisfactionAndBudget.Instance.GetCurrentSatisfaction();
            state.budget = SatisfactionAndBudget.Instance.GetCurrentBudget();
            state.efficiency = SatisfactionAndBudget.Instance.GetCurrentEfficiency();
        }
        else
        {
            // Default values if system not available
            state.satisfaction = 5000;
            state.budget = 8000;
        }

        return state;
    }

    private TaskContext GetTaskContextFromTask(GameTask task)
    {
        // [food_amount] as the player sees it after the panel refreshes the task (live need).
        int? liveFood = LiveFoodNeed(task);
        List<TaskChoiceBrief> choices = null;
        if (task.agentChoices != null && task.agentChoices.Count > 0)
        {
            choices = new List<TaskChoiceBrief>();
            foreach (AgentChoice c in task.agentChoices)
            {
                // B5/D5: don't offer a population-relocation choice whose destination(s) can't
                // house anyone right now (no shelter/motel space). Same shelter/motel derivation
                // as ExecuteClientRelocation. NOTE: this gate is only for shelter/motel relocation —
                // a "send to casework site" choice (destination CaseworkSite) is return-home
                // processing, NOT a shelter relocation, so it must NOT be gated on shelter space.
                if (c.deliveryCargoType == ResourceType.Population && (c.triggersDelivery || c.immediateDelivery)
                        && c.destinationBuilding != BuildingType.CaseworkSite
                        && ClientRelocationHandler.Instance != null)
                {
                    bool toShelter = c.destinationType != DeliveryDestinationType.SpecificPrebuilt
                                  || c.destinationPrebuilt != PrebuiltBuildingType.Motel;
                    bool toMotel   = c.destinationType == DeliveryDestinationType.SpecificPrebuilt
                                  && c.destinationPrebuilt == PrebuiltBuildingType.Motel;
                    if (!toShelter && !toMotel) { toShelter = true; toMotel = true; }
                    if (!ClientRelocationHandler.Instance.HasDestinationSpace(task, toShelter, toMotel))
                        continue;
                }
                var brief = new TaskChoiceBrief { choiceId = c.choiceId,
                                                  displayIndex = task.agentChoices.IndexOf(c) + 1,
                                                  choiceText = task.ResolvePlaceholders(c.choiceText, plainFacilityName: true, foodAmountOverride: liveFood) };
                // Forward structured destination so Python policies don't need to parse choiceText.
                // CaseworkSite is checked first: a casework choice's name includes the client group
                // name, which may contain "Motel" or "Shelter" (the group's origin) and would
                // confuse any substring-based classification.
                if (c.triggersDelivery || c.immediateDelivery)
                {
                    if (c.destinationBuilding == BuildingType.CaseworkSite)
                        brief.destinationCategory = "CaseworkSite";
                    else if (c.destinationType == DeliveryDestinationType.SpecificPrebuilt
                             && c.destinationPrebuilt == PrebuiltBuildingType.Motel)
                        brief.destinationCategory = "Motel";
                    else
                        brief.destinationCategory = c.destinationBuilding.ToString();
                    // Population-based food choices author 0 and resolve against the destination's
                    // need at execution; agents get the number a human reads in the button.
                    brief.deliveryQuantity = c.deliveryQuantity;
                    if (c.quantityType == DeliveryQuantityType.PopulationBased && FoodDeliveryHandler.Instance != null)
                    {
                        MonoBehaviour dest = FindTriggeringFacility(task);
                        if (dest != null) brief.deliveryQuantity = FoodDeliveryHandler.Instance.ResolveQuantity(c, dest);
                    }
                    brief.immediateDelivery = c.immediateDelivery;
                    brief.triggersDelivery = c.triggersDelivery;
                }
                // Sparse impacts: the choice's non-zero consequences, so the agent can reason about
                // budget/satisfaction tradeoffs. A priced delivery reports what it will actually
                // charge (AgentChoice.ChargedBudget, as the GUI charges it), not its authored
                // placeholder.
                if (c.choiceImpacts != null && c.choiceImpacts.Count > 0)
                {
                    brief.impacts = new List<ChoiceImpactBrief>();
                    foreach (TaskImpact imp in c.choiceImpacts)
                    {
                        float v = imp.impactType == ImpactType.Budget
                            ? c.ChargedBudget(imp.value, brief.deliveryQuantity) : imp.value;
                        if (v != 0)
                            brief.impacts.Add(new ChoiceImpactBrief { type = imp.impactType.ToString(), value = Mathf.RoundToInt(v) });
                    }
                }
                // The player's panel greys out a choice that cannot be carried out now; mark it the same way.
                try
                {
                    if (!TaskDetailUI.IsChoiceFeasibleFor(task, c, out string whyNot))
                    {
                        brief.feasible = false;
                        brief.unavailableReason = whyNot;
                    }
                }
                catch (System.Exception e) { Debug.LogWarning($"[TaskSystem] feasibility check failed for task {task.taskId}: {e.Message}"); }
                choices.Add(brief);
            }
        }

        return new TaskContext
        {
            taskId = task.taskId,
            stableTaskId = task.stableTaskId,
            // Placeholders ([facility_name_plain], [food_amount], ...) are resolved for agents exactly
            // as the UI resolves them for humans; the raw template never leaves the game.
            taskTitle = task.ResolvePlaceholders(task.taskTitle, plainFacilityName: true, foodAmountOverride: liveFood),
            taskDescription = task.ResolvePlaceholders(task.description, plainFacilityName: true, foodAmountOverride: liveFood),
            taskType = task.taskType.ToString(),
            affectedFacility = task.affectedFacility,
            roundsRemaining = task.roundsRemaining,
            messages = task.agentMessages
                .Where(m => m != null && !string.IsNullOrEmpty(m.messageText))
                .Select(m => task.ResolvePlaceholders(m.messageText, plainFacilityName: true, foodAmountOverride: liveFood))
                .ToList(),
            choices = choices
        };
    }

    private MapState GetMapState()
    {
        MapState mapState = new MapState();
        mapState.facilities = new List<FacilityState>();
        mapState.vehicles = new List<VehicleState>();

        // Defensive net: a stray destroyed-object deref must never fail the whole
        // gym get_game_state. Collect what we can; return partial state on error.
        try
        {
        // Collect building states
        Building[] buildings = FindObjectsOfType<Building>();
        foreach (Building building in buildings)
        {
            FacilityState facilityState = new FacilityState();
            // Use the SAME human-facing display name the player sees in the UI
            // (FacilityInfoPanel uses GetDisplayName()), so officers and the human
            // refer to facilities by one shared name. FindBuildingByName still
            // resolves either the display name or the raw GameObject name.
            facilityState.facilityName = building.GetDisplayName();
            facilityState.facilityType = "Building";
            facilityState.buildingType = building.GetBuildingType().ToString();
            facilityState.isOperational = building.IsOperational();
            facilityState.position = new Vector3Serializable(building.transform.position);

            // Get resource storage
            BuildingResourceStorage storage = building.GetComponent<BuildingResourceStorage>();
            if (storage != null)
            {
                facilityState.resources = new ResourceInventory
                {
                    foodPacks = storage.GetResourceAmount(ResourceType.FoodPacks),
                    foodPacksCapacity = storage.GetResourceCapacity(ResourceType.FoodPacks),
                    population = storage.GetResourceAmount(ResourceType.Population),
                    populationCapacity = storage.GetResourceCapacity(ResourceType.Population)
                };
                facilityState.currentPopulation = storage.GetResourceAmount(ResourceType.Population);
                facilityState.populationCapacity = storage.GetResourceCapacity(ResourceType.Population);
            }
            else
            {
                facilityState.resources = new ResourceInventory();
            }

            // Get building status and worker assignments
            facilityState.buildingStatus = building.GetCurrentStatus().ToString();
            facilityState.assignedWorkforce = building.GetAssignedWorkforce();
            facilityState.requiredWorkforce = building.GetRequiredWorkforce();
            facilityState.originalSiteId = building.GetOriginalSiteId();
            facilityState.incomingPopulation = IncomingPopulation(building);

            mapState.facilities.Add(facilityState);
        }

        // Collect prebuilt building states
        PrebuiltBuilding[] prebuilts = FindObjectsOfType<PrebuiltBuilding>();
        foreach (PrebuiltBuilding prebuilt in prebuilts)
        {
            FacilityState facilityState = new FacilityState();
            // Match the human-facing name (communities/motels/etc. are named via
            // SetBuildingName); fall back to the GameObject name if unset.
            facilityState.facilityName = !string.IsNullOrEmpty(prebuilt.GetBuildingName())
                ? prebuilt.GetBuildingName() : prebuilt.name;
            facilityState.facilityType = "Prebuilt";
            facilityState.buildingType = prebuilt.GetPrebuiltType().ToString();
            facilityState.isOperational = true;
            facilityState.position = new Vector3Serializable(prebuilt.transform.position);
            facilityState.currentPopulation = prebuilt.GetCurrentPopulation();
            facilityState.populationCapacity = prebuilt.GetPopulationCapacity();

            // Get resource storage if available
            BuildingResourceStorage storage = prebuilt.GetResourceStorage();
            if (storage != null)
            {
                facilityState.resources = new ResourceInventory
                {
                    foodPacks = storage.GetResourceAmount(ResourceType.FoodPacks),
                    foodPacksCapacity = storage.GetResourceCapacity(ResourceType.FoodPacks),
                    population = prebuilt.GetCurrentPopulation(),
                    populationCapacity = prebuilt.GetPopulationCapacity()
                };
            }
            else
            {
                facilityState.resources = new ResourceInventory
                {
                    population = prebuilt.GetCurrentPopulation(),
                    populationCapacity = prebuilt.GetPopulationCapacity()
                };
            }

            facilityState.incomingPopulation = IncomingPopulation(prebuilt);
            mapState.facilities.Add(facilityState);
        }

        // Calculate total population
        mapState.totalPopulation = prebuilts.Sum(pb => pb.GetCurrentPopulation());

        // Collect vehicle states
        Vehicle[] vehicles = FindObjectsOfType<Vehicle>();
        foreach (Vehicle vehicle in vehicles)
        {
            VehicleState vehicleState = new VehicleState();
            vehicleState.vehicleName = vehicle.GetVehicleName();
            vehicleState.vehicleStatus = vehicle.GetCurrentStatus().ToString();
            vehicleState.currentCapacity = vehicle.GetCurrentLoad();
            vehicleState.maxCapacity = vehicle.GetMaxCapacity();
            vehicleState.currentCargo = vehicle.GetCurrentCargoType().ToString();

            if (vehicle.currentTask != null)
            {
                // Unity null-check (not ?.): a deconstructed source/destination is a
                // fake-null destroyed object that passes ?. but throws on .name.
                var src = vehicle.currentTask.GetSource();
                var dst = vehicle.currentTask.GetDestination();
                string srcName = src != null ? src.name : "Unknown";
                string dstName = dst != null ? dst.name : "Unknown";
                vehicleState.currentTask = $"{vehicle.currentTask.cargoType} delivery: {srcName} → {dstName}";
            }
            else
            {
                vehicleState.currentTask = "None";
            }

            mapState.vehicles.Add(vehicleState);
        }

        // Flood state
        mapState.floodState = GetFloodState();
        mapState.mapGrid = GetMapGrid();

        // Collect abandoned sites
        mapState.abandonedSites = new List<AbandonedSiteState>();
        AbandonedSite[] abandonedSites = FindObjectsOfType<AbandonedSite>();
        foreach (AbandonedSite site in abandonedSites)
        {
            if (site.IsAvailable())
            {
                AbandonedSiteState siteState = new AbandonedSiteState
                {
                    siteId = site.GetId(),
                    siteName = site.name,
                    isAvailable = site.IsAvailable(),
                    position = new Vector3Serializable(site.transform.position)
                };
                mapState.abandonedSites.Add(siteState);
            }
        }
        }
        catch (System.Exception e)
        {
            Debug.LogWarning($"[TaskSystem] GetMapState failed; returning partial map state: {e.Message}");
        }

        return mapState;
    }

    private FloodState GetFloodState()
    {
        FloodState floodState = new FloodState();
        floodState.isActive = false;
        floodState.affectedRoads = 0;
        floodState.blockedRoutes = new List<string>();
        floodState.waterLevel = 0f;

        // Check if FloodSystem exists
        FloodSystem floodSystem = FindObjectOfType<FloodSystem>();
        if (floodSystem != null)
        {
            int floodTileCount = floodSystem.GetFloodTileCount();
            floodState.isActive = floodTileCount > 0;
            floodState.waterLevel = floodTileCount;
            floodState.floodedTiles = Cells(floodSystem.GetAllFloodPositions());
        }

        return floodState;
    }

    static List<GridCell> Cells(IEnumerable<Vector3Int> tiles) =>
        tiles.OrderBy(t => t.x).ThenBy(t => t.y).Select(t => new GridCell { x = t.x, y = t.y }).ToList();

    /// <summary>The static map (MapGrid). Rebuilt per export: MapConfigApplier can repaint the
    /// terrain after load, and a 28x20 scan is negligible next to the rest of the payload.</summary>
    private MapGrid GetMapGrid()
    {
        FloodSystem fs = FindObjectOfType<FloodSystem>();
        if (fs == null || fs.groundTilemap == null) return null;
        RoadTilemapManager rm = FindObjectOfType<RoadTilemapManager>();
        BoundsInt b = fs.groundTilemap.cellBounds;
        return new MapGrid
        {
            xMin = b.xMin, yMin = b.yMin, width = b.size.x, height = b.size.y,
            river = Cells(fs.GetAllRiverPositions()),
            forest = Cells(fs.GetBlockingTiles()),
            roads = rm != null ? Cells(rm.GetAllRoadPositions()) : new List<GridCell>(),
        };
    }

    private EnvironmentalConditions GetEnvironmentalConditions()
    {
        EnvironmentalConditions conditions = new EnvironmentalConditions();

        // Count damaged vehicles
        Vehicle[] vehicles = FindObjectsOfType<Vehicle>();
        conditions.damagedVehicles = vehicles.Count(v => v.GetCurrentStatus() == VehicleStatus.Damaged);

        // Check flooding
        FloodSystem floodSystem = FindObjectOfType<FloodSystem>();
        if (floodSystem != null)
        {
            int floodTileCount = floodSystem.GetFloodTileCount();
            conditions.isFlooding = floodTileCount > 0;
        }
        else
        {
            conditions.isFlooding = false;
        }

        conditions.weatherCondition = conditions.isFlooding ? "Flooding" : "Clear";
        conditions.blockedRoads = 0; // Can be expanded if road blocking is tracked

        return conditions;
    }

    private DistributedResources GetDistributedResources()
    {
        DistributedResources resources = new DistributedResources();

        DeliverySystem deliverySystem = FindObjectOfType<DeliverySystem>();
        if (deliverySystem != null)
        {
            resources.completedDeliveryTasks = deliverySystem.GetCompletedTasks().Count;
            resources.activeDeliveryTasks = deliverySystem.GetActiveTasks().Count;

            // Calculate total food and population distributed from completed tasks
            List<DeliveryTask> completedTasks = deliverySystem.GetCompletedTasks();
            resources.totalFoodDistributed = completedTasks
                .Where(t => t.cargoType == ResourceType.FoodPacks)
                .Sum(t => t.quantity);
            resources.totalPopulationRelocated = completedTasks
                .Where(t => t.cargoType == ResourceType.Population)
                .Sum(t => t.quantity);
        }

        return resources;
    }

    /// <summary>People already on their way to <paramref name="target"/>: vehicle deliveries
    /// reserved for it plus clients walking in. The same two figures the game subtracts from free
    /// space when it decides whether a shelter or motel choice can be offered.</summary>
    static int IncomingPopulation(MonoBehaviour target)
    {
        if (target == null) return 0;
        int reserved = DeliverySystem.Instance != null
            ? DeliverySystem.Instance.GetReservedIncomingQuantity(target, ResourceType.Population) : 0;
        int walking = ClientRelocationHandler.Instance != null
            ? ClientRelocationHandler.Instance.GetPendingIncomingQuantity(target) : 0;
        return reserved + walking;
    }

    /// <summary>Time-delayed effects with their timing (see GameStatePayload.pendingEffects).
    /// Read-only: nothing here advances or consumes anything.</summary>
    List<PendingEffect> GetPendingEffects()
    {
        var list = new List<PendingEffect>();
        int today = GlobalClock.Instance != null ? GlobalClock.Instance.GetCurrentDay() : 0;

        if (BudgetAllocationManager.Instance != null)
            foreach (var p in BudgetAllocationManager.Instance.PendingAllocations)
                if (p != null)
                    list.Add(new PendingEffect { kind = "funding", description = p.label, amount = p.amount,
                                                 roundsRemaining = p.roundsRemaining, daysRemaining = -1 });
        // Not DelayedBudgetManager too: it is the Pending Actions panel's display copy of these
        // same allocations (TaskDetailUI.MirrorDelayedBudget), so listing both reported every
        // delayed fund twice — a $50,000 Storm Funding read as $100,000 in the pipeline.
        if (WorkerRequestSystem.Instance != null)
            foreach (var r in WorkerRequestSystem.Instance.GetActiveRequestTasks())
                if (r != null && !r.isCompleted)
                    list.Add(new PendingEffect { kind = "workers_arriving", description = r.workerType.ToString(),
                                                 quantity = r.workerCount, roundsRemaining = -1,
                                                 daysRemaining = Mathf.Max(0, r.arrivalDay - today) });
        if (WorkerTrainingSystem.Instance != null)
            foreach (var t in WorkerTrainingSystem.Instance.GetActiveTrainingTasks())
                if (t != null && !t.isCompleted)
                    list.Add(new PendingEffect { kind = "training", description = "untrained to trained",
                                                 quantity = t.workerCount, roundsRemaining = -1,
                                                 daysRemaining = Mathf.Max(0, t.completionDay - today) });
        foreach (Building b in FindObjectsOfType<Building>())
            if (b != null && b.GetCurrentStatus() == BuildingStatus.UnderConstruction)
                list.Add(new PendingEffect { kind = "construction", description = b.GetBuildingType().ToString(),
                                             target = b.GetDisplayName(),
                                             roundsRemaining = b.GetConstructionRoundsRemaining(), daysRemaining = -1 });
        return list;
    }

    /// <summary>Compact per-day summaries of every finished day's report.</summary>
    List<DailyReportSummary> GetDailyReportSummaries()
    {
        var list = new List<DailyReportSummary>();
        var drd = DailyReportData.Instance;
        int today = GlobalClock.Instance != null ? GlobalClock.Instance.GetCurrentDay() : 0;
        if (drd == null) return list;
        for (int day = 1; day < today; day++)
        {
            if (!drd.TryGetHistoricalReport(day, out DailyReportMetrics m) || m == null) continue;
            list.Add(new DailyReportSummary
            {
                day = day,
                completedTasks = m.completedTasks, totalTasks = m.totalTasks, expiredTasks = m.expiredTasks,
                foodProduced = m.foodProduced, foodDelivered = m.foodDelivered, foodWasted = m.foodWasted,
                foodNeeded = m.foodNeededToday, foodConsumed = m.foodConsumedTotalToday,
                shelterOccupancyRate = m.shelterOccupancyRate, idleWorkers = m.idleWorkers,
                startingBudget = m.startingBudget, budgetSpent = m.budgetSpent,
                budgetReceived = m.budgetReceived, endingBudget = m.endingBudget,
                satisfactionChange = m.satisfactionChange,
            });
        }
        return list;
    }

    private Logistics GetLogisticsState()
    {
        Logistics logistics = new Logistics();
        logistics.activeDeliveries = new List<ActiveDelivery>();
        logistics.pendingRelocations = new List<PendingRelocation>();
        if (ClientRelocationHandler.Instance != null)
            foreach (var r in ClientRelocationHandler.Instance.GetPendingRelocations())
                logistics.pendingRelocations.Add(new PendingRelocation
                {
                    taskId = r.parentTask != null ? r.parentTask.taskId : -1,
                    source = r.source != null ? r.source.name : "?",
                    destination = r.destination != null ? r.destination.name : "?",
                    quantity = r.quantity,
                    roundsRemaining = r.roundsRemaining
                });

        // Defensive throughout: this runs on every gym get_game_state. A null vehicle
        // or dangling delivery task (e.g. left by an aborted delivery) must NOT throw,
        // or the gym's state request never returns and the episode hangs.
        try
        {
            Vehicle[] vehicles = FindObjectsOfType<Vehicle>();
            // VehicleStatus uses Idle, not Available
            logistics.availableVehicles = vehicles.Count(v => v != null && v.GetCurrentStatus() == VehicleStatus.Idle);
            logistics.vehiclesInTransit = vehicles.Count(v => v != null && v.GetCurrentStatus() == VehicleStatus.InTransit);
            logistics.damagedVehicles = vehicles.Count(v => v != null && v.GetCurrentStatus() == VehicleStatus.Damaged);

            // Collect active deliveries
            DeliverySystem deliverySystem = FindObjectOfType<DeliverySystem>();
            if (deliverySystem != null)
            {
                List<DeliveryTask> activeTasks = deliverySystem.GetActiveTasks();
                if (activeTasks != null)
                {
                    foreach (DeliveryTask task in activeTasks)
                    {
                        if (task == null) continue;
                        ActiveDelivery delivery = new ActiveDelivery();
                        delivery.deliveryId = task.taskId;
                        delivery.cargoType = task.cargoType.ToString();
                        delivery.quantity = task.quantity;
                        // Use GetSource() and GetDestination() methods
                        delivery.source = task.GetSource()?.name ?? "Unknown";
                        delivery.destination = task.GetDestination()?.name ?? "Unknown";
                        delivery.status = "Active"; // DeliveryTask doesn't have status field
                        delivery.progress = 0.5f; // Could be calculated from vehicle position if needed

                        logistics.activeDeliveries.Add(delivery);
                    }
                }
            }
        }
        catch (System.Exception e)
        {
            Debug.LogWarning($"[TaskSystem] GetLogisticsState failed; returning partial logistics: {e.Message}");
        }

        return logistics;
    }

    private DailyMetrics GetDailyMetrics()
    {
        DailyMetrics metrics = new DailyMetrics();

        // Satisfaction and Budget
        if (SatisfactionAndBudget.Instance != null)
        {
            metrics.currentSatisfaction = (int)SatisfactionAndBudget.Instance.GetCurrentSatisfaction();
            metrics.currentBudget = (int)SatisfactionAndBudget.Instance.GetCurrentBudget();
        }

        // Task metrics
        metrics.activeTasks = activeTasks.Count;
        metrics.tasksCompleted = completedTasks.Count(t => t.status == TaskStatus.Completed);
        metrics.tasksExpired = completedTasks.Count(t => t.status == TaskStatus.Expired);
        metrics.tasksIncomplete = completedTasks.Count(t => t.status == TaskStatus.Incomplete);

        return metrics;
    }

    private List<TaskContext> GetAllActiveTaskContexts()
    {
        List<TaskContext> taskContexts = new List<TaskContext>();

        // Only surface tasks the human UI would show as open (Active). Resolved tasks left in
        // activeTasks with status InProgress (SetTaskInProgress does NOT remove them) must drop
        // out of the officer observation, mirroring CategoryTaskManager's Active-only filter.
        foreach (GameTask task in activeTasks.Where(t => t.status == TaskStatus.Active))
        {
            taskContexts.Add(GetTaskContextFromTask(task));
        }

        return taskContexts;
    }

    private WorkforceState GetWorkforceState()
    {
        WorkforceState workforceState = new WorkforceState();

        if (WorkerSystem.Instance != null)
        {
            WorkerStatistics stats = WorkerSystem.Instance.GetWorkerStatistics();

            workforceState.freeTrainedWorkers = stats.trainedFree;
            workforceState.freeUntrainedWorkers = stats.untrainedFree;
            workforceState.workingTrainedWorkers = stats.trainedWorking;
            workforceState.workingUntrainedWorkers = stats.untrainedWorking;
            workforceState.trainedWorkersNotArrived = stats.trainedNotArrived;
            workforceState.untrainedWorkersNotArrived = stats.untrainedNotArrived;
            workforceState.untrainedWorkersInTraining = stats.untrainedTraining;
            workforceState.totalTrainedWorkers = stats.GetTotalTrained();
            workforceState.totalUntrainedWorkers = stats.GetTotalUntrained();
            workforceState.totalAvailableWorkforce = WorkerSystem.Instance.GetTotalAvailableWorkforce();
            workforceState.totalWorkforceCapacity = WorkerSystem.Instance.GetTotalWorkforce();
            workforceState.newWorkersHiredToday = WorkerSystem.Instance.GetNewWorkersHiredToday();
        }

        // Get worker costs from WorkerRequestSystem
        WorkerRequestSystem workerRequestSystem = FindObjectOfType<WorkerRequestSystem>();
        if (workerRequestSystem != null)
        {
            workforceState.untrainedWorkerCost = workerRequestSystem.untrainedWorkerCost;
            workforceState.trainedWorkerCost = workerRequestSystem.trainedWorkerCost;
        }
        else
        {
            // Default values if system not found
            workforceState.untrainedWorkerCost = 100;
            workforceState.trainedWorkerCost = 500;
        }

        // Get training info from WorkerTrainingSystem
        WorkerTrainingSystem trainingSystem = FindObjectOfType<WorkerTrainingSystem>();
        if (trainingSystem != null)
        {
            workforceState.trainingCostPerWorker = trainingSystem.trainingCostPerWorker;
            workforceState.trainingDurationDays = trainingSystem.trainingDurationDays;
        }
        else
        {
            // Default values if system not found
            workforceState.trainingCostPerWorker = 50;
            workforceState.trainingDurationDays = 3;
        }

        return workforceState;
    }

    private ConstructionState GetConstructionState()
    {
        ConstructionState constructionState = new ConstructionState();
        constructionState.availableSites = new List<AbandonedSiteState>();
        constructionState.buildingsUnderConstruction = new List<string>();
        constructionState.buildingsNeedingWorkers = new List<string>();

        // Collect available sites
        AbandonedSite[] abandonedSites = FindObjectsOfType<AbandonedSite>();
        foreach (AbandonedSite site in abandonedSites)
        {
            if (site.IsAvailable())
            {
                AbandonedSiteState siteState = new AbandonedSiteState
                {
                    siteId = site.GetId(),
                    siteName = site.name,
                    isAvailable = site.IsAvailable(),
                    position = new Vector3Serializable(site.transform.position)
                };
                constructionState.availableSites.Add(siteState);
            }
        }

        // Find BuildingSystem for construction info
        BuildingSystem buildingSystem = FindObjectOfType<BuildingSystem>();
        if (buildingSystem != null)
        {
            // Get buildings under construction
            List<Building> underConstruction = buildingSystem.GetBuildingsUnderConstruction();
            foreach (Building building in underConstruction)
            {
                constructionState.buildingsUnderConstruction.Add(building.name);
            }

            // Get buildings needing workers
            List<Building> needingWorkers = buildingSystem.GetBuildingsNeedingWorkers();
            foreach (Building building in needingWorkers)
            {
                constructionState.buildingsNeedingWorkers.Add(building.name);
            }

            // Get construction costs (assuming same cost for all buildings)
            constructionState.buildingConstructionCost = buildingSystem.shelterConstructionCost;
            constructionState.constructionTimeDays = buildingSystem.constructionRounds;
            constructionState.deconstructionTimeDays = 3.0f; // Default deconstruction time
        }
        else
        {
            // Default values if BuildingSystem not found
            constructionState.buildingConstructionCost = 1000;
            constructionState.constructionTimeDays = 4f;
            constructionState.deconstructionTimeDays = 3.0f;
        }

        return constructionState;
    }

    /// <summary>
    /// Apply LLM-generated task content to an existing task
    /// </summary>
    public void ApplyLLMTaskContent(LLMTaskContent llmContent)
    {
        if (llmContent == null)
        {
            Debug.LogError("ApplyLLMTaskContent called with null content");
            return;
        }

        // Find the task by ID
        GameTask task = GetTaskById(llmContent.taskId);
        if (task == null)
        {
            Debug.LogError($"Task with ID {llmContent.taskId} not found");
            return;
        }

        ApplyLLMTaskContent(task, llmContent);
    }

    /// <summary>
    /// Apply LLM content to a SPECIFIC task instance. Required for multi-agent
    /// choice proposals: every officer's proposal shares taskId == -1, so resolving
    /// the target by id (GetTaskById) would return whichever officer's -1 task is
    /// first in the list, cross-wiring one officer's proposal onto another's task in
    /// multi-officer scenarios. Callers that already hold the exact task (e.g.
    /// WebSocketManager.HandleChoicesProposal via GetOrCreateMultiAgentTask) pass it
    /// here directly.
    /// </summary>
    public void ApplyLLMTaskContent(GameTask task, LLMTaskContent llmContent)
    {
        if (task == null || llmContent == null)
        {
            Debug.LogError("ApplyLLMTaskContent(task, content) called with a null argument");
            return;
        }

        Debug.Log($"Applying LLM content to task: {task.taskTitle}");

        // Clear existing agent messages and choices
        task.agentMessages.Clear();
        task.agentChoices.Clear();
        task.numericalInputs.Clear();

        // Apply LLM-generated messages
        if (llmContent.messages != null)
        {
            foreach (string messageText in llmContent.messages)
            {
                Sprite agentIcon = GetOfficerAvatar(task.taskOfficer);
                task.agentMessages.Add(new AgentMessage(messageText, agentIcon));
            }
            Debug.Log($"Added {llmContent.messages.Count} agent messages");
        }

        // Apply LLM-generated choices
        if (llmContent.choices != null)
        {
            foreach (LLMAgentChoice llmChoice in llmContent.choices)
            {
                AgentChoice choice = ConvertLLMChoice(llmChoice, task);
                task.agentChoices.Add(choice);
            }
            Debug.Log($"Added {llmContent.choices.Count} agent choices");
        }

        // Apply LLM-generated numerical inputs
        if (llmContent.numericalInputs != null)
        {
            foreach (LLMNumericalInput llmInput in llmContent.numericalInputs)
            {
                AgentNumericalInput input = ConvertLLMNumericalInput(llmInput);
                task.numericalInputs.Add(input);
            }
            Debug.Log($"Added {llmContent.numericalInputs.Count} numerical inputs");
        }

        // Note: Multi-agent tasks appear in task list but don't auto-open
        // User clicks on the task to view the choices

        Debug.Log($"✅ Successfully applied LLM content to task {task.taskTitle}");
    }

    /// <summary>
    /// Convert LLM choice to Unity AgentChoice structure
    /// </summary>
    private AgentChoice ConvertLLMChoice(LLMAgentChoice llmChoice, GameTask task)
    {
        if (llmChoice == null)
        {
            Debug.LogError("[TaskSystem] ConvertLLMChoice called with null llmChoice");
            return new AgentChoice(0, "Invalid Choice");
        }

        AgentChoice choice = new AgentChoice(llmChoice.choiceId, llmChoice.choiceText ?? "");
        choice.agentReasoning = llmChoice.agentReasoning ?? "";

        // Convert impacts
        if (llmChoice.impacts != null)
        {
            foreach (LLMImpact llmImpact in llmChoice.impacts)
            {
                ImpactType impactType = ParseImpactType(llmImpact.type);
                choice.choiceImpacts.Add(new TaskImpact(impactType, llmImpact.value));
            }
        }

        // Convert delivery configuration
        if (llmChoice.delivery != null && llmChoice.delivery.triggers)
        {
            choice.triggersDelivery = true;

            // Parse cargo type
            choice.deliveryCargoType = ParseResourceType(llmChoice.delivery.cargoType);
            choice.deliveryQuantity = llmChoice.delivery.quantity;

            // Parse source and destination types
            choice.sourceType = ParseDeliverySourceType(llmChoice.delivery.sourceType);
            choice.destinationType = ParseDeliveryDestinationType(llmChoice.delivery.destinationType);

            // Set defaults based on types
            if (choice.sourceType == DeliverySourceType.AutoFind)
            {
                choice.prioritizeNearestSource = true;
            }
            if (choice.destinationType == DeliveryDestinationType.AutoFind)
            {
                choice.prioritizeNearestDestination = true;
            }
        }

        return choice;
    }

    /// <summary>
    /// Convert LLM numerical input to Unity structure
    /// </summary>
    private AgentNumericalInput ConvertLLMNumericalInput(LLMNumericalInput llmInput)
    {
        NumericalInputType inputType = ParseNumericalInputType(llmInput.inputType);

        AgentNumericalInput input = new AgentNumericalInput(
            llmInput.inputId,
            inputType,
            llmInput.defaultValue,
            llmInput.minValue,
            llmInput.maxValue
        );

        input.stepSize = llmInput.stepSize;

        // Override label if provided
        if (!string.IsNullOrEmpty(llmInput.inputLabel))
        {
            input.inputLabel = llmInput.inputLabel;
        }

        return input;
    }

    // Helper parsers
    private ImpactType ParseImpactType(string type)
    {
        try
        {
            return (ImpactType)System.Enum.Parse(typeof(ImpactType), type, true);
        }
        catch
        {
            Debug.LogWarning($"Unknown impact type: {type}, defaulting to Satisfaction");
            return ImpactType.Satisfaction;
        }
    }

    private ResourceType ParseResourceType(string type)
    {
        try
        {
            return (ResourceType)System.Enum.Parse(typeof(ResourceType), type, true);
        }
        catch
        {
            Debug.LogWarning($"Unknown resource type: {type}, defaulting to FoodPacks");
            return ResourceType.FoodPacks;
        }
    }

    private DeliverySourceType ParseDeliverySourceType(string type)
    {
        try
        {
            return (DeliverySourceType)System.Enum.Parse(typeof(DeliverySourceType), type, true);
        }
        catch
        {
            Debug.LogWarning($"Unknown source type: {type}, defaulting to AutoFind");
            return DeliverySourceType.AutoFind;
        }
    }

    private DeliveryDestinationType ParseDeliveryDestinationType(string type)
    {
        try
        {
            return (DeliveryDestinationType)System.Enum.Parse(typeof(DeliveryDestinationType), type, true);
        }
        catch
        {
            Debug.LogWarning($"Unknown destination type: {type}, defaulting to AutoFind");
            return DeliveryDestinationType.AutoFind;
        }
    }

    private NumericalInputType ParseNumericalInputType(string type)
    {
        try
        {
            return (NumericalInputType)System.Enum.Parse(typeof(NumericalInputType), type, true);
        }
        catch
        {
            Debug.LogWarning($"Unknown numerical input type: {type}, defaulting to Budget");
            return NumericalInputType.Budget;
        }
    }

public string ConvertSiteNamesToFriendly(string text)
{
    if (string.IsNullOrEmpty(text)) return text;

    Building[] buildings = UnityEngine.Object.FindObjectsOfType<Building>();

    var sortedBuildings = buildings.OrderByDescending(b => $"{b.GetBuildingType()}_{b.GetOriginalSiteId()}".Length);

    foreach (Building building in sortedBuildings)
    {
        string rawLlmToken = $"{building.GetBuildingType()}_{building.GetOriginalSiteId()}";

        string gameObjectName = building.name;

        string friendlyDisplayName = building.GetDisplayName();

        if (!string.IsNullOrEmpty(friendlyDisplayName))
        {
            if (text.Contains(rawLlmToken))
            {
                text = text.Replace(rawLlmToken, friendlyDisplayName);
            }
            if (text.Contains(gameObjectName))
            {
                text = text.Replace(gameObjectName, friendlyDisplayName);
            }
        }
    }

    return text;
}

}