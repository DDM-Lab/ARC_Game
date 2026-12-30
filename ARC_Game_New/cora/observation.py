"""The observation: what a model (benchmark, RL policy or GUI officer) is shown of the game.

One builder and one renderer for every front end:

    obs  = observe(game_state, actions, ObsConfig(...))   # game state -> observation dict
    text = render(obs)                                     # compact text block for the prompt
    text = render(obs, prev=prev_obs)                      # same, facilities diffed vs last turn

`game_state` is the GameStatePayload JSON the game exports (Assets/Scripts/LLM/
GameStateStructures.cs); `actions` is the enumerated action list for the turn (cora action
enumerator), from which the `available` block is derived. Options are explicit in ObsConfig;
nothing here reads globals or the environment.

Every number shown comes from the game state (costs, capacities, workforce, the motel rate, the
rounds left). Task ids are stable tokens (task_token) so a task keeps its name across turns;
tasks that share a token are told apart by their game task number (task_tokens).
"""
from __future__ import annotations

import json
import math
from collections import Counter
from dataclasses import dataclass

from cora.actions import site_label


@dataclass(frozen=True)
class ObsConfig:
    """What the observation includes.

    show_impacts              each task choice lists its budget/satisfaction impacts
    mark_unavailable_choices  choices the player's task panel would grey out are marked, with the
                              game's reason (a prompt pack that mentions this sets it)
    casework_room_mark        with mark_unavailable_choices, also mark a casework choice whose group
                              does not fit at any one site (the game refuses it but its panel does
                              not grey it out)
    officer_extras            GUI officers only: people already on their way, pending effects with
                              timing, distances from open sites to landmarks, the motel's per-person
                              rate, and the last two daily reports
    info_only_tasks           a task with no choices (reports, alerts) is flagged "information only:
                              nothing to answer" (always on with officer_extras; the benchmark opts in)
    human_parity              what the Director sees on screen and the compact text otherwise left out
                              (minimal_v8): the round of the day; each task card's full text and
                              messages (group sizes, the casework source, the morning report); kitchen
                              meals and capacity and meals scheduled out; food on its way to each
                              building; the map (roads, flooded tiles, river, forest, buildings, free
                              sites); and whether last turn's actions went through. Nothing is
                              computed that the Director works out alone (fit, reachability).
    text_map                  with human_parity, the map as text rows (ablation: off = no map block)
    morning_report            with human_parity, the morning report's text (ablation: off = its card
                              shows only its title, as before minimal_v8)
    text_state                off = the text gives only last turn's results, a one-line workers summary
                              and the task cards; the rest is read from the screenshot (the image arm
                              R2, 2026-11-18)
    """
    show_impacts: bool = True
    mark_unavailable_choices: bool = False
    casework_room_mark: bool = True
    officer_extras: bool = False
    info_only_tasks: bool = False
    human_parity: bool = False
    text_map: bool = True
    morning_report: bool = True
    text_state: bool = True


# ── building the observation ────────────────────────────────────────────────

def observe(game_state: dict, actions: list | None = None, config: ObsConfig = ObsConfig()) -> dict:
    """The observation dict. With `actions`, it also carries the `available` block (what can be
    done this turn, derived from the same action list the executor resolves against)."""
    gs = game_state or {}
    sb = gs.get("satisfactionAndBudget", {})
    wf = gs.get("workforceState", {})
    names = _display_names(gs)
    facs = []
    for f in gs.get("mapState", {}).get("facilities", []):
        facs.append({"name": f.get("facilityName"), "type": f.get("buildingType"),
                     "status": f.get("buildingStatus"), "workers": f.get("assignedWorkforce"),
                     "needWorkers": f.get("requiredWorkforce"),
                     "food": (f.get("resources") or {}).get("foodPacks"),
                     "pop": f.get("currentPopulation"), "cap": f.get("populationCapacity"),
                     # People already on their way here (walking or on a vehicle): the game counts
                     # them against free space, so a destination reading 0/50 with 31 incoming has
                     # room for 19. Without it the benchmark refused casework sends the model could
                     # not see were over capacity (18-32 a game, 1.0.2 benchmark, 2026-10-14).
                     "incoming": f.get("incomingPopulation") or 0,
                     # The site a building stands on (the free-site list only shows FREE sites).
                     # Passive fixtures (Communities, Motel) report none.
                     "site": f.get("originalSiteId")})
    obs = {
        "day": gs.get("sessionInfo", {}).get("currentDay"),
        "budget": sb.get("budget"), "satisfaction": sb.get("satisfaction"),
        "workers": {"freeTrained": wf.get("freeTrainedWorkers"), "freeUntrained": wf.get("freeUntrainedWorkers"),
                    # Hired but not here yet: workers arrive a few rounds after the hire.
                    "arrivingTrained": wf.get("trainedWorkersNotArrived"),
                    "arrivingUntrained": wf.get("untrainedWorkersNotArrived"),
                    "working": wf.get("workingTrainedWorkers", 0) + wf.get("workingUntrainedWorkers", 0),
                    "inTraining": wf.get("untrainedWorkersInTraining")},
        "logistics": {"vehiclesFree": gs.get("logistics", {}).get("availableVehicles")},
        # Clients relocating on foot: destination space already counts them.
        # Named as the facilities table names them (the game reports "CaseworkSite_2" for
        # "Casework Alpha"), so a walk can be matched to its destination's row.
        "walking": [{"n": r.get("quantity"), "from": names.get(r.get("source"), r.get("source")),
                     "to": names.get(r.get("destination"), r.get("destination")),
                     "rounds": r.get("roundsRemaining")}
                    for r in (gs.get("logistics", {}).get("pendingRelocations") or [])],
        "facilities": facs,
        "tasks": _tasks(gs, facs, config),
    }
    rounds_left = _rounds_left(gs)
    if rounds_left is not None:
        obs["roundsLeft"] = rounds_left
    # Cumulative spend per category: where the budget went (lodging silently accrues the motel).
    rm = gs.get("rewardMetrics") or {}
    spend = {k: rm.get(src) for k, src in (("food", "foodSpend"), ("lodging", "lodgingSpend"),
                                          ("worker", "workerSpend"), ("casework", "caseworkSpend"))
             if rm.get(src) is not None}
    if spend:
        obs["spend"] = spend
    # Today's motel bill: residents x the game's per-person daily rate (recurring, not on any choice).
    rate = gs.get("motelCostPerPersonPerDay")
    motel_pop = sum((f.get("pop") or 0) for f in facs
                    if "motel" in (str(f.get("type", "")) + str(f.get("name", ""))).lower())
    if motel_pop > 0 and rate:
        obs["motelDailyCost"] = motel_pop * int(rate)
    obs["costs"] = _costs(gs)
    vcap = vehicle_capacity(gs)
    if vcap:
        obs["logistics"]["vehicleCapacity"] = vcap
    if actions is not None:
        obs["available"] = _available(facs, actions, gs)
    if config.officer_extras:
        _add_officer_extras(obs, gs)
    if config.human_parity:
        _add_human_view(obs, gs, names, config)
    if not config.text_state:
        obs["textState"] = False
    return obs


