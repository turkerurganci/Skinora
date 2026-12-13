import TronWeb from 'tronweb';
import { canonicalAddress } from '../address/canonicalAddress.js';
import { config } from '../config/index.js';
import { logger } from '../logger.js';
import { tronApiErrorsTotal, tronApiRequestDuration } from '../metrics.js';

/**
 * Single TRC-20 transfer record as returned by the TronGrid
 * `/v1/accounts/{address}/transactions/trc20` endpoint (08 §3.4).
 *
 * Only the fields the monitor consumes are typed; TronGrid may include
 * additional metadata that we ignore.
 */
export interface Trc20Record {
  transaction_id: string;
  token_info: {
    address: string;
    symbol?: string;
    decimals?: number;
    name?: string;
  };
  block_timestamp: number;
  from: string;
  to: string;
  type: string;
  value: string;
}

export interface Trc20ListResponse {
  records: Trc20Record[];
  /**
   * Cursor for the next page of the SAME query, in that query's order — null
   * on the last page. It is not a "since the last poll" marker: in TronGrid's
   * default order (newest first) it walks toward older records (Nile probe
   * 2026-10-02). Forward monitoring keeps a timestamp watermark instead
   * (monitor/ForwardScan.ts).
   */
  fingerprint: string | null;
}

export interface ListTrc20Options {
  address: string;
  /** Filter by token contract — phase 1 only; omit for phase 2 wrong-token scan. */
  contractAddress?: string;
  fingerprint?: string;
  /** Default 20 — matches 08 §3.4 paging strategy. */
  limit?: number;
  /** Outgoing transfers only — the daily outflow guard's question (05 §3.3). */
  onlyFrom?: boolean;
  /**
   * Unix ms lower bound; TronGrid filters server-side so paging stays short.
   * Inclusive and floored to the second (Nile probe 2026-10-03: a record at
   * T is still returned for min_timestamp = T + 999, not for T + 1000).
   */
  minTimestamp?: number;
  /** `asc` = oldest first. Omitted = TronGrid's default, newest first. */
  order?: 'asc' | 'desc';
}

export interface TransactionInfo {
  /** Solid block height that included the transaction; missing while still pending on solidity node. */
  blockNumber?: number;
  /** TronGrid surfaces failed contract calls — monitor ignores anything that is not SUCCESS. */
  contractRet?: string;
}

/**
 * A single TRC-20 `Transfer` event resolved from a transaction's on-chain log
 * array (08 §3.4 — WP10 event-index dedup). <c>index</c> is the position of
 * the log inside the transaction's `log[]` array, i.e. the canonical on-chain
 * event index; <c>value</c> is the raw integer transfer amount (base units,
 * decimals not applied) decoded from the log `data`. The monitor correlates a
 * trc20-list record to its log entry by matching <c>value</c>, which keeps the
 * per-event amount authoritative while still assigning a stable, real event
 * index that survives re-polls and restarts.
 */
export interface TransferLogEntry {
  index: number;
  value: string;
}

/**
 * keccak256("Transfer(address,address,uint256)") — topic[0] of every TRC-20
 * (ERC-20 compatible) Transfer event. Lower-case, no 0x prefix, matching the
 * shape TronGrid returns in `log[].topics`.
 */
const TRANSFER_EVENT_TOPIC = 'ddf252ad1be2c89b69c2b068fc378daa952ba7f163c4a11628f55a4df523b3ef';

/** A decimal unsigned integer as TronGrid writes raw amounts. */
const UNSIGNED_INTEGER = /^\d+$/;

/** One ABI-encoded uint256 return word (64 hex digits, no 0x). */
const UINT256_WORD = /^[0-9a-fA-F]{64}$/;

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

/**
 * TRX balance (SUN) of an activated account. TronGrid omits `balance` for an
 * account holding 0 TRX; anything present must be a non-negative integer.
 */
function parseTrxBalance(balance: unknown): string {
  if (balance === undefined) return '0';
  if (typeof balance === 'number' && Number.isSafeInteger(balance) && balance >= 0) {
    return balance.toString();
  }
  if (typeof balance === 'string' && UNSIGNED_INTEGER.test(balance)) {
    return balance;
  }
  throw unexpectedResponse('accounts.get', 'balance is not a non-negative integer');
}

/**
 * A base58 Tron address as the 20-byte hex an ABI `address` argument carries
 * (no `41` prefix, lower-case), or null when it does not parse.
 */
