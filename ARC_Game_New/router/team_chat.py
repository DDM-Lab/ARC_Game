"""The team chat: one channel the Director and every officer share (config flag `team_channel`).

A mixin of router.session.Session; its methods use the Session's state.

What goes where:
  * A Director post to the team, a reply an officer makes on a team turn, and the "Action: ..."
    receipts of that turn live in the team log, are shown in the client's Team tab, and are
    delivered into every officer's transcript as "[Team] <who>: ..." lines.
  * Direct messages (Director <-> officer, officer -> officer) are unchanged and never enter
    the team log; team lines never enter the Director's private thread with an officer.

Who is woken (the when-to-speak rule, kept deliberately simple):
  * A Director post that names officers with @handles wakes only those officers.
  * A Director post with no @handle (or @all) wakes every officer.
  * An officer's team post wakes only the colleagues it @names (counted against the per-round
    peer budget, like a direct message); otherwise colleagues read it on their next turn.
  * Woken officers run ONE AT A TIME, in mention order or roster order, so each sees the replies
    and receipts of those before it and does not duplicate their work ("someone build me a
    shelter": the first officer who owns it builds, the next sees that and leaves it). Team
    turns are also serialized against each other, so two quick posts never interleave.
"""
from __future__ import annotations

import asyncio
import re
import time
import uuid
from typing import Dict, List, Optional, Tuple

from router.config import AgentConfig
from router.common import HUMAN_DIRECTOR_ACTOR

TEAM = "Team"
# Handles that address everyone.
_ALL_HANDLES = {"all", "everyone", "team"}
_MENTION_RE = re.compile(r"(?<![\w@])@([A-Za-z][A-Za-z0-9_-]*)")


def officer_handle(name: str, taken: set) -> str:
    """The @handle for an officer: the first word of its name ("Food Mass Care Officer" ->
    "Food"), or the first two words run together if that is already taken."""
    words = [w for w in re.split(r"\W+", name) if w and w.lower() != "officer"]
    for n in range(1, len(words) + 1):
        h = "".join(words[:n])
        if h.lower() not in taken and h.lower() not in _ALL_HANDLES:
            return h
    return re.sub(r"\W+", "", name) or "Officer"


