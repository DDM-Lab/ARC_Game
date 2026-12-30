# Prompt packs

Every system prompt a model is given comes from a JSON file in this folder. To try a new prompt,
copy a pack, edit its text, and run the benchmark with it — no Python needed:

```bash
cp prompts/minimal_v7.json prompts/my_prompt.json      # then edit the "sections"
ops/run_benchmark.sh my_prompt gpt-5-mini 5
python -m cora.prompts my_prompt                          # print it exactly as the model sees it
```

| Pack | What it is |
|---|---|
| `minimal_v7` | the Oct 2026 study benchmark prompt (`prompt_sha 6992cc02aa02`, task_only/typed) and the RL prompt of the runs before bench-v7.1; name it to reproduce them |
| `minimal_v7_1` | **default** (`cora.prompts.DEFAULT_PACK`, since tag `bench-v7.1`; `prompt_sha cf29cae718c4`, task_only/typed): `minimal_v7` for harness v7.1 (Dec 2026): satisfaction described as the four parts the score counts (waste is reported, not scored), and calls that do not run are reported at the start of the next turn instead of "silently dropped". Use it with the v7.1 harness defaults (call feedback on) |
| `minimal_v7_1_decline` | E6 prompt arm (Dec 2026, paper runs; not the default; `prompt_sha 2259fbf0f9ca`): `minimal_v7_1` plus a note that requests may be declined or left to expire. Built by `scripts/paper/make_arms.py` |
| `minimal_v7_1_decline_cost` | E6 prompt arm (Dec 2026, paper runs; not the default; `prompt_sha 656e08983ed2`): the decline note plus the trade-off between lodging satisfaction and Motel cost. Built by `scripts/paper/make_arms.py` |
| `minimal_v7_1_never_motel` | E6 prompt arm (Dec 2026, paper runs; not the default; `prompt_sha b6f4cadb8d87`): the decline note plus an instruction never to send anyone to the Motel. Built by `scripts/paper/make_arms.py` |
| `minimal_v6_1` | Game rules and how to call the action tools, no strategy; numbers come from the observation; unavailable choices are marked |
| `gui_manual_v1` | the GUI officers' game manual (`global_prompt.manual` of `config/continuous_all_officers_qwen_interagent.json`, verbatim) followed by the task-choice and action-tool rules of `minimal_v6_1`; used by an early RL control run (Nov 2026), not by the benchmark |
| `minimal_v6` | the Sep 2026 benchmark prompt, with the hiring rule corrected (2026-10: hired workers arrive a few rounds later). The exact Sep 2026 text (`prompt_sha 09b23ffd5e31`) is at git tag `pre-cleanup-2026-10` |

## Format (schema_version 2)

```json
{
  "schema_version": 2,
  "name": "my_prompt",
  "description": "one line",
  "sections": {"preamble": "...", "how_header_typed": "...", "how_header_hermes": "...", "...": "..."},
  "template": "{preamble}{how_header}{tool_signatures}{transfer_signature}{order_head}{order_transfer}{order_tail}{image_preamble}",
  "gates": {"how_header": "wire_format", "transfer_signature": "manual_transfers",
            "order_transfer": "manual_transfers", "image_preamble": "image"},
  "observation": {"mark_unavailable_choices": true}
}
```

- `template` joins the `sections` in order; edit, add or reorder sections freely.
- `gates` switch a placeholder on the run's settings:
  - `wire_format`: filled from `<name>_typed` or `<name>_hermes` (the RL trainer uses hermes);
  - `manual_transfers`: included only when standalone transfers are offered;
  - `image`: filled from `<name>_synthetic` / `<name>_real` when the model is shown an image.
- `observation` (optional) lists observation features the text relies on; `mark_unavailable_choices`
  marks the choices the game would grey out for a player.

Every episode records the pack name and `prompt_sha` (sha1 of the exact text sent), so results stay
attributable when a pack is edited.

## Rule ablation

`ablation/rules.json` maps rule ids (R01–R34) to passages of `minimal_v6`;
`ablation/paraphrases.json` holds reworded variants of individual rules. Use them with
`--ablate R07`, `--ablate R07,R09,R10` or `--ablate R07_P1_direct`
(see `cora/prompt_ablation.py`).
