import { logger } from '../logger.js';
import { sameAddress } from '../address/canonicalAddress.js';
import { SidecarError, TransferDeferredError } from '../errors/SidecarError.js';
import { WalletManager } from '../wallet/WalletManager.js';
import {
  TronTransferClient,
  SendTransferResult,
  TransactionStatusResult,
} from '../tron/TronTransferClient.js';
import {
  EnergyDelegationService,
  DelegationMode,
  DelegationOutcome,
} from '../wallet/EnergyDelegationService.js';
import { TransferGuard } from './TransferGuard.js';
import type { TrxPriceService } from '../fee/TrxPriceService.js';

export type TokenSymbol = 'USDT' | 'USDC';

export interface PayoutRequest {
  /** Logical id from the .NET backend `BlockchainTransaction.Id`. */
  blockchainTransactionId: string;
  toAddress: string;
  /** Decimal string with up to 6 fraction digits — e.g. "100.5". */
  amount: string;
  token: TokenSymbol;
  correlationId: string;
  /** T179 — the hot wallet the backend recorded as the row's sender; absent = not checked. */
  expectedFromAddress?: string;
  /** T220 — what the backend's row is, for the log only; absent = a seller payout. */
  transferType?: 'BUYER_REFUND';
}

export interface ColdWalletTransferRequest {
  /** Logical id from the .NET backend's <c>ColdWalletTransfer</c> pre-allocation
   * — used in logs and correlation only; nothing is persisted on the sidecar
   * (the backend owns the ledger row, T77 — 05 §3.3, 06 §3.22). */
  coldTransferId: string;
  /** Destination cold wallet address the backend recorded on its ledger row.
   * It is checked against this sidecar's own <c>COLD_WALLET_ADDRESS</c> and
   * a mismatch is refused — the caller cannot choose where consolidation
   * lands (owner decision 2026-09-16). */
  toColdAddress: string;
  amount: string;
  token: TokenSymbol;
  correlationId: string;
}

export interface SweepRequest {
  blockchainTransactionId: string;
  /** Derivation index from `PaymentAddress.HdWalletIndex`. */
  depositIndex: number;
  /** Expected deposit address (sanity check against derive result). */
  depositAddress: string;
  toHotWalletAddress: string;
  amount: string;
  token: TokenSymbol;
  correlationId: string;
}

export interface TokenContractMap {
  USDT: string;
  USDC: string;
}

export interface TransferServiceDeps {
  walletManager: WalletManager;
  client: TronTransferClient;
  tokenContracts: TokenContractMap;
  hotWalletAddress: string;
  hotWalletPrivateKey: string;
  /** Token decimals — 6 for USDT and USDC per 08 §3.3 (mainnet + testnet). */
  tokenDecimals?: number;
  /** Destination pinning + amount limits (05 §3.3). Required: the signer must
   * never be constructible without the guards that let it refuse. */
  guard: TransferGuard;
  /** Energy delegation orchestrator (T74). Optional so unit tests that focus
   * on payout (hot-wallet-sourced, no delegation needed) can omit it. Sweep
   * requires it — calling <c>sweep()</c> without one throws
   * <c>DELEGATION_NOT_WIRED</c>. */
  energyDelegation?: EnergyDelegationService;
  /**
   * T160c düzeltme turu (F1) — the TRX/USDT price the status read reports
   * (`nativePriceUsdt`), so the backend values a transfer's platform spend at
   * the price when it confirms it. The same instance the fee estimate uses
   * (index.ts). Absent → no price is reported.
   */
  priceService?: Pick<TrxPriceService, 'getPrice'>;
}

/** T160c düzeltme turu — the status read never waits on the price feed longer than this. */
const STATUS_PRICE_BUDGET_MS = 5_000;

/**
 * GET /api/transfer/status — the chain's answer plus, T160c düzeltme turu,
 * `nativePriceUsdt`: TRX/USDT at this read (6 decimals) once the transaction is
 * in a block; null while it is not, or when no price answered in time.
 */
export interface TransferStatusWithPrice extends TransactionStatusResult {
  nativePriceUsdt: string | null;
}

