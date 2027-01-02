# T224 — Steam ve TRON servislerinde paket açıkları (⚠ PARA)

**Durum:** ✓ Tamamlandı (#478; bağımsız doğrulama tur 1 ✗ FAIL (yalnız belge), tur 2 ✓ PASS) · **Tarih:** 2027-01-01 · **Dal:** `task/T224-paket-aciklari` · **Taban:** `feature/p2p-canli` (`3565deda`) · **Backlog:** `sidecar-npm-audit`

## Sonuç

`npm audit --omit=dev` iki serviste de yüksek ve kritik uyarı vermiyor; CI ikisini de bloke edici denetliyor. İmza, adres ve ağ istekleri eski bağımlılıklarla aynı; tek fark `User-Agent` sürüm numarası.

| Servis | Önce | Sonra |
|---|---|---|
| Steam | 18: 4 kritik, 9 yüksek, 5 orta | 1: orta (`qs`) |
| TRON | 14: 5 yüksek, 3 orta, 6 düşük | 9: 3 orta (`qs`, `semver` ve onu taşıyan `tronweb`), 6 düşük (`elliptic` zinciri) |

Talimattaki sayılar doğru çıktı. CI'daki "düzeltilemez / yalnız tronweb 6 ile düzelir" yargısı yanlıştı.

## Değişenler

**Steam**
- `steamcommunity` ve `@types/steamcommunity` kaldırıldı. Başka hiçbir paket onu getirmiyor (`npm ls steamcommunity request` boş).
- Kullanılmayan `SteamCommunityInventoryFetcher` silindi. `CEconItem` yerine yalnız okunan 12 alanı taşıyan `RawInventoryItem` tipi geldi.
- `protobufjs` 7.5.4 → 7.6.6, `ip-address` 10.1.0 → 10.7.8, `proxy-addr` 2.0.7 → 2.0.8. Hepsi bağımlılık aralığının içinde; kilit dosyası yetti, `overrides` gerekmedi.
- `noOfferSending.test.ts` sıkılaştı: `steamcommunity` yasak paketler listesinde. Son testin yalnız adı değişti.

**TRON**
- `tronweb` 5.3.5'te kaldı. Bağımlılıklarını tam sürümle sabitlediği için `overrides` gerekti: `axios` 1.13.6 → 1.22.0, `lodash` 4.17.23 → 4.18.1, `ws` 8.21.0 → 8.23.4.
- `axios` ile gelenler: `follow-redirects` 1.15.11 → 1.16.3; `https-proxy-agent` 5.0.2 ve `agent-base` 6.0.2 eklendi, `proxy-from-env` çıktı.
- `axios` 1.23.0 on günlüktü; düzeltmeyi içeren ve bir aydır yayında olan 1.22.0 seçildi.
- `tronweb`'in Node paketi yalnız `axios`'u çağırıyor. `lodash` ve `ws` o dosyada hiç yüklenmiyor.

**CI ve belge:** iki adım da `--omit=dev --audit-level=high`, `continue-on-error` yok. Backlog'da üç satır güncellendi, 08 §2.5a düzeltildi. Dağıtım runbook'unda bu uyarıları kabul edilmiş risk sayan satır yok; envanter runbook'undaki eski kütüphane anlatımına not düşüldü.

## TRON karşılaştırması

Aynı betik eski ve yeni ağaçta, `127.0.0.1`'deki aynı sahte düğüme karşı koştu. Anahtarlar betikte üretilir. Servisin kendi `TronDelegationClient` ve `TronTransferClient` sınıfları da kullanıldı.

| Ne | Kapsam | Sonuç |
|---|---|---|
| Adres türetme, `toHex`, `fromHex`, `isAddress` | 500 üretilmiş anahtar + 5 elle yazılmış girdi | Aynı |
| `trx.sign`, `trx.multiSign` (izin 2) | 12 işlem, 1 SUN – 2^53−1 SUN; ayrıca yanlış anahtar ve mesaj imzası | Bayt bayt aynı |
| İstekler: yol, gövde, başlık adı/sırası/değeri | 6 akış × (1 sağlam + 2 aşama × 26 cevap türü) | `User-Agent` dışında aynı |
| Zaman aşımı | Cevapsız (2) ve yarım cevap (1) | İkisinde de 30 sn, aynı mesaj |
| Bağlantı reddi, ad çözülememesi | — | Aynı |

Akışlar: `sendTrx`, `delegateResource` ve `undelegateResource` (düz ve çok imzalı), token transferi. Cevap türleri: 400–504, boş, HTML, bozuk JSON, sıkıştırılmış, parçalı, kopan bağlantı, yönlendirme, düğüm hatası, reddedilen yayın.

**Toplam:** 347 senaryonun 344'ü aynı. Üç fark, `tronweb`'in ham hata nesnesindedir, istekte değildir:
- Bağlantı koparsa hatanın `cause` alanı artık listelenmiyor (2 senaryo).
- Cevap yarıda koparsa hataya `status: 200` ve `response` eklendi (1 senaryo).

**Para yoluna etkisi yok:** servis yalnız hata mesajını okur, bu alanları okumaz. Aynı kopmalarda servisin verdiği hata kodu, mesaj ve "yeniden denenebilir" işareti aynıdır.

**İlk koşu geçersizdi.** 347/347 "aynı" çıktı, ama sahte düğüm `getblock` cevabı vermediği için iki taraf da aynı hatayla düşüyordu. Düğüm düzeltildi; betik artık sağlam akış başarısız olursa durur. Tablodaki sayılar ikinci koşunundur.

## Steam kanıtı

**Sözleşme testi** aynı beklentilerle `HttpInventoryFetcher` üzerinden koşuyor (9/9: taşınan 8 test ve yeni bir test; bir örnek cevabın toplamı 2 yerine 3). Sayfalama kuralı bilerek bozulunca 7'si kırmızıya döndü.

**İki okuyucu** eski ağaçta 16 durumda karşılaştırıldı. Sözleşme testinin durumları dahil 13'ü aynı. Üç uç durumda fark var; üretim zaten `HttpInventoryFetcher` kullandığı için bu iş hiçbirini değiştirmez:

| Durum | Eski kütüphane | Üretimdeki okuyucu |
|---|---|---|
| Açıklama yalnız önceki sayfada | Hatırlar | Eşya adsız ve "takas edilemez" okunur |
| Resim adresi yok | `…/undefined/` | `null` |
| Toplam sayı yalnız ilk sayfada | `null` | İlk sayfanın sayısı |

İlki gerçek bir zayıflık olabilir. Steam'in böyle cevap verdiği ölçülmedi; backlog'a `InventoryDescriptionOnlyOnEarlierPage` olarak yazıldı.

**`protobufjs`:**
- Yeni `steamSessionProtobuf.test.ts`, `steam-session`'ın QR ve parola girişini sahte taşıyıcıyla koşar. Beklenen baytları `protobufjs` değil testin kendi yazıcısı üretir. Test eski ve yeni sürümde geçiyor.
- Kitaplığın 83 mesaj türünün hepsi, 2.075 örnekle kodlanıp çözüldü: iki sürümün baytları ve çözülen değerleri aynı.

## Testler

| | Steam | TRON |
|---|---|---|
| Temiz `npm ci`, tip denetimi, biçim, lint, derleme | ✓ | ✓ |
| Testler | 430/430 (önce 427; +3 yeni) | 998/998 (önce 998) |

Silinen test yok. Docker imajı CI'da derlenir.

## Yeniden üretim

Betikler depo dışında, `p2p-handoff/T224_KANIT/` altında. `/tmp/t224` altında `old-tron`, `new-tron` ve `old-steam` ağaçlarını (taban ve dal kilit dosyasıyla `npm ci`, yanına `src`) bekler. TRON için `run-cmp.sh`, mesaj türleri için `proto-diff.js`.

## Açık kalanlar

- Kalan orta ve düşük uyarılara dokunulmadı; eşik yüksektir.
- Denetim ağdaki uyarı listesine bağlıdır: yeni bir yüksek uyarı ilgisiz bir PR'ı da kırmızıya çevirir. `axios` yeniden yükselirse TRON karşılaştırması yinelenmeli.
- Vekil sunucu desteklenmez (08 §3): `HTTPS_PROXY` tanımlıyken cevap vermeyen vekil, isteği zaman aşımına uğramadan bekletir; eskiden en geç 30 sn'de hata gelirdi. Çift gönderim riski yok, compose dosyalarında tanımlı değil.
- `https-proxy-agent` 5.0.2 kayıt deposuna 2026-12-29'da kondu; 5.0.1 ile kaynak farkı doğrulamada okundu, zararlı kod görülmedi.
- `sidecar-fake` kapsam dışıydı: 1 kritik, 4 yüksek. Canlıya çıkmaz; `DependabotAlertsBeforeMainnet` satırında duruyor.

## Düzeltme 1 (bağımsız doğrulama tur 1: FAIL, tek neden belge)

- **S1-1:** 08 §2.3, §2.4, §2.5 ve 05 §3.2, kaldırılan `steamcommunity` paketini hâlâ kullanılan kütüphane sayıyordu. Cümleler düzeltildi; §2.5 tablosunda artık `steam-session` var.
- **S4-1:** vekil sunucunun desteklenmediği 08 §3'e yazıldı.
- **S4-2:** yeni gelen paketin yayın tarihi yukarıya yazıldı.
- **S4-3, S4-4:** sözleşme testi güçlendi. `last_assetid` taşıyan ama `more_items` taşımayan son sayfa için yeni test geldi; "toplam son sayfadan gelir" testinde iki sayfanın toplamı artık farklı. İki bozma da (`more_items` yalnız 0 iken dur, toplam ilk sayfadan) artık kırmızı.
- Doğrulama, HTTPS'i ve Node 20'yi de ölçtü: vekil yokken fark yok. Üretim kodu bu düzeltmede değişmedi.
