#!/usr/bin/env python3
# AgOpenWeb
# Copyright (C) 2026 AgOpenWeb Contributors
# SPDX-License-Identifier: Apache-2.0
"""The Vehicle & Tool settings sweep in shards (sweep-shards.txt beside this script).

    sweep-shards.py check SettingsSweep.cs [SettingsSweep.cs ...]   every row in one shard, none in two
    sweep-shards.py only [SettingsSweep.cs ...]                      AGOPENWEB_SCENARIO_ONLY for runner-compare.sh
    sweep-shards.py matrix SettingsSweep.cs                          check, then the workflow's matrix (JSON)

A row runs in a shard when its key or its group's name contains one of the shard's "|"-separated
selector strings: SettingsSweep.RunAsync's own rule. The base side of a comparison runs its own
commit's harness, so shards can only use what that harness has. A row in no shard would never run
and one in two would run twice, so check fails on either; each file is the sweep table at one
side's commit (git show <ref>:<path>). The matrix is the two operators, then the shards.

The shards are sweep-shards.txt, or sweep-shards-before.txt when a table does not split as
sweep-shards.txt but splits as that (a base commit from before the implement type row had a group
of its own): every table of a comparison is split the same way, so both sides run the same shards.
"""
import json
import os
import re
import sys

sys.dont_write_bytecode = True
HERE = os.path.dirname(os.path.abspath(__file__))
LISTS = [os.path.join(HERE, "sweep-shards.txt"), os.path.join(HERE, "sweep-shards-before.txt")]


def shards(path=LISTS[0]):
    out = []
    for line in open(path, encoding="utf-8"):
        line = line.strip()
        if line and not line.startswith("#"):
            name, _, selector = line.partition("=")
            out.append((name, selector))
    return out


def rows(path):
    """[(key, group)] from SettingsSweep.Cases, groups named as SweepCase.Group names them."""
    src = open(path, encoding="utf-8").read()
    start = src.index("public static readonly SweepCase[] Cases")
    body = src[start:src.index("};", start)]
    out = []
    for m in re.finditer(r'^\s*new\((.*?)\),\s*(?://[^\n]*)?$', body, re.S | re.M):
        strings = re.findall(r'"((?:[^"\\]|\\.)*)"', m.group(1))
        probe = re.search(r'Probe\.(\w+)', m.group(1)).group(1)
        key, setup = strings[0], strings[4:]
        out.append((key, probe + (" (" + ", ".join(setup) + ")" if setup else "")))
    written = len(re.findall(r'^\s*new\(', body, re.M))
    if len(out) != written:
        sys.exit(f"{path}: read {len(out)} of the table's {written} rows; sweep-shards.py needs updating")
    return out


def problems(path, layout):
    """What keeps the table at path from splitting as the layout: a line each."""
    table = rows(path)
    where = {}
    for name, selector in shards(layout):
        parts = [o.lower() for o in selector.split("|")]
        for i, (key, group) in enumerate(table):
            if any(o in key.lower() or o in group.lower() or o in "sweep" for o in parts):
                where.setdefault(i, []).append(name)
    out = []
    for i, (key, group) in enumerate(table):
        if i not in where:
            out.append(f"{path}: {key} ({group}) is in no shard: it would not run")
        elif len(where[i]) > 1:
            out.append(f"{path}: {key} ({group}) is in {', '.join(where[i])}: it would run twice")
    return out


def layout_for(paths):
    """The first layout every table splits as, or None (the problems printed)."""
    for layout in LISTS:
        if not any(problems(p, layout) for p in paths):
            return layout
    for p in paths:
        for line in problems(p, LISTS[0]):
            print("!! " + line, file=sys.stderr)
    return None


def check(paths):
    layout = layout_for(paths)
    if layout is None:
        return 1
    for path in paths:
        print(f"{path}: {len(rows(path))} rows, each in one of {len(shards(layout))} shards ({os.path.basename(layout)})", file=sys.stderr)
    return 0


def main(argv):
    cmd = argv[1] if len(argv) > 1 else ""
    if cmd == "only":
        layout = layout_for(argv[2:]) if len(argv) > 2 else LISTS[0]
        if layout is None:
            return 1
        print(",".join(f"{n}={s}" for n, s in shards(layout)))
        return 0
    if cmd == "check" and len(argv) > 2:
        return check(argv[2:])
    if cmd == "matrix" and len(argv) > 2:
        layout = layout_for(argv[2:])
        if layout is None:
            return 1
        parts = [{"name": "careful", "who": "careful", "only": ""}, {"name": "careless", "who": "careless", "only": ""}]
        parts += [{"name": n, "who": "sweep", "only": s} for n, s in shards(layout)]
        print(json.dumps({"part": parts}, separators=(",", ":")))
        return 0
    sys.exit(__doc__)


if __name__ == "__main__":
    sys.exit(main(sys.argv))
