using UnityEngine;
using UnityEngine.UI;
using TMPro;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using GameActions;

public partial class AgentConversationUI : MonoBehaviour
{
    public static AgentConversationUI Instance { get; private set; }

    [Header("Main Panel")]
    public GameObject mainPanel;
    public Button expandButton;
    public Sprite expandButtonShrinkSprite;
    public Sprite expandButtonExpandSprite;
    
    [Header("Agent Selection Bar")]
    public Button disasterOfficerButton;
    public Button foodMassCareButton;
    public Button lodgingMassCareButton;
    public Button workforceServiceButton;
    public Button externalRelationshipButton;
    public Image agentBarImage;
    public Sprite DefaultAgentBarImage;
    public Sprite ExpandedAgentBarImage;
    
    [Header("Expanded Panel")]
    public RectTransform expandedPanel;
    public float expandedWidth = 600f;
    public float collapsedWidth = 0f;
    public float animationDuration = 0.3f;
    public ScrollRect historicalTasksScrollView;
    public Transform historicalTasksContent;
    public GameObject historicalTaskButtonPrefab;
    
    [Header("Conversation Panel")]
    public ScrollRect conversationScrollView;
    public Transform conversationContent;
    
    [Header("Agent Message Prefabs")]
    public GameObject agentMessagePrefab;
    public GameObject agentChoicePrefab;

    [Header("Standing-order card (add_to_autonomy_list)")]
    [Tooltip("Fallback card background, 9-sliced (GlobalUI/DialgoueBG). Normally the card uses the chat bubble's own sprite and color.")]
    public Sprite autonomyCardSprite;
    [Tooltip("Round allow button with its check (Volunteer/Confirm Button).")]
    public Sprite autonomyAllowSprite;
    [Tooltip("Round deny button with its cross (Volunteer/Cancel Button).")]
    public Sprite autonomyDenySprite;
    [Tooltip("Wide Modify button, 9-sliced (Tasks/TaskCenter/Buttontemplate).")]
    public Sprite autonomyModifySprite;
    [Tooltip("Display face for the card title and the Modify label (Rakkas).")]
    public TMP_FontAsset autonomyTitleFont;
    public GameObject numericalInputPrefab;
    public GameObject playerMessagePrefab;
    
    [Header("Agent Notification Dots")]
    public GameObject disasterOfficerDot;
    public TextMeshProUGUI disasterOfficerCount;
    public GameObject foodMassCaresDot;
    public TextMeshProUGUI foodMassCareCount;
    public GameObject lodgingMassCaresDot;
    public TextMeshProUGUI lodgingMassCareCount;
    public GameObject workforceServiceDot;
    public TextMeshProUGUI workforceServiceCount;
    public GameObject externalRelationshipDot;
    public TextMeshProUGUI externalRelationshipCount;

    [Header("Action Buttons")]
    public Button confirmButton;

    [Header("Player Input")]
    public TMP_InputField playerInputField;
    public Button sendButton;

    [Header("UI Colors")]
    public Color activeAgentColor = Color.green;
    public Color inactiveAgentColor = Color.white;
    public Color inactiveTaskColor = Color.gray;
    public Color inactiveTaskTextColor = new Color(0.25f, 0.25f, 0.25f);
    public Color inProgressTaskColor = new Color(0.95f, 0.85f, 0.2f);       
    public Color inProgressTaskTextColor = new Color(0.35f, 0.28f, 0f);     
    public Color selectedTaskColor = new Color(0.3f, 0.6f, 1f);

    [Header("New Message Popup")]
    public GameObject newMessagePopup;
    public TextMeshProUGUI newMessageCountText;

    [Header("Debug")]
    public bool showDebugInfo = true;

    private TaskOfficer currentSelectedAgent = TaskOfficer.DisasterOfficer;

    /// <summary>Display name of the officer whose conversation is open, resolved through the
    /// router's roster so it matches what the player is actually reading (the enum slot name
    /// is often not the config's officer name). Used by the play-tester Flag Interaction
    /// control to record WHO the tester was talking to when the exchange went badly.</summary>
    public string CurrentOfficerName()
    {
        if (currentSelectedAgent == TeamChannel) return "Team";
        string slot = currentSelectedAgent.ToString();
        string name;
        if (WebSocketManager.OfficerRoster != null
            && WebSocketManager.OfficerRoster.TryGetValue(slot, out name)
            && !string.IsNullOrEmpty(name))
            return name;
        return slot;
    }
    private bool isExpanded = false;
    private bool isAnimating = false;
    private int newMessageCount = 0;
    private bool suppressScrollToBottom = false;
    private List<GameTask> currentAgentTasks = new List<GameTask>();
    private GameTask currentSelectedTask = null;
    private AgentChoice localSelectedChoice = null;
    private List<GameObject> currentHistoricalTaskButtons = new List<GameObject>();
    private Dictionary<GameTask, GameObject> taskButtonMap = new Dictionary<GameTask, GameObject>();
    private List<GameObject> currentConversationItems = new List<GameObject>();
    private TaskSystem taskSystem;

    // ── "officer is generating" waiting indicator ────────────────────────
    // Transient UI state (NOT conversation history): which officers currently
    // have an LLM turn in flight. The bubble is an ephemeral GameObject appended
    // below the conversation for the displayed officer only; on tab switch the
    // panel re-renders from history and RefreshTypingIndicator re-adds it if that
    // officer is still generating. Cleared when the officer's response frame
    // arrives, on director_turn (round end), or by a timeout backstop.
    private readonly HashSet<TaskOfficer> generatingOfficers = new HashSet<TaskOfficer>();

    /// <summary>True while any officer has a turn in flight (router officer_status / begin_round).
    /// GlobalClock asks before advancing the round, so the player can wait for round-start
    /// messages instead of racing past them.</summary>
    public bool AnyOfficerGenerating => generatingOfficers.Count > 0;

    // ── Chat view vs task view ───────────────────────────────────────────
    // Each officer's panel has a pinned "General Chat" entry at the top of its task list. The chat view
    // shows ONLY the officer conversation (messages, proposals); a task view shows only that
    // task. Previously the chat and the latest task shared one view, so the chat vanished when
    // the player clicked a task and the view jumped whenever a task completed.
    private bool viewingChat = true;
    private GameObject chatEntryButton;
    // Officers with messages the player has not seen in the chat view; shown as a dot on the
    // officer's tab and as "(new)" on the General Chat entry.
    private readonly HashSet<TaskOfficer> unreadChat = new HashSet<TaskOfficer>();
    private readonly Dictionary<TaskOfficer, GameObject> unreadDots = new Dictionary<TaskOfficer, GameObject>();
    // Live messages still typing out; a click inside the conversation finishes them.
    private readonly List<AgentMessageUI> typingMessages = new List<AgentMessageUI>();
    private readonly Dictionary<TaskOfficer, float> generatingDeadline = new Dictionary<TaskOfficer, float>();
    // What each busy officer is doing ("Checking tasks"), from the router's officer_status frames;
    // shown in the waiting bubble ahead of the dots.
    private readonly Dictionary<TaskOfficer, string> generatingActivity = new Dictionary<TaskOfficer, string>();
    private GameObject typingIndicatorItem;
    private Coroutine generatingWatchdog;
    // Backstop: an officer can end its turn without sending any client frame
    // (a silent turn). director_turn clears begin_round bubbles, but a lone
    // director_message to a silent officer has no round-end signal, so auto-clear.
    private const float GeneratingTimeoutSeconds = 90f;

    // Store inline choice data for selection
    private Dictionary<int, InlineChoiceData> inlineChoiceDataMap = new Dictionary<int, InlineChoiceData>();

    // Select-then-confirm state for the live inline proposal. Clicking a choice
    // card only highlights it (records inlineSelectedPackageIndex + deselects the
    // sibling cards tracked in inlineChoiceCardUIs); the shared panel confirmButton
    // (-> OnConfirmButtonClicked) is what actually executes the selected package.
    // Mirrors the task path (TaskDetailUI: OnChoiceSelected highlights, the same
    // confirmButton executes on confirm).
    private int inlineSelectedPackageIndex = -1;
    private List<AgentChoiceUI> inlineChoiceCardUIs = new List<AgentChoiceUI>();

    // Per-officer history of conversation entries: agent messages, player
    // messages, and archived historical choice cards. These are not tied to
    // the currently active GameTask, so they must be replayed manually when
    // the user switches to a tab.
    private enum EntryKind { AgentMessage, PlayerMessage, HistoricalChoice, InlineProposal, AutonomyProposal }
    private class ConversationEntry
    {
        public EntryKind kind;
        public string content;           // text content for AgentMessage / PlayerMessage
        public Sprite avatar;            // officer sprite for AgentMessage
        public AgentChoice archivedChoice; // populated when kind == HistoricalChoice

        // Populated when kind == InlineProposal. A continuous agent's proposal is
        // rendered as choice cards inline in the chat timeline (no GameTask), so it
        // must be replayed in posted order on tab switch / reopen. Only the most
        // recent proposal for an officer stays interactive (proposalLive); earlier
        // ones render as historical (non-clickable) cards.
        public ActionPackage[] proposalPackages;
        public GameAction[] proposalActions;
        public string proposalAgentName;
        public bool proposalLive;

        // Populated when kind == AutonomyProposal: an officer's standing-order request
        // (add_to_autonomy_list). status: pending | accepted | edited | denied | withdrawn.
        // `modifying` = the Director pressed Modify and the edit box is open.
        public AutonomyProposalMessage autonomy;
        public string autonomyStatus;
        public string autonomyRuleId;
        public string autonomyContext;
        public bool autonomyModifying;
        public string autonomyDraft;     // the edit box's text, kept across re-renders
    }
    private Dictionary<TaskOfficer, List<ConversationEntry>> conversationHistory = new Dictionary<TaskOfficer, List<ConversationEntry>>();

    // Per-officer chronological insertion point for the next archived proposal.
    // Whenever a new choices_proposal arrives, we record "the current proposal lives
    // at this index in history" and insert the OLD proposal's archived entries there
    // when it gets replaced. Without this, chat messages that arrive between
    // proposals would visually jump above the archive on reproposal.
    private Dictionary<TaskOfficer, int> proposalInsertIndex = new Dictionary<TaskOfficer, int>();

    [System.Serializable]
    private class InlineChoiceData
    {
        public string agentName;
        public ActionPackage[] packages;
        public GameAction[] availableActions;
    }

    void Awake()
    {
        if (Instance == null)
        {
            Instance = this;
        }
        else
        {
            Debug.LogWarning("Multiple AgentConversationUI instances found!");
        }
    }

    void Start()
    {
        SetupUI();

        // The game is mouse-driven, but the EventSystem ships with keyboard navigation on and the
        // Input Manager maps W/A/S/D + arrows to Move and Return/Enter/Space to Submit. Whenever a
        // chat input was selected but not focused (after a send, or a click that had not activated
        // it yet), the player's keystrokes became UI navigation: letters moved the selection onto a
        // neighbouring button and the next space or Return clicked it -- the Workers panel opening
        // by itself mid-sentence, the thread switching, the typed text going nowhere. No control in
        // the game is designed for keyboard navigation, so turn it off. Typing into a FOCUSED field
        // is unaffected: TMP_InputField reads keys in OnUpdateSelected, not through navigation.
        if (UnityEngine.EventSystems.EventSystem.current != null)
            UnityEngine.EventSystems.EventSystem.current.sendNavigationEvents = false;

        if (expandedPanel != null)
        {
            expandedPanel.gameObject.SetActive(true);
            expandedPanel.sizeDelta = new Vector2(collapsedWidth, expandedPanel.sizeDelta.y);
        }

        UpdateExpandButtonSprite(false);

        taskSystem = TaskSystem.Instance;
        if (taskSystem != null)
        {
            taskSystem.OnTaskCreated   += OnTaskChanged;
            taskSystem.OnTaskCompleted += OnTaskChanged;
            taskSystem.OnTaskExpired   += OnTaskChanged;
        }

        UpdateAgentNotifications();

        if (newMessagePopup != null) newMessagePopup.SetActive(false);
        if (conversationScrollView != null)
            conversationScrollView.onValueChanged.AddListener(OnConversationScrollChanged);
    }

    void Update()
    {
        if (Time.frameCount % 30 == 0)
            UpdateAgentNotifications();

        // Click inside the conversation finishes any message still typing, as the task and
        // tutorial panels already do.
        if (typingMessages.Count > 0 && Input.GetMouseButtonDown(0) && ClickInsideConversation())
            SkipAllTyping();

        if (isExpanded && currentSelectedTask != null && currentSelectedTask.status == TaskStatus.Active)
            UpdateChoiceValidation();
    }

    void OnDestroy()
    {
        if (taskSystem != null)
        {
            taskSystem.OnTaskCreated   -= OnTaskChanged;
            taskSystem.OnTaskCompleted -= OnTaskChanged;
            taskSystem.OnTaskExpired   -= OnTaskChanged;
        }
        if (conversationScrollView != null)
            conversationScrollView.onValueChanged.RemoveListener(OnConversationScrollChanged);
    }

    void OnTaskChanged(GameTask _)
    {
        UpdateAgentNotifications();
        RefreshHistoricalTasks();
        if (!isExpanded) return;

        bool wasAtBottom = IsAtScrollBottom();
        int prevCount = currentConversationItems.Count;

        // Task changes never touch the chat view (the task list refreshed above is enough), and a
        // task view keeps showing its task even once it completes or expires, instead of jumping.
        if (viewingChat) return;
        suppressScrollToBottom = !wasAtBottom;
        if (currentSelectedTask != null)
            DisplayTaskConversation(currentSelectedTask);
        else
            DisplayLatestConversation();
        suppressScrollToBottom = false;

        if (!wasAtBottom)
        {
            int delta = currentConversationItems.Count - prevCount;
            if (delta > 0) ShowNewMessagePopup(delta);
        }
    }

    void UpdateAgentNotifications()
    {
        if (taskSystem == null) return;
        UpdateDot(TaskOfficer.DisasterOfficer,      disasterOfficerDot,    disasterOfficerCount);
        UpdateDot(TaskOfficer.FoodMassCare,         foodMassCaresDot,      foodMassCareCount);
        UpdateDot(TaskOfficer.LodgingMassCare,      lodgingMassCaresDot,   lodgingMassCareCount);
        UpdateDot(TaskOfficer.WorkforceService,     workforceServiceDot,   workforceServiceCount);
        UpdateDot(TaskOfficer.ExternalRelationship, externalRelationshipDot, externalRelationshipCount);
    }

    void UpdateDot(TaskOfficer officer, GameObject dot, TextMeshProUGUI countText)
    {
        int count = taskSystem.GetAllActiveTasks()
            .Count(t => t.taskOfficer == officer && t.status == TaskStatus.Active);

        if (dot != null)      dot.SetActive(count > 0);
        if (countText != null)
        {
            countText.gameObject.SetActive(count > 0);
            if (count > 0) countText.text = count.ToString();
        }
    }

    void SetupUI()
    {
        if (expandButton != null)
            expandButton.onClick.AddListener(ToggleExpanded);

        if (disasterOfficerButton != null)
            disasterOfficerButton.onClick.AddListener(() => SelectAgent(TaskOfficer.DisasterOfficer));
        if (foodMassCareButton != null)
            foodMassCareButton.onClick.AddListener(() => SelectAgent(TaskOfficer.FoodMassCare));
        if (lodgingMassCareButton != null)
            lodgingMassCareButton.onClick.AddListener(() => SelectAgent(TaskOfficer.LodgingMassCare));
        if (workforceServiceButton != null)
            workforceServiceButton.onClick.AddListener(() => SelectAgent(TaskOfficer.WorkforceService));
        if (externalRelationshipButton != null)
            externalRelationshipButton.onClick.AddListener(() => SelectAgent(TaskOfficer.ExternalRelationship));

        if (confirmButton != null)
            confirmButton.onClick.AddListener(OnConfirmButtonClicked);

        if (sendButton != null)
            sendButton.onClick.AddListener(OnSendPlayerMessage);
        if (playerInputField != null)
        {
            playerInputField.onSubmit.AddListener(OnPlayerInputSubmit);
            // Discoverability: the conversation box is how the director asks for a
            // fresh set of options, so make that explicit in the prompt text.
            if (playerInputField.placeholder is TMP_Text ph)
                ph.text = "Ask me for different options…";
            SetupMentionInput();
        }

        if (agentBarImage != null && DefaultAgentBarImage != null)
            agentBarImage.sprite = DefaultAgentBarImage;
    }
    
