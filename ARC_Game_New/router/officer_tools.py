"""The officers' tools: dispatching each call, running action calls through cora.executor, the action menu and the commit ledger.

A mixin of router.session.Session; its methods use the Session's state."""
from __future__ import annotations

import re

from typing import List, Tuple, Optional


from router.config import AgentConfig
from router.scope import filter_actions
from cora.tools import TOOLS
# The typed action tools (build/hire/train/staff/deconstruct/task/transfer) the officer emits;
# Session._execute_calls runs them through cora.executor.
_CORA_ACTION_TOOLS = {t["name"] for t in TOOLS}
from router import plugin_api
from cora import executor
from cora.actions import site_label, staff_plan
from cora.observation import officer_text, resolve_task_ref, task_group, task_tokens, vehicle_capacity

from router.prompt_texts import prompt_text
from router.common import _CORA_ACTION_TOOLS, _num, _enumerate_actions, _num_free_vehicles
from router.plugin_context import _SessionToolContext

# A message that invokes a standing order ("under my standing order", "per R3").
_ORDER_CLAIM_RE = re.compile(r"\bstanding orders?\b|\bR\d+\b", re.IGNORECASE)

# "I've already committed it", "is already taken", "I've just taken the $5,000 daily allocation".
_DONE_CLAIM_RE = re.compile(
    r"\bi(?:'ve| have)?\s+(?:just\s+|already\s+)?(?:taken|took|committed|chose|chosen|picked|answered|"
    r"resolved|accepted|claimed|handled|sent|requested|grabbed|selected|approved|locked in|secured)\b"
    r"|\b(?:already|just)\s+(?:taken|committed|answered|resolved|handled|done|claimed|requested|locked in|secured)\b"
    r"|\bis (?:already )?(?:committed|taken|handled|done|answered|resolved)\b", re.IGNORECASE)
_TITLE_STOP = {"request", "community", "alert", "task", "first", "advisory"}
# An officer suggesting automation ("Want me to grab it every day on a standing order?").
_SUGGESTS_ORDER_RE = re.compile(r"\bstanding order\b|\bautomat", re.IGNORECASE)


def _claimed_open_tasks(message: str, tasks: list, skip_ids: set) -> List[str]:
    """Tokens of still-open tasks that one sentence of `message` both names and calls done.

    Sentence-level, and only tasks the state can show are still open: in the 2026-10-30 playtest
    this flagged 4 of 717 officer-to-Director messages, all four false ("FUND_STORM is already
    committed at $50k" while it sat open). Matching whole messages instead flagged two true ones."""
    tokens = task_tokens(tasks)
    out = []
    for sentence in re.split(r"(?<=[.!?;—])\s+", message):
        if not _DONE_CLAIM_RE.search(sentence):
            continue
        low = sentence.lower()
        for t in tasks:
            tok = tokens.get(t.get("taskId"), "")
            if not t.get("choices") or t.get("taskId") in skip_ids or tok in out:
                continue
            title = str(t.get("taskTitle") or "").lower()
            words = [w for w in re.findall(r"[a-z]+", title) if len(w) > 3 and w not in _TITLE_STOP]
            hit = sum(w in low for w in words)
            if (tok and tok.split("#")[0].lower() in low) or (title and title in low) \
                    or (len(words) >= 2 and hit >= max(2, len(words) - 1)):
                out.append(tok)
    return out


