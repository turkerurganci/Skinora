/**
 * T172s — when a visit starts, goes on and ends, as seen by the browser.
 *
 * A visit lives as long as a Skinora tab is open: reloads, a second tab and the
 * round trip to Steam do not split it. It ends when the last tab closes and
 * nobody returns within two minutes, on sign-out, or when an open tab is left
 * alone for thirty minutes.
 *
 * Nothing here sends anything: the class only answers "which visit is this?"
 * from the shared browser storage and an injected clock. When storage is
 * blocked it keeps working from memory.
 */
export const VISIT_KEY = "skinora.visit";
export const TABS_KEY = "skinora.visit.tabs";
export const TAB_ID_KEY = "skinora.tab";

const SECOND = 1000;
const MINUTE = 60 * SECOND;

export const CLOSED_GRACE_MS = 2 * MINUTE;
export const STEAM_GRACE_MS = 15 * MINUTE;
export const IDLE_MS = 30 * MINUTE;
/** A visible tab signs every 15 s; two silent minutes mean it is gone. */
const SIGNAL_LOST_MS = 2 * MINUTE;
/** The Steam mark belongs to this page exit, not to one an hour later. */
const STEAM_EXIT_WINDOW_MS = MINUTE;
/** A tab entry this fresh at start-up belongs to another, duplicated tab. */
const DUPLICATE_TAB_MS = 20 * SECOND;

export type KeyValueStore = Pick<Storage, "getItem" | "setItem" | "removeItem">;

export interface VisitRecord {
  id: string;
  aliveAt: number;
  closedAt: number | null;
  leftToSteamAt: number | null;
  /** Only to notice that another account signed in; the server ignores it. */
  userId: string | null;
  /** Last click, key, scroll or touch in any tab. */
  touchedAt: number;
}

interface TabEntry {
  at: number;
  hidden: boolean;
}

export interface EnsuredVisit {
  id: string;
  isNew: boolean;
  /** New because an open tab had been left alone, not because the site opened. */
  returnedToOpenTab: boolean;
}

/** Storage that falls back to memory when the browser refuses access. */
export function safeStore(resolve: () => Storage): KeyValueStore {
  const memory = new Map<string, string>();
  let blocked = false;
  const attempt = <T>(run: (s: Storage) => T, fallback: () => T): T => {
    if (!blocked) {
      try {
        return run(resolve());
      } catch {
        blocked = true;
      }
    }
    return fallback();
  };
  return {
    getItem: (key) =>
      attempt(
        (s) => s.getItem(key),
        () => memory.get(key) ?? null,
      ),
    setItem: (key, value) => {
      memory.set(key, value);
      attempt(
        (s) => s.setItem(key, value),
        () => undefined,
      );
    },
    removeItem: (key) => {
      memory.delete(key);
      attempt(
        (s) => s.removeItem(key),
        () => undefined,
      );
    },
  };
}

function readJson<T>(store: KeyValueStore, key: string): T | null {
  try {
    const raw = store.getItem(key);
    const value: unknown = raw ? JSON.parse(raw) : null;
    return value && typeof value === "object" ? (value as T) : null;
  } catch {
    return null;
  }
}

export class VisitSession {
  private tabId: string;
  private hidden = false;
  /** This tab is known to be open, whatever the shared signal says. */
  private attachedTo: string | null = null;

  constructor(
    private readonly shared: KeyValueStore,
    private readonly tab: KeyValueStore,
    private readonly now: () => number,
    private readonly newId: () => string,
  ) {
    const known = tab.getItem(TAB_ID_KEY);
    const entry = known ? this.tabs()[known] : undefined;
    // Duplicating a tab copies its sessionStorage; two tabs with one id would
    // make closing either of them look like closing the last one.
    const duplicated = entry !== undefined && now() - entry.at < DUPLICATE_TAB_MS;
    this.tabId = known && !duplicated ? known : newId();
    tab.setItem(TAB_ID_KEY, this.tabId);
  }

  current(): VisitRecord | null {
    const record = readJson<VisitRecord>(this.shared, VISIT_KEY);
    return record && typeof record.id === "string" ? record : null;
  }

  /** The visit this movement belongs to; starts one when none is alive. */
  ensure(userId: string | null): EnsuredVisit {
    const now = this.now();
    const record = this.current();
    const idle = record !== null && now - record.touchedAt >= IDLE_MS;
    const otherUser = record?.userId != null && userId !== null && record.userId !== userId;

    if (record && !idle && !otherUser && this.isAlive(record, now)) {
      this.write({
        ...record,
        aliveAt: now,
        closedAt: null,
        // Back from Steam: the mark has done its job.
        leftToSteamAt: record.closedAt === null ? record.leftToSteamAt : null,
        touchedAt: now,
        userId: userId ?? record.userId,
      });
      this.attachedTo = record.id;
      this.markTab(now);
      return { id: record.id, isNew: false, returnedToOpenTab: false };
    }

    const returnedToOpenTab = idle && !otherUser && this.attachedTo === record?.id;
    const id = this.newId();
    this.write({ id, aliveAt: now, closedAt: null, leftToSteamAt: null, touchedAt: now, userId });
    this.attachedTo = id;
    this.markTab(now);
    return { id, isNew: true, returnedToOpenTab };
  }

