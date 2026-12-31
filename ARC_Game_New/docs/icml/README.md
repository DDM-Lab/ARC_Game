# ICML 2027 benchmark: shared workspace

The shared working space for the CORA benchmark paper (abstract Jan 14, full paper Jan 22), for both
authors and for any coding agent working on it. **Agents: read this folder before running or analysing
anything, and update it when you start, finish or abandon a run.**

| File | What it holds | Who updates it |
|---|---|---|
| [EXPERIMENTS.md](EXPERIMENTS.md) | every run: arm, config, where it ran, job, status, result, output path | whoever launches or finishes a run |
| [HYPOTHESES.md](HYPOTHESES.md) | open questions and what result would settle each; the claims the paper may make | anyone; mark what the data settled |
| [RUNBOOK.md](RUNBOOK.md) | how to launch each kind of arm, cluster rules, how to check a run | when a launcher changes |

## Ground rules

- **Canonical config** (the main table): `minimal_v8` prompt (sha `26ef1240946c`), the human-parity
  observation, `ENV=sim` with `CORA_STUDY_RULES=1` (waste counted), the 119 human seeds
  (`bench/seeds/human_c0_c1.txt`: 50 C0 + 69 C1), 29 decisions per game. Score = satisfaction +
  efficiency (0-2).
- **The prompt and observation are frozen.** The playtests ran on v8; any change would need a full
  rerun and make the human comparison unfair. Other prompts are separate arms with their own pack
  (`prompts/*.json`) and output folder.
- **Every run records its config** in each `episodes.jsonl` line (`prompt_sha`, `obs_encoding`,
  `history`, `max_tokens`, ...). Compare arms only on matching seeds (paired differences).
- **One source of truth:** edit the launchers here (`ops/icml/`, `ops/benchmark_*.sbatch`); cluster code
  copies are rsynced from this branch, never edited in place.
- **Cluster etiquette:** no work on login nodes (only ls/cat/squeue/sacct/sbatch); downloads and
  deletions go through CPU sbatch jobs. Auton caps a user at 50 queued jobs and ~2 TB scratch.
- **Human play data is not in this repo** (the repo is public): per-game human scores, raw playtest logs and
  session ids are shared separately; only the seed lists (`bench/seeds/`) and summary scores live here.
- **Secrets:** gateway and WandB keys stay in your own files/env vars; never in this repo or a log.
