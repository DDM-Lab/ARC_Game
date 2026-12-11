using System;
using System.Collections;
using System.Collections.Generic;
using Cora.Scenario;
using UnityEngine;

/// <summary>
/// Runs a scenario's story on the game clock (Phase 5). The game's Day d, round r is the package's
/// round (d, r). As each round begins, ScenarioClock:
/// <list type="bullet">
/// <item>has ScenarioMapStyle draw the round (water, the scheduled flood, bridge states);</item>
/// <item>shows the round's label (scheduled mode) and hands its flooded tiles to FloodSystem, less
/// those a keepOpen crossing holds, so pathfinding, flood triggers and the gym see the package's
/// flood;</item>
/// <item>works out the road cells vehicles can't use: closed bridges and closed roads. In
/// procedural mode, open road bridges and keepOpen crossings also pass today's random flood;</item>
/// <item>turns the package's events into Alert tasks for the officers in their audience.</item>
/// </list>
/// Community tasks come only from communities with flooded tiles (<see cref="RaisesTasks"/>).
///
/// A round's state is set when the previous round ends (GlobalClock.OnRoundEnd) or the day
/// changes (OnDayChanged), so it is in place before TaskSystem reacts to the new round. Added by
/// MapConfigApplier.ApplyScenario; <see cref="Instance"/> is null on today's map, and every hook
/// in today's scripts checks that first.
/// </summary>
public class ScenarioClock : MonoBehaviour
{
    public static ScenarioClock Instance { get; private set; }

    public ScenarioRules Rules { get; private set; }
    /// <summary>The package round the game is in.</summary>
    public ScenarioRound Current { get; private set; }
    /// <summary>The round counted from 0 over the package's rounds.</summary>
    public int RoundIndex { get; private set; } = -1;
    public bool Procedural { get; private set; }

    MapConfigApplier applier;
    ScenarioFloodView floodView;
    ScenarioMapStyle style;
    ScenarioPlacement placement;
    ScenarioPackageEvents[] eventsInOrder;

    /// <summary>Road cells closed by events this round (closed road bridges and closed roads).</summary>
    readonly HashSet<Vector3Int> closedRoadCells = new HashSet<Vector3Int>();
    /// <summary>Procedural mode: open road bridges and keepOpen crossings, which today's random
    /// flood (it floods the river itself) would otherwise block.</summary>
    readonly HashSet<Vector3Int> crossingCells = new HashSet<Vector3Int>();
    readonly HashSet<string> alerted = new HashSet<string>();
    bool subscribed;

    public void Init(ScenarioRules rules, MapConfigApplier mapApplier, ScenarioFloodView scheduledFlood,
                     ScenarioMapStyle mapStyle, ScenarioPlacement placed, bool procedural)
    {
        Instance = this;
        Rules = rules;
        applier = mapApplier;
        floodView = scheduledFlood;
        style = mapStyle;
        placement = placed;
        Procedural = procedural;

        var events = rules.Data.Package.events ?? new ScenarioPackageEvents[0];
        eventsInOrder = (ScenarioPackageEvents[])events.Clone();
        Array.Sort(eventsInOrder, (a, b) =>
        {
            int c = a.step.CompareTo(b.step);
            return c != 0 ? c : string.CompareOrdinal(a.id, b.id);
        });

        GlobalClock.OnRoundEnd += OnRoundEnd;
        if (GlobalClock.Instance != null) GlobalClock.Instance.OnDayChanged += OnDayChanged;
        else Debug.LogWarning("[ScenarioClock] GlobalClock not found — the scenario won't follow the rounds.");
        subscribed = true;

        ApplyRound(1, 1);
        StartCoroutine(MatchClockLength());
    }

    void OnDestroy()
    {
        if (subscribed)
        {
            GlobalClock.OnRoundEnd -= OnRoundEnd;
            if (GlobalClock.Instance != null) GlobalClock.Instance.OnDayChanged -= OnDayChanged;
        }
        if (Instance == this) Instance = null;
    }

