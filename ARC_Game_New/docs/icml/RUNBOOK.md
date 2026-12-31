# Runbook: launching and checking ICML benchmark arms

All commands assume this branch (`bench-icml`) checked out, `ARC_Game_New/` as the working directory,
and on Auton `C=/zfsauton/scratch/$USER/CORA` with the code rsynced to `$C/code_icml`:

    rsync -a --exclude Assets --exclude Library ./ auton:$C/code_icml/     # bench/ cora/ oracle/ ops/ prompts/ ...

Never edit `$C/code_icml` in place; edit here and rsync. Every launcher is resumable (`RESUME=1` /
`--resume`): resubmitting replays only errored or missing games.

## Baselines (CPU)

    CORA_STUDY_RULES=1 python -m bench --policy rules --env sim --seeds bench/seeds/human_c0_c1.txt --workers 16 --out <dir>
    # --policy noop | rules | greedy-1 | greedy-2 | greedy-3

## Search (CPU, Auton partition cpu / qos qos_cpu)

    CORA_STUDY_RULES=1 SEEDS_FILE=bench/seeds/human_c0_c1.txt NPROC=16 \
      python ops/icml/run_search.py . <out dir> mcts:fair:64000:0 rhea:clairvoyant:64000:0 uct-f7:fair:64000:0

Settings are `algo:info:budget:search_seed`; `fair` = the agent sees what a player sees, `clairvoyant`
= it knows the future arrivals. Shard across jobs on a CPU node (16 cores, 32 GB, up to 2 days).

## Open-weight LLMs (vLLM, Auton A6000s)

    ops/icml/submit_llm.sh q35_4b Qwen/Qwen3.5-4B <HF_HOME> 1 0          # think off
    ops/icml/submit_llm.sh q38_27b Qwen/Qwen3.8-27B <HF_HOME> 2 1        # TP=2, think on
    HISTORY=4 KEEP_REASONING=1 ops/icml/submit_llm.sh q35_4b ...         # memory arms
    PROMPT=tutorial_text_v2 HISTORY=32 HIST_LEN=131072 ops/icml/submit_llm.sh ...
    PROMPT=tutorial_images_v2 BRIEFING_IMAGES=$C/code_icml/prompts/tutorial_pages_v1 ops/icml/submit_llm.sh ...

Gotchas: `--export=VAR` on sbatch breaks these jobs (export, then plain sbatch, as the scripts do);
K=32 history overflows 65k context on a few games (use HIST_LEN=131072); gpu27 had CUDA errors on
Dec 30 (`--exclude=gpu27`). When the 50-job cap is hit, append the command to `$C/icml/queue.txt` and
run `ops/icml/feed_queue.sh` every few minutes.

## Decision models (Auton)

    export CORA_STUDY_RULES=1 ARC_GAME_PATH=$C/code_icml ENV=sim PROMPT=minimal_v8 \
           SEEDS=$C/code_icml/bench/seeds/human_c0_c1.txt RESUME=1 SCHEMA=v2 \
           MODEL_NAME=ive-4b CKPT=<checkpoint dir> BACKEND=ive OUT=$C/icml/decision/ive-4b_v2
    sbatch -J icml_dm_ive-4b -t 8:00:00 ops/benchmark_decision.sbatch

Backends: `glide` (Fastino's own server), `glide2` (GLiDE-27B split over 2 GPUs; add
`--gres=gpu:a6000:2`), `ive`, `pplx` / `pplx2` (Perplexity Decider; 27B over 2 GPUs), `hf` (remote-code
`.decide()`, MOBIUS), `tdecision` (vLLM + T-Tech's adapter), `llm` (any chat LLM scored from vLLM
logprobs, `ops/serve_llm_decision.py`). Model servers run in the env named by `DM_PY` (torch 2.14 cu130,
transformers 5.17, fla 0.5.2). Smoke first with `SEEDS=8570238,22616815,74012704 WORKERS=3`.

## Frontier models (CMU AI gateway; any machine, no GPU)

    export ARC_API_KEY=<your gateway key>          # keep it out of the repo and of logs
    ops/icml/run_gateway.sh us.anthropic.claude-haiku-5-5 low 4

Output `benchmark_results/icml_gateway/<model>_eff-<effort>/episodes.jsonl` (gitignored). List models
with `curl -H "Authorization: Bearer $ARC_API_KEY" https://ai-gateway.andrew.cmu.edu/v1/models`.

## Checking a run

    python - <<'PY'
    import json, statistics as st
    rs = [json.loads(l) for l in open("<out>/episodes.jsonl")]
    ok = [r for r in rs if r.get("summary") and not r.get("error")]
    print(len(rs), "games,", len(rs) - len(ok), "errors, mean", st.mean(r["summary"]["finalScore"] for r in ok))
    print({k: ok[0].get(k) for k in ("prompt_sha", "obs_encoding", "history", "max_tokens", "human_parity")})
    PY

Check `prompt_sha` (v8 = `26ef1240946c`) and that `error` is empty before reporting a number; compare
arms as paired differences on the same seeds. Then add the row to EXPERIMENTS.md.
