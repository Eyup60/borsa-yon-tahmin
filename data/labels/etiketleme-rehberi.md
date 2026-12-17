# Haber Başlığı Etiketleme Rehberi — TASLAK

> Bu bir **öneridir**. Ortak rehber Kadir Efe'nin görevidir (NLP-08); ekip onaylamadan kesinleşmiş sayılmaz.

## Amaç

Duygu modeli (Aşama 1), elle etiketlenmiş Türkçe haber başlıklarıyla eğitilir. Her üye 150–200 başlık etiketler;
toplam 600–800 başlık hedeflenir. Herkesin **aynı kuralla** etiketlemesi, modelin başarısını doğrudan etkiler.

## Temel soru

> **"Bu başlığı okuyan bir yatırımcı için bu haber, ilgili şirketin ya da Borsa İstanbul'un fiyatı açısından
> iyi mi, kötü mü, yoksa etkisiz mi?"**

## Sınıflar

| Etiket | Ne zaman | Örnek |
|---|---|---|
| **Pozitif** | Şirkete ya da piyasaya kazanç getirir: yeni sipariş/anlaşma, ihale kazanma, kâr artışı, temettü, not artışı, kapasite artışı, yatırım | "Şirket yeni uçak siparişini açıkladı" |
| **Negatif** | Zarar ya da risk getirir: zarar, maliyet artışı, ceza, dava/soruşturma, grev, üretim durması, not düşüşü, kaza | "Yakıt maliyetleri çeyrekte arttı" |
| **Nötr** | Bilgi verir ama yönü yoktur: toplantı tarihi, atama, yönü belli olmayan veri açıklaması, etkinlik, yorum/analiz başlığı | "Genel kurul toplantı tarihi duyuruldu" |

İlk üç örnek, proje gereksinim belgesindeki arayüz örneğidir.

## Kurallar

1. **Yalnızca başlığa bakılır.** Haberin metni okunmaz; sonradan fiyatın ne yaptığına bakılmaz.
   (Aksi halde model geleceği "görmüş" olur.)
2. **Emin değilsen Nötr.** Hem iyi hem kötü yanı olan (karışık) başlıklar da Nötr.
3. **Kişisel görüş yok.** Haberi beğenip beğenmemen değil, şirkete ve piyasaya etkisi önemli.
4. **Soru başlıkları ve yorumlar** ("… ne dedi?", "uzmanlar değerlendirdi") Nötr'dür; başlık bir yön söylemiyorsa yön uydurulmaz.
5. **Yabancı ülke haberleri** Türkiye piyasasına açık bir etkisi yoksa Nötr.
6. **Şirkete özel haber** o şirket açısından, **genel ekonomi haberi** Borsa İstanbul geneli açısından değerlendirilir.

## Ekipçe karar verilmesi gerekenler (öneri)

Bu başlıklar tartışmalıdır; rehberde tek bir kurala bağlanmalıdır:

| Haber türü | Önerilen etiket |
|---|---|
| Faiz indirimi / enflasyonun düşmesi | Pozitif |
| Faiz artırımı / enflasyonun yükselmesi | Negatif |
| Faizin sabit tutulması, beklentiye paralel veri | Nötr |
| Rekabet Kurulu soruşturması, idari para cezası | Negatif |
| Zam haberleri (akaryakıt, enerji) | İlgili sektör için Negatif, genel haberse Nötr |

## Çapraz kontrol (NLP-08)

- Yaklaşık 50 başlık **iki kişi tarafından ayrı ayrı** etiketlenir (birbirinin etiketine bakmadan).
- İki kişinin aynı etiketi verdiği başlıkların oranı (uyum oranı) ve tercihen Cohen's kappa raporlanır.
- Uyuşmayan başlıklar konuşulur; gerekirse rehberdeki kurallar netleştirilir.

## Dosyalar ve biçim

- Her üye etiketlerini bu klasöre kendi adıyla bir CSV dosyası olarak ekler: `eyup.csv`, `kadir.csv`, …
- Biçim, duygu modelinin eğitim aracının okuduğu biçimdir: ilk satır `Baslik,Etiket`, sonraki her satırda tırnak
  içinde başlık, virgül ve etiket (0 = Negatif, 1 = Nötr, 2 = Pozitif). Başlıkta virgül olabilir; etiket satırın son
  virgülünden sonra gelir.
- Yalnızca başlık metni ve etiket tutulur; haber metni, bağlantı ve kişisel veri tutulmaz.
- Tek dosyayla eğitim:

  ```bash
  dotnet run --project src/BorsaTahmin.Trainer -- train-sentiment --data data/labels/eyup.csv
  ```

- Bütün dosyalarla eğitim (başlık satırı bir kez alınır):

  ```bash
  (head -n 1 data/labels/eyup.csv; tail -q -n +2 data/labels/*.csv) > /tmp/etiketler.csv
  dotnet run --project src/BorsaTahmin.Trainer -- train-sentiment --data /tmp/etiketler.csv
  ```

### Mevcut dosyalar

| Dosya | Başlık | Pozitif | Negatif | Nötr | Not |
|---|---|---|---|---|---|
| `eyup.csv` | 200 | 49 | 38 | 113 | 10–12 Aralık 2026 finans RSS başlıkları. Yapay zekâ yardımıyla ön etiketlendi; elle gözden geçirilecek. |

## Dikkat: sınıf dengesizliği

Genel ekonomi başlıklarının çoğu Nötr çıkar (ör. "Ödemeler dengesi verileri açıklandı"). Pozitif ve Negatif örnekler
az kalırsa model bu sınıfları iyi öğrenemez. Gerekirse şirkete özel haberler (KAP, şirket adı geçen başlıklar)
öncelikli etiketlenmeli ya da sınıflar dengelenmelidir.
