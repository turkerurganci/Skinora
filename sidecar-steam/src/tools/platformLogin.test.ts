import { mkdtempSync, readFileSync, readdirSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { EAuthSessionGuardType } from 'steam-session';
import { afterAll, afterEach, describe, expect, it, vi } from 'vitest';
import { PlatformCredentialInvalidError } from '../config/platformCredentials.js';
import {
  LOGIN_TIMEOUT_MS,
  completeSteamGuard,
  createLoginSession,
  parseArgs,
  writeTokenFile,
  type LinePrompt,
  type SteamGuardDeps,
} from './platformLogin.js';

/**
 * T172g — the one-off login tool (plan §1). Only its pure parts are tested: it
 * is never run here (no Steam login, no terminal). Importing it must not start
 * a login (`require.main === module` guard).
 */
const dir = mkdtempSync(join(tmpdir(), 'platform-login-'));
afterAll(() => rmSync(dir, { recursive: true, force: true }));

function jwt(payload: Record<string, unknown>): string {
  const part = (v: unknown) => Buffer.from(JSON.stringify(v)).toString('base64url');
  return `${part({ typ: 'JWT' })}.${part(payload)}.c2ln`;
}

describe('platformLogin tool (T172g)', () => {
  it('needs --out; --qr is optional; anything else is refused', () => {
    expect(parseArgs(['--out', '/out/token.txt'])).toEqual({ out: '/out/token.txt', qr: false });
    expect(parseArgs(['--qr', '--out', 'x'])).toEqual({ out: 'x', qr: true });
    expect(() => parseArgs([])).toThrow(/Usage/);
    expect(() => parseArgs(['--password', 'x', '--out', 'y'])).toThrow(/Unknown argument/);
  });

  it('writes the token alone (no newline, no temp file left) and returns only the claims', () => {
    const token = jwt({
      sub: '76561198592067949',
      aud: ['web', 'renew', 'derive'],
      exp: Math.floor(Date.now() / 1000) + 86_400,
    });
    const out = join(dir, 'steam_platform_refresh_token.txt');
    const claims = writeTokenFile(out, token);
    expect(readFileSync(out, 'utf8')).toBe(token);
    expect(claims.steamId).toBe('76561198592067949');
    expect(readdirSync(dir)).toEqual(['steam_platform_refresh_token.txt']);
  });

  it('refuses to write a token the service would refuse (e.g. a MobileApp token)', () => {
    const out = join(dir, 'refused.txt');
    expect(() =>
      writeTokenFile(
        out,
        jwt({ sub: '76561198592067949', aud: ['mobile', 'derive'], exp: 4_000_000_000 }),
      ),
    ).toThrow(PlatformCredentialInvalidError);
    expect(readdirSync(dir)).not.toContain('refused.txt');
  });
});

/**
 * T172h — acceptance criterion 3: every Steam Guard way Steam offers. The
 * session, the terminal and Steam are fakes; the tool is never run.
 */
const G = EAuthSessionGuardType;

function deferred<T = void>() {
  let resolve!: (v: T) => void;
  let reject!: (e: unknown) => void;
  const promise = new Promise<T>((res, rej) => {
    resolve = res;
    reject = rej;
  });
  return { promise, resolve, reject };
}

const tick = () => new Promise((r) => setImmediate(r));

function guardHarness(types: EAuthSessionGuardType[]) {
  const auth = deferred();
  const prompts: {
    question: string;
    answer: ReturnType<typeof deferred<string | null>>;
    cancelled: boolean;
  }[] = [];
  const written: string[] = [];
  const submitCode = vi.fn(async (_code: string) => {});
  const deps: SteamGuardDeps = {
    validActions: types.map((type) => ({ type })),
    authenticated: auth.promise,
    submitCode,
    askCode: (question): LinePrompt => {
      const answer = deferred<string | null>();
      const p = { question, answer, cancelled: false };
      prompts.push(p);
      return {
        answer: answer.promise,
        cancel: () => {
          if (!p.cancelled) {
            p.cancelled = true;
            answer.resolve(null);
          }
        },
      };
    },
    write: (text) => written.push(text),
  };
  return { deps, auth, prompts, written, submitCode };
}

describe('completeSteamGuard (T172h)', () => {
  it.each([
    [G.DeviceConfirmation, /Steam mobile app/],
    [G.EmailConfirmation, /e-mail/],
  ])('approval only (%s): waits without asking for a code', async (type, message) => {
    const h = guardHarness([type]);
    const done = completeSteamGuard(h.deps);
    await tick();
    expect(h.prompts).toHaveLength(0);
    expect(h.written.join('')).toMatch(message);
    h.auth.resolve();
    await expect(done).resolves.toBeUndefined();
    expect(h.submitCode).not.toHaveBeenCalled();
  });

  it.each([
    [G.DeviceCode, /authenticator/],
    [G.EmailCode, /e-mail/],
  ])('code only (%s): asks, submits, waits for authenticated', async (type, question) => {
    const h = guardHarness([type]);
    const done = completeSteamGuard(h.deps);
    await tick();
    expect(h.prompts).toHaveLength(1);
    expect(h.prompts[0].question).toMatch(question);
    h.prompts[0].answer.resolve('ABC12');
    await tick();
    expect(h.submitCode).toHaveBeenCalledWith('ABC12');
    h.auth.resolve();
    await expect(done).resolves.toBeUndefined();
  });

  it('code + approval (mobile authenticator, measured 2026-12-09): approval first → the prompt is withdrawn, no code sent', async () => {
    const h = guardHarness([G.DeviceCode, G.DeviceConfirmation]);
    const done = completeSteamGuard(h.deps);
    await tick();
    expect(h.prompts).toHaveLength(1);
    expect(h.written.join('')).toMatch(/whichever comes first/);
    h.auth.resolve();
    await expect(done).resolves.toBeUndefined();
    expect(h.prompts[0].cancelled).toBe(true);
    expect(h.submitCode).not.toHaveBeenCalled();
  });

  it('code + approval: the code first → submitted, then authenticated', async () => {
    const h = guardHarness([G.DeviceConfirmation, G.DeviceCode]);
    const done = completeSteamGuard(h.deps);
    await tick();
    h.prompts[0].answer.resolve('XY9Z8');
    await tick();
    expect(h.submitCode).toHaveBeenCalledWith('XY9Z8');
    h.auth.resolve();
    await expect(done).resolves.toBeUndefined();
  });

  it('code + approval: the code fails because the login was approved meanwhile → the login is kept', async () => {
    const h = guardHarness([G.DeviceCode, G.DeviceConfirmation]);
    h.submitCode.mockImplementation(async () => {
      h.auth.resolve(); // the library emitted authenticated and closed its handler
      throw new Error('handler closed');
    });
    const done = completeSteamGuard(h.deps);
    await tick();
    h.prompts[0].answer.resolve('ABC12');
    await expect(done).resolves.toBeUndefined();
    expect(h.prompts).toHaveLength(1);
  });

  it('code + approval: a refused code asks again; the approval still finishes the login', async () => {
    const h = guardHarness([G.EmailCode, G.EmailConfirmation]);
    h.submitCode.mockRejectedValueOnce(new Error('InvalidLoginAuthCode'));
    const done = completeSteamGuard(h.deps);
    await tick();
    h.prompts[0].answer.resolve('WRONG');
    await tick();
    await tick();
    expect(h.written.join('')).toMatch(/refused the code/);
    expect(h.prompts).toHaveLength(2);
    h.auth.resolve();
    await expect(done).resolves.toBeUndefined();
    expect(h.prompts[1].cancelled).toBe(true);
  });

  it('code only: a refused code (not approved) ends the login without echoing the code', async () => {
    const h = guardHarness([G.DeviceCode]);
    h.submitCode.mockRejectedValueOnce(new Error('TwoFactorCodeMismatch'));
    const done = completeSteamGuard(h.deps);
    await tick();
    h.prompts[0].answer.resolve('SECRET1');
    await expect(done).rejects.toThrow(/refused the code: TwoFactorCodeMismatch/);
    await done.catch((e: Error) => expect(e.message).not.toContain('SECRET1'));
  });

  it('a timeout while the prompt is open rejects and withdraws the prompt', async () => {
    const h = guardHarness([G.DeviceCode, G.DeviceConfirmation]);
    const done = completeSteamGuard(h.deps);
    await tick();
    h.auth.reject(new Error('Login timed out — start again.'));
    await expect(done).rejects.toThrow(/timed out/);
    expect(h.prompts[0].cancelled).toBe(true);
  });

  it('code + approval: stdin closes (no code) → waits for the approval instead of failing (validation S4-2)', async () => {
    const h = guardHarness([G.DeviceCode, G.DeviceConfirmation]);
    const done = completeSteamGuard(h.deps);
    let settled = false;
    void done.then(
      () => (settled = true),
      () => (settled = true),
    );
    await tick();
    h.prompts[0].answer.resolve(null); // stdin closed
    await tick();
    await tick();
    expect(settled).toBe(false);
    expect(h.written.join('')).toMatch(/No code entered; waiting for the approval/);
    expect(h.prompts).toHaveLength(1);
    h.auth.resolve();
    await expect(done).resolves.toBeUndefined();
    expect(h.submitCode).not.toHaveBeenCalled();
  });

  it('code only: stdin closes (no code) → ends the login, nothing sent', async () => {
    const h = guardHarness([G.EmailCode]);
    const done = completeSteamGuard(h.deps);
    await tick();
    h.prompts[0].answer.resolve(null);
    await expect(done).rejects.toThrow(/No Steam Guard code entered/);
    expect(h.submitCode).not.toHaveBeenCalled();
  });

  it('a guard type the tool does not know → a clear error, nothing asked', async () => {
    const h = guardHarness([G.MachineToken]);
    await expect(completeSteamGuard(h.deps)).rejects.toThrow(/does not support/);
    expect(h.prompts).toHaveLength(0);
  });
});

/**
 * T172h (validation round 1, S4-1) — the approval window. steam-session's
 * default is 30 s from the first poll; the tool sets {@link LOGIN_TIMEOUT_MS}
 * before any login starts. The polling check below drives the real
 * LoginSession (steam-session 1.9.4) with its Steam handler faked — no
 * request leaves the process.
 */
describe('login timeout (T172h S4-1)', () => {
  afterEach(() => {
    vi.useRealTimers();
  });

  it('is 5 minutes, set on a session that has not started polling', () => {
    expect(LOGIN_TIMEOUT_MS).toBe(300_000);
    const session = createLoginSession();
    expect(session.loginTimeout).toBe(LOGIN_TIMEOUT_MS);
    session.cancelLoginAttempt();
  });

  it('a pending approval still polls after the library default of 30 s and times out only at 5 minutes', async () => {
    vi.useFakeTimers();
    const session = createLoginSession();
    const internals = session as unknown as {
      _startSessionResponse: unknown;
      _handler: { pollLoginStatus: () => Promise<object>; close: () => void };
      _doPoll: () => Promise<void>;
    };
    internals._startSessionResponse = { pollInterval: 5, allowedConfirmations: [] };
    const poll = vi.fn(async () => ({})); // not approved yet
    internals._handler.pollLoginStatus = poll;
    internals._handler.close = () => {};
    const timedOut = vi.fn();
    session.on('timeout', timedOut);

    void internals._doPoll();
    await vi.advanceTimersByTimeAsync(60_000);
    expect(timedOut).not.toHaveBeenCalled();
    const pollsAtOneMinute = poll.mock.calls.length;
    expect(pollsAtOneMinute).toBeGreaterThan(7); // still polling past 30 s

    await vi.advanceTimersByTimeAsync(LOGIN_TIMEOUT_MS - 60_000 - 10_000);
    expect(timedOut).not.toHaveBeenCalled();
    await vi.advanceTimersByTimeAsync(15_000);
    expect(timedOut).toHaveBeenCalledTimes(1);
  });

  it('the tool builds its session only through createLoginSession (static)', () => {
    const source = readFileSync(join(__dirname, 'platformLogin.ts'), 'utf8');
    expect(source.match(/new LoginSession\(/g)).toHaveLength(1);
    expect(source).toMatch(/const session = createLoginSession\(\);/);
  });
});
