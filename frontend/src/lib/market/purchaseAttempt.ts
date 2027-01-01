import type { OrderTerms } from "./refusal";

/**
 * T210 (⚠ PARA) — one agreement, one `clientRequestId` (04 §7.13, 07 MK19).
 *
 * An attempt is what the buyer agreed to: this account, listing, network, price
 * and total. As long as those are the same, every press sends the same id: a
 * double press, a retry, a reload, the back button, a second tab. The backend
 * answers a known id with the order that is already there. Changing any of them
 * is a new agreement and gets a new id.
 *
 * In `localStorage`, because a second tab must find it. No address, trade link
 * or name is written: only ids and amounts.
 */
export interface PurchaseAttempt {
  id: string;
  userId: string;
  listingId: string;
  network: string;
  price: string;
  total: string;
  /**
   * `sent`: no usable answer yet; the order may exist.
   * `busy`: refused with MARKET_BUSY, which also covers a lost commit (07 §13.7).
   * `refused`: the backend said there is no order.
   * `placed`: the order is there.
   */
  state: "new" | "sent" | "busy" | "refused" | "placed";
  orderId: string | null;
  at: number;
}

export const ATTEMPTS_STORAGE_KEY = "sk_market_attempts";
/** The seller has 30 minutes; after a day nobody waits for the answer. */
const KEEP_MS = 24 * 60 * 60 * 1000;

/** Where storage is refused (private windows), one page still keeps its ids. */
let memory: PurchaseAttempt[] = [];
let isStored = true;

function isAttempt(value: unknown): value is PurchaseAttempt {
  if (typeof value !== "object" || value === null) return false;
  const a = value as Record<string, unknown>;
  return (
    ["id", "userId", "listingId", "network", "price", "total"].every(
      (key) => typeof a[key] === "string",
    ) &&
    ["new", "sent", "busy", "refused", "placed"].includes(a.state as string) &&
    (a.orderId === null || typeof a.orderId === "string") &&
    typeof a.at === "number"
  );
}

function read(): PurchaseAttempt[] {
  let all = memory;
  if (isStored) {
    try {
      const raw = window.localStorage.getItem(ATTEMPTS_STORAGE_KEY);
      const stored: unknown = raw === null ? [] : JSON.parse(raw);
      all = Array.isArray(stored) ? stored.filter(isAttempt) : [];
    } catch {
      // Unreadable: what this page remembers is all there is.
    }
  }
  return all.filter((a) => Date.now() - a.at < KEEP_MS);
}

function write(all: PurchaseAttempt[]): void {
  memory = all;
  try {
    window.localStorage.setItem(ATTEMPTS_STORAGE_KEY, JSON.stringify(all));
    isStored = true;
  } catch {
    isStored = false;
  }
}

function newId(): string {
  if (typeof crypto.randomUUID === "function") return crypto.randomUUID();
  // Not a secure context (plain http on a local network).
  const bytes = crypto.getRandomValues(new Uint8Array(16));
  bytes[6] = (bytes[6] & 0x0f) | 0x40;
  bytes[8] = (bytes[8] & 0x3f) | 0x80;
  const hex = [...bytes].map((b) => b.toString(16).padStart(2, "0")).join("");
  return [8, 12, 16, 20].reduceRight((id, at) => `${id.slice(0, at)}-${id.slice(at)}`, hex);
}

export function attemptFor(
  userId: string,
  listingId: string,
  network: string,
  terms: Pick<OrderTerms, "price" | "totalAmount">,
): PurchaseAttempt {
  const all = read();
  const known = all.find(
    (a) =>
      a.userId === userId &&
      a.listingId === listingId &&
      a.network === network &&
      a.price === terms.price &&
      a.total === terms.totalAmount,
  );
  if (known) return known;
  const attempt: PurchaseAttempt = {
    id: newId(),
    userId,
    listingId,
    network,
    price: terms.price,
    total: terms.totalAmount,
    state: "new",
    orderId: null,
    at: Date.now(),
  };
  write([...all, attempt]);
  return attempt;
}

export function markAttempt(
  attempt: PurchaseAttempt,
  state: PurchaseAttempt["state"],
  orderId: string | null = null,
): PurchaseAttempt {
  const marked = { ...attempt, state, orderId, at: Date.now() };
  write([...read().filter((a) => a.id !== attempt.id), marked]);
  return marked;
}

export function forgetAttempt(id: string): void {
  write(read().filter((a) => a.id !== id));
}

/** The newest first. */
export function attemptsOn(userId: string, listingId: string): PurchaseAttempt[] {
  return read()
    .filter((a) => a.userId === userId && a.listingId === listingId)
    .sort((a, b) => b.at - a.at);
}

/** The attempt with exactly these amounts, if there was one; nothing is written. */
export function knownAttempt(
  userId: string,
  listingId: string,
  network: string,
  terms: Pick<OrderTerms, "price" | "totalAmount">,
): PurchaseAttempt | null {
  return (
    attemptsOn(userId, listingId).find(
      (a) => a.network === network && a.price === terms.price && a.total === terms.totalAmount,
    ) ?? null
  );
}

const NETWORK_STORAGE_KEY = "sk_market_network";

/** The network ticked on this listing, so that a reload or a new sign-in keeps it. */
export function rememberNetwork(listingId: string, network: string): void {
  try {
    window.sessionStorage.setItem(NETWORK_STORAGE_KEY, `${listingId} ${network}`);
  } catch {
    // It is asked again.
  }
}

export function rememberedNetwork(listingId: string): string | null {
  try {
    const stored = window.sessionStorage.getItem(NETWORK_STORAGE_KEY) ?? "";
    const [listing, network] = stored.split(" ");
    return listing === listingId && network ? network : null;
  } catch {
    return null;
  }
}

/** Its answer never came, or came without saying whether there is an order. */
export function mayHaveAnOrder(attempt: PurchaseAttempt): boolean {
  return attempt.state === "sent" || attempt.state === "busy";
}

/**
 * The listing can be bought, by an answer asked for at `askedAt`. An order placed
 * before that has therefore ended, and buying again is a new agreement: with the
 * old id the backend would only show the ended order.
 */
export function forgetEndedOrders(userId: string, listingId: string, askedAt: number): void {
  const ended = attemptsOn(userId, listingId).filter((a) => a.state === "placed" && a.at < askedAt);
  if (ended.length > 0) write(read().filter((a) => !ended.some((e) => e.id === a.id)));
}
