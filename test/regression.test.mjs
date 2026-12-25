import test from 'node:test';
import assert from 'node:assert/strict';
import { decodeGamePacket, sanitizeEvent, validateBatch } from '../src/protocol.mjs';
import { validateReplay } from '../src/replays.mjs';
import { mergeGoals, resolvedRecording } from '../src/results.mjs';

const at = '2024-02-29T12:00:00.000Z';
const id = 'ABCDEF12-3456-7890-ABCD-EF1234567890';
const record = { at, sessionId: id, matchGuid: id, matchType: 'ranked',
  event: 'MatchEnded', data: { WinnerTeamNum: 0 } };
const batch = { version: 1, source: 'real', id, records: [record] };

test('Upload normalisiert IDs und entfernt nicht freigegebene Felder auf jeder Ebene', () => {
  const clean = validateBatch({ ...batch, extra: 1, records: [{ ...record, user: 'Test',
    data: { ...record.data, account: 'privat' } }] });
  assert.deepEqual(clean, { ...batch, id: id.toLowerCase(), records: [{ ...record, matchGuid: id.toLowerCase() }] });
});

for (const [label, patch] of Object.entries({
  Protokoll: {version: 2}, Spielerquelle: {source: 'replay'}, Paketkennung: {id: 'kurz'},
  Leer: {records: []}, Übergröße: {records: Array(193).fill(record)}
})) test('Upload abgelehnt · '+label, () => assert.equal(validateBatch({...batch,...patch}), undefined));

for (const [label, patch] of Object.entries({
  Kalenderdatum: {at:'2023-02-29T12:00:00.000Z'}, Zeitformat: {at:'2024-02-29'},
  Sitzung: {sessionId: null}, Matchkennung: {matchGuid: ''}, Spielart: {matchType:'unbekannt'},
  Ereignis: {event:'Unbekannt'}, SitzungsereignisMitMatch: {event:'SessionEnded'},
  DatenlückeMitMatch: {event:'CaptureGapStarted'}
})) test('Ungültiger Datensatz verwirft das gesamte Paket · '+label, () => {
  assert.equal(validateBatch({...batch, records:[record,{...record,...patch}]}),undefined);
});

test('Simulation mit genau 192 Einträgen bleibt vollständig und getrennt', () => {
  const full = validateBatch({...batch,source:'simulation',records:Array(192).fill(record)});
  assert.equal(full.source,'simulation');
  assert.equal(full.records.length,192);
});
test('Stats API akzeptiert eingebettete Objekte und JSON-Strings mit identischem Ergebnis', () => {
  const data = { Game:{TimeSeconds:0,bOvertime:true} };
  for (const Data of [data,JSON.stringify(data)])
    assert.deepEqual(decodeGamePacket(JSON.stringify({Data})),{Data:data});
  assert.throws(() => decodeGamePacket('{"Data":"{"}'),SyntaxError);
});
test('Live-Ballgeschwindigkeit und persönliche Werte bleiben ohne Konto-IDs erhalten', () => {
  const player = { PlayerSlot:'spieler1', TeamNum:0, Score:480, Saves:2, Goals:1, Shots:4, Assists:1 };
  const Game = {Ball:{Speed:2100},TimeSeconds:0,bOvertime:true};
  assert.deepEqual(sanitizeEvent('UpdateState',{Game, Players:[{...player,PrimaryId:'privat',Name:'privat'}]}),
    {Game,Players:[player]});
});

const player = {TeamNum:0, PlayerSlot:'spieler1', Goals:1, Shots:4, Score:400, Saves:2, Assists:0};
const replay = {id,revision:'a'.repeat(64),at,arena:'Stadium_P',blue:1,orange:0,seconds:300,
  players:[player],goals:[{team:0,second:300,scorer:0}]};
