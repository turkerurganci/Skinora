# T172q kriter (6) — deneme VPS'inde dalın imajıyla gerçek Steam okumaları (2026-12-18)

Ölçen: yönetici. Ortam: deneme yayını VPS'i, `skinora` kullanıcısının rootless Docker'ı, kod `c3eff00b` (sidecar-steam `a69cb727` ile aynı: `git diff --stat c3eff00b a69cb727 -- sidecar-steam` boş). SteamID'ler, takas belirteci, IP ve iç anahtar bu dosyaya yazılmadı.

## İmaj
- Kaynak: `git archive 6f38a35e sidecar-steam` (sha256 `bc38aba29b5eecc1…`, PC ve VPS aynı), `/home/skinora/build-t172q`'de açıldı.
- Derleme: `docker build` (skinora'nın rootless Docker'ı) 22:40:16Z–22:43:12Z (2 dk 56 sn) → `skinora-trial-skinora-steam-sidecar:t172q-6f38a35e` (`f83a287c5678`).
- Geri alma için eski imaj `…:pre-t172q` (`042aed72e3b0`) etiketlendi.
- Değiştirme: imaj `:latest` etiketine verildi, `up -d --no-build --no-deps skinora-steam-sidecar` 22:44:10Z; 22:44:24Z `healthy`, site sağlığı önce ve sonra 200, Up olmayan konteyner 0. Açılış kaydı: `Platform Steam refresh token: loaded`, `Steam sidecar listening`, `Platform Steam session refreshed` (22:44:16Z). Konteyner Node `v20.20.2`.

## Okumalar (konteyner içinden, servisin kendi uçlarına; her turda aynı dakikada eski biçimli kontrol isteği)
Kontrol = Node `fetch` ile doğrudan Steam envanteri, servisin eski başlıklarıyla (`Referer`, `Accept`; dil başlığı yok).

| Tur | Kontrol (eski biçim) | `/api/inventory/<A>?refresh=true` | `/api/account-limited/<A>` (önbellek silinip) | `/api/partner-inventory/<B>` (platform oturumu) |
|---|---|---|---|---|
| 1 (22:44:30–22:44:51Z) | 429 | 200, 1 eşya (Tec-9) | 200 `{"limited":false,"samples":3,"source":"live"}` | 200 `READ` |
| 2 (22:47:50–22:48:12Z) | 429 | 200, 1 eşya (Tec-9) | 200, aynı | 200 `READ` |
| 3 (22:51:07–22:51:29Z) | 429 | 200, 1 eşya (Tec-9) | 200, aynı | 200 `READ` |

- Değiştirmeden önce aynı uçlar: envanter 429 (22:04:54Z, 22:05:05Z), profil 429 (21:53–22:01Z, 5/5), teklif listesi 503 `RATE_LIMITED` (22:14:23Z).
- 22:44:00Z'den ölçüm sonuna kadar servis kaydında uyarı/hata (level ≥ 40) satırı: **0**.
- Teklif listesi cevabındaki bağlamların eşya sayısı bu betikle sayılamadı (cevap biçimi); B'nin CS2 envanteri herkese açık okumada boş (2026-12-18).

## Ek ölçümler
- **Değiştirmeden önce, 22:07:31Z (host curl, 1/1):** aynı envanter URL'sine curl ile Node `fetch`'in varsayılan başlıkları elle verildi (`-A node`, `accept-language: *`, `sec-fetch-mode: cors`, `accept-encoding: gzip, deflate`, ayrıca `Referer` ve `Accept`) → **200**. Aynı dakikalarda Node `fetch` aynı başlıklarla 429 (22:07:40Z), `Accept-Language: en-US` ile 200 (22:07:45Z, 22:08:15Z); yalnız `User-Agent: Mozilla…` ile 429 (22:08:10Z, 22:08:23Z).
- **Doğrulama tur 1 S4-2 için, 2026-12-18 ~23:10Z (konteyner, Node `v20.20.2`):** imajdaki `dist/steamRequestHeaders.js`'in `applySteamRequestHeaders`'ı bir `http.Agent({ keepAlive: true })`'a uygulandı, `127.0.0.1`'de gelen `accept-language`'ı geri yazan yerel sunucuya istek atıldı: kancalı agent ilk istekte **`en-US`**, aynı bağlantıyla ikinci istekte **`en-US`**; kancasız agent **başlık yok**. Yani kanca, `ClientRequest`'in başlıkları yazmadan agent'a verilmesi sırasına servisin çalıştığı Node 20'de de dayanabiliyor (yalnız yerel istek; Steam'e gitmedi).

## Okuma
Aynı IP'den, aynı dakikalarda eski biçim her turda 429, yeni servis her turda 200 / `READ` (3/3 × 3 okuma). Düzeltme üç okumada da Steam reddini kaldırıyor. Bu ölçüm `*` ile hiç gönderilmeyen başlık arasındaki ayrımı yapmaz.

## Sunucudaki durum
Steam servisi dalın imajıyla çalışmaya devam ediyor (merge'den sonra main'den yeniden derlenecek). Geri alma: `…:pre-t172q` etiketi `:latest`'e verilip `up -d --no-build --no-deps skinora-steam-sidecar`.
