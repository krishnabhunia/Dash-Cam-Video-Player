import { DAY, clock, dateOf, dayStart, duration, group, partAt, pretty, two, visible } from './timeline.mjs';
import { Playback } from './playback.mjs';

const el = id => document.getElementById(id);
const all = selector => [...document.querySelectorAll(selector)];
const bridge = window.chrome?.webview;
const send = (op, payload = {}) => bridge?.postMessage({op, ...payload});
const message = text => { el('status').textContent = text; };
let dates = [], parts = [], sessions = [], layout = 'front', root = '';
let date = dateOf(Date.now()), month = date.slice(0, 7), at = dayStart(date);
let range = [at, at + DAY - 1], loading = false, scrubbing = false, exporting = false;

const player = new Playback(el('film'), {
  message,
  time(ms) { if (!scrubbing && !loading) { at = ms; renderTime(); } },
  reset() { send('resetMedia'); },
  intent(playing) {
    el('play').textContent = playing ? 'Ⅱ' : '▶';
    el('play').setAttribute('aria-label', playing ? 'Pause' : 'Play');
  },
  ended() { message('End of recordings for this day.'); }
});

function renderCalendar() {
  const base = new Date(month + '-01T12:00:00Z');
  const count = new Date(Date.UTC(base.getUTCFullYear(), base.getUTCMonth() + 1, 0)).getUTCDate();
  el('month').textContent = pretty(month + '-01', {month:'long', year:'numeric'});
  el('calendar').replaceChildren();
  for (let i = 0; i < (base.getUTCDay() + 6) % 7; i++) {
    const span = document.createElement('span');
    span.className = 'blank'; el('calendar').append(span);
  }
  for (let i = 1; i <= count; i++) {
    const day = month + '-' + two(i);
    const b = document.createElement('button');
    b.textContent = i;
    b.classList.toggle('has', dates.includes(day));
    b.setAttribute('aria-label', pretty(day, {year:'numeric', month:'long', day:'numeric'}) + (dates.includes(day) ? ', recordings available' : ''));
    b.setAttribute('aria-pressed', String(day === date));
    b.onclick = () => selectDay(day);
    el('calendar').append(b);
  }
}

function shiftMonth(step) {
  const base = new Date(month + '-01T12:00:00Z');
  base.setUTCMonth(base.getUTCMonth() + step);
  month = base.toISOString().slice(0, 7);
  renderCalendar();
}

function selectDay(day) {
  player.close();
  date = day; month = day.slice(0, 7); parts = []; at = dayStart(day);
  loading = Boolean(root);
  renderDay();
  if (root) { message('Loading recordings…'); send('day', {date:day}); }
}

function renderDay() {
  renderCalendar();
  el('dayTitle').textContent = pretty(date);
  sessions = group(parts, 180_000);
  el('sessionCount').textContent = sessions.length;
  el('sessions').replaceChildren();
  for (const [index, session] of sessions.entries()) {
    const b = document.createElement('button');
    b.textContent = clock(session.startMs).slice(0, 5) + ' – ' + clock(session.endMs - 1).slice(0, 5);
    const text = document.createElement('span');
    text.textContent = 'Session ' + (index + 1);
    b.append(text);
    b.onclick = () => {
      const first = parts.find(p => p.endMs > session.startMs && p.startMs < session.endMs && visible(p, layout));
      seek(first?.startMs ?? session.startMs, false);
    };
    el('sessions').append(b);
  }
  renderTracks();
  el('openExport').disabled = !parts.length || exporting;
  el('scrub').disabled = !parts.length;
  renderTime();
}

function renderTracks() {
  const start = dayStart(date);
  const end = start + DAY - 1;
  const step = 1_800_000;
  range = sessions.length
    ? [Math.floor(Math.min(sessions[0].startMs, at) / step) * step,
       Math.ceil(Math.max(sessions.at(-1).endMs, at + 1) / step) * step]
    : [start, end];
  range = [Math.max(start, range[0]), Math.min(end, range[1])];
  el('scrub').min = range[0]; el('scrub').max = range[1];
  el('startLabel').textContent = clock(range[0]).slice(0, 5);
  el('middleLabel').textContent = clock((range[0] + range[1]) / 2).slice(0, 5);
  el('endLabel').textContent = clock(range[1]).slice(0, 5);
  for (const camera of ['front', 'rear']) {
    const track = el(camera + 'Track');
    track.replaceChildren();
    for (const span of group(parts.filter(p => visible(p, camera)))) {
      const block = document.createElement('i');
      block.className = 'block';
      block.style.left = 100 * (span.startMs - range[0]) / (range[1] - range[0]) + '%';
      block.style.width = 100 * (span.endMs - span.startMs) / (range[1] - range[0]) + '%';
      track.append(block);
    }
    const needle = document.createElement('i'); needle.className = 'needle'; track.append(needle);
  }
}

