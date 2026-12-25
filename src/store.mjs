import { setupReplays } from './replays.mjs';
import { setupResults,resolvedRecording } from './results.mjs';
import { setup,indexBatch } from './analysis.mjs';
import { createHash } from 'node:crypto';
import { gzipSync } from 'node:zlib';

const initialSchema = `
  CREATE TABLE capture_batches (
    source text NOT NULL,
    player text NOT NULL,
    batch_id uuid NOT NULL,
    received_at timestamptz NOT NULL DEFAULT now(),
    digest text NOT NULL,
    payload bytea NOT NULL,
    PRIMARY KEY (source, player, batch_id)
  );
  CREATE TABLE capture_sessions (
    source text NOT NULL,
    player text NOT NULL,
    session_id uuid NOT NULL,
    started_at timestamptz,
    ended_at timestamptz,
    uncertain boolean,
    PRIMARY KEY (source, player, session_id)
  );
  CREATE TABLE match_sources (
    source text NOT NULL,
    match_guid text NOT NULL,
    player text NOT NULL,
    match_type text NOT NULL,
    latest_at timestamptz NOT NULL,
    state_at timestamptz,
    state jsonb,
    winner smallint,
    ended_at timestamptz,
    left_at timestamptz,
    PRIMARY KEY (source, match_guid, player)
  );
  CREATE INDEX match_sources_latest ON match_sources (source, player, latest_at DESC);
  CREATE TABLE player_presence (
    source text NOT NULL, player text NOT NULL, seen_at timestamptz NOT NULL,
    PRIMARY KEY (source, player)
  );
`;

export async function migrate(pool) {
  const db = await pool.connect();
  try {
    await db.query('BEGIN');
    await db.query('SELECT pg_advisory_xact_lock(721594)');
    await db.query('CREATE TABLE IF NOT EXISTS schema_versions (version integer PRIMARY KEY)');
    await db.query('CREATE TABLE IF NOT EXISTS windows_updates (required boolean PRIMARY KEY CHECK (required))');
    await db.query('ALTER TABLE windows_updates ADD COLUMN IF NOT EXISTS target_version text');
    await db.query('CREATE TABLE IF NOT EXISTS admin_password (singleton boolean PRIMARY KEY CHECK (singleton), salt text NOT NULL, digest text NOT NULL)');
    const installed = await db.query('SELECT coalesce(max(version), 0) as version FROM schema_versions');
    const version = installed.rows[0].version;
    if (version > 2) throw new Error('Das Datenbankschema ist neuer als diese Serverversion.');
    if (version === 0) {
      await db.query(initialSchema);
      await db.query('INSERT INTO schema_versions VALUES (1)');
    }
    if (version < 2) {
      await db.query(`
        CREATE TABLE capture_match_events (
          source text NOT NULL,
          player text NOT NULL,
          batch_id uuid NOT NULL,
          ordinal integer NOT NULL,
          match_guid text NOT NULL,
          at timestamptz NOT NULL,
          event text NOT NULL,
          data jsonb NOT NULL,
          PRIMARY KEY (source, player, batch_id, ordinal)
        )
      `);
      await db.query(`
        CREATE INDEX capture_match_events_latest
        ON capture_match_events (source, player, match_guid, at DESC, batch_id, ordinal)
      `);
      await db.query('INSERT INTO schema_versions VALUES (2)');
    }
    await setup(db);
    await setupResults(db);
    await setupReplays(db);
    await db.query('COMMIT');
  } catch (error) {
    await db.query('ROLLBACK');
    throw error;
  } finally {
    db.release();
  }
}

const feedEvents = new Set([
  'BallHit', 'GoalScored', 'StatfeedEvent', 'CrossbarHit', 'RoundStarted', 'MatchEnded', 'PlayerJoined', 'PlayerLeft',
]);

