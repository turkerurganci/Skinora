import { constants, generateKeyPairSync, privateDecrypt } from 'node:crypto';
import { describe, expect, it } from 'vitest';
import { EAuthSessionGuardType, EAuthTokenPlatformType, LoginSession } from 'steam-session';

/**
 * T224 — the sign-in library (`steam-session`) talks to Steam in protobuf
 * through `protobufjs`, which this task moved to a patched version. These tests
 * run the library's real encode/decode path against wire bytes written by hand
 * below (NOT by protobufjs), so a protobufjs update that changes either
 * direction fails here. The library's transport is replaced: nothing connects
 * to Steam.
 */

// --- minimal protobuf wire writer, independent of protobufjs ----------------
function varint(value: bigint | number): Buffer {
  let rest = BigInt(value);
  const out: number[] = [];
  do {
    const low = Number(rest & 0x7fn);
    rest >>= 7n;
    out.push(rest > 0n ? low | 0x80 : low);
  } while (rest > 0n);
  return Buffer.from(out);
}
const tag = (field: number, wireType: number) => varint((field << 3) | wireType);
const int = (field: number, value: bigint | number) =>
  Buffer.concat([tag(field, 0), varint(value)]);
const bytes = (field: number, value: string | Buffer) => {
  const body = Buffer.from(value as string);
  return Buffer.concat([tag(field, 2), varint(body.length), body]);
};
const float = (field: number, value: number) => {
  const body = Buffer.alloc(4);
  body.writeFloatLE(value);
  return Buffer.concat([tag(field, 5), body]);
};
const fixed64 = (field: number, value: bigint) => {
  const body = Buffer.alloc(8);
  body.writeBigUInt64LE(value);
  return Buffer.concat([tag(field, 1), body]);
};
const message = (...fields: Buffer[]) => Buffer.concat(fields);

// --- fixtures ----------------------------------------------------------------
const STEAM_ID = 76561198000000001n;
// Above 2^53: a client id that went through a JS number would be corrupted.
const CLIENT_ID = 18446744073709551557n;
const REQUEST_ID = Buffer.from('00ff80017f10', 'hex');
const USER_AGENT = 'skinora-test-agent';
const WEB_BROWSER = 2;
const OK = 1;

const segment = (value: object) => Buffer.from(JSON.stringify(value)).toString('base64url');
const REFRESH_TOKEN = [
  segment({ typ: 'JWT', alg: 'EdDSA' }),
  segment({ iss: 'steam', sub: String(STEAM_ID), aud: ['web', 'renew', 'derive'] }),
  'c2ln',
].join('.');

interface SentRequest {
  method: string;
  data: Buffer;
}

function sessionAnswering(answers: Array<[method: string, response: Buffer]>): {
  session: LoginSession;
  sent: SentRequest[];
} {
  const responses = new Map(answers);
  const sent: SentRequest[] = [];
  const session = new LoginSession(EAuthTokenPlatformType.WebBrowser, {
    userAgent: USER_AGENT,
    transport: {
      async sendRequest(request) {
        sent.push({ method: request.apiMethod, data: Buffer.from(request.requestData) });
        const responseData = responses.get(request.apiMethod);
        if (!responseData) throw new Error(`unexpected request ${request.apiMethod}`);
        return { result: OK, responseData };
      },
      close() {},
    },
  });
  return { session, sent };
}

const authenticated = (session: LoginSession) =>
  new Promise<void>((resolve, reject) => {
    session.once('authenticated', () => resolve());
    session.once('error', reject);
  });

const DEVICE_DETAILS = message(bytes(1, USER_AGENT), int(2, WEB_BROWSER));
const POLL_REQUEST = message(int(1, CLIENT_ID), bytes(2, REQUEST_ID));
const POLL_RESPONSE = message(bytes(3, REFRESH_TOKEN), int(5, 1), bytes(6, 'örnek_hesap'));

