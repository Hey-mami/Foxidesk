// WPF XAML yükleme (Application.LoadComponent) paralel test sınıflarında yarışabiliyor (CI'da bir kez 14 NRE görüldü):
// arayüz testleri sırayla çalışır. Süre farkı küçük (~15 sn'lik paket).
[assembly: Xunit.CollectionBehavior(DisableTestParallelization = true)]
