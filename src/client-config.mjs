import { MATCH_TYPES, PLAYER_SLOTS } from './protocol.mjs';

const account = /^(?:Steam|Epic)\|[a-z0-9_-]{1,80}\|\d{1,2}$/i;

export function clientConfig(input, simulate) {
  const { player, token, server, accounts = {}, verifiedPlaylists = {}, gamePort = 49124, diagnosticPort = 4172 } = input;
  const url = new URL(server);
  const local = ['127.0.0.1', 'localhost', '[::1]'].includes(url.hostname);
  if ((url.protocol !== 'https:' && !(local && url.protocol === 'http:'))
    || url.username || url.password || url.pathname !== '/' || url.search || url.hash) {
    throw new Error('Die Serveradresse muss eine HTTPS-Ursprungsadresse sein.');
  }
  if (!PLAYER_SLOTS.includes(player) || typeof token !== 'string' || !/^[a-z0-9_-]{32,128}$/i.test(token)) {
    throw new Error('Spieler oder Token ist ungültig.');
  }
  if (!simulate && (typeof accounts[player] !== 'string' || !account.test(accounts[player]))) {
    throw new Error('Die eigene PrimaryId aus der lokalen Stats API fehlt oder ist ungültig.');
  }
  if (Object.entries(accounts).some(([key, value]) => !PLAYER_SLOTS.includes(key) || !account.test(value))
    || (accounts.spieler1 && accounts.spieler1 === accounts.spieler2)) {
    throw new Error('Die konfigurierten PrimaryIds müssen verschiedenen Spielerkonten zugeordnet sein.');
  }
  const playlists = new Map(Object.entries(verifiedPlaylists).map(([id, type]) => [Number(id), type]));
  if ([...playlists].some(([id, type]) => !Number.isSafeInteger(id) || id < 1 || !MATCH_TYPES.includes(type))) {
    throw new Error('Geprüfte Playlists benötigen eine positive ID und ranked, casual oder turnier als Kategorie.');
  }
  for (const port of [gamePort, diagnosticPort]) {
    if (!Number.isInteger(port) || port < 1 || port > 65535) throw new Error('Ungültiger lokaler Port.');
  }
  if (gamePort === diagnosticPort) throw new Error('Die lokalen Ports dürfen sich nicht überschneiden.');
  return { player, token, server: url.origin, accounts, playlists, gamePort, diagnosticPort };
}
