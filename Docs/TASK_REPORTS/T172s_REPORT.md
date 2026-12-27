# T172s — Admin izleme sistemi: girişler, ziyaretler, işlem hunisi, canlı akış

**Faz:** F9 | **Durum:** ✓ Tamamlandı | **Tarih:** 2026-12-27

---

## Sorun

- Başarılı girişler `UserLoginLogs`'a yazılıyordu ama hiçbir admin ucu okumuyordu; reddedilen girişler yalnız teknik loga düşüyordu.
- Ziyaret ölçümü yoktu. Admin ana sayfası dört sayaç gösteriyordu.
- Grafana "Kimlik doğrulama hataları" paneli, kodun yazmadığı bir metni arıyordu.

## Yapılan İşler

**Sunucu**
- `LoginRejections` (beş ret nedeni), `UserLoginLogs.CountryCode`, `Visits` + `VisitEvents`, zaman dizinleri, tek migration.
- `POST /api/v1/telemetry/events` (07 §10.4): her zaman 204, kullanıcı yalnız doğrulanmış oturumdan, sayfa/eylem izin listeleri, gövde ve olay sınırları, günlük tavan, bot elemesi.
- `/api/v1/admin/monitoring/*` dokuz okuma ucu (07 §9.36), `VIEW_MONITORING` yetkisi, CSV.
- Saklama ayarları ve gece silme işi; hesap silmede bağların kaldırılması.
- Grafana paneli gerçek log metnini arar.

**Ön yüz**
- `/admin/monitoring` beş sekme, ziyaretin zaman çizgisi, dönem seçici, otomatik yenileme, her ölçüde "?" açıklaması, satır içi SVG grafikler (04 S23).
- Ziyaret izleyicisi (`src/lib/telemetry/`): ziyaretin başı/sonu, eylem ve hata olayları.
- Kullanıcı ayrıntısında giriş geçmişi ve ziyaretler; işlem ayrıntısında ilgili ziyaretler.
- Gizlilik metni (4 dil).

**Uçtan uca:** `e2e/tests/monitoring.spec.ts` + `e2e.yml` 13. bacak: tarayıcı ziyareti → nginx → sunucu → Redis/SQL → admin ekranı.

## Para tanımları (07 §9.36)

- Tamamlanan tutar ve komisyon: dönemde tamamlanan işlemlerin fiyat ve brüt komisyon toplamı.
- Ağ gideri: onaylı transferlerin ölçülen maliyeti; ölçülmemiş transfer eksik kalır, yani alt sınırdır.
- İade: alıcıya ulaşan net tutar.

## Kabul Kriterleri Kontrolü

| # | Kriter | Sonuç | Kanıt |
|---|---|---|---|
| 1 | Reddedilen giriş kaydı | ✓ | Auth + API entegrasyon testleri (beş neden, yazma hatası, hesap silme) |
| 2 | Ziyaret kaydı | ✓ | `VisitRecorderTests`, `tracker.test.ts`; uçtan uca `monitoring.spec.ts` |
| 3 | Yetki | ✓ | 401/403 testleri; uçtan uca sekiz uç 403 |
| 4 | Genel bakış | ✓ | Huni eşitliği, `tzOffset`, önceki dönem testleri |
| 5 | Akış, girişler, ziyaretler, sistem, CSV | ✓ | İmleç ve CSV enjeksiyon testleri |
| 6 | Ön yüz | ✓ | 893/893 vitest; 34 görüntü (iki tema, 360 px, boş, yoğun) |
| 7 | Gizlilik metni, Grafana paneli | ✓ | `legal.test.tsx`, `scripts/grafana` testleri |
| 8 | Belgeler | ✓ | 04, 05, 06, 07, 09, DEPLOY_RUNBOOK, DOC_CHANGELOG |
| 9 | Deneme yayınına kurulum | ✓ | 2026-12-27 04:25Z; ayrıntı aşağıda. Admin ekranı kurulumdan sonra oturumla açılmadı, sahibin bakışına kaldı |

## Test Sonuçları

