import { useSyncExternalStore } from "react";
import { act, cleanup, fireEvent, screen, waitFor, within } from "@testing-library/react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { ToastProvider } from "@/components/common";
import { renderWithProviders } from "../walletTestUtils";
import { MonitoringView } from "./MonitoringView";
import {
  EMPTY_LOGINS,
  EMPTY_VISITS,
  TX_ID,
  VISIT_ID,
  activityItem,
  activityItems,
  attention,
  emptyOverview,
  loginRow,
  logins,
  overview,
  systemStatus,
  visitDetail,
  visitRow,
  visitSessions,
  visits,
} from "./monitoringTestData";

// A tiny router: `replace` changes the address, the screen re-renders.
const nav = vi.hoisted(() => {
  const listeners = new Set<() => void>();
  const store = {
    query: "",
    set(query: string) {
      store.query = query;
      listeners.forEach((notify) => notify());
    },
    subscribe(notify: () => void) {
      listeners.add(notify);
      return () => listeners.delete(notify);
    },
  };
  return store;
});
vi.mock("next/navigation", async (original) => ({
  ...(await original<typeof import("next/navigation")>()),
  usePathname: () => "/en/admin/monitoring",
  useRouter: () => ({ replace: (href: string) => nav.set(href.split("?")[1] ?? "") }),
  useSearchParams: () =>
    new URLSearchParams(
      useSyncExternalStore(
        nav.subscribe,
        () => nav.query,
        () => nav.query,
      ),
    ),
}));

const NOW = Date.parse("2026-12-29T09:30:00Z");
type Answer = unknown | (() => Response);
let answers: Record<string, Answer>;
const fetchMock = vi.fn();

const ok = (data: unknown) =>
  new Response(JSON.stringify({ success: true, data, error: null, traceId: "t" }), {
    status: 200,
    headers: { "Content-Type": "application/json" },
  });
const fail = (status: number, code: string) => () =>
  new Response(
    JSON.stringify({
      success: false,
      data: null,
      error: { code, message: "RAW SERVER MESSAGE", details: null },
      traceId: "t",
    }),
    { status, headers: { "Content-Type": "application/json" } },
  );

const calls = (path: string) =>
  fetchMock.mock.calls
    .map(([url]) => new URL(String(url), "http://x"))
    .filter((url) => url.pathname.endsWith(path));
const lastCall = (path: string) => calls(path).at(-1)!.searchParams;

const me = (permissions: string[], role = "admin") => ({
  id: "1",
  role,
  permissions,
  displayName: "Admin",
});

function open(query = "") {
  nav.query = query;
  return renderWithProviders(
    <ToastProvider>
      <MonitoringView />
    </ToastProvider>,
  );
}

beforeEach(() => {
  vi.useFakeTimers({ shouldAdvanceTime: true });
  vi.setSystemTime(NOW);
  answers = {
    "/auth/me": me([], "super_admin"),
    "/overview": overview(NOW),
    "/attention": attention(NOW),
    "/activity": { items: activityItems(NOW), nextCursor: null },
    "/logins": logins(NOW),
    "/visits": visits(NOW),
    "/visits/sessions": visitSessions(NOW),
    [`/visits/sessions/${VISIT_ID}`]: visitDetail(NOW),
    "/system": systemStatus(NOW),
  };
  fetchMock.mockReset().mockImplementation((input: string) => {
    const { pathname } = new URL(input, "http://x");
    const key = pathname.replace(/^.*\/admin\/monitoring/, "").replace(/^\/api\/v1/, "");
    const answer = answers[key];
    if (answer === undefined) return Promise.resolve(fail(404, "NOT_FOUND")());
    return Promise.resolve(
      typeof answer === "function" ? (answer as () => Response)() : ok(answer),
    );
  });
  vi.stubGlobal("fetch", fetchMock);
});

afterEach(() => {
  cleanup();
  vi.useRealTimers();
  vi.unstubAllGlobals();
});

const TABS = ["overview", "activity", "logins", "visits", "system"] as const;
const PATHS = {
  overview: ["/overview", "/attention"],
  activity: ["/activity"],
  logins: ["/logins"],
  visits: ["/visits", "/visits/sessions"],
  system: ["/system"],
};

