using BorsaTahmin.Core.Entities;

namespace BorsaTahmin.Core.Abstractions;

/// <summary>Haber başlığı sağlayıcısı.</summary>
public interface INewsProvider
{
    /// <summary>Kaynağın görünen adı.</summary>
    string SourceName { get; }

    /// <summary>Bir hisseyle ilgili güncel haber başlıklarını çeker.</summary>
    Task<IReadOnlyList<NewsItem>> FetchNewsAsync(string symbol, CancellationToken ct = default);

    /// <summary>Yayın zamanını haberin etki ettiği işlem gününe hizalar (18:00 sonrası, hafta sonu ve tatiller sonraki işlem günü).</summary>
    DateOnly AlignTradingDay(DateTime publishTime);
}
