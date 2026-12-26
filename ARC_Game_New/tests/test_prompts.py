"""Prompt packs render exactly the prompts the benchmark has run with, and ablation edits them."""
import pytest

from cora.prompt_ablation import ablate, paraphrase_arms, rule_ids
from cora.prompts import list_packs, load_pack, prompt_sha, system_prompt

# Fingerprints of every rendering in use; changing any of these changes what models are shown.
# 2026-10: the execution-order rule now says hired workers arrive a few rounds later (it used to
# claim same-turn hire+staff works). The Sep 2026 cluster benchmark ran minimal_v6 task_only/typed
# as 09b23ffd5e31 (and minimal_v6_1 as 7ac0b7045b0f); git tag pre-cleanup-2026-10 has that text.
PINNED = {
    ("minimal_v6", False, "typed"): "0ec3d3cd3386",
    ("minimal_v6", False, "hermes"): "735473498175",
    ("minimal_v6", True, "typed"): "e991502de489",
    ("minimal_v6", True, "hermes"): "d25328d58492",
    ("minimal_v6_1", False, "typed"): "f25fab57715f",
    ("minimal_v6_1", False, "hermes"): "f21e32411c65",
    ("minimal_v6_1", True, "typed"): "75d19adf7b8a",
    ("minimal_v6_1", True, "hermes"): "6952078619b6",
    ("minimal_v7", False, "typed"): "6992cc02aa02",     # the Oct 2026 study benchmark
    ("minimal_v7", False, "hermes"): "fb7ba002622b",
    ("minimal_v7", True, "typed"): "5d5baf8a76f6",
    ("minimal_v7", True, "hermes"): "cf09013159c5",
    ("minimal_v8", False, "typed"): "449146937d75",     # the human-parity benchmark (Nov 2026)
    ("minimal_v8", False, "hermes"): "9d44f95268d9",
    ("minimal_v8", True, "typed"): "66341b6c9c78",
    ("minimal_v8", True, "hermes"): "77a3355df110",
    ("minimal_v7_1", False, "typed"): "cf29cae718c4",   # harness v7.1 (four scored satisfaction parts, call feedback)
    ("minimal_v7_1", False, "hermes"): "57a3b91d095a",
    ("minimal_v7_1", True, "typed"): "2a9c8c7bc2c8",
    ("minimal_v7_1", True, "hermes"): "eda1cf068a47",
}

# What the benchmark and RL get when they name no pack. Changing it is a decision, not a refactor:
# every comparison between RL and benchmark numbers assumes both ran this prompt.
BENCHMARK_PROMPT_SHA = "6992cc02aa02"


def test_default_pack_is_the_benchmark_prompt():
    from cora.prompts import DEFAULT_PACK
    assert prompt_sha(system_prompt(DEFAULT_PACK)) == BENCHMARK_PROMPT_SHA
    assert prompt_sha(system_prompt()) == BENCHMARK_PROMPT_SHA


@pytest.mark.parametrize("pack,manual,wire", sorted(PINNED))
def test_pack_renders_pinned_prompt(pack, manual, wire):
    assert prompt_sha(system_prompt(pack, manual_transfers=manual, wire_format=wire)) == PINNED[(pack, manual, wire)]


def test_v7_1_scores_four_satisfaction_parts_and_promises_feedback():
    text = system_prompt("minimal_v7_1")
    assert "Satisfaction is four parts" in text and "    waste       =" not in text
    assert "silently dropped" not in text and '"Last turn:"' in text


def test_packs_listed_and_v6_1_marks_unavailable_choices():
    assert {"minimal_v6", "minimal_v6_1"} <= set(list_packs())
    assert load_pack("minimal_v6_1").observation == {"mark_unavailable_choices": True}
    assert load_pack("minimal_v6").observation == {}


def test_gui_manual_pack_is_the_officers_manual():
    # gui_manual_v1 states the game as the GUI officers are told it; edit the config's manual and
    # this pack together.
    import json, os
    cfg = os.path.join(os.path.dirname(os.path.dirname(os.path.abspath(__file__))),
                       "config", "continuous_all_officers_qwen_interagent.json")
    with open(cfg, encoding="utf-8") as f:
        manual = json.load(f)["global_prompt"]["manual"]
    assert load_pack("gui_manual_v1").sections["manual"] == manual + "\n\n"
    assert system_prompt("gui_manual_v1").startswith(manual)


def test_transfer_line_only_with_manual_transfers():
    assert "transfer(resource" not in system_prompt("minimal_v6")
    assert "transfer(resource" in system_prompt("minimal_v6", manual_transfers=True)


def test_image_preamble_only_with_image():
    assert "ALSO given" not in system_prompt("minimal_v6")
    assert "ALSO given a rendered top-down map" in system_prompt("minimal_v6", image_mode="synthetic")


def test_ablation_removes_each_rule_once():
    base = system_prompt("minimal_v6")
    for rid in rule_ids():
        if rid == "R33":                      # hermes-only passage
            continue
        assert len(ablate(base, rid)) < len(base), rid


def test_ablation_errors_instead_of_silent_baseline():
    with pytest.raises(ValueError, match="R33"):
        system_prompt("minimal_v6", ablation="R33")
    with pytest.raises(ValueError, match="unknown"):
        system_prompt("minimal_v6", ablation="R99")


def test_paraphrase_arm_changes_text():
    base = system_prompt("minimal_v6")
    arm = paraphrase_arms()[0]
    assert ablate(base, arm) != base
