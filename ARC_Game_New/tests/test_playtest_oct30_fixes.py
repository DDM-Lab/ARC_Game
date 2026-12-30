"""Regression tests for the bugs traced in the 2026-10-30 Talos playtest.

  B4  choices Unity greys out are marked unavailable in the officer's state and action list
  B5  episode-log error_messages carry the officer result rows' reasons, not ""
  B2  on a round-start turn, standing orders lead the turn message (before "NO action tools")
  B3  a round-start message citing a standing order that did not run is bounced once
"""
import json
import os
import tempfile

import routerkit
from cora.observation import officer_text
from router.common import _enumerate_task_choices
from router.episode_log import EpisodeLogger
from test_reactive_officers import (fake_enumerate, food_officer, instrument, make_session)


def _flooded_state():
    return {
        "mapState": {"facilities": []},
        "allActiveTasks": [{
            "taskId": 12, "stableTaskId": "Community_TransportRequest", "taskType": "Demand",
            "taskTitle": "Community Trinity Relocation Request", "roundsRemaining": 2,
            "affectedFacility": "Community Trinity",
            "choices": [
                {"choiceId": 0, "choiceText": "Send to Shelters", "feasible": True,
                 "unavailableReason": ""},
                {"choiceId": 1, "choiceText": "Send to Motel", "feasible": False,
                 "unavailableReason": "All routes to the motel are blocked by flooding"},
            ]}],
    }


def test_unavailable_choices_marked_for_officers():
    gs = _flooded_state()
    text = officer_text(gs, "tasks")
    assert "Send to Motel — UNAVAILABLE now: All routes to the motel are blocked by flooding" in text
    assert "Send to Shelters — UNAVAILABLE" not in text
    rows = {r["task_choice"]["choiceId"]: r["task_choice"] for r in _enumerate_task_choices(gs)}
    assert rows[1]["unavailable"] == "All routes to the motel are blocked by flooding"
    assert "unavailable" not in rows[0]


def test_error_messages_logged():
    with tempfile.TemporaryDirectory() as td:
        path = os.path.join(td, "log.jsonl")
        EpisodeLogger(path).log_turn(
            "ep", 1, 1, 0, "Lodging", "subagent", "continuous", {}, 0, [], None,
            [{"kind": "task_choice", "success": False,
              "error": "Choice 1 on task 12 rejected: no motel"},
             {"success": False, "error": "invalid_call", "detail": "staff: needs 4 units"},
             {"success": True, "error": ""}],
            0, 0, 0, 0, "", 0, 0)
        rec = json.loads(open(path).readline())
        assert rec["error_messages"] == ["Choice 1 on task 12 rejected: no motel",
                                         "invalid_call: staff: needs 4 units"]


async def test_standing_order_leads_and_false_claim_bounced():
    with tempfile.TemporaryDirectory() as td:
        cfg, sess = make_session(td, reactive=True)
        executed, responses = instrument(sess)
        officer = food_officer(cfg)
        sess._autonomy_rules[officer.subagent_name] = [
            {"rule_id": "R1", "tool": "build", "args": {}, "context": "when kitchens are short"}]
        seen, step = {}, {"n": 0}
        claim = "Building a kitchen under my standing order R1."

        def fake_run_tool_step(messages, tools, agent_cfg, tool_mode):
            n = step["n"]
            step["n"] += 1
            if n == 0:
                seen["closing"] = messages[-1]["content"]
                seen["tools"] = [t["function"]["name"] for t in tools]
                # B3: claims the order without making the call -> must be bounced.
                return {"content": "", "tool_calls": [{"id": "a", "name": "send_message",
                        "arguments": {"to": "Director", "message": claim}}]}
            if n == 1:
                seen["bounce"] = messages[-1]["content"]
                return {"content": "", "tool_calls": [{"id": "b", "name": "build",
                        "arguments": {"type": "kitchen", "site_id": 1}}]}
            if n == 2:
                return {"content": "", "tool_calls": [{"id": "c", "name": "send_message",
                        "arguments": {"to": "Director", "message": claim}}]}
            return {"content": "", "tool_calls": []}
        routerkit.patch("run_tool_step", fake_run_tool_step)
        routerkit.patch("_enumerate_actions", fake_enumerate)

        await sess._run_continuous_concurrent(officer)

        closing = seen["closing"]
        assert "build" in seen["tools"]
        # B2: the orders come before the "no action tools" brief text.
        assert closing.index("STANDING ORDERS") < closing.index("Apart from any standing orders above")
        assert seen["bounce"].startswith("NOT SENT")
        assert executed == ["build_Kitchen_1"]
        # Sent exactly once: after the order really ran, not before.
        assert sum(claim in r for r in responses) == 1


