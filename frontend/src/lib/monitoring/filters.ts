/** T172s — shapes the monitoring filters accept; anything else is not sent. */

export function isSteamId(value: string | undefined): value is string {
  return /^\d{17}$/.test(value ?? "");
}

export function isGuid(value: string | undefined): value is string {
  return /^[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}$/i.test(value ?? "");
}
