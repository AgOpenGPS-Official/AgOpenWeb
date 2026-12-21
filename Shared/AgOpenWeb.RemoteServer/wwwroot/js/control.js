// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0
//
// Control authority (operator / observer) and the right nav's actions.

// ---- control authority: operator / observer (#397) ----
// Take/Release single-holder control + a Tier-2 stub. Only the holder may
// actuate; the holder must heartbeat (presence) or the host revokes it (deadman).
// Control is implicit and by connection order: the first browser to connect is the
// controller (server-assigned); others observe. No take/release UI. A status line
// shows which role this browser has.
// Status-bar role indicator (left of Modules). Reflects both connection state
// (Disconnected when the socket is down) and the implicit control role.
function renderRole() {
  const t = document.getElementById('sb-roletext'), d = document.getElementById('sb-roledot');
  if (!t) return;
  let label, color;
  if (connState === 'quiet')     { label = tr('No link');      color = '#ff5a5a'; }
  else if (connState !== 'connected') { label = tr('Disconnected'); color = '#ff5a5a'; }
  else if (iHoldControl)         { label = tr('Operator');     color = '#39FF6A'; }
  else if (lastControl.held)     { label = tr('Observer');     color = '#ff7a3d'; }
  else                           { label = tr('No operator');  color = '#9fb3cc'; }
  t.textContent = label; t.style.color = color; d.style.background = color;
}
let wasObserver = false; // this screen watched another hold control: taking it over is news
function updateControlUi() {
  const had = iHoldControl;
  iHoldControl = lastControl.held && lastControl.holderId === myClientId;
  // A screen that was only watching and now has control is told so: the seat moved to it
  // because the screen that had it went away, and nothing else on it changes.
  if (iHoldControl && !had && wasObserver && typeof showToast === 'function')
    showToast(tr('This screen now has control'));
  wasObserver = !iHoldControl && lastControl.held;
  if (iHoldControl) { applyMobileQualityCap(); reportMaxTexture(); } // host-wide: sent once we may (#397)
  if (typeof renderHostPrompt === 'function') renderHostPrompt(); // who may answer
  if (typeof updateAsGated === 'function') updateAsGated(); // re-gate AutoSteer actions
  if (document.getElementById('recpath').classList.contains('open')) renderRecPath(); // re-gate Play
  renderRole();
}
// Reclaim the operator seat when it is free. Control is keyed to the WebSocket
// connection server-side and acquired once, implicitly, at connect. A browser
// REFRESH opens a new connection while the old one is still registered as holder,
// so the new connection's implicit acquire is denied; once the stale holder is
// dropped/deadman-swept the seat goes empty but the new connection never retried —
// leaving the Tier-2 right-nav menu permanently inop until a server restart. Claiming
// the empty seat here (driven by the control-state frame the drop/sweep emits, plus
// connect/hello) makes the operator role survive a refresh. Guarded on !held so it
// never takes the seat from a live operator — only fills a vacant one (deadman model).
function claimSeatIfFree() {
  if (connState === 'connected' && myClientId && !iHoldControl && !lastControl.held)
    transport.send('control.acquire|Browser');
}
// Heartbeat keeps our hold alive while we control; a lapse (1.5 s) trips the host deadman
// (disengage autosteer + sections). Sent on a timer and on every frame from the host, at most
// every 400 ms. A minimized window or a background tab gets its timers throttled to once a
// second, and after a few minutes to once a minute, which lapsed the deadman while the page was
// alive and hearing the host's ten Ticks a second (#766). Frames still arrive there; a page the
// system has frozen (a tablet asleep, a phone's screen off) answers neither, and the deadman trips.
let presenceSentAt = 0;
function sendPresence() {
  if (!iHoldControl) return;
  const now = Date.now();
  if (now - presenceSentAt < 400) return;
  presenceSentAt = now;
  transport.send('control.presence');
}
setInterval(sendPresence, 500);
updateControlUi();