def _add_human_view(obs, gs, names, config):
    """ObsConfig.human_parity: the facts on the Director's screen (see ObsConfig)."""
    obs["humanView"] = True
    si = gs.get("sessionInfo") or {}
    if si.get("currentRound") is not None:
        obs["round"] = si["currentRound"] + 1           # currentRound is 0-based
        obs["roundsPerDay"] = si.get("roundsPerDay")
    raw = {f.get("facilityName"): f for f in (gs.get("mapState") or {}).get("facilities", [])}
    incoming, scheduled = {}, {}
    for d in (gs.get("logistics") or {}).get("activeDeliveries") or []:
        if "food" not in str(d.get("cargoType", "")).lower():
            continue
        q = d.get("quantity") or 0
        dest = names.get(d.get("destination"), d.get("destination"))
        src = names.get(d.get("source"), d.get("source"))
        incoming[dest] = incoming.get(dest, 0) + q
        scheduled[src] = scheduled.get(src, 0) + q
    for f in obs["facilities"]:
        res = (raw.get(f["name"]) or {}).get("resources") or {}
        if f.get("type") == "Kitchen":
            f["foodCap"] = res.get("foodPacksCapacity")
            if scheduled.get(f["name"]):
                f["foodScheduled"] = scheduled[f["name"]]
        elif incoming.get(f["name"]):
            f["foodIncoming"] = incoming[f["name"]]
    full = {t["taskId"]: t for t in gs.get("allActiveTasks", [])}
    for td in obs["tasks"]:
        t = full.get(td["taskId"]) or {}
        if not config.morning_report and _is_morning_report(t):
            continue
        desc = (t.get("taskDescription") or "").split("|", 1)[0].strip()
        if desc:
            td["desc"] = desc
        msgs = [m.strip() for m in t.get("messages") or [] if m and m.strip()]
        if msgs:
            td["messages"] = msgs
    grid = _map_rows(gs, names) if config.text_map else None
    if grid:
        obs["map"] = grid


def _is_morning_report(task) -> bool:
    """The daily weather and flood outlook card ("Day N Morning Report")."""
    return str(task.get("taskTitle") or "").endswith("Morning Report")


def map_view(game_state) -> dict | None:
    """The Director's map view as rows of one character per tile plus the building key (the text
    map of ObsConfig.text_map)."""
    return _map_rows(game_state or {}, _display_names(game_state or {}))


# Map cells, one character each (the Director's map view in text).
_MAP_KEY = ("map (north at the top; one character per tile): = road, X flooded road, % flood water, "
            "~ river, T forest, . land; capital letters are buildings (key below), digits are free "
            "build sites (a = site 10, b = site 11)")


def _map_rows(gs, names):
    ms = gs.get("mapState") or {}
    g = ms.get("mapGrid")
    if not g:
        return None
    x0, y0, w, h = g["xMin"], g["yMin"], g["width"], g["height"]
    cells = {}
    def xy(kind, src=g):
        return [(c["x"], c["y"]) for c in src.get(kind) or []]
    for kind, ch in (("river", "~"), ("forest", "T"), ("roads", "=")):
        for c in xy(kind):
            cells[c] = ch
    roads = set(xy("roads"))
    for c in xy("floodedTiles", ms.get("floodState") or {}):
        cells[c] = "X" if c in roads else "%"
    key = []
    letters = iter("ABCDEFGHIJKLMNOPQRSUVWYZ")          # T and X are terrain
    for f in ms.get("facilities") or []:
        p = f.get("position") or {}
        if p.get("x") is None:
            continue
        ch = next(letters, None)
        if ch is None:
            break
        cells[(math.floor(p["x"]), math.floor(p["y"]))] = ch
        key.append(f"{ch} {names.get(f.get('facilityName'), f.get('facilityName'))}")
    for site in ms.get("abandonedSites") or []:
        p, sid = site.get("position") or {}, site.get("siteId")
        if p.get("x") is None or sid is None or sid > 35:
            continue
        cells[(math.floor(p["x"]), math.floor(p["y"]))] = "0123456789abcdefghijklmnopqrstuvwxyz"[sid]
    rows = ["".join(cells.get((x, y), ".") for x in range(x0, x0 + w))
            for y in range(y0 + h - 1, y0 - 1, -1)]
    return {"rows": rows, "key": key}


def _tasks(gs, facs, config):
    names = {f.get("name") for f in facs}
    tokens = task_tokens(gs.get("allActiveTasks", []))
    casework_open = _casework_site_in_use(gs)
    casework_room = _casework_room(gs) if config.casework_room_mark else None
    tasks = []
    for t in gs.get("allActiveTasks", []):
        # A task at 0 rounds left is already expired (the game resolves it on the advance that
        # zeroes it); officers read "0 left" as still answerable (2026-11-24 interview, fix 6).
        if config.officer_extras and isinstance(t.get("roundsRemaining"), int) and t["roundsRemaining"] <= 0:
            continue
        choices = []
        for c in (t.get("choices") or []):
            o = {"choiceId": c["choiceId"], "text": c["choiceText"][:200]}
            if config.show_impacts and c.get("impacts"):
                o["impacts"] = {i["type"]: i["value"] for i in c["impacts"]}
                if config.officer_extras:
                    # "[Budget -7200]" was read as "$200" and "$700" by the officers (2026-11-17
                    # playtest, fast-food option). Officers get the price in words; the
                    # benchmark's text is left exactly as it was.
                    o["impactWords"] = [_impact_words(k, v) for k, v in o["impacts"].items()]
            # The human view marks only what the game's own panel greys out; the casework marks
            # below it are refusals the panel does not show until the answer is tried.
            why = (None if not config.mark_unavailable_choices
                   else choice_unavailable(c, True, None) if config.human_parity
                   else choice_unavailable(c, casework_open, casework_room))
            if why:
                o["unavailable"] = why
            if config.officer_extras and c.get("displayIndex"):
                o["screen"] = c["displayIndex"]       # the card's place in the player's panel
            choices.append(o)
        td = {"taskId": t["taskId"], "type": t["taskType"], "title": t["taskTitle"],
              "roundsLeft": t.get("roundsRemaining"), "choices": choices}
        # The description without the internal "|CLIENT_GROUP_ID:..." routing suffix.
        desc = (t.get("taskDescription") or "").split("|", 1)[0].strip()
        if desc:
            td["desc"] = desc[:120]
        # `affects` only when it names a facility that exists (the daily budget task carries a
        # generic placeholder such as "Shelter" that matches nothing).
        affected = t.get("affectedFacility")
        if affected and affected in names:
            td["affects"] = affected
        # Identity comes from the RAW task (affectedFacility, not the display `affects` above), so a
        # task resolves to the same token in the observation and in the executor.
        td["token"] = tokens[t["taskId"]]
        # Alerts and advisories with no options (TRAIN_REC, WORKER_ADVICE, ALERT_WORKFORCE): there is
        # nothing to answer and they clear on their own. Shown as tasks, officers counted them as
        # tasks they "lost" when they cleared (playtest 2026-10-30).
        if (config.officer_extras or config.info_only_tasks) and not choices:
            td["infoOnly"] = True
        if t.get("_owner"):                   # set by the GUI router: the officer who answers it
            td["owner"] = t["_owner"]
            td["mine"] = bool(t.get("_mine"))
            # How many people/meals it asks for: another officer's task is shown as one line, and
            # without its size an officer advised closing the empty Casework Bravo while 55
            # clients waited on casework requests with 23 places free elsewhere (2026-11-16 B).
            size = max((c.get("deliveryQuantity") or 0 for c in t.get("choices") or []), default=0)
            if size:
                td["size"] = size
        if t.get("_repeat"):                  # GUI router: same kind as one this officer answered
            td["repeat"] = True
        tasks.append(td)
    return tasks


