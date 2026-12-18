import { renameSync, writeFileSync } from 'node:fs';
import { basename, dirname, join } from 'node:path';
import { createInterface } from 'node:readline';
import { Writable } from 'node:stream';
import { EAuthSessionGuardType, EAuthTokenPlatformType, LoginSession } from 'steam-session';
import { readRefreshTokenClaims } from '../config/platformCredentials.js';
import { createSteamHttpsAgent } from '../steamRequestHeaders.js';

/**
 * T172g — one-off login for the platform Steam account (plan §1; DEPLOY_RUNBOOK
 * "Platform Steam hesabı"). Run by a person, interactively; never by the
 * service and never in tests.
 *
 *   node dist/tools/platformLogin.js --out <file> [--qr]
 *
 * <list>
 *   <item>Default: account name + password typed at the terminal (the password
 *   is not echoed). Steam Guard, if the account has it: approval in the Steam
 *   app or with the e-mail link is waited for; an e-mail / authenticator code
 *   can be typed here — when both are offered, whichever comes first
 *   ({@link completeSteamGuard}, T172h).</item>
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

/** A pending terminal question that can be withdrawn (T172h). */
export interface LinePrompt {
  /** The trimmed answer, or null when the prompt was cancelled or stdin closed. */
  readonly answer: Promise<string | null>;
  /** Withdraws the question (closes its readline); the answer becomes null. */
  cancel(): void;
}

/** The terminal streams of {@link promptLine}; tests pass their own (T172h validation round 2, S4-2). */
export interface PromptStreams {
  readonly input: NodeJS.ReadableStream;
  readonly output: NodeJS.WritableStream;
}

/**
 * One line from the terminal; `hidden` suppresses the echo (password, codes):
 * nothing readline writes (the typed characters) reaches the terminal.
 */
export function promptLine(
  question: string,
  hidden = false,
  streams: PromptStreams = { input: process.stdin, output: process.stdout },
): LinePrompt {
  const terminal = streams.output;
  const output = new Writable({
    write(chunk, encoding, callback) {
      if (!hidden) terminal.write(chunk, encoding);
      callback();
    },
  });
  const rl = createInterface({ input: streams.input, output, terminal: true });
  let settled = false;
  const answer = new Promise<string | null>((resolve) => {
    rl.question('', (line) => {
      settled = true;
      rl.close();
      if (hidden) terminal.write('\n');
      resolve(line.trim());
    });
    rl.once('close', () => {
      if (settled) return;
      settled = true;
      terminal.write('\n');
      resolve(null);
    });
  });
  terminal.write(question);
  return {
    answer,
    cancel: () => {
      if (!settled) rl.close();
    },
  };
}

async function ask(
  prompt: LoginDeps['prompt'],
  question: string,
  hidden: boolean,
): Promise<string> {
  const line = await prompt(question, hidden).answer;
  if (line === null) throw new Error('No input — start again.');
  return line;
}

/**
 * T172h (validation round 1, S4-1) — how long steam-session polls for an
 * approval before giving up. The library default is 30 s (steam-session 1.9.4
 * `LoginSession` constructor, `this.loginTimeout = 30000`), counted from the
 * first poll — which starts right after `startWithCredentials` when an
 * approval is offered (and right after `startWithQR`). 30 s is too short to
 * open the Steam app, or to wait for Steam's e-mail and click its link, or to
 * type a code. 5 minutes covers an e-mail that arrives late; Steam's own limit
 * on a pending login was not measured — if Steam ends it earlier, the
 * library emits `error` and the tool says "Login failed" (start again).
 */
export const LOGIN_TIMEOUT_MS = 5 * 60 * 1000;

/**
 * The login session with {@link LOGIN_TIMEOUT_MS}. Set at construction: the
 * library refuses (throws) a new `loginTimeout` once polling has started.
 * T172q — its agent puts Accept-Language: en-US on every request the library
 * sends (steamRequestHeaders.ts).
 */
export function createLoginSession(): LoginSession {
  const session = new LoginSession(EAuthTokenPlatformType.WebBrowser, {
    agent: createSteamHttpsAgent(),
  });
  session.loginTimeout = LOGIN_TIMEOUT_MS;
  return session;
}