// Right-nav toolbar actuation. Each button sends its Tier-2 command,
// but only while we hold control — the host hub enforces the same gate. No
// per-action confirm: holding control IS the deliberate gate (a single tap), and the deadman + failsafe cover a lost controller.
function rnSend(cmd) { if (iHoldControl) transport.send(cmd); }
// NB: use a direct lookup here, not the RN object — RN is a `const` defined later
// in the render section, so referencing it here would hit the temporal dead zone
// and throw at load (stuck "connecting…").
let rnCycleAt = 0, rnLastTrack = null; // last cycle tap (ms), track name seen then
const rnRoot = document.getElementById('rightnav');
if (rnRoot) {
  rnRoot.addEventListener('pointerdown', e => e.stopPropagation()); // don't pan the map
  // pointerdown, like the rest of the touch UI: a touch web view doesn't reliably fire
  // 'click' (#56, #111).
  const wireRn = (id, cmd) => { const el = document.getElementById(id); if (el) el.addEventListener('pointerdown', e => { e.preventDefault(); rnSend(cmd); }); };
  wireRn('rn-contour', 'contour.toggle');
  wireRn('rn-contourlock', 'contour.lock'); // #110
  // Track picking (#336). After a cycle tap, renderRightNav flashes the new track's name.
  wireRn('rn-cycle', 'track.cycle');
  wireRn('rn-cycleback', 'track.cycleBack');
  for (const id of ['rn-cycle', 'rn-cycleback'])
    document.getElementById(id).addEventListener('pointerdown', () => { if (iHoldControl) rnCycleAt = Date.now(); });
  wireRn('rn-autotrack', 'track.autoTrack');
  wireRn('rn-manual', 'section.manual');
  wireRn('rn-auto', 'section.master');
  wireRn('rn-isobus', 'isobus.sectionControl'); // #312
  wireRn('rn-youturn', 'youturn.toggle');
  wireRn('rn-steer', 'autosteer.toggle');
  const passive = document.getElementById('rn-passive');
  const popup = document.getElementById('gain-popup');
  document.body.appendChild(popup);
  let press, dismiss;
  function hideGain() { popup.hidden = true; clearTimeout(dismiss); }
  function keepOpen() { clearTimeout(dismiss); dismiss = setTimeout(hideGain, 6000); }
  function showGain() {
    if (!iHoldControl || !config?.tool) return;
    popup.hidden = false;
    const rect = passive.getBoundingClientRect();
    const scale = popup.getBoundingClientRect().height / popup.offsetHeight || 1;
    popup.style.top = Math.max(6, Math.min((rect.top + rect.height/2)/scale - popup.offsetHeight/2,
      window.innerHeight/scale - popup.offsetHeight - 6)) + 'px';
    keepOpen();
  }
  function cancelPress() {
    if (press) clearTimeout(press.timer);
    press = null;
  }
  function togglePassive() {
    hideGain();
    if (iHoldControl && config?.tool) cfgSend('tool.continuousDraftEnabled', config.tool.continuousDraftEnabled ? '0' : '1');
  }
  passive.addEventListener('pointerdown', e => {
    if (!iHoldControl || !e.isPrimary || e.button !== 0) return;
    e.preventDefault(); e.stopPropagation();
    passive.setPointerCapture(e.pointerId);
    press = { id:e.pointerId, x:e.clientX, y:e.clientY, held:false };
    press.timer = setTimeout(() => { press.held = true; showGain(); }, 550);
  });
  passive.addEventListener('pointermove', e => {
    if (press?.id === e.pointerId && Math.hypot(e.clientX-press.x,e.clientY-press.y)>12) cancelPress();
  });
  passive.addEventListener('pointerup', e => {
    if (press?.id !== e.pointerId) return;
    const tap = !press.held;
    cancelPress();
    if (tap) togglePassive();
  });
  for (const event of ['pointercancel','lostpointercapture']) passive.addEventListener(event,cancelPress);
  passive.addEventListener('contextmenu', e => e.preventDefault());
  passive.addEventListener('click', e => { if (e.detail === 0 && !e.pointerType) togglePassive(); });
  window.addEventListener('blur', () => { cancelPress(); hideGain(); });
  document.addEventListener('pointerdown', e => {
    if (!popup.contains(e.target) && !passive.contains(e.target)) hideGain();
  }, true);
  document.addEventListener('keydown', e => { if (e.key === 'Escape') hideGain(); });
  popup.addEventListener('pointerdown', e => e.stopPropagation());
  for (const group of document.querySelectorAll('.drill-gain')) {
    const buttons = group.querySelectorAll('button');
    buttons.forEach((btn,i) => btn.onclick = () => {
      if (!iHoldControl || !config?.tool) return;
      const gain = Math.max(50,Math.min(150,config.tool.passiveAggressiveness + (i ? 5 : -5)));
      cfgSend('tool.passiveAggressiveness',String(gain));
      if (popup.contains(btn)) { keepOpen(); saveProfile(); }
    });
  }
}

