#!/usr/bin/env python3
"""Build a custom-map pack (scenario + battlefield + battle plan JSON) from the dumped game data.

Reference implementation: the plugin builds the same maps in the game from recipes/*.json (CustomMaps/MapBuilder.cs).
tools/buildcheck compares the two, so change both together. Packs hold game data: for local testing only.

Usage:
    make_pack.py                         # every recipe in recipes/ and recipes-dev/
    make_pack.py recipes/<file>.json     # one recipe

Output goes to ../packs/<new id>/ and is what the DoW4CustomMaps plugin loads from
BepInEx/plugins/DoW4CustomMaps/maps/<new id>/.
"""
import copy
import json
import math
import shutil
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
DUMP = ROOT / "dumps" / "build-27447005"
PACKS = ROOT / "packs"


def load(source_id):
    return tuple(json.loads((DUMP / kind / f"{source_id}.json").read_text())
                 for kind in ("scenarios", "battlefields", "battleplans"))


def remap_slot_ids(node, mapping):
    """Rewrite every "BattleSlotId" value in a battle plan (spawns, base templates, trigger actions)."""
    if isinstance(node, dict):
        for key, value in node.items():
            if key == "BattleSlotId" and isinstance(value, int) and value in mapping:
                node[key] = mapping[value]
            else:
                remap_slot_ids(value, mapping)
    elif isinstance(node, list):
        for item in node:
            remap_slot_ids(item, mapping)


def player_slots(scenario):
    return {s["BattleSlotId"]: s for s in scenario["BattleSlotsConfig"]["BattleSlotConfigs"]["items"]
            if s["BattleSlotId"] >= 1}


def clone_base_templates(battleplan, new_id, edit, read=None):
    """Give the plan its own copies of the base templates it uses (they hold the base plots: HQ, fortifications,
    building sites). `edit(template)` changes each copy. Returns {file name: template} for the pack's config folder.
    `read(identifier)` fetches a template from somewhere other than the dump."""
    out = {}
    renamed = {}
    for entry in battleplan["Data"]["BattleSlotBaseTemplates"]:
        old = entry["TemplateIdentifier"]
        if old not in renamed:
            template = read(old) if read else json.loads((DUMP / "basetemplates" / f"{old}.json").read_text())
            renamed[old] = f"{new_id}_BP_Template_{len(renamed) + 1:02d}"
            template["Identifier"] = renamed[old]
            template["BattlefieldIdentifier"] = new_id
            edit(template)
            out[f"ScriptingTemplates/BaseTemplates/{renamed[old]}.json"] = template
        entry["TemplateIdentifier"] = renamed[old]
    return out


def write_pack(new_id, scenario, battlefield, battleplan, meta, config_files=None):
    for cfg in (scenario, battlefield, battleplan):
        cfg["Identifier"] = new_id
    out = PACKS / new_id
    if out.exists():
        shutil.rmtree(out)
    out.mkdir(parents=True)
    for rel, cfg in (config_files or {}).items():
        target = out / "config" / rel
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_text(json.dumps(cfg, indent=1, ensure_ascii=False))
    for name, cfg in (("scenario", scenario), ("battlefield", battlefield), ("battleplan", battleplan), ("meta", meta)):
        (out / f"{name}.json").write_text(json.dumps(cfg, indent=1, ensure_ascii=False))
    print(f"wrote {out}")
    for f in sorted(p for p in out.rglob("*") if p.is_file()):
        print(f"  {str(f.relative_to(out)):90} {f.stat().st_size:>9,} bytes")


NUMBER_WORDS = ["Zero", "One", "Two", "Three", "Four", "Five", "Six", "Seven", "Eight", "Nine", "Ten", "Eleven", "Twelve"]
STANDARD_TURRETS = ["bdg_spm_turretsmall_base_s1", "bdg_ork_banner_s1", "bdg_nec_turretsmall_gaussexterminator_s1",
                    "bdg_adm_turretsmall_cognishvystubber_s1"]
HEAVY_TURRETS = ["bdg_adm_turretsmall_cognishvystubber_s1", "bdg_ork_mekgun_megakannon_s1"]


