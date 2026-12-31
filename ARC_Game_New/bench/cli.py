"""Benchmark CLI: python -m bench [options].

Runs N full games per model (or per baseline policy), each in a fresh headless Unity process, and
writes <out>/episodes.jsonl (one record per game) and <out>/summary.json. Episodes run
concurrently across --workers, each on its own port.

    python -m bench --models qwen3:4b --base-url http://127.0.0.1:11434/v1 --episodes 4 --seed 7000
    python -m bench --policy rules --episodes 8 --seed 7000
    python -m bench --validate          # one 2-decision no-op game: checks the build and ports
"""
from __future__ import annotations

import argparse
import json
import os
import queue
import re
import sys
from concurrent.futures import ThreadPoolExecutor, as_completed
from pathlib import Path

from bench.baselines import POLICIES
from bench.episode import RunConfig, run_episode
from bench.images import MAP_GRID_JSON
from bench.llm import LocalOptions
from bench.results import aggregate, log_wandb, print_table
from cora import prompts as cora_prompts
from cora.env.unity_process import default_exe
from cora.llm import Provider, ProviderSpec, client_for

BASE_PORT = 9900

# Cross-vendor flagships available on the CMU gateway (edit via --models).
DEFAULT_MODELS = [
    "us.anthropic.claude-opus-4-8",
    "us.anthropic.claude-sonnet-4-6",
    "gpt-5.5",
    "gpt-5.4-pro",
    "gemini/gemini-3.1-pro-preview",
    "gemini-2.5-pro",
]