class OfficerToolsMixin:

    def _may_answer_task(self, agent: "AgentConfig", task: dict) -> bool:
        """True if `agent`'s subaction_space admits this task's coarse group.

        Probes the SAME filter every action goes through (a synthetic task_choice
        row), so a {"category":"all"} director and a
        {"category":"task_choice","group":<slug>} officer are both handled by one
        code path — the config is the single source of truth for who answers what.
        """
        probe = {"action_type": "task_choice",
                 "task_choice": {"group": task_group(task)}}
        return bool(filter_actions([probe], agent.subaction_space))


    @staticmethod
    def _transfer_trip_note(action: dict, game_state: dict) -> str:
        """For a committed transfer, say how many vehicle trips it actually needs.

        WHY THIS IS A TOOL RESULT AND NOT A PROMPT RULE. DeliverySystem.CreateDeliveryTask
        loops `Mathf.Min(remaining, maxCapacity)` and returns a LIST, so a request larger
        than one vehicle load is split into that many trips, each needing its own vehicle.
        Measured: an officer told to move 400 food with 3 vehicles free committed it and
        reported "Sent 400 food" with no caveat -- yet asked directly, the SAME officer
        computed "4 vehicles (400 / 100 load each), we've got 3 free" correctly off the
        same observation. It could do the arithmetic; it just didn't think to, under a
        direct instruction. Telling it harder in the prompt is the lever that already
        failed, so the count is returned as engine fact alongside the action instead.

        Returns "" when the transfer fits in one trip, when the fleet covers it, or when
        the load/quantity is unknown -- a note that fires on every transfer is noise.
        """
        t = action.get("transfer") or action.get("resource_transfer") or {}
        try:
            qty = int(t.get("quantity") or 0)
        except (TypeError, ValueError):
            return ""
        load = vehicle_capacity(game_state)
        if not qty or not load:
            return ""
        trips = -(-qty // int(load))          # ceil
        if trips <= 1:
            return ""
        free = _num_free_vehicles(game_state)
        note = prompt_text("phrases", "transfer_trips", trips=trips, load=load)
        if free is not None:
            note += (prompt_text("phrases", "transfer_trips_wait", free=free, waiting=trips - free)
                     if trips > free else prompt_text("phrases", "transfer_trips_covered", free=free))
        return note

    @staticmethod
    def _humanize_committed_action(action: dict) -> str:
        """Plain-English past-tense confirmation of a just-committed action.

        Feeds the director-facing "Action: ..." chat bubble — no emojis, no
        command-tag syntax, no indices. Derives its wording from the action's
        structured sub-dict + cost so the bubble reads like a log line a person
        wrote ("Built Shelter at Riverside for $2,000"). Falls back to the
        action's own description if a type is unrecognized.
        """
        def money(v):
            try:
                v = int(round(float(v)))
            except (TypeError, ValueError):
                return None
            return f"${v:,}" if v > 0 else None

        atype = action.get("action_type")
        cost = money(action.get("cost"))
        if atype == "construction":
            c = action.get("construction") or {}
            btype = c.get("building_type") or "facility"
            site = site_label(c["site_id"]) if c.get("site_id") is not None \
                else prompt_text("phrases", "receipt_any_site")
            s = prompt_text("phrases", "receipt_built", building=btype, site=site)
            return s + (prompt_text("phrases", "receipt_cost", cost=cost) if cost else "")
        if atype == "worker":
            w = action.get("worker") or {}
            q = w.get("quantity") or 0
            wt = w.get("worker_action_type") or ""
            if wt == "train_untrained":
                s = prompt_text("phrases", "receipt_training", count=q, s="s" if q != 1 else "")
            elif wt == "hire_trained":
                s = prompt_text("phrases", "receipt_hired_trained", count=q, s="s" if q != 1 else "")
            else:  # hire_untrained (and any unknown hire variant)
                s = prompt_text("phrases", "receipt_hired_untrained", count=q, s="s" if q != 1 else "")
            return s + (prompt_text("phrases", "receipt_cost", cost=cost) if cost else "")
        if atype == "resource_transfer":
            t = action.get("transfer") or action.get("resource_transfer") or {}
            q = t.get("quantity") or 0
            res = t.get("resource_type") or "supplies"
            res_label = {"FoodPacks": "food packs", "Population": "people"}.get(res, res)
            src = t.get("source_facility") or "source"
            dst = t.get("destination_facility") or "destination"
            s = prompt_text("phrases", "receipt_transferred", count=q, resource=res_label, source=src, dest=dst)
            return s + (prompt_text("phrases", "receipt_cost", cost=cost) if cost else "")
        if atype == "worker_assignment":
            a = action.get("assignment") or action.get("worker_assignment") or {}
            q = a.get("quantity") or 0
            bname = a.get("building_name") or "a facility"
            return prompt_text("phrases", "receipt_assigned", count=q, s="s" if q != 1 else "", building=bname)
        if atype == "deconstruction":
            d = action.get("deconstruction") or {}
            bname = d.get("building_name") or "a facility"
            return prompt_text("phrases", "receipt_deconstructed", building=bname)
        # Unknown type: fall back to the enumerator's own description.
        return str(action.get("description") or prompt_text("phrases", "receipt_unknown"))

    def _render_action_list(self, filtered_actions: List[dict]) -> str:
        """Render the filtered actions as an indexed list (index == execute index).

        The menu comes from the live game state, so what is already done is simply not offered.
        """
        if not filtered_actions:
            return self._ph("no_actions")
        lines = []
        for i, a in enumerate(filtered_actions):
            lines.append(
                f"{i}. [{a.get('action_type', '?')}] {a.get('description', '?')} "
                f"(cost: ${_num(a.get('cost')):,})"
            )
        return "\n".join(lines)

    def _render_options_compact(self, filtered_actions: List[dict], game_state: dict) -> str:
        """Compact affordance view, grouped by action tool: what the officer can do now and the
        arguments to call each tool with. Nothing references a volatile menu index.

        (a) Task rows carry the stable task token (cora.observation.task_tokens, from the RAW
            task, so it matches what the task tool accepts), not a turn-to-turn taskId.
        (b) The menu is built from the live game state (refreshed after every commit), so what
            is already done is simply not offered; there is no router-side ledger.
        """
        if not filtered_actions:
            return self._ph("no_actions")
        avail = list(filtered_actions)

        sites: dict = {}          # site_id -> [site_name, {building_types}]
        hire = {"untrained": 0, "trained": 0}
        train = 0
        staff: dict = {}          # building_name -> max assignable quantity
        decon: List[str] = []
        transfer: List[str] = []
        tasks: dict = {}          # taskId -> {token, title, choices:[(cid, text)]}

        for a in avail:
            t = a.get("action_type")
            if t == "construction":
                c = a.get("construction", {})
                sid, bt = c.get("site_id"), c.get("building_type")
                sites.setdefault(sid, [site_label(sid), set()])[1].add(bt)
            elif t == "worker":
                w = a.get("worker", {})
                wat, q = w.get("worker_action_type"), (w.get("quantity") or 0)
                if wat == "hire_untrained":
                    hire["untrained"] = max(hire["untrained"], q)
                elif wat == "hire_trained":
                    hire["trained"] = max(hire["trained"], q)
                elif wat == "train_untrained":
                    train = max(train, q)
            elif t == "worker_assignment":
                # cora.actions nests these fields under "assignment" (see
                # WorkerAssignmentAction.to_dict), NOT "worker_assignment".
                wa = a.get("assignment", {})
                bn, q = wa.get("building_name"), (wa.get("quantity") or 0)
                if bn:
                    staff[bn] = max(staff.get(bn, 0), q)
            elif t == "deconstruction":
                bn = a.get("deconstruction", {}).get("building_name")
                if bn and bn not in decon:
                    decon.append(bn)
            elif t == "resource_transfer":
                tr = a.get("transfer", {})
                res = "food" if tr.get("resource_type") == "FoodPacks" else "people"
                transfer.append(f"{res}: {tr.get('source_facility')} -> "
                                f"{tr.get('destination_facility')} (up to {tr.get('quantity')})")
            elif t == "task_choice":
                tc = a.get("task_choice", {})
                tid, cid = tc.get("taskId"), tc.get("choiceId")
                if tid not in tasks:
                    tok = task_tokens(game_state.get("allActiveTasks") or []).get(tid, f"TASK_{tid}")
                    tasks[tid] = {"token": tok, "title": tc.get("taskTitle") or "", "choices": []}
                desc = a.get("description", "")
                marker = f"choice {cid}: "
                text = desc.split(marker, 1)[-1] if marker in desc else ""
                if tc.get("unavailable"):
                    text += f" (UNAVAILABLE now: {tc['unavailable']})"
                tasks[tid]["choices"].append((cid, text))

        lines = [self._t("options_header")]
        if sites:
            lines.append("  build(type, site_id):")
            # Collapse consecutive sites that offer the SAME building types into one range.
            # A kitchen-scoped officer was shown fifteen lines that differed only by an id —
            # "site 0 (AbandonedSite (1)): Kitchen" repeated down the page — which was the
            # bulk of its per-turn message and buried the parts that actually varied. The
            # site ids are unchanged and still individually addressable; only the rendering
            # is folded.
            ordered = sorted(sites, key=lambda s: (s is None, s))
            run: list = []

            def _flush(run_ids):
                if not run_ids:
                    return
                types = ", ".join(sorted(sites[run_ids[0]][1]))
                if len(run_ids) == 1:
                    sid = run_ids[0]
                    lines.append(f"    site {sid} ({sites[sid][0]}): {types}")
                else:
                    names = {sites[s][0].rstrip("0123456789() ") for s in run_ids}
                    kind = names.pop() if len(names) == 1 else "site"
                    lines.append(f"    sites {run_ids[0]}-{run_ids[-1]} "
                                 f"({len(run_ids)}x {kind}): {types}")

            for sid in ordered:
                same = run and sorted(sites[sid][1]) == sorted(sites[run[-1]][1])
                contiguous = same and isinstance(sid, int) and isinstance(run[-1], int) \
                    and sid == run[-1] + 1
                if contiguous:
                    run.append(sid)
                else:
                    _flush(run)
                    run = [sid]
            _flush(run)
        # The menu offers hire/train in bundles (cora.actions MAX_HIRE_BUNDLE / MAX_TRAIN_BUNDLE),
        # but the executor covers any count by repeating them. Showing the bundle size as the
        # limit ("untrained up to 5") made an officer that wanted 20 call hire(5) four times,
        # one call per step, until max_steps ran out (2026-11-16 playtest B: 4 x "Hired 5").
        ws = game_state.get("workforceState") or {}
        hires = [k for k in ("untrained", "trained") if hire[k]]
        if hires:
            lines.append(f"  hire(kind, count): {' or '.join(hires)}, any count in one call")
        if train:
            free_un = ws.get("freeUntrainedWorkers")
            lines.append(f"  train(count): up to "
                         f"{free_un if isinstance(free_un, int) and free_un > train else train} untrained")
        # Only buildings the free workers can staff FULLY (the game runs nothing else, for
        # humans or officers): the per-count menu rows also exist for ones they can't.
        facs = {f.get("facilityName"): f for f in (game_state.get("mapState") or {}).get("facilities", [])}
        staffable = [bn for bn in staff
                     if bn in facs and staff_plan(facs[bn], ws.get("freeTrainedWorkers", 0),
                                                  ws.get("freeUntrainedWorkers", 0))]
        if staffable:
            lines.append("  staff(site): " + ", ".join(staffable))
        if decon:
            lines.append("  deconstruct(site): " + ", ".join(decon))
        if transfer:
            lines.append("  transfer(resource, source, dest, qty): " + "  ".join(transfer))
        for tid, tk in tasks.items():
            opts = "  ".join(f"[{cid}] {txt}" for cid, txt in tk["choices"])
            lines.append(f'  task(task_id="{tk["token"]}", choice_id)  "{tk["title"]}": {opts}')
        return "\n".join(lines)

    def _resolve_task(self, game_state: dict, query: str) -> Optional[dict]:
        """Find the active task the agent means by `query`: a numeric taskId, a
        stable token (FOOD_C01…), or a distinctive title substring. Returns the
        raw task dict, or None if nothing matches."""
        q = str(query).strip()
        ql = q.lower()
        if not ql:
            return None
        tasks = game_state.get("allActiveTasks") or []
        try:                       # 1. taskId or token (CASEWORK_MOTEL#41), as the executor reads it
            tid = resolve_task_ref(tasks, q)
            return next(t for t in tasks if t.get("taskId") == tid)
        except (ValueError, StopIteration):
            pass
        for t in tasks:            # 2. title substring
            title = (t.get("taskTitle") or t.get("title") or "").lower()
            if title and ql in title:
                return t
        return None

    def _responsibility_lookup_text(self, agent: AgentConfig, args: dict,
                                    game_state: dict) -> str:
        """Answer a responsibility_lookup tool call as readable text."""
        roster = self._roster_lines(agent)

        # --- task mode: who answers this task ---
        task_q = str(args.get("task") or "").strip()
        if task_q:
            t = self._resolve_task(game_state, task_q)
            if t is None:
                return (self._tr("lookup_no_task", query=repr(task_q), roster=roster))
            grp = task_group(t)
            token = task_tokens(game_state.get("allActiveTasks") or []).get(t.get("taskId"))
            title = t.get("taskTitle") or t.get("title") or f"task {t.get('taskId')}"
            probe = {"action_type": "task_choice", "task_choice": {"group": grp}}
            owners = self._owning_agents(probe)
            what = self._ph("lookup_task_what", title=title, token=token, id=t.get("taskId"), group=grp)
            hint = (self._tr("lookup_task_no_owner", group=grp))
            return self._owner_lines(agent, what, owners, roster, hint)

        # --- action mode: who owns this kind of action ---
        category = str(args.get("category") or "").strip()
        if not category:
            return roster
        building_type = str(args.get("building_type") or "").strip() or None
        probe = {"action_type": category}
        if building_type:
            # flat fallback consumed by router.scope._building_token_of
            probe["building_type"] = building_type
        owners = self._owning_agents(probe)
        what = category + (self._ph("lookup_action_of", building=building_type) if building_type else "")
        hint = self._tr("lookup_action_no_owner")
        return self._owner_lines(agent, what, owners, roster, hint)

    async def _dispatch_continuous_tool(
        self,
        agent: AgentConfig,
        tool_call: dict,
        game_state: dict,
        all_actions: List[dict],
        filtered_actions: List[dict],
        brief_only: bool = False,
        _skip_registry: bool = False,
        already_spoke: bool = False,
    ) -> Tuple[str, dict, List[dict], List[dict], dict]:
        """Execute one tool call against the real game backends.

        Returns (result_text, game_state, all_actions, filtered_actions, meta).
        `meta` = {"executed": int, "finish": bool}. No gating EXCEPT the reactive
        brief-only guard: on an unprompted reactive turn the acting tools are not in
        the palette, but a text/ReAct-mode model could still emit one — so we refuse
        it here too rather than trust the palette alone. Otherwise the agent's chosen
        tool is carried out and the honest result is returned to it.
        """
        name = tool_call.get("name")
        meta = {"executed": 0, "finish": False}
        args = tool_call.get("arguments") or {}

        if brief_only and name in self._ACTING_TOOLS:
            # A standing order the Director approved is the one thing an officer may do on
            # a turn nobody asked it to take: that typed tool, within the order's argument
            # limits. It then runs through the normal (non-brief) path, tagged with the rule.
            rule = (self._autonomy_rule_for(agent, name, args)
                    if name in _CORA_ACTION_TOOLS else None)
            if rule is not None:
                return await self._run_under_standing_order(
                    agent, rule, tool_call, game_state, all_actions, filtered_actions,
                    _skip_registry)
            refusal = (self._tr("refused_not_addressed"))
            if self._autonomy_rules.get(agent.subagent_name):
                refusal = (self._tr("refused_not_covered"))
            return (refusal, game_state, all_actions, filtered_actions, meta)

        # The typed action tools (cora.tools) run through the shared executor.
        if name in _CORA_ACTION_TOOLS:
            return await self._execute_calls(agent, [(name, args)], game_state, all_actions,
                                             filtered_actions, meta)

        # Plugin tools (router.plugin_api registry) take precedence — a contributor tool, or one that
        # overrides a built-in by name, dispatches here. Inert when no plugins are loaded.
        # Acting plugin tools obey the same reactive brief-only gate as built-in acting tools.
        _plugin_spec = None if _skip_registry else plugin_api.get_tool(name)
        if _plugin_spec is not None:
            if brief_only and _plugin_spec.acting:
                return (
                    self._tr("refused_not_addressed_plugin"),
                    game_state, all_actions, filtered_actions, meta,
                )
            _ctx = _SessionToolContext(self, agent, game_state, all_actions, filtered_actions)
            _res = await plugin_api.run_tool(_plugin_spec, _ctx, args)
            meta["executed"] = _res.executed
            meta["finish"] = _res.finish
            return (_res.text, self._latest_game_state or game_state,
                    _ctx.all_actions, _ctx.filtered_actions, meta)

        if name == "read_state":
            # Read the freshest state the router holds (kept current by every execute
            # commit + the per-turn get_game_state pull), so a look-up reflects reality
            # — including the officer's own just-executed actions — not a stale snapshot.
            fresh = self._latest_game_state or game_state
            return officer_text(self._filter_state(fresh, agent)), \
                game_state, all_actions, filtered_actions, meta

        # Granular getters — one slice of the same filtered observation each, so an
        # officer can pull just the detail it needs without re-dumping read_state.
        # get_logistics needs the officer's enumerated actions (the affordance block
        # is derived from them); the others are pure state slices.
        if name in ("get_facilities", "get_workforce", "get_tasks", "get_logistics"):
            fs = self._filter_state(self._latest_game_state or game_state, agent)
            section = name[len("get_"):]
            text = officer_text(fs, section, filtered_actions if section == "logistics" else None)
            return text, game_state, all_actions, filtered_actions, meta

        if name == "list_actions":
            filtered_actions = filter_actions(all_actions, agent.subaction_space)
            # The shared header text, NOT a config's turn-message override of it: this is a
            # tool result, and it read the same under every config before the texts moved.
            return (prompt_text("turn_instructions", "actions_header") + "\n"
                    + self._render_options_compact(filtered_actions, game_state)), \
                game_state, all_actions, filtered_actions, meta

        if name == "responsibility_lookup":
            return self._responsibility_lookup_text(agent, args, game_state), \
                game_state, all_actions, filtered_actions, meta

        if name == "propose_choices":
            result_text, game_state, all_actions, filtered_actions, executed, superseded, result_rows = \
                await self._continuous_propose(agent, args, game_state, all_actions, filtered_actions)
            meta["executed"] = executed
            # Surface the REAL per-action rows (the action tools' shape) so the logger
            # tallies genuine attempts/successes; an empty list (nothing selected /
            # superseded) correctly contributes zero attempted actions.
            meta["results"] = result_rows
            # A superseded proposal (director advanced the round or sent a new
            # instruction) ends this turn: the follow-up turn — the new round's
            # subagent or the director-message task — handles what comes next.
            # Without this the parked turn could immediately re-propose and
            # re-block the lock.
            if superseded:
                meta["finish"] = True
            else:
                # A live proposal surfaced choice cards to the director — director-facing.
                meta["spoke"] = True
            return result_text, game_state, all_actions, filtered_actions, meta

        if name == "send_message":
            message = str(args.get("message") or "").strip()
            if not message:
                return self._tr("message_empty"), game_state, all_actions, filtered_actions, meta
            to = str(args.get("to") or "Director").strip() or "Director"
            allowed = self._recipients_for(agent)
            if to not in allowed:
                # The enum should make this unreachable, but a model can still emit a name
                # outside it. Refuse with the real list rather than silently delivering to the
                # director: a misdelivered message read as a successful handoff is exactly the
                # failure this channel exists to make impossible.
                return self._tr("message_bad_recipient", to=repr(to), allowed=", ".join(allowed)), \
                    game_state, all_actions, filtered_actions, meta
            # A round-start message that invokes a standing order when no order ran this turn is
            # the false "I'm answering it now under my standing order" of the 2026-10-30 playtest.
            # Bounced once, so the officer either makes the call or words it as not done.
            ctx = self._turn_ctx.setdefault(agent.subagent_name, {})
            if (brief_only and self._autonomy_rules.get(agent.subagent_name)
                    and not ctx.get("order_executed") and not ctx.get("order_claim_bounced")
                    and _ORDER_CLAIM_RE.search(message)):
                ctx["order_claim_bounced"] = True
                meta["refused"] = True
                return (self._tr("message_order_claim")), \
                    game_state, all_actions, filtered_actions, meta
            # A message calling an open task done when no call answered it ("I've just taken the
            # $5,000 daily allocation" with the task still open). Bounced once per turn.
            # The team chat is read by the Director too, so the same honesty check applies there.
            if to in ("Director", "Team") and not ctx.get("task_claim_bounced"):
                answered = self._officer_answered_tasks.get(agent.subagent_name, set())
                claimed = _claimed_open_tasks(message, (game_state or {}).get("allActiveTasks") or [],
                                              answered)
                if claimed:
                    ctx["task_claim_bounced"] = True
                    meta["refused"] = True
                    return (self._tr("message_task_claim", tasks=", ".join(claimed))), game_state, all_actions, filtered_actions, meta
            await self._send_agent_response(agent, message, "agent_response", to=to)
            if to == "Director" and _SUGGESTS_ORDER_RE.search(message) \
                    and not self._autonomy_rules.get(agent.subagent_name):
                self._automation_suggested.add(agent.subagent_name)
            # `spoke` is what the post-loop fallback uses to decide whether the DIRECTOR got a
            # reply. A message to a peer is real work but it is NOT a reply to the director, so
            # it must not suppress that fallback -- otherwise an officer the director addressed
            # could answer its colleague and leave the director staring at a silent bubble.
            if to in ("Director", "Team"):
                meta["spoke"] = True
            return self._tr("message_delivered", to=to), \
                game_state, all_actions, filtered_actions, meta

        if name == "add_to_autonomy_list":
            text, shown, superseded = await self._continuous_autonomy_propose(agent, args)
            if superseded:
                meta["finish"] = True
            elif shown:
                meta["spoke"] = True      # the card is director-facing, like a proposal
            return text, game_state, all_actions, filtered_actions, meta

        if name == "remove_autonomy_rule":
            return (await self._remove_autonomy_rule(agent, args.get("rule_id"), by="officer"),
                    game_state, all_actions, filtered_actions, meta)

        if name == "finish":
            note = str(args.get("note") or "").strip()
            # The note is for an officer that ends its turn without having spoken. After a
            # send_message it arrived as a second, third-person recap of the same reply
            # ("flagged to Director and asked how they want to proceed"), the clutter
            # playtesters asked to cut.
            # On an all-hands or colleague-woken team turn, finishing IS the "nothing for me"
            # answer: its note ("Standing by", "nothing to act on") stays in the officer's own
            # transcript and is not posted to the team.
            team_pass = getattr(self, "_team_turn", {}).get(agent.subagent_name) in ("all", "peer")
            # An unprompted round-start turn speaks only through send_message (one message,
            # checked for false order/task claims). Its finish note is the "nothing needs the
            # Director" case the turn text asks to keep quiet: posted, it repeated the same
            # status line every round (2026-11-16 playtests A and C: 17 identical "All facilities
            # fully staffed..." lines) and carried unchecked promises ("R1 will staff both").
            if note and not already_spoke and not team_pass and not brief_only:
                await self._send_agent_response(agent, note, "agent_response")
                meta["spoke"] = True
            meta["finish"] = True
            return self._tr("turn_ended"), game_state, all_actions, filtered_actions, meta

        return self._tr("unknown_tool", tool=repr(name)), game_state, all_actions, filtered_actions, meta

    def _out_of_scope_reason(self, agent: AgentConfig, r, game_state: dict,
                             all_actions: List[dict]) -> Optional[str]:
        """When a call fails against the officer's scoped menu but resolves against the full one,
        the target exists and simply isn't this officer's to act on. Say that, and who owns it:
        the scoped resolver alone reported "no built facility matching 'Shelter Alpha'" for a
        shelter that stood on the map (2026-10-30 playtest), and the officer relayed it as fact."""
        try:
            full, tr = executor.plan_turn([(r.tool, r.args)], executor.Menu(all_actions, game_state))
        except Exception:
            return None
        if not full or full[0].status != "resolved" or not full[0].action_indices:
            return None
        return self._not_yours_reason(agent, tr.actions[full[0].action_indices[0]], full[0].summary)

    def _not_yours_reason(self, agent: AgentConfig, action: dict, what: str) -> Optional[str]:
        """'<what> is outside your area; <owner> can' when `action` is outside the officer's
        subaction_space, else None."""
        owners = self._owning_agents(action)
        if agent.subagent_name in owners or filter_actions([action], agent.subaction_space):
            return None
        who = " or ".join(owners) if owners else self._ph("out_of_scope_director")
        return self._tr("out_of_scope", what=what, who=who)

    async def _execute_calls(self, agent: AgentConfig, calls: list, game_state: dict,
                             all_actions: List[dict], filtered_actions: List[dict], meta: dict):
        """Run an officer's typed action calls through cora.executor, the same resolver the
        benchmark and RL use: calls resolve against the officer's scoped menu (so out-of-scope
        targets are invalid), resolved game actions are committed to Unity in the executor's
        ORDER, and task answers are sent one by one. Every outcome is logged and reported back to
        the officer honestly; nothing is remapped.

        Returns (result_text, game_state, all_actions, filtered_actions, meta)."""
        resolved, tr = executor.plan_turn(calls, executor.Menu(filtered_actions, game_state))
        for r in resolved:
            if r.status != "resolved" and not r.malformed:
                r.reason = self._out_of_scope_reason(agent, r, game_state, all_actions) or r.reason
            elif r.status == "resolved":
                # staff() SYNTHESIZES its assignment from the facilities instead of picking it
                # from the scoped menu, so the menu alone never kept it in scope: a Disaster
                # officer (no worker_assignment) staffed buildings under a standing order, then
                # rightly disowned staffing (2026-11-16 playtest B, R1). Every action is checked.
                why = next((w for w in (self._not_yours_reason(agent, tr.actions[i], r.summary)
                                        for i in r.action_indices) if w), None)
                if why:
                    r.status, r.reason = "invalid", why
        ordered = sorted(resolved, key=lambda r: executor.ORDER.get(r.tool, 99))
        to_run, choices, errors, summaries = [], [], [], []       # to_run: (action, CallResult)
        for r in ordered:
            if r.status != "resolved":
                errors.append(r)
            elif r.choice is not None:
                choices.append(r)
                summaries.append(r.summary)
            else:
                to_run.extend((tr.actions[i], r) for i in r.action_indices)
                summaries.append(r.summary)

        def call_of(r):
            return {"tool": r.tool, "args": r.args}

        # No router-side ledger: Unity is the one record of what has been done (the same one the
        # human acts on), and execute_resolved re-reads the game state after every commit.
        exec_results, game_state = (
            await self.execute_resolved([{"kind": "action", "action": a} for a, _ in to_run],
                                        game_state=game_state, scope_agent=agent)
            if to_run else ([], game_state))
        executed, lines, results = 0, [], []
        for (action, r), res in zip(to_run, exec_results):
            success = bool(res.get("success"))
            err = res.get("error_message") or ""
            results.append({"action_id": action.get("action_id"), "action_type": action.get("action_type"),
                            "description": action.get("description"), "cost": action.get("cost") or 0,
                            "success": success, "error": err})
            # Deltas aren't per-action-attributable inside a batched Unity commit, so log the
            # engine-truth outcome only (ok/rejected).
            self._log_action(self._actor_for(agent), "game_action", r.tool,
                             {"action": action, "success": success, "error": err, "call": call_of(r),
                              **self._outcome_fields("ok" if success else "rejected")})
            desc = action.get("description", "(action)")
            c = action.get("construction") or {}
            if action.get("action_type") == "construction" and c.get("site_id") is not None:
                # The game's description names the site by its internal id (AbandonedSite_11);
                # the officer repeats what it reads here, so give it the map's name.
                desc = f"Build {c.get('building_type')} at {site_label(c['site_id'])}"
            if success:
                executed += 1
                await self._fire_hooks(
                    "on_action_executed",
                    {"actor": agent.subagent_name, "source": "officer",
                     "is_human": False, "action": action}, agent=agent)
                # Director-facing commit bubble: one plain-English past-tense line per committed
                # action ("Action: Built Shelter at Riverside for $2,000"); the officer still
                # speaks to the director in its own words via send_message.
                await self._send_agent_response(
                    agent, self._cl("action_receipt", action=self._humanize_committed_action(action)),
                    "agent_response", origin="router_action_receipt")
                lines.append(f"  ✅ {desc}"
                             + (self._transfer_trip_note(action, game_state)
                                if action.get("action_type") == "resource_transfer" else ""))
            else:
                lines.append(f"  ❌ {desc}" + (f" — {err}" if err else ""))
        # Task answers. Scope is enforced through the SAME subaction_space filter as every action
        # (_may_answer_task): an out-of-scope pick is an honest policy signal, not executed.
        choice_lines, answered = [], 0
        by_id = {t.get("taskId"): t for t in (game_state.get("allActiveTasks") or [])}
        for r in choices:
            tid, cid = r.choice["taskId"], r.choice["choiceId"]
            task = by_id.get(tid)
            if task is None:
                self._log_action(self._actor_for(agent), "game_action", "select_task_choice",
                                 {"taskId": tid, "choiceId": cid, "success": False,
                                  "error": "no_such_active_task", "call": call_of(r),
                                  **self._outcome_fields("invalid")})
                choice_lines.append(self._tr("exec_task_missing", task=tid))
                continue
            if not self._may_answer_task(agent, task):
                self._log_action(self._actor_for(agent), "game_action", "select_task_choice",
                                 {"taskId": tid, "choiceId": cid, "success": False,
                                  "error": "out_of_scope", "group": task_group(task), "call": call_of(r),
                                  **self._outcome_fields("invalid")})
                choice_lines.append(self._tr("exec_task_out_of_scope", task=tid, group=task_group(task)))
                continue
            if not self._task_choice_supported:
                choice_lines.append(self._tr("exec_task_unavailable", task=tid, choice=cid))
                continue
            before = self._state_metrics(game_state)
            res, game_state = await self._execute_choice_via_unity(tid, cid, game_state)
            ok = bool(res.get("success"))
            err = res.get("error_message") or ""
            self._log_action(self._actor_for(agent), "game_action", "select_task_choice",
                             {"taskId": tid, "choiceId": cid, "success": ok, "error": err,
                              "call": call_of(r),
                              **self._outcome_fields("ok" if ok else "rejected", before,
                                                     self._state_metrics(game_state),
                                                     is_choice=True, tid=tid)})
            results.append({"kind": "task_choice", "taskId": tid, "choiceId": cid,
                            "success": ok, "error": err})
            if ok:
                answered += 1
                self._officer_answered_tasks.setdefault(agent.subagent_name, set()).add(tid)
                if task.get("stableTaskId"):
                    self._officer_answered_kinds.setdefault(agent.subagent_name, set()).add(
                        task["stableTaskId"])
                await self._fire_hooks(
                    "on_choice_resolved",
                    {"kind": "task_choice", "actor": agent.subagent_name, "source": "officer",
                     "is_human": False, "taskId": tid, "choiceId": cid, "choice": cid,
                     "group": task_group(task), "officer": agent.subagent_name},
                    agent=agent)
                # Director-facing commit bubble: 'Action: Chose "<choice>" for task "<title>"'.
                title = task.get("taskTitle") or task.get("title") or f"task {tid}"
                choice_text = next(((c.get("choiceText") or c.get("text") or "")
                                    for c in (task.get("choices") or []) if c.get("choiceId") == cid), "")
                choice_text = (choice_text or f"choice {cid}").strip()
                await self._send_agent_response(
                    agent, self._cl("task_receipt", choice=choice_text, task=title),
                    "agent_response", origin="router_action_receipt")
                choice_lines.append(self._tr("exec_task_answered", task=tid, choice=cid))
            else:
                choice_lines.append(self._tr("exec_task_rejected", task=tid, choice=cid) + (self._tr("exec_task_rejected_why", error=err) if err else ""))
        for r in errors:
            # A call that resolves to nothing the officer can do now is an action-space error;
            # logged so "can't-execute" stays measurable.
            self._log_action(self._actor_for(agent), "game_action", r.tool,
                             {"success": False, "error": "invalid_call", "detail": r.reason,
                              "call": call_of(r), **self._outcome_fields("invalid")})
            results.append({"success": False, "error": "invalid_call", "detail": f"{r.tool}: {r.reason}"})
        # Refresh the menu after mutating the world.
        all_actions = _enumerate_actions(game_state)
        filtered_actions = filter_actions(all_actions, agent.subaction_space)
        # Answered task choices are game actions too: counting only the to_run rows logged every
        # task-only standing order as "executed: 0" and marked task-only turns as having done nothing.
        meta["executed"] = executed + answered
        meta["results"] = results
        # A task-only call said "Ran 0 action(s); 0 succeeded." before "Answered 1/1".
        parts = [self._tr("exec_ran", count=len(to_run), ok=executed)] if to_run or not choices else []
        if summaries:
            parts.append(self._tr("exec_resolved") + "; ".join(summaries))
        if lines:
            parts.append("\n".join(lines))
        if choices:
            parts.append(self._tr("exec_answered", answered=answered, total=len(choices)))
        if choice_lines:
            parts.append("\n".join(choice_lines))
        if errors:
            parts.append(self._tr("exec_not_executed")
                         + "\n  ".join(f"{r.tool}: {r.reason}" for r in errors))
        body = "\n".join(parts)
        body += self._tr("exec_updated_actions") + self._render_options_compact(filtered_actions, game_state)
        return body, game_state, all_actions, filtered_actions, meta
