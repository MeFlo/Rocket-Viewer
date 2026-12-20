import assert from 'node:assert/strict';
import { randomUUID } from 'node:crypto';
import { mkdtempSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import test from 'node:test';
import { Capture } from '../src/capture.mjs';
import { updateIni } from '../src/configure-game.mjs';
import { validateBatch } from '../src/protocol.mjs';
import { Spool } from '../src/spool.mjs';

const own = 'Steam|123|0';
const guid = randomUUID();
const at = '2026-12-20T13:00:00.000Z';

function fixture() {
  const records = [];
  const capture = new Capture({
    player: 'spieler1', accounts: { spieler1: own }, playlists: new Map([[11, 'ranked']]),
    now: () => at, emit: payload => records.push(payload),
  });
  const send = (Event, Data) => capture.receive({ Event, Data: { MatchGuid: guid, ...Data } });
  return { send, records };
}

test('filtert Identifikatoren rekursiv und behält zulässige Felder und Matchpseudonyme', () => {
  const { send, records } = fixture();
  send('MatchCreated', {});
  send('UpdateState', {
    Players: [
      { PrimaryId: own, Name: 'Eigener Name', TeamNum: 0, Goals: 0, Shortcut: 1 },
      { PrimaryId: 'Epic|FremdeId|0', Name: 'Fremder Name', TeamNum: 1, Shortcut: 2, Extra: { identity: 'FremdeId' } },
    ],
    Game: { PlaylistId: 11, TimeSeconds: 180, Target: { Name: 'Fremder Name', Shortcut: 2 }, ArbitraryName: 'FremdeId' },
  });
  send('GoalScored', { Scorer: { Name: 'Fremder Name', Shortcut: 2 }, GoalTime: 20, ImpactLocation: { X: 0, Y: 15, Z: 5 } });
  assert.deepEqual(records.map(item => item.event), ['MatchCreated', 'UpdateState', 'GoalScored']);
  const tick = records[1].data;
  assert.equal(tick.Players[0].PlayerSlot, 'spieler1');
  assert.equal(tick.Players[0].Goals, 0);
  assert.equal(tick.Players[1].Goals, undefined);
  assert.equal(tick.Players[1].Participant, records[2].data.Scorer.Participant);
  assert.deepEqual(records[2].data.ImpactLocation, { X: 0, Y: 15, Z: 5 });
  assert.doesNotMatch(JSON.stringify(records), /FremdeId|Fremder Name|PrimaryId|ArbitraryName|Extra/);
});

test('erfasst nur freigegebene Playlists mit persönlicher Teilnahme und ohne Zuschauersignale', () => {
  const { send, records } = fixture();
  const players = [{ PrimaryId: own, TeamNum: 0 }];
  send('UpdateState', { Players: players, Game: { PlaylistId: 999 } });
  send('UpdateState', { Players: [], Game: { PlaylistId: 11 } });
  send('UpdateState', { Players: [{ ...players[0], Boost: 0 }], Game: { PlaylistId: 11 } });
  send('UpdateState', { Players: players, Game: { PlaylistId: 11, bHasTarget: true } });
  send('UpdateState', { MatchGuid: '', Players: players, Game: { PlaylistId: 11 } });
  send('ReplayCreated', { FileName: 'unbereinigt.replay' });
  send('UpdateState', { Players: players, Game: { PlaylistId: 11 } });
  assert.deepEqual(records, []);
});

test('die Serverprojektion entfernt auch unzulässige Felder eines eingehenden Uploads', () => {
  const result = validateBatch({ version: 1, source: 'real', id: randomUUID(), records: [
    { event: 'PlayerJoined', sessionId: randomUUID(), matchGuid: guid, matchType: 'ranked', at,
      data: { PrimaryId: 'Epic|Fremd|0', PlayerName: 'Fremd', Participant: 4 } },
  ] });
  assert.deepEqual(result.records[0].data, { Participant: 4 });
});

test('der Offline-Puffer hält auch nach Neustart sein unverändertes Paket bis zur Bestätigung', () => {
  const path = mkdtempSync(join(tmpdir(), 'rocket-viewer-test-'));
  const db = join(path, 'queue.sqlite');
  const sessionId = randomUUID();
  let queue;
  try {
    queue = new Spool(db, 'real');
    queue.enqueue({ at, sessionId, event: 'SessionStarted', data: {} });
    const first = queue.nextBatch();
    queue.close();
    assert.throws(() => new Spool(db, 'simulation'), /Datenquelle/);
    queue = new Spool(db, 'real');
    queue.enqueue({ at, sessionId, event: 'SessionEnded', data: {} });
    assert.deepEqual(queue.nextBatch(), first);
    queue.confirm(randomUUID());
    assert.equal(queue.status().records, 2);
    queue.confirm(first.id);
    assert.equal(queue.nextBatch().records[0].event, 'SessionEnded');
  } finally {
    queue?.close();
    rmSync(path, { recursive: true, force: true });
  }
});

test('die INI-Einrichtung ist wiederholbar und bewahrt andere Abschnitte', () => {
  const original = ' [TAGame.MatchStatsExporter_TA]\r\nWebPort=0\r\n; Kommentar\r\n[AndererAbschnitt]\r\nPort=15\r\n';
  const output = updateIni(original, 49124);
  assert.match(output, /PacketSendRate=120\r\nPort=0\r\nWebPort=49124/);
  assert.match(output, /; Kommentar\r\n\[AndererAbschnitt\]\r\nPort=15/);
  assert.equal(updateIni(output, 49124), output);
});

test('ein Beobachterziel auf dem eigenen Fahrzeug sperrt die öffentliche Aufnahme nicht', () => {
  const { send, records } = fixture();
  const players = [{ PrimaryId: own, Name: 'Eigenes Konto', Shortcut: 1, TeamNum: 0, Boost: 0 }];
  send('UpdateState', { Players: players, Game: {
    PlaylistId: 11, bHasTarget: true, Target: { TeamNum: 0, Shortcut: 1 },
  } });
  send('UpdateState', { Players: players, Game: {
    PlaylistId: 11, bHasTarget: true, Target: { TeamNum: 0, Shortcut: 2 },
  } });
  assert.equal(records.length, 1);
  assert.equal(records[0].data.Players[0].Boost, undefined);
});
