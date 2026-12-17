#!/usr/bin/env python3
"""Turn what the in-game editor saved into a map pack.

The MapEditor plugin keeps everything the game's editor tries to write under
BepInEx/mapeditor/sessions/<start time>/ (opened/ = the map as the editor found it, saved/ = what a save wrote).
This reads one map out of such a session and writes packs/<id>/, the folder the CustomMaps plugin loads from
BepInEx/plugins/DoW4CustomMaps/maps/<id>/. Parts the editor did not save come from the map it was opened on.

Usage:
    editor_import.py <scenario id> --name Name [--title "Title"] [--description "..."]
        a map of the game (or one of ours), edited: becomes a new map <Biome>_<World>_Custom_<Name>_<N>P
    editor_import.py <id of a map that exists only as a pack>
        updates that pack in place (the old one is moved to diag/editor/replaced/)

    --host NAME       first fetch the sessions from that machine over ssh (DOW4_BEPINEX as in autorun.sh)
    --sessions DIR    where the sessions are (default diag/editor/sessions)
    --session STAMP   use this session instead of the newest one that saved the map
    --opened          accept a session in which the map was only opened, not saved

Packs hold game data: for local use, not for sharing.
"""
import argparse
import json
import os
import shutil
import subprocess
import sys
import time
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import make_pack  # noqa: E402

ROOT = make_pack.ROOT
KINDS = {"scenario": "Scenarios", "battlefield": "Battlefields", "battleplan": "BattlePlans"}
DUMP_KINDS = {"scenario": "scenarios", "battlefield": "battlefields", "battleplan": "battleplans"}
TEMPLATES = ("ScriptingTemplates", "BaseTemplates")


def find(root, *parts):
    """root/parts..., ignoring case (the folder names are the game's)."""
    here = Path(root)
    for part in parts:
        if not here.is_dir():
            return None
        match = [c for c in here.iterdir() if c.name.lower() == part.lower()]
        if not match:
            return None
        here = match[0]
    return here if here.is_file() else None


def kept(session, part, kind, scenario_id):
    return find(session / part, "config", KINDS[kind], f"{scenario_id}.json")


def kept_template(session, part, identifier):
    return find(session / part, "config", *TEMPLATES, f"{identifier}.json")


def read(path):
    return json.loads(Path(path).read_text(encoding="utf-8-sig"))


def choose_session(sessions, scenario_id, stamp, opened_ok):
    if stamp:
        session = sessions / stamp
        if not session.is_dir():
            sys.exit(f"no session {session}")
        return session
    candidates = sorted((s for s in sessions.iterdir() if s.is_dir()), reverse=True) if sessions.is_dir() else []
    for part in ("saved", "opened") if opened_ok else ("saved",):
        for session in candidates:
            if any(kept(session, part, kind, scenario_id) for kind in KINDS):
                return session
    seen = [s.name for s in candidates if any(kept(s, "opened", kind, scenario_id) for kind in KINDS)]
    hint = f" It was opened (not saved) in: {', '.join(seen)}; --opened takes that." if seen else ""
    sys.exit(f"no session under {sessions} saved {scenario_id}.{hint}")


def differences(a, b, path=()):
    """Paths of the values that differ between two JSON trees."""
    if type(a) is not type(b):
        yield path
    elif isinstance(a, dict):
        for key in a.keys() | b.keys():
            if key not in a or key not in b:
                yield path + (key,)
            else:
                yield from differences(a[key], b[key], path + (key,))
    elif isinstance(a, list):
        if len(a) != len(b):
            yield path + (f"[{len(a)} -> {len(b)} entries]",)
        for i, (x, y) in enumerate(zip(a, b)):
            yield from differences(x, y, path + (i,))
    elif a != b:
        yield path


