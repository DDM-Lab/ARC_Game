"""Every authored text the officers read lives in config/global_prompt_config.json.

The router composes the turn message, tool results and its own chat lines from named texts
in that file; the code decides only WHICH text applies and fills in the values. Sections:

  system             the pieces of the system message around the role and the shared prompt
                     (`global_system_prompt`, top level): the default tool policy and joiners.
  turn_instructions  the per-turn message (closings, appended rules, standing-order lists,
                     notes). A config's own `turn_instructions` overrides a key here by name.
  tool_results       what a tool call returns to the officer (results, refusals, errors).
  chat_lines         lines the harness itself posts in a chat (fallback replies, standing-order
                     outcomes, prefixes); officers read them back in their history.
  phrases            short pieces spliced into the above (capabilities, scope labels,
                     action receipts).

Generated text (the game-state render, the options list, tool schemas and descriptions) stays
in code on purpose: live, RL and benchmark runs must see the same thing.

Placeholders are `{name}`; only names the caller passes are replaced, so any other brace in a
text (a JSON example) is left as written. A missing key raises: there is no fallback copy of
any text in code.
"""
from __future__ import annotations

import json
import re
from pathlib import Path
from typing import Optional

PROMPT_CONFIG_PATH = Path(__file__).resolve().parents[1] / "config" / "global_prompt_config.json"
SECTIONS = ("system", "turn_instructions", "tool_results", "chat_lines", "phrases")
_PLACEHOLDER = re.compile(r"\{(\w+)\}")
_CACHE: Optional[dict] = None


def load_prompt_texts(path: Optional[Path] = None) -> dict:
    """The text sections of the prompt config (cached after the first read)."""
    global _CACHE
    if _CACHE is not None and path is None:
        return _CACHE
    with open(path or PROMPT_CONFIG_PATH) as f:
        data = json.load(f)
    texts = {s: dict(data.get(s) or {}) for s in SECTIONS}
    if path is None:
        _CACHE = texts
    return texts


def reload_prompt_texts() -> dict:
    global _CACHE
    _CACHE = None
    return load_prompt_texts()


def fill(text: str, /, **values) -> str:
    """Replace `{name}` for the names given; leave every other brace untouched."""
    if not values:
        return text
    return _PLACEHOLDER.sub(
        lambda m: str(values[m.group(1)]) if m.group(1) in values else m.group(0), text)


def prompt_text(section: str, key: str, overrides: Optional[dict] = None, /, **values) -> str:
    """One named text, with `overrides` (a config's own table for this section) taking
    precedence, and the given placeholders filled in."""
    if overrides:
        text = overrides.get(key)
        if isinstance(text, str) and text.strip():
            return fill(text, **values)
    try:
        text = load_prompt_texts()[section][key]
    except KeyError:
        raise KeyError(f"no text '{section}.{key}' in {PROMPT_CONFIG_PATH.name}") from None
    return fill(text, **values)