    void ToggleExpanded()
    {
        if (isAnimating) return;
        isExpanded = !isExpanded;
        StartCoroutine(AnimateExpand(isExpanded));

        if(isExpanded)
            agentBarImage.sprite = ExpandedAgentBarImage;
        
        if (showDebugInfo)
            Debug.Log($"Agent conversation panel {(isExpanded ? "expanding" : "collapsing")}");
        GameLogPanel.Instance?.LogUIInteraction("agent_info",
            isExpanded ? "conversation_expanded" : "conversation_collapsed",
            $"agent={SlotName(currentSelectedAgent)}");
    }

    IEnumerator AnimateExpand(bool expand)
    {
        isAnimating = true;

        if (expand)
        {
            Debug.Log("Expand animating!");
        }
        else
        {
            Debug.Log("Contract animating!");
        }

        float startWidth = expandedPanel.sizeDelta.x;
        float targetWidth = expand ? expandedWidth : collapsedWidth;
        float elapsed = 0f;

        while (elapsed < animationDuration)
        {
            elapsed += Time.unscaledDeltaTime;
            float t = Mathf.Clamp01(elapsed / animationDuration);
            float easedT = Mathf.SmoothStep(0f, 1f, t);

            float currentWidth = Mathf.Lerp(startWidth, targetWidth, easedT);
            expandedPanel.sizeDelta = new Vector2(currentWidth, expandedPanel.sizeDelta.y);

            yield return null;
        }

        expandedPanel.sizeDelta = new Vector2(targetWidth, expandedPanel.sizeDelta.y);
        isAnimating = false;


        UpdateExpandButtonSprite(expand);

        if (expand)
        {
            RefreshHistoricalTasks();
            DisplayLatestConversation();
            FocusChatInput();
        }
        else
        {
            HideNewMessagePopup();
            if (agentBarImage != null) agentBarImage.sprite = DefaultAgentBarImage;
            UpdateAgentButtons();
        }
    }
    
    void SelectAgent(TaskOfficer agent)
    {
        if (isAnimating) return;

        if (isExpanded && currentSelectedAgent == agent)
        {
            // Same agent clicked while expanded → collapse
            isExpanded = false;
            StartCoroutine(AnimateExpand(false));
            GameLogPanel.Instance?.LogUIInteraction("agent_info",
                "conversation_collapsed", $"agent={SlotName(agent)}");
            return;
        }

        currentSelectedAgent = agent;
        viewingChat = true;            // an officer always opens on its chat
        UpdateInputForChannel();
        currentSelectedTask = null;
        HideNewMessagePopup();

        if (!isExpanded)
        {
            isExpanded = true;
            if (agentBarImage != null) agentBarImage.sprite = ExpandedAgentBarImage;
            StartCoroutine(AnimateExpand(true));
        }
        else
        {
            RefreshHistoricalTasks();
            DisplayLatestConversation();
            FocusChatInput();
        }

        UpdateAgentButtons();

        if (showDebugInfo)
            Debug.Log($"Selected agent: {agent}");
        GameLogPanel.Instance?.LogUIInteraction("agent_info",
            "agent_selected", $"agent={SlotName(agent)}");
    }
    
    void UpdateAgentButtons()
    {
        SetButtonColor(disasterOfficerButton,
            isExpanded && currentSelectedAgent == TaskOfficer.DisasterOfficer ? activeAgentColor : inactiveAgentColor);
        SetButtonColor(foodMassCareButton,
            isExpanded && currentSelectedAgent == TaskOfficer.FoodMassCare ? activeAgentColor : inactiveAgentColor);
        SetButtonColor(lodgingMassCareButton,
            isExpanded && currentSelectedAgent == TaskOfficer.LodgingMassCare ? activeAgentColor : inactiveAgentColor);
        SetButtonColor(workforceServiceButton,
            isExpanded && currentSelectedAgent == TaskOfficer.WorkforceService ? activeAgentColor : inactiveAgentColor);
        SetButtonColor(externalRelationshipButton,
            isExpanded && currentSelectedAgent == TaskOfficer.ExternalRelationship ? activeAgentColor : inactiveAgentColor);
        SetButtonColor(teamButton,
            isExpanded && currentSelectedAgent == TeamChannel ? activeAgentColor : inactiveAgentColor);
    }
    
    void UpdateExpandButtonSprite(bool expanded)
    {
        if (expandButton == null) return;
        Image img = expandButton.GetComponent<Image>();
        if (img == null) return;
        img.sprite = expanded ? expandButtonExpandSprite : expandButtonShrinkSprite;
    }

    void SetButtonColor(Button button, Color color)
    {
        if (button != null)
        {
            Image buttonImage = button.GetComponent<Image>();
            if (buttonImage != null)
                buttonImage.color = color;
        }
    }
    
    void RefreshHistoricalTasks()
    {
        if (TaskSystem.Instance == null) return;
        ClearHistoricalTaskButtons();
        CreateChatEntryButton();
        currentAgentTasks = GetTasksForAgent(currentSelectedAgent);
        
        foreach (GameTask task in currentAgentTasks)
        {
            CreateHistoricalTaskButton(task);
        }
        
        if (showDebugInfo)
            Debug.Log($"Refreshed historical tasks for {currentSelectedAgent}: {currentAgentTasks.Count} tasks");

        GameLogPanel.Instance?.LogUIInteraction(
            $"Agent task list refreshed | agent={SlotName(currentSelectedAgent)} | count={currentAgentTasks.Count} | " +
            $"tasks={string.Join(";", currentAgentTasks.Select(t => $"[{t.taskId}]{t.taskTitle}:{t.status}"))}");
    }
    
    List<GameTask> GetTasksForAgent(TaskOfficer agent)
    {
        List<GameTask> agentTasks = new List<GameTask>();
        agentTasks.AddRange(TaskSystem.Instance.GetAllActiveTasks().Where(t => t.taskOfficer == agent));
        agentTasks.AddRange(TaskSystem.Instance.GetTasksByStatus(TaskStatus.Completed).Where(t => t.taskOfficer == agent));
        agentTasks.AddRange(TaskSystem.Instance.GetTasksByStatus(TaskStatus.Incomplete).Where(t => t.taskOfficer == agent));
        agentTasks.AddRange(TaskSystem.Instance.GetTasksByStatus(TaskStatus.Expired).Where(t => t.taskOfficer == agent));
        return agentTasks.OrderByDescending(t => t.timeCreated).ToList();
    }

    void GetStatusColors(TaskStatus status, out Color bgColor, out Color textColor)
    {
        switch (status)
        {
            case TaskStatus.InProgress:
                bgColor = inProgressTaskColor;
                textColor = inProgressTaskTextColor;
                break;
            case TaskStatus.Active:
                bgColor = inactiveAgentColor; 
                textColor = Color.black;
                break;
            default: 
                bgColor = inactiveTaskColor;
                textColor = inactiveTaskTextColor;
                break;
        }
    }

    void CreateHistoricalTaskButton(GameTask task)
    {
        if (historicalTaskButtonPrefab == null || historicalTasksContent == null) return;
        
        GameObject buttonObj = Instantiate(historicalTaskButtonPrefab, historicalTasksContent);
        Button taskButton = buttonObj.GetComponent<Button>();
        TextMeshProUGUI buttonText = buttonObj.GetComponentInChildren<TextMeshProUGUI>();
        
        // Plain (no blue link) — this label's color is overridden per-status below, which would clash with a hardcoded link color.
        string label = task.ResolvePlaceholders(task.taskTitle, plainFacilityName: true);
        if      (task.status == TaskStatus.Expired)    label = "[Expired] " + label;
        else if (task.status == TaskStatus.Completed)  label = "[Complete] " + label;
        else if (task.status == TaskStatus.Incomplete) label = "[Incomplete] " + label;
        else if (task.status == TaskStatus.InProgress) label = "[In Progress] " + label;

        if (buttonText != null) buttonText.text = label;


        if (task.status != TaskStatus.Active)
        {
            Image buttonImage = buttonObj.GetComponent<Image>();
            Color bg, txt;
            GetStatusColors(task.status, out bg, out txt);
            if (buttonImage != null) buttonImage.color = bg;
            if (buttonText != null) buttonText.color = txt;
        }

        if (taskButton != null) taskButton.onClick.AddListener(() => SelectHistoricalTask(task));

        currentHistoricalTaskButtons.Add(buttonObj);
        taskButtonMap[task] = buttonObj;
    }
    
    void ClearHistoricalTaskButtons()
    {
        foreach (GameObject button in currentHistoricalTaskButtons)
            if (button != null) Destroy(button);
        currentHistoricalTaskButtons.Clear();
        taskButtonMap.Clear();
    }

    void UpdateSelectedTaskHighlight()
    {
        if (chatEntryButton != null)
        {
            Image img = chatEntryButton.GetComponent<Image>();
            TextMeshProUGUI txt = chatEntryButton.GetComponentInChildren<TextMeshProUGUI>();
            if (img != null) img.color = viewingChat ? selectedTaskColor : inactiveAgentColor;
            if (txt != null) txt.color = viewingChat ? Color.white : Color.black;
        }
        foreach (var kvp in taskButtonMap)
        {
            GameTask task = kvp.Key;
            GameObject buttonObj = kvp.Value;
            if (buttonObj == null) continue;

            Image buttonImage = buttonObj.GetComponent<Image>();
            TextMeshProUGUI buttonText = buttonObj.GetComponentInChildren<TextMeshProUGUI>();

            bool isSelected = task == currentSelectedTask;
            if (isSelected)
            {
                if (buttonImage != null) buttonImage.color = selectedTaskColor;
                if (buttonText != null)  buttonText.color  = Color.white;
            }
            else if (task.status != TaskStatus.Active)
            {
                Color bg, txt;
                GetStatusColors(task.status, out bg, out txt);
                if (buttonImage != null) buttonImage.color = bg;
                if (buttonText != null) buttonText.color = txt;
            }
            else
            {
                if (buttonImage != null) buttonImage.color = inactiveAgentColor;
                if (buttonText != null)  buttonText.color  = Color.black;
            }
        }
    }
    
    void SelectHistoricalTask(GameTask task)
    {
        viewingChat = false;
        currentSelectedTask = task;
        UpdateSelectedTaskHighlight();
        DisplayTaskConversation(task);
        if (showDebugInfo)
            Debug.Log($"Selected historical task: {task.taskTitle}");
        GameLogPanel.Instance?.LogUIInteraction("agent_info", "historical_task_viewed",
            $"agent={SlotName(currentSelectedAgent)} | task=[{task.taskType}] {task.taskTitle} | status={task.status}");
    }
    
    /// <summary>Render the current view: the selected task if the player chose one, otherwise
    /// the officer's chat (conversation only; tasks live in their own entries).</summary>
    void DisplayLatestConversation()
    {
        if (!viewingChat && currentSelectedTask != null)
        {
            UpdateSelectedTaskHighlight();
            DisplayTaskConversation(currentSelectedTask);
            return;
        }
        viewingChat = true;
        currentSelectedTask = null;
        UpdateSelectedTaskHighlight();

        ClearConversation();
        DisplayConversationHistory(currentSelectedAgent);
        if (!HasConversationHistory(currentSelectedAgent))
            emptyStateBubble = DisplaySystemMessage(currentSelectedAgent == TeamChannel
                ? "No team messages yet. A post here goes to every officer; start it with @ and a "
                  + "name (@Food) to ask just that officer."
                : "No messages yet. Your officer's messages and proposals appear here; "
                  + "tasks are listed on the left.");
        MarkChatRead(currentSelectedAgent);

        // Re-add the waiting bubble last if this officer is still generating.
        RefreshTypingIndicator();
    }

    void SelectChat()
    {
        viewingChat = true;
        currentSelectedTask = null;
        DisplayLatestConversation();
        GameLogPanel.Instance?.LogUIInteraction("agent_info", "chat_viewed", $"agent={SlotName(currentSelectedAgent)}");
    }

    void CreateChatEntryButton()
    {
        chatEntryButton = null;
        if (historicalTaskButtonPrefab == null || historicalTasksContent == null) return;
        GameObject buttonObj = Instantiate(historicalTaskButtonPrefab, historicalTasksContent);
        buttonObj.name = "GeneralChatEntry";
        buttonObj.transform.SetAsFirstSibling();
        TextMeshProUGUI label = buttonObj.GetComponentInChildren<TextMeshProUGUI>();
        if (label != null)
            label.text = unreadChat.Contains(currentSelectedAgent) ? $"<b>{ChatEntryName()} (new)</b>" : $"<b>{ChatEntryName()}</b>";
        Button b = buttonObj.GetComponent<Button>();
        if (b != null) b.onClick.AddListener(SelectChat);
        currentHistoricalTaskButtons.Add(buttonObj);
        chatEntryButton = buttonObj;
    }

    // ── unread-message dots ──────────────────────────────────────────────

    void MarkUnread(TaskOfficer officer)
    {
        if (isExpanded && viewingChat && officer == currentSelectedAgent) return;   // being read now
        if (unreadChat.Add(officer)) UpdateUnreadDot(officer);
        if (officer == currentSelectedAgent && chatEntryButton != null)
        {
            var label = chatEntryButton.GetComponentInChildren<TextMeshProUGUI>();
            if (label != null) label.text = $"<b>{ChatEntryName()} (new)</b>";
        }
    }

    void MarkChatRead(TaskOfficer officer)
    {
        if (unreadChat.Remove(officer)) UpdateUnreadDot(officer);
    }

    /// <summary>A small dot on the officer's tab, top-left (the existing top-right dot counts
    /// active tasks). Built at runtime from the existing task dot so it matches the art without
    /// a scene edit.</summary>
    void UpdateUnreadDot(TaskOfficer officer)
    {
        if (!unreadDots.TryGetValue(officer, out GameObject dot) || dot == null)
        {
            Button tab = OfficerTabButton(officer);
            GameObject template = disasterOfficerDot != null ? disasterOfficerDot
                : foodMassCaresDot != null ? foodMassCaresDot : lodgingMassCaresDot;
            if (tab == null || template == null) return;
            dot = Instantiate(template, tab.transform);
            dot.name = "UnreadMessageDot";
            foreach (var t in dot.GetComponentsInChildren<TextMeshProUGUI>(true)) Destroy(t.gameObject);
            if (dot.transform is RectTransform rt)
            {
                rt.anchorMin = rt.anchorMax = new Vector2(0f, 1f);
                rt.pivot = new Vector2(0.5f, 0.5f);
                rt.anchoredPosition = new Vector2(8f, -8f);
                rt.sizeDelta = new Vector2(14f, 14f);
            }
            unreadDots[officer] = dot;
        }
        dot.SetActive(unreadChat.Contains(officer));
    }

    Button OfficerTabButton(TaskOfficer officer)
    {
        switch (officer)
        {
            case TaskOfficer.DisasterOfficer:      return disasterOfficerButton;
            case TaskOfficer.FoodMassCare:         return foodMassCareButton;
            case TaskOfficer.LodgingMassCare:      return lodgingMassCareButton;
            case TaskOfficer.WorkforceService:     return workforceServiceButton;
            case TaskOfficer.ExternalRelationship: return externalRelationshipButton;
            case TeamChannel:                      return teamButton;
            default:                               return null;
        }
    }

    // ── click-to-skip typing ─────────────────────────────────────────────