# The game's task panel does not grey out a casework choice (TaskDetailUI.IsChoiceFeasibleFor
# exempts it), but confirming one refuses it unless an OPERATIONAL casework site exists
# (ValidateSpecificBuildingPopulationDestination; its message says "currently built", but a built,
# unstaffed site is refused too). Without the mark, models answered every Casework Request into
# that refusal -- 93 refused calls in one qwen3.5:4b game (local benchmark, 2026-10-13).
_NO_CASEWORK_SITE = "no casework site is in use (one must be built and fully staffed)"
# The whole group must fit at ONE site (ClientRelocationHandler / IsValidDeliveryDestination: free
# space, people already walking there counted, >= the group), else the answer is refused. Not
# flagged, it was the largest refusal in RL (minimal_v7 critic-replay run, step 40: ~50 of ~91
# refused calls per game were casework groups sent to a full site).
_NO_CASEWORK_ROOM = ("no casework site has room for all {need} (most free places at one site: "
                     "{room}); the whole group must fit")


def choice_unavailable(c: dict, casework_open: bool, casework_room: int | None = None) -> str | None:
    """Why the player's task panel would grey out choice `c` (None when it is available): the
    game's own reason, or the casework refusal the game does not flag itself. `casework_room` is
    the most free places at any one operational casework site (_casework_room); None skips the
    room check."""
    if c.get("feasible") is False:
        return (c.get("unavailableReason") or "cannot be carried out right now")[:140]
    if c.get("destinationCategory") == "CaseworkSite":
        if not casework_open:
            return _NO_CASEWORK_SITE
        need = int(c.get("deliveryQuantity") or 0)
        if casework_room is not None and need > casework_room:
            return _NO_CASEWORK_ROOM.format(need=need, room=casework_room)
    return None


def _casework_site_in_use(gs) -> bool:
    return any(f.get("buildingType") == "CaseworkSite" and f.get("isOperational")
               for f in (gs.get("mapState") or {}).get("facilities", []))


def _casework_room(gs) -> int | None:
    """The most free places at any one operational casework site (capacity - residents - people
    already on their way), or None when the build exports no capacity for them."""
    rooms = [f["populationCapacity"] - (f.get("currentPopulation") or 0) - (f.get("incomingPopulation") or 0)
             for f in (gs.get("mapState") or {}).get("facilities", [])
             if f.get("buildingType") == "CaseworkSite" and f.get("isOperational")
             and f.get("populationCapacity") is not None]
    return max(0, max(rooms)) if rooms else None


def _rounds_left(gs):
    """Simulated rounds left in the game (None when the build does not export the horizon)."""
    si = gs.get("sessionInfo") or {}
    day, rnd, final, per_day = (si.get("currentDay"), si.get("currentRound"), si.get("finalDay"),
                                si.get("roundsPerDay"))
    if None in (day, rnd, final) or not per_day:
        return None
    return max(0, (final - day) * per_day + (per_day - rnd))


def _costs(gs) -> dict:
    """The price list (build / hireUntrained / hireTrained / train), read live from the game.
    An absent key is omitted rather than guessed."""
    cs = gs.get("constructionState") or {}
    wf = gs.get("workforceState") or {}
    c = {"build": cs.get("buildingConstructionCost"), "hireUntrained": wf.get("untrainedWorkerCost"),
         "hireTrained": wf.get("trainedWorkerCost"), "train": wf.get("trainingCostPerWorker")}
    return {k: v for k, v in c.items() if v is not None}


def vehicle_capacity(gs):
    """One vehicle's load, in the unit food is reported in (None if the fleet is empty). A transfer
    larger than one load is split across several vehicles."""
    caps = [v.get("maxCapacity") for v in (gs.get("mapState") or {}).get("vehicles") or [] if v.get("maxCapacity")]
    return max(caps) if caps else None


def _available(facs, actions, gs=None):
    """What can be done this turn, from the enumerated actions (so it never contradicts them).
    needStaff is every built facility still short of workers, by exact name — the valid staff
    targets; staffNow is the subset staffable from the current free pool.

    With `gs`, staffNow follows the executor's own rule (cora.actions.staff_plan: the WHOLE
    requirement, from the free trained/untrained pool) and shows that full need. The game also
    enumerates partial assignments, which the executor refuses; listing their size ("Casework
    Bravo:3" against a need of 4) taught the RL policy to call staff(count=3) into that refusal
    (minimal_v7 critic-replay run, step 40: ~2.7 refused staff calls a game)."""
    need_staff = {}
    for f in facs:
        if f.get("status") in ("NeedWorker", "InUse"):
            rem = (f.get("needWorkers") or 0) - (f.get("workers") or 0)
            if rem > 0 and f.get("name"):
                need_staff[f["name"]] = rem
    hire_kinds, train_max, build_sites, staff_now, transfers = set(), 0, set(), {}, set()
    for a in actions:
        t = a.get("action_type")
        if t == "worker":
            w = a.get("worker", {})
            kind = w.get("worker_action_type")
            if kind == "hire_untrained":
                hire_kinds.add("untrained")
            elif kind == "hire_trained":
                hire_kinds.add("trained")
            elif kind == "train_untrained":
                train_max = max(train_max, w.get("quantity", 0))
        elif t == "worker_assignment":
            asg = a.get("assignment", {})
            b = asg.get("building_name")
            if b is not None:
                staff_now[b] = max(staff_now.get(b, 0), asg.get("quantity", 0))
        elif t == "construction":
            sid = a.get("construction", {}).get("site_id")
            if sid is not None:
                build_sites.add(sid)
        elif t == "resource_transfer":
            tr = a.get("transfer", {})
            transfers.add((tr.get("resource_type"), tr.get("source_facility"), tr.get("destination_facility")))
    if gs is not None:
        from cora.actions import staff_plan, staffing_need
        wf = gs.get("workforceState") or {}
        free_tr, free_un = wf.get("freeTrainedWorkers", 0) or 0, wf.get("freeUntrainedWorkers", 0) or 0
        staff_now = {f["facilityName"]: staffing_need(f)
                     for f in (gs.get("mapState") or {}).get("facilities", [])
                     if f.get("facilityName") and staffing_need(f) > 0
                     and staff_plan(f, free_tr, free_un) is not None}
    return {"hire": sorted(hire_kinds), "trainUntrainedMax": train_max, "needStaff": need_staff,
            "staffNow": staff_now, "buildSites": sorted(build_sites),
            "transfers": [{"resource": r, "from": s, "to": d}
                          for (r, s, d) in sorted(transfers, key=lambda x: tuple(map(str, x)))]}


