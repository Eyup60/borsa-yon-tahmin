namespace BorsaTahmin.Core.Exceptions;

/// <summary>Eğitilmiş model dosyası (.zip) bulunamadığında fırlatılır; arayüz "Trainer'ı çalıştırın" der (ALT-03).</summary>
public class ModelNotFoundException(string modelPath)
    : Exception($"Model dosyası bulunamadı: {modelPath}")
{
    public string ModelPath { get; } = modelPath;
}