    bool ClickInsideConversation()
    {
        if (conversationScrollView == null || !isExpanded) return false;
        var rt = conversationScrollView.transform as RectTransform;
        Canvas canvas = conversationScrollView.GetComponentInParent<Canvas>();
        Camera cam = canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay ? canvas.worldCamera : null;
        return rt != null && RectTransformUtility.RectangleContainsScreenPoint(rt, Input.mousePosition, cam);
    }

    void SkipAllTyping()
    {
        foreach (var m in typingMessages)
            if (m != null && m.IsTyping) m.SkipTyping();
        typingMessages.Clear();
    }

    // ── waiting-indicator API (called by WebSocketManager) ───────────────

    /// <summary>Mark one officer as generating (true) or done (false) and, if it
    /// is the officer on screen, show/hide the waiting bubble immediately.</summary>
    public void SetOfficerGenerating(TaskOfficer officer, bool generating, string activity = null)
    {
        bool wasGenerating = generatingOfficers.Contains(officer);
        if (generating)
        {
            generatingOfficers.Add(officer);
            generatingDeadline[officer] = Time.realtimeSinceStartup + GeneratingTimeoutSeconds;
            if (activity != null) generatingActivity[officer] = activity;
            EnsureGeneratingWatchdog();
        }
        else
        {
            generatingOfficers.Remove(officer);
            generatingDeadline.Remove(officer);
            generatingActivity.Remove(officer);
        }
        if (officer != currentSelectedAgent) return;
        // An activity change on a bubble that is already showing updates its label in place: no
        // new bubble, no re-layout of the conversation, no scroll jump.
        TypingIndicatorUI live = typingIndicatorItem != null
            ? typingIndicatorItem.GetComponent<TypingIndicatorUI>() : null;
        if (generating && wasGenerating && live != null)
            live.SetLabel(ActivityFor(officer));
        else
            RefreshTypingIndicator();
    }

    string ActivityFor(TaskOfficer officer) =>
        generatingActivity.TryGetValue(officer, out string a) ? a : null;

    /// <summary>Mark every configured (non-director) officer as generating — used
    /// on begin_round, where all continuous officers are dispatched at once.</summary>
    public void MarkRoundGenerating()
    {
        AgentConfigLoader loader = FindObjectOfType<AgentConfigLoader>();
        if (loader == null || !loader.IsLoaded || loader.Config?.agents == null) return;
        foreach (var agent in loader.Config.agents)
        {
            // The human director's endpoint (e.g. "Player") does not parse to a
            // TaskOfficer, so TryParse naturally skips it.
            if (System.Enum.TryParse(agent.talkinghead_endpoint, out TaskOfficer officer))
                SetOfficerGenerating(officer, true);
        }
    }

    /// <summary>Clear all waiting bubbles — used on director_turn (round end).</summary>
    public void ClearAllGenerating()
    {
        generatingOfficers.Clear();
        generatingDeadline.Clear();
        generatingActivity.Clear();
        RefreshTypingIndicator();
    }

    // Destroy any live indicator, then re-add one at the bottom if the displayed
    // officer is still generating and the panel is open.
    void RefreshTypingIndicator()
    {
        if (typingIndicatorItem != null)
        {
            Destroy(typingIndicatorItem);
            typingIndicatorItem = null;
        }
        if (!isExpanded || !viewingChat || !generatingOfficers.Contains(currentSelectedAgent)) return;

        typingIndicatorItem = CreateTypingIndicator(currentSelectedAgent);
        if (!restoringScroll) StartCoroutine(ScrollToBottomCoroutine());
    }

    // Build the waiting bubble by reusing the agent-message prefab (so it matches
    // real bubbles: avatar + speech bubble), but drive it with TypingIndicatorUI
    // instead of AgentMessageUI's text/height logic.
    GameObject CreateTypingIndicator(TaskOfficer officer)
    {
        if (agentMessagePrefab == null || conversationContent == null) return null;

        GameObject item = Instantiate(agentMessagePrefab, conversationContent);
        NormalizeBubbleRect(item);

        TextMeshProUGUI text = null;
        AgentMessageUI messageUI = item.GetComponent<AgentMessageUI>();
        if (messageUI != null)
        {
            if (messageUI.agentAvatar != null)
                messageUI.agentAvatar.sprite = GetOfficerAvatar(officer);
            text = messageUI.messageText;
            messageUI.enabled = false; // we own the text; don't run its height/link logic
        }
        if (text == null) text = item.GetComponentInChildren<TextMeshProUGUI>();

        LayoutElement le = item.GetComponent<LayoutElement>();
        if (le != null) { le.minHeight = 60f; le.preferredHeight = 60f; }

        item.AddComponent<TypingIndicatorUI>().Begin(text, ActivityFor(officer));
        return item;
    }

    void EnsureGeneratingWatchdog()
    {
        if (generatingWatchdog == null)
            generatingWatchdog = StartCoroutine(GeneratingWatchdogLoop());
    }

    // Backstop only: clears bubbles whose officer never sent a terminating frame.
    IEnumerator GeneratingWatchdogLoop()
    {
        var wait = new WaitForSecondsRealtime(1f);
        while (generatingOfficers.Count > 0)
        {
            float now = Time.realtimeSinceStartup;
            List<TaskOfficer> expired = null;
            foreach (var kv in generatingDeadline)
                if (now >= kv.Value) (expired ??= new List<TaskOfficer>()).Add(kv.Key);
            if (expired != null)
                foreach (var off in expired) SetOfficerGenerating(off, false);
            yield return wait;
        }
        generatingWatchdog = null;
    }

    /// <summary>Record a message into `officer`'s thread. `badgeOfficer` is normally the same
    /// officer, but for an INTER-OFFICER message it is the SENDER: the message is filed under
    /// the recipient's tab (that is whose conversation it belongs to) while showing the
    /// sender's avatar, so a peer message reads as arriving from someone rather than as the
    /// tab's own officer talking to themselves.</summary>
    void RecordAgentMessage(TaskOfficer officer, string content, TaskOfficer? badgeOfficer = null)
    {
        AppendHistory(officer, new ConversationEntry
        {
            kind = EntryKind.AgentMessage,
            content = content,
            avatar = GetOfficerAvatar(badgeOfficer ?? officer),
        });
    }

    void RecordPlayerMessage(TaskOfficer officer, string content)
    {
        AppendHistory(officer, new ConversationEntry
        {
            kind = EntryKind.PlayerMessage,
            content = content,
        });
    }

    void RecordArchivedChoice(TaskOfficer officer, AgentChoice choice)
    {
        AppendHistory(officer, new ConversationEntry
        {
            kind = EntryKind.HistoricalChoice,
            archivedChoice = choice,
        });
    }

    // Record a continuous agent's inline proposal at its posted position in the
    // timeline. Any prior inline proposal for this officer is demoted to historical
    // so only the latest set of cards stays clickable.
    void RecordInlineProposal(TaskOfficer officer, ActionPackage[] packages,
                              GameAction[] availableActions, string agentName)
    {
        if (conversationHistory.TryGetValue(officer, out var existing))
        {
            foreach (var e in existing)
                if (e.kind == EntryKind.InlineProposal) e.proposalLive = false;
        }
        AppendHistory(officer, new ConversationEntry
        {
            kind = EntryKind.InlineProposal,
            proposalPackages = packages,
            proposalActions = availableActions,
            proposalAgentName = agentName,
            proposalLive = true,
        });
    }

    void AppendHistory(TaskOfficer officer, ConversationEntry entry)
    {
        if (!conversationHistory.TryGetValue(officer, out var list))
        {
            list = new List<ConversationEntry>();
            conversationHistory[officer] = list;
        }
        list.Add(entry);
    }

    bool HasConversationHistory(TaskOfficer officer)
    {
        return conversationHistory.TryGetValue(officer, out var list) && list.Count > 0;
    }

    void DisplayConversationHistory(TaskOfficer officer)
    {
        if (!conversationHistory.TryGetValue(officer, out var entries) || entries.Count == 0)
            return;
        foreach (var entry in entries)
        {
            switch (entry.kind)
            {
                case EntryKind.PlayerMessage:
                    InstantiatePlayerMessage(entry.content);
                    break;
                case EntryKind.HistoricalChoice:
                    if (entry.archivedChoice != null)
                        DisplayHistoricalChoice(entry.archivedChoice);
                    break;
                case EntryKind.InlineProposal:
                    RenderInlineProposal(officer, entry.proposalPackages,
                        entry.proposalActions, entry.proposalAgentName, entry.proposalLive);
                    break;
                case EntryKind.AutonomyProposal:
                    RenderAutonomyProposal(officer, entry);
                    break;
                case EntryKind.AgentMessage:
                default:
                    DisplayAgentMessage(new AgentMessage(entry.content, entry.avatar));
                    break;
            }
        }
        ScrollToBottom();
    }

    void InstantiatePlayerMessage(string content)
    {
        if (playerMessagePrefab == null || conversationContent == null) return;
        DropEmptyState();
        GameObject item = Instantiate(playerMessagePrefab, conversationContent);
        TextMeshProUGUI text = item.GetComponentInChildren<TextMeshProUGUI>();
        if (text != null) text.text = content;
        currentConversationItems.Add(item);
    }

    /// <summary>
    /// Called by WebSocketManager.HandleChoicesProposal after task data has been
    /// refreshed via ApplyLLMTaskContent. Forces a re-render of the conversation
    /// panel if the user is currently viewing that officer's tab so newly
    /// reproposed choices show up immediately instead of only after a tab switch.
    /// </summary>
    public void OnChoicesProposalApplied(TaskOfficer officer)
    {
        if (officer != currentSelectedAgent || !isExpanded) return;
        RefreshHistoricalTasks();
        RedrawKeepingScroll();
    }

    /// <summary>
    /// Called by WebSocketManager.HandleChoicesProposal BEFORE GetOrCreateMultiAgentTask
    /// clears the current proposal. Inserts the existing proposal's agent messages and
    /// choice cards into per-officer conversation history at the chronological position
    /// where that proposal arrived — NOT at the end. This keeps subsequent player
    /// messages and acks in their original visual position when a reproposal lands.
    /// After archiving, advances the insertion point to the current end of history so
    /// the just-arriving proposal will, in turn, be archived at its own arrival point
    /// the next time around.
    /// </summary>
    public void ArchiveExistingProposal(TaskOfficer officer)
    {
        if (TaskSystem.Instance == null) return;
        GameTask existing = TaskSystem.Instance.activeTasks.FirstOrDefault(
            t => t.taskId == -1 && t.taskOfficer == officer);

        int insertAt = proposalInsertIndex.TryGetValue(officer, out var idx) ? idx : 0;

        if (existing != null && (existing.agentMessages.Count > 0 || existing.agentChoices.Count > 0))
        {
            // Build the entries we want to insert (reasoning bubbles + each choice card).
            var entries = new List<ConversationEntry>();
            foreach (AgentMessage msg in existing.agentMessages)
            {
                if (string.IsNullOrEmpty(msg.messageText)) continue;
                entries.Add(new ConversationEntry
                {
                    kind = EntryKind.AgentMessage,
                    content = msg.messageText,
                    avatar = msg.agentAvatar != null ? msg.agentAvatar : GetOfficerAvatar(officer),
                });
            }
            foreach (AgentChoice choice in existing.agentChoices)
            {
                entries.Add(new ConversationEntry
                {
                    kind = EntryKind.HistoricalChoice,
                    archivedChoice = choice,
                });
            }

            if (entries.Count > 0)
            {
                if (!conversationHistory.TryGetValue(officer, out var list))
                {
                    list = new List<ConversationEntry>();
                    conversationHistory[officer] = list;
                }
                insertAt = Mathf.Clamp(insertAt, 0, list.Count);
                list.InsertRange(insertAt, entries);
            }
        }

        // The newly-arriving proposal "lives" at the current end of history.
        // The next archive (whenever the user reproposes again) inserts there.
        int newCount = conversationHistory.TryGetValue(officer, out var current) ? current.Count : 0;
        proposalInsertIndex[officer] = newCount;
    }
    
    void DisplayTaskConversation(GameTask task, bool clearFirst = true)
    {
        if (task == null) return;
        if (clearFirst) ClearConversation();

        // Re-check live state before rendering — mirrors TaskDetailUI.ShowTaskDetail's guard. This
        // panel has its own independent rendering path (doesn't go through ShowTaskDetail), so
        // without this, a task opened here (e.g. by clicking the agent's icon) could still show a
        // quantity that's drifted from what confirming would actually do, or stay interactive after
        // going stale. If this auto-resolves the task, fall back to whatever's next for this agent.
        if (TaskSystem.Instance != null && !TaskSystem.Instance.RefreshTaskAgainstLiveState(task))
        {
            // The task resolved itself on refresh: go back to the chat view (re-displaying the
            // same task here would loop).
            viewingChat = true;
            currentSelectedTask = null;
            RefreshHistoricalTasks();
            DisplayLatestConversation();
            return;
        }

        // NO unconditional ClearConversation() here. It used to sit on this line and ignored
        // clearFirst, which defeated the whole point of the parameter: DisplayLatestConversation
        // renders the officer's chat history and THEN calls this with clearFirst:false to append
        // the current task below it — so this clear wiped every message bubble that had just been
        // replayed. Reopening a talking-head chat showed only the task, and the conversation
        // looked like it had been lost (it had not; conversationHistory still held it).
        // The clearFirst:true path already cleared above, so both callers are correct without it.
        localSelectedChoice = null;

        GameLogPanel.Instance?.LogUIInteraction(
            $"Agent conversation showing task | agent={SlotName(currentSelectedAgent)} | task=[{task.taskType}] {task.taskTitle} | status={task.status}");
        GameLogPanel.Instance?.LogTaskEvent(TaskDetailUI.SerializeTaskContent(task));

        bool isActive = task.status == TaskStatus.Active;

        DisplaySystemMessage($"=== {task.ResolvePlaceholders(task.taskTitle)} ===");

        foreach (AgentMessage message in task.agentMessages)
        {
            AgentMessage resolved = new AgentMessage(task.ResolvePlaceholders(message.messageText), message.agentAvatar);
            resolved.useTypingEffect = message.useTypingEffect;
            resolved.typingSpeed = message.typingSpeed;
            DisplayAgentMessage(resolved);
        }

        foreach (AgentChoice choice in task.agentChoices)
        {
            if (isActive) DisplayInteractiveChoice(choice);
            else          DisplayHistoricalChoice(choice);
        }

        // Keep the "type anything" card visible on tab-switch replay of an
        // active proposal, matching the initial live render.
        // if (isActive && task.agentChoices.Count > 0)
        //     AddFreeTextChoiceCard(currentSelectedAgent);

        foreach (AgentNumericalInput input in task.numericalInputs)
        {
            if (isActive) DisplayInteractiveNumericalInput(input);
            else          DisplayHistoricalNumericalInput(input);
        }

        if (confirmButton != null)
            confirmButton.gameObject.SetActive(isActive);

        ScrollToBottom();
    }

    void DisplayInteractiveChoice(AgentChoice choice)
    {
        GameObject choiceItem = Instantiate(agentChoicePrefab, conversationContent);
        AgentChoiceUI choiceUI = choiceItem.GetComponent<AgentChoiceUI>();
        if (choiceUI != null)
        {
            choiceUI.Initialize(choice, null, PreviewChoiceRoute, currentSelectedTask);
            //choiceUI.Initialize(choice, null, null);
            choiceUI.choiceButton.onClick.AddListener(() => OnLocalChoiceSelected(choice));
        }
        currentConversationItems.Add(choiceItem);
    }

    MonoBehaviour ResolveFacility(string objectName)
    {
        if (string.IsNullOrEmpty(objectName)) return null;
        var go = GameObject.Find(objectName);
        if (go == null) return null;
        return (MonoBehaviour)go.GetComponent<Building>() ?? go.GetComponent<PrebuiltBuilding>();
    }