# ── officer extras (GUI officers) ───────────────────────────────────────────
# Added after Talos session 1bb785d1, where the officers' observation explained most of their
# mistakes: relocations named by GameObject name, no timing for anything pending, no locations,
# the motel's daily total but not its rate, no daily report. Each line renders only when its
# data is present.

def _display_names(gs):
    """GameObject name ("Shelter_1") -> display name ("Shelter Bravo")."""
    out = {}
    for f in (gs.get("mapState") or {}).get("facilities") or []:
        bt, sid, nm = f.get("buildingType"), f.get("originalSiteId"), f.get("facilityName")
        if f.get("facilityType") == "Building" and bt and sid is not None and nm:
            out[f"{bt}_{sid}"] = nm
    return out


def _pos(p):
    try:
        return float(p["x"]), float(p["y"])
    except (TypeError, KeyError, ValueError):
        return None


def _add_officer_extras(obs, gs):
    obs["officer"] = True
    names = _display_names(gs)
    for w in obs.get("walking") or []:
        for k in ("to", "from"):
            if w.get(k) in names:
                w[k] = names[w[k]]
    facs = (gs.get("mapState") or {}).get("facilities") or []
    # People already on their way to each facility: the game's figure (reserved deliveries + walking),
    # or the walking list on builds that do not export it. Folded into one "incoming" line.
    incoming = {}
    if any("incomingPopulation" in f for f in facs):
        for f in facs:
            if (f.get("incomingPopulation") or 0) > 0:
                incoming[f.get("facilityName")] = f["incomingPopulation"]
    else:
        for w in obs.get("walking") or []:
            incoming[w.get("to")] = incoming.get(w.get("to"), 0) + (w.get("n") or 0)
    if incoming:
        pop = {f.get("facilityName"): (f.get("currentPopulation"), f.get("populationCapacity")) for f in facs}
        walks = {}
        for w in obs.get("walking") or []:
            walks.setdefault(w.get("to"), []).append(w)
        obs["incoming"] = [{"name": n, "n": q, "pop": pop.get(n, (None, None))[0],
                            "cap": pop.get(n, (None, None))[1], "walks": walks.get(n, [])}
                           for n, q in incoming.items()]
        obs.pop("walking", None)
    # Where people can be relocated to right now, by the game's own rule
    # (ClientRelocationHandler.GetDestinationsSorted): a shelter only while InUse (fully staffed),
    # the motel always; free = capacity - population - people already on their way. The facility
    # rows' pop/cap alone overstated room (playtest 2026-10-07: "Only N of N clients could be
    # placed" on shelters that read as half empty).
    lodging = []
    for f in facs:
        if f.get("buildingType") not in ("Shelter", "Motel"):
            continue
        room = max(0, (f.get("populationCapacity") or 0) - (f.get("currentPopulation") or 0)
                   - (f.get("incomingPopulation") or 0))
        status = f.get("buildingStatus")
        accepting = f.get("buildingType") == "Motel" or status == "InUse"
        lodging.append({"name": names.get(f.get("facilityName"), f.get("facilityName")), "free": room,
                        "accepting": accepting, "status": status})
    if lodging:
        obs["lodging"] = lodging
    if gs.get("pendingEffects"):
        obs["pending"] = gs["pendingEffects"]
    # Food already on the road (vehicles), by destination: part of "already on the way".
    transit = {}
    for d in (gs.get("logistics") or {}).get("activeDeliveries") or []:
        if "food" in str(d.get("cargoType", "")).lower():
            dest = names.get(d.get("destination"), d.get("destination"))
            transit[dest] = transit.get(dest, 0) + (d.get("quantity") or 0)
    if transit:
        obs["foodInTransit"] = transit
    rm = gs.get("rewardMetrics") or {}
    if rm.get("scoreAvailable"):
        obs["scoreParts"] = {k: rm.get(k) for k in ("sFood", "sLodging", "sWorkerUse", "sWaste", "sCasework",
                                                     "cFood", "cLodging", "cWorker", "cCasework", "liveSatisfaction",
                                                     "liveEfficiency")}
    # Distance from every open site to every landmark (each community and the motel).
    landmarks = [(f.get("facilityName"), _pos(f.get("position"))) for f in facs
                 if str(f.get("buildingType", "")).lower() in ("community", "motel") and _pos(f.get("position"))]
    if landmarks:
        dist = lambda a, b: round(((a[0] - b[0]) ** 2 + (a[1] - b[1]) ** 2) ** 0.5, 1)
        rows = []
        for s in (gs.get("constructionState") or {}).get("availableSites") or []:
            p = _pos(s.get("position"))
            if p and s.get("isAvailable", True):
                rows.append((s.get("siteId"), [(n, dist(p, q)) for n, q in landmarks]))
        if rows:
            obs["siteDistances"] = sorted(rows, key=lambda t: (t[0] is None, t[0]))
    # Officers took a kitchen's stock for its daily output, or the reverse (2026-11-24 interview).
    kcap = next(((f.get("resources") or {}).get("foodPacksCapacity") for f in facs
                 if f.get("buildingType") == "Kitchen" and (f.get("resources") or {}).get("foodPacksCapacity")),
                None)
    if kcap:
        obs["kitchenRefill"] = kcap
    if gs.get("motelCostPerPersonPerDay") and any("motel" in str(f.get("buildingType", "")).lower() for f in facs):
        obs["motelPerPersonPerDay"] = int(gs["motelCostPerPersonPerDay"])
        obs["motelGuests"] = sum(f.get("currentPopulation") or 0 for f in facs
                                 if "motel" in str(f.get("buildingType", "")).lower())
    # Fix 6: the last round a task can be answered, as a day and round. Officers misread
    # "N left" by one round either way (47-50% right in the 2026-11-24 interview, 100% with this).
    si = gs.get("sessionInfo") or {}
    day, rnd, per_day = si.get("currentDay"), si.get("currentRound"), si.get("roundsPerDay") or 4
    if isinstance(day, int) and isinstance(rnd, int):
        for t in obs.get("tasks") or []:
            left = t.get("roundsLeft")
            if isinstance(left, int) and left > 0:
                last = (day - 1) * per_day + rnd + left - 1       # currentRound is 0-based
                t["answerBy"] = ("this round, last chance" if left == 1
                                 else f"Day {last // per_day + 1} round {last % per_day + 1}")
    if gs.get("dailyReports"):
        obs["dailyReports"] = gs["dailyReports"]
    clock = _clock_line(gs)
    if clock:
        obs["clock"] = clock
    # The task's own description carries the headcount ("100 clients from Community Amherst
    # requested relocation"), which the task line never showed: an officer told the Director
    # "1,200 people need housing" from the community populations instead.
    # Only descriptions that carry a number: the rest restate the title (prompt size is latency).
    for t in obs.get("tasks") or []:
        if t.get("desc") and any(c.isdigit() for c in t["desc"]):
            t["note"] = t["desc"]


