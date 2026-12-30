/**
 * T208 — marketplace numbers read the same in every language (04 §10.3, §11.9):
 * comma between thousands, dot before the decimals. The amount arrives as text
 * and stays text; no floating point touches it.
 */
export function formatMarketAmount(amount: string): string {
  const match = /^(-?)(\d+)(\.\d+)?$/.exec(amount);
  if (!match) return amount;
  const [, sign, whole, decimals = ""] = match;
  return `${sign}${whole.replace(/\B(?=(\d{3})+$)/g, ",")}${decimals}`;
}

export function formatMarketPrice(amount: string): string {
  return `${formatMarketAmount(amount)} USDT`;
}

/** Four digits on screen, cut rather than rounded: 0.06999 must not read 0.0700. */
export function formatWear(wear: number): string {
  const digits = wear.toFixed(12);
  return digits.slice(0, digits.indexOf(".") + 5);
}
