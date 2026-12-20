import { execFileSync } from 'node:child_process';
import { constants } from 'node:fs';
import { access, copyFile, readFile, readdir, rename, writeFile } from 'node:fs/promises';
import { join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

const section = '[TAGame.MatchStatsExporter_TA]';
export function updateIni(contents, port) {
  const newline = contents.includes('\r\n') ? '\r\n' : '\n';
  const lines = contents.split(/\r?\n/);
  const settings = new Set(['packetsendrate', 'port', 'webport']);
  const first = lines.findIndex(line => line.trim().toLowerCase() === section.toLowerCase());
  const last = first === -1 ? -1 : lines.findIndex((line, index) => index > first && /^\s*\[/.test(line));
  const values = ['PacketSendRate=120', 'Port=0', `WebPort=${port}`];
  if (first === -1) return [contents.trimEnd(), '', section, ...values, ''].join(newline).trimStart();
  const end = last === -1 ? lines.length : last;
  const preserved = lines.slice(first + 1, end).filter(line => !settings.has(line.split('=')[0].trim().toLowerCase()));
  return [...lines.slice(0, first + 1), ...values, ...preserved, ...lines.slice(end)].join(newline);
}

async function exists(path) {
  try { await access(path); return true; } catch { return false; }
}

async function steamRoots() {
  let install = join(process.env['ProgramFiles(x86)'] ?? 'C:\\Program Files (x86)', 'Steam');
  try {
    const value = execFileSync('reg.exe', ['query', 'HKCU\\Software\\Valve\\Steam', '/v', 'SteamPath'],
      { encoding: 'utf8', windowsHide: true, stdio: ['ignore', 'pipe', 'ignore'] });
    install = value.match(/SteamPath\s+REG_\w+\s+(.+)/i)?.[1]?.trim() ?? install;
  } catch {
    // Steam is optional.
  }
  const roots = [install];
  const config = await readFile(join(install, 'steamapps', 'libraryfolders.vdf'), 'utf8').catch(() => '');
  for (const match of config.matchAll(/"path"\s+"([^"]+)"/g)) roots.push(match[1].replaceAll('\\\\', '\\'));
  return roots.map(root => join(root, 'steamapps', 'common', 'rocketleague'));
}

async function epicRoots() {
  const programData = process.env.ProgramData ?? 'C:\\ProgramData';
  const store = join(programData, 'Epic', 'EpicGamesLauncher', 'Data', 'Manifests');
  const entries = await readdir(store).catch(() => []);
  const roots = [];
  for (const entry of entries.filter(name => name.endsWith('.item'))) {
    try {
      const data = JSON.parse(await readFile(join(store, entry), 'utf8'));
      if (data.DisplayName?.toLowerCase() === 'rocket league' && typeof data.InstallLocation === 'string') {
        roots.push(data.InstallLocation);
      }
    } catch {
      // Other manifests do not prevent searching for Rocket League.
    }
  }
  return roots;
}

export async function configureGame(args) {
  const port = Number(args.find(arg => arg.startsWith('--port='))?.slice(7) ?? '49124');
  const manual = args.find(arg => arg.startsWith('--path='))?.slice(7);
  if (!Number.isInteger(port) || port < 1 || port > 65535) throw new Error('Ungültiger WebSocket-Port.');
  if (process.platform !== 'win32') throw new Error('Die Einrichtung benötigt Windows.');
  const running = execFileSync('powershell.exe', ['-NoProfile', '-NonInteractive', '-Command',
    "if ([Diagnostics.Process]::GetProcessesByName('RocketLeague').Length) { 'running' }"], { windowsHide: true, encoding: 'utf8' });
  if (running.trim()) throw new Error('Rocket League schließen und die Einrichtung erneut starten.');
  const candidates = manual ? [resolve(manual)] : (await Promise.all([steamRoots(), epicRoots()])).flat();
  const locations = new Set();
  for (const path of candidates) {
    const config = join(path, 'TAGame', 'Config');
    const primary = join(config, 'TAStatsAPI.ini');
    const fallback = join(config, 'DefaultStatsAPI.ini');
    if (await exists(primary)) locations.add(resolve(primary));
    else if (await exists(fallback)) locations.add(resolve(fallback));
  }
  if (locations.size !== 1) throw new Error('Installation nicht eindeutig gefunden. Installationsordner mit --path= angeben.');
  const [file] = locations;
  const original = await readFile(file, 'utf8');
  const updated = updateIni(original, port);
  if (original !== updated) {
    await copyFile(file, `${file}.rocket-viewer-${Date.now()}.bak`, constants.COPYFILE_EXCL);
    const temp = `${file}.rocket-viewer-${process.pid}.tmp`;
    await writeFile(temp, updated, { flag: 'wx' });
    await rename(temp, file);
  }
  console.log(`Stats API eingerichtet · WebSocket 127.0.0.1:${port}\n${file}`);
}

if (process.argv[1] && resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  configureGame(process.argv.slice(2)).catch(error => {
    console.error(error.message);
    process.exitCode = 1;
  });
}
