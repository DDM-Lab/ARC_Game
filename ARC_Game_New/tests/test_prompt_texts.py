"""Every authored text the router sends a model lives in config/global_prompt_config.json.

Checks the two directions: every key the code asks for exists in the right section, and every
key in the file is used by the code (no dead copies that someone edits to no effect).
"""
import ast
import json
from pathlib import Path

import pytest

from router.prompt_texts import PROMPT_CONFIG_PATH, SECTIONS, fill, prompt_text

ROUTER = Path(__file__).resolve().parents[1] / "router"
HELPER_SECTION = {"_t": "turn_instructions", "_tr": "tool_results", "_cl": "chat_lines",
                  "_ph": "phrases", "_sys": "system"}


def _router_trees():
    for p in sorted(ROUTER.glob("*.py")):
        yield p.name, ast.parse(p.read_text())


def _const_str(node):
    return node.value if isinstance(node, ast.Constant) and isinstance(node.value, str) else None


def _key_args(node):
    """The literal key(s) of a lookup's first argument: a constant, or both arms of a
    conditional expression ("a" if cond else "b")."""
    if isinstance(node, ast.IfExp):
        return _key_args(node.body) + _key_args(node.orelse)
    s = _const_str(node)
    return [s] if s is not None else []


def _used_keys():
    used = []          # (section, key, where)
    for name, tree in _router_trees():
        for n in ast.walk(tree):
            if not isinstance(n, ast.Call) or not n.args:
                continue
            f = n.func
            fname = f.attr if isinstance(f, ast.Attribute) else f.id if isinstance(f, ast.Name) else None
            if fname in HELPER_SECTION:
                for k in _key_args(n.args[0]):
                    used.append((HELPER_SECTION[fname], k, f"{name}:{n.lineno}"))
            elif fname == "prompt_text" and len(n.args) >= 2:
                sec = _const_str(n.args[0])
                for k in _key_args(n.args[1]):
                    used.append((sec, k, f"{name}:{n.lineno}"))
    return used


@pytest.fixture(scope="module")
def cfg():
    return json.loads(PROMPT_CONFIG_PATH.read_text())


def test_every_used_key_exists(cfg):
    used = _used_keys()
    assert len(used) > 100, "lookup scan found too few calls; did the helper names change?"
    missing = [f"{s}.{k} ({w})" for s, k, w in used if k not in (cfg.get(s) or {})]
    assert not missing, "texts the code asks for but the config lacks:\n" + "\n".join(missing)


def test_no_unused_keys(cfg):
    # Keys are also chosen at run time (e.g. `which = "peer_addressed" if ... else ...`), so a
    # key counts as used when it appears as any string literal in the router.
    literals = set()
    for _name, tree in _router_trees():
        literals.update(s for n in ast.walk(tree) if (s := _const_str(n)) is not None)
    unused = [f"{s}.{k}" for s in SECTIONS for k in (cfg.get(s) or {}) if k not in literals]
    assert not unused, "config texts nothing in the router uses:\n" + "\n".join(unused)


def test_sections_hold_only_strings(cfg):
    for s in SECTIONS:
        assert isinstance(cfg.get(s), dict), s
        for k, v in cfg[s].items():
            assert isinstance(v, str) and v, f"{s}.{k}"


def test_fill_replaces_only_named_placeholders():
    t = 'Use {tool} like {"type": "kitchen"} or { ... }; keep {other}.'
    assert fill(t, tool="build") == 'Use build like {"type": "kitchen"} or { ... }; keep {other}.'
    # a value that itself contains a placeholder is not re-filled
    assert fill("{a}{b}", a="{b}", b="x") == "{b}x"
    # names that collide with the helpers' own parameters still work
    assert fill("{text}", text="ok") == "ok"
    assert prompt_text("chat_lines", "order_receipt", rule_id="R1", text="t") == "Standing order R1 · t"


def test_missing_key_raises():
    with pytest.raises(KeyError):
        prompt_text("tool_results", "no_such_key_anywhere")


def test_config_override_wins_over_shared_text():
    assert prompt_text("turn_instructions", "default", {"default": "Own text {x}."}, x=1) == "Own text 1."
    assert prompt_text("turn_instructions", "default", {"default": "  "}) == \
        prompt_text("turn_instructions", "default")
