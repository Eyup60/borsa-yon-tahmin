using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using Microsoft.Extensions.Logging;

namespace BorsaTahmin.App.Logging;

/// <summary>
/// Günlükleri günlük dosyalara yazar: {klasör}/borsatahmin-yyyyMMdd.log (ALT-05).
/// Ek paket gerektirmez; ILogger altyapısına bir sağlayıcı olarak eklenir. 14 günden eski dosyalar açılışta silinir.
/// Günlük yazılamazsa (disk dolu, izin yok) uygulama durmaz.
/// </summary>
public sealed class FileLoggerProvider : ILoggerProvider
{
    public const int RetentionDays = 14;
    public const string FilePrefix = "borsatahmin-";

    private readonly string _directory;
    private readonly LogLevel _minimumLevel;
    private readonly Func<DateTime> _clock;
    private readonly ConcurrentDictionary<string, FileLogger> _loggers = new();
    private readonly Lock _gate = new();

    public FileLoggerProvider(string directory, LogLevel minimumLevel = LogLevel.Information, Func<DateTime>? clock = null)
    {
        _directory = directory;
        _minimumLevel = minimumLevel;
        _clock = clock ?? (() => DateTime.Now);
        try
        {
            Directory.CreateDirectory(directory);
            DeleteOldFiles();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Günlük klasörü hazırlanamazsa yazma denemeleri sessizce atlanır.
        }
    }

    public string LogDirectory => _directory;

    /// <summary>Bugünün günlük dosyası.</summary>
    public string CurrentFilePath => Path.Combine(_directory, $"{FilePrefix}{_clock():yyyyMMdd}.log");

    public ILogger CreateLogger(string categoryName) => _loggers.GetOrAdd(categoryName, name => new FileLogger(this, name));

    public void Dispose() => _loggers.Clear();

    private bool IsEnabled(LogLevel level) => level != LogLevel.None && level >= _minimumLevel;

    private void Write(LogLevel level, string category, string message, Exception? exception)
    {
        var line = new StringBuilder()
            .Append(_clock().ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture))
            .Append(" [").Append(ShortName(level)).Append("] ")
            .Append(category).Append(": ").Append(message);
        if (exception is not null)
        {
            line.AppendLine().Append(exception);
        }

        line.AppendLine();

        lock (_gate)
        {
            try
            {
                File.AppendAllText(CurrentFilePath, line.ToString(), Encoding.UTF8);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Günlük yazılamadı; uygulamanın çalışmasını engellemez (NFR-05).
            }
        }
    }

    private void DeleteOldFiles()
    {
        var limit = _clock().AddDays(-RetentionDays);
        foreach (var file in Directory.EnumerateFiles(_directory, $"{FilePrefix}*.log"))
        {
            if (File.GetLastWriteTime(file) < limit)
            {
                File.Delete(file);
            }
        }
    }

    private static string ShortName(LogLevel level) => level switch
    {
        LogLevel.Trace => "TRC",
        LogLevel.Debug => "DBG",
        LogLevel.Information => "BLG",
        LogLevel.Warning => "UYR",
        LogLevel.Error => "HTA",
        LogLevel.Critical => "KRT",
        _ => "---",
    };

    private sealed class FileLogger(FileLoggerProvider provider, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => provider.IsEnabled(logLevel);

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (provider.IsEnabled(logLevel))
            {
                provider.Write(logLevel, category, formatter(state, exception), exception);
            }
        }
    }
}
