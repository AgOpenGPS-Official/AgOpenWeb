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
    # A turn has a line to be judged against when both passes meet it; the columns are empty otherwise.
    edge = [r for r in ff if r['found'] == '0']; has = [r for r in ff if r['off'] != '']
    print(f"  along the edge {pct(len(edge), len(ff))}; both passes meet the line {pct(len(has), len(ff))}; of those off the line {pct(sum(1 for r in has if float(r['off']) > 0), len(has))}")
    for by, key in (('fence and line', lambda r: r['setup'].split('|')[3] + ', ' + kind(r)), ('fence, line and how', lambda r: r['setup'].split('|')[3] + ', ' + kind(r) + (', along the edge' if r['found'] == '0' else ', searched')), ('rig', lambda r: r['setup'].split('|')[2]), ('over', lambda r: r['over']), ('fence', lambda r: r['setup'].split('|')[3])):
        print(f" by {by}:")
        g = collections.defaultdict(list)
        for r in ff: g[key(r)].append(r)
        for k in sorted(g):
            v = g[k]; m = [r for r in v if r['off'] != '']; off = [r for r in m if float(r['off']) > 0]
            d = sorted(float(r['farthest']) for r in m) or [0.0]
            print(f"  {k:52s} {len(v):6d}  along the edge {pct(sum(1 for r in v if r['found'] == '0'), len(v))}; off the line {pct(len(off), len(m))}; "
                  f"furthest off median {d[len(d)//2]:.2f} m, 90th {d[int(len(d)*0.9)]:.2f}, most {d[-1]:.2f}; mean {sum(float(r['off']) for r in off)/max(1,len(off)):.1f} m of the turn off")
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
    both_turn = [k for k in both if a[k]['result'] == 'turn' and b[k]['result'] == 'turn' and a[k]['print'] != b[k]['print']]
    if both_turn:
        la = sum(float(a[k]['length']) for k in both_turn); lb = sum(float(b[k]['length']) for k in both_turn)
        ua = sum(float(a[k]['unworked']) for k in both_turn); ub = sum(float(b[k]['unworked']) for k in both_turn)
        n = len(both_turn)
        print(f"turns that changed: {n}; length {la/n:.1f} -> {lb/n:.1f} m at the mean ({100*(lb-la)/la:+.1f} %); pass left unworked {ua/n:.1f} -> {ub/n:.1f} m ({ub/n-ua/n:+.1f} m)")
        for times in (1.25, 1.5, 2):
            print(f"  over {times} times as long: {pct(sum(1 for k in both_turn if float(b[k]['length']) > times * float(a[k]['length'])), n)}")
    moved = collections.Counter((a[k]['result'], b[k]['result']) for k in both if a[k]['result'] != b[k]['result'])
    for (x, y), v in moved.most_common(): print(f"  {x} -> {y}: {v}")
    print(f"only before {len(set(a)-set(b))}, only after {len(set(b)-set(a))}")
