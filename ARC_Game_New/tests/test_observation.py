"""The observation (cora.observation) on real game states captured from a seeded scripted game
(tests/fixtures/game_states.jsonl.gz: Day 1 through game over, with the turn's action lists)."""
import gzip
import json
import os

import pytest

from cora.observation import (ObsConfig, observe, officer_text, render, resolve_task_ref, task_group,
                              task_officer, task_token, task_tokens)

_FIXTURE = os.path.join(os.path.dirname(__file__), "fixtures", "game_states.jsonl.gz")
with gzip.open(_FIXTURE, "rt") as _f:
    STATES = [json.loads(line) for line in _f]


@pytest.mark.parametrize("row", STATES, ids=lambda r: f"step{r['step']}")
def test_render_is_complete_and_carries_live_numbers(row):
    gs, actions = row["game_state"], row["actions"]
    obs = observe(gs, actions)
    text = render(obs)
    assert text.startswith(f"day {gs['sessionInfo']['currentDay']} |")
    assert "available:" in text and "tasks" in text
    # prices come from the game state, never from Python
    assert obs["costs"]["build"] == gs["constructionState"]["buildingConstructionCost"]


def test_rounds_left_counts_simulated_rounds_from_the_game():
    start = observe(STATES[0]["game_state"])
    assert start["roundsLeft"] == 32           # Day 1 round 0 of an 8-day, 4-round game
    end = observe(STATES[-1]["game_state"])
    assert end["roundsLeft"] == 0


def test_rounds_left_omitted_when_build_does_not_export_the_horizon():
    gs = json.loads(json.dumps(STATES[0]["game_state"]))
    del gs["sessionInfo"]["roundsPerDay"]
    assert "roundsLeft" not in observe(gs)


def test_unavailable_choices_marked_only_when_configured():
    gs = json.loads(json.dumps(next(r for r in STATES if r["game_state"].get("allActiveTasks"))["game_state"]))
    gs["allActiveTasks"][0]["choices"][0].update(feasible=False, unavailableReason="No meals available")
    assert "UNAVAILABLE" not in render(observe(gs))
    assert "UNAVAILABLE now: No meals available" in render(observe(gs, config=ObsConfig(mark_unavailable_choices=True)))


def test_delta_render_reports_only_changed_facilities():
    a, b = observe(STATES[1]["game_state"]), observe(STATES[2]["game_state"])
    assert "facilities Δ" in render(b, prev=a)
    assert "(no change)" in render(a, prev=a)


def test_officer_sections():
    gs, actions = STATES[3]["game_state"], STATES[3]["actions"]
    assert officer_text(gs).startswith("day ")
    assert officer_text(gs, "facilities").startswith("facilities [")
    assert officer_text(gs, "workforce").startswith("day ")
    assert officer_text(gs, "logistics", actions).startswith("available:")


@pytest.mark.parametrize("title,affects,token,officer", [
    ("Daily Budget Allocation", "", "BUDGET_DAILY", "ExternalRelationship"),
    ("Community Trinity Food Request", "Community Trinity", "FOOD_CTRINITY", "FoodMassCare"),
    ("Population Relocation Request", "Community Amherst", "RELOC_CAMHERST", "LodgingMassCare"),
    ("Casework Request", "Shelter_0", "CASEWORK_S0", "LodgingMassCare"),
    ("Something New", "", "TASK_42", "DisasterOfficer"),
])
def test_task_identity(title, affects, token, officer):
    t = {"title": title, "affects": affects, "taskId": 42}
    assert task_token(t) == token
    assert task_officer(t) == officer
    assert task_group(t) in ("budget", "workforce", "food", "lodging", "disaster")


# The Motel sends a Casework Request per group of clients, so several share CASEWORK_MOTEL; local
# benchmark 2026-10-12 had up to 6 open at once and only the first could ever be answered.
_SHARED = [{"taskId": 41, "taskTitle": "Casework Request", "affectedFacility": "Motel"},
           {"taskId": 43, "taskTitle": "Casework Request", "affectedFacility": "Motel"},
           {"taskId": 44, "taskTitle": "Daily Budget Allocation", "affectedFacility": ""}]


def test_shared_tokens_get_the_task_number():
    assert task_tokens(_SHARED) == {41: "CASEWORK_MOTEL#41", 43: "CASEWORK_MOTEL#43", 44: "BUDGET_DAILY"}
    assert task_tokens(_SHARED[1:]) == {43: "CASEWORK_MOTEL", 44: "BUDGET_DAILY"}


