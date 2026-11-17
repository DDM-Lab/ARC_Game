using UnityEngine;
using UnityEngine.UI;
using System.Collections;
using TMPro;

public class DailyReportManager : MonoBehaviour
{
    [Header("Daily Report UI")]
    public GameObject dailyReportPanel;
    public Button nextDayButton;
    public CanvasGroup panelCanvasGroup;
    public DailyReportUI reportUI;
    
    [Header("Transition Settings")]
    public float fadeInDuration = 0.5f;
    public float fadeOutDuration = 0.3f;
    public AnimationCurve fadeInCurve = new AnimationCurve(new Keyframe(0, 0, 0, 2), new Keyframe(1, 1, 0, 0));
    public AnimationCurve fadeOutCurve = new AnimationCurve(new Keyframe(0, 0, 0, 0), new Keyframe(1, 1, 2, 0));
    
    [Header("System References")]
    public GlobalClock globalClock;
    
    private bool isWaitingForNextDay = false;
    private bool isTransitioning = false;

    [Header("Game End Settings")]
    public int finalDay = 8; // Game ends after this day
    
    [Header("History Navigation")]
    public GameObject historyNavigationPanel;
    public Button[] dayButtons = new Button[7]; // Day 2-8 buttons; append an 8th button for Day 1
    
    [Header("Button States")]
    public Sprite selectedButtonSprite;
    public Sprite notSelectedButtonSprite;
    public Sprite inactiveButtonSprite;

    private int currentViewingDay = -1; // -1 = current day, 1-8 = specific day

