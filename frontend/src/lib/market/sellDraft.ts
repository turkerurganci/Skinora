/**
 * T210 — what the seller chose and typed on S27, so that a reload, a sign-in
 * that ran out or a trip to the profile does not lose it (04 §7.12).
 *
 * `sessionStorage`: it belongs to this tab and ends with it. Item numbers,
 * prices and network names only; no payout address. Another account in the same
 * tab never gets it.
 */
export interface SellDraft {
  userId: string;
  step: "choose" | "price";
  /** In the order they were chosen. */
  items: { assetId: string; price: string }[];
  /** Null: not touched, every usable network counts. */
  networks: string[] | null;
}

export const SELL_DRAFT_STORAGE_KEY = "sk_market_sell_draft";

export const emptyDraft = (userId: string): SellDraft => ({
  userId,
  step: "choose",
  items: [],
  networks: null,
});

export function readSellDraft(userId: string): SellDraft {
  try {
    const stored: unknown = JSON.parse(
      window.sessionStorage.getItem(SELL_DRAFT_STORAGE_KEY) ?? "null",
    );
    if (isDraft(stored) && stored.userId === userId) return stored;
  } catch {
    // Starting again is always possible.
  }
  return emptyDraft(userId);
}

export function writeSellDraft(draft: SellDraft): void {
  try {
    if (draft.items.length === 0 && draft.networks === null)
      window.sessionStorage.removeItem(SELL_DRAFT_STORAGE_KEY);
    else window.sessionStorage.setItem(SELL_DRAFT_STORAGE_KEY, JSON.stringify(draft));
  } catch {
    // The page goes on from memory.
  }
}

/** The account signs out. */
export function forgetSellDraft(): void {
  try {
    window.sessionStorage.removeItem(SELL_DRAFT_STORAGE_KEY);
  } catch {
    // Nothing was stored either.
  }
}

function isDraft(value: unknown): value is SellDraft {
  if (typeof value !== "object" || value === null) return false;
  const d = value as Record<string, unknown>;
  return (
    typeof d.userId === "string" &&
    (d.step === "choose" || d.step === "price") &&
    Array.isArray(d.items) &&
    d.items.every(
      (item: unknown) =>
        typeof item === "object" &&
        item !== null &&
        /^\d{1,20}$/.test(String((item as Record<string, unknown>).assetId)) &&
        typeof (item as Record<string, unknown>).price === "string",
    ) &&
    (d.networks === null ||
      (Array.isArray(d.networks) && d.networks.every((n) => typeof n === "string")))
  );
}
