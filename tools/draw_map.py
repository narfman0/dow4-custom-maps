#!/usr/bin/env python3
"""Draw a top-down picture of a map from its JSON: playable area, blocking polygons, base plots, resource points.

Usage: draw_map.py <pack dir | scenario id from the dump> <out.png> [spawns.tsv]
With a spawns.tsv from the AutoPlay plugin, the spawned HQs are drawn as numbered rings.
"""
import json
import sys
from pathlib import Path

from PIL import Image, ImageDraw

ROOT = Path(__file__).resolve().parent.parent
DUMP = ROOT / "dumps" / "build-27288060"
S = 2.0  # pixels per world unit
COLORS = {0: "#bbbbbb", 1: "#e6194b", 2: "#3cb44b", 3: "#4363d8", 4: "#f58231", 5: "#911eb4", 6: "#00c8c8",
          7: "#e6d800", 8: "#f032e6"}


def load(arg):
    p = Path(arg)
    if p.is_dir():
        bf = json.loads((p / "battlefield.json").read_text())
        bp = json.loads((p / "battleplan.json").read_text())
        sc = json.loads((p / "scenario.json").read_text())
        templates = [json.loads(f.read_text()) for f in (p / "config").rglob("BaseTemplates/*.json")]
    else:
        bf, bp, sc = (json.loads((DUMP / k / f"{arg}.json").read_text()) for k in ("battlefields", "battleplans", "scenarios"))
        ids = {e["TemplateIdentifier"] for e in bp["Data"]["BattleSlotBaseTemplates"]}
        templates = [json.loads((DUMP / "basetemplates" / f"{i}.json").read_text()) for i in ids]
    return bf, bp, sc, templates


def main():
    bf, bp, sc, templates = load(sys.argv[1])
    area = bf["PlayableArea"]
    x0, x1 = min(p["X"] for p in area) - 40, max(p["X"] for p in area) + 40
    y0, y1 = min(p["Y"] for p in area) - 40, max(p["Y"] for p in area) + 40
    px = lambda x, y: ((x - x0) * S, (y1 - y) * S)
    img = Image.new("RGB", (int((x1 - x0) * S), int((y1 - y0) * S)), "#101418")
    d = ImageDraw.Draw(img)
    for poly in bf["ConvexPolygons"]:
        d.polygon([px(v["X"], v["Y"]) for v in poly["Vertices"]], fill="#39424d")
    d.polygon([px(p["X"], p["Y"]) for p in area], outline="#ffffff")
    for gx in range(int(x0 // 100) * 100, int(x1) + 1, 100):
        d.line([px(gx, y0), px(gx, y1)], fill="#26303a")
        d.text(px(gx + 2, y1 - 2), str(gx), fill="#778899")
    for gy in range(int(y0 // 100) * 100, int(y1) + 1, 100):
        d.line([px(x0, gy), px(x1, gy)], fill="#26303a")
        d.text(px(x0 + 2, gy + 8), str(gy), fill="#778899")

    for t in templates:
        for plot in t["Plots"]:
            x, y = px(plot["Position"]["X"], plot["Position"]["Y"])
            slots = sorted({s["BattleSlotId"] for s in plot.get("StartingStructures") or []})
            kind = plot["Identifier"]
            if kind == "plot_connectors":
                d.ellipse([x - 2, y - 2, x + 2, y + 2], fill="#555f6a")
            elif kind == "plot_buildings":
                d.rectangle([x - 12, y - 12, x + 12, y + 12], outline="#6f8f6f")
            elif kind == "plot_fortifications":
                d.rectangle([x - 5, y - 5, x + 5, y + 5], outline=COLORS.get(slots[0], "#ffffff") if slots else "#806040",
                            width=2 if slots else 1)
            elif kind == "plot_hqs":
                c = COLORS.get(slots[0], "#ffffff") if slots else "#ffffff"
                d.rectangle([x - 16, y - 16, x + 16, y + 16], outline=c, width=3)
                d.text((x - 6, y - 6), "HQ" + (str(slots[0]) if slots else "?"), fill=c)

    def walk(n):
        if isinstance(n, dict):
            pos = (n.get("SpawnPosition") or {}).get("Position") if isinstance(n.get("SpawnPosition"), dict) else None
            if pos and "BattleSlotId" in n:
                x, y = px(pos["X"], pos["Y"])
                sid = n.get("StructureIdentifier", "")
                kind = n.get("$type", "")
                if "requisition" in sid:
                    d.ellipse([x - 7, y - 7, x + 7, y + 7], fill="#f0d060")
                    d.text((x + 9, y - 6), "R", fill="#f0d060")
                elif "powernode" in sid:
                    d.ellipse([x - 7, y - 7, x + 7, y + 7], fill="#60c0ff")
                    d.text((x + 9, y - 6), "P", fill="#60c0ff")
                elif "SpawnChosenHero" in kind:
                    d.line([x - 6, y, x + 6, y], fill=COLORS.get(n["BattleSlotId"], "#fff"), width=2)
                    d.line([x, y - 6, x, y + 6], fill=COLORS.get(n["BattleSlotId"], "#fff"), width=2)
            for v in n.values():
                walk(v)
        elif isinstance(n, list):
            for v in n:
                walk(v)

    walk(bp["Data"])
    for s in sc["BattleSlotsConfig"]["BattleSlotConfigs"]["items"]:
        if s["BattleSlotId"] >= 1:
            x, y = px(s["CameraStartPosition"]["X"], s["CameraStartPosition"]["Y"])
            d.text((x + 8, y + 8), f"cam{s['BattleSlotId']}", fill=COLORS.get(s["BattleSlotId"], "#fff"))

    if len(sys.argv) > 3:
        for line in Path(sys.argv[3]).read_text().splitlines()[1:]:
            _, kind, ident, slot, sx, sy, _ = line.split("\t")
            if kind == "structure" and "_hq_" in ident:
                x, y = px(float(sx), float(sy))
                d.ellipse([x - 22, y - 22, x + 22, y + 22], outline=COLORS.get(int(slot), "#fff"), width=4)
                d.text((x - 20, y - 36), f"spawned slot {slot}", fill=COLORS.get(int(slot), "#fff"))
    img.save(sys.argv[2])
    print("wrote", sys.argv[2], img.size)


if __name__ == "__main__":
    main()
