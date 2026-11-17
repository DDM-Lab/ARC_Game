"""Standing orders (add_to_autonomy_list): an officer may use one action tool on its own, within limits the Director approved.

A mixin of router.session.Session; its methods use the Session's state."""
from __future__ import annotations

import asyncio
import json
import uuid
from typing import List, Tuple, Optional


from router.config import AgentConfig
from router.officer_llm import build_tools, DEFAULT_TOOLS
from cora.tools import TOOLS, TOOL_BY_NAME
from cora.actions import TOOL_ACTION_TYPE
from cora.observation import resolve_task_ref, task_group, task_token, task_tokens
# The typed action tools (build/hire/train/staff/deconstruct/task/transfer) the officer emits;
# Session._execute_calls runs them through cora.executor.
_CORA_ACTION_TOOLS = {t["name"] for t in TOOLS}
from router import plugin_api


def _num(v, default=0):
    """A number for $-formatting; anything else formats as `default`."""
    return v if isinstance(v, (int, float)) else default
from router.common import _CORA_ACTION_TOOLS, HUMAN_DIRECTOR_ACTOR, SYSTEM_ACTOR, _now


class StandingOrdersMixin:

    # ── Standing orders (add_to_autonomy_list) ───────────────────
    # An accepted order lets one officer use one typed action tool on its own at round
    # start, when the condition the Director approved holds. The officer judges the
    # condition; the router enforces the tool and its argument limits.
    _AUTONOMY_MAX_RULES = 5

    def _autonomy_allowed_tools(self, tools: List[dict], agent: AgentConfig) -> List[str]:
        """The typed action tools in a palette that act in the officer's own scope, in palette
        order. Every c4 officer carries every action tool, so the palette alone let Disaster
        Operations hold a staffing order it then disowned (2026-11-16 playtest B, R1)."""
        cats = {e.get("category") for e in agent.subaction_space}
        return [n for n in (t.get("function", {}).get("name") for t in tools)
                if n in _CORA_ACTION_TOOLS
                and ("all" in cats or TOOL_ACTION_TYPE.get(n) in cats)]

    def _autonomy_tool_schema(self, tools: List[dict], agent: AgentConfig) -> List[dict]:
        """Narrow add_to_autonomy_list's `tool` enum to this palette's in-scope action tools, or
        drop the tool when there are none (an officer can only delegate what it can already do).
        Rewritten on a copy: TOOL_SCHEMAS is shared by every session on the server."""
        allowed = self._autonomy_allowed_tools(tools, agent)
        out = []
        for t in tools:
            if t.get("function", {}).get("name") != "add_to_autonomy_list":
                out.append(t)
                continue
            if not allowed:
                continue
            fn = t["function"]
            props = dict(fn["parameters"]["properties"])
            props["tool"] = {**props["tool"], "enum": allowed}
            out.append({**t, "function": {**fn, "parameters": {**fn["parameters"],
                                                               "properties": props}}})
        return out

    @staticmethod
    def _autonomy_args_display(tool: str, args: dict) -> str:
        """'(any site)' or '(type kitchen)': the order's limits, as the card and prompt show them."""
        if not args:
            params = [n for n, _ in (TOOL_BY_NAME.get(tool, {}).get("params") or [])]
            what = params[0].replace("_id", "").replace("_", " ") if params else "arguments"
            return f"(any {what})"
        return "(" + ", ".join(f"{k.replace('_', ' ')} {v}" for k, v in args.items()) + ")"

    @staticmethod
    def _autonomy_args_match(limits: dict, call: dict) -> bool:
        """Every limit must hold. Numbers compare exactly; text compares case-insensitively,
        and a facility name may be a substring (a limit 'Shelter' covers 'Shelter Bravo'),
        the same looseness the staff/deconstruct site lookup already has."""
        for k, v in (limits or {}).items():
            got = call.get(k)
            if got is None:
                return False
            if isinstance(v, (int, float)) and not isinstance(v, bool):
                try:
                    if float(got) != float(v):
                        return False
                except (TypeError, ValueError):
                    return False
                continue
            want, have = str(v).strip().lower(), str(got).strip().lower()
            if want != have and not (k in ("site", "source", "dest") and want in have):
                return False
        return True

    def _autonomy_rule_for(self, agent: AgentConfig, tool: str, args: dict) -> Optional[dict]:
        for r in self._autonomy_rules.get(agent.subagent_name, []):
            if r["tool"] == tool and self._autonomy_args_match(r["args"], args or {}):
                return r
        return None

    async def _run_under_standing_order(self, agent, rule, tool_call, game_state,
                                        all_actions, filtered_actions, _skip_registry):
        """Carry out one call an order covers, through the ordinary (non-brief) path, with
        the order's id on its receipts, its result rows and the log."""
        name = agent.subagent_name
        ctx = self._turn_ctx.setdefault(name, {})
        ctx["autonomy_rule"] = rule["rule_id"]
        try:
            text, game_state, all_actions, filtered_actions, meta = \
                await self._dispatch_continuous_tool(
                    agent, tool_call, game_state, all_actions, filtered_actions,
                    brief_only=False, _skip_registry=_skip_registry)
        finally:
            ctx.pop("autonomy_rule", None)
        ctx["order_executed"] = ctx.get("order_executed", 0) + meta.get("executed", 0)
        for row in meta.get("results") or []:
            if isinstance(row, dict):
                row["autonomy_rule"] = rule["rule_id"]
        meta["autonomy_rule"] = rule["rule_id"]
        self._log_action(self._actor_for(agent), "autonomy", "autonomy_rule_used", {
            "rule_id": rule["rule_id"], "tool": rule["tool"],
            "arguments": (tool_call.get("arguments") or {}),
            "executed": meta.get("executed", 0), "round": self.round_num})
        print(f"[router]   ⚙ {name}: standing order {rule['rule_id']} used "
              f"({meta.get('executed', 0)} action(s)).")
        return (self._tr("order_result_prefix", rule_id=rule["rule_id"]) + text,
                game_state, all_actions, filtered_actions, meta)

    # ── Expiring tasks and suggested automations ─────────────────
    # 86 answerable tasks expired in the 2026-10-30 playtest in a round where their officer had
    # only round-start turns. The officer still cannot answer them unprompted (reactive mode: the
    # Director may want one to lapse, or to answer it later); it is told which are about to lapse
    # so its one message can raise them, and, when a kind of task keeps coming back, it may suggest
    # a standing order, which the Director grants explicitly through the card.
    _URGENT_ROUNDS = 1

    def _urgent_own_tasks(self, agent: AgentConfig, game_state: dict) -> List[dict]:
        """The officer's own tasks with options, in their last two rounds."""
        out = []
        for t in (game_state or {}).get("allActiveTasks") or []:
            left = t.get("roundsRemaining")
            if not isinstance(left, int) or left > self._URGENT_ROUNDS or not t.get("choices"):
                continue
            owners = self._owning_agents(
                {"action_type": "task_choice", "task_choice": {"group": task_group(t)}})
            if agent.subagent_name in owners:
                out.append(t)
        return out

    def _urgent_tasks_text(self, agent: AgentConfig, game_state: dict) -> str:
        """The round-start note listing the officer's tasks about to lapse ('' when none)."""
        urgent = self._urgent_own_tasks(agent, game_state)
        if not urgent:
            return ""
        tokens = task_tokens((game_state or {}).get("allActiveTasks") or [])
        lines = "\n".join(
            self._t("urgent_task_line", token=tokens.get(t["taskId"]) or task_token(t),
                    title=t.get("taskTitle"),
                    when=self._ph("urgent_expires_now" if t.get("roundsRemaining") == 0
                                  else "urgent_one_round_left"))
            for t in urgent)
        return self._t("urgent_tasks", lines=lines)

    def _automation_hint(self, agent: AgentConfig, game_state: dict) -> str:
        """One line inviting the officer to suggest a standing order, the first time one of its
        own task kinds comes back with a new id ('' otherwise; off with the config flag)."""
        if not getattr(self.config, "suggest_standing_orders", True):
            return ""
        name = agent.subagent_name
        if any(r.get("tool") == "task" for r in self._autonomy_rules.get(name, [])):
            return ""
        seen = self._task_kinds_seen.setdefault(name, {})
        offered = self._automation_offered.setdefault(name, set())
        hint_kind = None
        for t in (game_state or {}).get("allActiveTasks") or []:
            kind, tid = t.get("stableTaskId"), t.get("taskId")
            if not kind or not t.get("choices") or not t.get("_mine"):
                continue
            ids = seen.setdefault(kind, set())
            if ids and tid not in ids and kind not in offered and hint_kind is None:
                hint_kind = (kind, t.get("taskTitle"))
            ids.add(tid)
        if hint_kind is None:
            if name in self._automation_suggested:
                return (self._t("automation_already_suggested"))
            return ""
        offered.add(hint_kind[0])
        return (self._t("automation_hint", task=hint_kind[1]))

    def _standing_orders_text(self, officer: str, brief_only: bool) -> str:
        """The officer's accepted orders, then any the Director declined, for its turn
        message ('' when there are neither)."""
        text = self._accepted_orders_text(officer, brief_only)
        waiting = [c for c in self._team_cards.values() if c["officer"] == officer]
        if waiting:
            text += "\n\n" + self._t("orders_waiting", lines="\n".join(
                self._t("orders_waiting_line", tool=c["tool"], args=c["shown_args"],
                        context=c["context"]) for c in waiting))
        if officer in getattr(self, "_team_turn", {}):
            text += self._team_orders_text(officer)
        denied = (self._autonomy_denied.get(officer) or [])[-3:]
        if denied:
            text += "\n\n" + self._t("orders_declined", lines="\n".join(
                self._t("orders_declined_line", order=d) for d in denied))
        return text

    def _team_orders_text(self, officer: str) -> str:
        """On a team turn: the standing orders colleagues hold or have asked for in the team
        chat. A card no longer holds the team, so without this a later officer cannot see
        that an earlier one already asked, and asks for an overlapping order (live check
        2026-11-13: three cards for the same two buildings)."""
        lines = []
        for c in self._team_cards.values():
            if c["officer"] != officer:
                lines.append(self._t("orders_team_waiting_line", officer=c["officer"],
                                     tool=c["tool"], args=c["shown_args"], context=c["context"]))
        for who, rules in self._autonomy_rules.items():
            if who == officer:
                continue
            for r in rules:
                if r.get("channel") == "Team":
                    lines.append(self._t(
                        "orders_team_approved_line", officer=who, rule_id=r["rule_id"],
                        tool=r["tool"], args=self._autonomy_args_display(r["tool"], r["args"]),
                        context=r["context"]))
        if not lines:
            return ""
        return "\n\n" + self._t("orders_team", lines="\n".join(lines))

    def _accepted_orders_text(self, officer: str, brief_only: bool) -> str:
        rules = self._autonomy_rules.get(officer) or []
        if not rules:
            return ""
        lines = "\n".join(
            self._t("orders_line", rule_id=r["rule_id"], tool=r["tool"],
                    args=self._autonomy_args_display(r["tool"], r["args"]), context=r["context"])
            for r in rules)
        if brief_only:
            tools = ", ".join(sorted({r["tool"] for r in rules}))
            return self._t("orders_brief", tools=tools, lines=lines)
        return "\n\n" + self._t("orders_list", lines=lines)

    async def _continuous_autonomy_propose(self, agent: AgentConfig,
                                           args: dict) -> Tuple[str, bool, bool]:
        """Put a standing-order card to the Director and wait for Allow / Deny / Modify.

        Returns (result_text, card_shown, superseded)."""
        name = agent.subagent_name
        if not (self._turn_ctx.get(name) or {}).get("triggered_by_director"):
            return (self._tr("order_refused_not_asked"), False, False)
        palette = self._autonomy_allowed_tools(build_tools(
            [t for t in (agent.tools or DEFAULT_TOOLS) if plugin_api.get_tool(t) is None]), agent)
        tool = str(args.get("tool") or "").strip().lower()
        if tool not in palette:
            return (self._tr("order_bad_tool", tool=repr(tool or "(none)"),
                             tools=", ".join(palette)), False, False)
        context = " ".join(str(args.get("context") or "").split())
        if not context:
            return (self._tr("order_no_context"),
                    False, False)
        if len(context) > 400:
            return (self._tr("order_context_too_long"),
                    False, False)
        limits = args.get("args") or {}
        if isinstance(limits, str):
            try:
                limits = json.loads(limits) if limits.strip() else {}
            except ValueError:
                limits = None
        if not isinstance(limits, dict):
            return (self._tr("order_bad_args"), False, False)
        params = [n for n, _ in TOOL_BY_NAME[tool]["params"]]
        unknown = [k for k in limits if k not in params]
        if unknown:
            return (self._tr("order_unknown_param", tool=tool, unknown=", ".join(map(repr, unknown)), params=", ".join(params)), False, False)
        limits = {k: v for k, v in limits.items() if v not in (None, "")}
        rules = self._autonomy_rules.get(name, [])
        if len(rules) >= self._AUTONOMY_MAX_RULES:
            return (self._tr("order_too_many", count=len(rules), ids=", ".join(r["rule_id"] for r in rules)), False, False)
        for r in rules:
            if r["tool"] == tool and r["args"] == limits and r["context"].lower() == context.lower():
                return (self._tr("order_duplicate", rule_id=r["rule_id"]), False, False)
        for c in self._team_cards.values():
            if c["officer"] == name and c["tool"] == tool and c["args"] == limits:
                return (self._tr("order_card_already_waiting"), False, False)

        reason = " ".join(str(args.get("reason") or "").split())[:300]
        proposal_id = uuid.uuid4().hex[:12]
        shown_args = self._autonomy_args_display(tool, limits)
        self._log_action(self._actor_for(agent), "autonomy", "autonomy_proposed", {
            "proposal_id": proposal_id, "tool": tool, "args": limits,
            "context": context, "reason": reason, "round": self.round_num})
        # Asked for on a team turn: the card opens in the Team tab (the officer's face on it),
        # and the order reports to the team chat whenever it fires.
        channel = "Team" if name in getattr(self, "_team_turn", {}) else "Director"
        frame = {
            "type": "autonomy_proposal",
            "proposal_id": proposal_id,
            "agent_name": name,
            "talkinghead_endpoint": agent.talkinghead_endpoint,
            "tool": tool,
            "args_display": shown_args,
            "context": context,
            "reason": reason,
            "round": self.round_num,
            "timestamp": _now(),
            # Only on a team card, so every other frame is unchanged.
            **({"channel": "Team"} if channel == "Team" else {}),
        }
        if channel == "Team" and self._director_policy is None:
            # A team card does not hold the team: the officer's turn ends here, the next
            # officer runs, and the card waits in the Team tab until the Director answers
            # (no timeout). The answer is posted to the team chat (_resolve_team_card).
            self._team_cards[proposal_id] = {
                "officer": name, "tool": tool, "args": limits, "context": context,
                "shown_args": shown_args}
            await self._send(frame)
            return (self._tr("order_card_sent"), True, False)
        async with self._director_attention_lock:
            await self._send(frame)
            decision = await self._await_autonomy_decision(proposal_id)

        if decision.get("superseded") or decision.get("timeout"):
            await self._send({"type": "autonomy_update", "proposal_id": proposal_id,
                              "status": "withdrawn"})
            why = (self._ph("order_withdrawn_moved_on")
                   if decision.get("superseded") else self._ph("order_withdrawn_timeout"))
            return (self._tr("order_withdrawn", why=why),
                    True, bool(decision.get("superseded")))
        text, _rule = await self._apply_autonomy_decision(
            agent, decision, proposal_id, tool, limits, context, shown_args, channel)
        return text, True, False

    async def _apply_autonomy_decision(self, agent: AgentConfig, decision: dict,
                                       proposal_id: str, tool: str, limits: dict,
                                       context: str, shown_args: str,
                                       channel: str) -> Tuple[str, Optional[dict]]:
        """Record the Director's Allow / Deny / Modify. Returns (text for the officer, the new
        rule or None when declined)."""
        name = agent.subagent_name
        if str(decision.get("decision") or "").lower() != "accept":
            note = self._ph("order_denied_no_director") if decision.get("auto") else ""
            self._autonomy_denied.setdefault(name, []).append(
                self._ph("denied_order_entry", tool=tool, args=shown_args, context=context))
            return self._tr("order_denied", note=note), None

        final = " ".join(str(decision.get("context") or "").split()) or context
        edited = final != context
        self._autonomy_seq += 1
        rule = {"rule_id": f"R{self._autonomy_seq}", "tool": tool, "args": limits,
                "context": final, "original_context": context, "edited": edited,
                "round": self.round_num, "proposal_id": proposal_id, "channel": channel}
        self._autonomy_rules.setdefault(name, []).append(rule)
        self._log_action(self._actor_for(agent), "autonomy", "autonomy_rule_added", dict(rule))
        await self._send({"type": "autonomy_update", "proposal_id": proposal_id,
                          "status": "edited" if edited else "accepted",
                          "rule_id": rule["rule_id"], "context": final})
        print(f"[router]   ⚙ {name}: standing order {rule['rule_id']} added "
              f"({tool} {shown_args}{', edited' if edited else ''}).")
        return (self._tr("order_allowed", rule_id=rule["rule_id"], tool=tool, args=shown_args,
                         context=final,
                         edited=self._tr("order_allowed_edited", proposed=context) if edited else ""),
                rule)

    async def _resolve_team_card(self, proposal_id: str, msg: dict) -> None:
        """The Director answered a card asked for in the team chat: record it and say so in
        the team chat, as the officer, so everyone (the officer included, through its orders
        list) sees the outcome. Wakes nobody."""
        card = self._team_cards.pop(proposal_id, None)
        agent = self._get_agent_by_name(card["officer"]) if card else None
        if agent is None:
            return
        _text, rule = await self._apply_autonomy_decision(
            agent, msg, proposal_id, card["tool"], card["args"], card["context"],
            card["shown_args"], "Team")
        if rule is not None:
            line = (self._cl("order_team_approved", rule_id=rule["rule_id"], tool=card["tool"], args=card["shown_args"], context=rule["context"]))
        else:
            line = (self._cl("order_team_declined", tool=card["tool"], args=card["shown_args"]))
        await self._send_team_message(agent, line, "agent_response", "router_template")

    async def _await_autonomy_decision(self, proposal_id: str) -> dict:
        """Wait for autonomy_decision on the shared pending slot (5 min). A director_policy
        cannot judge a standing order, so it is declined without a card wait."""
        if self._director_policy is not None:
            return {"decision": "deny", "auto": True}
        fut = asyncio.get_event_loop().create_future()
        self._pending_choice = fut
        self._pending_autonomy_id = proposal_id
        try:
            msg = await asyncio.wait_for(fut, timeout=300.0)
            if msg.get("superseded"):
                return {"superseded": True}
            return msg
        except asyncio.TimeoutError:
            return {"timeout": True}
        finally:
            if self._pending_choice is fut:
                self._pending_choice = None
            if self._pending_autonomy_id == proposal_id:
                self._pending_autonomy_id = None

    def _handle_autonomy_decision(self, msg: dict) -> None:
        """The Director clicked Allow, Deny, or submitted a Modify edit on a card."""
        pid = msg.get("proposal_id")
        self._log_action(HUMAN_DIRECTOR_ACTOR, "autonomy", "autonomy_decision", {
            "proposal_id": pid, "agent_name": msg.get("agent_name"),
            "decision": msg.get("decision"), "context": msg.get("context"),
            "edited": bool(msg.get("edited"))},
            click_seq=msg.get("click_seq"), client_ts=msg.get("timestamp"))
        if pid in self._team_cards:
            t = asyncio.create_task(self._resolve_team_card(pid, msg))
            t.add_done_callback(self._on_round_task_done)
            return
        fut = self._pending_choice
        if pid and pid == self._pending_autonomy_id and fut is not None and not fut.done():
            fut.set_result(msg)
        else:
            print(f"[router]   ⚠️  autonomy_decision for {pid!r} with no matching card pending.")

    async def _remove_autonomy_rule(self, agent: Optional[AgentConfig], rule_id,
                                    by: str) -> str:
        """Cancel a standing order. `agent` None = search every officer (developer panel)."""
        rid = str(rule_id or "").strip().upper()
        owners = ([agent.subagent_name] if agent is not None else list(self._autonomy_rules))
        for owner in owners:
            rules = self._autonomy_rules.get(owner, [])
            for r in rules:
                if r["rule_id"] == rid:
                    rules.remove(r)
                    officer = agent or self._get_agent_by_name(owner)
                    self._log_action(self._actor_for(officer) if by == "officer" else
                                     HUMAN_DIRECTOR_ACTOR if by == "director" else SYSTEM_ACTOR,
                                     "autonomy", "autonomy_rule_removed",
                                     {"rule_id": rid, "officer": owner, "by": by, "rule": r})
                    if officer is not None:
                        await self._send_agent_response(
                            officer, self._cl("order_cancelled", rule_id=rid, tool=r["tool"], context=r["context"]), "agent_response", origin="router_template")
                    return self._tr("order_cancel_done", rule_id=rid)
        have = ", ".join(r["rule_id"] for o in owners for r in self._autonomy_rules.get(o, []))
        return self._tr("order_cancel_unknown", rule_id=rid or "(none)",
                        current=(self._tr("order_cancel_current", ids=have) if have
                                 else self._tr("order_cancel_none")))
