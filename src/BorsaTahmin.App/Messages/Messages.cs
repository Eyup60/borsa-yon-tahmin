namespace BorsaTahmin.App.Messages;

/// <summary>Sol panelde hisse seçilince yayınlanır; grafik, haber ve tahmin panelleri dinler (Observer deseni).</summary>
public sealed record SelectedStockChangedMessage(string Symbol);

/// <summary>"Verileri Güncelle" bitince yayınlanır; paneller kendini yeniler.</summary>
public sealed record DataRefreshedMessage;