function summarizeBatch(records) {
  const matches = new Map();
  const sessions = new Map();
  for (const record of records) {
    const { at, event, data, matchGuid, matchType, sessionId } = record;
    if (event === 'SessionStarted' || event === 'SessionEnded') {
      const session = sessions.get(sessionId) ?? {};
      if (event === 'SessionStarted') session.started = at;
      else {
        session.ended = at;
        session.uncertain = data.Uncertain;
      }
      sessions.set(sessionId, session);
    }
    if (!matchGuid) continue;
    const match = matches.get(matchGuid) ?? { latestAt: at, matchType };
    const clock = event === 'ClockUpdatedSeconds' ? data : data.Game;
    if (['RoundStarted','BallHit','GoalScored','CrossbarHit'].includes(event) ||
        clock?.bOvertime || clock?.bHasWinner || (clock?.TimeSeconds > 0 && clock.TimeSeconds < 300) ||
        clock?.Teams?.some(t => t.Score > 0) ||
        data.Players?.some(p => ['Goals','Score','Shots','Saves','Assists','Touches','Demos'].some(k=>p[k]>0)))
      match.played = true;
    if (at > match.latestAt) match.latestAt = at;
    if(event==='UpdateState' && data.Players) {
      // A player can disappear before the last snapshot, even within a single upload.
      match.roster ??= {};
      for(const p of data.Players){
        const key=p.PlayerSlot ?? (p.Participant ? 'p'+p.Participant : p.Shortcut ? 's'+p.Shortcut : null);
        if(!key)continue;
        const {PlayerSlot,Participant,DisplayName,Shortcut,TeamNum,Goals,Score,Shots,Assists,Touches,Demos,Saves}=p;
        match.roster[key]={PlayerSlot,Participant,DisplayName,Shortcut,TeamNum,Goals,Score,Shots,Assists,Touches,Demos,Saves};
      }
    }
    if (event === 'UpdateState' && (!match.stateAt || at >= match.stateAt)) {
      match.stateAt = at;
      match.state = data;
    }
    const game = event === 'UpdateState' ? data.Game : null;
    const winner = event === 'MatchEnded' ? data.WinnerTeamNum :
      game?.bHasWinner === true ? ['Blue', 'Orange'].indexOf(game.Winner) : null;
    if (winner === 0 || winner === 1) {
      if (match.winner == null || at >= match.ended) match.winner = winner;
      if (!match.ended || at > match.ended) match.ended = at;
    } else if (event === 'MatchEnded' && !match.ended) match.ended = at;
    if (event === 'MatchDestroyed' && (!match.left || at >= match.left)) match.left = at;
    matches.set(matchGuid, match);
  }
  return { matches, sessions };
}

export async function persistBatch(pool, player, batch) {
  const { source, id } = batch;
  const payload = JSON.stringify(batch);
  const digest = createHash('sha256').update(payload).digest('hex');
  const db = await pool.connect();
  try {
    await db.query('BEGIN');
    await db.query('SET LOCAL synchronous_commit = on');
    const inserted = await db.query(`
      INSERT INTO capture_batches (source, player, batch_id, digest, payload)
      VALUES ($1, $2, $3, $4, $5)
      ON CONFLICT DO NOTHING
    `, [source, player, id, digest, gzipSync(payload)]);
    if (!inserted.rowCount) {
      const known = await db.query(`
        SELECT digest FROM capture_batches WHERE source = $1 AND player = $2 AND batch_id = $3
      `, [source, player, id]);
      await db.query('ROLLBACK');
      return known.rows[0]?.digest === digest;
    }

    await indexBatch(db,player,batch);
    const feed = batch.records.flatMap((record, ordinal) =>
      record.matchGuid && feedEvents.has(record.event) ? [{
        ordinal, match_guid: record.matchGuid, at: record.at, event: record.event, data: record.data,
      }] : []);
    if (feed.length) await db.query(`
      INSERT INTO capture_match_events (source, player, batch_id, ordinal, match_guid, at, event, data)
      SELECT $1, $2, $3, ordinal, match_guid, at, event, data
      FROM jsonb_to_recordset($4::jsonb)
        AS e(ordinal integer, match_guid text, at timestamptz, event text, data jsonb)
    `, [source, player, id, JSON.stringify(feed)]);

    const { matches, sessions } = summarizeBatch(batch.records);
    for (const [sessionId, session] of sessions) {
      await db.query(`
        INSERT INTO capture_sessions VALUES ($1, $2, $3, $4, $5, $6)
        ON CONFLICT (source, player, session_id) DO UPDATE SET
          started_at = coalesce(capture_sessions.started_at, excluded.started_at),
          ended_at = greatest(capture_sessions.ended_at, excluded.ended_at),
          uncertain = coalesce(excluded.uncertain, capture_sessions.uncertain)
      `, [source, player, sessionId, session.started, session.ended, session.uncertain]);
    }
    for (const [guid, match] of matches) {
      await db.query(`
        INSERT INTO match_sources (source,match_guid,player,match_type,latest_at,state_at,state,winner,ended_at,left_at,last_players,play_seen)
        VALUES ($1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11,$12)
        ON CONFLICT (source, match_guid, player) DO UPDATE SET
          play_seen = match_sources.play_seen OR excluded.play_seen,
          last_players = CASE WHEN excluded.state_at < match_sources.state_at
            THEN excluded.last_players || match_sources.last_players
            ELSE match_sources.last_players || excluded.last_players END,
          latest_at = greatest(match_sources.latest_at, excluded.latest_at),
          state_at = greatest(match_sources.state_at, excluded.state_at),
          state = CASE WHEN excluded.state_at IS NOT NULL AND
            (match_sources.state_at IS NULL OR excluded.state_at >= match_sources.state_at)
            THEN excluded.state ELSE match_sources.state END,
          winner = CASE WHEN excluded.winner IS NOT NULL AND
            (match_sources.winner IS NULL OR excluded.ended_at >= match_sources.ended_at)
            THEN excluded.winner ELSE match_sources.winner END,
          ended_at = greatest(match_sources.ended_at, excluded.ended_at),
          left_at = greatest(match_sources.left_at, excluded.left_at)
      `, [source, guid, player, match.matchType, match.latestAt, match.stateAt,
        match.state, match.winner, match.ended, match.left,JSON.stringify(match.roster??{}), Boolean(match.played)]);
    }
    await db.query('COMMIT');
    return true;
  } catch (error) {
    await db.query('ROLLBACK');
    throw error;
  } finally {
    db.release();
  }
}

