// Windows / Node 22+. Run against the built app with FFmpeg available on PATH.
// Exercises the shipping WebView2/FFmpeg bridge and samples decoded player frames.
import assert from 'node:assert/strict';
import {execFileSync, spawn} from 'node:child_process';
import {mkdtemp, mkdir, rm, stat, writeFile} from 'node:fs/promises';
import {tmpdir} from 'node:os';
import {basename, dirname, join, resolve} from 'node:path';
import {createServer} from 'node:net';
import {setTimeout as delay} from 'node:timers/promises';

if (process.argv[2] !== '--interactive') {
  console.log('This optional window test requires an interactive test desktop. Headless checks are described in release/README.md.');
  process.exit(0);
}
const exe = resolve(process.argv[3] || 'chatgpt/App/bin/Release/net8.0-windows/Qubo.exe');
await stat(exe);
const scratch = await mkdtemp(join(tmpdir(), 'qubo-webview-test-'));
const inputs = join(scratch, 'recordings');
const epoch = Date.parse('2026-01-15T10:00:00+05:30') / 1000;
async function clip(camera, offset, color, seconds) {
  const dir = join(inputs, camera);
  await mkdir(dir, {recursive:true});
  const prefix = camera === 'Front' ? 'H' : 'L';
  const file = join(dir, prefix + '1000_' + (epoch + offset) + '.mp4');
  execFileSync(process.env.QUBO_TEST_FFMPEG || 'ffmpeg', [
    '-nostdin', '-v', 'error', '-f', 'lavfi', '-i', 'color=c=' + color + ':size=128x72:rate=25',
    '-f', 'lavfi', '-i', 'sine=frequency=440:sample_rate=48000',
    '-t', String(seconds), '-c:v', 'libx264', '-pix_fmt', 'yuv420p', '-c:a', 'aac', file
  ], {windowsHide:true});
}

async function freePort() {
  const probe = createServer();
  await new Promise(resolve => probe.listen(0, '127.0.0.1', resolve));
  const port = probe.address().port;
  await new Promise(resolve => probe.close(resolve));
  return port;
}

async function until(read, label, timeout = 45000) {
  const deadline = Date.now() + timeout;
  let result, lastError;
  while (Date.now() < deadline) {
    try { result = await read(); if (result) return result; } catch (e) { lastError = e; }
    await delay(100);
  }
  throw new Error('Timed out waiting for ' + label + (lastError ? ': ' + lastError.message : ''));
}

function cdp(socket) {
  let id = 0;
  const pending = new Map();
  socket.addEventListener('close', () => {
    for (const {reject} of pending.values()) reject(new Error('The player closed its test connection.'));
    pending.clear();
  });
  socket.addEventListener('message', event => {
    const value = JSON.parse(event.data);
    if (pending.has(value.id)) {
      const {resolve, reject} = pending.get(value.id);
      pending.delete(value.id);
      if (value.error) reject(new Error(value.error.message));
      else resolve(value.result);
    }
  });
  async function command(method, params) {
    const key = ++id;
    if (socket.readyState !== WebSocket.OPEN) throw new Error('The test player is no longer connected.');
    const value = await new Promise((resolve, reject) => {
      const timer = setTimeout(() => { pending.delete(key); reject(new Error('The test player did not answer ' + method)); }, 10000);
      pending.set(key, {resolve: value => {clearTimeout(timer); resolve(value);}, reject: err => {clearTimeout(timer); reject(err);}});
      socket.send(JSON.stringify({id:key, method, params}));
    });
    return value;
  }
  const evaluate = async expression => {
    const value = await command('Runtime.evaluate', {expression, returnByValue:true, awaitPromise:true, userGesture:true});
    if (value.exceptionDetails) throw new Error(value.exceptionDetails.exception?.description ?? value.exceptionDetails.text);
    return value.result.value;
  };
  evaluate.command = command;
  return evaluate;
}

