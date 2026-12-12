"use client";

import { useEffect, useRef, useState } from "react";
import { useQueryClient } from "@tanstack/react-query";
import { useTranslations } from "next-intl";
import { TelegramConnectResponse, getAccountSettings } from "@/lib/api/settings";
import { Send } from "lucide-react";
import { buttonClasses } from "@/components/ui/Button";
import { cn } from "@/lib/utils/cn";

export interface TelegramConnectModalProps {
  open: boolean;
  payload: TelegramConnectResponse | null;
  onClose: () => void;
}

interface TelegramConnectModalBodyProps {
  payload: TelegramConnectResponse;
  onClose: () => void;
  onCopied: () => void;
  onConnected: () => void;
}

/**
 * 04 §7.6 Telegram bağlama akışı (5 adım). Modal kullanıcıya doğrulama
 * kodu + bot link gösterir. Backend webhook (W1) `/start {code}` komutunu
 * aldığında bağlantı kurulur; UI manuel "Kontrol Et" ile settings refetch
 * eder (SignalR `TelegramConnected` push T96 forward-deferred).
 *
 * Body, payload `null` değilken ayrı bir component'e ayrılmış — modal
 * kapalıyken `<dialog>` içine hiçbir state render etmiyoruz (CancelModal
 * paterni).
 */
function TelegramConnectModalBody({
  payload,
  onClose,
  onCopied,
  onConnected,
}: TelegramConnectModalBodyProps) {
  const t = useTranslations("settings.linkedAccounts.telegram.modal");
  const queryClient = useQueryClient();
  const [copied, setCopied] = useState(false);
  const [checking, setChecking] = useState(false);
  const [stillNotConnected, setStillNotConnected] = useState(false);

  async function handleCopy(text: string) {
    try {
      await navigator.clipboard.writeText(text);
      setCopied(true);
      onCopied();
      window.setTimeout(() => setCopied(false), 2000);
    } catch {
      /* Clipboard unavailable — fall back to manual selection */
    }
  }

  async function handleCheck() {
    setChecking(true);
    setStillNotConnected(false);
    try {
      const fresh = await getAccountSettings();
      queryClient.setQueryData(["users", "me", "settings"], fresh);
      if (fresh.notifications.telegram.connected) {
        onConnected();
      } else {
        setStillNotConnected(true);
      }
    } finally {
      setChecking(false);
    }
  }

  // TelegramLinkInstructionMismatch — webhook yalnız "/start <kod>" kabul eder.
  // Derin bağlantı (?start=) Telegram'da "Başlat"a basınca bu komutu kendisi
  // gönderir; elle yazacak kullanıcıya da komutun tamamı gösterilir.
  const startCommand = `/start ${payload.verificationCode}`;
  const deepLink = withStartParam(payload.botUrl, payload.verificationCode);

  return (
    <div className="flex flex-col gap-5 p-6">
      <div className="flex items-start gap-3">
        <span
          aria-hidden="true"
          className="flex h-10 w-10 flex-none items-center justify-center rounded-[var(--radius-control)] bg-accent-soft text-accent-text"
        >
          <Send className="h-[18px] w-[18px]" />
        </span>
        <div>
          <h2 id="telegram-modal-title" className="text-lg font-semibold text-fg">
            {t("title")}
          </h2>
          <p className="mt-0.5 text-sm text-fg-muted">{t("lead")}</p>
        </div>
      </div>

      <ol className="space-y-3 text-sm text-fg">
        {[t("steps.openBot"), t("steps.pressStart"), t("steps.check")].map((text, i) => (
          <li key={i} className="flex gap-3">
            <span className="num flex h-6 w-6 flex-none items-center justify-center rounded-full bg-surface-2 text-xs font-semibold text-fg-muted">
              {i + 1}
            </span>
            <span className="pt-0.5">{text}</span>
          </li>
        ))}
      </ol>

      <a
        href={deepLink}
        target="_blank"
        rel="noopener noreferrer"
        className={buttonClasses({ variant: "primary", size: "lg", className: "w-full gap-2" })}
      >
        <Send className="h-4 w-4" aria-hidden="true" />
        {t("openBot")}
      </a>

      <div className="rounded-[var(--radius-control)] border border-line bg-surface-2/60 p-3">
        <div className="text-xs font-medium text-fg-subtle">{t("manualLabel")}</div>
        <div className="mt-1.5 flex items-center gap-2">
          <code className="num flex-1 truncate rounded-md bg-surface px-2 py-1.5 font-mono text-sm text-fg">
            {startCommand}
          </code>
          <button
            type="button"
            onClick={() => void handleCopy(startCommand)}
            className={buttonClasses({ variant: "secondary", size: "sm" })}
          >
            {copied ? t("copied") : t("copy")}
          </button>
        </div>
        <div className="mt-1.5 text-xs text-fg-subtle">
          {t("expiresIn", { seconds: payload.expiresIn })}
        </div>
      </div>

      {stillNotConnected && (
        <p className="rounded-[var(--radius-control)] bg-warning-soft px-3 py-2 text-sm text-warning-text">
          {t("stillNotConnected")}
        </p>
      )}

      <div className="flex justify-between gap-2">
        <button type="button" onClick={onClose} className={buttonClasses({ variant: "ghost" })}>
          {t("dismiss")}
        </button>
        <button
          type="button"
          onClick={handleCheck}
          disabled={checking}
          className={buttonClasses({ variant: "secondary" })}
        >
          {checking ? t("checking") : t("check")}
        </button>
      </div>
    </div>
  );
}

/** `https://t.me/Bot` + kod → `https://t.me/Bot?start=<kod>`; bozuk adreste olduğu gibi döner. */
export function withStartParam(botUrl: string, code: string): string {
  try {
    const url = new URL(botUrl);
    url.searchParams.set("start", code);
    return url.toString();
  } catch {
    return botUrl;
  }
}

export function TelegramConnectModal({ open, payload, onClose }: TelegramConnectModalProps) {
  const dialogRef = useRef<HTMLDialogElement>(null);

  useEffect(() => {
    const dialog = dialogRef.current;
    if (!dialog) return;
    if (open && payload && !dialog.open) {
      dialog.showModal();
    } else if (!open && dialog.open) {
      dialog.close();
    }
  }, [open, payload]);

  useEffect(() => {
    const dialog = dialogRef.current;
    if (!dialog) return;
    const handleCancel = (e: Event) => {
      e.preventDefault();
      onClose();
    };
    dialog.addEventListener("cancel", handleCancel);
    return () => dialog.removeEventListener("cancel", handleCancel);
  }, [onClose]);

  return (
    <dialog
      ref={dialogRef}
      className={cn("w-full max-w-md rounded-[var(--radius-card)] p-0")}
      aria-labelledby="telegram-modal-title"
    >
      {open && payload && (
        <TelegramConnectModalBody
          payload={payload}
          onClose={onClose}
          onCopied={() => {
            /* placeholder for analytics */
          }}
          onConnected={onClose}
        />
      )}
    </dialog>
  );
}