def parse_args(argv=None):
    ap = argparse.ArgumentParser(prog="python -m bench", description=__doc__.split("\n\n")[0])
    ap.add_argument("--policy", choices=["llm", "decision", "noop", *POLICIES], default="llm",
                    help="llm = benchmark the --models; otherwise a baseline (no API): "
                         + ", ".join(POLICIES) + "; noop does nothing")
    ap.add_argument("--models", default=",".join(DEFAULT_MODELS))
    ap.add_argument("--decision-schema", choices=["v1", "v2"], default="v1",
                    help="--policy decision: v1 asks one build question per turn, v2 one per free site")
    ap.add_argument("--decision-no-rules", action="store_true",
                    help="--policy decision: give the model only the observation, not the rules text")
    ap.add_argument("--episodes", type=int, default=20)
    ap.add_argument("--rounds", type=int, default=40,
                    help="decision cap per game; a full game is 29 decisions and ends on its own")
    ap.add_argument("--workers", type=int, default=1)
    ap.add_argument("--seed", type=int, default=None,
                    help="base seed; episode i plays seed+i, so two runs with one --seed play the same "
                         "scenarios (paired comparisons). Omit for unseeded games.")
    ap.add_argument("--seeds", default=None,
                    help="comma-separated seeds or a file with one per line; episode i plays the i-th seed "
                         "(overrides --seed and --episodes)")
    ap.add_argument("--out", default="benchmark_results")
    ap.add_argument("--resume", action="store_true",
                    help="keep the finished games already in <out>/episodes.jsonl and play only the rest "
                         "(a game that ended in an error is played again)")
    ap.add_argument("--validate", action="store_true")
    # v7.1 harness fixes. A refused call no longer stops the rest of the turn (always on). The two
    # knobs below default OFF, so a run matches the paper (bench-icml) runs; turn them on for ablations.
    ap.add_argument("--feedback", dest="feedback", action="store_true",
                    help="tell the model which of its last turn's calls did not run (no effect with the "
                         "human-parity observation, whose 'last turn:' line already says so)")
    ap.add_argument("--retries", type=int, default=0,
                    help="re-asks per decision when an LLM reply is cut off or has calls that cannot "
                         "run as written (default 0; game refusals are never retried)")
    # prompt and observation
    ap.add_argument("--prompt", default=cora_prompts.DEFAULT_PACK,
                    help="prompt pack: a name in prompts/ (" + ", ".join(cora_prompts.list_packs())
                         + ") or a path to a pack JSON; recorded per episode with its prompt_sha")
    ap.add_argument("--ablate", default="",
                    help="rule ablation of the rendered prompt: R07 | R07,R09 | R07_P1_direct "
                         "(cora/prompt_ablation.py)")
    ap.add_argument("--no-impacts", dest="impacts", action="store_false",
                    help="hide task choices' impacts from the observation (ablation)")
    ap.add_argument("--info-only-tasks", action="store_true",
                    help="flag tasks with no choices (reports, alerts) as information only, nothing "
                         "to answer (as the GUI officers see them)")
    ap.add_argument("--obs_encoding", choices=["json", "compact", "delta"], default="compact",
                    help="compact = the text observation (default); json = the observation dict as "
                         "JSON; delta = compact with the facilities block diffed against the previous "
                         "turn (for --history > 1; at K=1 it is compact)")
    ap.add_argument("--history", type=int, default=1,
                    help="turns the model sees including the current one; 1 = stateless")
    ap.add_argument("--image_mode", choices=["none", "synthetic", "real"], default="none",
                    help="decision-time image: synthetic dashboard, or a real frame (render build)")
    ap.add_argument("--obs", action="append", default=[], metavar="SETTING=on|off",
                    help="observation setting that beats the prompt pack, e.g. --obs text_map=off "
                         "--obs morning_report=off (cora.observation.ObsConfig; repeatable)")
    ap.add_argument("--transfers", choices=["manual", "task_only"], default="task_only",
                    help="task_only (default) = transfers only through task choices, as in the GUI; "
                         "manual = standalone transfer tool as well")
    ap.add_argument("--env", choices=["unity", "sim"], default="unity",
                    help="unity = the headless build (default; the scores to report); sim = the "
                         "surrogate (oracle.sim): no Unity process, ~1 ms a turn, default map only")
    ap.add_argument("--map-config", default=None,
                    help="map JSON for every game, or 'none' for the scene's built-in layout "
                         "(default: the build's pinned map)")
    # model endpoint and sampling
    ap.add_argument("--base-url", default=None,
                    help="OpenAI-compatible endpoint (vLLM, Ollama); default = the CMU gateway")
    ap.add_argument("--api-key", default=None,
                    help="key for --base-url (or set ARC_API_KEY, which `ps` does not show)")
    ap.add_argument("--temperature", type=float, default=None,
                    help="sampling temperature (clamped to 1.0 for Anthropic models); default = vendor's")
    ap.add_argument("--reasoning_effort", choices=["none", "low", "medium", "high", "xhigh"], default="low",
                    help="local servers (--base-url) only: forwarded as reasoning_effort; 'none' "
                         "turns thinking off on Ollama reasoning models")
    ap.add_argument("--max_tokens", type=int, default=None,
                    help="local servers only: total generation budget (reasoning + answer)")
    ap.add_argument("--tool-rounds", type=int, default=1,
                    help="local servers only: model replies per decision; >1 lets a sequential tool "
                         "caller (gpt-oss) keep calling after each queued call (bench.llm.LocalOptions)")
    ap.add_argument("--no-thinking", action="store_true",
                    help="local servers only: chat_template_kwargs enable_thinking=false (Qwen "
                         "templates move the reasoning out of the visible content)")
    ap.add_argument("--briefing-images", default=None, metavar="DIR",
                    help="pin every image in DIR (sorted) as a user message after the system prompt, "
                         "e.g. prompts/tutorial_pages_v1 with --prompt tutorial_images_v1")
    ap.add_argument("--keep-reasoning", action="store_true",
                    help="local servers only, with --history > 1: replay earlier replies' reasoning "
                         "(needs a server template that renders it; bench.llm.LocalOptions)")
    ap.add_argument("--base-port", type=int, default=BASE_PORT,
                    help="first gym port; workers use base..base+workers-1")
    ap.add_argument("--wandb", action="store_true", help="log results to Weights & Biases")
    ap.add_argument("--wandb-project", default="cpulling/CORA_RL")
    return ap.parse_args(argv)