| Tür | Sonuç | Detay |
|---|---|---|
| Sunucu birim | ✓ 1378, 2 atlandı | Atlanan ikisi ön yüz eşlik testleri; dallar birleşince koştu (izleme + eşlik süzgeci 503/503, atlanan 0) |
| Sunucu entegrasyon (LocalDB) | ✓ | API 1092 · Platform 221 · Auth 139 · Admin 22 · Users 20 · Shared 736 · Transactions 1705 · öteki dört modül 302. API ve Platform'da ayar sayısını sayan birer test ilk koşuda kaldı; düzeltilip ilgili sınıflar yeniden koştu |
| Ön yüz | ✓ 893/893 | tip, lint, dil eşliği temiz |
| Bozma | ✓ sunucu 62/62, ön yüz 31/31 | Sunucuda ilk turda 4'ü yakalanmadı, test eklendi |

Notifications veritabanlı testleri yerelde koşulmadı (Docker ister), CI'da koşar.

## Doğrulama

- Tur 1 (`4dcff618`): FAIL — tek engel, uçtan uca deneme dosyasının biçimi yüzünden kırmızı CI. Sekiz küçük bulgudan yedisi düzeltildi ya da belgelendi; kayıt başlangıç günü kuruluma kaldı.
- Tur 2 (`84ce70c2`, tam kapsam): **PASS** — engelleyen bulgu yok; para sayıları elle hesapla aynı; 42 bozmanın 38'i yakalandı, kalan dördü için test eklendi.
- PASS'ten sonra yalnız küçük bulgular düzeltildi: arka planda açılan bağlantı ziyareti ekrandan düşürmez, sayfa yenileme "siteyi kapattı" diye yazılmaz, eksik dört test, akış testinde üst sınır. Farkı yönetici inceledi.

## Kurulum (2026-12-27, deneme yayını)

- Önce tam yedek (`Skinora_FULL_20261227T040242Z_predeploy.bak`, doğrulandı); eski imajlar sunucuda `izleme-rollback/skinora-backend:before` ve `…-frontend:before` etiketiyle duruyor (eski sürüm `6938065c`).
- Derleme yığın açıkken 5,5 dk. Migration önce geri alınan önizlemeyle, sonra korumalı betikle uygulandı: geçmiş 68 → 69, ayar 83 → 85, üç yeni tablo; kullanıcı, giriş ve para satırlarının sayısı değişmedi.
- Açılıştan sonra: 15 servis sağlıklı, `/api/health` 200, izleme ucu girişsiz 401, sunucu günlüğünde hata 0.
- Kayıt denemesi: sunucudan bir istek ve gerçek tarayıcıyla bir ziyaret (ana sayfa → tema düğmesi → giriş sayfası); ikisi de adım adım yazıldı, ülke `TR`. Bu iki anonim ziyaret kayıtta duruyor.

## Yayın sonrası düzeltme (2026-12-27, sahip isteği)