describe("every tab: loading, refused, failed", () => {
  it.each(TABS)("%s shows placeholders while it loads", (tab) => {
    fetchMock.mockImplementation(() => new Promise(() => undefined));
    open(`tab=${tab}`);
    expect(screen.getAllByTestId("monitoring-loading").length).toBeGreaterThan(0);
  });

  it.each(TABS)("%s explains a missing permission, with no retry and no raw text", async (tab) => {
    for (const path of PATHS[tab]) answers[path] = fail(403, "FORBIDDEN");
    open(`tab=${tab}`);
    const notes = await screen.findAllByText(/You do not have permission to see this section/);
    expect(notes).toHaveLength(PATHS[tab].length);
    expect(document.body.textContent).not.toMatch(/RAW SERVER|FORBIDDEN/);
  });

  it.each(TABS)("%s offers a retry after a failure and recovers", async (tab) => {
    const good = PATHS[tab].map((path) => answers[path]);
    for (const path of PATHS[tab]) answers[path] = fail(500, "INTERNAL_ERROR");
    open(`tab=${tab}`);
    expect(await screen.findAllByText(/This section could not be loaded/)).toHaveLength(
      PATHS[tab].length,
    );
    PATHS[tab].forEach((path, i) => (answers[path] = good[i]));
    for (const button of screen.getAllByRole("button", { name: /try again|retry/i })) {
      fireEvent.click(button);
    }
    await waitFor(() =>
      expect(screen.queryByText(/This section could not be loaded/)).not.toBeInTheDocument(),
    );
  });
});