    /// <summary>The package's window sets the game's length. GlobalClock first takes it from the
    /// parameters sheet, once GameDataManager is ready; this runs a frame after that.</summary>
    IEnumerator MatchClockLength()
    {
        while (GameDataManager.Instance == null || !GameDataManager.Instance.IsDataReady) yield return null;
        yield return null;
        var clock = GlobalClock.Instance;
        if (clock == null) yield break;
        var data = Rules.Data;
        if (clock.lastDay == data.GameDays && clock.roundsPerDay == data.RoundsPerDay) yield break;
        Debug.Log($"[ScenarioClock] Game length set from the package: {data.GameDays} days of {data.RoundsPerDay} " +
                  $"rounds (the parameters gave {clock.lastDay} of {clock.roundsPerDay}).");
        clock.lastDay = data.GameDays;
        clock.roundsPerDay = data.RoundsPerDay;
    }

    /// <summary>A round has ended: unless the day is over, the next round of the same day starts
    /// when the clock advances, right after this.</summary>
    void OnRoundEnd()
    {
        var clock = GlobalClock.Instance;
        if (clock == null) return;
        int next = clock.GetCurrentTimeSegment() + 1;   // segments count from 0
        if (next < clock.roundsPerDay) ApplyRound(clock.GetCurrentDay(), next + 1);
    }

    void OnDayChanged(int day) => ApplyRound(day, 1);

    /// <summary>Sets the package's round (day and round count from 1) as the game's state.</summary>
    public void ApplyRound(int day, int round)
    {
        var data = Rules.Data;
        if (day < 1 || day > data.GameDays || round < 1 || round > data.RoundsPerDay)
        {
            Debug.LogWarning($"[ScenarioClock] Day {day} round {round} is outside the package's window " +
                             $"({data.GameDays} days of {data.RoundsPerDay}); the state stays at round {RoundIndex + 1}.");
            return;
        }
        int index = (day - 1) * data.RoundsPerDay + (round - 1);
        if (index == RoundIndex) return;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Current = Rules.Round(day, round);
        RoundIndex = index;

        // Flood (scheduled) and road closures, from every tile of the round.
        var flood = FloodSystem.Instance;
        var floodCells = new List<Vector3Int>();
        closedRoadCells.Clear();
        crossingCells.Clear();
        int communitiesFlooded = 0;
        for (int y = 0; y < data.Height; y++)
        for (int x = 0; x < data.Width; x++)
        {
            TileState s = Current.Tile(x, y);
            Vector3 world = applier.GridToWorld(x, y);
            if (!Procedural && s.Flooded && !s.KeptOpen && flood != null)
                floodCells.Add(flood.floodTilemap.WorldToCell(world));
            if (s.BridgeClosed || s.RoadClosed)
                closedRoadCells.Add(applier.roadTilemap.WorldToCell(world));
            else if (Procedural && ((s.PermanentWater && s.HasRoadBridge) || Rules.HasKeepOpen(x, y)))
                crossingCells.Add(applier.roadTilemap.WorldToCell(world));
        }
        if (!Procedural)
        {
            if (flood != null) flood.SetScheduledFlood(floodCells, $"D{day}R{round}");
            if (floodView != null) floodView.Show(Current, index);
        }
        if (style != null) style.ShowRound(Current);
        if (ScenarioCommunities.Instance != null) ScenarioCommunities.Instance.Refresh();
        if (placement != null)
            foreach (var c in placement.Communities)
                if (ScenarioPlacement.FloodedCells(c, Current) > 0) communitiesFlooded++;

        var fired = FireEvents();
        Debug.Log($"[ScenarioClock] Day {day} round {round} ({Current.Time.Replace('T', ' ')}, step {Current.Step}): " +
                  $"{Current.FloodedTiles} flooded tiles" +
                  (Procedural ? " in the package (procedural flood in play)" : $", {floodCells.Count} to FloodSystem") +
                  $"; {closedRoadCells.Count} road cells closed; {communitiesFlooded} communities flooded" +
                  (Procedural ? " in the package" : "") +
                  $"; alerts {(fired.Count == 0 ? "none" : string.Join(", ", fired))}; {watch.ElapsedMilliseconds} ms");
    }

