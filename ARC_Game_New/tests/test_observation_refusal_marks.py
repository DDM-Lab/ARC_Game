"""The observation must not advertise moves the executor refuses.

Two gaps the RL rollouts exposed (minimal_v7 critic-replay run, step 40, ~91 refused calls a game):
  * a casework choice was shown as available when no casework site had room for the whole group
    (~50 refused a game);
  * `available.staffNow` listed a building with a PARTIAL count ("Casework Bravo:3" for a need of
    4); the executor only staffs fully, so staff(count=3) was refused (~2.7 a game).
"""
import collections

import pytest

from cora.observation import _casework_room, choice_unavailable, observe, ObsConfig


def _site(name, pop=0, cap=50, incoming=0, operational=True):
    return {"facilityName": name, "buildingType": "CaseworkSite", "isOperational": operational,
            "currentPopulation": pop, "populationCapacity": cap, "incomingPopulation": incoming}


CW = {"choiceId": 1, "destinationCategory": "CaseworkSite", "deliveryQuantity": 24, "feasible": True}


def test_casework_room_is_the_most_free_at_one_site():
    gs = {"mapState": {"facilities": [_site("A", pop=36), _site("B", incoming=46), _site("C", operational=False)]}}
    assert _casework_room(gs) == 14                       # A: 50-36; B: 50-46; C not operational
    assert _casework_room({"mapState": {"facilities": []}}) is None


def test_casework_choice_marked_when_the_group_does_not_fit():
    assert choice_unavailable(CW, casework_open=True, casework_room=14).startswith(
        "no casework site has room for all 24")
    assert choice_unavailable(CW, casework_open=True, casework_room=24) is None
    assert choice_unavailable(CW, casework_open=True) is None          # no room info: no mark
    assert "no casework site is in use" in choice_unavailable(CW, casework_open=False, casework_room=50)
    # the game's own reason still wins
    assert choice_unavailable(dict(CW, feasible=False, unavailableReason="x"), True, 0) == "x"


def test_casework_mark_matches_the_surrogate():
    """Every casework choice the mark flags is one the surrogate refuses (no false marks)."""
    import copy
    import oracle.sim.sim as S
    from oracle.sim.env import SimEnv
    from oracle.search import Agent
    from cora import executor
    from cora.observation import _casework_site_in_use, task_tokens
    seen = collections.Counter()
    for seed in range(7000, 7008):
        env = SimEnv(seed=seed, max_episode_steps=29)
        env.reset(seed=seed)
        agent = Agent("mcts", 30, "fair", seed=seed)
        for d in range(29):
            gs = env.game_state
            op, room = _casework_site_in_use(gs), _casework_room(gs)
            cw = []
            for t in gs.get("allActiveTasks", []):
                for c in t.get("choices") or []:
                    if c.get("destinationCategory") != "CaseworkSite":
                        continue
                    ok = bool(S.answer(copy.deepcopy(env.world), t["taskId"], c["choiceId"]))
                    marked = choice_unavailable(c, op, room) is not None
                    assert not (marked and ok), (seed, d, c, room)
                    seen[marked] += 1
                    cw.append((t, c))
            toks = task_tokens(gs.get("allActiveTasks", []))
            extra = [("task", {"task_id": toks[t["taskId"]], "choice_id": c["choiceId"]}) for t, c in cw]
            res = executor.execute_turn(env, list(agent.calls(env, d)) + extra)
            if res[1][2] or res[1][3]:
                break
    assert seen[True] > 0 and seen[False] > 0


def test_staff_now_agrees_with_the_executor():
    """A building is in staffNow exactly when the executor would staff it fully; the count shown
    is its full need, never a partial assignment."""
    from oracle.sim.env import SimEnv
    from oracle.search import Agent
    from cora import executor
    agree = collections.Counter()
    for algo, budget, seed in (("mcts", 30, 7000), ("rules", 0, 7001)):
        env = SimEnv(seed=seed, max_episode_steps=29)
        env.reset(seed=seed)
        agent = Agent(algo, budget, "fair", seed=seed)
        for d in range(29):
            av = observe(env.game_state, env.get_valid_actions(), ObsConfig())["available"]
            for name, need in av["needStaff"].items():
                listed = name in av["staffNow"]
                if listed:
                    assert av["staffNow"][name] == need
                r = executor.plan_turn([("staff", {"site": name, "count": av["staffNow"].get(name, need)})], env)[0][0]
                assert listed == (r.status == "resolved"), (algo, seed, d, name, av, r.reason)
                agree[listed] += 1
            res = executor.execute_turn(env, agent.calls(env, d))
            if res[1][2] or res[1][3]:
                break
    assert agree[True] > 0
