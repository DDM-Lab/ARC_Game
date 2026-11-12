using System.Collections;
using TMPro;
using UnityEngine;

/// <summary>
/// Animated "typing…" indicator shown in an officer's conversation panel while
/// that officer's LLM is generating a response, so the director knows inference
/// is in flight and nothing is stuck.
///
/// Driven onto an existing agent-message bubble (see AgentConversationUI.
/// CreateTypingIndicator): it pulses a short dot sequence by cycling TMP's
/// maxVisibleCharacters over a fixed string. We never mutate .text per frame —
/// that would re-run layout inside the conversation's VerticalLayoutGroup every
/// tick and fight the ScrollRect, the same hazard AgentMessageUI.PlayTypingEffect
/// calls out.
/// </summary>
public class TypingIndicatorUI : MonoBehaviour
{
    // Bullet (U+2022), NOT ● (U+25CF): the Rakkas bubble font has no ● glyph, so
    // ● rendered as an empty box → the "generating" bubble looked blank. • is in
    // the font (and the LiberationSans fallback), so the dots actually show.
    private const string Dots = "•••";

    private TextMeshProUGUI text;
    private float cycleSeconds = 0.35f;
    // Characters before the dots that stay visible while the dots pulse ("Checking tasks ").
    private int labelChars;

    /// <summary>Bind to a TMP label and start pulsing, after an optional activity label
    /// ("Checking tasks"). Safe to call once.</summary>
    public void Begin(TextMeshProUGUI target, string label = null, float cycleSeconds = 0.35f)
    {
        text = target;
        this.cycleSeconds = Mathf.Max(0.05f, cycleSeconds);
        SetLabel(label);
    }

    /// <summary>Change the activity label in place. Only a real change touches .text, so the
    /// conversation layout is rebuilt once per activity, never per frame.</summary>
    public void SetLabel(string label)
    {
        if (text == null) return;
        string prefix = string.IsNullOrWhiteSpace(label) ? "" : label.Trim() + " ";
        string next = prefix + Dots;
        if (text.text == next && labelChars == prefix.Length) return;
        labelChars = prefix.Length;
        text.text = next;
        text.ForceMeshUpdate();
        StopAllCoroutines();
        StartCoroutine(Animate());
    }

    private IEnumerator Animate()
    {
        if (text == null) yield break;
        text.ForceMeshUpdate();
        int total = Mathf.Max(1, text.textInfo.characterCount);
        int first = Mathf.Min(total, labelChars + 1);
        var wait = new WaitForSecondsRealtime(cycleSeconds);
        while (true)
        {
            for (int shown = first; shown <= total; shown++)
            {
                text.maxVisibleCharacters = shown;
                yield return wait;
            }
            // brief hold at full before restarting the pulse
            yield return wait;
        }
    }
}