const calibrationBtn = document.getElementById('preview-cal');
calibrationBtn.onclick = () => {
  if (iHoldControl && !calibrationBtn.disabled)
    transport.send('sim.preview|' + (config.tool.previewSeconds < 0 ? 'off' : 'calibrate'));
};
const passiveGains = [...document.querySelectorAll('.drill-gain')].map(el => ({
  out:el.querySelector('output'), buttons:el.querySelectorAll('button')
}));
const diagnosticPanel = document.getElementById('passive-diagnostics');
const diagnosticValues = diagnosticPanel.querySelectorAll('output');
let lastPassiveTick;
function passiveAvailable() {
  return !!config?.tool && !document.body.classList.contains('fs-no-passive');
}
function renderPassiveControls() {
  if (!passiveAvailable()) return;
  if (diagnosticPanel.open && tick?.passiveData && tick !== lastPassiveTick) {
    lastPassiveTick = tick;
    const d = tick.passiveData;
    const values = [
      tick.guidanceActive ? drillErrorText(tick.crossTrackError) : '—',
      tick.implementGpsErrorValid ? drillErrorText(tick.implementCrossTrackError) : '—',
      drillErrorText(d.feedback), drillErrorText(d.prediction), drillErrorText(d.target),
      d.age >= 0 ? Math.round(d.age) + ' ms' : '—',
      Number.isFinite(d.roll) ? d.roll.toFixed(2) + '°' : '—',
      d.ms.toFixed(3) + ' ms', config?.tool?.previewStatus || '—'
    ];
    diagnosticValues.forEach((out,i) => { if (out.value !== values[i]) out.value = values[i]; });
  }
  const t = config?.tool;
  if (!t) return;
  const popup = document.getElementById('gain-popup');
  if (!iHoldControl) popup.hidden = true;
  if (popup.hidden && !document.getElementById('tcs-passive').offsetWidth) return;
  const gain = t.passiveAggressiveness;
  for (const {out,buttons} of passiveGains) {
    if (out.value !== gain+'%') out.value = gain+'%';
    buttons[0].disabled = !iHoldControl || gain <= 50;
    buttons[1].disabled = !iHoldControl || gain >= 150;
  }
  const running = t.previewSeconds < 0;
  const reason = !statusBar?.simEnabled ? 'Enable SIM to calibrate.'
    : t.type !== 3 || t.trailingHitchLength <= .5 ? 'Select a trailing tool and enter its hitch length.'
    : activeDrill().slice(0,2).some(Boolean) ? 'Apply Level in SIM → Drill first.'
    : !tick?.implementGpsErrorValid || scene?.toolPass?.length !== 2 ? 'Drive a straight AB pass with Passive and AutoSteer on.'
    : Math.abs(tick.implementCrossTrackError) > .025 ? 'Wait for the drill to center.' : '';
  calibrationBtn.disabled = !iHoldControl || (!running && !!reason);
  const status = document.getElementById('drill-status');
  const label = running ? 'Cancel' : 'Calibrate Implement';
  if (calibrationBtn.textContent !== label) calibrationBtn.textContent = label;
  const message = t.previewStatus;
  if (status.textContent !== message) {
    status.textContent = message;
    status.dataset.state = t.previewSeconds > 0 ? 'ready' : 'warn';
  }
  const help = document.getElementById('drill-help');
  const note = running ? 'Hold steady speed through both tests.' : reason || 'Tests 25 cm of right drift, then left drift.';
  if (help.textContent !== note) help.textContent = note;
}
