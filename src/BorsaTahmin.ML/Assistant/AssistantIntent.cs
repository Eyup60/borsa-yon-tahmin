namespace BorsaTahmin.ML.Assistant;

/// <summary>Asistanın tanıdığı niyetler; adlar intents.json'daki başlıklarla aynıdır.</summary>
public static class Intents
{
    public const string Selamlama = nameof(Selamlama);
    public const string Tesekkur = nameof(Tesekkur);
    public const string Yardim = nameof(Yardim);
    public const string HisseGoster = nameof(HisseGoster);
    public const string AralikDegistir = nameof(AralikDegistir);
    public const string FiyatSor = nameof(FiyatSor);
    public const string SayfaAc = nameof(SayfaAc);
    public const string VeriGuncelle = nameof(VeriGuncelle);
    public const string TahminSor = nameof(TahminSor);
    public const string TavsiyeIste = nameof(TavsiyeIste);
    public const string UygulamaNedir = nameof(UygulamaNedir);
    public const string GrafikNasilOkunur = nameof(GrafikNasilOkunur);

    // Kavramlar, yöntem ve uygulama kullanımı (hazır cevaplı)
    public const string AsistanKimlik = nameof(AsistanKimlik);
    public const string HisseNedir = nameof(HisseNedir);
    public const string AcilisKapanis = nameof(AcilisKapanis);
    public const string GostergeNedir = nameof(GostergeNedir);
    public const string DuyguSkoru = nameof(DuyguSkoru);
    public const string ModelFarki = nameof(ModelFarki);
    public const string VeriKaynaklari = nameof(VeriKaynaklari);
    public const string KapNedir = nameof(KapNedir);
    public const string SeansSaatleri = nameof(SeansSaatleri);
    public const string Gizlilik = nameof(Gizlilik);
    public const string Cevrimdisi = nameof(Cevrimdisi);
    public const string UyariNedir = nameof(UyariNedir);
    public const string GrafikKullanim = nameof(GrafikKullanim);

    // Veriden hesaplanan cevaplar
    public const string BasariOrani = nameof(BasariOrani);
    public const string DonemDegisim = nameof(DonemDegisim);
    public const string EnYuksekDusuk = nameof(EnYuksekDusuk);
    public const string EnCokYukselen = nameof(EnCokYukselen);
    public const string EnCokDusen = nameof(EnCokDusen);
    public const string HacimSor = nameof(HacimSor);

    /// <summary>Uygulamayla ilgisiz sorular (hava durumu, maç…).</summary>
    public const string KonuDisi = nameof(KonuDisi);

    /// <summary>Model emin değilse.</summary>
    public const string Bilinmiyor = nameof(Bilinmiyor);
}

/// <summary>Tüm uygulamayı yöneten deterministik asistan komutları (ML niyet sınıfı sayısını bölmeden ayrıştırılır).</summary>
public static class AssistantActions
{
    public const string VarlikAl = nameof(VarlikAl);
    public const string VarlikSat = nameof(VarlikSat);
    public const string PortfoyOzet = nameof(PortfoyOzet);
    public const string SonIslemler = nameof(SonIslemler);
    public const string Kartlarim = nameof(Kartlarim);
    public const string PortfoySifirla = nameof(PortfoySifirla);
    public const string PortfoySifirlaOnay = nameof(PortfoySifirlaOnay);
    public const string VarlikFiyatSor = nameof(VarlikFiyatSor);
    public const string KurVeFiyatGuncelle = nameof(KurVeFiyatGuncelle);
    public const string VeriGuncelleIptal = nameof(VeriGuncelleIptal);
    public const string VarlikKategoriAc = nameof(VarlikKategoriAc);
    public const string ParaBirimiDegistir = nameof(ParaBirimiDegistir);
    public const string MevduatHesapla = nameof(MevduatHesapla);
    public const string BesHesapla = nameof(BesHesapla);
    public const string BorcListele = nameof(BorcListele);
    public const string BorcEkle = nameof(BorcEkle);
    public const string TaksitOde = nameof(TaksitOde);
    public const string CuzdanOlustur = nameof(CuzdanOlustur);
    public const string HaberOzet = nameof(HaberOzet);
    public const string DuyguEkseniAyarla = nameof(DuyguEkseniAyarla);
    public const string ApiBilgi = nameof(ApiBilgi);
    public const string ProfilBilgi = nameof(ProfilBilgi);
    public const string CikisIstek = nameof(CikisIstek);
    public const string CikisOnay = nameof(CikisOnay);
}

/// <summary>
/// Bir mesajın anlamı: niyet, modelin güveni (0–1) ve metinden çıkarılan bilgiler.
/// </summary>
/// <param name="Symbol">Geçen hisse veya varlık sembolü, ör. "THYAO", "XAU_GR", "USD", "BTC"; yoksa null.</param>
/// <param name="Range">Geçen grafik aralığı: "1A", "3A", "6A", "1Y" veya "2Y"; yoksa null.</param>
/// <param name="Page">Geçen sayfa: 0 Genel Bakış, 1 Model Karşılaştırma, 2 Veri Kaynakları, 3 Profil, 4 Portföy, 5 Varlıklarım; yoksa null.</param>
/// <param name="Guess">Niyet <see cref="Intents.Bilinmiyor"/> ise modelin yine de en olası bulduğu niyet ("Şunu mu demek istediniz?").</param>
/// <param name="Quantity">Alım/satım veya hesaplama için çıkarılan miktar/tutar.</param>
/// <param name="Price">Alım/satım için varsa belirtilen birim fiyat (TL).</param>
/// <param name="AssetCategory">Açılması istenen Varlıklarım kategori anahtarı (ör. "Gold", "Crypto", "Liabilities").</param>
/// <param name="Argument">Ek parametre (ör. hesaplayıcı verileri, para birimi, cüzdan adı, eksen durumu).</param>
/// <param name="IsAllQuantity">"tümünü / hepsini sat" gibi tam miktar seçimi.</param>
public sealed record AssistantIntent(
    string Name,
    float Confidence,
    string? Symbol = null,
    string? Range = null,
    int? Page = null,
    string? Guess = null,
    decimal? Quantity = null,
    decimal? Price = null,
    string? AssetCategory = null,
    string? Argument = null,
    bool IsAllQuantity = false);