async def test_relayed_director_instruction_is_acted_on():
    """B1 (decision b): a peer-triggered officer keeps its tools and is told a relayed Director
    instruction counts as the Director's word (it used to be told it had NO action tools)."""
    with tempfile.TemporaryDirectory() as td:
        cfg, sess = make_session(td, reactive=True)
        executed, responses = instrument(sess)
        officer = food_officer(cfg)
        seen, step = {}, {"n": 0}

        def fake_run_tool_step(messages, tools, agent_cfg, tool_mode):
            n = step["n"]
            step["n"] += 1
            if n == 0:
                seen["closing"] = messages[-1]["content"]
                seen["tools"] = [t["function"]["name"] for t in tools]
                return {"content": "", "tool_calls": [{"id": "a", "name": "build",
                        "arguments": {"type": "kitchen", "site_id": 1}}]}
            return {"content": "", "tool_calls": []}
        routerkit.patch("run_tool_step", fake_run_tool_step)
        routerkit.patch("_enumerate_actions", fake_enumerate)

        gs = sess._latest_game_state
        actions = fake_enumerate(gs)
        await sess._run_continuous(officer, sess._filter_state(gs, officer), actions, gs, actions,
                                   triggered_by_peer=True)

        assert "build" in seen["tools"]
        assert "counts as the Director's word" in seen["closing"]
        assert "NO action tools" not in seen["closing"]
        assert executed == ["build_Kitchen_1"]


async def test_out_of_scope_call_names_the_owner():
    """B8: a call on a facility that exists but belongs to another officer says so, instead of
    "no built facility matching ..."."""
    with tempfile.TemporaryDirectory() as td:
        cfg, sess = make_session(td, reactive=True)
        officer = food_officer(cfg)
        decon = {"action_id": "decon_Shelter_Alpha", "action_type": "deconstruction", "cost": 0,
                 "description": "Deconstruct Shelter Alpha",
                 "deconstruction": {"building_name": "Shelter Alpha", "building_type": "Shelter"}}
        owners = sess._owning_agents(decon)
        assert owners == ["Lodging Officer"]          # continuous_agents_domain.json's scopes
        gs = sess._latest_game_state
        text, *_ = await sess._execute_calls(officer, [("deconstruct", {"site": "Shelter Alpha"})],
                                             gs, [decon], [], {"executed": 0, "finish": False})
        assert "outside your area" in text and owners[0] in text, text
        assert "no built facility" not in text


async def test_officer_status_carries_activity():
    """S6: while busy, each change of what the officer is doing is sent as officer_status
    `activity`, for the client's waiting bubble; idle clears it."""
    with tempfile.TemporaryDirectory() as td:
        cfg, sess = make_session(td, reactive=True)
        instrument(sess)
        frames = []
        inner_send = sess._send

        async def capture(payload):
            if payload.get("type") == "officer_status":
                frames.append((payload["busy"], payload["activity"]))
            await inner_send(payload)
        sess._send = capture
        officer = food_officer(cfg)
        step = {"n": 0}

        def fake_run_tool_step(messages, tools, agent_cfg, tool_mode):
            step["n"] += 1
            if step["n"] == 1:
                return {"content": "", "tool_calls": [{"id": "a", "name": "read_state", "arguments": {}}]}
            return {"content": "", "tool_calls": [{"id": "b", "name": "send_message",
                    "arguments": {"to": "Director", "message": "All good."}}]}
        routerkit.patch("run_tool_step", fake_run_tool_step)
        routerkit.patch("_enumerate_actions", fake_enumerate)

        gs = sess._latest_game_state
        actions = fake_enumerate(gs)
        await sess._run_continuous(officer, sess._filter_state(gs, officer), actions, gs, actions,
                                   triggered_by_director=True)
        import asyncio
        await asyncio.sleep(0.01)              # status frames are sent from created tasks
        assert frames == [(True, "Getting ready"), (True, "Reading the situation"),
                          (True, "Fetching game state"), (True, "Thinking"), (True, "Writing"),
                          (False, "")], frames