def shift(node, dx, dy):
    """Move every {X, Y} position inside a config node (a "Direction" is a facing and stays as it is)."""
    if isinstance(node, dict):
        if set(node) == {"X", "Y"}:
            node["X"] += dx
            node["Y"] += dy
        else:
            for key, value in node.items():
                if key != "Direction":  # a facing, not a place
                    shift(value, dx, dy)
    elif isinstance(node, list):
        for item in node:
            shift(item, dx, dy)


def renumber(node, suids):
    """Give every scripting object in a cloned node a fresh unique id."""
    if isinstance(node, dict):
        if isinstance(node.get("SUID"), int) and node["SUID"] >= 0:
            node["SUID"] = next(suids)
        for value in node.values():
            renumber(value, suids)
    elif isinstance(node, list):
        for item in node:
            renumber(item, suids)


def add_slot(scenario, battleplan, template, suids, new, like, team, hq, muster, camera_rotation, color,
             turret_plots, heavy_plots, standard_turrets=None, heavy_turrets=None):
    """Add player slot `new` as a copy of slot `like`.

    hq:      where the HQ plot goes (the copied plot keeps its rotation and per-faction offsets).
    muster:  where the hero appears; starting units keep their offsets from the hero of slot `like`.
    turret_plots / heavy_plots: ids of existing, unowned fortification plots that get starting turrets.
    """
    data = battleplan["Data"]
    items = scenario["BattleSlotsConfig"]["BattleSlotConfigs"]["items"]
    source = next(s for s in items if s["BattleSlotId"] == like)

    # battle plan: script groups, hero, starter fortifications, base-spawn trigger, base template link
    groups = []
    for kind in ("Units", "Structures"):
        groups.append({"SUID": next(suids), "Identifier": f"Player{NUMBER_WORDS[new]}BattleSlot All {kind}",
                       "Members": [], "IsInternal": True})
    data["BattleSlotScriptGroups"] += groups

    hero = next(a for a in data["InstantActions"] if "SpawnChosenHero" in a["$type"] and a["BattleSlotId"] == like)
    origin = hero["SpawnPosition"]["Position"]
    dx, dy = muster[0] - origin["X"], muster[1] - origin["Y"]

    def clone(node):
        node = copy.deepcopy(node)
        renumber(node, suids)
        remap_slot_ids(node, {like: new})
        shift(node, dx, dy)
        return node

    data["InstantActions"] += [clone(a) for a in data["InstantActions"]
                               if a["BattleSlotId"] == like and a.get("$type", "").find("Spawn") >= 0]
    # some maps spawn the starting units from a trigger, others from the instant actions copied above
    trigger = next((t for t in data["Triggers"] if any(a.get("BattleSlotId") == like for a in t["Actions"])), None)
    if trigger is not None:
        trigger = clone(trigger)
        trigger["Identifier"] = f"BaseSpawn_Player{new:02d}"
        data["Triggers"].append(trigger)
    link = copy.deepcopy(next(e for e in data["BattleSlotBaseTemplates"] if e["BattleSlotId"] == like))
    link["SUID"], link["BattleSlotId"] = next(suids), new
    data["BattleSlotBaseTemplates"].append(link)

    # base template: HQ plot and starting turrets
    plots = template["Plots"]
    hq_plot = copy.deepcopy(next(p for p in plots if p["Identifier"] == "plot_hqs" and p["StructureLegalResults"]
                                 and any(s["BattleSlotId"] == like for s in p["StartingStructures"])))
    shift(hq_plot, hq[0] - hq_plot["Position"]["X"], hq[1] - hq_plot["Position"]["Y"])
    hq_plot["Id"] = max(p["Id"] for p in plots) + 1
    for s in hq_plot["StartingStructures"]:
        s["BattleSlotId"] = new
    plots.append(hq_plot)
    for ids, structures in ((turret_plots, standard_turrets or STANDARD_TURRETS), (heavy_plots, heavy_turrets or HEAVY_TURRETS)):
        for plot_id in ids:
            plot = next(p for p in plots if p["Id"] == plot_id and p["Identifier"] == "plot_fortifications")
            if plot["StartingStructures"]:
                sys.exit(f"plot {plot_id} already belongs to a slot")
            plot["StartingStructures"] = [{"BattleSlotId": new, "StructureIdentifier": s} for s in structures]

    # scenario: the slot itself
    slot = copy.deepcopy(source)
    slot.update({
        "BattleSlotId": new, "DisplayName": f"Player{new} BattleSlot", "AssignedPlayerId": new,
        "CameraStartPosition": {"X": muster[0], "Y": muster[1]}, "CameraStartRotation": camera_rotation,
        "Color": {"R": color[0], "G": color[1], "B": color[2], "A": 1.0},
        "ChosenTeam": team, "DefaultTeam": team,
        "AllUnitsScriptGroupId": groups[0]["SUID"], "AllStructuresScriptGroupId": groups[1]["SUID"],
    })
    items.append(slot)


