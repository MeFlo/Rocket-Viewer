import { randomBytes, scrypt, timingSafeEqual } from 'node:crypto';
import { promisify } from 'node:util';

const derive = promisify(scrypt);
const digest = (value, salt) => derive(value, salt, 32, { N: 32768, r: 8, p: 3, maxmem: 48 * 1024 ** 2 });
const secret = () => randomBytes(32).toString('hex');
function equal(a, b) {
  const left = Buffer.from(a), right = Buffer.from(b);
  return left.length === right.length && timingSafeEqual(left, right);
}

async function readPassword(req) {
  if (req.headers['content-type']?.split(';')[0] !== 'application/json') return null;
  const chunks = [];
  let length = 0;
  for await (const chunk of req.iterator({ destroyOnReturn: false })) {
    length += chunk.length;
    if (length > 4096) return null;
    chunks.push(chunk);
  }
  try {
    const { password } = JSON.parse(Buffer.concat(chunks).toString());
    if (typeof password === 'string' && password.length <= 256) return password;
  } catch {}
  return null;
}

export function adminAuth(pool, bootstrap) {
  const sessions = new Map();
  let failures = [], busy = false;
  const credential = async () => (await pool.query('SELECT salt, digest FROM admin_password')).rows[0];
  const bearer = req => req.headers.authorization?.match(/^Bearer (.+)$/)?.[1] ?? '';

  async function authorized(req) {
    const token = bearer(req);
    const session = sessions.get(token);
    if (!session) return !!bootstrap && equal(token, bootstrap) && !(await credential());
    if (session.expires <= Date.now()) {
      sessions.delete(token);
      return false;
    }
    return session.salt === (await credential())?.salt;
  }

  async function authenticate(req, change, reply) {
    const value = await readPassword(req);
    if (!value || (change && value.trim().length < 14)) return reply(400);
    failures = failures.filter(time => time > Date.now() - 60000);
    if (busy || (!change && failures.length >= 5)) return reply(429);
    busy = true;
    try {
      if (change) {
        if (!await authorized(req)) return reply(401);
        if (equal(value, bootstrap)) return reply(400);
        const salt = secret();
        const hash = await digest(value, salt);
        await pool.query(`INSERT INTO admin_password VALUES (true, $1, $2)
          ON CONFLICT (singleton) DO UPDATE SET salt = excluded.salt, digest = excluded.digest`,
          [salt, hash.toString('hex')]);
        sessions.clear();
        failures = [];
        return reply(200, {});
      }
      const current = await credential();
      const valid = current
        ? timingSafeEqual(await digest(value, current.salt), Buffer.from(current.digest, 'hex'))
        : !!bootstrap && equal(value, bootstrap);
      if (!valid) {
        failures.push(Date.now());
        return reply(401);
      }
      failures = [];
      const token = secret();
      if (sessions.size >= 16) sessions.delete(sessions.keys().next().value);
      sessions.set(token, { salt: current?.salt, expires: Date.now() + 8 * 3600000 });
      return reply(200, { token, setup: !current });
    } finally { busy = false; }
  }
  return { authorized, authenticate, logout: req => sessions.delete(bearer(req)) };
}
