# T172k — TRON bakiyesi aktive olmamış adreste doğru okunur (⚠ PARA)

**Faz:** F9 | **Durum:** ✓ Tamamlandı — (1)–(7) ✓; doğrulama tur 1 PASS (yalnız S4, kapatıldı); deneme yayınına kuruldu, 2026-12-14 03:00Z mutabakatı dengeli | **Tarih:** 2026-12-13 (kapanış 2026-12-14)

## Hata

Deneme yayınında `reconciliation-mismatch` (para alarmı) 2026-12-07 03:00Z'den beri ateşli: `scope=DepositAddress address=TKqT…RYKd token=USDT expected=51.770000 actual=0`. Zincirde bakiye 51,77 USDT (defter doğru). Adres hiç TRX almadığı için TRON'da aktive değil; TronGrid `GET /v1/accounts/{adres}` `{"data":[],"success":true}` dönüyor ve `TronGridClient.getAccountBalances` bunu "her token 0" sayıyordu → `POST /api/wallet/balances` USDT 0. Süpürülmeyi bekleyen her TRON depoziti (sweep'e kadar hepsi aktive değil) aynı yanlış alarmı verir.

## Yapılan İşler

- **`sidecar-blockchain/src/tron/TronGridClient.ts`**
  - `getAccountBalances(address, tokenContracts)`: istenen her token için değer garanti. Hesabın TRC-20 listesinde varsa oradan, yoksa kontrattan (`getTrc20BalanceOf`). Yokluk hiçbir yerde sıfıra çevrilmez. Bir adresin eksik token'ları paralel okunur (aktive olmamış adres = iki gidiş-dönüş).
  - Yeni `getTrc20BalanceOf(contract, owner)`: `POST /wallet/triggerconstantcontract`, `balanceOf(address)`, `owner_address` = okunan adres, `visible: true`. Yalnız `result.result: true` + `message` yok + `transaction.ret` başarısız değil + tam bir 32 baytlık sözcük cevap sayılır.
  - Hata ≠ sıfır: `success: true` ve `data` dizisi olmayan cevap, nesne olmayan `data[0]`, sayı olmayan / negatif / kesirli TRX bakiyesi, istenen token'ın sayı olmayan değeri, reddedilen / geri dönen / bozuk `balanceOf` → yeni `TronGridUnexpectedResponseError`. HTTP hatası ve bütçeyi aşan 429 eskisi gibi `TronGridHttpError` / `TronGridRateLimitError` (artık `balanceOf` için de). İstenmeyen token'ların bozuk girdileri eskisi gibi yok sayılır. TRX `balance` alanının yokluğu 0'dır (TronGrid 0 TRX'te alanı yazmaz).
- **`sidecar-blockchain/src/api/walletHandlers.ts`:** izinli token kontratlarını istemciye geçer; izinli bir token değersiz dönerse artık `'0'` ile doldurmaz, 502 `BALANCE_SNAPSHOT_FAILED` döner (backend `Unavailable` → o ağın turu düşer, `reconciliation-network-failed`).
- **Backend `BlockchainNetworkPolicy.Tron.BalanceSnapshotChunkSize = 10`** (önce `null` = tek istek): bkz. süre hesabı. `ReconciliationService` yorumu güncellendi.
- **Belgeler:** 05 §3.3 yeni satır "TRON zincir bakiyesi okuması" (v3.48; ayrıca Ethereum notundaki bayat "20 adres / 10 sn" → 10 / 30 sn), 08 §3 TronGrid uç tablosu (v3.57), DEPLOY_RUNBOOK §P.4 `reconciliation-mismatch` satırına T172k notu, DOC_CHANGELOG, plan `11_F9.md` v1.40 (görev tanımı).

### Yöntem seçimi — her zaman `balanceOf` mı, yalnız gerektiğinde mi

**Seçilen: hesap okuması + yalnız listede olmayan izinli token için `balanceOf`.** Aktive olmamış adreste bu, `data: []` durumunda her token'a düşmek demektir; ek olarak aktive olup da listesinde izinli token'ı taşımayan adres de (ör. hiç USDC almamış sıcak cüzdan) sıfır varsayımı yerine kontrattan okunur.