function tronAddressToHex(base58Address: string): string | null {
  try {
    const hex = TronWeb.address.toHex(base58Address);
    if (typeof hex !== 'string' || !/^41[0-9a-fA-F]{40}$/.test(hex)) return null;
    return hex.slice(2).toLowerCase();
  } catch {
    return null;
  }
}

interface RawTransactionLog {
  address?: string;
  topics?: string[];
  data?: string;
}

/**
 * Convert a base58 Tron address to its 20-byte EVM-style hex (lower-case, no
 * `41` prefix) so it can be compared against a log topic / log address, which
 * TronGrid surfaces in hex. Returns null for an unparseable address.
 */
function toEvmHex20(base58Address: string): string | null {
  try {
    const hex = TronWeb.address.toHex(base58Address); // '41' + 40 hex chars
    if (typeof hex !== 'string' || hex.length === 0) return null;
    return hex.replace(/^0x/i, '').toLowerCase().slice(-40);
  } catch {
    return null;
  }
}

/**
 * Extract every TRC-20 `Transfer` log directed at <c>toAddress</c> from the
 * <c>contractAddress</c> contract, returning each one's on-chain log index and
 * decoded value. Pure + exported for table-driven unit tests.
 */
export function extractTransferLogEntries(
  logs: RawTransactionLog[],
  contractAddress: string,
  toAddress: string,
): TransferLogEntry[] {
  const contractHex = toEvmHex20(contractAddress);
  const toHex = toEvmHex20(toAddress);
  if (!contractHex || !toHex) return [];

  const entries: TransferLogEntry[] = [];
  logs.forEach((log, index) => {
    if (!log || !Array.isArray(log.topics) || log.topics.length < 3) return;
    if ((log.topics[0] ?? '').toLowerCase() !== TRANSFER_EVENT_TOPIC) return;

    const addrHex = (log.address ?? '').replace(/^0x/i, '').toLowerCase().slice(-40);
    if (addrHex !== contractHex) return;

    const recipientHex = (log.topics[2] ?? '').toLowerCase().slice(-40);
    if (recipientHex !== toHex) return;

    let value: string;
    try {
      const raw = log.data && log.data.length > 0 ? log.data : '0';
      value = BigInt(`0x${raw.replace(/^0x/i, '')}`).toString();
    } catch {
      value = '0';
    }
    entries.push({ index, value });
  });
  return entries;
}

/**
 * Raw balances at a single Tron account, as observed by reconciliation (T76 —
 * 05 §3.3). `trx` is in SUN (1 TRX = 1_000_000 SUN); `trc20` keys are the
 * token contract addresses and values are the raw integer amounts (apply the
 * token's decimals to convert). Snapshot block height is captured once per
 * batch by the caller (see `walletBalancesHandler`) and shared across every
 * address in the same request.
 */
export interface AccountBalances {
  address: string;
  trx: string;
  trc20: Record<string, string>;
}

/**
 * TronGrid REST client scoped to the three calls the active monitor needs
 * (08 §3.4). Keeps the wire surface narrow so unit tests can mock
 * `globalThis.fetch` without pulling tronweb into the rule layer.
 *
 * <para>
 * Auth note: the TRON_API_KEY (TronGrid pro plan) is sent as `TRON-PRO-API-KEY`
 * header per TronGrid docs. Missing key is allowed in dev — pro rate limit
 * still applies, but the public endpoints respond.
 * </para>
 *
 * <para>
 * Resilience (WP10 — 08 §3.5 / §3.6): every request goes through
 * <see cref="fetchResilient"/>, which fails over from the primary to the
 * secondary <c>TRON_API_KEY</c> on a 429 / key-suspension (403) — the two
 * keys hold independent rate-limit pools — and applies a short, bounded
 * exponential backoff if every key is throttled or the provider returns 5xx.
 * The schedule stays well under the polling interval so a single stalled
 * request never blocks the whole monitor tick; the loop re-polls naturally.
 * </para>
 */
export interface TronGridClientOptions {
  apiKeySecondary?: string;
  maxRetries?: number;
  backoffBaseMs?: number;
  backoffCapMs?: number;
  /** Overridable so unit tests skip real timers. */
  sleepFn?: (ms: number) => Promise<void>;
}

