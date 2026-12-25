// A read-only projection. Neither recorder's original packets nor its personal time are replaced.
const fields = ['Goals','Score','Shots','Assists','Touches','Demos','Saves'];
const counters = fields.map(key =>
  `'${key}', greatest((a.p->>'${key}')::numeric, (b.p->>'${key}')::numeric)`).join(',\n');

export async function setupResults(db) {
  await db.query("ALTER TABLE match_sources ADD COLUMN IF NOT EXISTS last_players jsonb NOT NULL DEFAULT '{}'::jsonb");
  await db.query("ALTER TABLE match_sources ADD COLUMN IF NOT EXISTS play_seen boolean NOT NULL DEFAULT false");
  // Keep the original uploads. A late packet from either recorder can prove
  // that play started, even after the lobby has disappeared from the history.
  await db.query(`CREATE OR REPLACE VIEW empty_lobbies AS
    WITH candidates AS (
    SELECT m.source, m.match_guid
    FROM match_sources m
    GROUP BY m.source, m.match_guid
    HAVING bool_and(m.match_type IN ('casual','ranked','turnier')
      AND m.winner IS NULL AND NOT m.play_seen
      AND (m.ended_at IS NOT NULL OR m.left_at IS NOT NULL)
      AND coalesce(m.state->'Game'->>'bOvertime','false')='false'
      AND coalesce(m.state->'Game'->>'bHasWinner','false')='false'
      AND coalesce((m.state->'Game'->>'TimeSeconds')::numeric,0) IN (0,300)
      AND NOT EXISTS (SELECT 1 FROM jsonb_array_elements(m.state->'Game'->'Teams') t
                      WHERE (t->>'Score')::numeric > 0))
    )
    SELECT c.source, c.match_guid FROM candidates c
    JOIN match_sources m USING (source,match_guid)
    CROSS JOIN LATERAL (
      SELECT p->>'TeamNum' AS team, greatest((p->>'Score')::numeric,(p->>'Goals')::numeric,
        (p->>'Shots')::numeric,(p->>'Saves')::numeric,(p->>'Touches')::numeric,
        (p->>'Assists')::numeric,(p->>'Demos')::numeric,0)>0 AS active
      FROM (SELECT value AS p FROM jsonb_each(m.last_players)
            UNION ALL SELECT value FROM jsonb_array_elements(m.state->'Players')) players
      WHERE p->>'TeamNum' IN ('0','1')
    ) roster
    WHERE NOT EXISTS (SELECT 1 FROM capture_match_events e
        WHERE e.source=c.source AND e.match_guid=c.match_guid AND e.player IN ('spieler1','spieler2')
          AND e.event IN ('RoundStarted','BallHit','CrossbarHit','GoalScored'))
    GROUP BY c.source, c.match_guid
    HAVING count(DISTINCT roster.team)=1 AND NOT bool_or(roster.active)`);
  await db.query(`CREATE OR REPLACE VIEW resolved_matches AS
    SELECT m.source,m.match_guid,m.player,m.match_type,m.latest_at,m.state_at,m.state,m.winner,m.ended_at,m.left_at,
      other.ended_at AS peer_end, other.winner AS peer_winner, other.state AS peer_state,
      CASE WHEN a.p IS NOT NULL OR b.p IS NOT NULL THEN
        coalesce(a.p,'{}'::jsonb) || jsonb_strip_nulls(jsonb_build_object(
          'PlayerSlot',m.player, 'TeamNum',coalesce(a.p->'TeamNum',b.p->'TeamNum'), ${counters}))
      END AS personal
    FROM match_sources m
    LEFT JOIN match_sources other ON other.source=m.source AND other.match_guid=m.match_guid
      AND other.player<>m.player AND other.match_type=m.match_type
    LEFT JOIN LATERAL (
      SELECT v AS p FROM (
        SELECT v,0 AS priority FROM jsonb_array_elements(m.state->'Players') v
        UNION ALL SELECT value,1 FROM jsonb_each(m.last_players)
      ) own_players
      WHERE v->>'PlayerSlot'=m.player ORDER BY priority LIMIT 1
    ) a ON true
    LEFT JOIN LATERAL (
      SELECT jsonb_agg(v)->0 AS p FROM (
        SELECT value AS v FROM jsonb_each(other.last_players)
        UNION ALL SELECT v FROM jsonb_array_elements(other.state->'Players') v WHERE other.last_players='{}'::jsonb
      ) other_players
      WHERE (v->>'PlayerSlot'=m.player OR (
        v->>'PlayerSlot' IS NULL AND v->>'Shortcut'=a.p->>'Shortcut'
        AND v->>'DisplayName'=a.p->>'DisplayName' AND v->>'TeamNum'=a.p->>'TeamNum'))
        AND (a.p->>'TeamNum' IS NULL OR v->>'TeamNum' IS NULL OR v->>'TeamNum'=a.p->>'TeamNum')
      HAVING count(*)=1
    ) b ON true
    WHERE NOT EXISTS (SELECT 1 FROM empty_lobbies l WHERE l.source=m.source AND l.match_guid=m.match_guid)
    UNION ALL
    -- One recorder can identify both accounts. Never create a second session
    -- or count this projection twice when the other uploader reconnects.
    SELECT m.source, m.match_guid, partner.slot, m.match_type, m.latest_at,
      NULL::timestamptz, jsonb_build_object('Game',m.state->'Game'),
      NULL::smallint, NULL::timestamptz, NULL::timestamptz,
      m.ended_at, m.winner, m.state, m.last_players->partner.slot
    FROM match_sources m
    CROSS JOIN LATERAL (SELECT CASE m.player WHEN 'spieler1' THEN 'spieler2' ELSE 'spieler1' END AS slot) partner
    WHERE m.match_type IN ('ranked','casual','turnier')
      AND m.ended_at IS NOT NULL AND m.winner IN (0,1)
      AND m.last_players->m.player->>'TeamNum' IN ('0','1')
      AND m.last_players->partner.slot->>'PlayerSlot'=partner.slot
      AND m.last_players->partner.slot->>'TeamNum' IN ('0','1')
      AND NOT EXISTS (SELECT 1 FROM match_sources own WHERE own.source=m.source
        AND own.match_guid=m.match_guid AND own.player=partner.slot)`);
}

