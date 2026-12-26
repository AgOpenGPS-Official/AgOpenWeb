#!/usr/bin/env python3
# AgOpenWeb
# Copyright (C) 2024-2026 AgOpenWeb Contributors
# SPDX-License-Identifier: Apache-2.0
"""Keep translated labels inside the English layout: character limits for Weblate, and a
pixel check for CI.

Opens every panel, tab, dialog and flyout of the running web client in English. For each
text that is a key in i18n/en.json and shows as a label (one line, at most 40
characters), it puts other text in its place and sees whether that still fits: the label
stays on one line inside its box, and nothing else on the screen moves up or down,
changes height, is squeezed narrower or pushed off the screen (sliding sideways is fine,
as is a panel growing within the screen, and so are the few pixels up or down that the
taller fonts of Chinese, Japanese or Tamil add to a line). Sentences (several lines, or
longer than 40 characters) are left out: their boxes grow. Text the sweep can't reach (toasts, list
rows, later wizard steps) is left out too.

  (default)   measure: sample text of growing length gives each label's room in
              characters, never less than the English; written to Tools/i18n-limits.json
  --push      give each English source string on Weblate the flag max-length:<limit> from
              that file (and take it off strings without one). The check warns translators;
              don't add it to the component's enforced checks: characters are too rough for
              short words, and every translation over its limit would lose its approval.
              CI pushes after each merge to develop (.github/workflows/i18n-limits.yml).
              Token: $WEBLATE_TOKEN or ~/.weblate-token.
  --check     every language with translations: each label's translation must fit, in
              pixels. Translations listed in Tools/i18n-fit-baseline.json (known, waiting
              for the translator) are reported but don't fail; a listed one that fits now
              gets a warning to take it out. CI runs this with Roboto as the system font
              (the Android tablets'), so make the baseline there or in the same setup
              (see the translations-fit job): --write-baseline rewrites it.

Characters only approximate width, so a translation within its limit can still fail
--check; the limits were measured with macOS's wider system font, which keeps that rare.

Needs the app running (headless, a scratch data dir) and Playwright:
  AGOPENWEB_DATA=/tmp/aow Platforms/AgOpenWeb.Desktop/bin/Debug/net10.0/AgOpenWeb.Desktop --headless
  pip install playwright && playwright install chromium

Usage:
  Tools/i18n-limits.py [--url http://localhost:5174/] [--size 1280x800] [--out FILE]
  Tools/i18n-limits.py --push [FILE]
  Tools/i18n-limits.py --check | --write-baseline
"""
import argparse
import json
import os
import re
import sys
import time
import urllib.request
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
I18N = ROOT / "Shared/AgOpenWeb.RemoteServer/wwwroot/i18n"
LIMITS = ROOT / "Tools/i18n-limits.json"            # what --push sends to Weblate
BASELINE = ROOT / "Tools/i18n-fit-baseline.json"   # translations known not to fit
WEBLATE = "https://hosted.weblate.org/api/"
SOURCE_UNITS = WEBLATE + "translations/agopengps/agopenweb/en/units/"
LABEL_MAX = 40      # longer English text is a sentence
MARGIN = 0          # characters kept spare: none, the sample measures about as wide as German
SAMPLE = ("Lorem ipsum dolor sit amet consectetur adipiscing elit sed do eiusmod tempor "
          "incididunt ut labore et dolore magna aliqua Ut enim ad minim veniam quis nostrud "
          "exercitation ullamco laboris nisi ut aliquip ex ea commodo consequat")

