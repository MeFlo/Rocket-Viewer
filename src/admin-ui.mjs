const byId = id => document.getElementById(id);
const integer = new Intl.NumberFormat('de-DE');
const decimal = new Intl.NumberFormat('de-DE', { maximumFractionDigits: 1 });
const timestamp = new Intl.DateTimeFormat('de-DE', { day: '2-digit', month: '2-digit', year: 'numeric', hour: '2-digit', minute: '2-digit', second: '2-digit', hourCycle: 'h23' });
let token = '';
let loading = false;
let generation = 0;

function size(raw) {
  let bytes = Number(raw);
  if (!Number.isFinite(bytes) || bytes < 0) return '–';
  const units = ['B', 'KiB', 'MiB', 'GiB', 'TiB'];
  let unit = 0;
  while (bytes >= 1024 && unit < units.length - 1) {
    bytes /= 1024;
    unit++;
  }
  return decimal.format(bytes) + ' ' + units[unit];
}

function showRuntime(runtime) {
  if (!runtime) return;
  const {rss, heapUsed, peak, history} = runtime;
  byId('memory').textContent = 'RAM ' + size(rss) + ' · JavaScript ' + size(heapUsed);
  const cpu = history.at(-1)?.cpu;
  byId('cpu').textContent = 'Spitze seit Start ' + size(peak) + ' · CPU ' +
    (cpu == null ? 'ab der ersten Minute' : decimal.format(cpu) + ' % im letzten Minutenintervall (100 % = ein Kern)');
  const canvas = byId('ram-chart');
  canvas.hidden = history.length < 2;
  byId('ram-period').textContent = canvas.hidden ? 'RAM-Verlauf nach zwei Minuten verfügbar.' :
    timestamp.format(history[0].at) + ' bis ' + timestamp.format(history.at(-1).at) +
    ' · RAM je Minute · Maximum im Verlauf ' + size(Math.max(...history.map(p => p.rss)));
  if (canvas.hidden) return;
  const ctx = canvas.getContext('2d');
  const top = Math.max(1,...history.map(p=>p.rss));
  ctx.clearRect(0,0,canvas.width,canvas.height);
  ctx.beginPath();
  history.forEach(({rss}, i) => ctx.lineTo(i*canvas.width/(history.length-1),canvas.height-3-rss/top*(canvas.height-6)));
  ctx.strokeStyle = getComputedStyle(canvas).color;
  ctx.lineWidth = 3;
  ctx.stroke();
}

function fill(table, rows) {
  table.replaceChildren(...rows.map(columns => {
    const row = document.createElement('tr');
    for (const value of columns) {
      const cell = document.createElement('td');
      cell.textContent = value;
      row.append(cell);
    }
    return row;
  }));
}

function showDashboard(visible) {
  byId('login').hidden = visible;
  byId('dashboard').hidden = !visible;
  byId('actions').hidden = !visible;
}

function logout(message = 'Abgemeldet.') {
  generation++;
  if (token) fetch('/admin/logout', {method:'POST', redirect:'error', headers:{authorization:'Bearer '+token}}).catch(() => {});
  byId('passwordForm').reset();
  token = '';
  byId('token').value = '';
  showDashboard(false);
  byId('status').textContent = message;
  byId('token').focus();
}

async function update() {
  if (!token || loading) return;
  const request = generation;
  loading = true;
  try {
    const response = await fetch('/admin/status', {
      headers: { authorization: 'Bearer ' + token },
      redirect: 'error', signal: AbortSignal.timeout(6000),
    });
    if (request !== generation) return;
    if (response.status === 401) {
      logout('Sitzung abgelaufen. Bitte erneut anmelden.');
      return;
    }
    if (!response.ok) throw new Error('Serverstatus nicht verfügbar.');
    const data = await response.json();
    if (request !== generation) return;
    byId('db').textContent = size(data.database_bytes);
    showRuntime(data.runtime);
    byId('storage').textContent = size(data.batch_storage_bytes);
    byId('uploads').textContent = integer.format(data.active_uploads ?? 0);
    const players = ['spieler1', 'spieler2'].map((slot, index) => {
      const player = data.players.find(entry => entry.player === slot);
      return ['Spieler ' + (index + 1), player?.online ? 'Verbunden' : 'Offline',
        player?.seen_at ? timestamp.format(new Date(player.seen_at)) : '–'];
    });
    fill(byId('players'), players);
    byId('usage').textContent = 'Komprimierte Rohdaten · '+data.usage.map(item=>
      (item.source==='real'?'Spiel':'Simulation')+' / '+(item.player==='spieler1'?'Spieler 1':'Spieler 2')+' '+size(item.bytes)).join(' · ');
    fill(byId('records'), data.recordings.map(row => [
      row.source === 'real' ? 'Rocket League' : 'Simulation',
      integer.format(row.matches), integer.format(row.sessions),
    ]));
    renderUpdateMode(data);
    byId('rebuild').disabled = data.rebuilding;
    byId('rebuild').textContent = data.rebuilding ? 'Analyse · '+integer.format(data.processed)+' Pakete' : data.failed?'Analyse fehlgeschlagen · erneut versuchen':'Analyse neu berechnen';
    showDashboard(true);
    byId('status').textContent = 'Datenbank erreichbar · Protokoll ' + data.version + ' · Stand ' + timestamp.format(new Date());
  } catch {
    if (request === generation) byId('status').textContent = 'Der Serverstatus ist vorübergehend nicht erreichbar.';
  } finally { loading = false; }
}

