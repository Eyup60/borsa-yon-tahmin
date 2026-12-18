using System.Net;
using Microsoft.Extensions.Logging;

namespace BorsaTahmin.Data.Providers;

/// <summary>
/// HTTP istekleri için deneme başına 10 saniye zaman aşımı ve üstel geri çekilmeli yeniden deneme işleyicisi (VR-11).
/// 429 (Too Many Requests), 408, 5xx, ağ hataları ve zaman aşımlarında otomatik yeniden dener.
/// </summary>
public sealed class HttpRetryHandler : DelegatingHandler
{
    public static readonly TimeSpan DefaultAttemptTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan DefaultBaseDelay = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan DefaultRateLimitDelay = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan DefaultMaxDelay = TimeSpan.FromSeconds(15);

    private readonly int _maxRetries;
    private readonly int _maxTimeoutRetries;
    private readonly TimeSpan _attemptTimeout;
    private readonly TimeSpan _baseDelay;
    private readonly TimeSpan _rateLimitDelay;
    private readonly TimeSpan _maxDelay;
    private readonly ILogger<HttpRetryHandler>? _logger;

    public HttpRetryHandler(ILogger<HttpRetryHandler>? logger = null)
        : this(maxRetries: 3, attemptTimeout: DefaultAttemptTimeout, baseDelay: DefaultBaseDelay,
               rateLimitDelay: DefaultRateLimitDelay, maxDelay: DefaultMaxDelay, logger: logger)
    {
    }

    internal HttpRetryHandler(
        int maxRetries,
        TimeSpan attemptTimeout,
        TimeSpan baseDelay,
        TimeSpan rateLimitDelay,
        TimeSpan? maxDelay = null,
        ILogger<HttpRetryHandler>? logger = null)
    {
        _maxRetries = Math.Max(0, maxRetries);
        _maxTimeoutRetries = Math.Min(_maxRetries, 1);
        _attemptTimeout = attemptTimeout;
        _baseDelay = baseDelay;
        _rateLimitDelay = rateLimitDelay;
        _maxDelay = maxDelay ?? DefaultMaxDelay;
        _logger = logger;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        byte[]? contentBytes = null;
        List<KeyValuePair<string, IEnumerable<string>>>? contentHeaders = null;
        if (request.Content is not null)
        {
            contentBytes = await request.Content.ReadAsByteArrayAsync(cancellationToken);
            contentHeaders = request.Content.Headers
                .Select(h => new KeyValuePair<string, IEnumerable<string>>(h.Key, h.Value.ToArray()))
                .ToList();
        }

        for (int attempt = 0; ; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            using var attemptRequest = CloneRequest(request, contentBytes, contentHeaders);
            using var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            attemptCts.CancelAfter(_attemptTimeout);

            try
            {
                var response = await base.SendAsync(attemptRequest, attemptCts.Token);
                if (!IsTransientStatusCode(response.StatusCode) || attempt >= _maxRetries)
                {
                    return response;
                }

                var delay = ComputeDelay(response, attempt);
                var statusCode = (int)response.StatusCode;
                response.Dispose();

                _logger?.LogWarning(
                    "Geçici HTTP yanıtı ({StatusCode}): {Uri}. {DelayMs} ms sonra yeniden denenecek ({Attempt}/{MaxRetries}).",
                    statusCode, request.RequestUri, (int)delay.TotalMilliseconds, attempt + 1, _maxRetries);

                if (delay > TimeSpan.Zero)
                {
                    await Task.Delay(delay, cancellationToken);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (IsTransientException(ex, cancellationToken) && attempt < _maxTimeoutRetries)
            {
                var delay = ComputeBackoff(_baseDelay, attempt);
                _logger?.LogWarning(
                    ex,
                    "Geçici HTTP hatası/zaman aşımı: {Uri}. {DelayMs} ms sonra yeniden denenecek ({Attempt}/{MaxRetries}).",
                    request.RequestUri, (int)delay.TotalMilliseconds, attempt + 1, _maxTimeoutRetries);

                if (delay > TimeSpan.Zero)
                {
                    await Task.Delay(delay, cancellationToken);
                }
            }
        }
    }

    private static bool IsTransientStatusCode(HttpStatusCode statusCode) =>
        statusCode == HttpStatusCode.TooManyRequests
        || statusCode == HttpStatusCode.RequestTimeout
        || (int)statusCode >= 500;

    private static bool IsTransientException(Exception ex, CancellationToken callerToken) =>
        ex is HttpRequestException
        || (ex is OperationCanceledException && !callerToken.IsCancellationRequested);

    private TimeSpan ComputeDelay(HttpResponseMessage response, int attempt)
    {
        if (response.Headers.RetryAfter is { } retryAfter)
        {
            if (retryAfter.Delta is { } delta && delta > TimeSpan.Zero)
            {
                return ClampDelay(delta);
            }

            if (retryAfter.Date is { } date)
            {
                var diff = date - DateTimeOffset.UtcNow;
                if (diff > TimeSpan.Zero)
                {
                    return ClampDelay(diff);
                }
            }
        }

        var initial = response.StatusCode == HttpStatusCode.TooManyRequests
            ? _rateLimitDelay
            : _baseDelay;

        return ComputeBackoff(initial, attempt);
    }

    private TimeSpan ComputeBackoff(TimeSpan initial, int attempt)
    {
        if (initial <= TimeSpan.Zero)
        {
            return TimeSpan.Zero;
        }

        var multiplier = Math.Pow(2, attempt);
        var jitterMs = Random.Shared.Next(0, 250);
        var computed = TimeSpan.FromMilliseconds((initial.TotalMilliseconds * multiplier) + jitterMs);
        return ClampDelay(computed);
    }

    private TimeSpan ClampDelay(TimeSpan delay) =>
        delay > _maxDelay ? _maxDelay : delay;

    private static HttpRequestMessage CloneRequest(
        HttpRequestMessage original,
        byte[]? contentBytes,
        IReadOnlyList<KeyValuePair<string, IEnumerable<string>>>? contentHeaders)
    {
        var clone = new HttpRequestMessage(original.Method, original.RequestUri)
        {
            Version = original.Version,
            VersionPolicy = original.VersionPolicy,
        };

        if (contentBytes is not null)
        {
            var clonedContent = new ByteArrayContent(contentBytes);
            if (contentHeaders is not null)
            {
                foreach (var header in contentHeaders)
                {
                    clonedContent.Headers.TryAddWithoutValidation(header.Key, header.Value);
                }
            }

            clone.Content = clonedContent;
        }

        foreach (var header in original.Headers)
        {
            clone.Headers.TryAddWithoutValidation(header.Key, header.Value);
        }

        return clone;
    }
}
