export const VERSION = 1;
export const MAX_RECORDS = 192;
export const MAX_BODY = 2 * 1024 * 1024;
export const SOURCES = ['real', 'simulation'];
export const PLAYER_SLOTS = ['spieler1', 'spieler2'];
export const MATCH_TYPES = ['ranked', 'casual', 'turnier', 'training', 'freeplay'];
export const UUID = /^[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12}$/i;
export const MATCH_GUID = /^(?:[a-z0-9]{32}|[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12})$/i;

const numeric = value => typeof value === 'number' && Number.isFinite(value);
const boolean = value => typeof value === 'boolean';
const asset = value => typeof value === 'string' && /^[a-z0-9_.-]{1,100}$/i.test(value);
const color = value => typeof value === 'string' && /^[a-f0-9]{6}$/i.test(value);
const teamName = value => ['Blue', 'Orange', ''].includes(value);
const slot = value => PLAYER_SLOTS.includes(value);
const short = value => Number.isInteger(value) && value > 0 && value <= 255;
const teamNumber = value => [0, 1, 255].includes(value);
const vector = { X: numeric, Y: numeric, Z: numeric };
const displayName = value => typeof value === 'string' && value.trim().length > 0 && value.length <= 48 && !/[\p{Cc}\p{Cf}]/u.test(value);
const player = { DisplayName: displayName, PlayerSlot: slot, Participant: short, Shortcut: short, TeamNum: teamNumber };
const lastTouch = { Player: player, Speed: numeric };
const statsPlayer = {
  ...player, bBot: boolean, Score: numeric, Goals: numeric, Shots: numeric, Assists: numeric, Saves: numeric,
  Touches: numeric, CarTouches: numeric, Demos: numeric, Loadout: [asset], Attacker: player,
};
const team = { Name: teamName, TeamNum: teamNumber, Score: numeric, ColorPrimary: color, ColorSecondary: color };

const events = {
  UpdateState: {
    Players: [statsPlayer],
    Game: {
      Teams: [team], PlaylistId: numeric, TimeSeconds: numeric, bOvertime: boolean,
      Frame: numeric, Elapsed: numeric, bReplay: boolean, bHasWinner: boolean, Winner: teamName,
      Arena: asset, bHasTarget: boolean, Target: player, Ball: { Speed: numeric, TeamNum: teamNumber },
    },
  },
  BallHit: { Players: [player], Ball: { PreHitSpeed: numeric, PostHitSpeed: numeric, Location: vector } },
  ClockUpdatedSeconds: { TimeSeconds: numeric, bOvertime: boolean },
  CountdownBegin: {},
  CrossbarHit: { BallLocation: vector, BallSpeed: numeric, ImpactForce: numeric, BallLastTouch: lastTouch },
  GoalReplayEnd: {},
  GoalReplayStart: {},
  GoalReplayWillEnd: {},
  GoalScored: { GoalSpeed: numeric, GoalTime: numeric, ImpactLocation: vector, Scorer: player, Assister: player, BallLastTouch: lastTouch },
  MatchCreated: {},
  MatchDestroyed: {},
  MatchEnded: { WinnerTeamNum: teamNumber },
  MatchInitialized: {},
  MatchPaused: {},
  MatchUnpaused: {},
  PlayerJoined: player,
  PlayerLeft: player,
  PodiumStart: {},
  RoundStarted: {},
  StatfeedEvent: { EventName: asset, MainTarget: player, SecondaryTarget: player },
  SessionStarted: {},
  SessionEnded: { Uncertain: boolean },
  CaptureGapStarted: {},
  CaptureGapEnded: {},
};

function project(value, schema, identify) {
  if (typeof schema === 'function') return schema(value) ? value : undefined;
  if (Array.isArray(schema)) {
    if (!Array.isArray(value) || value.length > 64) return undefined;
    return value.map(item => project(item, schema[0], identify)).filter(item => item !== undefined);
  }
  if (!value || typeof value !== 'object' || Array.isArray(value)) return undefined;
  const identity = Object.hasOwn(schema, 'Participant') && identify ? identify(value) : {};
  const result = {};
  for (const [key, rule] of Object.entries(schema)) {
    const alias = identify && (key === 'Participant' || key === 'PlayerSlot');
    const item = project(alias ? identity[key] : value[key], rule, identify);
    if (item !== undefined) result[key] = item;
  }
  return result;
}

export function sanitizeEvent(event, data, identify) {
  if (!Object.hasOwn(events, event)) return undefined;
  return project(data, events[event], identify);
}

function timestamp(value) {
  return typeof value === 'string' && /^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d\.\d{3}Z$/.test(value)
    && Number.isFinite(Date.parse(value)) && new Date(value).toISOString() === value;
}

export function validateBatch(input) {
  if (input?.version !== VERSION || typeof input.id !== 'string' || !UUID.test(input.id)
    || !SOURCES.includes(input.source) || !Array.isArray(input.records)
    || !input.records.length || input.records.length > MAX_RECORDS) return undefined;

  const records = [];
  for (const item of input.records) {
    if (!item || typeof item.sessionId !== 'string' || !UUID.test(item.sessionId)
      || !timestamp(item.at) || typeof item.event !== 'string') return undefined;
    const data = sanitizeEvent(item.event, item.data);
    if (!data) return undefined;
    const record = { at: item.at, sessionId: item.sessionId, event: item.event, data };
    if (item.event.startsWith('Session') || item.event.startsWith('CaptureGap')) {
      if (item.matchGuid != null || item.matchType != null) return undefined;
    } else {
      if (typeof item.matchGuid !== 'string' || !MATCH_GUID.test(item.matchGuid)
        || !MATCH_TYPES.includes(item.matchType)) return undefined;
      record.matchGuid = item.matchGuid.toLowerCase();
      record.matchType = item.matchType;
    }
    records.push(record);
  }
  return { version: VERSION, id: input.id.toLowerCase(), source: input.source, records };
}

export function decodeGamePacket(text) {
  const packet = JSON.parse(text);
  if (typeof packet?.Data === 'string') packet.Data = JSON.parse(packet.Data);
  return packet;
}
