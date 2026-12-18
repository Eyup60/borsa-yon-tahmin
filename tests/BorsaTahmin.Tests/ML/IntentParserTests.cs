using BorsaTahmin.ML.Assistant;
using BorsaTahmin.Tests.UI;

namespace BorsaTahmin.Tests.ML;

/// <summary>
/// Asistanın mesajı anlaması. Cümlelerin çoğu intents.json'da birebir yok; model benzerlerinden genelleyebilmeli.
/// Model bir kez eğitilir ve testler arasında paylaşılır (TestServices.Parser).
/// </summary>
public sealed class IntentParserTests
{
    [Theory]
    [InlineData("ASELS'i göster", Intents.HisseGoster, "ASELS", null)]
    [InlineData("Aselsan grafiğini açar mısın?", Intents.HisseGoster, "ASELS", null)]
    [InlineData("thy goster", Intents.HisseGoster, "THYAO", null)]
    [InlineData("Garanti'ye geç", Intents.HisseGoster, "GARAN", null)]
    [InlineData("Grafiği 1 yıla al", Intents.AralikDegistir, null, "1Y")]
    [InlineData("son üç ayı göster", Intents.AralikDegistir, null, "3A")]
    [InlineData("THYAO'nun 6 aylık grafiği", Intents.AralikDegistir, "THYAO", "6A")]
    [InlineData("Garanti'nin son kapanışı ne?", Intents.FiyatSor, "GARAN", null)]
    [InlineData("THYAO kaç TL?", Intents.FiyatSor, "THYAO", null)]
    [InlineData("endeks bugün ne kadar", Intents.FiyatSor, "XU100", null)]
    [InlineData("Yarın ASELS yükselir mi?", Intents.TahminSor, "ASELS", null)]
    [InlineData("modelin THY için tahmini nedir", Intents.TahminSor, "THYAO", null)]
    [InlineData("THYAO alayım mı?", Intents.TavsiyeIste, "THYAO", null)]
    [InlineData("hangi hisseyi alsam", Intents.TavsiyeIste, null, null)]
    [InlineData("merhaba", Intents.Selamlama, null, null)]
    [InlineData("çok teşekkür ederim", Intents.Tesekkur, null, null)]
    [InlineData("neler yapabiliyorsun", Intents.Yardim, null, null)]
    [InlineData("mum grafiği nasıl okunur", Intents.GrafikNasilOkunur, null, null)]
    [InlineData("bu uygulama ne işe yarıyor", Intents.UygulamaNedir, null, null)]
    [InlineData("verileri güncelle", Intents.VeriGuncelle, null, null)]
    public void NiyetVeBilgilerBulunur(string text, string intent, string? symbol, string? range)
    {
        var result = TestServices.Parser.Parse(text);

        Assert.Equal(intent, result.Name);
        Assert.Equal(symbol, result.Symbol);
        Assert.Equal(range, result.Range);
    }

