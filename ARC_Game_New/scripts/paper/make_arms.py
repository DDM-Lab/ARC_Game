"""Build the E6 prompt arms (prompts/minimal_v7_1_{decline,decline_cost,never_motel}.json) from
prompts/minimal_v7_1.json. Run from ARC_Game_New: python scripts/paper/make_arms.py"""
import json
ANCHOR = "  unmet need is lost, not carried over, and an expired request is unmet need.\n"
DECLINE = ("- You do not have to accept every request. Declining a task, or letting it expire, is a legal move;\n"
           "  its only cost is that the request counts as unmet need.\n")
COST = ("- The trade-off: one unplaced person lowers lodging satisfaction by only 1 / (people who requested\n"
        "  lodging over the game), often a few thousand. Lodging cost efficiency is pooled over every occupied\n"
        "  bed-round of the game, and a Motel bed-round costs far more than the best per-unit cost, so even a\n"
        "  few Motel residents can pull lodging efficiency for the whole game toward 0. Compare the two before\n"
        "  sending people to the Motel or choosing a paid lodging option.\n")
NEVER = ("- Never send anyone to the Motel. When a lodging request has no shelter option with room, leave it\n"
         "  unmet (decline it or let it expire) rather than choose a Motel option.\n")
ARMS = {"decline": (DECLINE, "adds an explicit note that requests may be declined"),
        "decline_cost": (DECLINE + COST, "adds the decline note and the satisfaction vs Motel-cost trade-off"),
        "never_motel": (DECLINE + NEVER, "adds the decline note and an instruction never to use the Motel")}
base = json.load(open("prompts/minimal_v7_1.json"))
for arm, (text, what) in ARMS.items():
    d = json.loads(json.dumps(base))
    p = d["sections"]["preamble"]
    assert p.count(ANCHOR) == 1
    d["sections"]["preamble"] = p.replace(ANCHOR, ANCHOR + text)
    d["name"] = f"minimal_v7_1_{arm}"
    d["description"] = base["description"] + f" Variant {d['name']}: {what}."
    json.dump(d, open(f"prompts/{d['name']}.json", "w"), indent=2, ensure_ascii=False)
    open(f"prompts/{d['name']}.json", "a").write("\n")
    print("wrote", d["name"])