/**
 * T171b — the TronGrid API keys a client built without explicit keys uses.
 * They come from Docker secret files (config/providerCredentials.ts) and are
 * handed over once by the entry point; until then both are empty (keyless
 * TronGrid — what tests and a fresh module see).
 */
let defaultApiKeys: { readonly primary: string; readonly secondary: string } = {
  primary: '',
  secondary: '',
};

export function configureTronApiKeys(primary: string, secondary: string): void {
  defaultApiKeys = { primary, secondary };
}

export class TronGridClient {
  private readonly apiKeySecondary: string;
  private readonly maxRetries: number;
  private readonly backoffBaseMs: number;
  private readonly backoffCapMs: number;
  private readonly sleepFn: (ms: number) => Promise<void>;
  /** Sticky key pointer — rotates on rate-limit so the next request alternates. */
  private keyIndex = 0;

  constructor(
    private readonly fullNodeUrl: string = config.tronFullNodeUrl,
    private readonly solidityUrl: string = config.tronSolidityUrl,
    private readonly apiKey: string = defaultApiKeys.primary,
    private readonly fetchFn: typeof fetch = fetch,
    options: TronGridClientOptions = {},
  ) {
    this.apiKeySecondary = options.apiKeySecondary ?? defaultApiKeys.secondary;
    this.maxRetries = options.maxRetries ?? config.tronGridMaxRetries;
    this.backoffBaseMs = options.backoffBaseMs ?? config.tronGridRetryBackoffBaseMs;
    this.backoffCapMs = options.backoffCapMs ?? config.tronGridRetryBackoffCapMs;
    this.sleepFn = options.sleepFn ?? ((ms) => new Promise((resolve) => setTimeout(resolve, ms)));
  }

  async listTrc20(options: ListTrc20Options): Promise<Trc20ListResponse> {
    const params = new URLSearchParams();
    params.set('only_confirmed', 'true');
    params.set('limit', String(options.limit ?? 20));
    if (options.contractAddress) {
      params.set('contract_address', options.contractAddress);
    }
    if (options.fingerprint) {
      params.set('fingerprint', options.fingerprint);
    }
    if (options.onlyFrom) {
      params.set('only_from', 'true');
    }
    if (typeof options.minTimestamp === 'number') {
      params.set('min_timestamp', String(options.minTimestamp));
    }
    if (options.order) {
      params.set('order_by', `block_timestamp,${options.order}`);
    }

    const url = `${this.fullNodeUrl}/v1/accounts/${encodeURIComponent(options.address)}/transactions/trc20?${params.toString()}`;
    const endpointLabel = options.contractAddress ? 'trc20.filtered' : 'trc20.unfiltered';

    const json = await this.getJson<{ data?: Trc20Record[]; meta?: { fingerprint?: string } }>(
      url,
      endpointLabel,
    );

    return {
      records: Array.isArray(json.data) ? json.data : [],
      fingerprint: json.meta?.fingerprint ?? null,
    };
  }

  /**
   * Returns the current solid (irreversible) block height. Tron finality is
   * counted against the solidity node so 20-block confirmation cannot be
   * faked by a single witness producing a reorg-able block on the full node.
   */
  async getNowSolidBlock(): Promise<number> {
    return (await this.getNowSolidBlockHeader()).number;
  }

  /**
   * T170 — the current solid block's number AND its production time (the
   * header's `timestamp`, epoch ms). The solid-block tracker publishes the
   * block's age from it: a node that stops answering, or a chain whose solid
   * head stops advancing, shows as a growing age (`tron-solid-block-stalled`).
   */
  async getNowSolidBlockHeader(): Promise<{ number: number; timestampMs: number | null }> {
    const url = `${this.solidityUrl}/walletsolidity/getnowblock`;
    const json = await this.postJson<{
      block_header?: { raw_data?: { number?: number; timestamp?: number } };
    }>(url, {}, 'walletsolidity.getnowblock');
    const block = json.block_header?.raw_data?.number;
    if (typeof block !== 'number' || !Number.isFinite(block)) {
      throw new Error('TronGrid getnowblock returned no block number');
    }
    const timestamp = json.block_header?.raw_data?.timestamp;
    return {
      number: block,
      timestampMs: typeof timestamp === 'number' && Number.isFinite(timestamp) ? timestamp : null,
    };
  }

