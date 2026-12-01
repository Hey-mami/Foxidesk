using FoxiDesk.Core.Net;

namespace FoxiDesk.Desktop.Viewer.Logic;

/// <summary>Sürükle-bırak / dosya seçimi ön denetimi sonucu (design §5.5 6e/6f, §6.2).</summary>
/// <param name="Ok">Gönderilebilir.</param>
/// <param name="Title">Çerçeve başlığı.</param>
/// <param name="Detail">Çerçeve alt metni.</param>
internal sealed record FileDropVerdict(bool Ok, string Title, string Detail, string? Path, long Size);

internal static class FileDropCheck
{
    /// <param name="paths">Bırakılan yollar (null/boş = dosya değil).</param>
    /// <param name="canSend">Oturum bağlı ve dosya izni var.</param>
    /// <param name="sending">Başka bir gönderim sürüyor.</param>
    /// <param name="peerLabel">Karşı tarafın adı/ID'si (metinde; yalnızca TextBlock'ta gösterilir).</param>
    /// <param name="isDirectory">Yol klasör mü?</param>
    /// <param name="sizeOf">Dosya boyutu; okunamazsa -1.</param>
    public static FileDropVerdict Evaluate(IReadOnlyList<string>? paths, bool canSend, bool sending, string peerLabel,
                                           Func<string, bool> isDirectory, Func<string, long> sizeOf)
    {
        const string cannot = "Dosya gönderilemez";
        if (!canSend)
            return new(false, cannot, "Karşı taraf dosya izni vermedi. Gerekirse bağlantıyı kesip yeniden isteyin.", null, 0);
        if (paths is not { Count: > 0 })
            return new(false, cannot, "Yalnızca dosya bırakılabilir.", null, 0);
        if (paths.Count > 1)
            return new(false, cannot, ViewerText.FileMulti, null, 0);
        var path = paths[0];
        if (sending)
            return new(false, cannot, ViewerText.FileMessage(FileTransferReasons.Busy, ""), null, 0);
        if (isDirectory(path))
            return new(false, cannot, ViewerText.FileFolder, null, 0);
        var size = sizeOf(path);
        if (size > ViewerText.MaxFileBytes)
            return new(false, cannot, ViewerText.FileMessage(FileTransferReasons.TooLarge, ""), null, 0);
        var name = System.IO.Path.GetFileName(path);
        var detail = size >= 0
            ? $"{peerLabel} – İndirilenler klasörüne · {ViewerText.FormatBytes(size)}"
            : $"{peerLabel} – İndirilenler klasörüne";
        return new(true, $"Bırakın — {name} gönderilecek", detail, path, size);
    }
}
