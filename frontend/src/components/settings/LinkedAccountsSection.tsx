"use client";

import { useState } from "react";
import { useQueryClient } from "@tanstack/react-query";
import { useTranslations } from "next-intl";
import { ApiError } from "@/lib/api/client";
import {
  AccountSettings,
  TelegramConnectResponse,
  connectDiscord,
  connectTelegram,
  disconnectDiscord,
  disconnectTelegram,
} from "@/lib/api/settings";
import { TelegramConnectModal } from "./TelegramConnectModal";

export interface LinkedAccountsSectionProps {
  settings: AccountSettings;
}

interface AccountRowProps {
  channel: "TELEGRAM" | "DISCORD";
  label: string;
  username: string | null;
  connected: boolean;
  /** T165 — false: the deployment cannot send on this channel; connecting is off. */
  available: boolean;
  unavailableLabel: string;
  connecting: boolean;
  disconnecting: boolean;
  connectLabel: string;
  disconnectLabel: string;
  connectingLabel: string;
  disconnectingLabel: string;
  connectedBadge: string;
  notConnectedBadge: string;
  onConnect: () => void;
  onDisconnect: () => void;
}

function AccountRow({
  channel,
  label,
  username,
  connected,
  available,
  unavailableLabel,
  connecting,
  disconnecting,
  connectLabel,
  disconnectLabel,
  connectingLabel,
  disconnectingLabel,
  connectedBadge,
  notConnectedBadge,
  onConnect,
  onDisconnect,
}: AccountRowProps) {
  return (
    <div className="flex items-center justify-between gap-4 py-3">
      <div className="flex-1">
        <div className="font-medium text-fg">{label}</div>
        <div className="text-sm">
          {connected ? (
            <span className="text-success-text">
              {connectedBadge}
              {username && <span className="ml-2 text-fg-muted">{username}</span>}
            </span>
          ) : (
            <span className="text-fg-subtle">{notConnectedBadge}</span>
          )}
        </div>
        {!available && <div className="mt-1 text-xs text-fg-subtle">{unavailableLabel}</div>}
      </div>
      {connected ? (
        <button
          type="button"
          data-track="ACCOUNT_UNLINK"
          data-track-detail={channel}
          onClick={onDisconnect}
          disabled={disconnecting}
          className="rounded-[var(--radius-control)] border border-danger/30 bg-surface px-3 py-2 text-sm font-medium text-danger-text hover:bg-danger-soft disabled:opacity-50"
        >
          {disconnecting ? disconnectingLabel : disconnectLabel}
        </button>
      ) : (
        <button
          type="button"
          data-track="ACCOUNT_LINK"
          data-track-detail={channel}
          onClick={onConnect}
          disabled={connecting || !available}
          className="rounded-[var(--radius-control)] bg-accent px-4 h-10 text-sm font-medium text-accent-fg transition-colors hover:bg-accent-hover disabled:cursor-not-allowed disabled:opacity-45"
        >
          {connecting ? connectingLabel : connectLabel}
        </button>
      )}
    </div>
  );
}

/**
 * 04 §7.6 Bağlı Hesaplar. Telegram bağlama: modal içinde kod + bot link.
 * Discord bağlama: `window.location.assign(discordAuthUrl)` ile redirect;
 * dönüş `/settings?discord=connected|error&reason=...` page-level handler'da
 * okunur (T93 re-auth pattern'i ile birebir tutarlı).
 *
 * T165 — `available=false` (kanal bu kurulumda kapalı ya da yapılandırılmamış):
 * bağlama düğmesi devre dışı ve not gösterilir. Discord üretimde kapalıdır
 * (proje sahibi kararı 2026-10-21); bağlı olmayan kullanıcıya satırı hiç
 * gösterilmez, eskiden bağlamış olan bağlantısını kaldırabilsin diye görür.
 */
