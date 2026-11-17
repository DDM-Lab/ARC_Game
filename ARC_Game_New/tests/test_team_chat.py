"""Team chat (config `team_channel`, router.team_chat).

  * a post with no @handle runs every officer, one at a time, and each sees the replies and
    "Action:" receipts of those before it
  * a post with @handles runs only the officers named
  * an all-hands officer with nothing to do stays silent (no harness fallback)
  * team output goes to the Team tab only; private threads never carry it, and a later
    private reply is not pulled into the team
  * an officer's @mention in the team wakes that colleague
  * with the flag off nothing changes: no Team recipient, no team block
"""
import asyncio
import os
import tempfile

import routerkit
from router.config import load_config
from router.session import Session
from router.team_chat import officer_handle
from test_reactive_officers import base_state, fake_enumerate, instrument

C4 = "config/c4_standing_orders_qwen.json"
DISASTER, WORKFORCE, LODGING, FOOD, EXTERNAL = (
    "Disaster Operations Officer", "Workforce Service Officer", "Lodging Mass Care Officer",
    "Food Mass Care Officer", "External Relationship Officer")


def team_session(td, team=True):
    cfg = load_config(C4)
    cfg.team_channel = team
    sess = Session(cfg, "sess-team", "test", os.path.join(td, "log.jsonl"), websocket=None)
    sess._latest_game_state = base_state(1)
    sess._latest_all_actions = fake_enumerate(base_state(1))
    executed, responses = instrument(sess)
    frames = []
    inner_send = sess._send

    async def send(payload):
        frames.append(payload)
        await inner_send(payload)
    sess._send = send

    async def fresh():
        return sess._latest_game_state
    sess._fetch_fresh_state = fresh
    routerkit.patch("_enumerate_actions", fake_enumerate)
    return cfg, sess, executed, frames


def script(behaviour, seen):
    """A fake model: behaviour[name] is a list of step replies; every first step's transcript
    is kept in seen[name] (the order of keys is the order the officers ran)."""
    steps = {}

    def fake(messages, tools, agent_cfg, tool_mode):
        name = agent_cfg["subagent_name"]
        n = steps.get(name, 0)
        steps[name] = n + 1
        if n == 0:
            seen[name] = {"msgs": [m.get("content") or "" for m in messages],
                          "tools": [t["function"]["name"] for t in tools]}
        plan = behaviour.get(name, [])
        if n < len(plan):
            return plan[n]
        return {"content": "", "tool_calls": []}
    routerkit.patch("run_tool_step", fake)


def call(i, name, **args):
    return {"content": "", "tool_calls": [{"id": f"c{i}", "name": name, "arguments": args}]}


async def wait_team(sess):
    for _ in range(200):
        await asyncio.sleep(0.01)
        if not sess._team_lock.locked() and not any(
                t for t in asyncio.all_tasks() if t is not asyncio.current_task()
                and "team" in repr(t.get_coro()).lower()):
            return


def test_handles():
    taken = set()
    hs = []
    for n in [DISASTER, WORKFORCE, LODGING, FOOD, EXTERNAL]:
        h = officer_handle(n, taken)
        taken.add(h.lower())
        hs.append(h)
    assert hs == ["Disaster", "Workforce", "Lodging", "Food", "External"]
    assert officer_handle("Food Logistics Officer", {"food"}) == "FoodLogistics"


