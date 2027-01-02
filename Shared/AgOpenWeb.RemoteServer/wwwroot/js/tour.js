// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0
//
// Guided tours: dim the screen around the next control, say what to do, and wait for it.

// ---- guided tours ----
// A tour is a list of steps (TOURS below). Each step names the control to use (target),
// has a title and text, and moves on either when the app's own state shows the step was
// done (until — never a synthetic click: the operator does the real press) or when Next
// is pressed (a step with no until, for information). The overlay dims everything but
// the target; for button steps its four rectangles take the taps outside the hole so
// only the highlighted control can be used, and for map steps (passThrough) the map
// keeps its taps, pan and zoom. The host knows nothing of this: every piece of state a
// step watches is already in this page.
const TOURS = {
  'ab-line': {
    // A line belongs to a field, and the AB menu is only on the map with one open.
    needs: () => (scene && scene.hasField) ? '' : tr('Open a field first'),
    steps: [
      {
        target: '#bn-abmenu',
        title: tr('Open the AB line menu'),
        text: tr('Tap the AB line button at the bottom right. Its options open above the bar.'),
        until: () => document.getElementById('bn-flyout-ab').classList.contains('open'),
      },
      {
        target: '#bn-quickab',
        title: tr('Quick AB'),
        text: tr('Quick AB is where lines are made: by driving, from the boundary, or drawn on the map. Tap it.'),
        until: () => document.getElementById('dialoghost').classList.contains('open')
          && document.getElementById('dlg-quickab').classList.contains('open'),
      },
      {
        target: '#dlg-quickab [data-qab="driveAB"]',
        title: tr('Drive AB'),
        text: tr('Under By Driving, tap Drive AB. You will set point A here, then drive and set point B.'),
        until: () => abFlow === 'driveAB',
      },
      {
        target: '#draw-setpoint',
        title: tr('Set point A'),
        text: tr('With the vehicle at the start of the line, tap Set Point A. The point is taken from the GPS position.'),
        until: () => abFlow === 'driveAB' && driveStep >= 1,
      },
      {
        target: '#draw-setpoint',
        title: tr('Drive to point B'),
        text: tr('Drive forward at least a metre along the line, then tap Set Point B. The line is made from the two GPS positions.'),
        enter: (run) => {
          run.prevActive = new Set(tracksList().filter(t => t.active).map(t => t.name));
          run.nullSince = 0;
        },
        until: (run) => tracksList().some(t => t.active && !run.prevActive.has(t.name)),
        // The host refuses A and B less than 1 m apart; the page leaves Drive AB on its
        // own after Set Point B either way, so say why the line did not appear and stop
        // rather than leave the card pointing at the closed toolbar.
        stalled: (run) => {
          if (abFlow === 'driveAB') { run.nullSince = 0; return ''; }
          if (!run.nullSince) run.nullSince = performance.now();
          else if (performance.now() - run.nullSince > 1200) {
            endTour();
            showToast(tr('No line was made — the two points must be at least 1 m apart. Start the tour again.'));
          }
          return '';
        },
      },
      {
        target: '#rn-steer',
        place: 'left',
        title: tr('Your line is active'),
        text: tr('The new AB line is the active track. Tap AutoSteer on the right when you are ready to follow it.'),
        nextLabel: tr('Done'),
      },
    ],
  },
  'new-field': {
    // No field needs to be open; creating one works from anywhere.
    needs: () => '',
    steps: [
      {
        target: '#ln-fieldops',
        title: tr('Open Field Operations'),
        text: tr('Tap the Field Operations button on the left navigation bar (the steering wheel icon).'),
        until: () => document.getElementById('fieldops').classList.contains('open'),
      },
      {
        target: '#fo-fields',
        title: tr('Open Fields and Jobs'),
        text: tr('Tap Fields and Jobs to see your fields and create a new one.'),
        until: () => document.getElementById('fieldsandjobs').classList.contains('open'),
      },
      {
        target: '#fj-newfield',
        title: tr('Start a New Field'),
        text: tr('Tap New Field to open the creation panel.'),
        until: () => document.getElementById('newfield').classList.contains('open'),
      },
      {
        target: '#nf-name',
        title: tr('Name the field'),
        text: tr('Type a name for your field, then tap Next.'),
        nextLabel: tr('Next'),
      },
      {
        target: '#nf-create',
        title: tr('Create the field'),
        text: tr('Tap Create Field. The field is created at the current GPS position (or a default if no fix).'),
        until: () => document.getElementById('fieldsandjobs').classList.contains('open')
          && document.getElementById('fj-fieldlist').querySelector('.fj-frow.sel') !== null,
      },
      {
        target: '#fj-fieldlist',
        title: tr('Field created'),
        text: tr('Your new field appears in the list, selected and ready. Tap Open Field Only to start working in it, or choose another tour.'),
        nextLabel: tr('Done'),
      },
    ],
  },
  'create-boundary': {
    // A field must be open to have a boundary.
    needs: () => (scene && scene.hasField) ? '' : tr('Open a field first'),
    steps: [
      {
        target: '#ln-fieldtools',
        title: tr('Open Field Tools'),
        text: tr('Tap the Field Tools button on the left navigation bar (the toolbox icon).'),
        until: () => document.getElementById('fieldtools').classList.contains('open'),
      },
      {
        target: '#ft-boundary',
        title: tr('Open the Boundary menu'),
        text: tr('Tap Boundary to see the field\'s boundaries and the creation options.'),
        until: () => document.getElementById('boundarymenu').classList.contains('open'),
      },
      {
        target: '#bm-drivearound',
        title: tr('Drive around the field'),
        text: tr('Tap Drive round field to record the outer boundary by driving. The Boundary Player opens.'),
        until: () => document.getElementById('boundaryplayer').classList.contains('open')
          && document.getElementById('bp-title').textContent.includes('Field Boundary'),
      },
      {
        target: '#bp-record',
        title: tr('Start recording'),
        text: tr('Tap Record to begin capturing boundary points as you drive. The button changes to Pause.'),
        until: () => boundary && boundary.isRecording === true,
      },
      {
        target: '#ck',
        place: 'top',
        passThrough: true,
        title: tr('Drive the boundary'),
        text: tr('Drive around the field edge. Points are added automatically. Tap Pause if you need to stop temporarily.'),
        enter: (run) => { run.prevPoints = boundary ? boundary.pointCount : 0; },
        until: (run) => boundary && boundary.pointCount > run.prevPoints,
      },
      {
        target: '#bp-stop',
        title: tr('Stop and save'),
        text: tr('When you have completed the loop, tap Stop and save. The boundary is built and the menu reopens.'),
        until: () => document.getElementById('boundarymenu').classList.contains('open')
          && boundary && boundary.boundaries.some(b => b.boundaryType === 'Outer'),
      },
      {
        target: '#bm-list',
        title: tr('Boundary saved'),
        text: tr('The outer boundary now appears in the list with its area. You can add inner boundaries (obstacles) the same way, or close the menu.'),
        nextLabel: tr('Done'),
      },
    ],
  },
};
function tracksList() { return (scene && scene.trackList) || []; }