def test_officer_state_facts_h2_to_h5():
    """PDF feedback: choice-less alerts are information only (H2), the staffing column is workforce
    units (H3), day-scale arrivals name the day (H4), score parts are percentages (H5)."""
    gs = {
        "sessionInfo": {"currentDay": 3},
        "workforceState": {"freeTrainedWorkers": 1, "freeUntrainedWorkers": 3},
        "mapState": {"facilities": [{"facilityName": "Shelter Bravo", "buildingType": "Shelter",
                                     "buildingStatus": "NeedWorker", "assignedWorkforce": 0,
                                     "requiredWorkforce": 4}]},
        "pendingEffects": [{"kind": "workers_arriving", "description": "Untrained", "quantity": 2,
                            "roundsRemaining": -1, "daysRemaining": 1}],
        "rewardMetrics": {"scoreAvailable": True, "liveSatisfaction": 512, "liveEfficiency": 700, "sFood": 1.0,
                          "sLodging": 0.33, "sWorkerUse": 0.2, "sWaste": 1.0, "sCasework": 0.0},
        "allActiveTasks": [{"taskId": 7, "stableTaskId": "Worker_BadRatio", "taskType": "Advisory",
                            "taskTitle": "Training Recommendation Alert", "roundsRemaining": 1,
                            "choices": []}],
    }
    text = officer_text(gs)
    assert "information only: no options, nothing to answer" in text
    assert "units/needUnits" in text and "trained worker = 2" in text
    assert "(free units: 5)" in text
    assert "2 untrained workers arrive at the start of day 4" in text
    assert "food 100%" in text and "lodging 33%" in text and "0-1" not in text


def _food_tasks_state(sess, officer):
    # continuous_agents_domain.json gives no officer task choices; the playtest config gives
    # Food the food group.
    officer.subaction_space = list(officer.subaction_space or []) + [
        {"category": "task_choice", "group": "food"}]
    gs = dict(sess._latest_game_state)
    gs["allActiveTasks"] = [
        {"taskId": 21, "stableTaskId": "Shelter_FoodRequest_First", "taskType": "Demand",
         # 1 = its last round (the game expires a task on the advance that takes it to 0)
         "taskTitle": "Shelter Bravo Food Request", "roundsRemaining": 1,
         "choices": [
             {"choiceId": 0, "choiceText": "Fulfill 100 food packs from Kitchen Alpha",
              "feasible": True, "impacts": []},
             {"choiceId": 1, "choiceText": "Rapid Response Vehicle delivers 100 meals",
              "feasible": True, "impacts": [{"type": "Budget", "value": -7200}]}]},
        {"taskId": 22, "stableTaskId": "Motel_FoodRequest_First", "taskType": "Demand",
         "taskTitle": "Motel Food Request", "roundsRemaining": 3,
         "choices": [{"choiceId": 0, "choiceText": "Fulfill 50 food packs", "feasible": True}]},
    ]
    sess._latest_game_state = gs
    sess._task_choice_supported = True
    chosen = []

    async def fake_choice(tid, cid, game_state):
        chosen.append((tid, cid))
        return {"success": True}, game_state
    sess._execute_choice_via_unity = fake_choice
    return gs, chosen


async def test_expiring_task_raised_not_answered():
    """Reactive mode holds: on a round-start turn an officer whose task is about to expire gets no
    task tool (the Director may let it lapse); it is told to raise it, and a task call is refused."""
    with tempfile.TemporaryDirectory() as td:
        cfg, sess = make_session(td, reactive=True)
        executed, responses = instrument(sess)
        officer = food_officer(cfg)
        gs, chosen = _food_tasks_state(sess, officer)
        from cora.observation import task_tokens
        token = task_tokens(gs["allActiveTasks"])
        seen, step = {}, {"n": 0}

        def fake_run_tool_step(messages, tools, agent_cfg, tool_mode):
            n = step["n"]
            step["n"] += 1
            if n == 0:
                seen["closing"] = messages[-1]["content"]
                seen["tools"] = [t["function"]["name"] for t in tools]
                return {"content": "", "tool_calls": [
                    {"id": "a", "name": "task", "arguments": {"task_id": token[21], "choice_id": 0}}]}
            if n == 1:
                seen["result"] = messages[-1]["content"]
            return {"content": "", "tool_calls": []}
        routerkit.patch("run_tool_step", fake_run_tool_step)
        routerkit.patch("_enumerate_actions", fake_enumerate)

        await sess._run_continuous_concurrent(officer)

        assert "task" not in seen["tools"]
        assert "YOUR TASKS ABOUT TO EXPIRE" in seen["closing"]
        assert "choose to let it expire" in seen["closing"]
        assert seen["result"].startswith("REFUSED")
        assert chosen == []


