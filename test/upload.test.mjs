import assert from 'node:assert/strict';
import { randomUUID } from 'node:crypto';
import { once } from 'node:events';
import { mkdtemp, writeFile, rm } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join, sep } from 'node:path';
import { pathToFileURL } from 'node:url';
import { gzipSync } from 'node:zlib';
import test from 'node:test';
import { PGlite } from '@electric-sql/pglite';
import { apiServer } from '../src/http-api.mjs';
import { rebuild } from '../src/analysis.mjs';
import { migrate } from '../src/store.mjs';
import { removeLobby } from '../src/remove-lobby.mjs';
import { gunzipSync } from 'node:zlib';

test('Parallele Analysen teilen die laufende Seite, Live bleibt erreichbar', async t => {
  let queries = 0;
  const gate = Promise.withResolvers();
  const pool = {async query(sql) {
    if (sql.includes('WITH page')) {
      queries++;
      await gate.promise;
    }
    return {rows:[]};
  }};
  const server = apiServer(pool, {tokens:{spieler1:'alpha',spieler2:'beta'},adminToken:'admin'});
  t.after(() => { gate.resolve(); server.close(); });
  server.listen(0,'127.0.0.1');
  await once(server,'listening');
  const get = path => fetch('http://127.0.0.1:'+server.address().port+'/api/'+path+'?source=real',
    {headers:{authorization:'Bearer alpha'},signal:AbortSignal.timeout(5000)});
  // The ninth read is rejected while all eight slots are occupied.
  const reads = Array.from({length:9},()=>get('analysis'));
  assert.equal((await Promise.race(reads)).status,503);
  assert.equal(queries,1);
  assert.equal((await get('live')).status,200);
  gate.resolve();
  assert.equal((await Promise.all(reads)).filter(r=>r.ok).length,8);
  assert.equal((await get('analysis')).status,200);
  assert.equal(queries,2);
});

