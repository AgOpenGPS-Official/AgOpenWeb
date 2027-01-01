// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0
//
// Satellite tiles, coverage, tool footprint, light bar and steer bar.

// ---- satellite tile underlay (drawing a boundary on the map) ----
// A slippy-map of keyless Bing aerial tiles drawn world-positioned under the field, so
// the existing pan/zoom frames it and the s2w tap primitive draws the boundary on it.
// Tiles are proxied through the host (/sattile/<quadkey>) to avoid CORS taint. Flat-earth
// E/N↔lat/lon around the field origin is sub-metre accurate at field scale (the saved
// imagery uses the host's precise LocalPlane); good enough to draw against.
const MPD_LAT = 111320; // metres per degree latitude (flat-earth)
function mpdLon() { return MPD_LAT * Math.cos(originLat * Math.PI / 180); }
function enToLon(e) { return originLon + e / mpdLon(); }
function enToLat(n) { return originLat + n / MPD_LAT; }
function lonToE(lon) { return (lon - originLon) * mpdLon(); }
function latToN(lat) { return (lat - originLat) * MPD_LAT; }
function lonToTileX(lon, z) { return Math.floor((lon + 180) / 360 * (1 << z)); }
function latToTileY(lat, z) {
  const r = lat * Math.PI / 180;
  return Math.floor((1 - Math.log(Math.tan(r) + 1 / Math.cos(r)) / Math.PI) / 2 * (1 << z));
}
function tileXToLon(x, z) { return x / (1 << z) * 360 - 180; }
function tileYToLat(y, z) {
  const n = Math.PI - 2 * Math.PI * y / (1 << z);
  return 180 / Math.PI * Math.atan(0.5 * (Math.exp(n) - Math.exp(-n)));
}
function tileQuadkey(x, y, z) {
  let qk = '';
  for (let i = z; i > 0; i--) {
    let d = 0; const m = 1 << (i - 1);
    if (x & m) d += 1;
    if (y & m) d += 2;
    qk += d;
  }
  return qk;
}
// Pick the Bing zoom whose ground resolution ≈ the screen resolution (1 tile px ≈ 1 css px).
function satZoom() {
  const z = Math.log2(156543.03392 * Math.cos(originLat * Math.PI / 180) * pxPerM);
  return Math.max(2, Math.min(20, Math.round(z)));
}
// Bing has no tiles past its coverage (rural areas often stop at z19 or below); the host
// answers 404 for those and the tile is drawn from its nearest ancestor instead. A failed
// fetch (502, no network) is asked again after SAT_RETRY_MS.
const SAT_FILL_LEVELS = 6, SAT_RETRY_MS = 15000;
const satTiles = new Map(); // "z/x/y" → { img, url, skImg, none, retryAt }
function loadSatTile(t, x, y, z) {
  const retry = () => { t.retryAt = performance.now() + SAT_RETRY_MS; };
  t.retryAt = 0;
  fetch('/sattile/' + tileQuadkey(x, y, z))
    .then(r => {
      if (r.status === 404) { t.none = true; return null; }
      if (!r.ok) throw new Error('HTTP ' + r.status);
      return r.blob();
    })
    .then(b => {
      if (!b) return;
      const im = new Image();
      im.onload = () => { t.img = im; };
      im.onerror = () => { URL.revokeObjectURL(im.src); retry(); };
      im.src = t.url = URL.createObjectURL(b);
    })
    .catch(retry);
}
function getSatTile(x, y, z) {
  const key = z + '/' + x + '/' + y;
  let t = satTiles.get(key);
  if (!t) {
    t = { img: null, url: null, skImg: null, none: false, retryAt: 0 };
    satTiles.set(key, t);
    loadSatTile(t, x, y, z);
    if (satTiles.size > 500) {
      const k = satTiles.keys().next().value, ev = satTiles.get(k);
      if (ev.skImg) ev.skImg.delete();
      if (ev.url) URL.revokeObjectURL(ev.url);
      satTiles.delete(k);
    }
  } else if (t.retryAt && performance.now() >= t.retryAt) loadSatTile(t, x, y, z);
  if (t.img && !t.skImg) {
    t.skImg = CK.MakeImageFromCanvasImageSource(t.img);
    URL.revokeObjectURL(t.url); t.url = null; t.img = null;
  }
  return t;
}
function drawSatTileSk(canvas, img, tx, ty, z) {
  const eW = lonToE(tileXToLon(tx, z)), eE = lonToE(tileXToLon(tx + 1, z));
  const nN = latToN(tileYToLat(ty, z)), nS = latToN(tileYToLat(ty + 1, z));
  drawImageWorldSk(canvas, img, eW, nS, eE, nN, CK.FilterMode.Linear);
}
function drawSatelliteSk(canvas) {
  if (!satEnabled || (!originLat && !originLon)) return;
  const z = satZoom();
  let halfW = (vw / 2) / pxPerM, halfH = (vh / 2) / pxPerM;
  halfW = Math.max(halfW, 50); halfH = Math.max(halfH, 50);
  if (mapRotation !== 0) { const d = Math.hypot(halfW, halfH); halfW = d; halfH = d; }
  // Visible E/N → lat/lon corners → tile range.
  const lonW = enToLon(camE - halfW), lonE = enToLon(camE + halfW);
  const latN = enToLat(camN + halfH), latS = enToLat(camN - halfH);
  const xMin = lonToTileX(lonW, z), xMax = lonToTileX(lonE, z);
  const yMin = latToTileY(latN, z), yMax = latToTileY(latS, z); // y grows southward
  if ((xMax - xMin) > 40 || (yMax - yMin) > 40 || xMax < xMin || yMax < yMin) return; // sanity
  // A tile not drawn yet shows its nearest loaded ancestor, each drawn once and under
  // the loaded tiles. Ancestors are only fetched for a tile Bing has none of; while a
  // tile loads, whatever is already cached stands in.
  const fill = new Map(), ready = [];
  for (let tx = xMin; tx <= xMax; tx++) for (let ty = yMin; ty <= yMax; ty++) {
    const t = getSatTile(tx, ty, z);
    if (t.skImg) { ready.push([t.skImg, tx, ty]); continue; }
    for (let up = 1; up <= SAT_FILL_LEVELS && z - up >= 1; up++) {
      const px = tx >> up, py = ty >> up, pz = z - up, key = pz + '/' + px + '/' + py;
      const p = t.none ? getSatTile(px, py, pz) : satTiles.get(key);
      if (p && p.skImg) { fill.set(key, [p.skImg, px, py, pz]); break; }
      if (t.none && !p.none) break; // still loading
    }
  }
  [...fill.values()].sort((a, b) => a[3] - b[3])
    .forEach(([img, px, py, pz]) => drawSatTileSk(canvas, img, px, py, pz));
  for (const [img, tx, ty] of ready) drawSatTileSk(canvas, img, tx, ty, z);
}
// Coverage offscreen → SkImage, re-snapshotted only when the cell grid changed
// (cov.dirty). The world blit uses Linear (bilinear) sampling, cut where half painted
// (drawCoverageSharpSk), so the cell-grid edge reads smooth and sharp instead of
// stair-stepped; see the blit call below for the mip-free rationale. The snapshot
// lives on the cov object so a new coverage-init naturally
// starts with a fresh (null) image.
// Fallback-path throttle (2D canvas → full re-upload): cap the expensive whole-texture
// rebuild at ~4 Hz. The GPU render-target path below has no such cost.
const COV_REBUILD_MS = 250;
// Build a fresh coverage grid for a CoverageInit. Primary: a persistent GPU render target (new
// cells drawn straight onto it, snapshotted via texture copy-on-write — no whole-texture
// re-upload). Fallback: an offscreen 2D canvas + throttled re-upload if the target can't be made.
function makeCovGrid(init) {
  const w = init.width, h = init.height;
  let surface = null;
  if (CK && grCtx) { try { surface = CK.MakeRenderTarget(grCtx, w, h); } catch (e) { surface = null; } }
  let canvas = null, cctx = null, covPaint = null;
  if (surface) {
    surface.getCanvas().clear(CK.TRANSPARENT);
    covPaint = makeCovPaint();
  } else {
    canvas = document.createElement('canvas'); canvas.width = w; canvas.height = h; cctx = canvas.getContext('2d');
  }
  return {
    cellSize: init.cellSize, originE: init.originE, originN: init.originN,
    width: w, height: h, surface, covPaint, pending: [],
    canvas, cctx, dirty: true, skImg: null, lastBuild: 0,
  };
}
function makeCovPaint() {
  const p = new CK.Paint(); p.setStyle(CK.PaintStyle.Fill); p.setAntiAlias(false);
  // Src (replace), not SrcOver: cells carry a coverage-fraction alpha (edge cells < 1), and a
  // cell is re-emitted with rising alpha as it fills — replace sets the exact value each time;
  // SrcOver would blend re-draws and creep edges toward opaque.
  p.setBlendMode(CK.BlendMode.Src);
  return p;
}
// A page that loads with a job open gets its coverage before CanvasKit is ready, so the grid
// is built on the 2D fallback and would stay there. Once the GPU context exists, copy it onto
// a render target (once) and carry on with the GPU path. Both paths flip y the same way
// (row 0 = highest northing), so the copy lines up as is.
function upgradeCovToGpu() {
  if (!cov || cov.surface || !cov.canvas || !CK || !grCtx) return;
  let surface = null;
  try { surface = CK.MakeRenderTarget(grCtx, cov.width, cov.height); } catch (e) { surface = null; }
  if (!surface) return; // bigger than a texture: stays on the 2D path
  const sk = surface.getCanvas();
  sk.clear(CK.TRANSPARENT);
  const img = CK.MakeImageFromCanvasImageSource(cov.canvas);
  if (img) { sk.drawImageOptions(img, 0, 0, CK.FilterMode.Nearest, CK.MipmapMode.None, null); img.delete(); }
  surface.flush();
  if (cov.skImg) cov.skImg.delete();
  cov.surface = surface; cov.covPaint = makeCovPaint();
  cov.canvas = null; cov.cctx = null; cov.skImg = null; cov.dirty = true;
}