let proc, socket, evaluate;
try {
  await clip('Front', 0, 'red', 3);
  await clip('Front', 3, 'blue', 3);
  await clip('Front', 8, 'yellow', 3);
  await clip('Rear', 0, 'lime', 6);
  const port = await freePort();
  const browserArgs = '--remote-debugging-address=127.0.0.1 --remote-debugging-port=' + port + ' --autoplay-policy=no-user-gesture-required';
  proc = spawn(exe, [inputs], {windowsHide:true, stdio:['ignore','ignore','pipe'], env:{
    ...process.env, QUBO_DATA_DIRECTORY:join(scratch, 'profile'), WEBVIEW2_USER_DATA_FOLDER:join(scratch, 'webview'),
    WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS:browserArgs
  }});
  proc.stderr.on('data', b => process.stderr.write(b));
  proc.on('exit', (code, signal) => { if (!proc.killed) console.error('Native Qubo process exited with', code, signal); });
  const tab = await until(async () => {
    if (proc.exitCode !== null) throw new Error('Qubo exited with ' + proc.exitCode);
    const tabs = await (await fetch('http://127.0.0.1:' + port + '/json/list')).json();
    return tabs.find(t => t.url.startsWith('https://qubo.local/') && t.webSocketDebuggerUrl);
  }, 'the test WebView');
  socket = new WebSocket(tab.webSocketDebuggerUrl);
  await new Promise((resolve, reject) => { socket.addEventListener('open', resolve, {once:true}); socket.addEventListener('error', reject, {once:true}); });
  evaluate = cdp(socket);
  await until(() => evaluate("document.querySelector('#clock')?.textContent === '10:00:00' && !!document.querySelector('#film')?.videoWidth"), 'the first decoded front frame');
  await evaluate("document.querySelector('[data-view=both]').click()");
  await until(() => evaluate("document.querySelector('#status').textContent === 'Ready to play.' && document.querySelector('#film').videoWidth > 1000"), 'paired playback preparation');
  if (process.env.QUBO_SMOKE_SCREENSHOT) {
    const image = await evaluate.command('Page.captureScreenshot', {format:'png', fromSurface:true});
    await writeFile(process.env.QUBO_SMOKE_SCREENSHOT, Buffer.from(image.data, 'base64'));
  }
  await evaluate(`(() => {
    const film = document.getElementById('film');
    window.measure = {playing:false, interrupts:[], frames:[], source:film.currentSrc};
    const m = window.measure;
    for (const event of ['playing','pause','waiting','stalled','emptied','ended']) {
      film.addEventListener(event, () => {
        if (event === 'playing') m.playing = true;
        else if (m.playing) m.interrupts.push([event, film.currentTime]);
      });
    }
    const canvas = document.createElement('canvas'); canvas.width=4; canvas.height=1;
    const ctx = canvas.getContext('2d', {willReadFrequently:true});
    const frame = (_, info) => {
      if (m.playing) {
        ctx.drawImage(film,0,0,4,1);
        m.frames.push([info.mediaTime, [...ctx.getImageData(0,0,1,1).data], [...ctx.getImageData(3,0,1,1).data]]);
      }
      if (film.currentTime < 6.7) film.requestVideoFrameCallback(frame);
    };
    film.requestVideoFrameCallback(frame);
    document.getElementById('play').click();
  })()`);
  await until(() => evaluate("document.querySelector('#film').currentTime >= 6.5"), 'playback across the original file boundary and the true gap');
  const report = await evaluate(`({
    ...window.measure, sameSource: window.measure.source === document.querySelector('#film').currentSrc,
    clock: document.querySelector('#clock').textContent,
    missing: !document.querySelector('[data-cam=rear] .missing-camera').hidden
  })`);
  assert.equal(report.sameSource, true);
  assert.deepEqual(report.interrupts, []);
  assert.ok(report.frames.some(([t, [r,g,b], [rr,gg,bb]]) => t > .2 && t < 2.9 && r > 180 && g < 70 && b < 70 && gg > 180 && rr < 70 && bb < 70), 'red front and green rear');
  assert.ok(report.frames.some(([t, [r,g,b], [rr,gg,bb]]) => t > 3 && t < 5.9 && b > 180 && r < 70 && g < 70 && gg > 180 && rr < 70 && bb < 70), 'blue front and green rear');
  assert.equal(report.missing, true);
  assert.ok(report.clock >= '10:00:08' && report.clock <= '10:00:10', report.clock);
  await evaluate("document.getElementById('play').click(); document.getElementById('openExport').click()");
  assert.equal(await evaluate("document.querySelector('#clipTotal').textContent"), '3 front + 1 rear');
  assert.equal(await evaluate("document.querySelector('#runTime').textContent"), '0m 9s');
  await evaluate("document.getElementById('closeExport').click(); document.getElementById('theme').click()");
  assert.equal(await evaluate("document.body.classList.contains('light')"), true);
  await evaluate(`(() => {
    const jump = time => { document.getElementById('when').value=time; document.getElementById('go').requestSubmit(); };
    jump('10:00:01'); jump('10:00:04'); document.querySelector('[data-view=rear]').click(); jump('10:00:02');
  })()`);
  await until(() => evaluate("document.querySelector('#status').textContent === 'Ready to play.' && document.querySelector('#clock').textContent === '10:00:02' && document.querySelector('#film').videoWidth === 960"), 'rapid seeks to the final requested camera and time');
  await evaluate("document.getElementById('play').click()");
  await until(() => evaluate("document.querySelector('#film').currentTime > .35"), 'rear playback');
  const before = await evaluate("document.getElementById('clock').textContent");
  await evaluate("document.querySelector('[data-view=both]').click()");
  await until(() => evaluate("!document.querySelector('#film').paused && document.querySelector('#film').videoWidth > 1000"), 'switch cameras while playing');
  assert.ok(await evaluate("document.getElementById('clock').textContent") >= before);
  await evaluate("document.getElementById('play').click(); document.getElementById('when').value='10:00:07'; document.getElementById('go').requestSubmit()");
  assert.equal(await evaluate("!document.getElementById('gapBox').hidden"), true);
  await evaluate("document.getElementById('nextFootage').click()");
  await until(() => evaluate("document.querySelector('#status').textContent === 'Ready to play.' && document.querySelector('#clock').textContent === '10:00:08'"), 'next available recording');
  console.log('Native WebView2 playback passed. Adjacent clips and the real gap crossed without waiting, stalling or pausing; camera colors, IST time, missing-camera labels, full-day totals, theme, rapid seeks and live camera switching passed.');
} catch (error) {
  if (evaluate) {
    try { console.error(await evaluate("({status:document.getElementById('status')?.textContent, export:document.getElementById('exportMessage')?.textContent, clock:document.getElementById('clock')?.textContent, error:document.getElementById('film')?.error?.message})")); } catch { }
  }
  throw error;
} finally {
  socket?.close();
  if (proc && proc.exitCode === null) {
    proc.kill();
    await Promise.race([new Promise(resolve => proc.once('exit',resolve)), delay(2000)]);
  }
  if (dirname(scratch) === resolve(tmpdir()) && basename(scratch).startsWith('qubo-webview-test-')) {
    await rm(scratch, {recursive:true, force:true, maxRetries:10, retryDelay:250});
  }
}