describe("overview", () => {
  const stat = async (key: string) => within(await screen.findByTestId(`stat-${key}`));

  it("shows value, direction and meaning of the change separately", async () => {
    open();
    expect((await stat("TRANSACTIONS_CREATED")).getByText("24")).toBeInTheDocument();
    expect((await stat("TRANSACTIONS_CREATED")).getByText("up 20%")).toBeInTheDocument();
    expect((await stat("TRANSACTIONS_CREATED")).getByText(/· good/)).toBeInTheDocument();
    // More cancellations: up AND not good.
    expect((await stat("TRANSACTIONS_CANCELLED")).getByText("up 50%")).toBeInTheDocument();
    expect((await stat("TRANSACTIONS_CANCELLED")).getByText(/· not good/)).toBeInTheDocument();
    // Faster completion: down AND good.
    expect((await stat("MEDIAN_COMPLETION_MINUTES")).getByText("3 h 20 min")).toBeInTheDocument();
    expect((await stat("MEDIAN_COMPLETION_MINUTES")).getByText(/· good/)).toBeInTheDocument();
    expect((await stat("COMPLETION_RATE")).getByText("up 2.5 points")).toBeInTheDocument();
    expect((await stat("LOGINS")).getByText("same as the previous period")).toBeInTheDocument();
  });

  it("writes no percentage when the previous period had none", async () => {
    open();
    const newUsers = await screen.findByTestId("stat-NEW_USERS");
    expect(newUsers).toHaveTextContent("none in the previous period");
    expect(newUsers.textContent).not.toMatch(/%|∞|NaN|Infinity/);
  });

  it("does not compare visits with a time before they were recorded", async () => {
    answers["/overview"] = overview(NOW, {
      previousPeriod: { from: "2026-12-20T00:00:00Z", to: "2026-12-27T00:00:00Z" },
    });
    open();
    expect(await screen.findByTestId("stat-VISITS")).toHaveTextContent(
      "no comparison: recording began on",
    );
    expect(screen.getByTestId("stat-TRANSACTIONS_CREATED")).toHaveTextContent("up 20%");
  });

  it("an attention row says what, since when, what to do and leads to the page", async () => {
    open();
    const panel = within(await screen.findByRole("region", { name: "What needs you right now" }));
    expect(panel.getByText("Payments waiting for your approval: 2")).toBeInTheDocument();
    expect(panel.getByText("Oldest: 3 hours ago")).toBeInTheDocument();
    expect(panel.getByText(/^TRON/)).toBeInTheDocument();
    expect(panel.getByText("203.0.113.7")).toBeInTheDocument();
    await waitFor(() =>
      expect(
        panel
          .getAllByRole("link", { name: "Open the related page" })
          .map((a) => a.getAttribute("href")),
      ).toEqual([
        "/en/admin/wallets",
        "/en/admin/monitoring?tab=logins&period=24h&outcome=REJECTED",
      ]),
    );
    expect(panel.getByRole("link", { name: "AK-47 | Redline" })).toHaveAttribute(
      "href",
      `/en/admin/transactions/${TX_ID}`,
    );
  });

  it("an admin without the wallet permission gets the sentence but no dead link", async () => {
    answers["/auth/me"] = me(["VIEW_MONITORING"]);
    open();
    await screen.findByText("Payments waiting for your approval: 2");
    await act(() => vi.advanceTimersByTimeAsync(100));
    expect(screen.queryByRole("link", { name: "AK-47 | Redline" })).not.toBeInTheDocument();
    expect(document.querySelector('a[href*="/admin/wallets"]')).toBeNull();
  });

  it("says clearly when nothing is wrong; an unknown row still reads as a sentence", async () => {
    answers["/attention"] = { generatedAt: "", items: [] };
    const { unmount } = open();
    expect(await screen.findByText(/All is well/)).toBeInTheDocument();
    unmount();
    answers["/attention"] = {
      generatedAt: "",
      items: [{ key: "BRAND_NEW_KEY", severity: "WARNING", count: 4, oldestAt: null, samples: [] }],
    };
    open();
    expect(await screen.findByText("Records that need a look: 4")).toBeInTheDocument();
    expect(document.body.textContent).not.toContain("BRAND_NEW_KEY");
  });

  it("the funnel shows how many are left, their share, and where they stopped", async () => {
    open();
    const opened = await screen.findByTestId("funnel-CREATED");
    expect(opened).toHaveTextContent("Transaction opened");
    expect(opened).toHaveTextContent("24 (100%)");
    expect(opened).toHaveTextContent("3 stopped here");
    expect(opened).toHaveTextContent("1 waiting here");
    expect(screen.getByTestId("funnel-COMPLETED")).toHaveTextContent("15 (63%)");
    expect(screen.getByTestId("funnel-COMPLETED")).not.toHaveTextContent("stopped here");
  });

  it("warns when a typical time rests on fewer than five transactions", async () => {
    open();
    const table = await screen.findByRole("region", { name: "How long does each step take?" });
    expect(table).toHaveTextContent("only 3 — not reliable");
    expect(table).toHaveTextContent("7 d 1 h");
    expect(table).not.toHaveTextContent("only 20");
  });

  it("an empty site: 'no data' and sentences instead of broken charts", async () => {
    answers["/overview"] = emptyOverview(NOW);
    open();
    expect(await screen.findByTestId("stat-COMPLETION_RATE")).toHaveTextContent("no data");
    expect(screen.getByText("No transactions were opened in this period.")).toBeInTheDocument();
    expect(document.body.textContent).not.toMatch(/NaN|Infinity|undefined|null/);
  });

  it("a chart can be read with the keyboard and as a table", async () => {
    open();
    const slider = await screen.findByRole("slider", { name: /^Transactions over time/ });
    fireEvent.keyDown(slider, { key: "End" });
    const panel = within(screen.getByRole("region", { name: "Transactions over time" }));
    expect(panel.getByTestId("chart-readout")).toHaveTextContent(/Opened 3\s*Completed 2/);
    expect(slider).toHaveAttribute("aria-valuetext", expect.stringContaining("Opened 3"));
    fireEvent.keyDown(slider, { key: "ArrowLeft" });
    expect(panel.getByTestId("chart-readout")).toHaveTextContent(/Opened 2/);
    fireEvent.click(panel.getByRole("button", { name: "Show as table" }));
    const table = panel.getByRole("table", { name: "Transactions over time" });
    expect(within(table).getAllByRole("row")).toHaveLength(25);
  });

  it("buckets before the recording read 'no data', not zero", async () => {
    const data = overview(NOW);
    data.series[0].bucketStart = "2026-12-20T00:00:00Z";
    answers["/overview"] = data;
    open();
    const panel = within(await screen.findByRole("region", { name: "Visits over time" }));
    fireEvent.keyDown(panel.getByRole("slider"), { key: "Home" });
    expect(panel.getByTestId("chart-readout")).toHaveTextContent(/Visits no data/);
  });
});

