"use client";

import { useTranslations } from "next-intl";
import { BuyerIdentificationMethod } from "@/types/enums";
import { cn } from "@/lib/utils/cn";

export interface Step3BuyerProps {
  method: BuyerIdentificationMethod;
  buyerSteamId: string;
  steamIdError: string | null;
  openLinkEnabled: boolean;
  onChangeMethod: (value: BuyerIdentificationMethod) => void;
  onChangeBuyerSteamId: (value: string) => void;
}

export function Step3Buyer({
  method,
  buyerSteamId,
  steamIdError,
  openLinkEnabled,
  onChangeMethod,
  onChangeBuyerSteamId,
}: Step3BuyerProps) {
  const t = useTranslations("newTransaction.step3");

  return (
    <div className="space-y-5">
      <h2 className="text-lg font-semibold text-fg">{t("title")}</h2>

      <fieldset className="space-y-3">
        <legend className="text-sm font-medium text-fg">{t("buyer.label")}</legend>

        <label className="flex items-start gap-3 rounded-[var(--radius-control)] border border-line bg-surface p-3 hover:border-line-strong">
          <input
            type="radio"
            name="buyerMethod"
            checked={method === BuyerIdentificationMethod.STEAM_ID}
            onChange={() => onChangeMethod(BuyerIdentificationMethod.STEAM_ID)}
            className="mt-1"
          />
          <div className="flex-1">
            <p className="text-sm font-medium text-fg">{t("buyer.steamId.title")}</p>
            <p className="text-xs text-fg-muted">{t("buyer.steamId.description")}</p>
          </div>
        </label>

        <label
          className={cn(
            "flex items-start gap-3 rounded-[var(--radius-control)] border bg-surface p-3",
            openLinkEnabled
              ? "border-line hover:border-line-strong"
              : "cursor-not-allowed border-line opacity-60",
          )}
        >
          <input
            type="radio"
            name="buyerMethod"
            checked={method === BuyerIdentificationMethod.OPEN_LINK}
            disabled={!openLinkEnabled}
            onChange={() => onChangeMethod(BuyerIdentificationMethod.OPEN_LINK)}
            className="mt-1"
          />
          <div className="flex-1">
            <p className="text-sm font-medium text-fg">{t("buyer.openLink.title")}</p>
            <p className="text-xs text-fg-muted">
              {openLinkEnabled ? t("buyer.openLink.description") : t("buyer.openLink.disabled")}
            </p>
          </div>
        </label>
      </fieldset>

      {method === BuyerIdentificationMethod.STEAM_ID && (
        <div className="space-y-1">
          <label htmlFor="buyerSteamId" className="text-sm font-medium text-fg">
            {t("buyer.steamId.inputLabel")}
          </label>
          <input
            id="buyerSteamId"
            type="text"
            inputMode="numeric"
            value={buyerSteamId}
            onChange={(e) => onChangeBuyerSteamId(e.target.value.trim())}
            placeholder="76561198XXXXXXXXX"
            autoComplete="off"
            spellCheck={false}
            className={cn(
              "w-full rounded-[var(--radius-control)] border bg-surface px-3 py-2 font-mono text-sm focus:outline-none focus:ring-2",
              steamIdError
                ? "border-danger/30 focus:ring-danger/30"
                : "border-line-strong focus:ring-accent/25",
            )}
            aria-invalid={steamIdError ? "true" : undefined}
            aria-describedby="buyerSteamId-hint"
          />
          <p id="buyerSteamId-hint" className="text-xs text-fg-subtle">
            {t("buyer.steamId.hint")}
          </p>
          {steamIdError && <p className="text-xs text-danger-text">{steamIdError}</p>}
        </div>
      )}
    </div>
  );
}