async def test_all_hands_runs_in_order_and_later_officers_see_earlier_work():
    with tempfile.TemporaryDirectory() as td:
        cfg, sess, executed, frames = team_session(td)
        seen = {}
        script({
            DISASTER: [call(1, "build", type="kitchen", site_id=1),
                       call(2, "send_message", to="Team", message="Building a kitchen at Site1."),
                       call(3, "finish")],
            # Chooses "Director", but on a team turn its reply belongs in the team chat.
            EXTERNAL: [call(4, "send_message", to="Director", message="Nothing for me here.")],
        }, seen)
        await sess._handle_director_message(
            {"to_agent": "Team", "content": "Someone build me a kitchen and answer the budget task"})
        await wait_team(sess)

        assert list(seen) == [DISASTER, WORKFORCE, LODGING, FOOD, EXTERNAL]
        assert executed == ["build_Kitchen_1"]
        # The second officer read the post, the first officer's reply and its receipt.
        later = "\n".join(seen[WORKFORCE]["msgs"])
        assert "[Team] Director: Someone build me a kitchen" in later
        assert f"[Team] {DISASTER}: Building a kitchen at Site1." in later
        assert f"[Team] {DISASTER}: Action:" in later
        # Option cards are off on a team turn (they would stall the queue behind this officer);
        # a standing order stays available (the Director may ask for "keep them staffed").
        assert "propose_choices" not in seen[DISASTER]["tools"]
        assert "add_to_autonomy_list" in seen[DISASTER]["tools"]
        msgs = [f for f in frames if f.get("type") == "agent_message"]
        assert msgs and all(f["to"] == "Team" and f["to_endpoint"] == "Team" for f in msgs)
        senders = [f["agent_name"] for f in msgs]
        # Silent officers sent nothing (no "Acknowledged" fallback on an all-hands post).
        assert set(senders) == {DISASTER, EXTERNAL}
        assert any(f["content"] == "Nothing for me here." for f in msgs)
        for name in [DISASTER, EXTERNAL]:
            assert sess.message_queue.get_conversation(name, "Director") == []
        # The Team tab showed who was working and was cleared at the end.
        status = [f for f in frames if f.get("type") == "officer_status"
                  and f.get("talkinghead_endpoint") == "Team"]
        assert status[0]["busy"] and status[-1]["busy"] is False
        assert not any(f.get("type") == "officer_status" and f.get("busy")
                       and f.get("talkinghead_endpoint") != "Team" for f in frames)


async def test_mention_runs_only_named_officers_and_they_always_answer():
    with tempfile.TemporaryDirectory() as td:
        cfg, sess, executed, frames = team_session(td)
        seen = {}
        script({}, seen)        # Food says nothing: being named, it still gets a reply out
        await sess._handle_director_message(
            {"to_agent": "Team", "content": "@food how are the kitchens? cc @Ext"})
        await wait_team(sess)
        assert list(seen) == [FOOD, EXTERNAL]
        assert "named you" in seen[FOOD]["msgs"][-1]
        msgs = [f for f in frames if f.get("type") == "agent_message"]
        assert [f["agent_name"] for f in msgs] == [FOOD, EXTERNAL]
        assert all(f["to"] == "Team" for f in msgs)


async def test_private_reply_after_team_turn_stays_private():
    with tempfile.TemporaryDirectory() as td:
        cfg, sess, executed, frames = team_session(td)
        script({}, {})
        await sess._handle_director_message({"to_agent": "Team", "content": "@Lodging status?"})
        await wait_team(sess)
        lodging = sess._get_agent_by_name(LODGING)
        frames.clear()
        # e.g. a standing-order outcome, sent outside any turn
        await sess._send_agent_response(lodging, "Standing order R1 is active.", "agent_response")
        assert frames[-1]["to"] == "Director"
        assert sess.message_queue.get_conversation(LODGING, "Director")[-1]["content"] \
            == "Standing order R1 is active."
        assert all(e["content"] != "Standing order R1 is active." for e in sess._team_log)


async def test_officer_mention_in_team_wakes_that_colleague():
    with tempfile.TemporaryDirectory() as td:
        cfg, sess, executed, frames = team_session(td)
        seen = {}
        script({DISASTER: [call(1, "send_message", to="Team",
                                message="@Workforce the new kitchen needs 4 workers.")]}, seen)
        sess._peer_triggers_left = 12
        await sess._handle_director_message({"to_agent": "Team", "content": "@Disaster build a kitchen"})
        await wait_team(sess)
        await wait_team(sess)
        assert list(seen) == [DISASTER, WORKFORCE]
        assert "named you in the TEAM chat" in seen[WORKFORCE]["msgs"][-1]
        assert sess._peer_triggers_left == 11


