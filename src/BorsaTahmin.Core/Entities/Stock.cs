namespace BorsaTahmin.Core.Entities;

/// <summary>Takip edilen hisse ya da endeks (Stock tablosu).</summary>
public sealed class Stock
{
    /// <summary>BIST kodu, ör. THYAO veya XU100.</summary>
    public required string Symbol { get; set; }

    public required string Name { get; set; }

    public bool IsIndex { get; set; }

    /// <summary>Haber eşleştirmede kullanılan alternatif adlar, ';' ile ayrılmış (VR-06).</summary>
    public string Aliases { get; set; } = "";
}