describe("period, refresh and help", () => {
  it("keeps the period in the address and in the request", async () => {
    open();
    await screen.findByTestId("stat-VISITS");
    fireEvent.click(screen.getByRole("button", { name: "30 days" }));
    expect(nav.query).toBe("period=30d");
    await waitFor(() => {
      const q = lastCall("/overview");
      const days = (Date.parse(q.get("to")!) - Date.parse(q.get("from")!)) / 86_400_000;
      expect(days).toBeGreaterThan(28);
      expect(q.get("tzOffset")).toBe(String(-new Date().getTimezoneOffset() || 0));
    });
  });

  it("a wrong custom range is explained and not requested", async () => {
    open();
    await screen.findByTestId("stat-VISITS");
    fireEvent.click(screen.getByRole("button", { name: "Custom" }));
    fireEvent.change(screen.getByLabelText("Start"), { target: { value: "2026-12-20" } });
    fireEvent.change(screen.getByLabelText("End"), { target: { value: "2026-12-10" } });
    fireEvent.click(screen.getByRole("button", { name: "Apply" }));
    expect(screen.getByRole("alert")).toHaveTextContent("cannot be before the start date");
    expect(nav.query).toBe("");
    fireEvent.change(screen.getByLabelText("End"), { target: { value: "2026-12-22" } });
    fireEvent.click(screen.getByRole("button", { name: "Apply" }));
    expect(nav.query).toBe("period=custom&from=2026-12-20&to=2026-12-22");
  });

  it("refreshes every 30 seconds without closing the help; a failure keeps the data", async () => {
    open();
    await screen.findByTestId("stat-VISITS");
    fireEvent.click(screen.getByRole("button", { name: "Explanation: Visits" }));
    expect(screen.getByRole("note")).toHaveTextContent("What does it mean?");
    const before = calls("/overview").length;
    answers["/overview"] = fail(500, "INTERNAL_ERROR");
    await act(() => vi.advanceTimersByTimeAsync(31_000));
    expect(calls("/overview").length).toBeGreaterThan(before);
    expect(await screen.findByRole("alert")).toHaveTextContent("Refresh failed");
    expect(screen.getByRole("note")).toBeInTheDocument();
    expect(screen.getByTestId("stat-TRANSACTIONS_CREATED")).toHaveTextContent("24");
  });

  it("the switch stops the automatic refresh", async () => {
    open();
    await screen.findByTestId("stat-VISITS");
    fireEvent.click(screen.getByRole("switch"));
    const before = calls("/overview").length;
    await act(() => vi.advanceTimersByTimeAsync(95_000));
    expect(calls("/overview")).toHaveLength(before);
  });

  it("help closes with Escape and with a click elsewhere", async () => {
    open();
    const button = await screen.findByRole("button", { name: "Explanation: Sign-ins" });
    fireEvent.click(button);
    expect(button).toHaveAttribute("aria-expanded", "true");
    fireEvent.keyDown(document, { key: "Escape" });
    expect(screen.queryByRole("note")).not.toBeInTheDocument();
    fireEvent.click(button);
    fireEvent.mouseDown(document.body);
    expect(screen.queryByRole("note")).not.toBeInTheDocument();
  });

  it("the system tab has no period: it always shows the present", async () => {
    open("tab=system&period=90d");
    await screen.findByText("Services we depend on");
    expect(screen.queryByRole("group", { name: "Period" })).not.toBeInTheDocument();
  });
});

