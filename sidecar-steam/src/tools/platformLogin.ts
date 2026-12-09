import { renameSync, writeFileSync } from 'node:fs';
import { basename, dirname, join } from 'node:path';
import { createInterface } from 'node:readline';
import { Writable } from 'node:stream';
import { EAuthSessionGuardType, EAuthTokenPlatformType, LoginSession } from 'steam-session';
import { readRefreshTokenClaims } from '../config/platformCredentials.js';

/**
 * T172g — one-off login for the platform Steam account (plan §1; DEPLOY_RUNBOOK
 * "Platform Steam hesabı"). Run by a person, interactively; never by the
 * service and never in tests.
 *
 *   node dist/tools/platformLogin.js --out <file> [--qr]
 *
 * <list>
 *   <item>Default: account name + password typed at the terminal (the password
 *   is not echoed). Steam Guard, if the account has it: e-mail / authenticator
 *   code typed here, or approval in the Steam app.</item>
 *   <item>`--qr`: prints the QR challenge URL; turn it into a QR code LOCALLY
 *   (e.g. `qrencode -t ansiutf8 '<url>'`) and scan it with the Steam mobile app.
 *   Needs an account with the mobile authenticator.</item>
 * </list>
 *
 * <para>
 * Platform type `WebBrowser` (owner decision K1): the token's audience is
 * `web` (steam-session README "EAuthTokenPlatformType"); the service derives
 * its cookies from it with `getWebCookies()`.
 * </para>
 *
 * <para><b>Output: the refresh token, and nothing else, in `--out`</b> (written
 * to a temporary file in the same folder, mode 0600, then renamed). The
 * password and any Steam Guard code stay in memory and are never written or
 * printed; the token is never printed — only the account's SteamID and the
 * token's expiry.</para>
 */

export interface LoginArgs {
  out: string;
  qr: boolean;
}

export function parseArgs(argv: readonly string[]): LoginArgs {
  let out = '';
  let qr = false;
  for (let i = 0; i < argv.length; i++) {
    const arg = argv[i];
    if (arg === '--qr') qr = true;
    else if (arg === '--out') out = argv[++i] ?? '';
    else throw new Error(`Unknown argument: ${arg}`);
  }
  if (out.trim() === '') {
    throw new Error('Usage: platformLogin --out <token file> [--qr]');
  }
  return { out, qr };
}

/**
 * Checks the token the way the service will (config/platformCredentials.ts)
 * and writes it — alone, no newline — to `path`. Returns the claims shown to
 * the operator.
 */
export function writeTokenFile(
  path: string,
  token: string,
  now: Date = new Date(),
): { steamId: string; expiresAt: Date } {
  const claims = readRefreshTokenClaims(token, now);
  const temp = join(dirname(path), `.${basename(path)}.${process.pid}.tmp`);
  writeFileSync(temp, token, { encoding: 'utf8', mode: 0o600 });
  renameSync(temp, path);
  return claims;
}

/** One line from the terminal; `hidden` suppresses the echo (password, codes). */
function ask(question: string, hidden = false): Promise<string> {
  return new Promise((resolve) => {
    const output = new Writable({
      write(chunk, encoding, callback) {
        if (!hidden) process.stdout.write(chunk, encoding);
        callback();
      },
    });
    const rl = createInterface({ input: process.stdin, output, terminal: true });
    process.stdout.write(question);
    rl.question('', (answer) => {
      rl.close();
      if (hidden) process.stdout.write('\n');
      resolve(answer.trim());
    });
  });
}

function waitForAuthentication(session: LoginSession): Promise<void> {
  return new Promise((resolve, reject) => {
    session.once('authenticated', () => resolve());
    session.once('timeout', () => reject(new Error('Login timed out — start again.')));
    session.once('error', (err: Error) => reject(new Error(`Login failed: ${err.message}`)));
  });
}

async function main(): Promise<void> {
  const args = parseArgs(process.argv.slice(2));
  const session = new LoginSession(EAuthTokenPlatformType.WebBrowser);
  const authenticated = waitForAuthentication(session);

  if (args.qr) {
    const started = await session.startWithQR();
    process.stdout.write(
      "Turn this URL into a QR code ON THIS MACHINE (e.g. qrencode -t ansiutf8 '<url>') " +
        'and scan it with the Steam mobile app of the PLATFORM account:\n' +
        `${started.qrChallengeUrl}\n`,
    );
  } else {
    const accountName = await ask('Platform Steam account name: ');
    const password = await ask('Password (not shown): ', true);
    const started = await session.startWithCredentials({ accountName, password });
    if (started.actionRequired) {
      const types = (started.validActions ?? []).map((a) => a.type);
      if (types.includes(EAuthSessionGuardType.DeviceCode)) {
        await session.submitSteamGuardCode(
          await ask('Steam Guard code from the authenticator: ', true),
        );
      } else if (types.includes(EAuthSessionGuardType.EmailCode)) {
        await session.submitSteamGuardCode(await ask('Steam Guard code from the e-mail: ', true));
      } else {
        process.stdout.write(
          'Approve the login in the Steam mobile app or the e-mail Steam sent.\n',
        );
      }
    }
  }

  await authenticated;
  const claims = writeTokenFile(args.out, session.refreshToken);
  process.stdout.write(
    `Refresh token written to ${args.out} (not shown). Account ${claims.steamId}, ` +
      `token expires ${claims.expiresAt.toISOString()}. Restart the Steam service to use it.\n`,
  );
}

if (require.main === module) {
  main().then(
    () => process.exit(0),
    (err: unknown) => {
      process.stderr.write(`${err instanceof Error ? err.message : String(err)}\n`);
      process.exit(1);
    },
  );
}
