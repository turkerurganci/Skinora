import { describe, it, expect, vi, afterEach } from "vitest";
import { cleanup, fireEvent, screen } from "@testing-library/react";
import { ToastProvider } from "@/components/common";
import { ApiError } from "@/lib/api/client";
import type { AdminSettingItem } from "@/lib/api/admin";
import { SettingRow } from "./SettingRow";
import { renderWithProviders } from "./walletTestUtils";

/**
 * T229 — two admins change a setting at once (07 §9.9, 409
 * SETTING_CHANGED_CONCURRENTLY). The one whose change was not saved reads why, in
 * the language of the screen; any other refusal keeps the server's message.
 */

const mocks = vi.hoisted(() => ({ updateAdminSetting: vi.fn() }));

vi.mock("@/lib/api/admin", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@/lib/api/admin")>()),
  updateAdminSetting: mocks.updateAdminSetting,
}));

afterEach(() => {
  cleanup();
  vi.clearAllMocks();
});

const setting: AdminSettingItem = {
  key: "platform.maintenance.active",
  value: "false",
  category: "platform_maintenance",
  label: "Bakım modu",
  description: null,
  unit: null,
  valueType: "boolean",
  isEditable: true,
};

async function saveFailingWith(status: number, code: string) {
  mocks.updateAdminSetting.mockRejectedValue(
    new ApiError({ code, message: `server: ${code}`, details: null }, "trace", status),
  );
  renderWithProviders(
    <ToastProvider>
      <SettingRow setting={setting} />
    </ToastProvider>,
  );
  fireEvent.click(screen.getByRole("button", { name: "Edit" }));
  fireEvent.change(screen.getByRole("combobox"), { target: { value: "true" } });
  fireEvent.click(screen.getByRole("button", { name: "Save" }));
}

describe("SettingRow — another admin was faster", () => {
  it("says that nothing was saved and shows the current value", async () => {
    await saveFailingWith(409, "SETTING_CHANGED_CONCURRENTLY");

    expect(
      await screen.findByText(/Another admin changed this setting.*not saved.*Current value: Off/),
    ).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Save" })).toBeInTheDocument();
  });

  it("keeps the server's message for any other refusal", async () => {
    await saveFailingWith(400, "VALIDATION_ERROR");

    expect(await screen.findByText("server: VALIDATION_ERROR")).toBeInTheDocument();
  });
});