/** The parts of steam-session's LoginSession the tool uses (tests pass a fake). */
export type LoginSessionPort = Pick<
  LoginSession,
  'startWithQR' | 'startWithCredentials' | 'submitSteamGuardCode' | 'refreshToken' | 'once'
>;

function waitForAuthentication(session: LoginSessionPort): Promise<void> {
  return new Promise((resolve, reject) => {
    session.once('authenticated', () => resolve());
    session.once('timeout', () =>
      reject(
        new Error(
          `Login timed out (not approved within ${LOGIN_TIMEOUT_MS / 60_000} minutes) — start again.`,
        ),
      ),
    );
    session.once('error', (err: Error) => reject(new Error(`Login failed: ${err.message}`)));
  });
}

export interface SteamGuardDeps {
  /** `validActions` of `startWithCredentials` (types only are read). */
  readonly validActions: readonly { type: EAuthSessionGuardType }[];
  /** Resolves on the session's `authenticated`; rejects on `timeout` / `error`. */
  readonly authenticated: Promise<void>;
  /** `session.submitSteamGuardCode`. */
  submitCode(code: string): Promise<void>;
  /** Asks one hidden line. */
  askCode(question: string): LinePrompt;
  write(text: string): void;
}

/**
 * T172h — completes Steam Guard for every way Steam offers (acceptance
 * criterion 3). Approval in the Steam app (`DeviceConfirmation`) or with the
 * e-mail link (`EmailConfirmation`) is waited for without asking anything —
 * steam-session polls by itself for these and emits `authenticated`
 * (LoginSession `_processStartSessionResponse`). When a code is ALSO offered
 * (`DeviceCode` / `EmailCode` — an account with the mobile authenticator gets
 * DeviceCode + DeviceConfirmation, measured 2026-12-09), the code prompt and
 * the approval race: whichever comes first wins and the pending prompt is
 * withdrawn. A code that fails AFTER the session was already approved (the
 * library closes its handler once authenticated) does not lose the login; a
 * refused code with an approval still possible asks again; a refused code with
 * no approval route ends the login. The code is never written anywhere.
 */
export async function completeSteamGuard(deps: SteamGuardDeps): Promise<void> {
  const types = new Set(deps.validActions.map((a) => a.type));
  const approval = types.has(EAuthSessionGuardType.DeviceConfirmation)
    ? 'device'
    : types.has(EAuthSessionGuardType.EmailConfirmation)
      ? 'email'
      : null;
  const codeType = types.has(EAuthSessionGuardType.DeviceCode)
    ? EAuthSessionGuardType.DeviceCode
    : types.has(EAuthSessionGuardType.EmailCode)
      ? EAuthSessionGuardType.EmailCode
      : null;
  if (approval === null && codeType === null) {
    throw new Error(
      `Steam asked for a Steam Guard step this tool does not support (types ${[...types].join(', ') || 'none'}).`,
    );
  }

  let isAuthenticated = false;
  const authenticated = deps.authenticated.then(() => {
    isAuthenticated = true;
  });
  // A timeout / error is surfaced by the awaits below, not as unhandled.
  authenticated.catch(() => {});

  if (approval !== null) {
    deps.write(
      approval === 'device'
        ? 'Approve the login in the Steam mobile app of the PLATFORM account.\n'
        : 'Approve the login with the link in the e-mail Steam sent to the PLATFORM account.\n',
    );
  }
  if (codeType === null) {
    await authenticated;
    return;
  }
  if (approval !== null) {
    deps.write('Or type the Steam Guard code below — whichever comes first.\n');
  }
  const question =
    codeType === EAuthSessionGuardType.DeviceCode
      ? 'Steam Guard code from the authenticator: '
      : 'Steam Guard code from the e-mail: ';

  for (;;) {
    const prompt = deps.askCode(question);
    let winner: { kind: 'approved' } | { kind: 'code'; code: string | null };
    try {
      winner = await Promise.race([
        authenticated.then(() => ({ kind: 'approved' as const })),
        prompt.answer.then((code) => ({ kind: 'code' as const, code })),
      ]);
    } finally {
      prompt.cancel();
    }
    if (winner.kind === 'approved') return;

    if (winner.code === null) {
      // stdin closed: only an approval can still finish the login.
      if (approval === null) throw new Error('No Steam Guard code entered — start again.');
      deps.write('No code entered; waiting for the approval.\n');
      await authenticated;
      return;
    }
    if (winner.code === '') continue;

    try {
      await deps.submitCode(winner.code);
    } catch (err) {
      // T172h validation round 2 (S4-2c) — no extra event-loop turn is needed
      // here (steam-session 1.9.4): `_doPoll` emits `authenticated`
      // synchronously, so `isAuthenticated` is set one microtask later;
      // `cancelLoginAttempt` → `AuthenticationClient.close()` only arms a 2 s
      // timer and `WebApiTransport.close()` is empty, so a pending code request
      // is never failed by the approval itself — its rejection arrives with
      // its own HTTP answer, in a later callback. If that answer comes first in
      // the same loop turn, the refusal message is shown and the race below
      // ends the login on the approval (test "refusal first, approval in the
      // next callback").
      if (isAuthenticated) return;
      const reason = err instanceof Error ? err.message : String(err);
      if (approval === null) throw new Error(`Steam refused the code: ${reason}`);
      deps.write(`Steam refused the code (${reason}). Type another code or approve the login.\n`);
      continue;
    }
    await authenticated;
    return;
  }
}