    void UpdateChoiceValidation()
    {
        MonoBehaviour triggeringFacility = ResolveFacility(currentSelectedTask?.affectedFacility);

        foreach (GameObject item in currentConversationItems)
        {
            AgentChoiceUI choiceUI = item.GetComponent<AgentChoiceUI>();
            if (choiceUI == null) continue;

            AgentChoice choice = choiceUI.GetChoice();
            bool hasDelivery = choice.triggersDelivery || choice.immediateDelivery;
            if (!hasDelivery) continue;

            string errorMessage = "";
            // Was "!choice.triggersDelivery || ValidateChoiceDelivery(...)" — that short-circuited
            // to "always valid" for immediate-only deliveries (triggersDelivery=false), never
            // actually calling ValidateChoiceDelivery for them. TaskDetailUI's own
            // UpdateChoiceValidation has no such short-circuit; match it so immediate Population/
            // FoodPacks deliveries get the same real capacity check queued ones do.
            bool isValid = TaskDetailUI.ValidateChoiceDelivery(currentSelectedTask, choice, out errorMessage);
            choiceUI.SetValidationState(isValid, errorMessage);
            bool isImmediateFoodOrder = choice.immediateDelivery && choice.deliveryCargoType == ResourceType.FoodPacks;

            bool canPreview;
            if (choice.deliveryCargoType == ResourceType.FoodPacks && choice.triggersDelivery && !choice.immediateDelivery)
            {
                canPreview = isValid && FoodDeliveryHandler.Instance != null
                    && FoodDeliveryHandler.Instance.PlanSources(currentSelectedTask, choice).Count > 0;
            }
            else if (choice.deliveryCargoType == ResourceType.Population
                && (choice.destinationType != DeliveryDestinationType.SpecificBuilding || choice.destinationBuilding == BuildingType.Shelter))
            {
                // Shelter/Motel relocation can succeed by splitting across several destinations
                // (ClientRelocationHandler.Execute), so gating preview on a single destination
                // holding the FULL amount — like the generic resolver in the else branch below
                // does — would wrongly hide a valid, executable choice whenever no single shelter
                // has room but several combined do. isValid already reflects the same
                // aggregate-capacity check CanExecute/Execute use, so just reuse it.
                canPreview = isValid && TaskSystem.Instance != null
                    && TaskSystem.Instance.FindTriggeringFacility(currentSelectedTask) != null;
            }
            else
            {
                canPreview = isValid
                    && !isImmediateFoodOrder
                    && TaskSystem.Instance != null
                    && TaskSystem.Instance.DetermineChoiceDeliverySource(choice, triggeringFacility) != null
                    && TaskSystem.Instance.DetermineChoiceDeliveryDestination(choice, triggeringFacility) != null;
            }
            choiceUI.SetPreviewVisible(canPreview);
        }
    }


    void PreviewChoiceRoute(AgentChoice choice)
    {
        if (choice == null || currentSelectedTask == null || TaskSystem.Instance == null)
        {
            GameLogPanel.Instance?.LogUIInteraction(
                $"Preview route clicked | agent={SlotName(currentSelectedAgent)} | task={currentSelectedTask?.taskTitle ?? "none"} | choice={choice?.choiceText ?? "none"} | source=unresolved | destination=unresolved");
            return;
        }
        if (choice.deliveryCargoType == ResourceType.FoodPacks && choice.triggersDelivery && !choice.immediateDelivery
            && FoodDeliveryHandler.Instance != null)
        {
            var plan = FoodDeliveryHandler.Instance.PlanSources(currentSelectedTask, choice);
            MonoBehaviour foodDest = TaskSystem.Instance.FindTriggeringFacility(currentSelectedTask);

            GameLogPanel.Instance?.LogUIInteraction(
                $"Preview route clicked | agent={SlotName(currentSelectedAgent)} | task={currentSelectedTask.taskTitle} | choice={choice.choiceText} | " +
                $"sources={(plan.Count > 0 ? string.Join(",", plan.Select(p => p.kitchen.name)) : "unresolved")} | destination={foodDest?.name ?? "unresolved"}");

            if (plan.Count == 0 || foodDest == null)
            {
                Debug.LogWarning("[AgentConversationUI] Could not resolve food delivery plan.");
                return;
            }

            GameTask foodTaskToRestore = currentSelectedTask;
            StartCoroutine(PeekForMultiRoute(plan.Select(p => p.kitchen).ToList(), foodDest, foodTaskToRestore));
            return;
        }

        // Population relocation to Shelter/Motel doesn't use DetermineChoiceDeliveryDestination at
        // execution time — TaskDetailUI.ExecuteClientRelocation routes it through
        // ClientRelocationHandler.Execute/ExecuteImmediate, which picks by shelter-preference then
        // most available space (GetDestinationsSorted), not nearest distance. Ask
        // ClientRelocationHandler what it would actually pick instead, same as the FoodPacks
        // branch above does for kitchens, so preview matches delivery. Non-Shelter
        // SpecificBuilding (e.g. CaseworkSite) is unaffected — execution already falls back to the
        // generic resolver for that case too, so preview and execution already agree there.
        if (choice.deliveryCargoType == ResourceType.Population
            && (choice.destinationType != DeliveryDestinationType.SpecificBuilding || choice.destinationBuilding == BuildingType.Shelter)
            && ClientRelocationHandler.Instance != null)
        {
            bool toShelter = choice.destinationType != DeliveryDestinationType.SpecificPrebuilt
                        || choice.destinationPrebuilt != PrebuiltBuildingType.Motel;
            bool toMotel   = choice.destinationType == DeliveryDestinationType.SpecificPrebuilt
                        && choice.destinationPrebuilt == PrebuiltBuildingType.Motel;
            if (!toShelter && !toMotel) { toShelter = true; toMotel = true; }

            MonoBehaviour popSource = TaskSystem.Instance.FindTriggeringFacility(currentSelectedTask);
            MonoBehaviour popDest = ClientRelocationHandler.Instance.PeekPrimaryDestination(
                currentSelectedTask, toShelter, toMotel, filterByPath: !choice.immediateDelivery);

            GameLogPanel.Instance?.LogUIInteraction(
                $"Preview route clicked | agent={SlotName(currentSelectedAgent)} | task={currentSelectedTask.taskTitle} | choice={choice.choiceText} | " +
                $"source={popSource?.name ?? "unresolved"} | destination={popDest?.name ?? "unresolved"}");

            if (popSource == null || popDest == null)
            {
                Debug.LogWarning("[AgentConversationUI] Could not resolve population relocation destination.");
                return;
            }

            GameTask popTaskToRestore = currentSelectedTask;
            StartCoroutine(PeekForRoute(popSource, popDest, popTaskToRestore));
            return;
        }

        MonoBehaviour triggeringFacility = null;
        if (!string.IsNullOrEmpty(currentSelectedTask.affectedFacility))
        {
            var go = GameObject.Find(currentSelectedTask.affectedFacility);
            if (go != null)
                triggeringFacility = (MonoBehaviour)go.GetComponent<Building>() ?? go.GetComponent<PrebuiltBuilding>();
        }

        MonoBehaviour source = TaskSystem.Instance.DetermineChoiceDeliverySource(choice, triggeringFacility);
        MonoBehaviour dest   = TaskSystem.Instance.DetermineChoiceDeliveryDestination(choice, triggeringFacility);

        GameLogPanel.Instance?.LogUIInteraction(
            $"Preview route clicked | agent={SlotName(currentSelectedAgent)} | task={currentSelectedTask.taskTitle} | choice={choice.choiceText} | " +
            $"source={source?.name ?? "unresolved"} | destination={dest?.name ?? "unresolved"}");

        if (source == null || dest == null)
        {
            Debug.LogWarning("[AgentConversationUI] Could not resolve route source or destination.");
            return;
        }

        GameTask taskToRestore = currentSelectedTask;
        StartCoroutine(PeekForRoute(source, dest, taskToRestore));
    }


    IEnumerator PeekForRoute(MonoBehaviour source, MonoBehaviour dest, GameTask taskToRestore)
    {
        bool wasExpanded = isExpanded;

        if (wasExpanded)
        {
            isExpanded = false;
            yield return StartCoroutine(AnimateExpand(false));
        }

        // callback to FacilityHighlightSystem to notify AgentConversationUI panel when done
        FacilityHighlightSystem.Instance?.PreviewRouteAndCallback(source, dest, () =>
        {
            if (!gameObject.activeInHierarchy)
            {
                Debug.LogWarning("[AgentConversationUI] Panel inactive when restore callback fired — skipping.");
                return;
            }
            StartCoroutine(RestoreUIAfterPreview(wasExpanded, taskToRestore));
        });
    }

    IEnumerator PeekForMultiRoute(List<MonoBehaviour> sources, MonoBehaviour dest, GameTask taskToRestore)
    {
        bool wasExpanded = isExpanded;

        if (wasExpanded)
        {
            isExpanded = false;
            yield return StartCoroutine(AnimateExpand(false));
        }

        if (FacilityHighlightSystem.Instance == null)
        {
            yield return new WaitForSecondsRealtime(2f);
            if (gameObject.activeInHierarchy)
                StartCoroutine(RestoreUIAfterPreview(wasExpanded, taskToRestore));
            yield break;
        }

        FacilityHighlightSystem.Instance.HighlightMultiSourceRoute(sources, dest, () =>
        {
            if (!gameObject.activeInHierarchy)
            {
                Debug.LogWarning("[AgentConversationUI] Panel inactive when restore callback fired — skipping.");
                return;
            }
            StartCoroutine(RestoreUIAfterPreview(wasExpanded, taskToRestore));
        });
    }

    private IEnumerator RestoreUIAfterPreview(bool wasExpanded, GameTask taskToRestore)
    {
        if (wasExpanded)
        {
            isExpanded = true;
            yield return StartCoroutine(AnimateExpand(true));
        }
        if (taskToRestore != null)
        {
            currentSelectedTask = taskToRestore;
            UpdateSelectedTaskHighlight();
            DisplayTaskConversation(taskToRestore);
        }
    }

    void DisplayInteractiveNumericalInput(AgentNumericalInput input)
    {
        GameObject inputItem = Instantiate(numericalInputPrefab, conversationContent);
        NumericalInputUI inputUI = inputItem.GetComponent<NumericalInputUI>();
        if (inputUI != null)
            inputUI.Initialize(input, null);
        currentConversationItems.Add(inputItem);
    }

    void OnLocalChoiceSelected(AgentChoice choice)
    {
        localSelectedChoice = choice;
        foreach (GameObject item in currentConversationItems)
        {
            AgentChoiceUI choiceUI = item.GetComponent<AgentChoiceUI>();
            if (choiceUI != null && choiceUI.GetChoice() != choice)
                choiceUI.SetSelected(false);
        }
    }

    void OnConfirmButtonClicked()
    {
        GameLogPanel.Instance?.LogUIInteraction(
            $"Confirm button clicked | agent={SlotName(currentSelectedAgent)} | task={currentSelectedTask?.taskTitle ?? "none"} | choice={localSelectedChoice?.choiceText ?? "none"}");

        // Continuous-agent inline proposals have no backing GameTask — if one is
        // selected, the panel Confirm executes it directly.
        if (TryInlineConfirm())
        {
            Debug.Log("inline tried!");
            return;
        }

        if (currentSelectedTask == null)
        {
            Debug.Log("null task!");
            return;
        }
        TaskDetailUI tui = FindObjectOfType<TaskDetailUI>();
        if (tui == null)
        {
            Debug.Log("tui null!");
            return;
        }

        if (!tui.TryConfirmTask(currentSelectedTask, localSelectedChoice, out string errorMessage))
        {
            GameLogPanel.Instance?.LogUIInteraction(
                $"Task confirmation failed | task={currentSelectedTask.taskTitle} | error={errorMessage}");
            bool wasAtBottom = IsAtScrollBottom();
            DisplaySystemMessage($"Error: {errorMessage}");
            if (wasAtBottom)
                ScrollToBottom();
            else
                ShowNewMessagePopup(1);
            return;
        }

        RefreshHistoricalTasks();
        DisplayLatestConversation();
    }
    
    // The "No messages yet" note on an empty chat; dropped when the first real bubble lands.
    GameObject emptyStateBubble;

    void DropEmptyState()
    {
        if (emptyStateBubble == null) return;
        currentConversationItems.Remove(emptyStateBubble);
        Destroy(emptyStateBubble);
        emptyStateBubble = null;
    }

    GameObject DisplaySystemMessage(string message)
    {
        GameObject messageItem = Instantiate(agentMessagePrefab, conversationContent);
        NormalizeBubbleRect(messageItem);
        AgentMessageUI messageUI = messageItem.GetComponent<AgentMessageUI>();
        
        if (messageUI != null)
        {
            Sprite agentAvatar = GetOfficerAvatar(currentSelectedAgent);
            AgentMessage systemMessage = new AgentMessage(message, agentAvatar);
            messageUI.Initialize(systemMessage);
            messageUI.ShowFullMessage();
            
            if (messageUI.messageText != null)
            {
                messageUI.messageText.color = Color.gray;
                messageUI.messageText.fontStyle = FontStyles.Italic;
            }
        }
        currentConversationItems.Add(messageItem);
        return messageItem;
    }
    
    Sprite GetOfficerAvatar(TaskOfficer officer)
    {
        if (TaskSystem.Instance == null) return null;
        
        switch (officer)
        {
            case TaskOfficer.DisasterOfficer: return TaskSystem.Instance.defaultAgentSprite;
            case TaskOfficer.WorkforceService: return TaskSystem.Instance.workforceServiceSprite;
            case TaskOfficer.LodgingMassCare: return TaskSystem.Instance.lodgingMassCareSprite;
            case TaskOfficer.ExternalRelationship: return TaskSystem.Instance.externalRelationshipSprite;
            case TaskOfficer.FoodMassCare: return TaskSystem.Instance.foodMassCareSprite;
            default: return TaskSystem.Instance.defaultAgentSprite;
        }
    }
    
    void DisplayAgentMessage(AgentMessage message)
    {
        DropEmptyState();
        GameObject messageItem = Instantiate(agentMessagePrefab, conversationContent);
        NormalizeBubbleRect(messageItem);
        AgentMessageUI messageUI = messageItem.GetComponent<AgentMessageUI>();

        if (messageUI != null)
        {
            messageUI.Initialize(message, OnFacilityLinkClicked);
            messageUI.ShowFullMessage();
        }
        currentConversationItems.Add(messageItem);
    }

    /// <summary>
    /// The agent message prefab ships with a baked-in offset (anchoredPosition.x ~= 312)
    /// and a zero-width root that the conversation panel's VerticalLayoutGroup does NOT
    /// expand (Child Force Expand Width = false). Long auto-agent summaries render off
    /// the right edge of the panel. Force the root to top-stretch within the parent so
    /// VLG can place it correctly and width tracks the panel.
    /// </summary>
    void NormalizeBubbleRect(GameObject bubble)
    {
        if (bubble == null) return;
        RectTransform rt = bubble.GetComponent<RectTransform>();
        if (rt == null) return;
        rt.anchorMin = new Vector2(0f, 1f);
        rt.anchorMax = new Vector2(1f, 1f);
        rt.pivot = new Vector2(0.5f, 1f);
        rt.anchoredPosition = Vector2.zero;
        rt.sizeDelta = new Vector2(0f, rt.sizeDelta.y);
    }

    void OnFacilityLinkClicked(string facilityObjectName)
    {
        GameLogPanel.Instance?.LogUIInteraction(
            $"Facility link clicked in conversation | agent={SlotName(currentSelectedAgent)} | task={currentSelectedTask?.taskTitle ?? "none"} | facility={facilityObjectName}");
        StartCoroutine(PeekAtFacility(facilityObjectName, currentSelectedTask));
    }

    IEnumerator PeekAtFacility(string facilityObjectName, GameTask taskToRestore)
    {
        bool wasExpanded = isExpanded;

        if (wasExpanded)
        {
            isExpanded = false;
            yield return StartCoroutine(AnimateExpand(false));
        }
        FacilityHighlightSystem.Instance?.HighlightFacilityWithCallback(facilityObjectName, () =>
        {
            if (!gameObject.activeInHierarchy)
            {
                Debug.LogWarning("[AgentConversationUI] Panel inactive when restore callback fired — skipping.");
                return;
            }
            StartCoroutine(RestoreUIAfterFacilityPeek(wasExpanded, taskToRestore));
        });
    }


