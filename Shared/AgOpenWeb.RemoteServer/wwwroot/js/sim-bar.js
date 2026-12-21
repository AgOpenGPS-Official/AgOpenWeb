// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0
//
// The simulator bar.

// ---- simulator bar ----
// Like every command, the bar's need control (an observer changes nothing, #397). Panel *visibility* is client-local
// (not the host's IsSimulatorPanelVisible); enabled/speed/
// steer are host state, mirrored back over the Status frame.
const SIM = {
  bar: document.getElementById('simbar'), launch: document.getElementById('sim-launch'),
  enable: document.getElementById('sim-enable'), tenx: document.getElementById('sim-10x'),
  steer: document.getElementById('sim-steer'), steerVal: document.getElementById('sim-steerval'),
  speedVal: document.getElementById('sim-speedval'), gps: document.getElementById('sim-gps'),
};
let _steerDragging = false;     // suppress state→slider sync while the user drags
// Sim-bar visibility is host-driven (PersistentAppState.SimulatorPanelVisible) so the
// choice persists across app restarts. Shown until the first Status frame arrives.
function applySimBarVisible() {
  const open = !statusBar || statusBar.simPanelVisible !== false;
  SIM.bar.classList.toggle('open', open);
  SIM.launch.classList.toggle('show', !open);
}
applySimBarVisible();
SIM.bar.addEventListener('pointerdown', e => e.stopPropagation()); // don't pan the map
SIM.launch.addEventListener('pointerdown', e => e.stopPropagation());
// Generic argless commands (data-cmd) — fire on pointerdown for snappy feel.
for (const b of document.querySelectorAll('#simbar button[data-cmd]')) {
  b.addEventListener('pointerdown', e => {
    e.preventDefault(); e.stopPropagation();
    transport.send(b.dataset.cmd);
  });
}
// Steer slider → command-with-arg; optimistic local readout while dragging.
SIM.steer.addEventListener('input', () => {
  _steerDragging = true;
  const deg = parseFloat(SIM.steer.value);
  SIM.steerVal.textContent = deg.toFixed(1) + '°';
  transport.send('sim.setSteer|' + deg);
});
SIM.steer.addEventListener('change', () => { _steerDragging = false; });
// GPS button opens the SimCoords dialog (client-local open; OK sends sim.setCoords).
SIM.gps.addEventListener('pointerdown', e => {
  e.preventDefault(); e.stopPropagation();
  if (statusBar && statusBar.simEnabled) return; // disable the sim first
  openSimCoords();
});
document.getElementById('sim-close').addEventListener('pointerdown', e => {
  e.preventDefault(); e.stopPropagation(); transport.send('sim.togglePanel');
});
SIM.launch.addEventListener('pointerdown', e => {
  e.preventDefault(); e.stopPropagation(); transport.send('sim.togglePanel');
});