export function LinkedAccountsSection({ settings }: LinkedAccountsSectionProps) {
  const t = useTranslations("settings.linkedAccounts");
  const queryClient = useQueryClient();

  const [telegramConnecting, setTelegramConnecting] = useState(false);
  const [telegramDisconnecting, setTelegramDisconnecting] = useState(false);
  const [discordConnecting, setDiscordConnecting] = useState(false);
  const [discordDisconnecting, setDiscordDisconnecting] = useState(false);

  const [telegramModalOpen, setTelegramModalOpen] = useState(false);
  const [telegramPayload, setTelegramPayload] = useState<TelegramConnectResponse | null>(null);

  const [error, setError] = useState<string | null>(null);

  function invalidate() {
    return queryClient.invalidateQueries({ queryKey: ["users", "me", "settings"] });
  }

  async function handleTelegramConnect() {
    setTelegramConnecting(true);
    setError(null);
    try {
      const payload = await connectTelegram();
      setTelegramPayload(payload);
      setTelegramModalOpen(true);
    } catch (err) {
      setError(
        err instanceof ApiError && err.code === "CHANNEL_UNAVAILABLE"
          ? t("unavailable")
          : t("errors.telegramConnect"),
      );
    } finally {
      setTelegramConnecting(false);
    }
  }

  async function handleTelegramDisconnect() {
    setTelegramDisconnecting(true);
    setError(null);
    try {
      await disconnectTelegram();
      await invalidate();
    } catch {
      setError(t("errors.telegramDisconnect"));
    } finally {
      setTelegramDisconnecting(false);
    }
  }

  async function handleDiscordConnect() {
    setDiscordConnecting(true);
    setError(null);
    try {
      const result = await connectDiscord();
      if (typeof window !== "undefined") {
        window.location.assign(result.discordAuthUrl);
      }
    } catch (err) {
      setError(
        err instanceof ApiError && err.code === "CHANNEL_UNAVAILABLE"
          ? t("unavailable")
          : t("errors.discordConnect"),
      );
      setDiscordConnecting(false);
    }
  }

  async function handleDiscordDisconnect() {
    setDiscordDisconnecting(true);
    setError(null);
    try {
      await disconnectDiscord();
      await invalidate();
    } catch {
      setError(t("errors.discordDisconnect"));
    } finally {
      setDiscordDisconnecting(false);
    }
  }

  const discordAvailable = settings.notifications.discord.available !== false;
  // T165 — production Discord is off: no row unless the user is still connected.
  const showDiscord = discordAvailable || settings.notifications.discord.connected;

  function handleTelegramModalClose() {
    setTelegramModalOpen(false);
    void invalidate();
  }

  return (
    <section className="surface-card p-5 sm:p-6">
      <h2 className="mb-4 text-lg font-semibold text-fg">{t("title")}</h2>

      <div className="divide-y divide-line">
        <AccountRow
          channel="TELEGRAM"
          label={t("telegram.label")}
          username={settings.notifications.telegram.username}
          connected={settings.notifications.telegram.connected}
          available={settings.notifications.telegram.available !== false}
          unavailableLabel={t("unavailable")}
          connecting={telegramConnecting}
          disconnecting={telegramDisconnecting}
          connectLabel={t("connect")}
          disconnectLabel={t("disconnect")}
          connectingLabel={t("connecting")}
          disconnectingLabel={t("disconnecting")}
          connectedBadge={t("status.connected")}
          notConnectedBadge={t("status.notConnected")}
          onConnect={handleTelegramConnect}
          onDisconnect={handleTelegramDisconnect}
        />
        {showDiscord && (
          <AccountRow
            channel="DISCORD"
            label={t("discord.label")}
            username={settings.notifications.discord.username}
            connected={settings.notifications.discord.connected}
            available={discordAvailable}
            unavailableLabel={t("unavailable")}
            connecting={discordConnecting}
            disconnecting={discordDisconnecting}
            connectLabel={t("connect")}
            disconnectLabel={t("disconnect")}
            connectingLabel={t("connecting")}
            disconnectingLabel={t("disconnecting")}
            connectedBadge={t("status.connected")}
            notConnectedBadge={t("status.notConnected")}
            onConnect={handleDiscordConnect}
            onDisconnect={handleDiscordDisconnect}
          />
        )}
      </div>

      {error && (
        <p className="mt-3 rounded-[var(--radius-control)] bg-danger-soft px-3 py-2 text-sm text-danger-text">
          {error}
        </p>
      )}

      <TelegramConnectModal
        open={telegramModalOpen}
        payload={telegramPayload}
        onClose={handleTelegramModalClose}
      />
    </section>
  );
}
