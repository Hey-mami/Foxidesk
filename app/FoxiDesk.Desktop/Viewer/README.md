# Viewer (Ajan B)

Teknisyenin uzak ekran penceresi — `docs/ui/design.md` §4.7, §5.5, §5.6; maketler 6a–6i, 7a.

## Açma (Ajan A)
```csharp
var w = new Viewer.ViewerWindow(request)          // Services/ViewerRequest.cs
{
    IsLan = true,                                  // isteğe bağlı; varsayılan: TargetLabel bir IP adresiyse true
    KeyboardMode = ViewerKeyboardMode.Text,        // isteğe bağlı; ayarlardaki klavye modu
};
w.Connected += (id, name) => { /* son bağlantılar */ };
w.KeyboardModeChanged += mode => { /* ayara kaydet */ };
w.Show();
```
Günlük: `ViewerLog.Message += (level, text, ex) => …` (yalnızca kodlar/sabit metinler; karşı taraf içeriği yok).

## Ekran görüntüsü kipi
`ViewerWindow.CreateSample(state)` ağsız, sahte verilerle (üretilmiş örnek masaüstü) bir pencere döndürür.
Durumlar: `connecting`, `consent`, `connected`, `viewonly`, `filedrop`, `filexfer`, `error`, `fullscreen`.
Boyut 1100×700; `Show()` edip görüntüsünü alın, sonra `Close()`.

## Dosyalar
| Dosya | İçerik |
|---|---|
| `ViewerWindow.xaml(.cs)` | Birleşik araç çubuğu, durum kartları, sürükle-bırak, dosya şeridi, tam ekran, kimlik sheet'i |
| `ViewerViewModel.cs` | Bağlantı/oturum yönetimi (WinForms `ViewerForm` aktarımı), giden kuyruk, pano (W-1), dosya gönderme |
| `RemoteSurface.cs` | `WriteableBitmap` karo çizimi, uzak imleç, Sığdır/1:1, klavye filtresi, fare |
| `Logic/` | Saf mantık (testli): `KeyTranslator` (AltGr, PrintScreen, metin modu), `SurfaceMath` (eşleme, karo doğrulama, kısıcı), `FileDropCheck`, `ViewerText` (Türkçe metinler) |

## Notlar
- Klavye `ComponentDispatcher.ThreadFilterMessage` ile WPF'ten **önce** alınır: WPF tuşları WndProc kancasına
  (`HwndSource.AddHook`) varmadan yönlendirilmiş olaylara çevirip Tab/ok/Alt'ı tüketir. Kanca yatay tekerlek ve
  `SC_KEYMENU` için kullanılır.
- Düğmeler paylaşılan `Button.*` stillerinden türer (`Viewer.Button.*` yalnızca `WindowChrome` tıklanabilirliği ekler);
  `Themes/Controls.xaml` pencere kaynaklarında da birleştirilir (uygulama nesnesi olmadan testlerde yüklenebilsin).
  Açılır listeler/menüler örtük `ComboBox`/`ContextMenu` stillerini kullanır.
- Mica: `Services.Backdrop.Attach`; etkinse pencere zemini saydam, araç çubuğu `Brush.ToolbarMaterial`; değilse düz yedek.
- Dar pencerede araç çubuğu kademeli sıkışır (`UpdateToolbarDensity`): metinler gizlenir → kalite metni/ad daralır →
  ölçek, klavye modu ve yenile "⋯" menüsüne taşınır. "Bağlantıyı kes" ve güvenlik kodu asla taşınmaz.
- Gecikme (RTT) viewer API'sinde yok: kalite çipi kare hızını gösterir.
