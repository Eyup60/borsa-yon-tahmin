# Haber Başlığı Etiketleme Rehberi

> Ortak etiketleme kuralları (NLP-08). Aşama 1 duygu analizi modelinin tutarlı ve gürültüsüz veriyle eğitilmesi için tüm ekip üyeleri aynı kuralları uygular.

## Amaç

Duygu modeli (Aşama 1), elle etiketlenmiş Türkçe haber başlıklarıyla eğitilir. Her üye 150–200 başlık etiketler;
toplam 600–800 başlık hedeflenir. Herkesin **aynı kuralla** etiketlemesi, modelin başarısını doğrudan etkiler.

## Temel soru

> **"Bu başlığı okuyan bir yatırımcı için bu haber, ilgili şirketin ya da Borsa İstanbul'un fiyatı açısından
> iyi mi, kötü mü, yoksa etkisiz mi?"**

## Sınıflar

| Etiket | Ne zaman | Örnek |
|---|---|---|
| **Pozitif (`2`)** | Şirkete ya da piyasaya kazanç getirir: yeni sipariş/anlaşma, ihale kazanma, kâr artışı, temettü, not artışı, kapasite artışı, yatırım | "Şirket yeni uçak siparişini açıkladı" |
| **Negatif (`0`)** | Zarar ya da risk getirir: zarar, maliyet artışı, ceza, dava/soruşturma, grev, üretim durması, not düşüşü, kaza | "Yakıt maliyetleri çeyrekte arttı" |
| **Nötr (`1`)** | Bilgi verir ama yönü yoktur: toplantı tarihi, atama, yönü belli olmayan veri açıklaması, etkinlik, yorum/analiz başlığı | "Genel kurul toplantı tarihi duyuruldu" |

İlk üç örnek, proje gereksinim belgesindeki arayüz örneğidir.

## Kurallar

1. **Yalnızca başlığa bakılır.** Haberin metni okunmaz; sonradan fiyatın ne yaptığına bakılmaz.
   (Aksi halde model geleceği "görmüş" olur.)
2. **Emin değilsen Nötr.** Hem iyi hem kötü yanı olan (karışık) başlıklar da Nötr.
3. **Kişisel görüş yok.** Haberi beğenip beğenmemen değil, şirkete ve piyasaya etkisi önemli.
4. **Soru başlıkları ve yorumlar** ("… ne dedi?", "uzmanlar değerlendirdi") Nötr'dür; başlık bir yön söylemiyorsa yön uydurulmaz.
5. **Yabancı ülke haberleri** Türkiye piyasasına açık bir etkisi yoksa Nötr.
6. **Şirkete özel haber** o şirket açısından, **genel ekonomi haberi** Borsa İstanbul geneli açısından değerlendirilir.

## Ekipçe karar verilen durumlar

| Haber türü | Etiket |
|---|---|
| Faiz indirimi / enflasyonun düşmesi | Pozitif (`2`) |
| Faiz artırımı / enflasyonun yükselmesi | Negatif (`0`) |
| Faizin sabit tutulması, beklentiye paralel veri | Nötr (`1`) |
| Rekabet Kurulu soruşturması, idari para cezası | Negatif (`0`) |
| Zam haberleri (akaryakıt, enerji) | İlgili sektör için Negatif (`0`), genel haberse Nötr (`1`) |

## Çapraz kontrol (NLP-08)

- [`data/labels/ortak-50.csv`](ortak-50.csv) dosyasında veritabanındaki gerçek haberlerden seçilmiş 50 etiketsiz başlık yer alır (etiketsiz olduğu için `train-sentiment` eğitimine katılmaz).
- İki ekip üyesi bu dosyayı kopyalayıp kendi etiketlerini birbirine bakmadan doldurur (ör. `ortak-50-eyup.csv` ve `ortak-50-kadir.csv`).
- Uyum oranı ve Cohen's kappa değeri aşağıdaki komutla ölçülür:

  ```bash
  dotnet run --project src/BorsaTahmin.Trainer -- agreement --a data/labels/ortak-50-eyup.csv --b data/labels/ortak-50-kadir.csv
  ```

- Uyuşmayan başlıklar konuşulur; gerekirse rehberdeki kurallar netleştirilir.

## Dosyalar ve biçim

- Her üye etiketlerini bu klasöre kendi adıyla bir CSV dosyası olarak ekler: `eyup.csv`, `kadir.csv`, …
- Biçim, duygu modelinin eğitim aracının okuduğu biçimdir: ilk satır `Baslik,Etiket`, sonraki her satırda tırnak
  içinde başlık, virgül ve etiket (0 = Negatif, 1 = Nötr, 2 = Pozitif). Başlıkta virgül olabilir; etiket satırın son
  virgülünden sonra gelir.
- Yalnızca başlık metni ve etiket tutulur; haber metni, bağlantı ve kişisel veri tutulmaz.
- Tek dosyayla eğitim:

  ```bash
  dotnet run --project src/BorsaTahmin.Trainer -- train-sentiment --data data/labels/eyup.csv --out models
  ```

- Klasördeki gerçek etiket dosyalarıyla doğrudan eğitim (adında `sentetik` geçen ve etiketsiz şablon dosyalar otomatik atlanır):

  ```bash
  dotnet run --project src/BorsaTahmin.Trainer -- train-sentiment --data data/labels --out models
  ```

- İsteğe bağlı olarak sentetik örnekleri de eğitime katmak için `--include-synthetic` bayrağı kullanılabilir.

### Mevcut dosyalar

| Dosya | Başlık | Pozitif | Negatif | Nötr | Not |
|---|---|---|---|---|---|
| `eyup.csv` | 200 | 46 | 34 | 120 | 10–12 Aralık 2026 finans RSS başlıkları. Ön etiketler rehber kurallarına göre elle gözden geçirildi. |
| `eyup-2.csv` | 600 | 179 | 54 | 367 | 420 şirket odaklı finans haberi + 180 KAP bildirimi; Eyüp tarafından elle etiketlendi. |
| `eyup-3.csv` | 150 | 8 | 39 | 103 | 150 hisse odaklı olumsuz aday başlık (105 KAP); Eyüp tarafından elle etiketlendi. |
| `sentetik-ornekler.csv` | 200 | 75 | 70 | 55 | **Yapay üretilmiş örnek başlıklar, gerçek haber ve el etiketi değildir.** Varsayılan eğitimden hariç tutulur. |
| `kadir.csv` | — | — | — | — | Kadir'in kendi gerçek el etiketleri için ayrılmıştır (eklendiğinde bu tabloya işlenecektir). |

## Dikkat: sınıf dengesizliği

Genel ekonomi başlıklarının çoğu Nötr çıkar (ör. "Ödemeler dengesi verileri açıklandı"). Pozitif ve Negatif örnekler
az kalırsa model bu sınıfları iyi öğrenemez. Gerekirse şirkete özel haberler (KAP, şirket adı geçen başlıklar)
öncelikli etiketlenmeli ya da sınıflar dengelenmelidir.
