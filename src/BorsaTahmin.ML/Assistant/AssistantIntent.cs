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

/// <summary>
/// Bir mesajın anlamı: niyet, modelin güveni (0–1) ve metinden çıkarılan bilgiler.
/// </summary>
/// <param name="Symbol">Geçen hisse, ör. "THYAO"; yoksa null.</param>
/// <param name="Range">Geçen grafik aralığı: "1A", "3A", "6A", "1Y" veya "2Y"; yoksa null.</param>
/// <param name="Page">Geçen sayfa: 0 Genel Bakış, 1 Model Karşılaştırma, 2 Veri Kaynakları; yoksa null.</param>
/// <param name="Guess">Niyet <see cref="Intents.Bilinmiyor"/> ise modelin yine de en olası bulduğu niyet ("Şunu mu demek istediniz?").</param>
public sealed record AssistantIntent(
    string Name, float Confidence, string? Symbol = null, string? Range = null, int? Page = null, string? Guess = null);