export interface SweepResult extends SendTransferResult {
  /** Resource path used (08 §3.3 audit field): <c>delegated</c> (stake covered
   * the Energy), <c>burn</c> (TRX sent for this transfer), <c>no-energy</c>
   * (the deposit already held the Energy) or <c>fallback</c> (plan unavailable,
   * fixed TRX). */
  delegationMode: DelegationMode;
  delegationAmountSun: number;
  fallbackAmountSun: number;
  /**
   * T160c düzeltme turu (F1) — SUN this call cost the hot wallet: the TRX it
   * sent the deposit (activation, burn / Bandwidth top-up, fallback) plus the
   * fee each of those sends burned. The deposit's own transfer burns out of
   * that TRX (its receipt fee is not on top); what it does not burn stays on
   * the deposit, never collected. The backend's accounting reads this.
   */
  platformSpendSun: number;
}

/**
 * Outbound transfer primitives owned by the blockchain sidecar (08 §3.1, §3.3).
 *
 * <para>
 * Two flows live here:
 * <list type="bullet">
 *   <item><c>payout</c> — hot wallet → seller (SELLER_PAYOUT row), or → buyer
 *     for a refund after the sweep (T220, BUYER_REFUND row).
 *     Signing key: the <c>tron_hot_wallet_private_key</c> Docker secret file.</item>
 *   <item><c>coldWalletTransfer</c> — hot wallet → cold wallet (admin-driven
 *     operational consolidation, T77 — 05 §3.3 hot wallet limit alert flow).
 *     Same signing key as payout; mechanically a TRC-20 transfer from the
 *     hot wallet to an admin-supplied cold address. Distinct from
 *     <c>payout</c> only at the logging / metrics layer so the admin
 *     dashboards can separate operational ledger movement from
 *     customer-facing payouts.</item>
 *   <item><c>sweep</c> — deposit address → hot wallet
 *     (operational consolidation, 05 §3.3 sweep mechanism).
 *     Signing key: derived from the <c>tron_hd_mnemonic</c> secret at index N,
 *     produced fresh per call and dropped immediately after broadcast.</item>
 * </list>
 * </para>
 *
 * <para>
 * Retry / dispatcher cadence is owned by the .NET backend's
 * <c>OutgoingTransferDispatchJob</c> (08 §3.3 — "retry 3 deneme: 1dk, 5dk,
 * 15dk"). This class only performs single broadcasts and bubbles transient
 * vs. permanent errors via <see cref="SidecarError.retryable"/>.
 * </para>
 */
export class TransferService {
  private readonly wallet: WalletManager;
  private readonly client: TronTransferClient;
  private readonly tokens: TokenContractMap;
  private readonly hotWalletAddress: string;
  private readonly hotWalletPrivateKey: string;
  private readonly decimalsPower: bigint;
  private readonly energyDelegation?: EnergyDelegationService;
  private readonly priceService?: Pick<TrxPriceService, 'getPrice'>;
  private readonly guard: TransferGuard;

  constructor(deps: TransferServiceDeps) {
    this.wallet = deps.walletManager;
    this.client = deps.client;
    this.tokens = deps.tokenContracts;
    this.hotWalletAddress = deps.hotWalletAddress;
    this.hotWalletPrivateKey = deps.hotWalletPrivateKey;
    this.decimalsPower = 10n ** BigInt(deps.tokenDecimals ?? 6);
    this.energyDelegation = deps.energyDelegation;
    this.priceService = deps.priceService;
    this.guard = deps.guard;
  }