def _clock_line(gs):
    """Where the game is in time, and the two rules officers got wrong in the 2026-10-30 playtest:
    Day 1 is one planning turn whose Proceed runs all four of its rounds (an officer read
    "roundsLeft 32" as "already in round 2 of day 1, 3 rounds left"), and the budget may go
    below $0 ("a $2,000 build is out of reach" at -$500). Officer view only."""
    si = gs.get("sessionInfo") or {}
    day, rnd, final, per_day = (si.get("currentDay"), si.get("currentRound"), si.get("finalDay"),
                                si.get("roundsPerDay"))
    if None in (day, rnd, final) or not per_day:
        return None
    if day == 1:
        turns = 1 + (final - 1) * per_day
        when = (f"time: Day 1 planning turn. The Director's first Proceed runs ALL {per_day} of "
                f"Day 1's rounds at once (construction advances, no decisions in between); from "
                f"Day 2 each Proceed advances one round.")
    else:
        turns = (final - day) * per_day + (per_day - rnd)
        when = f"time: Day {day}, round {rnd + 1} of {per_day}; each Proceed advances one round."
    return (f"{when} Decision turns left, this one included: {turns} (the game ends after Day "
            f"{final}). Spending is never blocked by the budget: it may go below $0.")


# ── rendering ───────────────────────────────────────────────────────────────

def render(obs: dict, prev: dict | None = None) -> str:
    """The observation as the compact text block a model reads. With `prev`, the facilities table
    shows only what changed since that observation (+new ~changed -removed); everything actionable
    stays in full. Officer extras, when present, follow the main block."""
    if obs.get("textState") is False:          # ObsConfig.text_state off: the screenshot carries the rest
        return "\n".join(_last_turn_lines(obs) + [_workers_line(obs)] + _task_lines(obs))
    facilities = render_facilities_delta(obs, prev) if prev else _facility_lines(obs)
    text = "\n".join(_last_turn_lines(obs) + _scalar_lines(obs) + facilities + _map_lines(obs)
                     + _task_lines(obs) + _available_lines(obs))
    extras = _officer_extra_lines(obs)
    if text and extras:
        text += "\n" + "\n".join(extras)
    return text


def render_scalars(obs) -> str:
    return "\n".join(_scalar_lines(obs))


def render_facilities(obs) -> str:
    return "\n".join(_facility_lines(obs))


def render_tasks(obs) -> str:
    return "\n".join(_task_lines(obs, full=True))


def render_available(obs) -> str:
    return "\n".join(_available_lines(obs))


def _num0(d, key):
    """A numeric field, with a present-but-null value shown as 0 (not "None")."""
    v = d.get(key)
    return 0 if v is None else v


def _scalar_lines(obs):
    g = obs.get
    when = (f"day {g('day')} round {g('round')} of {g('roundsPerDay')}" if g("round") is not None
            else f"day {g('day')}")
    L = [f"{when} | budget {g('budget')} | satisfaction {g('satisfaction')} | roundsLeft {g('roundsLeft')}"
         + (f" | motelDailyCost {obs['motelDailyCost']}" if obs.get("motelDailyCost") else "")]
    if obs.get("clock"):
        L.append(obs["clock"])
    w = obs.get("workers", {})
    if obs.get("officer"):
        # Plain words for the GUI officers: they quoted the field names to the Director ("3
        # untrained idle (freeUntrained 3, freeTrained 0, inTraining 0)", 2026-11-16 playtest).
        L.append(f"workers: {_num0(w, 'freeTrained')} trained and {_num0(w, 'freeUntrained')} untrained free "
                 f"(free units: {2 * _num0(w, 'freeTrained') + _num0(w, 'freeUntrained')}); "
                 f"{_num0(w, 'arrivingTrained')} trained and {_num0(w, 'arrivingUntrained')} untrained "
                 f"hired, not yet arrived; {_num0(w, 'working')} working; {_num0(w, 'inTraining')} in training"
                 " (workers in training count as in use, not idle)")
    else:
        L.append(_workers_line(obs))
    lg = obs.get("logistics", {}) or {}
    cap = lg.get("vehicleCapacity")
    L.append(f"logistics: vehiclesFree {_num0(lg, 'vehiclesFree')}" + (f" vehicleLoad {cap}" if cap else ""))
    walking = obs.get("walking") or []
    if walking:
        L.append("walking: " + "; ".join(f"{w.get('n')} {w.get('from')}->{w.get('to')} in {w.get('rounds')}r"
                                          for w in walking))
    for label in ("spend", "costs"):
        c = obs.get(label) or {}
        if obs.get("officer") and label == "costs" and c:
            # Officers read "hireUntrained 300" as per round or per unit (2026-11-24 interview).
            L.append(f"costs: build a facility ${c.get('build', 0):,}; hire an untrained worker "
                     f"${c.get('hireUntrained', 0):,}; hire a trained worker ${c.get('hireTrained', 0):,}; "
                     f"train one untrained worker ${c.get('train', 0):,}")
            continue
        body = " ".join(f"{k} {v}" for k, v in c.items())
        if body:
            L.append(f"{label}: {body}")
    return L


def _workers_line(obs):
    w = obs.get("workers", {})
    return (f"workers: freeTrained {_num0(w, 'freeTrained')} freeUntrained {_num0(w, 'freeUntrained')} "
            f"arrivingTrained {_num0(w, 'arrivingTrained')} arrivingUntrained {_num0(w, 'arrivingUntrained')} "
            f"working {_num0(w, 'working')} inTraining {_num0(w, 'inTraining')}")


_FACILITY_LEGEND = "[name type status workers/need food pop/cap site; pop+N = N more already on their way]"
# Officers said a building "needs 4 workers" when 2 trained workers fill it: the column counts units.
_OFFICER_FACILITY_LEGEND = ("[name type status units/needUnits food pop/cap site; workforce units: trained "
                            "worker = 2, untrained = 1; pop+N = N more already on their way]")


def _legend(obs):
    return _OFFICER_FACILITY_LEGEND if obs.get("officer") else _FACILITY_LEGEND