# Every screen to measure: [name, js that shows it, root selector or null].
# A tab is pressed as a finger presses it, down then up: a pointer pressed again with no release
# between is a ghost press to the page (js/map-input.js), which dropped every second tab. A tab
# inside another tab's page (Tool's Type ... Switches, Machine's Module and Pin Config) has that
# tab pressed first, and AutoSteer's right-hand tabs show only with the panel at Full width. A tab
# that is still not on the screen fails the run, rather than measuring the page shown before it.
PRESS_TAB_JS = r"""
function pressTab(b) {
  const panel = b.closest('.ln-panel'), body = b.parentElement.closest('.cfg-body');
  if (body && body.id) pressTab(panel.querySelector(`.cfg-tab[data-tab="${body.id}"]`));
  if (b.closest('.as-right')) panel.classList.add('expanded');
  for (const type of ['pointerdown', 'pointerup']) b.dispatchEvent(new PointerEvent(type, {bubbles: true}));
  const page = document.getElementById(b.dataset.tab);
  if (!b.classList.contains('active') || !page || page.hidden || !page.getClientRects().length)
    throw new Error(`tab not shown: ${panel.id} / ${b.title || b.textContent.trim()}`);
}"""

SURFACES_JS = r"""
() => {
  const out = [['main screen', 'lnCloseAll(); closeDialog();', null]];
  for (const p of LN_NAV_PANELS) {
    const open = `closeDialog(); lnCloseAll(); document.getElementById('${p}').classList.remove('expanded');`
      + ` document.getElementById('${p}').classList.add('open');`;
    out.push([p, open, '#' + p]);
    document.querySelectorAll(`#${p} .cfg-tab`).forEach((b, i) => out.push([`${p} / ${b.title || b.textContent.trim()}`,
      open + `pressTab(document.querySelectorAll('#${p} .cfg-tab')[${i}]);`, '#' + p]));
  }
  for (const c of document.querySelectorAll('#dialoghost .dlg-card[id]'))
    out.push([c.id, `lnCloseAll(); openDialog('${c.id}');`, '#' + c.id]);
  out.push(['steer wizard', 'lnCloseAll(); closeDialog(); openSteerWizard();', '#wizard-overlay']);
  for (const f of document.querySelectorAll('.bn-flyout[id]'))
    out.push([f.id, `lnCloseAll(); closeDialog(); document.getElementById('${f.id}').classList.add('open');`, '#' + f.id]);
  return out;
}"""

# The settings panels are measured with the text index.html gives them ("Off" on every switch):
# shown by their class, as above, they aren't filled in from the settings. A Config frame that came
# while one was open filled it in all the same, and the app sends one a minute after its start when
# the automatic day/night changes the theme, so whether a run measured "On" or "Off" went by the
# screen that was open at that moment. The page keeps the text for the whole run instead.
KEEP_TEXT_JS = r"""
() => {
  for (const f of ['populateVehicleCfg', 'populateToolCfg', 'populateScreenAlerts', 'populateAutoSteer', 'renderViewSettings']) {
    if (typeof window[f] !== 'function') throw new Error(`${f} is gone: what fills the panel in from a Config frame now (renderSettings)?`);
    window[f] = () => {};
  }
}"""