// Re-anchor existing coverage into a grown grid (bounds expansion, SAME cell size). The old
// painted surface is copied into the new, larger surface at the integer cell offset between the
// grids — exact, because the host shifts the grid by a whole number of cells — accounting for the
// render y-flip (surface row 0 = highest northing). Not-yet-rasterized delta batches are shifted
// into the new coords too. Nothing is re-sent by the host; the newly-added ground is empty.
function reanchorCoverage(init) {
  const cs = init.cellSize;
  const oldCov = cov;
  const offX = Math.round((oldCov.originE - init.originE) / cs);
  const offY = Math.round((oldCov.originN - init.originN) / cs);
  const nc = makeCovGrid(init);
  const destX = offX;
  const destY = (nc.height - oldCov.height) - offY; // y-flip: old image sits (maxN growth) below the top

  if (oldCov.surface && nc.surface) {
    oldCov.surface.flush();
    const img = oldCov.surface.makeImageSnapshot();
    // Nearest + integer offset = exact pixel copy (no resample).
    nc.surface.getCanvas().drawImageOptions(img, destX, destY, CK.FilterMode.Nearest, CK.MipmapMode.None, null);
    img.delete();
    nc.surface.flush();
  } else if (oldCov.canvas && nc.canvas) {
    nc.cctx.drawImage(oldCov.canvas, destX, destY);
  }
  // else: render-target mode changed across the grow (rare) — old coverage isn't carried; deltas
  // repaint going forward and the next full reload/reconnect reseeds. No crash, no misplacement.
  nc.dirty = true;

  // Carry queued (not-yet-drained) delta batches, shifted into the new grid coords.
  for (const b of oldCov.pending) {
    const c = b.cells, st = b.stride || 3;
    for (let i = 0; i + st - 1 < c.length; i += st) { c[i] += offX; c[i + 1] += offY; }
    nc.pending.push(b);
  }

  if (oldCov.skImg) oldCov.skImg.delete();
  if (oldCov.surface) oldCov.surface.delete();
  if (oldCov.covPaint) oldCov.covPaint.delete();
  cov = nc;
}

