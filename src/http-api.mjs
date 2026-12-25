import { saveReplay, validateReplay } from './replays.mjs';
import { adminAuth } from './admin-auth.mjs';
import { report,rebuild } from './analysis.mjs';
import { createServer } from 'node:http';
import { readFileSync } from 'node:fs';
import { open, readFile, stat } from 'node:fs/promises';
import { pipeline } from 'node:stream/promises';
import { statistics } from './statistics.mjs';
import { timingSafeEqual } from 'node:crypto';
import { promisify } from 'node:util';
import { gunzip } from 'node:zlib';
import { MAX_BODY, PLAYER_SLOTS, SOURCES, VERSION, validateBatch } from './protocol.mjs';
import { databaseStatus, live, persistBatch, recentMatches } from './store.mjs';

const decompress = promisify(gunzip);
const adminView = readFileSync(new URL('./admin.html', import.meta.url));
const adminScript = readFileSync(new URL('./admin-ui.mjs', import.meta.url));

function adminAsset(res, type, body) {
  res.writeHead(200, {
    'content-type': type,
    'cache-control': 'no-store',
    'referrer-policy': 'no-referrer',
    'x-content-type-options': 'nosniff',
    'content-security-policy': "default-src 'none'; script-src 'self'; style-src 'unsafe-inline'; connect-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'; img-src data:",
  }).end(body);
}

function json(res, code, body) {
  res.writeHead(code, {
    'content-type': 'application/json; charset=utf-8',
    'cache-control': 'no-store',
    'x-content-type-options': 'nosniff',
  }).end(Buffer.isBuffer(body) ? body : JSON.stringify(body));
}

// Keep large reads out of the upload path. Share only concurrent requests,
// never a cached response from an earlier match.
function readLane() {
  const pending = new Map();
  let tail = Promise.resolve();
  let clients = 0;
  return async (res, key, read) => {
    if (clients >= 8) return json(res, 503, {error:'Auswertung ausgelastet. Bitte erneut versuchen.'});
    clients++;
    try {
      let job = pending.get(key);
      if (!job) {
        job = tail.then(async () => Buffer.from(JSON.stringify(await read())))
          .finally(() => pending.delete(key));
        pending.set(key, job);
        tail = job.then(() => {}, () => {});
      }
      const body = await job;
      if (!res.destroyed) json(res,200,body);
    } finally { clients--; }
  };
}

function hasToken(header, token) {
  if (!header?.startsWith('Bearer ')) return false;
  const candidate = Buffer.from(header.slice(7));
  const expected = Buffer.from(token);
  return candidate.length === expected.length && timingSafeEqual(candidate, expected);
}

async function batchBody(req, validate = validateBatch, limit = MAX_BODY) {
  if (req.headers['content-type'] !== 'application/json' || req.headers['content-encoding'] !== 'gzip') {
    return { status: 415 };
  }
  if (Number(req.headers['content-length']) > limit) return { status: 413 };
  const chunks = [];
  let bytes = 0;
  for await (const chunk of req.iterator({ destroyOnReturn: false })) {
    bytes += chunk.length;
    if (bytes > limit) return { status: 413 };
    chunks.push(chunk);
  }
  try {
    const payload = await decompress(Buffer.concat(chunks), { maxOutputLength: limit });
    const input = JSON.parse(payload.toString('utf8'));
    if (input?.version !== VERSION) return { status: 409 };
    const batch = validate(input);
    return batch ? { batch } : { status: 422 };
  } catch (error) {
    return { status: error.code === 'ERR_BUFFER_TOO_LARGE' ? 413 : 400 };
  }
}

function nowPlaying(input) {
  if (input.track === null) return { track: null };
  const { title, artist } = input.track ?? {};
  if (![title, artist].every(v => typeof v === 'string' && v.length <= 256 && !/\p{Cc}/u.test(v))
      || !title.trim()) return null;
  return { track: { title: title.trim(), artist: artist.trim() } };
}

function monitorProcess() {
  const history = [];
  let cpu = process.cpuUsage(), since = performance.now();
  function sample() {
    const now = performance.now(), usage = process.cpuUsage();
    const percent = (usage.user - cpu.user + usage.system - cpu.system) / (10 * (now - since));
    since = now;
    cpu = usage;
    history.push({at: Date.now(), rss: process.memoryUsage.rss(), cpu: Math.round(percent * 10) / 10});
    if (history.length > 360) history.shift();
  }
  const timer = setInterval(sample, 60_000).unref();
  return {
    stop: () => clearInterval(timer),
    snapshot() {
      const {rss, heapUsed} = process.memoryUsage();
      return {rss, heapUsed, peak: process.resourceUsage().maxRSS * 1024, history};
    }
  };
}

