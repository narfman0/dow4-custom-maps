#!/usr/bin/env python3
"""Summarise an autorun.sh result folder against the recipe it tested.

    runcheck.py <run dir> <recipe id>

Prints lobby rows, teams, where each headquarters spawned against the plan, what each new player built, which
added resource points spawned and were captured, the commonest errors after the match started, and the simulation
tick timing when the run had "tickStats": true (tools/ticks.py).
"""
import sys, os, json, re, collections, math
run, rid = sys.argv[1], sys.argv[2]
rec = json.loads("\n".join(re.sub(r'^\s*//.*$', '', l) for l in open(f"recipes/{rid}.json").read().splitlines()))
log = open(f"{run}/autoplay.log").read()
print("lobby rows:", re.findall(r"lobby screen rows: (.*)", log)[-1:], "| ready:", re.findall(r"ready to start: (\w+)", log)[-1:], "| teams:", re.findall(r"teams: (team \d+ = slots [\d, ]+)", log))
print("phases:", " > ".join(re.findall(r"phase (\w+):", log)), "|", re.findall(r"phase Quitting: (.*)", log))
rows = [l.split("\t") for l in open(f"{run}/spawns.tsv").read().splitlines()[1:]]
t0 = min(float(r[0]) for r in rows); t1 = max(float(r[0]) for r in rows)
neutral = collections.Counter("req" if "requisition" in r[2] else "power" for r in rows if r[3] == "0" and r[1] == "structure" and ("requisition" in r[2] or "powernode" in r[2]))
print(f"{t1-t0:.0f}s of spawns; neutral points:", dict(neutral))
hq = {int(r[3]): (r[2][4:-3], round(float(r[4])), round(float(r[5]))) for r in rows if "_hq_" in r[2]}
print("HQs:", dict(sorted(hq.items())))
for s in rec["addSlots"]:
    n = str(s["slot"]); got = hq.get(s["slot"])
    off = math.hypot(got[1]-s["hq"][0], got[2]-s["hq"][1]) if got else None
    st = [(f"{float(r[0])-t0:.0f}s", r[2][4:-3]) for r in rows if r[1] == "structure" and r[3] == n]
    units = sum(1 for r in rows if r[1] != "structure" and r[3] == n)
    print(f"  player {n}: HQ {'MISSING' if not got else f'{off:.0f} from plan'}; turrets at start {sum(1 for t,i in st if t=='0s' and 'hq' not in i)}; built later {[x for x in st if x[0]!='0s']}; units {units}")
for p in rec["resources"]:
    x, y = p["at"]
    there = any(r[3] == "0" and abs(float(r[4])-x) < 3 and abs(float(r[5])-y) < 3 for r in rows)
    cap = [(r[2][4:-3], "p"+r[3], f"{float(r[0])-t0:.0f}s") for r in rows if r[3] != "0" and r[1] == "structure" and math.hypot(float(r[4])-x, float(r[5])-y) < 6]
    print(f"  {p['kind']:11} {str((x,y)):13} {'spawned' if there else 'MISSING'} {cap[:1] or ''}")
pl = open(f"{run}/Player.log", errors="replace").read()
i = pl.rfind("StartSinglePlayerScenarioInternal")
errs = collections.Counter(re.sub(r"\d+", "N", l)[:95] for l in pl[i:].splitlines() if l.startswith("<Error>"))
print("errors after start:", errs.most_common(5))
bep = open(f"{run}/LogOutput.log", errors="replace").read()
print("plugin warnings/errors:", [l.strip()[:160] for l in bep.splitlines() if "DoW4 Custom Maps" in l and ("Warning" in l or "Error" in l)])
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from ticks import summary as tick_summary  # tools/ticks.py: only prints when the run has ticks.tsv ("tickStats")
for line in tick_summary(run):
    print(line)