def test_automation_suggestion_once_per_kind_and_flag():
    """A task kind coming back with a new id invites one standing-order suggestion, once per kind;
    the config flag turns it off."""
    with tempfile.TemporaryDirectory() as td:
        cfg, sess = make_session(td, reactive=True)
        officer = food_officer(cfg)

        def state(tid):
            return {"allActiveTasks": [{"taskId": tid, "stableTaskId": "Budget_Allocation",
                                        "taskTitle": "Daily Budget Allocation", "_mine": True,
                                        "choices": [{"choiceId": 0}]}]}
        assert sess._automation_hint(officer, state(1)) == ""          # first sighting
        assert sess._automation_hint(officer, state(1)) == ""          # same task again
        hint = sess._automation_hint(officer, state(7))                # it came back
        assert "standing order" in hint and "Daily Budget Allocation" in hint
        assert sess._automation_hint(officer, state(9)) == ""          # once per kind
        cfg2, sess2 = make_session(td, reactive=True)
        sess2.config.suggest_standing_orders = False
        sess2._automation_hint(officer, state(1))
        assert sess2._automation_hint(officer, state(7)) == ""


async def test_status_question_and_claims_h7_h8():
    """H7: every closing says a status question is not an order. H8: a message calling an open
    task done, with no call answering it, is bounced once; after answering it, it is sent."""
    with tempfile.TemporaryDirectory() as td:
        cfg, sess = make_session(td, reactive=True)
        executed, responses = instrument(sess)
        officer = food_officer(cfg)
        gs, chosen = _food_tasks_state(sess, officer)
        from cora.observation import task_tokens
        tok = task_tokens(gs["allActiveTasks"])[22]
        claim = f"I've already answered {tok}, so the Motel is covered."
        seen, step = {}, {"n": 0}

        def fake_run_tool_step(messages, tools, agent_cfg, tool_mode):
            n = step["n"]
            step["n"] += 1
            if n == 0:
                seen["closing"] = messages[-1]["content"]
                return {"content": "", "tool_calls": [{"id": "a", "name": "send_message",
                        "arguments": {"to": "Director", "message": claim}}]}
            if n == 1:
                seen["bounce"] = messages[-1]["content"]
                return {"content": "", "tool_calls": [
                    {"id": "b", "name": "task", "arguments": {"task_id": tok, "choice_id": 0}},
                    {"id": "c", "name": "send_message", "arguments": {"to": "Director", "message": claim}}]}
            return {"content": "", "tool_calls": []}
        routerkit.patch("run_tool_step", fake_run_tool_step)
        routerkit.patch("_enumerate_actions", fake_enumerate)

        actions = fake_enumerate(gs)
        await sess._run_continuous(officer, sess._filter_state(gs, officer), actions, gs, actions,
                                   triggered_by_director=True)

        assert "A status question" in seen["closing"]
        assert seen["bounce"].startswith("NOT SENT") and tok in seen["bounce"]
        assert chosen == [(22, 0)]
        assert sum(claim in r for r in responses) == 1


def test_claim_detector_sentence_level():
    from router.officer_tools import _claimed_open_tasks
    tasks = [{"taskId": 5, "stableTaskId": "Budget_Allocation", "taskTitle": "Daily Budget Allocation",
              "choices": [{"choiceId": 0}]},
             {"taskId": 6, "stableTaskId": "Budget_Advisory", "taskTitle": "Storm Funding Advisory",
              "choices": [{"choiceId": 0}]}]
    assert _claimed_open_tasks("I've just taken the $5,000 daily allocation.", tasks, set()) == ["BUDGET_DAILY"]
    # Done-wording and the task in different sentences: not a claim about the task.
    assert _claimed_open_tasks("Shelter Alpha is done building. The storm funding is your call.",
                               tasks, set()) == []
    assert _claimed_open_tasks("I've already committed the storm funding.", tasks, {6}) == []