test('Replay speichert Endstand, Spieler und das Tor bei 0:00 ohne lokale Dateipfade', () => {
  assert.deepEqual(validateReplay({...replay,path:'privat',players:[{...player,PrimaryId:'privat'}]}),{
    id:'abcdef1234567890abcdef1234567890', revision: replay.revision,at,winner:0,
    state:{Game:{Arena:'Stadium_P',Teams:[{TeamNum:0,Score:1},{TeamNum:1,Score:0}]},
      Players:[player], Replay:{seconds:300, goals:[{team:0,second:300,scorer:0}]}}
  });
});
for (const [label, patch] of Object.entries({
  Nullkennung:{id:'0'.repeat(32)}, Revision:{revision:'abc'}, Arena:{arena:'../arena'},
  Team:{players:[{...player,TeamNum:2}]}, DoppelterSpieler:{players:[player,player]},
  SpielerFehlt:{players:[]}, NegativeParaden:{players:[{...player,Saves:-1}]},
  Bruchteil:{blue:1.5}, TorNachEnde:{goals:[{team:0,second:301}]},
  FalscherTorschütze:{goals:[{team:1,second:100,scorer:0}]},
  FehlenderTorschütze:{goals:[{team:0,second:100,scorer:1}]}
})) test('Replay abgelehnt · '+label, () => assert.equal(validateReplay({...replay,...patch}),undefined));

const teams = (blue,orange) => [{TeamNum:0,Score:blue},{TeamNum:1,Score:orange}];
const row = { player:'spieler1',match_type:'ranked',personal:player,left_at:at,
  state:{Game:{Teams:teams(1,1)},Players:[{...player,Goals:0}]},
  peer_end:at,peer_winner:1,peer_state:{Game:{Teams:teams(1,3)}} };
test('Früher Ausstieg übernimmt Endstand und Sieger vom Partner, behält eigene Statistik', () => {
  const before = structuredClone(row);
  assert.deepEqual(resolvedRecording(row),{player:'spieler1',type:'ranked',winner:1,ended:at,left:at,
    state:{Game:{Teams:teams(1,3)}, Players:[player]}});
  assert.deepEqual(row,before);
});
test('Widersprüchliche Sieger bleiben offen, bestätigter eigener Stand bleibt erhalten', () => {
  const result = resolvedRecording({...row,ended_at:at,winner:0,state:{Game:{Teams:teams(3,2)}}});
  assert.equal(result.winner,null);
  assert.deepEqual(result.state.Game.Teams,teams(3,2));
});
test('Ein unvollständiges Partnerergebnis ersetzt keine vollständigen Tore', () => {
  assert.deepEqual(resolvedRecording({...row,peer_state:{Game:{Teams:teams(2,null)}}}).state.Game.Teams,teams(1,1));
});

const goal = (ms,team=0,extra={}) => ({event:'GoalScored',at:new Date(Date.parse(at)+ms).toISOString(),
  data:{Scorer:{TeamNum:team},GoalSpeed:85,GoalTime:42,...extra}});
for (const [label, second, count] of [
  ['gleiches Ereignis',goal(4000),1],['abweichende Uhr',goal(4001,0,{GoalTime:43}),2],
  ['verzögerter Upload',goal(14999),1],['getrennte Treffer',goal(15000),2],
  ['Gegenteam',goal(200,1),2],['Replay-Korrektur',goal(10,0,{GoalSpeed:0,GoalTime:0}),2]
]) test('Torabgleich · '+label, () => {
  const result = mergeGoals([goal(0)],[second]);
  assert.equal(result.events.length,count);
  assert.equal(result.changed,count===2);
});
test('Partner ergänzt Ballkontakt und Torposition genau einmal', () => {
  const first = goal(0,0,{BallLastTouch:{Speed:0},ImpactLocation:{Y:10}});
  const partner = goal(500,0,{BallLastTouch:{Speed:1320},ImpactLocation:{Y:5120}});
  const merged = mergeGoals([first],[partner]);
  assert.deepEqual(merged.events,[{...first,data:partner.data,supplemented:true}]);
  assert.equal(mergeGoals(merged.events,[partner]).changed,false);
  assert.equal(first.data.BallLastTouch.Speed,0);
});
test('Zwei Partnerereignisse können nie beide mit demselben lokalen Tor verschmelzen', () => {
  const result = mergeGoals([goal(0)],[goal(100),goal(3000)]);
  assert.deepEqual(result.events.map(e=>e.at),[at,'2024-02-29T12:00:03.000Z']);
});
