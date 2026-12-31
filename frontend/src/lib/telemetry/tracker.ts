import { userIdOf } from "@/lib/auth/accessToken";
import { ACCESS_TOKEN_STORAGE_KEY } from "@/lib/stores/auth-store";
import { routing } from "@/i18n/routing";
import { isActionKey, type ActionKey } from "./actionKeys";
import {
  isAdminPath,
  stripLocale,
  toRouteKey,
  transactionIdOf,
  type PageViewRouteKey,
} from "./routeKeys";
import { IDLE_MS, safeStore, VisitSession, type EnsuredVisit } from "./visitSession";

/**
 * T172s — the visit log's browser side (design additions 1 and 2).
 *
 * What travels: page templates, transaction ids, action keys, error codes and
 * how old each event is. What never does: typed or copied text, wallet
 * addresses, trade links, e-mail addresses, invite tokens, query strings.
 *
 * It must stay invisible to the visitor: requests go out in batches, every
 * failure is swallowed, and a 401 here neither refreshes the session nor signs
 * anyone out (that is why it does not use `apiClient`).
 */
export type VisitEventKind =
  | "PAGE_VIEW"
  | "ACTION"
  | "ERROR"
  | "HEARTBEAT"
  | "HIDDEN"
  | "VISIBLE"
  | "LEFT"
  | "RETURNED";

interface QueuedEvent {
  visitId: string;
  /** Token at the time of the event, so one account never signs another's. */
  token: string | null;
  at: number;
  kind: VisitEventKind;
  routeKey: PageViewRouteKey;
  transactionId: string | null;
  actionKey: ActionKey | null;
  detail: string | null;
}

const API_BASE_URL = process.env.NEXT_PUBLIC_API_URL ?? "/api/v1";
const FLUSH_MS = 5_000;
const TICK_MS = 15_000;
const HEARTBEAT_EVERY_TICKS = 2;
const TOUCH_WRITE_MS = 5_000;
const MAX_BATCH = 50;
const MAX_AGE_MS = 60_000;
const ERROR_REPEAT_MS = 30_000;
const DETAIL_PATTERN = /^[A-Z0-9_]{1,100}$/;
/** Network, channel, language or theme; too short and plain to be an address. */
const ACTION_DETAIL_PATTERN = /^[A-Z_]{2,16}$/;

/** Both buttons hand the browser over to Steam. */
const STEAM_ACTIONS: ReadonlySet<ActionKey> = new Set(["SIGN_IN_STEAM", "WALLET_CHANGE_START"]);

/** Waiting for the payment here is using the site, even without a touch. */
const WATCHED_ROUTE: PageViewRouteKey = "/transactions/[id]";

interface TrackerState {
  session: VisitSession;
  queue: QueuedEvent[];
  flushTimer: ReturnType<typeof setTimeout> | null;
  path: string | null;
  countedPath: string | null;
  locale: string;
  referrerHost: string | null;
  idleReported: boolean;
  left: boolean;
  ticks: number;
  touchWrittenAt: number;
  lastErrors: Map<string, number>;
}

let state: TrackerState | null = null;

export function safeDetail(value: string | null | undefined): string | null {
  return value && DETAIL_PATTERN.test(value) ? value : null;
}

/** Host of the external site the visitor came from; never a path or query. */
export function externalReferrerHost(referrer: string, ownHost: string): string | null {
  if (!referrer) return null;
  try {
    const { hostname, protocol } = new URL(referrer);
    if (protocol !== "https:" && protocol !== "http:") return null;
    return hostname && hostname !== ownHost ? hostname.slice(0, 100) : null;
  } catch {
    return null;
  }
}

function readToken(): string | null {
  try {
    return window.localStorage.getItem(ACCESS_TOKEN_STORAGE_KEY);
  } catch {
    return null;
  }
}

/**
 * The first pages after a long break are queued with an expired token, which
 * the server reads as an anonymous visitor. By the time they are sent the app
 * has usually renewed it; the newer token of the same account is used then.
 */
function freshest(own: string | null, latest: string | null): string | null {
  const userId = userIdOf(own);
  return userId !== null && userId === userIdOf(latest) ? latest : own;
}