async def test_denied_order_stays_known_h9():
    """H9: after the Director declines a standing order, the officer is told it has none, and
    later turns list the declined order."""
    with tempfile.TemporaryDirectory() as td:
        cfg, sess = make_session(td, reactive=True)
        instrument(sess)
        officer = food_officer(cfg)
        # An order is grantable only for a tool in the officer's scope.
        officer.subaction_space = list(officer.subaction_space or []) + [
            {"category": "task_choice", "group": "food"}]
        sess._turn_ctx[officer.subagent_name] = {"triggered_by_director": True}

        async def deny(pid):
            return {"decision": "deny"}
        sess._await_autonomy_decision = deny
        text, shown, _ = await sess._continuous_autonomy_propose(
            officer, {"tool": "task", "args": {}, "context": "any food request", "reason": "speed"})
        assert text.startswith("DENIED") and "never that you will handle it yourself" in text
        later = sess._standing_orders_text(officer.subagent_name, brief_only=False)
        assert "DECLINED" in later and "any food request" in later


def test_standing_order_tools_limited_to_scope():
    """2026-11-16 playtest B: every c4 officer carries every action tool, so Disaster Operations
    (no worker_assignment) was granted a staffing order it then disowned. The order's tool must
    act in the officer's own scope."""
    from router.officer_llm import build_tools
    with tempfile.TemporaryDirectory() as td:
        cfg, sess = make_session(td, reactive=True)
        by_name = {a.subagent_name: a for a in cfg.agents}
        palette = build_tools(["build", "hire", "train", "staff", "deconstruct", "task",
                               "add_to_autonomy_list", "finish"])
        assert sess._autonomy_allowed_tools(palette, by_name["Workforce Officer"]) == ["hire", "train"]
        assert sess._autonomy_allowed_tools(palette, by_name["Food Officer"]) == \
            ["build", "staff", "deconstruct"]
        enum = next(t for t in sess._autonomy_tool_schema(palette, by_name["Workforce Officer"])
                    if t["function"]["name"] == "add_to_autonomy_list")
        assert enum["function"]["parameters"]["properties"]["tool"]["enum"] == ["hire", "train"]


def test_repeat_task_flagged_new():
    """Live check 2026-11-01: a second storm-funding advisory (same token) was taken for the one
    already answered. A task of a kind the officer answered, with a new id, is marked NEW."""
    with tempfile.TemporaryDirectory() as td:
        cfg, sess = make_session(td, reactive=True)
        officer = food_officer(cfg)
        officer.subaction_space = list(officer.subaction_space or []) + [
            {"category": "task_choice", "group": "food"}]
        sess._officer_answered_tasks[officer.subagent_name] = {21}
        sess._officer_answered_kinds[officer.subagent_name] = {"Shelter_FoodRequest_First"}
        gs = dict(sess._latest_game_state)
        gs["allActiveTasks"] = [{"taskId": 30, "stableTaskId": "Shelter_FoodRequest_First",
                                 "taskType": "Demand", "taskTitle": "Shelter Bravo Food Request",
                                 "roundsRemaining": 2, "choices": [{"choiceId": 0, "choiceText": "x"}]}]
        text = officer_text(sess._filter_state(gs, officer))
        assert "NEW request, still open" in text
        from router.officer_tools import _claimed_open_tasks
        assert _claimed_open_tasks("The storm funding is already locked in.",
                                   [{"taskId": 8, "stableTaskId": "Budget_Advisory",
                                     "taskTitle": "Storm Funding Advisory", "choices": [{}]}], {1}) \
            == ["FUND_STORM"]


async def test_automation_suggestion_not_repeated():
    """After an officer suggests a standing order, later turns tell it not to repeat it."""
    with tempfile.TemporaryDirectory() as td:
        cfg, sess = make_session(td, reactive=True)
        instrument(sess)
        officer = food_officer(cfg)
        assert sess._automation_hint(officer, {"allActiveTasks": []}) == ""
        await sess._dispatch_continuous_tool(
            officer, {"name": "send_message", "arguments": {
                "to": "Director", "message": "Want me to take it every day on a standing order?"}},
            sess._latest_game_state, [], [], brief_only=True)
        assert "already suggested" in sess._automation_hint(officer, {"allActiveTasks": []})