describe('steam-session protobuf messages (T224)', () => {
  it('QR sign-in: requests carry the expected bytes, responses are read back exactly', async () => {
    const { session, sent } = sessionAnswering([
      [
        'BeginAuthSessionViaQR',
        message(
          int(1, CLIENT_ID),
          bytes(2, 'https://s.team/q/1/2'),
          bytes(3, REQUEST_ID),
          float(4, 5),
          bytes(5, int(1, EAuthSessionGuardType.DeviceConfirmation)),
          int(6, 1),
        ),
      ],
      ['PollAuthSessionStatus', POLL_RESPONSE],
    ]);
    const done = authenticated(session);

    const started = await session.startWithQR();
    await done;

    expect(started.qrChallengeUrl).toBe('https://s.team/q/1/2');
    expect(started.validActions).toEqual([{ type: EAuthSessionGuardType.DeviceConfirmation }]);
    expect(session.refreshToken).toBe(REFRESH_TOKEN);
    expect(session.accountName).toBe('örnek_hesap');
    expect(sent.map((r) => [r.method, r.data.toString('hex')])).toEqual([
      ['BeginAuthSessionViaQR', bytes(3, DEVICE_DETAILS).toString('hex')],
      ['PollAuthSessionStatus', POLL_REQUEST.toString('hex')],
    ]);
  });

  it('password sign-in with a device code: every request carries the expected bytes', async () => {
    const { publicKey, privateKey } = generateKeyPairSync('rsa', { modulusLength: 2048 });
    const jwk = publicKey.export({ format: 'jwk' });
    const hex = (value: string) => Buffer.from(value, 'base64url').toString('hex');
    const { session, sent } = sessionAnswering([
      [
        'GetPasswordRSAPublicKey',
        message(
          bytes(1, hex(jwk.n as string)),
          bytes(2, hex(jwk.e as string)),
          int(3, 1234567890123n),
        ),
      ],
      [
        'BeginAuthSessionViaCredentials',
        message(
          int(1, CLIENT_ID),
          bytes(2, REQUEST_ID),
          float(3, 5),
          bytes(4, int(1, EAuthSessionGuardType.DeviceCode)),
          int(5, STEAM_ID),
        ),
      ],
      ['UpdateAuthSessionWithSteamGuardCode', message(bytes(7, ''))],
      ['PollAuthSessionStatus', POLL_RESPONSE],
    ]);
    const done = authenticated(session);

    const started = await session.startWithCredentials({
      accountName: 'ornek',
      password: 'test-parolası',
    });
    expect(started.validActions).toEqual([{ type: EAuthSessionGuardType.DeviceCode }]);
    expect(session.steamID.getSteamID64()).toBe(String(STEAM_ID));
    await session.submitSteamGuardCode('ABCDE');
    await done;

    expect(sent.map((r) => r.method)).toEqual([
      'GetPasswordRSAPublicKey',
      'BeginAuthSessionViaCredentials',
      'UpdateAuthSessionWithSteamGuardCode',
      'PollAuthSessionStatus',
    ]);
    const [rsa, begin, code, poll] = sent.map((r) => r.data);
    expect(rsa).toEqual(bytes(1, 'ornek'));
    expect(code).toEqual(
      message(
        int(1, CLIENT_ID),
        fixed64(2, STEAM_ID),
        bytes(3, 'ABCDE'),
        int(4, EAuthSessionGuardType.DeviceCode),
      ),
    );
    expect(poll).toEqual(POLL_REQUEST);

    // The password ciphertext is randomised: cut it out of the message, prove it
    // decrypts to the password, then compare every other byte.
    const head = bytes(2, 'ornek');
    const lengthAt = head.length + tag(3, 2).length;
    // Two-byte varint. Read, not assumed: a ciphertext that starts with zero
    // bytes is encoded shorter.
    const cipherLength = (begin[lengthAt] & 0x7f) | (begin[lengthAt + 1] << 7);
    const cipherStart = lengthAt + 2;
    const cipher = begin.subarray(cipherStart, cipherStart + cipherLength).toString('latin1');
    expect(begin).toEqual(
      message(
        head,
        bytes(3, cipher),
        int(4, 1234567890123n),
        int(5, 1),
        int(7, 1),
        bytes(8, 'Community'),
        bytes(9, DEVICE_DETAILS),
      ),
    );
    const raw = Buffer.from(cipher, 'base64');
    const block = privateDecrypt(
      { key: privateKey, padding: constants.RSA_NO_PADDING },
      Buffer.concat([Buffer.alloc(256 - raw.length), raw]),
    );
    expect(block.subarray(block.indexOf(0, 2) + 1).toString('utf8')).toBe('test-parolası');
  });
});