def _facility_row(f):
    site = f.get("site")
    # Human view: a kitchen's food reads meals/capacity (it holds no people), and food already on
    # its way is shown as the facility panel shows it.
    food = f"{f.get('food', 0)}/{f['foodCap']}" if f.get("foodCap") else f"{f.get('food', 0)}"
    extra = "".join([f" ({f['foodScheduled']} meals scheduled out)" if f.get("foodScheduled") else "",
                     f" ({f['foodIncoming']} meals on the way)" if f.get("foodIncoming") else ""])
    return (f"{f.get('name')} {f.get('type')} {f.get('status') or 'Passive'} "
            f"{f.get('workers', 0)}/{f.get('needWorkers', 0)} {food} "
            f"{f.get('pop', 0)}{'+' + str(f['incoming']) if f.get('incoming') else ''}/{f.get('cap', 0)} "
            f"{'-' if site is None or site < 0 else site}{extra}")


def _facility_lines(obs):
    facs = obs.get("facilities", [])
    if not facs:
        return []
    return [f"facilities {_legend(obs)}:"] + ["  " + _facility_row(f) for f in facs]


def _facility_state(f):
    return (f.get("status"), f.get("workers", 0), f.get("needWorkers", 0),
            f.get("food", 0), f.get("pop", 0), f.get("cap", 0), f.get("incoming", 0),
            f.get("foodScheduled", 0), f.get("foodIncoming", 0))


def _map_lines(obs):
    m = obs.get("map")
    if not m:
        return []
    return [_MAP_KEY + ":"] + ["  " + r for r in m["rows"]] + ["  key: " + ", ".join(m["key"])]


def _last_turn_lines(obs):
    """Whether last turn's actions went through, as the Director sees each click land or not."""
    calls = obs.get("lastTurn")
    if calls is None:
        return []
    if not calls:
        return ["last turn: no actions"]
    out = []
    for c in calls:
        what = c.get("summary") or f"{c.get('tool')} {json.dumps(c.get('args') or {}, separators=(',', ':'))}"
        out.append(f"{what}: " + ("done" if c.get("status") == "executed"
                                  else f"NOT done ({c.get('reason') or c.get('status')})"))
    return ["last turn: " + "; ".join(out)]


def render_facilities_delta(obs, prev):
    facs = obs.get("facilities", []) or []
    prev_by = {f.get("name"): f for f in (prev.get("facilities", []) or [])}
    names = {f.get("name") for f in facs}
    rows = []
    for f in facs:
        pf = prev_by.get(f.get("name"))
        if pf is None:
            rows.append("  + " + _facility_row(f))
        elif _facility_state(f) != _facility_state(pf):
            rows.append("  ~ " + _facility_row(f))
    rows += [f"  - {n}" for n in prev_by if n not in names]
    return ([f"facilities Δ (vs last turn; unchanged omitted; +new ~changed -removed) {_legend(obs)}:"]
            + (rows or ["  (no change)"]))


def _impact_words(kind, value):
    """One choice impact as an officer reads it: a Budget impact is a price or an income."""
    if str(kind).lower() == "budget" and isinstance(value, (int, float)):
        amount = f"${abs(value):,.0f}"
        return f"costs {amount}" if value < 0 else f"adds {amount} to the budget" if value > 0 else "free"
    return f"{kind} {value}"


def _task_lines(obs, full=False):
    """With officer ownership marked, another officer's task is one line unless `full` (the
    get_tasks read tool): 73% of the tasks an officer saw were others', 42% of its turn state."""
    tasks = obs.get("tasks", [])
    if not tasks:
        return ["tasks: (none)"]          # an absent block reads as missing information
    L = ['tasks [id type "title" affects (last round to answer)]:' if obs.get("officer")
         else 'tasks [id type "title" affects (roundsLeft)]:']
    when = lambda t: (f"answer by: {t['answerBy']}" if t.get("answerBy") else f"{t.get('roundsLeft')} left")
    others = []
    for t in tasks:
        if t.get("mine") is False and not full:
            others.append(t)
            continue
        # The officer's own task in its last round is flagged: tasks ran out while officers
        # held them for the Director's word (2026-10-30 playtest).
        expiring = ", expires this round" if t.get("mine") and t.get("roundsLeft") == 0 \
            and not t.get("infoOnly") else ""
        L.append(f"  [{t.get('token') or task_token(t)}] {t.get('type')} \"{t.get('title')}\" "
                 f"{t.get('affects', '')} ({when(t)}{'' if t.get('answerBy') else expiring})"
                 + (f" — answered by {t['owner']}" if t.get("owner") and not t.get("infoOnly") else ""))
        if t.get("desc") and obs.get("humanView"):
            L.append(f"    {t['desc']}")
        for msg in t.get("messages") or []:
            L.append("    " + " ".join(msg.split()))
        if t.get("infoOnly"):
            L.append("    information only: no options, nothing to answer; it clears on its own")
        if t.get("repeat"):
            L.append("    NEW request, still open: you answered an earlier one like it, not this one")
        if t.get("note"):
            L.append(f"    {t['note']}")
        for ch in t.get("choices", []):
            imp = ch.get("impacts")
            imps = (" — " + "; ".join(ch["impactWords"])) if ch.get("impactWords") \
                else (" " + " ".join(f"[{k} {v}]" for k, v in imp.items())) if imp else ""
            na = f" — UNAVAILABLE now: {ch['unavailable']}" if ch.get("unavailable") else ""
            screen = f" (option {ch['screen']} on screen)" if ch.get("screen") else ""
            L.append(f"    {ch.get('choiceId')}{screen}: {ch.get('text')}{imps}{na}")
    if others:
        L.append("  other officers' tasks (get_tasks shows their options):")
        L += [f"  [{t.get('token') or task_token(t)}] \"{t.get('title')}\" ({when(t)})"
              + (f", {t['size']} {'meals' if 'food' in str(t.get('title')).lower() else 'people'}"
                 if t.get("size") else "")
              + f" — {t['owner']}" for t in others]
    return L


def _available_lines(obs):
    av = obs.get("available", {})
    if not av:
        return []
    L = ["available:"]
    hire = ",".join(av["hire"]) if av.get("hire") else "UNAVAILABLE"
    L.append(f"  hire: {hire} | trainUntrainedMax {av.get('trainUntrainedMax', 0)}")
    ns = av.get("needStaff")
    if ns is not None:
        L.append("  needStaff: " + (" ".join(f"{k}:{v}" for k, v in ns.items()) or "(none)"))
    sn = av.get("staffNow", {})
    L.append("  staffNow: " + (" ".join(f"{k}:{v}" for k, v in sn.items()) or "(none)"))
    bs = av.get("buildSites", [])
    L.append("  buildSites: " + (",".join(str(x) for x in bs) if bs else "(none)"))
    tr = av.get("transfers", [])
    if tr:
        byres = {}
        for e in tr:
            d = byres.setdefault(e.get("resource"), (set(), set()))
            d[0].add(e.get("from")); d[1].add(e.get("to"))
        L.append("  transfers:")
        for res, (frm, to) in byres.items():
            L.append(f"    {res} from[{','.join(sorted(frm))}] to[{','.join(sorted(to))}]")
    return L