describe("live feed", () => {
  it("tells every kind of event as a sentence, without codes or raw error text", async () => {
    open("tab=activity");
    const feed = await screen.findByRole("group", { name: "Events" });
    for (const sentence of [
      "Anonymous visitor came to the site — Türkiye, Chrome · Windows",
      "Alice signed in — Türkiye, Chrome · Windows",
      "Someone could not sign in: the Steam account is too new — Germany",
      "the account is 4 days old, 30 needed",
      "Alice became a member",
      "New transaction opened: AK-47 | Redline",
      "time ran out",
      "done by the system itself",
      "Payment to the seller",
      "on TRON",
      "A dispute was opened on AK-47 | Redline: delivery problem",
      "was settled: decided for the buyer",
      "Sent to review: price far from the market",
      "Review finished: price far from the market — approved",
      "Administrator action:",
      "Telegram notification not delivered: the recipient or the service refused it",
      "signs of a VPN or Tor",
    ]) {
      expect(feed).toHaveTextContent(sentence);
    }
    expect(feed.textContent).not.toMatch(/\b[A-Z]{2,}_[A-Z_]+\b|HTTP 403|bot was blocked|null/);
  });

  it("an event of a kind this build does not know is still a sentence", async () => {
    answers["/activity"] = {
      items: [
        activityItem("SOMETHING_NEW", { reason: "RAW_CODE" }),
        activityItem("LOGIN_REJECTED", { reason: "NEW_REASON" }, { id: "x" }),
      ],
      nextCursor: null,
    };
    open("tab=activity");
    const feed = await screen.findByRole("group", { name: "Events" });
    expect(feed).toHaveTextContent("An event was recorded");
    expect(feed).toHaveTextContent("could not sign in: another reason");
    expect(feed.textContent).not.toMatch(/SOMETHING_NEW|RAW_CODE|NEW_REASON/);
  });

  it("filters by kind and user through the address; a half Steam ID is explained", async () => {
    open("tab=activity");
    fireEvent.click(await screen.findByRole("button", { name: "Refused sign-ins" }));
    await waitFor(() => expect(lastCall("/activity").get("types")).toBe("LOGIN_REJECTED"));
    const field = screen.getByLabelText("User (Steam ID)");
    fireEvent.change(field, { target: { value: "123" } });
    fireEvent.click(screen.getByRole("button", { name: /^(apply|filter)/i }));
    expect(await screen.findByText("A Steam ID has 17 digits.")).toBeInTheDocument();
    expect(nav.query).not.toContain("steamId");
  });

  it("an empty feed says so", async () => {
    answers["/activity"] = { items: [], nextCursor: null };
    open("tab=activity");
    expect(await screen.findByText(/No events in this period/)).toBeInTheDocument();
  });

  it("loads older events with the cursor, then holds the automatic refresh", async () => {
    let page = 0;
    answers["/activity"] = () => {
      page += 1;
      return ok({
        items: [activityItem("USER_REGISTERED", {}, { id: `p${page}` })],
        nextCursor: page === 1 ? "CURSOR-1" : null,
      });
    };
    open("tab=activity");
    fireEvent.click(await screen.findByRole("button", { name: "Load more" }));
    expect(await screen.findByText(/Automatic refresh is paused/)).toBeInTheDocument();
    expect(lastCall("/activity").get("cursor")).toBe("CURSOR-1");
    expect(screen.getAllByText("became a member", { exact: false })).toHaveLength(2);
    const before = calls("/activity").length;
    await act(() => vi.advanceTimersByTimeAsync(65_000));
    expect(calls("/activity")).toHaveLength(before);
  });
});

