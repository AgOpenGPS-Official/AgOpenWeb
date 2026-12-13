// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

// A message from the host made of sentences with values (OperatorText on the host): the sentences are
// joined by \u001E, each template followed by its values after \u001F, as name=text (words) or
// name:unit=number (a quantity, metric). Each sentence is translated on its own (its template is a key
// of en.json) and filled in, a quantity in the operator's units. A plain message is returned as it is:
// the page translates it whole. No work at load: only the function, called when a toast comes.
function operatorText(msg) {
  if (msg.indexOf('\u001E') < 0 && msg.indexOf('\u001F') < 0) return msg;
  return msg.split('\u001E').map(sentence => {
    const parts = sentence.split('\u001F');
    const params = {};
    for (const p of parts.slice(1)) {
      const eq = p.indexOf('=');
      if (eq < 0) continue;
      let key = p.slice(0, eq);
      let value = p.slice(eq + 1);
      const colon = key.indexOf(':');
      if (colon >= 0) {
        const unit = key.slice(colon + 1);
        key = key.slice(0, colon);
        value = fmtUnit(Number(value), unit, 0);
      }
      params[key] = value;
    }
    return parts.length > 1 ? tr(parts[0], params) : tr(parts[0], {});
  }).join(' ');
}
