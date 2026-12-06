// WPF XAML kaynak yüklemesi (Application.LoadComponent → PackagePart) farklı STA iş parçacıklarından aynı anda
// çağrılınca yarış yapabiliyor (PackagePart.IsStreamClosed NullReferenceException). Arayüz testleri sırayla koşar.
[assembly: Xunit.CollectionBehavior(DisableTestParallelization = true)]