async function submitPassword(path, password) {
  return fetch('/admin/' + path, {
    method:'POST', redirect:'error', signal:AbortSignal.timeout(15000),
    headers:{'content-type':'application/json', ...(token && {authorization:'Bearer '+token})},
    body:JSON.stringify({password})
  });
}
document.querySelector('#login form').addEventListener('submit', async event => {
  event.preventDefault();
  const button = event.currentTarget.querySelector('button');
  button.disabled = true;
  const password = byId('token').value;
  byId('token').value = '';
  byId('status').textContent = 'Prüfe Verbindung …';
  try {
    const response = await submitPassword('login', password);
    if (response.status === 429) return logout('Bitte in einer Minute erneut versuchen.');
    if (response.status === 401) return logout('Passwort oder Einrichtungstoken falsch.');
    if (!response.ok) throw Error();
    const data = await response.json();
    token = data.token;
    byId('credentials').open = data.setup;
    await update();
  } catch { logout('Anmeldung fehlgeschlagen. Prüfe die Verbindung.'); }
  finally { button.disabled = false; }
});
byId('passwordForm').addEventListener('submit', async event => {
  event.preventDefault();
  const password = byId('password').value;
  const result = byId('passwordResult');
  if (password !== byId('repeat').value) {
    result.textContent = 'Die Passwörter stimmen nicht überein.';
    return;
  }
  const button = event.currentTarget.querySelector('button');
  button.disabled = true;
  try {
    const response = await submitPassword('password', password);
    if (response.status === 401) return logout('Bitte erneut anmelden.');
    if (response.status === 400) {
      result.textContent = 'Wähle mindestens 14 Zeichen und ein anderes Passwort als den Admin-Token.';
      return;
    }
    if (!response.ok) throw Error();
    logout('Passwort gespeichert. Bitte mit dem neuen Passwort anmelden.');
  } catch { result.textContent = 'Speichern fehlgeschlagen. Bitte erneut versuchen.'; }
  finally { button.disabled = false; }
});
byId('logout').addEventListener('click', () => logout());
byId('rebuild').addEventListener('click',async ()=>{
  if (!confirm('Alle Aufzeichnungen neu auswerten?')) return;
  try {
    const response = await fetch('/admin/rebuild',{method:'POST',headers:{authorization:'Bearer '+token}});
    if (!response.ok) throw Error();
    update();
  } catch { byId('status').textContent='Neuberechnung fehlgeschlagen.'; }
});
function renderUpdateMode({updateMode, updateVersion}) {
  const once = byId('updateOnce');
  once.dataset.version = updateVersion ?? '';
  once.disabled = !updateVersion || updateMode === 'once';
  once.textContent = updateVersion ? 'Nur Version ' + updateVersion + ' installieren' : 'Keine Version verfügbar';
  const button = byId('updateToggle');
  button.dataset.mode = updateMode === 'optional' ? 'required' : 'optional';
  button.textContent = updateMode === 'optional' ? 'Alle Versionen automatisch installieren' : 'Pflichtupdates deaktivieren';
  byId('updateMode').textContent = updateMode === 'once' ? 'Nur Version ' + updateVersion + ' ist verpflichtend. Spätere Updates sind freiwillig.'
    : updateMode === 'required' ? 'Alle Updates sind verpflichtend.' : 'Updates sind freiwillig.';
  button.disabled = false;
}
async function changeUpdateMode(event) {
  const button = event.currentTarget;
  const mode = button.dataset.mode ?? 'once';
  const version = button.dataset.version;
  if (mode === 'once' && !confirm('Nur Version ' + version + ' auf beiden PCs installieren? Spätere Updates sind freiwillig.')) return;
  if (mode === 'required' && !confirm('Die aktuelle und alle künftigen neueren Versionen auf beiden PCs automatisch installieren?')) return;
  byId('updateOnce').disabled = byId('updateToggle').disabled = true;
  try {
    const response = await fetch('/admin/windows-updates?mode=' + mode + (mode === 'once' ? '&version=' + encodeURIComponent(version) : ''),
      { method: 'POST', headers: { authorization: 'Bearer ' + token } });
    if (!response.ok) throw Error();
    renderUpdateMode(await response.json());
  } catch { await update(); byId('status').textContent = 'Updatemodus konnte nicht gespeichert werden. Bitte Version prüfen.'; }
}
byId('updateOnce').addEventListener('click', changeUpdateMode);
byId('updateToggle').addEventListener('click', changeUpdateMode);
byId('refresh').addEventListener('click', update);
setInterval(() => { if (!document.hidden) update(); }, 12000);
