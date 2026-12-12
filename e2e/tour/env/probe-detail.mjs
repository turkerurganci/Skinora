// Probe: GET a transaction detail as the seller with a minted e2e JWT; print selected fields.
// Usage: node probe-detail.mjs <txId> [seller|buyer]
import jwt from '../../../../../../../../projects/Escrow-T172i/e2e/node_modules/jsonwebtoken/index.js';

const [id, who = 'seller'] = process.argv.slice(2);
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
const r = await fetch(`http://127.0.0.1:8610/api/v1/transactions/${id}`, {
  headers: { Authorization: `Bearer ${tok}` },
});
const b = await r.json();
const d = b.data ?? b;
console.log(
  r.status,
  JSON.stringify(
    {
      status: d.status,
      role: d.role ?? d.viewerRole,
      inviteInfo: d.inviteInfo,
      buyer: d.buyer,
      cancelInfo: d.cancelInfo,
      payment: d.payment,
      refund: d.refund,
    },
    null,
    1,
  ).slice(0, 2500),
);