Ölçümler (Nile, 2026-12-13): hesap okuması 0,78–0,83 sn, `balanceOf` 0,70–0,75 sn; iki adreslik gerçek istek 1,18 sn. Kota: `tron-quota-projection` = son 1 sa istek hızı × 86.400 / 100.000 (`TRONGRID_DAILY_REQUEST_BUDGET`).

| Çağıran | Sıklık | Adres | Ek istek (seçilen) | Ek istek ("her zaman balanceOf") |
|---|---|---|---|---|
| Mutabakat (`0 3 * * *`) | günde 1 | ≤ 98 depozit + sıcak + soğuk | aktive olmamış depozit × izinli token (mainnet ≤ 98 × 2 ≈ 196/gün) | (≤ 100) × 2 ≈ 200/gün |
| Sıcak cüzdan izleyicisi (`*/15`) | günde 96 | 1 (aktive) | listede olmayan token başına 1 → mainnet'te USDC hiç alınmadıysa 96/gün | 2 × 96 = 192/gün |
| Admin cüzdan özeti | istek üzerine | ≤ 3 | çoğunlukla 0 | ≤ 6 / açılış |

İki yol da günlük bütçenin binde ~3'ünün altında; kota karar ölçütü değil. Seçimi belirleyen: (a) aktive adreste ölçülmüş ve çalışan okuma (sıcak cüzdan) değişmiyor; (b) aktive adreste istek sayısı artmıyor; (c) yokluğu sıfır saymama kuralı tek yerde ve her iki durumu kapsıyor. Bedel: aktive adreste listedeki değer TronGrid'in indeksinden gelir, kontrattan değil — S18 ödeyicisinde ikisi aynı ölçüldü (889830000).

**Süre hesabı ve TRON parça boyu.** Aktive olmamış depozit iki sıralı gidiş-dönüş (hesap + paralel `balanceOf`) ≈ 1,6 sn. TRON bakiye isteği bugüne dek tek istekti (≤ 98 depozit + sıcak + soğuk) ve 30 sn zincir okuma bütçesiyle gidiyordu: T172k'den önce bile adres başına bir gidiş-dönüşte ≈ 80 sn — bütçenin dışında; T172k bunu ikiye katlardı. Backend TRON'u da Ethereum gibi 10 adreslik parçalarla gönderir: en kötü 10 × 2 × 1 sn + getnowblock = 21 sn < 30 sn (`TronBalanceSnapshotBudgetTests`). Bir parça düşerse tur düşer (T158 kuralı, değişmedi).

## Kabul Kriterleri Kontrolü

| # | Kriter | Durum | Kanıt |
|---|---|---|---|
| 1 | Aktive olmamış adreste izinli her token doğru; yöntem kota + sıklıkla gerekçeli | ✓ | Yukarıdaki yöntem seçimi; testler `TronGridClient.test.ts` "T172k unactivated…"; gerçek uç (4) |
| 2 | Hata ile sıfır ayrılır | ✓ | 11 beklenmedik hesap cevabı + 12 beklenmedik `balanceOf` cevabı + 429 / 5xx testleri hepsi hata; uçta 502; bozma M3–M10, M13, M14 |
| 3 | Testler (sahte TronGrid `data: []` + `balanceOf` 51,77 → uç 51770000; aktive adres; hata ve 429; bozma tablosu) | ✓ | `walletHandlers.test.ts` "T172k unactivated TRON address over a fake TronGrid" (gerçek `TronGridClient` + sahte fetch); bozma 15/15 aşağıda |
| 4 | Gerçek uç: yerel servis Nile'a, `TKqTu5…RYKd` → 51770000 USDT | ✓ | [`evidence/T172k_live_balances_nile_2026-12-13.md`](evidence/T172k_live_balances_nile_2026-12-13.md): 2026-12-13T16:38:55Z, HTTP 200, `USDT":"51770000"`; anahtarsız, imza malzemesi yok |
| 5 | Ethereum servisinde benzer boş-cevap yolu | ✓ (rapor) | Aşağıda "Ethereum" |
| 6 | Belgeler | ✓ | 05 §3.3, 08 §3, DEPLOY_RUNBOOK §P.4, DOC_CHANGELOG |
| 7 | Deneme yayınına kurulum + mutabakat bu adreste uyuşmazlık üretmez | ✓ | `33b91f50` 2026-12-13'te kuruldu (sahip onayı "Evet, kur"; E2E sahip kararıyla koşulmadı — değişikliğe dokunan E2E testi yok). 2026-12-14 03:00Z mutabakatı: iki ağda da "4 deposit address(es) + hot … all balanced" (backend günlüğü 03:00:25Z ve 03:00:27Z); `reconciliation-mismatch` ateşlenmedi, `skinora_reconciliation_mismatches_total` serisi boş |

