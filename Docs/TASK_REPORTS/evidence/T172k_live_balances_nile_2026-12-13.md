# T172k — gerçek uç kanıtı: `POST /api/wallet/balances` Nile'da (2026-12-13)

**Ne:** T172k'li blockchain servisinin kendi isteği gerçek TronGrid Nile ucuna gitti; S18 depozitinin (aktive olmamış) USDT bakiyesi doğru döndü. Yalnız okuma: servis imza anahtarı ve HD tohumu olmadan açıldı (imza / gönderim mümkün değildi), hiçbir işlem imzalanmadı ya da yayınlanmadı.

## Ortam

- Zaman: 2026-12-13T16:38:55Z
- Kod: dal `task/T172k-tron-bakiye`, commit `d891786d` (blockchain servisinin kaynak kodu bu commit'ten sonra değişmedi; sonra yalnız servis testi, backend parça boyu ve belgeler), `npm run build` → `node dist/index.js`
- Yerel servis (geliştirme PC'si), `NODE_ENV=development`, `PORT=5199`, `TRON_NETWORK=nile` (TronGrid `https://nile.trongrid.io`), `TRON_USDT_CONTRACT=TXYZopYRdj2D9XRtbG411XZZ3kM5VkAeBf`, USDC tanımsız (izinli token: yalnız USDT)
- TronGrid anahtarı **yok** (anahtarsız; 429 alınmadı). İç anahtar ve webhook sırrı yalnız bu koşu için üretilmiş geçici değerler (proje sırrı okunmadı, değerler yazılmadı). `BACKEND_URL` erişilemez bir adrese verildi.
- Servis koşudan sonra durduruldu.

## İstek

```
POST http://127.0.0.1:5199/api/wallet/balances
Content-Type: application/json
X-Internal-Key: <geçici değer>

{"addresses":["TKqTu5vNAWHZQpHcn6E3fj3ipPJ5CpRYKd","TWrbG7F38xPMty4jRhgnBxrfAPtS84KmHK"]}
```

`TKqTu5…RYKd` = S18 depoziti (hiç TRX almamış); `TWrbG7…KmHK` = S18 ödemesini gönderen, aktive Nile adresi (karşılaştırma için).

## Cevap

```
HTTP 200 (1,18 sn)
{"blockNumber":73543650,"balances":[
  {"address":"TKqTu5vNAWHZQpHcn6E3fj3ipPJ5CpRYKd","tokens":{"TRX":"0","USDT":"51770000"}},
  {"address":"TWrbG7F38xPMty4jRhgnBxrfAPtS84KmHK","tokens":{"TRX":"143101300","USDT":"889830000"}}]}
```

- S18 depoziti: **USDT 51770000** (= 51,77 USDT; deneme yayını defterinin beklediği tutar), TRX 0. T172k öncesi aynı adres 0 dönüyordu (yönetici ölçümü: `expected=51.770000 actual=0`).
- Aktive adres: TronGrid hesap listesinden okundu, değer kontratın `balanceOf`'u ile aynı (ayrıca ölçüldü: 889830000).

Servis metrikleri (`/metrics`, istekten sonra): `accounts.get` ok 2, `wallet.triggerconstantcontract.balanceof` ok 1 — kontrat okuması yalnız aktive olmamış adres için yapıldı.

## Önceden yapılan doğrudan ölçümler (aynı gün, curl ve salt okur betik)

| İstek | Cevap |
|---|---|
| `GET /v1/accounts/TKqTu5…RYKd` | `{"data":[],"success":true,"meta":{…,"page_size":1}}` (0,78–0,83 sn) |
| `POST /wallet/getaccount` (aynı adres) | `{}` — hesap yok |
| `triggerconstantcontract` `balanceOf`, `owner_address` = adres | `result.result: true`, `constant_result[0]` = …`0315f290` = 51770000, `energy_used` 935 (0,71 sn) |
| aynı, `owner_address` = kontrat | aynı sonuç |
| aynı, `owner_address` yok | `OTHER_ERROR … owner_address isn't set.` |
| `contract_address` kontrat değil | `CONTRACT_VALIDATE_ERROR Smart contract is not exist.` |
| `GET /v1/accounts/<geçersiz adres>` | HTTP 400 `A valid account address is required.` |
| `GET /v1/accounts/TWrbG7…KmHK` (aktive) | `success: true`, `balance` 143101300, trc20 `TXYZ…`: `889830000` |