function nextTime() { return parts.find(p => p.startMs > at && visible(p, layout))?.startMs; }
function renderTime() {
  const time = clock(at);
  el('clock').textContent = time;
  if (document.activeElement !== el('when') && document.activeElement !== el('go').querySelector('button')) el('when').value = time;
  if (!scrubbing) el('scrub').value = at;
  el('scrub').setAttribute('aria-valuetext', time + ' IST');
  const pct = 100 * Math.max(0, Math.min(1, (at - range[0]) / (range[1] - range[0])));
  all('.needle').forEach(n => n.style.left = 'min(calc(100% - 2px), ' + pct + '%)');
  for (const [i, button] of [...el('sessions').children].entries()) {
    button.classList.toggle('active', at >= sessions[i].startMs && at < sessions[i].endMs);
  }
  const part = partAt(parts, at), live = part && visible(part, layout);
  el('panels').hidden = !live;
  el('gapBox').hidden = !!live;
  el('play').disabled = !parts.some(p => visible(p, layout));
  const names = [];
  for (const panel of all('[data-cam]')) {
    const cam = panel.dataset.cam;
    panel.hidden = layout !== 'both' && layout !== cam;
    panel.querySelector('.missing-camera').hidden = !!part?.[cam];
    if (!panel.hidden && part?.[cam]) names.push(part[cam]);
  }
  el('filename').textContent = names.join('  /  ');
  if (!live) {
    const next = nextTime(), nextDate = dates.find(d => d > date);
    el('gapTitle').textContent = loading ? 'Loading recordings…' : !root ? 'Open a recording folder' : 'No footage at this time';
    el('nextLabel').textContent = loading ? '' : !root ? 'Select the folder containing your Qubo recordings.'
      : next !== undefined ? 'Next recording at ' + clock(next) + ' IST.'
      : nextDate ? 'Next date with recordings · ' + pretty(nextDate) : 'No later recordings for this camera.';
    el('nextFootage').hidden = loading || (!next && !nextDate);
    el('nextFootage').textContent = next ? 'Go to next recording' : 'Go to next date';
  }
  all('[data-view]').forEach(b => b.setAttribute('aria-pressed', String(b.dataset.view === layout)));
}

function seek(ms, play) {
  at = Math.max(dayStart(date), Math.min(dayStart(date) + DAY - 1, Math.round(ms)));
  if (at < range[0] || at > range[1]) renderTracks();
  renderTime();
  const selected = partAt(parts, at);
  if (selected && visible(selected, layout)) player.open(parts, layout, at, play);
  else { player.close(); message('No recording at ' + clock(at) + ' IST.'); }
}

function toggle() {
  if (loading) return;
  if (player.wantsPlay) { player.setPlaying(false); return; }
  if (player.ended) { seek(parts.find(p => visible(p, layout)).startMs, true); return; }
  if (player.run) { player.setPlaying(true); return; }
  const live = partAt(parts, at);
  const start = live && visible(live, layout) ? at : nextTime() ?? parts.find(p => visible(p, layout))?.startMs;
  if (start !== undefined) seek(start, true);
}

function exportLayout() { return document.querySelector('input[name=layout]:checked').value; }
function updateExport() {
  const mode = exportLayout(), available = parts.filter(p => visible(p, mode));
  el('exportDate').textContent = pretty(date, {day:'numeric', month:'long', year:'numeric'}) + ' · India Standard Time';
  const count = cam => new Set(available.map(p => p[cam]).filter(Boolean)).size;
  el('clipTotal').textContent = mode === 'both' ? count('front') + ' front + ' + count('rear') + ' rear' : count(mode) + ' ' + mode;
  el('runTime').textContent = duration(available.reduce((total, p) => total + p.endMs - p.startMs, 0));
  el('layoutHelp').textContent = (mode === 'both' ? 'Both cameras share one timeline. ' : 'The selected camera fills the frame. ') +
    'Gaps are skipped. Overlapping footage is included once.';
  el('save').disabled = !available.length || exporting;
}