export function apiServer(pool, { tokens, adminToken, updates = new URL('../updates/', import.meta.url) }) {
  const admin = adminAuth(pool, adminToken);
  async function publishedUpdate() {
    try {
      const info = JSON.parse(await readFile(new URL('manifest.json', updates), 'utf8'));
      if (typeof info?.version !== 'string' || !/^\d+\.\d+\.\d+$/.test(info.version)) return null;
      const file = await stat(new URL('RocketViewer.exe', updates));
      return file.isFile() && file.size > 0 && file.size === info.size ? info : null;
    } catch (error) {
      if (error.code === 'ENOENT' || error instanceof SyntaxError) return null;
      throw error;
    }
  }
  async function updatePolicy(info) {
    const row = (await pool.query('SELECT target_version FROM windows_updates')).rows[0];
    const updateVersion = info?.version ?? null;
    const updateMode = row?.target_version === null ? 'required'
      : updateVersion && row?.target_version === updateVersion ? 'once' : 'optional';
    return { updateVersion, updateMode, updatesRequired: updateMode !== 'optional' };
  }
  const playing = new Map();
  const analysisRead = readLane(), statsRead = readLane();
  let generation = 0;
  let ingesting = 0;
  let rebuilding = false, processed=0, failed=false;
  function refresh(force=false) {
    if (rebuilding) return;
    rebuilding = true;
    processed=0;
    failed=false;
    rebuild(pool,n=>{processed+=n;},force).catch(()=>{
      failed=true;
      console.error('Analyse konnte nicht aktualisiert werden.');
    }).finally(()=>{ rebuilding=false; });
  }
  refresh();
  const monitor = monitorProcess();
  const server = createServer({ requestTimeout: 15000, headersTimeout: 10000 }, async (req, res) => {
    const closeWith = (code, error) => {
      res.setHeader('connection', 'close');
      json(res, code, { error });
    };
    try {
      const url = new URL(req.url, 'http://rocket.invalid');
      if (req.method === 'GET' && url.pathname === '/health') {
        await pool.query('SELECT 1');
        return json(res, 200, { status: 'bereit' });
      }
      if (req.method === 'GET' && (url.pathname === '/admin' || url.pathname === '/admin/')) {
        return adminAsset(res, 'text/html; charset=utf-8', adminView);
      }
      if (req.method === 'GET' && url.pathname === '/admin/admin-ui.mjs') {
        return adminAsset(res, 'text/javascript; charset=utf-8', adminScript);
      }
      if (req.method === 'POST' && ['/admin/login', '/admin/password'].includes(url.pathname)) {
        return await admin.authenticate(req, url.pathname === '/admin/password', (code, data) =>
          code === 200 ? json(res, code, data) : closeWith(code, 'Anmeldung oder Passwortänderung fehlgeschlagen.'));
      }
      if (req.method === 'POST' && url.pathname === '/admin/logout') {
        admin.logout(req);
        return json(res, 200, {});
      }
      if (url.pathname.startsWith('/admin/') && !await admin.authorized(req))
        return closeWith(401, 'Anmeldung erforderlich.');
      if (req.method === 'POST' && url.pathname === '/admin/rebuild') {
        if (!rebuilding) refresh(true);
        return json(res,202,{rebuilding:true});
      }
      if (req.method === 'POST' && url.pathname === '/admin/windows-updates') {
        const mode = url.searchParams.get('mode');
        if (!['required', 'optional', 'once'].includes(mode)) return closeWith(400, 'Ungültiger Updatemodus.');
        const info = await publishedUpdate();
        if (mode === 'once' && (!info || info.version !== url.searchParams.get('version')))
          return closeWith(409, 'Die Version ist nicht mehr verfügbar.');
        if (mode === 'optional') await pool.query('DELETE FROM windows_updates');
        else await pool.query(`INSERT INTO windows_updates (required, target_version) VALUES (true, $1)
          ON CONFLICT (required) DO UPDATE SET target_version = excluded.target_version`,
          [mode === 'once' ? info.version : null]);
        return json(res, 200, await updatePolicy(info));
      }
      if (req.method === 'GET' && url.pathname === '/admin/status') {
        return json(res, 200, { version: VERSION, rebuilding, processed, failed, active_uploads: ingesting,
          ...await updatePolicy(await publishedUpdate()), runtime: monitor.snapshot(), ...(await databaseStatus(pool)) });
      }
      const player = PLAYER_SLOTS.find(key => hasToken(req.headers.authorization, tokens[key]));
      if (!player) return closeWith(401, 'Anmeldung erforderlich.');
      if (req.method === 'GET' && ['/api/updates/manifest.json', '/api/updates/RocketViewer.exe'].includes(url.pathname)) {
        if (url.pathname.endsWith('manifest.json')) {
          const info = await publishedUpdate();
          if (!info) return closeWith(404, 'Kein vollständiges Update veröffentlicht.');
          if ((await updatePolicy(info)).updatesRequired) res.setHeader('X-RV-Update-Required', '1');
          return json(res, 200, info);
        }
        const file = await open(new URL('RocketViewer.exe', updates))
          .catch(error => { if (error.code !== 'ENOENT') throw error; });
        if (!file) return closeWith(404, 'Kein Update veröffentlicht.');
        try {
          const { size } = await file.stat();
          res.writeHead(200, {
            'Content-Type': 'application/octet-stream',
            'Content-Length': size, 'Cache-Control': 'private, no-store'
          });
          await pipeline(file.createReadStream(), res).catch(() => res.destroy());
        } finally { await file.close(); }
        return;
      }
      if (url.pathname === '/api/now-playing' && ['GET', 'POST'].includes(req.method)) {
        if (req.method === 'POST') {
          const {batch, status} = await batchBody(req, nowPlaying, 4096);
          if (!batch) return closeWith(status, 'Ungültige Titelangabe.');
          clearTimeout(playing.get(player)?.timer);
          playing.delete(player);
          if (batch.track) {
            const timer = setTimeout(() => playing.delete(player), 15000).unref();
            playing.set(player, {track: batch.track, timer});
          }
        }
        const peer = PLAYER_SLOTS.find(slot => slot !== player);
        return json(res, 200, {track: playing.get(peer)?.track ?? null});
      }
      const source = url.searchParams.get('source');
      if (req.method === 'GET' && url.pathname === '/api/version') return json(res, 200, { version: VERSION });
      if (req.method === 'GET' && url.pathname === '/api/analysis' && SOURCES.includes(source)) {
        const offset = Number(url.searchParams.get('offset'));
        if (!Number.isSafeInteger(offset)||offset<0) return closeWith(400,'Ungültige Seite.');
        return await analysisRead(res, `${generation}:${source}:${offset}`, () => report(pool,source,offset));
      }
      if (req.method === 'GET' && url.pathname === '/api/live' && SOURCES.includes(source)) {
        return json(res, 200, { players: await live(pool, source, player) });
      }
      if (req.method === 'GET' && url.pathname === '/api/performance' && SOURCES.includes(source)) {
        return await statsRead(res, `${generation}:${source}:performance`, async () => {
          const {totals}=await statistics(pool,source,null,null,false,true);
          return {totals};
        });
      }
      if (req.method === 'GET' && url.pathname === '/api/statistics' && SOURCES.includes(source)) {
        const period = url.searchParams.get('days') ?? '30';
        const category = url.searchParams.get('category');
        if (!['7', '30', '90', 'all'].includes(period) ||
          (category !== null && !['casual', 'ranked', 'turnier'].includes(category))) {
          return json(res, 400, { error: 'Unbekannter Statistikfilter.' });
        }
        const samples = url.searchParams.get('samples') === '1';
        return await statsRead(res, `${generation}:${source}:${period}:${category}:${samples}`, () =>
          statistics(pool, source, period === 'all' ? null : Number(period), category, samples));
      }
      if (req.method === 'GET' && url.pathname === '/api/matches' && SOURCES.includes(source)) {
        return json(res, 200, { matches: await recentMatches(pool, source) });
      }
      if (req.method === 'GET' && url.pathname === '/api/replays') {
        const { rows } = await pool.query('SELECT match_guid AS id, revision FROM replay_sources WHERE uploader=$1', [player]);
        return json(res, 200, { replays: rows });
      }
      const replay = url.pathname === '/api/replays';
      if (req.method !== 'POST' || (!replay && url.pathname !== '/api/batches')) return closeWith(404, 'Unbekannte Route.');
      if (ingesting >= 8) return closeWith(503, 'Server ausgelastet.');
      ingesting++;
      try {
        const { batch, status } = await batchBody(req, replay ? validateReplay : validateBatch);
        if (!batch) return closeWith(status, 'Upload ungültig oder inkompatibel.');
        if (replay) await saveReplay(pool, player, batch);
        else if (!await persistBatch(pool, player, batch)) return closeWith(422, 'Abweichender Inhalt für dieselbe Paket-ID.');
        generation++;
        return json(res, 200, { id: batch.id, committed: true });
      } finally {
        ingesting--;
      }
    } catch (error) {
      if (!res.headersSent && !res.destroyed) closeWith(503, 'Server vorübergehend nicht verfügbar.');
      console.error('Eine Serveranfrage konnte nicht verarbeitet werden.');
    }
  });
  server.once('close', () => {
    monitor.stop();
    for (const item of playing.values()) clearTimeout(item.timer);
    playing.clear();
  });
  return server;
}
