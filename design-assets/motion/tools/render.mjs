#!/usr/bin/env node
// Renders every movement of the SVG rig to 720x720 60 fps loops and posters. No npm packages.
import {spawn} from 'node:child_process';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import {fileURLToPath} from 'node:url';

const TOOLS = path.dirname(fileURLToPath(import.meta.url));
const RIG = path.join(TOOLS, '..');
const CHROME = process.env.CHROME || '/Applications/Google Chrome.app/Contents/MacOS/Google Chrome';
const FPS = 60, SIZE = 720, MARGIN = 0.08, BATCH = 20;
const APPEARANCES = {day: {bg: '#FFFAF6', contour: null}, dusk: {bg: '#362A3C', contour: '#FFF4F0'}};
const CODECS = {
  h264: crf => ['-c:v', 'libx264', '-preset', 'veryslow', '-tune', 'animation', '-crf', String(crf ?? 28),
    '-profile:v', 'high', '-g', '120', '-keyint_min', '120', '-sc_threshold', '0'],
  hevc: crf => ['-c:v', 'libx265', '-preset', 'slow', '-tune', 'animation', '-crf', String(crf ?? 23), '-tag:v', 'hvc1',
    '-x265-params', 'keyint=120:min-keyint=120:scenecut=0:open-gop=0:log-level=error'],
};

const options = {out: null, only: null, jobs: Math.max(1, Math.min(8, os.availableParallelism() - 2)), codec: 'h264', crf: null, posters: 'all', list: false};
for (let argv = process.argv.slice(2), i = 0; i < argv.length; i++) {
  const key = argv[i].replace(/^--/, '');
  if (key === 'list') { options.list = true; continue; }
  if (!(key in options) || argv[i + 1] === undefined) fail(`Unknown or incomplete option: ${argv[i]}`);
  options[key] = argv[++i];
}
function fail(message) { console.error(message); process.exit(2); }

const source = ['core', 'lower', 'focus', 'upper', 'middle', 'variants', 'flows']
  .map(name => path.join(RIG, `${name}.js`))
  .filter(file => fs.existsSync(file) || !file.endsWith('flows.js'))
  .map(file => fs.readFileSync(file, 'utf8')).join('\n;\n');
const moves = [...new Function(`${source}\n;return moves`)().values()]
  .map(({slug, seconds, cue}) => ({slug, seconds, cue}));
if (options.list) { process.stdout.write(JSON.stringify(moves)); process.exit(0); }

if (!options.out) fail('Usage: render.mjs --out DIR [--only slug,slug] [--jobs N] [--codec h264|hevc] [--crf N] [--posters only] | --list');
if (!CODECS[options.codec]) fail(`Unknown codec: ${options.codec}`);
const only = options.only?.split(',').filter(Boolean);
const unknown = (only || []).filter(slug => !moves.some(m => m.slug === slug));
if (unknown.length) fail(`Unknown slugs: ${unknown.join(', ')}`);
const queue = moves.filter(m => !only || only.includes(m.slug));
fs.mkdirSync(options.out, {recursive: true});

// Runs inside Chrome, after the rig source.
function page() {
  const canvas = size => { const c = document.createElement('canvas'); c.width = c.height = size; return c; };
  async function load(svg) {
    const image = new Image();
    image.src = 'data:image/svg+xml;charset=utf-8,' + encodeURIComponent(svg);
    await image.decode();
    return image;
  }
  const framed = (slug, t, box, size) => markup(moves.get(slug), t).replace(/viewBox="[^"]*" width="\d+" height="\d+"/,
    `viewBox="${box.join(' ')}" width="${size}" height="${size}"`);

  // One square viewBox that holds the whole cycle.
  window.measure = async (slug, frames, margin) => {
    const size = 420, world = [-140, -140, 840, 840], c = canvas(size), g = c.getContext('2d', {willReadFrequently: true});
    let left = size, top = size, right = -1, bottom = -1;
    for (let i = 0; i < frames; i += 2) {
      g.clearRect(0, 0, size, size);
      g.drawImage(await load(framed(slug, i / frames, world, size)), 0, 0);
      const data = g.getImageData(0, 0, size, size).data;
      for (let y = 0; y < size; y++) for (let x = 0; x < size; x++) {
        if (data[(y * size + x) * 4 + 3] < 9) continue;
        if (x < left) left = x; if (x > right) right = x; if (y < top) top = y; if (y > bottom) bottom = y;
      }
    }
    if (right < 0) throw Error('Empty drawing');
    if (left === 0 || top === 0 || right === size - 1 || bottom === size - 1) throw Error('Drawing leaves the measured area');
    const k = world[2] / size, x0 = world[0] + left * k, x1 = world[0] + (right + 1) * k;
    const y0 = world[1] + top * k, y1 = world[1] + (bottom + 1) * k;
    const side = Math.max(x1 - x0, y1 - y0) / (1 - 2 * margin);
    return [(x0 + x1 - side) / 2, (y0 + y1 - side) / 2, side, side];
  };

  window.render = async (slug, frames, from, to, box, size, looks) => {
    const art = canvas(size), tint = canvas(size), out = canvas(size);
    const a = art.getContext('2d'), s = tint.getContext('2d'), o = out.getContext('2d');
    const result = looks.map(() => []);
    for (let i = from; i < to; i++) {
      a.clearRect(0, 0, size, size);
      a.drawImage(await load(framed(slug, i / frames, box, size)), 0, 0);
      looks.forEach((look, n) => {
        o.clearRect(0, 0, size, size);
        if (look.bg) { o.fillStyle = look.bg; o.fillRect(0, 0, size, size); }
        if (look.contour) {
          s.globalCompositeOperation = 'source-over';
          s.clearRect(0, 0, size, size);
          s.drawImage(art, 0, 0);
          s.globalCompositeOperation = 'source-in';
          s.fillStyle = look.contour;
          s.fillRect(0, 0, size, size);
          for (let d = 0; d < 24; d++) o.drawImage(tint, 3 * Math.cos(d * Math.PI / 12), 3 * Math.sin(d * Math.PI / 12));
        }
        o.drawImage(art, 0, 0);
        result[n].push(out.toDataURL('image/png').slice(22));
      });
    }
    return result;
  };
}

