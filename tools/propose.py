#!/usr/bin/env python3
"""Draft a recipe that adds players to one of the game's maps (works on the local dump).

    propose.py <scenario id> <new id name> "<title>" [number of new players, default 2] [options]

    --write          save the draft to recipes/<id>.json
    --pairs 3,1      use these headquarters pairs from the printed list instead of the top ones
    --free           for maps that are not symmetric enough: pick each team's sites by themselves (matched on
                     distance to the enemy) instead of a site and its mirror image, with slightly looser site rules
    --depth 0.45     how near the enemy a new base may be, as a share of the distance between the closest enemy
                     headquarters the map already has (default 0.6)
    --sites "1:327,-437 2:407,-693"
                     use these headquarters sites (team:x,y; without a team, the nearest player's) instead of
                     searching; the tool still works out plots to remove, muster points, turrets and resources
    --out FILE       save the draft to FILE (for looking at a draft without adding it to recipes/)
    --spacing 60     smallest distance between resource points (default 75)
    --power 22       clearance a power node needs (default 26)

Finds mirrored pairs of headquarters sites, favouring ones far from the enemy, then for each site the plots the
headquarters would stand on (to remove), a muster point, three unowned fortification plots for starting turrets, and
mirrored pairs of extra resource points. A draft is a starting point: build it (make_pack.py), draw it (draw_map.py) and look before trusting it.

Rules of thumb, measured on the game's own bases: a headquarters has clearance of about 20, no building plot within
45, no connector plot within 25; resource points sit 25+ from plots and 85+ from each other.

Economy rules of thumb (from the game code), for choosing how many resource points to add:
- Income is taxed per player slot in brackets. Requisition per minute: 0-300 untaxed, 300-500 -10%, 500-800 -33%,
  above 800 -66%. Power per minute: 0-90 untaxed, then -10% from 90, -30% from 105, -50% from 120.
- A fully upgraded requisition post gives 260 requisition per minute: two posts (520) already reach the -33% bracket
  and a fourth (1040) the -66% one. Aim for 1.5-2.5 requisition points per player on the whole map, and about 2 near
  each new base.
- buff_6p_collection (a global buff that cuts requisition income by 50% and power by 67%) is only in the Labyrinth
  of Steel source map's plan (of all battle plans in the dump); recipes copy it, so maps made from Labyrinth get less
  from every point.
- Drafts set "dominionMaxIncomeModifier": "scale", which keeps the Necron Dominion income cap per player when the
  teams grow (see Recipe in CustomMaps/MapBuilder.cs).
"""
import itertools
import json
import math
import sys
from pathlib import Path

from mapgeo import MapGeo
from survey import DUMP, load, reachable, symmetry

ROOT = Path(__file__).resolve().parent.parent
PALETTE = [(1.0, 0.5, 0.0), (0.55, 0.3, 0.1), (0.9, 0.9, 0.9), (1.0, 0.6, 0.8), (0.0, 0.45, 0.2), (0.5, 0.0, 1.0),
           (0.6, 0.8, 0.2), (0.3, 0.3, 0.3)]
STANDARD = {"bdg_spm_turretsmall_base_s1", "bdg_ork_banner_s1", "bdg_nec_turretsmall_gaussexterminator_s1",
            "bdg_adm_turretsmall_cognishvystubber_s1"}
HEAVY = {"bdg_adm_turretsmall_cognishvystubber_s1", "bdg_ork_mekgun_megakannon_s1"}


def dmin(x, y, pts):
    return min((math.hypot(a - x, b - y) for a, b in pts), default=1e9)