RESOURCE_STRUCTURES = {
    "requisition": "bdg_com_requisition_s1",
    "power_edge": "bdg_com_powernode_edge_s1",      # generator sites on the side opposite to `direction`
    "power_open": "bdg_com_powernode_open_s1",      # generator sites all around
    "power_corner": "bdg_com_powernode_corner_s1",
}


def add_resource(battleplan, suids, kind, x, y, direction=0.0):
    """Add a neutral resource point (a capturable structure spawned at battle start). direction is in radians."""
    actions = battleplan["Data"]["InstantActions"]
    base = "bdg_com_requisition_s1" if kind == "requisition" else "bdg_com_powernode"
    action = copy.deepcopy(next(a for a in actions if a["BattleSlotId"] == 0
                                and a.get("StructureIdentifier", "").startswith(base)))
    action.update({"SUID": next(suids), "StructureIdentifier": RESOURCE_STRUCTURES[kind], "Direction": direction,
                   "Position": {"X": x, "Y": y}})
    action["SpawnPosition"]["Position"] = {"X": x, "Y": y}
    actions.append(action)


def read_recipe(path):
    """Recipes are JSON with // comments (whole-line or after a value)."""
    lines = []
    for line in Path(path).read_text().splitlines():
        out, in_string, k = [], False, 0
        while k < len(line):
            c = line[k]
            if in_string:
                out.append(c)
                if c == "\\":
                    out.append(line[k + 1])
                    k += 1
                elif c == '"':
                    in_string = False
            elif c == '"':
                in_string = True
                out.append(c)
            elif line.startswith("//", k):
                break
            else:
                out.append(c)
            k += 1
        lines.append("".join(out))
    return json.loads("\n".join(lines))


def remove_plots(template, kind, ids):
    """Take plots out of a base layout (for example a building plot a new headquarters stands on)."""
    for plot_id in ids:
        found = [p for p in template["Plots"] if p["Identifier"] == f"plot_{kind}" and p["Id"] == plot_id]
        if len(found) != 1:
            sys.exit(f"removePlots: {len(found)} {kind} plots have id {plot_id}")
        template["Plots"].remove(found[0])


def team_size(scenario):
    """Players per team with the default teams: players / distinct ChosenTeam values."""
    slots = player_slots(scenario)
    teams = {s["ChosenTeam"] if isinstance(s.get("ChosenTeam"), int) else -i for i, s in slots.items()}
    return len(slots) / len(teams) if teams else 0


def scale_dominion_max_income(old, source_team_size, new_team_size):
    """new (1 + m) = old (1 + m) * old team size / new team size, rounded to 3 decimals (as MapBuilder.cs)."""
    scaled = (1.0 + old) * source_team_size / new_team_size - 1.0
    return round(scaled * 1000.0) / 1000.0


