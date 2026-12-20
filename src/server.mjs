import pg from 'pg';
import { apiServer } from './http-api.mjs';
import { migrate } from './store.mjs';

const { RV_TOKEN_PLAYER1, RV_TOKEN_PLAYER2, RV_ADMIN_TOKEN, RV_HOST = '127.0.0.1', RV_PORT = 8080 } = process.env;
const tokens = [RV_TOKEN_PLAYER1, RV_TOKEN_PLAYER2, RV_ADMIN_TOKEN];
if (tokens.some(token => typeof token !== 'string' || !/^[a-z0-9_-]{32,128}$/i.test(token))
  || new Set(tokens).size !== tokens.length) {
  throw new Error('Drei unterschiedliche Tokens mit jeweils 32 bis 128 Zeichen werden benötigt.');
}

const pool = new pg.Pool({ max: 8, connectionTimeoutMillis: 3000, statement_timeout: 10000 });
pool.on('error', () => console.error('Die Verbindung zur Datenbank wurde unterbrochen.'));
try {
  await migrate(pool);
} catch {
  await pool.end();
  console.error('Die Datenbank ist nicht erreichbar oder konnte nicht migriert werden.');
  process.exitCode = 1;
}

if (!process.exitCode) {
  const server = apiServer(pool, {
    tokens: { spieler1: RV_TOKEN_PLAYER1, spieler2: RV_TOKEN_PLAYER2 }, adminToken: RV_ADMIN_TOKEN,
  });
  server.listen(Number(RV_PORT), RV_HOST, () => console.log(`Rocket Viewer · Server lauscht auf ${RV_HOST}:${RV_PORT}.`));
  const stop = () => server.close(async () => { await pool.end(); });
  process.on('SIGINT', stop);
  process.on('SIGTERM', stop);
}
