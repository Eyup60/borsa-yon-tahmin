namespace BorsaTahmin.Core.Exceptions;

/// <summary>Bir veri kaynağına (Yahoo, GDELT, KAP, RSS, EVDS) erişilemediğinde fırlatılır (ALT-04).</summary>
public class DataSourceException(string dataSource, string message, Exception? innerException = null)
    : Exception(message, innerException)
{
    /// <summary>Hatanın geldiği kaynağın adı.</summary>
    public string DataSource { get; } = dataSource;
}