el('openFolder').onclick = () => send('folder');
el('settings').onclick = () => send('settings');
el('installUpdate').onclick = () => send('installUpdate');
el('cancelExport').onclick = () => send('cancelExport');
el('prevMonth').onclick = () => shiftMonth(-1);
el('nextMonth').onclick = () => shiftMonth(1);
el('play').onclick = toggle;
el('speed').onchange = () => player.setRate(Number(el('speed').value));
el('go').onsubmit = event => {
  event.preventDefault();
  const [h, m, s = 0] = el('when').value.split(':').map(Number);
  seek(dayStart(date) + ((h * 60 + m) * 60 + s) * 1000, player.wantsPlay);
};
el('nextFootage').onclick = () => {
  const next = nextTime();
  if (next !== undefined) seek(next, false);
  else { const nextDate = dates.find(d => d > date); if (nextDate) selectDay(nextDate); }
};
all('[data-step]').forEach(b => b.onclick = () => seek(at + Number(b.dataset.step) * 1000, player.wantsPlay));
all('[data-view]').forEach(b => b.onclick = () => {
  if (layout === b.dataset.view) return;
  const position = player.timestamp ?? at, playing = player.wantsPlay;
  layout = b.dataset.view;
  seek(position, playing);
});
el('scrub').oninput = () => { scrubbing = true; at = Number(el('scrub').value); renderTime(); };
el('scrub').onchange = () => { scrubbing = false; seek(Number(el('scrub').value), player.wantsPlay); };
el('scrub').onpointercancel = () => { scrubbing = false; player.tick(); };
all('.track').forEach(track => track.onclick = e => {
  const box = track.getBoundingClientRect();
  seek(range[0] + (range[1] - range[0]) * (e.clientX - box.left) / box.width, player.wantsPlay);
});
el('openExport').onclick = () => {
  document.querySelector('input[name=layout][value=' + layout + ']').checked = true;
  updateExport(); el('exportDialog').showModal();
};
el('closeExport').onclick = () => el('exportDialog').close();
all('input[name=layout]').forEach(r => r.onchange = updateExport);
el('save').onclick = () => { el('exportDialog').close(); send('export', {date, layout:exportLayout()}); };
function applyTheme(light) {
  document.body.classList.toggle('light', light);
  el('theme').textContent = light ? '☾' : '☼';
  el('theme').setAttribute('aria-label', 'Switch to ' + (light ? 'dark' : 'light') + ' theme');
}
try { applyTheme(localStorage.getItem('theme') === 'light'); } catch { applyTheme(false); }
el('theme').onclick = () => {
  const light = !document.body.classList.contains('light'); applyTheme(light);
  try { localStorage.setItem('theme', light ? 'light' : 'dark'); } catch { /* Session theme still applies. */ }
};

bridge?.addEventListener('message', ({data}) => {
  switch (data.type) {
    case 'library': {
      const same = root && root === data.root;
      root = data.root || ''; dates = [...new Set(data.dates || [])].sort();
      el('rootName').textContent = root;
      selectDay(same && dates.includes(date) ? date : dates.at(-1) ?? dateOf(Date.now()));
      if (data.warning) message(data.warning);
      break;
    }
    case 'day': {
      if (data.date !== date) break;
      loading = false; parts = data.parts ?? [];
      at = parts.find(p => visible(p, layout))?.startMs ?? parts[0]?.startMs ?? dayStart(date);
      renderDay();
      if (parts.length) seek(at, false);
      else message('No recordings for this date.');
      break;
    }
    case 'status': message(data.message); break;
    case 'export':
      exporting = Boolean(data.active);
      el('exportStatus').hidden = false; el('exportMessage').textContent = data.message;
      el('exportProgress').hidden = !exporting;
      if (typeof data.progress === 'number') el('exportProgress').value = data.progress;
      else el('exportProgress').removeAttribute('value');
      el('cancelExport').hidden = !exporting;
      el('openExport').disabled = !parts.length || exporting;
      break;
    case 'version':
      el('version').textContent = 'v' + String(data.version).replace(/^v/i, '');
      el('installUpdate').hidden = !data.update;
      if (data.update) el('installUpdate').textContent = 'Update to v' + String(data.update).replace(/^v/i, '');
      break;
  }
});
renderDay();
send('ready');
