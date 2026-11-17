"""Hermetic tests for the router/logger fixes (#5 reward via gym scorer, #6
propose_choices not counted as a failed action, #7b per-turn retry cap).

No Unity, no LLM, no network. Run:
  env -u ALL_PROXY -u HTTP_PROXY -u HTTPS_PROXY -u http_proxy -u https_proxy \
      ./.venv/bin/python test_router_fixes.py
"""
import asyncio
import json
import os
import tempfile

import routerkit
from router.session import Session
from router.config import load_config
from cora.scoring import score_components
from router.episode_log import EpisodeLogger


def _base_state(v=0):
    return {
        "_v": v,
        "sessionInfo": {"currentDay": 1, "currentSegment": 0},
        "satisfactionAndBudget": {"satisfaction": 50.0, "budget": 100000,
                                  "overallSatisfaction": 50.0, "currentBudget": 100000},
        "dailyMetrics": {"currentBudget": 100000},
        "workforceState": {"freeTrainedWorkers": 4, "freeUntrainedWorkers": 4},
        "workers": {"free": 8},
        "buildings": {}, "tasks": [], "constructionState": {}, "mapState": {"facilities": []},
        "logistics": {},
    }


def _last_record(path):
    with open(path) as f:
        return json.loads([ln for ln in f if ln.strip()][-1])


def test_reward_via_gym_scorer():
    """With rewardMetrics present, reward == cora.scoring's `score`; without, None."""
    with tempfile.TemporaryDirectory() as td:
        path = os.path.join(td, "log.jsonl")
        logger = EpisodeLogger(path)
        rm = {"scoreAvailable": True, "liveSatisfaction": 420.0, "liveEfficiency": 610.0,
              "sFood": 0.8, "cFood": 0.5}
        gs_after = {"sessionInfo": {}, "rewardMetrics": rm}
        kw = dict(
            episode_id="ep", round_num=1, day=1, segment=0, agent_name="A", role="r",
            actor_type="llm_agent", subobservation={}, subactions_available=0,
            proposed_packages=[], selected_package_index=None, execution_results=[],
            satisfaction_before=10.0, satisfaction_after=20.0,
            budget_before=100.0, budget_after=200.0,
            llm_raw_response="x", conv_history_length=0, tokens_used=0,
        )
        logger.log_turn(game_state_after=gs_after, **kw)
        rec = _last_record(path)
        assert rec["reward_components"] == score_components(rm)
        assert abs(rec["reward"] - 1.03) < 1e-9, rec["reward"]

        logger.log_turn(game_state_after={"sessionInfo": {}}, **kw)
        rec2 = _last_record(path)
        assert rec2["reward_components"] is None and rec2["reward"] is None


def test_propose_not_counted_failed():
    """#6.2 — a propose_choices summary row (no `success`) is excluded from the
    action tally; real per-action rows are counted."""
    with tempfile.TemporaryDirectory() as td:
        path = os.path.join(td, "log.jsonl")
        logger = EpisodeLogger(path)
        kw = dict(
            episode_id="ep", round_num=1, day=1, segment=0, agent_name="A", role="r",
            actor_type="llm_agent", subobservation={}, subactions_available=0,
            proposed_packages=[], selected_package_index=None,
            satisfaction_before=0.0, satisfaction_after=0.0,
            budget_before=0.0, budget_after=0.0,
            llm_raw_response="x", conv_history_length=0, tokens_used=0,
        )
        # Old opaque summary alone → 0 attempted (previously counted 1 attempted/0 ok = 1 failed).
        logger.log_turn(
            execution_results=[{"kind": "propose_choices", "executed": 1, "superseded": False}],
            **kw)
        rec = _last_record(path)
        assert rec["total_actions_attempted"] == 0, rec
        assert rec["failed_actions"] == 0, rec

        # Real rows counted; a propose summary mixed in is ignored.
        logger.log_turn(
            execution_results=[
                {"kind": "propose_choices", "executed": 1, "superseded": False},
                {"action_id": "a", "success": True, "error": ""},
                {"action_id": "b", "success": False, "error": "site not available"},
            ],
            **kw)
        rec2 = _last_record(path)
        assert rec2["total_actions_attempted"] == 2, rec2
        assert rec2["successful_actions"] == 1, rec2
        assert rec2["failed_actions"] == 1, rec2
    print("[B] PROPOSE-NOT-COUNTED-FAILED ok (summary excluded; real rows tallied)")