    private IEnumerator RestoreUIAfterFacilityPeek(bool wasExpanded, GameTask taskToRestore)
    {
        if (wasExpanded)
        {
            isExpanded = true;
            yield return StartCoroutine(AnimateExpand(true));
        }
        if (taskToRestore != null)
        {
            currentSelectedTask = taskToRestore;
            UpdateSelectedTaskHighlight();
            DisplayTaskConversation(taskToRestore);
        }
    }

    void DisplayHistoricalChoice(AgentChoice choice)
    {
        GameObject choiceItem = Instantiate(agentChoicePrefab, conversationContent);
        AgentChoiceUI choiceUI = choiceItem.GetComponent<AgentChoiceUI>();

        if (choiceUI != null)
            choiceUI.InitializeAsHistorical(choice, choice.choiceId == currentSelectedTask?.selectedChoiceId, currentSelectedTask);
        currentConversationItems.Add(choiceItem);
    }

    void DisplayHistoricalNumericalInput(AgentNumericalInput input)
    {
        GameObject inputItem = Instantiate(numericalInputPrefab, conversationContent);
        NumericalInputUI inputUI = inputItem.GetComponent<NumericalInputUI>();
        
        if (inputUI != null)
            inputUI.InitializeAsHistorical(input);
        currentConversationItems.Add(inputItem);
    }
    
    void DisplayNoTasksMessage()
    {
        DisplaySystemMessage($"No tasks found for {currentSelectedAgent}");
    }
    
    void ClearConversation()
    {
        typingMessages.Clear();
        foreach (GameObject item in currentConversationItems)
            if (item != null) Destroy(item);
        currentConversationItems.Clear();

        // The waiting bubble is tracked separately from currentConversationItems;
        // drop it here so a stale one can't linger after a re-render. If the
        // officer is still generating, RefreshTypingIndicator re-adds it below.
        if (typingIndicatorItem != null)
        {
            Destroy(typingIndicatorItem);
            typingIndicatorItem = null;
        }

        // Drop any live inline-proposal selection tied to the cards we just destroyed,
        // so a stale pick can't hijack the panel Confirm after a tab switch. A live
        // proposal for the newly displayed officer re-populates this via RenderInlineProposal.
        inlineChoiceCardUIs.Clear();
        inlineSelectedPackageIndex = -1;
    }
    
    bool IsAtScrollBottom() =>
        conversationScrollView == null || conversationScrollView.verticalNormalizedPosition <= 0.05f;

    void OnConversationScrollChanged(Vector2 _)
    {
        if (IsAtScrollBottom()) HideNewMessagePopup();
    }

    void ShowNewMessagePopup(int delta)
    {
        newMessageCount += delta;
        if (newMessagePopup != null)
        {
            newMessagePopup.SetActive(true);
            if (newMessageCountText != null)
                newMessageCountText.text = $"{newMessageCount} new message{(newMessageCount == 1 ? "" : "s")}";
        }
    }

    void HideNewMessagePopup()
    {
        newMessageCount = 0;
        if (newMessagePopup != null) newMessagePopup.SetActive(false);
    }

    public void OnNewMessagePopupClicked()
    {
        GameLogPanel.Instance?.LogUIInteraction($"New message popup clicked | agent={SlotName(currentSelectedAgent)}");
        HideNewMessagePopup();
        ScrollToBottom();
    }

    void ScrollToBottom()
    {
        if (suppressScrollToBottom) return;
        if (conversationScrollView != null)
            StartCoroutine(ScrollToBottomCoroutine());
    }
    
    IEnumerator ScrollToBottomCoroutine()
    {
        followBottom = true;
        yield return new WaitForEndOfFrame();
        Canvas.ForceUpdateCanvases();
        yield return new WaitForEndOfFrame();
        conversationScrollView.verticalNormalizedPosition = 0f;
    }

    /// <summary>
    /// Add agent conversational message to UI.
    /// Called by WebSocketManager when agent_message is received.
    /// </summary>
    public void AddAgentMessage(TaskOfficer officer, string content, string messageType,
                                TaskOfficer? fromOfficer = null, string fromName = null)
    {
        // INTER-OFFICER MESSAGE. `officer` is the RECIPIENT (whose tab this belongs in) and
        // `fromOfficer` the sender. Label it so the director can tell at a glance that this
        // is officers talking to each other rather than an officer addressing them -- that
        // distinction is the whole point of showing these at all.
        if (fromOfficer.HasValue)
        {
            string who = string.IsNullOrEmpty(fromName)
                       ? fromOfficer.Value.ToString()
                       : fromName;
            // In the team chat every line is from someone, so it reads as a name, not "From:".
            content = officer == TeamChannel
                    ? $"<b>{who}</b>\n{HighlightMentions(content)}"
                    : $"<b>From: {who}</b>\n{content}";
        }

        // Persist to per-officer history first so tab switches can replay it.
        RecordAgentMessage(officer, content, fromOfficer);

        // Only display now if this officer's CHAT is on screen (never into a task view).
        if (officer != currentSelectedAgent || !isExpanded || !viewingChat)
        {
            MarkUnread(officer);
            if (showDebugInfo)
                Debug.Log($"Message from {officer} stored (not currently displayed)");
            return;
        }

        // Create agent message in conversation
        if (agentMessagePrefab != null && conversationContent != null)
        {
            DropEmptyState();
            bool wasAtBottom = followBottom;
            GameObject messageItem = Instantiate(agentMessagePrefab, conversationContent);
            NormalizeBubbleRect(messageItem);
            AgentMessageUI messageUI = messageItem.GetComponent<AgentMessageUI>();

            if (messageUI != null)
            {
                // Use the correct officer avatar so the live render matches the replay --
                // the SENDER's for a peer message, this tab's officer otherwise.
                var agentMsg = new AgentMessage(content, GetOfficerAvatar(fromOfficer ?? officer));
                messageUI.Initialize(agentMsg);
                StartCoroutine(messageUI.PlayTypingEffect(0.02f));
                typingMessages.Add(messageUI);
            }
            else
            {
                // Fallback if AgentMessageUI component not found
                TextMeshProUGUI messageText = messageItem.GetComponentInChildren<TextMeshProUGUI>();
                if (messageText != null) messageText.text = content;
            }

            currentConversationItems.Add(messageItem);
            // Follow the conversation only if the reader is at the bottom; someone reading
            // further up gets the "new message" pill instead of being pulled away.
            if (wasAtBottom) StartCoroutine(ScrollToBottomCoroutine());
            else ShowNewMessagePopup(1);

            if (showDebugInfo)
                Debug.Log($"Added {messageType} message from {officer}: {content}");
        }
    }

    // ── Standing orders (add_to_autonomy_list) ──────────────────────────
    // An officer asks to use one action tool on its own at round start, when a condition
    // holds. The card shows the tool and the condition; the Director can Allow, Deny, or
    // Modify (reword the condition only — the tool is fixed). The router waits for the
    // answer (autonomy_decision) and later reports the outcome (autonomy_update).

    /// <summary>Called by WebSocketManager for an autonomy_proposal frame.</summary>
    /// <param name="from">The officer asking, when the card is shown in another chat (the
    /// Team tab): its face goes on the card.</param>
    public void AddAutonomyProposal(TaskOfficer officer, AutonomyProposalMessage msg,
                                    TaskOfficer? from = null)
    {
        if (msg == null) return;
        AppendHistory(officer, new ConversationEntry
        {
            kind = EntryKind.AutonomyProposal,
            autonomy = msg,
            autonomyStatus = "pending",
            autonomyContext = msg.context,
            avatar = GetOfficerAvatar(from ?? officer),
        });
        GameLogPanel.Instance?.LogUIInteraction("agent_info", "autonomy_card_shown",
            $"agent={msg.agent_name} | proposal={msg.proposal_id} | tool={msg.tool} {msg.args_display} | when={msg.context}");
        if (officer != currentSelectedAgent || !isExpanded || !viewingChat)
        {
            MarkUnread(officer);
            return;
        }
        DisplayLatestConversation();
        StartCoroutine(ScrollToBottomCoroutine());
    }

    /// <summary>Called by WebSocketManager for an autonomy_update frame: the router's final
    /// word on a card (accepted as R3, or withdrawn because the Director moved on).</summary>
    public void ApplyAutonomyUpdate(AutonomyUpdateMessage msg)
    {
        if (msg == null || string.IsNullOrEmpty(msg.proposal_id)) return;
        foreach (var kv in conversationHistory)
        {
            foreach (var e in kv.Value)
            {
                if (e.kind != EntryKind.AutonomyProposal || e.autonomy == null
                    || e.autonomy.proposal_id != msg.proposal_id) continue;
                if (!string.IsNullOrEmpty(msg.status)) e.autonomyStatus = msg.status;
                if (!string.IsNullOrEmpty(msg.rule_id)) e.autonomyRuleId = msg.rule_id;
                if (!string.IsNullOrEmpty(msg.context)) e.autonomyContext = msg.context;
                e.autonomyModifying = false;
                RefreshChatIfShowing(kv.Key);
                return;
            }
        }
    }

    void RefreshChatIfShowing(TaskOfficer officer)
    {
        if (officer == currentSelectedAgent && isExpanded && viewingChat)
            RedrawKeepingScroll();
    }

    // A redraw of the chat already on screen (a card answered or updated, a proposal applied)
    // rebuilds it from history, which left the view at the top. Keep the reader where they
    // were, measured from the bottom: at the bottom stays at the bottom, scrolled up stays put.
    bool restoringScroll;

    void RedrawKeepingScroll()
    {
        float fromBottom = followBottom ? 0f : ScrollDistanceFromBottom();
        restoringScroll = true;
        try { DisplayLatestConversation(); }
        finally { restoringScroll = false; }
        StartCoroutine(RestoreScrollFromBottom(fromBottom));
    }

    float ScrollOverflow()
    {
        if (conversationScrollView == null || conversationScrollView.content == null) return 0f;
        RectTransform vp = conversationScrollView.viewport != null
            ? conversationScrollView.viewport : (RectTransform)conversationScrollView.transform;
        return Mathf.Max(0f, conversationScrollView.content.rect.height - vp.rect.height);
    }

    float ScrollDistanceFromBottom() =>
        conversationScrollView == null ? 0f
            : conversationScrollView.verticalNormalizedPosition * ScrollOverflow();

    IEnumerator RestoreScrollFromBottom(float fromBottom)
    {
        yield return new WaitForEndOfFrame();
        Canvas.ForceUpdateCanvases();
        yield return new WaitForEndOfFrame();
        if (conversationScrollView == null) yield break;
        float overflow = ScrollOverflow();
        conversationScrollView.verticalNormalizedPosition =
            (fromBottom <= 20f || overflow <= 0f) ? 0f : Mathf.Clamp01(fromBottom / overflow);
    }

    // The card is one self-contained box, built in code (no prefab): the request text, a row
    // with a square ✓ (allow) and ✗ (deny), and a wide Modify under them. Modify opens an edit
    // box inside the card for the condition; ✓ then allows it with the Director's wording.
    // Once answered, the box keeps only the text and the outcome. Sizes are fixed here and the
    // total height is set on its LayoutElement, the same way AgentMessageUI sizes a bubble.
    const float AutonomyCardWidth = 480f;
    const float AutonomyPad = 26f;   // clears the dialog art's rim
    static readonly Color AutonomyCardColor = new Color(0.98f, 0.93f, 0.82f, 1f);
    static readonly Color AutonomyBorderColor = new Color(0.69f, 0.49f, 0.35f, 1f);
    static readonly Color AutonomyTextColor = new Color(0.24f, 0.18f, 0.18f, 1f);
    static readonly Color AutonomyTitleColor = new Color(0.55f, 0.33f, 0.16f, 1f);
    static readonly Color AutonomyAllowColor = new Color(0.27f, 0.62f, 0.36f, 1f);
    static readonly Color AutonomyDenyColor = new Color(0.78f, 0.29f, 0.26f, 1f);
    static readonly Color AutonomyModifyColor = new Color(0.93f, 0.63f, 0.09f, 1f);

    void RenderAutonomyProposal(TaskOfficer officer, ConversationEntry entry)
    {
        var p = entry.autonomy;
        if (p == null || conversationContent == null) return;
        bool pending = entry.autonomyStatus == "pending";
        string status;
        switch (entry.autonomyStatus)
        {
            case "accepted": status = $"<color=#2f7a43><b>Allowed</b></color>{RuleSuffix(entry)}"; break;
            case "edited": status = $"<color=#2f7a43><b>Allowed with your wording</b></color>{RuleSuffix(entry)}"; break;
            case "denied": status = "<color=#a33a33><b>Denied</b></color>"; break;
            case "withdrawn": status = "<i>Withdrawn — you moved on before answering.</i>"; break;
            default: status = entry.autonomyModifying
                ? "<i>Edit when it applies, then press the green check to allow it.</i>"
                : "<i>Let this officer do this on its own at the start of each round?</i>"; break;
        }
        string officerName = string.IsNullOrEmpty(p.agent_name) ? officer.ToString() : p.agent_name;
        string title = "Standing Order Request";
        string text = $"<b>{officerName}</b> asks to do this on its own:\n"
                    + $"<b>Action:</b> {p.tool} {p.args_display}\n"
                    + $"<b>When:</b> {entry.autonomyContext}"
                    + (string.IsNullOrEmpty(p.reason) ? "" : $"\n<i>Why: {p.reason}</i>")
                    + "\n" + status;

        float W = AutonomyCardWidth, inner = W - 2 * AutonomyPad;
        // A full-width row (sized like a message bubble's root) holding the card, so the card
        // can be slid to line up with the speech bubbles (see AlignAutonomyCard).
        GameObject row = new GameObject("AutonomyCardRow", typeof(RectTransform));
        row.transform.SetParent(conversationContent, false);
        NormalizeBubbleRect(row);
        GameObject card = new GameObject("AutonomyCard", typeof(RectTransform), typeof(Image));
        card.transform.SetParent(row.transform, false);
        var cardRT = (RectTransform)card.transform;
        cardRT.anchorMin = cardRT.anchorMax = new Vector2(0f, 1f);
        cardRT.pivot = new Vector2(0f, 1f);
        cardRT.anchoredPosition = new Vector2(AutonomyBubbleInset, 0f);
        var bg = card.GetComponent<Image>();
        // Same look as an officer's chat bubble: its sprite and color are read from the message
        // prefab, so the card follows any restyle of the bubbles. The dialog art is the fallback.
        Image bubble = agentMessagePrefab != null
            ? agentMessagePrefab.GetComponent<AgentMessageUI>()?.speechBubble : null;
        if (bubble != null && bubble.sprite != null)
        {
            bg.sprite = bubble.sprite;
            bg.type = bubble.type;
            bg.color = bubble.color;
            bg.pixelsPerUnitMultiplier = bubble.pixelsPerUnitMultiplier;
        }
        else if (autonomyCardSprite != null)
        {
            // The game's dialog panel (cream with a brown rim), as the other popups use.
            bg.sprite = autonomyCardSprite;
            bg.type = Image.Type.Sliced;
            bg.pixelsPerUnitMultiplier = 2f;
            bg.color = Color.white;
        }
        else
        {
            bg.color = AutonomyCardColor;
            var outline = card.AddComponent<Outline>();
            outline.effectColor = AutonomyBorderColor;
            outline.effectDistance = new Vector2(2f, -2f);
        }

        float y = AutonomyPad;
        var head = AutonomyText(card.transform, title, 24f, AutonomyTitleColor, TextAlignmentOptions.Center);
        if (autonomyTitleFont != null) head.font = autonomyTitleFont;
        float headH = Mathf.Ceil(head.GetPreferredValues(title, inner, 0f).y) + 2f;
        Place(head.rectTransform, AutonomyPad, y, inner, headH);
        y += headH + 6f;

        var label = AutonomyText(card.transform, text, 17f, AutonomyTextColor, TextAlignmentOptions.TopLeft);
        float textH = Mathf.Ceil(label.GetPreferredValues(text, inner, 0f).y) + 4f;
        Place(label.rectTransform, AutonomyPad, y, inner, textH);
        y += textH;

        if (pending)
        {
            TMP_InputField editField = null;
            if (entry.autonomyModifying)
            {
                y += 10f;
                editField = AutonomyEditField(card.transform, entry, officer);
                if (editField != null)
                {
                    Place((RectTransform)editField.transform, AutonomyPad, y, inner, 72f);
                    y += 72f;
                }
            }
            y += 14f;
            bool art = autonomyAllowSprite != null && autonomyDenySprite != null;
            float bw = art ? 76f : 56f, bh = art ? 64f : 56f;   // the art is 126x106
            TMP_InputField fieldRef = editField;
            var allow = AutonomyButton(card.transform, "Allow", AutonomyAllowColor, () =>
            {
                string ctx = fieldRef != null ? (fieldRef.text ?? "").Trim() : entry.autonomyContext;
                if (ctx.Length == 0) return;
                DecideAutonomy(officer, entry, "accept", ctx);
            });
            Place(allow, W * 0.30f - bw / 2f, y, bw, bh);
            var deny = AutonomyButton(card.transform, "Deny", AutonomyDenyColor,
                () => DecideAutonomy(officer, entry, "deny", entry.autonomyContext));
            Place(deny, W * 0.70f - bw / 2f, y, bw, bh);
            if (art)
            {
                SetButtonArt(allow, autonomyAllowSprite, Image.Type.Simple);
                SetButtonArt(deny, autonomyDenySprite, Image.Type.Simple);
            }
            else
            {
                AutonomyCheckIcon(allow);
                AutonomyCrossIcon(deny);
            }
            y += bh + 12f;
            var modify = AutonomyButton(card.transform, "Modify", AutonomyModifyColor, () =>
            {
                entry.autonomyModifying = !entry.autonomyModifying;
                if (entry.autonomyModifying) entry.autonomyDraft = entry.autonomyContext;
                GameLogPanel.Instance?.LogUIInteraction("agent_info", "autonomy_modify_toggled",
                    $"agent={p.agent_name} | proposal={p.proposal_id} | open={entry.autonomyModifying}");
                RefreshChatIfShowing(officer);
                if (entry.autonomyModifying) StartCoroutine(ScrollToBottomCoroutine());
            });
            const float mh = 46f;
            Place(modify, AutonomyPad + inner * 0.15f, y, inner * 0.7f, mh);
            if (autonomyModifySprite != null)
                SetButtonArt(modify, autonomyModifySprite, Image.Type.Sliced);
            var ml = AutonomyText(modify, entry.autonomyModifying ? "Cancel Edit" : "Modify", 22f,
                                  Color.white, TextAlignmentOptions.Center);
            if (autonomyTitleFont != null) ml.font = autonomyTitleFont;
            Stretch(ml.rectTransform);
            ml.rectTransform.offsetMax = new Vector2(0f, -4f);   // the art's shadow sits below the face
            y += mh;
        }
        y += AutonomyPad;

        cardRT.sizeDelta = new Vector2(W, y);
        var rowRT = (RectTransform)row.transform;
        rowRT.sizeDelta = new Vector2(rowRT.sizeDelta.x, y);
        var le = row.AddComponent<LayoutElement>();
        le.minHeight = le.preferredHeight = y;
        currentConversationItems.Add(row);
        StartCoroutine(AlignAutonomyCard(rowRT, cardRT));
    }