describe("sign-ins", () => {
  it("shows the reason in words, the numbers and the pages", async () => {
    open("tab=logins");
    expect(await screen.findByTestId("stat-loginRejected")).toHaveTextContent("6");
    const table = screen.getByRole("region", { name: "Sign-in attempts" });
    expect(table).toHaveTextContent(/the Steam account is too new/i);
    expect(table).toHaveTextContent("the account is 4 days old, 30 needed");
    expect(table).toHaveTextContent("signs of a VPN or Tor");
    expect(document.body.textContent).not.toContain("AGE_BLOCKED");
  });

  it("shows the seconds, so midnight does not look like a missing time", async () => {
    const midnight = new Date(2026, 11, 27, 0, 0, 42).toISOString();
    answers["/logins"] = logins(NOW, { items: [loginRow(NOW, { occurredAt: midnight })] });
    open("tab=logins");
    const table = await screen.findByRole("region", { name: "Sign-in attempts" });
    expect(table).toHaveTextContent(/12:00:42/);
  });

  it("empty and unknown values are readable", async () => {
    answers["/logins"] = EMPTY_LOGINS;
    const { unmount } = open("tab=logins");
    expect(await screen.findByText("No sign-in attempts in this period.")).toBeInTheDocument();
    unmount();
    answers["/logins"] = logins(NOW, {
      items: [
        loginRow(NOW, {
          countryCode: null,
          device: null,
          ipAddress: null,
          user: null,
          steamId: null,
        }),
      ],
    });
    open("tab=logins");
    const table = await screen.findByRole("region", { name: "Sign-in attempts" });
    expect(table).toHaveTextContent("country unknown");
    expect(table).toHaveTextContent("device unknown");
    expect(table.textContent).not.toMatch(/null|undefined/);
  });

  it("reads its filters from the address and drops nonsense", async () => {
    open("tab=logins&outcome=REJECTED&reason=GEO_BLOCKED&countryCode=tr1&search=Alice&page=2");
    await screen.findByTestId("stat-loginRejected");
    const q = lastCall("/logins");
    expect(q.get("outcome")).toBe("REJECTED");
    expect(q.get("reason")).toBe("GEO_BLOCKED");
    expect(q.get("search")).toBe("Alice");
    expect(q.get("page")).toBe("2");
    expect(q.has("countryCode")).toBe(false);
  });
});

