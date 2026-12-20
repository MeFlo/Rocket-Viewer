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
  `CASE WHEN jsonb_typeof(p.personal -> '${field}') = 'number' THEN (p.personal ->> '${field}')::double precision END AS ${id}`);
const aggregates = columns.flatMap(([id]) => [
  `sum(${id}) AS ${id}`,
  `count(${id})::int AS ${id}_samples`,
  `percentile_cont(0.5) WITHIN GROUP (ORDER BY ${id}) AS ${id}_median`,
]);

export async function statistics(pool, source, days, category) {
  const { rows } = await pool.query(`
    WITH included AS (
      SELECT *,
        COALESCE(ended_at, left_at) AS finished_at
      FROM match_sources
      WHERE source = $1 AND match_type NOT IN ('training','freeplay') AND ($3::text IS NULL OR match_type = $3)
        AND COALESCE(ended_at, left_at) IS NOT NULL
        AND ($2::int IS NULL OR COALESCE(ended_at, left_at) >= now() - $2::int * interval '1 day')
    ), settled AS (
      SELECT match_guid,
        CASE WHEN min(winner) = max(winner) THEN min(winner) END AS winner
      FROM match_sources WHERE source = $1 AND winner IN (0, 1)
        AND match_guid IN (SELECT match_guid FROM included)
      GROUP BY match_guid
    ), outcomes AS (
      SELECT m.player, m.match_guid, m.finished_at, settled.winner,
        CASE WHEN p.personal ->> 'TeamNum' IN ('0', '1') THEN (p.personal ->> 'TeamNum')::smallint END AS team,
        ${values.join(', ')}
      FROM included m
      LEFT JOIN settled USING (match_guid)
      LEFT JOIN LATERAL (
        SELECT v AS personal FROM jsonb_array_elements(
          CASE WHEN jsonb_typeof(m.state -> 'Players') = 'array' THEN m.state -> 'Players' ELSE '[]'::jsonb END
        ) v WHERE v ->> 'PlayerSlot' = m.player LIMIT 1
      ) p ON true
    )
    SELECT player, to_char(finished_at AT TIME ZONE 'UTC', 'YYYY-MM-DD') AS day,
      max(goals) AS best_goals,
      (array_agg(match_guid ORDER BY finished_at DESC,match_guid))[1] AS latest,
      coalesce(array_position(array_agg((team=winner) IS TRUE ORDER BY finished_at DESC,match_guid),false)-1,count(*)::int) AS streak,
      count(*)::int AS matches,
      count(*) FILTER (WHERE team = winner)::int AS wins,
      count(*) FILTER (WHERE team <> winner)::int AS losses,
      count(*) FILTER (WHERE team IS NULL OR winner IS NULL)::int AS unknown,
      ${aggregates.join(', ')}
    FROM outcomes
    GROUP BY GROUPING SETS ((player), (player, to_char(finished_at AT TIME ZONE 'UTC', 'YYYY-MM-DD')))
    ORDER BY player, day NULLS FIRST
  `, [source, days, category]);
  return {
    totals: rows.filter(row => row.day === null),
    days: rows.filter(row => row.day !== null),
  };
}