def _officer_extra_lines(obs):
    L = []
    if obs.get("incoming"):
        parts = []
        for i in obs["incoming"]:
            src = ", ".join(f"{w.get('n')} walking from {w.get('from')} in {w.get('rounds')}r"
                            for w in i.get("walks") or [])
            walked = sum((w.get("n") or 0) for w in i.get("walks") or [])
            if i["n"] > walked:
                src = (src + ", " if src else "") + f"{i['n'] - walked} by vehicle"
            room = (f"; now {i['pop']}/{i['cap']}, {max(0, i['cap'] - i['pop'] - i['n'])} free"
                    if i.get("pop") is not None and i.get("cap") else "")
            parts.append(f"{i['name']} +{i['n']} ({src}{room})")
        L.append("incoming (counted against free space): " + "; ".join(parts))
    if obs.get("lodging"):
        open_ = [f"{l['name']} {l['free']} free" for l in obs["lodging"] if l["accepting"]]
        closed = [f"{l['name']} ({l['status'] or 'not ready'})" for l in obs["lodging"] if not l["accepting"]]
        line = "room to relocate people into now: " + ("; ".join(open_) if open_ else "none")
        if closed:
            line += " | not taking people until fully staffed: " + ", ".join(closed)
        L.append(line + " (a relocation needs room for everyone it sends; a flooded route can still block a walk;"
                 " each relocation request moves only the number of people it names, not the whole community)")
    if obs.get("pending"):
        # Identical effects (same kind and timing) are grouped into one line.
        grouped, order = {}, []
        for p in obs["pending"]:
            key = (p.get("kind"), p.get("roundsRemaining"), p.get("daysRemaining"),
                   p.get("description") if p.get("kind") != "construction" else None)
            if key not in grouped:
                grouped[key] = dict(p, _targets=[]); order.append(key)
            elif p.get("kind") in ("workers_arriving", "training"):
                grouped[key]["quantity"] = (grouped[key].get("quantity") or 0) + (p.get("quantity") or 0)
            elif p.get("kind") == "funding":
                grouped[key]["amount"] = (grouped[key].get("amount") or 0) + (p.get("amount") or 0)
            grouped[key]["_targets"].append(p.get("target"))
        parts = []
        for p in (grouped[k] for k in order):
            r, d = p.get("roundsRemaining", -1), p.get("daysRemaining", -1)
            day = obs.get("day")
            when = ("this round" if r == 0 else f"in {r}r") if r is not None and r >= 0 else \
                   ("later today" if d == 0 else
                    f"at the start of day {day + d}" if isinstance(day, int) else f"in {d}d") \
                   if d is not None and d >= 0 else ""
            k = p.get("kind")
            if k == "funding":
                parts.append(f"+${p.get('amount', 0):,} funding {when} ({p.get('description') or 'approved'})")
            elif k == "workers_arriving":
                parts.append(f"{p.get('quantity')} {str(p.get('description') or '').lower()} workers arrive {when}")
            elif k == "training":
                parts.append(f"{p.get('quantity')} workers finish training {when}")
            elif k == "construction":
                names = [t for t in p.get("_targets") or [p.get("target")] if t]
                parts.append(f"{', '.join(names)} finish{'es' if len(names) == 1 else ''} construction {when}")
        for dest, q in (obs.get("foodInTransit") or {}).items():
            parts.append(f"{q} food on the road to {dest}")
        if parts:
            L.append("already on the way (approved or requested earlier; these are NOT open tasks, "
                     "do not request or fund them again): " + "; ".join(parts))
    elif obs.get("foodInTransit"):
        L.append("already on the way (requested earlier; NOT open tasks): " + "; ".join(
            f"{q} food on the road to {d}" for d, q in obs["foodInTransit"].items()))
    if obs.get("siteDistances"):
        L.append("open sites by map distance (closest first): " + "; ".join(
            f"{site_label(sid)}: " + " ".join(f"{n.replace('Community ', '')} {round(d)}" for n, d in sorted(ds, key=lambda x: x[1]))
            for sid, ds in obs["siteDistances"]))
    if obs.get("motelPerPersonPerDay"):
        d = obs["motelPerPersonPerDay"]
        g = obs.get("motelGuests") or 0
        L.append(f"motel: ${d / 4:g} per guest per round; now {g} guests = ${g * d / 4:,.0f} this round, "
                 f"${g * d:,.0f} a day" if g else
                 f"motel: ${d} per person per day, billed every round (${d / 4:g} per person per round)")
    sp = obs.get("scoreParts")
    if sp:
        f2 = lambda v: f"{round((v or 0) * 100)}%"
        sat = {"food": sp.get("sFood"), "lodging": sp.get("sLodging"), "workers in use": sp.get("sWorkerUse"),
               "waste": sp.get("sWaste"), "casework": sp.get("sCasework")}
        eff = {"food": sp.get("cFood"), "lodging": sp.get("cLodging"), "workers": sp.get("cWorker"),
               "casework": sp.get("cCasework")}
        L.append(f"score so far: satisfaction {round(sp.get('liveSatisfaction') or 0)} + efficiency "
                 f"{round(sp.get('liveEfficiency') or 0)} (out of 1000 each). Satisfaction parts, as % of full marks, "
                 f"each a fifth of satisfaction: " + ", ".join(f"{k} {f2(v)}" for k, v in sat.items())
                 + "; cost-efficiency parts, as % of full marks, each a quarter of efficiency: "
                 + ", ".join(f"{k} {f2(v)}" for k, v in eff.items()) + ".")
    for r in (obs.get("dailyReports") or [])[-2:]:
        sc = r.get("satisfactionChange") or 0
        eaten = (f" needed {r.get('foodNeeded')} eaten {r.get('foodConsumed')}"
                 if r.get("foodConsumed") is not None and "foodNeeded" in r else "")
        L.append(
            f"day {r.get('day')} report: tasks {r.get('completedTasks')}/{r.get('totalTasks')} done, "
            f"{r.get('expiredTasks')} expired; food made {r.get('foodProduced')} delivered "
            f"{r.get('foodDelivered')}{eaten} wasted {r.get('foodWasted')} (all food left at day's end, "
            f"kitchens included); shelter occupancy "
            f"{round(r.get('shelterOccupancyRate') or 0)}%; idle workers {r.get('idleWorkers')}; "
            f"budget {int(r.get('startingBudget') or 0)} -> {int(r.get('endingBudget') or 0)} "
            f"(spent {int(r.get('budgetSpent') or 0)}, received {int(r.get('budgetReceived') or 0)}); "
            f"satisfaction {'+' if sc >= 0 else ''}{round(sc, 1)}")
    if obs.get("kitchenRefill"):
        L.append(f"kitchens: each fully staffed kitchen is refilled to {obs['kitchenRefill']} meals "
                 "at the start of every day")
    return L


# ── the GUI officers' read tools ────────────────────────────────────────────

# Unavailable choices are marked: without it officers picked choices Unity had already greyed
# out ("All routes to the motel are blocked by flooding"), ~30 rejections in the 2026-10-30 playtest.
# The casework fit is marked too: unmarked, officers recommended casework sends the game then
# refused for room ("option 1 sends them to Casework Alpha", 31 clients, 23 free: 2026-11-16
# playtests A and C).
OFFICER = ObsConfig(officer_extras=True, mark_unavailable_choices=True)