def summarize(name, base, new):
    if base is None:
        print(f"  {name}: nothing to compare with")
        return
    groups = {}
    for path in differences(base, new):
        named = [str(p) for p in path if not isinstance(p, int)]
        key = ".".join(named[:3]) or "(root)"
        groups[key] = groups.get(key, 0) + 1
    if not groups:
        print(f"  {name}: same as the map it was opened on")
        return
    print(f"  {name}: {sum(groups.values())} values differ from the map it was opened on")
    for key, n in sorted(groups.items(), key=lambda kv: -kv[1])[:12]:
        print(f"      {n:5}  {key}")
    if len(groups) > 12:
        print(f"      ... and {len(groups) - 12} more places")


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("scenario")
    ap.add_argument("--name")
    ap.add_argument("--title")
    ap.add_argument("--description")
    ap.add_argument("--host")
    ap.add_argument("--sessions", default=str(ROOT / "diag" / "editor" / "sessions"))
    ap.add_argument("--session")
    ap.add_argument("--opened", action="store_true")
    args = ap.parse_args()
    sessions = Path(args.sessions)
    sid = args.scenario

    if args.host:
        bepinex = os.environ.get("DOW4_BEPINEX", ".local/share/Steam/steamapps/common/DawnOfWar4/DawnOfWar4/BepInEx")
        sessions.mkdir(parents=True, exist_ok=True)
        subprocess.run(["rsync", "-a", "-e", "ssh -o BatchMode=yes", f"{args.host}:{bepinex}/mapeditor/sessions/",
                        f"{sessions}/"], check=True)

    session = choose_session(sessions, sid, args.session, args.opened)
    print(f"session {session.name}")

    # The map the editor was opened on: one of our packs, or a map of the game (from the dump).
    pack = make_pack.PACKS / sid
    in_dump = (make_pack.DUMP / "scenarios" / f"{sid}.json").exists()
    base, base_meta = {}, {}
    if pack.is_dir():
        base = {kind: read(pack / f"{kind}.json") for kind in KINDS}
        base_meta = read(pack / "meta.json") if (pack / "meta.json").exists() else {}
    elif in_dump:
        base = {kind: read(make_pack.DUMP / DUMP_KINDS[kind] / f"{sid}.json") for kind in KINDS}

    recipes = [f for d in ("recipes", "recipes-dev") for f in (ROOT / d).glob("*.json")
               if make_pack.read_recipe(f).get("id") == sid]
    if not args.name:
        if in_dump:
            sys.exit(f"{sid} is one of the game's own maps: give the edited copy a name with --name.")
        if recipes:
            sys.exit(f"{sid} is built from {recipes[0].relative_to(ROOT)}, and make_pack.py would overwrite an edited "
                     f"pack of the same id: give the edited copy a name with --name.")

    configs, origin = {}, {}
    for kind in KINDS:
        for part in ("saved", "opened") if (args.opened or kind not in base) else ("saved",):
            file = kept(session, part, kind, sid)
            if file:
                configs[kind], origin[kind] = read(file), f"{part} by the editor"
                break
        else:
            if kind not in base:
                sys.exit(f"the session has no {kind} for {sid}, and neither a pack nor the dump has that map")
            configs[kind], origin[kind] = base[kind], "not saved by the editor: taken from the map it was opened on"

    def base_template(identifier):
        file = find(pack / "config", *TEMPLATES, f"{identifier}.json") if pack.is_dir() else None
        file = file or make_pack.DUMP / "basetemplates" / f"{identifier}.json"
        return read(file) if Path(file).exists() else None

    template_origin = {}

    def template(identifier):
        for part in ("saved", "opened") if args.opened else ("saved",):
            file = kept_template(session, part, identifier)
            if file:
                template_origin[identifier] = f"{part} by the editor"
                return read(file)
        found = base_template(identifier) or (read(kept_template(session, "opened", identifier))
                                              if kept_template(session, "opened", identifier) else None)
        if found is None:
            sys.exit(f"base layout {identifier} is in neither the session, a pack nor the dump")
        template_origin[identifier] = "not saved by the editor: taken from the map it was opened on"
        return found

    print("parts:")
    for kind in KINDS:
        print(f"  {kind}: {origin[kind]}")
        if origin[kind].endswith("by the editor"):
            summarize(kind, base.get(kind), configs[kind])

    used = []
    for entry in configs["battleplan"]["Data"].get("BattleSlotBaseTemplates", []):
        if entry["TemplateIdentifier"] not in used:
            used.append(entry["TemplateIdentifier"])
    saved_templates = [t for t in used if kept_template(session, "saved", t)
                       or (args.opened and kept_template(session, "opened", t))]

    players = len(make_pack.player_slots(configs["scenario"]))
    source = base_meta.get("source") or sid
    if args.name:
        parts = sid.split("_")
        new_id = f"{parts[0]}_{parts[1]}_Custom_{args.name}_{players}P"
        if (make_pack.DUMP / "scenarios" / f"{new_id}.json").exists():
            sys.exit(f"{new_id} is a map of the game; pick another name")
    else:
        new_id = sid

    def is_game_layout(identifier):
        return (make_pack.DUMP / "basetemplates" / f"{identifier}.json").exists()

    files = {}
    if (new_id != sid and (saved_templates or pack.is_dir())) or any(is_game_layout(t) for t in saved_templates):
        # The map needs base layouts of its own: a layout file named like one of the game's would replace the game's.
        files = make_pack.clone_base_templates(configs["battleplan"], new_id, lambda t: None, read=template)
    elif new_id == sid:
        for identifier in used:
            if not is_game_layout(identifier):
                files[f"ScriptingTemplates/BaseTemplates/{identifier}.json"] = template(identifier)
    for identifier in used:
        if identifier in template_origin:
            print(f"  base layout {identifier}: {template_origin[identifier]}")
            if template_origin[identifier].endswith("by the editor"):
                summarize("base layout", base_template(identifier), template(identifier))
        else:
            print(f"  base layout {identifier}: the game's own, used as it is")

    if new_id == sid and pack.is_dir():
        keep = ROOT / "diag" / "editor" / "replaced" / f"{sid}-{time.strftime('%Y%m%d-%H%M%S')}"
        keep.parent.mkdir(parents=True, exist_ok=True)
        shutil.copytree(pack, keep)
        print(f"previous pack kept in {keep.relative_to(ROOT)}")

    meta = {"source": source,
            "title": args.title or (base_meta.get("title") if new_id == sid else None) or args.name or new_id,
            "description": args.description or (base_meta.get("description") if new_id == sid else None)
            or f"Custom map made in the editor from {source}."}
    print(f"{players} players")
    make_pack.write_pack(new_id, configs["scenario"], configs["battlefield"], configs["battleplan"], meta, files)


if __name__ == "__main__":
    main()
