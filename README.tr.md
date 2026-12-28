# Dolandırıcılık Uyarı Servisi

[![CI](https://github.com/Oguzhancilesiz/fraud-alert-service/actions/workflows/ci.yml/badge.svg)](https://github.com/Oguzhancilesiz/fraud-alert-service/actions/workflows/ci.yml)
![.NET 10](https://img.shields.io/badge/.NET-10_LTS-512BD4)
![PostgreSQL 17](https://img.shields.io/badge/PostgreSQL-17-4169E1)
[![MIT](https://img.shields.io/badge/license-MIT-green)](LICENSE)

**[English](README.md)**

Bir banka işlemine gerçekleşmeden önce bakan ve gerekçesiyle birlikte **onayla**, **incele** ya da **reddet** cevabı
veren bir servis. Şüpheli işlemler uyarıya dönüşür; bir analist uyarıyı üstlenir, inceler ve sonuçlandırır.

> Portföy projesidir. Bütün veriler sentetiktir: gerçek müşteri, hesap ya da işlem kullanılmadı, hiçbir bankayla ilgisi yoktur.

## Ne yapar?

Genellikle gündüz, ortalama 1.600 TL harcayan bir müşteri, gece 03.12'de yeni bir telefondan, daha önce hiç para
göndermediği bir hesaba 45.000 TL gönderiyor:

```json
{
  "decision": "Decline",
  "score": 80,
  "signals": [
    { "code": "AMOUNT_ANOMALY",  "points": 30, "reason": "Amount is 27.9x the customer's 90-day average." },
    { "code": "NEW_DEVICE",      "points": 20, "reason": "First transaction from this device." },
    { "code": "NEW_BENEFICIARY", "points": 15, "reason": "First transfer to this beneficiary, and the amount is large." },
    { "code": "UNUSUAL_HOUR",    "points": 15, "reason": "Customer is rarely active around 03:00 (0.0% of past activity)." }
  ],
  "modelProbability": 0.77,
  "alertId": "01a2bd49-acfd-72fe-82a8-45a6fc79ef81"
}
```

Bu gerekçelerin hiçbiri tek başına yetmezdi, birlikte yettiler. Verilen her puanın açıklaması var.

| Kural | Neyi arar? | Puan |
|---|---|---|
| `BLOCKLIST` | Engelli cihaz ya da hesap | 100 |
| `IMPOSSIBLE_TRAVEL` | Aradaki sürede gidilemeyecek kadar uzak iki yer | 45 |
| `CARD_TESTING` | Birkaç çok küçük alışverişin ardından büyük bir alışveriş | 45 |
| `STRUCTURING` | Bir sınırın hemen altında tutulan, tekrarlanan transferler | 45 |
| `BENEFICIARY_FAN_IN` | Bir günde çok sayıda müşterinin aynı hesaba para göndermesi (kiralık hesap şüphesi) | 45 |
| `VELOCITY` | Birkaç dakikada çok fazla işlem | 40 |
| `AMOUNT_ANOMALY` | Müşterinin kendi ortalamasının çok üzerinde tutar | 30 |
| `NEW_DEVICE`, `NEW_BENEFICIARY`, `UNUSUAL_HOUR` | Alışkanlık değişiklikleri: yeni cihaz, yeni alıcı, alışılmadık saat | 20, 15, 15 |
| `HIGH_RISK_MERCHANT` | Dolandırıcılığın daha sık görüldüğü iş yeri kategorileri | 10 |
| `MODEL` | İsteğe bağlı makine öğrenmesi sinyali | 25 |

40 puan inceleme, 80 puan ret demektir. Bütün eşikler ayardan değiştirilir ve servis açılırken kontrol edilir.

## Deneyin

Docker yeterlidir. Anahtarlar sizin bilgisayarınızda rastgele üretilir, bu depoda anahtar yoktur.

```bash
./scripts/demo.sh              # her şeyi başlatır, anahtarları yazar; API dokümanı: http://localhost:8080/docs
./scripts/demo.sh --simulate   # ayrıca yaklaşık 5.700 sentetik işlem gönderir (.NET 10 SDK gerekir)
```

Testler (gerçek bir PostgreSQL başlattıkları için Docker gerekir):

```bash
dotnet test
```

## Öne çıkan kararlar

- **Aynı işlem iki kez puanlanmaz.** Aynı numarayla gelen tekrar istek ilk cevabı alır. Aynı numara farklı içerikle
  gelirse `409` döner. Bunu yalnızca uygulama kodu değil, veritabanındaki tekil indeks de korur.
- **Aynı anda gelen ödemeler birbirini görür.** Aynı anda gönderilen on iki ödemenin her biri geçmişi boş görür ve hepsi
  hız sınırından geçerdi. Müşteri başına alınan PostgreSQL kilidi bunu önler, diğer müşterileri bekletmez.
- **Dolandırıcı profili eğitemez.** Yalnızca onaylanan ya da analistin temize çıkardığı işlemler "normal" sayılır.
- **Model karara destek olur, tek başına karar veremez.** Puanı inceleme sınırının altındadır; bunu bozan bir ayarla
  servis açılmaz. Böylece her uyarının arkasında okunabilir bir kural bulunur.
- **Model küçük bir JSON dosyasıdır.** ML.NET ile eğitilmiş lojistik regresyon. Her ağırlık okunabilir, değişikliği pull
  request'te görülür. Bir test, eğitimdeki (bellek) ve canlıdaki (SQL) geçmiş hesabının aynı olduğunu doğrular.
- **Hesap numarası saklanmaz.** Yalnızca anahtarlı özeti (HMAC-SHA256) ve maskeli hali tutulur. Loglarda sadece işlem
  numarası vardır.
- **Denetim kaydı değiştirilemez.** Veritabanı tetikleyicisi güncellemeyi, silmeyi ve tablo boşaltmayı reddeder. İki
  analist aynı uyarıyı üstlenemez.
- **Uyarı kaybolmaz.** Bildirim, uyarıyla aynı veritabanı işleminde kaydedilir (outbox), sonra imzalı webhook olarak
  gönderilir ve başarısız olursa yeniden denenir.

Ayrıntılar (İngilizce): [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md).

## Sentetik veriyle sonuçlar

Modelin daha önce görmediği 167.014 işlem, bunların 767'si dolandırıcılık:

| | Yalnızca kurallar | Kurallar ve model |
|---|---|---|
| İşaretlenen dolandırıcılık işlemleri | %68,1 | %70,1 |
| Gerçekten dolandırıcılık çıkan uyarılar | %79,6 | %79,9 |
| Yanlışlıkla işaretlenen normal işlemler | %0,08 | %0,08 |
| En az bir kez fark edilen saldırılar | 207 / 207 | 207 / 207 |

Bu sayıları dikkatli okuyun: dolandırıcılık senaryolarını da kuralları da aynı kişi yazdı. Yani sonuçlar parçaların
birlikte çalıştığını gösterir, bir bankada ne kadar başarılı olacağını göstermez. Modelin katkısı da bu yüzden az.
Senaryo bazında ayrıntı: [docs/EVALUATION.md](docs/EVALUATION.md).

Docker demosunda, bir bulut makinesinde, istekler tek tek gönderilirken cevap süresi: medyan 4,9 ms, p95 7,7 ms,
p99 9,6 ms. Bu bir yük testi değildir.

## Yapı

```
src/FraudAlert.Domain           Kurallar, puanlama, uyarı akışı. Veritabanı ya da framework bağımlılığı yok.
src/FraudAlert.Infrastructure   PostgreSQL (EF Core), geçmiş sorguları, outbox, hesap özetleme.
src/FraudAlert.Api              HTTP uçları, kimlik doğrulama, girdi kontrolü.
tools/FraudAlert.Simulator      Sentetik banka, model eğitimi, değerlendirme.
tests/                          Birim testleri ve gerçek PostgreSQL üzerinde entegrasyon testleri.
```

## Canlı kullanım için eksikler

- API anahtarı yerine bankanın kimlik sağlayıcısıyla (OIDC) giriş.
- Etiketli banka verisiyle eğitilen, zamanla bozulup bozulmadığı izlenen gerçek bir model.
- TL dışındaki para birimleri.
- Eski işlemler için saklama ve silme süresi, tablonun bölümlenmesi.
- Fatura kurumları gibi, çok kişinin haklı olarak para gönderdiği hesaplar için izin listesi.
- Yük testi.

## Lisans

[MIT](LICENSE)
