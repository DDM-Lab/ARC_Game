using System.Collections.Generic;
using UnityEngine;

public class TaskResultManager : MonoBehaviour
{
    [Header("Popup Settings")]
    public GameObject taskResultPopupPrefab;
    public Transform popupContainer;

    public static TaskResultManager Instance { get; private set; }

    // One result popup on screen at a time. Several tasks often resolve in the same round-end
    // sweep; each popup carries its own dimmed backdrop, so showing them all at once stacked the
    // backdrops into a near-black screen with a pile of Close buttons. The rest wait here and
    // open one after another as the player closes each.
    private readonly Queue<(GameTask task, string reason)> pendingResults = new Queue<(GameTask, string)>();
    // The popup on screen, if any. A destroyed popup reads as null, so one removed by some other
    // path than its Close button cannot leave the queue stuck behind it.
    private GameObject currentPopup;
    private float savedTimeScale = 1f;
    private bool pausedByPopup = false;

    void Awake()
    {
        if (Instance == null)
        {
            Instance = this;
        }
        else
        {
            Destroy(gameObject);
        }
    }

    public void ShowTaskResult(GameTask task, string reason = "")
    {
        if (taskResultPopupPrefab == null || popupContainer == null)
        {
            Debug.LogWarning("TaskResultManager: Prefab or container not assigned!");
            return;
        }

        if (currentPopup == null && Time.timeScale > 0f)
        {
            savedTimeScale = Time.timeScale;
            Time.timeScale = 0f;
            pausedByPopup = true;
        }

        // Logged when the result happens, not when its popup reaches the screen, so the log keeps
        // the order and timing of the task outcomes themselves.
        GameLogPanel.Instance?.LogUIInteraction($"Task result popup shown for '{task.taskTitle}' ({task.status})");

        pendingResults.Enqueue((task, reason));
        if (currentPopup == null) ShowNextResult();
    }

    void ShowNextResult()
    {
        if (pendingResults.Count == 0) return;
        var (task, reason) = pendingResults.Dequeue();

        currentPopup = Instantiate(taskResultPopupPrefab, popupContainer);
        TaskResultPopup popup = currentPopup.GetComponent<TaskResultPopup>();

        if (popup != null)
        {
            popup.Initialize(task, reason);
        }
    }

    public void OnPopupClosed()
    {
        currentPopup = null;
        if (pendingResults.Count > 0)
        {
            ShowNextResult();
            return;
        }

        if (pausedByPopup)
        {
            Time.timeScale = savedTimeScale;
            pausedByPopup = false;
        }
    }
}
