"""CoraEnv: the game as a tool-call environment, for any RL trainer and for the benchmark.

One step is one decision under the turn contract (docs/ARCHITECTURE.md): the policy is shown the
system prompt, the tool schema and the turn's user message, may reason, and answers with tool calls
(game actions only; they return nothing to the model). The calls run through cora.executor, the game
advances to the next decision, and the reward is the change in score (cora.scoring), so an episode's
rewards sum to its final score.

    env = CoraEnv(CoraEnvConfig(seed=7000))
    messages = [{"role": "system", "content": env.system_prompt}]
    user, info = env.reset()
    while True:
        calls = policy(env.system_prompt, env.tools, user)        # [(name, args)] or tool_call objects
        user, reward, terminated, truncated, info = env.step(calls)
        if terminated or truncated:
            break
    env.close()

The benchmark (bench/episode.py) plays its episodes through this class, so a benchmark score and an
RL return are the same quantity on the same prompt, observation, tools and execution.

`backend="sim"` plays the surrogate (oracle.sim.SimEnv) instead of the Unity build: the same game
state, actions and executor at ~1 ms a turn with no Unity process, port or pipe, so environments
parallelise across processes and a state can be cloned (env.game.clone()). The surrogate has the
default map and parameter sheet only and renders nothing, so map_config, param_config, images and
frame capture are refused. On this build (1.0.2, 0.2 s vehicle step) it matches Unity field by field
at every stop of 6 captured games and gives the same final score on 32 replayed LLM games; before the
vehicle-step change it matched 4,217 of 4,217 search plans (oracle.sim.divergence_triage reports any
that differ).
"""
from __future__ import annotations

import random
import time

from dataclasses import dataclass, field, fields, replace
from typing import Optional

from cora import executor
from cora import prompts as cora_prompts
from cora.env import GameEnv
from cora.env.unity_process import default_exe
from cora.observation import ObsConfig, observe, user_message
from cora.tools import openai_tools


@dataclass(frozen=True)
class CoraEnvConfig:
    prompt: str = cora_prompts.DEFAULT_PACK
    ablation: str = ""                    # cora.prompt_ablation spec
    image_mode: str = "none"              # prompt variant for image arms (the images are the caller's)
    manual_transfers: bool = False        # False = the human GUI's rule (transfers only via tasks)
    show_impacts: bool = True
    info_only_tasks: bool = False         # flag choice-less tasks (reports, alerts) as nothing to answer
    obs_encoding: str = "compact"         # compact | json | delta
    history: int = 1                      # turns the policy sees; delta diffs only when > 1
    max_steps: int = 40                   # decision cap; a full game is cora.env.DECISIONS (29) and ends itself
    skip_end_of_day: bool = True          # roll through the end-of-day report stop (GameEnv)
    seed: Optional[int] = None
    map_config: Optional[str] = None      # map JSON, or "none" for the scene's built-in layout
    param_config: Optional[str] = None    # parameter CSV (default: the build's bundled sheet)
    unity_exe: Optional[str] = None       # default: cora.env.unity_process.default_exe()
    backend: str = "unity"                # unity | sim (the surrogate, oracle.sim.SimEnv)
    port: int = 9900
    unity_log: Optional[str] = None
    frame_capture: str = "off"            # real camera frames (render build): off | step | game_time
    frame_dir: Optional[str] = None
    frame_resolution: tuple = (1280, 720)  # 640x360 left site numbers and labels unreadable (2026-11-18)
    obs_overrides: dict = field(default_factory=dict)   # ObsConfig fields that beat the pack (ablations)
    # v7.1: the next user message opens with how the last turn's calls went (which did not run,
    # and why). Before v7.1 the policy was never told; False reproduces that. With the human-parity
    # observation (v8) the observation's own `last turn:` line carries this, so no second note.
    call_feedback: bool = False         # default off: keeps the locked RL prompt unchanged