MEASURE_JS = r"""
([rootSel, keys, sample, labelMax, trans]) => {
  const root = rootSel ? document.querySelector(rootSel) : document.body;
  const keySet = new Set(keys);
  const norm = s => s.replace(/\s+/g, ' ').trim();
  const visible = el => { for (let e = el; e; e = e.parentElement) { const cs = getComputedStyle(e);
      if (cs.display === 'none' || cs.visibility === 'hidden') return false; }
    const r = el.getBoundingClientRect(); return r.width > 0 && r.height > 0; };
  const lines = node => { const r = document.createRange(); r.selectNodeContents(node); const tops = new Set();
    let right = -Infinity; for (const q of r.getClientRects()) if (q.width > 0) { tops.add(Math.round(q.top / 4)); right = Math.max(right, q.right); }
    return { n: tops.size, right }; };
  const all = [...root.querySelectorAll('*')].filter(e => e.getBoundingClientRect().width > 0);
  const out = [];
  const walker = document.createTreeWalker(root, NodeFilter.SHOW_TEXT);
  const nodes = []; for (let n = walker.nextNode(); n; n = walker.nextNode()) nodes.push(n);
  for (const node of nodes) {
    const el = node.parentElement;
    if (!el || el.closest('[translate="no"]') || ['SCRIPT', 'STYLE', 'OPTION', 'TEXTAREA'].includes(el.tagName)) continue;
    const src = node.nodeValue;
    const tail = src.match(/\s*\(?\s*$/)[0];
    const key = norm(src.slice(0, src.length - tail.length));
    if (!keySet.has(key) || !visible(el)) continue;
    const before = lines(node);
    if (before.n !== 1 || key.length > labelMax) { out.push({ key, label: false }); continue; }
    let box = el; while (getComputedStyle(box).display === 'inline') box = box.parentElement;
    // Everything but the label itself; its own containers may resize sideways with it, and
    // empty spacers may shrink, but nothing may move up or down or change height.
    const others = all.filter(e => e !== el && !el.contains(e));
    const sideways = others.map(e => e.contains(el) || (!e.textContent.trim() && !e.querySelector('img, input, select, canvas')));
    const snap = others.map(e => e.getBoundingClientRect());
    const box0 = box.getBoundingClientRect();
    const lead = src.match(/^\s*/)[0];
    const VTOL = 6;   // px, under half a line
    const fitsText = text => {
      node.nodeValue = lead + text + tail;
      const l = lines(node), b = box.getBoundingClientRect(), cs = getComputedStyle(box);
      if (l.n > 1 || l.right > b.right - parseFloat(cs.paddingRight) - parseFloat(cs.borderRightWidth) + 1) return false;
      if (box.scrollWidth > box.clientWidth + 1 && cs.overflowX !== 'visible') return false;
      // Something narrower counts only when the label's box grew: a shorter label may narrow a
      // neighbour kept at its width (two buttons sharing a row equally) without squeezing it.
      const grew = b.width > box0.width + 0.5;
      // Up and down by a few pixels is the script's font, not the text's length: Chinese,
      // Japanese, Tamil and Gujarati fonts have taller lines than Roboto, so even one
      // character moves its row a little. A wrap moves things a whole line and still fails.
      for (let i = 0; i < others.length; i++) { const r = others[i].getBoundingClientRect(), s = snap[i];
        if (Math.abs(r.top - s.top) > VTOL || Math.abs(r.height - s.height) > VTOL || (grew && !sideways[i] && r.width < s.width - 0.5)
            || (r.right > innerWidth + 0.5 && r.right > s.right + 0.5)) return false; }
      return true;
    };
    const where = el.id ? '#' + el.id : el.tagName.toLowerCase() + (el.classList[0] ? '.' + el.classList[0] : '');
    if (trans) {     // --check: does the translation itself fit?
      if (trans[key]) out.push({ key, label: true, fits: fitsText(trans[key]), where });
      node.nodeValue = src;
      continue;
    }
    let lo = 1, hi = sample.length;
    while (lo < hi) { const mid = (lo + hi + 1) >> 1; if (fitsText(sample.slice(0, mid))) lo = mid; else hi = mid - 1; }
    node.nodeValue = src;
    out.push({ key, label: true, fit: lo, english: key.length, where });
  }
  return out;
}"""


def weblate(url, token, data=None):
    req = urllib.request.Request(url, method="PATCH" if data is not None else "GET",
                                 data=json.dumps(data).encode() if data is not None else None,
                                 headers={"Authorization": "Token " + token,
                                          "Content-Type": "application/json"})
    with urllib.request.urlopen(req) as r:
        return json.load(r)


