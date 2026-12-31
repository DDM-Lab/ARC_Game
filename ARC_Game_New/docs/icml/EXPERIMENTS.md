# Experiment log

One row per arm. Canonical config unless the arm says otherwise (see README). Scores are means over
games finished without error; `n` = games done / 119. Paths: Auton `$C=/zfsauton/scratch/cpulling/CORA`.
Only runs on the paper's code and config (from 2026-12-30 on) belong here; older results are not
comparable and are left out. Update the row when a run starts, finishes or is dropped; put anything longer in HYPOTHESES.md.
Last full update: 2026-12-30 22:20 ET.

## Baselines and search (CPU, oracle.sim)

| Arm | n | Score | Output |
|---|---|---|---|
| noop | 119 | 0.000 | `$C/icml/c0c1/baselines/` |
| greedy-1 / greedy-2 | 119 / 108 | 0.413 / 1.157 | `$C/icml/c0c1/baselines/` |
| rules (no budget gate) | 119 | 1.713 | `$C/icml/c0c1/baselines/` |
| MCTS fair 16k / 64k | 119 / 119 | 1.802 / 1.813 | `$C/icml/c0c1/search/` |
| MCTS clairvoyant 64k | 119 | 1.837 | `$C/icml/c0c1/search/` |
| RHEA fair 16k / 64k | 119 / 119 | 1.781 / 1.791 | `$C/icml/c0c1/search/` |
| RHEA clairvoyant 64k | 119 | 1.859 | `$C/icml/c0c1/search/` |
| UCT-f7 fair 64k | 119 | 1.799 | `$C/icml/c0c1/search/` |

## Open-weight LLMs (vLLM on Auton, `ops/icml/submit_llm.sh`)

Output `$C/icml/llm/<tag>_<suffix>/episodes.jsonl`.

| Arm (tag_suffix) | Model | Status | n | Score |
|---|---|---|---|---|
| q25_3b_nothink | Qwen2.5-3B-Instruct | done | 119 | 0.349 |
| q3_4b_2507_nothink | Qwen3-4B-Instruct-2507 | done | 119 | 1.284 |
| q35_4b_nothink | Qwen3.5-4B | done | 119 | 1.226 |
| q35_4b_think | Qwen3.5-4B | done | 119 | 1.203 |
| q35_9b_nothink | Qwen3.5-9B | done | 119 | 1.295 |
| q35_9b_think | Qwen3.5-9B | done | 119 | 1.315 |
| q38_27b_nothink | Qwen3.8-27B (TP=2) | done | 119 | 1.360 |
| q38_27b_think | Qwen3.8-27B (TP=2) | resubmitted 176606 (quota crash at 56) | 56 | — |
| Qwen4-35B-A3B (all arms) | weights in `$S/hf_cache` | not started | | |

### History (HISTORY=K; `_keep` = earlier turns keep their reasoning)

| Arm | n | Score | Paired vs K=1 |
|---|---|---|---|
| q35_4b_nothink_h2 / h4 / h8 / h32 | 119 each | 1.226 / 1.203 / 1.200 / 1.225 | -0.000 / -0.023 / -0.026 / -0.001 (±~0.02) |
| q35_4b_think_h4 / h4_keep | 119 / 119 | 1.192 / 1.182 | -0.011 / -0.021 (±0.016) |
| q35_4b_think_h2 / h2_keep | resumed (176492/176493) | — | |
| q35_9b_think_h2 / h2_keep | 119 / 119 | 1.313 / 1.317 | -0.003 / +0.002 (±~0.02) |
| q35_9b_think_h4 / h4_keep | 119 / pending | 1.290 / — | -0.026 ± 0.023 / — |

### Information arms (no v8 prompt; PROMPT=<pack>)

| Arm | Pack (sha) | n | Score | Paired vs v8 |
|---|---|---|---|---|
| q35_4b_nothink_tutorial_text_v2 | tutorial_text_v2 (c56f38e3c717) | 119 | 1.094 | -0.132 ± 0.022 |
| q35_4b_nothink_tools_only_v1 | tools_only_v1 (bbf2c0d65d9f) | 119 | 1.065 | -0.161 ± 0.016 |
| q35_4b_nothink_tutorial_images_v2 | tutorial_images_v2 (7e3c5ffac8c7) + 49 screens | 119 | 0.939 | -0.287 |
| text / tools / images x {4B think, 9B, 27B} x {K=1, K=32} | | queued / running | | |

## Decision models (`ops/benchmark_decision.sbatch`, SCHEMA=v2)

Output `$C/icml/decision/<name>_v2/` (smokes: `smoke_<name>/`, 3 seeds).

