import { fragments, playbackPlan, recordingTime } from './timeline.mjs';

const MIME = 'video/mp4; codecs="avc1.42C01F,flac"';

function waitFor(target, event, signal, action) {
  return new Promise((resolve, reject) => {
    if (signal.aborted) { reject(signal.reason); return; }
    const clean = () => {
      target.removeEventListener(event, done);
      target.removeEventListener('error', failed);
      signal.removeEventListener('abort', aborted);
    };
    const done = () => { clean(); resolve(); };
    const failed = () => { clean(); reject(new Error('The video decoder rejected a recording segment.')); };
    const aborted = () => { clean(); reject(signal.reason); };
    target.addEventListener(event, done, {once: true});
    target.addEventListener('error', failed, {once: true});
    signal.addEventListener('abort', aborted, {once: true});
    try { action?.(); } catch (error) { clean(); reject(error); }
  });
}

function delay(ms, signal) {
  return new Promise((resolve, reject) => {
    signal.throwIfAborted();
    const aborted = () => { clearTimeout(timer); reject(signal.reason); };
    const timer = setTimeout(() => { signal.removeEventListener('abort', aborted); resolve(); }, ms);
    signal.addEventListener('abort', aborted, {once: true});
  });
}

// One decoder, one audio clock and one SourceBuffer for the entire play session.
// A seek or layout change starts a fresh session and invalidates all old work.
export class Playback {
  constructor(video, events) {
    this.video = video;
    this.events = events;
    this.rate = 1;
    this.run = null;
    video.addEventListener('timeupdate', () => this.tick());
    video.addEventListener('playing', () => { if (this.run) this.events.message('Playing recordings.'); });
    video.addEventListener('ended', () => {
      if (!this.run || !video.ended) return;
      this.tick();
      this.run.wantsPlay = false;
      this.events.intent(false);
      this.events.ended();
    });
    video.addEventListener('error', () => {
      if (this.run && video.error) this.fail(this.run, new Error(video.error.message || 'Video playback failed.'));
    });
  }

  get wantsPlay() { return this.run?.wantsPlay ?? false; }
  get ended() { return !!this.run && this.video.ended; }
  get timestamp() { return this.run ? recordingTime(this.run.plan, this.video.currentTime) : null; }
  tick() { const ms = this.timestamp; if (ms !== null) this.events.time(ms); }

  close() {
    const run = this.run;
    this.run = null;
    if (run) {
      this.events.reset();
      run.controller.abort();
      this.video.pause();
      this.video.removeAttribute('src');
      this.video.load();
      if (run.url) URL.revokeObjectURL(run.url);
    }
    this.events.intent(false);
  }

  open(parts, layout, wall, autoplay) {
    this.close();
    const plan = playbackPlan(parts, layout, wall);
    if (!plan.length) return;
    const run = {plan, layout, wantsPlay: autoplay, ready: false, controller: new AbortController()};
    this.run = run;
    this.events.intent(autoplay);
    this.events.message(autoplay ? 'Buffering upcoming footage…' : 'Loading selected frame…');
    this.fill(run).catch(error => this.fail(run, error));
  }

  fail(run, error) {
    if (this.run !== run || run.controller.signal.aborted) return;
    this.tick();
    this.close();
    this.events.message('Playback stopped. ' + error.message + ' Press Play to retry.');
  }

  setPlaying(play) {
    const run = this.run;
    if (!run) return;
    run.wantsPlay = play;
    this.events.intent(play);
    if (play && run.ready) this.start(run);
    if (!play) {
      this.video.pause();
      this.events.message('Paused.');
    }
  }

  setRate(rate) {
    this.rate = rate;
    this.video.playbackRate = rate;
  }

  start(run) {
    this.video.playbackRate = this.rate;
    this.video.play().catch(error => {
      if (this.run !== run || !run.wantsPlay || error.name === 'AbortError') return;
      run.wantsPlay = false;
      this.events.intent(false);
      this.events.message('Press Play to start. ' + error.message);
    });
  }

  async fetchFragment(layout, chunk, signal) {
    const {start, end} = chunk;
    const response = await fetch('/media/' + layout + '/' + start + '/' + end, {signal, cache: 'no-store'});
    if (!response.ok) {
      const detail = (await response.text()).slice(0, 260);
      throw new Error(detail || 'The recording could not be read (' + response.status + ').');
    }
    return response.arrayBuffer();
  }

  async fill(run) {
    if (!window.MediaSource || !MediaSource.isTypeSupported(MIME)) {
      throw new Error('The Windows media runtime cannot decode H.264 and FLAC. Check WebView2 and Windows Media Features.');
    }
    const {signal} = run.controller;
    const source = new MediaSource();
    run.url = URL.createObjectURL(source);
    await waitFor(source, 'sourceopen', signal, () => { this.video.src = run.url; });
    const buffer = source.addSourceBuffer(MIME);
    buffer.mode = 'segments';
    const iterator = fragments(run.plan);
    const pending = [];
    let next = iterator.next();
    while (!next.done || pending.length) {
      signal.throwIfAborted();
      const current = this.video.currentTime;
      // Trim regularly even on large days, well before Chromium's quota.
      if (current > 20 && buffer.buffered.length && buffer.buffered.start(0) < current - 20) {
        await waitFor(buffer, 'updateend', signal, () => buffer.remove(0, current - 12));
      }
      const maxAhead = run.wantsPlay ? 24 * this.rate : 10;
      // Two ordered requests let a slower source file open while its predecessor decodes.
      // Store errors as results until consumed so an out-of-order failure is never unhandled.
      while (!next.done && pending.length < 2 && next.value.offset <= current + maxAhead) {
        const chunk = next.value;
        const result = this.fetchFragment(run.layout, chunk, signal).then(bytes => ({bytes}), error => ({error}));
        pending.push({chunk, result});
        next = iterator.next();
      }
      if (!pending.length) { await delay(160, signal); continue; }
      const {chunk, result} = pending.shift();
      const {bytes, error} = await result;
      if (error) throw error;
      signal.throwIfAborted();
      // The encoder starts both tracks at zero and sends an independent IDR.
      // Explicit wall-derived offsets prevent a partial last frame from shifting the next original.
      buffer.timestampOffset = chunk.offset;
      await waitFor(buffer, 'updateend', signal, () => buffer.appendBuffer(bytes));
      const appended = chunk.offset + (chunk.end - chunk.start) / 1000;
      const startupBuffer = 7.68 * (run.wantsPlay ? this.rate : 1);
      if (!run.ready && (appended >= startupBuffer || (next.done && !pending.length))) {
        run.ready = true;
        if (run.wantsPlay) this.start(run);
        else this.events.message('Ready to play.');
      }
    }
    signal.throwIfAborted();
    if (source.readyState === 'open') source.endOfStream();
  }
}
