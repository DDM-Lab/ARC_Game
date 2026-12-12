using Cora.Scenario;
using TMPro;
using UnityEngine;

/// <summary>
/// The scheduled flood's round on a scenario map (Phase 3): which package round is on show, and a
/// label with its day, date, flooded tiles and closures.
///
/// Since Phase 5 the game clock picks the round: ScenarioClock calls <see cref="Show"/> as rounds
/// pass (the Phase 3 [ / ] stepper is gone), and also hands the flood to FloodSystem, for
/// pathfinding, tasks and the gym. Since Phase 6 ScenarioMapStyle draws the flood, by depth class
/// in the visualizer's colours, with the rest of the map. Added by MapConfigApplier.ApplyScenario
/// when floodMode is "scheduled".
/// </summary>
public class ScenarioFloodView : MonoBehaviour
{
    public ScenarioRules Rules { get; private set; }
    /// <summary>The round on show.</summary>
    public ScenarioRound Current { get; private set; }
    /// <summary>The round on show, counted from 0 over the package's rounds.</summary>
    public int RoundIndex { get; private set; } = -1;

    TextMeshProUGUI label;
    RectTransform labelPanel;

    public void Init(ScenarioRules rules)
    {
        Rules = rules;
        // On the map's info layer, with the photo credit: over the community task badges, under every panel.
        label = ScenarioOverlayUI.InfoPanel("ScenarioRoundLabel", new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), out labelPanel,
                                            24f * ScenarioOverlayUI.HudUnit);
        labelPanel.anchoredPosition = new Vector2(0f, 120f) * ScenarioOverlayUI.HudUnit;
    }

    /// <summary>Shows a round, counted from 0 over the package's rounds.</summary>
    public void Show(ScenarioRound round, int index)
    {
        if (round == null || index == RoundIndex) return;
        Current = round;
        RoundIndex = index;
        UpdateLabel();
        Debug.Log($"[ScenarioFlood] Day {Current.Day} round {Current.RoundOfDay} (step {Current.Step}): " +
                  $"{Current.FloodedTiles} flooded tiles, {ClosedRoadBridges(Current)} road bridges closed");
    }

    int ClosedRoadBridges(ScenarioRound round)
    {
        int n = 0;
        foreach (string id in round.ClosedBridges)
            if (Rules.IsRoadBridge(id)) n++;
        return n;
    }

    void UpdateLabel()
    {
        var r = Current;
        int closed = ClosedRoadBridges(r);
        string bridges = closed == 0 ? "" : closed == 1 ? ", 1 road bridge closed" : $", {closed} road bridges closed";
        string roads = r.ClosedRoadTiles == 0 ? "" : $", {r.ClosedRoadTiles} road tiles closed";
        label.text = $"Day {r.Day}, round {r.RoundOfDay} - {r.Time.Replace('T', ' ')}\n" +
                     $"{r.FloodedTiles} flooded tiles{bridges}{roads}";
        ScenarioOverlayUI.Fit(labelPanel, label);
    }
}