    /// <summary>
    /// Kavram, yöntem ve veri soruları. Bu cümleler eğitim örneklerinde ve ayar yaparken kullanılan denemelerde yok;
    /// modelin hiç görmediği soruları ne kadar anladığını ölçer.
    /// </summary>
    [Theory]
    [InlineData("sen bir yapay zeka programı mısın", Intents.AsistanKimlik)]
    [InlineData("seni hangi ekip yaptı", Intents.AsistanKimlik)]
    [InlineData("pay senedi ne anlama gelir", Intents.HisseNedir)]
    [InlineData("Aselsan kodu neyi ifade ediyor", Intents.HisseNedir)]
    [InlineData("kapanış ile açılış arasındaki fark nedir", Intents.AcilisKapanis)]
    [InlineData("yüzde değişim nasıl bulunuyor", Intents.AcilisKapanis)]
    [InlineData("RSI değeri neyi gösterir", Intents.GostergeNedir)]
    [InlineData("50 günlük hareketli ortalama ne demek", Intents.GostergeNedir)]
    [InlineData("duygu skoru nasıl hesaplanıyor", Intents.DuyguSkoru)]
    [InlineData("olumsuz haber skoru düşürür mü", Intents.DuyguSkoru)]
    [InlineData("model A ve model B arasında ne fark var", Intents.ModelFarki)]
    [InlineData("tahminler yüzde kaç doğru çıkıyor", Intents.BasariOrani)]
    [InlineData("modellerin başarı oranı nedir", Intents.BasariOrani)]
    [InlineData("haberleri hangi kaynaklardan topluyorsunuz", Intents.VeriKaynaklari)]
    [InlineData("kap bildirimleri ne demek", Intents.KapNedir)]
    [InlineData("borsa hangi saatlerde açık", Intents.SeansSaatleri)]
    [InlineData("pazar günleri işlem var mı", Intents.SeansSaatleri)]
    [InlineData("girdiğim mesajlar kaydediliyor mu", Intents.Gizlilik)]
    [InlineData("bağlantım koparsa uygulama çalışır mı", Intents.Cevrimdisi)]
    [InlineData("çıkan bildirimleri nasıl kapatırım", Intents.UyariNedir)]
    [InlineData("grafiği nasıl büyütebilirim", Intents.GrafikKullanim)]
    [InlineData("GARAN son 6 ayda yüzde kaç değişti", Intents.DonemDegisim)]
    [InlineData("THYAO'nun bu yılki getirisi ne", Intents.DonemDegisim)]
    [InlineData("Akbank'ın son 1 yıldaki en yüksek fiyatı", Intents.EnYuksekDusuk)]
    [InlineData("ASELS en düşük kaça indi", Intents.EnYuksekDusuk)]
    [InlineData("bugün hangi hisseler en çok arttı", Intents.EnCokYukselen)]
    [InlineData("bugün en çok gerileyen hisse hangisi", Intents.EnCokDusen)]
    [InlineData("Garanti'nin bugünkü işlem hacmi ne kadar", Intents.HacimSor)]
    [InlineData("bu program ne yapıyor", Intents.UygulamaNedir)]
    [InlineData("yeşil mumlar neyi gösteriyor", Intents.GrafikNasilOkunur)]
    public void YeniKonularTanınır(string text, string intent)
    {
        // Model eşiğin altında kalsa da en iyi tahmini doğruysa asistan cevabı çekinceyle verir; o da doğru sayılır.
        var result = TestServices.Parser.Parse(text);
        Assert.True(
            result.Name == intent || (result.Name == Intents.Bilinmiyor && result.Guess == intent && result.Confidence >= 0.2f),
            $"{text} → {result.Name} (tahmin {result.Guess}, güven {result.Confidence:0.00})");
    }

    [Theory]
    [InlineData("model karşılaştırma sayfasını aç", 1)]
    [InlineData("veri kaynaklarına git", 2)]
    [InlineData("genel bakışa dön", 0)]
    [InlineData("profil sayfasını aç", 3)]
    [InlineData("portföyü aç", 4)]
    [InlineData("varlıklarımı aç", 5)]
    [InlineData("hesaplamalar sayfasını aç", 6)]
    [InlineData("formülleri göster", 6)]
    public void SayfaBulunur(string text, int page)
    {
        var result = TestServices.Parser.Parse(text);

        Assert.Equal(Intents.SayfaAc, result.Name);
        Assert.Equal(page, result.Page);
    }

