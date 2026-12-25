const metrics = {
  goals: 'Goals',
  shots: 'Shots',
  assists: 'Assists',
  saves: 'Saves',
  demolitions: 'Demos',
  points: 'Score',
  touches: 'Touches',
};
const columns = Object.entries(metrics);
const values = columns.map(([id, field]) =>
  `CASE WHEN jsonb_typeof(m.personal -> '${field}') = 'number' THEN (m.personal ->> '${field}')::double precision END AS ${id}`);
const aggregates = columns.flatMap(([id]) => [
  `sum(${id}) AS ${id}`,
  `count(${id})::int AS ${id}_samples`,
  `percentile_cont(0.5) WITHIN GROUP (ORDER BY ${id}) AS ${id}_median`,
]);

export async function statistics(pool, source, days, category, samples = false, totalsOnly = false) {
  const { rows } = await pool.query(`
    WITH included AS (
      SELECT player, match_guid, origin, personal,
        COALESCE(ended_at, peer_end, left_at) AS finished_at
      FROM viewer_matches
      WHERE source = $1 AND match_type NOT IN ('training','freeplay') AND ($3::text IS NULL OR match_type = $3)
        AND COALESCE(ended_at, peer_end, left_at) IS NOT NULL AND (ended_at IS NOT NULL OR left_at IS NOT NULL OR personal IS NOT NULL)
        AND ($2::int IS NULL OR COALESCE(ended_at, peer_end, left_at) >= now() - $2::int * interval '1 day')
    ), settled AS (
      SELECT match_guid,
        CASE WHEN min(winner) = max(winner) THEN min(winner) END AS winner
      FROM viewer_matches WHERE source = $1 AND winner IN (0, 1)
        AND match_guid IN (SELECT match_guid FROM included)
      GROUP BY match_guid
    ), outcomes AS (
      SELECT m.player, m.match_guid, m.finished_at, m.origin, settled.winner,
        (SELECT lower(item) FROM jsonb_array_elements_text(m.personal->'Loadout') AS items(item)
          WHERE item ~* '^body_.+' LIMIT 1) AS body,
        CASE WHEN m.personal ->> 'TeamNum' IN ('0', '1') THEN (m.personal ->> 'TeamNum')::smallint END AS team,
        ${values.join(', ')}
      FROM included m
      LEFT JOIN settled USING (match_guid)
    )
    SELECT player, ${totalsOnly ? 'NULL::text AS body, 1 AS without_body, NULL::text AS day' :
      "body, grouping(body) AS without_body, to_char(finished_at AT TIME ZONE 'UTC', 'YYYY-MM-DD') AS day"},
      max(goals) AS best_goals,
      ${samples && !totalsOnly ? `CASE WHEN grouping(body)=1 AND grouping(to_char(finished_at AT TIME ZONE 'UTC','YYYY-MM-DD'))=1
        THEN (SELECT json_agg(json_build_object('guid', s.match_guid, 'goals', s.goals, 'shots', s.shots,
          'assists', s.assists, 'saves', s.saves, 'points', s.points)) FROM outcomes s WHERE s.player = outcomes.player)
        END AS samples,` : ''}
      (array_agg(match_guid ORDER BY finished_at DESC,match_guid))[1] AS latest,
      coalesce(array_position(array_agg((team=winner) IS TRUE ORDER BY finished_at DESC,match_guid),false)-1,count(*)::int) AS streak,
      count(*)::int AS matches,
      count(*) FILTER (WHERE origin <> 'live')::int AS replays,
      count(*) FILTER (WHERE team = winner)::int AS wins,
      count(*) FILTER (WHERE team <> winner)::int AS losses,
      count(*) FILTER (WHERE team IS NULL OR winner IS NULL)::int AS unknown,
      ${aggregates.join(', ')}
    FROM outcomes
    GROUP BY ${totalsOnly ? 'player' : "GROUPING SETS ((player), (player, to_char(finished_at AT TIME ZONE 'UTC', 'YYYY-MM-DD')), (player, body))"}
    ORDER BY player, day NULLS FIRST
  `, [source, days, category]);
  const general = rows.filter(row => row.without_body === 1)
    .map(({ body, without_body, ...row }) => row);
  return {
    includesReplays: true,
    vehicles: rows.filter(row => row.without_body === 0)
      .map(({player, body, matches, wins, losses, unknown, goals, goals_samples}) =>
        ({player, body, matches, wins, losses, unknown, goals, goals_samples})),
    totals: general.filter(row => row.day === null),
    days: general.filter(row => row.day !== null).map(({samples, ...row}) => row),
  };
}
