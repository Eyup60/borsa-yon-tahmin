using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Messaging;

namespace BorsaTahmin.App.ViewModels;

/// <summary>
/// Mesaj alıp gönderebilen ViewModel tabanı. IsActive = true olunca IRecipient&lt;T&gt; arayüzleri otomatik kaydedilir.
/// </summary>
public abstract class ViewModelBase(IMessenger messenger) : ObservableRecipient(messenger);