    // Where a speech bubble starts inside a message row: the avatar (77) plus the prefab's
    // padding and spacing (10 + 10). Used until a live bubble can be measured.
    const float AutonomyBubbleInset = 97f;

    /// <summary>After layout, put the card's left edge exactly under the speech bubbles' left
    /// edge, measured from a bubble on screen (their offset comes from nested layout groups in
    /// the message prefab, so it is measured rather than hard-coded).</summary>
    IEnumerator AlignAutonomyCard(RectTransform row, RectTransform card)
    {
        yield return new WaitForEndOfFrame();
        if (row == null || card == null || conversationContent == null) yield break;
        RectTransform bubble = null;
        foreach (Transform child in conversationContent)
        {
            var ui = child.GetComponent<AgentMessageUI>();
            if (ui != null && ui.enabled && ui.speechBubble != null
                && ui.speechBubble.gameObject.activeInHierarchy)
            { bubble = ui.speechBubble.rectTransform; break; }
        }
        if (bubble == null) yield break;
        var corners = new Vector3[4];
        bubble.GetWorldCorners(corners);
        float left = row.InverseTransformPoint(corners[0]).x - row.rect.xMin;
        if (left >= 0f && left < row.rect.width - 100f)
            card.anchoredPosition = new Vector2(left, card.anchoredPosition.y);
    }

    static string RuleSuffix(ConversationEntry e) =>
        string.IsNullOrEmpty(e.autonomyRuleId) ? "" : $" (standing order {e.autonomyRuleId})";

    TMP_FontAsset ChatFont() =>
        playerInputField != null && playerInputField.textComponent != null
            ? playerInputField.textComponent.font : null;

    TextMeshProUGUI AutonomyText(Transform parent, string text, float size, Color color,
                                 TextAlignmentOptions align)
    {
        var go = new GameObject("Text", typeof(RectTransform));
        go.transform.SetParent(parent, false);
        var t = go.AddComponent<TextMeshProUGUI>();
        var font = ChatFont();
        if (font != null) t.font = font;
        t.fontSize = size;
        t.color = color;
        t.alignment = align;
        t.enableWordWrapping = true;
        t.richText = true;
        t.raycastTarget = false;
        t.text = text;
        return t;
    }

    RectTransform AutonomyButton(Transform parent, string name, Color color, System.Action onClick)
    {
        var go = new GameObject(name + "Button", typeof(RectTransform), typeof(Image), typeof(Button));
        go.transform.SetParent(parent, false);
        var img = go.GetComponent<Image>();
        img.color = color;
        var btn = go.GetComponent<Button>();
        btn.targetGraphic = img;
        var colors = btn.colors;
        colors.highlightedColor = new Color(0.9f, 0.9f, 0.9f, 1f);
        colors.pressedColor = new Color(0.75f, 0.75f, 0.75f, 1f);
        btn.colors = colors;
        btn.onClick.AddListener(() => onClick());
        return (RectTransform)go.transform;
    }

    static void SetButtonArt(RectTransform button, Sprite sprite, Image.Type type)
    {
        var img = button.GetComponent<Image>();
        img.sprite = sprite;
        img.type = type;
        img.color = Color.white;
        img.preserveAspect = type == Image.Type.Simple;
        if (type == Image.Type.Sliced) img.pixelsPerUnitMultiplier = 2f;
    }

    // Fallback when the art is not assigned: ✓ and ✗ drawn from bars, so they do not depend on the font having those glyphs.
    static void AutonomyBar(RectTransform parent, float cx, float cy, float len, float angle)
    {
        var go = new GameObject("Bar", typeof(RectTransform), typeof(Image));
        go.transform.SetParent(parent, false);
        var rt = (RectTransform)go.transform;
        rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(0.5f, 0.5f);
        rt.sizeDelta = new Vector2(len, 6f);
        rt.anchoredPosition = new Vector2(cx, cy);
        rt.localRotation = Quaternion.Euler(0f, 0f, angle);
        var img = go.GetComponent<Image>();
        img.color = Color.white;
        img.raycastTarget = false;
    }

    static void AutonomyCheckIcon(RectTransform b)
    {
        AutonomyBar(b, -9f, -1f, 16f, -45f);   // short stroke, down to the bottom point
        AutonomyBar(b, 5f, 5f, 28f, 45f);      // long stroke, up to the right
    }

    static void AutonomyCrossIcon(RectTransform b)
    {
        AutonomyBar(b, 0f, 0f, 34f, 45f);
        AutonomyBar(b, 0f, 0f, 34f, -45f);
    }

    TMP_InputField AutonomyEditField(Transform parent, ConversationEntry entry, TaskOfficer officer)
    {
        if (playerInputField == null) return null;
        // A clone of the chat input, so it keeps the project's input styling.
        GameObject panel = Instantiate(playerInputField.gameObject);
        panel.name = "AutonomyEdit";
        panel.transform.SetParent(parent, false);
        panel.transform.localScale = Vector3.one;
        panel.SetActive(true);
        var field = panel.GetComponent<TMP_InputField>();
        if (field == null) return null;
        field.onSubmit.RemoveAllListeners();
        field.onValueChanged.RemoveAllListeners();
        field.onEndEdit.RemoveAllListeners();
        field.lineType = TMP_InputField.LineType.MultiLineSubmit;
        field.interactable = true;
        field.text = entry.autonomyDraft ?? entry.autonomyContext ?? "";
        if (field.placeholder is TMP_Text ph) ph.text = "When should the officer do this?";
        field.onValueChanged.AddListener(v => entry.autonomyDraft = v);
        field.onSubmit.AddListener(v =>
        {
            string ctx = (v ?? "").Trim();
            if (ctx.Length > 0) DecideAutonomy(officer, entry, "accept", ctx);
        });
        return field;
    }

    static void Place(RectTransform rt, float x, float yDown, float w, float h)
    {
        rt.anchorMin = rt.anchorMax = new Vector2(0f, 1f);
        rt.pivot = new Vector2(0f, 1f);
        rt.anchoredPosition = new Vector2(x, -yDown);
        rt.sizeDelta = new Vector2(w, h);
    }

    static void Stretch(RectTransform rt)
    {
        rt.anchorMin = Vector2.zero;
        rt.anchorMax = Vector2.one;
        rt.offsetMin = rt.offsetMax = Vector2.zero;
    }

    void DecideAutonomy(TaskOfficer officer, ConversationEntry entry, string decision, string context)
    {
        if (entry.autonomyStatus != "pending" || entry.autonomy == null) return;
        bool edited = decision == "accept" && context != entry.autonomy.context;
        bool sent = WebSocketManager.Instance != null
                    && WebSocketManager.Instance.SendAutonomyDecision(
                        entry.autonomy.proposal_id, entry.autonomy.agent_name, decision, context, edited);
        GameLogPanel.Instance?.LogUIInteraction("agent_info", "autonomy_decision",
            $"agent={entry.autonomy.agent_name} | proposal={entry.autonomy.proposal_id} | "
            + $"decision={decision} | edited={edited} | sent={sent} | when={context}");
        if (!sent)
        {
            AddAgentMessage(officer, "⚠️ Not connected — your answer wasn't delivered. Try again "
                            + "once the connection is back.", "system_error");
            return;
        }
        entry.autonomyStatus = decision == "accept" ? (edited ? "edited" : "accepted") : "denied";
        entry.autonomyContext = context;
        entry.autonomyModifying = false;
        RefreshChatIfShowing(officer);
    }

    public void AddAgentMessageWithChoices(
        TaskOfficer officer,
        string content,
        string messageType,
        string reasoning,
        ActionPackage[] packages,
        GameAction[] availableActions)
    {
        bool hasPackages = packages != null && packages.Length > 0;

        // Continuous agents render proposals INLINE in the chat timeline — no
        // GameTask is created. Persist the lead-in text and the proposal itself as
        // ordered timeline entries so they replay in posted order on tab switch /
        // reopen (the split "history first, task last" render is what reordered them).
        RecordAgentMessage(officer, content);
        string agentName = GetCurrentAgentName(officer);
        if (hasPackages)
            RecordInlineProposal(officer, packages, availableActions, agentName);

        // Only display now if this officer's CHAT is on screen (never into a task view).
        if (officer != currentSelectedAgent || !isExpanded || !viewingChat)
        {
            MarkUnread(officer);
            if (showDebugInfo)
                Debug.Log($"Message with choices from {officer} stored (not currently displayed)");
            return;
        }

        // Create agent message in conversation
        if (agentMessagePrefab != null && conversationContent != null)
        {
            DropEmptyState();
            bool wasAtBottom = followBottom;
            GameObject messageItem = Instantiate(agentMessagePrefab, conversationContent);
            NormalizeBubbleRect(messageItem);
            AgentMessageUI messageUI = messageItem.GetComponent<AgentMessageUI>();

            if (messageUI != null)
            {
                // Use the correct officer avatar so the live render matches the replay.
                var agentMsg = new AgentMessage(content, GetOfficerAvatar(officer));
                messageUI.Initialize(agentMsg);
                StartCoroutine(messageUI.PlayTypingEffect(0.02f));
                typingMessages.Add(messageUI);
            }
            else
            {
                // Fallback if AgentMessageUI component not found
                TextMeshProUGUI messageText = messageItem.GetComponentInChildren<TextMeshProUGUI>();
                if (messageText != null) messageText.text = content;
            }

            currentConversationItems.Add(messageItem);

            // Add inline choice cards below the message (interactive — this is the
            // latest live proposal).
            if (hasPackages)
                RenderInlineProposal(officer, packages, availableActions, agentName, interactive: true);

            if (wasAtBottom) StartCoroutine(ScrollToBottomCoroutine());
            else ShowNewMessagePopup(1);

            if (showDebugInfo)
                Debug.Log($"Added {messageType} message with {(packages != null ? packages.Length : 0)} choices from {officer}");
        }
    }

    /// <summary>
    /// Render a continuous agent's proposal as inline choice cards under the current
    /// conversation flow. Used both for the live proposal and for in-order replay on
    /// tab switch. When interactive, each card is clickable (executes the package and
    /// sends choice_made) and a free-text "type anything" card is appended; otherwise
    /// the cards render as historical (non-clickable) so only the latest proposal is live.
    /// </summary>
    void RenderInlineProposal(TaskOfficer officer, ActionPackage[] packages,
                              GameAction[] availableActions, string agentName, bool interactive)
    {
        if (agentChoicePrefab == null || conversationContent == null
            || packages == null || packages.Length == 0)
            return;

        // Fresh select-then-confirm state for this live proposal render. Only one
        // proposal is live/visible at a time (RecordInlineProposal demotes prior
        // ones), so the tracking lists are rebuilt per interactive render.
        if (interactive)
        {
            inlineChoiceCardUIs.Clear();
            inlineSelectedPackageIndex = -1;
            // A live inline proposal is confirmed via the shared panel Confirm button;
            // make sure it's visible (a prior historical-task view may have hidden it).
            if (confirmButton != null)
                confirmButton.gameObject.SetActive(true);
        }

        foreach (var package in packages)
        {
            if (interactive)
            {
                // Store data so the confirm handler can execute this package.
                inlineChoiceDataMap[package.package_index] = new InlineChoiceData
                {
                    agentName = agentName,
                    packages = packages,
                    availableActions = availableActions
                };
            }

            GameObject choiceItem = Instantiate(agentChoicePrefab, conversationContent);
            AgentChoiceUI choiceUI = choiceItem.GetComponent<AgentChoiceUI>();
            if (choiceUI != null)
            {
                string choiceText = FormatPackageActions(package, availableActions);
                AgentChoice choice = new AgentChoice(package.package_index, choiceText);
                choice.agentReasoning = FormatChoiceDescription(package, availableActions);

                if (interactive)
                {
                    choiceUI.Initialize(choice, null);
                    inlineChoiceCardUIs.Add(choiceUI);
                    if (choiceUI.choiceButton != null)
                    {
                        int capturedIndex = package.package_index; // Capture for closure
                        // Clicking a card only SELECTS (highlights) it — the inline
                        // confirm button below is what executes. Mirrors the task path.
                        choiceUI.choiceButton.onClick.RemoveAllListeners();
                        choiceUI.choiceButton.onClick.AddListener(() => OnInlineChoiceSelected(capturedIndex));
                    }
                }
                else
                {
                    // Superseded proposal — render as a non-clickable historical card.
                    choiceUI.InitializeAsHistorical(choice, false);
                }
            }

            currentConversationItems.Add(choiceItem);
        }

        // A "type anything" card lets the director free-text the agent (repropose /
        // clarify / chat) right in the choices list — only for the live proposal.
        // if (interactive)
        //     AddFreeTextChoiceCard(officer);
    }

