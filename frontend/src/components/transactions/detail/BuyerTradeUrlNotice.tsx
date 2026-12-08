"use client";

import { useState } from "react";
import { useTranslations } from "next-intl";
import { ApiError } from "@/lib/api/client";
import { updateBuyerTradeUrl } from "@/lib/api/transactions";
import { tDynamic } from "@/lib/i18n/dynamicKey";
import { cn } from "@/lib/utils/cn";

export interface BuyerTradeUrlNoticeProps {
  transactionId: string;
  isSuspended: boolean;
  onSaved: () => void;
}

/**
 * T172g (07 §7.6c, kabul kriteri 7) — Steam rejected the trade link the buyer
 * gave at acceptance (they regenerated it). The platform reads the buyer's
 * trade-offer inventory and builds the seller's delivery link from that one
 * column, so delivery checks and payout wait until the buyer saves the new
 * link here.
 *
 * Rendered from the detail envelope's `buyerTradeUrlInvalidSince` (buyer's
 * view only; the server suppresses it wherever the endpoint would refuse).
 * Not the profile's trade-URL section: that one writes the profile, this one
 * writes the transaction, and the two must not be confused.
 */
export function BuyerTradeUrlNotice({
  transactionId,
  isSuspended,
  onSaved,
}: BuyerTradeUrlNoticeProps) {
  const t = useTranslations("transactionDetail.actions.buyerTradeUrlInvalid");
  const [value, setValue] = useState("");
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const disabled = isSuspended || saving;

  async function handleSubmit(e: React.FormEvent) {
    e.preventDefault();
    if (disabled || !value.trim()) return;
    setSaving(true);
    setError(null);
    try {
      await updateBuyerTradeUrl(transactionId, value.trim());
      setValue("");
      onSaved();
    } catch (err) {
      setError(
        err instanceof ApiError
          ? tDynamic(t, `errors.${err.code}`, t("errors.generic"))
          : t("errors.generic"),
      );
    } finally {
      setSaving(false);
    }
  }

  return (
    <div
      className="space-y-3 rounded-md border border-amber-300 bg-amber-50 p-3"
      role="status"
      data-testid="buyer-trade-url-invalid"
    >
      <p className="text-sm font-semibold text-amber-900">{t("title")}</p>
      <p className="text-sm text-amber-900">{t("body")}</p>
      <form onSubmit={(e) => void handleSubmit(e)} className="space-y-2">
        <label className="block">
          <span className="mb-1 block text-xs font-medium text-gray-700">{t("label")}</span>
          <input
            type="url"
            inputMode="url"
            value={value}
            onChange={(e) => setValue(e.target.value)}
            placeholder="https://steamcommunity.com/tradeoffer/new/?partner=...&token=..."
            disabled={disabled}
            data-testid="buyer-trade-url-input"
            aria-invalid={error ? true : undefined}
            className={cn(
              "w-full rounded-md border bg-white px-3 py-2 text-sm",
              "focus:outline-none focus:ring-1",
              error
                ? "border-red-400 focus:border-red-500 focus:ring-red-500"
                : "border-gray-300 focus:border-blue-500 focus:ring-blue-500",
            )}
          />
        </label>
        <p className="text-xs text-gray-600">
          {t("whereToFind")}{" "}
          <a
            href="https://steamcommunity.com/id/me/tradeoffers/privacy"
            target="_blank"
            rel="noopener noreferrer"
            className="font-medium text-blue-600 hover:underline"
          >
            {t("whereToFindLink")}
            <span aria-hidden="true"> ↗</span>
          </a>
        </p>
        <button
          type="submit"
          disabled={disabled || !value.trim()}
          aria-busy={saving || undefined}
          data-testid="buyer-trade-url-save"
          className="w-full rounded-md bg-blue-600 px-4 py-2 text-sm font-semibold text-white shadow-sm hover:bg-blue-700 disabled:cursor-not-allowed disabled:opacity-50 sm:w-auto"
        >
          {saving ? t("saving") : t("save")}
        </button>
      </form>
      {error && (
        <p
          className="rounded-md border border-red-200 bg-red-50 p-2 text-sm text-red-700"
          role="alert"
          data-testid="buyer-trade-url-error"
        >
          {error}
        </p>
      )}
    </div>
  );
}
