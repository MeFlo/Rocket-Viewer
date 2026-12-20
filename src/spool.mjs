import { randomUUID } from 'node:crypto';
import { DatabaseSync } from 'node:sqlite';
import { MAX_BODY, MAX_RECORDS, VERSION } from './protocol.mjs';

export class Spool {
  constructor(path, source) {
    this.source = source;
    this.db = new DatabaseSync(path);
    this.db.exec(`
      PRAGMA journal_mode = WAL;
      PRAGMA synchronous = FULL;
      CREATE TABLE IF NOT EXISTS queue (
        id INTEGER PRIMARY KEY AUTOINCREMENT, record TEXT NOT NULL, batch TEXT
      ) STRICT;
      CREATE TABLE IF NOT EXISTS metadata (key TEXT PRIMARY KEY, value TEXT NOT NULL) STRICT;
    `);
    this.insert = this.db.prepare('INSERT INTO queue (record) VALUES (?)');
    this.getMeta = this.db.prepare('SELECT value FROM metadata WHERE key = ?');
    this.setMeta = this.db.prepare('INSERT OR REPLACE INTO metadata VALUES (?, ?)');
    const previousSource = this.getMeta.get('source')?.value;
    if (previousSource && previousSource !== source) {
      this.db.close();
      throw new Error('Datenquelle stimmt nicht mit dem Upload-Puffer überein.');
    }
    this.setMeta.run('source', source);
  }

  transaction(run) {
    this.db.exec('BEGIN IMMEDIATE');
    try {
      const result = run();
      this.db.exec('COMMIT');
      return result;
    } catch (error) {
      this.db.exec('ROLLBACK');
      throw error;
    }
  }

  enqueue(record) {
    this.insert.run(JSON.stringify(record));
  }

  session() {
    return JSON.parse(this.getMeta.get('session')?.value ?? 'null');
  }

  saveSession(value) {
    this.setMeta.run('session', JSON.stringify(value));
  }

  nextBatch() {
    return this.transaction(() => {
      const rows = this.db.prepare('SELECT * FROM queue ORDER BY id LIMIT ?').all(MAX_RECORDS);
      if (!rows.length) return undefined;
      const id = rows[0].batch ?? randomUUID();
      const records = [];
      let bytes = 256;
      for (const row of rows) {
        bytes += Buffer.byteLength(row.record) + 1;
        if (row.batch !== rows[0].batch || bytes > MAX_BODY) break;
        records.push(JSON.parse(row.record));
      }
      if (!records.length) throw new Error('Ein Datensatz überschreitet das Upload-Limit.');
      if (!rows[0].batch) {
        this.db.prepare('UPDATE queue SET batch = ? WHERE id BETWEEN ? AND ?')
          .run(id, rows[0].id, rows[records.length - 1].id);
      }
      return { id, version: VERSION, source: this.source, records };
    });
  }

  confirm(id) {
    this.db.prepare('DELETE FROM queue WHERE batch = ?').run(id);
  }

  status() {
    return this.db.prepare('SELECT count(*) AS records, coalesce(sum(length(record)), 0) AS bytes FROM queue').get();
  }

  close() {
    this.db.close();
  }
}
