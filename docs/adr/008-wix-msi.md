# ADR-008: Kurumsal dağıtım için MSI paketi (WiX Toolset 5.0.2)
**Durum:** Kabul edildi (ürün sahibi WiX eklenmesini onayladı, 2026-12-06; sürüm ve lisans kararı aşağıda)

**Bağlam:** Ürün Active Directory etki alanındaki bilgisayarlara **Grup İlkesi (GPO) yazılım dağıtımı, Intune veya SCCM** ile kurulacak. Bu araçların hepsi standart olarak **MSI** paketi bekler: sessiz kurulum (`msiexec /i … /qn`), kaldırma, sürüm yükseltme ve "Programlar ve Özellikler" kaydı MSI'da hazır gelir. Şu anki kurulum (`FoxiDesk.exe --install-service`, ADR yok, S4-2) tek tek bilgisayarda yönetici tıklaması ister; kurumsal dağıtıma uygun değildir.

**Seçenekler:**
| Seçenek | Artı | Eksi |
|---|---|---|
| **WiX Toolset** (MSI) | Açık kaynak, .NET SDK projesi gibi derlenir (`WixToolset.Sdk`, NuGet + kilit dosyası), servis ve güvenlik duvarı için hazır öğeler, endüstri standardı | Yeni bağımlılık (derleme aracı); v6+ için ücret sözleşmesi (aşağıda) |
| MSIX | Modern | Windows servisi + LocalSystem + güvenlik duvarı kuralı kısıtlı; GPO yazılım dağıtımı desteklemez |
| Inno Setup / NSIS (exe kurucu) | Basit | MSI değil: GPO yazılım dağıtımı exe kurmaz; Intune/SCCM'de "Win32 app" sarmalama gerekir |
| Advanced Installer, InstallShield | Görsel araç | Ticari lisans (ADR-006 yasak) |
| Kendi MSI'mızı yazmak (msi.dll API) | Bağımlılık yok | Çok iş, hata riski yüksek |

**Karar:** **WiX Toolset 5.0.2** kullanılır, sürüm **sabitlenir**:
- `deploy/msi/FoxiDesk.Msi.wixproj` → `Sdk="WixToolset.Sdk/5.0.2"` + `WixToolset.Firewall.wixext` + `WixToolset.Util.wixext` 5.0.2 (aynı projenin güvenlik duvarı ve servis yapılandırma uzantıları). `packages.lock.json` ile kilitli; CI `--locked-mode` ile geri yükler.
- Proje `FoxiDesk.sln`'ye **eklenmez** (WiX yalnızca Windows'ta çalışır); CI'daki `msi` işi derler ve sessiz kur/kaldır duman testi yapar.
- Dependabot WiX için **ana sürüm** yükseltmesi önermez (v6+ lisansı aşağıda).

**Lisans (önemli):**
- **WiX 4.x ve 5.x (5.0.2 dahil): Microsoft Reciprocal License (MS-RL).** Ücret yok, sözleşme kabulü yok (nuget.org paket bilgisi: `license expression = MS-RL`, `requireLicenseAcceptance = false`).
- **WiX 6.0 ve sonrası (6.0.x, 7.0.x): "Open Source Maintenance Fee" (OSMF) son kullanıcı sözleşmesi.** NuGet paketleri `OSMFEULA.txt` ile gelir ve kabul ister. Sözleşmeye göre **WiX ile gelir elde eden kullanıcılar** hazır ikili dosyaları (binary release) kullanmak için **aylık bakım ücreti** öder; gelir elde etmeyen kullanım muaftır. Kaynak kodu yine MS-RL'dir; kaynaktan kendimiz derlersek ücret sözleşmesi uygulanmaz. WiX 7 ayrıca her derlemede sözleşmenin açıkça kabul edilmesini (`wix eula accept wix7`) zorunlu kılar.
- FoxiDesk ticari bir ürün olacağı için v6+ kullanmak ücret yükümlülüğü doğurur → **ücretsiz olan 5.0.2 seçildi.**
- **Dikkat (ürün sahibi kararı bekliyor):** WiX 5'in güvenlik düzeltme desteği 2026-02-05'te bitti (WiX belgelerine göre). Derleme aracı olduğu için risk düşüktür (yalnızca bizim CI'ımızda çalışır, internetten girdi almaz) ama ileride seçenekler: (a) OSMF ücretini ödeyip v6/v7'ye geçmek, (b) WiX'i kaynaktan kendimiz derlemek, (c) 5.0.2'de kalmak.

**ADR-006 ile ilişki:** MS-RL, ADR-006'nın izinli listesinde (MIT/BSD/Apache/ISC) yoktur ama yasaklı listede de değildir (GPL/AGPL/SSPL/ücretli değil). MS-RL "dosya düzeyinde" karşılıklılık ister: yalnızca **WiX'in kendi dosyalarını değiştirip dağıtırsak** o değişiklikleri MS-RL ile açmamız gerekir. Bu ADR şu istisnayı tanımlar: **WiX yalnızca derleme aracıdır**; bizim kodumuza lisans bulaştırmaz. Tek ayrıntı: güvenlik duvarı uzantısı MSI'ın içine WiX'in **değiştirilmemiş** özel eylem DLL'lerini (`Wix4FirewallCA`, `Wix4UtilCA`) koyar. Değiştirmeden dağıttığımız için yükümlülüğümüz telif/lisans bildirimini korumaktır (üçüncü taraf bildirimleri dosyasına eklenecek — Faz 8).

**MSI içeriği ve kuralları:**
- Makine başına kurulum: `C:\Program Files\<Ürün>` (self-contained .NET klasörü: `FoxiDesk.exe` + `FoxiDesk.Service.exe`). Ürün adı, şirket adı, servis adı ve sürüm `brand/brand.json` ve `FoxiDesk.Desktop.csproj`'dan okunur.
- Windows servisi kaydedilir (LocalSystem, otomatik başlatma, hata olursa 5/10/60 sn sonra yeniden başlatma). **Katılımsız erişim KAPALI kalır**: MSI hiçbir ayar yazmaz (PLAN.md §5 madde 2).
- Güvenlik duvarı: TCP 45000–45009 ve UDP 45100, **yalnızca etki alanı ve özel** ağ profillerinde, **yalnızca bu iki program** için (8 kural). Ortak (public) ağda kapalı.
- Başlat menüsü kısayolu. `MajorUpgrade` (eski sürüm otomatik kaldırılır; eskiye dönüş engellenir).
- Kaldırma: servis durdurulur ve silinir, kurallar ve dosyalar silinir. Kullanıcı verileri (`%AppData%\<Ürün>`) ve servis verileri (`%ProgramData%\<Ürün>`: cihaz kimliği, denetim kaydı) **bırakılır**.
- **İmza yok:** MSI şimdilik imzasızdır. Kod imzası sertifikası ürün sahibinin donanım token'ında tutulacak; CI'a ve repoya hiçbir anahtar girmez (PLAN.md §5 madde 6 ve 8).

**Sonuç:** BT yöneticisi MSI'ı GPO/Intune/SCCM ile sessizce dağıtabilir; merkezi ayarlar ADMX ile yapılır (`deploy/gpo`, bkz. `docs/kurumsal-dagitim.md`).
