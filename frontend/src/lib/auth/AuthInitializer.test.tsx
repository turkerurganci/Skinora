import { cleanup, render } from "@testing-library/react";
import { NextIntlClientProvider } from "next-intl";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { afterEach, expect, it, vi } from "vitest";
import { AuthInitializer } from "./AuthInitializer";

const { stop, startTokenRenewal } = vi.hoisted(() => {
  const stop = vi.fn();
  return { stop, startTokenRenewal: vi.fn(() => stop) };
});
vi.mock("./tokenRenewal", () => ({ startTokenRenewal }));

afterEach(cleanup);

/** T172s — without this one line a visitor returning to an open tab stays anonymous. */
it("renews expired sessions for as long as the app is mounted", () => {
  const { unmount } = render(
    <QueryClientProvider client={new QueryClient()}>
      <NextIntlClientProvider locale="en" messages={{}}>
        <AuthInitializer />
      </NextIntlClientProvider>
    </QueryClientProvider>,
  );
  expect(startTokenRenewal).toHaveBeenCalledTimes(1);
  expect(stop).not.toHaveBeenCalled();
  unmount();
  expect(stop).toHaveBeenCalledTimes(1);
});
