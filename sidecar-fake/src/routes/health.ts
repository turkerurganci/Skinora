import { Router } from 'express';
import type { Network } from '../networks.js';
import { platformSessionCheck } from '../partnerState.js';

/**
 * `/health` of one fake surface. A blockchain surface names its network the
 * way the real services do (T148 — the backend's probe reports a service
 * answering for the WRONG network as unhealthy) and declares
 * `acceptsPayments: true`: since T151 the backend keeps Ethereum out of
 * `supportedNetworks` unless its service says it can see payments, and the
 * fake's payment levers are exactly that capability.
 *
 * T172g — the Steam surface lists the `steam-platform-session` check (contract
 * §4): `healthy`, or `degraded` while `/__e2e/steam/session-down` holds it
 * down. Always HTTP 200 — never `unhealthy`/503, which the backend would read
 * as a Steam outage and freeze every timeout with.
 */
export function createHealthRouter(network?: Network): Router {
  const router = Router();
  router.get('/health', (_req, res) => {
    if (network !== undefined) {
      res.json({ status: 'ok', service: 'skinora-fake-sidecar', network, acceptsPayments: true });
      return;
    }
    const session = platformSessionCheck();
    res.json({
      status: session.status === 'healthy' ? 'ok' : 'degraded',
      service: 'skinora-fake-sidecar',
      checks: [session],
    });
  });
  return router;
}
