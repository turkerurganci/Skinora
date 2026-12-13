# Playbook geri akış listesi — Skinora

Skinora, `project-playbook`'tan türemedi; playbook Skinora'nın yönteminden çıkarıldı. Bu yüzden playbook'tan türeyen
projelerdeki `Docs/PLAYBOOK_FEEDBACK.md` (playbook 00 §K.1) Skinora'da kendiliğinden yoktu. Bu dosya o listenin
Skinora karşılığıdır (proje sahibi kararı, 2026-12-13).

**Ne girer:** Skinora işinde proje sahibinin kararıyla değişen ve playbook'a (`project-playbook` ve/veya
`project-playbook-light`) ileride girmesi gereken süreç kuralı. Kural Skinora'nın kendi dosyasında, sahibin genel
kurallarında ya da bir hook'ta değişmiş olabilir. Skinora'ya özgü kurallar (ödeme ağı, Steam, deneme yayını) girmez.
Şirket projelerinin kuralları girmez.

**Ne zaman:** kural değiştiği turda, aynı PR'da ya da bir sonraki belge PR'ında.

**Biçim:** `<no>. <kural, tek paragraf> (kaynak, tarih, sahip kararı) — hedef: tam / Light / ikisi — bekliyor`.
Playbook'a aktarılınca satırın sonu `aktarıldı (<playbook sürümü>, <PR>)` olur. Aktarma kararı proje sahibinindir;
iki playbook arasındaki eşitleme kaydına da yazılır.

## Adaylar

1. **FAIL sonrası yeniden doğrulamanın kapsamı.** İlk yeniden doğrulama turu görevin tamamına bakar. O tam tur
   düzeltilen yerin dışında bulgu çıkarmadıysa sonraki turlar dar olabilir: düzeltmenin diff'i tam ölçülür,
   değişmemesi gereken para kuralları ve yönlendirme betikle eski hâliyle karşılaştırılır. Bugün iki playbook da
   "yeniden doğrulama her zaman tam kapsam, daraltmak yasak" diyor (tam: 12 §8 ve §11, validate skill'i; Light:
   00 §E.3, phase-check). Kaynak: T172j, 2026-12-13. Tur 2 düzeltilen yerin dışında da 2 sorun buldu, yani tam tur
   işe yaradı. Tur 3'ün bütün bulguları düzeltilen kuraldaydı; gerisini yeniden ölçmek boşa gitti. Sahip kararı:
   "Evet, böyle değiştir" (sahibin genel kuralı ve hook güncellendi). — hedef: ikisi (Light'ta en çok 3 tur
   sınırıyla birlikte değerlendirilir) — bekliyor
