import { describe, it, expect } from "vitest";
import { withStartParam } from "./TelegramConnectModal";

/**
 * TelegramLinkInstructionMismatch — the webhook only accepts "/start <code>",
 * so the bot link must carry the code as Telegram's `start` parameter.
 */
describe("withStartParam", () => {
  it("adds the code as the start parameter", () => {
    expect(withStartParam("https://t.me/SkinoraBot", "SKN-ABC123")).toBe(
      "https://t.me/SkinoraBot?start=SKN-ABC123",
    );
  });

  it("returns a malformed bot url unchanged", () => {
    expect(withStartParam("not a url", "SKN-ABC123")).toBe("not a url");
  });
});
