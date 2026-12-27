/**
 * T172s — the ONE catalogue of user actions the visit log may record.
 *
 * An element opts in with `data-track="KEY"` (optionally `data-track-detail`,
 * a network, channel or language code). Only the key travels: never what was
 * typed, copied or shown. `actionKeys.test.ts` fails for a key no element uses
 * and for an element whose key is not listed; the backend holds the same list.
 */
export const ACTION_KEYS = [
  "SIGN_IN_STEAM",
  "SIGN_OUT",
  "TOS_ACCEPT",
  "TOS_DECLINE_OPEN",
  "AUTHENTICATOR_RECHECK",
  "TX_CREATE_ITEM_SELECT",
  "TX_CREATE_ITEM_NEXT",
  "TX_CREATE_NETWORK_TOGGLE",
  "TX_CREATE_PRICE_NEXT",
  "TX_CREATE_BUYER_NEXT",
  "TX_CREATE_BACK",
  "TX_CREATE_SUBMIT",
  "INVITE_LINK_COPY",
  "TX_ACCEPT_NETWORK",
  "TX_ACCEPT_SUBMIT",
  "SELLER_READY_CONFIRM",
  "PAYMENT_ADDRESS_COPY",
  "PAYMENT_AMOUNT_COPY",
  "TRADE_OFFER_OPEN",
  "RECEIPT_OPEN",
  "RECEIPT_CONFIRM",
  "TX_CANCEL_OPEN",
  "TX_CANCEL_CONFIRM",
  "DISPUTE_OPEN",
  "DISPUTE_SUBMIT",
  "DISPUTE_TX_HASH_SUBMIT",
  "DISPUTE_ESCALATE",
  "TRADE_URL_SAVE",
  "WALLET_CHANGE_START",
  "WALLET_ADDRESS_CONFIRM",
  "EMAIL_SAVE",
  "EMAIL_VERIFY_SEND",
  "EMAIL_VERIFY_CONFIRM",
  "NOTIFICATION_CHANNEL_TOGGLE",
  "ACCOUNT_LINK",
  "ACCOUNT_UNLINK",
  "NOTIFICATIONS_READ_ALL",
  "LANGUAGE_CHANGE",
  "THEME_CHANGE",
  "SUPPORT_CONTACT",
  "ACCOUNT_DEACTIVATE",
  "ACCOUNT_DELETE",
] as const;

export type ActionKey = (typeof ACTION_KEYS)[number];

export function isActionKey(value: string | null | undefined): value is ActionKey {
  return !!value && (ACTION_KEYS as readonly string[]).includes(value);
}