test('HTTP-Upload speichert atomar, wiederholt idempotent und führt gemeinsame Matches einmal', async t => {
  const sql = new PGlite();
  t.after(() => sql.close());
  const pool = {
    async query(statement, values) {
      if (values === undefined && statement.includes('CREATE TABLE capture_batches')) {
        await sql.exec(statement);
        return { rows: [] };
      }
      const { rows, affectedRows } = await sql.query(statement, values);
      return { rows, rowCount: affectedRows };
    },
    async connect() { return { query: this.query.bind(this), release() {} }; },
  };
  await migrate(pool);
  await migrate(pool);

  const tokens = { spieler1: 'a'.repeat(48), spieler2: 'b'.repeat(48) };
  const adminToken = 'c'.repeat(48);
  const dir = await mkdtemp(join(tmpdir(), 'rv-release-'));
  t.after(() => rm(dir, {recursive:true, force:true}));
  const server = apiServer(pool, { tokens, adminToken, updates: pathToFileURL(dir + sep) });
  t.after(() => new Promise(resolve => server.close(resolve)));
  server.listen(0, '127.0.0.1');
  await once(server, 'listening');
  const origin = `http://127.0.0.1:${server.address().port}`;
  const request = (path, token, body) => fetch(origin + path, {
    headers: {
      authorization: `Bearer ${token}`,
      ...(body && { 'content-type': 'application/json', 'content-encoding': 'gzip' }),
    },
    ...(body && { method: 'POST', body: gzipSync(JSON.stringify(body)) }),
  });

  const manifest = '/api/updates/manifest.json';
  const binary = '/api/updates/RocketViewer.exe';
  assert.equal((await request(manifest, tokens.spieler1)).status, 404);
  await writeFile(join(dir, 'manifest.json'), '{"version":"1.2.0","size":11}');
  await writeFile(join(dir, 'RocketViewer.exe'), 'test-binary');
  assert.equal((await request(binary, 'invalid')).status, 401);
  assert.equal((await request(manifest, 'invalid')).status, 401);
  assert.equal((await (await request(manifest, tokens.spieler1)).json()).version, '1.2.0');
  assert.equal(await (await request(binary, tokens.spieler2)).text(), 'test-binary');
  assert.equal((await request('/api/updates/windows.pem', tokens.spieler1)).status, 404);
  const policy = '/admin/windows-updates?mode=';
  const required = async () => (await request(manifest, tokens.spieler2)).headers.get('x-rv-update-required');
  assert.equal((await request(policy+'required', tokens.spieler1, {})).status, 401);
  assert.equal(await required(), null);
  assert.equal((await request(policy+'required', adminToken, {})).status, 200);
  await migrate(pool);
  assert.equal(await required(), '1');
  assert.equal((await (await request('/admin/status', adminToken)).json()).updatesRequired, true);
  const oncePath = policy+'once&version=1.2.0';
  assert.equal((await request(oncePath, tokens.spieler1, {})).status, 401);
  assert.equal((await (await request(oncePath, adminToken, {})).json()).updateMode, 'once');
  await migrate(pool);
  assert.equal((await request(manifest, tokens.spieler1)).headers.get('x-rv-update-required'), '1');
  assert.equal(await required(), '1');
  await writeFile(join(dir, 'manifest.json'), '{"version":"1.2.1","size":11}');
  assert.equal(await required(), null);
  assert.equal((await request(oncePath, adminToken, {})).status, 409);
  assert.equal((await (await request('/admin/status', adminToken)).json()).updateMode, 'optional');
  assert.equal((await request(policy+'optional', adminToken, {})).status, 200);
  assert.equal(await required(), null);

  const music = '/api/now-playing';
  const track = {title:'Testtitel',artist:'Testgruppe'};
  assert.equal((await request(music, 'invalid')).status,401);
  assert.equal((await request(music,tokens.spieler1,{version:1,track:{title:'',artist:''}})).status,422);
  assert.equal((await request(music,tokens.spieler1,{version:1,track:{...track,cover:'local'},player:'spieler2'})).status,200);
  assert.deepEqual(await (await request(music,tokens.spieler1)).json(),{track:null});
  assert.deepEqual(await (await request(music,tokens.spieler2)).json(),{track});
  assert.equal((await request(music,tokens.spieler1,{version:1,track:null})).status,200);
  assert.deepEqual(await (await request(music,tokens.spieler2)).json(),{track:null});

  const matchGuid = randomUUID();
  const sessionId = randomUUID();
  const at = new Date().toISOString();
  const batch = { id: randomUUID(), version: 1, source: 'real', records: [
    { at, sessionId, event: 'SessionStarted', data: {} },
    { at, sessionId, matchGuid, matchType: 'ranked', event: 'UpdateState', data: { Game: { TimeSeconds: 299 } } },
  ] };
  const first = await request('/api/batches', tokens.spieler1, batch);
  assert.equal(first.status, 200);
  assert.deepEqual(await first.json(), { id: batch.id, committed: true });
  assert.equal((await request('/api/batches', tokens.spieler1, batch)).status, 200);
  const incompatible = { ...batch, version: 2 };
  assert.equal((await request('/api/batches', tokens.spieler1, incompatible)).status, 409);
  const changed = { ...batch, records: batch.records.slice(1) };
  assert.equal((await request('/api/batches', tokens.spieler1, changed)).status, 422);
  assert.equal((await request('/api/batches', tokens.spieler2, batch)).status, 200);
  assert.equal((await request('/api/batches', tokens.spieler2, { ...batch, source: 'simulation' })).status, 200);
  const adminPage = await fetch(origin + '/admin');
  assert.equal(adminPage.status, 200);
  assert.match(adminPage.headers.get('content-security-policy'), /frame-ancestors 'none'/);
  assert.match(await adminPage.text(), /Administrator anmelden/);
  assert.equal((await fetch(origin + '/admin/admin-ui.mjs')).status, 200);
  assert.equal((await fetch(origin + '/admin/status')).status, 401);
  assert.equal((await request('/admin/status', tokens.spieler1)).status, 401);
  const statusResponse = await request('/admin/status', adminToken);
  assert.equal(statusResponse.status, 200);
  const admin = await statusResponse.json();
  assert.ok(admin.runtime.rss > 0 && admin.runtime.heapUsed > 0);
  assert.ok(admin.runtime.history.length <= 360);
  assert.deepEqual(admin.recordings, [
    { source: 'real', matches: 1, sessions: 2 },
    { source: 'simulation', matches: 1, sessions: 1 },
  ]);
  assert.equal(admin.active_uploads, 0);
  assert.equal((await request('/api/matches?source=real', adminToken)).status, 401);
  const real = await (await request('/api/matches?source=real', tokens.spieler2)).json();
  const simulation = await (await request('/api/matches?source=simulation', tokens.spieler2)).json();
  assert.equal(real.matches.length, 1);
  assert.equal(real.matches[0].recordings.length, 2);
  assert.equal(simulation.matches[0].recordings.length, 1);
  assert.equal((await pool.query('SELECT count(*)::int AS n FROM capture_batches')).rows[0].n, 3);
  assert.equal((await pool.query('SELECT count(*)::int AS n FROM capture_sessions WHERE source = $1', ['real'])).rows[0].n, 2);
  await request('/api/live?source=real', tokens.spieler2);
  const live = await (await request('/api/live?source=real', tokens.spieler1)).json();
  assert.equal(live.players.length, 2);
  assert.ok(live.players.every(player => player.inMatch));
  const uploaded = { id: randomUUID(), version: 1, source: 'real', records: [
    { at, sessionId, matchGuid, matchType: 'ranked', event: 'StatfeedEvent',
      data: { EventName: 'Demolish', MainTarget: { Participant: 3, DisplayName: 'Testgegner', PrimaryId: 'Epic|geheim|0' }, SecondaryTarget: { PlayerSlot: 'spieler2' } } },
  ] };
  assert.equal((await request('/api/batches', tokens.spieler2, uploaded)).status, 200);
  const withEvents = await (await request('/api/live?source=real', tokens.spieler1)).json();
  const remoteEvent = withEvents.players.find(player => player.player === 'spieler2').events[0].data;
  assert.equal(remoteEvent.EventName, 'Demolish');
  assert.equal(remoteEvent.MainTarget.DisplayName, 'Testgegner');
  assert.equal(remoteEvent.MainTarget.PrimaryId, undefined);
  assert.equal(withEvents.players.find(player => player.player === 'spieler1').events.length, 0);
  const ended = { id: randomUUID(), version: 1, source: 'real', records: [
    { at, sessionId, matchGuid, matchType: 'ranked', event: 'UpdateState',
      data: { Players: [{ PlayerSlot: 'spieler2', TeamNum: 0, Goals: 2, Shots: 4, Saves: 1 }] } },
    { at, sessionId, matchGuid, matchType: 'ranked', event: 'MatchEnded', data: { WinnerTeamNum: 0 } },
  ] };
  assert.equal((await request('/api/batches', tokens.spieler2, ended)).status, 200);
  const analysis = await (await request('/api/analysis?source=real',tokens.spieler1)).json();
  assert.equal(analysis.matches.length,2);
  assert.equal(analysis.matches[1].result,'Sieg');
  assert.equal(analysis.matches[0].result,'Offen');
  assert.equal(analysis.matches[1].events.length,2);
  assert.equal(analysis.sessions.length,2);
  assert.equal((await request('/api/analysis?source=real&offset=-1',tokens.spieler1)).status,400);
  const response = await request('/api/statistics?source=real&days=all&category=ranked', tokens.spieler1);
  assert.equal(response.status, 200);
  const stats = await response.json();
  assert.equal(stats.totals.length, 1);
  assert.equal(stats.totals[0].wins, 1);
  assert.equal(stats.totals[0].goals_median, 2);
  const withSamples = await request('/api/statistics?source=real&days=all&category=ranked&samples=1', tokens.spieler1);
  const samples = (await withSamples.json()).totals[0].samples;
  assert.equal(samples[0].goals, 2);
  assert.ok(samples[0].guid);
  assert.equal(stats.totals[0].demolitions, null);
  assert.equal(stats.days[0].shots, 4);
  assert.equal(stats.totals[0].streak,1);
  const practice={...ended,id:randomUUID(),records:ended.records.map(r=>({...r,matchGuid:sessionId,matchType:'training'}))};
  assert.equal((await request('/api/batches',tokens.spieler2,practice)).status,200);
  const performance=await (await request('/api/performance?source=real',tokens.spieler1)).json();
  assert.equal(performance.totals[0].matches,1);
  assert.equal(performance.totals[0].best_goals,2);
  assert.equal((await request('/admin/rebuild',tokens.spieler1,{})).status,401);
  const postAdmin = (path, password, token) => fetch(origin + '/admin/' + path, {
    method:'POST', headers:{'content-type':'application/json', authorization:'Bearer '+token},
    body:JSON.stringify({password})
  });
  const password = randomUUID().slice(0, 14);
  const setup = await (await postAdmin('login', adminToken)).json();
  assert.equal(setup.setup, true);
  assert.equal((await postAdmin('password', password, tokens.spieler1)).status, 401);
  assert.equal((await postAdmin('password', password.slice(0, 13), setup.token)).status, 400);
  assert.equal((await postAdmin('password', password, setup.token)).status, 200);
  await migrate(pool);
  assert.equal((await request('/admin/status', setup.token)).status, 401);
  assert.equal((await request('/admin/status', adminToken)).status, 401);
  assert.equal((await postAdmin('login', adminToken)).status, 401);
  const login = await (await postAdmin('login', password)).json();
  assert.equal(login.setup, false);
  assert.equal((await request('/admin/status', login.token)).status, 200);
  assert.equal((await request(policy+'optional', login.token, {})).status, 200);
  assert.equal((await request(manifest, tokens.spieler2)).status, 200);
  assert.equal((await postAdmin('logout', '', login.token)).status, 200);
  assert.equal((await request('/admin/status', login.token)).status, 401);
  for (let i=0; i<5; i++) assert.equal((await postAdmin('login','falsch')).status, 401);
  assert.equal((await postAdmin('login',password)).status, 429);
  await pool.query('DELETE FROM analysis_index');
  await rebuild(pool);
  const restored=await (await request('/api/analysis?source=real',tokens.spieler1)).json();
  assert.equal(restored.matches.length,3);
  assert.equal(restored.matches.find(m=>m.category==='ranked' && m.player==='spieler2').events.length,2);
  assert.equal(restored.matches.filter(m=>m.category==='training').length,1);
  const fresh=new Date().toISOString();
  const id=randomUUID();
  const goals={id:randomUUID(),version:1,source:'real',records:[
    ['UpdateState',{Game:{TimeSeconds:0}}],['BallHit',{Ball:{PostHitSpeed:88,Location:{X:1,Y:2,Z:3}}}],
    ['GoalScored',{GoalSpeed:100,GoalTime:1}],['GoalScored',{GoalSpeed:0,GoalTime:0,ImpactLocation:{X:20,Y:5200,Z:200}}],
    ['MatchEnded',{WinnerTeamNum:0}]
  ].map(([event,data])=>({at:fresh,sessionId,matchGuid:id,matchType:'ranked',event,data}))};
  assert.equal((await request('/api/batches',tokens.spieler2,goals)).status,200);
  const recent=await (await request('/api/live?source=real',tokens.spieler1)).json();
  const partner=recent.players.find(p=>p.player==='spieler2');
  assert.equal(partner.inMatch,false);
  assert.equal(partner.events.filter(e=>e.event==='GoalScored').length,2);
  assert.equal(partner.events.find(e=>e.event==='BallHit').data.Ball.Location.X,1);
  // One recorder leaves, the remaining recorder sees the goal and the result.
  const sharedId=randomUUID();
  const early={TeamNum:0,Shortcut:1,DisplayName:'Flo',Goals:0,Shots:1};
  const uploadPart=async (slot,events)=>{
    const part={id:randomUUID(),source:'simulation',version:1,records:events.map(([event,data],i)=>({
      event,data,at:new Date(Date.parse(fresh)+i*100).toISOString(),sessionId,matchGuid:sharedId,matchType:'casual'
    }))};
    assert.equal((await request('/api/batches',tokens[slot],part)).status,200);
  };
  await uploadPart('spieler1',[
    ['UpdateState',{Players:[{...early,PlayerSlot:'spieler1',Loadout:['Body_Grain','EngineAudio_DominusGT_REV']}]}],
    ['GoalScored',{GoalTime:42,GoalSpeed:110}],['MatchDestroyed',{}]
  ]);
  await uploadPart('spieler2',[
    ['UpdateState',{Players:[{...early,Goals:1,Shots:2},{PlayerSlot:'spieler2',TeamNum:0,Goals:0}],
      Game:{Teams:[{TeamNum:0,Score:1},{TeamNum:1,Score:0}]}}],
    ['UpdateState',{Players:[{PlayerSlot:'spieler2',TeamNum:0,Goals:0}],
      Game:{Teams:[{TeamNum:0,Score:1},{TeamNum:1,Score:0}]}}],
    ['GoalScored',{GoalTime:42,GoalSpeed:110,BallLastTouch:{Speed:88},Scorer:{TeamNum:0,PlayerSlot:'spieler1'}}],
    ['GoalScored',{GoalTime:0,GoalSpeed:0,BallLastTouch:{Speed:88},ImpactLocation:{X:100,Y:5200,Z:200}}],
    ['MatchEnded',{WinnerTeamNum:0}]
  ]);
  const read=async path=>(await request('/api/'+path+'?source=simulation',tokens.spieler1)).json();
  const result=(await read('analysis')).matches.find(m=>m.id===sharedId && m.player==='spieler1');
  assert.equal(result.result,'Sieg');
  assert.equal(result.aborted,true);
  assert.equal(result.supplemented,true);
  assert.equal(result.stats.Goals,1);
  assert.equal(result.stats.Shots,2);
  assert.equal(result.events.filter(e=>e.event==='GoalScored' && e.data.GoalSpeed>0).length,1);
  assert.equal(result.events.find(e=>e.data.ImpactLocation)?.data.ImpactLocation.Y,5200);
  const rec=(await read('matches')).matches.find(m=>m.match_guid===sharedId).recordings[0];
  assert.equal(rec.winner,0);
  assert.equal(rec.state.Game.Teams[0].Score,1);
  assert.equal(rec.state.Players[0].Shots,2);
  const report=await read('statistics');
  assert.equal(report.days.length,2);
  assert.deepEqual(report.vehicles.find(v=>v.player==='spieler1'),{
    player:'spieler1',body:'body_grain',matches:1,wins:1,losses:0,unknown:0,goals:1,goals_samples:1
  });
  assert.equal(report.vehicles.find(v=>v.player==='spieler2').body,null);
  const summary=report.totals.find(p=>p.player==='spieler1');
  assert.equal(summary.goals,1);
  assert.equal(summary.wins,1);
  assert.equal(summary.matches,1);
  const exitId = randomUUID();
  const exitRecord = (event,data) => ({at,sessionId,matchGuid:exitId,matchType:'ranked',event,data});
  for (const records of [
    [exitRecord('UpdateState',{Game:{bHasWinner:true,Winner:'Orange'}}),exitRecord('MatchEnded',{})],
    [exitRecord('MatchEnded',{}),exitRecord('MatchDestroyed',{})]
  ]) {
    const upload = { ...batch, source:'simulation', id:randomUUID(), records };
    assert.equal((await request('/api/batches',tokens.spieler2,upload)).status,200);
    assert.equal((await read('matches')).matches.find(m=>m.match_guid===exitId).recordings[0].winner,1);
  }
  assert.equal((await request('/api/statistics?source=real&days=-1', tokens.spieler1)).status, 400);
  const replay = { version:1, id:randomUUID().replaceAll('-',''), revision:'a'.repeat(64), at, arena:'Stadium_P',
    seconds:320, blue:1, orange:0, goals:[{team:0,second:20,scorer:0}],
    players:[{PlayerSlot:'spieler1',Name:'private',TeamNum:0,Score:200,Goals:1,Shots:3,Assists:0,Saves:2},
      {TeamNum:1,Score:10,Goals:0,Shots:2,Assists:0,Saves:1}] };
  const uploadReplay = data => request('/api/replays',tokens.spieler1,data);
  assert.equal((await uploadReplay({...replay,blue:-1})).status,422);
  for (const id of [replay.id, replay.id, matchGuid]) assert.equal((await uploadReplay({...replay,id})).status,200);
  const synced = async path => (await request('/api/'+path,tokens.spieler2)).json();
  const anonymous = {...replay,id:'b'.repeat(32),players:replay.players.map(({PlayerSlot,...p})=>p)};
  assert.equal((await uploadReplay(anonymous)).status,200);
  assert.equal((await synced('replays')).replays.length,0);
  const imported = (await synced('analysis?source=real')).matches;
  assert.equal(imported.find(m=>m.id===anonymous.id).player,'unassigned');
  const one = imported.find(m=>m.id===replay.id);
  assert.equal(one.origin,'replay');
  assert.deepEqual(one.finalScore,[1,0]);
  assert.equal(one.replay.Players[0].Name,undefined);
  assert.equal(one.replay.Replay.goals[0].second,20);
  assert.equal(imported.find(m=>m.id===matchGuid && m.player==='spieler1').origin,'live+replay');
  const mixed = imported.find(m=>m.id===matchGuid && m.player==='spieler1');
  assert.equal(mixed.liveStats,null);
  assert.equal(mixed.stats.Goals,1);
  assert.equal(mixed.liveDone,true);
  assert.equal(mixed.liveResult,'Offen');
  const secondLive = imported.find(m=>m.id===matchGuid && m.player==='spieler2');
  assert.equal(secondLive.liveStats.Goals,2);
  assert.equal(secondLive.liveResult,'Sieg');
  const combined = (await synced('statistics?source=real&days=all')).totals.find(p=>p.player==='spieler1');
  assert.equal(combined.replays,2);
  assert.equal(combined.matches,2);
  assert.equal((await synced('analysis?source=simulation')).matches.some(m=>m.origin==='replay'),false);

  // Only one PC recorded the end. The other player's upload may arrive much later.
  const pairId=randomUUID();
  const sendPair=async(slot,events)=>{
    const records=events.map(([event,data],i)=>({event,data,at:new Date(Date.parse(fresh)+i*100).toISOString(),
      sessionId,matchGuid:pairId,matchType:'casual'}));
    assert.equal((await request('/api/batches',tokens[slot],{
      version:1,id:randomUUID(),source:'simulation',records
    })).status,200);
  };
  const pairRows=async()=> (await read('analysis')).matches.filter(m=>m.id===pairId);
  const earlyPlayer={PlayerSlot:'spieler1',TeamNum:1,Goals:2};
  const recorder={PlayerSlot:'spieler2',TeamNum:1,Goals:1};
  await sendPair('spieler2',[
    ['UpdateState',{Players:[earlyPlayer,recorder]}],
    ['UpdateState',{Players:[recorder],Game:{Teams:[{TeamNum:0,Score:5},{TeamNum:1,Score:3}]}}]
  ]);
  assert.equal((await pairRows()).length,1);
  await sendPair('spieler2',[['MatchEnded',{WinnerTeamNum:0}]]);
  const before=await pairRows();
  assert.equal(before.length,2);
  assert.ok(before.every(m=>m.result==='Niederlage' && m.mode==='Team'));
  const inferred=before.find(m=>m.player==='spieler1');
  assert.equal(inferred.stats.Goals,2);
  assert.equal(inferred.supplemented,true);
  assert.equal(inferred.seconds,null);
  const pairForm=async()=> (await read('matches')).matches.find(m=>m.match_guid===pairId).recordings;
  assert.deepEqual((await pairForm()).map(r=>r.winner),[0,0]);
  const total=async()=> (await read('statistics')).totals.find(p=>p.player==='spieler1');
  const projected=await total();
  assert.equal(projected.losses,1);
  await sendPair('spieler1',[
    ['UpdateState',{Players:[{...earlyPlayer,Goals:1}],Game:{Teams:[{TeamNum:0,Score:2},{TeamNum:1,Score:1}]}}],
    ['MatchDestroyed',{}]
  ]);
  assert.equal((await pairRows()).length,2);
  assert.deepEqual(await total(),projected);
  assert.equal((await pairForm())[0].state.Game.Teams[0].Score,5);

  const lobbyId = randomUUID(), lateId = randomUUID(), duelId = randomUUID();
  const lobby = (id, player) => [
    ['PlayerJoined',{PlayerSlot:player,TeamNum:0}],
    ['UpdateState',{Game:{TimeSeconds:0,PlaylistId:2,Teams:[{TeamNum:0,Score:0},{TeamNum:1,Score:0}]},
      Players:[{PlayerSlot:player,TeamNum:0,Score:0},{Participant:2,TeamNum:0,Score:0}]}],
    ['MatchEnded',{}]
  ].map(([event,data])=>({event,data,at:fresh,sessionId,matchGuid:id,matchType:'casual'}));
  const mixedUpload={...batch,id:randomUUID(),records:[...lobby(lobbyId,'spieler1'),...lobby(lateId,'spieler1')]};
  const duel=lobby(duelId,'spieler2');
  duel[1].data.Players[1].TeamNum=1;
  for (const [slot,part] of [['spieler1',mixedUpload],['spieler2',{...batch,id:randomUUID(),records:lobby(lobbyId,'spieler2')}],
    ['spieler2',{...batch,id:randomUUID(),records:duel}]]) {
    assert.equal((await request('/api/batches',tokens[slot],part)).status,200);
  }
  const historyIds=async()=> (await synced('matches?source=real')).matches.map(m=>m.match_guid);
  assert.ok(!(await historyIds()).includes(lobbyId));
  assert.ok(!(await historyIds()).includes(lateId));
  assert.ok((await historyIds()).includes(duelId));
  assert.ok(!(await synced('analysis?source=real')).matches.some(m=>m.id===lobbyId));
  const delayed={...batch,id:randomUUID(),records:[{...lobby(lateId,'spieler2')[0],event:'RoundStarted',data:{}}]};
  assert.equal((await request('/api/batches',tokens.spieler2,delayed)).status,200);
  assert.ok((await historyIds()).includes(lateId));
  await assert.rejects(removeLobby(pool,lateId),/Abbruch/);
  await assert.rejects(removeLobby(pool,duelId),/Abbruch/);
  assert.equal(await removeLobby(pool,lobbyId),2);
  await rebuild(pool,()=>{},true);
  for (const table of ['match_sources','capture_match_events'])
    assert.equal((await pool.query(`SELECT * FROM ${table} WHERE match_guid=$1`,[lobbyId])).rows.length,0);
  assert.equal((await pool.query('SELECT 1 FROM analysis_index WHERE parts ? $1',[lobbyId])).rows.length,0);
  const kept=(await pool.query('SELECT payload FROM capture_batches WHERE batch_id=$1',[mixedUpload.id])).rows[0];
  assert.deepEqual(JSON.parse(gunzipSync(kept.payload)).records.map(r=>r.matchGuid),[lateId,lateId,lateId]);
  assert.ok((await historyIds()).includes(lateId));
  await assert.rejects(removeLobby(pool,lobbyId),/bereits entfernt/);
});