def _client(args):
    """The LLM client (None for baselines). ARC_ANTHROPIC_NATIVE=1 uses the native Anthropic SDK,
    which supports prompt caching."""
    if args.policy == "decision":            # a /v1/systemone decision-model server (bench.decision)
        from bench.decision import Client
        if not args.base_url:
            sys.exit("--policy decision needs --base-url (the decision model's /v1/systemone server)")
        return Client(args.base_url, args.api_key or os.environ.get("ARC_API_KEY"))
    if args.policy != "llm":
        return None
    api_key = args.api_key or os.environ.get("ARC_API_KEY")
    if os.environ.get("ARC_ANTHROPIC_NATIVE") == "1":
        return client_for(Provider.anthropic, api_key)
    if args.base_url:
        return client_for(ProviderSpec("openai", args.base_url, None), api_key)
    return client_for(Provider.cmu_gateway, api_key)


def _obs_overrides(items):
    """--obs SETTING=on|off -> {setting: bool}."""
    out = {}
    for item in items:
        key, _, val = item.partition("=")
        if val not in ("on", "off"):
            raise SystemExit(f"--obs {item!r}: expected SETTING=on or SETTING=off")
        out[key.strip()] = val == "on"
    return out


def _wandb_condition(args):
    """The experiment cell, so each cell is its own WandB run group."""
    return (f"img-{args.image_mode}_tools"
            + ("" if args.impacts else "_noimpacts")
            + ("_infoonly" if args.info_only_tasks else "")
            + ("" if args.reasoning_effort == "low" else f"_eff-{args.reasoning_effort}")
            + ("" if args.transfers == "manual" else "_xfer-task_only")
            + f"_prompt-{os.path.splitext(os.path.basename(args.prompt))[0]}"
            + (f"_ablate-{args.ablate}" if args.ablate else "")
            + ("" if args.obs_encoding == "json" else f"_obs-{args.obs_encoding}")
            + "".join(f"_{s}" for s in args.obs)
            + ("" if args.history == 1 else f"_k{args.history}")
            + ("" if args.temperature is None else f"_temp-{args.temperature}"))


