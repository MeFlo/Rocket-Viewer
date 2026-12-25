import { createHash, createPublicKey, generateKeyPairSync, sign } from 'node:crypto';
import { createReadStream, mkdirSync, readFileSync, statSync, writeFileSync } from 'node:fs';
import { execFileSync } from 'node:child_process';
import { fileURLToPath } from 'node:url';

process.chdir(fileURLToPath(new URL('../', import.meta.url)));
const path = '.release-keys/windows.pem';
if (process.argv.includes('--init')) {
  mkdirSync('.release-keys', { recursive: true, mode: 0o700 });
  const { privateKey } = generateKeyPairSync('ec', { namedCurve: 'prime256v1' });
  writeFileSync(path, privateKey.export({ type: 'pkcs8', format: 'pem' }), { flag: 'wx', mode: 0o600 });
}
const key = readFileSync(path);
const pub = createPublicKey(key).export({ type: 'spki', format: 'der' }).toString('base64');
const project = 'windows/RocketViewer.Desktop/RocketViewer.Desktop.csproj';
const version = readFileSync(project, 'utf8').match(/<Version>(\d+\.\d+\.\d+)<\/Version>/)[1];
execFileSync(process.env.DOTNET_EXE || 'dotnet', ['publish', project, '-c', 'Release', '-r', 'win-x64',
  '--self-contained', 'true', '-p:PublishSingleFile=true', '-p:IncludeNativeLibrariesForSelfExtract=true',
  '-p:DebugType=None', '-p:UseSharedCompilation=false', '-p:UpdateKey=' + pub, '-o', 'updates',
  ...(process.argv.includes('--no-restore') ? ['--no-restore'] : [])], { stdio: 'inherit' });
const exe = 'updates/RocketViewer.exe';
const size = statSync(exe).size;
const hash = createHash('sha256');
for await (const chunk of createReadStream(exe)) hash.update(chunk);
const sha256 = hash.digest('hex');
const signature = sign('sha256', Buffer.from([version, size, sha256].join('\n')),
  { key, dsaEncoding: 'ieee-p1363' }).toString('base64');
writeFileSync('updates/manifest.json', JSON.stringify({ version, size, sha256, signature }));
console.log('Windows ' + version + ' liegt in updates/.');
