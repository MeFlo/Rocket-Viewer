import assert from 'node:assert/strict';
import { randomUUID } from 'node:crypto';
import { once } from 'node:events';
import { gzipSync } from 'node:zlib';
import test from 'node:test';
import { PGlite } from '@electric-sql/pglite';
import { apiServer } from '../src/http-api.mjs';
import { migrate } from '../src/store.mjs';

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
  const server = apiServer(pool, { tokens, adminToken });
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
  assert.equal((await request('/admin/status', tokens.spieler1)).status, 401);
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
});
