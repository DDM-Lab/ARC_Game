using System.Collections;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Team chat: a sixth tab, shared by the Director and every officer (router config `team_channel`,
/// router/team_chat.py). It reuses the per-officer chat machinery under a pseudo slot,
/// <see cref="TeamChannel"/>, which is not a TaskOfficer value, so no task is ever routed to it.
///
/// Built at runtime from the router's hello_ack (no scene edit): the External slot is cloned
/// under the officer bar, the six slots share the bar's height, and the task-count dots (which
/// live in a separate overlay) are moved to follow their buttons. Typing "@" in the team tab
/// offers the officers' handles; Tab or a click inserts one.
/// </summary>
public partial class AgentConversationUI
{
    /// <summary>The team chat's slot in the per-officer dictionaries (history, unread, typing).</summary>
    public const TaskOfficer TeamChannel = (TaskOfficer)100;

    Button teamButton;
    GameObject teamSlot;
    bool teamEnabled;
    public bool TeamEnabled => teamEnabled;
    readonly List<WebSocketManager.TeamMember> teamMembers = new List<WebSocketManager.TeamMember>();

    // Officer-bar layout before the team slot was added, to restore it if a later session has no team.
    readonly Dictionary<RectTransform, float> slotHeights = new Dictionary<RectTransform, float>();
    readonly Dictionary<RectTransform, (RectTransform target, Vector3 offset)> dotOffsets =
        new Dictionary<RectTransform, (RectTransform, Vector3)>();

    // @mention suggestions
    RectTransform mentionBar;
    int mentionStart = -1;                 // index of the '@' being completed
    string defaultPlaceholder;
    static readonly Regex MentionRe = new Regex(@"(?<![\w@])@([A-Za-z][A-Za-z0-9_-]*)");
    static readonly string[] AllHandles = { "all", "everyone", "team" };

    static string SlotName(TaskOfficer officer) => officer == TeamChannel ? "Team" : officer.ToString();

    string ChatEntryName() => currentSelectedAgent == TeamChannel ? "Team Chat" : "General Chat";

    // ── tab ─────────────────────────────────────────────────────────────

    /// <summary>Called on hello_ack: show the Team tab (and its handles) or remove it.</summary>
    public void ApplyTeam(WebSocketManager.TeamInfo info)
    {
        teamMembers.Clear();
        teamEnabled = info != null && info.enabled;
        if (teamEnabled && info.members != null) teamMembers.AddRange(info.members);
        if (teamEnabled) EnsureTeamSlot();
        if (teamSlot != null) teamSlot.SetActive(teamEnabled);
        LayoutOfficerBar();
        if (!teamEnabled && currentSelectedAgent == TeamChannel)
        {
            currentSelectedAgent = TaskOfficer.DisasterOfficer;
            UpdateInputForChannel();
            UpdateAgentButtons();
        }
    }

    void EnsureTeamSlot()
    {
        if (teamSlot != null || externalRelationshipButton == null) return;
        Transform templateSlot = externalRelationshipButton.transform.parent;
        if (templateSlot == null || templateSlot.parent == null) return;
        teamSlot = Instantiate(templateSlot.gameObject, templateSlot.parent);
        teamSlot.name = "Team";
        teamSlot.transform.SetAsLastSibling();

        teamButton = teamSlot.GetComponentInChildren<Button>(true);
        if (teamButton == null) return;
        // A new event, not RemoveAllListeners: a cloned persistent listener would survive that.
        teamButton.onClick = new Button.ButtonClickedEvent();
        teamButton.onClick.AddListener(() => SelectAgent(TeamChannel));
        foreach (Transform child in teamButton.transform) Destroy(child.gameObject);
        BuildTeamIcon(teamButton);

        var label = teamSlot.GetComponentInChildren<TextMeshProUGUI>(true);
        if (label != null) label.text = "Team Chat";
    }

    /// <summary>The team's talking head: a round hub with every officer's head around it.</summary>
    void BuildTeamIcon(Button button)
    {
        var hub = button.GetComponent<Image>();
        Image dotImage = disasterOfficerDot != null ? disasterOfficerDot.GetComponentInChildren<Image>(true) : null;
        if (hub != null)
        {
            hub.sprite = dotImage != null ? dotImage.sprite : null;   // the round dot sprite
            hub.preserveAspect = true;
            hub.color = inactiveAgentColor;
        }
        var heads = new[] { TaskOfficer.DisasterOfficer, TaskOfficer.WorkforceService, TaskOfficer.LodgingMassCare,
                            TaskOfficer.FoodMassCare, TaskOfficer.ExternalRelationship };
        var rect = ((RectTransform)button.transform).rect;
        float radius = Mathf.Min(rect.width, rect.height) * 0.30f;
        float size = Mathf.Min(rect.width, rect.height) * 0.40f;
        for (int i = 0; i < heads.Length; i++)
        {
            float a = Mathf.PI / 2f + i * 2f * Mathf.PI / heads.Length;
            var go = new GameObject("Head_" + heads[i], typeof(RectTransform), typeof(Image));
            var rt = (RectTransform)go.transform;
            rt.SetParent(button.transform, false);
            rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(0.5f, 0.5f);
            rt.sizeDelta = new Vector2(size, size);
            rt.anchoredPosition = new Vector2(Mathf.Cos(a) * radius, Mathf.Sin(a) * radius);
            var img = go.GetComponent<Image>();
            img.sprite = GetOfficerAvatar(heads[i]);
            img.preserveAspect = true;
            img.raycastTarget = false;
        }
    }

    /// <summary>Fit five or six slots in the bar, and keep each task-count dot on its button.</summary>
    void LayoutOfficerBar()
    {
        if (disasterOfficerButton == null) return;
        var panel = disasterOfficerButton.transform.parent?.parent as RectTransform;
        if (panel == null) return;
        var buttons = new (Button b, GameObject dot, TextMeshProUGUI count)[] {
            (disasterOfficerButton, disasterOfficerDot, disasterOfficerCount),
            (foodMassCareButton, foodMassCaresDot, foodMassCareCount),
            (lodgingMassCareButton, lodgingMassCaresDot, lodgingMassCareCount),
            (workforceServiceButton, workforceServiceDot, workforceServiceCount),
            (externalRelationshipButton, externalRelationshipDot, externalRelationshipCount) };

        Canvas.ForceUpdateCanvases();
        if (dotOffsets.Count == 0)
        {
            foreach (var (b, dot, count) in buttons)
            {
                if (b == null) continue;
                var target = (RectTransform)b.transform;
                foreach (var t in new Component[] { dot != null ? dot.transform : null, count })
                {
                    if (t == null) continue;
                    var rt = t.transform as RectTransform;
                    if (rt == null || (dot != null && t != dot.transform && rt.IsChildOf(dot.transform))) continue;
                    dotOffsets[rt] = (target, rt.position - target.position);
                }
            }
        }

        int slots = 0;
        foreach (Transform child in panel) if (child.gameObject.activeSelf) slots++;
        foreach (Transform child in panel)
        {
            var rt = child as RectTransform;
            if (rt == null) continue;
            if (!slotHeights.ContainsKey(rt)) slotHeights[rt] = rt.sizeDelta.y;
            float original = slotHeights[rt];
            float fit = panel.rect.height / Mathf.Max(1, slots);
            float h = teamEnabled ? Mathf.Min(original, fit) : original;
            rt.sizeDelta = new Vector2(rt.sizeDelta.x, h);
        }
        LayoutRebuilder.ForceRebuildLayoutImmediate(panel);
        Canvas.ForceUpdateCanvases();
        foreach (var kv in dotOffsets)
            if (kv.Key != null && kv.Value.target != null)
                kv.Key.position = kv.Value.target.position + kv.Value.offset;
    }

    // ── input: placeholder and @mention suggestions ─────────────────────

    void UpdateInputForChannel()
    {
        HideMentionSuggestions();
        if (playerInputField == null || !(playerInputField.placeholder is TMP_Text ph)) return;
        if (defaultPlaceholder == null) defaultPlaceholder = ph.text;
        ph.text = currentSelectedAgent == TeamChannel
            ? "Message the team. @name asks one officer; no @ asks everyone"
            : defaultPlaceholder;
    }

    void SetupMentionInput()
    {
        playerInputField.onValueChanged.AddListener(_ => UpdateMentionSuggestions());
        // A single-line TMP_InputField drops Tab before onValidateInput sees it, so Tab is read
        // from the keyboard directly (LateUpdate) and must not also be typed into the field.
        playerInputField.onValidateInput = (text, index, ch) => ch == '\t' ? '\0' : ch;
    }

    // Whether the chat follows new messages. A bubble grows for seconds while its text types
    // out, so "is the view at the bottom right now" reads false mid-animation and a reader who
    // never moved would stop being followed. Instead: follow until the reader scrolls (wheel
    // or a drag) away from the bottom, follow again once they come back down, and while
    // following keep the bottom in view as bubbles grow.
    bool followBottom = true;
    float lastContentHeight = -1f;

    void TrackFollowBottom()
    {
        if (conversationScrollView == null || conversationScrollView.content == null) return;
        Canvas cv = conversationScrollView.GetComponentInParent<Canvas>();
        Camera cam = cv != null && cv.renderMode != RenderMode.ScreenSpaceOverlay ? cv.worldCamera : null;
        bool overChat = RectTransformUtility.RectangleContainsScreenPoint(
            (RectTransform)conversationScrollView.transform, Input.mousePosition, cam);
        bool userScrolling = overChat && (Input.mouseScrollDelta.y != 0f || Input.GetMouseButton(0));
        if (userScrolling)
            followBottom = IsAtScrollBottom();
        float h = conversationScrollView.content.rect.height;
        if (h != lastContentHeight)
        {
            lastContentHeight = h;
            if (followBottom && !userScrolling && !restoringScroll)
                conversationScrollView.verticalNormalizedPosition = 0f;
        }
    }

    void LateUpdate()
    {
        // The "working" bubble is created once per run of activity and only relabelled after
        // that (a team post keeps it from the first officer to the last), so anything added
        // since would land under it. Keep it the last item in the chat.
        if (typingIndicatorItem != null)
        {
            Transform t = typingIndicatorItem.transform;
            if (t.parent != null && t.GetSiblingIndex() != t.parent.childCount - 1)
                t.SetAsLastSibling();
        }
        TrackFollowBottom();
        if (mentionBar == null || !mentionBar.gameObject.activeSelf) return;
        if (playerInputField == null || !playerInputField.isFocused) return;
        if (!Input.GetKeyDown(KeyCode.Tab)) return;
        var matches = MentionMatches(CurrentMentionPrefix());
        if (matches.Count > 0) AcceptMention(matches[0].handle);
    }

    string CurrentMentionPrefix()
    {
        mentionStart = -1;
        if (!teamEnabled || currentSelectedAgent != TeamChannel || playerInputField == null) return null;
        string text = playerInputField.text ?? "";
        int caret = Mathf.Clamp(playerInputField.stringPosition, 0, text.Length);
        int i = caret - 1;
        while (i >= 0 && (char.IsLetterOrDigit(text[i]) || text[i] == '_' || text[i] == '-')) i--;
        if (i < 0 || text[i] != '@') return null;
        if (i > 0 && !char.IsWhiteSpace(text[i - 1])) return null;
        mentionStart = i;
        return text.Substring(i + 1, caret - i - 1);
    }

    List<(string handle, string label)> MentionMatches(string prefix)
    {
        var list = new List<(string, string)>();
        if (prefix == null) return list;
        foreach (var m in teamMembers)
            if (m.handle.StartsWith(prefix, System.StringComparison.OrdinalIgnoreCase))
                list.Add((m.handle, m.name));
        if ("all".StartsWith(prefix, System.StringComparison.OrdinalIgnoreCase))
            list.Add(("all", "everyone"));
        return list;
    }

    void UpdateMentionSuggestions()
    {
        var matches = MentionMatches(CurrentMentionPrefix());
        if (matches.Count == 0) { HideMentionSuggestions(); return; }
        EnsureMentionBar();
        foreach (Transform child in mentionBar) Destroy(child.gameObject);
        for (int i = 0; i < matches.Count; i++) AddMentionChip(matches[i].handle, matches[i].label, i == 0);
        mentionBar.gameObject.SetActive(true);
    }

    void HideMentionSuggestions()
    {
        if (mentionBar != null) mentionBar.gameObject.SetActive(false);
    }

    void EnsureMentionBar()
    {
        if (mentionBar != null) return;
        var go = new GameObject("MentionSuggestions", typeof(RectTransform), typeof(VerticalLayoutGroup),
                                typeof(ContentSizeFitter), typeof(LayoutElement));
        mentionBar = (RectTransform)go.transform;
        mentionBar.SetParent(playerInputField.transform, false);
        mentionBar.anchorMin = mentionBar.anchorMax = new Vector2(0f, 1f);
        mentionBar.pivot = new Vector2(0f, 0f);
        mentionBar.anchoredPosition = new Vector2(0f, 6f);
        go.GetComponent<LayoutElement>().ignoreLayout = true;
        // A short list stacked upward from the input, left-aligned, so it never runs past the panel.
        var v = go.GetComponent<VerticalLayoutGroup>();
        v.spacing = 3f;
        v.childAlignment = TextAnchor.LowerLeft;
        v.childControlWidth = v.childControlHeight = true;
        v.childForceExpandWidth = v.childForceExpandHeight = false;
        var fit = go.GetComponent<ContentSizeFitter>();
        fit.horizontalFit = fit.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
    }

    void AddMentionChip(string handle, string label, bool first)
    {
        var chip = new GameObject("@" + handle, typeof(RectTransform), typeof(Image), typeof(Button),
                                  typeof(HorizontalLayoutGroup));
        chip.transform.SetParent(mentionBar, false);
        // The first suggestion is the one Tab picks: drawn brighter and marked "Tab".
        chip.GetComponent<Image>().color = first ? new Color(0.20f, 0.36f, 0.58f, 0.97f)
                                                 : new Color(0.13f, 0.22f, 0.36f, 0.92f);
        var h = chip.GetComponent<HorizontalLayoutGroup>();
        h.padding = new RectOffset(10, 10, 4, 4);
        h.childControlWidth = h.childControlHeight = true;
        h.childForceExpandWidth = h.childForceExpandHeight = false;
        chip.GetComponent<Button>().onClick.AddListener(() => AcceptMention(handle));

        var textGo = new GameObject("Label", typeof(RectTransform), typeof(TextMeshProUGUI));
        textGo.transform.SetParent(chip.transform, false);
        var t = textGo.GetComponent<TextMeshProUGUI>();
        if (playerInputField.textComponent != null) t.font = playerInputField.textComponent.font;
        t.fontSize = 18f;
        t.color = Color.white;
        t.enableWordWrapping = false;
        t.raycastTarget = false;
        t.text = $"<b>@{handle}</b>  <alpha=#B0>{label}" + (first ? "   <alpha=#80><size=80%>Tab</size>" : "");
    }

    void AcceptMention(string handle)
    {
        if (mentionStart < 0) CurrentMentionPrefix();
        if (mentionStart < 0 || playerInputField == null) return;
        string text = playerInputField.text ?? "";
        int caret = Mathf.Clamp(playerInputField.stringPosition, mentionStart, text.Length);
        string insert = "@" + handle + " ";
        playerInputField.text = text.Substring(0, mentionStart) + insert + text.Substring(caret);
        int pos = mentionStart + insert.Length;
        HideMentionSuggestions();
        // Refocus without selecting the whole message (the next keystroke would replace it).
        // Only for this one activation: SetCaretNextFrame restores the setting. Left off, every
        // later click on the EMPTY field makes TMP_InputField.OnPointerDown look up a caret
        // position in text with no laid-out line, which throws (see SafeInputField) and leaves
        // the click unfocused.
        bool selectAllOnFocus = playerInputField.onFocusSelectAll;
        playerInputField.onFocusSelectAll = false;
        playerInputField.ActivateInputField();
        StartCoroutine(SetCaretNextFrame(pos, selectAllOnFocus));
        GameLogPanel.Instance?.LogUIInteraction("agent_info", "team_mention_inserted", $"handle={handle}");
    }

    IEnumerator SetCaretNextFrame(int pos, bool? restoreSelectAllOnFocus = null)
    {
        yield return null;
        if (playerInputField == null) yield break;
        playerInputField.stringPosition = pos;
        playerInputField.caretPosition = pos;
        playerInputField.selectionAnchorPosition = playerInputField.selectionFocusPosition = pos;
        if (restoreSelectAllOnFocus.HasValue)
            playerInputField.onFocusSelectAll = restoreSelectAllOnFocus.Value;
    }

    /// <summary>Bold the @handles the router will recognise, so the player sees who was asked.</summary>
    string HighlightMentions(string text)
    {
        if (string.IsNullOrEmpty(text) || !teamEnabled) return text;
        return MentionRe.Replace(text, m =>
        {
            string key = m.Groups[1].Value;
            bool known = System.Array.Exists(AllHandles, a => a.Equals(key, System.StringComparison.OrdinalIgnoreCase))
                         || teamMembers.Exists(x => x.handle.Equals(key, System.StringComparison.OrdinalIgnoreCase));
            return known ? $"<b>{m.Value}</b>" : m.Value;
        });
    }
}