// Simulator-only lateral slip. Settings are staged until Apply; read back the
// host's active scenario separately so an observer never sees a false change.
const drillLab = document.getElementById('drill-lab');
document.body.appendChild(drillLab); // outside the translated bottom stack
const drillOpen = document.getElementById('drill-open');
const drillInputs = [...drillLab.querySelectorAll(':scope > label input')];
const drillPlot = drillLab.querySelector('canvas');
let drillSamples = [], drillLast = 0;
function stageDrill(values) {
  drillInputs.forEach((el,i) => {
    el.value = values[i];
    const n = Number(el.value);
    el.nextElementSibling.textContent = i < 2 ? fmtUnit(Math.abs(n)/100,'draft',1) + (i || !n ? '' : n < 0 ? ' L' : ' R')
      : i === 2 ? n + ' m' : n + ' s';
  });
}
function drillErrorText(x) {
  const value = fmtUnit(Math.abs(x), 'draft', 1);
  return value === fmtUnit(0, 'draft', 1) ? value + ' ·' : value + (x < 0 ? ' L' : ' R');
}
function activeDrill() { return config?.tool?.drill || [0,0,80,0]; }
drillLab.addEventListener('pointerdown', e=>e.stopPropagation());
drillOpen.onclick = () => {
  drillLab.hidden = !drillLab.hidden;
  if (!drillLab.hidden) stageDrill(activeDrill());
};
document.getElementById('drill-close').onclick = () => drillLab.hidden = true;
for (const b of drillLab.querySelectorAll('[data-slip]')) b.onclick = () => stageDrill(b.dataset.slip.split(','));
for (const el of drillInputs) el.oninput = () => stageDrill(drillInputs.map(i=>i.value));
document.getElementById('drill-clear').onclick = () => { drillSamples = []; };
document.getElementById('drill-apply').onclick = () => {
  if (!iHoldControl || !statusBar?.simEnabled) return;
  transport.send('sim.drill|' + drillInputs.map(i=>i.value).join(','));
  drillSamples = [];
};
const rxTests = [...drillLab.querySelectorAll('[data-rx]')];
for (const b of rxTests) b.onclick = () => {
  if (iHoldControl) transport.send('sim.receiver|' + b.dataset.rx);
};
function renderDrillLab() {
  const available = passiveExtra('Simulator') && statusBar?.simEnabled && statusBar.simPanelVisible !== false;
  drillOpen.hidden = !available;
  if (!available) { drillLab.hidden = true; drillSamples = []; return; }
  const now = performance.now();
  if (drillLab.hidden || now - drillLast < 200) return;
  for (const b of rxTests) {
    b.setAttribute('aria-pressed', String(Number(b.dataset.rx) === tick?.passiveData?.receiver));
    b.disabled = !iHoldControl || config?.tool?.previewSeconds < 0;
  }
  drillLast = now;
  const [bias,wave,period,lag] = activeDrill();
  document.getElementById('drill-apply').disabled = !iHoldControl || !config?.tool?.drill;
  document.getElementById('drill-current').textContent = !bias && !wave ? 'Active · Level ground' :
    'Active · ' + fmtUnit(Math.abs(bias)/100,'draft',1) + (bias < 0 ? ' L' : ' R') +
    (wave ? ' ± ' + fmtUnit(wave/100,'draft',1) + ' / ' + period + ' m' : '') + ' · ' + lag + ' s';
  const error = tick?.implementGpsErrorValid ? tick.implementCrossTrackError : null;
  document.getElementById('drill-live').textContent = Number.isFinite(error)
    ? 'Drill error  ' + drillErrorText(error)
    : 'For feedback, enable Passive and AutoSteer and drive above 0.7 m/s.';
  drillSamples.push({now,error});
  drillSamples = drillSamples.filter(p=>now-p.now<=30000);
  const valid = drillSamples.filter(p=>Number.isFinite(p.error));
  const rms = valid.length ? Math.sqrt(valid.reduce((sum,p)=>sum+p.error*p.error,0)/valid.length) : null;
  const scale = Math.max(.5,...valid.map(p=>Math.abs(p.error)));
  const g = drillPlot.getContext('2d');
  g.clearRect(0,0,620,110);
  g.fillStyle='#8298ac'; g.fillRect(0,54,620,2);
  g.beginPath(); g.strokeStyle='#52eac4'; g.lineWidth=4;
  let join=false;
  for (const p of drillSamples) {
    if (!Number.isFinite(p.error)) { join=false; continue; }
    const x=618-(now-p.now)*616/30000, y=55-50*p.error/scale;
    if (join) g.lineTo(x,y); else g.moveTo(x,y);
    join=true;
  }
  g.stroke();
  document.getElementById('drill-stats').textContent = '30 s · ±' + fmtUnit(scale,'draft',0) + ' · Right ↑ · RMS ' + (rms===null?'—':fmtUnit(rms,'draft',1));
}
