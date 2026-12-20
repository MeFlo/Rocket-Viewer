import { decodeGamePacket } from './protocol.mjs';

const args = process.argv.slice(2);
const name = args.find(arg => arg.startsWith('--name='))?.slice(7);
const port = Number(args.find(arg => arg.startsWith('--port='))?.slice(7) ?? '49124');
if (!name || !Number.isInteger(port) || port < 1 || port > 65535) {
  throw new Error('Eigenen Anzeigenamen mit --name= und bei Bedarf den Stats-API-Port mit --port= angeben.');
}

const socket = new WebSocket(`ws://127.0.0.1:${port}`);
const timeout = setTimeout(() => {
  console.log('Kein eindeutiges Update für dieses Spielerkonto erhalten.');
  process.exitCode = 1;
  socket.close();
}, 15000);
let found = false;
socket.addEventListener('message', ({ data }) => {
  if (found || typeof data !== 'string' || data.length > 128 * 1024) return;
  let packet;
  try { packet = decodeGamePacket(data); } catch { return; }
  if (packet.Event !== 'UpdateState' || !Array.isArray(packet.Data?.Players)) return;
  const players = packet.Data.Players.filter(player => player?.Name === name);
  if (players.length !== 1 || !/^(?:Steam|Epic)\|[a-z0-9_-]{1,80}\|\d{1,2}$/i.test(players[0].PrimaryId)) return;
  const { Game, MatchGuid } = packet.Data;
  const spectatorFields = ['bHasCar', 'Speed', 'Boost', 'bOnGround', 'bOnWall', 'bSupersonic'];
  const target = Game?.bHasTarget === true || packet.Data.Players.some(player =>
    player && spectatorFields.some(key => Object.hasOwn(player, key)));
  console.log(JSON.stringify({
    eigenePrimaryId: players[0].PrimaryId,
    playlistId: Number.isSafeInteger(Game?.PlaylistId) ? Game.PlaylistId : null,
    matchGuidVorhanden: Boolean(MatchGuid),
    eigenesTeam: [0, 1].includes(players[0].TeamNum) ? players[0].TeamNum : null,
    zuschauersignaleVorhanden: target,
  }, null, 2));
  found = true;
  socket.close();
});
socket.addEventListener('close', () => {
  clearTimeout(timeout);
  if (!found && !process.exitCode) {
    console.log('Lokale Stats API konnte nicht gelesen werden.');
    process.exitCode = 1;
  }
});