    // Singleton
    public static DailyReportManager Instance { get; private set; }
    private float lastReportTime = 0f;
    private float reportCooldown = 1f;
    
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
        }
    }
    
    void Start()
    {
        // Find GlobalClock if not assigned
        if (globalClock == null)
            globalClock = FindObjectOfType<GlobalClock>();
        if (globalClock != null)
            finalDay = globalClock.lastDay;   // one horizon, from the configuration (BUG_REPORTS B33)
        
        // Setup next day button
        if (nextDayButton != null)
        {
            nextDayButton.onClick.AddListener(OnNextDayButtonClicked);
        }
        
        // Setup canvas group if not assigned
        if (panelCanvasGroup == null && dailyReportPanel != null)
        {
            panelCanvasGroup = dailyReportPanel.GetComponent<CanvasGroup>();
            if (panelCanvasGroup == null)
            {
                panelCanvasGroup = dailyReportPanel.AddComponent<CanvasGroup>();
            }
        }
        
        // Hide report panel initially
        if (dailyReportPanel != null)
        {
            dailyReportPanel.SetActive(false);
        }
        
        // Initialize canvas group
        if (panelCanvasGroup != null)
        {
            panelCanvasGroup.alpha = 0f;
            panelCanvasGroup.interactable = false;
            panelCanvasGroup.blocksRaycasts = false;
        }

        SetupHistoryNavigation();
    }

    public void ShowDailyReport(bool forceShow = false)
    {
        Debug.Log($"[DailyReportManager] ShowDailyReport called. forceShow={forceShow}, dailyReportPanel={(dailyReportPanel == null ? "NULL" : dailyReportPanel.name)}, isTransitioning={isTransitioning}");

        if (dailyReportPanel == null)
        {
            Debug.LogError("[DailyReportManager] dailyReportPanel is NULL — report cannot be shown. Check inspector assignment.");
            return;
        }

        if (!forceShow)
        {
            if (isTransitioning) { Debug.Log("[DailyReportManager] Blocked: isTransitioning"); return; }
            if (Time.unscaledTime - lastReportTime < reportCooldown)
            {
                Debug.Log($"[DailyReportManager] Blocked: cooldown ({Time.unscaledTime - lastReportTime:F2}s < {reportCooldown}s)");
                return;
            }
        }
        else if (isTransitioning)
        {
            Debug.Log("[DailyReportManager] forceShow=true — stopping active transition");
            StopAllCoroutines();
            isTransitioning = false;
        }

        lastReportTime = Time.unscaledTime;

        if (globalClock != null)
            globalClock.PauseSimulation();

        Debug.Log("[DailyReportManager] Starting FadeInReportWithData coroutine");
        StartCoroutine(FadeInReportWithData());

        GameLogPanel.Instance?.LogPlayerAction("Daily report displayed - waiting for player to read and continue to next day");
    }

    IEnumerator FadeInReportWithData()
    {
        Debug.Log($"[DailyReportManager] FadeInReportWithData started. reportUI={(reportUI == null ? "NULL" : "OK")}");

        // Keep the history buttons non-interactable for the whole fade-in + report animation —
        // UpdateDayButtonStates() below won't run (and re-enable the right ones) until reportUI's
        // own animation finishes, and Button.interactable otherwise keeps whatever state (or
        // Unity's default true) it was last left in, letting a click land mid-animation.
        //
        // Highlight today's tab before the panel fades in. The strip used to be updated only after
        // the whole reveal animation (UpdateDayButtonStates at the end), so for those seconds it
        // still showed the previous report's selection: the Day N report opened with Day N-1 lit.
        int currentDay = globalClock != null ? globalClock.GetCurrentDay() : 1;
        UpdateDayButtonStates(currentDay);
        SetDayButtonsInteractable(false);

        if (reportUI != null)
        {
            reportUI.ResetAllElementsToHidden();
        }

        // Do the existing fade in animation first
        yield return StartCoroutine(FadeInReport());

        // Hide next day button if game ended
        if (currentDay >= finalDay && nextDayButton != null)
        {
            nextDayButton.gameObject.SetActive(false);
        }

        if (DailyReportData.Instance != null && reportUI != null)
        {
            var metrics = DailyReportData.Instance.GenerateDailyReport();
            // DisplayDailyReport() logs the full report + building status table
            // SYNCHRONOUSLY before it returns (see LogDailyReportAsDisplayed() /
            // LogDailyReportScoreFormulas() / BuildingStatusTableUI.LogTableContents()
            // in DailyReportUI.cs) — only the visual animation continues afterward
            // in the background. Do not move the TriggerEndGameLogSend() call below
            // to before this line, and do not make DisplayDailyReport()'s logging
            // depend on the animation coroutine again — LogSender.SendAllLogs()
            // snapshots the log buffer synchronously the instant it's called, so
            // anything logged after that point would silently be left out of the
            // Day 8 server upload.
            reportUI.DisplayDailyReport(metrics);
        }

        // Send logs to server if game ended
        if (currentDay >= finalDay)
        {
            GameLogPanel.Instance?.TriggerEndGameLogSend();

            // Player-facing prompt only — does not affect report display or logging above.
            EndOfGamePanel.Instance?.ShowPanel();
        }
        else
        {
            // Every earlier day: upload a cumulative checkpoint (same ordering rule as above —
            // after DisplayDailyReport(), so the day's report is in the snapshot). Insurance: the
            // whole log otherwise lives only in browser memory until the Day 8 upload, so a
            // participant who quits or crashes before then would leave no data at all.
            GameLogPanel.Instance?.TriggerDayCheckpointSend(currentDay);
        }

        // DisplayDailyReport() above only started reportUI's own multi-section reveal animation
        // (satisfaction/efficiency/receipt/live-status, then the building status table) — it
        // hasn't finished yet. Wait for it before enabling the day buttons: clicking one early
        // calls DisplayDailyReportImmediate(), which StopAllCoroutines()s that animation and
        // overwrites the same elements mid-transition, which is the display glitch this avoids.
        if (reportUI != null)
            yield return new WaitUntil(() => !reportUI.IsAnimatingReport);

        // Update button states
        UpdateDayButtonStates(currentDay);
    }

    /// <summary>Force every history day button non-interactable, independent of whether it has
    /// data for its day — UpdateDayButtonStates() (which knows that) re-enables the right ones
    /// once it's safe to.</summary>
    void SetDayButtonsInteractable(bool interactable)
    {
        foreach (Button btn in dayButtons)
        {
            if (btn != null)
                btn.interactable = interactable;
        }
    }
    
    IEnumerator FadeInReport()
    {
        isTransitioning = true;
        isWaitingForNextDay = false; // Disable button until fade completes
        
        // Show panel but invisible
        dailyReportPanel.SetActive(true);
        
        if (panelCanvasGroup != null)
        {
            panelCanvasGroup.alpha = 0f;
            panelCanvasGroup.interactable = false;
            panelCanvasGroup.blocksRaycasts = true;
            
            float elapsed = 0f;
            while (elapsed < fadeInDuration)
            {
                elapsed += Time.unscaledDeltaTime;
                float progress = elapsed / fadeInDuration;
                float curveValue = fadeInCurve.Evaluate(progress);
                
                panelCanvasGroup.alpha = curveValue;
                
                yield return null;
            }
            
            // Ensure final state
            panelCanvasGroup.alpha = 1f;
            panelCanvasGroup.interactable = true;
        }
        
        isTransitioning = false;
        isWaitingForNextDay = true; // Enable button interaction
        
        // Enable next day button
        if (nextDayButton != null)
        {
            nextDayButton.interactable = true;
        }
    }
    
    IEnumerator FadeOutReport()
    {
        isTransitioning = true;
        isWaitingForNextDay = false;

        // Hide the building status table alongside the report it was shown with
        BuildingStatusTableUI.Instance?.HideTable();

        // Disable interactions immediately
        if (panelCanvasGroup != null)
        {
            panelCanvasGroup.interactable = false;
        }
        
        if (nextDayButton != null)
        {
            nextDayButton.interactable = false;
        }
        
        // Fade out animation
        if (panelCanvasGroup != null)
        {
            float elapsed = 0f;
            while (elapsed < fadeOutDuration)
            {
                elapsed += Time.unscaledDeltaTime;
                float progress = elapsed / fadeOutDuration;
                float curveValue = fadeOutCurve.Evaluate(progress);
                
                panelCanvasGroup.alpha = 1f - curveValue;
                
                yield return null;
            }
            
            // Ensure final state
            panelCanvasGroup.alpha = 0f;
            panelCanvasGroup.blocksRaycasts = false;
        }

        // Hide panel completely
        dailyReportPanel.SetActive(false);
        
        isTransitioning = false;
        
        Debug.Log("Daily report fade out completed");
    }
    
    void OnNextDayButtonClicked()
    {   
        // Prevent action during transitions
        if (isTransitioning)
        {
            Debug.Log("BLOCKED - transition in progress");
            return;
        }
        
        if (!isWaitingForNextDay) 
        {
            Debug.Log("EARLY RETURN - not waiting for next day");
            return;
        }
        
        if (dailyReportPanel == null)
        {
            Debug.Log("ERROR: dailyReportPanel is null!");
            return;
        }

        // Show confirmation popup when clicking next day
        ConfirmationPopup.Instance.ShowPopup(
            message: "Are you sure you want to proceed to the next day?",
            onConfirm: () => {
                GameLogPanel.Instance?.LogUIInteraction("Player clicked Next Day on daily report — confirmed");
                // Explicit end-of-day checkpoint: every management/report action for this day
                // (worker assignment, training, reading the report) is done by this point, but
                // the management/report phase is never itself a simulated round, so
                // GlobalClock.OnRoundEnd never fires for it and the last round-end checkpoint
                // misses all of it. Captured here, before FadeOutAndProceed advances the day.
                GameLogPanel.Instance?.CaptureCheckpoint("EndOfDay");
                StartCoroutine(FadeOutAndProceed());
            },
            title: "Proceed to Next Day?"
        );
    }

    IEnumerator FadeOutAndProceed()
    {
        // Fade out the panel
        yield return StartCoroutine(FadeOutReport());

        // Refresh satisfaction and budget UI
        SatisfactionAndBudget.Instance?.ForceRefreshUI();
        
        // Resume simulation and allow day transition
        if (globalClock != null)
        {
            globalClock.ResumeSimulation();
            globalClock.ProceedToNextDay();
        }
        
        Debug.Log("Player confirmed - proceeding to next day");
        GameLogPanel.Instance.LogPlayerAction("Player finished reading daily report. Now proceeding to next day");
    }
    
    public bool IsWaitingForNextDay()
    {
        return isWaitingForNextDay;
    }
    
    public bool IsTransitioning()
    {
        return isTransitioning;
    }

    // =========================================================================
    // HISTORY NAVIGATION
    // =========================================================================

    void SetupHistoryNavigation()
    {
        // Setup individual day buttons (Day 2-8, plus an optional Day 1 button)
        for (int i = 0; i < dayButtons.Length; i++)
        {
            int dayIndex = GetDayForButtonIndex(i);
            if (dayButtons[i] != null)
            {
                dayButtons[i].onClick.AddListener(() => OnDayButtonClicked(dayIndex));
            }
        }
    }

    /// <summary>
    /// Maps a dayButtons array index to its day number. With the Day 1 button
    /// inserted at the front, an 8-button array reads Day 1-8 in order.
    /// Without it (legacy 7-button array), it reads Day 2-8.
    /// </summary>
    int GetDayForButtonIndex(int i)
    {
        if (dayButtons.Length == 8)
        {
            return i + 1;
        }
        return i + 2;
    }

    /// <summary>
    /// Show report for a specific historical day.
    /// </summary>
    void OnDayButtonClicked(int day)
    {
        if (DailyReportData.Instance == null) return;
        
        if (!DailyReportData.Instance.HasReportForDay(day))
        {
            Debug.LogWarning($"No report available for Day {day}");
            return;
        }
        
        // Show single report UI
        if (reportUI != null)
        {
            reportUI.gameObject.SetActive(true);
        }
        
        // Get historical report
        DailyReportMetrics metrics = DailyReportData.Instance.GetHistoricalReport(day);
        
        if (metrics != null && reportUI != null)
        {
            currentViewingDay = day;
            
            // USE IMMEDIATE DISPLAY - NO ANIMATIONS
            reportUI.DisplayDailyReportImmediate(metrics, day);
            
            // UPDATE BUTTON STATES
            UpdateDayButtonStates(day);
            
            Debug.Log($"Displaying historical report for Day {day}");
            GameLogPanel.Instance?.LogUIInteraction($"Player viewed historical report for Day {day}");
        }
    }

    /// <summary>
    /// FIX PROBLEM 1: Now checks HasReportForDay() instead of just day number comparison.
    /// This ensures buttons are only enabled for days that actually have saved data.
    /// </summary>
    void UpdateDayButtonStates(int selectedDay)
    {
        for (int i = 0; i < dayButtons.Length; i++)
        {
            int dayIndex = GetDayForButtonIndex(i);
            Button btn = dayButtons[i];
            
            if (btn == null) continue;
            
            Image btnImage = btn.GetComponent<Image>();
            if (btnImage == null) continue;
            
            // Selected (currently viewing)
            if (dayIndex == selectedDay)
            {
                btnImage.sprite = selectedButtonSprite;
                btn.interactable = true;
            }
            // Has saved report data (available to view)
            else if (DailyReportData.Instance != null && DailyReportData.Instance.HasReportForDay(dayIndex))
            {
                btnImage.sprite = notSelectedButtonSprite;
                btn.interactable = true;
            }
            // No data yet (inactive)
            else
            {
                btnImage.sprite = inactiveButtonSprite;
                btn.interactable = false;
            }
        }
    }
    
    // Method to force show report for testing
    [ContextMenu("Test Show Daily Report")]
    public void TestShowDailyReport()
    {
        ShowDailyReport();
    }
    
    // Method to skip current transition (for debugging)
    [ContextMenu("Skip Transition")]
    public void SkipTransition()
    {
        StopAllCoroutines();
        
        if (dailyReportPanel != null && dailyReportPanel.activeInHierarchy)
        {
            // Complete fade out immediately
            if (panelCanvasGroup != null)
            {
                panelCanvasGroup.alpha = 0f;
                panelCanvasGroup.interactable = false;
                panelCanvasGroup.blocksRaycasts = false;
            }
            
            dailyReportPanel.SetActive(false);
            
            if (globalClock != null)
            {
                globalClock.ResumeSimulation();
                globalClock.ProceedToNextDay();
            }
        }
        
        isTransitioning = false;
        isWaitingForNextDay = false;
        
        Debug.Log("Transition skipped");
    }
}