/** What {@link runLogin} talks to; `main` passes the real ones (T172h validation round 2, S4-2). */
export interface LoginDeps {
  readonly session: LoginSessionPort;
  /** {@link promptLine} on the real terminal. */
  prompt(question: string, hidden: boolean): LinePrompt;
  write(text: string): void;
  /** {@link writeTokenFile}. */
  writeToken(path: string, token: string): { steamId: string; expiresAt: Date };
}

/**
 * The whole login, after the arguments are read: start (QR or account name +
 * password), Steam Guard ({@link completeSteamGuard}), then the token file.
 * Ends with an error on the session's `timeout` / `error` (no hang).
 */
export async function runLogin(args: LoginArgs, deps: LoginDeps): Promise<void> {
  const { session } = deps;
  const authenticated = waitForAuthentication(session);
  // Handled below (await / completeSteamGuard); this keeps an early timeout
  // from surfacing as an unhandled rejection while the operator types.
  authenticated.catch(() => {});

  if (args.qr) {
    const started = await session.startWithQR();
    deps.write(
      "Turn this URL into a QR code ON THIS MACHINE (e.g. qrencode -t ansiutf8 '<url>') " +
        'and scan it with the Steam mobile app of the PLATFORM account:\n' +
        `${started.qrChallengeUrl}\n`,
    );
  } else {
    const accountName = await ask(deps.prompt, 'Platform Steam account name: ', false);
    const password = await ask(deps.prompt, 'Password (not shown): ', true);
    const started = await session.startWithCredentials({ accountName, password });
    if (started.actionRequired) {
      await completeSteamGuard({
        validActions: started.validActions ?? [],
        authenticated,
        submitCode: (code) => session.submitSteamGuardCode(code),
        askCode: (question) => deps.prompt(question, true),
        write: deps.write,
      });
    }
  }

  await authenticated;
  const claims = deps.writeToken(args.out, session.refreshToken);
  deps.write(
    `Refresh token written to ${args.out} (not shown). Account ${claims.steamId}, ` +
      `token expires ${claims.expiresAt.toISOString()}. Restart the Steam service to use it.\n`,
  );
}

async function main(): Promise<void> {
  const args = parseArgs(process.argv.slice(2));
  const session = createLoginSession();
  // Passed as they are (no wrapper), so `hidden` reaches the terminal prompt
  // unchanged — the runLogin and promptLine tests cover both ends.
  await runLogin(args, {
    session,
    prompt: promptLine,
    write: (text) => process.stdout.write(text),
    writeToken: writeTokenFile,
  });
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