_EMPTY = {"all": "(no observation available)", "facilities": "(no facilities built yet)",
          "workforce": "(no workforce data)", "tasks": "(no active tasks)",
          "logistics": "(no logistics/affordances available)"}


def officer_text(game_state: dict, section: str = "all", actions: list | None = None) -> str:
    """What an officer's read tool returns: the whole observation (`all`, read_state) or one slice
    of it (`facilities`, `workforce`, `tasks`, `logistics`). `logistics` is the available block and
    needs the turn's enumerated actions."""
    if section == "logistics":
        text = render_available(observe(game_state, actions or []))
    else:
        obs = observe(game_state, None, OFFICER)
        text = {"all": render, "facilities": render_facilities, "workforce": render_scalars,
                "tasks": render_tasks}[section](obs)
    return text or _EMPTY[section]


# ── task identity ───────────────────────────────────────────────────────────

def _squeeze(s: str) -> str:
    return "".join(c for c in s if c.isalnum()) or "X"


def _short_affects(a: str) -> str:
    """Compact facility suffix for a token: Community Trinity -> CTRINITY, Shelter_0 -> S0."""
    if not a:
        return "X"
    a = " ".join("".join(c for c in a.strip() if c.isalnum() or c.isspace()).split())
    up = a.upper()
    if up == "MOTEL":
        return "MOTEL"
    if up == "MAINTENANCE":
        return "MAINT"
    for prefix, short in (("COMMUNITY", "C"), ("SHELTER", "S"), ("KITCHEN", "K"), ("CASEWORKSITE", "CS")):
        if up.startswith(prefix):
            tail = a[len(prefix):].lstrip("_")
            if prefix == "COMMUNITY":
                return _squeeze(f"C{tail.upper()}")
            return _squeeze(f"{short}{tail.upper()}") if tail else short
    if up.startswith("CASEWORK"):
        return "CASE"
    return _squeeze(up)


_TITLE_TOKENS = (                    # (title fragment, token or token prefix + facility suffix)
    ("daily budget", "BUDGET_DAILY"), ("emergency budget", "BUDGET_EMERGENCY"),
    ("storm funding", "FUND_STORM"), ("training recommendation", "TRAIN_REC"),
    ("worker shortage", "WORKER_ADVICE"), ("workforce optimization", "ALERT_WORKFORCE"),
    ("flood alert", "ALERT_FLOOD"),
    ("follow-up food request", "FOODF_*"), ("food request", "FOOD_*"),
    ("population relocation", "RELOC_*"), ("relocation request", "RELOC_*"),
    ("community emergency evacuation", "EVAC_*"), ("flood damage evacuation", "EVAC_*"),
    ("flood damage relocation", "FLOODRELOC_*"), ("casework request", "CASEWORK_*"),
    ("vehicle repair", "REPAIR_VEHICLE"), ("shelter flood damage", "FLOOD_*"),
    ("start of day report", "REPORT_DAY"),
)


def task_token(t: dict) -> str:
    """A task's stable id: the same task keeps the same id across turns (BUDGET_DAILY, FOOD_CTRINITY),
    unlike the game's integer taskId. Unknown titles fall back to TASK_<taskId>. Accepts the
    observation shape (title/affects) or the raw shape (taskTitle/affectedFacility)."""
    title = (t.get("title") or t.get("taskTitle") or "").lower()
    affects = t.get("affects") or t.get("affectedFacility") or ""
    for fragment, token in _TITLE_TOKENS:
        if fragment in title:
            return token[:-1] + _short_affects(affects) if token.endswith("*") else token
    return f"TASK_{t.get('taskId', 'X')}"


def task_tokens(tasks) -> dict:
    """taskId -> the id a model is shown for each active task: its task_token, except when several
    active tasks share one (the Motel sends a Casework Request per group of clients, so three can
    be open at once). Each of those gets its game task number appended, CASEWORK_MOTEL#41, so every
    active task can be named; resolve_task_ref accepts either form."""
    base = {t.get("taskId"): task_token(t) for t in tasks}
    n = Counter(base.values())
    return {tid: tok if n[tok] == 1 else f"{tok}#{tid}" for tid, tok in base.items()}


def resolve_task_ref(tasks, ref) -> int:
    """The taskId a model means by `ref`: a token shown by task_tokens (FOOD_CTRINITY or
    CASEWORK_MOTEL#41) or the game's task number. A bare token shared by several active tasks is
    an error naming them, never a guess. Raises ValueError."""
    raw = str(ref).strip().strip("[]")
    by_id = {int(t["taskId"]): t for t in tasks if t.get("taskId") is not None}
    try:
        tid = int(float(raw))
    except ValueError:
        tid = None
    if tid is None:
        base, _, num = raw.partition("#")
        if num.strip().isdigit():
            n = int(num)
            if n in by_id and task_token(by_id[n]).upper() == base.strip().upper():
                return n
        else:
            hits = [i for i, t in by_id.items() if task_token(t).upper() == raw.upper()]
            if len(hits) == 1:
                return hits[0]
            if hits:
                raise ValueError(f"{raw!r} names {len(hits)} active tasks; use one of "
                                 + ", ".join(f"{raw}#{i}" for i in sorted(hits)))
    elif tid in by_id:
        return tid
    raise ValueError(f"no active task {raw!r} this turn")


# Which officer owns a task. The game assigns this when it creates the task but does not export
# it, so it is reconstructed from the title; the names are the TaskOfficer enum values (the
# configs' talkinghead_endpoint).
def task_officer(t: dict) -> str:
    title = (t.get("title") or t.get("taskTitle") or "").lower()
    if "budget" in title or "funding" in title:
        return "ExternalRelationship"
    if "training" in title or "worker" in title or "workforce" in title:
        return "WorkforceService"
    if "food request" in title:
        return "FoodMassCare"
    if any(w in title for w in ("flood", "relocation", "evacuation", "casework", "repair", "road blockage")):
        return "LodgingMassCare"
    return "DisasterOfficer"


_OFFICER_GROUP = {"ExternalRelationship": "budget", "WorkforceService": "workforce", "FoodMassCare": "food",
                  "LodgingMassCare": "lodging", "DisasterOfficer": "disaster"}


def task_group(t: dict) -> str:
    """Coarse task group (budget / workforce / food / lodging / disaster) for config gating."""
    return _OFFICER_GROUP.get(task_officer(t), "disaster")


def user_message(obs, encoding="compact", prev=None) -> str:
    """The turn's user message for an observation, exactly as a model receives it: compact text
    (default), JSON, or delta (facilities diffed against `prev`). The benchmark, RL and the SFT
    export all build the message with this function."""
    if encoding == "delta":
        rendered = render(obs, prev=prev)
    elif encoding == "compact":
        rendered = render(obs)
    else:
        rendered = json.dumps(obs)
    return "State:\n" + rendered + "\n\nAct by calling the tools."
