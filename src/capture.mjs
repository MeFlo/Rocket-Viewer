import { MATCH_GUID, PLAYER_SLOTS, sanitizeEvent } from './protocol.mjs';

const spectatorFields = ['bHasCar', 'Speed', 'Boost', 'bOnGround', 'bOnWall', 'bSupersonic'];
function targetsOwnCar(target, own) {
  if (!target || !own || target.TeamNum !== own.TeamNum) return false;
  if (Number.isInteger(own.Shortcut) && own.Shortcut > 0 && Number.isInteger(target.Shortcut) && target.Shortcut > 0) {
    return target.Shortcut === own.Shortcut;
  }
  return typeof own.Name === 'string' && own.Name.length > 0 && target.Name === own.Name;
}

class Participants {
  #ids = new Map();
  #names = new Map();
  #shortcuts = new Map();

  constructor(accounts) {
    this.accounts = accounts;
  }

  identify(value) {
    const { PrimaryId, Shortcut } = value;
    const name = value.Name ?? value.PlayerName;
    const byName = name && this.#names.get(name);
    const byShortcut = Number.isInteger(Shortcut) && Shortcut > 0 && this.#shortcuts.get(Shortcut);
    let player = PrimaryId ? this.#ids.get(PrimaryId) : (byShortcut || byName);
    if (!player && PrimaryId && this.#ids.size < 255) {
      player = { Participant: this.#ids.size + 1 };
      this.#ids.set(PrimaryId, player);
      const slot = PLAYER_SLOTS.find(key => this.accounts[key] === PrimaryId);
      if (slot) player.PlayerSlot = slot;
    }
    if (player && PrimaryId) {
      if (Shortcut > 0) this.#shortcuts.set(Shortcut, player);
      if (name) this.#names.set(name, byName === undefined || byName === player ? player : null);
    }
    return player || {};
  }
}

export class Capture {
  #matches = new Map();

  constructor({ player, accounts, playlists, emit, now = () => new Date().toISOString() }) {
    Object.assign(this, { player, accounts, playlists, emit, now });
    this.counters = { packets: 0, rejected: 0, captured: 0 };
  }

  reset() {
    this.#matches.clear();
  }

  receive(message) {
    this.counters.packets++;
    const { Event: event, Data: raw } = message ?? {};
    const at = this.now();
    if (event === 'UpdateState') {
      const players = Array.isArray(raw?.Players) ? raw.Players : [];
      const own = players.find(p => p?.PrimaryId === this.accounts[this.player]);
      this.counters.lastState = {
        playlistId: Number.isSafeInteger(raw?.Game?.PlaylistId) ? raw.Game.PlaylistId : null,
        matchGuidValid: typeof raw?.MatchGuid === 'string' && MATCH_GUID.test(raw.MatchGuid),
        ownTeam: [0, 1].includes(own?.TeamNum) ? own.TeamNum : null,
        hasTarget: raw?.Game?.bHasTarget === true,
        replay: raw?.Game?.bReplay === true,
        targetIsOwn: targetsOwnCar(raw?.Game?.Target, own),
        spectatorFields: spectatorFields.filter(key => players.some(p => p && Object.hasOwn(p, key))),
      };
    }
    if (typeof event !== 'string' || typeof raw?.MatchGuid !== 'string' || !MATCH_GUID.test(raw.MatchGuid)) {
      this.counters.rejected++;
      return;
    }
    const guid = raw.MatchGuid.toLowerCase();
    let match = this.#matches.get(guid);
    if (!match) {
      if (this.#matches.size >= 16) this.#matches.delete(this.#matches.keys().next().value);
      match = { participants: new Participants(this.accounts), pending: [], permitted: false, replay: false };
      this.#matches.set(guid, match);
    }
    if (event === 'ReplayCreated') {
      match.replay = true;
      match.pending.length = 0;
    }
    if (match.replay) {
      if (event === 'MatchDestroyed') this.#matches.delete(guid);
      this.counters.rejected++;
      return;
    }
    if (event === 'UpdateState') {
      const players = Array.isArray(raw.Players) && raw.Players.length <= 64 ? raw.Players : [];
      const own = players.find(p => p?.PrimaryId === this.accounts[this.player] && [0, 1].includes(p.TeamNum));
      const spectator = raw.Game?.bHasTarget === true || players.some(p => p && spectatorFields.some(key => Object.hasOwn(p, key)));
      const type = this.playlists.get(raw.Game?.PlaylistId);
      match.permitted = Boolean(own && type && (!spectator || targetsOwnCar(raw.Game?.Target, own)));
      if (match.permitted) match.type = type;
      else match.pending.length = 0;
    }
    const data = sanitizeEvent(event, raw, value => match.participants.identify(value));
    if (!data) {
      this.counters.rejected++;
      return;
    }
    const record = { at, event, data, matchGuid: guid };
    if (match.permitted) {
      for (const buffered of match.pending) this.#emit(buffered, match.type);
      match.pending.length = 0;
      this.#emit(record, match.type);
    } else if (event !== 'UpdateState' && event !== 'MatchDestroyed'
      && !match.type && match.pending.length < 32) {
      match.pending.push(record);
    } else {
      this.counters.rejected++;
    }
    if (event === 'MatchDestroyed') this.#matches.delete(guid);
  }

  #emit(record, type) {
    this.emit({ ...record, matchType: type });
    this.counters.captured++;
  }
}