export function resolvedRecording(row) {
  const {player,match_type:type,left_at:left,personal}=row;
  const ended=row.ended_at??row.peer_end;
  const winners=new Set([row.winner,row.peer_winner].filter(w=>w===0||w===1));
  const winner=winners.size===1?[...winners][0]:null;
  const state=structuredClone(row.state??{});
  if (personal) {
    state.Players??=[];
    const i=state.Players.findIndex(p=>p.PlayerSlot===player);
    if(i<0)state.Players.push(personal);
    else state.Players[i]=personal;
  }
  if(row.peer_end && (!row.ended_at || row.winner == null && row.peer_winner != null) && row.peer_state?.Game?.Teams?.length===2 &&
     row.peer_state.Game.Teams.every(t=>Number.isFinite(t.Score))){
    state.Game??={};
    state.Game.Teams=row.peer_state.Game.Teams;
  }
  return {player,type,winner,ended,left,state};
}

const isReplay = e=>e.data.GoalSpeed===0 && e.data.GoalTime===0;
const time = e=>Date.parse(e.at);
function compatible(a,b) {
  if(isReplay(a)!==isReplay(b))return false;
  const x=a.data, y=b.data;
  if(x.Scorer?.TeamNum!=null && y.Scorer?.TeamNum!=null && x.Scorer.TeamNum!==y.Scorer.TeamNum)return false;
  const delta=Math.abs(time(a)-time(b));
  return delta<=4000 || (delta<15000 && x.GoalTime>0 && x.GoalTime===y.GoalTime &&
    x.GoalSpeed>0 && x.GoalSpeed===y.GoalSpeed);
}

// Match one event from each recorder at most once. Keep replay corrections separate.
export function mergeGoals(local,peer) {
  const available=local.filter(e=>e.event==='GoalScored');
  const result=local.slice();
  let changed=false;
  for(const other of peer.filter(e=>e.event==='GoalScored')){
    const candidate=available.filter(e=>compatible(e,other))
      .sort((a,b)=>Math.abs(time(a)-time(other))-Math.abs(time(b)-time(other)))[0];
    if(!candidate){
      result.push({...other,supplemented:true});
      changed=true;
      continue;
    }
    available.splice(available.indexOf(candidate),1);
    const data=structuredClone(candidate.data);
    for(const key of ['Scorer','Assister','BallLastTouch','ImpactLocation','GoalSpeed','GoalTime']){
      const value=other.data[key];
      if(value==null)continue;
      if(data[key]==null || (key==='BallLastTouch' && !data[key].Speed && value.Speed>0) ||
         (key==='ImpactLocation' && Math.abs(data[key].Y??0)<4500 && Math.abs(value.Y)>=4500))
        data[key]=value;
      else if(typeof value==='object') {
        for(const [field,item] of Object.entries(value))
          if(field!=='Participant' && data[key][field]==null)data[key][field]=item;
      }
    }
    if(JSON.stringify(data)!==JSON.stringify(candidate.data)){
      result[result.indexOf(candidate)]={...candidate,data,supplemented:true};
      changed=true;
    }
  }
  return {events:result.sort((a,b)=>time(a)-time(b)),changed};
}