describe("visits", () => {
  it("one line per visit: who, which visit, how long, how it ended", async () => {
    open("tab=visits");
    const list = await screen.findByRole("region", { name: "List of visits" });
    const [anonymous, alice] = within(list).getAllByRole("listitem");
    expect(alice).toHaveTextContent(
      "visit no. 3 · 12 min (8 min on screen) · pages: 4 · buttons: 3 · errors: 1 · closed the site",
    );
    expect(anonymous).toHaveTextContent("Anonymous visitor");
    expect(anonymous).toHaveTextContent("on the site now");
    expect(anonymous).toHaveTextContent("came directly");
    expect(within(alice).getByRole("link")).toHaveAttribute(
      "href",
      `/en/admin/monitoring?tab=visits&period=24h&visit=${VISIT_ID}`,
    );
  });

  it("names pages, buttons, errors and languages; nothing raw", async () => {
    open("tab=visits");
    const errors = await screen.findByRole("region", { name: "Most frequent errors" });
    expect(errors.textContent).not.toContain("RATE_LIMIT");
    expect(screen.getByRole("region", { name: "Site language" })).toHaveTextContent("Chinese");
    expect(screen.getByRole("region", { name: "Most viewed pages" }).textContent).not.toContain(
      "[id]",
    );
    expect(screen.getByTestId("stat-visitDuration")).toHaveTextContent(/7 min.*3 min on screen/);
  });

  it("empty period", async () => {
    answers["/visits"] = EMPTY_VISITS;
    answers["/visits/sessions"] = { items: [], totalCount: 0, page: 1, pageSize: 20 };
    open("tab=visits");
    expect(await screen.findByText(/No visits in this period/)).toBeInTheDocument();
    expect(await screen.findByTestId("stat-visitDuration")).toHaveTextContent("no data");
  });

  it("a period before the recording says 'not recorded', and asks for nothing", async () => {
    open("tab=visits&period=custom&from=2026-12-01&to=2026-12-05");
    expect(await screen.findByText(/visits were not recorded yet/)).toBeInTheDocument();
    expect(calls("/visits/sessions")).toHaveLength(0);
  });

  it("passes the transaction and error filters on", async () => {
    open(`tab=visits&transactionId=${TX_ID}&hasErrors=true&identity=KNOWN&steamId=12`);
    await screen.findByRole("region", { name: "List of visits" });
    const q = lastCall("/visits/sessions");
    expect(q.get("transactionId")).toBe(TX_ID);
    expect(q.get("hasErrors")).toBe("true");
    expect(q.get("identity")).toBe("KNOWN");
    expect(q.has("steamId")).toBe(false);
  });

  it("the timeline retells the visit, steps and system events together", async () => {
    open(`tab=visits&visit=${VISIT_ID}`);
    const timeline = await screen.findByRole("region", { name: "What happened in this visit?" });
    const text = timeline.textContent!;
    const order = [
      "Came to the site from www.google.com",
      "stayed 45 s on this page",
      "went to Steam to sign in",
      "Alice signed in",
      "AK-47 | Redline",
      "switched to another tab or app",
      "came back to the site",
      "Saw an error:",
      "closed the site",
    ].map((part) => text.indexOf(part));
    expect(order.every((i) => i >= 0)).toBe(true);
    expect([...order].sort((a, b) => a - b)).toEqual(order);
    expect(text).not.toMatch(/\b[A-Z]{2,}_[A-Z_]+\b/);
    // The browser reported the ending; it is not written twice.
    expect(text.match(/closed the site/g)).toHaveLength(1);
  });

  it("a reload is not told as closing the site", async () => {
    const visit = visitDetail(NOW);
    visit.timeline.splice(1, 0, {
      ...visit.timeline.at(-1)!,
      occurredAt: visit.timeline[0].occurredAt,
    });
    answers[`/visits/sessions/${VISIT_ID}`] = visit;
    open(`tab=visits&visit=${VISIT_ID}`);
    const timeline = await screen.findByRole("region", { name: "What happened in this visit?" });
    expect(timeline).toHaveTextContent("reloaded the page, or closed it and came right back");
    expect(timeline.textContent!.match(/closed the site/g)).toHaveLength(1);
  });

  it("a visit that ended without a notice gets its ending from the server", async () => {
    const visit = visitDetail(NOW, { endReason: "LOST" });
    visit.timeline = visit.timeline.slice(0, -1);
    answers[`/visits/sessions/${VISIT_ID}`] = visit;
    open(`tab=visits&visit=${VISIT_ID}`);
    const timeline = await screen.findByRole("region", { name: "What happened in this visit?" });
    expect(timeline).toHaveTextContent("lost the connection or the browser was closed");
  });

  it("an unknown error is a sentence plus a support code", async () => {
    const visit = visitDetail(NOW);
    visit.timeline[8].detail = "VERY_NEW_ERROR";
    answers[`/visits/sessions/${VISIT_ID}`] = visit;
    open(`tab=visits&visit=${VISIT_ID}`);
    expect(await screen.findByText("support code: VERY_NEW_ERROR")).toBeInTheDocument();
  });

  it("a deleted visit is explained; the way back keeps the filters", async () => {
    answers[`/visits/sessions/${VISIT_ID}`] = fail(404, "NOT_FOUND");
    open(`tab=visits&period=7d&hasErrors=true&visit=${VISIT_ID}`);
    expect(await screen.findByText("This visit was not found")).toBeInTheDocument();
    expect(screen.getByRole("link", { name: "Back to the list of visits" })).toHaveAttribute(
      "href",
      "/en/admin/monitoring?tab=visits&period=7d&hasErrors=true",
    );
  });

  it("an ongoing visit has no ending line", async () => {
    const visit = visitDetail(
      NOW,
      visitRow(NOW, { presence: "ACTIVE", endedAt: null, endReason: null }),
    );
    visit.timeline = visit.timeline.slice(0, 2);
    answers[`/visits/sessions/${VISIT_ID}`] = visit;
    open(`tab=visits&visit=${VISIT_ID}`);
    const timeline = await screen.findByRole("region", { name: "What happened in this visit?" });
    expect(timeline).not.toHaveTextContent(/closed the site|the visit ended/);
    expect(screen.getByText("on the site now")).toBeInTheDocument();
  });
});

