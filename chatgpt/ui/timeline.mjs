// All recording times use Unix milliseconds. IST has no daylight-saving transitions.
export const DAY = 86_400_000;
const IST = 19_800_000;
export const two = value => String(value).padStart(2, '0');
export const dateOf = ms => new Date(ms + IST).toISOString().slice(0, 10);
export const dayStart = date => Date.parse(date + 'T00:00:00+05:30');
export const clock = ms => new Date(Math.floor(ms) + IST).toISOString().slice(11, 19);
export const visible = (part, layout) => Boolean(layout === 'both' ? part.front || part.rear : part[layout]);

export function pretty(date, options = { weekday: 'long', day: 'numeric', month: 'long' }) {
  return new Date(date + 'T12:00:00Z').toLocaleDateString('en-GB', { ...options, timeZone: 'UTC' });
}

export function duration(ms) {
  const sec = Math.round(ms / 1000);
  return [sec >= 3600 ? Math.floor(sec / 3600) + 'h' : '', Math.floor(sec / 60) % 60 + 'm', sec % 60 + 's'].filter(Boolean).join(' ');
}

// Half-open intervals ensure an exact clip boundary selects the new recording.
export function partAt(parts, ms) {
  let lo = 0, hi = parts.length;
  while (lo < hi) {
    const mid = (lo + hi) >>> 1;
    if (parts[mid].endMs <= ms) lo = mid + 1;
    else hi = mid;
  }
  const part = parts[lo];
  return part && part.startMs <= ms ? part : null;
}

export function group(parts, gap = 0) {
  const groups = [];
  for (const {startMs, endMs} of parts) {
    const last = groups.at(-1);
    if (last && startMs <= last.endMs + gap) last.endMs = Math.max(last.endMs, endMs);
    else groups.push({startMs, endMs});
  }
  return groups;
}

export function playbackPlan(parts, layout, start) {
  const plan = [];
  let elapsedMs = 0;
  for (const part of parts) {
    if (part.endMs <= start || !visible(part, layout)) continue;
    const startMs = Math.max(start, part.startMs);
    plan.push({ startMs, endMs: part.endMs, elapsedMs });
    elapsedMs += part.endMs - startMs;
  }
  return plan;
}

export function recordingTime(plan, mediaSeconds) {
  if (!plan.length) return null;
  const ms = Math.round(mediaSeconds * 1000);
  let lo = 0, hi = plan.length - 1;
  while (lo < hi) {
    const mid = (lo + hi + 1) >>> 1;
    if (plan[mid].elapsedMs <= ms) lo = mid;
    else hi = mid - 1;
  }
  const span = plan[lo];
  return Math.min(span.endMs - 1, span.startMs + Math.max(0, ms - span.elapsedMs));
}

// Keep chunks short enough for a quick seek and long enough for efficient prebuffering.
// Fold short remainders into the last fetch to avoid starting an extra encoder.
export function* fragments(plan) {
  const chunkMs = 3840;
  for (const span of plan) {
    for (let start = span.startMs; start < span.endMs;) {
      const remaining = span.endMs - start;
      const end = remaining < chunkMs + 400 ? span.endMs : start + chunkMs;
      yield { start, end, offset: (span.elapsedMs + start - span.startMs) / 1000 };
      start = end;
    }
  }
}
