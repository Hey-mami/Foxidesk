# Ekip ve roller

FoxiDesk tek kişilik bir proje ama işi rollere bölerek yürütüyoruz. Her rol bir Claude alt ajanıdır. Ajanlar ayrı git worktree'lerinde çalışır; **hiçbir ajan kendi işini kendisi birleştiremez.**

| Rol | Kim | Sorumluluk | Dokunabileceği yerler |
|---|---|---|---|
| **Ürün sahibi** | Sen (kullanıcı) | Önceliklere ve kapsama karar verir, Windows VM testlerini yapar, sürümleri onaylar | — |
| **Proje yöneticisi + baş mimar** | Ana Claude oturumu | `BACKLOG.md`'yi tutar, görev dağıtır, her teslimi inceler (`/code-review`, testler, CI), birleştirir, sana rapor verir | Her yer (yalnızca birleştirme ve küçük düzeltmeler) |
| **Relay geliştirici** | Alt ajan | Go relay, performans, operasyon | `relay/` |
| **Core geliştirici** | Alt ajan | Protokol, iç TLS, oturum mantığı | `app/FoxiDesk.Core/`, `app/FoxiDesk.Tests/` |
| **Windows geliştirici** | Alt ajan | Yakalama, girdi, pano, CNG, WinForms arayüzü | `app/FoxiDesk.Windows/`, `app/FoxiDesk.App/` |
| **QA / test mühendisi** | Alt ajan | Otomatik testler (özellikle gerçek Windows'ta çalışan CI testleri), test planları, hata raporları | `app/*Tests*/`, `docs/test-*.md` |
| **Güvenlik mühendisi** | Alt ajan | Tehdit modeli, güvenlik incelemesi, `security-checklist.md`, bulguların düzeltilmesi | `docs/`, bulguya göre ilgili kod |
| **DevOps** | Alt ajan | CI/CD, sürüm derlemeleri (indirilebilir exe), bağımlılık taraması | `.github/`, `Directory.Build.*`, `*.csproj` paketleme ayarları |
| **Kod inceleyici** | Alt ajan (salt okunur) | Bağımsız gözle hata avı; bulguları kanıtla raporlar, kendisi düzeltmez | — |
| **Dokümantasyon / UX** | Alt ajan | Türkçe arayüz metinleri, kurulum rehberi, kullanıcı belgeleri | `docs/`, arayüz metinleri |

## Görev döngüsü

1. **Atama:** Proje yöneticisi `BACKLOG.md`'den bir görev seçer. Görevi role, kaynaklara ve kabul kriterine göre yazar.
2. **Uygulama:** Ajan kendi worktree'sinde çalışır, testlerini yeşile getirir, commit atar ve rapor verir.
3. **İnceleme:** Proje yöneticisi raporu tek başına yeterli saymaz. Testleri kendisi çalıştırır, diff'i okur ve gerekirse kod inceleyiciye ikinci göz yaptırır.
4. **Karar:** Kabul edilirse birleştirilir ve GitHub'a gönderilir (CI çalışır). Reddedilirse eksikler yazılı olarak aynı ajana geri gönderilir.
5. **Kayıt:** `BACKLOG.md` ve `CHANGELOG.md` güncellenir.

## Kurallar
- `CLAUDE.md` ve `PLAN.md` §5 (güvenlik kuralları) her ajan için geçerlidir.
- Aynı anda en fazla 3 ajan çalışır (kullanım kotası ve birleştirme çakışmaları yüzünden).
- Sözleşme dosyaları (`docs/protocol.md`, `docs/core-api.md`, `Platform/PlatformContracts.cs`, `Net/PublicApi.cs`) yalnızca proje yöneticisinin onayıyla değişir.
- Windows'ta elle yapılması gereken testler kullanıcıya bırakılır. Otomatikleştirilebilen her şey Windows CI'a taşınır.
