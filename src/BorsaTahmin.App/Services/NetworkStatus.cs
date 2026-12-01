using System.Net.NetworkInformation;

namespace BorsaTahmin.App.Services;

/// <summary>Bilgisayarın ağ bağlantısı var mı? Testlerde sahtesi kullanılır.</summary>
public interface INetworkStatus
{
    bool IsAvailable { get; }
}

/// <summary>İşletim sisteminden okur: geri döngü (loopback) dışında açık bir ağ arabirimi varsa true.</summary>
public sealed class SystemNetworkStatus : INetworkStatus
{
    public bool IsAvailable => NetworkInterface.GetIsNetworkAvailable();
}
