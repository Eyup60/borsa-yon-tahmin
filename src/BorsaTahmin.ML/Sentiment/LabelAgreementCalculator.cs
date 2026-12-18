using System.Globalization;
using SentimentEnum = BorsaTahmin.Core.Models.Sentiment;

namespace BorsaTahmin.ML.Sentiment;

public sealed record EtiketAnlasmazlikSatiri(string Baslik, SentimentEnum EtiketA, SentimentEnum EtiketB);

public sealed record EtiketUyumRaporu(
    int OrtakBaslikSayisi,
    int EslesenSayisi,
    double UyumOrani,
    double CohenKappa,
    IReadOnlyList<IReadOnlyList<int>> KarisiklikMatrisi,
    IReadOnlyList<EtiketAnlasmazlikSatiri> Anlasmazliklar);

/// <summary>
/// İki farklı etiketçinin CSV dosyalarındaki ortak haber başlıkları üzerinde uyum oranını ve Cohen's kappa
/// katsayısını hesaplar (NLP-08).
/// </summary>
public static class LabelAgreementCalculator
{
    private static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");

    public static EtiketUyumRaporu HesaplaDosyalardan(string csvYoluA, string csvYoluB)
    {
        if (!File.Exists(csvYoluA))
            throw new FileNotFoundException("Birinci etiket dosyası bulunamadı.", csvYoluA);
        if (!File.Exists(csvYoluB))
            throw new FileNotFoundException("İkinci etiket dosyası bulunamadı.", csvYoluB);

        var etiketlerA = OkuEtiketSozlugu(csvYoluA);
        var etiketlerB = OkuEtiketSozlugu(csvYoluB);
        return Hesapla(etiketlerA, etiketlerB);
    }

    public static EtiketUyumRaporu Hesapla(
        IReadOnlyDictionary<string, SentimentEnum> etiketlerA,
        IReadOnlyDictionary<string, SentimentEnum> etiketlerB)
    {
        var ortaklar = new List<(string Baslik, SentimentEnum A, SentimentEnum B)>();
        foreach (var (baslik, etiketA) in etiketlerA)
        {
            if (etiketlerB.TryGetValue(baslik, out var etiketB))
            {
                ortaklar.Add((baslik, etiketA, etiketB));
            }
        }

        if (ortaklar.Count == 0)
        {
            throw new InvalidOperationException("İki dosyada ortak ve geçerli etiketlenmiş başlık bulunamadı.");
        }

        var matris = new int[3, 3];
        var anlasmazliklar = new List<EtiketAnlasmazlikSatiri>();
        int eslesen = 0;

        foreach (var (baslik, a, b) in ortaklar)
        {
            int ia = (int)a;
            int ib = (int)b;
            matris[ia, ib]++;

            if (a == b)
            {
                eslesen++;
            }
            else
            {
                anlasmazliklar.Add(new EtiketAnlasmazlikSatiri(baslik, a, b));
            }
        }

        double n = ortaklar.Count;
        double po = eslesen / n;

        double pe = 0.0;
        for (int c = 0; c < 3; c++)
        {
            double satirToplam = matris[c, 0] + matris[c, 1] + matris[c, 2];
            double sutunToplam = matris[0, c] + matris[1, c] + matris[2, c];
            pe += (satirToplam / n) * (sutunToplam / n);
        }

        double kappa = Math.Abs(1.0 - pe) < 1e-12
            ? (Math.Abs(po - 1.0) < 1e-12 ? 1.0 : 0.0)
            : (po - pe) / (1.0 - pe);

        var matrisListe = Enumerable.Range(0, 3)
            .Select(r => (IReadOnlyList<int>)Enumerable.Range(0, 3).Select(c => matris[r, c]).ToList())
            .ToList();

        return new EtiketUyumRaporu(
            OrtakBaslikSayisi: ortaklar.Count,
            EslesenSayisi: eslesen,
            UyumOrani: Math.Round(po, 6),
            CohenKappa: Math.Round(kappa, 6),
            KarisiklikMatrisi: matrisListe,
            Anlasmazliklar: anlasmazliklar);
    }

    internal static Dictionary<string, SentimentEnum> OkuEtiketSozlugu(string csvYolu)
    {
        var sozluk = new Dictionary<string, SentimentEnum>(StringComparer.OrdinalIgnoreCase);
        foreach (var satir in File.ReadLines(csvYolu).Skip(1))
        {
            if (string.IsNullOrWhiteSpace(satir))
            {
                continue;
            }

            int sonVirgul = satir.LastIndexOf(',');
            if (sonVirgul <= 0)
            {
                continue;
            }

            var baslik = NormalizeHeadline(satir[..sonVirgul]);
            var etiketStr = satir[(sonVirgul + 1)..].Trim().Trim('"').ToLower(Turkish);

            SentimentEnum? etiket = etiketStr switch
            {
                "0" or "negatif" or "negative" => SentimentEnum.Negatif,
                "1" or "notr" or "nötr" or "neutral" => SentimentEnum.Notr,
                "2" or "pozitif" or "positive" => SentimentEnum.Pozitif,
                _ => null
            };

            if (etiket.HasValue && !string.IsNullOrWhiteSpace(baslik))
            {
                sozluk[baslik] = etiket.Value;
            }
        }

        return sozluk;
    }

    private static string NormalizeHeadline(string raw) =>
        raw.Trim().Trim('"').Replace("\"\"", "\"", StringComparison.Ordinal).Trim();
}
