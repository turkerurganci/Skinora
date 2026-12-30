"use client";

import { useState } from "react";
import { cn } from "@/lib/utils/cn";

/**
 * T172i — eşya görseli (kriter 2). Nadirlik ışığı arkadan yumuşak ışıma;
 * görsel yoksa ya da yüklenemezse silah sınıfı silueti. Kırık resim hiçbir
 * yerde görünmez (tur Orta 25).
 *
 * Nadirlik ve sınıf, Steam'in `type` metninden ("StatTrak™ Covert Rifle") ve
 * addan ("★ Karambit") çıkarılır; ayrı alan yok. Bulunamazsa nötr ışık.
 */

const RARITY: Array<[RegExp, string]> = [
  [/contraband/i, "#E4AE39"],
  [/covert|extraordinary/i, "#EB4B4B"],
  [/classified/i, "#D32CE6"],
  [/restricted/i, "#8847FF"],
  [/mil-spec/i, "#4B69FF"],
  [/industrial/i, "#5E98D9"],
  [/consumer|base grade/i, "#B0C3D9"],
];

export type WeaponClass = "knife" | "glove" | "rifle" | "sniper" | "pistol" | "smg" | "other";

const RIFLE = /\b(ak-47|m4a4|m4a1|famas|galil|aug|sg 553|rifle)\b/i;
const SNIPER = /\b(awp|ssg 08|scar-20|g3sg1|sniper)\b/i;
const PISTOL =
  /\b(glock|usp|p2000|p250|five-seven|tec-9|cz75|desert eagle|deagle|r8|dual berettas|pistol)\b/i;
const SMG =
  /\b(mp9|mp7|mp5|mac-10|ump-45|p90|pp-bizon|smg|nova|xm1014|mag-7|sawed-off|negev|m249)\b/i;

export function weaponClassOf(name: string, type?: string): WeaponClass {
  const text = `${name} ${type ?? ""}`;
  if (/glove|wraps/i.test(text)) return "glove";
  if (/★|knife|bayonet|karambit|daggers/i.test(text)) return "knife";
  if (SNIPER.test(text)) return "sniper";
  if (RIFLE.test(text)) return "rifle";
  if (PISTOL.test(text)) return "pistol";
  if (SMG.test(text)) return "smg";
  return "other";
}

export function rarityColorOf(name: string, type?: string): string | null {
  const text = `${type ?? ""}`;
  for (const [re, color] of RARITY) if (re.test(text)) return color;
  if (/★/.test(name)) return "#E4AE39";
  return null;
}

const SILHOUETTE: Record<WeaponClass, string> = {
  rifle: "M4 27h6l2-3h17l1-2h9l1 2h14l2-2h4v4l-8 1-1 2h-8l-3 7h-6l2-7h-6l-3 3h-6l-1-3H12l-3 4H4z",
  sniper: "M2 28h10l2-2h20l1-2h6l1 2h18l2-1h3v3l-7 1-1 2h-9l-3 6h-5l2-6h-9l-2 2h-8l-1-2H9l-3 3H2z",
  pistol: "M18 22h28l2 2v4H36l-2 2v1h-4l-2 9h-8l3-11h-5z",
  smg: "M8 25h12l2-2h16l1 2h12l2-2h3v4l-6 1-1 2h-6l-2 7h-6l1-7h-5l-2 2h-6l-1-2h-6l-3 3H8z",
  knife: "M10 36c10-2 22-8 34-18l6-3-2 6c-10 10-22 16-34 19l-2 3-4-2 2-5z",
  glove:
    "M24 40V24c0-2 3-2 3 0v-6c0-2 3-2 3 0v-2c0-2 3-2 3 0v2c0-2 3-2 3 0v10l3-3c2-2 4 0 3 2l-6 9v4z",
  other: "M18 20h28v22H18zM24 14h16v6H24z",
};

export interface ItemImageProps {
  src?: string | null;
  name: string;
  type?: string;
  size?: "xs" | "sm" | "md" | "lg" | "xl";
  /**
   * T208 (04 §11.9) — `stage`: pazar yerinin nötr zemini; ışık ve alt şerit yok,
   * çerçeve yok, boyutu `className` verir. Varsayılan P2P görünüşüdür.
   */
  backdrop?: "rarity" | "stage";
  className?: string;
}

const SIZE: Record<NonNullable<ItemImageProps["size"]>, string> = {
  xs: "h-10 w-14",
  sm: "h-14 w-20",
  md: "h-24 w-full",
  lg: "h-40 w-full",
  xl: "h-56 w-full sm:h-72",
};

export function ItemImage({
  src,
  name,
  type,
  size = "md",
  backdrop = "rarity",
  className,
}: ItemImageProps) {
  const [failed, setFailed] = useState(false);
  const rarity = rarityColorOf(name, type);
  const glow = rarity ?? "var(--sk-accent)";
  const showImage = !!src && !failed;
  const wc = weaponClassOf(name, type);
  const stage = backdrop === "stage";

  return (
    <div
      className={cn(
        "relative isolate flex shrink-0 items-center justify-center overflow-hidden",
        stage ? "item-stage" : cn("rounded-[10px] border border-line bg-surface-2", SIZE[size]),
        className,
      )}
      data-rarity={rarity ?? undefined}
      data-backdrop={stage ? "stage" : undefined}
    >
      {!stage && (
        <div
          aria-hidden="true"
          className="absolute inset-0 -z-10"
          style={{
            background: `radial-gradient(70% 65% at 50% 60%, color-mix(in srgb, ${glow} ${rarity ? 26 : 12}%, transparent), transparent 72%)`,
          }}
        />
      )}
      {!stage && rarity && (
        <div
          aria-hidden="true"
          className="absolute inset-x-0 bottom-0 h-[2px]"
          style={{ background: rarity }}
        />
      )}
      {showImage ? (
        // eslint-disable-next-line @next/next/no-img-element
        <img
          src={src}
          alt={name}
          loading="lazy"
          onError={() => setFailed(true)}
          className="h-[86%] w-[86%] object-contain drop-shadow-[0_8px_16px_rgb(0_0_0/0.45)]"
        />
      ) : (
        <svg
          viewBox="0 0 64 56"
          role="img"
          aria-label={name}
          className="h-[62%] w-[62%] text-fg-subtle opacity-70"
          data-testid="item-silhouette"
        >
          <path d={SILHOUETTE[wc]} fill="currentColor" />
        </svg>
      )}
    </div>
  );
}
