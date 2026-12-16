#!/usr/bin/env python3
"""Build a custom-map pack (scenario + battlefield + battle plan JSON) from the dumped game data.

Reference implementation: the plugin builds the same maps in the game from recipes/*.json (CustomMaps/MapBuilder.cs).
tools/buildcheck compares the two, so change both together. Packs hold game data: for local testing only.

Usage:
    make_pack.py labyrinth-swap          # 6-player Labyrinth of Steel with the two sides' starts swapped
    make_pack.py labyrinth-8p            # Labyrinth of Steel with two extra bases (4v4)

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
DUMP = ROOT / "dumps" / "build-27288060"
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


def clone_base_templates(battleplan, new_id, edit):
    """Give the plan its own copies of the base templates it uses (they hold the base plots: HQ, fortifications,
    building sites). `edit(template)` changes each copy. Returns {file name: template} for the pack's config folder."""
    out = {}
    renamed = {}
    for entry in battleplan["Data"]["BattleSlotBaseTemplates"]:
        old = entry["TemplateIdentifier"]
        if old not in renamed:
            template = json.loads((DUMP / "basetemplates" / f"{old}.json").read_text())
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


def labyrinth_swap():
    source = "HiveCity_Manufactorum_HiveCity_01_Skirmish_6P_01"
    new_id = "HiveCity_Manufactorum_Custom_LabyrinthSwap_6P"
    scenario, battlefield, battleplan = (copy.deepcopy(c) for c in load(source))

    # Slots 1-3 (team 1) take the starts of slots 4-6 (team 2) and the other way round.
    mapping = {1: 4, 2: 5, 3: 6, 4: 1, 5: 2, 6: 3}
    remap_slot_ids(battleplan["Data"], mapping)
    # The bases themselves (HQ, turrets) come from the base template, which names a slot per plot.
    templates = clone_base_templates(battleplan, new_id, lambda template: remap_slot_ids(template["Plots"], mapping))

    slots = player_slots(scenario)
    cameras = {i: (slots[i]["CameraStartPosition"], slots[i]["CameraStartRotation"]) for i in slots}
    for i, j in mapping.items():
        slots[j]["CameraStartPosition"], slots[j]["CameraStartRotation"] = cameras[i]

    meta = {
        "source": source,
        "title": "Labyrinth of Steel (Swapped)",
        "description": "Custom map test: Labyrinth of Steel with the two sides' starting positions swapped.",
    }
    write_pack(new_id, scenario, battlefield, battleplan, meta, templates)


NUMBER_WORDS = {7: "Seven", 8: "Eight", 9: "Nine", 10: "Ten"}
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
             turret_plots, heavy_plots):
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
    trigger = next(t for t in data["Triggers"] if any(a.get("BattleSlotId") == like for a in t["Actions"]))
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
    for ids, structures in ((turret_plots, STANDARD_TURRETS), (heavy_plots, HEAVY_TURRETS)):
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


def labyrinth_8p():
    """Labyrinth of Steel as 4v4: two extra bases in the unused pockets (top right for the top team, bottom left
    for the bottom team). Both pockets already have three unowned fortification plots and a requisition point."""
    source = "HiveCity_Manufactorum_HiveCity_01_Skirmish_6P_01"
    new_id = "HiveCity_Manufactorum_Custom_Labyrinth_8P"
    scenario, battlefield, battleplan = (copy.deepcopy(c) for c in load(source))
    data = battleplan["Data"]
    start = max(data["NextSUID"], 80000)
    suids = iter(range(start, start + 100000))

    templates = clone_base_templates(battleplan, new_id, lambda template: None)
    template = next(iter(templates.values()))
    add_slot(scenario, battleplan, template, suids, new=7, like=3, team=1, hq=(262.0, 160.0), muster=(222.0, 160.0),
             camera_rotation=45, color=(1.0, 0.5, 0.0), turret_plots=[128, 132], heavy_plots=[127])
    add_slot(scenario, battleplan, template, suids, new=8, like=4, team=2, hq=(-76.0, -356.0), muster=(-30.0, -346.0),
             camera_rotation=225, color=(0.55, 0.3, 0.1), turret_plots=[131, 129], heavy_plots=[266])

    # every player may pick any of 8 teams (free-for-all needs one team per player)
    teams = scenario["TeamConfigs"]
    for team_id in (7, 8):
        team = copy.deepcopy(teams[-1])
        team["TeamId"] = team_id
        renumber(team, suids)
        teams.append(team)
    for slot in player_slots(scenario).values():
        slot["AvailableTeams"] = list(range(1, 9))
    # Extra resource points so 8 players get the same share as 6 do on the original (11 -> 15 requisition,
    # 6 -> 8 power). The map is point-symmetric about (92, -92); each pair is one point and its mirror image.
    # Spots were picked with tools/mapgeo.py: clear of walls (>= 17) and of small props (>= 9).
    for x, y in ((-110.0, 23.0), (84.0, -333.0)):
        add_resource(battleplan, suids, "requisition", x, y)
        add_resource(battleplan, suids, "requisition", 184.0 - x, -184.0 - y, math.pi)
    add_resource(battleplan, suids, "power_edge", 74.0, 83.0, 0.0)
    add_resource(battleplan, suids, "power_edge", 110.0, -267.0, math.pi)
    data["NextSUID"] = next(suids) + 1

    meta = {
        "source": source,
        "title": "Labyrinth of Steel (8 players)",
        "description": "Custom map: Labyrinth of Steel with two extra bases, for 4v4.",
    }
    write_pack(new_id, scenario, battlefield, battleplan, meta, templates)


RECIPES = {"labyrinth-swap": labyrinth_swap, "labyrinth-8p": labyrinth_8p}

if __name__ == "__main__":
    if len(sys.argv) != 2 or sys.argv[1] not in RECIPES:
        sys.exit(f"usage: {sys.argv[0]} <{'|'.join(RECIPES)}>")
    RECIPES[sys.argv[1]]()
