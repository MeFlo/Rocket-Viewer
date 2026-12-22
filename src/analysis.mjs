import { mergeGoals } from './results.mjs';
import { gunzipSync } from 'node:zlib';
import { setTimeout as sleep } from 'node:timers/promises';

const revision = 3;
export async function setup(db) {
  await db.query(`CREATE TABLE IF NOT EXISTS analysis_index (
    source text, player text, batch_id uuid, revision int NOT NULL,
    parts jsonb NOT NULL, PRIMARY KEY(source,player,batch_id)
  )`);
  await db.query('CREATE INDEX IF NOT EXISTS analysis_matches ON analysis_index USING gin(parts)');
}

// Preserve the raw batch separately. Only retain boundaries and discrete events here.
export function project(records) {
  const parts = {};
  for (const {matchGuid, sessionId, at, event, data} of records) {
    const key = matchGuid ?? 'session';
    const list = parts[key] ??= [];
    let item = list.at(-1);
    if (!item || item.session !== sessionId) {
      item = {session:sessionId, start:at, end:at, events:[]};
      list.push(item);
    }
    if (at < item.start) item.start = at;
    if (at > item.end) item.end = at;
    if (event === 'UpdateState') {
      const game = data.Game;
      if (item.lastState && Date.parse(at)-Date.parse(item.lastState)>2000){
        item={session:sessionId,start:at,end:at,events:[]};
        list.push(item);
        list.at(-2).end=list.at(-2).lastState;
      }
      item.lastState=at;
      if (typeof game?.bReplay==='boolean' && item.replay!==game.bReplay) {
        item.replay=game.bReplay;
        (item.flags??=[]).push({at,replay:game.bReplay});
      }
      if (data.Players?.some(p => p.bBot === true)) item.bot = true;
      item.firstClock ??= game?.TimeSeconds;
    } else if (event !== 'ClockUpdatedSeconds') item.events.push({at,event,data});
  }
  return parts;
}

export async function indexBatch(db,player,batch) {
  await db.query(`INSERT INTO analysis_index VALUES($1,$2,$3,$4,$5)
    ON CONFLICT(source,player,batch_id) DO UPDATE SET revision=excluded.revision,parts=excluded.parts`,
    [batch.source,player,batch.id,revision,JSON.stringify(project(batch.records))]);
}

export async function rebuild(pool, progress=()=>{}, force=false) {
  // Keyset scan in small chunks, one worker, no transaction across batches.
  let cursor = ['', '', '00000000-0000-0000-0000-000000000000'];
  while (true) {
    const {rows} = await pool.query(`SELECT b.* FROM capture_batches b
      LEFT JOIN analysis_index i USING(source,player,batch_id)
      WHERE (b.source,b.player,b.batch_id)>($1,$2,$3) AND ($5 OR i.revision IS DISTINCT FROM $4)
      ORDER BY b.source,b.player,b.batch_id LIMIT 16`,[...cursor,revision,force]);
    if (!rows.length) return;
    for (const row of rows) {
      await indexBatch(pool,row.player,JSON.parse(gunzipSync(row.payload)));
      cursor = [row.source,row.player,row.batch_id];
    }
    progress(rows.length);
    await sleep(50);
  }
}

export function timeline(parts,player) {
  parts.sort((a,b)=>a.start.localeCompare(b.start));
  const events = parts.flatMap(p=>p.events).sort((a,b)=>a.at.localeCompare(b.at));
  let gaps = 0, seconds = 0, active = 0, running = null, previous;
  const intervals = [];
  for (const p of parts) {
    const start = Date.parse(p.start), end = Date.parse(p.end);
    if (previous != null && start-previous > 2000) { gaps++; running = null; }
    const from = previous == null || start-previous > 2000 ? start : previous;
    if (end > from) {
      seconds += (end-from)/1000;

      const last = intervals.at(-1);
      if (last && last[1] === from) last[1] = end;
      else intervals.push([from,end]);
    }
    previous = Math.max(previous ?? end,end);
    let t = from;
    for (const e of [...p.events,...(p.flags??[])].sort((a,b)=>a.at.localeCompare(b.at))) {
      const now = Math.max(t,Date.parse(e.at));
      if (running) active += (now-t)/1000;
      t = now;
      if (['RoundStarted','MatchUnpaused'].includes(e.event)) running = true;
      if (e.replay || ['GoalScored','MatchPaused','CountdownBegin','GoalReplayStart','MatchEnded'].includes(e.event)) running = false;
    }
    if (running && end>t) active += (end-t)/1000;
  }
  const joins = events.filter(e=>e.event==='PlayerJoined' && e.data.PlayerSlot===player);
  return {start:parts[0]?.start, session:parts[0]?.session, events, gaps, intervals,
    seconds:seconds || null, active:active || null, bot:parts.some(p=>p.bot) || null,
    rejoined:joins.length>1 || events.some(e=>e.event==='PlayerLeft' && e.data.PlayerSlot===player && joins.some(j=>j.at>e.at)),
    late:joins.some(j=>events.some(e=>e.event==='RoundStarted' && e.at<j.at))};
}