  /** Periodic sign of life. `watching`: a page that is waited on, not touched. */
  keepAlive(watching: boolean): VisitRecord | null {
    const now = this.now();
    this.markTab(now);
    const record = this.current();
    if (!record || record.id !== this.attachedTo) return null;
    if (now - record.touchedAt >= IDLE_MS) return null;
    const steamMarkExpired =
      record.leftToSteamAt !== null && now - record.leftToSteamAt > STEAM_EXIT_WINDOW_MS;
    const next: VisitRecord = {
      ...record,
      aliveAt: now,
      closedAt: null,
      leftToSteamAt: steamMarkExpired ? null : record.leftToSteamAt,
      touchedAt: watching && !this.hidden ? now : record.touchedAt,
    };
    this.write(next);
    return next;
  }

  /**
   * A page that is not measured opened in this tab. It starts no visit, but a
   * live one goes on: reloading the admin panel must not count as closing the
   * site.
   */
  rejoin(): void {
    const now = this.now();
    const record = this.current();
    if (!record || now - record.touchedAt >= IDLE_MS || !this.isAlive(record, now)) return;
    this.write({ ...record, aliveAt: now, closedAt: null });
    this.attachedTo = record.id;
  }

  /** The visitor did something; only the time is kept. */
  touch(): void {
    const record = this.current();
    if (record && record.id === this.attachedTo && this.now() - record.touchedAt < IDLE_MS) {
      this.write({ ...record, touchedAt: this.now() });
    }
  }

  /** An open tab nobody used for thirty minutes. */
  isIdle(): boolean {
    const record = this.current();
    return record !== null && this.now() - record.touchedAt >= IDLE_MS;
  }

  isAnotherTabVisible(): boolean {
    const now = this.now();
    return Object.entries(this.tabs()).some(
      ([id, entry]) => id !== this.tabId && !entry.hidden && this.isOpen(entry, now),
    );
  }

  setHidden(hidden: boolean): void {
    this.hidden = hidden;
    this.markTab(this.now());
  }

  /** The Steam sign-in button was pressed: the coming exit gets 15 minutes. */
  leavingToSteam(): void {
    const record = this.current();
    if (record) this.write({ ...record, leftToSteamAt: this.now() });
  }

  /**
   * This tab goes away. Returns how: `null` while another tab is on the screen
   * (or this one was not), "BACKGROUND" when only hidden tabs stay open.
   */
  leave(): "CLOSED" | "STEAM" | "BACKGROUND" | null {
    const now = this.now();
    const tabs = this.tabs();
    delete tabs[this.tabId];
    this.shared.setItem(TABS_KEY, JSON.stringify(tabs));

    const record = this.current();
    if (!record) return null;
    const open = Object.values(tabs).filter((entry) => this.isOpen(entry, now));
    if (open.length > 0) {
      return !this.hidden && open.every((entry) => entry.hidden) ? "BACKGROUND" : null;
    }
    const toSteam =
      record.leftToSteamAt !== null && now - record.leftToSteamAt <= STEAM_EXIT_WINDOW_MS;
    this.write({ ...record, closedAt: now, leftToSteamAt: toSteam ? record.leftToSteamAt : null });
    return toSteam ? "STEAM" : "CLOSED";
  }

  /** Sign-out: the next movement starts a new visit. */
  end(): void {
    this.shared.removeItem(VISIT_KEY);
    this.attachedTo = null;
  }

  private isAlive(record: VisitRecord, now: number): boolean {
    if (record.closedAt !== null) {
      const grace = record.leftToSteamAt !== null ? STEAM_GRACE_MS : CLOSED_GRACE_MS;
      return now - record.closedAt <= grace;
    }
    if (this.attachedTo === record.id) return true;
    return (
      now - record.aliveAt <= SIGNAL_LOST_MS ||
      Object.entries(this.tabs()).some(([id, tab]) => id !== this.tabId && this.isOpen(tab, now))
    );
  }

  /**
   * Browsers slow down and freeze background tabs, so a hidden tab may be
   * silent and still open; a visible one may not.
   */
  private isOpen(entry: TabEntry, now: number): boolean {
    return now - entry.at <= (entry.hidden ? IDLE_MS : SIGNAL_LOST_MS);
  }

  private tabs(): Record<string, TabEntry> {
    return readJson<Record<string, TabEntry>>(this.shared, TABS_KEY) ?? {};
  }

  private markTab(now: number): void {
    const tabs = Object.fromEntries(
      Object.entries(this.tabs()).filter(([, entry]) => this.isOpen(entry, now)),
    );
    tabs[this.tabId] = { at: now, hidden: this.hidden };
    this.shared.setItem(TABS_KEY, JSON.stringify(tabs));
  }

  private write(record: VisitRecord): void {
    this.shared.setItem(VISIT_KEY, JSON.stringify(record));
  }
}