const browsers = new Set();
const cleanup = () => { for (const b of browsers) b.close(); };
for (const signal of ['SIGINT', 'SIGTERM']) process.on(signal, () => { cleanup(); process.exit(130); });

async function startChrome() {
  const profile = fs.mkdtempSync(path.join(process.env.RENDER_TMP || os.tmpdir(), 'chrome-'));
  const child = spawn(CHROME, ['--headless=new', '--remote-debugging-port=0', `--user-data-dir=${profile}`,
    '--no-first-run', '--no-default-browser-check', '--disable-extensions', '--disable-background-networking',
    '--disable-component-update', '--disable-sync', '--force-color-profile=srgb', '--disable-gpu', 'about:blank'], {stdio: 'ignore'});
  const exited = new Promise(resolve => child.once('exit', resolve).once('error', resolve));
  const pending = new Map();
  let socket, id = 0;
  const browser = {
    close() { child.kill('SIGKILL'); browsers.delete(browser); },
    async dispose() {
      socket?.close(); browser.close(); await exited;
      fs.rmSync(profile, {recursive: true, force: true, maxRetries: 10, retryDelay: 100});
    },
    send(method, params) {
      return new Promise((resolve, reject) => {
        pending.set(++id, {resolve, reject});
        socket.send(JSON.stringify({id, method, params}));
      });
    },
    async run(expression) {
      const reply = await browser.send('Runtime.evaluate', {expression, awaitPromise: true, returnByValue: true});
      if (reply.exceptionDetails) throw Error(reply.exceptionDetails.exception?.description || reply.exceptionDetails.text);
      return reply.result.value;
    },
  };
  browsers.add(browser);
  const portFile = path.join(profile, 'DevToolsActivePort');
  let target;
  for (let attempt = 0; attempt < 300 && !target; attempt++) {
    await new Promise(r => setTimeout(r, 100));
    if (!fs.existsSync(portFile)) continue;
    const port = fs.readFileSync(portFile, 'utf8').split('\n')[0];
    if (port) target = await fetch(`http://127.0.0.1:${port}/json/list`).then(r => r.json()).then(l => l.find(t => t.type === 'page')).catch(() => null);
  }
  if (!target) { await browser.dispose(); throw Error('Chrome did not start'); }
  socket = new WebSocket(target.webSocketDebuggerUrl);
  await new Promise((resolve, reject) => { socket.onopen = resolve; socket.onerror = reject; });
  socket.onmessage = ({data}) => {
    const message = JSON.parse(data), call = pending.get(message.id);
    if (!call) return;
    pending.delete(message.id);
    message.error ? call.reject(Error(message.error.message)) : call.resolve(message.result);
  };
  socket.onclose = () => { for (const call of pending.values()) call.reject(Error('Chrome connection closed')); pending.clear(); };
  await browser.run(`${source}\n;Object.assign(window,{moves,markup});(${page})();true`);
  return browser;
}

