# Skinora — Product Requirements

**Versiyon: v5.22** | **Bağımlılıklar:** `01_PROJECT_VISION.md`, `PRODUCT_DISCOVERY_STATUS.md` | **Son güncelleme:** 2027-01-01 — T228 (⚠ PARA görünürlüğü): §9.2 uzun süre okunamayan satıcı için yönetici uyarısı. · Değişiklik geçmişi: [DOC_CHANGELOG.md](DOC_CHANGELOG.md#02_product_requirementsmd)

> **v3.1 (2026-08-13, T122):** §9.2 canlı Steam ölçümüne göre revize edildi — item eşleştirmesinin **sayım**
> tabanlı olma zorunluluğu kanıtla gerekçelendirildi; aşınma/desen kapsam dışılığının gerekçesi "veri yok"tan
> "kanıt eşiği ürün kararı"na düzeltildi (veri `asset_properties` içinde anonim olarak mevcut); anonim okumanın
> Trade Protection kilit tarihini göremediği normatif not olarak eklendi. Davranış değişikliği yok.

---

## 1. Genel Bakış

Bu doküman, Skinora escrow platformunun ürün gereksinimlerini tanımlar. Tüm gereksinimler product discovery sürecinde alınan kararlara dayanmaktadır.

---

## 2. İşlem Akışı Gereksinimleri

### 2.1 Escrow Modeli — P2P (item doğrudan, para emanette)

Platform **item'a hiçbir zaman dokunmaz**. Item satıcıdan alıcıya tek bir Steam trade'i ile doğrudan geçer; emanete alınan şey **paradır**.

**Neden:** Steam Trade Protection (16 Temmuz 2025) ve trade cooldown reworku (Şubat 2026) sonrası, bir CS2 item'ı trade ile bir envantere girdiğinde **7 gün boyunca transfer edilemez** (kullanılabilir ama trade/market/storage unit/sticker işlemi yapılamaz). Platform botu item'ı emanete aldığı anda 7 gün boyunca alıcıya gönderemez — item'ın platform üzerinden geçtiği çift-trade modeli bu kural altında çalışamaz. Tek trade ile item doğrudan alıcıya gider; oluşan 7 günlük kilit alıcının kendi envanterinde kalır ve akışı bloklamaz.

**Sonuç — sıra tersine döner:** önce para emanete girer, sonra item teslim edilir. Item tutulamadığı için alıcıyı koruyan tek mekanizma paranın emanette olmasıdır.

### 2.2 Temel Akış

Platformdaki her işlem aşağıdaki 8 adımdan oluşur:

| Adım | Açıklama | Doğrulama |
|---|---|---|
| 1. İşlem oluşturma | Satıcı item'ı seçer, kabul ettiği ödeme ağlarını seçer (§4.2), fiyat ve ödeme timeout süresini girer | Platform envanter okuyarak item'ın var ve tradeable olduğunu doğrular |
| 2. Alıcı kabulü | Alıcı işlem detaylarını görür, satıcının kabul ettiği ağlardan birini seçer, kabul eder, o ağ için iade adresini ve Steam trade URL'ini verir. Henüz ödeme yapmaz | Platform alıcının Mobile Authenticator'ının aktif olduğunu doğrular (§9) |
| 3. Satıcı hazırlık onayı | Satıcı item'ı göndermeye hazır olduğunu onaylar | Platform item'ın hâlâ satıcının envanterinde ve tradeable olduğunu yeniden doğrular, alıcı için referans alır (T172g: alıcının teklif listesi tabanı; eşya izsizse ya da alıcının takas bağlantısı geçersizse onay reddedilir — §9.2). Ödeme adresi alıcıya **ancak bu adımdan sonra** açılır |
| 4. Ödeme | Platform seçilen ağda benzersiz ödeme adresi üretir, alıcı bu adrese toplam tutarı (fiyat + komisyon; TRON'da + TRON ağ ücreti — §5) gönderir | Platform blockchain üzerinden otomatik doğrular |
| 5. Ödeme doğrulama | Blockchain üzerinden otomatik | Otomatik |
| 6. Item teslimi | **Satıcı, alıcıya doğrudan Steam trade offer gönderir** — platform taraf değildir, yalnızca satıcıya alıcının trade URL'ini içeren hazır bağlantıyı sunar | — |
| 7. Teslim doğrulama | Alıcının "teslim aldım" onayı **veya** envanter kanıtı (item satıcının envanterinden düştü **ve** alıcının teklif listesinde item'ın izi belirdi — T172g; eski yol: alıcının envanterinde beklenen item sayısı arttı) | Yarı otomatik — detay §9.2 |
| 8. Satıcıya ödeme | Bekleme penceresi (§4.5) dolduktan sonra platform komisyonu keser, kalan tutarı satıcının cüzdan adresine gönderir | Blockchain üzerinden doğrulanır |

### 2.3 İşlem Kuralları

- Her işlem tek bir item içerir
- Sadece item karşılığı kripto ödeme yapılır (barter yok)
- İşlemi her zaman satıcı başlatır (istisna: pazar yerinde siparişi alıcı başlatır, ilanı satıcı açar — §24)
- İşlem detayları (item, fiyat, kabul edilen ağlar) oluşturulduktan sonra değiştirilemez — değiştirmek isteyen satıcı iptal edip yeniden başlatır
- Sadece tradeable item'larla işlem yapılabilir (trade lock'lu ve trade-protected item'lar desteklenmez)
- Aynı item aynı anda birden fazla açık işlemde kullanılamaz — ikinci işlem oluşturma denemesi reddedilir
- Her iki tarafın da Steam Mobile Authenticator'ı aktif olmalıdır (§9.1)
- Tüm CS2 item türleri desteklenir

---

## 3. Timeout Gereksinimleri

### 3.1 Timeout Yapısı

> **Pazar yeri istisnası (§24.5):** pazar yeri siparişinin süreleri ayrı ayarlardır ve satıcı ödeme süresi seçmez.

Her işlem adımı için ayrı timeout süresi bulunur:

| Adım | Sorumlu taraf | Timeout Kuralı |
|---|---|---|
| Alıcının işlemi kabul etmesi (adım 2) | Alıcı | Admin tarafından ayarlanabilir |
| Satıcının hazırlık onayı vermesi (adım 3) | Satıcı | Admin tarafından ayarlanabilir |
| Alıcının ödemeyi göndermesi (adım 4) | Alıcı | Admin min-max ve varsayılan belirler, satıcı bu aralıkta seçer |
| Satıcının item'ı teslim etmesi (adım 6–7) | **Satıcı** | Admin tarafından ayarlanabilir |

> Teslimat adımının sorumlusu, custodial modelin aksine **satıcıdır**. Eski modelde bu adım "alıcının teslim trade offer'ını kabul etmesi" idi ve alıcıya aitti; P2P'de trade'i satıcı gönderdiği için gecikme de satıcıya yazılır (§13 itibar, §14 fraud).

### 3.2 Timeout Sonucu

- Herhangi bir adımda timeout dolarsa işlem iptal olur (pazar yeri istisnası: ödeme süresinden sonra kesinleşme payı beklenir, §24.5)
- Ödeme alınmışsa alıcıya otomatik iade edilir (platformun desteklediği ve teknik olarak işleyebildiği varlıklar kapsamında — istisnalar §4.4). **Item iadesi diye bir işlem yoktur** — item hiçbir aşamada platformda bulunmadığı için iade edilecek bir eşya da yoktur
- Teslimat adımında timeout dolmadan hemen önce platform son bir teslimat doğrulaması yapar (§9.2); kanıt bulunursa işlem iptal edilmez, teslim edilmiş sayılır. Bu, satıcı item'ı gönderdiği hâlde alıcı onay vermediğinde haksız iadeyi önler
- Ödeme adımında timeout dolduğunda platform adresi izlemeye devam eder — gecikmeli ödeme gelirse alıcıya otomatik iade edilir

### 3.3 Timeout Dondurma

- Platform bakımı sırasında aktif işlemlerin timeout süreleri dondurulur
- Steam kesintileri sırasında da aynı yaklaşım uygulanır. Tespit: Steam envanter/trade-hold sorguları sürekli başarısız olduğunda otomatik algılanır; admin manuel olarak da tetikleyebilir. (v3.0 öncesinde tespit bot health check'ine dayanıyordu; platform Steam hesabı kalmadığı için sinyal salt okunur API çağrılarının sağlığına taşındı — §15)
- Blockchain doğrulama altyapısı sağlıksız olduğunda (node/indexer erişim kaybı) ödeme adımındaki aktif işlemlerin timeout süreleri dondurulur. Tespit: blockchain health check başarısız olduğunda otomatik algılanır; admin manuel olarak da tetikleyebilir. Altyapı normale dönünce gecikmeli ödeme tespiti otomatik yapılır
- Bakım/kesinti bittiğinde timeout kaldığı yerden devam eder. Bir nedenle donmuş işlem, o nedeni süren hiçbir kaynak (algılanan kesinti ya da yöneticinin açık bakımı) kalmadığında kendiliğinden çözülür; backend'in yeniden başlaması, çözmenin bir kez hata vermesi ya da bakım türünün değiştirilmesi bunu engellemez (T225)
- Kesinti ya da bakım sürerken donan bir aşamaya giren işlemin süresi de dondurulur (T230). Sistem bunu dakikada bir denetler: işlem denetim anından başlayarak donar, aradaki en çok bir dakika geri verilmez. Denetimden önce süresi dolup iptal edilmiş işlem geri açılmaz
- Yönetici bakımı kapattığında, sistemin algıladığı bir kesinti hâlâ sürüyorsa o kesintinin kapsadığı işlemler donuk kalır ve kesinti bitince yürür; "yine de çöz" seçeneği yoktur (T230). Yöneticinin acil bekletmesi kaldırıldığında da aynı kural geçerlidir
- Donmuşken aşama değiştiren işlemde yeni aşamanın süresi tam olarak verilir, önceki aşamadan kalan süre taşınmaz. Süren kesinti yeni aşamayı kapsamıyorsa yeni süre hemen başlar (T230)
- Kullanıcılara planlı bakım öncesi bildirim gönderilir

### 3.4 Timeout Uyarısı

- Timeout süresi dolmadan önce ilgili tarafa (alıcı veya satıcı) "timeout yaklaşıyor" uyarısı gönderilir
- Uyarı eşiği (süre dolmadan ne zaman gönderileceği) admin tarafından oran olarak ayarlanır (§16.2)
- Uyarı tüm bildirim kanalları üzerinden iletilir (§18)
- **Uyarılan taraf, o fazda eylemi borçlu olan taraftır** (WP7): ödeme fazında **alıcı** (`PaymentDeadline`), teslimat fazında **satıcı** (`DeliveryDeadline`). P2P'de teslim etmeyen satıcı kusurlu taraf olarak kaydedilir (06 §3.1), dolayısıyla teslimat saatinin uyarısız dolması hiç haberdar edilmemiş birini cezalandırır.
- **Uygulama farkı bilinçlidir:** ödeme fazı uyarısı zamanlanmış bir Hangfire job'ıdır, teslimat fazı uyarısı ise `DeadlineScannerJob` süpürmesinden gelir — 05 §4.4 teslimat fazının tamamını scanner-driven yapar ve oraya gecikmeli bir job eklemek faza ikinci bir bağımsız yürütücü verirdi. Tekrar gönderimi `TimeoutWarningSentAt` engeller; iki faz aynı damgayı paylaşır, bu yüzden migration gerekmedi.

---

## 4. Ödeme Gereksinimleri

### 4.1 Ödeme Altyapısı

| Gereksinim | Detay |
|---|---|
| Ödeme yöntemi | Kripto (stablecoin) |
| Desteklenen stablecoin | **Yalnız USDT** (11 §F8 K2, 2026-10-17). USDC ürün yüzeyinden **kalktı (T166)** — satıcı seçemez, `POST /transactions` reddeder (07 §7.2). USDC yalnız yanlış token izin listesinde kalır: yanlışlıkla gönderilen USDC otomatik iade edilir (§4.4) |
| Blockchain ağları | **TRON (USDT TRC-20) ve Ethereum (USDT ERC-20)** (11 §F8 K1). Bugün yalnız TRON çalışır; Ethereum F8'de eklenir (T150–T159) ve açılış iki ağ hazır olunca yapılır. İki ağ Türkiye'deki 9 lisanslı borsanın hepsinde bulunur, bu yüzden her alıcı–satıcı çiftinin en az bir ortak yolu vardır |
| Ödeme modeli | Dış cüzdan — platformda kullanıcı bakiyesi tutulmaz, kullanıcılar kendi cüzdanlarından gönderim yapar. Escrow, iade ve payout işlemleri için platform kontrolündeki operasyonel adres altyapısı kullanılır (detaylar 05 §3.2) |
| Adres üretimi | Her işlem için platform, alıcının seçtiği ağda benzersiz bir ödeme adresi üretir (adres işlem başınadır — 08 §3.0) |
| Doğrulama | Blockchain üzerinden otomatik — ödeme, blockchain üzerinde nihai (final) kabul edildikten sonra onaylanır (teknik doğrulama kriterleri: 05 §3.2) |

### 4.2 Token ve Ağ Seçimi

> **v4.4 (T141, 11 §F8 K2–K3):** eski kural "satıcı USDT veya USDC'den birini seçer" idi. Hedef kural aşağıdadır; ağ seçimi T147'de, arayüzü T156'da, USDC'nin kalkması T166'da uygulanır.
>
> **Uygulandı (T147, backend):** ilan kabul ettiği ağları taşır (07 §7.2 `acceptedNetworks`), alıcı kabul ederken birini seçer (07 §7.6 `network`), satıcının o ağdaki ödeme adresi ve alıcının o ağdaki iade adresi işleme sabitlenir, depozit adresi seçilen ağda kabul anında ayrılır. İstemci ağ vermezse işlem **TRON** sayılır — ağ seçen arayüz (T156) gelene kadar bugünkü istemci aynen çalışsın diye (öneriyle kaydedildi — ⚠). Servisi olmayan (Ethereum, `EthereumSidecar:BaseUrl` boşken — T151–T154 tamamlanana kadar; T150 iskeleti yalnız adres türetir) ya da sağlık dondurmasındaki ağ ilanda da kabulde de reddedilir.
>
> **Uygulandı (T156, arayüz):** satıcı ilan sihirbazında yalnız o an açık ağlar (`supportedNetworks`) arasından, profilinde ödeme adresi olanları seçer; alıcı kabul formunda ilanın ağlarından birini, her ağın ödeyeceği tutarı görerek seçer (TRON'da ağ ücreti ayrı satır). İstemci ağı her istekte açıkça gönderir (04 §7.2, §7.3).

- Ödeme token'ı her zaman **USDT**'dir; satıcı token seçmez
- Satıcı işlem başlatırken **kabul ettiği ağları** seçer (TRON, Ethereum ya da ikisi). Yalnız profilinde o ağ için ödeme adresi kayıtlı olan ağları seçebilir (§12.1)
- Alıcı işlemi kabul ederken satıcının kabul ettiği ağlardan **birini** seçer ve o ağ için iade adresini verir (§12.2)
- Bir işlemde tek ağ ve tek token kabul edilir. Ödeme, satıcıya payout ve her türlü iade **alıcının seçtiği ağda** yapılır; ağlar arası para taşıma, köprü ya da borsa üzerinden dengeleme yoktur
- Ağın ücret farkı alıcıya ağ seçerken gösterilir (TRON'da ayrı bir ağ ücreti satırı vardır, Ethereum'da yoktur — §5). **Uygulandı (T149):** işlem detayı kabulden önce her ağ için `networkQuotes[].networkFeeAmount` ve o ağdaki `totalAmount`'ı verir (07 §7.5); kabulde aynı (5 dakikaya kadar önbellekteki) tahminden sabitlenen satır kabul yanıtında `networkFeeAmount` olarak döner (07 §7.6)
- **50 USDT'nin altındaki satışlarda TRON yoktur, yalnız Ethereum** (proje sahibi kararı 2026-10-21, T169): bu tutarın altında TRON ağ ücreti satıcının alacağının %9'unu aşar. Eşik ayardır (`blockchain.tron.min_transaction_amount_usdt`, 06 §3.17). Sihirbaz bu fiyatta TRON'u devre dışı gösterir ve nedenini söyler; sunucu ilanı da (07 §7.2) TRON'da kabulü de (07 §7.6) 422 `NETWORK_MIN_AMOUNT_NOT_MET` ile reddeder — eşik sonradan yükseltilirse eski ilanlar da kapsanır

### 4.3 Fiyatlandırma

- Satıcı fiyatı doğrudan stablecoin miktarı olarak girer (örn: 100 USDT)
- Platform fiyata müdahale etmez — iki taraf anlaştıysa fiyat serbesttir
- MVP'de kullanıcıya piyasa fiyatı gösterilmez (istisna: pazar yerinde satıcıya fiyat rehberi — §24.2)
- Arka planda piyasa fiyat verisi çekilir ancak sadece fraud tespiti için kullanılır (aynı istisna: pazar yeri fiyat rehberi)

### 4.4 Ödeme Edge Case'leri

| Senaryo | Davranış |
|---|---|
| Eksik tutar | Platform kabul etmez, gelen tutar iadenin ağ ücreti düşülerek iade edilir (aşağıdaki not), alıcı doğru tutarı baştan gönderir |
| Fazla tutar | Platform doğru tutarı kabul eder, fazlayı iadenin ağ ücreti düşülerek alıcıya iade eder (aşağıdaki not), işlem devam eder |
| Yanlış token (izin listesindeki token — TRON'da TRC-20 USDC, Ethereum'da ERC-20 USDC) | Platform kabul etmez, alıcının **iade adresine** otomatik iade edilir (aşağıdaki not, K9). *Veri modeli notu: Yanlış token ile gelen transfer `WRONG_TOKEN_INCOMING` tipiyle blockchain audit kaydı oluşturulur; `ActualTokenAddress` field'ında yanlış token'ın contract adresi saklanır (06 §3.8).* |
| Desteklenmeyen token/kontrat | Platform bu varlığı işleyemez — otomatik iade garanti edilemez, manuel incelemeye (admin review) düşer |
| Timeout sonrası gecikmeli ödeme | İşlem zaten iptal, platform adresi izlemeye devam eder, gelen ödeme iadenin ağ ücreti düşülerek alıcıya otomatik iade edilir (aşağıdaki not) |
| Çoklu/parçalı ödeme | Platform parçalı ödemeleri birleştirmez — tek seferde doğru tutarın gönderilmesi gerekir. İlk doğru transfer kabul edilir, sonraki transferler fazla tutar kuralıyla iade edilir. İşlem tamamlandıktan sonra gelen ek transferler gecikmeli ödeme kuralıyla iade edilir |

> **Tek iade hedefi: alıcının iade adresi (11 §F8 K9, proje sahibi kararı 2026-10-17 — T110-K1'i tersine çevirir).**
>
> - **Bu tablodaki reddedilen ödeme iadeleri** (eksik tutar · fazla tutarın fazlası · yanlış token · timeout sonrası gecikmeli ödeme · çoklu transferin fazlası) de, §4.6'daki `BUYER_REFUND` gibi, **alıcının kabul anında o ağ için belirlediği iade adresine** gider (`BuyerRefundAddress`, 06 §3.5). Depozit adresi yalnız satıcının hazırlık onayından sonra gösterildiği için (§2.2 adım 3) depozite para geldiğinde bu adres her zaman bellidir. Normatif kaynak: **08 §3.4 "Refund politikası"**.
> - **Eski kural (T110-K1; 2026-10-17'ye kadar geçerliydi):** reddedilen ödemeler "paranın geldiği adrese" dönüyordu; gerekçe, kabul edilmemiş bir transferi beyan edilmiş bir adrese yönlendirmemekti. **Tersine dönme gerekçesi:** MASAK düzenlemesiyle alıcıların çoğu doğrudan bir Türk borsasından ödeyecek; borsanın gönderen adresi paylaşılan bir sıcak cüzdandır ve oraya dönen iade ya kaybolur ya da destek talebi ister. İade adresi ise alıcının kendisinin girdiği, biçim ve yaptırım kontrolünden geçmiş ve adres değişikliği korumasına (§12.3) tabi bir adrestir.
> - **Uygulandı (T147):** eksik tutar, fazla tutarın fazlası, çoklu transferin fazlası, yanlış token ve iptal sonrası gecikmeli ödeme iadeleri alıcının kabul anında o ağ için verdiği iade adresine gider; gönderen adres (`FromAddress`) yalnız kanıt olarak kayıtta kalır. İade adresi yoksa (normal akışta olamaz — depozit kabulden sonra gösterilir) iade gönderen adrese **düşmez**: gönderilmez ve admin uyarılır, para depozitte elle karara bekler (öneriyle kaydedildi — ⚠).
> - **İadenin ağ ücreti (gas) alıcıdan (proje sahibi kararı 2026-10-20 — ⚠ PARA; uygulayan T159a):** bu tablodaki **her** reddedilen ödeme iadesinde — eksik tutar, fazla tutarın fazlası, yanlış token, timeout sonrası gecikmeli ödeme, çoklu transferin fazlası — iadenin ağ ücreti iade edilen tutardan **her iki ağda** (TRON ve Ethereum) düşülür: alıcı **gelen tutar (fazla tutarda yalnız fazlası) − iadenin gas fee'si** alır. Gas fee, §4.6'daki iade ile aynı yoldan hesaplanır (depozitten iade adresine yapılacak transferin canlı tahmini — TRON 08 §3.1a, Ethereum 08 §3.7.7; tahmin alınamazsa ağın yedek ayarı, §4.7 "Gas fee tutarının kaynağı"). En düşük iade eşiği (§4.6) aynen geçerlidir: net iade < çarpan × gas fee (varsayılan 2) ya da negatifse iade yapılmaz, admin'e alarm gider ve para depozitte elle karara bekler. Yanlış tokende kesinti gelen token cinsinden yapılır (USDC ≈ USDT varsayımıyla, mevcut eşik kuralı gibi). **Uygulandı (T159a):** iade satırı net tutarı taşır, düşülen tahmin satırın `GasFee` alanında saklanır (06 §3.8); alıcı bildirimleri net tutarı ve düşülen ücreti gösterir. *Önceki durum (T72–T159a öncesi):* bu iadeler brüt gönderiliyor, ağ ücretini platform ödüyordu — belgeler "gas fee düşülerek" diyordu, kod kesmiyordu (T159 provası).

### 4.5 Satıcıya Ödeme

| Gereksinim | Detay |
|---|---|
| Zamanlama | Item teslimi doğrulandıktan (§9.2) **ve mutabakat süresi dolduktan** sonra — bkz. §4.5.1 |
| Mutabakat süresi | Varsayılan **7 gün** (T172g, proje sahibi kararı 2026-12-08; önceden 8). Steam'in trade geri alma penceresi (7 gün) kapanana kadar ödeme yapılmaz; 7 gün **alt sınırdır** (§16.2). Süre, korumanın bitişini beklemenin değil, alıcı teklif listesinin **sık okunmaya başladığı anın** süresidir; ödeme bu okumada eşyanın korumasız bağlamda iki kez görülmesine bağlıdır (§4.5.1). Süre admin tarafından ayarlanır (§16.2) |
| Ödeme öncesi son kontrol | Süre dolduktan sonra alıcının **teklif listesi** (Steam'in `tradeoffer/new/partnerinventory` uç noktası, bağlam 2 ve 16) okunur; eşyanın izi korumasız bağlamda (2) iki ayrı okumada görülmeden ödeme yapılmaz. İz alıcıda hiç yoksa trade geri alınmış olabilir → ödeme yapılmaz; geri alma imzası varsa para alıcıya iade edilir, yoksa admin karar verir (§4.5.1) |
| Akış | Platform komisyonu keser, kalan tutarı satıcının cüzdan adresine gönderir. Ağın günlük çıkış tavanı doluysa ödeme iki kanalda da başarısız olmaz, sırada bekler (P2P için proje sahibi kararı, 2026-12-27; hedef, görev T203; bugün P2P ödemesi başarısız olur); pazar yeri ödemesi ayrıca tavandaki payını bekleyebilir (§24.7). **İki kanalda da (⚠ PARA; P2P'de pazar yerinden bağımsız hata düzeltmesidir: backlog `QueuedPayoutSkipsHoldCheck`; T172t ile yapıldı, PR #429):** ödeme gönderilmeden hemen önce dondurma, açık itiraz ve iade yeniden denetlenir; aynı işlem için hem satıcı ödemesi hem alıcı iadesi gönderilemez |
| Admin onayı (test dönemi) | **Test boyunca her satıcı ödemesi ve her alıcı iadesi gönderilmeden önce admin onayı bekler** (proje sahibi kararı 2026-10-21, T169; ayar `outbound.auto_send_enabled` = `false`). Onay tutarı ve alıcıyı değiştirmez, yalnız gönderim anını tutar; her onay AuditLog'a yazılır (07 §9.35). Platformun kendi iç aktarımı (depozit → sıcak cüzdan sweep'i) beklemez. Kapı ilk en az 5 gerçek teslimat elle incelendikten sonra açılır (11 T175, DEPLOY_RUNBOOK §M) |
| Cüzdan adresi | Satıcı profilinde varsayılan adres tanımlar; işlem başlatırken isterse farklı adres girebilir, girmezse profildeki kullanılır |

### 4.5.1 Mutabakat Süresi ve Trade Geri Alma Koruması

**Sorun.** Steam, trade ile el değiştiren bir item'ı sonraki **7 gün** içinde geri alınabilir tutar (Trade Protection). Geri alma işlemi Steam Support kararı gerektirmez — **trade'in her iki tarafı da** kendi trade geçmişinden tek tıkla başlatabilir. Bu, satıcı için doğrudan bir dolandırıcılık yolu açar:

> Satıcı item'ı gönderir → teslimat doğrulanır → ödemesini alır → trade'i geri alır. Sonuç: item satıcıya döner, para da satıcıda kalır. Alıcı hem item'sız hem parasız kalır.

Steam'in tek caydırıcısı, geri almayı başlatan hesaba uygulanan 30 günlük trade/market yasağıdır. Yüksek değerli tek seferlik bir dolandırıcılık için bu caydırıcı yeterli değildir.

**Çözüm — bekle ve doğrula.**

| Kural | Değer |
|---|---|
| Mutabakat süresi | Teslimat doğrulandıktan sonra **7 gün** (Steam'in 7 günlük takas koruması; T172g'den önce 7 + 1 gün marj = 8). Güvenlik artık sürenin uzunluğunda değil, aşağıdaki iz kuralındadır; süre ödemenin en erken anını söyler; sık okuma bundan 10 dakika önce başlar (T172r) |
| Süre boyunca | Para platformda tutulur, satıcıya hiçbir ödeme yapılmaz |
| Süre sonunda | Alıcının teklif listesi (bağlam 2 ve 16) okunur ve eşyanın **izi** (§9.2) aranır. **Sık okuma (T172r, proje sahibi kararı 2026-12-27):** süre bitiminden **10 dakika önce** başlar, **20 saniyede bir** okur. Bütün işlemlerin sık okumaları birlikte platform kuyruğunun en çok yarısını (6 istek/dk) kullanır ve işlemler sırayla okunur: 1 işlem 20 sn, 2 işlem 40 sn, 3 işlem 60 sn arayla. Süre bitiminden **2 saat** sonra koruma hâlâ sürüyorsa sık okuma durur (ilk korumasız görüş kaydedildiyse ikinci görüşün süresi kadar, 10 dk, daha sürer); sonrası **15 dakikada bir** okunur (`settlement.trace_read_interval_minutes`) |
| Süre bitmeden yapılan okuma | Yalnız kaydeder, **karar vermez**: ödeme, iade ve admin'e devir süre bitiminden önce olmaz. Süre bitmeden tamamlanmış iki korumasız görüş saklanır; alıcı eşyayı sonradan taşısa da süre bitince ödeme açılır (yeniden okunmaz) |
| İz bağlam 16'da ("Trade-protected Items") | Koruma sürüyor → **beklenir** (bekleme tavanı aşağıda) |
| İz bağlam 2'de (korumasız) | İlk görüş damgalanır; **en az 10 dakika sonraki ikinci, ayrı okumada** (`settlement.unprotected_second_sighting_minutes`; T172r öncesi 60) yine bağlam 2'de görülürse trade kesinleşmiştir → komisyon kesilir, kalan satıcıya gönderilir (ödeme onay kapısından geçer, §4.5) → işlem tamamlanır. İlk görüşten sonra iz yeniden 16'ya dönerse damga sıfırlanır ve sayım baştan başlar |
| İz alıcıda yok **ve satıcıya dönmüşse** (satıcıdan gidişi görülmüşken) | Trade geri alınmıştır → **satıcıya ödeme yapılmaz**, para alıcıya iade edilir, işlem `REFUNDED` olur (geri alma kapısı açıksa; kapalıyken admin) |
| İz alıcıda yok, satıcıya döndüğü de görünmüyor — ya da bağlam 2'de görüldükten sonra kayboldu | **Karar verilmez** — admin incelemesine düşer (`SETTLEMENT_AMBIGUOUS_DEPARTURE`; koruma bitmişken alıcı devretmiş olabilir) |
| Alıcıda aynı izli birden çok eşya var | **Karar verilmez** — admin incelemesine düşer (`SETTLEMENT_TRACE_AMBIGUOUS`). Aynı eşya tek okumada iki bağlamda birden görünürse (koruma okuma sırasında bittiyse) bu tek eşyadır, bağlam 2 sayılır |
| Yukarıdaki anormal sonuçlar (iz alıcıda yok, ikiz iz) | Admin'e ancak ilk görülüşünden **en az 10 dakika sonra** (ikinci görüş süresi) hâlâ görülüyorsa düşer (T172r; öncesinde art arda iki okuma); arada temiz bir okuma gelirse sayım sıfırlanır. Geçici bir Steam hâli dürüst satıcının parasını admin'e bağlamasın diye. Ödeme öne çekilmez: anomaliden sonra yine iki temiz bağlam-2 görüşü (≥ 10 dk) gerekir |
| Bekleme tavanı: süre başlangıcından 48 saat sonra hâlâ doğrulanmadı | Nedeni ne olursa olsun (iz hâlâ 16'da, ikinci görüş tamamlanmadı, anormal ve temiz okumalar dönüşümlü) admin'e **bir kez** düşer (`SETTLEMENT_PROTECTION_OVERDUE`, `settlement.protection_overdue_hours`). Ödeme açılmaz; sonra iki temiz bağlam-2 görüşü gelirse tur yine kendiliğinden doğrulanır. Okunamama kendi eşiğindedir |
| İz hazır-onay tabanında alıcıda zaten vardı | Otomatik mutabakat kapalıdır — admin incelemesine düşer (`SETTLEMENT_TRACE_ALREADY_HELD`) |
| İzi olmayan eşya (T172g öncesi ilan) | Savunma olarak admin incelemesine düşer (`SETTLEMENT_UNTRACEABLE_ITEM`); yeni ilanda izsiz eşya zaten kabul edilmez (§9.2) |
| Alıcı listesi okunamıyor (ağ, Steam, geçersiz takas bağlantısı, platform oturumu) | Okunamama "yok" sayılmaz; tur tekrarlanır, 48 saatten uzun sürerse admin'e düşer (`settlement.unreadable_escalation_hours`) |
| Kontrolün karar girdisi hiç üretilememişse (referans yok) | **Karar verilmez** — ilk turda admin incelemesine düşer; eşik beklenmez (aşağıdaki not) |

Beklemek tek başına korumaz; korumayı sağlayan, sürenin **sonundaki kontroldür**. Bu iki adım birlikte uygulandığında trade geri alma riski tamamen kapanır.

> **Kontrol neden iki taraflıdır (T129, proje sahibi kararı 2026-08-16):** "item alıcıda değil = geri alınmıştır" eşitliği pencerenin tamamı için geçerli değildir. Steam trade ile edinilen item'ı **7 gün** kısıtlar (T122 runbook §6.1), mutabakat süresi ise **8 gündü** (T172g ile 7 gün; güvenlik artık iz kuralında) — yani son bir gün boyunca alıcı skini meşru şekilde devredebilir. Tek taraflı okuma bu alıcıya tam iade verir, item'ı da bırakır ve teslim etmiş satıcıyı fraud flag'iyle cezalandırır; yani bu kuralın satıcıya karşı kapattığı dolandırıcılığın **simetriğini alıcıya açar**. Ayırt edici sinyal ucuzdur: geri alma item'ı **satıcıya döndürür**, alıcının devri döndürmez. Bu yüzden alıcı tarafı "item gitti" dediğinde satıcı envanteri de okunur ve yalnızca item'ın satıcıda yeniden belirmesi geri alma sayılır. Ayırt edilemeyen vaka otomatik karara bağlanmaz — ne ödeme akar ne iade yapılır, insan bakar.

> **Geri alma imzası ayrılmayı da şart koşar (T129 düzeltme turu):** Kural item'ın satıcıya **dönmesini** arar; "satıcıda duruyor" bunu tek başına söylemez. Alıcı onayıyla kapanan bir teslimatta platform satıcı envanterini hiç okumaz, dolayısıyla satıcı aynı sınıftan **başka bir kopya** göndermiş olabilir — §9.2 sayım kuralı bunu geçerli teslimat sayar — ve orijinal asset'i envanterinde durur. Bunu geri alma saymak dürüst satıcıyı cezalandırırdı. Bu yüzden imza iki gözlemin birleşimidir: teslimat anında asset'in satıcıdan **ayrıldığı** görülmüş olmalı **ve** kontrol anında yeniden belirmiş olmalı. Yalnız ikincisi varsa vaka ayırt edilemeyen ayrılmadır ve insana düşer.

> **Karar girdisi hiç üretilemeyen vakalar (T129 düzeltme turu):** Kontrolün alıcı tarafını okuyabilmesi için ya teslimatta kaydedilmiş bir asset kimliği ya da `SELLER_CONFIRMED` anında alınmış bir envanter baseline'ı gerekir. Alıcının envanteri o anda gizliyse baseline **bilinçli olarak** alınmaz (03 §2.3 — gizli envanter işlemi durdurmaz, yalnız kanıt yolunu kapatır) ve teslimat alıcı onayıyla kapanırsa asset kimliği de yazılmaz. İki alan da teslimattan **sonra** hiçbir yolla dolmaz, dolayısıyla bu işlemlerde kontrol hiçbir turda sonuca varamaz. Bu vaka "envanter okunamadı" ile aynı şey **değildir**: beklemenin kazanacağı bir şey yoktur, o yüzden eşik beklenmeden ilk turda admin'e düşer ve admin mutabakatı satıcı lehine kapatabilir (07 §9.22b). Aksi hâlde dürüst satıcı hiç ödenemez ve alıcının parası süresiz donar.

> **Launch kapısı (T129):** Geri alma imzası ölçülmemiş bir çıkarımdır (T122 gerçek bir rollback gözleyemedi). Bu yüzden otomatik iade `settlement.reversal_auto_refund_enabled` ayarının arkasındadır ve launch'ta **kapalıdır**: imza kaydedilir, admin'e eskale edilir, para parkta bekler. Kaydedilen imza **yapışkandır** — ayrılmayı gözlemlemiş bir eskalasyon açıkken sonraki turun "item duruyor" okuması ödemeyi serbest bırakmaz; kararı insan verir. Yapışkanlık kaydedilen gerekçeyi de kapsar: sonraki turlar gerekçeyi **yalnız güçlendirebilir**, düşüremez (T129 ikinci düzeltme turu — aksi hâlde tek bir "okunamadı" turu imzayı siliyor ve bir sonraki okuma parayı açık eskalasyonun üstünden bırakıyordu; güç sırası 06 §3.5). Teslimat kanıtı kapısının (§9.2) ikizidir; prosedür DEPLOY_RUNBOOK §I.

> **Takas koruması ve eşya izi (T172g, proje sahibi kararı 2026-12-08):** Steam (Temmuz 2025) takasla gelen eşyayı alıcının **herkese açık envanterinde 7 gün göstermiyor** (eşya alıcının "Trade-protected Items" bağlamında, `contextid=16`, durur). Önceki kural ("süre sonunda alıcının envanterinde sınıf sayımı") bu yüzden korumada hiç sonuca varamıyordu (S18: `SETTLEMENT_AMBIGUOUS_DEPARTURE`, 2026-12-05). Yeni kural alıcının **teklif listesini** okur (`tradeoffer/new/partnerinventory`; alıcının kayıtlı takas bağlantısı ve platformun salt-okur Steam oturumuyla, teklif oluşturulmaz ya da gönderilmez — 08 §2.4.1) ve eşyayı **izinden** tanır (§9.2). Ölçüm (2026-12-08): takasla ilgisiz, yeni, ücretsiz bir hesap da aynı eşyanın izini bağlam 16'dan okudu. Bağlam 16 = koruma sürüyor (geri alınabilir), bağlam 2 = koruma bitti; Steam SSS'ine göre 7 gün dolunca trade geri alınamaz. Bu yüzden güvenlik "8. gün" değil, "iz korumasız bağlamda iki ayrı okumada göründü" kuralındadır; 7 gün yalnız okumanın başladığı andır. Gün sınırına yuvarlama payı ve 16 → 2 geçiş anı 12 Aralık 2026 ölçümüyle belirlenir (11 §T172g kriter 10). **Bağlam 2 = geri alınamaz** varsayımı Steam SSS'ine dayanır; hesaba özgü geç bitiş kalan risktir ve ödeme yine `outbound.auto_send_enabled` admin onay kapısından geçer (§4.5).

**Geri alma tespit edilirse:**
- Alıcıya tam iade yapılır (iade kuralları §4.6)
- Satıcı hesabına dolandırıcılık işareti konur ve tekrarı yaptırıma tabidir (§14.2). İşaret **hesap düzeyindedir** ve kendi tipini taşır (`DELIVERY_REVERSED`) — §14.2'nin saydığı şey tekrar olduğu için vakanın admin kuyruğunda ayırt edilebilir olması gerekir
- İşlem satıcının itibar oranının paydasına yazılır (06 §3.1). Bu, `REFUNDED`'ın paydaya giren tek türüdür: admin dispute iadesi platform kararıdır ve dışarıda kalır
- Olay audit kaydına yazılır

**Bilinen sonuçları (MVP'de kabul edildi, iyileştirme sonraya bırakıldı):**
- Satıcı parasını teslimden en erken 7 gün + Steam'in gün sınırı payı (gözlem: 2026-12-12 ölçümünde koruma takas + 7 gün + < 1 sa'te kalktı) + ≥ 10 dakika (ikinci görüş; T172r öncesi 1 saat) sonra alır (T172g; öncesinde 8 gün). Sektördeki diğer platformlar da benzer bir gecikme uygular
- Aynı anda platformda tutulan toplam para artar — sıcak/soğuk cüzdan politikası buna göre gözden geçirilmelidir
- **Ödeme, kendi depozitinin süpürülmesini bekler — işletme bakiyesi gerekmez (owner kararı 2026-09-17).** Mutabakat kontrolü yalnız ödemenin değil, depozitin sıcak cüzdana süpürülmesinin de kapısıdır (05 §3.3 "Sweep tetikleyicisi"): süpürme teslimat anında değil, kontrol geçtikten sonra çalışır. Bu kapı bilinçlidir — mutabakat süresi boyunca iade hâlâ mümkündür ve iade depozit adresinden çıkar, dolayısıyla depozit iadenin çekilebileceği yerde kalmalıdır. T129 sonrası iki kapı da `SettlementVerifiedAt` olduğu için ödeme ile süpürme **aynı pencerede** ısmarlanıyordu: ödeme saniyeler içinde çıkıyor, süpürme hesap açma + enerji devretme adımlarını geçiyordu ve aradaki farkı platformun sıcak cüzdanda park ettiği bir işletme bakiyesi kapatıyordu (DEPLOY_RUNBOOK §I'de en büyük tek ödeme kadar boyutlandırılmıştı). Ödeme kuyruğu artık işlemin kendi SWEEP satırı `CONFIRMED` olana kadar beklediği için o bakiyeye gerek yoktur: sıcak cüzdan yalnız o işlem için eline geçmiş parayı öder, orada biriken şey komisyondur. **Bedeli:** satıcı parasını süpürme süresi kadar (birkaç dakika) daha geç alır ve süpürme kalıcı olarak başarısızsa ödeme bekler — bu durumda mevcut süpürme alarmı operatöre gider
- İşlem mutabakat süresi (7 gün + iz doğrulaması) boyunca açık kalır; iptal ve anlaşmazlık kuralları bu süreyi de kapsar

### 4.6 İade Politikası

> **Pazar yeri (§24.7):** günlük iade tavanı ortaktır ve değişmez; kendiliğinden giden pazar yeri iadeleri bunun en çok yarısını kullanır.

| Gereksinim | Detay |
|---|---|
| İade kapsamı | Tam iade — komisyon dahil (alıcı hizmet almadığı için komisyon da iade edilir). **TRON ağ ücreti satırı da** (§5, K8) sweep'ten önce yapılan iadede komisyon gibi **tam** iade edilir — sweep hiç yapılmadığı için ücret harcanmamıştır (uygulayan T149). **Sweep'ten sonra** yapılan bir iadede satır iade **edilmez** (PARA — proje sahibi kararı (2026-10-18); T149): satır, alıcının işleminin sweep'inin bedelidir ve sweep yapıldığı için harcanmıştır — K8'in "sweep hiç yapılmadığı için ücret harcanmamıştır" gerekçesinin tersi. Fiyat ve komisyon yine tam iade edilir. "Sweep yapıldı" = işlemin SWEEP gönderimi zincire yayınlandı ya da onaylandı; kuyrukta bekleyen ya da başarısız olan sweep yapılmamış sayılır. Sweep mutabakattan sonra çalıştığı için bu durum yalnız sweep ile payout arasındaki aralıkta (ör. admin iptali, açık itirazın alıcı lehine kapanması) oluşur; iade iki ağda da sıcak cüzdandan gider (Ethereum T158, TRON T220) |
| Alıcıya iade tutarı | Fiyat + komisyon (+ TRON'da ağ ücreti satırı, sweep'ten önceki iadede tam — yukarıdaki satır) − iadenin gas fee'si. Örnek (§5): 20 $ TRON, toplam 23,30; sweep'ten önce iade gas'ı 2,00 ise alıcı **21,30** alır; sweep'ten sonra **18,40** (20,40 − 2,00) |
| İade adresi | Alıcının işlem kabul ederken **seçtiği ağ için** belirlediği iade adresine gönderilir (detaylar §12.2). Reddedilen ödeme iadeleri de aynı adrese gider (§4.4 notu, K9) |
| Gas fee | İade işleminin gas fee'si iade tutarından düşülür (alıcı karşılar) |
| Platform maliyeti | **T169a'dan beri (proje sahibi kararı 2026-10-21 — ⚠ PARA): alıcı, platformun o iade için yaptığı zincir harcamasının tamamını karşılar** — TRON'da depozit açılışı + iade için depozite gönderilen yakma takviyesi TRX'i (transferin tamamı için %10 payla; yakılmayan kısım depozitte kalır, toplanmaz) + takviyenin bandı; Ethereum'da depozite gönderilen yakıt ETH'si + yakıt gönderiminin ücreti (depozitte zaten ETH varsa yalnız eksiği); sweep sonrası sıcak cüzdandan çıkan iadede Ethereum'da transferin ücreti (08 §3.1a "İadenin tam maliyeti"). **TRON'da sweep sonrası iadenin kesintisi depozitten iadeninkiyle aynıdır** (T220 yalnız paranın çıktığı yeri değiştirdi, alıcının aldığı tutarı değiştirmedi; gerçek maliyet daha düşük olabilir, fark platformda kalır — karar proje sahibinde, backlog `TronSweptRefundPricedFromDeposit`). Platform iade kaleminden zarar etmez; T160c defterinde iade başı ~0,2–0,5 $ ölçülen açık kapandı. Kesinti iade tutarını aşamaz (en düşük iade eşiği, aşağıda). **Kesinti iade kuyruğa alınırken hesaplanır ve satıra sabitlenir** (öneriyle kaydedildi — ⚠ PARA; T169a doğrulama S4-5): iade sonra onay ya da günlük tavan için beklese de yeniden hesaplanmaz — alıcıya gösterilen tutar kesilen tutardır; gönderim anındaki gerçek maliyetle fark iki yönde de platformda kalır (08 §3.1a). *T169a'ya kadar:* alıcı yalnız **zincirde yanan** ücreti karşılıyordu; yakma olmadığında (delege enerji ya da kontratın kendi kullanıcılarının enerjisini ödemesi) kesinti 0 çıkıyor ve gönderilen TRX platformun maliyeti kalıyordu. **Kaynak kararı: hibrit** (proje sahibi, 2026-09-16 — hot cüzdan taban hacim kadar TRX kilitler, kalanı yakılır; 08 §3.3). **F8'de bu kararın yerini K4/K8 aldı:** sweep ücretini alıcı, payout ücretini satıcı öder; kilit kodu kapalı bir anahtarın arkasında uykuda kalır (öneriyle kaydedildi — ⚠) (11 §F8) — **uygulandı (T149):** blockchain servisinin `ENERGY_STAKING_ENABLED` ortam değişkeni, varsayılan `false`; kapalıyken servis hiçbir kilidi okumaz, devretme yapmaz ve kilit hesabı ayarlarını yok sayar, her depozit transferi yakma yoluyla gider (08 §3.3). **Depozit açılışı alıcıya yansır** (proje sahibi kararı 2026-10-02, `RefundActivationCostNotCharged`): hiç TRX almamış bir deposit adresinden iade yapılabilmesi için adresin önce açılması gerekir ve zincir açılış ücretini (1 TRX + hot cüzdanın kilitli bandı yetmezse 0,1 TRX; 1,1 TRX × 0,336 $ ≈ 0,37 $) hot cüzdandan yakar. Bu yakma yalnız iade gönderildiği için oluştuğundan iadenin gas fee'sine eklenir ve iade tutarından düşülür; ücretler zincirden okunur (08 §3.1a adım 4). Sweep'teki açılış bugün platformun maliyetidir; F8 hedefinde sweep'in tamamı (açılış dahil) alıcının kabul anında ödediği TRON ağ ücreti satırıyla karşılanır (§5, K8; T149) |
| En düşük iade eşiği | İadenin ağ ücreti iade tutarının büyük kısmını yutuyorsa (net iade < 2 × gas fee) iade yapılmaz, admin'e alarm gider (05 §3.3, 08 §3.4). Çarpan **ağ başına** bir ayardır (öneriyle kaydedildi — ⚠) — **uygulandı (T149):** TRON `min_refund_threshold_ratio`, Ethereum `blockchain.ethereum.min_refund_threshold_ratio`, ikisi de 2,0 (06 §3.17). Sweep'ten önceki iadede eşiğin tabanı ağ ücreti satırını da içerir. Eşik canlı ücret tahminini kullandığı için Ethereum'da yalnız çok küçük tutarları, TRON'da ~8,4–15,6 $ altındaki iadeleri engeller (T169a'dan beri ücret platformun tam harcaması) |
| Depozitten iade günlük tavanı | **Proje sahibi kararı 2026-10-21 (⚠ PARA; uygulayan T169a):** depozit adreslerinden yapılan iadelerin toplamı **ağ başına herhangi bir 24 saatte 100 $**'ı aşamaz (admin ayarı `blockchain.*.deposit_refund_daily_limit_usdt`). Aşacak iade reddedilmez, **bekler** (başarısız sayılmaz, deneme hakkı harcanmaz), admin'e alarm gider; 24 saat önceki iadeler pencereden çıkınca ya da admin onaylayıp serbest bırakınca (audit'li) gider. Admin'in ödeme onayı (§4.5 "Admin onayı (test dönemi)") tavanı kaldırmaz; tavanı aşmak ayrı bir karardır (**proje sahibi kararı 2026-10-23, modal:** admin onayı tavanı aşma izni SAYILMAZ, ayrı serbest bırakma AD42 kalır). Sıcak cüzdandan çıkan iade sayılmaz. Tavandan büyük tek bir iade her zaman admin kararı ister (08 §3.3c) |

### 4.7 Gas Fee Yönetimi

| Gereksinim | Detay |
|---|---|
| Alıcının ödeme gas fee'si | Alıcı karşılar (kendi cüzdanından gönderiyor) |
| Sweep (depozit → sıcak cüzdan) gas fee'si | **TRON: alıcı karşılar** — kabul anında ayrı bir "TRON ağ ücreti" satırı olarak sabitlenir ve ödenecek toplama eklenir (§5; 11 §F8 K8; 08 §3.1a). **Ethereum: platform karşılar**, bir tavana kadar; tavanın üstünde sweep bekler ve alarm verir (öneriyle kaydedildi — ⚠) (08 §3.7.7). **Uygulandı (T149):** satır kabul anında yazılır ve toplamla birlikte ödenir; sweep'in TRX'ini sıcak cüzdan öder, satır USDT olarak sweep'le sıcak cüzdana geçer |
| Satıcıya gönderim gas fee'si | **TRON:** platform karşılar (komisyondan düşülür) — aşağıdaki koruma eşiğiyle; TRON'da 2,29–4,53 $, olağan durum 13,03 TRX'lik koldur çünkü borsa depozit adresleri boşaltılır (11 §F8 K8). **Ethereum:** platform bir tavana kadar karşılar, satıcının alacağından düşülmez; tavanın üstünde payout bekler ve alarm verir (öneriyle kaydedildi — ⚠) (08 §3.7.7). **Uygulandı (T149):** payout hesabı ağ başına — TRON'da koruma eşiği kuralı, Ethereum'da satıcı fiyatın tamamını alır; tavanın üstündeki bekleme ve alarm T153/T158 |
| İade gas fee'leri | İade tutarından düşülür (alıcı karşılar — alıcı alır: fiyat + komisyon (+ TRON'da ağ ücreti satırı, sweep'ten önceki iadede tam — §4.6) − gas fee). **Gas fee = platformun o iade için zincir harcamasının tamamı** (T169a, proje sahibi kararı 2026-10-21 — §4.6 "Platform maliyeti"). **Reddedilen ödeme iadelerinde de** (eksik / fazla / çoklu transfer / yanlış token / gecikmeli ödeme) alıcı gelen tutar (fazla tutarda fazlası) − gas fee alır, her iki ağda (proje sahibi kararı 2026-10-20 — ⚠ PARA; uygulayan T159a — §4.4 notu). **Kesilen tutarın akıbeti** (proje sahibi kararı 2026-10-21 — toplanır; uygulayan T160c): iadenin zincir ücretini platform öder, depozitten çıkan iadede kesilen tutar depozitte kalır ve sıcak cüzdana taşınır — satış tamamlanırsa satışın sweep'iyle (ek maliyetsiz), sweep'e ulaşmayan işlemde ya da başka token'da (yanlış token iadesi) ayrı bir toplama transferiyle; ayrı toplama yalnız ücreti toplanan tutardan küçükse yapılır (platform toplamada zarar etmez), değilse tutar depozitte bekler ve yeniden fiyatlanır (05 §3.3). **Zararına toplama yapılmaz — proje sahibi kararı 2026-10-21:** toplamanın tahmini ücreti kalıntıdan küçük değilse kalıntı depozitte kalır ve admin cüzdan ekranında "hâlâ depozitlerde" satırında görünür. Admin ekranındaki gider platformun gerçek zincir harcamasıdır (iadenin kendi ücreti değil, iade için gönderilen TRX / yakıt ETH'si ve o gönderimlerin ücreti), USDT karşılığı her transferin onaylandığı andaki fiyatla (07 §9.33; T160c düzeltme turu) |
| Koruma eşiği | Satıcıya gönderim gas fee'si komisyonun belirli bir yüzdesini aşarsa, aşan kısım satıcının alacağından düşülür (TRON; Ethereum'da uygulanmaz — yukarıdaki satır) |
| Varsayılan eşik | %10 |
| Eşik esnekliği | Admin tarafından değiştirilebilir |
| Gas fee tutarının kaynağı | Kesilen/split'e giren tutar sabit değildir: gönderim öncesi zincirden hesaplanır (TRON: transfer simülasyonu + platform enerji kaynakları + güncel zincir fiyatları + canlı TRX/USDT kuru — 08 §3.1a; Ethereum: gas tahmini wei cinsinden + canlı ETH/USDT kuru — 08 §3.7.7, T154). Hesaplama yapılamazsa iadede tahmin geçici hatada kısa süre yeniden sorulur (12 sn içinde en çok 3 kez); yine yoksa aynı ağ, gönderen ve token için son ölçülen tahmin (en çok 6 sa eski) ile admin ayarlarındaki fallback değerden **küçüğü**, ölçüm yoksa fallback değer kullanılır ve alarm verilir — alıcı yedekte T160b öncesinden fazla ödemez (T160b, öneriyle kaydedildi — ⚠ PARA — 08 §3.1a); payout'ta doğrudan fallback. Para akışı hesaplamaya asla bloke olmaz |
| Satıcıya kalan tutar sıfır ya da altındaysa | Gas tahmini fiyatı ve platformun payını birlikte aşarsa satıcıya gönderilecek bir şey kalmaz — ödeme gönderilmez. İşlem ödeme kuyruğunu tıkamadan bekletilir ve 1 sa → 4 sa → 12 sa → her 24 sa arayla yeniden fiyatlanır: sıcak cüzdanın enerjisi yenilendikçe tahmin düşer ve ödeme kendiliğinden çıkar. Üçüncü ertelemede admin'e bir kez alarm gider; denemeler sürer. En düşük satış fiyatını gas maliyetinin üstünde tutmak bu durumu seyrekleştirir (DEPLOY_RUNBOOK §A) |

---

## 5. Komisyon Gereksinimleri

| Gereksinim | Detay |
|---|---|
| Komisyonu ödeyen | Alıcı |
| Alıcının ödediği toplam | Item fiyatı + komisyon; **TRON'da + TRON ağ ücreti satırı** (11 §F8 K8 — sweep maliyeti, kabul anında sabitlenir, 2 haneye yukarı yuvarlanır; örnek 2,90 USDT, TRX fiyat tamponu dahil — aşağıdaki örnek tutarlar notu). Ethereum'da ağ ücreti satırı yoktur |
| TRON ağ ücreti satırı (T149) | `satır = YUKARI_2( sweep maliyeti SUN ÷ 1.000.000 × canlı TRX/USDT × (1 + tampon) )`. Sweep maliyeti = hesap açma (1 TRX + sıcak cüzdanın kilitli bandı yetmezse 0,1 TRX) + transferin **tamamı** için yakılacak TRX'in %10 paylı gönderimi (64.285 enerji × 100 SUN × 1,1 = 7,07 TRX; depozitte kalan pay geri toplanmaz) + o gönderimin bandı (270 bayt × 1.000 SUN = 0,27 TRX) — blockchain servisinin canlı tahmini (08 §3.1a). Tampon `blockchain.tron.network_fee_buffer_ratio` (varsayılan 0,007); tahmin alınamazsa `blockchain.tron.network_fee_fallback_usdt` (varsayılan 3,00) yazılır ve kabul beklemez (öneriyle kaydedildi — ⚠). Satır bir kez sabitlenir, sonradan düzeltilmez: sweep pahalıya gelirse eksik, ucuza gelirse artı platformda kalır |
| Varsayılan oran | %2 |
| Oran esnekliği | Admin tarafından değiştirilebilir |
| Gelir modeli | MVP'de sadece komisyon |

> **Komisyon yuvarlama kuralı (T144 — 06 §8.3, 07 §2.8, 09 §7.2/§14.3 aynı kuralı yazar):** komisyon kuruşa **aşağı** kesilir: `komisyon = ROUND(fiyat × oran, 2, sıfıra doğru)`. Fiyat 2 ondalıklı girildiği için (07 §7.2) alıcının ödeyeceği toplam (fiyat + komisyon; TRON'da + ağ ücreti satırı) her zaman **2 ondalıklıdır**; ekranda ve bildirimde gösterilen tutar, ödeme doğrulamasının beklediği tutarın kendisidir. Örnek: 10,55 × %2 = 0,211 → komisyon **0,21**, toplam **10,76**; 10,25 × %2 = 0,205 → **0,20**, toplam **10,45**.
>
> - **Yön: aşağı (öneriyle kaydedildi — ⚠).** Alıcıya en adil olan budur: alıcı hiçbir zaman `fiyat × oran`dan fazla ödemez, platform işlem başına 1 sentten azını bırakır. Yarımı yukarı ya da en yakına yuvarlama alıcıdan yarım sente kadar fazla alırdı. 09 §14.3'ün "kullanıcı aleyhine yuvarlama yapılmaz" kuralıyla aynı yöndür.
> - **Neden 2 hane:** BtcTurk ve Paribu USDT'yi 2 haneden fazla göndermez. T144'ten önce komisyon 6 haneyle tutuluyordu: 10,55 fiyatta beklenen tutar 10,761, ekrandaki "10,76" idi ve 10,00–99,99 fiyatlarının yalnız %2'sinde (50'nin katı olan kuruşlar) toplam 2 haneye sığıyordu. Çözüm daha fazla hane göstermek değil, toplamı 2 haneli yapmaktır.
> - **Doğrulama:** tolerans yok — gelen tutar beklenen tutarla tam eşleşmeli. 2'den fazla haneli bir zincir tutarı (ör. 10,761 ya da 10,759) mevcut kurallara düşer: büyükse **fazla tutar** (beklenen kabul edilir, fazlası iade edilir; fazla en düşük iade eşiğinin altındaysa iade yapılmaz, admin'e alarm gider — §4.6), küçükse **eksik tutar** (gelen tutar iade edilir) (§4.4).
> - **Depolama** ölçeği 6 ondalık kalır; 6 hane zincirden ölçülen tutarlar (gas fee, gelen transfer) içindir (06 §8.3). TRON ağ ücreti satırı ayrı bir kuraldır ve 2 haneye **yukarı** yuvarlanır (K8, T149).

**Örnek tutarlar (11 §F8 K8; komisyon %2, TRX 0,34 $, TRON ağ ücreti 2,90 — örnek, TRX fiyat tamponu dahil: 1,1 + 6,43 + 0,64 + ~0,3 = 8,47 TRX ≈ 2,88 $, 2,90 ~%0,7 tampon içerir; tamponun oranı ağ başına ayardır — T149: `blockchain.tron.network_fee_buffer_ratio` = 0,007). Kodun hesabı (T149): 1.100.000 + 7.071.349 + 270.000 = 8.441.349 SUN = 8,441349 TRX × 0,34 = 2,870059 $ × 1,007 = 2,8901 → yukarı **2,90**. Yuvarlama yalnız sonda yapılır (önce 2,87'yi 2,88'e yuvarlayıp sonra tampon eklemek 2,91 verirdi):** satıcının alacağı = fiyat − max(0, payout ücreti − komisyonun %10'u). TRON payout ücreti 2,29–4,53 $.

| Satış | Ağ | Alıcı gönderir | Satıcı alır |
|---|---|---|---|
| 20 $ | TRON | 20 + 0,40 + 2,90 = **23,30** | 20 − (4,53 − 0,04) = **15,51** ile 20 − (2,29 − 0,04) = **17,75** arası |
| 20 $ | Ethereum | 20 + 0,40 = **20,40** | **20,00** (ağ ücretini platform üstlenir) (öneriyle kaydedildi — ⚠) |
| 200 $ | TRON | 200 + 4 + 2,90 = **206,90** | 200 − (4,53 − 0,40) = **195,87** ile 200 − (2,29 − 0,40) = **198,11** arası |
| 200 $ | Ethereum | 200 + 4 = **204,00** | **200,00** |

---

## 6. Alıcı Belirleme Gereksinimleri

> **Pazar yeri istisnası (§24.4):** pazar yerinde alıcı, sipariş vererek kendisi belirlenir; aşağıdaki iki yöntem P2P içindir.

### 6.1 Yöntem 1 — Steam ID ile Belirleme (MVP'de aktif)

- Satıcı işlem başlatırken alıcının Steam ID'sini girer
- Sadece belirtilen kullanıcı işlemi kabul edebilir
- Alıcı platformda kayıtlıysa: platform bildirimi gider
- Alıcı platformda kayıtlı değilse: satıcıya davet linki verilir, satıcı kendisi alıcıya iletir

### 6.2 Yöntem 2 — Açık Link (MVP'de pasif)

- Satıcı açık bir işlem linki oluşturur
- İlk kabul eden kişi alıcı olur, link tek kullanımlıktır
- Bu yöntem admin tarafından aktif veya pasif yapılabilir

---

## 7. İptal Gereksinimleri

> **Pazar yeri istisnası (§24.4):** satıcı onayından önce kapanan sipariş iptal sayılmaz; sebep sorulmaz, puana yazılmaz.

| Durum | Kural |
|---|---|
| Ödeme öncesi — Satıcı | Satıcı iptal edebilir. İade gerekmez — item satıcıda, para henüz gönderilmemiştir |
| Ödeme öncesi — Alıcı | Alıcı iptal edebilir. İade gerekmez |
| Alıcı ödemeyi gönderdiyse — Alıcı | Alıcı tek taraflı iptal edemez |
| Alıcı ödemeyi gönderdiyse — Satıcı | Satıcı iptal edebilir (item'ı göndermekten vazgeçebilir). Para alıcıya iade edilir ve iptal satıcının itibarına yazılır (§13). Tek iptal işlem yasağı doğurmaz; cooldown yalnız yuvarlanan pencere içindeki sorumlu iptal sayısı limiti aşınca uygulanır (§14.2; proje sahibi kararı 2026-10-22: kod doğru). Alıcının parasını satıcının insafına bırakmamak için bu yol açık tutulmuştur — kapatılırsa satıcı hiçbir şey yapmayıp timeout'u bekler, alıcı daha uzun süre beklemiş olur |
| Satıcı item'ı teslim etmezse (timeout) | Para alıcıya iade, işlem iptal, teslimat gecikmesi satıcıya yazılır (§3.1). İptalden hemen önce son bir teslimat doğrulaması yapılır (§3.2) |
| İptal sonrası cooldown | Her iptalde değil: yuvarlanan pencere içindeki sorumlu iptal sayısı limiti aşınca geçici işlem başlatma yasağı (§14.2). Pencere, limit ve yasak süresi admin tarafından dinamik belirlenir (proje sahibi kararı 2026-10-22) |
| İptal sebebi | Zorunlu — iptal eden taraf sebep belirtmek zorunda |
| Admin doğrudan iptal | Admin, CREATED'dan PAYMENT_RECEIVED'a kadar olan aktif işlemleri (+ FLAGGED) doğrudan iptal edebilir. Sebep zorunludur. İade kuralları standart iptal iade kurallarıyla aynıdır. İşlem CANCELLED_ADMIN durumuna geçer. Ayrı bir yetki (`CANCEL_TRANSACTIONS`) gerektirir |
| Admin doğrudan iptal — ITEM_DELIVERED sonrası | ITEM_DELIVERED aşamasında item alıcıya teslim edilmiş olduğundan standart iptal/iade uygulanamaz. Bu aşamadan sonra admin yalnızca exceptional resolution (manuel inceleme ve müdahale) başlatabilir |
| Admin emergency hold | Admin, herhangi bir aktif işlemi geçici olarak dondurabilir (sanctions eşleşmesi, hesap ele geçirme şüphesi gibi yüksek risk durumlarında). Hold süresince timeout durur, akış bekler. Admin hold'u kaldırarak işlemi devam ettirebilir veya iptal edebilir. Sebep ve audit kaydı zorunludur. Ayrı bir yetki (`EMERGENCY_HOLD`) gerektirir |
| Admin emergency hold — ITEM_DELIVERED kısıtı | ITEM_DELIVERED state'indeki bir işlem hold'a alınabilir ancak hold'dan CANCEL ile çıkılamaz — yalnızca RESUME izinlidir. Item zaten alıcıya teslim edilmiş olduğundan standart iptal/iade uygulanamaz; exceptional durumlar admin tarafından manuel süreçle çözülür |

---

## 8. İşlem Limitleri

| Gereksinim | Detay |
|---|---|
| Min/max işlem tutarı | Admin tarafından dinamik olarak belirlenebilir. **Açılış değerleri (proje sahibi kararı 2026-10-21, T169): en düşük 10 USDT, en yüksek 2.900 USDT.** 10: Ethereum'da komisyon (0,20) platformun satış başı ağ maliyetini bugünkü tarifeyle karşılar. 2.900: Türk borsasından günlük sabit değerli kripto çekim sınırı 3.000 $ (MASAK Tebliğ 29 m. 4/4) — komisyon ve TRON ağ ücreti satırı payıyla. TRON'un ayrıca kendi en düşük tutarı vardır (50 USDT, §4.2) |
| Eşzamanlı aktif işlem limiti | Var — admin tarafından değiştirilebilir |
| Yeni hesap işlem limiti | Var — detaylar §14.3'te |

---

## 9. Item Yönetimi Gereksinimleri

| Gereksinim | Detay |
|---|---|
| Item custody | **Yok.** Platform item'ı hiçbir aşamada tutmaz, taşımaz veya emanete almaz (§2.1) |
| Envanter okuma | Platform satıcının Steam envanterini okur, satıcı listeden item seçer |
| Item doğrulama | Platform item'ın var olduğunu ve tradeable olduğunu işlem oluştururken doğrular; satıcı hazırlık onayı verirken (adım 3) ve ödeme onaylandığında (adım 5) yeniden doğrular |
| Transfer sırası | Önce ödeme emanete girer (adım 4), sonra satıcı item'ı doğrudan alıcıya gönderir (adım 6) |
| Trade offer'ı gönderen | Satıcı. Platform taraf değildir; yalnızca alıcının trade URL'ini içeren hazır bağlantıyı satıcıya sunar |
| Desteklenen türler | Tüm CS2 item türleri |
| Trade lock / Trade Protection | Desteklenmez — sadece tradeable item'lar. Trade ile yeni edinilmiş (7 gün korumalı) item'lar da bu kapsamdadır |

### 9.1 Mobile Authenticator Zorunluluğu

- **Her iki tarafın** da Steam Mobile Authenticator'ı aktif olmalıdır
- Gerekçe: taraflardan birinin MA'sı yoksa Steam trade'i 15 günlük kendi escrow'una alır. Bu, P2P'ye geçişin çözdüğü bekleme problemini geri getirir
- Satıcı için kontrol işlem oluşturmada, alıcı için kabul adımında (adım 2) yapılır
- MA durumu Steam üzerinden `GetTradeHoldDurations` ile doğrulanır; hold süresi 0 değilse taraf işleme giremez

### 9.1a Steam Takas Uygunluğu — MA tek koşul değildir

> **§9.1'in düzeltmesi (2026-09-14).** "Hold süresi 0" **takas edebilirlik değildir**. Steam'in iki ayrı kısıtı daha var ve ikisi de hold süresini 0 gösterir; platform bunları 2026-09-02 canlı provasına kadar hiç okumuyordu (prova alıcının parası zincirde onaylandıktan sonra teslimat adımında durdu).

- **Limited hesap.** Steam, ömrü boyunca **en az 5 USD** harcamamış hesapların takas yapmasına izin vermez. Bu kısıt MA'dan ve hold süresinden bağımsızdır; çaresi harcamadır, beklemek değildir.
- **15 günlük bekleme.** Steam yeni hesapların ilk **15 gün** takas yapmasına izin vermez. Çaresi beklemektir.
- **Her iki taraf için de** geçerlidir: satıcı gönderemez, alıcı alamaz. Bu yüzden kontrol her iki yüzde de yapılır — satıcıda işlem oluştururken, alıcıda kabul ve hazırlık onayı adımlarında.
- Üç koşul (**limited değil · 15 gün dolmuş · hold 0**) **ayrı ayrı** taşınır ve ayrı hata kodlarıyla reddedilir. Tek bir "uygun/uygun değil" bayrağına indirgenmez: kullanıcıya yanlış çareyi söylemek, engeli hiç söylememek kadar zararlıdır.
- Steam'e sorulamazsa kapı **kapanır** ve bu **geçici** bir hata olarak bildirilir — "kısıtlısın" denmez. Ayrıntı: 08 §2.2a.
- **15 günlük beklemede kalan gün sayısı kullanıcıya gösterilir** (satıcının ilan açma kapısı; 04 §7.2, 07 §7.3). Bu, bu listedeki tek "beklemekle biten" engeldir: bitiş tarihini kullanıcı hiçbir yerden göremez, dolayısıyla "ilk 15 gün" demek ne zaman geçtiğini söylemez. Sayı yukarı yuvarlanır ve en az **1**'dir — hâlâ engelliyken "0 gün kaldı" yanlış olurdu. Diğer iki engele gün sayısı **iliştirilmez**: kısıtlı hesabın çaresi harcamadır, "sorulamadı"nın çaresi tekrar denemektir.
- Süresi dolan bir işlemde engel **karşı tarafın** hesabından geliyorsa kusur kimseye yazılmaz (§13, §14.2 ile aynı sınıf: platform/dış kısıt kaydı, kullanıcı kusuru değil).

### 9.2 Teslimat Doğrulama

Platform, taraf olmadığı bir Steam trade'ini doğrudan göremez (Steam API yalnızca kendi hesabının trade offer'larını gösterir). Teslimat iki bağımsız yoldan doğrulanır:

| Yol | Koşul | Sonuç |
|---|---|---|
| Alıcı onayı | Alıcı "teslim aldım" der | Teslim edilmiş sayılır. Onay alıcının kendi beyanıdır (platformun çıkarımı değil) ve geri alınamaz, bu yüzden teslim için tek başına yeterlidir. **Ödemeyi serbest bırakmaz (T172m düzeltmesi):** ödeme, takas koruması bitip eşyanın alıcıda kaldığı iz mutabakatıyla doğrulandıktan sonra yapılır (§4.5.1, T172g) |
| Envanter kanıtı — **iz yolu** (T172g) | Item satıcının envanterinden düştü **ve** alıcının teklif listesinde (bağlam 16 ya da 2) item'ın **izi** belirdi; iz hazır-onay tabanında alıcıda yoktu | Teslim edilmiş sayılır — **açılış kapısını beklemeden** (aşağıda) |
| Envanter kanıtı — sayım yolu (eski) | Item satıcının envanterinden düştü **ve** alıcının envanterinde beklenen item sınıfının sayısı referans anlık görüntüye (adım 3) göre arttı | Teslim edilmiş sayılır — yalnız açılış kapısı açıkken. Takas korumasında (7 gün) bu yol sonuç üretmez; yalnız izi olmayan eski işlemlerde kalır |

- İki koşulun **birlikte** aranması zorunludur: yalnız "alıcıda item belirdi" yetmez (alıcı aynı item'ı başka bir yerden edinmiş olabilir → para yanlış kişiye gider), yalnız "satıcıdan düştü" de yetmez (satıcı üçüncü bir kişiye göndermiş olabilir)
- Doğrulama şu anlarda çalışır: alıcı onay verdiğinde, dispute açıldığında, teslimat timeout'u dolmadan hemen önce **ve teslimat süresi içinde periyodik taramayla** (`P2P-DeliveryPollingJob`, proje sahibi kararı 2026-10-02). Tarama her işleme en çok 10 dakikada bir, dakikada en çok bir işleme bakar; önce yalnız satıcının envanterini okur ve item hâlâ oradaysa tur orada biter (tek okuma). Yalnız **aynı turda** iki koşul birlikte görülürse davranır — önceki turlardan kalan yarım gözlemlerle birleştirmez: kapı (aşağıda) kapalıyken kanıtı kaydeder ve alıcıya "item'ın gelmiş görünüyor, kontrol edip onayla" bildirimi (`DELIVERY_DETECTED`) gönderir; kapı açıkken işlemi teslim edilmiş sayar. Yanlış-teslimat imzasına dokunmaz — teslimat süresi dolmadan alıcı tarafı henüz güncellenmemiş olabilir; o karar dispute ve süre sonu turlarına kalır
- **Item satıcıdan düşmüş ama alıcıya ulaşmamışsa** — yanlış item gönderimi veya üçüncü kişiye gönderim imzasıdır — işlem sessizce iptal edilmez, otomatik olarak dispute'a yükseltilir (§10)
- Alıcının Steam envanteri gizliyse **sayım yolu** (herkese açık envanter) kanıt üretemez. **İz yolu** alıcının envanterini herkese açık envanterden değil, kayıtlı takas bağlantısıyla **teklif listesinden** okur (T172g); gizli envanterde bu okumanın cevabı ölçülmedi. Hazır-onayında okunamazsa hazır-onayı reddedilir (`STEAM_UNAVAILABLE`, işlem ödemeye geçmez); teslim sırasında okunamazsa teslim alıcı onayıyla kaydedilir. Kullanıcı uyarısı bu ayrımı söyler (T172m: eski metin "gizli envanterde teslim otomatik doğrulanamaz" diyordu; backlog `PrivateInventoryForcesManualPayout`)
- Item eşleştirmesi item sınıfı üzerinden yapılır (asset ID trade sonrası değiştiği için alıcı tarafında kullanılamaz). Eşleştirme **sayım** üzerinden kurulur, varlık üzerinden değil: bir item sınıfının aynı envanterde birden çok kopyası bulunabilir (T122 ölçümü: 199 asset → 159 ayrık sınıf, en kalabalık sınıfın **9 kopyası**), dolayısıyla "o skin envanterde var mı" kontrolü alıcının o skinden zaten bir kopyası olduğu durumda teslimatı hiç göremez
- Aynı sınıftan iki item arasındaki aşınma/desen farkı **otomatik doğrulamanın kapsamı dışındadır** — bu ayrım `WRONG_ITEM` dispute'una tabidir. **Gerekçe (T122, 2026-08-13):** bu kapsam dışılık bir *veri yokluğu* değil, bir **kanıt eşiği** kararıdır. Steam'in envanter yanıtı asset başına `Wear Rating` (float) ve `Pattern Template` alanlarını anonim olarak döndürüyor (`asset_properties`, bkz. [`INTEGRATION_RUNBOOKS/STEAM_INVENTORY_READ_BEHAVIOR.md`](INTEGRATION_RUNBOOKS/STEAM_INVENTORY_READ_BEHAVIOR.md) §5) — yani veri teslimat doğrulamasının zaten yaptığı okumanın içinde geliyor. Kapsam dışı bırakılmasının sebebi, hangi float farkının "yanlış item" sayılacağının bir **ürün kararı** olması ve bu eşiğin otomatik para hareketine bağlanmasının §9.2'nin konjonksiyon kuralından daha zayıf bir kanıt üretmesidir

> **Launch kapısı (T125, 2026-08-14):** Yukarıdaki iki yoldan **envanter kanıtı** yolu, launch anında
> otomatik para hareketine bağlı DEĞİLDİR. `delivery.inventory_evidence_auto_release_enabled`
> (06 §8, seed default `false`) kapalıyken `SELLER_ASSET_GONE ∧ INVENTORY_DELTA` kanıtı üretilir,
> kaydedilir (06 §3.5a) ve gösterilir ama tek başına ödemeyi serbest bırakmaz — işlem iptal de edilmez.
> **Alıcı onayı yolu bu kapıdan etkilenmez** (onay alıcının kendi aleyhinedir, platformun çıkarımı
> değildir). **T172g (2026-12-08):** kapı yalnız bu **sayım yolunu** tutar; eşyanın izini adlandıran **iz yolu**
> (`SELLER_ASSET_GONE ∧ BUYER_TRACE_SEEN`) kapıyı beklemez — iki para kapısı (iz mutabakatı + ödeme onayı) zaten durur. Gerekçe: T122 gerçek bir trade yapamadığı için teslimat gecikmesini, `assetid` rotasyonunu
> ve `Item Certificate` kalıcılığını ölçemedi; kapı bu ölçümün ilk gerçek teslimatlardan gelmesini ve
> bir insan tarafından okunmasını şart koşar. Açma prosedürü: DEPLOY_RUNBOOK §H.

> **Eşya izi, takas koruması ve izsiz eşya (T172g, proje sahibi kararı 2026-12-08):**
> - **Takas koruması.** Steam (Temmuz 2025) takasla gelen eşyayı 7 gün alıcının herkese açık envanterinde göstermez; yukarıdaki sayım yolu bu sürede alıcıda artış göremez (S18'de yanlış teslim imzası böyle doğdu). Platform bu yüzden alıcının **teklif listesini** okur (`tradeoffer/new/partnerinventory`, bağlam 2 = açık envanter, 16 = korumadaki eşya); okuma salt okurdur, teklif hiçbir koşulda oluşturulmaz ya da gönderilmez (08 §2.4.1).
> - **İz.** Eşya, satıcının envanter okumasındaki "Item Certificate"tan (`asset_properties` `propertyid 6`) çözülen şu alanlarla tanınır: `defindex`, `paintindex`, aşınma (**float32 bitleri**) ve desen (`paintseed`), varsa çıkartma ve anahtarlıklar. `itemid` (her takasta değişir), `inventory`, `killeater` sayacı ve isim etiketi izde **yoktur**. Karşılaştırma bit düzeyindedir; `float_value` metni kullanılmaz. Sertifikanın sağlama baytı denetlenmez (formül bulunamadı); onun yerine protobuf'un tam ayrışması, zorunlu alanlar ve "sertifikadaki itemid = okunduğu asset id" denetimi aranır (08 §2.3).
> - **İzsiz eşya ilan edilemez ve hazır-onayı alamaz** (`ITEM_NOT_TRACEABLE`, 422): sertifikası olmayan ya da aşınma/desen alanı eksik eşya (kasa, çıkartma, ajan, vb.) için takas korumasında teslim doğrulanamaz ve admin'in de ek kanıtı yoktur (sahip kararı S2). Güvenilmez sertifika (ayrışmayan ya da başka bir asset'i adlandıran) aynı şekilde reddedilir.
> - **Hazır-onayında taban.** Satıcı hazır olduğunu onaylarken, aynı okumada iz ilandaki izle aynı çıkmalı (değişmişse `ITEM_NO_LONGER_AVAILABLE`) ve alıcının teklif listesi okunur (taban). Alıcıda aynı iz **zaten varsa** o işlemde otomatik teslim ve otomatik mutabakat kapalıdır (admin). Alıcının takas bağlantısı Steam'ce geçersiz sayılırsa `BUYER_TRADE_URL_INVALID` (422), alıcıya bildirim gider ve alıcı işlem sayfasından yeni bağlantıyı kaydeder (07 §7.6c); alıcı okunamıyorsa hazır-onayı reddedilir (`STEAM_UNAVAILABLE`, tekrar denenir — ödemeden önce kimsenin parası bağlı değildir).
> - **Teslim kanıtı.** İz yolu: `SELLER_ASSET_GONE ∧ BUYER_TRACE_SEEN` (tabanda olmayan tek eşleşme, bağlam 16 ya da 2). **Bu yol açılış kapısını beklemez** (sahip kararı 2026-12-08): iz bu eşyanın kendisini adlandırır; para yine iz mutabakatından (§4.5.1) ve `outbound.auto_send_enabled` kapısından geçer. Sayım yolu kapının arkasında kalır. Yanlış teslim imzası artık "satıcıdan gitti ∧ alıcı okundu ∧ iz yok" demektir (`¬BUYER_TRACE_SEEN`). Alıcı tarafında birden çok aynı izli eşya ya da tabanda zaten var olan iz → alıcı tarafı "bilinmiyor" sayılır, hiçbir zaman otomatik teslim/imza üretmez; satıcıda duran eşya için süre sonu iptal + iade yolu açık kalır.
> - **Alıcı uzun süre okunamazsa** (satıcıdan gitmiş, süre sonundan 48 saat geçmiş, alıcı hâlâ okunamıyor): para parkta kalır, admin'e **bir kez** `DELIVERY_BUYER_UNREADABLE` uyarısı gider (yalnız görünürlük; hiçbir şey iptal edilmez ya da serbest bırakılmaz). Okunamayan **satıcıysa** aynı eşikle `DELIVERY_SELLER_UNREADABLE` uyarısı gider (T228); işlem başına tek uyarı vardır. Her okuma yalnız ekleme tablosuna yazılır (06 §3.5c).

> **Veri modeli notu:** Steam trade sonrası asset ID değişir. Platform iki asset referansı takip eder: orijinal (satıcı envanterindeki) ve teslim sonrası alıcıda tespit edilen. Bot/escrow asset ID'si P2P modelinde yoktur. Detay: 06 §8.4.

> **Anonim okuma sınırı (T122 ölçümü, 2026-08-13; T172g ile daraldı):** platform **herkese açık envanterleri**
> anonim okur (bu yol Steam kimlik bilgisi taşımaz — v3.0 kararı). T172g ile tek istisna eklendi: yalnız teklif
> listesi okuması (§9.2 notu) platformun salt-okur Steam oturumuyla yapılır; envanter okumaları anonim kalır. Steam, `owner_descriptions` ve `cache_expiration` alanlarını yalnız
> **sahibinin kendi oturumuna** döndürür; bir item'ın 7 günlük Trade Protection kilidinin **bitiş tarihi bu
> yüzden okunamaz**. Ayrıca `tradable` alanı item **sınıfı** düzeyindedir, asset düzeyinde değil — aynı
> skinin biri kilitli biri serbest iki kopyası tek kayıtla temsil edilir. Teslimat doğrulaması bu nedenle
> kilit durumuna **dayandırılamaz**; yukarıdaki iki yol (alıcı onayı / sayım tabanlı envanter kanıtı)
> tek dayanaktır. Ham ölçüm: [`INTEGRATION_RUNBOOKS/STEAM_INVENTORY_READ_BEHAVIOR.md`](INTEGRATION_RUNBOOKS/STEAM_INVENTORY_READ_BEHAVIOR.md) §6.

---

## 10. Dispute (Anlaşmazlık) Gereksinimleri

### 10.1 Otomatik Çözüm

| İtiraz Türü | Çözüm |
|---|---|
| Ödeme itirazı ("ödedim ama sistem görmüyor") | Blockchain üzerinden otomatik doğrulama |
| Teslim itirazı ("item teslim edilmedi") | §9.2 kanıt kuralları taze olarak çalıştırılır. Kanıt bulunursa işlem teslim edilmiş sayılır ve dispute kapanır; item satıcıdan düşmüş ama alıcıya ulaşmamışsa admin'e yükseltilir; hiçbir hareket yoksa satıcı henüz göndermemiştir. **İstisna (T130):** envanter kanıtı yeterli ama otomatik onay kapısı kapalıysa dispute kapanmaz — OPEN kalır ve eskale edilebilir (03 §6.2 Sonuç E), çünkü kapı zaten parayı bırakmıyorken dispute'u da kapatmak alıcıya hiçbir çıkış bırakmaz |
| Yanlış item itirazı | Sistem, alıcının envanterine referans anlık görüntüden (adım 3) sonra giren item'ları tespit eder ve işlemdeki item ile karşılaştırır. Farklı bir item geldiyse gelen item'ın adı kayda geçirilerek admin'e yükseltilir |

> **Teslim itirazı P2P modelinde birincil risktir.** Custodial modelde teslimat platformun kendi botu tarafından yapıldığı için itiraz nadirdi; artık trade'i satıcı gönderdiğinden teslim edilmeme, eksik gönderim ve yanlış item senaryolarının tamamı bu başlık altında toplanır.

### 10.2 Dispute Kuralları

| Gereksinim | Detay |
|---|---|
| Dispute açma yetkisi | Yalnızca alıcı dispute açabilir. Satıcıya yapılan ödemeler platform tarafından otomatik gerçekleştirildiği için satıcı tarafında dispute mekanizması gerekmez |
| Timeout etkisi | Dispute açılması timeout sürelerini durdurmaz. Dispute açık bir işlem timeout nedeniyle iptal olabilir — bu durumda dispute otomatik kapanır ve standart iade kuralları uygulanır |
| Rate limiting | Bir işlem için aynı türde dispute tekrar açılamaz |
| Yeniden eskalasyon (T131) | Kural **ikinci bir dispute SATIRI** yasağıdır (`UQ_Disputes_TransactionId_Type`), karara bağlanmış bir satırın bir daha ele alınamayacağı anlamına gelmez. Karardan **sonra** platformun kendisi yeni bir olgu gözlemlerse — teslimat turu, admin kararının ardından item'ın satıcıdan ayrıldığını tespit ederse — **aynı satır** `ESCALATED`'a döndürülür, `SystemCheckResult` yeni bulguyla yazılır, `ResolvedAt` temizlenir ve iki tarafa inceleme bildirimi gider. Önceki karar silinmez: `AdminNote` + `AdminId` yerinde kalır, kararın kendisi değiştirilemez audit kaydındadır (06 §3.20). Yeniden açan **yalnız platformun yeni gözlemidir**; kullanıcı itirazı bu kapıyı açmaz ve eski kararın yeniden tartışılması bir gerekçe değildir. `CLOSED` (sistemin kendi otomatik çözümü, §2.10) bu kuralın **dışındadır** — orada bir insan kararı yoktur ve yeni bir olgu da gelmemiştir |

### 10.3 Satıcı Payout Sorunu

| Gereksinim | Detay |
|---|---|
| Kapsam | Satıcı, tamamlanmış bir işlemde ödemeyi almadığını bildirebilir |
| Otomatik doğrulama | Sistem tx hash ile blockchain üzerinden gönderim durumunu doğrular |
| Retry | Gönderim başarısız veya stuck ise otomatik yeniden deneme uygulanır (teknik detaylar: 05 §3.3) |
| Eskalasyon | Otomatik çözüm başarısız olursa admin'e eskale edilir |

### 10.4 Eskalasyon

- Otomatik çözüm kullanıcıyı tatmin etmezse admin'e eskalasyon yolu var
- **Admin çözümü (WP5 — minimal):** Admin eskale edilmiş itirazı **satıcı lehine** (işlem onaylanır, satıcı ödenir) veya **alıcı lehine** (işlem geri alınır, alıcıya iade) sonuçlandırır; her iki tarafa bildirim gider, audit kaydı tutulur (03 §6.4, 07 §9.30 AD27–AD29).
- **Alıcı lehine karar item iadesi içermez.** Platform item'ı hiçbir aşamada tutmadığı için geri alabileceği bir eşya yoktur (§3.2); karar yalnızca parayı hareket ettirir.
- **Kanıtlanmış teslimatta alıcı lehine karar istisnadır ve gerekçesi ayrıca kayda geçirilir (T131).** Teslimat §9.2 uyarınca kanıtlanmış bir işlemde (işlem `ITEM_DELIVERED` durumundaysa teslimat kanıtlanmıştır — bu duruma girişin ön koşulu odur) alıcı lehine karar vermek, zararı **geri alma imkânı olmadan** satıcıya devreder. Bu nedenle o noktada **varsayılan karar satıcı lehinedir**; alıcı lehine karar verilecekse admin, kararın gerekçesini admin notundan **ayrı** bir alanda yazmak zorundadır ve bu gerekçe kalıcı olarak saklanır (06 §3.11 `ResolutionOverrideReason`, 07 §9.30 AD29). Gerekçe kapısı **duruma** bağlıdır, hangi kanıt bayrağının okunabildiğine değil: aksi hâlde admin'in gerekçe yazma yükümlülüğü vakanın gücüne değil Steam envanterinin o an okunabilir olmasına bağlanırdı.
- **Admin kararı, teslimat imzası nedeniyle bekletilen işlemi serbest bırakır (T131).** §9.2, yanlış-teslimat imzası taşıyan bir işlemin **sessizce** iptal edilmesini yasaklar. Bir admin o işleme bakıp karar verdikten sonra iptal artık sessiz değildir: dispute satıcı lehine sonuçlandıysa işlem, süresi dolmuş teslimat penceresinin olağan seyrini izler (03 §4.4 — iptal + alıcıya iade). Satıcı lehine karar bu durumda **ödeme anlamına gelmez**; satıcı payout'u yalnızca `ITEM_DELIVERED`'da işler (07 §9.30). Sistemin kendi otomatik çözümüyle kapanmış (`CLOSED`) bir itiraz bu kapıyı **açmaz** — orada kimse bakmamıştır.
- SLA/atama/şablon-kural gibi gelişmiş süreç detayları MVP-sonrasına bırakıldı.

---

## 11. Kullanıcı Kimlik ve Giriş Gereksinimleri

| Gereksinim | Detay |
|---|---|
| Giriş yöntemi | Steam ile giriş (zorunlu) |
| KYC | MVP'de yok |
| Steam Mobile Authenticator | Zorunlu — aktif olmayan kullanıcılar işlem başlatamaz |

---

## 12. Cüzdan Adresi Güvenliği Gereksinimleri

### 12.1 Satıcı Cüzdan Adresi (Ödeme Alma)

> **F8 (T141; uygulayan T145/T146 — ikisi de uygulandı):** cüzdan adresleri **ağ başınadır**. Kullanıcı her ağ (TRON, Ethereum) için ayrı ödeme ve ayrı iade adresi kaydeder; bu bölümdeki her kural (zorunluluk, ek doğrulama, cooldown, snapshot) her ağın adresine ayrı ayrı uygulanır (06 §3.1a, 07 §5.3). Ağ seçimi işlem akışına T147'de geldi: ilan oluşturma kabul edilen her ağın adresini ve cooldown'unu ayrı denetler, kabul seçilen ağın iade adresini ve cooldown'unu kullanır.

| Gereksinim | Detay |
|---|---|
| Varsayılan adres | Satıcı profilinde **her ağ için ayrı** tanımlar |
| Ağ seçimiyle ilişkisi | Satıcı ilanda yalnız ödeme adresi kayıtlı olan ağları kabul edebilir (§4.2). Kabul ettiği her ağın adresi işlem oluşturulurken sabitlenir; alıcı ağ seçince o ağın adresi payout hedefi olur |
| İşlem bazlı adres | Satıcı işlem başlatırken farklı adres girebilir, girmezse profildeki kullanılır |
| Adres zorunluluğu | Cüzdan adresi olmadan işlem başlatılamaz (profil veya işlem bazlı en az biri tanımlı olmalı) |
| Adres değişikliği | Ek doğrulama istenir (Steam üzerinden tekrar onay) |
| Aktif işlem varken değişiklik | Profildeki adres değiştirilse bile aktif işlemler eski adresle tamamlanır |
| Yanlış adres koruması | Adres girişinde kullanıcıya onay adımı gösterilir |

### 12.2 Alıcı İade Adresi

| Gereksinim | Detay |
|---|---|
| Varsayılan adres | Alıcı profilinde **her ağ için ayrı** tanımlar |
| İşlem bazlı adres | Alıcı işlemi kabul ederken seçtiği ağ için farklı adres girebilir, girmezse profildeki o ağın adresi kullanılır |
| Kapsamı | İade adresi kabul edilmiş ödemenin iadesinin **ve** reddedilen ödeme iadelerinin (eksik/fazla tutar, yanlış token, gecikmeli ödeme, fazladan transfer) tek hedefidir (§4.4 notu, K9) |
| Adres zorunluluğu | İade adresi olmadan işlem kabul edilemez (profil veya işlem bazlı en az biri tanımlı olmalı) |
| Adres değişikliği | Ek doğrulama istenir (Steam üzerinden tekrar onay) |
| Aktif işlem varken değişiklik | Profildeki adres değiştirilse bile aktif işlemler eski adresle tamamlanır |
| Yanlış adres koruması | Adres girişinde kullanıcıya onay adımı gösterilir |
| Exchange uyarısı | **F8 hedefinde kalkar** (K9 — iadeler artık gönderen adrese değil iade adresine gider, borsadan ödemek iadeyi riske atmaz; uygulayan T156). Bugünkü ekranda uyarı hâlâ "Exchange'den gönderim yapmayın, iade adresinize ulaşamayabilir" der. Yerine ödeme ekranında **ağ uyarısı** gösterilir: "Yalnız <ağ> ağında USDT gönderin" — aynı `0x` adresi birçok EVM ağında geçerli olduğu için yanlış ağ seçimi en olası hatadır. **Uygulandı (T156):** borsa uyarısı kalktı; ağ uyarısı ve Ethereum'da "başka bir EVM ağından gönderilen ödeme bu işleme sayılmaz, otomatik iade edilmez — destek talebi gerekir" notu gösterilir (08 §3.0) |

### 12.3 Ortak Kurallar

> **Pazar yeri (§24.4):** adresler ilanda değil sipariş anında sabitlenir. Bekleme süresindeki satıcının o ağdaki ilanı satın alınamaz.

| Gereksinim | Detay |
|---|---|
| Adres formatı | Adresin ait olduğu ağın biçimi: **TRON** — base58check, `T` ile başlar, 34 karakter; sürüm baytı ve sağlama doğrulanır (T146 — öncesinde yalnız alfabe, uzunluk ve önek bakılıyordu). **Ethereum** (T146) — `0x` + 40 hex; karışık harfli girilirse EIP-55 sağlaması zorunlu, tümü küçük (ya da tümü büyük) harfli girilirse kullanıcıdan ikinci onay istenir — tek harfli girdide sağlama kanıtı yoktur (öneriyle kaydedildi — ⚠). EVM adresleri küçük harfle saklanır ve karşılaştırılır, kullanıcıya EIP-55 biçiminde gösterilir (06 §1.4) |
| Merkezi doğrulama pipeline | Cüzdan adresi hangi noktadan girilirse girilsin (profil, işlem başlatma, işlem kabul, adres değiştirme) aynı doğrulama pipeline'ından geçer: (1) o ağın format geçerliliği, (2) sanctions screening (§21.1; F8 hedefinde yaptırım listesi ağ başına). Geçersiz veya yaptırımlı adres hiçbir noktada kaydedilmez |
| Adres değişikliği doğrulaması | Tüm adres değişiklikleri Steam üzerinden ek onay gerektirir. Kullanıcının başka bir ağda aynı türde (ödeme/iade) adresi varken yeni bir ağa **ilk** adresini eklemesi de ek onay ister — ele geçirilmiş bir oturum ikinci bir ödeme hedefi ekleyemesin (T147, 11 §F8 T146 kararı xv). Yalnız o türde hiç adresi olmayan kullanıcının ilk kaydı ek onaysızdır |
| Adres değişikliği cooldown | Değişiklik sonrası admin tarafından ayarlanabilir süre boyunca fon akışı aksiyonları engellenir. **Satıcı payout-address cooldown:** yeni işlem başlatma engellenir; mevcut CREATED davetler eski snapshot adresle devam edebilir. **Alıcı refund-address cooldown:** yeni işlem başlatma ve işlem kabul etme engellenir |
| Snapshot prensibi | İşlem başlatıldığında/kabul edildiğinde adres sabitlenir, sonraki profil değişiklikleri aktif işlemi etkilemez |

---

## 13. Kullanıcı İtibar Skoru Gereksinimleri

> **Pazar yeri (§24.1, §24.4):** puan iki kanalı birlikte sayar. Satıcı onayından önce kapanan sipariş hiçbir tarafın paydasına girmez.

| Gereksinim | Detay |
|---|---|
| İtibar sistemi | Aktif |
| Kriterler | Tamamlanan işlem sayısı, başarılı işlem oranı, platformdaki hesap yaşı |
| Skor ölçeği | 0-5 ondalık (1 ondalık basamak), ör: `4.8` |
| Skor formülü | `reputationScore = ROUND(SuccessfulTransactionRate × 5, 1)`. `SuccessfulTransactionRate` formülü ve sorumluluk prensibi 06 §3.1'de tanımlıdır. |
| Yetersiz veri eşikleri | (a) Hesap yaşı < `reputation.min_account_age_days` (default 30 gün) **VEYA** (b) Tamamlanmış işlem sayısı < `reputation.min_completed_transactions` (default 3) → skor `null` döner ("Yeni kullanıcı" UI durumu). Eşikler admin tarafından SystemSetting üzerinden ayarlanabilir. |
| Wash trading koruması | Aktif — detaylar §14.1'de. Aynı alıcı-satıcı çifti arasında 1 ay içindeki ardışık işlemler `SuccessfulTransactionRate` paydasına dahil edilmez. |
| İptal etkisi | İptal oranı itibar skorunu olumsuz etkiler. Sorumluluk prensibi 06 §3.1'de: `CANCELLED_SELLER` satıcının paydasına, `CANCELLED_BUYER` alıcının paydasına eklenir; `CANCELLED_TIMEOUT` adıma göre sorumlu tarafa atanır; `CANCELLED_ADMIN` paydaya dahil edilmez (platform kararı). |
| Teslim etmeme etkisi | Ödeme alındıktan sonra item'ı teslim etmeyen satıcının işlemi `CANCELLED_TIMEOUT` veya `CANCELLED_SELLER` ile kapanır ve **satıcının** paydasına yazılır. P2P modelinde teslimat fazının sorumlusu satıcı olduğu için (§3.1) bu, itibar skorunun en belirleyici girdisidir |
| Kullanıcı yorumu | MVP'de yok — ileride eklenecek |

---

## 14. Fraud / Abuse Önleme Gereksinimleri

### 14.0 Flag Kategorileri

Platform iki seviyede flag mekanizması kullanır:

| Kategori | Kapsam | Tetikleme | Etki |
|---|---|---|---|
| **Hesap flag'i** | Kullanıcı hesabı | Çoklu hesap tespiti, anormal davranış, IP/cihaz parmak izi (§14.3), sanctions eşleşmesi (§21.1) | Tüm fon akışı aksiyonları engellenir: yeni işlem başlatma, işlem kabul etme, açık link kabulü. Mevcut aktif işlemler normal akışta devam eder. **İstisna:** Sanctions eşleşmesi, hesap ele geçirme şüphesi gibi yüksek risk durumlarında kullanıcının aktif işlemlerine otomatik EMERGENCY_HOLD uygulanır (§7). Admin kararları: flag kaldır, hesabı askıya al (tüm fon akışı engellenir, mevcut oturum kısıtlı oturuma döner, aktif işlemlerin otomatik adımları devam eder ancak kullanıcı aksiyonu gerektiren adımlar timeout'a düşer) veya aktif işlemlere hold uygula |
| **İşlem flag'i (pre-create)** | Tekil işlem | AML sapması, yüksek hacim (§14.4) | İşlem CREATED öncesi durdurulur, timeout başlamaz. Admin onaylarsa işlem devam eder, reddederse iptal olur |

### 14.1 Wash Trading

- Aynı alıcı-satıcı çifti arasında ardışık işlemler arasında en az 1 ay olmalı
- Bu süreden kısa aralıkla yapılan işlemler skora etki etmez
- İşlem engellenmez, sadece skor etkisi kaldırılır

### 14.2 Sahte İşlem Başlatma ve Teslim Etmeme

> **Pazar yeri (§24.1, §24.6):** iptal limiti iki kanalda ayrı, teslim etmeme yaptırımı birlikte sayılır.

- Belirli sürede belirli sayıda iptal yapan kullanıcıya geçici işlem başlatma yasağı
- İptal limiti ve yasak süresi admin tarafından dinamik belirlenir
- İptal oranı itibar skorunu etkiler
- İptal sebebi belirtmek zorunludur

**Teslim etmeme (non-delivery) — P2P modelinin birincil abuse vektörü:**

- Ödemeyi aldıktan sonra item'ı göndermeyen satıcı, alıcının parasını iade süresi boyunca bloke etmiş olur. Para emanette güvendedir ve iade edilir, ancak tekrarlanan davranış platformun kullanılabilirliğini doğrudan bozar
- Yuvarlanan bir zaman penceresi içinde: eşiği aşan ilk tekrarda hesaba otomatik `ABNORMAL_BEHAVIOR` flag'i yazılır, sonraki tekrarda hesap otomatik askıya alınır. Eşikler admin tarafından belirlenir (§16.2)
- **Sayılan olaylar** — üçü de alıcının ödediği ama item'a kavuşmadığı durumdur: (1) ödeme alındıktan sonra **teslimat süresinin dolması**, (2) ödeme alındıktan sonra **satıcının iptal etmesi** (03 §2.5 adım 8), (3) teslimattan sonra satıcının item'ı **geri alması** (mutabakat kontrolünün otomatik dalı, §4.5.1). İtibar hesabı (§13) bu üçünü zaten satıcıya yazar; yaptırım aynı tanımı kullanır.
- **Sayılmayanlar:** admin'in bir anlaşmazlık kararıyla serbest bıraktığı teslimat süresi, alıcının Steam hesabı takas edemediği için dolan süre (§9.1a), admin iptali ve admin kararıyla yapılan iade. Bunlar kullanıcı kusuru değil, platform kararı ya da dış kısıttır.
- **Varsayılanlar** (proje sahibi kararı, 2026-09-16): pencere **30 gün**, **2.** olayda flag, **3.** olayda askı. Eşiklerden biri 0 ya da okunamazsa kural **kapanır** — tahmin edilmiş bir değerle kimse askıya alınmaz.
- **Askı süresizdir** ve admin incelemesiyle kalkar. Askı girişi engellemez, para hareketi yollarını kapatır. Askıyla birlikte, incelemede kullanılacak işlem listesini taşıyan bir flag da açılır (zaten bekleyen bir flag yoksa).
- **Yaptırım yalnız yeni bir olayla tetiklenir.** Admin askıyı kaldırdıktan sonra pencere hâlâ eşiğin üstündeyse, satıcının başka bir işleminin tamamlanması askıyı geri getirmez; ancak yeni bir teslim etmeme olayı getirir. Hesap flag'i açık işlemleri dondurmaz — emergency hold yalnız yaptırım listesi eşleşmesi ve hesap ele geçirme içindir (§14.0).
- Satıcının item'ı üçüncü bir kişiye gönderdiği tespit edilirse (item satıcının envanterinden düşmüş ama alıcıya ulaşmamış — §9.2) olay tek başına yeterli sinyaldir ve doğrudan admin incelemesine yükseltilir

### 14.3 Hesap Güvenliği

- Yeni hesaptan ilk işlemlerde sınırlı işlem limiti (admin tarafından dinamik belirlenir)
- Cüzdan adresi değişikliğinde ek doğrulama (Steam onayı)
- Anormal davranış tespiti ve flag'leme (örn: hiç işlem yapmayan hesabın aniden yüksek hacimli işlem yapması)
- Çoklu hesap tespiti: Aynı cüzdan adresi (satıcı ödeme adresi, alıcı iade adresi) birden fazla hesapta kullanılıyorsa flag'lenir
- Çoklu hesap tespiti: Aynı gönderim adresi (ödeme kaynak adresi) birden fazla hesapta görünüyorsa destekleyici sinyal olarak değerlendirilir — tek başına flag sebebi değildir. Bilinen exchange/custodial adresleri bu kontrolden hariç tutulur
- Çoklu hesap tespiti: Aynı IP/cihaz parmak izinden birden fazla hesapla işlem yapılıyorsa flag'lenir (destekleyici sinyal)

### 14.4 Kara Para Aklama Önlemi

> **Pazar yeri (§24.2, §24.4):** fiyat sapmasına ve uyuyan hesaba ilanda, yüksek hacme sipariş anında bakılır. Fiyat kaynağı, fiyat eşikleri ve yüksek hacim eşikleri P2P'den ayrıdır. P2P kararı yalnız P2P işlemlerini sayar.

- Platform arka planda item piyasa fiyatını çeker
- Piyasa fiyatından sapma eşiği admin tarafından belirlenir
- Eşiği aşan işlemler otomatik flag'lenir ve admin onayı bekler (işlem durdurulur). Flag'leme işlem oluşturma anında (CREATED öncesi) tetiklenir; bu aşamada timeout henüz başlamamıştır. Admin onaylarsa işlem CREATED'a geçer ve normal timeout'lar işlemeye başlar, reddederse işlem iptal olur (state machine detayları: 05 §4.2)
- Kısa sürede yüksek hacim tespiti — eşikler admin tarafından belirlenir (toplam tutar veya işlem sayısı; hangisi önce aşılırsa flag tetiklenir, periyot saati admin tarafından ayarlanır)
- Dormant hesap anomali tespiti (§14.3): minimum hesap yaşı (varsayılan 30 gün) eşiğinin üzerinde, hiç tamamlanmış işlemi olmayan hesabın admin tarafından belirlenen tek işlem tutar eşiğinin üzerinde işlem denemesi otomatik flag'lenir (`ABNORMAL_BEHAVIOR`). Yeni hesap koruması (T39 yeni hesap limitleri) ayrı bir kontrol katmanıdır; minimum yaş eşiği iki kuralın çakışmasını engeller
- AML kuralları işlem oluşturma anında öncelik sırasıyla değerlendirilir: PRICE_DEVIATION → HIGH_VOLUME → ABNORMAL_BEHAVIOR. İlk eşleşen kural flag tipini belirler — tek işlem için tek FraudFlag yazılır

---

## 15. Platform Steam Hesapları Gereksinimleri

**Bu gereksinim kaldırılmıştır (v3.0, P2P geçişi).**

Platform artık Steam hesabı işletmez. Item custody kalktığı için (§2.1, §9) trade offer gönderen/alan bir platform botu yoktur; Steam ile tek etkileşim **salt okunur** envanter ve trade-hold sorgularıdır ve bunlar hesap oturumu değil Web API anahtarı ile yapılır.

Bu bölümün kaldırılmasıyla ortadan kalkan gereksinimler: bot havuzu ve risk dağıtımı, bot kısıtlanma/ban durumunda item recovery akışı, bot sağlık izleme ve admin bot yönetim ekranı. Bunlara bağlı operasyonel risklerin tamamı (bot ban'i, bot oturum kaybı, botta mahsur kalan item) artık mevcut değildir.

> Bölüm numarası bilinçli olarak korunmuştur — 03/04/05/06/07 dokümanlarındaki `02 §16`+ referanslarının kayması engellenmiştir.

---

## 16. Admin Paneli Gereksinimleri

### 16.1 Genel

| Gereksinim | Detay |
|---|---|
| Admin paneli | Var |
| Roller | Süper admin + özel rol grupları |
| Yetki yönetimi | Süper admin rol ve yetkileri belirler |
| Yetkinin bitişi (T227, ⚠ GÜVENLİK) | Rolü ya da izni alınan, askıya alınan ya da hesabı kapanan yönetici bir sonraki isteğinde yönetici değildir; oturumunun süresi beklenmez (05 §6.2) |

### 16.2 Admin Tarafından Yönetilen Parametreler

> **Pazar yeri (§24):** açma-kapama, açık ağlar, süreler, kesinleşme payı, limitler, fiyat kaynağı ve eşikleri, yüksek hacim eşikleri, arka plan tarama sınırı, ödeme ve iade payı, TRON sipariş tavanı ayrı yönetici ayarlarıdır.

| Parametre | Detay |
|---|---|
| Timeout süreleri | Her adım için ayrı ayarlanabilir |
| Ödeme timeout aralığı | Min-max ve varsayılan değer |
| Komisyon oranı | Değiştirilebilir |
| İşlem limitleri | Min/max tutar, eşzamanlı işlem limiti |
| İptal limiti ve cooldown | Dinamik belirlenir |
| Yeni hesap işlem limiti | Dinamik belirlenir |
| Gas fee koruma eşiği | Değiştirilebilir |
| Ağ başına ödeme ayarları (F8; T148 ✓, T149 ✓) | En düşük iade eşiği çarpanı, TRON ağ ücreti tamponu, Ethereum ücret tavanı ve "bekle" eşiği her ağ için ayrı. Sıcak/soğuk adresler ve gönderim tavanları ayar değil deployment yapılandırmasıdır (05 §3.3). **T148:** Ethereum'un ücret tavanı, "bekle" eşiği, ücret yedekleri, `finalized` durma alarmı ve sıcak/yakıt cüzdanı ETH tabanları ayar olarak eklendi (06 §3.17). **T149:** Ethereum'un en düşük iade eşiği çarpanı (TRON'unki eski anahtarıyla kaldı), TRON ağ ücreti satırının tamponu ve yedeği. Kilit (hibrit enerji) anahtarı admin ayarı değil, blockchain servisinin ortam değişkenidir (`ENERGY_STAKING_ENABLED`, varsayılan kapalı) |
| Fraud sapma eşiği | Piyasa fiyatından sapma yüzdesi |
| Yüksek hacim eşikleri | Tutar eşiği, işlem sayısı eşiği ve kontrol periyodu (saat) |
| Dormant hesap anomali eşikleri | Minimum hesap yaşı (gün) ve tek işlem tutar eşiği — birlikte değerlendirilir (§14.3, §14.4) |
| Alıcı belirleme yöntemi | Yöntem 2'yi aktif/pasif yapabilir |
| Timeout uyarı eşiği | Süre dolmadan ne zaman uyarı gönderileceği (oran olarak) |
| Mutabakat süresi | Teslimat doğrulandıktan sonra satıcı ödemesinin kaç gün bekletileceği (varsayılan 7 gün — §4.5.1; T172g öncesi 8). Steam'in geri alma penceresinden (7 gün) kısa ayarlanamaz |
| Teslimat ihlali eşikleri | Sayım penceresi (gün) ile kaçıncı teslim etmeme olayında fraud flag'i, kaçıncısında otomatik askıya alma uygulanacağı — varsayılan 30 gün · 2. · 3. (§14.2) |
| Flag'lenmiş işlem yönetimi | İnceleme, onay ve red aksiyonları |
| Flag'lenmiş hesap yönetimi | Listeleme, sinyal/evidence görüntüleme, not düşme, flag kaldırma, geçici blok, kalıcı askıya alma. Tüm aksiyonlar audit log'a kaydedilir |
| Emergency hold yönetimi | Hold'daki işlemleri listeleme, hold kaldırma (devam ettirme) veya iptal etme |
| Audit log görüntüleme | Fon hareketleri, admin aksiyonları, güvenlik olayları |

---

## 17. Kullanıcı Dashboard Gereksinimleri

| Gereksinim | Detay |
|---|---|
| Aktif işlemler | İşlem durumu ve adım takibi |
| İşlem geçmişi | Tamamlanan ve iptal olan işlemler (süresiz saklanır) |
| Cüzdan/ödeme bilgileri | Varsayılan cüzdan adresi yönetimi |
| Profil | İtibar skoru ve hesap bilgileri |
| Bildirimler | Platform içi bildirimler |

---

## 18. Bildirim Gereksinimleri

### 18.1 Kanallar

- Platform içi bildirim
- Email
- Telegram/Discord bot

> **Veri modeli notu:** Email bildirim gönderimi için tek otorite `UserNotificationPreference` tablosudur. `User.Email` profil bilgisi olarak saklanır, gönderim kararı preference tablosundan okunur (06 §3.1).

> **Veri modeli notu:** Dış kanal bildirimleri (email, Telegram, Discord) `NotificationDelivery` entity'sinde kalıcı olarak takip edilir — teslimat başarısı/başarısızlığı ve retry durumu kaydedilir (06 §3.13a).

### 18.2 Tetikleyiciler

> **Pazar yeri:** ek bildirimler §24.8’dedir.

| Hedef | Bildirimler |
|---|---|
| Satıcı | Alıcı işlemi kabul etti, ödeme emanete alındı — item'ı alıcıya gönder, işlem tamamlandı, ödeme gönderildi |
| Alıcı | Yeni işlem daveti, satıcı hazır — ödeme yapabilirsin, işlem tamamlandı, dispute sonucu |
| Her iki taraf | Timeout yaklaşıyor, işlem iptal oldu |
| Admin | Flag'lenmiş işlem, anormal davranış tespiti |

> **Kaynak:** Bildirim tipi kataloğunun tek doğru kaynağı 06 §2.13'tür (kod enum'u `NotificationType`, **26 tip**); 07 §8.1 onun aynasıdır. Yukarıdaki tablo tetikleyicilerin ürün seviyesindeki özetidir — tip listesi değildir. v3.0'da item teslimatını satıcı yaptığı için `DELIVERY_EXPECTED` **satıcıya** gider ve alıcıya teslimat anında ayrı bir inbox bildirimi gönderilmez (03 §3.5, T133a).

---

## 19. Hesap Yönetimi Gereksinimleri

| Gereksinim | Detay |
|---|---|
| Hesap silme/deaktif etme | Kullanıcı hesabını silebilir veya deaktif edebilir |
| Aktif işlem varken | Hesap silinemez — önce işlemlerin tamamlanması veya iptal edilmesi gerekir |
| Kapatma ile işlem aynı anda (T227, ⚠ PARA) | Hesap kapatılırken ya da silinirken aynı anda işlem açılır ya da kabul edilirse ikisinden yalnız biri olur: önce kaydedilen işlemse hesap açık kalır, önce kapanan hesapsa işlem açılmaz, kabul edilmez. Kapanmış hesaba işlem kalmaz (05 §4.6) |
| Veri saklama | Hesap silindiğinde kişisel veriler temizlenir, işlem geçmişi ve audit logları anonim olarak saklanır (audit trail) |
| Şartları kabul etmemiş hesap (T168) | Kapatma ve silme Kullanım Şartları kabulünü beklemez — kabul ekranındaki "Şartları kabul etmiyorum" seçeneğinden de yapılır — ilk kabulde ve yeni sürümün yeniden onayında (KVKK silme hakkı; sunucuda yalnız bu iki uç ToS kapısından muaftır — 07 §4.4) |

> **Veri modeli notu:** Anonimleştirme formatı: `User.SteamId → ANON_{kısa GUID}` (UNIQUE + NOT NULL korunur), `SteamDisplayName → 'Deleted User'`. Bağlı entity'ler (UserNotificationPreference, RefreshToken) de temizlenir. Ek olarak NotificationDelivery.TargetExternalId (gönderim anı email/chat ID snapshot'ı) masked formata dönüştürülür — delivery kaydı korunur ama kişisel hedef bilgisi anonimleştirilir (06 §6.2).

---

## 20. Platform Sorumluluğu

### 20.1 Platformun Garanti Ettiği

- Ödeme doğrulama (blockchain)
- Emanetteki **paranın** §2.2 akışına uygun yönetimi: teslimat doğrulanana kadar tutulması, doğrulanınca satıcıya aktarılması, doğrulanamazsa alıcıya iade edilmesi
- Teslimat doğrulamasının §9.2'de tanımlı kanıt kurallarına göre işletilmesi ve kanıt üretilemediğinde işlemin sessizce kapatılmayıp dispute'a yükseltilmesi
- Timeout'larda ve iptal durumlarında paranın iadesi (platformun desteklediği varlıklar kapsamında — istisnalar §4.4)

> Platform **item custody'si garanti etmez, edemez** — item hiçbir aşamada platformda bulunmaz (§2.1, §9). Satıcının item'ı gerçekten gönderip göndermeyeceği platformun kontrolünde değildir; platformun garantisi, item gönderilmediğinde alıcının parasının iade edilmesidir. Steam kaynaklı yaptırım, el koyma, ban, trade reversal ve üçüncü taraf müdahaleleri bu kapsamın dışındadır (§20.2).

### 20.2 Platformun Sorumlu Olmadığı

- Steam'in item'a el koyması veya hesap banlaması
- Item'ın çalıntı çıkması
- Steam'in trade sistemini değiştirmesi
- Blockchain ağındaki olağandışı durumlar

> **Trade geri alma (reversal) — kapatılmış risktir, §4.5.1.** Steam'in 7 günlük geri alma penceresi, satıcının item'ı gönderip parayı aldıktan sonra trade'i geri alması yoluyla istismar edilebilir. Platform bu senaryoyu **satıcı ödemesini 7 gün bekleterek ve sonrasında item'ın izinin alıcının korumasız bağlamında iki ayrı okumada görüldüğünü doğrulayarak** (T172g) engeller. Geri alma tespit edilirse satıcıya ödeme yapılmaz, para alıcıya iade edilir.
>
> Bu nedenle trade geri alma, platformun sorumsuz olduğu bir durum **değildir** — aksine platformun aktif olarak koruduğu bir senaryodur. Platformun sorumsuz kaldığı hâl, Steam'in item'a doğrudan el koyması veya hesabı banlaması gibi platformun gözlemleyip önleyemeyeceği durumlardır.

### 20.3 Genel Yaklaşım

Platform kendi sürecini garanti eder, üçüncü taraflardan (Steam, blockchain) kaynaklanan sorunlarda sorumluluk kabul etmez.

---

## 21. Erişim ve Platform Gereksinimleri

| Gereksinim | Detay |
|---|---|
| MVP platformu | Web |
| Mobil uygulama | MVP sonrası |
| Landing page | MVP'de olacak |
| Hedef pazar | Global (erişim politikası §21.1'e tabidir) |
| Dil desteği | İngilizce, Çince, İspanyolca, Türkçe |
| İşlem geçmişi saklama | Süresiz |
| Audit log saklama | Süresiz — fon hareketleri, admin aksiyonları, güvenlik olayları kalıcı olarak DB'de tutulur |

### 21.1 Erişim ve Uyumluluk Politikası

| Gereksinim | Detay |
|---|---|
| Yasaklı bölgeler | OFAC/AB/BM yaptırım listesindeki ülkelerden erişim engellenir (geo-block). Yasaklı ülke listesi admin tarafından yönetilir ve güncellenebilir. **Açılış listesi: IR, KP, CU, MM** (FATF eylem çağrısı listesi — İran, Kuzey Kore, Myanmar — + ABD'nin kapsamlı yaptırımlı ülkesi Küba; proje sahibi kararı 2026-10-21, T169). RU/BY hukuk incelemesinde yeniden bakılır |
| Geo-block mekanizması | IP bazlı coğrafi engelleme uygulanır. Engellenen kullanıcıya bilgilendirme sayfası gösterilir |
| Yönetici istisnası (T227, ⚠ GÜVENLİK; proje sahibi kararı) | Platform yöneticisi, engelli ülkeden de girebilir. İstisna yalnız Steam kimliği doğrulanmış, hesabı açık, askıda olmayan ve o anda yönetici rolü olan kişiyedir. Yaptırım ve yaş denetimleri sürer, engelli ülkeden yeni hesap açılmaz, her istisna denetim kaydına yazılır. Yetkisi biten yöneticinin oturumu engelli ülkeden yenilenmez. Yönetici olmayan herkes, eski ve askıdaki yönetici dahil, aynı cevabı alır. Ülke ekleme sırası: DEPLOY_RUNBOOK §T |
| Yaş kısıtı | Platform kullanımı için minimum 18 yaş gereklidir. MVP'de Steam hesap yaşı ve kullanıcının kendi beyanı ile kontrol edilir. Beyan ve Kullanım Şartları kabulü **sunucu tarafında zorunludur** (T166): kabul etmemiş hesap, istemciyi atlasa da yetkili uçlardan reddedilir (07 §4.4). Steam hesap yaşı minimum eşiği admin tarafından `auth.min_steam_account_age_days` SystemSetting (default 30 gün) üzerinden yönetilir — burner/fake hesap caydırıcısı, gerçek yaş doğrulaması değildir |
| Sanctions screening | MVP'de cüzdan adresi bazlı temel tarama uygulanır — bilinen yaptırımlı adreslerle eşleşen adresler engellenir. Eşleşme tespit edildiğinde: yeni işlem/adres kaydı engellenir, hesap flag'lenir, kullanıcının tüm aktif işlemlerine otomatik EMERGENCY_HOLD uygulanır (§7). Tarama listesi admin tarafından güncellenebilir — ayrı bir yetki (`MANAGE_SANCTIONS`) gerektirir (07 §9.23–§9.25 AD22/AD23/AD24). MVP'de yalnız manuel admin entry; OFAC/EU/BM JSON feed auto-sync post-MVP |
| VPN/proxy tespiti | MVP'de destekleyici sinyal olarak kullanılır — tek başına engelleme sebebi değil, diğer risk sinyalleriyle birlikte değerlendirilir |

---

## 22. Kullanıcı Sözleşmesi

- Kullanıcı sözleşmesi / Terms of Service olacak
- Detayları ileriye bırakıldı
- **P2P modeliyle sözleşmede yer alması zorunlu hale gelen konular:** platformun item custody'si üstlenmediği ve teslimatı garanti edemediği (§20.1), Steam kaynaklı trade reversal riskinin kullanıcıda olduğu (§20.2), tarafların birbirinin Steam profilini ve trade URL'ini göreceği (§21)

> **Uygulandı (T168, 2026-10-21):** Kullanıcı Sözleşmesi, Gizlilik Politikası + KVKK aydınlatma metni ve destek metinleri dört dilde yazıldı (TR esas; frontend `legal.*` mesajları). Yukarıdaki üç konu ile işlem akışı (§2.2), teslimat süresi 12 sa (proje sahibi kararı 2026-10-04, `plan/11_F9.md`; ayar `delivery_timeout_minutes` = 720 — T169), mutabakat 8 gün (§4.5.1; T172g ile 7 gün + takas koruması, metin 4 dilde güncellendi), iptal (§7), iade ve ağ ücreti kesintileri (§4.4, §4.6, §4.7), itiraz (§10), ağlar ve yalnız USDT (§4.1–§4.2), MASAK notu (T167) ve uygulanacak hukuk / yetkili mahkeme maddesi metindedir. Trade reversal ifadesi §20.2 notuyla hizalıdır: mutabakat süresi içindeki geri almaya karşı platform korur; Steam'in kendi kararıyla yaptığı geri alma, el koyma ve ban kullanıcı riskidir. **İşletmeci (şirket) bilgisi yok** (proje sahibi kararı 2026-10-21, "şirketsiz olacak şimdilik"): unvan, adres, vergi dairesi/no, MERSİS, KEP ve yetkili mahkeme yeri tek kayıtta (`frontend/src/lib/legal/operator.ts`) boş durur, metinler bu alanlarda "şirket bilgisi eklenecek" işaretini gösterir ve **"taslak" etiketi bu alanlar dolana kadar kalır**; gerçek ağ açılışı bunu bekler. Şartları — ilk kabulde ya da güncellenmiş bir sürümde — kabul etmeyen kullanıcı hesabını kapatabilir ve silebilir (§19; 07 §4.4). Gizlilik metni silmede giriş kayıtlarının (IP, tarayıcı bilgisi) anonim hesaba bağlı olarak 1 yıl saklama süresi dolana kadar kaldığını söyler (06 §6.1, `retention.user_login_log_days`).

---

## 23. Downtime Yönetimi

| Durum | Davranış |
|---|---|
| Platform bakımı | Aktif işlemlerin timeout süreleri dondurulur, bakım bitince kaldığı yerden devam eder. Kullanıcılara önceden bildirim gönderilir |
| Steam kesintisi | Aynı yaklaşım — timeout süreleri dondurulur. P2P modelinde kesinti trade'in kendisini engellemez (trade doğrudan taraflar arasında geçer), ancak platform teslimatı doğrulayamaz; bu yüzden teslimat fazındaki işlemlerin süresi dondurulur ve satıcı haksız yere teslim etmemiş sayılmaz |

---

## 24. Pazar Yeri Gereksinimleri

> **Durum: hedef — henüz uygulanmadı** (keşif 2026-12-27). Proje sahibi kararı: pazar yeri canlıya çıkıştan **önce** yapılır. Karar kaydı ve her kararın kaynağı: `PRODUCT_DISCOVERY_STATUS.md` §5.29.

### 24.1 Tanım ve P2P ile İlişki

Satıcı, Steam envanterindeki eşyayı fiyatıyla herkese açık listeye koyar. Alıcı aynı ürünü satanları karşılaştırır, istediği satıcıdan alır. Ödeme, teslim ve satıcıya ödeme emanet modeliyle yapılır (§2.1): eşya satıcıdan alıcıya doğrudan gider, platform yalnız parayı tutar.

- **P2P davranışı değişmez.** Bugünkü akış (satıcının belirli bir alıcı için işlem açması) kuralları, süreleri, limitleri ve ekranlarıyla aynen kalır; bilinçli istisnaların tam listesi aşağıdadır.
- **Ortak kalanlar:** ödeme doğrulama (§4), komisyon hesabı (§5), hesap ve adres koşulları (§9.1, §9.1a, §12, §14.0, §21.1), teslim doğrulama (§9.2), mutabakat ve satıcıya ödeme (§4.5), iade (§4.6), anlaşmazlık (§10). Pazar yeri için bu kuralların ikinci bir sürümü yazılmaz. Hesap ve yaptırım koşulları **onay bekleyen siparişte de** geçerlidir; tek fark, işlem henüz doğmadığı için dondurma yerine siparişin kapanmasıdır (§24.4).
- **Pazar yerine özgü olanlar:** ilan, ürün sayfası, sipariş, süreler (§24.5) ve limitler (§24.6).
- Pazar yeri tek bir yönetici ayarıyla kapatılır. Kapanınca liste gizlenir, yeni ilan ve sipariş alınmaz; onaylanmış siparişler ve P2P etkilenmez (§24.8). Ayar kapalı başlar.

**Sayaçların kanalı:**

| Sayaç | P2P kararında | Pazar yeri kararında |
|---|---|---|
| Eşzamanlı işlem ve yeni hesap limiti (§8, §14.3) | Yalnız P2P | Yalnız pazar yeri (§24.6) |
| İptal limiti ve yasağı (§14.2) | Yalnız P2P | Yalnız pazar yeri |
| Kısa sürede yüksek hacim, uyuyan hesap (§14.4) | Yalnız P2P | İki kanal birlikte (pazar yerinden yalnız ödenmiş siparişler) |
| İtibar puanı (§13) | İki kanal birlikte | İki kanal birlikte |
| Teslim etmeme yaptırımı (§14.2) ve aynı çift kuralı (§14.1) | İki kanal birlikte | İki kanal birlikte |

Uyuyan hesap kuralı tamamlanan işlem sayısına bakar; puan iki kanalı saydığı için P2P kararına ayrı bir P2P sayısı gerekir (06'da ayrılır).

**"P2P değişmez" kuralının bilinçli istisnaları (tam liste):**

1. Puan, teslim etmeme yaptırımı ve aynı çift kuralı iki kanalı birlikte sayar: bunlar kanala değil **kişiye** aittir. Parayı alıp göndermeyen satıcı, kanal değiştirerek temiz görünemez.
2. Pazar yerinde süren siparişi olan eşya için P2P işlemi açılamaz (§24.2).
3. Ağ başına günlük para çıkış sınırları ortaktır: satıcı ödemesi tavanı, iade tavanı ve Ethereum yakıt tavanı (§24.7).
4. Zincir sağlayıcısının istek kotası ortaktır; dolarsa P2P ödemeleri de geç görülür. Bu yüzden Ethereum'da yük, pazar yeri açılmadan önce azaltılır (istisna 7), TRON ise kapasitesi büyütülmeden pazar yerinde açılmaz (§24.7).
5. Pazar yerindeki bir inceleme hesap işaretiyle ya da askıyla biterse kişi P2P'de de yeni işlem açamaz ve kabul edemez; süren işlemleri §14.0'a göre ilerler.
6. Onay bekleyen pazar yeri siparişi de hesap kapatmayı ve silmeyi engeller (§19, §24.8).
7. Mutabakat okumaları ortaktır: Ethereum bakiye mutabakatı iki kanal için birlikte **6 saatte bir** çalışır (proje sahibi kararı, 2026-12-27; T180 ile yapıldı, önceden saatte birdi), günlük defter mutabakatı bütün adresleri kapsar (§24.7; T180). P2P işleminin adımları ve gelen ödemenin algılanması değişmez; değişen yalnız bir para farkının ne kadar çabuk fark edildiğidir: Ethereum'da en geç yaklaşık 6 saatte (T180'den önce 1). Servis yeniden başlarsa eski adresler geçmişleri okunduktan sonra, yaklaşık 1 saatlik ara turla karşılaştırılır; o hâlde toplam gecikme en çok yaklaşık 7 saattir (08 §11.6).
8. Pazar yeri açıkken girişsiz ziyaretçi `/` adresinde pazar yerini görür; bugünkü tanıtım sayfası `/private-sale` adresine taşınır, içeriği değişmez. **Giriş yapmış kullanıcı `/` adresinde bugünkü gibi kendi paneline gider.**
9. Pazar yeri açılınca bütün sitenin varsayılan görünümü açık renk olur; kullanıcının seçtiği görünüm korunur (04 §11.9).
10. Var olan ekranlara bağlantı, uyarı ve süzgeç eklenir (04 §7.17, §8.13); ör. başlıkta "Pazar yeri", hesap silme uyarısında ilanlar, yönetici listesinde kanal.
11. Herkese açık profil ucunun istek sınırı sıkılaştırılırsa P2P'de profil görüntüleme de aynı sınıra girer (§24.3; karar 07'de).
12. Steam envanter okuma sınırı ortaktır; Steam engel koyarsa P2P adımları da gecikebilir. Pazar yeri okumalarına üst sınır konur (08; §24.7). P2P'nin dakikada 10 okuma hakkı yalnız kendi okumalarını sayar, pazar yeri yüzünden beklemez. Bunun bedeli: iki kanalın toplamı kısa süre dakikada 10'u aşabilir ve Steam'in engel koyma riski biraz artar.
13. Göndermeden hemen önce hedef adresin yaptırım listesinde aranması (§24.7) iki kanala birden gelir: listedeki adrese P2P ödemesi ve iadesi de gitmez, bekler. Güvenlik gereğidir; P2P tarafı T177 ile yapıldı (backlog `SanctionsScanMissesPinnedAddresses`).
14. Ağın günlük ödeme tavanı dolunca P2P satıcı ödemesi başarısız olmaz, sırada bekler ve yer açılınca kendiliğinden gider (§24.7; **proje sahibi kararı, 2026-12-27**; ⚠ PARA). Pazar yeri ayarına bağlı değildir: görev T203 kurulunca başlar, pazar yeri kapalıyken de geçerlidir. Tavanın değeri ve P2P'nin önceliği değişmez.

**İstisna sayılmayan ayrı iş:** ödeme göndermeden hemen önceki son denetim (§4.5) P2P'de var olan bir hatanın düzeltmesidir (backlog `QueuedPayoutSkipsHoldCheck`). Pazar yerinden bağımsız yapıldı (T172t, PR #429, 2026-12-28). Görev T222 de istisna sayılmayan ayrı bir iştir (⚠ PARA; öneri — ⚠): TRON servisine gönderim günlüğü eklenir ve TRON'da sonucu belirsiz kalan gönderim, P2P'de de, elle çözüm yerine yeniden kendiliğinden denenir. Pazar yeri ayarına bağlı değildir; ilk açılışı bekletmez, TRON pazar yerinde açılmadan önce biter.

**Kabul ölçütü** (istisnalar dışında): (a) P2P'nin mevcut testleri değiştirilmeden geçer (taban, T172t düzeltmesini (PR #429) içeren test kümesidir; katalog sayısını sabitleyen, adıyla sayılmış testler hariç — liste 05 §12.2); (b) pazar yerinde kaydı olan bir kullanıcıyla P2P akışı, kaydı olmayanla aynı sonucu verir; (c) aynı P2P işlemi, pazar yeri açıkken ve kapalıyken aynı sonucu verir (Steam engelinden doğan gecikme istisna 12'dir).

### 24.2 İlan

| Gereksinim | Detay |
|---|---|
| Kim açabilir | P2P'de işlem açabilen satıcı: Mobile Authenticator aktif, Steam hesabı takasa uygun (§9.1a), hesabı işaretsiz ve askısız, en az bir satılabilir ağı var (aşağıda) |
| Hangi eşya | Takas edilebilir ve izi kurulabilen eşya (§9.2). Kasa, çıkartma, ajan gibi izsiz eşya satışa konamaz. Açık P2P işlemindeki eşya da konamaz |
| Toplu satışa koyma | Satıcı birden çok eşya seçer, her birine fiyat yazar, tek seferde yayınlar. Uygun olmayan eşya nedeni yazılarak dışarıda kalır, diğerleri yayınlanır |
| Fiyat sınırı | İşlem limitleri geçerlidir (§8). 50 USDT altında TRON kabul edilmez (§4.2) |
| Fiyat rehberi | Satıcı fiyat girerken sitedeki en ucuz teklifi ve Steam pazar fiyatını görür. Steam fiyatının yanında "genelde daha yüksektir" notu durur. Fiyatlar arka planda gelir; alınamazsa alan boş kalır, ilan engellenmez. Alıcı Steam fiyatını görmez |
| Fiyat sapması | Steam fiyatının üst eşikten fazla üstündeki ya da alt eşikten fazla altındaki ilan yayınlanmaz, yönetici incelemesine düşer. İki eşik de pazar yerine özgü ayardır; başlangıç değerleri üstte %100, altta %60 (varsayım, ölçülmedi; pilotta gerçek ilanlarla ayarlanır). Fiyat değişikliğinde kontrol yinelenir |
| Fiyat kaynağı | Pazar yerinin Steam fiyat kaynağı ayrı ayardır ve açılıştan önce açılır (08 §7). **P2P'nin fiyat denetimi bugünkü hâlinde kalır;** onu açmak ayrı bir sahip kararıdır. Fiyat alınamazsa ilan yayınlanır, fiyat gelince kontrol edilir ve gerekirse incelemeye çekilir; o an süren sipariş etkilenmez |
| Uyuyan hesap (§14.4) | İlan yayınlanırken ve fiyatı artırılırken bakılır; takılan ilan yayınlanmadan incelemeye düşer |
| İnceleme sonucu | Onay, o ilan için o fiyata ve daha düşüğüne geçerlidir; aynı sebeple yeniden incelemeye düşmez. Düşen fiyat alt eşiği aşarsa fiyat kontrolü yine işler. Reddedilen ilan kapanır; satıcı farklı fiyatla yeni ilan açabilir |
| Fiyat değiştirme | Sipariş yokken serbesttir; satıcı seçtiği ilanların fiyatını birlikte de değiştirir (en ucuza eşitleme ya da yüzdeyle). Her yeni fiyat, tek tek girilmiş gibi denetlenir; geçemeyen ilanın eski fiyatı kalır ve satıcıya söylenir. Fiyat, alıcı sayfayı açtıktan sonra değiştiyse sipariş oluşmaz, alıcıya yeni fiyat gösterilip yeniden onayı istenir |
| Ömür | 30 gün. 3 gün kala satıcıya bildirim gider; satıcı ilanlarını tek işlemle 30 gün uzatır. Uzatılmayan ilan listeden kalkar, silinmez, yeniden açılabilir |
| Kaldırma | Satıcı istediği an kaldırır. Siparişi süren eşyada önce sipariş iptal edilir (§24.4) |
| P2P ile çakışma | Aynı eşya aynı anda iki açık işlemde olamaz (§2.3); kural iki kanal için tek yerde ve bölünemez biçimde uygulanır. Satıcı ilandaki eşya için P2P işlemi açarsa ilan kendiliğinden kalkar; eşyanın süren siparişi varsa P2P işlemi §2.3 kuralıyla reddedilir |

**Satılabilir ağ:** ilanın kabul ettiği ve şu koşulları sağlayan ağdır: pazar yerinde açık; sipariş tavanı dolmamış (yalnız TRON, §24.7); ödeme kuyruğu sınırı yüzünden kapalı değil (kapanma ve yeniden açılma eşikleri §24.7); fiyat en az ağın alt sınırı kadar (§4.2); satıcının o ağda kayıtlı ve bekleme süresi dolmuş ödeme adresi var (§12.3). Satılamayan ağ teklif satırında gösterilmez. Bir ağ düşünce ilan diğer ağla satışta kalır; hiç satılabilir ağ kalmazsa gizlenir.

**Yayın koşulu (tek kural):** Bir ilan ancak şu koşulların **hepsi** sağlanıyorsa listede görünür ve satın alınabilir: satıcı "satıştayım" durumunda; "Kim açabilir" koşullarını sağlıyor (liste son bilinen sonuca, sipariş taze kontrole bakar); açık sipariş limiti dolmamış; satış yasağı ve satıcı incelemesi (§24.4) yok; ilanın süresi dolmamış; ilan incelemede ya da kaldırılmış değil; eşya başka siparişte ya da P2P işleminde değil; pazar yeri açık. Koşullardan biri düşünce ilan gizlenir. Limit, ağ, hesap koşulu, satış yasağı, satıcı incelemesi ve açma-kapama kaynaklı gizlenme, neden ortadan kalkınca kendiliğinden biter; cevapsızlık ve gizli envanter kaynaklı gizlenmeyi satıcı kendisi kaldırır. Yeniden açma, uzatma ve sipariş sonrası listeye dönüş aynı koşullara bakar.

### 24.3 Liste ve Ürün Sayfası

- **Girişsiz erişim:** ürünler, fiyatlar ve satıcılar Steam girişi olmadan görülür. Giriş satın alırken ve satışa koyarken istenir. Erişim engelleri (§21.1) herkese uygulanır.
- **Aynı ürün** = aynı Steam pazar adı: eşya, desen ailesi, aşınma sınıfı, StatTrak / Souvenir ayrımı. Örnek: "AK-47 | Redline (Field-Tested)". Her birinin tek ürün sayfası vardır.
- **Teklif satırı:** satıcının fiyatı, aşınma değeri, desen numarası, varsa desen fazı (ör. Doppler), çıkartmalar, satıcının adı, puanı ve tamamlanan satış sayısı, ortalama onay süresi, teslim oranı, kabul ettiği ağlar.
- **Satıcı ölçüleri:** ortalama onay süresi, satıcının son 90 günde onayladığı siparişlerde siparişten onaya geçen sürenin ortalamasıdır. Teslim oranı, aynı dönemde ödenmiş ve sonuçlanmış (tamamlanmış, iptal ya da iade edilmiş) pazar yeri siparişlerinden teslim edilenlerin payıdır. **Geri alınan takas (§4.5.1) ve itirazda satıcı aleyhine biten sipariş (yanlış eşya dahil) teslim edilmemiş sayılır;** alıcıdan ya da platformdan kaynaklanan iptaller iki tarafta da sayılmaz. Mutabakatı süren sipariş henüz sayılmaz. En az 3 sipariş eşiği her ölçünün kendi paydasına ayrı uygulanır: onay süresinde onaylanan, teslim oranında ödenip sonuçlanan siparişler. Eşiğin altındaki ölçünün yerine "Yeni satıcı" yazar. Ölçüler varsayılan sıralamayı ve puanı (§13) etkilemez; alıcı isterse onay süresine göre sıralar. **Tamamlanan satış**, kişinin iki kanalda satıcı olarak tamamladığı işlemlerin sayısıdır; alımları sayılmaz.
- **Satıcı profili:** herkese açık sayfada satıcının görünen adı, üyelik tarihi, puanı, tamamlanan satışı, iki ölçüsü ve listedeki ilanları gösterilir. Steam profili ve SteamID burada da yer almaz.
- **Görünüm:** liste ızgara ya da satır biçiminde gösterilir.
- **Sıralama:** satın alınabilir (yayın koşulunu sağlayan, §24.2) en ucuz teklif başta. Eşit fiyatta puanı yüksek olan önce gelir, puanı henüz oluşmamış satıcı sonra; o da eşitse eski ilan öndedir. Alıcı en ucuzu almak zorunda değildir, istediği satıcıyı seçer.
- **Fiyat gösterimi:** listede satıcının fiyatı görünür. Komisyon ve varsa ağ ücreti satın alma adımında ayrı satırlardır; toplam, onaydan önce gösterilir.
- **Arama ve filtre:** ad, silah türü, aşınma sınıfı ve değer aralığı, fiyat aralığı, StatTrak / Souvenir, kabul edilen ağ, satıcı puanı, ortalama onay süresi.
- **Satıcı gizliliği:** satıcının Steam profil bağlantısı, SteamID'si ve SteamID taşıyan başka bir bağlantı (inceleme bağlantısı dahil) sayfada gösterilmez ve sunucu yanıtında yer almaz. Gerekçe: tarafları site dışında anlaşmaya ve sahte hesap dolandırıcılığına açar. Taraflar birbirinin Steam profilini sipariş onaylandıktan sonra görür (§22). Satıcının görünen adındaki bağlantı ve SteamID benzeri metin gösterilmeden süzülür (ayrıntı 07). Sınır: görünen ad, aşınma ve desen bilgisiyle satıcının başka sitelerden bulunması engellenemez. Skinora'nın kendi herkese açık profil ucu da (`GET /users/:steamId`, S09) SteamID'si başka yerden bulunmuş bir adayın o satıcı olup olmadığını puan, hesap yaşı ve sayılarla doğrulamaya yarayabilir; S09'un davranışı değişmez, bu yol kabul edilen sınırdır (öneriyle kaydedildi — ⚠). Uca uygulanacak istek sınırı 07'de kararlaştırılır.

### 24.4 Sipariş Akışı

**Kim sipariş verebilir:** P2P'de işlem kabul edebilen alıcı. P2P kabulünün bütün kontrolleri (Mobile Authenticator §9.1, takas uygunluğu §9.1a, hesap işareti ve askı §14.0, iade adresi ve bekleme süresi §12, yaptırım taraması §21.1, ağın açık olması ve alt tutarı §4.2) **eşya ayrılmadan önce** yapılır. Alıcı kendi ilanını satın alamaz; limiti dolmuş (§24.6) ya da sipariş yasağı olan alıcı sipariş veremez.

| Adım | Ne olur | P2P karşılığı (§2.2) |
|---|---|---|
| 1. Satın al | Alıcı teklifi ve ağı seçer, toplamı görür, onaylar. Takas bağlantısı ve o ağın iade adresi profilinden gelir; yoksa bir kez istenir ve kaydedilir. Alıcı ve satıcı koşulları o an yeniden denetlenir. Eşya alıcıya ayrılır | İşlem oluşturma + alıcı kabulü (adım 1–2) |
| 2. Satıcı onayı | Satıcı tek işlemle onaylar. Onay hazırlık onayıdır: eşyanın hâlâ satıcıda ve takas edilebilir olduğu, izi ve alıcının takas bağlantısı bu anda doğrulanır (§9.2). İki tarafın hesap işareti ve askısı ile sabitlenen iki adresin yaptırım durumu da yeniden denetlenir (aşağıda). Doğrulama yapılamazsa onay verilmez | Hazırlık onayı (adım 3) |
| 3–7. Ödeme → satıcıya ödeme | Değişmez | Adım 4–8 |

- **Para, satıcı onaylamadan istenmez.** Ödeme adresi alıcıya onaydan önce gösterilmez (§2.2 adım 3 ile aynı kural). Gerekçe: cevap vermeyen satıcı yüzünden zincir üzerinde iade ve ağ ücreti doğmaz.
- **Toplam değiştiyse yeniden onay (⚠ PARA):** alıcı onay sayfasındayken fiyat, komisyon oranı ya da ağ ücreti değişip toplamı değiştirirse sipariş oluşmaz; yeni toplam gösterilir, alıcının yeniden onayı istenir. Alıcıdan hiçbir hâlde onayladığından farklı bir tutar istenmez.
- **Sipariş anında sabitlenenler:** fiyat, komisyon oranı, ağ, ağ ücreti satırı, satıcının o ağdaki ödeme adresi, alıcının iade adresi ve takas bağlantısı. İlanda hiçbir ödeme adresi saklanmaz. **Ödeme adresini yeni değiştiren satıcının o ağdaki ilanı bekleme süresi (§12.3) dolana kadar satın alınamaz** — ele geçirilen hesapta satış parasının saldırganın adresine gitmesini önler.
- **Onay beklerken hesap ve yaptırım denetimi (⚠ güvenlik / uyum):** onay bekleyen sipariş henüz işlem olmadığı için yaptırım dondurması (§14.0, §21.1) ona uygulanamaz; bunun yerine sipariş kapanır.
  - **Olay anında:** taraflardan biri işaretlenir, askıya alınır ya da yaptırım listesiyle eşleşirse onay bekleyen siparişleri o an kapanır.
  - **Satıcı onayı anında:** iki tarafın hesap işareti ve askısı ile sabitlenen adreslerin (alıcının iade, satıcının ödeme adresi) yaptırım durumu yeniden denetlenir. Biri geçmezse onay verilmez, sipariş aynı biçimde kapanır; adres eşleşmesinde §21.1 ayrıca işler.
  - Karşı tarafa kusur yazılmaz ve neden söylenmez. İşaretlenen tarafın pazar yeri sayaçlarına da yazılmaz; sonucu hesap incelemesi belirler (öneriyle kaydedildi — ⚠).
  - Denetim ile siparişin işleme dönüşmesi bölünemez: arada gelen eşleşme, dondurulmamış bir işlem doğuramaz (05 ve 06'ya not: sipariş işleme dönüştüğü anda dondurma denetimi). Onaydan sonra §14.0 ve §21.1 aynen uygulanır.
- **Yüksek hacim (§14.4):** sipariş anında bakılır. Pazar yerinden yalnız **ödenmiş** siparişler sayılır; ödemeyen ya da vazgeçen yabancılar satıcıyı incelemeye düşüremez. Eşikler pazar yerine özgü ayardır, başlangıç 24 saatte 20 sipariş ya da 10.000 USDT (varsayım). Eşik aşılırsa sipariş oluşmaz ve inceleme ilana değil **satıcıya** açılır: bütün ilanları gizlenir, onay bekleyen siparişleri kimseye kusur yazılmadan kapanır, onaylanmış siparişleri sürer, alıcıya sıradaki teklif önerilir. Yönetici onaylarsa ilanlar döner ve kural o satıcıya bir sayım süresi boyunca yeniden uygulanmaz. Onaylamazsa ilanlar gizli kalır, yönetici hesap için §14.0'a göre karar verir. İki sonuç da satıcıya bildirilir; onaylanmadıysa ekranı destek yolunu gösterir. Fiyat sapması ve uyuyan hesap ilanda kontrol edilmiştir (§24.2).
- **Aynı anda iki alıcı:** eşya ilk siparişe ayrılır. İkinci alıcı "başkası aldı" mesajını ve sıradaki teklifi görür.

| Durum | Sonuç |
|---|---|
| Satıcı süresinde **hiç denemez** | Sipariş kapanır. Satıcının **bütün** ilanları listeden gizlenir; satıcı dönünce tek işlemle yeniden açar. Alıcıya aynı ürünün satın alınabilir en ucuz teklifi önerilir; yeni sipariş alıcının onayıyla açılır, kendiliğinden açılmaz. Puana yazılmaz, satış yasağı sayacına yazılır (§24.6) |
| Satıcı onaylamayı denedi, engel alıcının hesabından (işaret, askı ve yaptırım hariç) ya da takas bağlantısından | Sipariş hemen kapanır, ilan listeye döner. Satıcıya kusur yazılmaz (§9.1a ile aynı ilke); alıcının günlük sınırına yazılır (§24.6) |
| Satıcı onaylamayı denedi, engel kendi eşyasından, envanterinden ya da hesabından (eşya gitmiş, takas edilemiyor, envanter gizli, izi yok, hesap koşulu düşmüş; işaret, askı ve yaptırım hariç) | Sipariş kapanır, o ilan listeden kalkar, alıcıya sıradaki teklif önerilir. Puana yazılmaz, satış yasağı sayacına yazılır. Envanter gizliyse satıcının bütün ilanları gizlenir (§24.7); bu hâl "Steam cevap vermedi" sayılmaz |
| Onay beklerken ya da onay anında taraflardan biri işaretli, askıda ya da yaptırım listesiyle eşleşmiş | Sipariş hemen kapanır. Alıcıysa ilan listeye döner; satıcıysa bütün ilanları gizlenir (§24.2) ve alıcıya sıradaki teklif önerilir. Hiçbir sayaca yazılmaz, karşı tarafa neden söylenmez |
| Satıcı onaylamayı denedi, Steam cevap vermedi (geçici hata, istek engeli) | Satıcı süre içinde yeniden dener. Süre dolarsa sipariş kapanır, ilan listeye döner, kimseye kusur yazılmaz |
| Satıcı reddeder | Sipariş kapanır, o ilan listeden kalkar, alıcıya sıradaki teklif önerilir. Puana yazılmaz, satış yasağı sayacına yazılır |
| Alıcı, satıcı onayından önce vazgeçer | Sipariş kapanır, ilan listeye döner. Puana yazılmaz, alıcının günlük sınırına yazılır (§24.6) |
| Alıcı, onaydan sonra ve ödemeden önce vazgeçer ya da ödemez (kesinleşme payı da dolar) | İptal edilir, ilan listeye döner. Alıcının puanına (§13) ve pazar yeri iptal limitine yazılır |
| Ödeme süresi doldu | Sipariş hemen kapanmaz; ağın **kesinleşme payı** (§24.5) kadar beklenir. Alıcıya "yeni ödeme gönderme, gönderdiysen kesinleşmesi bekleniyor" denir. Süre dolmadan zincire girmiş, tutarı yeterli (eşit ya da fazla) ödeme bu payda kesinleşirse sipariş sürer, fazlası §4.4'e göre iade edilir. Ağın kesinleşmesi ya da platformun okuması gecikirse bekleme, **platformun okuyup işlediği** kesinleşmiş son blok ödeme süresinin bitişini geçene kadar uzar. Ödeme süresi dolduktan sonra başlayan dondurma (§3.3) yalnız bu beklemeyi uzatır, yeniden ödeme hakkı doğurmaz. Bu payda iki taraf da iptal edemez. Süresinde gelmiş yeterli ödeme yoksa sipariş payın sonunda iptal olur; eksik tutar ya da süreden sonra zincire girmiş ödeme siparişi yaşatmaz ve iptali durdurmaz. Gelen her ödeme ayrı değerlendirilir, §4.4'e göre ayrı iade edilir |
| Gelen ödeme iade edilemeyecek kadar küçük (⚠ PARA) | Sipariş payın sonunda ödenmemiş gibi iptal olur, ilan listeye döner. Para §4.6'daki en düşük iade eşiği yüzünden o an geri gönderilmez; alıcı bunu sipariş ekranında görür, yöneticiye bir alarm gider. Eşik ağ ücretine bağlı olduğu için ödeme günde bir yeniden tartılır, ücret düşüp iade mümkün olunca kendiliğinden iade edilir; sipariş geri dönmez. Ücret hiç düşmezse paranın ne kadar kalacağı ve sonu açılıştan önce sahibe sorulur (05 §12.13; öneriyle kaydedildi — ⚠) |
| Ödeme zincirde görüldü ama kesinleşmiyor (⚠ PARA) | Kesinleşme payından sonra en çok 60 dakika daha beklenir. Sonra yöneticiye alarm gider ve sipariş ödenmemiş gibi iptal olur, ilan listeye döner. Ödeme sonradan kesinleşirse geç ödeme gibi iade edilir (öneriyle kaydedildi — ⚠) |
| Tutarı yeterli ödeme kesinleşti ama zincire girdiği an okunamadı (⚠ PARA) | Platform ödemeyi ödeme süresi dolmadan gördüyse süresinde sayılır. Süreden sonra gördüyse ödeme ne kabul edilir ne iade edilir, sipariş de iptal olmaz; yöneticiye alarm gider. Yönetici zincir kaydına bakıp "süresinde say" ya da "iade et" der, karar denetim kaydına yazılır. Bu sırada süresinde ikinci bir tam ödeme kesinleşirse sipariş onunla sürer, ilki iade edilir (öneriyle kaydedildi — ⚠) |
| Sipariş yönetici tarafından tutulmuşken ödeme kesinleşti (⚠ PARA) | Tutma kalkınca gelen her ödeme sırayla değerlendirilir: tutma sırasında zincire giren ödeme süresinde sayılır. Yönetici siparişi iptal ederse her ödeme ayrı iade edilir |
| Satıcı onayladıktan sonra, ödemeden önce iptal eder | §7 uygulanır, satıcının puanına ve satış yasağı sayacına yazılır. İlan listeye **dönmez**; satıcı yeniden yayınlayabilir |
| Ödemeden sonra satıcı göndermez | P2P kuralları (§3.2, §14.2). İlan listeye **dönmez**; satıcı yeniden yayınlayabilir |
| İptal sonrası gelen ödeme | §4.4 gecikmeli ödeme kuralı: iade adresine döner. İlan bu sırada yeniden satılabilir; her siparişin ödeme adresi ayrıdır |
| Yönetici siparişi satıcı onayından önce iptal eder | Sipariş kapanır, ilan yayın koşuluna bakılarak listeye döner. Kimseye kusur yazılmaz (öneriyle kaydedildi — ⚠) |
| Yönetici siparişi satıcı onayından sonra iptal eder | §7'deki yönetici iptali uygulanır. Gelmiş ve henüz iade edilmemiş para iade edilir, her ödeme ayrı (⚠ PARA). İlan listeye **dönmez**; satıcı yeniden yayınlayabilir (öneriyle kaydedildi — ⚠) |

"Listeye döner" her satırda yayın koşuluna (§24.2) bağlıdır. İptal sebebi zorunluluğu (§7) satıcı onayından sonra geçerlidir; öncesinde sebep sorulmaz. Sipariş, satıcı onayından önce §13'teki sorumluluk haritasına girmez.

### 24.5 Süreler

| Adım | Varsayılan |
|---|---|
| Satıcının siparişi onaylaması | 30 dakika |
| Alıcının ödemesi | 60 dakika |
| Kesinleşme payı (ödeme süresinden sonra, yeni ödeme alınmaz) | Ethereum 25 dakika, TRON 5 dakika |
| Satıcının eşyayı göndermesi | 12 saat |

Kesinleşme payının gerekçesi: platform yalnız kesinleşmiş ödemeyi görür. Ethereum'da bu, ölçümde 13–19 dakika sürdü (08 §3.7.4); pay olmazsa süresinde ödeyen alıcının siparişi iptal olurdu. TRON payı varsayımdır.

Süreler P2P ayarlarından ayrı ayarlardır, yönetici değiştirir; satıcı ilanda süre seçmez (§3.1'in istisnası). Dondurma (§3.3) geçerlidir. "Süre doluyor" uyarısı ödeme ve gönderimde §3.4 gibidir; onay süresinde yarısı kaldığında satıcıya bir hatırlatma gider. Sipariş, satıcıya bütün açık bildirim kanallarından (§18.1) gider.

### 24.6 Limitler ve Kötüye Kullanım

| Limit | Olağan hesap | Yeni hesap (§14.3 süresi içinde) |
|---|---|---|
| Listedeki ilan | 100 | 10 |
| Satıcının **onayladığı** ve henüz teslim etmediği sipariş | 5 | 3 |
| Alıcının ödemediği açık sipariş | 3 | 3 |
| Aynı alıcının aynı satıcıda onay bekleyen siparişi | 1 | 1 |
| Alıcının 24 saatte **satıcı onayından önce** kapanan siparişi (vazgeçme + alıcı kaynaklı engel) — günlük sınır | 5 | 3 |
| Alıcının 24 saatte **satıcı onayından sonra** ödemeden kapanan siparişi — pazar yeri iptal limiti | 3 | 2 |
| Hesabın bir saatte **kendi** hesap ya da adres koşulu yüzünden geçemeyen "Satın al" denemesi (aşınca bir saat deneyemez) | 10 | 10 |

- Onay bekleyen sipariş satıcı limitini doldurmaz. Teslim edilmiş ve mutabakat bekleyen satışlar da sayılmaz. **P2P limitinden farklıdır:** P2P'de mutabakat bekleyen işlem de sayılır; aynı kural pazar yerinde satıcıyı haftada 5 satışla sınırlardı.
- Satıcı limite ulaşınca ilanları gizlenir. Sayı limitin altına inince, neden ne olursa olsun (teslim, iptal, ödememe), kendiliğinden geri gelir.
- **Limit dolduğunda bekleyen siparişler:** satıcı limite ulaştığı an, onay bekleyen diğer siparişleri kapanır. Kimseye kusur yazılmaz, alıcılara sıradaki teklif önerilir.
- **Satış yasağı:** 7 gün içinde en az **3 farklı alıcıyla 3 olay** yaşayan satıcı 24 saat satışa çıkamaz; bu sürede bütün ilanları gizlidir. Yasak bitince sayaç sıfırlanır. Olay: satıcının reddi, satıcı kaynaklı engel, onaydan sonra ödemeden önce satıcı iptali ya da bir **cevapsızlık dönemi**. Aynı yoklukta cevapsız kalan bütün siparişler, sayısı ne olursa olsun **tek olaydır**; dönem, satıcının ilanlarını yeniden açmasıyla biter. Gizli envanter yüzünden art arda kapanan siparişler de aynı biçimde tek olaydır. Gerekçe: göstermelik düşük fiyatla başa geçmeyi önler, tek yokluk yasak doğurmaz. Yasak başlayınca bekleyen siparişler kimseye kusur yazılmadan kapanır, onaylanmış olanlar sürer; yasak bitince ilanlar kendiliğinden döner. Cevapsızlık yüzünden gizlenmede bekleyen diğer siparişler kendi süreleri dolana kadar onaylanabilir. Birden çok alıcılı dönem, süresi ilk dolan siparişin alıcısıyla sayılır. Sınır: üç ayrı günde anahtarını açık unutup cevap vermeyen satıcı yasak alabilir.
- **Alıcı yasağı:** pazar yeri iptal limitine ya da günlük sınıra ulaşan alıcı 24 saat yeni sipariş veremez. P2P'de işlem kabul etmesi ve açması etkilenmez.
- Satıcı için ayrı bir iptal limiti yoktur; iptalleri satış yasağı sayacına ve puana yazılır.
- **Kabul edilen sonuç:** satıcı uyurken verilen tek sipariş ilanlarını dönene kadar gizletebilir. O sırada zaten kimse o satıcıdan alamayacağı için kayıp, satıcının döndüğünde tek işlemle açmasıdır; bildirimde bu bağlantı yer alır. Satıcı uyumadan önce "satıştayım" anahtarını kendisi de kapatabilir.
- Değerlerin hepsi yönetici ayarıdır.

### 24.7 İlanın Güncel Kalması ve Ortak Kapasite

Steam'in açık envanter okuması dakikada 10 istekle yapılandırılmıştır; ölçümde bu hız da sürdürülemedi, yaklaşık 15–18 istekten sonra engel geldi (08 §2.6). Satıcının envanterini okuyan P2P adımları aynı kuyruğu kullanır. Bu yüzden bütün ilanlar sürekli taranmaz; doğruluk, paranın hareketinden önceki adımda sağlanır:

| An | Kontrol | Okunamazsa |
|---|---|---|
| Satışa koyma, yeniden açma | Eşya satıcıda, takas edilebilir, izi kurulabilir. Satıcının en çok 5 dakika önceki okuması kullanılabilir; satın alma ve onay zaten taze okur (öneriyle kaydedildi — ⚠) | İlan yayınlanmaz |
| Satın al | Satıcının envanteri taze okunur; eşya yoksa ilan kalkar, envanter gizliyse satıcının bütün ilanları gizlenir, satıcı envanterini açınca tek işlemle yeniden açar (yeniden okunur); ikisinde de sipariş açılmaz | Satıcının envanteri geçici Steam hatası ya da okuma yoğunluğu yüzünden okunamazsa sipariş yine açılır — sonraki satır korur, para henüz istenmemiştir (yoğunluk hâli öneriyle kaydedildi — ⚠). **Alıcının takas uygunluğu okunamazsa sipariş açılmaz** |
| Satıcı onayı | §24.4 adım 2 | Onay verilmez, ödeme adresi gösterilmez |
| Arka plan | En uzun süredir bakılmamış satıcıdan başlanır; kendi düşük üst sınırı vardır (yönetici ayarı), engel (429) sonrası durur | Atlanır, ilan kalır |

- **Öncelik:** P2P'nin bütün okumaları önce, pazar yerinin teslim doğrulaması ve mutabakatı sonra, ardından satıcı onayı, "Satın al" ve satışa koyma, en sonda arka plan gelir. Pazar yerinin dakikadaki 4 okumasının biri yalnız satıcı onayınındır; satışa koyma, envanter yenileme, teslim taraması ve arka plan birlikte en çok birini kullanır, satın almaya en az ikisi kalır (öneriyle kaydedildi — ⚠; değerler 08 §11.2).
- **İkinci okuma hesabı (proje sahibi kararı, 2026-12-27):** pazar yerinin satıcı envanteri okumaları için sahibin sağladığı ikinci bir Steam hesabı kullanılır. Bugünkü okuma hesabı teslim, mutabakat ve ödeme doğrulamasında kalır, pazar yerinin envanter yükü ona binmez. İkinci hesap çalışmazsa girişsiz okumaya dönülür, para etkilenmez. Kazancı ölçülmedi (08 §11.2); aşağıdaki sayılar girişsiz okumanındır.
- **Yoğunluk:** bir işlemin okumalarına o an yer yoksa kullanıcı bekletilmez, hemen "Şu an yoğunluk var, az sonra yeniden dene" görür. Onayda sipariş açık kalır; süre bu yüzden dolarsa Steam cevap vermemiş gibi kapanır, kimseye kusur yazılmaz (öneriyle kaydedildi — ⚠). Alıcının takas uygunluğu yarıda kalırsa okunan kısım kısa süre saklanır, yeniden deneme kaldığı yerden sürer. **Bugünkü sınırla taşınan yük:** dakikada en çok bir **yeni** alıcının satın alması (satışa koyma ya da teslim taraması yoğunsa iki dakikada bir); satışa koyma ve yeniden açma birlikte saatte yaklaşık 18–60 işlem, işlem başına 100 eşyaya kadar (hesap, ölçüm değil; 08 §11.2). Bir kişinin kısa sürede başlatabileceği okuma da sınırlıdır.
- **Teslim taraması:** pazar yeri siparişleri ayrı sırada taranır; P2P teslimatlarının tarama sıklığı pazar yeri yüzünden düşmez.
- **Alıcının takas uygunluğu:** olumsuz sonuç kısa süre saklanır, aynı hesabın tekrar denemesi Steam'e yeniden sorulmaz. Geçemeyen denemeler §24.6'da sınırlıdır.
- Okuma satıcı başınadır: tek okuma satıcının bütün ilanlarını yeniler.
- Kabul edilen sonuç: site dışında satılmış eşya, biri satın almak isteyene ya da arka plan sırası gelene kadar listede görünür. Para kaybına yol açmaz.

**Ödeme izleme kapasitesi:** TRON ödeme adresleri ortak bir günlük istek kotasıyla izlenir (08 §3.4). Bugünkü sıklıkla ödenmeyen bir pazar yeri siparişi ilk günde yaklaşık 8.160, 30 günlük izleme boyunca toplam yaklaşık 12.700 istek harcar; ücretsiz plan (~100.000 istek/gün) sürekli hâlde günde yaklaşık 8 ödenmemiş siparişle dolar (hesap, ölçüm değil). Bu yüzden:

- **TRON**, pazar yerinde ancak izleme kapasitesi ücretli plan ya da kendi düğümle büyütüldükten sonra açılır. O zamana kadar pazar yeri yalnız Ethereum ile çalışır.
- TRON açıldığında **ödeme bekleyen ve son 24 saatte iptal edilmiş sipariş tavanı** olur (yönetici ayarı); ödenmiş sipariş sayılmaz. Tavan dolunca TRON yeni pazar yeri siparişine kapanır; Ethereum ve P2P sürer.
- **Ethereum'da sipariş tavanı yoktur.** Ödeme taraması bütün adresleri tek sorguda okur (en çok 1.000 adres, 08 §3.7.4), ama bakiye mutabakatı her adresi ayrı okur. Saatlik sıklıkla (T180'den önceki değer) ücretsiz sağlayıcı planı, **deneme yayını aynı sağlayıcı hesabını kullanırken**, hiç ödenmiş sipariş yokken günde yaklaşık 10 ödenmemiş siparişte, hiç ödenmemiş sipariş yokken günde yaklaşık 30 ödenmiş siparişte dolar; deneme yayını ayrı hesaptaysa yaklaşık 14 ve 42 (hesap, ölçüm değil; iki yük toplanır, 08 §11.6'da birlikte hesaplanır). **Proje sahibi kararı (2026-12-27): Ethereum izlemesi ücretsiz planda kalır, bakiye mutabakatı 6 saatte bir çalışır** (iki kanal birlikte). Bu sıklıkta, her 5 ödenmiş siparişe 1 ödenmemiş düşerse, alarm günde yaklaşık 38, kotanın dolması yaklaşık 61 ödenmiş siparişte olur (hesap, 08 §11.6). Gelen ödemenin algılanması değişmez; yalnız bir para farkı en geç yaklaşık 6 saatte görülür. Kota izlenir, %80'ine yaklaşınca yöneticiye alarm gider; ücretli plan **o zaman** sahibe yeniden sorulur. Yeni sıklık ve kota alarmı T180 ile yapıldı. Deneme yayınını ayrı bir ücretsiz hesaba almak ek bir yoldur; sağlayıcı koşulu denetlenmedi, seçilmedi.

**Ödeme kapasitesi:** ödemelerin çıktığı cüzdanın ağ başına 24 saatlik çıkış tavanı (bugün 9.000 USDT, DEPLOY_RUNBOOK §C.3; kural 08 §3.3a ve §3.7.6) ortaktır ve para güvenliği sınırıdır; bu belge onu yükseltmez.

- **Pay:** pazar yerinin satıcı ödemeleri ve aynı cüzdandan çıkan iadeleri tavanın en çok üçte ikisini kullanır (yönetici ayarı). Payı **ya da ortak tavanı** aşacak pazar yeri ödemesi ve bu cüzdandan çıkacak pazar yeri iadesi **bekler**, başarısız sayılmaz. P2P'ye, aynı cüzdandan çıkan P2P iadesi yoksa en az bir en büyük satışlık yer kalır.
- **Bekleme, para siparişin kendi ödeme adresindeyken olur (⚠ PARA):** yer açılmadan ödeme kaydı oluşmaz ve para sıcak cüzdana aktarılmaz. Bu sırada itiraz ve dondurma olağan etkisini gösterir (§7, §10).
- **Göndermeden hemen önce son denetim (⚠ PARA):** ödeme kaydı oluşmuş olsa da dondurma ya da açık itiraz varsa ödeme gitmez; işlem iade edildiyse ödeme iptal olur. **Aynı işlem için hem satıcı ödemesi hem alıcı iadesi gönderilemez.** Yönetici onayı bu denetimi geçersiz kılmaz. Pay ve tavanda yer olup olmadığı gönderim anında yeniden denetlenir; yer yoksa ödeme bekler, başarısız olmaz.
- **Yönetici onayı, para siparişin adresinden çıkmadan önce alınır (⚠ PARA):** elle onay açıkken (§4.5) onay bekleyen pazar yeri ödemesi payda ve tavanda yer tutmaz, arkasındakileri durdurmaz, parası siparişin adresinde kalır. Onaydan sonra sıraya girer. P2P'nin onay yolu değişmez.
- **Hedef adres yaptırım listesindeyse (⚠ güvenlik / uyum):** satıcı ödemesi ve alıcıya giden her iade, göndermeden hemen önce güncel listeyle karşılaştırılır; eşleşirse gitmez, bekler ve yönetici listesinde nedeniyle görünür. Adres listeden çıkarsa kendiliğinden gider. Başka adrese gönderme yolu yoktur. Uzun bekleyen paranın sonu hukuki konudur, açılıştan önce sahibe sorulur (05 §12.13).
- **Sıra:** en eski ödeme önce gider; küçük ödeme, bekleyen büyüğün önüne geçmez. Sıra yalnız o an gönderilebilir ödemeler arasındadır: itirazlı, dondurulmuş, yönetici onayı bekleyen ya da gönderimi başarısız olmuş ödeme arkasındakileri tutmaz; başarısız olanda yöneticiye alarm gider. Bekleyen P2P ödemesi, yönetici onayı bekleyen dahil, önce sayılır; itirazlı, dondurulmuş, yaptırımlı ve gitmediği kesin olup başarısız kalmış olan sayılmaz. Gidip gitmediği belirsiz gönderim, elle çözülene kadar yer tutmaya devam eder ve yöneticiye alarm verir. Sıranın neden beklediğini yönetici görür (öneriyle kaydedildi — ⚠). Satıcıya ödemesinin beklediği ve sırada olduğu, yöneticiye bekleyen toplam bildirilir.
- **Kuyruk büyürse:** bir ağda **ödenmiş ama satıcıya henüz gitmemiş** pazar yeri toplamı, günlük payın (mutabakat günü + 3) katını aşınca o ağ yeni siparişe kapanır (bugünkü değerlerle 60.000 USDT; yönetici ayarı) ve satılabilir ağ olmaktan çıkar (§24.2). Toplam kapanma sınırının %90'ına (54.000 USDT; yönetici ayarı) inince ağ yeniden açılır (öneriyle kaydedildi — ⚠). Ağ kaynaklı gizlenmede (ağ kapandı, sipariş tavanı ya da kuyruk sınırı doldu) satıcıya bildirim gitmez, yalnız ekranda yazar (öneriyle kaydedildi — ⚠). Verilmiş siparişler, onay bekleyenler dahil, ve P2P sürer. Pay bir üst sınırdır, ayrılmış yer değildir: P2P yoğunsa bekleme uzayabilir. **Sınır toplamı sınırlar, geliş hızını sınırlamaz:** sınır 7 mutabakat gününden önce dolarsa son satıcının ek beklemesi uzar. Satışların hepsi bir günde gelirse **en kötü hâlde**: küçük tutarlarda yaklaşık 10 gün, 2.000 USDT'nin biraz üstündeki eşyalarda yaklaşık 15 gün; P2P tavanın üçte birinden fazlasını kullanırsa daha uzun (hesap, ölçüm değil; tek ağ). Ödemeler bölünmediği için büyük tutarlarda günlük payın bir kısmı boş kalır. Küçük tutarlarda ek bekleme yaklaşık 10 − (60.000 ÷ günlük satış) gündür: günde 10.000 USDT satışta yaklaşık 4, 20.000 USDT'de 7; daha yavaş gelişte 3 günü geçmez. Satıcı parasını en kötü hâlde teslimden küçük tutarlarda yaklaşık 17, 2.000 USDT'nin biraz üstünde yaklaşık 22 gün sonra alır (hesap). Sınır dolduğunda onaylanmış ama ödenmemiş ya da onay bekleyen siparişler toplamın üstüne eklenir ve beklemeyi uzatır. Satıcıya satışa koyarken "yoğun günlerde ödemen sırada bekleyebilir" denir. 3 günden uzun bekleyen ödeme için yöneticiye alarm gider.
- **Başarısız ödemenin çıkışı (⚠ PARA):** başarısız olmuş ödemeyi yeniden gönderen iki kişilik onaylı araç vardır (T179; ekranı T215). Yalnız gitmediği **kanıtlanan** ödemede çalışır; kanıt okunamıyor, eksik ya da çelişkiliyse reddeder (öneriyle kaydedildi — ⚠). Gidip gitmediği **belirsiz** gönderim için yöneticiye "gönderilmedi" beyanı aracı **yapılmaz** (proje sahibi kararı, 2026-12-27): ödeme alarm verir, yer tutmaya devam eder ve zincir kanıtına bakılarak elle, veritabanı işiyle çözülür (yordam: DEPLOY_RUNBOOK §S).
- **P2P ödemesi de bekler (proje sahibi kararı, 2026-12-27; ⚠ PARA):** ortak tavan dolduğunda P2P satıcı ödemesi başarısız olmaz, sırada bekler; tavan büyütülmez (ağ başına 24 saatte 9.000 USDT). Deneme hakkı harcanmaz, yer açılınca ödeme kendiliğinden gider; satıcı ödemesinin sırada olduğunu, yönetici bekleyen toplamı görür. P2P'nin önceliği sürer: bekleyen P2P ödemesi pazar yeri ödemelerinden önce gider. P2P'nin kendi içinde de en eski önce gider, küçük ödeme bekleyen büyüğün önüne geçmez (öneriyle kaydedildi — ⚠). Pazar yerinden bir farkı vardır: P2P'de ödeme kaydı toplama bittikten sonra açıldığı için para, beklerken sıcak cüzdandadır; itiraz, dondurma ve iade yine göndermeden hemen önce denetlenir. İmza servisinin tavanı son sınırdır: ödemeyi o reddederse de ödeme başarısız sayılmaz, bekler. Toplama bittikten sonra sıcak cüzdandan çıkan P2P **iadesi** de aynı tavana takılır ve aynı biçimde bekler (öneriyle kaydedildi — ⚠; sahibin kararı yalnız satıcı ödemesini anar). Siparişin ya da işlemin kendi adresinden çıkan iadenin günlük tavanı (§4.6) bu kararın dışındadır, değişmez. Bugün kodda tavan dolunca P2P ödemesi başarısız olur; değişiklik görev T203 ile gelir. Ethereum yakıt tavanı aynı hesapla gözden geçirilir.

**Defter mutabakatı:** günlük mutabakat her ağda izlenen **bütün** adreslere bakar (T180; önceden en eski 98 adrese bakıyordu ve pazar yeri adresleri P2P'nin yeni adreslerini denetimin dışına itebilirdi). Bir ağın bakiyeleri eksiksiz okunamazsa o ağ için o gün sonuç bildirilmez, uyuşmazlık uydurulmaz; yöneticiye "okunamadı" alarmı gider. Mutabakat yalnız okur; ödeme başlatmaz ve durdurmaz.

**İade kapasitesi:** ağ başına günlük iade tavanı (§4.6) ortaktır ve yükseltilmez. **Kendiliğinden** giden pazar yeri iadeleri bunun en çok yarısını kullanır (yönetici ayarı); aşan pazar yeri iadesi §4.6'daki gibi bekler ve yöneticiye gider. Paydan büyük tek iade kendiliğinden gidemez, yönetici kararı ister (bugünkü değerlerle 50 USDT'nin üstü; öneriyle kaydedildi — ⚠). Yöneticinin serbest bıraktığı iade ortak toplama yazılır, bu yüzden aynı gün P2P iadesini de yöneticiye düşürebilir; iade kaybolmaz, bekler.

### 24.8 Yönetim ve Bildirimler

- Yönetici ilanları ve siparişleri arar, bir ilanı gerekçe yazarak kaldırır, incelemedeki ilanı onaylar ya da reddeder. Her işlem denetim kaydına yazılır. Yöneticinin kaldırdığı ilanı satıcı yeniden açamaz; aynı eşyayla koyduğu yeni ilan fiyatı ne olursa olsun incelemeye düşer. İlanı kaldırmak süren siparişi iptal etmez; sipariş için §7'deki yönetici iptali kullanılır. Yüksek hacim yüzünden açılan satıcı incelemesini de sonuçlandırır; sonuç satıcıya bildirilir (§24.4).
- Pazar yeri kapatılınca onay bekleyen siparişler kimseye kusur yazılmadan kapanır; onaylanmış siparişler sürer. Onay bekleyen sipariş de hesap silmede (§19) aktif işlem sayılır; ilanlar hesapla birlikte kalkar.
- Yeni bildirimler — satıcıya: sipariş geldi, onay süresi doluyor, ilanların gizlendi (ağ kaynaklı gizlenmede gitmez, §24.7), ilan süresi bitiyor, ilan incelemede / sonucu, satış incelemesinin sonucu, ödemen sırada bekliyor. Alıcıya: satıcı onayladı — ödeme yapabilirsin, sipariş kapandı — sıradaki teklif. Yöneticiye: incelemeye düşen ilan ya da satıcı, kapasite alarmı.
- Alıcı ve satıcı, siparişin zaman damgalı işlem kaydını görür. Satıcı, ödemelerini (kesinleşmeyi bekleyen, sırada bekleyen, gönderimi hazırlanan, gönderilen) ayrı bir sayfada görür.
- Pazar yeri ekranları ve eylemleri izleme sistemine eklenir (S23); arama metni kaydedilmez.

### 24.9 İlk Sürüm Dışı

Pazarlık (fiyat teklifi), alım emri, açık artırma, sepet (birden çok eşyayı tek ödemeyle alma), kullanıcı yorumu, izsiz eşya satışı, platform bakiyesi, takip listesi ve fiyat alarmı, fiyat geçmişi ve son satışlar, satıcının satış raporları ve CSV dosyası, PDF sipariş özeti.

---

*Skinora — Product Requirements v5.6*