  /**
   * Returns the TRX + TRC-20 balances at a single Tron account. Used by the
   * reconciliation job (T76 — 05 §3.3), the hot wallet monitor and the admin
   * wallet overview to compare on-chain state against the platform ledger.
   * Raw integer amounts are returned verbatim; the caller applies the token's
   * <c>decimals</c> to convert to a human-scale amount.
   *
   * <para>
   * TRX and the TRC-20 list come from the TronGrid extended-account endpoint
   * (`GET /v1/accounts/{address}`). An account TRON has never activated (it
   * never received TRX — every deposit address until it is swept) is answered
   * with `{"data": [], "success": true}` (Nile probe 2026-12-13, S18 deposit
   * holding 51.77 USDT): TRX is exactly 0 then, but that answer says NOTHING
   * about its tokens — a TRC-20 balance lives in the token contract, not in
   * the account. T172k: before it, `data: []` was read as "every token 0" and
   * reconciliation reported a phantom mismatch for every unswept deposit.
   * </para>
   *
   * <para>
   * So every contract in <paramref name="tokenContracts"/> is guaranteed a
   * value in the result: taken from the account's TRC-20 list when the list
   * carries it, otherwise read from the contract itself (`balanceOf` through
   * the read-only `triggerconstantcontract` — {@link getTrc20BalanceOf}).
   * Absence is never turned into zero. The extra reads cost one TronGrid
   * request per such token, only for addresses whose list lacks it.
   * </para>
   *
   * <para>
   * Error is not zero: an HTTP failure, a 429 past the retry budget, or an
   * answer of an unexpected shape (no `success: true`, no `data` array, a
   * non-numeric TRX balance, a non-numeric value for a requested token)
   * throws — the caller sees the failure instead of a silent 0. Malformed
   * entries for tokens nobody asked for are still ignored.
   * </para>
   */
  async getAccountBalances(
    address: string,
    tokenContracts: readonly string[] = [],
  ): Promise<AccountBalances> {
    const url = `${this.fullNodeUrl}/v1/accounts/${encodeURIComponent(address)}`;
    const json = await this.getJson<unknown>(url, 'accounts.get');

    if (!isRecord(json) || json.success !== true || !Array.isArray(json.data)) {
      throw unexpectedResponse('accounts.get', 'no success:true with a data array');
    }

    let trx = '0';
    const trc20: Record<string, string> = {};
    const requested = new Set(tokenContracts.map((contract) => canonicalAddress(contract)));

    // `data: []` — an account the chain has never activated: TRX is 0 and
    // there is no TRC-20 list (the tokens are read from their contracts below).
    const data: unknown = json.data.length > 0 ? json.data[0] : undefined;
    if (data !== undefined) {
      if (!isRecord(data)) {
        throw unexpectedResponse('accounts.get', 'data[0] is not an object');
      }
      trx = parseTrxBalance(data.balance);

      if (Array.isArray(data.trc20)) {
        for (const entry of data.trc20) {
          if (!isRecord(entry)) continue;
          for (const [contractAddress, rawValue] of Object.entries(entry)) {
            if (typeof rawValue === 'string' && UNSIGNED_INTEGER.test(rawValue)) {
              trc20[contractAddress] = rawValue;
            } else if (requested.has(canonicalAddress(contractAddress))) {
              // A token the caller reconciles came back unreadable: failing is
              // the only answer that is not a guess.
              throw unexpectedResponse(
                'accounts.get',
                `trc20 value for ${contractAddress} is not an unsigned integer string`,
              );
            }
          }
        }
      }
    }

    const listed = new Set(Object.keys(trc20).map((contract) => canonicalAddress(contract)));
    const missing = [...new Set(tokenContracts)].filter(
      (contract) => !listed.has(canonicalAddress(contract)),
    );
    // At most the platform's allow-list (USDT + USDC): parallel keeps an
    // unactivated address at two round trips instead of 1 + tokens.
    const read = await Promise.all(
      missing.map((contract) => this.getTrc20BalanceOf(contract, address)),
    );
    missing.forEach((contract, index) => {
      trc20[contract] = read[index];
    });

    return { address, trx, trc20 };
  }

