import pino from 'pino';

/**
 * T172d — the simulation's logger: stdout plus Loki (`service=skinora-steam-fake`)
 * when LOKI_URL is set, with the real Steam service's redaction list
 * (sidecar-steam/src/logger.ts). Own module so the trial entry point does not
 * load the e2e `config.ts` (which names the database settings).
 */
export const SERVICE_NAME = 'skinora-steam-fake';

const REDACT_PATHS = [
  '*.privateKey',
  '*.apiKey',
  '*.refreshToken',
  '*.accessToken',
  '*.password',
  '*.secret',
  '*.jwtSecret',
  '*.mnemonic',
  '*.hdWalletMnemonic',
  '*.authorization',
  'privateKey',
  'apiKey',
  'refreshToken',
  'accessToken',
  'password',
  'secret',
  'jwtSecret',
  'mnemonic',
  'hdWalletMnemonic',
  'authorization',
  'headers.authorization',
  "headers['x-api-key']",
  "headers['x-internal-key']",
];

export type TrialLogger = pino.Logger;

export function createTrialLogger(opts: {
  level?: string;
  lokiUrl?: string;
  environment?: string;
}): TrialLogger {
  const options: pino.LoggerOptions = {
    level: opts.level ?? 'info',
    base: { service: SERVICE_NAME, environment: opts.environment ?? 'production', simulated: true },
    messageKey: 'message',
    redact: { paths: REDACT_PATHS, censor: '***', remove: false },
  };
  if (!opts.lokiUrl) return pino(options);
  // pino-loki ships as ESM without the `pino-transport` marker — resolve by path
  // (same as the real service).
  const loki = pino.transport({
    target: require.resolve('pino-loki'),
    options: {
      host: opts.lokiUrl,
      batching: true,
      interval: 5,
      labels: { service: SERVICE_NAME, environment: opts.environment ?? 'production' },
      silenceErrors: true,
    },
  });
  return pino(options, pino.multistream([{ stream: process.stdout }, { stream: loki }]));
}