  async payout(request: PayoutRequest): Promise<SendTransferResult> {
    if (!this.hotWalletAddress || !this.hotWalletPrivateKey) {
      throw new SidecarError(
        'Hot wallet credentials are not configured (HOT_WALLET_ADDRESS + the tron_hot_wallet_private_key secret file).',
        'HOT_WALLET_NOT_CONFIGURED',
        false,
      );
    }
    // T179 (⚠ PARA) — the backend committed this sender with the row. Signed by
    // another account, the transfer would later be looked for where it is not.
    if (
      request.expectedFromAddress !== undefined &&
      request.expectedFromAddress !== this.hotWalletAddress
    ) {
      throw new TransferDeferredError(
        `The backend expects hot wallet ${request.expectedFromAddress}, this service signs with ${this.hotWalletAddress} — nothing signed; restart both with the same address (DEPLOY_RUNBOOK "Adres değiştirme yordamı").`,
        'HOT_WALLET_MISMATCH',
      );
    }
    const contract = this.resolveContract(request.token);
    const amountUnits = TransferService.toRawUnits(request.amount, this.decimalsPower);

    // The recipient cannot be pinned — it is the seller's or buyer's own. Both
    // limits therefore guard this path: the single-transfer ceiling catches a
    // miscomputed amount, the 24-hour ceiling caps what a compromised caller
    // can drain in many small steps (05 §3.3 "Transfer limitleri").
    this.guard.assertSingleTransferLimit(BigInt(amountUnits));
    await this.guard.assertHotWalletDailyLimit(BigInt(amountUnits));

    logger.info(
      {
        blockchainTransactionId: request.blockchainTransactionId,
        correlationId: request.correlationId,
        token: request.token,
        amount: request.amount,
        toAddress: request.toAddress,
      },
      `Broadcasting ${request.transferType ?? 'SELLER_PAYOUT'}`,
    );

    const result = await this.client.sendTransfer({
      fromAddress: this.hotWalletAddress,
      privateKey: this.hotWalletPrivateKey,
      contractAddress: contract,
      toAddress: request.toAddress,
      amountUnits,
    });
    // Chain history lags a broadcast by a block or two; record it so a burst
    // inside one window cannot each read a stale total and all pass.
    this.guard.recordHotWalletOutflow(result.txHash, BigInt(amountUnits));
    return result;
  }

  async coldWalletTransfer(request: ColdWalletTransferRequest): Promise<SendTransferResult> {
    if (!this.hotWalletAddress || !this.hotWalletPrivateKey) {
      throw new SidecarError(
        'Hot wallet credentials are not configured (HOT_WALLET_ADDRESS + the tron_hot_wallet_private_key secret file).',
        'HOT_WALLET_NOT_CONFIGURED',
        false,
      );
    }
    // Pinned destination: consolidation may only credit this sidecar's own
    // cold wallet, so neither an admin-editable setting nor a tampered backend
    // can point it elsewhere. Exempt from the amount limits for the same
    // reason — the money cannot leave the platform this way.
    this.guard.assertColdDestination(request.toColdAddress);
    const contract = this.resolveContract(request.token);
    const amountUnits = TransferService.toRawUnits(request.amount, this.decimalsPower);

    logger.info(
      {
        coldTransferId: request.coldTransferId,
        correlationId: request.correlationId,
        token: request.token,
        amount: request.amount,
        toColdAddress: request.toColdAddress,
      },
      'Broadcasting COLD_WALLET_TRANSFER (hot -> cold)',
    );

    return this.client.sendTransfer({
      fromAddress: this.hotWalletAddress,
      privateKey: this.hotWalletPrivateKey,
      contractAddress: contract,
      toAddress: request.toColdAddress,
      amountUnits,
    });
  }