  /**
   * T172k — the TRC-20 balance of <paramref name="ownerAddress"/> as the token
   * contract itself reports it: `balanceOf(address)` run through the full
   * node's read-only `POST /wallet/triggerconstantcontract`. Nothing is signed
   * or broadcast; the node executes the view call against current state.
   *
   * <para>
   * Works for an account TRON has never activated: with the queried address as
   * `owner_address` Nile answered `result.result: true` and
   * `constant_result[0]` = 51770000 for the S18 deposit (2026-12-13) — the same
   * value Tronscan shows. Without `owner_address` the node refuses
   * (`OTHER_ERROR … owner_address isn't set.`).
   * </para>
   *
   * <para>
   * Only a node that ran the call AND returned one 32-byte word is an answer.
   * A refusal (no `result.result: true` — e.g. `CONTRACT_VALIDATE_ERROR` for an
   * address that is not a contract, measured on Nile), a revert
   * (`result.message` or a non-SUCCESS `transaction.ret`) or a malformed word
   * throws {@link TronGridUnexpectedResponseError}; an HTTP failure or a 429
   * past the retry budget throws as every other call does.
   * </para>
   */
  async getTrc20BalanceOf(contractAddress: string, ownerAddress: string): Promise<string> {
    const endpointLabel = 'wallet.triggerconstantcontract.balanceof';
    const ownerHex = tronAddressToHex(ownerAddress);
    if (!ownerHex) {
      throw unexpectedResponse(endpointLabel, `unparseable address ${ownerAddress}`);
    }
    const json = await this.postJson<unknown>(
      `${this.fullNodeUrl}/wallet/triggerconstantcontract`,
      {
        owner_address: ownerAddress,
        contract_address: contractAddress,
        function_selector: 'balanceOf(address)',
        parameter: ownerHex.padStart(64, '0'),
        visible: true,
      },
      endpointLabel,
    );

    if (!isRecord(json) || !isRecord(json.result) || json.result.result !== true) {
      const message =
        isRecord(json) && isRecord(json.result) && typeof json.result.message === 'string'
          ? json.result.message
          : 'call not executed';
      throw unexpectedResponse(endpointLabel, `node refused: ${message}`);
    }
    if (typeof json.result.message === 'string' && json.result.message.length > 0) {
      throw unexpectedResponse(endpointLabel, `call failed: ${json.result.message}`);
    }
    const transaction = isRecord(json.transaction) ? json.transaction : undefined;
    const failedRet = Array.isArray(transaction?.ret)
      ? transaction.ret.find(
          (entry) =>
            isRecord(entry) &&
            typeof entry.ret === 'string' &&
            entry.ret !== '' &&
            entry.ret !== 'SUCCESS',
        )
      : undefined;
    if (failedRet !== undefined) {
      throw unexpectedResponse(endpointLabel, 'call reverted');
    }
    const word = Array.isArray(json.constant_result) ? json.constant_result[0] : undefined;
    if (
      !Array.isArray(json.constant_result) ||
      json.constant_result.length !== 1 ||
      typeof word !== 'string' ||
      !UINT256_WORD.test(word)
    ) {
      throw unexpectedResponse(endpointLabel, 'constant_result is not one 32-byte word');
    }
    return BigInt(`0x${word}`).toString();
  }

  /**
   * Looks up a transaction on the solidity node. Returns the block number
   * once the tx is included in a solid block. Pre-solid txs return undefined
   * `blockNumber` so the caller can retry on the next tick.
   */
  async getTransactionInfoById(txHash: string): Promise<TransactionInfo | null> {
    const url = `${this.solidityUrl}/walletsolidity/gettransactioninfobyid`;
    const json = await this.postJson<{
      id?: string;
      blockNumber?: number;
      receipt?: { result?: string };
    }>(url, { value: txHash }, 'walletsolidity.gettransactioninfobyid');

    if (!json || !json.id) {
      return null;
    }
    return {
      blockNumber: typeof json.blockNumber === 'number' ? json.blockNumber : undefined,
      contractRet: json.receipt?.result,
    };
  }

