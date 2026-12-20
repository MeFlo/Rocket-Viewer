import { randomUUID } from 'node:crypto';
import { execFile } from 'node:child_process';
import { mkdir, readFile } from 'node:fs/promises';
import { createServer } from 'node:http';
import { homedir } from 'node:os';
import { join } from 'node:path';
import { setTimeout as sleep } from 'node:timers/promises';
import { promisify } from 'node:util';
import { gzipSync } from 'node:zlib';
import { Capture } from './capture.mjs';
import { clientConfig } from './client-config.mjs';
import { VERSION, decodeGamePacket } from './protocol.mjs';
import { Spool } from './spool.mjs';

const simulate = process.argv.includes('--simulate');
const configPath = process.argv.find(arg => arg.startsWith('--config='))?.slice(9) ?? 'client.json';
const config = clientConfig(JSON.parse(await readFile(configPath, 'utf8')), simulate);
const source = simulate ? 'simulation' : 'real';
if (!simulate && process.platform !== 'win32') throw new Error('Die Rocket-League-Prozessüberwachung benötigt Windows.');
const dataPath = join(process.env.LOCALAPPDATA || homedir(), 'RocketViewer');
await mkdir(dataPath, { recursive: true });

const dashboard = await readFile(new URL('./diagnostic.html', import.meta.url));
const headers = { authorization: `Bearer ${config.token}` };
const now = () => new Date().toISOString();
let spool;
let session;
let localLive;
let remoteLive;
let socket;
let connected = false;
let stopping = false;
let issue;
let serverStatus = 'Verbinde …';
let transportOffline = false;
let recovering = false;
const capture = new Capture({
  player: config.player,
  accounts: simulate ? { [config.player]: 'Steam|123|0' } : config.accounts,
  playlists: simulate ? new Map([[101, 'ranked']]) : config.playlists,
  emit(record) {
    if (!session) return;
    spool.enqueue({ ...record, sessionId: session.id });
    if (record.event === 'UpdateState') localLive = record;
    if (record.event === 'MatchEnded' || record.event === 'MatchDestroyed') {
      localLive = undefined;
    }
  },
});

function lifecycle(event, at, data = {}) {
  spool.enqueue({ sessionId: session.id, event, at, data });
}

function updateSession(processKey) {
  const at = now();
  let next = session && { ...session };
  const changed = (session?.processKey ?? null) !== processKey;
  spool.transaction(() => {
    if (changed) {
      if (session) lifecycle('SessionEnded', recovering ? session.lastSeen : at, { Uncertain: recovering });
      next = processKey ? { id: randomUUID(), processKey, lastSeen: at, gap: false } : null;
      if (next) {
        const start = processKey.split('|')[1];
        spool.enqueue({ sessionId: next.id, event: 'SessionStarted', at: start || at, data: {} });
      }
    } else if (session && recovering) {
      if (!session.gap) lifecycle('CaptureGapStarted', session.lastSeen);
      next.gap = true;
    }
    if (next) next.lastSeen = at;
    if (next || session) spool.saveSession(next);
  });
  session = next;
  if (changed) {
    capture.reset();
    localLive = undefined;
  }
  recovering = false;
}

function updateConnection(isConnected) {
  connected = isConnected;
  if (!session || session.gap === !isConnected) return;
  const next = { ...session, gap: !isConnected };
  try {
    spool.transaction(() => {
      lifecycle(isConnected ? 'CaptureGapEnded' : 'CaptureGapStarted', now());
      spool.saveSession(next);
    });
    session = next;
  } catch {
    issue = 'Der lokale Upload-Puffer konnte nicht beschrieben werden.';
  }
}

const powershell = promisify(execFile);
async function gameProcess() {
  const command = "$ErrorActionPreference = 'Stop'; [Diagnostics.Process]::GetProcessesByName('RocketLeague') | Sort-Object StartTime | Select-Object -First 1 | ForEach-Object { '{0}|{1}' -f $_.Id,$_.StartTime.ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ss.fffZ') }";
  const { stdout } = await powershell('powershell.exe', ['-NoProfile', '-NonInteractive', '-Command', command],
    { windowsHide: true, timeout: 5000 });
  const result = stdout.trim();
  return /^\d+\|\d{4}-\d\d-\d\dT.*Z$/.test(result) ? result : null;
}

function connect() {
  if (!session || socket) return;
  const ws = new WebSocket(`ws://127.0.0.1:${config.gamePort}`);
  socket = ws;
  const timeout = setTimeout(() => ws.close(), 4000);
  ws.addEventListener('open', () => {
    if (socket !== ws) return;
    clearTimeout(timeout);
    updateConnection(true);
  });
  ws.addEventListener('message', ({ data }) => {
    if (socket !== ws || !session || typeof data !== 'string' || data.length > 128 * 1024) return;
    let message;
    try { message = decodeGamePacket(data); } catch { return; }
    try {
      spool.transaction(() => capture.receive(message));
      issue = undefined;
    } catch {
      issue = 'Der lokale Upload-Puffer konnte nicht beschrieben werden.';
      capture.reset();
      localLive = undefined;
      socket?.close();
    }
  });
  ws.addEventListener('close', () => {
    clearTimeout(timeout);
    if (socket !== ws || stopping) return;
    socket = undefined;
    updateConnection(false);
  });
}

