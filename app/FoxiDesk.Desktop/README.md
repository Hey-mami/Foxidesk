# FoxiDesk.Desktop (WPF, ADR-007)

## Klasör sahipliği (paralel geliştirme)
| Klasör | Sahibi |
|---|---|
| `Mvvm/`, `Services/ViewerRequest.cs` | PM (sözleşme — değiştirmeden önce sor) |
| `App.xaml*`, `Themes/`, `Views/` (ana pencere, onay, bant, ayarlar, ilk kurulum), `Services/` (diğer), `Screenshots/` | Ajan A |
| `Viewer/` (ViewerWindow, uzak ekran yüzeyi, klavye/fare, dosya sürükle-bırak, araç çubuğu) | Ajan B |

Renkler yalnızca `{DynamicResource Brush.*}`, stiller `Button.*` anahtarlarıyla kullanılır (bkz. `Themes/Tokens.Light.xaml`).
Karşı taraftan gelen metinler (ad, firma) **yalnızca TextBlock** ile gösterilir (W-5: Label/Button `_` erişim tuşu).