const tourRoot = document.getElementById('tour');
const tourCard = document.getElementById('tour-card');
const tourRing = document.getElementById('tour-ring');
const tourStepEl = document.getElementById('tour-step');
const tourTitleEl = document.getElementById('tour-title');
const tourTextEl = document.getElementById('tour-text');
const tourNoteEl = document.getElementById('tour-note');
const tourNextBtn = document.getElementById('tour-next');
const tourDims = {
  t: document.getElementById('tour-dim-t'), b: document.getElementById('tour-dim-b'),
  l: document.getElementById('tour-dim-l'), r: document.getElementById('tour-dim-r'),
};
let tourRun = null; // the active tour: { def, i, enteredAt, prevActive, nullSince, nudgeUntil, missingSince }
let tourNote = '';

function startTour(id) {
  const def = TOURS[id];
  if (!def) return;
  const why = def.needs ? def.needs() : '';
  if (why) { showToast(why); return; }
  endTour();
  lnCloseAll(); // the Help panel it was chosen from
  // Start from a clean screen: a dialog or AB flyout left open from before, or a draw in
  // progress, must not satisfy a step's "done" test before the operator has done it.
  closeDialog();
  if (typeof abFlyoutClose === 'function') abFlyoutClose();
  if (typeof abFlow !== 'undefined' && abFlow) abCancel();
  tourRun = { def, i: 0, nudgeUntil: 0 };
  tourRoot.hidden = false;
  tourShowStep();
}
function endTour() {
  if (!tourRun) return;
  tourRun = null;
  tourRoot.hidden = true;
  tourRoot.classList.remove('tour-through');
  tourNote = '';
}
function tourShowStep() {
  const st = tourRun.def.steps[tourRun.i];
  tourRun.enteredAt = performance.now();
  tourRun.missingSince = 0;
  tourRun.nullSince = 0;
  tourRun.nudgeUntil = 0;
  if (st.enter) st.enter(tourRun);
  tourStepEl.textContent = tr('Step {n} of {total}', { n: tourRun.i + 1, total: tourRun.def.steps.length });
  tourTitleEl.textContent = st.title;
  tourTextEl.textContent = st.text;
  tourNextBtn.hidden = !!st.until;
  if (!st.until) tourNextBtn.textContent = st.nextLabel || tr('Next');
  tourSetNote('');
  tourLayout(performance.now());
}
function tourAdvance() {
  if (!tourRun) return;
  if (tourRun.i + 1 >= tourRun.def.steps.length) { endTour(); return; }
  tourRun.i++;
  tourShowStep();
}
function tourSetNote(t) {
  if (t === tourNote) return;
  tourNote = t;
  tourNoteEl.textContent = t;
  tourNoteEl.hidden = !t;
}
function tourPlace(el, left, top, w, h) {
  el.style.left = left + 'px';
  el.style.top = top + 'px';
  el.style.width = w + 'px';
  el.style.height = h + 'px';
}
// Called every frame from js/frame.js while a tour is on: keeps the hole on the target
// (panels slide, the HUD moves, the map resizes) and checks the step's advance state.
function tourFrame() {
  if (!tourRun) return;
  const now = performance.now();
  if (tourRun.def.needs) {
    const why = tourRun.def.needs();
    if (why) { endTour(); showToast(why); return; }
  }
  const st = tourRun.def.steps[tourRun.i];
  if (st.until && st.until(tourRun)) { tourAdvance(); if (!tourRun) return; }

  // Notes: the nudge after a tap outside, control held elsewhere, a step's own stall.
  const needsCtl = !!st.until;
  const noCtl = needsCtl && typeof iHoldControl !== 'undefined' && !iHoldControl;
  tourRoot.classList.toggle('tour-through', !!st.passThrough || noCtl);
  let note = '';
  if (now < tourRun.nudgeUntil) note = tr('Tap the highlighted button');
  else if (noCtl) note = tr('Another screen has control — this tour needs the operator');
  else if (st.stalled) note = st.stalled(tourRun) || '';
  if (!tourRun) return; // a stalled() callback may have ended the tour
  tourSetNote(note);

  tourLayout(now);
}
function tourLayout(now) {
  const st = tourRun.def.steps[tourRun.i];
  const k = (typeof uiZoom === 'number' && uiZoom > 0) ? uiZoom : 1;
  const VW = innerWidth / k, VH = innerHeight / k;
  const el = typeof st.target === 'function' ? st.target() : document.querySelector(st.target);
  const r = (el && el.getClientRects().length) ? zoomRect(el) : null;
  // A target that is hidden or entirely off screen (a bar pushed off a very short
  // window) is as unusable as a missing one: no hole, and the missing-target countdown.
  const vis = (r && r.right > 0 && r.bottom > 0 && r.left < innerWidth && r.top < innerHeight) ? r : null;

  let x = 0, y = 0, w = 0, h = 0, hasHole = false;
  if (vis) {
    hasHole = true;
    tourRun.missingSince = 0;
    const pad = 8;
    const x0 = Math.max(0, Math.min(VW, vis.left / k - pad));
    const y0 = Math.max(0, Math.min(VH, vis.top / k - pad));
    const x1 = Math.max(0, Math.min(VW, vis.right / k + pad));
    const y1 = Math.max(0, Math.min(VH, vis.bottom / k + pad));
    x = x0; y = y0; w = x1 - x0; h = y1 - y0;
  } else {
    // A target that never appears would leave a dimmed screen with no way forward:
    // stop the tour and say so.
    if (!tourRun.missingSince) tourRun.missingSince = now;
    else if (now - tourRun.missingSince > 2500) {
      endTour();
      showToast(tr('Tour stopped: the control to use was not found'));
      return;
    }
  }

  // Four shields around the hole (the whole screen when there is no target yet).
  if (hasHole) {
    tourPlace(tourDims.t, 0, 0, VW, y);
    tourPlace(tourDims.b, 0, y + h, VW, VH - y - h);
    tourPlace(tourDims.l, 0, y, x, h);
    tourPlace(tourDims.r, x + w, y, VW - x - w, h);
    // Map steps (passThrough) point at the whole map: dim nothing, draw no frame.
    tourRing.hidden = !!st.passThrough;
    tourPlace(tourRing, x, y, w, h);
  } else {
    tourPlace(tourDims.t, 0, 0, VW, VH);
    tourPlace(tourDims.b, 0, 0, 0, 0);
    tourPlace(tourDims.l, 0, 0, 0, 0);
    tourPlace(tourDims.r, 0, 0, 0, 0);
    tourRing.hidden = true;
  }

  // The card: above/below the target, beside it (place left), at the top for a map step,
  // or centred when there is nothing to point at; always kept on screen.
  const cr = zoomRect(tourCard);
  const cw = cr.width / k, ch = cr.height / k;
  const tx = x, ty = y, tw = w, th = h;
  const gap = 12, edge = 8;
  const clampX = v => Math.max(edge, Math.min(VW - cw - edge, v));
  const clampY = v => Math.max(edge, Math.min(VH - ch - edge, v));
  let cx, cy;
  if (!vis) {
    cx = (VW - cw) / 2; cy = (VH - ch) / 2;
  } else if (st.place === 'top') {
    cx = clampX(tx + tw / 2 - cw / 2); cy = 58;
  } else if (st.place === 'left' && tx - gap - cw >= edge) {
    cx = tx - gap - cw; cy = clampY(ty + th / 2 - ch / 2);
  } else if (ty + th + gap + ch <= VH - edge) {
    cx = clampX(tx + tw / 2 - cw / 2); cy = ty + th + gap;
  } else if (ty - gap - ch >= edge) {
    cx = clampX(tx + tw / 2 - cw / 2); cy = ty - gap - ch;
  } else {
    cx = clampX(tx + tw / 2 - cw / 2); cy = clampY(VH - ch - 12);
  }
  tourCard.style.left = cx + 'px';
  tourCard.style.top = cy + 'px';
}
// A press on the dimmed screen: the real control is not used; say what to press instead.
for (const d of Object.values(tourDims))
  d.addEventListener('pointerdown', e => {
    e.preventDefault(); e.stopPropagation();
    if (tourRun) tourRun.nudgeUntil = performance.now() + 1600;
  });
tourCard.addEventListener('pointerdown', e => e.stopPropagation());
document.getElementById('tour-skip').textContent = tr('Skip');
document.getElementById('tour-skip').addEventListener('pointerdown', e => {
  e.preventDefault(); e.stopPropagation(); endTour();
});
tourNextBtn.addEventListener('pointerdown', e => {
  e.preventDefault(); e.stopPropagation(); tourAdvance();
});
// Escape leaves the tour (and lets the page cancel a draw in progress as it already does).
addEventListener('keydown', e => { if (tourRun && e.key === 'Escape') endTour(); });
// The Help panel's tour buttons (index.html).
for (const b of document.querySelectorAll('#help .tour-start'))
  b.addEventListener('pointerdown', e => { e.preventDefault(); e.stopPropagation(); startTour(b.dataset.tour); });