  /**
   * Resolve the on-chain log entries for the TRC-20 <c>Transfer</c>s that the
   * <c>contractAddress</c> contract sent to <c>toAddress</c> inside the given
   * transaction (08 §3.4 — WP10 event-index dedup). Returns each matching
   * log's canonical event index + decoded value so the monitor can assign a
   * stable, per-event identity.
   *
   * Returns null when the solidity node does not know the transaction yet: it
   * answers with an empty object, no <c>id</c> (Nile probe 2026-10-03). A
   * known transaction comes with its id and every log at once, so an empty
   * array is final — no matching log — and the caller may fall back to index
   * 0; null is not, and the caller waits (backlog
   * `EventIndexFallbackDoubleReport`).
   *
   * A failed lookup throws. It used to return an empty array as well, so the
   * monitor reported the transfer under index 0; a later poll that resolved
   * the real index (say 2) then reported the same transfer again, and the
   * backend recorded it as a second payment. Throwing aborts the poll before
   * anything is reported, and the next poll retries the lookup.
   */
  async resolveTransferEventIndices(
    txHash: string,
    contractAddress: string,
    toAddress: string,
  ): Promise<TransferLogEntry[] | null> {
    const url = `${this.solidityUrl}/walletsolidity/gettransactioninfobyid`;
    const json = await this.postJson<{ id?: string; log?: RawTransactionLog[] }>(
      url,
      { value: txHash },
      'walletsolidity.gettransactioninfobyid.logs',
    );
    if (!json || !json.id) {
      return null;
    }
    const logs = Array.isArray(json.log) ? json.log : [];
    return extractTransferLogEntries(logs, contractAddress, toAddress);
  }

  private async getJson<T>(url: string, endpointLabel: string): Promise<T> {
    return this.measure(endpointLabel, async () => {
      const response = await this.fetchResilient(
        url,
        { method: 'GET', headers: { accept: 'application/json' } },
        endpointLabel,
      );
      return (await response.json()) as T;
    });
  }

  private async postJson<T>(url: string, body: unknown, endpointLabel: string): Promise<T> {
    return this.measure(endpointLabel, async () => {
      const response = await this.fetchResilient(
        url,
        {
          method: 'POST',
          headers: { accept: 'application/json', 'content-type': 'application/json' },
          body: JSON.stringify(body),
        },
        endpointLabel,
      );
      return (await response.json()) as T;
    });
  }

  /** Active key set — primary then secondary; `[undefined]` when none configured (dev). */
  private apiKeys(): (string | undefined)[] {
    const keys = [this.apiKey, this.apiKeySecondary].filter(
      (k): k is string => typeof k === 'string' && k.length > 0,
    );
    return keys.length > 0 ? keys : [undefined];
  }

  private backoffMs(attempt: number): number {
    return Math.min(this.backoffBaseMs * 2 ** (attempt - 1), this.backoffCapMs);
  }

  private static async drainBody(response: Response): Promise<void> {
    await response.text().catch(() => '');
  }

  /**
   * Issue an HTTP request with 429/key-suspension failover and bounded retry
   * (08 §3.5 / §3.6 — WP10). On the first throttle the request immediately
   * retries with the *other* API key (separate pool); once every key is
   * throttled it applies a short exponential backoff up to <c>maxRetries</c>
   * times, then throws <see cref="TronGridRateLimitError"/> so the monitor
   * re-polls on the next tick. 5xx errors retry on the same key (the provider,
   * not the key, is degraded). Other 4xx errors are non-retryable.
   */
  private async fetchResilient(
    url: string,
    init: RequestInit,
    endpointLabel: string,
  ): Promise<Response> {
    const keys = this.apiKeys();
    const baseHeaders = (init.headers ?? {}) as Record<string, string>;
    let keysTriedThisThrottle = 0;
    let backoffAttempts = 0;

    for (;;) {
      const apiKey = keys[this.keyIndex % keys.length];
      const headers: Record<string, string> = { ...baseHeaders };
      if (apiKey) {
        headers['TRON-PRO-API-KEY'] = apiKey;
      }

      let response: Response;
      try {
        response = await this.fetchFn(url, { ...init, headers });
      } catch (err) {
        // T170 — a request that never got an answer (DNS, connection refused,
        // TLS, reset) is a provider failure too. Before T170 only HTTP
        // statuses were counted, so an unreachable TronGrid left
        // tron-api-errors-high at zero. Not retried here: the caller re-polls.
        tronApiErrorsTotal.inc({ endpoint: endpointLabel, error_type: 'network' });
        throw err;
      }
      if (response.ok) {
        return response;
      }

      const status = response.status;
      tronApiErrorsTotal.inc({ endpoint: endpointLabel, error_type: `http_${status}` });

      // 429 (rate limit) / 403 (key suspension) → fail over to the other key,
      // then short bounded backoff once every key is throttled.
      if (status === 429 || status === 403) {
        keysTriedThisThrottle += 1;
        await TronGridClient.drainBody(response);

        if (keys.length > 1 && keysTriedThisThrottle < keys.length) {
          this.keyIndex += 1; // immediate failover, no sleep (separate pool)
          tronApiErrorsTotal.inc({ endpoint: endpointLabel, error_type: 'key_failover' });
          continue;
        }

        this.keyIndex += 1; // rotate so the next request starts on the other key
        backoffAttempts += 1;
        if (backoffAttempts <= this.maxRetries) {
          logger.warn(
            { url, status, backoffAttempts, endpoint: endpointLabel },
            'TronGrid rate-limited on every key — backing off',
          );
          await this.sleepFn(this.backoffMs(backoffAttempts));
          keysTriedThisThrottle = 0; // allow failover again after the backoff
          continue;
        }
        throw new TronGridRateLimitError(status, response.statusText);
      }

      // 5xx provider error → retry the same key with bounded backoff.
      if (status >= 500 && status <= 599) {
        await TronGridClient.drainBody(response);
        backoffAttempts += 1;
        if (backoffAttempts <= this.maxRetries) {
          logger.warn(
            { url, status, backoffAttempts, endpoint: endpointLabel },
            'TronGrid 5xx — backing off',
          );
          await this.sleepFn(this.backoffMs(backoffAttempts));
          continue;
        }
        throw new TronGridHttpError(status, response.statusText);
      }

      // Other 4xx — non-retryable.
      const bodyText = await response.text().catch(() => '');
      logger.warn(
        { url, status, body: bodyText.slice(0, 256) },
        'TronGrid request failed (non-retryable)',
      );
      throw new TronGridHttpError(status, response.statusText);
    }
  }