describe("system", () => {
  it("states in words; the outage is explained", async () => {
    open("tab=system");
    const services = await screen.findByRole("region", { name: "Services we depend on" });
    expect(services).toHaveTextContent("Steam connectionNot working");
    expect(services).toHaveTextContent("An outage was declared");
    expect(services).toHaveTextContent("Ethereum payment networkUnknown");
    expect(services).toHaveTextContent("not checked yet");
    const check = screen.getByRole("region", { name: "Money check" });
    expect(check).toHaveTextContent("The records match");
    expect(check).toHaveTextContent("The last check did not finish");
    expect(screen.getByRole("region", { name: "Database" })).toHaveTextContent(
      "612 MB of the 10 GB limit is used (6%).",
    );
    expect(screen.getByRole("region", { name: "Background jobs" })).toHaveTextContent("Working");
  });

  it("never measured: 'unknown', and a silent worker is a warning", async () => {
    answers["/system"] = systemStatus(NOW, {
      database: null,
      heartbeat: { lastAt: new Date(NOW - 10 * 60_000).toISOString() },
      reconciliation: [
        { network: "TRON", lastRunAt: null, lastRunOk: null, mismatchCount: null },
        {
          network: "ETHEREUM",
          lastRunAt: new Date(NOW).toISOString(),
          lastRunOk: true,
          mismatchCount: 2,
        },
      ],
    });
    open("tab=system");
    expect(await screen.findByText("The database has not been measured yet.")).toBeInTheDocument();
    expect(screen.getByRole("region", { name: "Background jobs" })).toHaveTextContent(
      "May have stopped",
    );
    const check = screen.getByRole("region", { name: "Money check" });
    expect(check).toHaveTextContent("has not run yet");
    expect(check).toHaveTextContent("mismatches: 2");
  });

  it("a nearly full database is a warning", async () => {
    answers["/system"] = systemStatus(NOW, {
      database: { usedBytes: 9 * 1024 ** 3, limitBytes: 10 * 1024 ** 3, lastFullBackupAt: null },
    });
    open("tab=system");
    expect(await screen.findByText(/Nearly full/)).toBeInTheDocument();
    expect(screen.getByText("no backup on record")).toBeInTheDocument();
  });
});

describe("CSV", () => {
  const csv = (truncated: boolean) => () =>
    new Response("a,b", {
      status: 200,
      headers: { "Content-Type": "text/csv", "X-Export-Truncated": String(truncated) },
    });

  beforeEach(() => {
    URL.createObjectURL = vi.fn(() => "blob:x");
    URL.revokeObjectURL = vi.fn();
  });

  it.each([
    ["overview", "TRANSACTIONS", /Download transactions/],
    ["activity", "ACTIVITY", /Download events/],
    ["logins", "LOGINS", /Download sign-ins/],
    ["visits", "VISITS", /Download visit steps/],
  ])("%s downloads %s for the chosen period", async (tab, dataset, button) => {
    answers["/export"] = csv(false);
    let name = "";
    const click = vi.spyOn(HTMLAnchorElement.prototype, "click").mockImplementation(function (
      this: HTMLAnchorElement,
    ) {
      name = this.download;
    });
    open(`tab=${tab}&period=custom&from=2026-12-27&to=2026-12-28`);
    fireEvent.click(await screen.findByRole("button", { name: button }));
    expect(await screen.findByText("The file was downloaded.")).toBeInTheDocument();
    expect(lastCall("/export").get("dataset")).toBe(dataset);
    expect(name).toBe(`skinora-${dataset.toLowerCase()}-2026-12-27_2026-12-28.csv`);
    click.mockRestore();
  });

  it("warns when the file was cut, and when it failed", async () => {
    const click = vi
      .spyOn(HTMLAnchorElement.prototype, "click")
      .mockImplementation(() => undefined);
    answers["/export"] = csv(true);
    open("tab=logins");
    const button = await screen.findByRole("button", { name: /Download sign-ins/ });
    fireEvent.click(button);
    expect(await screen.findByText(/is not complete/)).toBeInTheDocument();
    answers["/export"] = fail(500, "INTERNAL_ERROR");
    await waitFor(() => expect(button).toBeEnabled());
    fireEvent.click(button);
    expect(await screen.findByText(/could not be prepared/)).toBeInTheDocument();
    click.mockRestore();
  });
});
