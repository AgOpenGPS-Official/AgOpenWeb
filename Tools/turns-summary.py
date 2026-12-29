#!/usr/bin/env python3
# AgOpenWeb
# Copyright (C) 2026 AgOpenWeb Contributors
# SPDX-License-Identifier: Apache-2.0
"""The turns of the corpus, counted (Plans/UTURN_WIDE_TURN_PLAN.md).

Reads the folder EveryTurnOfTheCorpusTests wrote (TURNS_OUT). With a second folder (the same run on
another build of the planner) it also counts the turns that differ between the two, narrow and wide.

    python3 Tools/turns-summary.py <folder> [<folder after>]
"""
import sys, glob, os, csv, collections
def load(d):
    rows = {}
    for f in sorted(glob.glob(os.path.join(d, '*.tsv'))):
        with open(f, newline='') as h:
            for r in csv.DictReader(h, delimiter='\t'):
                rows[(r['setup'], r['pass'], r['stretch'], r['way'], r['to'], r['toStretch'])] = r
    return rows
def pct(a, b): return f"{a} of {b} ({100*a/b:.1f} %)" if b else "0 of 0"
def kind(r):
    o, i = float(r['lineOut']), float(r['lineIn'])
    if i > 1: return 'bows in (a bay)'
    if o > 3: return 'corner or bend, over 3 m'
    if o > 1: return 'bend, 1 to 3 m'
    return 'straight'
def summary(rows):
    n = len(rows); turns = [r for r in rows.values() if r['result'] == 'turn']
    print(f"asked {n}; turns {pct(len(turns), n)}")
    ref = collections.Counter(r['result'] for r in rows.values() if r['result'] != 'turn')
    for k, v in ref.most_common(): print(f"  refused {k}: {pct(v, n)}")
    wide = [r for r in rows.values() if r['wide'] == '1']; wt = [r for r in wide if r['result'] == 'turn']
    print(f"wide asked {pct(len(wide), n)}; wide turns {pct(len(wt), len(wide))}")
    ff = [r for r in wt if r['cause'] == 'Fence' and r['landCause'] == 'Fence']
    print(f"wide turns between two fence ends: {len(ff)}")
    for by, key in (('fence and line', lambda r: r['setup'].split('|')[3] + ', ' + kind(r)), ('line', kind), ('rig', lambda r: r['setup'].split('|')[2]), ('over', lambda r: r['over']), ('fence', lambda r: r['setup'].split('|')[3])):
        print(f" by {by}:")
        g = collections.defaultdict(list)
        for r in ff: g[key(r)].append(r)
        for k in sorted(g):
            v = g[k]; off = [r for r in v if float(r['off']) > 0]
            d = sorted(float(r['deepest']) for r in v)
            short = [r for r in v if float(r['length']) < float(r['plain']) - 1]
            print(f"  {k:28s} {len(v):6d}  off the line {pct(len(off), len(v))}; deepest median {d[len(d)//2]:.1f} m, 90th {d[int(len(d)*0.9)]:.1f}, most {d[-1]:.1f}; "
                  f"mean off {sum(float(r['off']) for r in off)/max(1,len(off)):.1f} m of the turn")
    return turns
a = load(sys.argv[1]); summary(a)
if len(sys.argv) > 2:
    b = load(sys.argv[2]); print('--- after'); summary(b)
    both = [k for k in a if k in b]
    for name, sel in (('narrow', '0'), ('wide', '1')):
        ks = [k for k in both if a[k]['wide'] == sel]
        diff = [k for k in ks if (a[k]['result'], a[k]['print']) != (b[k]['result'], b[k]['print'])]
        print(f"{name}: differ {pct(len(diff), len(ks))}")
        for k in diff[:10]: print('   ', k, a[k]['result'], a[k]['length'], '->', b[k]['result'], b[k]['length'])
    print(f"only before {len(set(a)-set(b))}, only after {len(set(b)-set(a))}")