function newId(): string {
  if (typeof crypto.randomUUID === "function") return crypto.randomUUID();
  // `randomUUID` is missing on plain http (local network tests).
  const bytes = crypto.getRandomValues(new Uint8Array(16));
  bytes[6] = (bytes[6] & 0x0f) | 0x40;
  bytes[8] = (bytes[8] & 0x3f) | 0x80;
  const hex = [...bytes].map((b) => b.toString(16).padStart(2, "0")).join("");
  return hex.replace(/^(.{8})(.{4})(.{4})(.{4})(.{12})$/, "$1-$2-$3-$4-$5");
}

function routeOf(s: TrackerState): PageViewRouteKey | null {
  return s.path === null ? null : toRouteKey(s.path);
}

function enqueue(
  s: TrackerState,
  visitId: string,
  kind: VisitEventKind,
  extra: { actionKey?: ActionKey; detail?: string | null } = {},
): void {
  const routeKey = routeOf(s);
  if (routeKey === null || s.path === null) return;
  s.queue.push({
    visitId,
    token: readToken(),
    at: Date.now(),
    kind,
    routeKey,
    transactionId: transactionIdOf(s.path),
    actionKey: extra.actionKey ?? null,
    detail: safeDetail(extra.detail),
  });
  s.flushTimer ??= setTimeout(flush, FLUSH_MS);
}

/**
 * Finds the visit for something the visitor just did. A new visit opens with
 * the page it starts on, so its first line is never an orphan click.
 */
function currentVisit(s: TrackerState, countingPage = false): EnsuredVisit {
  const visit = s.session.ensure(userIdOf(readToken()));
  if (visit.isNew) {
    s.idleReported = false;
    if (visit.returnedToOpenTab) enqueue(s, visit.id, "RETURNED");
    if (!countingPage) enqueue(s, visit.id, "PAGE_VIEW");
  }
  return visit;
}

/** Sends what is queued. One request per visit, account and 50 events. */
export function flush(): void {
  const s = state;
  if (!s) return;
  if (s.flushTimer !== null) clearTimeout(s.flushTimer);
  s.flushTimer = null;

  const latest = readToken();
  const groups = new Map<string, QueuedEvent[]>();
  for (const queued of s.queue.splice(0)) {
    const event = { ...queued, token: freshest(queued.token, latest) };
    const key = `${event.visitId}|${event.token ?? ""}`;
    const group = groups.get(key);
    if (group) group.push(event);
    else groups.set(key, [event]);
  }
  for (const group of groups.values()) {
    for (let i = 0; i < group.length; i += MAX_BATCH) send(s, group.slice(i, i + MAX_BATCH));
  }
}

function send(s: TrackerState, events: QueuedEvent[]): void {
  const now = Date.now();
  const { visitId, token } = events[0];
  try {
    void fetch(`${API_BASE_URL}/telemetry/events`, {
      method: "POST",
      headers: {
        "Content-Type": "application/json",
        ...(token ? { Authorization: `Bearer ${token}` } : {}),
      },
      body: JSON.stringify({
        visitId,
        locale: s.locale,
        referrerHost: s.referrerHost,
        events: events.map(({ kind, routeKey, transactionId, actionKey, detail, at }) => ({
          kind,
          routeKey,
          transactionId,
          actionKey,
          detail,
          ageMs: Math.min(MAX_AGE_MS, Math.max(0, now - at)),
        })),
      }),
      credentials: "omit",
      keepalive: true,
    }).catch(() => undefined);
  } catch {
    // Recording a visit is never worth an error in front of the visitor.
  }
}

export function trackAction(key: ActionKey, detail?: string | null): void {
  const s = state;
  if (!s || routeOf(s) === null) return;
  enqueue(s, currentVisit(s).id, "ACTION", { actionKey: key, detail });
  if (STEAM_ACTIONS.has(key)) s.session.leavingToSteam();
}

/**
 * An error the visitor ran into. Retries and polling repeat the same code; it
 * is written once per page and half minute. An error in a tab nobody uses does
 * not start or prolong a visit.
 */