def main(argv=None):
    args = parse_args(argv)
    need_render = args.image_mode == "real" and args.policy == "llm"
    if args.env != "sim" and not Path(default_exe(render=need_render)).exists():
        sys.exit(f"Build not found: {default_exe(render=need_render)}")
    if args.image_mode == "synthetic" and not Path(MAP_GRID_JSON).exists():
        sys.exit(f"Synthetic mode needs the tile grid: {MAP_GRID_JSON} (python -m bench.export_map_grid)")

    seeds = None
    if args.seeds:
        src = open(args.seeds).read() if os.path.exists(args.seeds) else args.seeds
        seeds = [int(x) for x in re.split(r"[,\s]+", src) if x.strip()]
        args.episodes = len(seeds)
    outdir = Path(args.out); outdir.mkdir(parents=True, exist_ok=True)
    ulog_dir = outdir / "unity_logs"; ulog_dir.mkdir(exist_ok=True)
    local = None
    if args.base_url:
        local = LocalOptions(reasoning_effort=args.reasoning_effort, max_tokens=args.max_tokens,
                             chat_template_kwargs={"enable_thinking": False} if args.no_thinking else None,
                             tool_rounds=args.tool_rounds, keep_reasoning=args.keep_reasoning)
    cfg = RunConfig(policy="noop" if args.validate else args.policy,
                    rounds=2 if args.validate else args.rounds,
                    prompt=args.prompt, ablation=args.ablate, show_impacts=args.impacts,
                    info_only_tasks=args.info_only_tasks,
                    manual_transfers=args.transfers == "manual", obs_encoding=args.obs_encoding,
                    history=args.history, image_mode=args.image_mode, temperature=args.temperature,
                    local=local, decision_rules=not args.decision_no_rules, decision_schema=args.decision_schema, base_seed=args.seed, seeds=seeds, map_config=args.map_config, log_dir=str(ulog_dir),
                    backend=args.env, obs_overrides=_obs_overrides(args.obs),
                    briefing_dir=args.briefing_images, call_feedback=args.feedback, retries=args.retries)
    port_pool = queue.Queue()
    for w in range(args.workers):
        port_pool.put(args.base_port + w)

    if args.validate:
        rec = run_episode("validate", 0, cfg, None, port_pool)
        print(json.dumps(rec.get("summary") or {"error": rec.get("error")}, indent=2))
        return

    client = _client(args)
    models = ([m.strip() for m in args.models.split(",") if m.strip()] if args.policy in ("llm", "decision")
              else [args.policy])
    jobs = [(m, e) for m in models for e in range(args.episodes)]
    print(f"=== Benchmark: {len(models)} model(s) x {args.episodes} episodes = {len(jobs)} games, "
          f"{args.workers} worker(s) ===")
    print(f"    models: {models}")
    if args.policy == "llm":
        print(f"    prompt: {args.prompt}{' (ablation ' + args.ablate + ')' if args.ablate else ''}; "
              f"observation: {args.obs_encoding}, history {args.history}, image {args.image_mode}; "
              f"transfers: {args.transfers}")
        print(f"    endpoint: {args.base_url or 'CMU gateway'}"
              + (f" (reasoning_effort={local.reasoning_effort}, max_tokens={local.max_tokens}"
                 f"{', enable_thinking=false' if args.no_thinking else ''})" if local else ""))

    jsonl = outdir / "episodes.jsonl"
    records = []
    if args.resume and jsonl.exists():
        # a requeued job: keep the finished games (matched on model and episode index) and play the rest
        for line in jsonl.read_text().splitlines():
            try:
                rec = json.loads(line)
            except ValueError:
                continue    # a line cut off when the job was stopped
            if not rec.get("error") and (rec.get("model"), rec.get("episode")) in set(jobs):
                records.append(rec)
        done = {(r.get("model"), r.get("episode")) for r in records}
        jobs = [j for j in jobs if j not in done]
        print(f"    resume: {len(records)} finished games kept, {len(jobs)} to play")
    with open(jsonl, "w") as fh, ThreadPoolExecutor(max_workers=args.workers) as ex:
        for rec in records:
            fh.write(json.dumps(rec) + "\n")
        fh.flush()
        futs = {ex.submit(run_episode, model, ep, cfg, client, port_pool): (model, ep) for model, ep in jobs}
        for fut in as_completed(futs):
            model, ep = futs[fut]
            rec = fut.result()
            records.append(rec)
            fh.write(json.dumps(rec) + "\n"); fh.flush()
            s = rec.get("summary") or {}
            err = rec["error"].splitlines()[0] if rec.get("error") else ""
            print(f"  done {model} ep{ep}: score={s.get('finalScore')} sat={s.get('finalSat')} "
                  f"food={s.get('foodFulfillRate')} lodg={s.get('lodgingFulfillRate')} {'ERR: ' + err if err else ''}")

    agg = aggregate(records)
    for name, row in agg.items():
        # The game that played (unity / sim) and where each decision's time went.
        recs = [r for r in records if r.get("model") == name]
        rounds = [rd for r in recs for rd in r.get("rounds") or []]
        if isinstance(row, dict):
            row["env"] = args.env
            if rounds:
                row["meanPolicySecondsPerTurn"] = round(sum(rd.get("policy_s", 0) for rd in rounds) / len(rounds), 4)
                row["meanEnvSecondsPerTurn"] = round(sum(rd.get("env_s", 0) for rd in rounds) / len(rounds), 4)
    (outdir / "summary.json").write_text(json.dumps(agg, indent=2))
    print_table(agg)
    print(f"\nPer-episode: {jsonl}\nSummary:     {outdir / 'summary.json'}")
    if args.wandb:
        log_wandb(records, args.wandb_project, _wandb_condition(args), args.episodes, args.rounds)


if __name__ == "__main__":
    main()
