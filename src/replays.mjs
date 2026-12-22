import { MATCH_GUID, PLAYER_SLOTS } from './protocol.mjs';

const counter = n => Number.isInteger(n) && n >= 0 && n <= 1000000;
const team = n => n === 0 || n === 1;
const fields = ['Goals', 'Shots', 'Score', 'Saves', 'Assists'];

export function validateReplay(input) {
  const { id, revision, at, arena, blue, orange, players, goals, seconds } = input;
  if (typeof id !== 'string' || !MATCH_GUID.test(id) || /^0+$/.test(id.replaceAll('-', '')) ||
      typeof revision !== 'string' || !/^[a-f0-9]{64}$/.test(revision) ||
      typeof at !== 'string' || !Number.isFinite(Date.parse(at)) || Date.parse(at) < Date.UTC(2015, 0) ||
      Date.parse(at) > Date.now() + 86400000 ||
      typeof arena !== 'string' || !/^[\w.-]{1,128}$/.test(arena) ||
      !counter(blue) || !counter(orange) || !counter(seconds) ||
      !Array.isArray(players) || players.length < 1 || players.length > 64 ||
      !Array.isArray(goals) || goals.length > 4096) return;
  const slots = new Set();
  const roster = [];
  for (const p of players) {
    if (!team(p?.TeamNum) || fields.some(k => !counter(p[k]))) return;
    const row = { TeamNum: p.TeamNum };
    for (const key of fields) row[key] = p[key];
    if (p.PlayerSlot != null) {
      if (!PLAYER_SLOTS.includes(p.PlayerSlot) || slots.has(p.PlayerSlot)) return;
      slots.add(p.PlayerSlot);
      row.PlayerSlot = p.PlayerSlot;
    }
    roster.push(row);
  }
  const timeline = [];
  for (const g of goals) {
    if (!team(g?.team) || !counter(g.second) || g.second > seconds ||
        (g.scorer != null && (!counter(g.scorer) || roster[g.scorer]?.TeamNum !== g.team))) return;
    timeline.push({ team: g.team, second: g.second, scorer: g.scorer ?? null });
  }
  return { id: id.toLowerCase().replaceAll('-', ''), revision, at, state: {
    Game: { Arena: arena, Teams: [{ TeamNum: 0, Score: blue }, { TeamNum: 1, Score: orange }] },
    Players: roster, Replay: { seconds, goals: timeline }
  }, winner: blue === orange ? null : Number(orange > blue) };
}

export async function saveReplay(pool, player, replay) {
  await pool.query(`INSERT INTO replay_sources (uploader, match_guid, revision, played_at, state, winner)
    VALUES ($1,$2,$3,$4,$5,$6)
    ON CONFLICT (uploader, match_guid) DO UPDATE SET revision=excluded.revision,
      played_at=excluded.played_at, state=excluded.state, winner=excluded.winner
    WHERE replay_sources.revision <> excluded.revision`,
    [player, replay.id, replay.revision, replay.at, JSON.stringify(replay.state), replay.winner]);
}

export async function setupReplays(db) {
  await db.query(`CREATE TABLE IF NOT EXISTS replay_sources (
    uploader text NOT NULL, match_guid text NOT NULL, revision text NOT NULL,
    played_at timestamptz NOT NULL, state jsonb NOT NULL, winner smallint,
    PRIMARY KEY (uploader, match_guid))`);
  await db.query(`CREATE OR REPLACE VIEW replay_catalog AS
    SELECT r.uploader, r.state, r.played_at, r.winner, coalesce(l.original,r.match_guid) AS match_guid
    FROM replay_sources r LEFT JOIN (
      SELECT replace(match_guid,'-','') AS normalized, min(match_guid) AS original
      FROM match_sources WHERE source='real' GROUP BY replace(match_guid,'-','')
    ) l ON r.match_guid=l.normalized`);
  // Prefer the player's own copy. Keep live events and session data intact.
  await db.query(`CREATE OR REPLACE VIEW viewer_matches AS
    WITH replay AS (
      SELECT DISTINCT ON (r.match_guid, p->>'PlayerSlot')
        r.*, p->>'PlayerSlot' AS player, p AS personal, 'real'::text AS source
      FROM replay_catalog r CROSS JOIN LATERAL jsonb_array_elements(r.state->'Players') p
      WHERE p ? 'PlayerSlot'
      ORDER BY r.match_guid, p->>'PlayerSlot', (r.uploader = (p->>'PlayerSlot')) DESC
    ), roster AS (
      SELECT DISTINCT ON (match_guid) match_guid, state
      FROM replay_catalog ORDER BY match_guid, uploader
    )
    SELECT coalesce(m.source,r.source) AS source, coalesce(m.match_guid,r.match_guid) AS match_guid,
      coalesce(m.player,r.player) AS player, coalesce(m.match_type,'replay') AS match_type,
      coalesce(m.latest_at,r.played_at) AS latest_at, m.state_at, coalesce(m.state,r.state) AS state,
      coalesce(m.winner,r.winner) AS winner, coalesce(m.ended_at,r.played_at) AS ended_at,
      m.left_at, m.peer_end, m.peer_winner, m.peer_state,
      CASE WHEN r.personal IS NULL THEN m.personal ELSE coalesce(m.personal,'{}'::jsonb) || r.personal END AS personal,
      coalesce(r.state, f.state) AS replay_state, CASE WHEN r.state IS NULL AND f.state IS NULL THEN 'live'
        WHEN m.player IS NULL THEN 'replay' ELSE 'live+replay' END AS origin
    FROM resolved_matches m FULL JOIN replay r
      ON m.source=r.source AND m.player=r.player AND m.match_guid=r.match_guid
    LEFT JOIN roster f ON m.source='real' AND m.match_guid=f.match_guid`);
  // Unassigned rosters are available for match analysis only.
  await db.query(`CREATE OR REPLACE VIEW viewer_history AS
    SELECT * FROM viewer_matches
    UNION ALL
    SELECT DISTINCT ON (r.match_guid) 'real', r.match_guid, 'unassigned', 'replay',
      r.played_at, NULL::timestamptz, r.state, r.winner, r.played_at, NULL::timestamptz,
      NULL::timestamptz, NULL::smallint, NULL::jsonb, NULL::jsonb, r.state, 'replay'
    FROM replay_catalog r
    WHERE NOT EXISTS (SELECT 1 FROM viewer_matches m WHERE m.source='real' AND m.match_guid=r.match_guid)`);
}
