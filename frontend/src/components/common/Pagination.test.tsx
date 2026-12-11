import { describe, it, expect } from "vitest";
import { render, screen } from "@testing-library/react";
import { NextIntlClientProvider } from "next-intl";
import { Pagination } from "@/components/common/Pagination";
import { pageCountOf } from "@/types/api";

const messages = { pagination: { ariaLabel: "Pages", previous: "Previous", next: "Next" } };

function renderPager(totalPages: number, currentPage = 1) {
  return render(
    <NextIntlClientProvider locale="en" messages={messages}>
      <Pagination currentPage={currentPage} totalPages={totalPages} onPageChange={() => {}} />
    </NextIntlClientProvider>,
  );
}

describe("pageCountOf", () => {
  it("computes the page count from totalCount and pageSize (backend sends no totalPages)", () => {
    expect(pageCountOf({ totalCount: 38, pageSize: 20 })).toBe(2);
    expect(pageCountOf({ totalCount: 40, pageSize: 20 })).toBe(2);
    expect(pageCountOf({ totalCount: 0, pageSize: 20 })).toBe(0);
    expect(pageCountOf(undefined)).toBe(0);
  });
});

describe("Pagination", () => {
  it("renders no pager for an invalid page count (old empty-button bug)", () => {
    const { container } = renderPager(undefined as unknown as number);
    expect(container.querySelector("nav")).toBeNull();
  });

  it("renders every page button with its number and enables next on page 1", () => {
    renderPager(2);
    const pageButtons = screen.getAllByRole("button").filter((b) => !b.getAttribute("aria-label"));
    expect(pageButtons.map((b) => b.textContent)).toEqual(["1", "2"]);
    expect(screen.getByRole("button", { name: "Next" })).toBeEnabled();
    expect(screen.getByRole("button", { name: "Previous" })).toBeDisabled();
  });
});