export function trackError(code: string): void {
  const s = state;
  if (!s || routeOf(s) === null || s.session.isIdle()) return;
  const visit = s.session.current();
  if (!visit) return;
  const detail = safeDetail(code) ?? "UNKNOWN";
  const repeatKey = `${s.path}|${detail}`;
  const now = Date.now();
  if (now - (s.lastErrors.get(repeatKey) ?? -Infinity) < ERROR_REPEAT_MS) return;
  s.lastErrors.set(repeatKey, now);
  enqueue(s, visit.id, "ERROR", { detail });
}

/** Called by the sign-out path while the token is still there. */
export function endVisitOnSignOut(): void {
  const s = state;
  if (!s) return;
  const visit = s.session.current();
  if (visit) enqueue(s, visit.id, "LEFT", { detail: "LOGGED_OUT" });
  flush();
  s.session.end();
}

/** A tab showing a page that is not measured counts as one off the screen. */
function syncOnScreen(s: TrackerState): void {
  const unmeasured = s.path !== null && routeOf(s) === null;
  s.session.setHidden(document.visibilityState === "hidden" || unmeasured);
}

/**
 * The admin panel is not recorded, so without this line the visit would look
 * like a lost connection. It is written on the page being left, and only while
 * no other tab keeps the site on the screen. Coming back continues the visit.
 * Not flushed at once: the token may be about to be renewed (see `freshest`).
 */
function leaveForAdmin(s: TrackerState): void {
  if (routeOf(s) === null || s.session.isIdle() || s.session.isAnotherTabVisible()) return;
  const visit = s.session.current();
  if (!visit) return;
  // Another account signed in here and went straight to the panel: the open
  // visit is not theirs to end.
  const userId = userIdOf(readToken());
  if (visit.userId !== null && userId !== null && visit.userId !== userId) return;
  enqueue(s, visit.id, "LEFT", { detail: "ADMIN" });
}

/** One call per route change; the locale prefix is not part of the page. */
export function trackPage(pathname: string, locale: string): void {
  const s = state;
  if (!s) return;
  s.locale = locale;
  const path = stripLocale(pathname, routing.locales);
  if (isAdminPath(path)) {
    leaveForAdmin(s);
    s.session.rejoin();
  }
  s.path = path;
  syncOnScreen(s);
  if (path === s.countedPath) return;
  s.countedPath = path;
  if (routeOf(s) === null) return;
  const visit = currentVisit(s, true);
  enqueue(s, visit.id, "PAGE_VIEW");
  // Opened in a background tab: a page view alone would count as being watched.
  // While another tab is on the screen the visit as a whole still is.
  if (document.visibilityState === "hidden" && !s.session.isAnotherTabVisible()) {
    enqueue(s, visit.id, "HIDDEN");
  }
}

function onTrackedElement(event: Event): void {
  const target = event.target instanceof Element ? event.target.closest("[data-track]") : null;
  if (!target) return;
  // Choices report on `change`, everything else on `click`; never both.
  const isChoice = target.matches("select, input");
  if (isChoice !== (event.type === "change")) return;
  const key = target.getAttribute("data-track");
  if (!isActionKey(key)) return;
  // A list whose choice must not be recorded (a marketplace filter, T209) says
  // so with an empty `data-track-detail`.
  const detail =
    target.getAttribute("data-track-detail") ??
    (target instanceof HTMLSelectElement ? target.value : null);
  const word = detail?.toUpperCase() ?? "";
  trackAction(key, ACTION_DETAIL_PATTERN.test(word) ? word : null);
}

function onTouch(): void {
  const s = state;
  if (!s || routeOf(s) === null) return;
  const now = Date.now();
  if (now - s.touchWrittenAt < TOUCH_WRITE_MS && !s.session.isIdle()) return;
  s.touchWrittenAt = now;
  currentVisit(s);
}

function onVisibility(): void {
  const s = state;
  if (!s || s.left) return;
  const hidden = document.visibilityState === "hidden";
  syncOnScreen(s);
  if (routeOf(s) === null) return;
  if (hidden) {
    const visit = s.session.current();
    if (visit && !s.session.isIdle()) {
      s.session.touch();
      enqueue(s, visit.id, "HIDDEN");
    }
    flush();
    return;
  }
  reportVisible(s);
}