async def test_flag_off_changes_nothing():
    with tempfile.TemporaryDirectory() as td:
        cfg, sess, executed, frames = team_session(td, team=False)
        disaster = sess._get_agent_by_name(DISASTER)
        assert "Team" not in sess._recipients_for(disaster)
        assert sess._team_members_payload() == {"enabled": False, "members": []}
        seen = {}
        script({}, seen)
        # "Team" is just an unknown officer name without the flag.
        await sess._handle_director_message({"to_agent": "Team", "content": "hello"})
        await asyncio.sleep(0.05)
        assert seen == {} and sess._team_log == []


async def test_all_hands_reports_a_model_error_once():
    """A dead model must not look like a silent team: the first error is shown, once."""
    with tempfile.TemporaryDirectory() as td:
        cfg, sess, executed, frames = team_session(td)

        # Both ways a turn can fail: the provider returns an error (a dropped tunnel), or the
        # step raises.
        for failure in ("returned", "raised"):
            frames.clear()

            def broken(messages, tools, agent_cfg, tool_mode):
                if failure == "raised":
                    raise ConnectionError("Connection error.")
                return {"error": "Connection error."}
            routerkit.patch("run_tool_step", broken)
            await sess._handle_director_message({"to_agent": "Team", "content": "Need a shelter"})
            await wait_team(sess)
            msgs = [f for f in frames if f.get("type") == "agent_message"]
            assert len(msgs) == 1 and msgs[0]["to"] == "Team", failure
            assert "error" in msgs[0]["content"]


async def test_mentions_do_not_ping_pong():
    """Seen live: Disaster @Lodging @Food on an all-hands post, then Lodging and Food @-ed each
    other back and forth with "confirmed" lines. Now: an officer still to run in the sequence
    is not woken separately, and a reply on a colleague-woken turn wakes nobody."""
    with tempfile.TemporaryDirectory() as td:
        cfg, sess, executed, frames = team_session(td)
        runs = []
        steps = {}

        def fake(messages, tools, agent_cfg, tool_mode):
            name = agent_cfg["subagent_name"]
            n = steps.get(name, 0)
            steps[name] = n + 1
            if n == 0:
                runs.append(name)
            replies = {
                DISASTER: "Built both. @Lodging @Food please staff them.",
                LODGING: "Shelter is mine. @Food you take the kitchen.",
                FOOD: "@Lodging agreed, kitchen is mine.",
            }
            if n == 0 and name in replies:
                return call(n, "send_message", to="Team", message=replies[name])
            return call(n + 100, "finish")
        routerkit.patch("run_tool_step", fake)
        sess._peer_triggers_left = 12
        await sess._handle_director_message({"to_agent": "Team", "content": "Shelter and kitchen please"})
        for _ in range(4):
            await wait_team(sess)
        # Disaster's and Lodging's mentions named officers still to run: no extra wakes.
        # Food's "@Lodging" (Lodging already ran) wakes Lodging once; that peer turn's reply
        # wakes nobody, so the exchange stops there.
        assert runs == [DISASTER, WORKFORCE, LODGING, FOOD, EXTERNAL]
        assert steps[LODGING] >= 2 and sess._peer_triggers_left == 11
        assert not sess._team_peer_queued and not sess._team_upcoming


async def test_peer_reply_wakes_nobody():
    with tempfile.TemporaryDirectory() as td:
        cfg, sess, executed, frames = team_session(td)
        seen = {}
        script({DISASTER: [call(1, "send_message", to="Team", message="@Workforce staff the kitchen.")],
                WORKFORCE: [call(2, "send_message", to="Team", message="@Disaster on it.")]}, seen)
        sess._peer_triggers_left = 12
        await sess._handle_director_message({"to_agent": "Team", "content": "@Disaster build a kitchen"})
        for _ in range(4):
            await wait_team(sess)
        assert list(seen) == [DISASTER, WORKFORCE]
        assert sess._peer_triggers_left == 11


