# FoxiDesk.Desktop (WPF, ADR-007)

## Klasör sahipliği (paralel geliştirme)
| Klasör | Sahibi |
|---|---|
| `Mvvm/`, `Services/ViewerRequest.cs` | PM (sözleşme — değiştirmeden önce sor) |
| `App.xaml*`, `Themes/`, `Views/` (ana pencere, onay, bant, ayarlar, ilk kurulum), `Services/` (diğer), `Screenshots/` | Ajan A |
| `Viewer/` (ViewerWindow, uzak ekran yüzeyi, klavye/fare, dosya sürükle-bırak, araç çubuğu) | Ajan B |

Renkler yalnızca `{DynamicResource Brush.*}`, stiller `Button.*` anahtarlarıyla kullanılır (bkz. `Themes/Tokens.Light.xaml`).
Karşı taraftan gelen metinler (ad, firma) **yalnızca TextBlock** ile gösterilir (W-5: Label/Button `_` erişim tuşu).

## Ekran görüntüsü ve düzen raporu (S3-11)
```
FoxiDesk.exe --screenshots <klasör> [--theme light|dark] [--accent indigo|blue|teal|graphite|orange]
FoxiDesk.exe --layout-report <klasör> [...]      # yalnızca rapor, PNG yazmaz
```
Her ekran/durum örnek verilerle çizilir; `layout-<tema>-<vurgu>.txt` şu bulguları listeler (`Screenshots/LayoutReport.cs`):
`trim`/`clip` (metin kutusuna sığmıyor), `layoutclip` (öğe yuvasına sığmadı), `overflow` (pencere dışı), `zero` (0 boyut),
`overlap` (farklı Grid hücrelerindeki / yığın paneldeki kardeşler üst üste), `contrast` (WCAG oranı < 4,5 — büyük metinde 3;
zemin PNG'deki baskın renk), `contrast-disabled` (pasif içerik, örn. sheet arkası — bilgi), `token` (design.md dışı yazı boyu,
düğme yüksekliği, köşe yarıçapı). CI "Düzen raporu ve PNG özeti" adımı raporu ve PNG boyutlarını günlüğe basar; `faz/ci-*`
dallarında İndigo 1× PNG'ler base64 olarak da basılır (artifact indirilemeyen ortamda görsel inceleme).

## Testler
`app/FoxiDesk.Desktop.Tests` (yalnızca Windows'ta çalışır): viewer saf mantığı + `ViewModelTests.cs` — ID alanı 3-3-3 /
yapıştırma (`Views/Logic/ViewLogic.cs`), LAN listesi soluklaşma/düşme/seçim, onay paneli (varsayılan ret, 1,5 sn, 30 sn,
izinler), art arda 3 ret beklemesi, ayarlar kirli/geri al, yeniden adlandırma, `SecurityNotice` sabit metni ve gizlenemezliği.