    [Theory]
    [InlineData("potansiyelin ne?", Intents.Yardim, null)]
    [InlineData("10 THYAO al", AssistantActions.VarlikAl, "THYAO")]
    [InlineData("5 gr altın al", AssistantActions.VarlikAl, "XAU_GR")]
    [InlineData("0,05 BTC sat", AssistantActions.VarlikSat, "BTC")]
    [InlineData("tüm ALTIN.S1 sat", AssistantActions.VarlikSat, "ALTIN.S1")]
    [InlineData("altın alayım mı?", Intents.TavsiyeIste, null)]
    [InlineData("portföy özetim", AssistantActions.PortfoyOzet, null)]
    [InlineData("gram altın kaç TL?", AssistantActions.VarlikFiyatSor, "XAU_GR")]
    [InlineData("dolar kaç TL?", AssistantActions.VarlikFiyatSor, "USD")]
    [InlineData("100000 TL %45 32 gün mevduat hesapla", AssistantActions.MevduatHesapla, null)]
    [InlineData("50000 TL BES hesapla", AssistantActions.BesHesapla, null)]
    [InlineData("duygu eksenini kapat", AssistantActions.DuyguEkseniAyarla, null)]
    [InlineData("para birimini USD yap", AssistantActions.ParaBirimiDegistir, null)]
    [InlineData("api keylerin görevi ne?", AssistantActions.ApiBilgi, null)]
    public void TumUygulamaKomutlariTaninir(string text, string expectedIntent, string? expectedSymbol)
    {
        var result = TestServices.Parser.Parse(text);

        Assert.Equal(expectedIntent, result.Name);
        if (expectedSymbol is not null)
        {
            Assert.Equal(expectedSymbol, result.Symbol);
        }
    }

    [Theory]
    [InlineData("qwzx plmk vbnt")]
    [InlineData("")]
    public void AnlamsizMesajBilinmiyorSayilir(string text) =>
        Assert.Equal(Intents.Bilinmiyor, TestServices.Parser.Parse(text).Name);

    [Theory]
    [InlineData("hava bugün çok güzel")]
    [InlineData("bugün maç var mı")]
    [InlineData("bana bir fıkra anlatır mısın")]
    [InlineData("asistan kapat")]
    [InlineData("akşam yemeğinde ne pişirsem")]
    [InlineData("yarın yağmur yağacak mı")] // "yarın … mı" kalıbı tahmin sorusu sanılmamalı
    public void IlgisizMesajKomutSanilmaz(string text) =>
        Assert.Contains(TestServices.Parser.Parse(text).Name, new[] { Intents.KonuDisi, Intents.Bilinmiyor });

    [Theory]
    [InlineData(1, "1A")]
    [InlineData(2, "3A")]
    [InlineData(6, "6A")]
    [InlineData(12, "1Y")]
    [InlineData(18, "2Y")]
    [InlineData(60, "2Y")]
    public void SureEnYakinAraligaCevrilir(int months, string range) => Assert.Equal(range, IntentParser.ToRange(months));

    [Fact]
    public void TurkceKarakterlerVeKesmeIsaretiSadelesir()
    {
        Assert.Equal("thyaoyu goster istanbul", IntentParser.Normalize("THYAO'yu GÖSTER, İstanbul!"));
        // Konuşma tanımanın yazdığı Türkçe dışı harfler
        Assert.Equal("grafi byr i lag", IntentParser.Normalize("Grafi býr í lag."));
    }

    /// <summary>Konuşma tanıma özel adları bazen bir harf hatalı yazar; asistan yine anlamalı.</summary>
    [Theory]
    [InlineData("Akban kaç lira?", Intents.FiyatSor, "AKBNK")]
    [InlineData("Asalsan'ı göster", Intents.HisseGoster, "ASELS")]
    [InlineData("Garandinin son kapanışı ne", Intents.FiyatSor, "GARAN")]
    public void TekHarfHataliHisseAdiTanınır(string text, string intent, string symbol)
    {
        var result = TestServices.Parser.Parse(text);

        Assert.Equal(intent, result.Name);
        Assert.Equal(symbol, result.Symbol);
    }

    [Theory]
    [InlineData("bugün hava nasıl")]
    [InlineData("akşam ne yapsak")]
    [InlineData("garip bir gün")]
    public void YakinEslesmeIlgisizKelimeyiHisseSanmaz(string text) =>
        Assert.Null(TestServices.Parser.Parse(text).Symbol);

    [Theory]
    [InlineData("akbank", "akbank", 0)]
    [InlineData("akban", "akbank", 1)]
    [InlineData("asalsan", "aselsan", 1)]
    [InlineData("garip", "garanti", 4)]
    public void HarfFarkiHesaplanir(string a, string b, int distance) => Assert.Equal(distance, IntentParser.EditDistance(a, b));
}
