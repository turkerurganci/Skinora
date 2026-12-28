# Skinora — Product Discovery Status

**Versiyon: v1.9** | **Bağımlılıklar:** Yok (ara kayıt dokümanı) | **Son güncelleme:** 2026-12-28

> Bu doküman, ürün keşif (product discovery) sürecinde alınan tüm kararları kayıt altında tutan ara dokümandır.
> Product discovery tamamlanmıştır. Final dokümanlar üretilmiştir.

---

## 1. Doküman Durumu

| Doküman | Durum |
|---|---|
| `PRODUCT_DISCOVERY_STATUS.md` | Bu dosya — ara kayıt dokümanı |
| `00_PROJECT_METHODOLOGY.md` | ✓ Oluşturuldu (v0.4) — audit tamamlandı + §10.3 task şablonuna "Test beklentisi" eklendi, §10.5 Öğrenimler dolduruldu |
| `01_PROJECT_VISION.md` | ✓ Oluşturuldu (v1.1) — audit tamamlandı: §6.1 stablecoin ifadesi netleştirildi, Tron TRC-20 ağ bilgisi eklendi |
| `02_PRODUCT_REQUIREMENTS.md` | ✓ Tamamlandı (v2.4) — GPT cross-review tamamlandı (6 round, TEMİZ). Uyumluluk yansıtma: 03/04/07 etkileri yansıtıldı |
| `03_USER_FLOWS.md` | ✓ Tamamlandı (v2.2) — GPT cross-review tamamlandı (5 round, TEMİZ). Uyumluluk yansıtma: 02/04/07 etkileri yansıtıldı |
| `04_UI_SPECS.md` | ✓ Tamamlandı (v3.0) — GPT cross-review tamamlandı (14 round, TEMİZ). Uyumluluk yansıtma: 02/03/07 etkileri yansıtıldı |
| `05_TECHNICAL_ARCHITECTURE.md` | ✓ Tamamlandı (v2.3) — GPT cross-review tamamlandı (8 round, 28 düzeltme, TEMİZ) |
| `06_DATA_MODEL.md` | ✓ Tamamlandı (v4.9) — GPT cross-review tamamlandı (26 round, TEMİZ). v2.1→v4.9: 25 entity, 30+ state/type constraint, arşivleme stratejisi, asset lineage, idempotency lease/concurrency, rounding kuralları, bootstrap env override, audit aktör invariantı. Etki yansıtma: 02/03/05/07/08'e 24 cross-reference uygulandı |
| `07_API_DESIGN.md` | ✓ Tamamlandı (v2.1) — GPT cross-review tamamlandı (6 round, 21 bulgu, TEMİZ). v1.5→v2.1: ToS akış düzeltmesi, EMERGENCY_HOLD entegrasyonu, wallet sanctions standardizasyonu, frozenReason kanonik seti, emergency hold CANCEL dalı kuralları, endpoint envanteri senkronizasyonu. Etki yansıtma: 02/03/08'e 3 cross-reference uygulandı |
| `08_INTEGRATION_SPEC.md` | ✓ Tamamlandı (v2.5) — GPT cross-review tamamlandı (12 round, 57 düzeltme, TEMİZ). v1.3→v2.5: Steam bileşen ayrımı (OpenID/WebAPI/Community), MA kontrolü trade URL kaydına taşındı, TRON solidified endpoint'ler + finality formülü, HD wallet atomiklik cross-ref, wrong-token iki aşamalı izleme + spam koruması, Resend webhook olay matrisi (5 event), Telegram webhook güvenlik + idempotency + 403 ayrıştırma, Discord OAuth2 tam akış + guild-install + 401/403 ayrıştırma, Steam Market fiyat fallback zinciri, TronGrid rate-limit/outage ayrımı. Etki yansıtma: 03/06/07'ye 6 cross-reference uygulandı |
| `09_CODING_GUIDELINES.md` | ✓ Tamamlandı (v0.9) — audit tamamlandı + GPT cross-review tamamlandı (9 round, 24 düzeltme, TEMİZ). R8: cross-module denormalized update atomiklik çelişkisi düzeltildi (§9.6 same-module/cross-module ayrımı), footer versiyon düzeltmesi. R9: Stateless framework istisnası netleştirildi (§6.1). Etki yansıtma: 06 §8.2'ye consistency modeli eklendi. |
| `10_MVP_SCOPE.md` | ✓ Tamamlandı (v1.3) — audit tamamlandı: admin doğrudan iptal + emergency hold eklendi, geo-block + yaş kısıtı eklendi (§2.16), blockchain timeout dondurma eklendi, gas fee açıklaması düzeltildi, edge case listesi genişletildi. v1.3: timeout sonuçları state bazlı matrise çevrildi, multi-bot failover ifadesi aktif custody için daraltıldı, hesap silme kuralları netleştirildi (soft-delete + PII temizleme + anonim audit trail) |
| `11_IMPLEMENTATION_PLAN.md` | ✓ Tamamlandı (v0.5) — audit tamamlandı + GPT cross-review tamamlandı (4 round, TEMİZ). R1: 6 bulgu (4K/1P/1R) — faz kuralı istisnalı, T38→T62 SignalR taşıma, T63a public backend, T63b retention job, T37 placeholder. R2: T77 cold wallet manuel. R3: §4.2 forward pointer netleştirme |
| `12_VALIDATION_PROTOCOL.md` | ✓ Tamamlandı (v0.5) — audit tamamlandı + GPT cross-review tamamlandı (4 round, TEMİZ). v0.2→v0.5: güvenlik VAL maddeleri (A022–A025), mock/real gate ayrımı, KRİTİK kanıt uyumu, EMERGENCY_HOLD maddeleri (C009–C012), kullanıcı iptal maddeleri (B017–B020), asset lineage (D012), Discord (E011), fee glossary, reviewer agent kaynak-güdümlü bundle kuralı |

---

## 2. Ürün Tanımı

**Platform adı:** Skinora

CS2 oyuncuları arasında platform dışında anlaşılmış item satışlarını güvenli hale getiren bir escrow (emanet) servisidir. Marketplace değildir — fiyat belirleme, listeleme veya eşleştirme yapmaz. Sadece "anlaştık, şimdi güvenli takas yapalım" adımını üstlenir.

**Vizyon:** MVP'de CS2 odaklı başlayacak, ileride Dota 2, TF2, Rust gibi diğer Steam oyunlarının item'larına genişleyebilir.

---

## 3. Çözülen Problem

CS2 item alışverişleri çoğunlukla Discord, Steam chat, sosyal medya ve topluluk kanalları üzerinden yapılıyor. Bu işlemlerde dolandırıcılık riski yüksek çünkü güvenli, sistematik ve otomatik bir escrow mekanizması yok.

---

## 4. Detaylı İşlem Akışı