export async function report(pool,source,offset) {
  const {rows} = await pool.query(`WITH page AS (
    SELECT match_guid,max(latest_at) AS latest FROM viewer_history WHERE source=$1
    GROUP BY match_guid ORDER BY latest DESC,match_guid LIMIT 50 OFFSET $2)
    SELECT m.*,page.latest FROM page JOIN viewer_history m USING(match_guid)
    WHERE m.source=$1 ORDER BY latest DESC,match_guid,player`,[source,offset]);
  const ids = [...new Set(rows.map(r=>r.match_guid))];
  const index = new Map();
  if (ids.length) {
    const {rows:chunks} = await pool.query(`SELECT player,parts FROM analysis_index
      WHERE source=$1 AND parts ?| $2::text[]`,[source,ids]);
    for (const {player,parts} of chunks) for (const [id,list] of Object.entries(parts)) {
      const key = player+id;
      if (!index.has(key)) index.set(key,[]);
      index.get(key).push(...list);
    }
  }
  const matches = rows.map(r=>{
    const others = rows.filter(o=>o.match_guid===r.match_guid);
    const winners = [...new Set(others.map(o=>o.winner).filter(w=>w===0 || w===1))];
    // Only fill missing counters from an explicitly identified player in the same match.
    const get = o=>{
      if(o.personal!==undefined)return o.personal??undefined;
      const own=o.state?.Players?.find(p=>p.PlayerSlot===o.player);
      const alternate=others.find(n=>n.player!==o.player)?.state?.Players?.find(p=>p.PlayerSlot===o.player);
      if(!alternate)return own;
      const merged={...own};
      for (const key of ['TeamNum','Goals','Score','Shots','Assists','Touches','Demos','Saves']) {
        if(merged[key]==null && alternate[key]!=null)merged[key]=alternate[key];
      }
      return merged;
    };
    const p = get(r), team = p?.TeamNum;
    const peer = others.find(o=>o.player!==r.player);
    const opponent = peer && get(peer)?.TeamNum;
    const mode = !peer ? 'Einzel' : ![0,1].includes(team)||![0,1].includes(opponent) ? 'Unklar' : team===opponent?'Team':'Duell';
    const finished = others.some(o=>o.ended_at);
    const left = r.left_at && (!r.state_at || r.left_at>=r.state_at);
    const result = winners.length===1 && [0,1].includes(team) ? team===winners[0]?'Sieg':'Niederlage':'Offen';
    const parts=index.get(r.player+r.match_guid)??[];
    const info = timeline(parts,r.player);
    info.supplemented=Boolean(p && Object.keys(p).some(key=>r.state?.Players?.find(n=>n.PlayerSlot===r.player)?.[key]!==p[key]));
    info.gapTimes=[];
    for (let i=1;i<parts.length;i++){
      if(Date.parse(parts[i].start)-Date.parse(parts[i-1].end)>2000)
        info.gapTimes.push([parts[i-1].end,parts[i].start]);
    }
    return {...info,id:r.match_guid,player:r.player,at:info.start??r.latest_at,category:r.match_type,
      playlist:r.state?.Game?.PlaylistId,arena:r.state?.Game?.Arena,mode,result,
      done:Boolean(finished||left),aborted:Boolean(left&&!r.ended_at && (!finished || r.left_at<peer?.ended_at)),
      origin:r.origin, replay:r.replay_state, stats:p, conflict:winners.length>1};
  });
  const originalEvents=new Map(matches.map(m=>[m,m.events]));
  for (const m of matches) {
    const peer = matches.find(n=>n.id===m.id && n.player!==m.player);
    if(peer){
      const combined=mergeGoals(m.events,originalEvents.get(peer));
      m.events=combined.events;
      m.supplemented ||= combined.changed || (!m.events.some(e=>e.event==='MatchEnded') && peer.events.some(e=>e.event==='MatchEnded'));
    }
    if (peer && m.mode==='Team' && m.session && peer.session) {
      m.sharedSession = [m,peer].sort((a,b)=>a.player.localeCompare(b.player)).map(x=>x.session).join('/');
      m.sharedSeconds = m.intervals.reduce((sum,[a,b])=>sum+peer.intervals.reduce(
        (s,[c,d])=>s+Math.max(0,Math.min(b,d)-Math.max(a,c))/1000,0),0);
    }
  }
  const sessions = offset ? [] : (await pool.query(`SELECT player,session_id,started_at,ended_at,uncertain
    FROM capture_sessions WHERE source=$1 ORDER BY started_at DESC`,[source])).rows;
  for (const m of matches) delete m.intervals;
  return {matches,sessions,next:ids.length===50?offset+50:null};
}