function reportVisible(s: TrackerState): void {
  const visit = currentVisit(s);
  // A new visit already says the visitor came back.
  if (!visit.isNew) enqueue(s, visit.id, "VISIBLE");
}

function onPageHide(): void {
  const s = state;
  if (!s || s.left) return;
  s.left = true;
  const visit = s.session.current();
  const idle = s.session.isIdle();
  const how = s.session.leave();
  if (visit && how && !idle) {
    // Only background tabs are left: the visit goes on, but off the screen.
    if (how === "BACKGROUND") enqueue(s, visit.id, "HIDDEN");
    else enqueue(s, visit.id, "LEFT", { detail: how });
  }
  flush();
}

/** Back/forward cache: the same page instance comes back to life. */
function onPageShow(event: PageTransitionEvent): void {
  const s = state;
  if (!s || !event.persisted) return;
  s.left = false;
  syncOnScreen(s);
  if (routeOf(s) !== null) reportVisible(s);
}

function onTick(): void {
  const s = state;
  if (!s || s.left) return;
  s.ticks += 1;
  const visible = document.visibilityState === "visible";
  const route = routeOf(s);
  const visit = s.session.keepAlive(visible && route === WATCHED_ROUTE);

  if (!visit) {
    const idle = s.session.isIdle() ? s.session.current() : null;
    // A late notice (frozen tab) would carry a wrong time; the server's own
    // rule closes those visits.
    const noticedInTime = idle !== null && Date.now() - idle.touchedAt - IDLE_MS < MAX_AGE_MS;
    if (idle && !s.idleReported && noticedInTime) enqueue(s, idle.id, "LEFT", { detail: "IDLE" });
    s.idleReported = idle !== null;
    return;
  }
  if (visible && route !== null && s.ticks % HEARTBEAT_EVERY_TICKS === 0) {
    enqueue(s, visit.id, "HEARTBEAT");
  }
}

const TOUCH_EVENTS = ["pointerdown", "keydown", "scroll", "touchstart"] as const;

/**
 * Starts the recorder once per page load; later calls do nothing. Switching the
 * language remounts the layout, and that must not lose the queue. The returned
 * stop function exists for tests.
 */
export function startTracker(): () => void {
  if (state) return () => undefined;
  state = {
    session: new VisitSession(
      safeStore(() => window.localStorage),
      safeStore(() => window.sessionStorage),
      () => Date.now(),
      newId,
    ),
    queue: [],
    flushTimer: null,
    path: null,
    countedPath: null,
    locale: routing.defaultLocale,
    referrerHost: externalReferrerHost(document.referrer, window.location.hostname),
    idleReported: false,
    left: false,
    ticks: 0,
    touchWrittenAt: 0,
    lastErrors: new Map(),
  };
  state.session.setHidden(document.visibilityState === "hidden");

  const onWindowError = (event: ErrorEvent) => {
    // No `error` object: a browser notice (ResizeObserver) or a blocked script.
    if (event.error) trackError("UI_CRASH");
  };
  const passive = { capture: true, passive: true } as const;
  document.addEventListener("click", onTrackedElement, true);
  document.addEventListener("change", onTrackedElement, true);
  for (const name of TOUCH_EVENTS) document.addEventListener(name, onTouch, passive);
  document.addEventListener("visibilitychange", onVisibility);
  window.addEventListener("pagehide", onPageHide);
  window.addEventListener("pageshow", onPageShow);
  window.addEventListener("error", onWindowError);
  const timer = setInterval(onTick, TICK_MS);

  return () => {
    clearInterval(timer);
    document.removeEventListener("click", onTrackedElement, true);
    document.removeEventListener("change", onTrackedElement, true);
    for (const name of TOUCH_EVENTS) document.removeEventListener(name, onTouch, passive);
    document.removeEventListener("visibilitychange", onVisibility);
    window.removeEventListener("pagehide", onPageHide);
    window.removeEventListener("pageshow", onPageShow);
    window.removeEventListener("error", onWindowError);
    if (state?.flushTimer) clearTimeout(state.flushTimer);
    state = null;
  };
}
