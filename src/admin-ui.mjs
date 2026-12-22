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
      logout('Der Admin-Token wurde abgelehnt.');
      return;
    }
    if (!response.ok) throw new Error('Serverstatus nicht verfügbar.');
    const data = await response.json();
    if (request !== generation) return;
    byId('db').textContent = size(data.database_bytes);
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
    byId('rebuild').disabled = data.rebuilding;
    byId('rebuild').textContent = data.rebuilding ? 'Analyse · '+integer.format(data.processed)+' Pakete' : data.failed?'Analyse fehlgeschlagen · erneut versuchen':'Analyse neu berechnen';
    showDashboard(true);
    byId('status').textContent = 'Datenbank erreichbar · Protokoll ' + data.version + ' · Stand ' + timestamp.format(new Date());
  } catch {
    if (request === generation) byId('status').textContent = 'Der Serverstatus ist vorübergehend nicht erreichbar.';
  } finally { loading = false; }
}

document.querySelector('form').addEventListener('submit', event => {
  event.preventDefault();
  token = byId('token').value.trim();
  byId('token').value = '';
  byId('status').textContent = 'Prüfe Verbindung …';
  update();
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
byId('refresh').addEventListener('click', update);
setInterval(() => { if (!document.hidden) update(); }, 12000);