const guid = randomUUID();
let tick = 0;
const simulationTimer = () => {
  if (!session || stopping) return;
  const emit = (Event, Data) => capture.receive({ Event, Data: { MatchGuid: guid, ...Data } });
  if (tick === 0) emit('MatchCreated', {});
  const elapsed = Math.floor(tick / 20) % 300;
  emit('UpdateState', {
    Players: [{ PrimaryId: 'Steam|123|0', TeamNum: 0, Goals: Math.floor(elapsed / 15), Score: Math.floor(elapsed / 15) * 100 }],
    Game: { PlaylistId: 101, TimeSeconds: 300 - elapsed, Arena: 'Stadium_P',
      Teams: [{ TeamNum: 0, Score: Math.floor(elapsed / 15) }, { TeamNum: 1, Score: 0 }] },
  });
  tick++;
};

async function monitor() {
  while (!stopping) {
    try {
      const current = await gameProcess();
      if (current !== session?.processKey && socket) {
        const previous = socket;
        socket = undefined;
        previous.close();
        connected = false;
      }
      if (current || session) updateSession(current);
      if (current) connect();
    } catch {
      issue = 'Die Prozessüberwachung ist vorübergehend nicht verfügbar.';
    }
    await sleep(1100);
  }
}

async function request(path, options = {}) {
  const response = await fetch(config.server + path, {
    ...options, redirect: 'error', signal: AbortSignal.timeout(6000),
    headers: { ...headers, ...options.headers },
  });
  if (!response.ok) {
    const messages = { 401: 'Server lehnt den Spielertoken ab.', 409: 'Client und Server benötigen kompatible Versionen.' };
    throw new Error(messages[response.status] ?? `Serverantwort ${response.status}.`);
  }
  return response.json();
}

async function synchronize() {
  let versionChecked = false;
  let lastLive = 0;
  while (!stopping) {
    try {
      if (transportOffline) throw new Error('Simulierter Serverausfall.');
      if (!versionChecked) {
        const version = await request('/api/version');
        if (version.version !== VERSION) throw new Error('Client und Server benötigen kompatible Versionen.');
        versionChecked = true;
      }
      const batch = spool.nextBatch();
      if (batch) {
        const reply = await request('/api/batches', {
          method: 'POST', headers: { 'content-type': 'application/json', 'content-encoding': 'gzip' },
          body: gzipSync(JSON.stringify(batch)),
        });
        if (reply.id !== batch.id || reply.committed !== true) throw new Error('Ungültige Speicherbestätigung.');
        spool.confirm(batch.id);
      }
      if (Date.now() - lastLive >= 500) {
        remoteLive = await request(`/api/live?source=${source}`);
        lastLive = Date.now();
      }
      serverStatus = 'Verbunden';
      await sleep(batch ? 100 : 350);
    } catch (error) {
      versionChecked = false;
      serverStatus = error.message === 'fetch failed' ? 'Server nicht erreichbar.' : error.message;
      await sleep(1500);
    }
  }
}

let lastPackets = 0;
let packetsPerSecond = 0;
const diagnostics = setInterval(() => {
  packetsPerSecond = capture.counters.packets - lastPackets;
  lastPackets = capture.counters.packets;
}, 1000).unref();

const ui = createServer((req, res) => {
  if (req.headers.host !== `127.0.0.1:${config.diagnosticPort}`) {
    res.writeHead(403).end();
    return;
  }
  if (req.method === 'GET' && req.url === '/diagnose') {
    res.writeHead(200, { 'content-type': 'application/json; charset=utf-8', 'cache-control': 'no-store' }).end(JSON.stringify({
      source, player: config.player, connected, serverStatus, issue, packetsPerSecond, transportOffline,
      verifiedPlaylists: config.playlists.size, queue: spool.status(),
      counters: capture.counters, localLive, remoteLive, sessionActive: Boolean(session),
    }));
  } else if (simulate && req.method === 'POST' && req.url === '/simulation/netz'
    && req.headers.origin === `http://127.0.0.1:${config.diagnosticPort}`) {
    transportOffline = !transportOffline;
    res.writeHead(204).end();
  } else if (req.method === 'GET' && req.url === '/') {
    res.writeHead(200, {
      'content-type': 'text/html; charset=utf-8',
      'content-security-policy': "default-src 'none'; script-src 'unsafe-inline'; style-src 'unsafe-inline'; connect-src 'self'; frame-ancestors 'none'; base-uri 'none'",
    }).end(dashboard);
  } else {
    res.writeHead(404).end();
  }
});

spool = new Spool(join(dataPath, `${config.player}-${source}.sqlite`), source);
session = spool.session();
recovering = Boolean(session);
await new Promise((resolve, reject) => {
  ui.once('error', reject);
  ui.listen(config.diagnosticPort, '127.0.0.1', resolve);
});
console.log(`Rocket Viewer · Diagnose http://127.0.0.1:${config.diagnosticPort}`);
let simulator;
if (simulate) {
  updateSession('simulation');
  updateConnection(true);
  simulator = setInterval(simulationTimer, 50);
}
const tasks = simulate ? [synchronize()] : [monitor(), synchronize()];

async function stop() {
  if (stopping) return;
  stopping = true;
  clearInterval(simulator);
  clearInterval(diagnostics);
  socket?.close();
  ui.close();
  await Promise.allSettled(tasks);
  if (simulate) updateSession(null);
  spool.close();
}

process.on('SIGINT', stop);
process.on('SIGTERM', stop);
