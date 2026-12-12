# T172g kriter (10) — S18 Tec-9 koruma bitişi ölçümü (2026-12-11/12)

**Plan:** `f9-handoff/T172g_OLCUM_10_PLANI.md` (7 madde).

**Yöntem:**
- Okuyan: deneme yayınındaki Steam servisi (`skinora-trial-skinora-steam-sidecar-1`), platform hesabı C (`trisstan1`).
- Uç: `GET /api/partner-inventory/76561199053273410?token=<A'nın takas belirteci>`. Servis bağlam 16 ve 2'yi okur.
- Okunan: A = `76561199053273410` (partner 1093007682). C ile A arkadaş değil.
- Okuyucu betik `f9-handoff/olcum10/poller.sh`. Başlangıç 2026-12-11T20:38:39Z, sıklık 15 dk. Bağlam 2'de eşya görülünce 2 saat boyunca 5 dk.
- Satır kaydı `evidence/olcum10/log.txt`. Her okumanın ham cevabı aynı klasörde (`<zaman>.json`).
- Sertifikalar `f9-handoff/olcum10/decode-cert.mjs` ile çözüldü (algoritma `ItemCertificateDecoder.cs` ile aynı).
- Belirteç, çerez ve anahtar hiçbir yere yazdırılmadı.

**Takas:** S18, B → A, 2026-12-05 ~17:12Z. Kaynak: B'nin takas geçmişi, "5 Dec, 2026 8:12pm … trade protected until 12 December" (TSİ). Kanıt: `b32_partnerinventory_B_to_A_2026-12-08.md`.

## Sonuçlar

| # | Soru | Sonuç |
|---|---|---|
| 1 | 16 → 2 geçiş anı | Bağlam 16'da son görülme **2026-12-12T17:52:01Z**, bağlam 2'de ilk görülme **2026-12-12T18:07:05Z**. Geçiş = takas + 7 gün + **40–55 dk**. Gün sınırına yuvarlama yok (koruma 12 Aralık gece yarısını beklemedi). |
| 2 | Sertifika alanları aynı mı | **Evet.** Ayrıntı aşağıda. |
| 3 | B-2: bağlam 2 okuması özellik taşıyor mu | **Evet.** Ayrıntı aşağıda. |
| 4 | assetid geçişte değişiyor mu | **Hayır.** İki bağlamda da `54796879915`; sertifikadaki itemid de aynı. |
| 5 | Geçişte iki bağlamda birden görünme (B-1) | **Görülmedi.** 17:52 okumasında yalnız bağlam 16, 18:07 okumasında yalnız bağlam 2. Çözünürlük 15 dk: arada kısa bir çakışma bu ölçümle dışlanamaz. |
| 6 | B-3: belirteçsiz okuma aynı mı | **Steam'de evet, serviste hayır.** Ayrıntı aşağıda. |
| 7 | Korumadaki eşya bağlam 2'de görünmüyor mu | **Evet, görünmüyor.** Ayrıntı aşağıda. |

**Madde 2.** İki bağlamda çözülen alanların hepsi birebir aynı:

| Alan | Değer |
|---|---|
| defindex | 30 |
| paintindex | 2 |
| paintwear bitleri | 1041105425 (0.13867975771427155) |
| paintseed | 666 |
| rarity | 1 |
| quality | 4 |
| inventory | 3221225475 |
| origin | 24 |
| çıkartma | yok |
| anahtarlık | yok |

Değişen tek şey sertifika metni: bağlam 16'da `0111AA91…48930B75`, bağlam 2'de `1505BE85…1CAF50DF`. Bu fark yalnız XOR anahtar baytından ve sağlama baytlarından geliyor (anahtar 0x01 → 0x15). Ham metin karşılaştırması eşleşmez, çözülmüş alanlar eşleşir.

**Madde 3.** Bağlam 2 cevabı, korumalı bağlamdaki gibi desen (1: 666), aşınma (2: 0.138680) ve sertifikayı (6) taşıyor. Belirteçsiz doğrudan okumada (madde 6) `rgInventory` 1, `rgDescriptions` 1, `rgAssetProperties` 1 kayıt dolu. Bağlam 16'da `rgInventory` ve `rgDescriptions` boş, yalnız `rgAssetProperties` dolu (T172h kanıtı). Otomatik mutabakat bağlam 2'de çalışır.

**Madde 6.** Üç gözlem:
- Servis belirteçsiz isteği Steam'e göndermeden reddediyor (2026-12-12T18:15:50Z): HTTP 400, `token must be a trade offer access token`.
- Servisin HTTP istemcisi de Referer'ı belirteçsiz kuramayınca isteği reddediyor (`PlatformRequestNotAllowedError`).
- Steam'in davranışını görmek için aynı çerez ve başlıklarla doğrudan istek atıldı, betik `f9-handoff/olcum10/piProbeNoToken.ts`. URL'de ve Referer'da belirteç yoktu.
  - 2026-12-12T18:19:07Z ve 18:21:12Z, bağlam 2: HTTP 200, `success:true`.
  - Aynı assetid, aynı sertifika (`1505BE85…1CAF50DF`).

Sonuç:
- Steam bu uçta arkadaş olmayan hesaba belirteçsiz de cevap veriyor. T172h ölçümünde belirtecin değerini de doğrulamamıştı.
- Belirteç bir okuma kapısı değil. Ürün yolu belirteci her zaman gönderir, bu yüzden davranış değişmez.

**Madde 7.** Bitişten önceki 50 okumanın hepsinde bağlam 2 boştu. Ne aynı assetid görüldü ne aynı sertifika. 4 okuma atlandı (SKIP); hepsi 12 Ara 11:20–12:30Z Docker kesintisinde. Toplam 52 başarılı okuma var (son satır 18:17:31Z itibarıyla).

## Tasarıma etkisi
- Hiçbir varsayım çürümedi.
- Mutabakat penceresi (`payout_settlement_days` 7, teslimden itibaren) ve 48 sa gecikme eşiği gözlemle uyumlu. Koruma, 7 günün bitiminden sonraki ilk saat içinde kalktı.
- Satıcının bekleme süresine koruma bitişinin kendisinden gelen ek < 1 sa. Mutabakatın iki okuması ≥ 1 sa arayla olduğu için toplam yaklaşık 7 gün + 2 sa (tahmin: okuma aralığına bağlı).
- Sertifika karşılaştırması ham metinle değil çözülmüş alanlarla yapılmalı. Kod bunu `ItemCertificateDecoder` ile zaten yapıyor; bu ölçüm, ham metnin bağlam değişince değiştiğini gerçek Steam'de gösterdi.

## Sınırlar
- Tek eşya, tek takas, tek alıcı hesabı.
- Geçiş anı 15 dk çözünürlükte.
- Steam'in davranışı ileride değişebilir.