| Model | Backend | Smoke (3 games) | Full 119 |
|---|---|---|---|
| IVE-4B (Illuin) | ive | 1.254 | running: 48 games, 1.204 |
| GLiDE-2B (Fastino) | glide | 0.993 | running: 72 games, 1.003 |
| MOBIUS-1 Flash 9B | hf | 0.959 | done: 119, 1.018 ± 0.014 (24% empty turns) |
| GLiDE-9B | glide | 0.762 | rerun 176638 (first try: every game timed out at 8 workers; now 6 workers, CORA_DM_TIMEOUT=1200) |
| Perplexity Decider Flash 4B | pplx | 0.653 | done: 119, 0.784 ± 0.021 (25% empty turns) |
| T-Decision-1-4B (T-Tech) | tdecision (vLLM + their adapter) | queued | |
| GLiDE-27B | glide2 (2 A6000s, ops/glide_split.py) | queued | |
| Perplexity Decider 27B | pplx2 (2 A6000s) | queued | |
| Clef / Clef-flash / JEV-9B | | dropped Dec 30 (older; add only if a slot is free) | |

## Frontier (CMU gateway, `ops/icml/run_gateway.sh`, effort low, max_tokens 16000)

Pilot started 2026-12-30 19:55 ET from cpulling's Mac (4 workers each), bench-icml code.

| Model | Status | n | Score so far |
|---|---|---|---|
| openai/gpt-6.1-terra | done | 119 | 1.524 |
| gemini/gemini-4-hydrogen | done | 119 | 1.460 |
| us.anthropic.claude-haiku-5-5 | done | 119 | 1.286 |
| openai/gpt-6.1-sol | done | 119 | 1.428 |
| us.anthropic.claude-sonnet-5 (no Sonnet 5.5 on the gateway) | done | 119 | 1.399 |
| gemini/gemini-4-carbon | running | 87 | 1.651 |
| Opus 5.5, GPT-6.3 Astra, Gemini-4 Argon, Kimi K3 | top tier, after a cost estimate | | |


## Humans (playtests, GUI final scores with waste)

| Group | C0 (50 games) | C1 (69 games) |
|---|---|---|
| all | 0.993 | 1.113 |
| bottom 50% / top 50% / top 10% | 0.655 / 1.330 / 1.453 | 0.820 / 1.414 / 1.622 |

## Queued or running on Auton now (2026-12-30 21:00 ET)

- Decision models, full 119: GLiDE-2B, GLiDE-9B, IVE-4B (running); MOBIUS-1 Flash, Perplexity Flash (pending).
  Smokes pending: GLiDE-27B (glide2), Perplexity 27B (pplx2), T-Decision-1-4B.
- Qwen3.8-27B thinking v8 (running).
- History: 4B think h2 / h2_keep, 9B think h4_keep (pending).
- Decision models running: GLiDE-2B, GLiDE-9B, IVE-4B, MOBIUS-1 Flash.
- Information arms (tutorial_text_v2, tutorial_images_v2, tools_only_v1), pending:
  - 4B no-think K=32; 4B think K=1 and K=32;
  - 9B no-think and think, K=1 and K=32;
  - 27B no-think, K=1 and K=32.

## Planned, not launched yet

Priority A (abstract numbers):
- [ ] Frontier on all 119 seeds: finish the pilot (Terra, Hydrogen, Haiku 5.5), then Opus 5.5, GPT-6.3 Astra,
      GPT-6.1 Sol, Gemini-4 Argon/Carbon, Kimi K3 (gateway cost: estimate first).
- [ ] Qwen4-35B-A3B (TP=2, weights downloaded) on v8, thinking on/off.
- [ ] Remaining open-weight on v8: Qwen3-8B, Qwen3.5-35B-A3B, gpt-oss-20b (tool-rounds 8).
- [ ] Finish search cells with partial n: MCTS/RHEA fair 4k, RHEA clairvoyant 16k, UCT-f7 16k; greedy-2 (108/119), greedy-3.
- [ ] Seed-matched human-band table (agents scored on each band's own seeds).

Priority B (full paper):
- [ ] Thinking ablation, frontier: effort none / low / high on Haiku 5.5, one GPT, one Gemini.
- [ ] Information arms with 27B thinking; video-style tutorial arm (VideoJev, deferred).
- [ ] Observation ablation: v7 vs v8 on 4-5 models.
- [ ] Prompt-section ablation (which v8 sections matter).
- [ ] Decision models: calibration (ECE, argmax-best) on game questions; latency per decision.
- [ ] Frontier through the decision interface (verbalized probabilities or sampled answers; H7).
- [ ] Unity spot check: 8 games per family replayed on the Unity build (simulator parity).
- [ ] Cost and latency per game (bench/model_pricing.csv).

Stretch (after A/B):
- [ ] RL fine-tuning (GRPO / PPO with critic) of Qwen3.5-4B on the simulator, v8; SFT on search games;
      critic warm-start from search games; search games mixed into the batch.
- [ ] Search-assisted training (expert iteration on MCTS/RHEA targets).
- [ ] Decision model as the PUCT prior / basket sampler in MuZero-style MCTS over the simulator
      (headline candidate: a 2-4B decision model + search beating 27B/frontier LLMs).
- [ ] A "learner" model that writes the simulator from the rules, scored with the parity replays.
