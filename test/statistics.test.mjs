import test from 'node:test';
import assert from 'node:assert/strict';
import { PGlite } from '@electric-sql/pglite';
import { migrate, persistBatch, recentMatches } from '../src/store.mjs';
import { validateBatch } from '../src/protocol.mjs';
import { statistics } from '../src/statistics.mjs';
import { saveReplay, validateReplay } from '../src/replays.mjs';

const guid = n => '00000000-0000-4000-8000-' + String(n).padStart(12,'0');
const date = n => '2024-01-0'+n+'T18:00:00.000Z';
const player = (goals,body) => ({
  PlayerSlot:'spieler1', TeamNum:0, Goals:goals, Shots:goals+1, Score:100*goals,
  Saves:1, Assists:0, Loadout:['Body_'+body]
});
function match(n, category, goals, opponent, body, source='real') {
  const common = {at:date(n), sessionId:guid(100), matchGuid:guid(n), matchType:category};
  return validateBatch({id:guid(n+10),version:1,source,records:[
    {...common,event:'UpdateState',data:{Players:[player(goals,body)],
      Game:{TimeSeconds:0,Teams:[{TeamNum:0,Score:goals},{TeamNum:1,Score:opponent}]}}},
    {...common,event:'MatchEnded',data:{WinnerTeamNum:goals>opponent?0:1}}
  ]});
}

test('Statistik einer festen Spielwoche', async t => {
  const db = new PGlite();
  t.after(() => db.close());
  const pool = {
    async connect() { return {query:this.query.bind(this),release(){}}; },
    async query(sql,args) {
      if (sql.includes('CREATE TABLE capture_batches')) return (await db.exec(sql)).at(-1);
      const {rows,affectedRows} = await db.query(sql,args);
      return {rows,rowCount:affectedRows};
    }
  };
  await migrate(pool);
  const games = [
    match(1,'ranked',1,3,'A'), match(2,'ranked',0,2,'A'),
    match(3,'casual',4,1,'B'), match(4,'ranked',3,2,'A'),
    match(5,'training',20,0,'A'), match(6,'freeplay',40,0,'A'),
    match(7,'ranked',9,0,'B','simulation')
  ];
  // Absichtlich in anderer Reihenfolge und mit erneutem Versand nach Offlinebetrieb.
  for (const index of [3,0,6,2,1,1,4,5])
    assert.equal(await persistBatch(pool,'spieler1',games[index]),true);
  const read = (category=null,source='real') => statistics(pool,source,null,category,true);
  const stats = await read();
  await t.test('Siege, Niederlagen, Median und Serie nach Spielzeit statt Uploadzeit', () => {
    const [row] = stats.totals;
    assert.equal(stats.totals.length,1);
    assert.deepEqual([row.matches,row.wins,row.losses,row.unknown,row.streak,row.latest],[4,2,2,0,2,guid(4)]);
    assert.deepEqual([row.goals,row.goals_samples,row.goals_median,row.best_goals],[8,4,2,4]);
    assert.deepEqual([row.shots,row.points,row.saves,row.assists,row.touches,row.touches_samples],[12,800,4,0,null,0]);
    assert.equal(row.samples.length,4);
  });
  await t.test('Tageswerte enthalten weder Training noch freies Spiel', () => {
    assert.deepEqual(stats.days.map(r=>[r.day,r.goals]),[
      ['2024-01-01',1],['2024-01-02',0],['2024-01-03',4],['2024-01-04',3]]);
  });
  await t.test('Fahrzeugstatistiken bleiben getrennt', () => {
    assert.deepEqual(stats.vehicles.map(r=>[r.body,r.matches,r.wins,r.losses,r.goals]).sort(),
      [['body_a',3,1,2,4],['body_b',1,1,0,4]]);
  });
  await t.test('Playlistfilter und Simulation verändern die echten Gesamtwerte nicht', async () => {
    const [ranked] = (await read('ranked')).totals;
    assert.deepEqual([ranked.matches,ranked.wins,ranked.goals,ranked.streak],[3,1,4,1]);
    assert.equal((await read('casual')).totals[0].goals,4);
    assert.deepEqual((await read('turnier')).totals,[]);
    assert.equal((await read(null,'simulation')).totals[0].goals,9);
  });
  await t.test('Erneute Migration und Offline-Wiederholung lassen die Rangliste unverändert', async () => {
    await migrate(pool);
    await persistBatch(pool,'spieler1',games[3]);
    const [total] = (await statistics(pool,'real',null,null,false,true)).totals;
    assert.deepEqual([total.matches,total.goals,total.wins,total.losses,total.streak],[4,8,2,2,2]);
  });
  await t.test('Replay ergänzt einen Live-Eintrag auch bei anderer GUID-Schreibweise nur einmal', async () => {
    const replay = validateReplay({id:guid(4).replaceAll('-',''),revision:'f'.repeat(64),at:date(4),
      blue:3,orange:2,players:[{...player(3,'A'),Saves:5}],arena:'Stadium_P',seconds:300,goals:[]});
    for (const slot of ['spieler1','spieler2','spieler1']) await saveReplay(pool,slot,replay);
    const [row] = (await read()).totals;
    assert.deepEqual([row.matches,row.wins,row.goals,row.replays,row.saves],[4,2,8,1,8]);
    const item = (await recentMatches(pool,'real')).find(r=>r.match_guid===guid(4));
    assert.deepEqual(item.recordings.map(r=>r.origin),['live+replay']);
  });
});