class Planner:
    def __init__(self, sid, free=False, depth=0.6):
        self.sid = sid
        self.free = free
        self.depth = depth
        # under: building plots a headquarters may stand on; own: building plots it must have to itself
        self.lim = dict(under=2, own=1, ally=120, res=35) if free else dict(under=1, own=2, ally=140, res=40)
        self.sc, self.bf, self.slots, self.hqs, self.plots, self.res, self.template = load(sid)
        self.plan = json.loads((DUMP / "battleplans" / f"{sid}.json").read_text())["Data"]
        self.g = MapGeo(self.bf)
        self.ok = reachable(self.g, next(iter(self.hqs.values())), 4)
        self.sym_name, self.sym_miss, self.mirror, self.centre = symmetry(self.hqs, self.res)
        self.team = {i: self.slots[i]["ChosenTeam"] for i in self.hqs}
        self.obstacles = [(m["Position"]["X"], m["Position"]["Y"]) for m in self.bf.get("MediumObstacles", [])]
        self.by_kind = {k: [p for p in self.plots if p[0] == k] for k in ("buildings", "fortifications", "connectors", "hqs")}
        self.res_xy = [(x, y) for _, x, y in self.res]
        # how close the game itself puts enemy headquarters on this map
        self.enemy_gap = min(math.dist(self.hqs[a], self.hqs[b]) for a in self.hqs for b in self.hqs if self.team[a] != self.team[b])
        self.cache = {}

    def walkable(self, x, y):
        return (round((x - self.g.x0) / self.g.step), round((y - self.g.y0) / self.g.step)) in self.ok

    def unit_offsets(self, like):
        hero = next(a for a in self.plan["InstantActions"] if "SpawnChosenHero" in a["$type"] and a["BattleSlotId"] == like)
        hx, hy = hero["SpawnPosition"]["Position"]["X"], hero["SpawnPosition"]["Position"]["Y"]
        spawns = [a for a in self.plan["InstantActions"] if a.get("BattleSlotId") == like and "SpawnUnit" in a["$type"]]
        for t in self.plan["Triggers"]:
            spawns += [a for a in t["Actions"] if a.get("BattleSlotId") == like and "SpawnUnit" in a.get("$type", "")]
        return [(a["SpawnPosition"]["Position"]["X"] - hx, a["SpawnPosition"]["Position"]["Y"] - hy) for a in spawns] + [(0.0, 0.0)]

    def muster(self, x, y, like):
        """Where the hero appears: 26-38 from the headquarters, towards the middle of the map, with room for the units."""
        offsets = self.unit_offsets(like)
        fx, fy = self.centre[0] - x, self.centre[1] - y
        n = math.hypot(fx, fy) or 1.0
        best = None
        for r in (26, 30, 34, 38):
            for deg in range(0, 360, 10):
                mx, my = x + r * math.cos(math.radians(deg)), y + r * math.sin(math.radians(deg))
                if not self.walkable(mx, my):
                    continue
                spots = [(mx + a, my + b) for a, b in offsets]
                clear = min(self.g.clearance(a, b) for a, b in spots)
                if (clear < 6 or min(dmin(a, b, self.obstacles) for a, b in spots) < 3
                        or min(math.hypot(a - x, b - y) for a, b in spots) < 22
                        or min(dmin(a, b, self.res_xy) for a, b in spots) < 12):
                    continue
                score = min(clear, 15) + 8 * ((mx - x) * fx + (my - y) * fy) / (r * n) - r / 10
                if best is None or score > best[0]:
                    best = (score, (round(mx), round(my)))
        return best and best[1]

    def site(self, x, y):
        key = (x, y)
        if key not in self.cache:
            self.cache[key] = self._site(x, y)
        return self.cache[key]

    def _site(self, x, y):
        g = self.g
        if not self.walkable(x, y) or g.clearance(x, y) < 22:
            return None
        dist = {k: math.hypot(x - v[0], y - v[1]) for k, v in self.hqs.items()}
        near = min(dist, key=lambda k: dist[k])
        if dist[near] < self.lim["ally"] or dmin(x, y, self.res_xy) < self.lim["res"] or dmin(x, y, self.obstacles) < 8:
            return None
        d = lambda p: math.hypot(p[2] - x, p[3] - y)
        under_b = [p[1] for p in self.by_kind["buildings"] if d(p) < 42]
        under_c = [p[1] for p in self.by_kind["connectors"] if d(p) < 24]
        under_f = [p for p in self.by_kind["fortifications"] if d(p) < 32]
        if len(under_b) > self.lim["under"] or any(p[4] for p in under_f) or any(d(p) < 60 for p in self.by_kind["hqs"]):
            return None
        own_b = [p for p in self.by_kind["buildings"] if 42 <= d(p) < 100 and dmin(p[2], p[3], list(self.hqs.values())) > d(p)]
        forts = sorted((d(p), p[1]) for p in self.by_kind["fortifications"] if 32 <= d(p) < 115 and not p[4])
        if len(own_b) < self.lim["own"] or len(forts) < 3:
            return None
        enemy = min(v for k, v in dist.items() if self.team[k] != self.team[near])
        return dict(x=x, y=y, clear=g.clearance(x, y), near=near, team=self.team[near], ally=dist[near], enemy=enemy,
                    res=dmin(x, y, self.res_xy), obst=dmin(x, y, self.obstacles), nb=len(own_b),
                    remove=dict(buildings=under_b, connectors=under_c, fortifications=[p[1] for p in under_f]),
                    forts=[f[1] for f in forts[:3]], fort_all=[f[1] for f in forts])

    def free_sets(self, by_team, each):
        """Several sites per team: the set whose worst-placed base is farthest from any enemy, old or new."""
        quality = lambda s: min(s["clear"], 40) / 2 + min(s["res"], 80) / 8 + 3 * min(s["nb"], 4) - 3 * len(s["remove"]["buildings"])
        apart = lambda a, b: math.hypot(a["x"] - b["x"], a["y"] - b["y"])
        groups = []
        for sites in by_team.values():
            top = []
            for s in sorted(sites, key=lambda s: quality(s) + s["enemy"] / 4, reverse=True):
                if all(apart(s, t) >= 50 for t in top):
                    top.append(s)
                if len(top) >= 12:
                    break
            groups.append([c for c in itertools.combinations(top, each)
                           if all(apart(a, b) >= self.lim["ally"] for a, b in itertools.combinations(c, 2))])
        found = []
        for mine in groups[0]:
            for theirs in groups[1]:
                gap = min(apart(a, b) for a in mine for b in theirs)
                enemy = [min(s["enemy"], min(apart(s, o) for o in other)) for own, other in ((mine, theirs), (theirs, mine)) for s in own]
                if min(enemy) < self.depth * self.enemy_gap:
                    continue
                score = min(enemy) / 2.5 + sum(map(quality, mine + theirs)) / (2 * each) - (max(enemy) - min(enemy)) / 16
                found.append((score, [dict(s, enemy=e) for s, e in zip(mine + theirs, enemy)]))
        ranked = []
        for score, sites in sorted(found, key=lambda t: -t[0]):
            # no two bases may start with the same turret plot: the base with the fewest plots in reach picks first
            # ... and none that another new headquarters stands on
            taken, ok = {f for s in sites for f in s["remove"]["fortifications"]}, True
            for s in sorted(sites, key=lambda s: len(s["fort_all"])):
                s["forts"] = [f for f in s["fort_all"] if f not in taken][:3]
                taken |= set(s["forts"])
                s["muster"] = self.muster(s["x"], s["y"], s["near"])
                ok &= len(s["forts"]) == 3 and s["muster"] is not None
            if ok and all(max(apart(a, b) for a, b in zip(sites, r[1:])) >= 60 for r in ranked):
                ranked.append((score, *sites))
            if len(ranked) >= 6:
                break
        return ranked

    def fixed_sites(self, spec):
        """Hand-picked sites: 'team:x,y' each. The same checks as a found site; the team may differ from the nearest player's."""
        apart = lambda a, b: math.hypot(a["x"] - b["x"], a["y"] - b["y"])
        sites = []
        for item in spec.split():
            team, _, xy = item.rpartition(":")
            x, y = (int(v) for v in xy.split(","))
            s = self.site(x, y)
            if not s:
                sys.exit(f"({x}, {y}) is not a usable site (ground, room, a resource point or headquarters too near, or too few plots)")
            s = dict(s)
            if team and int(team) != s["team"]:
                dist = {k: math.dist((x, y), v) for k, v in self.hqs.items()}
                s["near"] = min((k for k in dist if self.team[k] == int(team)), key=lambda k: dist[k])
                s["team"], s["ally"] = int(team), dist[s["near"]]
                s["enemy"] = min(v for k, v in dist.items() if self.team[k] != s["team"])
            sites.append(s)
        taken = {f for s in sites for f in s["remove"]["fortifications"]}
        for s in sorted(sites, key=lambda s: len(s["fort_all"])):
            s["enemy"] = min([s["enemy"]] + [apart(s, o) for o in sites if o["team"] != s["team"]])
            s["forts"] = [f for f in s["fort_all"] if f not in taken][:3]
            taken |= set(s["forts"])
            s["muster"] = self.muster(s["x"], s["y"], s["near"])
            if len(s["forts"]) < 3 or s["muster"] is None:
                sys.exit(f"({s['x']}, {s['y']}): no room for its turrets or starting units")
        return [(0, *sites)]

    def free_pairs(self, count=2):
        """One site per team, each chosen for itself: deep (far from the enemy) and matched on that distance."""
        g = self.g
        by_team = {}
        for x in range(int(g.x0) + 24, int(g.x1) - 23, 4):
            for y in range(int(g.y0) + 24, int(g.y1) - 23, 4):
                s = self.site(x, y)
                if s and s["enemy"] >= self.depth * self.enemy_gap:
                    by_team.setdefault(s["team"], []).append(s)
        if len(by_team) != 2:
            return []
        if count > 2:
            return self.free_sets(by_team, count // 2)
        quality = lambda s: min(s["clear"], 40) / 2 + min(s["res"], 80) / 8 + 3 * min(s["nb"], 4) - 3 * len(s["remove"]["buildings"])
        tops = []
        for sites in by_team.values():
            top = []
            for s in sorted(sites, key=lambda s: quality(s) + s["enemy"] / 4, reverse=True):
                if all(math.hypot(s["x"] - t["x"], s["y"] - t["y"]) >= 50 for t in top):
                    top.append(s)
                if len(top) >= 10:
                    break
            tops.append(top)
        found = []
        for a in tops[0]:
            for b in tops[1]:
                apart = math.hypot(a["x"] - b["x"], a["y"] - b["y"])
                if min(a["enemy"], b["enemy"], apart) < self.depth * self.enemy_gap:
                    continue
                # what counts most is how far the nearer enemy is, for the worse-off of the two
                score = min(a["enemy"], b["enemy"], apart) / 2.5 + (quality(a) + quality(b)) / 2 - abs(a["enemy"] - b["enemy"]) / 8
                found.append((score, dict(a, enemy=min(a["enemy"], apart)), dict(b, enemy=min(b["enemy"], apart))))
        ranked = []
        for score, a, b in sorted(found, key=lambda t: -t[0])[:8]:
            for s in (a, b):
                s["muster"] = self.muster(s["x"], s["y"], s["near"])
            if a["muster"] and b["muster"]:
                ranked.append((score, a, b))
        return ranked

    def site_pairs(self, count):
        if self.free:
            return self.free_pairs(count)
        g = self.g
        found = []
        for x in range(int(g.x0) + 24, int(g.x1) - 23, 4):
            for y in range(int(g.y0) + 24, int(g.y1) - 23, 4):
                a = self.site(x, y)
                if not a:
                    continue
                tx, ty = self.mirror((x, y))
                images = [(math.hypot(dx, dy), s) for dx in range(-12, 13, 2) for dy in range(-12, 13, 2)
                          for s in [self.site(round(tx + dx), round(ty + dy))] if s]
                if not images:
                    continue
                off, b = min(images, key=lambda t: t[0])
                if a["near"] >= b["near"] or (len(set(self.team.values())) == 2 and a["team"] == b["team"]):
                    continue
                # the two new bases are enemies of each other too
                apart = math.hypot(a["x"] - b["x"], a["y"] - b["y"])
                enemy = min(a["enemy"], b["enemy"], apart)
                if enemy < self.depth * self.enemy_gap:
                    continue
                score = (enemy / 6 + min(a["clear"], b["clear"], 40) + min(a["res"], b["res"], 80) / 4
                         + min(a["obst"], b["obst"], 20) / 2 + 2 * min(a["nb"], b["nb"], 5) - off / 2
                         - 3 * (len(a["remove"]["buildings"]) + len(b["remove"]["buildings"])))
                found.append((score, dict(a, enemy=min(a["enemy"], apart)), dict(b, enemy=min(b["enemy"], apart))))
        # the best pair of every neighbourhood, best first
        ranked = []
        for score, a, b in sorted(found, key=lambda t: -t[0]):
            if all(min(math.hypot(a["x"] - s["x"], a["y"] - s["y"]) for s in p[1:]) >= 60 for p in ranked):
                for s in (a, b):
                    s["muster"] = self.muster(s["x"], s["y"], s["near"])
                if a["muster"] and b["muster"]:
                    ranked.append((score, a, b))
            if len(ranked) >= 8:
                break
        return ranked

    def choose(self, ranked, count, wanted=None):
        if wanted:
            if not all(1 <= i <= len(ranked) for i in wanted):
                sys.exit(f"--pairs: there are {len(ranked)} options")
            return [ranked[i - 1] for i in wanted]
        if self.free:
            return ranked[:1]
        picked = []
        for score, a, b in ranked:
            used = [s for p in picked for s in p[1:]]
            if (all(math.hypot(s["x"] - u["x"], s["y"] - u["y"]) >= 160 for s in (a, b) for u in used)
                    and (len(set(self.team.values())) == 2 or not {a["near"], b["near"]} & {u["near"] for u in used})
                    and not set(a["forts"] + b["forts"]) & {f for u in used for f in u["forts"]}):
                picked.append((score, a, b))
            if len(picked) * 2 >= count:
                break
        return picked

    def resource_pairs(self, kind, count, new_hqs, removed, taken, spacing=75, power_clear=26):
        """Mirrored pairs of spots for extra points, each as far as possible from the points already there."""
        g = self.g
        plots = [(p[2], p[3]) for k in ("buildings", "fortifications", "hqs") for p in self.by_kind[k] if (k, p[1]) not in removed]
        conns = [(p[2], p[3]) for p in self.by_kind["connectors"] if ("connectors", p[1]) not in removed]
        hqs = list(self.hqs.values()) + new_hqs
        need = power_clear if kind.startswith("power") else 18

        def spot(x, y):
            if not self.walkable(x, y) or g.clearance(x, y) < need:
                return None
            if (dmin(x, y, self.obstacles) < 9 or dmin(x, y, plots) < 24 or dmin(x, y, conns) < 12 or dmin(x, y, hqs) < 65):
                return None
            d = dmin(x, y, taken)
            return d if d >= spacing else None

        out = []
        if self.free:
            # no mirror to use: one point on each team's own side per pair, each as far as possible from other points
            teams = sorted(set(self.team.values()))
            home = lambda x, y, t: (dmin(x, y, [v for k, v in self.hqs.items() if self.team[k] == t])
                                    < 0.7 * dmin(x, y, [v for k, v in self.hqs.items() if self.team[k] != t]))
            for _ in range(count // 2):
                pair = []
                for t in teams:
                    best = None
                    for x in range(int(g.x0) + 16, int(g.x1) - 15, 4):
                        for y in range(int(g.y0) + 16, int(g.y1) - 15, 4):
                            d = spot(x, y)
                            if d is not None and home(x, y, t) and (best is None or d > best[0]):
                                best = (d, (x, y))
                    if best is None:
                        return out
                    pair.append(best[1])
                    taken.append(best[1])
                out.append(tuple(pair))
            return out
        for _ in range(count // 2):
            best = None
            for x in range(int(g.x0) + 16, int(g.x1) - 15, 4):
                for y in range(int(g.y0) + 16, int(g.y1) - 15, 4):
                    da = spot(x, y)
                    if da is None:
                        continue
                    tx, ty = self.mirror((x, y))
                    images = [(math.hypot(dx, dy), (round(tx + dx), round(ty + dy)), db) for dx in range(-8, 9, 2) for dy in range(-8, 9, 2)
                              for db in [spot(round(tx + dx), round(ty + dy))] if db is not None]
                    if not images:
                        continue
                    off, b, db = min(images, key=lambda t: t[0])
                    if math.hypot(x - b[0], y - b[1]) < 150:
                        continue
                    score = min(da, db) - 2 * off
                    if best is None or score > best[0]:
                        best = (score, (x, y), b)
            if best is None:
                break
            out.append((best[1], best[2]))
            taken += [best[1], best[2]]
        return out


def draft(sid, name, title, count, wanted=None, spacing=75, power_clear=26, free=False, depth=0.6, fixed=None):
    p = Planner(sid, free, depth)
    n = len(p.hqs)
    print(f"{sid}: {n} players, symmetry {p.sym_name} (typical mismatch {p.sym_miss:.0f}), base layout {p.template}, "
          f"closest enemy headquarters {p.enemy_gap:.0f} apart")
    owned = [[s["StructureIdentifier"] for s in pl["StartingStructures"]]
             for pl in json.loads((DUMP / "basetemplates" / f"{p.template}.json").read_text())["Plots"]
             if pl["Identifier"] == "plot_fortifications" and pl["StartingStructures"]]
    # a map's third ("heavy") turret plot does not hold the same structures everywhere; copy what this map does
    others = [o for o in owned if set(o) != STANDARD]
    heavy = max(others, key=lambda o: sum(set(o) == set(q) for q in others)) if others else None
    ranked = p.fixed_sites(fixed) if fixed else p.site_pairs(count)
    count = len(ranked[0]) - 1 if fixed else count
    for i, (score, *sites) in enumerate(ranked):
        print(f"  option {i + 1}: score {score:.0f}  " + "  |  ".join(
            f"({s['x']}, {s['y']}) by player {s['near']}, enemy {s['enemy']:.0f}, clearance {s['clear']:.0f}, plots {s['nb']}" for s in sites))
    pairs = ranked if fixed else p.choose(ranked, count, wanted)
    if sum(len(q) - 1 for q in pairs) < count:
        print(f"only {sum(len(q) - 1 for q in pairs)} of {count} headquarters sites found")
    used = [(s["Color"]["R"], s["Color"]["G"], s["Color"]["B"]) for s in p.slots.values()]
    slots, removed, new_hqs, slot_id = [], {"buildings": [], "connectors": [], "fortifications": []}, [], n
    for score, *sites in pairs:
        print(f"chosen, score {score:.0f}")
        for s in sites:
            slot_id += 1
            apart = lambda c: min(math.dist(c, u) for u in used)
            color = next((c for c in PALETTE if apart(c) >= 0.45), max(PALETTE, key=apart))
            used.append(color)
            like = p.slots[s["near"]]
            for kind, ids in s["remove"].items():
                removed[kind] += ids
            new_hqs.append((s["x"], s["y"]))
            slots.append({"slot": slot_id, "like": s["near"], "team": s["team"], "hq": [s["x"], s["y"]], "muster": list(s["muster"]),
                          "cameraRotation": like["CameraStartRotation"], "color": list(color),
                          "turretPlots": s["forts"][1:], "heavyTurretPlots": s["forts"][:1]})
            print(f"   player {slot_id} at ({s['x']}, {s['y']}): like player {s['near']} (team {s['team']}, {s['ally']:.0f} away), "
                  f"nearest enemy {s['enemy']:.0f} ({100 * s['enemy'] / p.enemy_gap:.0f}% of the map's own), clearance {s['clear']:.0f}, nearest resource {s['res']:.0f}, "
                  f"own building plots {s['nb']}, removes {dict((k, v) for k, v in s['remove'].items() if v)}")
    gone = {(k, i) for k, ids in removed.items() for i in ids}
    req = sum("requisition" in r[0] for r in p.res)
    power = len(p.res) - req
    add_req, add_power = 2 * round(req * count / n / 2), 2 * int(power * count / n / 2)
    taken = list(p.res_xy)
    resources = []
    for kind, want in (("power_open", add_power), ("requisition", add_req)):
        got = p.resource_pairs(kind, want, new_hqs, gone, taken, spacing, power_clear)
        print(f"{kind}: wanted {want}, placed {sum(len(g) for g in got)}: {got}")
        for group in got:
            # one point per side; the second of a pair faces the other way
            resources += [{"kind": kind, "at": list(at), **({"facing": 180} if i == 1 else {})} for i, at in enumerate(group)]
    print(f"resources: {req} requisition / {power} power for {n} -> {req + sum(r['kind'] == 'requisition' for r in resources)} / "
          f"{power + sum(r['kind'] != 'requisition' for r in resources)} for {n + len(slots)}")
    parts = sid.split("_")
    recipe = {"id": f"{parts[0]}_{parts[1]}_Custom_{name}_{n + len(slots)}P", "source": sid, "baseTemplate": p.template,
              "title": title, "description": f"Custom map: {title.split(' (')[0]} with {len(slots)} extra bases.",
              "expect": {"configs": "", "baseTemplate": ""}, "addSlots": slots,
              **({"heavyTurrets": heavy} if heavy and set(heavy) != HEAVY else {}),
              "removePlots": {k: v for k, v in removed.items() if v}, "teams": n + len(slots),
              "dominionMaxIncomeModifier": "scale", "resources": resources}
    return recipe


def dump(recipe):
    """Recipe JSON with one slot or resource point per line."""
    lines = ["{"]
    for key, value in recipe.items():
        if key in ("addSlots", "resources"):
            lines.append(f'  "{key}": [')
            lines += [f"    {json.dumps(item)}{',' if i < len(value) - 1 else ''}" for i, item in enumerate(value)]
            lines.append("  ],")
        else:
            lines.append(f'  "{key}": {json.dumps(value)},')
    lines[-1] = lines[-1].rstrip(",")
    return "\n".join(lines + ["}"]) + "\n"


if __name__ == "__main__":
    args, options, argv = [], {}, sys.argv[1:]
    while argv:
        a = argv.pop(0)
        if a in ("--write", "--free"):
            options[a[2:]] = True
        elif a.startswith("--"):
            options[a[2:]] = argv.pop(0)
        else:
            args.append(a)
    if len(args) < 3:
        sys.exit(__doc__)
    result = draft(args[0], args[1], args[2], int(args[3]) if len(args) > 3 else 2,
                   [int(v) for v in options["pairs"].split(",")] if "pairs" in options else None,
                   float(options.get("spacing", 75)), float(options.get("power", 26)), bool(options.get("free")),
                   float(options.get("depth", 0.6)), options.get("sites"))
    text = dump(result)
    if options.get("write") or options.get("out"):
        target = Path(options["out"]) if options.get("out") else ROOT / "recipes" / f"{result['id']}.json"
        target.write_text(text)
        print("wrote", target)
    else:
        print(text)