  private async measure<T>(endpointLabel: string, fn: () => Promise<T>): Promise<T> {
    // Start the timer with only the endpoint label and resolve `status` at end
    // time (prom-client merges the end labels), so both the success and the
    // failure path record the real elapsed duration. The former code abandoned
    // the started 'ok' timer on error and logged a fresh ~0 ms 'error'
    // observation, skewing the error-duration histogram toward zero.
    const stop = tronApiRequestDuration.startTimer({ endpoint: endpointLabel });
    try {
      const value = await fn();
      stop({ status: 'ok' });
      return value;
    } catch (err) {
      stop({ status: 'error' });
      throw err;
    }
  }
}

export class TronGridHttpError extends Error {
  constructor(
    public readonly status: number,
    public readonly statusText: string,
  ) {
    super(`TronGrid HTTP ${status} ${statusText}`);
    this.name = 'TronGridHttpError';
  }
}

/**
 * T172k — TronGrid answered 200 but not with the shape the call needs (a
 * balance read without `success: true` and a `data` array, a non-numeric
 * amount, a `balanceOf` call the node refused or reverted). Thrown instead of
 * reading the answer as zero: a balance nobody could read is a failure the
 * caller must see, not an empty account.
 */
export class TronGridUnexpectedResponseError extends Error {
  constructor(
    public readonly endpoint: string,
    detail: string,
  ) {
    super(`TronGrid ${endpoint} unexpected response: ${detail}`);
    this.name = 'TronGridUnexpectedResponseError';
  }
}

/**
 * T172k doğrulama B4 — every {@link TronGridUnexpectedResponseError} is thrown
 * through here so it lands in `skinora_blockchain_tron_api_errors_total`
 * (`error_type="unexpected_response"`) and `tron-api-errors-high` sees it: the
 * answer was HTTP 200, so neither `http_<code>` nor the duration metric's
 * error status counted it. Not counted twice: an HTTP failure throws
 * {@link TronGridHttpError} from `fetchResilient`, never this error.
 */
function unexpectedResponse(endpoint: string, detail: string): TronGridUnexpectedResponseError {
  tronApiErrorsTotal.inc({ endpoint, error_type: 'unexpected_response' });
  return new TronGridUnexpectedResponseError(endpoint, detail);
}

/**
 * Thrown when every TronGrid API key is rate-limited (429) / suspended (403)
 * and the bounded retry budget is exhausted (08 §3.5 / §3.6 — WP10). Subtype
 * of <see cref="TronGridHttpError"/> so existing `instanceof` checks still
 * match; the monitor treats it as a transient failure and re-polls next tick.
 */
export class TronGridRateLimitError extends TronGridHttpError {
  constructor(status: number, statusText: string) {
    super(status, statusText);
    this.name = 'TronGridRateLimitError';
  }
}