1. **Satıcı işlemi başlatır:** Platform satıcının Steam envanterini okur, satıcı item'ı seçer, fiyatı (USDT veya USDC) ve ödeme timeout süresini belirler. İşlem oluşturulur. Detaylar sabittir — değiştirmek isterse iptal edip yeniden başlatması gerekir.
2. **Alıcı işlemi kabul eder:** Alıcıya bildirim gider (kayıtlıysa platform bildirimi, değilse satıcı davet linkini iletir). Alıcı işlem detaylarını (item, fiyat, komisyon, toplam tutar, timeout süresi) görür ve kabul eder. Henüz ödeme yapmaz — sadece işleme taraf olduğunu onaylar.
3. **Satıcı item'ı platforma gönderir:** Platform satıcıya Steam trade offer gönderir. Satıcı Steam üzerinde kabul eder, item platformun envanterine geçer. Bu adım için ayrı bir timeout süresi vardır.
4. **Alıcı ödemeyi gönderir:** Platform benzersiz bir ödeme adresi üretir. Alıcı kendi cüzdanından bu adrese item fiyatı + komisyon tutarını gönderir. Platform blockchain üzerinde otomatik doğrular. Bu adım için ayrı bir timeout süresi vardır.
5. **Platform ödemeyi doğrular:** Blockchain üzerinden otomatik.
6. **Platform item'ı alıcıya teslim eder:** Platform alıcıya Steam trade offer gönderir. Alıcı Steam üzerinde kabul eder. Bu adım için ayrı bir timeout süresi vardır.
7. **Platform teslimi doğrular:** Steam üzerinden otomatik.
8. **Platform satıcıya ödeme gönderir:** Komisyonu keser, kalan tutarı satıcının cüzdan adresine gönderir.

### 4.1 Timeout Yapısı
| Adım | Timeout |
|---|---|
| Alıcının işlemi kabul etmesi (adım 2) | Ayrı timeout — admin tarafından ayarlanabilir |
| Satıcının trade offer'ı kabul etmesi (adım 3) | Ayrı timeout — admin tarafından ayarlanabilir |
| Alıcının ödemeyi göndermesi (adım 4) | Ayrı timeout — admin min-max ve varsayılan belirler, satıcı bu aralıkta seçer |
| Alıcının teslim trade offer'ını kabul etmesi (adım 6) | Ayrı timeout — admin tarafından ayarlanabilir |
| Herhangi bir timeout dolarsa | İşlem iptal olur, o ana kadar transfer edilen her şey (item ve/veya para) ilgili tarafa iade edilir |

---

## 5. Netleşen Kararlar

### 5.1 Ödeme
| Başlık | Karar |
|---|---|
| Ödeme yöntemi | Kripto (stablecoin) |
| Desteklenen stablecoin'ler | USDT ve USDC |
| Blockchain ağı | Tron (TRC-20) |
| Ödeme modeli | Dış cüzdan — platform cüzdanı yok |
| Ödeme akışı | Her işlem için platform benzersiz bir ödeme adresi üretir, alıcı kendi cüzdanından bu adrese gönderir |
| Ödeme doğrulama | Otomatik — blockchain üzerinden platform doğrular |
| Stablecoin seçimi | Satıcı işlem başlatırken USDT veya USDC'den birini seçer, alıcı o token ile gönderir |
| Fiyat girişi | Satıcı doğrudan stablecoin miktarı olarak girer (örn: 100 USDT) |
| Fiyat kontrolü | Platform fiyata müdahale etmez, iki taraf anlaştıysa fiyat serbesttir |

### 5.2 Ödeme Edge Case'leri
| Senaryo | Karar |
|---|---|
| Eksik tutar gönderilirse | Platform kabul etmez, gelen tutar iade edilir, alıcı doğru tutarı baştan gönderir |
| Fazla tutar gönderilirse | Platform doğru tutarı kabul eder, fazlayı alıcıya iade eder, işlem devam eder |
| Yanlış token gönderilirse | Platform kabul etmez, iade eder |
| Timeout dolduğunda ödeme onaylanmadıysa | İşlem iptal olur, item satıcıya iade edilir. Platform adresi izlemeye devam eder, gecikmeli ödeme gelirse alıcının cüzdanına otomatik iade edilir |

### 5.3 Satıcıya Ödeme
| Başlık | Karar |
|---|---|
| Ödeme zamanı | Item teslimi doğrulandıktan sonra |
| Akış | Platform komisyonu keser, kalan tutarı satıcının cüzdan adresine gönderir |
| Satıcı cüzdan adresi | Profilinde varsayılan adres tanımlar; işlem başlatırken isterse farklı adres girebilir, girmezse profildeki kullanılır |

### 5.4 Cüzdan Adresi Güvenliği
| Başlık | Karar |
|---|---|
| Adres değişikliği | Ek doğrulama istenir (Steam üzerinden tekrar onay) |
| Aktif işlem varken | Profildeki adres değiştirilse bile aktif işlemler eski adresle tamamlanır |
| Yanlış adres riski | Adres girişinde kullanıcıya onay adımı gösterilir |

### 5.5 Gas Fee Yönetimi
| Başlık | Karar |
|---|---|
| Alıcının ödeme gas fee'si | Alıcı karşılar (kendi cüzdanından gönderiyor) |
| Satıcıya gönderim gas fee'si | Komisyondan düşülür |
| İade gas fee'si | İade tutarından düşülür (alıcı karşılar) |
| Koruma eşiği | Gas fee komisyonun belirli bir yüzdesini aşarsa karşı taraftan kesilir (varsayılan %10) |
| Eşik esnekliği | Admin tarafından değiştirilebilir |
| Genel prensip | Platform kendi cebinden gas fee ödemez — tüm gas fee'ler kullanıcıdan karşılanır |

### 5.5.1 İade Politikası
| Başlık | Karar |
|---|---|
| İade tutarı | Tam iade — komisyon dahil iade edilir (alıcı hizmet almadı) |
| İade gas fee'si | İade tutarından düşülür (alıcı alır: fiyat + komisyon - gas fee) |
| Eksik/fazla/yanlış token iadesi | Gas fee iade tutarından düşülür (alıcının hatası, alıcı karşılar) |
| Platform maliyeti | Sıfır — platform hiçbir iade senaryosunda cebinden para çıkarmaz |

### 5.6 İşlem Yapısı
| Başlık | Karar |
|---|---|
| İşlem modeli | Sadece item karşılığı kripto (barter yok) |
| İşlem başına item sayısı | Tek item |
| İşlemi başlatan | Satıcı |
| İşlem detayları | Oluşturulduktan sonra sabittir, değiştirilemez |
| Fiyat referansı | MVP'de kullanıcıya fiyat önerisi veya piyasa fiyatı göstermez. Arka planda piyasa fiyat verisi çekilir ama sadece fraud tespiti için kullanılır |

### 5.7 Item Yönetimi
| Başlık | Karar |
|---|---|
| Envanter okuma | Platform satıcının Steam envanterini okur, satıcı listeden item seçer |
| Item doğrulama | Platform item'ın var olduğunu ve tradeable olduğunu baştan doğrular |
| Item transfer sırası | Önce item platforma gelir, sonra alıcı ödeme yapar (Seçenek A) |
| Desteklenen item türleri | Tüm CS2 item türleri |
| Trade lock'lu item'lar | MVP'de desteklenmeyecek, sadece tradeable item'lar |