function drawCoverageSk(canvas) {
  if (!cov) return;
  // Only rasterize batches that have aged past RENDER_DELAY, so coverage lands on the same
  // playback timeline as the render-delayed tool (see onCoverageCells). pending is FIFO in
  // arrival time, so the first not-yet-aged batch ends the drain.
  const cutoff = performance.now() - RENDER_DELAY;
  if (cov.surface) {
    // GPU render target: draw only the aged pending NEW cells onto it, then snapshot (a GPU
    // texture COW — cheap). No whole-texture upload, so no regular per-rebuild stutter.
    if (cov.pending.length && cov.pending[0].t <= cutoff) {
      // Let the last snapshot go first. While it is held, Skia keeps what it shows by copying the whole target
      // before the first cell is drawn (copy on write): on a big field's 0.1 m grid (3000 x 4000 cells, 48 MB) a
      // whole-image copy in every frame that paints, while the implement works.
      if (cov.skImg) { cov.skImg.delete(); cov.skImg = null; }
      const sk = cov.surface.getCanvas(), paint = cov.covPaint, H = cov.height;
      let lastRgb = -1, drained = 0, budget = COV_DRAIN_BUDGET;
      for (const batch of cov.pending) {
        if (batch.t > cutoff) break;
        const c = batch.cells, st = batch.stride || 3; // cells (x, y, argb) or runs (x, y, length, argb)
        let i = batch.off || 0; // resume a batch we ran out of budget on last frame
        for (; i + st - 1 < c.length && budget > 0; i += st) {
          const x = c[i], y = c[i + 1], len = st === 4 ? c[i + 2] : 1, v = c[i + st - 1] >>> 0; // (a<<24)|(r<<16)|(g<<8)|b
          if (v !== lastRgb) { paint.setColor(CK.Color((v >> 16) & 0xFF, (v >> 8) & 0xFF, v & 0xFF, ((v >>> 24) & 0xFF) / 255)); lastRgb = v;
            // The outline takes the colour of the cells along it (part painted), not the darker
            // shade of ground painted twice inside it (#1067).
            if ((v >>> 24) < 255) covEdgeRgb = v & 0xFFFFFF; }
          sk.drawRect(CK.XYWHRect(x, H - 1 - y, len, 1), paint); // flip: high northing at top
          covCells += len; budget--;
        }
        if (i + st - 1 < c.length) { batch.off = i; break; } // budget hit mid-batch; finish next frame
        drained++;
      }
      cov.pending.splice(0, drained);
      cov.surface.flush();
      cov.dirty = true;
    }
    if (cov.dirty || !cov.skImg) {
      if (cov.skImg) cov.skImg.delete();
      cov.skImg = cov.surface.makeImageSnapshot();
      cov.dirty = false;
    }
  } else {
    const nowMs = performance.now();
    // 2D fallback: drain aged batches into the offscreen canvas (same RENDER_DELAY gate).
    if (cov.pending.length && cov.pending[0].t <= cutoff) {
      const H = cov.height, cctx = cov.cctx;
      let lastRgb = -1, drained = 0, budget = COV_DRAIN_BUDGET;
      for (const batch of cov.pending) {
        if (batch.t > cutoff) break;
        const c = batch.cells, st = batch.stride || 3; // cells (x, y, argb) or runs (x, y, length, argb)
        let i = batch.off || 0; // resume a batch we ran out of budget on last frame
        for (; i + st - 1 < c.length && budget > 0; i += st) {
          const x = c[i], y = c[i + 1], len = st === 4 ? c[i + 2] : 1, v = c[i + st - 1] >>> 0; // (a<<24)|(r<<16)|(g<<8)|b
          if (v !== lastRgb) {
            cctx.fillStyle = 'rgba(' + ((v >> 16) & 0xFF) + ',' + ((v >> 8) & 0xFF) + ',' + (v & 0xFF) + ',' + (((v >>> 24) & 0xFF) / 255) + ')';
            lastRgb = v;
          }
          // clear+fill = replace (the 2D analogue of BlendMode.Src) so re-emitted edge
          // cells set their exact alpha instead of blending toward opaque.
          cctx.clearRect(x, H - 1 - y, len, 1);
          cctx.fillRect(x, H - 1 - y, len, 1); // flip: high northing at offscreen top
          covCells += len; budget--;
        }
        if (i + st - 1 < c.length) { batch.off = i; break; } // budget hit mid-batch; finish next frame
        drained++;
      }
      cov.pending.splice(0, drained);
      cov.dirty = true;
    }
    if (!cov.skImg || (cov.dirty && nowMs - (cov.lastBuild || 0) >= COV_REBUILD_MS)) {
      if (cov.skImg) cov.skImg.delete();
      cov.skImg = CK.MakeImageFromCanvasImageSource(cov.canvas);
      cov.dirty = false;
      cov.lastBuild = nowMs;
    }
  }
  if (!cov.skImg) return;
  const cs = cov.cellSize;
  const minE = cov.originE, minN = cov.originN;
  const maxE = cov.originE + cov.width * cs, maxN = cov.originN + cov.height * cs;
  // The clip is the painted cells' only: what is drawn after them (the tractor, the implement, the lines)
  // was cut out along every live edge while it stayed on (#1209). Saved here, it goes with the restore.
  const saves = canvas.save();
  try {
    clipOutsideCoverageEdges(canvas);
    if (drawCoverageSharpSk(canvas, minE, minN, maxE, maxN)) return;
    // A screen that draws on the CPU, or no shader: bilinear (Linear), mip-free: smooths the
    // cell-grid stair-step at the worked-area edge without the per-update mip-regen cost. The
    // surface is cleared to premultiplied TRANSPARENT, so the boundary fades cleanly to
    // transparent (no dark fringe).
    drawImageWorldSk(canvas, cov.skImg, minE, minN, maxE, maxN, CK.FilterMode.Linear, CK.MipmapMode.None);
  } finally {
    canvas.restoreToCount(saves); // the clip goes with it
  }
}

// ---- The painted cells cut off past a live pass's edge (#1162) ----
// A cell the implement painted in part holds that share, and the sharp cut (or the bilinear fade) puts
// the painted area's edge where that share, smoothed between cell centres, is a half. Along a pass at an
// angle to the cells that wanders up to most of a cell past the swept edge: a bump every metre or two
// beside the implement, which the edge band, lying inside the edge, does not cover. Each edge line comes
// with the unworked side on its left (CoverageMapService.EmitPerimeterSide), so the cells are clipped off
// a strip there, from EDGE_CLIP_IN inside the swept edge (under the band's solid middle) to a cell and
// EDGE_CLIP_OUT past it, and the band draws the edge. The strip is a path in field metres, clipped through
// the ground's projection as the cells are drawn. Seen from above it is made again only when the lines or
// the cell size change (the lines come about twice a second). Tilted, a point behind the near plane
// projects to a flipped place and would turn the clip inside out, so the strips are cut at the plane as the
// band's lines are (drawCoverageEdgeSk), and made again every frame. The clip is not anti-aliased: where it
// starts the band lies over it, and where it ends nothing is painted.
const EDGE_CLIP_IN = 0.05, EDGE_CLIP_OUT = 0.1; // metres
let _edgeClip = null, _edgeClipLines = null, _edgeClipCell = 0;
// The strips' path; near: the least depth (w) a strip's point may have, or 0 seen from above (no cut).
function makeCoverageEdgeClip(near) {
  const d0 = EDGE_HALF - EDGE_CLIP_IN, d1 = EDGE_HALF + cov.cellSize + EDGE_CLIP_OUT; // from the line, leftwards
  // A strip's corner is at most d1 from its line on the ground (a bend's wedge too), so its depth is at most
  // d1 * SLANT under the line's: the line is cut that much in front of the plane.
  const M = perspM, m12 = M[12], m13 = M[13], m15 = M[15];
  const lineNear = near ? near + d1 * Math.hypot(m12, m13) : 0;
  const depth = (e, n) => m12 * (e - camE) + m13 * (n - camN) + m15;
  const cmds = [];
  let quads = 0;
  // One quad, always counter-clockwise, so where the strips overlap the winding rule keeps them filled.
  const quad = (ax, ay, bx, by, cx, cy, dx, dy) => {
    const twice = (bx - ax) * (cy - ay) - (cx - ax) * (by - ay) + (cx - ax) * (dy - ay) - (dx - ax) * (cy - ay);
    if (!(Math.abs(twice) > 1e-12)) return;
    const L = CK.LINE_VERB;
    if (twice > 0) cmds.push(CK.MOVE_VERB, ax, ay, L, bx, by, L, cx, cy, L, dx, dy, CK.CLOSE_VERB);
    else cmds.push(CK.MOVE_VERB, ax, ay, L, dx, dy, L, cx, cy, L, bx, by, CK.CLOSE_VERB);
    quads++;
  };
  for (const pl of coverageEdges) {
    let pnx = NaN, pny = NaN; // the left of the step before, while the strip goes on unbroken
    for (let i = 0; i + 1 < pl.length; i++) {
      let ae = pl[i].e, an = pl[i].n, be = pl[i + 1].e, bn = pl[i + 1].n;
      const sx = be - ae, sy = bn - an, l = Math.hypot(sx, sy);
      if (!(l > 1e-6)) continue;
      let whole = true;
      if (near) {
        const wa = depth(ae, an), wb = depth(be, bn);
        if (!(wa >= lineNear) && !(wb >= lineNear)) { pnx = NaN; continue; } // behind the plane
        if (!(wa >= lineNear)) { const t = (lineNear - wa) / (wb - wa); ae += sx * t; an += sy * t; pnx = NaN; }
        else if (!(wb >= lineNear)) { const t = (lineNear - wa) / (wb - wa); be = ae + sx * t; bn = an + sy * t; whole = false; }
      }
      const nx = -sy / l, ny = sx / l; // the left of the step: the unworked side
      quad(ae + nx * d0, an + ny * d0, be + nx * d0, bn + ny * d0, be + nx * d1, bn + ny * d1, ae + nx * d1, an + ny * d1);
      // At a bend the two steps' strips leave a wedge on the outer side: filled by one more quad.
      if (pnx === pnx) quad(ae + pnx * d0, an + pny * d0, ae + nx * d0, an + ny * d0, ae + nx * d1, an + ny * d1, ae + pnx * d1, an + pny * d1);
      if (whole) { pnx = nx; pny = ny; } else pnx = NaN;
    }
  }
  if (!quads) return null;
  const path = CK.Path.MakeFromCmds(cmds);
  if (path) path.setFillType(CK.FillType.Winding);
  return path || null;
}
// The clip, set on the canvas in field metres through the ground's projection (perspM, the camera taken
// off), and the canvas's matrix put back as it was after it; the caller's restore takes the clip off.
function clipOutsideCoverageEdges(canvas) {
  if (EDGE_OFF || !perspM || !perspMInv || !coverageEdges || !coverageEdges.length) return;
  const M = perspM, flat = Math.abs(M[12]) + Math.abs(M[13]) <= 1e-9 * Math.abs(M[15]);
  let clip, once = null;
  if (flat) {
    if (_edgeClipLines !== coverageEdges || _edgeClipCell !== cov.cellSize) {
      if (_edgeClip) _edgeClip.delete();
      _edgeClip = makeCoverageEdgeClip(0);
      _edgeClipLines = coverageEdges; _edgeClipCell = cov.cellSize;
    }
    clip = _edgeClip;
  } else {
    clip = once = makeCoverageEdgeClip(1); // the band's near plane: a metre in front of the camera
  }
  if (!clip) return;
  try {
    canvas.concat(perspM);
    canvas.concat([1, 0, -camE, 0, 1, -camN, 0, 0, 1]);
    canvas.clipPath(clip, CK.ClipOp.Difference, false);
    canvas.concat([1, 0, camE, 0, 1, camN, 0, 0, 1]);
    canvas.concat(perspMInv);
  } finally {
    if (once) once.delete();
  }
}