  async sweep(request: SweepRequest): Promise<SweepResult> {
    if (!this.hotWalletAddress) {
      throw new SidecarError(
        'Hot wallet address is not configured.',
        'HOT_WALLET_NOT_CONFIGURED',
        false,
      );
    }
    if (!this.energyDelegation) {
      throw new SidecarError(
        'Energy delegation service is not wired — sweep requires delegateresource/undelegateresource (08 §3.3).',
        'DELEGATION_NOT_WIRED',
        false,
      );
    }
    // Pinned destination: a sweep may only credit this sidecar's own hot
    // wallet (05 §3.3). The request still carries the address the backend
    // recorded on the ledger row, so drift fails here instead of redirecting.
    this.guard.assertSweepDestination(request.toHotWalletAddress);
    const signer = this.wallet.deriveSigner(request.depositIndex);
    if (!sameAddress(signer.address, request.depositAddress)) {
      throw new SidecarError(
        `Derived address ${signer.address} does not match expected deposit address ${request.depositAddress}.`,
        'DEPOSIT_ADDRESS_MISMATCH',
        false,
      );
    }
    const contract = this.resolveContract(request.token);
    const amountUnits = TransferService.toRawUnits(request.amount, this.decimalsPower);

    logger.info(
      {
        blockchainTransactionId: request.blockchainTransactionId,
        correlationId: request.correlationId,
        depositAddress: request.depositAddress,
        toHotWalletAddress: request.toHotWalletAddress,
        token: request.token,
        amount: request.amount,
      },
      'Broadcasting SWEEP (deposit -> hot wallet) with Energy delegation',
    );

    const outcome: DelegationOutcome<SendTransferResult> =
      await this.energyDelegation.withDelegation(
        {
          depositAddress: request.depositAddress,
          contractAddress: contract,
          toAddress: request.toHotWalletAddress,
          amountUnits,
        },
        () =>
          this.client.sendTransfer({
            fromAddress: signer.address,
            privateKey: signer.privateKey,
            contractAddress: contract,
            toAddress: request.toHotWalletAddress,
            amountUnits,
          }),
        {
          blockchainTransactionId: request.blockchainTransactionId,
          correlationId: request.correlationId,
        },
      );

    return {
      txHash: outcome.action.txHash,
      delegationMode: outcome.mode,
      delegationAmountSun: outcome.delegationAmountSun,
      fallbackAmountSun: outcome.fallbackAmountSun,
      platformSpendSun: outcome.platformSpendSun,
    };
  }

  async getStatus(txHash: string): Promise<TransferStatusWithPrice> {
    const status = await this.client.getTransactionStatus(txHash);
    const nativePriceUsdt = status.confirmations >= 0 ? await this.statusPriceUsdt() : null;
    return { ...status, nativePriceUsdt };
  }

  /** Measurement only: a price feed that fails or hangs never fails the status read. */
  private async statusPriceUsdt(): Promise<string | null> {
    if (!this.priceService) return null;
    let timer: ReturnType<typeof setTimeout> | undefined;
    try {
      const quote = await Promise.race([
        this.priceService.getPrice(),
        new Promise<null>((resolve) => {
          timer = setTimeout(() => resolve(null), STATUS_PRICE_BUDGET_MS);
        }),
      ]);
      return quote && Number.isFinite(quote.priceUsdt) && quote.priceUsdt > 0
        ? quote.priceUsdt.toFixed(6)
        : null;
    } catch {
      return null;
    } finally {
      if (timer !== undefined) clearTimeout(timer);
    }
  }

  resolveContract(token: TokenSymbol): string {
    const address = this.tokens[token];
    if (!address) {
      throw new SidecarError(
        `Token contract address for ${token} is not configured.`,
        'TOKEN_CONTRACT_NOT_CONFIGURED',
        false,
      );
    }
    return address;
  }

  /**
   * Convert a decimal amount string (e.g. "100.5") to raw uint256 units the
   * smart contract expects ("100500000" for 6 decimals). Avoids
   * <c>parseFloat</c> entirely — bigint arithmetic keeps precision intact
   * even at very large amounts (09 §14.3 financial math invariants).
   */
  static toRawUnits(amount: string, decimalsPower: bigint): string {
    if (!/^\d+(?:\.\d+)?$/.test(amount)) {
      throw new SidecarError(
        `Invalid amount string "${amount}" — expected positive decimal.`,
        'INVALID_TRANSFER_AMOUNT',
        false,
      );
    }
    const [whole, fraction = ''] = amount.split('.');
    const decimals = decimalsPower.toString().length - 1;
    if (fraction.length > decimals) {
      throw new SidecarError(
        `Amount "${amount}" exceeds ${decimals} fractional digits.`,
        'INVALID_TRANSFER_AMOUNT',
        false,
      );
    }
    const padded = fraction.padEnd(decimals, '0');
    const wholeBig = BigInt(whole) * decimalsPower;
    const fractionBig = BigInt(padded || '0');
    return (wholeBig + fractionBig).toString();
  }
}