    void UpdateTaskChoices(TaskOfficer officer, string reasoning, ActionPackage[] packages, GameAction[] availableActions)
    {
        // Find the task for this officer
        if (TaskSystem.Instance == null)
        {
            Debug.LogWarning("[AgentConversationUI] TaskSystem.Instance is null, cannot update task choices");
            return;
        }

        // Get agent name from officer
        string agentName = GetCurrentAgentName(officer);

        // Search through active tasks to find one matching this agent
        GameTask targetTask = null;
        foreach (var task in TaskSystem.Instance.activeTasks)
        {
            if (task.multiAgentProposal != null &&
                task.multiAgentProposal.agent_name == agentName)
            {
                targetTask = task;
                break;
            }
        }

        if (targetTask == null)
        {
            if (showDebugInfo)
                Debug.Log($"[AgentConversationUI] No task with multiAgentProposal found for {agentName}");
            return;
        }

        // Update the task's multiAgentProposal with new choices
        targetTask.multiAgentProposal.reasoning = reasoning;
        targetTask.multiAgentProposal.packages = packages;
        targetTask.multiAgentProposal.available_actions = availableActions;

        // Update the agentChoices list as well
        targetTask.agentChoices.Clear();
        for (int i = 0; i < packages.Length; i++)
        {
            var package = packages[i];
            string choiceText = FormatPackageActions(package, availableActions);
            AgentChoice choice = new AgentChoice(package.package_index, choiceText);

            // Build detailed description: package description + action list
            choice.agentReasoning = FormatChoiceDescription(package, availableActions);

            targetTask.agentChoices.Add(choice);
        }

        if (showDebugInfo)
            Debug.Log($"[AgentConversationUI] Updated task {targetTask.taskId} with {packages.Length} new choices");
    }

    string FormatPackageActions(ActionPackage package, GameAction[] availableActions)
    {
        // Use the package label as the primary choice text (strategy name from LLM)
        if (!string.IsNullOrEmpty(package.label))
        {
            return package.label;
        }

        // Fallback: list action descriptions if no label provided
        if (package.action_indices == null || package.action_indices.Length == 0)
            return "No actions";

        var actionNames = new System.Collections.Generic.List<string>();
        foreach (int idx in package.action_indices)
        {
            if (idx >= 0 && idx < availableActions.Length)
            {
                // Use description or action_id as display name
                string actionName = availableActions[idx].description;
                if (string.IsNullOrEmpty(actionName))
                    actionName = availableActions[idx].action_id;
                actionNames.Add(actionName);
            }
        }

        return string.Join(", ", actionNames);
    }

    string FormatChoiceDescription(ActionPackage package, GameAction[] availableActions)
    {
        // Build a detailed description with package description + action list
        System.Text.StringBuilder desc = new System.Text.StringBuilder();

        // Add package description from LLM if available
        if (!string.IsNullOrEmpty(package.description))
        {
            desc.AppendLine(package.description);
        }

        // Add action list
        if (package.action_indices != null && package.action_indices.Length > 0)
        {
            if (desc.Length > 0) desc.AppendLine(); // Add spacing

            desc.AppendLine("Actions:");
            foreach (int idx in package.action_indices)
            {
                if (idx >= 0 && idx < availableActions.Length)
                {
                    string actionName = availableActions[idx].description;
                    if (string.IsNullOrEmpty(actionName))
                        actionName = availableActions[idx].action_id;
                    desc.AppendLine($"• {actionName}");
                }
            }
        }

        return desc.ToString().TrimEnd();
    }

    // Clicking a choice card only SELECTS it: highlight this card, un-highlight the
    // siblings, and record the pick. Nothing executes until the panel Confirm button
    // is pressed (OnConfirmButtonClicked -> TryInlineConfirm). Mirrors the task path's
    // OnChoiceSelected.
    void OnInlineChoiceSelected(int packageIndex)
    {
        Debug.Log($"[AgentConversationUI] Inline choice selected: {packageIndex}");
        GameLogPanel.Instance?.LogUIInteraction("choice", "choice_selected",
            $"agent={SlotName(currentSelectedAgent)} | package_index={packageIndex}");

        // Only selectable while the proposal is still live (present in the data map).
        if (!inlineChoiceDataMap.ContainsKey(packageIndex))
        {
            Debug.LogWarning($"[AgentConversationUI] Inline choice {packageIndex} is no longer selectable");
            return;
        }

        inlineSelectedPackageIndex = packageIndex;

        // Highlight the picked card, clear the rest (single-select). The shared panel
        // confirmButton (OnConfirmButtonClicked) executes it.
        foreach (var card in inlineChoiceCardUIs)
        {
            if (card == null) continue;
            var c = card.GetChoice();
            card.SetSelected(c != null && c.choiceId == packageIndex);
        }
    }

    // Execute the currently-selected inline package. Invoked from OnConfirmButtonClicked
    // (the shared panel Confirm button) when a live inline proposal is selected.
    // Returns true if it handled the confirm, false if there was nothing to confirm.
    bool TryInlineConfirm()
    {
        int packageIndex = inlineSelectedPackageIndex;
        if (packageIndex < 0 || !inlineChoiceDataMap.ContainsKey(packageIndex))
            return false;

        Debug.Log($"[AgentConversationUI] Inline confirm for package {packageIndex}");
        GameLogPanel.Instance?.LogUIInteraction("choice", "choice_confirm_clicked",
            $"agent={SlotName(currentSelectedAgent)} | package_index={packageIndex}");

        InlineChoiceData data = inlineChoiceDataMap[packageIndex];

        // Find the selected package by matching package_index
        ActionPackage selectedPackage = null;
        for (int i = 0; i < data.packages.Length; i++)
        {
            if (data.packages[i].package_index == packageIndex)
            {
                selectedPackage = data.packages[i];
                break;
            }
        }

        if (selectedPackage == null)
        {
            Debug.LogError($"[AgentConversationUI] Package not found for choice {packageIndex}");
            return false;
        }

        Debug.Log($"[AgentConversationUI] Executing inline choice package {packageIndex} with {selectedPackage.action_indices.Length} actions");

        // Consume the whole proposal on confirm: clear every package index that shared
        // this InlineChoiceData so a second confirm can't re-run ExecuteInlineChoicePackage
        // and double-execute. The router's _pending_choice is single-shot too, so later
        // confirms are dead anyway.
        foreach (var pkg in data.packages)
            inlineChoiceDataMap.Remove(pkg.package_index);
        inlineSelectedPackageIndex = -1;

        // Mark the latest inline proposal historical so a tab-reopen replays it as
        // non-clickable rather than resurrecting live cards.
        if (conversationHistory.TryGetValue(currentSelectedAgent, out var hist))
        {
            foreach (var e in hist)
                if (e.kind == EntryKind.InlineProposal) e.proposalLive = false;
        }

        // Execute actions (similar to TaskDetailUI.ExecuteActionPackage)
        StartCoroutine(ExecuteInlineChoicePackage(data.agentName, packageIndex, selectedPackage, data.availableActions));
        return true;
    }

    System.Collections.IEnumerator ExecuteInlineChoicePackage(
        string agentName,
        int packageIndex,
        ActionPackage package,
        GameAction[] availableActions)
    {
        List<string> executionResults = new List<string>();

        // Execute each action in the package
        foreach (int actionIdx in package.action_indices)
        {
            if (actionIdx >= 0 && actionIdx < availableActions.Length)
            {
                GameAction action = availableActions[actionIdx];
                string actionName = action.description ?? action.action_id;
                Debug.Log($"[AgentConversationUI] Executing inline choice action: {actionName}");

                // Execute action via ActionExecutor instance
                if (ActionExecutor.Instance != null)
                {
                    var result = ActionExecutor.Instance.ExecuteAction(action);
                    // Build the result JSON by hand (mirrors TaskDetailUI): Unity's
                    // JsonUtility.ToJson silently serializes an anonymous type to "{}"
                    // because it only emits public *fields* of [Serializable] types,
                    // not the properties of an anon object. That produced [{},{},...],
                    // so the router read every action as success=null → "FAILED" and
                    // the continuous agent re-did the whole package. Emit the exact
                    // shape the router reads: action_index, action_id, success, error.
                    executionResults.Add(
                        $"{{\"action_index\":{actionIdx}," +
                        $"\"action_id\":\"{action.action_id}\"," +
                        $"\"success\":{(result.success ? "true" : "false")}," +
                        $"\"error\":{(result.error_message != null ? "\"" + result.error_message.Replace("\"", "\\\"") + "\"" : "null")}}}");
                }
                else
                {
                    Debug.LogError("[AgentConversationUI] ActionExecutor.Instance is null!");
                    executionResults.Add(
                        $"{{\"action_index\":{actionIdx}," +
                        $"\"action_id\":\"{action.action_id}\"," +
                        $"\"success\":false," +
                        $"\"error\":\"ActionExecutor not found\"}}");
                }

