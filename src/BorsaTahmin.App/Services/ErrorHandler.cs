using BorsaTahmin.Core.Exceptions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;

namespace BorsaTahmin.App.Services;

/// <summary>
/// Merkezi hata yönetimi (ALT-04). Komutlar işlerini <see cref="RunAsync"/> ile çalıştırır: hata yakalanır,
/// ayrıntısı günlüğe yazılır, kullanıcıya anlaşılır bir Türkçe mesaj gösterilir ve uygulama yerel
/// veritabanındaki (SQLite) son verilerle çalışmaya devam eder. Bağlantı hatasında çevrimdışı olunur (UC-7).
/// </summary>
public sealed partial class ErrorHandler(INetworkStatus network, ILogger<ErrorHandler> logger) : ObservableObject
{
    /// <summary>Ana pencerenin üstündeki uyarı şeridinde gösterilen son hata; yoksa null (UI-10).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMessage))]
    private string? _message;

    /// <summary>Ağ yoksa veya son veri kaynağı denemesi bağlantı hatasıyla bittiyse true.</summary>
    [ObservableProperty]
    private bool _isOffline;

    public bool HasMessage => Message is not null;

    /// <summary>
    /// <paramref name="action"/>'ı çalıştırır; başarılıysa true döner. Hata uygulamayı kapatmaz.
    /// <paramref name="operation"/> mesajın başında görünür, ör. "Verileri güncelleme".
    /// </summary>
    public async Task<bool> RunAsync(string operation, Func<CancellationToken, Task> action, CancellationToken ct = default)
    {
        try
        {
            await action(ct);
            if (IsOffline)
            {
                CheckNetwork();
            }

            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            logger.LogInformation("İptal edildi: {Operation}", operation);
            return false;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Başarısız: {Operation}", operation);
            if (IsConnectionError(ex))
            {
                IsOffline = true;
            }

            Message = Describe(operation, ex);
            return false;
        }
    }

    /// <summary>Çevrimiçi/çevrimdışı durumunu işletim sisteminin ağ bilgisinden yeniler.</summary>
    public void CheckNetwork() => IsOffline = !network.IsAvailable;

    [RelayCommand]
    private void Dismiss() => Message = null;

    internal static bool IsConnectionError(Exception ex) =>
        ex is DataSourceException or HttpRequestException or TaskCanceledException { InnerException: TimeoutException };

    internal static string Describe(string operation, Exception ex) => ex switch
    {
        DataSourceException source => $"{operation}: {source.DataSource} kaynağına ulaşılamadı. Kayıtlı verilerle devam ediliyor.",
        _ when IsConnectionError(ex) => $"{operation}: internet bağlantısı kurulamadı. Kayıtlı verilerle devam ediliyor.",
        ModelNotFoundException => $"{operation}: model bulunamadı — Trainer'ı çalıştırın.",
        _ => $"{operation}: beklenmeyen bir hata oluştu. Ayrıntılar günlükte.",
    };
}