    /// <summary>Every enabled event in the window whose time has come (step at or before this
    /// round's), once each, as an Alert task for each officer in its audience. An event inside a
    /// round shows at the next round, as its effects do, so it never appears early.
    ///
    /// The alert popup shows an Alert task's agent messages, not its title or description, so
    /// each alert carries one message with all three: the title, the description and the time.
    /// The messages go in through CreateTask because the popup reads them as soon as the task
    /// exists.</summary>
    List<string> FireEvents()
    {
        var fired = new List<string>();
        var tasks = TaskSystem.Instance;
        foreach (var ev in eventsInOrder)
        {
            if (!ev.enabled || !ev.inGameWindow || ev.step > Current.Step || alerted.Contains(ev.id)) continue;
            alerted.Add(ev.id);
            if (tasks == null) continue;
            string facility = FacilityName(ev);
            bool described = !string.IsNullOrEmpty(ev.description);
            string text = (described ? ev.description : ev.title) + $"\n\n{When(ev)}";
            string message = ev.title + (described ? $"\n\n{ev.description}" : "") + $"\n\n{When(ev)}";
            foreach (TaskOfficer officer in Officers(ev))
                tasks.CreateTask(ev.title, TaskType.Alert, facility, text, officer,
                                 new List<AgentMessage> { new AgentMessage(message) });
            fired.Add(ev.id);
        }
        if (tasks == null && fired.Count > 0) Debug.LogWarning("[ScenarioClock] TaskSystem not found — events not shown.");
        return fired;
    }

    /// <summary>The audience as game officers; none (forecasts, for example) means the Disaster Officer.</summary>
    static List<TaskOfficer> Officers(ScenarioPackageEvents ev)
    {
        var list = new List<TaskOfficer>();
        if (ev.audience != null)
            foreach (string a in ev.audience)
            {
                if (!Enum.TryParse(a, out TaskOfficer o))
                    Debug.LogWarning($"[ScenarioClock] Event {ev.id}: audience '{a}' is not a game officer.");
                else if (!list.Contains(o))
                    list.Add(o);
            }
        if (list.Count == 0) list.Add(TaskOfficer.DisasterOfficer);
        return list;
    }

    string FacilityName(ScenarioPackageEvents ev)
    {
        var ids = ev.location?.facilityIds;
        if (ids == null || placement == null) return "";
        foreach (string id in ids)
            if (placement.TryGet(id, out var p)) return p.Name;
        return "";
    }

    /// <summary>"12 Jun 2008, 21:00", or "13 Jun 2008 (date only)" for an event dated without a time.</summary>
    static string When(ScenarioPackageEvents ev)
    {
        if (!DateTime.TryParse(ev.time, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out DateTime t))
            return ev.time ?? "";
        string date = t.ToString("d MMM yyyy", System.Globalization.CultureInfo.InvariantCulture);
        return ev.precision == "exact" || ev.precision == "approx"
            ? $"{date}, {t:HH:mm}{(ev.precision == "approx" ? " (approximate)" : "")}"
            : $"{date} (date only)";
    }

    // ── Queries from today's systems (each checks Instance first) ─────────────────

    /// <summary>Pathfinding: whether vehicles can't use a road cell this round. <paramref name="flooded"/>
    /// is what FloodSystem says about it.</summary>
    public bool BlocksRoad(Vector3Int roadCell, bool flooded) =>
        closedRoadCells.Contains(roadCell) || (flooded && !crossingCells.Contains(roadCell));

    /// <summary>Tasks: a community raises tasks only while its area has flooded tiles (in
    /// FloodSystem, so procedural mode uses its own flood). Other objects always do.</summary>
    public bool RaisesTasks(MonoBehaviour facility)
    {
        var f = facility != null ? facility.GetComponent<ScenarioFacility>() : null;
        if (f == null || f.Placed == null || f.Placed.Kind != PlacedKind.Community) return true;
        return FootprintFloodCount(f) > 0;
    }

    /// <summary>Flooded cells (in FloodSystem) in a placed object's footprint, or a community's area.</summary>
    public int FootprintFloodCount(ScenarioFacility f)
    {
        var flood = FloodSystem.Instance;
        if (flood == null || f == null || f.Placed == null) return 0;
        int n = 0;
        foreach (var c in f.Placed.Cells)
            if (flood.IsFloodedAt(applier.GridToWorld(c.x, c.y))) n++;
        return n;
    }
}