- Uzun aradan sonra gelen girişli kişi anonim görünüyordu: ilk sayfalar süresi geçmiş anahtarla kuyruğa giriyor, 5 sn sonra aynı anahtarla gidiyordu. Gönderirken aynı hesabın yenilenmiş anahtarı kullanılır; başka hesabın anahtarı asla.
- Siteden yönetim paneline geçen ziyaret "bağlantısı kesildi" diye bitiyordu. Yeni bitiş nedeni `ADMIN` ("yönetim paneline geçti"); paneldeki gezinti yine kaydedilmez, siteye dönünce ziyaret sürer.
- Açık bırakılmış sekmeye dönmek hiçbir istek doğurmuyor, anahtar yenilenmiyordu (doğrulama tur 1, tek engel). Uygulama artık sekmeye dönülünce ya da ilk dokunuşta süresi geçmiş anahtarı sessizce yeniler (`tokenRenewal.ts`); başarısız olursa ekranda bir şey değişmez, bir anahtar için en çok üç deneme yapılır.
- Sessiz yenilemenin iki yan etkisi doğrulama tur 2'de bulundu ve kapatıldı: yenileme sürerken sekme kapanınca oturum düşüyordu (istek artık `keepalive`); yenileme sürerken çıkış yapan yeniden girişli olabiliyordu (çıkış süren yenilemeyi 5 sn'ye kadar bekler, bu sırada yenisi başlamaz, geç gelen cevap yazılmaz; anahtar sunucuda da bitmişse çıkış isteğinin kendisi yenilemeyi bekler).
- Doğrulama: tur 1 FAIL (`b897dcc6`), tur 2 FAIL (`d82fc1f9`), tur 3 **PASS** (`b5f52e69`; gerçek tarayıcıda sekme kapatma 0/23, çıkış 0/41 kötü sonuç; eski kodda 11/23 ve 26/41). PR #423 squash `7a927428`; CI ve E2E 13/13 yeşil. Kalan dar sınırlar backlog §15 `RefreshRotationGraceWindow`.
- Tur 1'in küçük bulguları: panel sayfasını yenilemek ziyareti bölmez, unutulmuş arka plan sekmesi bitiş nedenini değiştirmez, başka hesabın ziyareti panele geçişle bitirilmez, eksik üç test eklendi. Panel adresinin elle yazılması bilinen sınırdır (neden "siteyi kapattı").
- Deneme yayını: 2026-12-27 11:39Z'de `7a927428` kuruldu (migration yok; önce tam yedek `Skinora_FULL_20261227T113615Z_predeploy.bak`). 15 servis sağlıklı, `/api/health` 200, sunucu günlüğünde hata 0. Gerçek tarayıcıda uydurma süresi geçmiş anahtarla: ilk dokunuşta tek yenileme isteği (401), ekran değişmedi. Girişli hesapla canlıda **denenmedi**; o yol birim testlerinde ve doğrulamanın tarayıcı ölçümünde, panele geçiş ise E2E'de sınandı.
- Kurulumdan önce yazılmış anonim ziyaretler geriye dönük bağlanmaz.

## Gerçek Uç
- Gerçek uç: yok — dış istek atan kod değişmedi.

## Altyapı Değişiklikleri
- Migration: var — `LoginRejections`, `Visits`, `VisitEvents`, `UserLoginLogs.CountryCode`, zaman dizinleri, iki ayar (DEPLOY_RUNBOOK §K.10).
- Config/env değişikliği: `appsettings.json` `telemetry` hız politikası.
- Docker değişikliği: yok. Kurulumda backend, frontend ve Grafana sağlama yenilenir.

## Commit & PR
- Branch: `task/T172s-izleme` (ön yüz `task/T172s-izleme-fe` birleştirildi)
- PR: #421 — squash `ead9bc18`

## Known Limitations / Follow-up
- Ziyaretler ve reddedilen girişler kurulumdan itibaren birikir; öncesi "veri yok" görünür.
- Pil bitmesi ya da bağlantı kopması tarayıcıdan bildirilemez; ziyaret son işaretten 2 dakika sonra `LOST` ile kapanır.
- Tekil ziyaretçi gün içinde sayılır; çok günlük dönemde günlük tekillerin toplamıdır (ekranda yazar).
- Onay penceresi yok (sahip kararı 2026-12-27); T175 hukuk kontrolünde yeniden bakılır.
- Ziyaret kimliği tarayıcıda durur. Onu bilen biri o ziyarete sahte satır ekletebilir ya da anonim bir ziyareti kendi hesabına bağlayabilir; kimlik rastgeledir, hiçbir ekranda görünmez, para ve yetki etkilenmez.
- Veritabanına hiç bağlanılamazken reddedilen girişin cevabı bağlantı zaman aşımı kadar gecikebilir (5 sn sınırı yalnız komut içindir); cevap değişmez.
- Ziyaretler özeti 100 bin ziyarette yaklaşık 5 sn sürer (LocalDB). Trafik büyürse günlük özet tablosu gerekir.
- Backlog: `LokiRetentionNotEnabled`.

## Notlar
- Working tree: temiz (ayrı worktree). Main CI son üç koşu: success (2026-12-27).
- Dış varsayım: yok.
- Sahip kararları (2026-12-27): ziyaretler kullanıcıya bağlanır; ziyaretin başı ve sonu sekme durumuna göre; onay beklemeden bitirme.
