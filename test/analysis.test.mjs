import test from 'node:test';
import assert from 'node:assert/strict';
import {project,timeline,report} from '../src/analysis.mjs';

const at=n=>new Date(1700000000000+n*1000).toISOString();
test('Spieluhr folgt Ereignissen über Paketgrenzen und bleibt bei Lücken unbekannt',()=>{
  const record=(n,event,data={})=>({matchGuid:'id',sessionId:'a',at:at(n),event,data});
  const first=project([record(0,'UpdateState',{Game:{TimeSeconds:298,bOvertime:false,bReplay:false}})]).id;
  const second=project([record(.1,'BallHit'),record(.2,'GoalReplayStart'),record(.3,'BallHit'),
    record(.5,'ClockUpdatedSeconds',{TimeSeconds:1,bOvertime:true}), record(.6,'RoundStarted'), record(.7,'BallHit')]).id;
  const last=project([record(7,'BallHit')]).id;
  const hits=timeline([...second,...last,...first],'spieler1').events.filter(e=>e.event==='BallHit');
  assert.deepEqual(hits.map(e=>[e.clock,e.overtime,e.replay]),[
    [298,false,false],[298,false,true],[1,true,false],[undefined,undefined,undefined]]);
});
const records=(sessionId='a',start=0)=>[
  [start,'RoundStarted'],[1,'UpdateState'],[2,'GoalScored'],[3,'GoalReplayStart'],
  [4,'RoundStarted'],[5,'MatchEnded']
].map(([time,event])=>({matchGuid:'id',sessionId,at:at(time),event,data:{}}));

test('Aktive Zeit schließt Torpause und erkennbare Lücken aus',()=>{
  const parts=project(records()).id;
  const row=timeline(parts,'spieler1');
  assert.equal(row.seconds,5);
  assert.equal(row.active,3);
  assert.equal(row.events.length,5);
  const gap=timeline([...parts,...project([{...records()[1],at:at(20)}]).id],'spieler1');
  assert.equal(gap.gaps,1);
  assert.equal(gap.seconds,5);
  assert.equal(timeline([],'spieler1').seconds,null);
});

test('Teamzeit ist die Schnittmenge der Aufnahmen. Duelle und widersprüchliche Ergebnisse bleiben getrennt',async()=>{
  const rows=['spieler1','spieler2'].map(player=>({match_guid:'id',player,match_type:'ranked',winner:0,
    ended_at:at(5),state:{Players:[{PlayerSlot:player,TeamNum:0}]}}));
  const chunks=rows.map(({player},n)=>({player,parts:project(records(player,n))}));
  const pool={query:async sql=>({rows:sql.includes('WITH page')?rows:sql.includes('analysis_index')?chunks:[]})};
  const team=(await report(pool,'real',0)).matches;
  assert.equal(team[0].sharedSeconds,4);
  assert.equal(team[0].sharedSession,team[1].sharedSession);
  assert.equal(team[1].result,'Sieg');
  rows[1].state.Players[0].TeamNum=1;
  rows[1].winner=1;
  const duel=(await report(pool,'real',0)).matches;
  assert.equal(duel[1].mode,'Duell');
  assert.equal(duel[1].result,'Offen');
  assert.equal(duel[0].sharedSeconds,undefined);
});
test('Analyse lädt kleine Gruppen und übernimmt Pakete über Gruppengrenzen nur einmal',async()=>{
  const rows=Array.from({length:12},(_,i)=>({match_guid:'id'+i,player:'spieler1',origin:'live'}));
  const parts=Object.fromEntries(rows.map(r=>[r.match_guid,project(records()).id]));
  const groups=[];
  const pool={query:async(sql,params)=>{
    if(sql.includes('WITH page'))return {rows};
    if(!sql.includes('analysis_index'))return {rows:[]};
    groups.push(params[1].length);
    return {rows:[{player:'spieler1',parts}]};
  }};
  const result=await report(pool,'real',0);
  assert.deepEqual(groups,[5,5,2]);
  assert.equal(result.matches.length,12);
  assert.ok(result.matches.every(m=>m.events.length===5 && m.active===3));
});
