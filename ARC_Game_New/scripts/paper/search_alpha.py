"""oracle.search under a reweighted objective: score = satisfaction + w x efficiency.

    python search_alpha.py <w> <seed> <out_dir> [oracle.search flags...]

Sets cora.scoring.REWARD_WEIGHTS['w_eff'] = w (score_components reads that dict by default, so the
search's own value estimates use it) and bench.baselines.rules.PARAMS['motel'] = True (rule-policy
rollouts may relocate into the Motel), runs the search on the surrogate, then replays the realized
plan on SimEnv and writes <out_dir>/result_<seed>.json with the weighted score, satisfaction,
efficiency, lodging fulfilment and Motel bed-rounds. Surrogate only (no Unity replay).
Run from ARC_Game_New (or with it on PYTHONPATH).
"""
import contextlib
import io
import json
import os
import sys

w, seed, out = float(sys.argv[1]), int(sys.argv[2]), sys.argv[3]
extra = sys.argv[4:]

from cora import scoring
scoring.REWARD_WEIGHTS["w_eff"] = w
import importlib
rules = importlib.import_module("bench.baselines.rules")
MOTEL = os.environ.get("ALPHA_MOTEL", "1") == "1"   # E8: True; E8b: False (the rules default)
rules.PARAMS["motel"] = MOTEL

from oracle import search
plan_path = os.path.join(out, f"plan_{seed}.json")
buf = io.StringIO()
with contextlib.redirect_stdout(buf):
    search.main([str(seed), "--plan", plan_path, "--quiet", *extra])
res = json.loads(buf.getvalue().strip().splitlines()[-1])

# Replay the plan, counting Motel residents billed at every round end (= Motel bed-rounds).
from cora import executor
from oracle.rollout import DECISIONS
from oracle.sim import economy
from oracle.sim.env import SimEnv
motel = {"bed_rounds": 0}
_bill = economy.Economy.bill_motel
def _count(self, residents, rounds_per_day):
    motel["bed_rounds"] += max(0, int(residents))
    return _bill(self, residents, rounds_per_day)
economy.Economy.bill_motel = _count
env = SimEnv(seed=seed, max_episode_steps=DECISIONS + 4, manual_transfers=False)
env.reset()
for turn in json.load(open(plan_path)):
    _, (_, _, term, trunc, _) = executor.execute_turn(env, [tuple(c) for c in turn])
    if term or trunc:
        break
rm = env.game_state.get("rewardMetrics") or {}
parts = scoring.score_components(rm)
res.update({"eff_weight": w, "rules_motel": MOTEL, "objective": round(parts["score"], 4),
            "satisfaction": round(parts["satisfaction"], 4), "efficiency": round(parts["efficiency"], 4),
            "default_score": round(parts["satisfaction"] + parts["efficiency"], 4),
            "lodging_fulfilled": rm.get("lodgingFulfilled"), "lodging_requested": rm.get("lodgingResolved"),
            "lodging_fulfilment": round(rm["lodgingFulfilled"] / rm["lodgingResolved"], 4) if rm.get("lodgingResolved") else None,
            "motel_bed_rounds": motel["bed_rounds"], "sat_lodging": round(parts["sat_lodging"], 4),
            "eff_lodging": round(parts["eff_lodging"], 4)})
res.pop("moves", None)
with open(os.path.join(out, f"result_{seed}.json"), "w") as f:
    f.write(json.dumps(res) + "\n")
print(json.dumps({k: res[k] for k in ("seed", "eff_weight", "objective", "satisfaction", "efficiency", "lodging_fulfilment", "motel_bed_rounds")}))