async def _run_retry_cap():
    """#7b — an identical failing tool call is dispatched only ONCE per turn."""
    cfg = load_config("config/continuous_agents_domain.json")
    with tempfile.TemporaryDirectory() as td:
        sess = Session(cfg, "sess-retry", "test", os.path.join(td, "log.jsonl"), websocket=None)
        agent = cfg.agents[0]

        dispatched = []

        async def fake_dispatch(a, tc, gs, all_actions, filtered_actions, brief_only=False):
            dispatched.append((tc["name"],
                               json.dumps(tc.get("arguments") or {}, sort_keys=True)))
            meta = {"executed": 0, "finish": False,
                    "results": [{"action_id": "x", "success": False, "error": "nope"}]}
            return "failed", gs, all_actions, filtered_actions, meta

        sess._dispatch_continuous_tool = fake_dispatch  # instance override

        steps = {"n": 0}

        def fake_step(messages, tools, agent_cfg, tool_mode):
            n = steps["n"]
            steps["n"] += 1
            if n < 2:
                # Same failing call twice — the second must be blocked by the cap.
                return {"content": "try",
                        "tool_calls": [{"id": f"c{n}", "name": "build",
                                        "arguments": {"type": "kitchen", "site_id": 1}}]}
            return {"content": "done", "tool_calls": []}  # finish

        routerkit.patch("run_tool_step", fake_step)

        fs = sess._filter_state(_base_state(1), agent)
        fake_actions = [{"action_id": "build_Kitchen_1", "action_type": "construction",
                         "cost": 1000, "description": "Build Kitchen at Site1",
                         "construction": {"building_type": "Kitchen", "site_id": 1,
                                          "site_name": "Site1"}}]
        await sess._run_continuous_inner(
            agent, fs, fake_actions, _base_state(1), [], triggered_by_director=True)

        assert len(dispatched) == 1, \
            f"identical failing call re-dispatched: {dispatched}"
    print("[C] PER-TURN-RETRY-CAP ok (identical hard-fail dispatched once)")


def _kitchen_needs_staff_state():
    gs = _base_state(1)
    gs["mapState"] = {"facilities": [
        {"facilityName": "Kitchen Alpha", "buildingType": "Kitchen", "buildingStatus": "NeedWorker",
         "assignedWorkforce": 0, "requiredWorkforce": 4, "currentPopulation": 0,
         "populationCapacity": 0, "resources": {"foodPacks": 0}}]}
    return gs


async def test_staff_outside_scope_refused():
    """2026-11-16 playtest B: staff() synthesizes its assignment from the facilities rather than
    the scoped menu, so an officer with no worker_assignment scope staffed buildings (standing
    order R1 on Disaster Operations). It is refused now, naming who owns it; an officer whose
    scope covers the building still staffs it."""
    from router import scope
    from test_reactive_officers import instrument, make_session
    # The real scope filter (test_propose_calls installs a pass-through one and leaves it).
    saved = routerkit.originals("filter_actions")
    routerkit.patch("filter_actions", scope.filter_actions)
    try:
        await _staff_scope_checks(instrument, make_session)
    finally:
        routerkit.restore(saved)


async def _staff_scope_checks(instrument, make_session):
    with tempfile.TemporaryDirectory() as td:
        cfg, sess = make_session(td, reactive=True)
        executed, _ = instrument(sess)
        gs = _kitchen_needs_staff_state()
        sess._latest_game_state = gs
        by_name = {a.subagent_name: a for a in cfg.agents}
        call = {"name": "staff", "arguments": {"site": "Kitchen Alpha"}}

        workforce = by_name["Workforce Officer"]          # scope: worker (hire/train) only
        text, *_rest, meta = await sess._dispatch_continuous_tool(workforce, call, gs, [], [])
        assert executed == [] and meta["executed"] == 0, (executed, text)
        assert "outside your area" in text and "Food Officer" in text, text

        food = by_name["Food Officer"]                    # scope: Kitchen worker_assignment
        text, *_rest, meta = await sess._dispatch_continuous_tool(food, call, gs, [], [])
        assert meta["executed"] == 1 and len(executed) == 1, text


def test_hire_menu_shows_no_bundle_cap():
    """2026-11-16 playtest B: the menu said "untrained up to 5" (the bundle size) though hire
    takes any count, and an officer hired 5 four times, one call per step."""
    from cora import executor
    from cora.actions import enumerate_actions
    from test_reactive_officers import make_session
    with tempfile.TemporaryDirectory() as td:
        _cfg, sess = make_session(td, reactive=True)
        gs = _base_state(1)
        actions = [a for a in enumerate_actions(gs) if a["action_type"] == "worker"]
        text = sess._render_options_compact(actions, gs)
        assert "hire(kind, count): untrained or trained, any count in one call" in text, text
        assert "up to 5" not in text
        resolved, tr = executor.plan_turn([("hire", {"kind": "untrained", "count": 20})],
                                          executor.Menu(actions, gs))
        assert resolved[0].status == "resolved"
        assert sum(tr.actions[i]["worker"]["quantity"] for i in resolved[0].action_indices) == 20


async def main():
    test_reward_via_gym_scorer()
    test_propose_not_counted_failed()
    await _run_retry_cap()
    await test_staff_outside_scope_refused()
    test_hire_menu_shows_no_bundle_cap()
    print("\nALL ROUTER-FIX TESTS PASSED ✓")


if __name__ == "__main__":
    asyncio.run(main())
