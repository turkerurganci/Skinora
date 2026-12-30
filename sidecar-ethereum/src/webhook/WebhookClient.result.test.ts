import { createServer, type Server } from 'node:http';
import type { AddressInfo } from 'node:net';
import { afterEach, describe, expect, it, vi } from 'vitest';
import {
  RESULT_BODY_TIMEOUT_MS,
  WebhookDeliveryError,
  acceptedByBackend,
  createWebhookSender,
} from './WebhookClient.js';
import { BlockchainWebhookEvents } from './WebhookPayloads.js';

/**
 * T198 (08 §11.4) — a 200 alone is not acceptance: the backend answers 200
 * with `Unknown` / `Invalid` for an event it drops. The sender hands the
 * `data.result` on; what is delivered and what is retried stays with the HTTP
 * status, as before.
 */

function senderAnswering(body: string | null, status = 200) {
  return createWebhookSender({
    baseUrl: 'http://backend.test',
    secret: 'test-secret',
    fetchFn: (async () => new Response(body, { status })) as unknown as typeof fetch,
  });
}

const send = (sender: ReturnType<typeof createWebhookSender>) =>
  sender(BlockchainWebhookEvents.PaymentDetected, { a: 1 }, 'corr');

const envelope = (result: unknown) =>
  JSON.stringify({ success: true, data: { acknowledged: true, result }, error: null });

let server: Server | undefined;
afterEach(async () => {
  vi.useRealTimers();
  server?.closeAllConnections();
  if (server) await new Promise((r) => server!.close(r));
  server = undefined;
});

describe('the backend’s result', () => {
  it.each(['Applied', 'Idempotent', 'Unknown', 'Invalid'])('%s is handed on', async (result) => {
    const answer = await send(senderAnswering(envelope(result)));
    expect(answer).toBe(result);
    expect(acceptedByBackend(answer)).toBe(result === 'Applied' || result === 'Idempotent');
  });

  it.each<[string, string | null]>([
    ['empty body', null],
    ['not JSON', '<html>ok</html>'],
    ['cut JSON', '{"success":true,"data":{"result":"Appl'],
    ['JSON null', 'null'],
    ['no data', '{"success":true}'],
    ['data null', '{"data":null}'],
    ['result at the wrong place', '{"result":"Applied"}'],
    ['result not a string', envelope(1)],
    ['result a list', envelope(['Applied'])],
  ])('%s: delivered (no throw, no retry) but not accepted', async (_name, body) => {
    const answer = await send(senderAnswering(body));
    expect(answer).toBeNull();
    expect(acceptedByBackend(answer)).toBe(false);
  });

  it.each(['applied', 'APPLIED', ' Applied', ''])('%j is not acceptance', (result) => {
    expect(acceptedByBackend(result)).toBe(false);
  });

  it('no answer at all is not acceptance', () => {
    expect(acceptedByBackend(undefined)).toBe(false);
  });

  it('a refusal by status is thrown as before, whatever its body says', async () => {
    for (const status of [400, 409, 500]) {
      const err = await send(senderAnswering(envelope('Applied'), status)).catch((e: unknown) => e);
      expect(err).toBeInstanceOf(WebhookDeliveryError);
      expect((err as WebhookDeliveryError).status).toBe(status);
    }
  });

  it('a 200 whose body never ends does not hold the scan', async () => {
    server = createServer((_req, res) => {
      res.writeHead(200, { 'content-type': 'application/json' });
      res.write('{"success":true,"data":{"result":"Applied"'); // and nothing more
    });
    await new Promise<void>((r) => server!.listen(0, '127.0.0.1', r));
    const sender = createWebhookSender({
      baseUrl: `http://127.0.0.1:${(server.address() as AddressInfo).port}`,
      secret: 's',
    });
    const startedAt = Date.now();
    expect(await send(sender)).toBeNull();
    expect(Date.now() - startedAt).toBeLessThan(RESULT_BODY_TIMEOUT_MS + 3_000);
  }, 15_000);
});
