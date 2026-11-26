namespace BorsaTahmin.Core.Models;

/// <summary>Bir haber başlığının duygusu.</summary>
public enum Sentiment
{
    Negatif = 0,
    Notr = 1,
    Pozitif = 2,
}

/// <summary>Ertesi işlem günü için yön.</summary>
public enum Direction
{
    Dusus = 0,
    Yukselis = 1,
}

/// <summary>Model A: yalnızca fiyat özellikleri. Model B: fiyat + duygu skoru.</summary>
public static class ModelNames
{
    public const string A = "A";
    public const string B = "B";
}
