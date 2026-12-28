/**
 * Alchemy's compute units (CU) per JSON-RPC method — the unit its monthly
 * quota is counted in (08 §3.7.1, §11.6). Values from the provider's public
 * price list (docs "Compute Unit Costs", read 2026-12-28; the first four were
 * recorded in T142_REPORT §1.4 and are unchanged).
 *
 * <para>
 * The one table both the pacer ({@link ../reconcile/RatePacer.js}) and the
 * quota counter (`skinora_ethereum_rpc_compute_units_total`, T180) read. The
 * RPC client only accepts methods listed here, so a new call cannot reach the
 * provider without a cost. `eth_chainId` is free; it is listed so that it is
 * a known 0, not a forgotten one.
 * </para>
 */
export const CU_COST = {
  eth_chainId: 0,
  eth_getLogs: 60,
  eth_call: 26,
  eth_getBalance: 20,
  eth_getBlockByNumber: 20,
  eth_estimateGas: 20,
  eth_feeHistory: 10,
  eth_getTransactionCount: 20,
  eth_getTransactionReceipt: 20,
  eth_sendRawTransaction: 40,
} as const;

export type RpcMethod = keyof typeof CU_COST;

export const RPC_METHODS = Object.keys(CU_COST) as readonly RpcMethod[];
