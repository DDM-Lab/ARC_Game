"""Harness v7.1: a refused call no longer stops the rest of the turn, the policy is told which of its
last turn's calls did not run, a cut-off LLM reply is flagged instead of read as "do nothing", and the
benchmark re-asks a reply that is cut off or has calls that cannot run as written."""
import queue
from types import SimpleNamespace as NS

from cora import executor
from bench.llm import ask_tools
from rl.cora_env import CoraEnv, CoraEnvConfig


# ── a refused call no longer stops the turn ──

def test_sim_env_runs_every_action_past_a_refusal(monkeypatch):
    from oracle.sim import env as sim_env
    env = sim_env.SimEnv(seed=7000)
    env.reset()
    tried = []

    def apply(world, a):
        tried.append(a)
        return len(tried) > 1                     # the first action is refused, the rest succeed

    monkeypatch.setattr(sim_env.S, "apply_menu_action", apply)
    acts = env.get_valid_actions()[:3]
    env.valid_actions = acts
    *_, info = env.step("0,1,2", stop_on_refusal=False)
    assert len(tried) == 3
    assert [r["success"] for r in info["execution_results"]] == [False, True, True]


def test_sim_env_default_still_stops_at_the_first_refusal(monkeypatch):
    from oracle.sim import env as sim_env
    env = sim_env.SimEnv(seed=7000)
    env.reset()
    tried = []
    monkeypatch.setattr(sim_env.S, "apply_menu_action", lambda w, a: tried.append(a) and False)
    env.valid_actions = env.get_valid_actions()[:3]
    env.step("0,1,2")
    assert len(tried) == 1                        # the recorded contract search plans replay under


class RefusingGame:
    """Accepts every call; the game refuses the first menu action of each step."""

    def __init__(self, env):
        self.env, self.flags = env, []

    def __getattr__(self, k):
        return getattr(self.env, k)

    def step(self, action, stop_on_refusal=True):
        self.flags.append(stop_on_refusal)
        n = len([p for p in str(action).split(",") if p])
        return self.env.game_state, 0.0, False, False, {
            "execution_results": [{"success": i > 0, "error": "" if i else "no room"} for i in range(n)]}


def _sim_cora_env(**kw):
    env = CoraEnv(CoraEnvConfig(backend="sim", seed=7000, **kw))
    env.reset()
    return env


def _two_hires():
    return [("hire", {"kind": "untrained", "count": 2}), ("hire", {"kind": "trained", "count": 2})]


def test_executor_asks_the_env_to_run_every_call():
    env = _sim_cora_env()
    game = RefusingGame(env.game)
    results, _ = executor.execute_turn(game, _two_hires())
    assert game.flags == [False]
    assert [r.status for r in results] == ["refused", "executed"]
    assert results[0].reason == "no room"


# ── feedback on the next turn ──

def test_feedback_text_names_each_call_that_did_not_run():
    ok = executor.CallResult("a", "hire", {"kind": "trained", "count": 2}, status="executed")
    bad = executor.CallResult("b", "staff", {"site": "Shelter 1"}, status="refused", reason="no free workers")
    junk = executor.CallResult("c", "fly", {}, status="invalid", reason="unknown tool 'fly'")
    text = executor.feedback_text([ok, bad, junk])
    assert text.startswith("Last turn: 1 of 3 of your calls ran.")
    assert 'staff({"site": "Shelter 1"}): refused, no free workers' in text
    assert "fly(): invalid, unknown tool 'fly'" in text
    assert executor.feedback_text([ok]) == "Last turn: all 1 of your calls ran."
    assert executor.feedback_text([]) == ""


def test_next_user_message_opens_with_the_feedback():
    env = _sim_cora_env(call_feedback=True)     # off by default since the bench-icml merge
    user, *_ , info = env.step([("fly", {})])
    assert user.startswith("Last turn: 0 of 1 of your calls ran.")
    assert user.endswith("Act by calling the tools.")
    quiet = _sim_cora_env()                     # the default: no feedback line
    user, *_ = quiet.step([("fly", {})])
    assert user.startswith("State:")


def test_no_calls_means_no_feedback_line():
    env = _sim_cora_env()
    user, *_ = env.step([])
    assert user.startswith("State:")


def test_check_finds_calls_that_cannot_run_without_acting():
    env = _sim_cora_env()
    budget = env.game.game_state["satisfactionAndBudget"]["budget"]
    bad = env.check([("fly", {}), ("build", {"kind": "shelter", "site": "no such lot"}),
                     ("hire", {"kind": "untrained", "count": 2})])
    assert [r.tool for r in bad] == ["fly", "build"]
    assert env.game.game_state["satisfactionAndBudget"]["budget"] == budget


# ── cut-off replies and retries ──

def _call(i, name, args='{"kind": "untrained", "count": 2}'):
    return NS(id=f"c{i}", type="function", function=NS(name=name, arguments=args))


class FakeClient:
    """Scripted replies: (tool_calls, finish_reason)."""

    def __init__(self, replies):
        self.replies, self.requests = list(replies), []
        self.chat = NS(completions=NS(create=self.create))

    def create(self, **kw):
        self.requests.append(kw)
        tcs, finish = self.replies.pop(0)
        return NS(choices=[NS(message=NS(content="", tool_calls=tcs), finish_reason=finish)], usage=None)


def test_ask_tools_flags_a_reply_cut_off_by_the_token_cap():
    dec, *_ = ask_tools(FakeClient([([], "length")]), "m", "sys", [], "turn")
    assert dec["truncated"] and dec["tool_calls"] == []
    dec, *_ = ask_tools(FakeClient([([], "stop")]), "m", "sys", [], "turn")
    assert not dec["truncated"]


def _play_one_decision(replies, **cfg):
    from bench.episode import RunConfig, run_episode
    client = FakeClient(replies)
    pool = queue.Queue(); pool.put(0)
    rec = run_episode("m", 0, RunConfig(policy="llm", rounds=1, backend="sim", base_seed=7000, **cfg),
                      client, pool)
    assert rec["error"] is None, rec["error"]
    return rec, client


def test_a_cut_off_reply_is_asked_again():
    rec, client = _play_one_decision([([], "length"), ([_call(0, "hire")], "tool_calls")], retries=1)
    rnd = rec["rounds"][0]
    assert len(client.requests) == 2 and rnd["attempts"] == 2 and not rnd["truncated"]
    assert "cut off at the token limit" in client.requests[1]["messages"][-1]["content"]
    assert rec["summary"]["retriedTurns"] == 1 and rec["summary"]["truncatedTurns"] == 0


def test_calls_that_cannot_run_are_sent_back_once():
    rec, client = _play_one_decision([([_call(0, "fly", "{}")], "tool_calls"),
                                      ([_call(1, "hire")], "tool_calls")], retries=1)
    assert len(client.requests) == 2
    assert "fly(): unknown tool 'fly'" in client.requests[1]["messages"][-1]["content"]
    assert [c["tool"] for c in rec["rounds"][0]["calls"]] == ["hire"]     # only the new reply ran


def test_retries_zero_plays_the_first_reply_and_records_the_cut_off():
    rec, client = _play_one_decision([([], "length")], retries=0)
    assert len(client.requests) == 1
    assert rec["rounds"][0]["truncated"] and rec["summary"]["truncatedTurns"] == 1


def test_game_refusals_are_not_retried():
    # a well-formed call the menu offers is never re-asked, whatever the game later does with it
    rec, client = _play_one_decision([([_call(0, "hire")], "tool_calls")])
    assert len(client.requests) == 1 and rec["rounds"][0]["attempts"] == 1