class CoraEnv:
    def __init__(self, config: CoraEnvConfig = CoraEnvConfig()):
        self.config = c = config
        pack = cora_prompts.load_pack(c.prompt)
        self.pack_name = pack.name
        # The pack declares the observation features its text relies on (minimal_v6_1: marked
        # choices; minimal_v8: the human view). A pack setting wins over the run's default; an
        # explicit obs_overrides entry (an ablation) wins over the pack.
        po = pack.observation
        obs = ObsConfig(show_impacts=bool(po.get("show_impacts", c.show_impacts)),
                        mark_unavailable_choices=bool(po.get("mark_unavailable_choices")),
                        casework_room_mark=bool(po.get("casework_room_mark", True)),
                        info_only_tasks=bool(po.get("info_only_tasks", c.info_only_tasks)),
                        human_parity=bool(po.get("human_parity")),
                        text_map=bool(po.get("text_map", True)),
                        morning_report=bool(po.get("morning_report", True)),
                        text_state=bool(po.get("text_state", True)))
        unknown = set(c.obs_overrides) - {f.name for f in fields(ObsConfig)}
        if unknown:
            raise ValueError(f"unknown observation setting(s): {sorted(unknown)}")
        self.obs_config = replace(obs, **c.obs_overrides)
        self.system_prompt = cora_prompts.render(
            pack, manual_transfers=c.manual_transfers, image_mode=c.image_mode,
            obs_flags={"text_map": self.obs_config.text_map,
                       "morning_report": self.obs_config.morning_report,
                       "text_state": self.obs_config.text_state})
        if c.ablation:
            from cora.prompt_ablation import ablate
            self.system_prompt = ablate(self.system_prompt, c.ablation)
        self.prompt_sha = cora_prompts.prompt_sha(self.system_prompt)
        self.tools = openai_tools(manual_transfers=c.manual_transfers)
        self.game: Optional[GameEnv] = None           # the Unity game, launched by the first reset()
        self.observation: Optional[dict] = None       # this decision's observation dict
        self.previous_observation: Optional[dict] = None

    # ── the turn ──
    def _observe(self, results=None) -> str:
        calls = [r.as_dict() for r in results] if results is not None else None
        self.previous_observation, self.observation = self.observation, \
            observe(self.game.game_state, self.game.get_valid_actions(), self.obs_config)
        if self.obs_config.human_parity and calls is not None:
            self.observation["lastTurn"] = calls
        # A delta is only readable when the previous turn is in the policy's view.
        prev = self.previous_observation if self.config.history > 1 else None
        text = user_message(self.observation, self.config.obs_encoding, prev)
        note = (executor.feedback_text(results)
                if (results and self.config.call_feedback and not self.obs_config.human_parity) else "")
        return f"{note}\n\n{text}" if note else text

    def check(self, tool_calls) -> list:
        """The calls that cannot run as written (format and validation errors), without acting:
        a policy may fix and resend them before step(). See executor.check_calls."""
        return executor.check_calls(tool_calls or [], self.game)

    def reset(self, seed: Optional[int] = None) -> tuple:
        """Start a game: (the first user message, info with the scenario the game reports)."""
        c = self.config
        if self.game is None and c.backend == "sim":
            bad = [k for k, v in (("map_config", c.map_config), ("param_config", c.param_config),
                                  ("image_mode", c.image_mode != "none"),
                                  ("frame_capture", c.frame_capture != "off")) if v]
            if bad:
                raise ValueError(f"backend='sim' has the default map and parameters and renders nothing; "
                                 f"unset {', '.join(bad)} or use backend='unity'")
            from oracle.sim.env import SimEnv
            self.game = SimEnv(seed=c.seed, max_episode_steps=c.max_steps, manual_transfers=c.manual_transfers)
        elif c.backend not in ("unity", "sim"):
            raise ValueError(f"backend must be 'unity' or 'sim', got {c.backend!r}")
        if self.game is None:
            self.game = GameEnv(unity_exe_path=c.unity_exe or default_exe(render=c.frame_capture != "off"),
                                unity_port=c.port, max_episode_steps=c.max_steps, seed=c.seed,
                                map_config=c.map_config, param_config=c.param_config,
                                unity_log_path=c.unity_log, manual_transfers=c.manual_transfers,
                                frame_capture=c.frame_capture, frame_dir=c.frame_dir,
                                frame_resolution=tuple(c.frame_resolution),
                                skip_end_of_day=c.skip_end_of_day)
        self.observation = None
        if c.backend == "sim" and seed is None and c.seed is None:
            # Unity draws a fresh scenario per unseeded game; the surrogate needs the seed spelled out.
            seed = random.SystemRandom().randrange(10_000, 2**31 - 1)
        _, info = self.game.reset(seed=seed)
        info = dict(info, scenario=(self.game.game_state or {}).get("scenario"),
                    prompt_sha=self.prompt_sha, backend=c.backend)
        return self._observe(), info

    def step(self, tool_calls) -> tuple:
        """Run one decision's tool calls and advance to the next decision.

        tool_calls: (name, args) pairs, {"name", "arguments"} dicts or OpenAI tool_call objects;
        none = do nothing this decision. info["calls"] holds each call's outcome (executed /
        refused / invalid, with the reason); info["malformed"] is True if any call named an
        unknown tool or had unreadable arguments."""
        t0 = time.time()
        results, (_, reward, terminated, truncated, info) = executor.execute_turn(self.game, tool_calls or [])
        env_s = time.time() - t0
        info = dict(info, call_results=results, calls=[r.as_dict() for r in results],
                    malformed=any(r.malformed for r in results), env_s=env_s)
        return self._observe(results), reward, terminated, truncated, info

    def close(self):
        if self.game is not None:
            self.game.close()
            self.game = None