                // Use REALTIME wait: the game is paused (Time.timeScale = 0) during the
                // planning/proposal phase, so WaitForSeconds (scaled) would hang forever
                // after the first action and SendChoiceMade below would never fire,
                // leaving the router's _pending_choice blocked. The task-confirm path
                // (TaskDetailUI) executes actions with no wait at all, so a tiny realtime
                // delay is more than enough.
                yield return new WaitForSecondsRealtime(0.02f); // Brief delay between actions
            }
        }

        // Serialize the post-execution game state so the router can re-enumerate
        // actions from the authoritative state (the continuous agent's
        // _continuous_propose continues its turn from this). Mirrors the
        // task-confirm path (TaskDetailUI); without it the router would adopt an
        // empty {} state and corrupt the agent's continuation.
        string gameStateJson = "{}";
        if (TaskSystem.Instance != null)
        {
            var gs = TaskSystem.Instance.GetCurrentGameState();
            if (gs != null) gameStateJson = JsonUtility.ToJson(gs);
        }

        string executionResultsJson = "[" + string.Join(",", executionResults) + "]";

        // Send choice_made to WebSocket
        if (WebSocketManager.Instance != null)
        {
            WebSocketManager.Instance.SendChoiceMade(agentName, packageIndex, executionResultsJson, gameStateJson);
            Debug.Log($"[AgentConversationUI] Sent choice_made for inline choice {packageIndex}");
        }
    }

    void OnSendPlayerMessage()
    {
        if (playerInputField != null && !string.IsNullOrEmpty(playerInputField.text))
        {
            string message = playerInputField.text;
            HideMentionSuggestions();
            string shown = currentSelectedAgent == TeamChannel ? HighlightMentions(message) : message;

            // Persist before render so tab switches replay it.
            RecordPlayerMessage(currentSelectedAgent, shown);

            // Display player message in UI
            InstantiatePlayerMessage(shown);

            playerInputField.text = "";
            FocusChatInput();
            StartCoroutine(ScrollToBottomCoroutine());

            // Send message to Python backend via WebSocket. Only show the "thinking"
            // bubble if the frame ACTUALLY went out — a disconnected/reconnecting client
            // otherwise renders the message, clears the input, and spins a spinner for
            // ~90s for something that was never sent (messaging-flow audit #2).
            string agentName = GetCurrentAgentName(currentSelectedAgent);
            bool sent = WebSocketManager.Instance != null
                        && !string.IsNullOrEmpty(agentName)
                        && WebSocketManager.Instance.SendDirectorMessage(agentName, message);
            if (sent)
            {
                // Show the waiting bubble until this officer responds.
                SetOfficerGenerating(currentSelectedAgent, true);
            }
            else
            {
                Debug.LogWarning($"[AgentConversationUI] director_message NOT delivered "
                    + $"(instance={WebSocketManager.Instance != null}, agent='{agentName}') — "
                    + "not connected; message was not sent.");
                AddAgentMessage(currentSelectedAgent,
                    "⚠️ Not connected — that message wasn't delivered. Try again once the "
                    + "connection is back.", "system_error");
            }

            GameLogPanel.Instance?.LogUIInteraction(
                $"Player message sent | agent={agentName} | message={message}");

            if (showDebugInfo)
                Debug.Log($"Player sent message to {currentSelectedAgent} ({agentName}): {message} (sent={sent})");
        }
    }

    // Adds a live, inline "type anything" input card below the choice buttons so the
    // director can free-text the agent (repropose / clarify / chat) without leaving the
    // choices list. Cloned from the persistent playerInputField so it inherits the
    // project's TMP_InputField styling — no editor wiring or new prefab required.
    void AddFreeTextChoiceCard(TaskOfficer officer)
    {
        TaskOfficer captured = officer;
        AddInlineInputCard("Type anything here — ask me to repropose or clarify…", "",
                           (field, msg) => OnFreeTextCardSubmit(captured, field, msg));
    }

    /// <summary>An inline text-entry card in the chat, styled like a choice card (see
    /// AddFreeTextChoiceCard). Enter or the checkbox calls onSubmit(field, text). Also used by
    /// the standing-order card's Modify.</summary>
    TMP_InputField AddInlineInputCard(string placeholder, string initialText,
                                      System.Action<TMP_InputField, string> onSubmit)
    {
        if (playerInputField == null || conversationContent == null)
        {
            Debug.LogWarning($"[FreeTextCard] skipped — playerInputField null? {playerInputField == null}, content null? {conversationContent == null}");
            return null;
        }

        // Build a row that mirrors a choice card's three-column layout so it lines up
        // column-for-column: [agent-icon gap | beige input panel | checkbox]. The choice
        // card root is a 550-wide HorizontalLayoutGroup; rather than replicate its layout
        // internals, we make an equal-width root and copy the live ChoiceSection / checkbox
        // X-positions from a sibling card after layout (see AlignFreeTextCard).
        GameObject card = new GameObject("FreeTextChoiceCard", typeof(RectTransform));
        card.transform.SetParent(conversationContent, false);
        card.transform.localScale = Vector3.one;
        RectTransform rt = card.GetComponent<RectTransform>();
        rt.anchorMin = new Vector2(0f, 1f);
        rt.anchorMax = new Vector2(0f, 1f);
        rt.pivot = new Vector2(0.5f, 0.5f);
        rt.sizeDelta = new Vector2(550f, 56f); // root width == choice card; refined below
        LayoutElement cardLE = card.AddComponent<LayoutElement>();
        cardLE.minHeight = 56f;
        cardLE.preferredHeight = 56f;
        cardLE.minWidth = 550f;
        cardLE.preferredWidth = 550f;

        // The input panel — a clone of the chat input field. Instantiate detached, then
        // parent with worldPositionStays=false so the clone takes the layout group's local
        // space (the parented overload keeps world scale and collapses it to invisible).
        GameObject panel = Instantiate(playerInputField.gameObject);
        panel.name = "FreeTextPanel";
        panel.transform.SetParent(card.transform, false);
        panel.transform.localScale = Vector3.one;
        panel.SetActive(true);
        RectTransform prt = panel.GetComponent<RectTransform>();
        prt.anchorMin = new Vector2(0f, 1f);
        prt.anchorMax = new Vector2(0f, 1f);
        prt.pivot = new Vector2(0.5f, 0.5f);
        prt.sizeDelta = new Vector2(400f, 46f);      // aligned to ChoiceSection below
        prt.anchoredPosition = new Vector2(277f, -28f);

        Image bg = panel.GetComponent<Image>();
        if (bg == null) bg = panel.AddComponent<Image>();
        bg.color = new Color(1f, 1f, 1f, 1f);
        bg.raycastTarget = true;

        Color textColor = new Color(0.239f, 0.184f, 0.176f, 1f); // descriptionText baked color

        TMP_InputField field = panel.GetComponent<TMP_InputField>();
        if (field != null)
        {
            field.text = initialText ?? "";
            field.interactable = true;
            if (field.placeholder is TMP_Text ph)
            {
                ph.text = placeholder;
                ph.color = new Color(textColor.r, textColor.g, textColor.b, 0.55f);
                ph.enabled = true;
            }
            if (field.textComponent != null)
                field.textComponent.color = textColor;

            field.onSubmit.RemoveAllListeners();
            field.onSubmit.AddListener((string msg) => onSubmit(field, msg));
        }

        // Checkbox column — sits where the choice cards' checkbox is (far right). Clicking it
        // submits the typed text, mirroring "select this option" on the other cards.
        GameObject check = new GameObject("FreeTextCheckbox", typeof(RectTransform), typeof(Image));
        check.transform.SetParent(card.transform, false);
        check.transform.localScale = Vector3.one;
        RectTransform crt = check.GetComponent<RectTransform>();
        crt.anchorMin = new Vector2(0f, 1f);
        crt.anchorMax = new Vector2(0f, 1f);
        crt.pivot = new Vector2(0.5f, 0.5f);
        crt.sizeDelta = new Vector2(30f, 30f);
        crt.anchoredPosition = new Vector2(513f, -28f);
        Image checkImg = check.GetComponent<Image>();
        Button checkBtn = check.AddComponent<Button>();
        checkBtn.onClick.RemoveAllListeners();
        checkBtn.onClick.AddListener(() => { if (field != null) onSubmit(field, field.text); });

        // Copy the exact ChoiceSection / checkbox styling + X positions from a live choice
        // card once layout has run, so the panel and checkbox share the cards' columns.
        StartCoroutine(AlignFreeTextCard(card, panel, bg, check, checkImg, field));

        Debug.Log($"[FreeTextCard] added; field null? {field == null}; "
                  + $"sibling#{card.transform.GetSiblingIndex()}");

        currentConversationItems.Add(card);
        return field;
    }

    // Align the free-text card's input panel and checkbox to a live choice card's columns.
    // Runs post-layout so the choice card's HorizontalLayoutGroup has already positioned its
    // ChoiceSection / ButtonSection; we copy those X positions (root widths are equal, so an
    // equal anchoredPosition.x lands in the same column) plus the beige sprite/color.
    System.Collections.IEnumerator AlignFreeTextCard(GameObject card, GameObject panel,
        Image bg, GameObject check, Image checkImg, TMP_InputField field)
    {
        yield return new WaitForEndOfFrame();
        if (card == null || conversationContent == null) yield break;

        AgentChoiceUI sample = null;
        foreach (Transform child in conversationContent)
        {
            var ui = child.GetComponent<AgentChoiceUI>();
            if (ui != null) { sample = ui; break; }
        }
        if (sample == null) yield break;

        RectTransform rt = card.GetComponent<RectTransform>();
        float cardH = rt != null ? rt.rect.height : 56f;

        // Match the choice card root width so equal child X positions line up.
        RectTransform srt = sample.transform as RectTransform;
        if (rt != null && srt != null && srt.rect.width > 1f)
            rt.sizeDelta = new Vector2(srt.rect.width, rt.sizeDelta.y);

        // Panel <- ChoiceSection (the beige background: descriptionText -> statLayout -> section).
        TMP_Text body = sample.descriptionText != null ? sample.descriptionText : sample.choiceText;
        Image section = (body != null && body.transform.parent != null && body.transform.parent.parent != null)
            ? body.transform.parent.parent.GetComponent<Image>() : null;
        if (section != null && panel != null)
        {
            RectTransform sectRT = section.rectTransform;
            RectTransform prt = panel.GetComponent<RectTransform>();
            prt.anchorMin = new Vector2(0f, 1f);
            prt.anchorMax = new Vector2(0f, 1f);
            prt.pivot = new Vector2(0.5f, 0.5f);
            if (sectRT.rect.width > 1f)
                prt.sizeDelta = new Vector2(sectRT.rect.width, prt.sizeDelta.y);
            prt.anchoredPosition = new Vector2(sectRT.anchoredPosition.x, -cardH * 0.5f);
            if (bg != null)
            {
                bg.sprite = section.sprite;
                bg.type = section.type;
                bg.color = section.color;
                bg.fillCenter = section.fillCenter;
                bg.pixelsPerUnitMultiplier = section.pixelsPerUnitMultiplier;
            }
        }
        if (body != null && field != null)
        {
            if (field.textComponent != null) field.textComponent.color = body.color;
            if (field.placeholder is TMP_Text ph2)
                ph2.color = new Color(body.color.r, body.color.g, body.color.b, 0.55f);
        }

        // Checkbox <- the choice card's checkbox column (choiceButton lives in ButtonSection).
        if (sample.choiceButton != null && check != null)
        {
            RectTransform brt = sample.choiceButton.transform as RectTransform;
            RectTransform bsec = brt != null ? brt.parent as RectTransform : null;
            float checkX = bsec != null ? bsec.anchoredPosition.x
                         : (brt != null ? brt.anchoredPosition.x : 513f);
            RectTransform crt = check.GetComponent<RectTransform>();
            crt.anchoredPosition = new Vector2(checkX, -cardH * 0.5f);
            Image bimg = sample.choiceButton.GetComponent<Image>();
            if (bimg != null && checkImg != null)
            {
                checkImg.sprite = bimg.sprite;
                checkImg.type = bimg.type;
                checkImg.color = bimg.color;
                checkImg.fillCenter = bimg.fillCenter;
                checkImg.pixelsPerUnitMultiplier = bimg.pixelsPerUnitMultiplier;
            }
        }
    }

    void OnFreeTextCardSubmit(TaskOfficer officer, TMP_InputField field, string message)
    {
        if (string.IsNullOrWhiteSpace(message)) return;

        RecordPlayerMessage(officer, message);
        InstantiatePlayerMessage(message);
        if (field != null) field.text = "";
        StartCoroutine(ScrollToBottomCoroutine());

        // Same delivery gate as OnSendPlayerMessage: only spin the waiting bubble if the
        // frame actually went out, and tell the director plainly when it didn't.
        string agentName = GetCurrentAgentName(officer);
        bool sent = WebSocketManager.Instance != null
                    && !string.IsNullOrEmpty(agentName)
                    && WebSocketManager.Instance.SendDirectorMessage(agentName, message);
        if (sent)
        {
            SetOfficerGenerating(officer, true);
        }
        else
        {
            Debug.LogWarning($"[AgentConversationUI] free-text director_message NOT delivered "
                + $"(instance={WebSocketManager.Instance != null}, agent='{agentName}').");
            AddAgentMessage(officer,
                "⚠️ Not connected — that message wasn't delivered. Try again once the "
                + "connection is back.", "system_error");
        }

        if (showDebugInfo)
            Debug.Log($"Free-text card → {officer} ({agentName}): {message} (sent={sent})");
    }

    // Copies the visible look of a real choice card onto the free-text card: its beige
    // panel sprite/tint, its narrower visible width (the ChoiceSection panel is ~400px,
    // inset within the 550px card root), and returns that card's body-text color via
    // `textColor`. No-op (keeps the baked prefab fallbacks) if no sibling card is present.
    void MatchChoiceCardStyle(RectTransform rt, Image bg, ref Color textColor)
    {
        if (conversationContent == null) return;

        AgentChoiceUI sample = null;
        foreach (Transform child in conversationContent)
        {
            var ui = child.GetComponent<AgentChoiceUI>();
            if (ui != null) { sample = ui; break; }
        }
        if (sample == null) return;

        // Body text color — descriptionText is the field the card actually renders into.
        TMP_Text bodyText = sample.descriptionText != null ? sample.descriptionText : sample.choiceText;
        if (bodyText != null) textColor = bodyText.color;

        // The beige panel is ChoiceSection = descriptionText -> statLayout -> ChoiceSection.
        Image section = null;
        if (bodyText != null && bodyText.transform.parent != null && bodyText.transform.parent.parent != null)
            section = bodyText.transform.parent.parent.GetComponent<Image>();
        if (section == null || bg == null) return;

        bg.sprite = section.sprite;
        bg.type = section.type;
        bg.color = section.color;
        bg.fillCenter = section.fillCenter;
        bg.pixelsPerUnitMultiplier = section.pixelsPerUnitMultiplier;

        // Match the panel's visible width (fixed-anchor, so its sizeDelta.x is reliable).
        RectTransform sectionRt = section.rectTransform;
        if (rt != null && sectionRt != null && sectionRt.rect.width > 1f)
            rt.sizeDelta = new Vector2(sectionRt.rect.width, rt.sizeDelta.y);
    }

    // Sets the card's LayoutElement width to the content column width so the vertical
    // layout group renders it full-width instead of collapsing it to a zero-width sliver.
    void ApplyCardWidth(LayoutElement le)
    {
        RectTransform parentRt = conversationContent as RectTransform;
        if (parentRt == null || le == null) return;
        float w = parentRt.rect.width;
        var vlg = conversationContent.GetComponent<VerticalLayoutGroup>();
        if (vlg != null) w -= (vlg.padding.left + vlg.padding.right);
        if (w > 1f)
        {
            le.minWidth = w;
            le.preferredWidth = w;
        }
    }

    System.Collections.IEnumerator LogCardSizeNextFrame(GameObject card)
    {
        yield return new WaitForEndOfFrame();
        if (card == null) yield break;
        RectTransform rt = card.GetComponent<RectTransform>();
        // If layout still shows zero width (parent not resolved when first applied),
        // recompute now that the column width is final and force a rebuild.
        if (rt != null && rt.rect.width < 1f)
        {
            ApplyCardWidth(card.GetComponent<LayoutElement>());
            RectTransform parentRt = conversationContent as RectTransform;
            if (parentRt != null) LayoutRebuilder.ForceRebuildLayoutImmediate(parentRt);
        }
        Vector2 size = rt != null ? rt.rect.size : Vector2.zero;
        Debug.Log($"[FreeTextCard] post-layout size={size} activeInHierarchy={card.activeInHierarchy} "
                  + $"worldPos={card.transform.position}");
    }

    string GetCurrentAgentName(TaskOfficer officer)
    {
        if (officer == TeamChannel) return "Team";   // router.team_chat takes a post addressed to "Team"

        // Prefer the roster the router sent in hello_ack (the ACTUAL loaded config).
        // The WebGL client has no local agents_config.json, so this is what lets a
        // "Logistics Officer" (endpoint=WorkforceService) show as "Logistics Officer"
        // instead of the enum slot name "WorkforceService".
        if (WebSocketManager.OfficerRoster != null &&
            WebSocketManager.OfficerRoster.TryGetValue(officer.ToString(), out string rosterName) &&
            !string.IsNullOrEmpty(rosterName))
        {
            return rosterName;
        }
        // Fallback: local AgentConfigLoader (editor / standalone with a config file on disk).
        AgentConfigLoader configLoader = FindObjectOfType<AgentConfigLoader>();
        if (configLoader != null && configLoader.IsLoaded)
        {
            foreach (var agent in configLoader.Config.agents)
            {
                if (agent.talkinghead_endpoint == officer.ToString())
                {
                    return agent.subagent_name;
                }
            }
        }
        return officer.ToString(); // Fallback to enum name
    }

    /// <summary>Relabel the (fixed 5) sidebar officer tabs with the config's real officer
    /// names from the router roster, and hide slots no officer uses. Called on hello_ack.
    /// A slot whose button is icon-only keeps its icon (the label set is a no-op if absent).</summary>
    public void ApplyOfficerRoster()
    {
        ApplyOfficerTab(disasterOfficerButton,      TaskOfficer.DisasterOfficer);
        ApplyOfficerTab(foodMassCareButton,         TaskOfficer.FoodMassCare);
        ApplyOfficerTab(lodgingMassCareButton,      TaskOfficer.LodgingMassCare);
        ApplyOfficerTab(workforceServiceButton,     TaskOfficer.WorkforceService);
        ApplyOfficerTab(externalRelationshipButton, TaskOfficer.ExternalRelationship);

        // Diagnose a roster entry that matches no slot: its officer would be invisible
        // (no tab) and its messages unroutable. The router validates endpoints at config
        // load, so this should never fire — log loudly if it ever does.
        var roster = WebSocketManager.OfficerRoster;
        if (roster != null)
        {
            foreach (var kv in roster)
            {
                if (!WebSocketManager.TryResolveOfficer(kv.Key, out _))
                    Debug.LogError($"[AgentConversationUI] Officer '{kv.Value}' has unknown "
                        + $"talkinghead_endpoint '{kv.Key}' — no tab, messages will not render.");
            }
        }
    }

    void ApplyOfficerTab(Button btn, TaskOfficer officer)
    {
        if (btn == null) return;
        var roster = WebSocketManager.OfficerRoster;
        if (roster == null || roster.Count == 0) return;   // no roster yet — leave scene defaults
        bool present = roster.TryGetValue(officer.ToString(), out string officerName);
        // Deliberately do NOT hide an unstaffed slot. Task routing is HARD-CODED in the
        // engine by task title (obs_encoder.task_officer mirrors Unity), so a config with
        // fewer officers does not produce fewer tasks — a budget or workforce task still
        // spawns and still lands in that domain. The director has to answer those
        // personally, so removing the tab would hide a domain that is still very much part
        // of their job. Keep every slot visible; only RENAME the ones a config staffs.
        btn.gameObject.SetActive(true);
        if (present && !string.IsNullOrEmpty(officerName))
        {
            var label = btn.GetComponentInChildren<TMPro.TextMeshProUGUI>(true);
            if (label != null) label.text = officerName;
        }
    }
    
    void OnPlayerInputSubmit(string message)
    {
        if (!string.IsNullOrEmpty(message))
            OnSendPlayerMessage();
    }

    /// <summary>Put the keyboard in the chat box, caret at the end of any draft. Called when the
    /// panel opens or switches officer, and after a send (TMP deactivates the field on Return and
    /// the Send button takes the selection on click), so the player can type straight away instead
    /// of having to land a first click that may not activate the field in time.</summary>
    void FocusChatInput()
    {
        if (playerInputField == null || !playerInputField.isActiveAndEnabled || !playerInputField.interactable)
            return;
        playerInputField.ActivateInputField();
        StartCoroutine(SetCaretNextFrame((playerInputField.text ?? "").Length));
    }
    
    public bool IsUIOpen()
    {
        return mainPanel != null && mainPanel.activeInHierarchy && isExpanded;
    }

    public void OpenPanel()
    {
        if (mainPanel != null) mainPanel.SetActive(true);
    }

    public void ClosePanel()
    {
        if (mainPanel != null) mainPanel.SetActive(false);
    }

    /// <summary>
    /// Called by GlobalClock when the player proceeds to the next round. Collapses the panel if
    /// it's currently expanded, then locks out interaction entirely — see SetInteractable(false).
    /// Skips the collapse animation if one is already mid-flight (same guard the click-driven
    /// toggle uses) rather than forcing it, to avoid stepping on an in-progress coroutine.
    /// </summary>
    public void CloseAndLockForSimulation()
    {
        if (isExpanded && !isAnimating)
        {
            isExpanded = false;
            StartCoroutine(AnimateExpand(false));
        }

        SetInteractable(false);
    }

    /// <summary>
    /// Enables/disables every way the player can open or act on this panel — the agent tabs,
    /// confirm/send buttons, and the input field. Re-enabled by GlobalClock once the round ends.
    /// </summary>
    public void SetInteractable(bool interactable)
    {
        if (expandButton != null) expandButton.interactable = interactable;
        if (disasterOfficerButton != null) disasterOfficerButton.interactable = interactable;
        if (foodMassCareButton != null) foodMassCareButton.interactable = interactable;
        if (lodgingMassCareButton != null) lodgingMassCareButton.interactable = interactable;
        if (workforceServiceButton != null) workforceServiceButton.interactable = interactable;
        if (externalRelationshipButton != null) externalRelationshipButton.interactable = interactable;
        if (confirmButton != null) confirmButton.interactable = interactable;
        if (sendButton != null) sendButton.interactable = interactable;
        if (playerInputField != null) playerInputField.interactable = interactable;
    }
}