def set_dominion_max_income(recipe, scenario, source_team_size, new_team_size):
    """The recipe's "dominionMaxIncomeModifier": a number, or "scale" (see CustomMaps/MapBuilder.cs, Recipe)."""
    value = recipe.get("dominionMaxIncomeModifier")
    if value is None:
        return
    overrides = scenario.get("DominionIncomeOverrides")
    if isinstance(value, (int, float)) and not isinstance(value, bool) and value > -1:
        if not isinstance(overrides, dict):
            overrides = scenario["DominionIncomeOverrides"] = {"DominionMaxIncomeModifier": float(value),
                                                               "MinIncomeModifier": 0.0}
        overrides["DominionMaxIncomeModifier"] = float(value)
    elif value == "scale":
        if (isinstance(overrides, dict) and overrides.get("DominionMaxIncomeModifier") is not None
                and source_team_size > 0 and new_team_size > 0):
            overrides["DominionMaxIncomeModifier"] = scale_dominion_max_income(
                float(overrides["DominionMaxIncomeModifier"]), source_team_size, new_team_size)
    else:
        sys.exit('"dominionMaxIncomeModifier" must be a number above -1 or "scale"')


def build(recipe):
    """Apply a recipe (see CustomMaps/MapBuilder.cs for the format) to the dumped source map and write the pack."""
    source, new_id = recipe["source"], recipe["id"]
    scenario, battlefield, battleplan = (copy.deepcopy(c) for c in load(source))
    data = battleplan["Data"]
    remap = {int(k): v for k, v in recipe.get("remapSlots", {}).items()}
    add = recipe.get("addSlots", [])
    removed = recipe.get("removePlots", {})
    templates = {}
    source_team_size = team_size(scenario)

    if remap:
        remap_slot_ids(data, remap)
        slots = player_slots(scenario)
        cameras = {i: (slots[i]["CameraStartPosition"], slots[i]["CameraStartRotation"]) for i in slots}
        for i, j in remap.items():
            slots[j]["CameraStartPosition"], slots[j]["CameraStartRotation"] = cameras[i]

    if remap or add or removed:
        def edit(template):
            if remap:
                remap_slot_ids(template["Plots"], remap)
            for kind, ids in removed.items():
                remove_plots(template, kind, ids)
        templates = clone_base_templates(battleplan, new_id, edit)

    if add or recipe.get("teams") or recipe.get("resources"):
        start = max(data["NextSUID"], 80000)
        suids = iter(range(start, start + 100000))
        template = next(iter(templates.values())) if templates else None
        for n in add:
            add_slot(scenario, battleplan, template, suids, new=n["slot"], like=n["like"], team=n["team"],
                     hq=tuple(map(float, n["hq"])), muster=tuple(map(float, n["muster"])),
                     camera_rotation=n.get("cameraRotation", 0), color=tuple(n["color"]),
                     turret_plots=n.get("turretPlots", []), heavy_plots=n.get("heavyTurretPlots", []),
                     standard_turrets=recipe.get("standardTurrets"), heavy_turrets=recipe.get("heavyTurrets"))
        if recipe.get("teams"):
            # every player may pick any of the teams (free-for-all needs one team per player)
            teams = scenario["TeamConfigs"]
            for team_id in range(max(t["TeamId"] for t in teams) + 1, recipe["teams"] + 1):
                team = copy.deepcopy(teams[-1])
                team["TeamId"] = team_id
                renumber(team, suids)
                teams.append(team)
            for slot in player_slots(scenario).values():
                slot["AvailableTeams"] = list(range(1, recipe["teams"] + 1))
        for point in recipe.get("resources", []):
            facing = point.get("facing", 0)
            add_resource(battleplan, suids, point["kind"], float(point["at"][0]), float(point["at"][1]),
                         math.pi if facing == 180 else facing * math.pi / 180.0)
        data["NextSUID"] = next(suids) + 1

    set_dominion_max_income(recipe, scenario, source_team_size, team_size(scenario))

    meta = {"source": source, "title": recipe.get("title", new_id), "description": recipe.get("description", "")}
    write_pack(new_id, scenario, battlefield, battleplan, meta, templates)


if __name__ == "__main__":
    files = [Path(a) for a in sys.argv[1:]] or sorted((ROOT / "recipes").glob("*.json")) + sorted((ROOT / "recipes-dev").glob("*.json"))
    for f in files:
        build(read_recipe(f))