def test_resolve_task_ref():
    assert resolve_task_ref(_SHARED, "CASEWORK_MOTEL#43") == 43
    assert resolve_task_ref(_SHARED, "[casework_motel#41]") == 41
    assert resolve_task_ref(_SHARED, "BUDGET_DAILY") == 44
    assert resolve_task_ref(_SHARED, 44) == 44
    assert resolve_task_ref(_SHARED[1:], "CASEWORK_MOTEL#43") == 43   # suffix still works once unique
    with pytest.raises(ValueError, match="CASEWORK_MOTEL#41, CASEWORK_MOTEL#43"):
        resolve_task_ref(_SHARED, "CASEWORK_MOTEL")                  # ambiguous: never a guess
    for bad in ("CASEWORK_MOTEL#44", "CASEWORK_MOTEL#99", "FOOD_MOTEL", 99):
        with pytest.raises(ValueError, match="no active task"):
            resolve_task_ref(_SHARED, bad)


def test_observation_shows_each_shared_task_by_its_own_id():
    gs = dict(STATES[3]["game_state"])
    gs["allActiveTasks"] = [dict(t, taskType="Advisory", choices=[]) for t in _SHARED]
    shown = [t["token"] for t in observe(gs)["tasks"]]
    assert shown == ["CASEWORK_MOTEL#41", "CASEWORK_MOTEL#43", "BUDGET_DAILY"]
    assert "[CASEWORK_MOTEL#43]" in render(observe(gs))


def test_people_on_their_way_are_shown_against_their_destination():
    """A walk names its destination as the facilities table does, and the destination's row shows
    who is already coming: Casework Alpha at 0/50 with 31 walking in has room for 19, not 50."""
    gs = {"mapState": {"facilities": [
              {"facilityName": "Casework Alpha", "buildingType": "CaseworkSite", "facilityType": "Building",
               "originalSiteId": 2, "buildingStatus": "InUse", "assignedWorkforce": 4, "requiredWorkforce": 4,
               "currentPopulation": 0, "populationCapacity": 50, "incomingPopulation": 31,
               "resources": {"foodPacks": 0}},
              {"facilityName": "Motel", "buildingType": "Motel", "facilityType": "Motel",
               "assignedWorkforce": 0, "requiredWorkforce": 0,
               "currentPopulation": 40, "populationCapacity": 3000, "resources": {"foodPacks": 0}}]},
          "logistics": {"pendingRelocations": [
              {"quantity": 31, "source": "Motel", "destination": "CaseworkSite_2", "roundsRemaining": 1}]}}
    obs = observe(gs)
    assert obs["walking"][0]["to"] == "Casework Alpha"
    text = render(obs)
    assert "Casework Alpha CaseworkSite InUse 4/4 0 0+31/50 2" in text
    assert "Motel Motel Passive 0/0 0 40/3000 -" in text            # no "+0" when nobody is coming


def test_casework_choices_marked_until_a_casework_site_is_in_use():
    gs = json.loads(json.dumps(STATES[3]["game_state"]))
    gs["allActiveTasks"] = [{"taskId": 41, "taskTitle": "Casework Request", "affectedFacility": "Motel",
                             "taskType": "Advisory", "choices": [
                                 {"choiceId": 1, "choiceText": "Send 29 clients to a casework site",
                                  "destinationCategory": "CaseworkSite", "triggersDelivery": True}]}]
    facs = gs["mapState"]["facilities"]
    facs[:] = [f for f in facs if f.get("buildingType") != "CaseworkSite"]
    cfg = ObsConfig(mark_unavailable_choices=True)
    assert "UNAVAILABLE now: no casework site is in use" in render(observe(gs, config=cfg))
    assert "UNAVAILABLE" not in render(observe(gs))                       # only when marking is on
    facs.append({"facilityName": "Casework Alpha", "buildingType": "CaseworkSite", "isOperational": False})
    assert "no casework site is in use" in render(observe(gs, config=cfg))  # built but not staffed
    facs[-1]["isOperational"] = True
    assert "UNAVAILABLE" not in render(observe(gs, config=cfg))


