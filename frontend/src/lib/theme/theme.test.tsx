import { afterEach, describe, expect, it, vi } from "vitest";
import { act } from "react";
import { hydrateRoot } from "react-dom/client";
import { renderToString } from "react-dom/server";
import { NextIntlClientProvider } from "next-intl";
import messages from "@/i18n/messages/en.json";
import { ThemeToggle } from "@/components/ui/ThemeToggle";
import { SiteStateProvider } from "@/lib/site/SiteState";
import { defaultTheme, parseTheme, type Theme } from "./theme";

describe("default theme (T208 kriter 3)", () => {
  it("is light only while the marketplace is open; a saved choice always stands", () => {
    expect(defaultTheme(false)).toBe("dark");
    expect(defaultTheme(true)).toBe("light");
    for (const open of [true, false]) {
      expect(parseTheme("dark", defaultTheme(open))).toBe("dark");
      expect(parseTheme("light", defaultTheme(open))).toBe("light");
      expect(parseTheme("other", defaultTheme(open))).toBe(defaultTheme(open));
    }
  });
});

describe("theme toggle", () => {
  afterEach(() => {
    delete document.documentElement.dataset.theme;
    document.body.innerHTML = "";
    vi.restoreAllMocks();
  });

  it.each<Theme>(["light", "dark"])("hydrates %s without a warning or a change", async (theme) => {
    const complaints = vi.spyOn(console, "error").mockImplementation(() => {});
    const app = (
      <NextIntlClientProvider locale="en" messages={messages} timeZone="UTC">
        <SiteStateProvider marketplaceOpen={theme === "light"} initialTheme={theme}>
          <ThemeToggle />
        </SiteStateProvider>
      </NextIntlClientProvider>
    );
    document.documentElement.dataset.theme = theme;
    const container = document.createElement("div");
    document.body.append(container);
    container.innerHTML = renderToString(app);
    const current = () =>
      container.querySelector("[data-theme-current]")?.getAttribute("data-theme-current");
    expect(current()).toBe(theme);

    const recovered = vi.fn();
    const root = await act(async () =>
      hydrateRoot(container, app, { onRecoverableError: recovered }),
    );
    expect(current()).toBe(theme);
    expect(recovered).not.toHaveBeenCalled();
    expect(complaints).not.toHaveBeenCalled();
    act(() => root.unmount());
  });
});
