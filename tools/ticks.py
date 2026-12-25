#!/usr/bin/env python3
"""Print the simulation tick timing of an autorun.sh result folder (AutoPlay request "tickStats": true).

    ticks.py <run dir>

Reads <run dir>/ticks.tsv (one row per 30 s of play plus a "run" row for the whole run, written by AutoPlay's
TickStats) and prints the rows and a verdict against the 62.5 ms budget of 16 ticks a second.
"""
import csv
import sys
from pathlib import Path

BUDGET_MS = 62.5


def summary(run):
    """Lines describing <run>/ticks.tsv, or [] when the run has none."""
    path = Path(run) / "ticks.tsv"
    if not path.exists():
        return []
    rows = list(csv.DictReader(path.open(), delimiter="\t"))
    if not rows:
        return [f"ticks: {path} has no rows (tick stats armed, but no 30 s summary or quit was written)"]
    out = [f"ticks ({len(rows)} rows from {path}):",
           f"  {'seconds':>8} {'span':>6} {'ticks':>6} {'median':>8} {'p95':>8} {'max':>8} {'over':>5}"]
    for r in rows:
        out.append(f"  {float(r['seconds']):8.0f} {r['span']:>6} {int(r['ticks']):6d} {float(r['median_ms']):8.2f} "
                   f"{float(r['p95_ms']):8.2f} {float(r['max_ms']):8.2f} {int(r['over_62_5ms']):5d}")
    whole = next((r for r in reversed(rows) if r["span"] == "run"), None)
    if whole is None:
        out.append("  no whole-run row: the game did not quit through AutoPlay (crash or killed?)")
    elif int(whole["ticks"]) == 0:
        out.append("  no ticks timed: no battle ran, or the ComputeTick hook never fired")
    else:
        n, over = int(whole["ticks"]), int(whole["over_62_5ms"])
        out.append(f"  whole run: {n} ticks, median {float(whole['median_ms']):.2f} ms, p95 {float(whole['p95_ms']):.2f} ms, "
                   f"max {float(whole['max_ms']):.2f} ms; {over} ({100.0 * over / n:.1f}%) over the {BUDGET_MS} ms budget")
    return out


if __name__ == "__main__":
    if len(sys.argv) != 2:
        sys.exit(__doc__)
    lines = summary(sys.argv[1])
    print("\n".join(lines) if lines else f"no ticks.tsv in {sys.argv[1]} (run without \"tickStats\": true?)")
