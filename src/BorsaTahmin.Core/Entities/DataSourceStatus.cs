namespace BorsaTahmin.Core.Entities;

/// <summary>Bir veri kaynağının son durumu; "Veri Kaynakları" sekmesinde gösterilir (VR-10, UI-08).</summary>
public sealed class DataSourceStatus
{
    public required string Source { get; set; }

    public DateTime? LastSuccessAt { get; set; }

    public string? LastError { get; set; }

    public int RecordCount { get; set; }
}