class TeamChatMixin:

    # ── roster ───────────────────────────────────────────────────────

    def _team_enabled(self) -> bool:
        return bool(getattr(self.config, "team_channel", False))

    def _team_officers(self) -> List[AgentConfig]:
        return [a for a in self.config.agents
                if a.role != "director" and a.actor_type == "continuous"]

    def _team_handles(self) -> Dict[str, AgentConfig]:
        """handle -> officer, in roster order. Built once per session."""
        if getattr(self, "_team_handle_map", None) is None:
            taken: set = set()
            out: Dict[str, AgentConfig] = {}
            for a in self._team_officers():
                h = officer_handle(a.subagent_name, taken)
                taken.add(h.lower())
                out[h] = a
            self._team_handle_map = out
        return self._team_handle_map

    def _team_members_payload(self) -> dict:
        """The hello_ack `team` block: the client shows the Team tab and offers these handles."""
        if not self._team_enabled():
            return {"enabled": False, "members": []}
        return {"enabled": True,
                "members": [{"handle": h, "name": a.subagent_name,
                             "endpoint": a.talkinghead_endpoint or ""}
                            for h, a in self._team_handles().items()]}

    def _handle_of(self, name: str) -> str:
        for h, a in self._team_handles().items():
            if a.subagent_name == name:
                return h
        return name

    def _parse_mentions(self, text: str, exclude: Optional[str] = None) -> Tuple[List[AgentConfig], bool]:
        """Officers named with @handles, in order of first mention, and whether @all was used.
        A handle matches the officer's handle, its talking-head endpoint or its full name
        without spaces, ignoring case."""
        lookup: Dict[str, AgentConfig] = {}
        for h, a in self._team_handles().items():
            for key in (h, a.talkinghead_endpoint or "", re.sub(r"\W+", "", a.subagent_name)):
                if key:
                    lookup[key.lower()] = a
        named: List[AgentConfig] = []
        everyone = False
        for m in _MENTION_RE.finditer(text or ""):
            key = m.group(1).lower()
            if key in _ALL_HANDLES:
                everyone = True
                continue
            a = lookup.get(key)
            if a is None and len(key) >= 2:
                # A unique prefix still names the officer ("@Fo" -> Food), so a half-typed
                # handle is not silently read as a post to everyone.
                hits = {id(v): v for k, v in lookup.items() if k.startswith(key)}
                if len(hits) == 1:
                    a = next(iter(hits.values()))
            if a is not None and a.subagent_name != exclude and a not in named:
                named.append(a)
        return named, everyone

    # ── the log ──────────────────────────────────────────────────────

    def _team_append(self, sender: str, content: str, msg_type: str) -> dict:
        msg = {"id": str(uuid.uuid4()), "from": sender, "to": TEAM, "content": content,
               "type": msg_type, "round": self.round_num, "timestamp": time.time()}
        self._team_log.append(msg)
        return msg

    def _inject_team_messages(self, agent: AgentConfig, messages: List[dict],
                              seen_ids: Optional[List[str]] = None) -> int:
        """Fold team lines this officer has not seen into its transcript (its own posts are
        already there as its tool calls). Returns how many were added."""
        name = agent.subagent_name
        start = self._team_injected.get(name, 0)
        added = 0
        for e in self._team_log[start:]:
            if e["from"] == name:
                continue
            messages.append({"role": "user", "content": self._t("team_line", sender=e["from"], content=e["content"])})
            if seen_ids is not None:
                seen_ids.append(e["id"])
            added += 1
        self._team_injected[name] = len(self._team_log)
        return added

    # ── Director posts ───────────────────────────────────────────────

    async def _handle_team_post(self, msg: dict) -> None:
        content = msg.get("content", "")
        print(f"[router] Director → Team: {content[:60]}...")
        message = self._team_append("Director", content, "director_message")
        named, everyone = self._parse_mentions(content)
        mode = "mentioned" if (named and not everyone) else "all"
        targets = named if mode == "mentioned" else self._team_officers()
        self._emit("conversation_message", {
            "from": "Director", "to": TEAM, "content": content,
            "message_type": "director_message", "message_id": message["id"],
            "click_seq": msg.get("click_seq"),
        }, actor=HUMAN_DIRECTOR_ACTOR, client_ts=message["timestamp"])
        self._emit("team_wake", {
            "from": "Director", "message_id": message["id"], "mode": mode,
            "to": [a.subagent_name for a in targets],
        }, actor=HUMAN_DIRECTOR_ACTOR)
        if not self._latest_game_state:
            # Before the first round: each officer reads it on its first turn. Clear the
            # client's waiting bubble, since no team turn will run now.
            self._team_status(False, "")
            return
        self._supersede_pending_choice("director posted to the team")
        t = asyncio.create_task(self._run_team_sequence(targets, mode, message["id"]))
        t.add_done_callback(self._on_round_task_done)

    async def _run_team_sequence(self, targets: List[AgentConfig], mode: str,
                                 cause_message_id: str) -> None:
        """Run the woken officers one after another; the Team tab shows who is working."""
        async with self._team_lock:
            self._team_error_shown = False
            try:
                for i, a in enumerate(targets):
                    # Who is still to run in this sequence: a colleague's @mention of them
                    # does not wake them separately (they read it on their own turn).
                    self._team_upcoming = {x.subagent_name for x in targets[i + 1:]}
                    self._team_status(True, f"{self._handle_of(a.subagent_name)}: Reading the chat")
                    self._team_status_owner = a.subagent_name
                    try:
                        await self._run_continuous_for_message(
                            a, by_peer=(mode == "peer"), cause_message_id=cause_message_id,
                            team_mode=mode)
                    finally:
                        self._team_status_owner = None
            finally:
                self._team_upcoming = set()
                self._team_status(False, "")

    def _team_status(self, busy: bool, activity: str) -> None:
        frame = {"type": "officer_status", "agent_name": TEAM, "talkinghead_endpoint": TEAM,
                 "busy": busy, "activity": activity if busy else "", "timestamp": time.time()}
        try:
            asyncio.get_event_loop().create_task(self._send(frame))
        except RuntimeError:
            pass

    # ── officer posts ────────────────────────────────────────────────

    async def _send_team_message(self, agent: AgentConfig, text: str, msg_type: str,
                                 origin: str) -> None:
        """An officer's line in the team chat: logged, shown in the Team tab, read by every
        officer on its next turn, and waking only the colleagues it @names."""
        message = self._team_append(agent.subagent_name, text, msg_type)
        ctx = self._turn_ctx.get(agent.subagent_name) or {}
        self._emit("conversation_message", {
            "from": agent.subagent_name, "to": TEAM, "content": text,
            "message_type": msg_type, "message_id": message["id"],
            "turn_id": ctx.get("turn_id"), "caused_by_message_id": ctx.get("caused_by_message_id"),
            "origin": origin,
        }, agent=agent, client_ts=message["timestamp"])
        await self._send({
            "type": "agent_message",
            "agent_name": agent.subagent_name,
            "talkinghead_endpoint": agent.talkinghead_endpoint,
            "to": TEAM, "to_endpoint": TEAM,
            "content": text, "message_type": msg_type,
            "round": self.round_num, "timestamp": message["timestamp"],
        })
        print(f"[router] {agent.subagent_name} → Team: {text[:60]}...")
        if origin != "llm":
            return          # receipts and harness text never wake anyone
        # One hop only: a reply on a turn a colleague woke wakes nobody, or two officers
        # @-ing each other ping-pong "confirmed" lines until the peer budget runs out.
        if self._team_turn.get(agent.subagent_name) == "peer":
            return
        named, _ = self._parse_mentions(text, exclude=agent.subagent_name)
        for r in named:
            if r.subagent_name in getattr(self, "_team_upcoming", set()):
                status = "upcoming"          # runs later in this sequence and reads it then
            elif r.subagent_name in self._team_peer_queued:
                status = "already_queued"
            elif getattr(self, "_peer_triggers_left", 0) > 0 and self._latest_game_state:
                self._peer_triggers_left -= 1
                status = "woken"
                self._team_peer_queued.add(r.subagent_name)
                t = asyncio.create_task(self._run_peer_wake(r, message["id"]))
                t.add_done_callback(self._on_round_task_done)
            else:
                status = "budget_exhausted" if self._latest_game_state else "no_game_state"
            self._emit("peer_wake", {
                "from": agent.subagent_name, "to": r.subagent_name, "channel": TEAM,
                "message_id": message["id"], "status": status,
                "budget_left": getattr(self, "_peer_triggers_left", 0),
            }, agent=agent)

    async def _run_peer_wake(self, officer: AgentConfig, cause_message_id: str) -> None:
        try:
            await self._run_team_sequence([officer], "peer", cause_message_id)
        finally:
            self._team_peer_queued.discard(officer.subagent_name)

    # ── turn text ────────────────────────────────────────────────────

    # The team closings live in config/global_prompt_config.json (turn_instructions team_peer /
    # team_mentioned / team_all), as do the two rules every team turn gets after its closing
    # (team_claims_rule, team_truth_rule; live checks 2026-11-12/13: overlapping standing-order
    # cards, and promises of "automatic" work with no approved order).
    @staticmethod
    def _team_closing_key(team_mode: str) -> str:
        """The turn_instructions key of the closing for a team turn."""
        return {"peer": "team_peer", "mentioned": "team_mentioned"}.get(team_mode, "team_all")