async def test_standing_order_on_team_turn_is_announced_in_team():
    """"Make sure they're automatically staffed": the officer may ask for a standing order on
    a team turn. The card opens in the Team tab WITHOUT holding the team (the next officer runs
    at once, no timeout); the Director's answer is posted to the team chat."""
    with tempfile.TemporaryDirectory() as td:
        cfg, sess, executed, frames = team_session(td)
        seen = {}
        script({LODGING: [call(1, "add_to_autonomy_list", tool="staff",
                               context="when a shelter finishes construction"),
                          call(2, "finish")],
                FOOD: [call(1, "finish")]}, seen)
        await sess._handle_director_message(
            {"to_agent": "Team", "content": "@Lodging @Food keep the shelters staffed automatically"})
        await wait_team(sess)
        # The sequence finished with the card still open: Food ran without waiting for it.
        assert FOOD in seen and sess._pending_autonomy_id is None
        assert len(sess._team_cards) == 1
        card = [f for f in frames if f.get("type") == "autonomy_proposal"]
        assert card and card[0]["channel"] == "Team" and card[0]["agent_name"] == LODGING
        # Asking again while it waits is refused, and the officer is told it waits.
        lodging = sess._get_agent_by_name(LODGING)
        sess._turn_ctx[LODGING] = {"triggered_by_director": True}
        sess._team_turn[LODGING] = "mentioned"
        again, shown, _ = await sess._continuous_autonomy_propose(
            lodging, {"tool": "staff", "context": "when a shelter finishes construction"})
        assert not shown and "waiting" in again
        assert "WAIT for the Director" in sess._standing_orders_text(LODGING, False)
        # A colleague on a team turn sees it too, so it does not ask for an overlapping order.
        sess._team_turn[FOOD] = "all"
        assert "waiting for the Director" in sess._standing_orders_text(FOOD, False)
        sess._team_turn.pop(FOOD)
        sess._turn_ctx.pop(LODGING); sess._team_turn.pop(LODGING)
        frames.clear()
        sess._handle_autonomy_decision({"proposal_id": card[0]["proposal_id"],
                                        "decision": "accept"})
        for _ in range(100):
            await asyncio.sleep(0.01)
            if not sess._team_cards:
                break
        await asyncio.sleep(0.05)
        assert not sess._team_cards
        posted = [f for f in frames if f.get("type") == "agent_message"]
        assert posted and posted[-1]["to"] == "Team" and posted[-1]["agent_name"] == LODGING
        assert posted[-1]["content"].startswith("Standing order R1 approved")
        assert [f["status"] for f in frames if f.get("type") == "autonomy_update"] == ["accepted"]
        rules = sess._autonomy_rules.get(LODGING, [])
        assert [r["tool"] for r in rules] == ["staff"] and rules[0]["channel"] == "Team"
        # When it fires in a later round, its receipt goes to the team chat.
        frames.clear()
        sess._turn_ctx[LODGING] = {"autonomy_rule": rules[0]["rule_id"]}
        await sess._send_agent_response(lodging, "Action: Assigned 2 workers to Shelter Alpha",
                                        "agent_response", origin="router_action_receipt")
        sess._turn_ctx.pop(LODGING)
        msgs = [f for f in frames if f.get("type") == "agent_message"]
        assert msgs[-1]["to"] == "Team"
        assert msgs[-1]["content"].startswith(f"Standing order {rules[0]['rule_id']} · Action:")
        assert sess.message_queue.get_conversation(LODGING, "Director") == []


async def test_finish_note_is_not_posted_on_a_team_pass():
    """Seen live: officers with nothing to do called finish(note="Standing by...") and the
    note was posted to the team. On an all-hands turn finishing is the silent pass."""
    with tempfile.TemporaryDirectory() as td:
        cfg, sess, executed, frames = team_session(td)
        script({EXTERNAL: [call(1, "finish", note="Nothing in my domain; standing by.")],
                FOOD: [call(2, "finish", note="Nothing for me.")]}, {})
        await sess._handle_director_message({"to_agent": "Team", "content": "Need a shelter"})
        await wait_team(sess)
        assert not [f for f in frames if f.get("type") == "agent_message"]
        # Named directly, the note is its answer and is posted.
        frames.clear()
        script({FOOD: [call(3, "finish", note="Kitchens are fine.")]}, {})
        await sess._handle_director_message({"to_agent": "Team", "content": "@Food kitchens?"})
        await wait_team(sess)
        msgs = [f for f in frames if f.get("type") == "agent_message"]
        assert [m["content"] for m in msgs] == ["Kitchens are fine."]
