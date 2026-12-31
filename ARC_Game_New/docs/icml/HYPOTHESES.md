# Hypotheses and open questions

Status: **open** (no data yet), **leaning** (partial data), **settled** (enough data; cite the run).
Numbers are means over the 119 human seeds unless noted; paired = difference on the same seeds (± SE).

## H1. Search on the simulator beats every LLM, and the rules baseline beats most of them
- **settled (open-weight), open (frontier).** Rules 1.713; MCTS fair 64k 1.813; RHEA clairvoyant 64k
  1.859. Best open-weight Qwen3.8-27B 1.360. Frontier pilot so far: GPT-6.1 Terra 1.539, Gemini-4
  Hydrogen 1.476, Haiku 5.5 1.292 (partial). Pending: frontier on all 119 seeds.

## H2. LLMs land inside the human range, mostly above the median human
- **leaning.** Humans: C0 0.993, C1 1.113 (all players); bottom 50% 0.655/0.820, top 50% 1.330/1.414,
  top 10% 1.453/1.622. Qwen3.5-4B 1.226, 9B 1.295, 27B 1.360 sit between the human mean and top 10%.
  Pending: seed-matched band table (band seeds vs model on those seeds).

## H3. Thinking does not help on this task at these sizes
- **leaning.** Qwen3.5-4B think 1.203 vs no-think 1.226; 9B 1.315 vs 1.295. Pending: 27B thinking
  (running), frontier effort sweep (none/low/high on Haiku 5.5, one GPT, one Gemini).

## H4. Memory (turns of history) does not help; keeping old reasoning does not help either
- **leaning.** 4B no-think K=1/2/4/8/32: 1.226/1.226/1.203/1.200/1.225 (paired all within ~0.03).
  4B think K=4 dropped 1.192, kept 1.182; 9B think K=2 dropped 1.313, kept 1.317. Pending: 9B think K=4
  kept/dropped, 4B think K=2.

## H5. Given only what humans got (the tutorial), models do worse than with v8, and do not learn it over a game
- **leaning.** 4B no-think K=1: v8 1.226, tutorial text 1.094, tools-only 1.065, tutorial images 0.939.
  The tutorial text barely beats no instructions (+0.029 ± 0.021); the images arm is below tools-only.
  Learning within a game = the K=32 history arms (pending: tutorial text/images/tools with K=32,
  thinking on, 9B, 27B). Caveat: the tool JSON schemas themselves state a few mechanics.

## H6. A small decision model with calibrated probabilities can rival large LLMs (and drive search)
- **open.** 3-game smokes on v8: IVE-4B 1.25, GLiDE-2B 0.99, MOBIUS-1 Flash 0.96, GLiDE-9B 0.76,
  Perplexity Flash 0.65. Full 119-seed runs queued; 27B decision models (GLiDE-27B, Perplexity 27B)
  run split over 2 A6000s. Next: calibration (ECE) on game questions; decision model as the PUCT prior /
  rollout sampler in MCTS over the simulator.

## H7. Frontier models through the decision interface
- **open.** Token probabilities are not available through the CMU gateway (only GPT-6.1 Terra returns
  top-1; Anthropic none; Gemini refuses). Would need verbalized probabilities or sampled answers.
