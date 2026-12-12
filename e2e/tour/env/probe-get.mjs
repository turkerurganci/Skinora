// Probe: GET any API path as seller/buyer with a minted e2e JWT; print the JSON body (truncated).
// Usage: node probe-get.mjs <path-after-/api/v1> [seller|buyer]
import jwt from '../../../../../../../../projects/Escrow-T172i/e2e/node_modules/jsonwebtoken/index.js';

const [path, who = 'seller'] = process.argv.slice(2);
const u =
  who === 'seller'
    ? { sub: '11111111-1111-1111-1111-111111111111', steam: '76561198000000060' }
    : { sub: '22222222-2222-2222-2222-222222222222', steam: '76561198000000061' };
const tok = jwt.sign(
  { steam_id: u.steam, role: 'user' },
  'e2e-jwt-secret-do-not-use-in-prod-0123456789',
  {
    algorithm: 'HS256',
    issuer: 'skinora',
    audience: 'skinora-client',
    subject: u.sub,
    expiresIn: '10m',
  },
);
const r = await fetch(`http://127.0.0.1:8610/api/v1/${path}`, {
  headers: { Authorization: `Bearer ${tok}` },
});
const t = await r.text();
console.log(r.status, t.slice(0, 1500));