def test_human_view_shows_what_the_director_sees():
    """minimal_v8 (ObsConfig.human_parity) on the surrogate: the round, card text with the group size,
    the morning report, kitchen meals/capacity, the map, last turn's results, each option's price
    (2026-11-18); and no casework marks the Director's cards do not show."""
    from rl.cora_env import CoraEnv, CoraEnvConfig
    env = CoraEnv(CoraEnvConfig(backend="sim", seed=8570238, prompt="minimal_v8", obs_encoding="compact",
                                history=1, max_steps=40))
    env.reset()
    text, *_ = env.step([("build", {"type": "kitchen", "site_id": "2"}), ("build", {"type": "casework", "site_id": "99"})])
    obs = env.observation
    assert text.startswith("State:\nlast turn: build Kitchen at site 2: done; ")
    assert "NOT done (site 99 is not available" in text
    assert obs["round"] == 1 and "day 2 round 1 of 4 |" in text
    assert "100 clients from Community Charleston requested relocation." in text
    assert "Morning. " in text and "Today's focus:" in text
    assert "Kitchen Alpha Kitchen NeedWorker 0/4 0/200 " in text
    assert "map" not in obs and "map (north" not in text      # off by default since 2026-11-18
    from cora.observation import map_view
    view = map_view(env.game.game_state)
    assert len(view["rows"]) == env.game.game_state["mapState"]["mapGrid"]["height"]
    assert "A Kitchen Alpha" in view["key"]
    assert any("Budget" in (c.get("impacts") or {}) for t in obs["tasks"] for c in t["choices"])
    assert not any(c.get("unavailable", "").startswith("no casework site") for t in obs["tasks"]
                   for c in t["choices"])


def test_officer_state_reads_plainly_and_shows_casework_fit():
    """2026-11-16 GUI playtests. Officers quoted the worker field names to the Director
    ("freeUntrained 3, freeTrained 0, inTraining 0"); read shelter occupancy as 6167% (the game
    exports a percentage); advised closing an empty casework site while other officers' casework
    requests (one-line, no size) waited for room; and recommended casework sends the game then
    refused for room. The benchmark/RL render keeps its field names."""
    gs = {
        "workforceState": {"freeTrainedWorkers": 0, "freeUntrainedWorkers": 3,
                           "untrainedWorkersInTraining": 0},
        "mapState": {"facilities": [
            {"facilityName": "Casework Alpha", "buildingType": "CaseworkSite", "isOperational": True,
             "buildingStatus": "InUse", "assignedWorkforce": 4, "requiredWorkforce": 4,
             "currentPopulation": 2, "populationCapacity": 50, "incomingPopulation": 25,
             "resources": {"foodPacks": 0}}]},
        "allActiveTasks": [
            {"taskId": 7, "taskTitle": "Casework Request", "affectedFacility": "Shelter_3",
             "taskType": "Advisory", "roundsRemaining": 2, "_owner": "Lodging", "_mine": False,
             "choices": [{"choiceId": 1, "choiceText": "Send 30 clients to a casework site",
                          "destinationCategory": "CaseworkSite", "deliveryQuantity": 30,
                          "triggersDelivery": True, "feasible": True}]}],
        "dailyReports": [{"day": 4, "shelterOccupancyRate": 61.67}],
    }
    text = officer_text(gs)
    assert "workers: 0 trained and 3 untrained free (free units: 3)" in text, text
    assert "freeUntrained" not in text and "inTraining" not in text
    assert "shelter occupancy 62%" in text
    assert '"Casework Request" (2 left), 30 people — Lodging' in text
    gs["allActiveTasks"][0]["_mine"] = True
    assert "UNAVAILABLE now: no casework site has room for all 30" in officer_text(gs, "tasks")
    from router.common import _enumerate_task_choices    # the officer's action menu agrees
    row = _enumerate_task_choices(gs)[0]["task_choice"]
    assert row["unavailable"].startswith("no casework site has room for all 30"), row
    assert "workers: freeTrained 0 freeUntrained 3" in render(observe(gs))


def test_map_and_morning_report_switches():
    """2026-11-18 ablations: --obs text_map=on|off and morning_report=on|off beat the pack, and the
    prompt describes only what the observation carries."""
    from rl.cora_env import CoraEnv, CoraEnvConfig
    from cora import prompts as P
    def run(**ov):
        env = CoraEnv(CoraEnvConfig(backend="sim", seed=8570238, prompt="minimal_v8", obs_encoding="compact",
                                    history=1, max_steps=40, obs_overrides=ov))
        env.reset()
        text, *_ = env.step([])
        return env, text
    env, text = run(text_map=True, morning_report=True)
    assert "map (north" in text and "Morning. " in text
    assert env.prompt_sha == "449146937d75"                       # the v8 text as first benchmarked
    env, text = run(text_map=False, morning_report=False)
    assert "map (north" not in text and "Morning. " not in text and "Morning Report" in text
    assert "`map` block" not in env.system_prompt and "morning report gives" not in env.system_prompt
    env, text = run(text_state=False)                             # image arm R2: tasks + workers only
    assert "workers: freeTrained" in text and "tasks" in text
    assert "| budget " not in text and "facilities" not in text and "available:" not in text
    assert "THE STATE TEXT lists only" in env.system_prompt
    try:
        run(no_such_setting=True)
        raise AssertionError("unknown setting accepted")
    except ValueError:
        pass
