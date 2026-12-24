import { saveReplay, validateReplay } from './replays.mjs';
import { report,rebuild } from './analysis.mjs';
import { createServer } from 'node:http';
import { readFileSync } from 'node:fs';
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
  }).end(JSON.stringify(body));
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

export function apiServer(pool, { tokens, adminToken }) {
  const playing = new Map();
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
  return createServer({ requestTimeout: 15000, headersTimeout: 10000 }, async (req, res) => {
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
      if (req.method === 'POST' && url.pathname === '/admin/rebuild') {
        if (!hasToken(req.headers.authorization,adminToken)) return closeWith(401,'Anmeldung erforderlich.');
        if (!rebuilding) refresh(true);
        return json(res,202,{rebuilding:true});
      }
      if (req.method === 'GET' && url.pathname === '/admin/status') {
        if (!hasToken(req.headers.authorization, adminToken)) return closeWith(401, 'Anmeldung erforderlich.');
        return json(res, 200, { version: VERSION, rebuilding, processed, failed, active_uploads: ingesting, ...(await databaseStatus(pool)) });
      }
      const player = PLAYER_SLOTS.find(key => hasToken(req.headers.authorization, tokens[key]));
      if (!player) return closeWith(401, 'Anmeldung erforderlich.');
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
        return json(res,200,await report(pool,source,offset));
      }
      if (req.method === 'GET' && url.pathname === '/api/live' && SOURCES.includes(source)) {
        return json(res, 200, { players: await live(pool, source, player) });
      }
      if (req.method === 'GET' && url.pathname === '/api/performance' && SOURCES.includes(source)) {
        const {totals}=await statistics(pool,source,null,null);
        return json(res,200,{totals});
      }
      if (req.method === 'GET' && url.pathname === '/api/statistics' && SOURCES.includes(source)) {
        const period = url.searchParams.get('days') ?? '30';
        const category = url.searchParams.get('category');
        if (!['7', '30', '90', 'all'].includes(period) ||
          (category !== null && !['casual', 'ranked', 'turnier'].includes(category))) {
          return json(res, 400, { error: 'Unbekannter Statistikfilter.' });
        }
        return json(res, 200, await statistics(pool, source, period === 'all' ? null : Number(period), category,
          url.searchParams.get('samples') === '1'));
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
        return json(res, 200, { id: batch.id, committed: true });
      } finally {
        ingesting--;
      }
    } catch (error) {
      if (!res.headersSent && !res.destroyed) closeWith(503, 'Server vorübergehend nicht verfügbar.');
      console.error('Eine Serveranfrage konnte nicht verarbeitet werden.');
    }
  });
}