def push(path):
    token = os.environ.get("WEBLATE_TOKEN") or Path("~/.weblate-token").expanduser().read_text().strip()
    limits = json.loads(Path(path).read_text(encoding="utf-8"))
    units, url = [], SOURCE_UNITS
    while url:
        page = weblate(url, token)
        units += page["results"]
        url = page["next"]
    changed = 0
    for u in units:
        flags = [f for f in re.split(r"\s*,\s*", u["extra_flags"]) if f and not f.startswith("max-length:")]
        if u["context"] in limits:
            flags.append(f"max-length:{limits[u['context']]['limit']}")
        new = ", ".join(flags)
        if new != u["extra_flags"]:
            weblate(u["url"], token, {"extra_flags": new})
            changed += 1
            time.sleep(0.2)
    missing = [k for k in limits if k not in {u["context"] for u in units}]
    print(f"{len(units)} source strings on Weblate, {changed} updated"
          + (f"; not on Weblate yet: {missing}" if missing else ""))
    return 0


def sweep(url, size, keys, trans=None):
    """Open every screen once and measure it: with no translations, each label's room in
    sample text; with {language: translations}, whether each language's translation fits.
    The page stays in English and a translation is put in place and taken out again, so one
    pass over the screens serves every language (opening a screen is most of the time)."""
    from playwright.sync_api import sync_playwright
    w, h = (int(v) for v in size.split("x"))
    with sync_playwright() as pw:
        browser = pw.chromium.launch()
        page = browser.new_page(viewport={"width": w, "height": h})
        page.goto(url)
        page.wait_for_function("typeof iHoldControl!=='undefined' && iHoldControl===true", timeout=30000)
        page.evaluate("transport.send('app.setLanguage|en')")
        page.wait_for_function("I18n.language === 'en'")
        page.wait_for_timeout(1000)
        page.evaluate(KEEP_TEXT_JS)
        page.add_script_tag(content=PRESS_TAB_JS)
        for name, js, root in page.evaluate(SURFACES_JS):
            page.evaluate(js)
            page.wait_for_timeout(300)
            if trans is None:
                for r in page.evaluate(MEASURE_JS, [root, keys, SAMPLE, LABEL_MAX, None]):
                    yield None, name, r
            else:
                for lang, tr in trans.items():
                    for r in page.evaluate(MEASURE_JS, [root, keys, SAMPLE, LABEL_MAX, tr]):
                        yield lang, name, r
        page.evaluate("lnCloseAll(); closeDialog();")
        browser.close()


def measure(a, keys):
    found = {}   # key -> {"limit", "fit", "places"} or {"label": False}
    for _, name, r in sweep(a.url, a.size, keys):
        cur = found.get(r["key"])
        if not r["label"]:
            found[r["key"]] = {"label": False}      # a sentence anywhere: no limit
            continue
        if cur is not None and not cur.get("label", True):
            continue
        limit = max(r["fit"] - MARGIN, r["english"])
        place = f"{name} {r['where']}"
        if cur is None or limit < cur["limit"]:   # the tightest place comes first
            found[r["key"]] = {"limit": limit, "fit": r["fit"], "places": [place] + (cur or {}).get("places", [])}
        else:
            cur["places"].append(place)

    limits = {k: v for k, v in found.items() if v.get("label", True)}
    # A label still in en.json that the sweep didn't reach keeps the limit it was measured with;
    # dropping it would take its max-length flag off Weblate. A label now read as a sentence loses it.
    kept = {k: v for k, v in (json.loads(LIMITS.read_text(encoding="utf-8")) if LIMITS.exists() else {}).items()
            if k in keys and k not in found}
    limits.update(kept)
    limits = dict(sorted(limits.items()))
    Path(a.out).write_text(json.dumps(limits, indent=1, ensure_ascii=False) + "\n", encoding="utf-8")

    sentences = sum(1 for v in found.values() if not v.get("label", True))
    print(f"en.json keys: {len(keys)}  reached on screen: {len(found)}  "
          f"labels with a limit: {len(limits)}  sentences (no limit): {sentences}  "
          f"not reached: {len(keys) - len(found)}  kept from before (not reached): {len(kept)}")
    tight = sum(1 for k, v in limits.items() if v["limit"] == len(k))
    print(f"labels whose limit is the English length (no room to spare): {tight}")
    for f in sorted(I18N.glob("*.json")):
        if f.stem == "en":
            continue
        tr = {k: v for k, v in json.loads(f.read_text(encoding="utf-8")).items() if v}
        over = [k for k, v in limits.items() if k in tr and len(tr[k]) > v["limit"]]
        if tr:
            print(f"  {f.stem}: {len(tr)} translated, {sum(1 for k in limits if k in tr)} with a limit, {len(over)} over it")
    return 0