function encoder(file) {
  const child = spawn('ffmpeg', ['-hide_banner', '-loglevel', 'error', '-y', '-f', 'image2pipe', '-framerate', String(FPS), '-c:v', 'png', '-i', '-',
    '-vf', 'scale=out_color_matrix=bt709:out_range=tv:flags=accurate_rnd+full_chroma_int,format=yuv420p,setparams=color_primaries=bt709:color_trc=bt709:colorspace=bt709:range=tv',
    ...CODECS[options.codec](options.crf), '-color_primaries', 'bt709', '-color_trc', 'bt709', '-colorspace', 'bt709', '-color_range', 'tv',
    '-an', '-map_metadata', '-1', '-movflags', '+faststart', '-f', 'mp4', file], {stdio: ['pipe', 'ignore', 'pipe']});
  let errors = '';
  child.stderr.on('data', d => errors += d);
  child.stdin.on('error', () => {});
  const done = new Promise((resolve, reject) => {
    child.on('error', reject);
    child.on('close', code => code === 0 ? resolve() : reject(Error(`ffmpeg failed: ${errors.trim()}`)));
  });
  done.catch(() => {});
  return {
    child, done,
    write: buffer => new Promise(resolve => child.stdin.write(buffer, () => resolve())),
    end: () => { child.stdin.end(); return done; },
  };
}

// Lossless recompression: same pixels as the drawing, about a fifth smaller.
function writePoster(file, png) {
  return new Promise((resolve, reject) => {
    const child = spawn('ffmpeg', ['-hide_banner', '-loglevel', 'error', '-y', '-f', 'image2pipe', '-c:v', 'png', '-i', '-',
      '-pred', 'mixed', '-compression_level', '100', '-frames:v', '1', '-update', '1', '-c:v', 'png', '-f', 'image2', file], {stdio: ['pipe', 'ignore', 'inherit']});
    child.on('error', reject);
    child.on('close', code => code === 0 ? resolve() : reject(Error('ffmpeg could not write the poster')));
    child.stdin.on('error', () => {});
    child.stdin.end(png);
  });
}

async function renderMove(browser, move) {
  const frames = Math.round(move.seconds * FPS), looks = Object.entries(APPEARANCES);
  const files = looks.map(([look]) => ({
    video: path.join(options.out, `exercise_${move.slug}_${look}_loop.mp4`),
    poster: path.join(options.out, `exercise_${move.slug}_${look}_poster.png`),
  }));
  const postersOnly = options.posters === 'only';
  const encoders = postersOnly ? [] : files.map(f => encoder(`${f.video}.part`));
  try {
    const slug = JSON.stringify(move.slug);
    const box = await browser.run(`measure(${slug},${frames},${MARGIN})`);
    // The poster is frame 0 without the page colour, so a list can put it on its own tile.
    const clear = await browser.run(`render(${slug},${frames},0,1,${JSON.stringify(box)},${SIZE},${JSON.stringify(looks.map(l => ({...l[1], bg: null})))})`);
    await Promise.all(files.map((f, n) => writePoster(postersOnly ? f.poster : `${f.poster}.part`, Buffer.from(clear[n][0], 'base64'))));
    if (postersOnly) return;
    for (let from = 0; from < frames; from += BATCH) {
      const batch = await browser.run(`render(${slug},${frames},${from},${Math.min(frames, from + BATCH)},${JSON.stringify(box)},${SIZE},${JSON.stringify(looks.map(l => l[1]))})`);
      await Promise.all(batch.map(async (list, n) => {
        const buffers = list.map(data => Buffer.from(data, 'base64'));
        for (const buffer of buffers) await encoders[n].write(buffer);
      }));
    }
    await Promise.all(encoders.map(e => e.end()));
    for (const file of files.flatMap(f => [f.video, f.poster])) fs.renameSync(`${file}.part`, file);
  } catch (error) {
    encoders.forEach(e => e.child.kill('SIGKILL'));
    // A failed movement leaves nothing behind, so check.py reports it as missing.
    for (const file of files.flatMap(f => [f.video, f.poster])) for (const name of [file, `${file}.part`]) fs.rmSync(name, {force: true});
    throw error;
  }
}

const started = Date.now(), failures = [], total = queue.length;
let finished = 0;
await Promise.all(Array.from({length: Math.min(Number(options.jobs) || 1, total)}, async () => {
  let browser;
  try {
    while (queue.length) {
      const move = queue.shift();
      try {
        browser ??= await startChrome();
        await renderMove(browser, move);
        console.log(`[${++finished}/${total}] ${move.slug}`);
      } catch (error) {
        failures.push(`${move.slug}: ${error.message}`);
        console.error(`FAILED ${move.slug}: ${error.message}`);
        await browser?.dispose();
        browser = undefined;
      }
    }
  } finally {
    await browser?.dispose();
  }
}));
console.log(`${finished}/${total} movements in ${((Date.now() - started) / 1000).toFixed(1)} s (${options.codec})`);
if (failures.length) { console.error(`Failures:\n${failures.join('\n')}`); process.exit(1); }
