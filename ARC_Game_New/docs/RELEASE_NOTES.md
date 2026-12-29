# bench-v7.1 (Dec 2026): the benchmark frozen for the ICML 2027 runs

Same game rules (study 1.0.2) and score as below; what changed is how the harness treats calls
and what the prompt says.

- **Harness v7.1** (`cora.executor`, `bench`): every call of a turn runs, also after one is
  refused (before, a refused `train` call silently cancelled every later train and staff call
  in that turn); the next user message starts with `Last turn:`, saying which calls did not run
  and why (`--no-feedback` turns it off); a reply with no parseable call is retried
  (`--retries`, default 1) and a reply cut off at the token limit is recorded as truncated, not
  as a deliberate "do nothing". Episode records carry `harness: "v7.1"`, `call_feedback`,
  and `retriedTurns` / `truncatedTurns` / `invalidCalls` in the summary.
- **Default prompt `minimal_v7_1`** (`cora.prompts.DEFAULT_PACK`, `prompt_sha cf29cae718c4`
  task_only/typed): `minimal_v7` with satisfaction described as the four parts the score counts
  (waste is reported, not scored) and the `Last turn:` feedback explained. RL launchers inherit
  the default too; pass `minimal_v7` to reproduce the Oct 2026 runs.
- **Unity build: gym timestep 0.2 s.** The Linux headless build to use is the one built Oct 16
  from 82b3ffef (`GlobalClock`: 0.2 s default, `-gymFixedDelta` override); the Unity sources are
  unchanged from there to this tag. Earlier Linux builds (e.g. Oct 13) run at a fixed 0.3 s and
  do not match the surrogate's 0.2 s default. With the 0.2 s build the surrogate is exact:
  rules + 15% exploration games on seeds 8101-8103 match Unity at every stop and call by call
  (`tests/fixtures/sim_parity_dt02`, checked at 0.2 s by `tests/test_surrogate_parity_dt02.py`;
  the older fixtures stay at 0.3 s via `tests/conftest.py`), and rules on seeds 7000-7003 score
  the same on Unity and the surrogate.

# CORA release notes — study rules 1.0.2

This release brings the game, the LLM officers, the benchmark, the search agents and the RL
environment onto the study build's 1.0.2 rules, with one shared core (`cora/`) so that a
benchmark score, an RL return and a playtest are the same quantity. Start from the README; the
task-level guides are the skills in `.claude/skills/` (also readable as plain Markdown):

| Skill | For |
|---|---|
| `cora-benchmark` | scoring an LLM, a decision model, a baseline or a search agent, locally or on Auton |
| `cora-rl-training` | PPO on the Verlog fork (branch `release/cora-rl-v1`), resuming, diagnosing failures |
| `cora-surrogate-parity` | keeping the Python surrogate exact after a rules change |

## What changed

- **Surrogate backend.** `CoraEnv(backend="sim")` plays `oracle.sim.SimEnv`, a Python port of the
  headless build at ~1 ms a turn (Unity: ~2.8 s). On this release's build it matches Unity field
  by field at every stop of 6 captured games and gives the same final score on 32 replayed LLM
  games; before the 0.2 s vehicle-step change it matched all 4,217 replayed search plans.
- **Search agents** (`oracle.search`): MCTS and RHEA over macro-moves, UCT over sampled baskets
  (progressive widening `--alpha`, common random numbers `--crn`, tree reuse `--reuse`), and
  greedy-N. **Baselines:** `rules` is the reference; `greedy-1/2/3` (best basket N decisions
  ahead, surrogate only). `build-potential`, `combined` and `pareto` are retired.
- **Observation:** facilities print `pop+N` for people already on their way, which the game
  counts against free space.
- **Benchmark harness:** `--tool-rounds` for sequential tool callers (gpt-oss), harmony tool-name
  cleanup, `--decision-schema v1|v2`, `--env sim`, servers for JEV and for an LLM answering
  typed decision questions.
- **Playtest fixes** (Oct 7 Talos playtest): a task can be answered once (the +$50,000 Storm
  Funding could be booked twice) and delayed funds are no longer counted twice; officers offer
  and execute only full staffing; the stale "committed this phase" ledger is gone; officers see
  the room left to relocate into.

## Verification status

| Component | Status |
|---|---|
| Unit and parity tests | 273 passed, 2 skipped (`pytest`) |
| Reference baseline | rules, 32 games on the surrogate at this commit: 1.4984 (table below) |
| WebGL client | built from this commit (Unity 2022.3.62f3) |
| Surrogate vs Unity 1.0.2 | macOS headless build of this commit: 6 captured games (rules, 5-15% random baskets) exact field by field at every stop (`oracle.sim.obs_diff`); 32 LLM games (Linux build, Oct 18) exact final score |
| Verlog trainer path on the surrogate (CPU) | whole rules-policy games through `get_balrog_env`: rewards sum to the final score, equal to `python -m bench` on the same seed (`smoke_arc_game_env.py --backend sim --policy rules`) |
| PPO on Qwen3-4B, 4xA6000 | 2-step smoke passed on the surrogate (14k actor packing with fused kernels); a 60-step run reached step 9 before a full scratch disk failed its checkpoint write. **The release sbatch's own smoke and the 60-step run are pending: the Auton cluster is down.** |
| Playtest with Qwen3.8-27B officers on Talos | **pending Auton** (the officer model is served there) |

## Reference numbers (surrogate, seeds 7000-7031, 32 games each)

| Policy | Score |
|---|---|
| UCT-f7, 16k steps/decision, CRN 32 + reuse | 1.633 |
| MCTS, 64k | 1.607 |
| rules | 1.498 |
| Qwen3.5-35B-A3B | 1.22 |
| Qwen3.8-27B | 1.19 |
| Qwen3.8-27B answering typed decision questions (v1) | 1.09 |
| gpt-oss-20b (`--tool-rounds 8`) | 0.97 |
| Qwen3-4B | 0.84 |
| Clef / JEV-9B (v1) | 0.72 / 0.72 |

## Open questions for the team

- **Reward shaping vs task reward.** With the sbatch defaults (format penalty 0.05, semantic
  penalty 0.05 per refused call, +0.10 for a turn whose calls all execute) the rules policy
  collects −0.05 to +1.3 of shaping a game against a task score of ~1.5, and an empty turn — often
  the right move — costs 0.05.
- **Capacity refusals the GUI does not grey out.** Most refused task answers from strong models
  are capacity limits (casework site full, not enough shelter room, meals already scheduled) that
  human players also only learn by trying. Marking them unavailable for models would make the game
  easier for them than for people.
- **Decision models overspend.** Every decision model ends ~$470k-680k in debt under both schemas
  (rules ends +$632k): they serve demand and do not weigh cost.
- **Game text:** casework task descriptions read "Clients have been in shelter for Motel rounds"
  (a template substitution bug in the game, not the harness).
- **Waste can exceed kitchen output** (the Oct 7 playtest; BUG_REPORTS A1): kitchen leftovers
  still count as waste, and vehicle cargo or a closing kitchen can be counted twice. Needs a rules
  ruling.