### 5.8 Alıcı Belirleme
| Başlık | Karar |
|---|---|
| Yöntem 1 (MVP'de aktif) | Satıcı alıcının Steam ID'sini girer, sadece o kişi işlemi kabul edebilir |
| Alıcı kayıtlıysa | Platform bildirimi gider |
| Alıcı kayıtlı değilse | Satıcıya davet linki verilir, kendisi iletir |
| Yöntem 2 (MVP'de pasif) | Açık link — ilk kabul eden alıcı olur. Admin tarafından aktif/pasif yapılabilir |

### 5.9 İptal Kuralları
| Başlık | Karar |
|---|---|
| Alıcı henüz ödeme yapmadıysa | Satıcı iptal edebilir, item iade edilir |
| Alıcı ödemeyi yaktıysa | Satıcı tek taraflı iptal edemez |
| Alıcı teslim trade offer'ını kabul etmezse (timeout) | Item satıcıya iade, para alıcıya iade, işlem iptal |

### 5.10 Komisyon
| Başlık | Karar |
|---|---|
| Komisyonu ödeyen | Alıcı |
| Varsayılan oran | %2 |
| Oran esnekliği | Admin tarafından değiştirilebilir |
| Gelir modeli | MVP'de sadece komisyon, ileride genişleyecek |

### 5.11 İşlem Limitleri
| Başlık | Karar |
|---|---|
| Min/max işlem tutarı | Admin tarafından dinamik olarak belirlenebilir |
| Eşzamanlı aktif işlem limiti | Var — admin tarafından değiştirilebilir |
| İptal sonrası cooldown | Var — admin tarafından değiştirilebilir |

### 5.12 Dispute (Anlaşmazlık)
| Başlık | Karar |
|---|---|
| Ödeme itirazı | Otomatik doğrulama ile sistem cevaplar (blockchain) |
| Teslim itirazı | Otomatik doğrulama ile sistem cevaplar (Steam) |
| Yanlış item itirazı | Kullanıcı itiraz edebilir, sistem otomatik doğrulama ile cevaplar |
| Otomatik çözüm yetersizse | Admin'e eskalasyon yolu var (detayları ileriye bırakıldı) |

### 5.13 Kullanıcı Girişi ve Kimlik
| Başlık | Karar |
|---|---|
| Giriş yöntemi | Steam ile giriş |
| KYC | MVP'de yok |
| Steam Mobile Authenticator | Zorunlu — aktif olmayan kullanıcılar işlem başlatamaz |

### 5.14 Kullanıcı İtibar Skoru
| Başlık | Karar |
|---|---|
| İtibar sistemi | Var |
| Kriterler | Tamamlanan işlem sayısı, başarılı işlem oranı, hesap yaşı |
| Kullanıcı yorumu/değerlendirmesi | MVP'de yok, ileride eklenecek |

### 5.15 Fraud / Abuse Önlemleri
| Başlık | Karar |
|---|---|
| Wash trading | Aynı alıcı-satıcı çifti arasında ardışık işlemler arasında en az 1 ay olmalı. Bu süreden kısa aralıkla yapılan işlemler skora etki etmez ama işlem engellenmez |
| Sahte işlem başlatma | İptal limiti (admin tarafından dinamik belirlenir), iptal oranı itibar skorunu etkiler, iptal sebebi zorunlu |
| Hesap çalma | Yeni hesaptan ilk işlemde sınırlı işlem limiti (admin tarafından dinamik belirlenir), cüzdan adresi değişikliğinde ek doğrulama, anormal davranış tespiti ve flag'leme |
| Kara para aklama riski | Platform arka planda item piyasa fiyatını çeker. Sapma eşiği admin tarafından belirlenir. Eşiği aşan işlemler otomatik flag'lenir ve admin onayı bekler. Kısa sürede yüksek hacim tespiti (eşikler admin tarafından belirlenir). İleride yüksek tutarlı işlemler için KYC düşünülebilir |

### 5.16 Platform Steam Hesapları
| Başlık | Karar |
|---|---|
| Hesap yapısı | Birden fazla Steam hesabı ile çalışılacak, risk dağıtılacak |
| Hesap kısıtlanırsa | Aktif işlemler diğer hesaplar üzerinden devam edebilecek |
| İzleme | Platform Steam hesaplarının durumu admin panelinden izlenebilecek |

### 5.17 Hedef Pazar
| Başlık | Karar |
|---|---|
| Kapsam | Global |

### 5.18 Dil Desteği
| Başlık | Karar |
|---|---|
| MVP dilleri | İngilizce, Çince, İspanyolca, Türkçe |

### 5.19 Admin Paneli
| Başlık | Karar |
|---|---|
| Admin paneli | Var |
| Roller | Süper admin + özel rol grupları |
| Yetki yönetimi | Süper admin rol ve yetkileri belirler |

### 5.20 Kullanıcı Dashboard
| Başlık | Karar |
|---|---|
| Dashboard | Var |
| İçerik | Aktif işlemler ve durumları, geçmiş işlem geçmişi, cüzdan/ödeme bilgileri, profil ve itibar skoru, bildirimler |

### 5.21 Bildirim Kanalları
| Başlık | Karar |
|---|---|
| Platform içi bildirim | Var |
| Email | Var |
| Telegram/Discord bot | Var |

### 5.22 Bildirim Tetikleyicileri
| Hedef | Bildirimler |
|---|---|
| Satıcı bildirimleri | Alıcı işlemi kabul etti, ödeme geldi, işlem tamamlandı, ödeme gönderildi |
| Alıcı bildirimleri | Yeni işlem daveti, item platforma ulaştı — ödeme yapabilirsin, item'ın gönderildi — trade offer'ı kabul et, işlem tamamlandı, dispute sonucu |
| Her iki taraf | Timeout yaklaşıyor, işlem iptal oldu |
| Admin | Flag'lenmiş işlem, anormal davranış tespiti |

### 5.23 Platform ve Erişim
| Başlık | Karar |
|---|---|
| MVP platformu | Web |
| Mobil uygulama | MVP sonrası eklenecek |
| Landing page | MVP'de olacak |
| İşlem geçmişi saklama | Süresiz |

### 5.24 Hesap Yönetimi
| Başlık | Karar |
|---|---|
| Hesap silme/deaktif etme | Kullanıcı hesabını silebilir veya deaktif edebilir |
| Aktif işlem varken | Hesap silinemez — önce işlemlerin tamamlanması veya iptal edilmesi gerekir |
| Veri saklama | Hesap silindiğinde kişisel veriler temizlenir, işlem geçmişi anonim olarak saklanır (audit trail) |

### 5.25 Downtime Yönetimi
| Başlık | Karar |
|---|---|
| Platform bakımı | Aktif işlemlerin timeout süreleri dondurulur, bakım bitince kaldığı yerden devam eder. Kullanıcılara önceden bildirim gönderilir |
| Steam kesintisi | Aynı yaklaşım — Steam kaynaklı kesintilerde aktif işlemlerin timeout süreleri dondurulur |

### 5.26 Platform Sorumluluğu
| Başlık | Karar |
|---|---|
| Platformun garanti ettiği | Ödeme doğrulama, item'ın emanet süresince güvenle tutulması, doğru item'ın doğru kişiye teslimi, timeout'larda iade |
| Platformun sorumlu olmadığı | Steam'in item'a el koyması veya hesap banlaması, item'ın çalıntı çıkması, blockchain ağındaki olağandışı durumlar, Steam'in trade sistemini değiştirmesi |
| Genel yaklaşım | Platform kendi sürecini garanti eder, üçüncü taraflardan kaynaklanan sorunlarda sorumluluk kabul etmez |

### 5.27 Kullanıcı Sözleşmesi
| Başlık | Karar |
|---|---|
| Kullanıcı sözleşmesi | Olacak |
| İçerik | Detayları ileriye bırakıldı |

### 5.28 Başarı Kriterleri
| Başlık | Karar |
|---|---|
| Büyüme | Haftalık/aylık tamamlanan işlem sayısı, yeni kullanıcı kazanımı, geri dönüş oranı |
| Güvenilirlik | Başarılı işlem tamamlanma oranı, otomatik doğrulama hata oranı, dispute/eskalasyon oranı |
| Gelir | Aylık komisyon geliri |
| Güven | Tekrar kullanım oranı |
| Hedef rakamlar | Sonraya bırakıldı |

### 5.29 Pazar Yeri (2026-12-27)

Kuralların tamamı: 02 §24. **Sahip** = proje sahibinin açık kararı. **Öneri ⚠** = proje sahibi "çok kritik sorun varsa sor, diğerlerini kendin önerinle devam et" dedikten sonra öneriyle kaydedildi; faz kapısından önce tek listede gösterilir.

| Başlık | Karar | Kaynak |
|---|---|---|
| Özellik | Satıcı envanterinden satışa koyar; aynı ürünün satıcıları tek sayfada fiyatlarıyla listelenir, satın alınabilir en ucuz başta; teslim satıcıdan alıcıya P2P altyapısıyla | Sahip |
| Zaman | Canlıya çıkıştan önce | Sahip |
| Yöntem | Playbook aşamaları: keşif → belgeler → plan → yapım; ayrı faz | Sahip sordu, öneri yazıldı, itiraz gelmedi |
| P2P | Etkilenmez; pazar yeri kolaylık için kendi akışını kullanabilir | Sahip |
| P2P'ye dokunan istisnalar | Tam liste 02 §24.1'de. Göndermeden önceki son denetim listeye girmez: P2P'deki ayrı bir hata düzeltmesidir, pazar yerinden bağımsız ve önce yapıldı (T172t, PR #429). Steam envanter okuma sınırı da ortaktır: Steam engel koyarsa P2P adımları gecikebilir; pazar yeri okumalarına üst sınır konur (08) | Öneri ⚠ |
| Giriş sayfası (**özellikle gösterilecek**) | Giriş yapmış kullanıcı `/` adresinde bugünkü gibi paneline gider. Girişsiz ziyaretçi pazar yerini görür; bugünkü tanıtım sayfası `/private-sale` adresine taşınır. Girişli kullanıcı `/private-sale` sayfasını da görür; pazar yeri kapalıyken bu adres `/`'a yönlendirilir | Öneri ⚠ |
| Sipariş sırası | Önce satıcı onayı, sonra ödeme | Sahip |
| Onay beklerken işaret, askı, yaptırım (güvenlik / uyum) | Taraflardan biri işaretlenir, askıya alınır ya da yaptırım listesiyle eşleşirse onay bekleyen siparişleri o an kapanır; satıcı onayında iki hesap ve sabitlenen adresler yeniden denetlenir. Karşı tarafa neden söylenmez, hiçbir sayaca yazılmaz | Öneri ⚠ |
| Cevap vermeyen satıcı | Süre dolunca ilanları gizlenir, sıradaki teklif başa geçer; dönünce tek işlemle açar | Sahip |
| Satıcı seçimi | Alıcı baştaki teklife mecbur değil | Sahip |
| Ekran görünümü ve ek özellikler | Kurumsal, açık renkli taslak onaylandı. İlk sürüme girer: satıcı profili, ortalama onay süresi ve teslim oranı, satıcı filtreleri, satır görünümü, toplu fiyat değiştirme, sipariş işlem kaydı, satıcının ödemeler sayfası. Sonraya: takip listesi ve fiyat alarmı, fiyat geçmişi ve son satışlar, satış raporları ve CSV, PDF özeti | Sahip |
| Satıcı ölçülerinin tanımı | Son 90 gün; en az 3 sipariş eşiği her ölçünün kendi paydasına uygulanır. Geri alınan takas ve satıcı aleyhine biten itiraz teslim edilmemiş sayılır. Varsayılan sıralamayı ve puanı etkilemez, alıcı isterse onay süresine göre sıralar. Tamamlanan satış iki kanalı sayar, alımları saymaz | Öneri ⚠ |
| İlk sürüm | Girer: arama, filtre, ürün sayfası, satıcı listesi, satın alma, toplu satışa koyma, fiyat değiştirme. Sonraya: pazarlık, alım emri, açık artırma, sepet | Sahip |
| Komisyon gösterimi | Listede satıcının fiyatı; komisyon satın alırken ayrı satır, alıcı öder | Sahip ("komisyon ayrı"); "alıcı öder" bizim yorumumuz, sahibe yazıldı, itiraz gelmedi |
| Süreler | Satıcı onayı 30 dk · ödeme 60 dk · gönderim 12 saat | Sahip |
| Girişsiz gezme | Açık; giriş satın alırken ve satarken | Sahip |
| Satıcıya fiyat rehberi | Sitedeki en ucuz + Steam fiyatı, yalnız satıcıya | Sahip |
| İlan ömrü | 30 gün, tek işlemle uzatma | Sahip |
| Limitler | İlan 100 / yeni hesap 10; onaylanmış ve teslim edilmemiş sipariş 5 / 3; onay bekleyen sipariş ve mutabakat bekleyen satış sayılmaz | Öneri ⚠ |
| Ödemeyen alıcı | En çok 3 ödenmemiş sipariş; aynı satıcıda onay bekleyen 1. 24 saatte satıcı onayından önce kapanan 5 / yeni hesap 3, onaydan sonra ödenmeyen 3 / 2 sipariş → 24 saat sipariş yasağı. Onaydan sonra vazgeçme ya da ödememe puana da yazılır | Öneri ⚠ |
| Göstermelik satıcı | 7 günde en az 3 farklı alıcıyla 3 olay (ret, satıcı kaynaklı engel, ödemeden önce iptal, cevapsızlık dönemi) → 24 saat satışa çıkamaz. Aynı yokluktaki bütün cevapsız siparişler tek olaydır; engel alıcıdan ya da Steam'den geldiyse sayılmaz. Yasak başlayınca bekleyen siparişler kusursuz kapanır, bitince ilanlar döner | Öneri ⚠ |
| Uyuyan satıcı (**özellikle gösterilecek**) | Satıcı uyurken verilen tek sipariş, bütün ilanlarını dönene kadar gizletebilir; tek işlemle açar | Öneri ⚠ |
| Cevapsızlık ve ret | Puanı düşürmez, yalnız satış yasağı sayacına yazılır. Reddedilen ve onaydan sonra satıcının iptal ettiği ilan listeye dönmez | Öneri ⚠ |
| Satıcı limiti dolunca | İlanları gizlenir, yer açılınca döner; onay bekleyen siparişleri kusursuz kapanır | Öneri ⚠ |
| İlandaki eşyayla P2P | P2P işlemi açılınca ilan kalkar; eşyanın süren siparişi varsa P2P işlemi açılamaz | Öneri ⚠ |
| Kara para kontrolleri | Uyuyan hesap ilanda, yüksek hacim siparişte bakılır; iki kanal birlikte, pazar yerinden yalnız ödenmiş siparişler. Yüksek hacim eşiği ayrı (24 saatte 20 sipariş ya da 10.000 USDT, varsayım); aşılınca satıcının bütün ilanları gizlenir, bekleyen siparişleri kusursuz kapanır, yönetici bakar. Sonuç satıcıya bildirilir; onaylanmazsa ekranı destek yolunu gösterir, yönetici kararını sonradan çevirebilir | Öneri ⚠ |
| Sayaçların kanalı | Eşzamanlı işlem, yeni hesap ve iptal limitleri iki kanalda ayrı. Puan, teslim etmeme yaptırımı ve aynı çift kuralı birlikte sayılır (P2P değişmez kuralının istisnası) | Öneri ⚠ |
| Alıcı ve satıcı koşulları | P2P'nin bütün hesap ve adres kontrolleri eşya ayrılmadan önce yapılır; satıcı koşulları siparişte yeniden bakılır | Öneri ⚠ |
| Sabitlenenler | Fiyat, komisyon, ağ, ağ ücreti ve adresler sipariş anında sabitlenir; adresini yeni değiştiren satıcının o ağdaki ilanı bekleme süresi dolana kadar satın alınamaz | Öneri ⚠ |
| Geç kesinleşen ödeme | Ödeme süresi dolunca kesinleşme payı beklenir (Ethereum 25 dk, TRON 5 dk); süresinde gönderilen yeterli ödeme bu payda kesinleşirse sipariş sürer. Bu sırada iki taraf da iptal edemez | Öneri ⚠ |
| Ağ kapasitesi (**özellikle gösterilecek**) | TRON, izleme kapasitesi büyütülene kadar pazar yerinde kapalı; o zamana kadar yalnız Ethereum. Sipariş tavanı yalnız TRON'da. Ethereum'un kotası ayrı satırdadır | Öneri ⚠ |
| Ethereum izlemesinin planı | Ücretsiz planda kalınır; bakiye mutabakatı 6 saatte bir çalışır (iki kanal birlikte, P2P dahil). Gelen ödemenin algılanması değişmez; bir para farkı en geç yaklaşık 6 saatte görülür. Kota %80'e gelince yöneticiye alarm gider ve ücretli plan o zaman yeniden sorulur. İlgili iş (T180) kurulana kadar bugünkü saatlik sıklık sürer | Sahip (2026-12-27) |
| Para çıkış sınırları (**özellikle gösterilecek**) | Satıcı ödemesi (ağ başına 24 saatte 9.000 $) ve iade (100 $) tavanları iki kanalda ortak kalır, yükseltilmez. Pazar yeri ödemede en çok üçte ikisini, kendiliğinden giden iadede yarısını kullanır; aşan **pazar yeri** ödemesi sırada bekler. İade payı bugün 50 $ olduğu için bundan büyük her pazar yeri iadesi yönetici kararı ister. Tavan dolarsa P2P ödemesi de sırada bekler (aşağıdaki satır). Ödenmiş ama satıcıya gitmemiş toplam 60.000 $'ı aşınca o ağda yeni sipariş durur. Bu sınır toplamı sınırlar, geliş hızını değil: satışlar çok hızlı gelirse son satıcı 7 günlük mutabakata ek en kötü hâlde **küçük tutarlarda yaklaşık 10 gün, 2.000 $'ın biraz üstündeki eşyalarda yaklaşık 15 gün** bekler; P2P tavanın üçte birinden fazlasını kullanırsa daha uzun (hesap). Daha yavaş gelişte yalnız küçük tutarlarda ek bekleme 3 günü geçmez. Ağ, toplam 54.000 $'a inince yeniden açılır; satıcıya satışa koyarken "yoğun günlerde sırada bekleyebilir" denir. Başarısız ödeme bugün elle çözülür; yeniden gönderme aracı bugün yok, pazar yeri açılmadan önce yapılır (05 §12.13) | Öneri ⚠ |
| Tavan dolunca P2P ödemesi | P2P satıcı ödemesi de sırada bekler, başarısız olmaz; yer açılınca kendiliğinden gider. Tavan (ağ başına 24 saatte 9.000 $) büyütülmez, P2P'nin önceliği sürer. Satıcı ödemesinin sırada olduğunu, yönetici bekleyen toplamı görür. İade tavanı (100 $) bu kararın dışındadır | Sahip (2026-12-27) |
| Tavan dolunca sıcak cüzdandan çıkan P2P iadesi (**özellikle gösterilecek**) | O da aynı biçimde bekler. Sahibin kararı yalnız satıcı ödemesini andığı için ayrıca gösterilir | Öneri ⚠ |
| Gidip gitmediği belirsiz ödeme | "Gönderilmedi" beyanı aracı yapılmaz. Ödeme alarm verir, yer tutmaya devam eder, zincir kanıtına bakılarak elle (veritabanı işiyle, iki kişi) çözülür. Gitmediği kesin olan ödemenin yeniden gönderme aracı ayrıdır ve yapılır | Sahip (2026-12-27) |
| Zamanı belirsiz ödemede karar | Tek yöneticinin kararı, zorunlu not ve denetim kaydı yeter; ikinci onay istenmez | Öneri ⚠ |
| Bekleyen ödemenin güvenliği | Para, yer açılana kadar siparişin kendi adresinde kalır. Göndermeden hemen önce itiraz, dondurma ve iade yeniden bakılır; aynı işlem için hem ödeme hem iade gidemez. Pay ve tavanda yer olup olmadığı gönderim anında yeniden denetlenir; yer yoksa ödeme bekler, başarısız olmaz. Onay bekleyen kaydın payı tutup tutmadığı 08'de belirlenir | Öneri ⚠ |
| Ödeme kuyruğunda açılma eşiği ve bildirim | Ağ 60.000 $'da yeni siparişe kapanır, bunun %90'ında (54.000 $; yönetici ayarı) yeniden açılır. Ağ kaynaklı gizlenmede satıcıya bildirim gitmez, yalnız ekranda "Yoğunluk nedeniyle yeni sipariş geçici olarak kapalı; kendiliğinden açılacak" yazar | Öneri ⚠ |
| Yönetici sipariş iptalinde ilan | Onaydan önce iptal: ilan yayın koşuluna bakılarak listeye döner, kimseye kusur yazılmaz. Onaydan sonra iptal: ilan listeye dönmez, satıcı yeniden yayınlayabilir | Öneri ⚠ |
| Toplam değişirse | Alıcı onaylarken fiyat, komisyon ya da ağ ücreti değişirse yeni toplam için yeniden onay istenir | Öneri ⚠ |
| Yöneticinin kaldırdığı ilan | Yeniden açılmaz; aynı eşyayla yeni ilan incelemeye düşer | Öneri ⚠ |
| Varsayılan görünüm (**özellikle gösterilecek**) | Pazar yeri açılınca bütün site açık renkle başlar; kullanıcının seçtiği görünüm korunur | Öneri ⚠ |
| Aynı ürün tanımı | Aynı Steam pazar adı; aşınma, desen, çıkartma teklif satırında | Öneri ⚠ |
| Satıcı gizliliği | Sipariş onaylanmadan Steam profili gösterilmez; satıcı adındaki bağlantı ve SteamID benzeri metin süzülür | Öneri ⚠ |
| Satıcı gizliliğinin sınırı (**özellikle gösterilecek**) | Bugünkü herkese açık profil sayfası (S09) değişmez. SteamID'si başka yerden bulunan bir adayın o satıcı olduğu, bu sayfadaki puan ve sayılarla doğrulanabilir; bu yol kabul edilir, uca istek sınırı 07'de kararlaştırılır | Öneri ⚠ |
| Yeni ağa ilk iade ve ödeme adresi (**özellikle gösterilecek**) | Bugünkü P2P kuralı aynen: başka ağda iade adresi olan alıcı, başka ağda ödeme adresi olan satıcı yeni ağa adres eklerken Steam onayı verir; bekleme süresi dolana kadar alıcı o ağda sipariş veremez, satıcı satışa koyamaz. Pazar yeri yalnız Ethereum'la açılacağı için TRON kullanan bugünkü alıcılar ilk siparişte, satıcılar ilk ilanda bekler; ekranda önceden söylenir | Öneri ⚠ |
| İlan güncelliği | Sürekli tarama yok; satın alma ve onay anında taze okuma. Gizli envanter bütün ilanları gizler. Kendi koşulu yüzünden geçemeyen "Satın al" denemesi saatte 10 | Öneri ⚠ |
| İkinci Steam okuma hesabı | Pazar yerinin envanter okumaları için ikinci bir Steam okuma hesabı kullanılır; hesabı sahip sağlar, yeni açılmış olması gerekmez. Bugünkü okuma hesabı teslim, mutabakat ve ödeme doğrulamasında kalır, pazar yerinin envanter yükü ona binmez. İkinci hesap engellenir, kapanır ya da oturumu düşerse girişsiz okumaya dönülür; para tarafı etkilenmez. Ayrı çıkış adresi yalnız yedektir. Ölçülmedi: iki hesabın sınırının ayrı sayılıp sayılmadığı (2026-12-27 denemesinde cevap çıkmadı, sonraya bırakıldı); hesabın kendi envanterini, takas bağlantısı kayıtlı olmayan satıcıyı ve gizli envanteri okuyup okuyamadığı (08 §11.2) | Sahip (2026-12-27) |
| Fiyat sapması | Üst (%100) ya da alt (%60) eşiği aşan ilan yayınlanmadan yönetici incelemesine düşer (değerler varsayım). Fiyat kaynağı ve eşikler P2P'den ayrı; P2P'nin fiyat denetimi bugünkü hâlinde kalır | Öneri ⚠ |
| Açma-kapama | Pazar yeri ayrı ayarla kapanır, kapalı başlar; onaylanmış siparişler ve P2P etkilenmez, onay bekleyenler kusursuz kapanır | Öneri ⚠ |

---

## 6. Rekabet ve Konumlandırma

> **2026-12-27:** pazar yeri kararıyla (§5.29) ilk madde yalnız P2P akışı için geçerlidir.

- Marketplace'lerden (CS.Money, Skinport, Buff163) farkı: eşleştirme yapmıyor, zaten anlaşmış taraflara güvenli teslim hizmeti sunuyor
- Middleman hizmetlerinden farkı: süreç otomatik ve kişiye bağımlı değil

---

## 7. Kapsam Dışı (MVP'de Olmayacak)
- ~~Marketplace özellikleri (listeleme, arama, eşleştirme)~~ → kapsama alındı (2026-12-27, §5.29)
- Barter (item-item takas)
- Çoklu item işlemleri
- Trade lock'lu item desteği
- KYC (yüksek tutarlı işlemler için ileride düşünülecek)
- Platform cüzdanı (bakiye yükleme)
- Admin eskalasyon sürecinin detayları
- Mobil uygulama
- Kullanıcı yorum/değerlendirme sistemi
- Kullanıcıya fiyat referansı / piyasa fiyatı gösterimi (istisna: pazar yerinde satıcıya fiyat rehberi, §5.29)
- Ek gelir kanalları (premium üyelik vb.)
- Diğer Steam oyunları desteği (Dota 2, TF2, Rust vb.)

---

## 8. Tartışması Devam Eden / Detaylandırılacak Konular

Aşağıdaki başlıklar "olacağına karar verildi ama detayları ileriye bırakıldı" kategorisinde:

- Kullanıcı sözleşmesi / terms of service içeriği
- Admin eskalasyon sürecinin detayları
- Bildirim mesaj içerikleri
- Platform Steam hesaplarının yönetim detayları
- Steam Mobile Authenticator kontrolünün detayları

---

## 9. Sonraki Adımlar

- `04_UI_SPECS.md` ✓ oluşturuldu
- `05_TECHNICAL_ARCHITECTURE.md` ✓ oluşturuldu
- `02_PRODUCT_REQUIREMENTS.md` ✓ deep review tamamlandı (v1.2)
- ✓ 02 v1.1 downstream yansıtma tamamlandı (03 v1.3, 04 v1.1, 10 v1.1)
- `04_UI_SPECS.md` ✓ deep review tamamlandı (v1.2) — 8 bulgu uygulandı
- `06_DATA_MODEL.md` ✓ deep review tamamlandı (v1.2) — 8 bulgu uygulandı + AuditLog entity eklendi
- ✓ Checkpoint-2 tamamlandı — 05 v1.2 (iade hedefi + state diagram), 06 v1.3 (AuditAction temizliği), 00 öğrenimler
- ✓ Checkpoint-4 tamamlandı — CANCELLED_ADMIN eklendi (03, 04, 05, 06, 00), STEAM_TRADE_URL_CHANGED kaldırıldı (06), new_account_period_days eklendi (06)
- ✓ Aşama 6 — API Tasarımı tamamlandı (`07_API_DESIGN.md` v1.0): 60 REST endpoint + 2 SignalR hub, 10 konvansiyon, 8 GAP çözümü
- ✓ Aşama 7 — Entegrasyon Spesifikasyonları tamamlandı (`08_INTEGRATION_SPEC.md` v1.1): 9 entegrasyon, audit 9 bulgu uygulandı, CP14 çapraz kontrol tamamlandı. Geriye dönük etki: 07 v1.2 (Telegram webhook endpoint W1 eklendi)
- ✓ Aşama 8 — Kodlama Kılavuzu tamamlandı (`09_CODING_GUIDELINES.md` v0.9): audit + GPT cross-review (7 round, 21 düzeltme, TEMİZ)
- ✓ Aşama 9 — MVP Kapsamı tamamlandı (`10_MVP_SCOPE.md` v1.3): audit tamamlandı
- ✓ Aşama 10 — Implementation Plan tamamlandı (`11_IMPLEMENTATION_PLAN.md` v0.5): audit + GPT cross-review (4 round, TEMİZ)
- Sonraki: Aşama 10 — Doğrulama Protokolü (`12_VALIDATION_PROTOCOL.md`)

---

## 10. Checkpoint Log

> Her checkpoint sonucu buraya özet olarak eklenir. Detaylı çıktı checkpoint sırasında proje sahibiyle paylaşılır.

| # | Tarih | Aşama | Genel Durum | Özet | Aksiyon Sayısı |
|---|-------|-------|-------------|------|----------------|
| 1 | 2026-03-14 | Aşama 4→5 geçişi | ⚠ Dikkat gerektiren noktalar var | 2 tutarsızlık: (1) İade gas fee kaynağı 02 vs Discovery uyumsuz, (2) Vizyon "tek stablecoin" ifadesi belirsiz. 5 açık karar mevcut aşama için blocker değil. 6 doküman genel olarak yüksek tutarlılıkta. | 2 |
| 2 | 2026-03-15 | Aşama 5→6 geçişi | ⚠ Dikkat gerektiren noktalar var → ✓ Düzeltildi | 3 tutarsızlık + 1 eksik: (1) 05 §3.3 iade hedefi "kaynak adres" → "iade adresi" düzeltildi, (2) 05 §4.2 state diagram'a 6 eksik iptal/red geçişi eklendi, (3) 06 §2.19 uygulanamaz AuditAction değerleri kaldırıldı + WALLET_ADDRESS_CHANGED eklendi, (4) 00 §6.4 Aşama 5 Öğrenimleri dolduruldu. Önceki CP1 bulguları: iade gas fee ✓ giderilmiş, vizyon ifadesi kabul edilebilir. | 4 → 0 |
| 3 | 2026-03-15 | Aşama 6 öncesi | ⚠ → ✓ Düzeltildi | 1 tutarsızlık: 05 §8.1 Redis container açıklaması "broker, jobs" → "rate limiting" düzeltildi (05'in kendi §2.5 ve §5.2 ile çelişiyordu). 12 durumluk TransactionStatus tüm dokümanlarda tutarlı. Tüm önceki CP bulguları çözülmüş. API Tasarımına geçişe hazır. | 1 → 0 |
| 4 | 2026-03-15 | Aşama 6 öncesi (final) | ⚠ → ✓ Düzeltildi | 3 bulgu: (1) 06 §2.19 STEAM_TRADE_URL_CHANGED AuditAction kaldırıldı — sidecar Steam API'den otomatik çeker, (2) CANCELLED_ADMIN 13. TransactionStatus olarak 03, 04, 05, 06, 00'a eklendi + FLAGGED → admin_approve/admin_reject geçişleri 05 §4.2'ye tanımlandı, (3) 06 §3.17 SystemSetting'e `new_account_period_days` eklendi. | 3 → 0 |
| 5 | 2026-03-15 | Aşama 6 öncesi (cross-check) | ⚠ → ✓ Düzeltildi | İçerik tutarsızlığı yok — 13 durumluk TransactionStatus, iade politikası, gas fee, komisyon, timeout, dil desteği, dispute kuralları, cüzdan güvenliği tüm dokümanlarda tam tutarlı. 1 kozmetik bulgu: 5 dokümanda (00, 03, 04, 05, 06) footer versiyon numarası header ile uyumsuzdu → düzeltildi. Tüm önceki CP bulguları çözülmüş. API Tasarımına geçişe hazır. | 1 → 0 |
| 6 | 2026-03-15 | Aşama 0 (Metodoloji) | ✓ Yolunda | 00_PROJECT_METHODOLOGY.md v0.3 tam checkpoint. 6 kontrol adımının tamamı yolunda: yol haritası tutarlı, doküman durumları eşleşiyor, 8 tamamlanmış doküman arasında çapraz tutarsızlık yok, 5 açık karar bu aşama için blocker değil, beklenen çıktı mevcut, geriye dönük etki yok. TransactionStatus (13), iade politikası, gas fee, komisyon, timeout tüm dokümanlarda tam tutarlı. Tüm önceki CP bulguları çözülmüş. | 0 |
| 7 | 2026-03-15 | Aşama 1 (Vizyon) | ✓ Yolunda | 01_PROJECT_VISION.md v1.1 tam checkpoint. 6 kontrol adımının tamamı yolunda: yol haritası tutarlı, doküman durumu PRODUCT_DISCOVERY_STATUS ile eşleşiyor, 13 alan 8 dokümanla çapraz kontrol edildi — tutarsızlık yok, 5 açık karar bu aşama için blocker değil, Aşama 1'in 4 beklenen çıktısı mevcut, sonraki aşamalarda vizyon dokümanını geçersiz kılan karar yok. | 0 |
| 8 | 2026-03-16 | Aşama 2 (Gereksinimler) | ✓ Yolunda | 02_PRODUCT_REQUIREMENTS.md v1.5 tam checkpoint. 6 kontrol adımının tamamı yolunda: yol haritası tutarlı, doküman durumu PRODUCT_DISCOVERY_STATUS ile eşleşiyor, 17 kritik alan 8 dokümanla çapraz kontrol edildi — tutarsızlık yok (TransactionStatus 13 durum, komisyon %2, dil desteği 4 dil, iade politikası, gas fee %10, dispute kuralları, timeout uyarısı, cüzdan güvenliği, hesap silme, bildirimler, fraud önlemleri tümü tutarlı), 5 açık karar bu aşama için blocker değil, Aşama 1'in 4 beklenen çıktısı mevcut, sonraki aşamalarda 02'yi geçersiz kılan karar yok. Tüm önceki CP bulguları çözülmüş. | 0 |
| 9 | 2026-03-16 | Aşama 3 (Kullanıcı Akışları) | ✓ Yolunda | 03_USER_FLOWS.md v1.5 tam checkpoint. 6 kontrol adımının tamamı yolunda: yol haritası tutarlı, doküman durumu PRODUCT_DISCOVERY_STATUS ile eşleşiyor, 20 kritik alan 8 dokümanla çapraz kontrol edildi — tutarsızlık yok (TransactionStatus 13 durum, komisyon %2, iade politikası, gas fee %10, dispute kuralları, cüzdan güvenliği, hesap yönetimi, timeout dondurma, bildirimler, alıcı belirleme, iptal kuralları, wash trading, fraud flag'leme, stablecoin seçimi, ödeme edge case'ler, admin parametreleri tümü tutarlı), 5 açık karar bu aşama için blocker değil, beklenen çıktı (03_USER_FLOWS.md) mevcut, geriye dönük etki yok — downstream dokümanlar (04, 05, 06) ile tutarlılık doğrulandı. Tüm önceki CP bulguları çözülmüş. | 0 |
| 10 | 2026-03-16 | Aşama 4 (UI/UX Tasarım) | ✓ Yolunda | 04_UI_SPECS.md v1.4 tam checkpoint. 6 kontrol adımının tamamı yolunda: yol haritası tutarlı (01→02→03→04 sıralı tamamlanmış), doküman durumu PRODUCT_DISCOVERY_STATUS ile eşleşiyor (v1.4 header/footer uyumlu), 20 kritik alan 8 dokümanla çapraz kontrol edildi — tutarsızlık yok (TransactionStatus 13 durum, komisyon %2, dil desteği 4 dil, iade politikası, gas fee %10, dispute kuralları, cüzdan güvenliği, alıcı belirleme, timeout uyarı eşiği, bildirim kanalları, hesap yönetimi, admin roller, Steam hesap izleme, fraud flag türleri, iptal kuralları, ekran envanteri 20 ekran, itibar skoru, ödeme edge case'ler, CANCELLED_ADMIN, Audit Log tümü tutarlı), 5 açık karar bu aşama için blocker değil, beklenen çıktı (04_UI_SPECS.md) mevcut, geriye dönük etki yok — downstream dokümanlar (05, 06) ile tutarlılık doğrulandı. Traceability matrix iki yönlü boşluk yok. Tüm önceki CP bulguları çözülmüş. | 0 |
| 11 | 2026-03-16 | Aşama 5 (Teknik Mimari) | ✓ Yolunda | 05_TECHNICAL_ARCHITECTURE.md v1.4 tam checkpoint. 6 kontrol adımının tamamı yolunda: yol haritası tutarlı (01→02→03→04→05→06 sıralı tamamlanmış), doküman durumu PRODUCT_DISCOVERY_STATUS ile eşleşiyor (v1.4 header/footer uyumlu), 22 kritik alan 8 dokümanla çapraz kontrol edildi — tutarsızlık yok (TransactionStatus 13 durum, komisyon %2, dil desteği 4 dil, iade politikası, gas fee %10, timeout uyarı eşiği, dispute kuralları, cüzdan güvenliği, hesap silme, bildirim kanalları, alıcı belirleme, Steam bot seçimi, Outbox pattern, blockchain 20 blok onay, gecikmeli ödeme izleme, Redis kullanımı, iptal kuralları, FLAGGED geçişleri, trade offer retry, satıcıya ödeme retry, timeout dondurma, audit trail hybrid tümü tutarlı), 5 açık karar bu aşama için blocker değil, beklenen çıktı (05_TECHNICAL_ARCHITECTURE.md) mevcut, geriye dönük etki yok — downstream doküman (06) ile tutarlılık doğrulandı. Tüm önceki CP bulguları çözülmüş. | 0 |
| 12 | 2026-03-16 | Aşama 6 (Veri Modeli) | ✓ Yolunda | 06_DATA_MODEL.md v1.8 tam checkpoint. 6 kontrol adımının tamamı yolunda: yol haritası tutarlı (00→01→02→03→04→05→06 + 10 sıralı tamamlanmış), doküman durumu PRODUCT_DISCOVERY_STATUS ile eşleşiyor (v1.8 header/footer uyumlu), 25 kritik alan 8 dokümanla çapraz kontrol edildi — tutarsızlık yok (TransactionStatus 13 durum, komisyon %2, dil desteği 4 dil, iade politikası, gas fee %10, dispute kuralları, timeout uyarısı, cüzdan güvenliği, hesap silme, bildirimler, fraud flag 4 tür, bot seçimi capacity-based, retry stratejisi exponential backoff, blockchain 20 blok onay, gecikmeli ödeme izleme kademeli, AuditLog enum proje-spesifik, alıcı belirleme 2 yöntem, iptal kuralları, stablecoin seçimi, wash trading, admin parametreleri, Outbox pattern, audit trail hybrid, header/footer versiyonlar, AdminUserRole surrogate PK tümü tutarlı), 5 açık karar bu aşama için blocker değil, beklenen çıktı (06_DATA_MODEL.md) mevcut, geriye dönük etki yok. Tüm önceki CP bulguları çözülmüş. API Tasarımına geçişe hazır. | 0 |
| 13 | 2026-03-16 | Aşama 7 (API Tasarımı) | ⚠ → ✓ Düzeltildi | 07_API_DESIGN.md v1.1 tam checkpoint. 17 kritik alan 9 dokümanla çapraz kontrol edildi — tutarsızlık yok. GAP-5 downstream yansıtma tamamlandı: 02 §7'ye admin doğrudan iptal eklendi, 03 §8.7 yeni akış eklendi, 04 S16'ya iptal butonu + S19'a 2 yeni yetki eklendi, 05 §4.2'ye 8 admin_cancel state geçişi eklendi, 06 §2.1 + §2.4 CANCELLED_ADMIN açıklamaları genişletildi. 06 v1.9'a 4 yeni NotificationType eklendi (audit). 00 §7.4 Öğrenimler dolduruldu. | 1 → 0 |
| 14 | 2026-03-19 | Aşama 7 (Entegrasyon Spesifikasyonları) | ⚠ → ✓ Düzeltildi | 08_INTEGRATION_SPEC.md v1.1 tam checkpoint. 134 öğe denetlendi (6 kaynak doküman + iç tutarlılık). Audit 9 bulgu (2 High, 2 Medium, 5 Low): SteamDisplayName düzeltildi, SteamProfileUrl kaldırıldı (06'da yok), minimum iade eşiği eklendi (05 §3.3), hot wallet token limiti eklendi (05 §3.3 + 06 §3.17), MA field mapping eklendi, kapsam notları eklendi, exchange iade riski notu eklendi. 14 kritik sayısal değer 10 dokümanla çapraz kontrol edildi — tümü tutarlı (20 blok onay, 3s polling, gecikmeli izleme aralıkları, retry stratejileri, bot seçimi, HD Wallet path, kontrat adresleri). Geriye dönük etki: 07'ye Telegram webhook endpoint (W1) eklendi (v1.2). Tüm önceki CP bulguları çözülmüş. | 1 → 0 |
| 15 | 2026-03-20 | Aşama 8 (Kodlama Kılavuzu) | ⚠ → ✓ Düzeltildi | 09_CODING_GUIDELINES.md v0.9 tam checkpoint. Audit + GPT cross-review (7 round, 21 düzeltme, TEMİZ) tamamlandı. 11 kritik alan 9 dokümanla çapraz kontrol edildi — 1 tutarsızlık: GPT cross-review sırasında eklenen 3 entity field (`PaymentTimeoutJobId`, `TimeoutWarningJobId`, `TimeoutWarningSentAt`) 06'da tanımlı değildi → 06 §3.5'e eklendi (v1.9 → v2.0). Diğer tüm alanlar (state machine, outbox, retry, circuit breaker, datetime/para format, komisyon, stablecoin, snapshot, MVP kapsamı) 9 dokümanla tutarlı. 5 açık karar bu aşama için blocker değil, beklenen çıktı mevcut. Tüm önceki CP bulguları çözülmüş. | 1 → 0 |
| 16 | 2026-03-22 | 07 GPT Cross-Review | ✓ Yolunda | 07_API_DESIGN.md v1.5→v2.1, GPT cross-review tamamlandı (6 round, 21 bulgu: 17 KABUL, 3 KISMİ, 1 RET). Kritik düzeltmeler: ToS auth deadlock, EMERGENCY_HOLD entegrasyonu (T1/T5/RT1 + projection notu), wallet sanctions standardizasyonu (U3/U4/T2), frozenReason 06 eşleştirmesi (MAINTENANCE + BLOCKCHAIN_DEGRADATION), emergency hold CANCEL dalı (ITEM_DELIVERED yasağı), endpoint envanteri 63→67, P2 PLANNED_MAINTENANCE semantiği, Discord OAuth state correlation. Etki analizi: 3 ileri yansıtma (02 v2.4, 03 v2.2, 08 v1.3) + 3 geri düzeltme (07'de). Tüm önceki CP bulguları çözülmüş. | 0 |
| 17 | 2026-03-28 | Aşama 9 (Implementation Plan) | ⚠ → ✓ Düzeltildi | 11_IMPLEMENTATION_PLAN.md v0.1→v0.5, audit (9 bulgu) + GPT cross-review (4 round, TEMİZ) tamamlandı. 14 toplam düzeltme: faz kuralı istisnalı, T38→T62 SignalR taşıma, T63a public backend, T63b retention job, T37 placeholder, T77 cold wallet manuel, §4.2 forward pointer vb. CP bulguları: 00 §10.3 test beklentisi + §10.5 öğrenimler dolduruldu (v0.3→v0.4), status tracker footer + §9 güncellendi. İçerik tutarsızlığı yok. | 4 → 0 |
| 18 | 2026-04-05 | Aşama 10 (Validation Protocol) | ✓ Yolunda | 12_VALIDATION_PROTOCOL.md v0.2→v0.5, audit (15 bulgu) + GPT cross-review (4 round, 15 bulgu, TEMİZ) tamamlandı. Eklenen: VAL-A022–A025 (güvenlik), B017–B020 (kullanıcı iptal), C009–C012 (emergency hold), D012 (asset lineage), E011 (Discord), A023a/b (webhook/OAuth ayrımı), mock/real gate, KRİTİK kanıt uyumu, fee glossary, reviewer agent bundle kuralı. Etki yansıtma: 11 forward pointer güncellendi. **Product discovery fazı tamamlandı.** | 0 |

---

*Skinora — Product Discovery Status v1.6*