export async function live(pool, source, player) {
  await pool.query(`
    INSERT INTO player_presence VALUES ($1, $2, clock_timestamp())
    ON CONFLICT (source, player) DO UPDATE SET seen_at = excluded.seen_at
    WHERE player_presence.seen_at < excluded.seen_at - interval '3 seconds'
  `, [source, player]);
  const { rows } = await pool.query(`
    SELECT p.player, p.seen_at > now() - interval '12 seconds' AS online, m.match_guid,
      m.state_at, m.state, m.ended_at, m.left_at
    FROM player_presence p
    LEFT JOIN LATERAL (
      SELECT * FROM match_sources
      WHERE source = p.source AND player = p.player
      ORDER BY latest_at DESC LIMIT 1
    ) m ON true
    WHERE p.source = $1
    ORDER BY p.player
  `, [source]);
  return Promise.all(rows.map(async ({ player: slot, online, match_guid, state_at, state, ended_at, left_at }) => {
    const inMatch = Boolean(online && state_at && !ended_at && (!left_at || state_at > left_at)
      && Math.abs(Date.now() - state_at.getTime()) < 12000);
    // A winning goal can be in the same upload as MatchEnded.
    const justEnded = ended_at && Math.abs(Date.now()-ended_at.getTime()) < 6000;
    const events = slot !== player && (inMatch || justEnded) && match_guid ? await latestEvents(pool, source, slot, match_guid) : [];
    return {
      player: slot, online, matchGuid: match_guid, at: state_at, state, inMatch, events,
    };
  }));
}

async function latestEvents(pool, source, player, matchGuid) {
  const { rows } = await pool.query(`
    SELECT concat(batch_id, ':', ordinal) AS id, match_guid AS "matchGuid", at, event, data
    FROM capture_match_events
    WHERE source = $1 AND player = $2 AND match_guid = $3
    ORDER BY at DESC, batch_id, ordinal DESC LIMIT 20
  `, [source, player, matchGuid]);
  return rows;
}

export async function recentMatches(pool, source) {
  const { rows } = await pool.query(`
    WITH page AS (
      SELECT match_guid, max(latest_at) AS last_seen FROM viewer_matches
      WHERE source=$1 GROUP BY match_guid ORDER BY last_seen DESC,match_guid LIMIT 30
    ) SELECT m.*,page.last_seen FROM page JOIN viewer_matches m USING(match_guid)
      WHERE m.source=$1 ORDER BY last_seen DESC,match_guid,player
  `, [source]);
  const grouped=new Map();
  for(const row of rows){
    if(!grouped.has(row.match_guid))grouped.set(row.match_guid,{
      match_guid:row.match_guid, latest_at:row.last_seen, recordings:[]
    });
    grouped.get(row.match_guid).recordings.push({...resolvedRecording(row), origin:row.origin});
  }
  return [...grouped.values()];
}

export async function databaseStatus(pool) {
  const { rows } = await pool.query(`
    SELECT pg_database_size(current_database())::text AS database_bytes,
      pg_total_relation_size('capture_batches')::text AS batch_storage_bytes
  `);
  const recordings = await pool.query(`
    SELECT source,
      (SELECT count(DISTINCT match_guid)::int FROM match_sources m WHERE m.source = s.source
        AND NOT EXISTS (SELECT 1 FROM empty_lobbies l WHERE l.source=m.source AND l.match_guid=m.match_guid)) AS matches,
      (SELECT count(*)::int FROM capture_sessions c WHERE c.source = s.source) AS sessions
    FROM (VALUES ('real'), ('simulation')) s(source)
  `);
  const players = await pool.query(`
    SELECT player, seen_at, seen_at > now() - interval '12 seconds' AS online
    FROM player_presence WHERE source = 'real' ORDER BY player
  `);
  const usage = await pool.query(`
    SELECT source, player, sum(octet_length(payload))::text AS bytes
    FROM capture_batches GROUP BY source,player ORDER BY source,player
  `);
  return { ...rows[0], recordings: recordings.rows, players: players.rows, usage:usage.rows };
}
