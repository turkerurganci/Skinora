# T229 — İşletme ayarları ve metinler (para kuralı değişmez)

**Durum:** ✓ Tamamlandı (#483; bağımsız doğrulama tur 1 ✓ PASS; 2. ve 3. madde T229B'de, #484) · **Tarih:** 2027-01-01 · **Dal:** `task/T229-isletme-metinler` · **PR:** [#483](https://github.com/turkerurganci/Skinora/pull/483) · **Taban:** `feature/p2p-canli` (`58b7d1e5`)

**Kalan:** Grafana'nın kendi hatasının para alarmı çalması (madde 2) ve açılışta ödeme servislerinden önce koşan mutabakat (madde 3) T226'nın (#479) üstüne kurulur. T226 bu iş biterken birleşmemişti; talimat gereği başlanmadı.

## Yapılanlar

| Madde | Önce | Sonra |
|---|---|---|
| 1. Log silme | 7 gün yazılıydı, hiçbir log silinmiyordu | `compactor` bölümü eklendi; elle silme ucu kapalı. Runbook §U: kurulumdan önce ölçüm ve dışa alma (ilk silme geri alınamaz) |
| 4. Ücret tavanı açıklaması | "iade beklemez" diyordu | İade ve soğuk aktarım da bekler. Geçiş `20270101192731` yalnız metni değiştirir, ayarın değeri korunur |
| 5. Hukuk metinleri | Şirket bilgisi yoksa metin okunmuyordu | Şirket bilgisi istemeyen hâl dört dilde hazır, **yayında değil**: `LEGAL_TEXT_APPROVED` = `false` |
| 6. Destek adresi | Düğmeler ayrı bir ortam değişkenine bakabiliyordu | Tek kaynak `operator.ts`; ikinci bir adres yazılırsa test düşer. Runbook §P.2a: posta yönlendirme, deneme, cevap yazma |
| 7. Dar hâller | İkisinin yordamı yoktu, üçü dağınıktı | Runbook §V: beş hâl için belirti, bakılacak yer, çözüm. İki hazır SQL dosyası: önizleme, satır sayısı denetimi |
| 8. İade metni | İade açılmasa da "geri gönderildi" | `cancelInfo.refundStatus` iade satırından okunur; metin dört dilde ona uyar. Bildirim başlığı "iade ediliyor" |

**Backlog karşılıkları:** 1 `LokiRetentionNotEnabled`, 4 `FeeCapSeedDescriptionStale`, 8 `CancelledPageSaysRefundedWhenRefundNotOpened` ve `RefundNoticeTitleSaysDone` kapandı. Madde 7'nin beş satırı **açık** kaldı: elle yordam yazıldı, kod işi duruyor.

## Hukuk metni: anlamı değişen cümleler

Ayar açılana kadar bugünkü metin aynen görünür. Bu, 4 dilde bir kez denendi: her metin eskisiyle birebir aynı. Ayar açılınca **9 cümlenin** anlamı değişir. Hepsinde şirket bilgisi isteyen bölüm **kalkar**; yerine yeni bir bilgi yazılmaz.

| # | Yer | Eski (TR) | Yeni (TR) |
|---|---|---|---|
| 1 | Sayfa başındaki uyarı | Bu metin TASLAKTIR. İşletmeci bilgileri (unvan, adres, vergi bilgileri, yetkili mahkeme) henüz eklenmedi; bu bilgiler eklenene kadar metin taslak kalır ve Skinora gerçek ağda (gerçek USDT ile) açılmaz. Metin henüz bir hukukçu tarafından incelenmedi. | Uyarı yok. Üç ifade birlikte kalkar: "taslaktır", "gerçek ağda açılmaz", "bir hukukçu tarafından incelenmedi" |
| 2 | Gizlilik, veri sorumlusu | Veri sorumlusu Skinora'nın işletmecisidir: {unvan}, adres: {adres}. | Veri sorumlusu Skinora'nın işletmecisidir. |
| 3 | Gizlilik, iletişim | Veri sorumlusunun bilgileri sayfanın sonundadır. | (kalkar) |
| 4 | Sözleşme, giriş | İşletmeci: {unvan}, adres: {adres}. | (kalkar) |
| 5 | Sözleşme, MASAK | Beyanda tüzel kişi bilgisi istenirse: unvan {unvan}, adres {adres}. | (kalkar) |
| 6 | Sözleşme, uygulanacak hukuk | Sözleşmeden doğan uyuşmazlıklarda {yetkili mahkeme} mahkemeleri ve icra daireleri yetkilidir. | (kalkar; "Türkiye Cumhuriyeti hukuku uygulanır" ve tüketici cümlesi kalır) |
| 7 | Sözleşme, iletişim | İşletmeci bilgileri sayfanın sonundadır. | (kalkar) |
| 8 | Ödeme ekranı, satıcı notu, yardım | Borsanız tüzel kişinin unvanını ve adresini de isterse: unvan {unvan}, adres {adres}. | (kalkar) |
| 9 | Sayfa sonu kutusu | "İşletmeci bilgileri": unvan, adres, vergi dairesi ve numarası, yetkili mahkeme ("[şirket bilgisi eklenecek]") | "İletişim": yalnız destek e-postası |

Aynı cümlelerin öteki dillerdeki eski hâli (hepsinde yeni hâl: kalkar; 2. satırda yalnız iki noktadan sonrası kalkar):

| # | EN | ES | ZH |
|---|---|---|---|
| 1 | This text is a DRAFT. The operator's details (legal name, address, tax details, competent court) have not been added yet; until they are, the text remains a draft and Skinora does not open on mainnet (with real USDT). The text has not yet been reviewed by a lawyer. | Este texto es un BORRADOR. Los datos del operador (razón social, dirección, datos fiscales, tribunal competente) aún no se han añadido; hasta que se añadan, el texto sigue siendo un borrador y Skinora no se abre en mainnet (con USDT reales). El texto aún no ha sido revisado por un abogado. | 本文本为草案。运营方信息（法定名称、地址、税务信息、有管辖权的法院）尚未补充；在补充完成之前，本文本仍为草案，Skinora 不会在主网（使用真实 USDT）上线。本文本尚未经律师审核。 |
| 2 | The data controller is Skinora's operator: {legalName}, address: {address}. | El responsable del tratamiento es el operador de Skinora: {legalName}, dirección: {address}. | 数据控制者是 Skinora 的运营方：{legalName}，地址：{address}。 |
| 3 | The data controller's details are at the bottom of this page. | Los datos del responsable del tratamiento están al final de esta página. | 数据控制者的信息位于本页面底部。 |
| 4 | Operator: {legalName}, address: {address}. | Operador: {legalName}, dirección: {address}. | 运营方：{legalName}，地址：{address}。 |
| 5 | If the declaration asks for legal-entity details: legal name {legalName}, address {address}. | Si la declaración solicita datos de la persona jurídica: razón social {legalName}, dirección {address}. | 如果申报要求提供法人信息：法定名称 {legalName}，地址 {address}。 |
| 6 | The courts and enforcement offices of {courtVenue} have jurisdiction over disputes arising from it. | Los tribunales y las oficinas de ejecución de {courtVenue} son competentes para las disputas derivadas del mismo. | {courtVenue}的法院和执行机构对由此产生的争议具有管辖权。 |
| 7 | The operator's details are at the bottom of this page. | Los datos del operador están al final de esta página. | 运营方的信息位于本页面底部。 |
| 8 | If your exchange also asks for the legal entity's name and address: legal name {legalName}, address {address}. | Si tu exchange también solicita el nombre y la dirección de la persona jurídica: razón social {legalName}, dirección {address}. | 如果您的交易所还要求提供法人的名称和地址：法定名称 {legalName}，地址 {address}。 |
| 9 | Operator details box → Contact, e-mail only | Datos del operador → Contacto, solo correo | 运营方信息 → 联系方式，仅邮箱 |

**Anlamı değişmeyen iki cümle:** "Bazı dönemlerde (ör. deneme yayını süresince) her satıcı ödemesi…" (sözleşme) ve yardım sayfasındaki eşi. Yalnız parantezdeki örnek kalkar.

**Karar bekleyen çelişki:** `plan/11_F9.md` T173 (gerçek ağ pilotu), pilottan önce işletmeci bilgisinin **dolu** olmasını ister. 2026-12-31 kararıyla bu ölçüt karşılanamaz; ölçüt değiştirilmedi, karar sahibindir.

## Yeniden üretim

Değişmemiş üretim koduyla, gerçek SQL Server'da: iptal edilmiş ödemeli işlemde iadenin beş hâli sınandı; dördünde (satır yok, sırada, yayınlandı, başarısız) sayfa "iade edildi" dedi. `TransactionDetailServiceTests` 66 geçti, 4 düştü. Ayrı commit: `e959f73f`.

Loki, gerçek imajla (süreler kısaltıldı; 8 günlük, 6 günlük ve 1 saatlik log):

| Ayar | 5 dakikada log dosyası | Silme ucu |
|---|---|---|
| Eski | 3 → 3 | 404 |
| Yeni | 3 → 2 (8 günlük silindi) | 403 |

Silinen dosyanın satırı aynı koşuda sorguda görünmeye devam etti; büyük olasılıkla Loki'nin önbelleğinden, ayrıca araştırılmadı.

## Seçimler

| Seçenek | Karar |
|---|---|
| Loki'nin silme ucunu açık bırakmak | Hayır: kimlik sormaz, ağdaki her servis log silebilirdi |
| `paymentRefunded` alanını kaldırmak | Hayır: anlamı düzeltildi, yanına `refundStatus` geldi. İptal uçlarının cevabındaki aynı adlı alan başka şey söyler, değişmedi |
| Zincirde olmayan toplamayı `PENDING`'e döndürmek | Hayır: kendiliğinden yeniden gönderilirdi. `FAILED` yapılır; bekleyen iade depozitten gider ya da toplama iki kişilik araçla yeniden gönderilir |
| Hukuk metni için ikinci metin takımı | Hayır: iki kopya ayrışırdı. Aynı metin, içinde tek seçim |

## Değişen testler

| Test | Neden |
|---|---|
| `detailBlocks.test.tsx` | "will be sent back" iddiası eski metindi; yerine dört iade hâlinin her biri alıcı ve satıcıyla sınanıyor |
| `legal.complete.test.tsx` | Sahte işletmeci bilgisine yeni seçim eklendi; iddialar aynı, üstüne "deneme yayını" geçmez eklendi |
| `NotificationItemNameTemplateTests` | Şablon okuyucunun kurulumu yardımcıya taşındı; iddialar aynı, başlık testi eklendi |

## Bozmalar

Her bozma tek başına uygulandı, ilgili testler koştu, geri alındı.

| Bozma | Düşen / geçen |
|---|---|
| 1a silme kapalı | 2 / 1 |
| 1b silme kayıt yeri yok | 2 / 1 |
| 1c elle silme ucu açık | 1 / 2 |
| 5a yayın ayarı açık | 3 / 84 |
| 5b adsız hâl işletmeciyi yine yazar (TR, tek metin) | 1 / 86 |
| 5c taslak hâli hiç seçilmez | 3 / 84 |
| 6 ikinci destek adresi | 1 / 86 |
| 8a metin iade satırına bakmaz | 3 / 84 |
| 8b sunucu alanı iade satırına bakmaz | 4 / 66 (yeniden üretim koşusu) |
| 7a toplama: 24 saat beklenmez | 1 / 3 |
| 7b toplama: aramanın son kesin bloğuna bakılmaz | 1 / 3 |
| 7c toplama: görülen hash karşılaştırılmaz | 1 / 3 |
| 7d toplama: Ethereum satırı da kabul edilir | 1 / 3 |
| 7e toplama: önizleme de yazar | 2 / 2 |
| 7f izleme: iptal edilmemiş işlem de açılır | 1 / 2 |
| 7g izleme: adres karşılaştırılmaz | 1 / 2 |
| 7h izleme: bitiş süresi yazılmaz | 2 / 1 |

**Koşulmayan:** bildirim başlığının eski hâli (yeni test dört dilde "iade ediliyor" arar) ve ücret tavanı geçişinin bozulması.

## Testler

| Küme | Sonuç | Nerede |
|---|---|---|
| Bütün birim testleri (CI süzgeciyle) | 3636 / 3636 | yerel |
| `FeeCapDescriptionMigrationRehearsalTests` (ileri, geri, ileri) + `InitialMigrationTests` | 8 / 8 | yerel, SQL Server |
| `PostCancelRearmTests` + iptal sayfası testleri | 26 / 26 | yerel, SQL Server |
| `DroppedSweepProcedureTests` | 4 / 4 (ilk koşuda 1 düştü: testin verdiği saat sınırın içindeydi, test düzeltildi) | yerel, SQL Server |
| Ön yüz vitest | 969 geçti, 1 atlandı | yerel |
| Ön yüz lint, tür, dil kataloğu, biçim | temiz | yerel |
| `scripts/loki/loki-config.test.mjs` | 3 / 3 | yerel, tek kapsayıcı |
| `dotnet format --verify-no-changes` | temiz | yerel |

Entegrasyon kümesinin kalanı PR'ın CI'ına bırakıldı (yerel veritabanı sırası dolu). Alarm kuralı bağlantı testleri koşulmadı: `rules.yml` değişmedi (madde 2 ve 3'ün işi).

**Başlamadan önce main CI:** 52738787601, 52738787678, 52735665917 (üçü başarılı). **Çalışma ağacı:** temiz.

## Bilinen sınırlar

- **Sunucuda hiçbir şey denenmedi:** §U, §V ve §P.2a'nın sunucu ve panel adımları yazıldığı gibi koşulmadı. Cloudflare adımları onun belgesinden alındı.
- **Cloudflare'in Resend'in alt alandaki MX kaydına itiraz edip etmeyeceği bilinmiyor** (§P.2a adım 1).
- Gönderilen e-postalarda destek adresi ve "yanıtla" adresi yoktur; eklenmedi.
- Sözleşme sürüm numarası frontend derlemesine geçmiyor: yayında yeniden onay istenecekse kod değişir (backlog `TosVersionNotPassedToBuild`).
- Geç ve fazla ödeme iadesinin bildirimleri hâlâ "iade edildi" der (backlog `OtherRefundNoticesSayDone`).
- Beş ayarın açıklaması da kısmen eski (backlog `SettingDescriptionsPartlyStale`).
- V.2'nin SQL dosyası denetim kaydı yazmaz; yapan kişi elle not düşer.

**Dış varsayım:** TRON işleminin en çok 24 saat geçerli olması (TRON düğümünün kaynak kodunda okundu: `MAXIMUM_TIME_UNTIL_EXPIRATION`, 2027-01-01; zincirde denenmedi). Cloudflare Email Routing adımları (belge, 2027-01-01). **Gerçek uç:** yok.

## Belgeler

05 §9.1 (v3.101) · 07 §7.5 (v4.69) · DEPLOY_RUNBOOK §U, §V, §O.3, §P.2a (yeni), §J.3, §J.7, §M.5 · RESEND_SETUP §2 · doküman geçmişi, backlog (4 kapandı, 3 açıldı: 109 aktif / 211 çözülmüş), durum tablosu, hafıza.

Sürüm numaraları T226 ve T228 ile aynı anda ilerliyor; sonra birleşen kendi numarasını bir artırır.
