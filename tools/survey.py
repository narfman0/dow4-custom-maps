#!/usr/bin/env python3
"""Look for room for extra bases on the game's skirmish maps (works on the local dump).

    survey.py                 table of every annihilation map in the menu: size, room and resources per player
    survey.py <scenario id>   candidate pairs of new base sites on one map (a site and its mirror image)

A site qualifies when it is reachable, has clearance >= 22 (headquarters sit at about 20), is at least 140 from
every existing headquarters and 30 from resource points, and has at least 3 unowned fortification plots and 2
building plots of its own within reach. Pairs are found with the map's own symmetry (point or mirror), so both
teams get the same. The numbers are a first filter: draw the map (draw_map.py) and look before writing a recipe.
"""
import csv
import json
import math
import sys
from pathlib import Path

from mapgeo import MapGeo

DUMP = Path(__file__).resolve().parent.parent / "dumps" / "build-27288060"


def load(sid):
    sc, bf, bp = (json.loads((DUMP / kind / f"{sid}.json").read_text()) for kind in ("scenarios", "battlefields", "battleplans"))
    links = bp["Data"].get("BattleSlotBaseTemplates") or []
    tp = json.loads((DUMP / "basetemplates" / f"{links[0]['TemplateIdentifier']}.json").read_text()) if links else {"Plots": []}
    slots = {s["BattleSlotId"]: s for s in sc["BattleSlotsConfig"]["BattleSlotConfigs"]["items"] if s["BattleSlotId"] >= 1}
    hqs = {p["StartingStructures"][0]["BattleSlotId"]: (p["Position"]["X"], p["Position"]["Y"])
           for p in tp["Plots"] if p["Identifier"] == "plot_hqs" and p["StartingStructures"]}
    plots = [(p["Identifier"][5:], p["Id"], p["Position"]["X"], p["Position"]["Y"], bool(p["StartingStructures"])) for p in tp["Plots"]]
    res = [(a["StructureIdentifier"], a["SpawnPosition"]["Position"]["X"], a["SpawnPosition"]["Position"]["Y"])
           for a in bp["Data"]["InstantActions"] if a.get("BattleSlotId") == 0 and "StructureIdentifier" in a]
    return sc, bf, slots, hqs, plots, res, (links[0]["TemplateIdentifier"] if links else None)


def reachable(g, start, min_clear):
    g._grid()
    first = (round((start[0] - g.x0) / g.step), round((start[1] - g.y0) / g.step))
    seen, stack = {first}, [first]
    while stack:
        i, j = stack.pop()
        for a, b in ((i + 1, j), (i - 1, j), (i, j + 1), (i, j - 1)):
            if 0 <= a < g.nx and 0 <= b < g.ny and (a, b) not in seen and g._clear[b][a] > min_clear:
                seen.add((a, b))
                stack.append((a, b))
    return seen