### Ethereum (kriter 5 — yalnız rapor)

Benzer yol **yok**. `sidecar-ethereum/src/reconcile/BalanceReader.ts` hesap/indeks okumaz; her izinli token'ı her zaman `eth_call balanceOf` ile, ETH'yi `eth_getBalance` ile açık bir `finalized` blokta okur. `decodeUint` boş `0x` cevabı (kodsuz adres) sıfır saymaz, hata verir; RPC istemcisi `result` da `error` da taşımayan cevabı hata sayar. Uçtaki `(b.tokens[symbol] ?? 0n)` erişilemez (okuyucu her yapılandırılmış token'ı doldurur ya da hata verir). Küçük not (bulgu değil, değiştirilmedi): `eth_getBalance` sonucu biçim denetimsiz `BigInt(...)`'e verilir — `null` / `"0x"` hata verir, ama boş metin `""` 0 olurdu; standart düğüm böyle cevap vermez.

## Test Sonuçları

- `sidecar-blockchain`: `npx vitest run` → **43 dosya, 876/876** ✓ (`TronGridClient.test.ts` 67, `walletHandlers.test.ts` 12); `npm run lint` 0; `tsc --noEmit` 0; `prettier --check --end-of-line auto "src/**/*.ts"` temiz (satır sonu dışı; düz `format:check`'in 90 dosyalık uyarısı Windows CRLF çalışma kopyası artefaktı, CI LF'de koşar).
- Backend (bir kez `dotnet build`; `INTEGRATION_TEST_SQL_SERVER` LocalDB ile, `--no-build`): `Skinora.API.Tests` filtre `Reconciliation|HotWallet|AdminWallet|BlockchainNetworkPolicy|BalanceSnapshot` **110/110** ✓; `Skinora.Shared.Tests` `BlockchainNetworkPolicy` 17/17 ✓; `Skinora.Transactions.Tests` `OutgoingTransferConfirmationJob` 32/32 ✓.
- `dotnet format Skinora.sln --verify-no-changes --severity error` (CI'ın komutu) → 0.
- `node --test "scripts/**/*.test.mjs"` → 303/303 ✓.

### Bozma (betik: satırı boz → iki test dosyası → geri yaz; sonda `git status` yalnız görev değişiklikleri)

| # | Bozma | Sonuç |
|---|---|---|
| M1 | Aktive adreste listede olmayan token okunmaz | yakalandı |
| M2 | `balanceOf` hiç çağrılmaz (eski davranış) | yakalandı |
| M3 | `success: true` kontrolü kalkar | yakalandı |
| M4 | `data` dizisi kontrolü kalkar | yakalandı |
| M5 | İstenen token'ın bozuk değeri yok sayılır | yakalandı |
| M6 | Bozuk TRX bakiyesi 0 okunur | yakalandı |
| M7 | Düğüm reddi (`result.result` true değil) kabul edilir | ilk koşuda **yaşadı** (ret örneklerinde sözcük yoktu, sonraki kontrol yakalıyordu) → "sözcük var ama `result.result` false / yok" testleri eklendi → yakalandı |
| M8 | `result.message` (revert) yok sayılır | yakalandı |
| M9 | `transaction.ret` REVERT yok sayılır | yakalandı |
| M10 | Birden çok sözcük kabul edilir | yakalandı |
| M11 | `owner_address` okunan adres değil | yakalandı |
| M12 | Parametre 32 bayta doldurulmaz | yakalandı |
| M13 | Kısa sözcük kabul edilir | yakalandı |
| M14 | Uç eksik token'ı `'0'` ile doldurur (eski davranış) | yakalandı |
| M15 | Uç izinli token listesini istemciye geçmez | yakalandı |

Backend parça boyu bozması koşulmadı (yeniden derleme gerekirdi): `TronBalanceSnapshotBudgetTests` boyu 10'a, `T172k_Tron_BalanceSnapshot_IsReadInChunksOfTen…` parçaları `{10,10,10,10,5}`'e sabitliyor.

## Gerçek Uç

[`evidence/T172k_live_balances_nile_2026-12-13.md`](evidence/T172k_live_balances_nile_2026-12-13.md) — servisin kendi isteği (aynı istemci kodu, `d891786d`), Nile, anahtarsız: `TKqTu5…RYKd` → `{"TRX":"0","USDT":"51770000"}`, aktive karşılaştırma adresi → `{"TRX":"143101300","USDT":"889830000"}`. Kontrat okuması yalnız aktive olmamış adres için yapıldı (metrik). Yalnız okuma; servis imza anahtarı ve tohum olmadan açıldı.

## Altyapı Değişiklikleri

Yok (yeni paket, compose, secret, migration, alarm kuralı yok). Yeni metrik etiketi: `skinora_blockchain_tron_api_*{endpoint="wallet.triggerconstantcontract.balanceof"}` (mevcut metrikler; `tron-quota-projection` tüm uçları toplar, kural değişmedi).

## Doğrulama turları

### Tur 1 — ✓ PASS (`92575b59`, yalnız 5 S4) → kapanış: bu turun tek kapanış commit'i (PR #406, "T172k: doğrulama tur 1 S4 kapanışı")

Bakiye okuma mantığı (hangi token nasıl okunur, hata → 502, 10 adreslik parça) ve alarm kuralları değişmedi; yalnız hata sayacı, yorum, belge ve test.

| # | Seviye | Bulgu | Kapanış |
|---|---|---|---|
| B1 | S4 | 05 §3.3 maliyet "binde birinden azı" rapordaki ölçüyle çelişiyor (~%0,3) | 05 §3.3 ve DOC_CHANGELOG v3.48 girdisi: "binde ~3'ünün altında (en kötü ≈ 300 istek/gün)" |
| B2 | S4 | `Docs/plan/11_F9.md` CRLF → LF çevrilmiş, diff 1293 satır | Dosya main'deki CRLF hâline döndü, T172k değişikliği CRLF ile yeniden uygulandı (blob `--no-filters` ile); `git diff --stat origin/main` 40 ekleme, 1 silme |
| B3 | S4 | TRON'da USDC okuması sürekli düşerse sıcak cüzdan turu iptal, USDT eşiği de susar | Davranış kalır (yanlış 0'dan iyi). DEPLOY_RUNBOOK §J.2 `reconciliation-network-failed` satırına TRON notu: yanlış/erişilemez token kontratı (`TRON_USDC_CONTRACT` dahil) bütün bakiye okumasını düşürür, USDT eşik alarmı o sürede değerlendirilmez, `hot-wallet-monitor-stale` 2 saatte çalar |
| B4 | S4 | `TronGridUnexpectedResponseError` hata sayacına girmiyor (HTTP 200) | Dokuz atılma yeri `unexpectedResponse()` yardımcısından geçer: `tronApiErrorsTotal.inc({ endpoint, error_type: 'unexpected_response' })`. HTTP hatası `fetchResilient`'te `TronGridHttpError` olarak atılır, bu yoldan geçmez → iki kez sayılmaz. `tron-api-errors-high` bütün `error_type`'ları topladığı için kural değişmedi; DEPLOY_RUNBOOK §P.7 listesine eklendi. Test: hesap ve `balanceOf` için beklenmedik her cevapta sayaç +1; 400'de `http_400` +1, `unexpected_response` değişmez. Bozma: `inc` satırı silinince 23 test kırmızı, geri alındı |
| B5 | S4 | 21 sn en kötü durum 429 beklemelerini içermiyor | `BlockchainNetworkPolicy.Tron` yorumu ve `TronBalanceSnapshotBudgetTests` açıklaması: 429 beklemeleri (çağrı başına 0,25 + 0,5 + 1 sn) hesapta yok; sürekli 429'da parça zaman aşımına düşer, tur düşer, `tron-quota-rejections` çalar |

Testler: sidecar `npm test` 877/877 (43 dosya; `TronGridClient.test.ts` 68), `npm run lint` ve `tsc --noEmit` temiz; `TronBalanceSnapshotBudgetTests` 1/1 (LocalDB, `--no-build`); `dotnet format Skinora.sln --verify-no-changes --severity error` temiz.

## Mini güvenlik kontrolü

- Sır: yok; testteki adresler herkese açık Nile adresleri; 64 hex sabit testte çalışma anında kuruluyor (pre-commit sır kalıbı). Gerçek uç koşusunda proje sırları okunmadı.
- Yazma yolu: eklenen çağrı salt okur `triggerconstantcontract` (Energy simülasyonunun zaten kullandığı uç); imza/yayın yok.
- Girdi: `owner` adresi hex'e çevrilemezse istek gitmez; uçtaki adres doğrulaması değişmedi (TronGrid geçersiz adresi 400 ile reddeder → 502).
- Yeni dış bağımlılık: yok.

## Commit & PR

- Dal: `task/T172k-tron-bakiye` (origin/main `89f012d1` üzerinden)
- Commit'ler: `96e12a40` (görev tanımı), `d891786d` (servis kodu + testler), test/backend/belge commit'i, rapor/status commit'i (son hash PR'da)
- PR: [#406](https://github.com/turkerurganci/Skinora/pull/406)

## Known Limitations / Follow-up

- S18'in 51,77 USDT'si süpürülmedi (kapsam dışı, sahip kararı).
- Aktive adreste listede bulunan token'ın değeri TronGrid indeksinden gelir (bugünkü davranış); kontratla karşılaştırma yalnız tek adreste ölçüldü (aynı).
- Mutabakat tavanı 98 depozit + 2 cüzdan değişmedi; parçalama ile her parça bütçe içinde, turun toplam süresi adres sayısıyla doğrusal (~1,6 sn / aktive olmamış depozit, Nile ölçümü; sunucudan TronGrid gecikmesi ölçülmedi).
- (7) kapandı: kurulum 2026-12-13, ilk mutabakat turu 2026-12-14 03:00Z dengeli.

## Notlar

- **Working tree:** worktree `C:\projects\Escrow-T172k` origin/main `89f012d1`'den temiz açıldı. Ana checkout'ta önceden kalan izlenmeyen `sh.exe.stackdump` var (dokunulmadı).
- **Main CI startup:** `49132736312` success, `49132736180` success, `49124097259` (E2E) success.
- **Commit kancası:** yerel `main` ana çalışma kopyasında check-out (`cf1b334e`) olduğu için güncellenemiyor; commit-msg kancası origin/main'deki T172j commit'ini yabancı sanıyor → kayıtlı bypass (`SKINORA_ALLOW_BUNDLED`, gerekçeli, `Docs/BYPASS_LOG.md`; T172e'deki aynı sahte pozitif). `origin/main..HEAD` yalnız T172k.
- **Dış varsayımlar:** (1) TronGrid aktive olmamış adres için `data: []` döner — ölçüldü (yukarıdaki kanıt). (2) `triggerconstantcontract` aktive olmamış `owner_address` ile çalışır — ölçüldü; `owner_address` olmadan reddeder — ölçüldü. (3) Aktive adreste liste değeri = `balanceOf` — bir adreste ölçüldü. (4) Geçersiz adres → HTTP 400 — ölçüldü. (5) Kota bütçesi 100.000/gün — yapılandırma değeri (`TRONGRID_DAILY_REQUEST_BUDGET`, DEPLOY_RUNBOOK §B), TronGrid bildirmiyor.
- Deneme yayınına bağlanılmadı; gerçek ağa yalnız okuma istekleri; `secrets/**` / `.env*` okunmadı.