def check(a, keys):
    """Each language's labels in the English layout: a translation that doesn't fit fails,
    unless it is in the baseline (known, waiting for the translator)."""
    limits = json.loads(LIMITS.read_text(encoding="utf-8")) if LIMITS.exists() else {}
    baseline = json.loads(BASELINE.read_text(encoding="utf-8")) if BASELINE.exists() else {}
    annotate = os.environ.get("GITHUB_ACTIONS") == "true"
    new_baseline, bad = {}, 0
    langs = {}
    for f in sorted(I18N.glob("*.json")):
        trans = {k: v for k, v in json.loads(f.read_text(encoding="utf-8")).items() if v}
        if f.stem != "en" and trans:
            langs[f.stem] = trans
    checked_by = {lang: set() for lang in langs}
    failed_by = {lang: {} for lang in langs}
    for lang, name, r in sweep(a.url, a.size, keys, langs):
        if not r["label"]:
            continue        # a sentence: its box grows
        checked_by[lang].add(r["key"])
        if not r["fits"]:
            failed_by[lang].setdefault(r["key"], []).append(f"{name} {r['where']}")
    for lang, trans in langs.items():
        checked, failed = checked_by[lang], failed_by[lang]
        known = set(baseline.get(lang, []))
        new = sorted(set(failed) - known)
        fixed = sorted(k for k in known & checked if k not in failed)
        print(f"{lang}: {len(checked)} labels checked, {len(failed)} don't fit "
              f"({len(failed) - len(new)} known, {len(new)} new), {len(fixed)} known now fit")
        for k in new:
            lim = limits.get(k, {}).get("limit")
            msg = (f"{lang}: \"{trans[k]}\" (for \"{k}\") doesn't fit on {failed[k][0]}"
                   + (f"; at most {lim} characters" if lim else ""))
            print(("::error::" if annotate else "  NEW ") + msg)
        for k in fixed:
            msg = f"{lang}: \"{k}\" fits now; take it out of {BASELINE.relative_to(ROOT)}"
            print(("::warning::" if annotate else "  FIXED ") + msg)
        bad += len(new)
        if failed:
            new_baseline[lang] = sorted(failed)
    if a.write_baseline:
        BASELINE.write_text(json.dumps(new_baseline, indent=1, ensure_ascii=False) + "\n", encoding="utf-8")
        print(f"wrote {BASELINE.relative_to(ROOT)}")
        return 0
    if bad:
        print(f"\n{bad} translation(s) change the layout. Shorten them on Weblate (Docs/TRANSLATIONS.md).")
        return 1
    return 0


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--url", default="http://localhost:5174/")
    ap.add_argument("--size", default="1280x800")
    ap.add_argument("--out", default=str(LIMITS))
    ap.add_argument("--push", metavar="LIMITS_JSON", nargs="?", const=str(LIMITS))
    ap.add_argument("--check", action="store_true")
    ap.add_argument("--write-baseline", action="store_true")
    a = ap.parse_args()
    if a.push:
        return push(a.push)
    keys = list(json.loads((I18N / "en.json").read_text(encoding="utf-8")))
    return check(a, keys) if a.check or a.write_baseline else measure(a, keys)


if __name__ == "__main__":
    sys.exit(main())
