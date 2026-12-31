"""Re-run search agents on the surrogate and record per-decision score components (replay of the plan).
Game seeds: one per line in the file named by SEEDS_FILE (e.g. the human study games), else 7000-7031."""
import sys, os, json, subprocess, itertools
from multiprocessing import Pool
W, OUT, PY = sys.argv[1], sys.argv[2], sys.executable
# settings: "algo:info:budget:search_seed" ...; NPROC env sets the pool size
SETTINGS = [tuple(x.split(":")) for x in sys.argv[3:]]
NPROC = int(os.environ.get("NPROC", "12"))
def job(arg):
    (algo, info, budget, sseed), seed = arg
    tag = f"{algo}_{info}_{budget}_s{sseed}"
    d = f"{OUT}/{tag}"; os.makedirs(d, exist_ok=True)
    out = f"{d}/{seed}.json"
    if os.path.exists(out) and os.path.getsize(out) > 0: return tag, seed, "cached"
    plan = f"{d}/{seed}.plan.json"
    r = subprocess.run([PY, "-m", "oracle.search", str(seed), "--algo", algo, "--budget", budget,
                        "--info", info, "--search-seed", sseed, "--plan", plan, "--quiet"],
                       cwd=W, capture_output=True, text=True, env={**os.environ, "PYTHONPATH": W})
    if r.returncode: return tag, seed, "ERR " + r.stderr[-400:]
    sys.path.insert(0, W)
    from oracle.sim.env import SimEnv
    from cora import executor
    from cora.scoring import score_components
    from cora.env.game import DECISIONS
    p = json.load(open(plan))
    turns = p["calls"] if isinstance(p, dict) else p
    env = SimEnv(seed=seed, max_episode_steps=DECISIONS + 4, manual_transfers=False); env.reset()
    rounds = []
    for i, calls in enumerate(turns):
        _, (_, _, term, trunc, _) = executor.execute_turn(env, [(t, a) for t, a in calls])
        rounds.append({"r": i, "comps": score_components(env.game_state.get("rewardMetrics")),
                       "budget": (env.game_state.get("sessionData") or {}).get("budget")})
        if term or trunc: break
    json.dump({"seed": seed, "policy": tag, "rounds": rounds}, open(out + ".tmp", "w"))
    os.replace(out + ".tmp", out)
    return tag, seed, round(rounds[-1]["comps"]["score"], 4)
if __name__ == "__main__":
    # longest settings first so the pool drains evenly
    seeds = ([int(x) for x in open(os.environ["SEEDS_FILE"]).read().split()] if os.environ.get("SEEDS_FILE")
             else list(range(7000, 7032)))
    jobs = sorted(itertools.product(SETTINGS, seeds), key=lambda j: -int(j[0][2]))
    k, n = map(int, os.environ.get("SHARD", "0/1").split("/"))   # this job's share: every n-th game from k
    jobs = jobs[k::n]
    with Pool(NPROC) as pool:
        for res in pool.imap_unordered(job, jobs):
            print(*res, flush=True)
