import { pathToFileURL } from 'node:url';
import { gzipSync, gunzipSync } from 'node:zlib';
import pg from 'pg';
import { indexBatch } from './analysis.mjs';
import { MATCH_GUID, MAX_BODY } from './protocol.mjs';

// Local maintenance command only. Never expose a deletion route to game clients.
export async function removeLobby(pool, id) {
  if (!id || !MATCH_GUID.test(id)) throw new Error('Ungültige Match-ID.');
  const db = await pool.connect();
  try {
    await db.query('BEGIN');
    await db.query("SET LOCAL lock_timeout = '3s'");
    await db.query('LOCK TABLE match_sources, replay_sources IN SHARE ROW EXCLUSIVE MODE');
    const {rows} = await db.query(`SELECT 1 FROM empty_lobbies
      WHERE source='real' AND match_guid=$1 AND NOT EXISTS
        (SELECT 1 FROM replay_sources WHERE match_guid=replace($1,'-',''))`, [id]);
    if (!rows.length) throw new Error('Abbruch. Keine eindeutig leere Lobby oder bereits entfernt.');
    const {rows: batches} = await db.query(`SELECT player,batch_id FROM analysis_index
      WHERE source='real' AND parts ? $1`, [id]);
    if (!batches.length || (await db.query(`SELECT 1 FROM capture_batches b
      LEFT JOIN analysis_index i USING (source,player,batch_id)
      WHERE b.source='real' AND i.batch_id IS NULL LIMIT 1`)).rows.length)
      throw new Error('Analyseindex unvollständig. Nach Abschluss der Berechnung erneut versuchen.');
    for (const {player,batch_id} of batches) {
      const key = [player,batch_id];
      const where = "source='real' AND player=$1 AND batch_id=$2";
      const {rows:[row]} = await db.query(`SELECT payload FROM capture_batches WHERE ${where} FOR UPDATE`,key);
      const batch = JSON.parse(gunzipSync(row.payload,{maxOutputLength:MAX_BODY}));
      const keep = batch.records.filter(r => r.matchGuid !== id);
      if (keep.length === batch.records.length || batch.id !== batch_id || batch.source !== 'real')
        throw new Error('Analyseindex und Rohdaten stimmen nicht überein.');
      // Session boundaries and other matches can share the same upload.
      // Keep the original receipt digest so a retry cannot reinsert removed records.
      batch.records = keep;
      if (keep.length) {
        await db.query(`UPDATE capture_batches SET payload=$3 WHERE ${where}`,
          [...key,gzipSync(JSON.stringify(batch))]);
        await indexBatch(db,player,batch);
      } else {
        await db.query(`DELETE FROM analysis_index WHERE ${where}`,key);
        await db.query(`DELETE FROM capture_batches WHERE ${where}`,key);
      }
    }
    await db.query("DELETE FROM capture_match_events WHERE source='real' AND match_guid=$1",[id]);
    const removed = await db.query("DELETE FROM match_sources WHERE source='real' AND match_guid=$1",[id]);
    await db.query('COMMIT');
    return removed.rowCount;
  } catch (error) {
    await db.query('ROLLBACK');
    throw error;
  } finally { db.release(); }
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) {
  const pool = new pg.Pool({max:1,connectionTimeoutMillis:5000});
  try {
    const count = await removeLobby(pool,process.argv[2]);
    console.log(`Lobby gelöscht. Entfernte Spieleraufzeichnungen: ${count}`);
  } catch (error) {
    console.error(error.message);
    process.exitCode = 1;
  } finally { await pool.end(); }
}
