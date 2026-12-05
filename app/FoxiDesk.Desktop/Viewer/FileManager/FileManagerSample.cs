namespace FoxiDesk.Desktop.Viewer.FileManager;

/// <summary>Ekran görüntüsü modu (--screenshots): ağsız ve gerçek diske bakmadan örnek dosya yöneticisi.</summary>
internal static class FileManagerSample
{
    /// <param name="state">"queue" (izinler açık, kuyrukta üç aktarım) veya "noperm" (Dosya alabilir izni yok).</param>
    public static FileManagerWindow Create(string state)
    {
        bool read = state != "noperm";
        var remote = new SampleRemoteFiles(canRead: read, canWrite: true);
        const string local = @"C:\Users\Ayse\Downloads";
        var vm = new FileManagerViewModel(remote, local);
        var t = new DateTimeOffset(2026, 12, 1, 9, 40, 0, TimeSpan.FromHours(3));
        vm.ShowLocalSample(local,
        [
            new FileRow { Name = "Kurulum", Display = "Kurulum", IsDirectory = true, Modified = t, Path = local + @"\Kurulum" },
            new FileRow { Name = "Teklif 2026.pdf", Display = "Teklif 2026.pdf", Size = 2_418_342, Modified = t, Path = local + @"\Teklif 2026.pdf" },
            new FileRow { Name = "sunum.pptx", Display = "sunum.pptx", Size = 7_340_032, Modified = t.AddDays(-1), Path = local + @"\sunum.pptx" },
            new FileRow { Name = "not.txt", Display = "not.txt", Size = 812, Modified = t.AddDays(-3), Path = local + @"\not.txt" },
        ]);
        _ = vm.OpenRemoteAsync(read ? "desktop" : ""); // sahte uzak taraf: eşzamanlı tamamlanır
        if (read)
        {
            vm.AddSampleTransfer(new TransferItem(true, "Teklif 2026.pdf", false) { Progress = 0.45, Status = "1,1 MB / 2,3 MB", State = TransferState.Running });
            vm.AddSampleTransfer(new TransferItem(false, "Kurulum", true) { Progress = 1, Status = "12 dosya gönderildi", State = TransferState.Done });
            vm.AddSampleTransfer(new TransferItem(true, "muhasebe.xlsx", false) { Progress = 0.2, Status = "İptal edildi", State = TransferState.Cancelled });
        }
        return new FileManagerWindow(vm, initialize: false);
    }
}