def symmetry(hqs, res):
    """The transform (point reflection or mirror) that best maps the map's bases and resource points onto themselves."""
    pts = [(x, y) for _, x, y in res] + list(hqs.values())
    cx, cy = sum(p[0] for p in pts) / len(pts), sum(p[1] for p in pts) / len(pts)

    def mismatch(f):
        e = sorted(min(math.hypot(f(p)[0] - q[0], f(p)[1] - q[1]) for q in pts) for p in pts)
        return e[len(e) * 3 // 4]

    options = {"point": lambda p: (2 * cx - p[0], 2 * cy - p[1])}
    for deg in range(0, 180):
        ux, uy = math.cos(math.radians(deg)), math.sin(math.radians(deg))

        def mirror(p, ux=ux, uy=uy):
            t = (p[0] - cx) * ux + (p[1] - cy) * uy
            return cx + 2 * t * ux - (p[0] - cx), cy + 2 * t * uy - (p[1] - cy)
        options[f"mirror at {deg} deg"] = mirror
    name = min(options, key=lambda k: mismatch(options[k]))
    return name, mismatch(options[name]), options[name], (cx, cy)


def table():
    index = {r["id"]: r for r in csv.DictReader((DUMP / "scenarios.tsv").open(), delimiter="\t")}
    print(f"{'map':60} pl teams    size      walkable/pl  bld plots/pl  free forts  req/pl  power/pl")
    out = []
    for f in sorted((DUMP / "battleplans").glob("*.json")):
        sid = f.stem
        sc, bf, slots, hqs, plots, res, _ = load(sid)
        if index.get(sid, {}).get("showInMenu") != "Always" or "annihilation" not in sc.get("MissionTypeLocaKey", "") or not hqs:
            continue
        g = MapGeo(bf)
        area = len(reachable(g, next(iter(hqs.values())), 0)) * g.step ** 2
        n = sum(1 for s in slots.values() if s.get("IsPlayable"))
        teams = {}
        for s in slots.values():
            teams[s["ChosenTeam"]] = teams.get(s["ChosenTeam"], 0) + 1
        pa = bf["PlayableArea"]
        size = f"{max(p['X'] for p in pa) - min(p['X'] for p in pa):.0f}x{max(p['Y'] for p in pa) - min(p['Y'] for p in pa):.0f}"
        out.append((-n, -area, f"{sid[:60]:60} {n}  {'v'.join(str(v) for _, v in sorted(teams.items())):8} {size:9} "
                    f"{area / n / 1000:6.1f}k      {sum(p[0] == 'buildings' for p in plots) / n:5.1f}        "
                    f"{sum(p[0] == 'fortifications' and not p[4] for p in plots):3}       "
                    f"{sum('requisition' in r[0] for r in res) / n:4.1f}    {sum('powernode' in r[0] for r in res) / n:4.1f}"))
    for _, _, line in sorted(out):
        print(line)


def pairs(sid, min_hq=140, top=6):
    sc, bf, slots, hqs, plots, res, template = load(sid)
    g = MapGeo(bf)
    ok = reachable(g, next(iter(hqs.values())), 4)
    name, miss, transform, centre = symmetry(hqs, res)
    team = {i: slots[i]["ChosenTeam"] for i in hqs}
    print(f"{sid}\nbase layout {template}; symmetry: {name} (typical mismatch {miss:.0f}), centre ({centre[0]:.0f}, {centre[1]:.0f})")
    print("headquarters:", {k: (round(v[0]), round(v[1]), f"team {team[k]}") for k, v in sorted(hqs.items())})

    def site(x, y):
        if (round((x - g.x0) / g.step), round((y - g.y0) / g.step)) not in ok or g.clearance(x, y) < 22:
            return None
        dist = {k: math.hypot(x - v[0], y - v[1]) for k, v in hqs.items()}
        near = min(dist, key=lambda k: dist[k])
        if dist[near] < min_hq or any(math.hypot(x - rx, y - ry) < 30 for _, rx, ry in res):
            return None
        forts = sorted((math.hypot(p[2] - x, p[3] - y), p[1]) for p in plots
                       if p[0] == "fortifications" and not p[4] and 25 < math.hypot(p[2] - x, p[3] - y) < 95)
        blds = [p for p in plots if p[0] == "buildings" and 25 < math.hypot(p[2] - x, p[3] - y) < 100
                and min(math.hypot(p[2] - hx, p[3] - hy) for hx, hy in hqs.values()) > math.hypot(p[2] - x, p[3] - y)]
        if len(forts) < 3 or len(blds) < 2:
            return None
        enemy = min(d for k, d in dist.items() if team[k] != team[near])
        return dict(x=x, y=y, clear=g.clearance(x, y), near=near, team=team[near], ally=dist[near], enemy=enemy,
                    forts=[f[1] for f in forts[:3]], nf=len(forts), nb=len(blds))

    found = []
    for j in range(0, g.ny, 2):
        for i in range(0, g.nx, 2):
            a = site(g.x0 + i * g.step, g.y0 + j * g.step)
            if not a:
                continue
            tx, ty = transform((a["x"], a["y"]))
            images = [s for s in (site(round(tx + dx), round(ty + dy)) for dx in range(-12, 13, 4) for dy in range(-12, 13, 4)) if s]
            if not images:
                continue
            b = min(images, key=lambda s: math.hypot(s["x"] - tx, s["y"] - ty))
            if math.hypot(a["x"] - b["x"], a["y"] - b["y"]) < 200:
                continue
            score = (2 * min(a["nb"], b["nb"], 4) + min(a["nf"], b["nf"], 5) + min(a["clear"], b["clear"], 40) / 10
                     + min(a["ally"], b["ally"], 300) / 60 + min(a["enemy"], b["enemy"], 500) / 100)
            found.append((score, a, b))
    picked = []
    for score, a, b in sorted(found, key=lambda t: -t[0]):
        if all(min(math.hypot(a["x"] - p[k]["x"], a["y"] - p[k]["y"]) for k in (1, 2)) >= 120 for p in picked):
            picked.append((score, a, b))
        if len(picked) >= top:
            break
    for score, a, b in picked:
        print(f"pair, score {score:.1f}")
        for s in (a, b):
            print(f"   ({s['x']:.0f}, {s['y']:.0f})  nearest HQ {s['near']} (team {s['team']}) at {s['ally']:.0f}, nearest enemy {s['enemy']:.0f}, "
                  f"clearance {s['clear']:.0f}, free fortification plots {s['nf']} (nearest ids {s['forts']}), building plots {s['nb']}")
    if not picked:
        print("no pair of sites passes the filter")


if __name__ == "__main__":
    pairs(sys.argv[1]) if len(sys.argv) > 1 else table()