// ---- A sharp edge on the painted area ----
// Each cell of the coverage image holds the share of it painted as its alpha (an edge cell under 1,
// CoverageMapService.GetDisplayCellAlpha255), and drawn with bilinear sampling the painted area faded
// out over one to two cells along every edge. The cell grows with the field (0.2 m and more past
// 25 ha, more again on a tablet's quality), so on a big field every side of a pass had a blurred band
// about half a metre wide (a tester's seed drill in the simulator, 1 Dec 2026). The crisp stroke
// (drawCoverageEdgeSk) covers only the band's inner half, and only in a job painted since it opened.
// The painted area is now cut where the ground is half painted (COV_HALF), smoothed over about one
// screen pixel, so the edge is sharp wherever the cells fall, in a job opened again too. A screen
// that draws on the CPU keeps the fade: a shader over the whole painted area costs it frames.
const COV_HALF = 0.5 / 0.75; // the alpha of a cell half painted (a cell 75 % painted is drawn whole)
// Half the width of the cut, in alpha: about one device pixel at this zoom (the alpha changes by up
// to one a cell), no wider than COV_HALF is from 1, so a whole cell stays whole; zoomed out, a cell
// under a pixel, it is that.
function covEdgeSoftness() {
  const pxPerCell = cov.cellSize * pxPerM * dpr;
  return Math.min(1 - COV_HALF, Math.max(0.005, 0.5 / Math.max(pxPerCell, 1e-6)));
}
// cov is the coverage image (premultiplied, sampled bilinearly); its alpha is cut at COV_HALF,
// `soft` either side, and its colour kept.
const COV_SHARP_SKSL = `
uniform shader cov;
uniform float soft;
half4 main(float2 p) {
  half4 c = cov.eval(p);
  if (c.a <= 0.0) { return half4(0.0); }
  half s = half(soft);
  half a = smoothstep(half(${COV_HALF}) - s, half(${COV_HALF}) + s, c.a);
  return half4(c.rgb / c.a * a, a);
}`;
let covSharpFx, covSharpPaint = null, covSharpFailed = false;
// The shader, made once (null when this CanvasKit can't make it: the painted area is then drawn as before).
function covSharpEffect() {
  if (covSharpFx === undefined) {
    try { covSharpFx = CK.RuntimeEffect.Make(COV_SHARP_SKSL); } catch (e) { covSharpFx = null; }
    if (!covSharpFx) console.warn('painted area: no shader for the sharp edge, drawn as before');
  }
  return covSharpFx;
}
// The painted area cut sharp. False when the screen draws on the CPU, the shader is not there, or
// making or drawing it fails this frame: then the image is drawn with bilinear sampling, as before.
function drawCoverageSharpSk(canvas, minE, minN, maxE, maxN) {
  if (drawnByCpu() || !covSharpEffect()) return false;
  const img = cov.skImg, w = img.width(), h = img.height();
  if (!covSharpPaint) { covSharpPaint = new CK.Paint(); covSharpPaint.setAntiAlias(false); }
  // The canvas, the paint and the shaders are put back whatever happens: a throw that left this
  // draw would end the frame with renderSkia's own save still on the canvas, and skFrame draws the
  // next frame on the same canvas; a shader not deleted stays in CanvasKit's memory.
  const saves = canvas.getSaveCount();
  let covSh = null, sh = null;
  try {
    covSh = img.makeShaderOptions(CK.TileMode.Decal, CK.TileMode.Decal, CK.FilterMode.Linear, CK.MipmapMode.None);
    sh = covSh && covSharpFx.makeShaderWithChildren([covEdgeSoftness()], [covSh]);
    if (!sh) return false; // no shader this frame: a paint without one would fill the whole image
    covSharpPaint.setShader(sh);
    canvas.save();
    canvas.concat(perspM);
    // Image px to camera-relative world, as drawImageWorldSk.
    canvas.concat([(maxE - minE) / w, 0, minE - camE, 0, -(maxN - minN) / h, maxN - camN, 0, 0, 1]);
    canvas.drawRect(CK.LTRBRect(0, 0, w, h), covSharpPaint);
    return true;
  } catch (e) {
    if (!covSharpFailed) {
      covSharpFailed = true; // said once: a failure that stays would say it every frame
      console.warn('painted area: the sharp edge failed, drawn as before: ' + (e && e.message || e));
    }
    return false;
  } finally {
    canvas.restoreToCount(saves);
    covSharpPaint.setShader(null);
    if (sh) sh.delete();
    if (covSh) covSh.delete();
  }
}

// Crisp worked-area edge — the server-fed vector perimeter (only segments that don't adjoin
// another pass), drawn in the coverage colour over the raster so the soft alpha-AA feather
// is replaced by a sharp boundary. Bounded by perimeter length. Width 0.6 m on the ground (covers
// the feather): the host sends the line 0.3 m inside the swept edge (EDGE_STROKE_WIDTH in
// CoverageMapService), so the band ends at the edge of the tool, and its ends are square so it
// doesn't run past the ends of a pass either (#325). Lines are cut at the near plane (see below).
// Reloaded fields have no perimeter: the painted area's own cut (drawCoverageSharpSk) keeps their
// edge sharp, a CPU screen's feathers.
// One triangle mesh, not a stroke per line: Skia strokes an anti-aliased path through a CPU mask
// the size of its box on the screen, every frame, and the edge of a job painted live grows with
// the job (both sides of every pass with rows skipped, every gap where sections were off), so
// each line across the view cost a mask of the whole screen. The 0.6 m are laid on the ground on
// each side of the line (mitred at a gentle bend, rounded at a sharp one, as the stroke's round
// join), each point taken to the screen through the ground's projection (perspM), so the band is
// 0.6 m on the ground tilted too, as the stroke drawn in metres was. Both sides fade out over
// EDGE_FEATHER device pixels by the vertices' alpha, as anti-aliasing does, and so do a run's two
// square ends (a row of four faded vertices beyond the true end, as the stroke's anti-aliased butt
// end). The GPU draws it in one call with no mask, and a line off the screen costs its points'
// projection only. Seen from above the band is never under a pixel wide, as the stroke was.
const EDGE_HALF = 0.3;          // metres each side of the line (the band is 0.6 m)
const EDGE_REACH = EDGE_HALF * 1.04; // the furthest a side is from its line on the ground (a mitre is 3.5 % longer at most)
const EDGE_FEATHER = 1;         // device pixels the band's sides and ends fade over
const EDGE_MESH_POINTS = 16000; // rows a mesh holds: 4 vertices each, under 16-bit indices
const EDGE_SOLID = 0xFFFFFFFF, EDGE_CLEAR = 0x00FFFFFF;
const _edgePos = new Float32Array(EDGE_MESH_POINTS * 8), _edgeCol = new Uint32Array(EDGE_MESH_POINTS * 4);
const _edgeIdx = new Uint16Array((EDGE_MESH_POINTS - 1) * 18);
let _edgeRun = new Float64Array(2048); // one run of a line in front of the camera: e, n pairs
function drawCoverageEdgeSk(canvas) {
  if (EDGE_OFF || !coverageEdges || !coverageEdges.length) return;
  const p = SKP.covEdge || (SKP.covEdge = new CK.Paint());
  const c = covEdgeRgb, M = perspM;
  // The vertices' colours (white, faded at the sides) are modulated by the paint's shader: the coverage colour.
  const sh = CK.Shader.MakeColor(CK.Color((c >> 16) & 0xFF, (c >> 8) & 0xFF, c & 0xFF, 1), CK.ColorSpace.SRGB);
  p.setShader(sh);
  const m0 = M[0], m1 = M[1], m3 = M[3], m4 = M[4], m5 = M[5], m7 = M[7], m12 = M[12], m13 = M[13], m15 = M[15];
  // Near-plane gate: a point at/behind the near plane (homogeneous w < NEAR) projects to a huge/flipped place, so
  // each run in front is drawn on its own, a segment that crosses the plane cut where it crosses. Tilted, NEAR is the
  // near plane (w = 1, a metre in front of the camera: w is the depth in metres, and a metre along the ground changes
  // it by the sine of the tilt, SLANT, at most). A side is EDGE_REACH from its line on the ground, so its w is at most
  // EDGE_REACH * SLANT under the line's: the line is cut that much in front of the plane (LINE_NEAR) and both sides
  // stay in front of it too. Where the cut is, the ground is far off the screen: the screen's lowest edge is some
  // tens of metres deep.
  const flat = Math.abs(m12) + Math.abs(m13) <= 1e-9 * Math.abs(m15);
  const NEAR = flat ? 0.02 : 1;
  const SLANT = Math.hypot(m12, m13), LINE_NEAR = NEAR + EDGE_REACH * SLANT;
  const fade = EDGE_FEATHER / dpr / 2;  // CSS px each way of a side's true place
  const MIN_HALF = 0.5;                 // CSS px: the band never under a pixel wide
  const EDGE_SLACK = MIN_HALF + 2 * fade + 1; // CSS px a vertex goes past its side's place, at most, and one to spare
  let n = 0, ni = 0;                    // rows and indices in the mesh being built
  const flush = () => {
    if (ni) {
      const pos = _edgePos.subarray(0, n * 8);
      const verts = CK.MakeVertices(CK.VertexMode.Triangles, pos, pos, _edgeCol.subarray(0, n * 4), _edgeIdx.subarray(0, ni), false);
      try { canvas.drawVertices(verts, CK.BlendMode.Modulate, p); } finally { verts.delete(); } // a throw never keeps it
    }
    n = 0; ni = 0;
  };
  // A row's colours across the band: faded, solid, solid, faded (an end's row: all four faded).
  const rowCol = (r, inner) => {
    const v = r * 4;
    _edgeCol[v] = EDGE_CLEAR; _edgeCol[v + 1] = inner; _edgeCol[v + 2] = inner; _edgeCol[v + 3] = EDGE_CLEAR;
  };
  // Row a joined to row b by three bands (left fade, middle, right fade), two triangles each.
  const join = (a, b) => {
    a *= 4; b *= 4;
    for (let band = 0; band < 3; band++) {
      _edgeIdx[ni++] = a + band; _edgeIdx[ni++] = a + band + 1; _edgeIdx[ni++] = b + band;
      _edgeIdx[ni++] = a + band + 1; _edgeIdx[ni++] = b + band + 1; _edgeIdx[ni++] = b + band;
    }
  };
  // One place of a run into the mesh: its four vertices across the band, the band's side (ox, oy) metres out on the
  // ground from the centre (ce, cn camera-relative, on the screen at cx, cy) and the other side as far the other way,
  // each moved by half the feather out (faded) and in (solid) along the line from the centre to it on the screen;
  // joined to the place before. A row is always kept free for a run's end (endRow).
  const put = (ce, cn, cx, cy, ox, oy, joined) => {
    if (n + 2 > EDGE_MESH_POINTS) { // full: the run goes on in the next mesh from the last place again
      const k = (n - 1) * 8, last = joined ? _edgePos.slice(k, k + 8) : null;
      flush();
      if (last) { _edgePos.set(last, 0); rowCol(0, EDGE_SOLID); n = 1; }
    }
    let le = ce + ox, ln = cn + oy, lw = m12 * le + m13 * ln + m15;
    let lx = (m0 * le + m1 * ln + m3) / lw - cx, ly = (m4 * le + m5 * ln + m7) / lw - cy;
    le = ce - ox; ln = cn - oy; lw = m12 * le + m13 * ln + m15;
    let rx = (m0 * le + m1 * ln + m3) / lw - cx, ry = (m4 * le + m5 * ln + m7) / lw - cy;
    let ll = Math.hypot(lx, ly), rl = Math.hypot(rx, ry);
    if (!(ll > 1e-9) || !(rl > 1e-9)) { lx = -1; ly = 0; rx = 1; ry = 0; ll = rl = 1e-9; }
    const lh = Math.max(ll, MIN_HALF), rh = Math.max(rl, MIN_HALF);
    const lo = (lh + fade) / ll, li = Math.max(0, lh - fade) / ll, ri = Math.max(0, rh - fade) / rl, ro = (rh + fade) / rl;
    const k = n * 8;
    _edgePos[k] = cx + lx * lo; _edgePos[k + 1] = cy + ly * lo;
    _edgePos[k + 2] = cx + lx * li; _edgePos[k + 3] = cy + ly * li;
    _edgePos[k + 4] = cx + rx * ri; _edgePos[k + 5] = cy + ry * ri;
    _edgePos[k + 6] = cx + rx * ro; _edgePos[k + 7] = cy + ry * ro;
    rowCol(n, EDGE_SOLID);
    if (joined && n > 0) join(n - 1, n);
    n++;
  };
  // A run's end, faded across its true place as the sides are: the end's row (the last one put, or the first, row
  // n - 1) moved back along the run by half the feather (by half the run's first or last step on the screen if that is
  // less), and a row of four faded vertices half the feather beyond the true end. (ux, uy) is the run's way at that
  // end on the screen, out of the run; len its step there. At the start the faded row goes before the first row.
  const endRow = (ux, uy, len, atStart) => {
    const r = n - 1, k = r * 8, s = Math.min(fade, len / 2);
    for (let j = 0; j < 8; j += 2) {
      const x = _edgePos[k + j], y = _edgePos[k + j + 1];
      if (atStart) { _edgePos[k + 8 + j] = x - ux * s; _edgePos[k + 9 + j] = y - uy * s; _edgePos[k + j] = x + ux * fade; _edgePos[k + j + 1] = y + uy * fade; }
      else { _edgePos[k + j] = x - ux * s; _edgePos[k + j + 1] = y - uy * s; _edgePos[k + 8 + j] = x + ux * fade; _edgePos[k + 9 + j] = y + uy * fade; }
    }
    if (atStart) { rowCol(r, EDGE_CLEAR); rowCol(r + 1, EDGE_SOLID); } else rowCol(r + 1, EDGE_CLEAR);
    join(r, r + 1); n++;
  };
  // A run of points in front of the camera into the mesh, unless it is wholly off the screen on one side. At each
  // point the side is 0.3 m out on the ground along the normals of the segments either side: a gentle bend is
  // mitred (under 30 degrees, the miter at most 3.5 % longer), a sharper one is rounded as the stroke's round join
  // was, the side swung from one segment's normal to the other's in steps of 30 degrees at most, so the band never
  // reaches further than 0.3 m from its line.
  const run = (rs, rc) => {
    if (rc < 2) return;
    // Off the screen when every vertex is, each point's band taken where it really goes on the screen: a side
    // (ox, oy) out on the ground moves the point by ((m0 - x m12) ox + (m1 - x m13) oy) / w' across the screen (and
    // likewise down), w' the side's own w, so by at most EDGE_REACH (|m0 - x m12| + |m1 - x m13|) / (w - EDGE_REACH
    // SLANT); near the camera the band is wider, and is still seen when it reaches the screen.
    let allL = true, allR = true, allT = true, allB = true;
    for (let i = 0; i < rc; i++) {
      const e = rs[i * 2] - camE, nn = rs[i * 2 + 1] - camN, w = m12 * e + m13 * nn + m15;
      const x = (m0 * e + m1 * nn + m3) / w, y = (m4 * e + m5 * nn + m7) / w, d = EDGE_REACH / (w - EDGE_REACH * SLANT);
      const rx = d * (Math.abs(m0 - x * m12) + Math.abs(m1 - x * m13)) + EDGE_SLACK;
      const ry = d * (Math.abs(m4 - y * m12) + Math.abs(m5 - y * m13)) + EDGE_SLACK;
      if (x + rx >= 0) allL = false; if (x - rx <= vw) allR = false; if (y + ry >= 0) allT = false; if (y - ry <= vh) allB = false;
      if (!allL && !allR && !allT && !allB) break;
    }
    if (allL || allR || allT || allB) return;
    let pnx = NaN, pny = NaN, joined = false; // the normal of the segment before (NaN: none yet)
    let hx = NaN, hy = NaN, bx = NaN, by = NaN; // the last centre on the screen, and the one before it
    for (let i = 0; i < rc; i++) {
      const e0 = rs[i * 2], n0 = rs[i * 2 + 1];
      let qnx = NaN, qny = NaN;               // the normal of the segment after
      if (i < rc - 1) {
        const dx = rs[i * 2 + 2] - e0, dy = rs[i * 2 + 3] - n0, l = Math.hypot(dx, dy);
        if (l > 1e-6) { qnx = -dy / l; qny = dx / l; } else { qnx = pnx; qny = pny; } // a repeated point: as before
      }
      if (pnx !== pnx) { pnx = qnx; pny = qny; }  // the first point (or after repeats): its own segment's
      if (qnx !== qnx) { qnx = pnx; qny = pny; }  // the last point: the segment before's
      if (pnx !== pnx) continue;                  // no segment of any length yet
      const ce = e0 - camE, cn = n0 - camN;
      const cw = m12 * ce + m13 * cn + m15, cx = (m0 * ce + m1 * cn + m3) / cw, cy = (m4 * ce + m5 * cn + m7) / cw;
      if (!(Math.abs(cx - hx) + Math.abs(cy - hy) < 1e-3)) { bx = hx; by = hy; hx = cx; hy = cy; }
      const dot = pnx * qnx + pny * qny;
      if (dot >= 0.866) { // mitred: the sum of the two normals, scaled to reach 0.3 m from both
        const sx = pnx + qnx, sy = pny + qny, f = 2 * EDGE_HALF / (sx * sx + sy * sy);
        put(ce, cn, cx, cy, sx * f, sy * f, joined);
      } else {            // rounded
        const cross = pnx * qny - pny * qnx, th = Math.atan2(cross, dot) || Math.PI;
        const steps = Math.ceil(Math.abs(th) / (Math.PI / 6));
        for (let s = 0; s <= steps; s++) {
          const t = th * s / steps, cs = Math.cos(t), sn = Math.sin(t);
          put(ce, cn, cx, cy, (pnx * cs - pny * sn) * EDGE_HALF, (pnx * sn + pny * cs) * EDGE_HALF, joined || s > 0);
        }
      }
      if (!joined) { // the run's first place (a segment of some length follows it): its end faded, out of the run
        const ne = rs[i * 2 + 2] - camE, nn = rs[i * 2 + 3] - camN, nw = m12 * ne + m13 * nn + m15;
        const ux = cx - (m0 * ne + m1 * nn + m3) / nw, uy = cy - (m4 * ne + m5 * nn + m7) / nw, len = Math.hypot(ux, uy);
        if (len > 1e-6) endRow(ux / len, uy / len, len, true);
      }
      joined = true;
      pnx = qnx; pny = qny;
    }
    if (joined && bx === bx) { // the run's last place: its end faded, on along the run
      const ux = hx - bx, uy = hy - by, len = Math.hypot(ux, uy);
      endRow(ux / len, uy / len, len, false);
    }
  };
  try {
    for (const pl of coverageEdges) {
      if (pl.length < 2) continue;
      if (_edgeRun.length < pl.length * 2 + 4) _edgeRun = new Float64Array(pl.length * 4 + 4);
      const rs = _edgeRun;
      let rc = 0, prev = null, wPrev = 0;
      for (let i = 0; i < pl.length; i++) {
        const q = pl[i], w = pw(q.e, q.n);
        if (!(w >= LINE_NEAR)) { // behind the near plane: end the run where the segment crosses it
          if (rc) { const t = (LINE_NEAR - wPrev) / (w - wPrev); rs[rc * 2] = prev.e + (q.e - prev.e) * t; rs[rc * 2 + 1] = prev.n + (q.n - prev.n) * t; rc++; }
          run(rs, rc); rc = 0;
        } else {
          if (!rc && prev && wPrev < LINE_NEAR) { const t = (LINE_NEAR - wPrev) / (w - wPrev); rs[0] = prev.e + (q.e - prev.e) * t; rs[1] = prev.n + (q.n - prev.n) * t; rc = 1; }
          rs[rc * 2] = q.e; rs[rc * 2 + 1] = q.n; rc++;
        }
        prev = q; wPrev = w;
      }
      run(rs, rc);
    }
    flush();
  } finally {
    p.setShader(null); sh.delete();
  }
}
// Direction markers (#1304): a triangle now and then on each painted strip (a run of sections painting side by side) that points the way it was
// driven, as AgOpenGPS draws them: its base across the strip's middle (from 37 % to 63 % of the width), one and a
// half times as long as the base is wide, the base the opposite of the strip's colour and see-through, the tip
// near white. All the marks on the screen are one triangle mesh with a colour at each corner, drawn in one call:
// a path of them would be filled through a mask the size of the screen (see the edge above), and a mesh has
// no anti-aliasing of its own, so each mark's sides are faded over a pixel in the mesh itself. A mark under
// MARK_MIN_PX across on the screen is left out (zoomed far out, a narrow section's would be a speck each).
const MARK_HALF_BASE = 0.13, MARK_LONG = 0.39; // of the strip's width: half the base, and base to tip
const MARK_MIN_PX = 2;         // CSS px across the base
const MARK_TIP = 0xFFD9D9FF;   // 0.85, 0.85, 1
const MARK_FEATHER = 1;        // device pixels a mark's sides fade over
const MARK_MESH = 8192;        // marks a mesh holds: 6 vertices each, under 16-bit indices
const _markPos = new Float32Array(MARK_MESH * 12), _markCol = new Uint32Array(MARK_MESH * 6);
const _markIdx = new Uint16Array(MARK_MESH * 21);
function drawDirectionMarksSk(canvas) {
  const disp = config && config.display;
  if (!disp || !disp.directionMarkersVisible || !dirMarks.length || !perspM) return;
  const p = SKP.dirMark || (SKP.dirMark = new CK.Paint());
  const M = perspM, m0 = M[0], m1 = M[1], m3 = M[3], m4 = M[4], m5 = M[5], m7 = M[7], m12 = M[12], m13 = M[13], m15 = M[15];
  // A corner at or behind the near plane projects to a huge or flipped place: such a mark is left out (it is
  // off the screen: the screen's lowest edge is tens of metres deep). From above w is 1 everywhere.
  const NEAR = Math.abs(m12) + Math.abs(m13) <= 1e-9 * Math.abs(m15) ? 0.02 : 1;
  const fade = MARK_FEATHER / dpr / 2; // CSS px each way of a side's true place
  let n = 0;
  const flush = () => {
    if (!n) return;
    // No shader: the corners' own colours, whatever the paint's.
    const verts = CK.MakeVertices(CK.VertexMode.Triangles, _markPos.subarray(0, n * 12), null, _markCol.subarray(0, n * 6),
      _markIdx.subarray(0, n * 21), false);
    try { canvas.drawVertices(verts, CK.BlendMode.Dst, p); } finally { verts.delete(); }
    n = 0;
  };
  for (let k = 0; k < dirMarks.length; k += 6) {
    const e = dirMarks[k] - camE, nn = dirMarks[k + 1] - camN, s = dirMarks[k + 2], c = dirMarks[k + 3];
    const hb = dirMarks[k + 4] * MARK_HALF_BASE, lg = dirMarks[k + 4] * MARK_LONG;
    // The base's left and right ends (the way driven is (s, c), its right (c, -s)) and the tip.
    const le = e - c * hb, ln = nn + s * hb, re = e + c * hb, rn = nn - s * hb, te = e + s * lg, tn = nn + c * lg;
    const lw = m12 * le + m13 * ln + m15, rw = m12 * re + m13 * rn + m15, tw = m12 * te + m13 * tn + m15;
    if (!(lw >= NEAR && rw >= NEAR && tw >= NEAR)) continue;
    const lx = (m0 * le + m1 * ln + m3) / lw, ly = (m4 * le + m5 * ln + m7) / lw;
    const rx = (m0 * re + m1 * rn + m3) / rw, ry = (m4 * re + m5 * rn + m7) / rw;
    const base = Math.hypot(rx - lx, ry - ly);
    if (base < MARK_MIN_PX) continue;
    const tx = (m0 * te + m1 * tn + m3) / tw, ty = (m4 * te + m5 * tn + m7) / tw;
    if (Math.max(lx, rx, tx) < 0 || Math.min(lx, rx, tx) > vw || Math.max(ly, ry, ty) < 0 || Math.min(ly, ry, ty) > vh) continue;
    if (n === MARK_MESH) flush();
    // The sides faded across their true place, or a mark's edge jumps a whole pixel as the map moves and the
    // marks shimmer: the triangle half the feather smaller in its own colours, and one half the feather larger
    // in the same colours see-through, joined by a band along each side. A triangle is made smaller by d on
    // every side by pulling its corners towards the centre of its inscribed circle (radius r) by d / r.
    const sl = Math.hypot(tx - rx, ty - ry), sr = Math.hypot(tx - lx, ty - ly), sum = base + sl + sr; // sides opposite l, r, tip
    const ix = (sl * lx + sr * rx + base * tx) / sum, iy = (sl * ly + sr * ry + base * ty) / sum;
    const r = Math.abs((rx - lx) * (ty - ly) - (tx - lx) * (ry - ly)) / sum;
    if (!(r > 1e-6)) continue;
    const fi = Math.max(0, 1 - fade / r), fo = 1 + fade / r;
    const v = n * 12, col = n * 6, baseCol = dirMarks[k + 5];
    _markPos[v] = ix + (lx - ix) * fi; _markPos[v + 1] = iy + (ly - iy) * fi;
    _markPos[v + 2] = ix + (rx - ix) * fi; _markPos[v + 3] = iy + (ry - iy) * fi;
    _markPos[v + 4] = ix + (tx - ix) * fi; _markPos[v + 5] = iy + (ty - iy) * fi;
    _markPos[v + 6] = ix + (lx - ix) * fo; _markPos[v + 7] = iy + (ly - iy) * fo;
    _markPos[v + 8] = ix + (rx - ix) * fo; _markPos[v + 9] = iy + (ry - iy) * fo;
    _markPos[v + 10] = ix + (tx - ix) * fo; _markPos[v + 11] = iy + (ty - iy) * fo;
    _markCol[col] = baseCol; _markCol[col + 1] = baseCol; _markCol[col + 2] = MARK_TIP;
    _markCol[col + 3] = baseCol & 0xFFFFFF; _markCol[col + 4] = baseCol & 0xFFFFFF; _markCol[col + 5] = MARK_TIP & 0xFFFFFF;
    const q = n * 6; let ni = n * 21;
    _markIdx[ni++] = q; _markIdx[ni++] = q + 1; _markIdx[ni++] = q + 2;
    for (let a = 0; a < 3; a++) { // the band along the side from corner a to corner b
      const b = (a + 1) % 3;
      _markIdx[ni++] = q + a; _markIdx[ni++] = q + b; _markIdx[ni++] = q + 3 + a;
      _markIdx[ni++] = q + b; _markIdx[ni++] = q + 3 + b; _markIdx[ni++] = q + 3 + a;
    }
    n++;
  }
  flush();
}
// Tool/section footprint — section bars perpendicular to the (dead-reckoned) tool
// heading, coloured by ColorCode. Same geometry as the 2D toolFootprint().
// Tool footprint: each section a filled 2 m-deep rect (coloured by ColorCode) with a
// thin black outline + a 0.05 m inter-section gap. The four
// world corners come from the perpendicular (left/right) and forward (depth) directions;
// all four are projected via w2s (the tool is always near the camera, so no near-plane
// clipping is needed) and filled/stroked as a quad.
function toolFootprintSk(canvas) {
  const t = renderTool();
  if (!t || !scene || !scene.toolSections || !scene.toolSections.length) return;
  if (!t.e && !t.n) return;
  const perp = t.heading + Math.PI / 2;
  const ps = Math.sin(perp), pc = Math.cos(perp);        // perpendicular (right) dir
  const hs = Math.sin(t.heading), hc = Math.cos(t.heading); // forward (depth) dir
  const depth = 1.0, halfGap = 0.025;                    // toolDepth 2 m; 0.05 m gap
  const secs = (tick && tick.sections) || [];
  const quad = (L, R) => {
    const cmds = [];
    const corners = [[L, -depth], [R, -depth], [R, depth], [L, depth]];
    for (let k = 0; k < 4; k++) {
      const off = corners[k][0], d = corners[k][1];
      const xy = w2s(t.e + ps * off + hs * d, t.n + pc * off + hc * d);
      cmds.push(k === 0 ? CK.MOVE_VERB : CK.LINE_VERB, xy[0], xy[1]);
    }
    cmds.push(CK.CLOSE_VERB);
    return CK.Path.MakeFromCmds(cmds);
  };
  for (let i = 0; i < scene.toolSections.length; i++) {
    const span = scene.toolSections[i];
    const L = span.left + halfGap, R = span.right - halfGap;
    if (R - L < 0.01) continue;
    const path = quad(L, R);
    if (!path) continue;
    canvas.drawPath(path, SKP.sectionFill[secs[i]] || SKP.sectionFill[5]);
    canvas.drawPath(path, SKP.sectionOutline);
    path.delete();
  }
}
// Lightbar — screen-space LED strip, identical logic/geometry to the 2D
// lightbar(). The arrow + cm/label text lives in the HUD div (no CanvasKit font
// bundled), so here we draw only the LEDs. Drawn in CSS px
// (under renderSkia's scale(dpr)), so it must run before canvas.restore().
function lightbarSk(canvas) {
  // The Light bar / Steer bar style picks what's drawn (AgOpenGPS isLightBarNotSteerBar);
  // On/Off hides either (isLightbarOn, #479). GuidanceBarOn has no control and stays on.
  const cfg = config && config.autosteer;
  if (!tick || !tick.guidanceActive || !cfg || !cfg.guidanceBarOn) return;
  if (!cfg.lightbarEnabled) return;
  if (cfg.steerBarEnabled) { steerBarSk(canvas, steerCy); return; } // in #lb-steer, under the readout
  // As AgOpenGPS: the cells either side of the readout, on its row (body.lightbar #lb), lit
  // outwards from it on the side to steer. No centre cell: the readout's ● is on the line.
  const SIDE = 7, W = 18, H = 16, GAP = 4;
  // AutoSteer › cm per pixel (AgOpenGPS lightbarCmPerPixel): cm of XTE per lit cell (#110).
  const cpp = Math.max(1, (cfg.cmPerPixel | 0) || 5);
  const val = tick.crossTrackError || 0, PER = cpp / 100; // + = right of line
  const lit = Math.min(Math.round(Math.abs(val) / PER), SIDE);
  const steerLeft = val > 0; // lights point the way to STEER
  const litCol = steerLeft ? '#ff7a3d' : '#39FF6A';
  // Scaled with the HUD (hudK), as the readout beside it, but never wider than the screen allows.
  // Clear of the readout and, when shown, the tram dots beside it.
  const tram = tramLightsEl.classList.contains('show') ? LB_TRAM_W * hudK : 0;
  const inner0 = (k) => Math.max(40 * k, lbHalfW + tram + 10 * k);
  let k = hudK;
  while (k > 0.5 && inner0(k) + SIDE * (W + GAP) * k > 0.47 * vw) k -= 0.05;
  const inner = inner0(k), w = W * k, h = H * k, g = GAP * k, top = lbCy - h / 2;
  // The 14 cells are drawn as five paths (shadows, dark cells, lit cells, upper and lower facets), not four
  // paths each: 56 paths made and filled in every frame cost a slow tablet a millisecond and more.
  const cmds = { shadow: [], dark: [], lit: [], upper: [], lower: [] };
  for (let i = 1; i <= SIDE; i++) {
    const off = inner + (i - 1) * (w + g);
    for (const left of [true, false]) {
      const on = left === steerLeft && i <= lit;
      const dir = left ? -1 : 1; // arrows point outwards, the way to steer
      lbArrowCmds(cmds, vw / 2 + dir * off, top, dir * w, h, k, on);
    }
  }
  for (const [key, col] of [['shadow', 'rgba(0,0,0,0.45)'], ['dark', '#1c2230'], ['lit', litCol],
                            ['upper', 'rgba(255,255,255,0.28)'], ['lower', 'rgba(0,0,0,0.22)']]) {
    if (!cmds[key].length) continue;
    const path = CK.Path.MakeFromCmds(cmds[key]);
    if (!path) continue;
    SKP.lbFill.setColor(ckColor(col));
    canvas.drawPath(path, SKP.lbFill);
    path.delete();
  }
}
// One light bar cell: a notched arrow from its tail at x (w < 0 points left), faceted to look
// 3D (upper half lighter, lower half darker) over a small shadow. Its outlines are added to the
// light bar's paths (lightbarSk draws each once): the cells never overlap, so all the shadows,
// then all the cells, then all the facets look as each cell drawn in turn.
function lbArrowCmds(cmds, x, y, w, h, k, on) {
  const tail = [x, y], tip = [x + w, y + h / 2], foot = [x, y + h], notch = [x + w * 0.3, y + h / 2];
  const poly = (out, pts, dy = 0) => {
    pts.forEach(([px, py], i) => out.push(i ? CK.LINE_VERB : CK.MOVE_VERB, px, py + dy));
    out.push(CK.CLOSE_VERB);
  };
  const all = [tail, tip, foot, notch];
  poly(cmds.shadow, all, 2 * k);
  poly(on ? cmds.lit : cmds.dark, all);
  poly(cmds.upper, [tail, tip, notch]);
  poly(cmds.lower, [notch, tip, foot]);
}
// Steer bar (AgOpenGPS DrawSteerBarText): the steer angle error (actual − commanded) as a
// yellow bar from the centre, its length the error (up to 12°), lying on the side away from
// the turn; an olive arrow at the centre and a green one at the bar's end point the way to
// turn the wheel. Nothing inside the dead zone (0.2°, 0.5° under AutoSteer); smaller and at
// half strength under AutoSteer.
function steerBarSk(canvas, cy) {
  const auto = !!(tick.op && tick.op.autoSteer);
  const err = tick.steerAngleError || 0;
  if (Math.abs(err) < (auto ? 0.5 : 0.2)) return;
  const k = hudK;                                // HUD scale × UI zoom, as the light bar
  const spacing = Math.max(28, vw / 50);
  const cx = vw / 2;
  const turn = err > 0 ? -1 : 1;                 // + error: turn left (as the light bar)
  const endX = cx - turn * (Math.min(Math.abs(err), 12) * spacing + 35 * k);
  // AgOpenGPS's shapes, sized to the light bar's strip so the readout under it stays clear.
  const half = (auto ? 7 : 10) * k;                    // arrow half-height
  const point = half + 14 * k;                       // arrow length (AgOpenGPS offset + pointy)
  const a = auto ? 0.5 : 1;
  const f = SKP.sbFill, l = SKP.sbLine;
  // The bar: black under yellow.
  l.setStrokeCap(CK.StrokeCap.Butt);
  for (const [w, col] of [[(auto ? 5 : 9) * k, `rgba(0,0,0,${a})`], [(auto ? 3 : 6) * k, `rgba(242,251,102,${a})`]]) {
    l.setStrokeWidth(w); l.setColor(ckColor(col));
    canvas.drawLine(cx, cy, endX, cy, l);
  }
  l.setStrokeWidth(2); l.setColor(ckColor(`rgba(0,0,0,${a})`));
  for (const [x, col] of [[endX, `rgba(0,252,0,${a})`], [cx, `rgba(201,201,0,${a})`]]) {
    const path = CK.Path.MakeFromCmds([
      CK.MOVE_VERB, x, cy - half,
      CK.LINE_VERB, x + turn * point, cy,
      CK.LINE_VERB, x, cy + half,
      CK.CLOSE_VERB,
    ]);
    if (!path) continue;
    f.setColor(ckColor(col));
    canvas.drawPath(path, f);
    canvas.drawPath(path, l);
    path.delete();
  }
}
