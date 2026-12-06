# FoxiDesk — Genel Ar-Ge Raporu (Aralık 2026)

> Hazırlayan: Ar-Ge lideri / ürün stratejisti (Claude) · Tarih: 6 Aralık 2026 · Kapsam: projenin tamamı.
> Hız/akıcılık ayrı bir raporda derinlemesine inceleniyor; burada yalnızca bir satırla anılıyor.
> İşaretler: **[doğrulanmadı]** = kaynaklar çelişkili ya da yalnızca ikincil kaynak var; **[genel bilgi]** = kaynak gösterilmedi, satın alma/karar öncesi doğrulanmalı.
> Bu rapor hukuki danışmanlık değildir.

---

## 1. Yönetici özeti

1. **Teknik olarak proje beklenenden ileride.** ~67 bin satır kod (Go + C#) var: relay, kontrol düzlemi (hesap + TOTP + teknisyen sertifikası), Windows servisi, katılımsız erişim, H.264, iki yönlü dosya, sohbet, çizim, çoklu izleyici, oturum araçları. Özellik listesi bakımından AnyDesk'in ücretsiz sürümünü zaten geçti.
2. **Ama hiçbir parça henüz gerçek kullanıcıda denenmedi.** `v0.1.0` etiketi atılmadı, `main`'e birleştirme yok (`docs/BACKLOG.md` S2-1…S2-3 "bekliyor"). Olgunluk: **"çok özellikli prototip"**. Ürün değil.
3. **Müşteriye çıkmadan önce kapanması zorunlu en büyük güvenlik açığı B-1.** 6 haneli güvenlik kodu, ilk bağlantıda kötü niyetli bir relay tarafından taklit edilebiliyor (`docs/threat-model.md` §5). Çözüm kodu sunucu tarafında hazır (`docs/control-plane.md` §5), ama istemci entegrasyonu (S3-7) başlamadı.
4. **İkinci büyük risk: teknisyen CA anahtarı sunucu diskinde şifresiz duruyor** (`docs/control-plane.md` §6, S3-8 yarım). Bu anahtar çalınırsa saldırgan, 120 müşterinin hepsine "✔ doğrulanmış teknisyen" olarak görünebilir. B-1 çözümü ancak bu anahtar korunursa anlam taşır.
5. **Üçüncü risk operasyonel ve hukuki:** Bugünkü çalışma şekli (AnyDesk 5.5.3 ücretsiz sürümünü iş için kullanmak) AnyDesk'in lisansına aykırı ([AnyDesk: commercial use](https://anydesk.com/en/commercial-use)). Ayrıca 2020'den kalma, güncellenmeyen bir uzaktan erişim aracı 120 şirkete açılan bir kapıdır. FoxiDesk hazır olana kadar **köprü** olarak ücretli bir lisans önerilir.
6. **Altyapı maliyeti küçük.** 120 müşteri ve 5–10 eşzamanlı oturum için Türkiye'de 2 VPS + yedek + alan adı ≈ **€45–110/ay**. Kod imzalama ≈ **€200–600/yıl**. Bant genişliği bu ölçekte sorun değil (§6).
7. **Hukuken KVKK yükü yönetilebilir.** Sunucuları Türkiye'de tutmak, relay'in içerik görmemesi (Kural 4) ve oturum kaydının şimdilik olmaması işi basitleştirir. IP adresi ve oturum meta verisi yine de kişisel veridir: veri işleme sözleşmesi ve saklama süresi gerekir (§7).
8. **Rakiplerden fark:** AD/domain'e özel özellikler (Kerberos ile yetki, GPO, Olay Günlüğü, bilgisayar adıyla bağlanma) ve "relay içerik görmez" tasarımı gerçek bir avantaj. Eksikler: mobil izleyici, macOS/Linux, ses, uzaktan yazdırma, merkezi adres defteri ve raporlama, PSA/ticket entegrasyonu.

**İlk 5 hamle (sırayla):**
1. **Sprint 6'yı bitir, arkadaş testini (LAN) yap, `v0.1.0` etiketini at.** Yeni özellik dondurulur.
2. **"Güvenlik kapısı" fazı:** S3-8 (CA anahtarı ve TOTP sırları şifreli, kurtarma kodları) → S3-7 (B-1 kapanışı) → relay'de `connect` için teknisyen sertifikası → **"yalnızca bizim firma" GPO kilidi**.
3. **Türkiye'de üretim altyapısı:** relay + kontrol düzlemi, izleme, yedek ve geri yükleme testi, `docs/ops.md`, `docs/incident-response.md`.
4. **İmzalı dağıtım:** OV kod imzalama (bulut HSM), imzalı MSI, Authenticode doğrulamalı otomatik güncelleme, aşamalı yayın.
5. **Pilot:** 3–5 dost müşteri, 4–6 hafta; çökme raporu (isteğe bağlı), bağımsız güvenlik incelemesi; ardından 120 müşteriye dalga dalga geçiş.

---

## 2. Mevcut durum

### 2.1 Ne var? (kanıtlarıyla)

| Alan | Durum | Kanıt |
|---|---|---|
| Go relay (yalnızca stdlib): ID kaydı imzalı nonce ile, SPKI pin, hız sınırları, fuzz, systemd | **Var** | `relay/`, `docs/protocol.md` §2, CHANGELOG "Faz 1" |
| İç TLS (uçtan uca), CNG cihaz kimliği, TOFU, güvenlik kodu | **Var** (B-1 açık) | ADR-001/002, `docs/threat-model.md` §4.3 |
| Yerel ağ modu (sunucusuz, UDP keşif) | **Var** | `docs/HIZLI-TEST.md`, protocol §5 |
| WPF arayüzü (`FoxiDesk.Desktop`) + eski WinForms yedek | **Var** | ADR-007, S3-5/S3-11 |
| Windows servisi, oturum açma ekranı/UAC, Ctrl+Alt+Del, en az yetkili ajanlar | **Var** (elle test bekliyor) | S4-2, S4-4, `docs/SERVIS-TEST.md` |
| Katılımsız erişim (varsayılan kapalı, PBKDF2 + izin listesi, kilit) | **Var** | S4-2, threat-model §4.7 |
| H.264 (Media Foundation), uyarlanabilir kalite, RTT | **Var** (donanım kodlayıcı gerçek makinede ölçülmedi) | S4-1, `docs/NEXT.md` |
| Sohbet, ekranda çizim, iki yönlü dosya yöneticisi, oturum araçları, WoL, çoklu izleyici, oturum açma bilgisi yazdırma | **Var** (S5) | CHANGELOG [Yayınlanmadı] |
| İmzalı güncelleme manifest'i (ECDSA P-256, geri dönüş koruması) | **Var**, yalnızca bildirim; kurulum yok | S3-3, `docs/release.md` |
| Kontrol düzlemi: firma/teknisyen, PBKDF2 + zorunlu TOTP, CSRF, çok kiracılı yetki testi, 24 saatlik teknisyen sertifikası | **Var** (sunucu tarafı) | S3-1, `docs/control-plane.md` |
| CI: Linux + Windows, govulncheck, fuzz duman, Dependabot, ekran görüntüsü/düzen raporu | **Var** | S1-1, S3-11 |

### 2.2 Yapılıyor

| İş | Durum |
|---|---|
| S6-0 istemci hata avı | atandı |
| S6-1 MSI (WiX) | worktree'de; **ADR henüz yok** (`docs/adr/` 001–007) |
| S6-2 GPO ADMX/ADML | `faz/ci-s6-msi` worktree'sinde `Policy/` başlamış |
| S6-3 AD grubuyla katılımsız yetki (Negotiate/Kerberos) | `faz/ci-s6-ad` worktree'sinde mesaj/sözleşme dosyaları |
| S6-4 Olay Günlüğü + bilgisayar adıyla bağlanma | atandı |
| S3-8 kontrol düzlemi sertleştirme | **durduruldu**, WIP `origin/faz/ci-s3-8` (seal paketi) |
| S3-6 tek tık test paketi | durduruldu |

### 2.3 Eksik (müşteri için önemli olanlar)

- **B-1 kapanışı (S3-7)**: istemci teknisyen sertifikası sunmuyor, host doğrulamıyor.
- Relay'in kontrol düzlemiyle bağlantısı yok. Çevrimiçi durumu, merkezi cihaz listesi ve merkezi denetim kaydı istemciye bağlı değil (control-plane §7).
- Kod imzası yok (SmartScreen uyarısı), MSI yok, otomatik kurulum yok, QuickSupport exe'si yok.
- Üretim operasyonu yok: izleme, yedek, olay müdahale planı (`docs/incident-response.md` yok), `docs/ops.md` yok.
- Çökme raporlama ve telemetri yok. Gerçek Windows'ta uçtan uca otomatik test yok.
- Doğrudan bağlantı / NAT delme yok (YOL-HARITASI §7.3).
- PLAN'daki **kod dışı ilk hafta işleri** hâlâ işaretsiz (PLAN §2): iş sözleşmesi kontrolü ve marka araştırması. `brand.json`'da şirket adı "FoxiGate" duruyor; PLAN bunun "FortiGate"e benzerliğini kendisi risk olarak yazmış.

### 2.4 Dürüst olgunluk değerlendirmesi

| Boyut | Not (1–5) | Yorum |
|---|---|---|
| Güvenlik tasarımı | 4 | Tehdit modeli ve kurallar sektör ortalamasının üstünde. B-1 ve CA anahtarı kapanınca 4,5. |
| Özellik kapsamı (Windows) | 4 | AnyDesk/TeamViewer'ın temel destek özellikleri büyük ölçüde var. |
| Gerçek dünya doğrulaması | 1 | Gerçek kullanıcı, gerçek ağ, gerçek GPU ve AV/EDR testi yok. |
| Dağıtım / operasyon | 1 | İmza, MSI, sunucu işletimi ve yedek yok. |
| Ürün yönetimi | 2 | Özellik hızı çok yüksek, kapatma hızı (birleştirme, etiket, kullanıcı testi) düşük. Açık dal sayısı fazla. |

**Ana gözlem:** Sorun teknik yetenek değil, **odak**. Sprint 5–6 ile özellik eklenirken v0.1 hiç yayınlanmadı. Bir sonraki fazın teması "yeni özellik" değil, **"güvenle müşteriye çıkabilmek"** olmalı.

---

## 3. Rakip karşılaştırması

Kısaltmalar: ✓ var · ~ kısmen/üst pakette · ✗ yok · ? belirsiz.
FoxiDesk sütunu: **V** var · **Y** yapılıyor · **–** yok · **B** bilinçli olarak yok.
Kaynak gösterilmeyen rakip hücreleri **[genel bilgi]**'dir ve satın alma öncesi doğrulanmalıdır.

| Özellik | AnyDesk | TeamViewer | RustDesk Pro | Splashtop | ScreenConnect | MeshCentral | Chrome RD | Quick Assist / Remote Help | **FoxiDesk** |
|---|---|---|---|---|---|---|---|---|---|
| Müşteri/grup bazlı cihaz listesi, adres defteri | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✗ | ✗ / ~ (Intune) | **–** (yerel liste var; merkezi yok, S5-5 bekliyor) |
| Teknisyen hesapları ve roller | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✗ | ✗ / ✓ (RBAC) | **V/Y** (sunucuda var, istemciye bağlı değil) |
| 2FA | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | Google hesabı | Microsoft hesabı / Entra | **V** (TOTP zorunlu) |
| SSO (Entra/Okta/OIDC) | ~ | ✓ ([Tensor SSO](https://www.teamviewer.com/apac/global/support/knowledge-base/teamviewer-tensor/sso/)) | ✓ OIDC/LDAP ([RustDesk fiyat](https://rustdesk.com/pricing)) | ✓ | ✓ | ✓ | ✓ | ✓ | **–** |
| AD grubuyla yetki | ? | ✓ | ✓ LDAP | ✓ | ✓ | ~ | ✗ | ✓ Entra | **Y** (S6-3, Kerberos) |
| Koşullu erişim (saat, cihaz onayı) | ~ | ✓ ([Tensor](https://www.teamviewer.com/en-us/global/support/knowledge-base/teamviewer-tensor/conditional-access/)) | ~ | ~ | ~ | ~ | ✗ | ✓ | **~** (izin listesi + GPO) |
| Oturum kaydı | ✓ | ✓ | ~ | ✓ | ✓ | ✓ ([MeshCentral](https://meshcentral.com/docs/managementfeatures.pdf)) | ✗ | ✗ | **–** (KVKK nedeniyle ertelendi) |
| Merkezi denetim/rapor | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✗ ([rfp.wiki](https://www.rfp.wiki/vendors/chrome-remote-desktop)) | ~ | **~** (yerel CSV, Olay Günlüğü Y) |
| Katılımsız erişim (servis) | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✗ / ✓ | **V** |
| MSI/GPO/Intune toplu kurulum | ✓ ([custom client MSI](https://support.anydesk.com/docs/create-custom-client)) | ✓ | ✓ | ✓ | ✓ | ✓ | ~ | yerleşik / Intune | **Y** (S6-1/2) |
| Firma logolu QuickSupport | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✗ | ✗ | **–** (Faz 8) |
| Davet bağlantısı/kod | ~ | ✓ | ~ | ✓ | ✓ | ✓ ([Intel](https://www.intel.com/content/www/us/en/developer/articles/technical/meshcentral2-invitation-link-auto-backup-idle-timeout-terminal-router.html)) | kod | kod | **–** (S5-5) |
| Mobil izleyici | ✓ | ✓ | ✓ | ✓ | ✓ | web | ✓ | ✗ | **–** |
| macOS/Linux host | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✗ | **B** (v1 kapsam dışı, PLAN §1) |
| Wake-on-LAN | ✓ | ✓ | ? | ✓ | ~ | ✓ (AMT) | ✗ | ✗ | **V** |
| Dosya aktarımı | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ~ | ✗ | **V** (iki yönlü) |
| Uzaktan yazdırma | ✓ | ✓ | ~ | ✓ | ? | ✗ | ✗ | ✗ | **–** (S5-6 araştırma) |
| Ses | ✓ | ✓ | ✓ | ✓ | ~ | ✗ | ✓ | ✗ | **–** (S5-6) |
| Çoklu monitör | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | **V** |
| Sohbet / ekranda çizim | ✓/✓ | ✓/✓ | ✓/✗ | ✓/✓ | ✓/~ | ✓/✗ | ✗/✗ | ~/✓ | **V/V** |
| Aynı host'a çoklu teknisyen | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✗ | ✗ | **V** (1–4) |
| Oturum açma ekranına kimlik bilgisi yazdırma / Ctrl+Alt+Del | ✓ | ✓ | ✓ | ✓ | ✓ (backstage) | ✓ | ~ | ✗ | **V** |
| PSA/ticket entegrasyonu | ~ | ✓ | ✗ | ✓ | ✓ (ConnectWise PSA) | ~ | ✗ | ~ | **–** |
| Gizlilik modu / siyah ekran | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✗ | ✗ | **B** (Kural 1) |
| Kendi sunucunda çalıştırma | ✓ (On-Prem) | ✗ | ✓ | ✓ (On-Prem) | ✓ | ✓ | ✗ | ✗ | **V** (yapı olarak) |
| Relay içerik göremez (E2E) | ~ | ~ | ~ | ~ | ✗ (sunucu oturum görür) | ✗ | ? | ? | **V** (iç TLS, B-1 kapanınca tam) |
| Veri Türkiye'de / TL fatura | ✗ | ✗ | kendin | ✗ | kendin | kendin | ✗ | ✗ | **V** (hedef) |

**Fiyatlar (2026, yıllık peşin; kaynaklar çelişkili):**

| Ürün | Giriş seviyesi | MSP için gerçekçi seviye | Kaynak |
|---|---|---|---|
| AnyDesk | Solo ≈ $23–29/ay | Standard ≈ $36–50/ay (1 eşzamanlı), Advanced ≈ $80–112/ay (2 eşzamanlı) **[doğrulanmadı]** | [G2](https://www.g2.com/products/anydesk/pricing), [Splashtop karşılaştırma](https://www.splashtop.com/blog/anydesk-price-increase) |
| TeamViewer | Business | Corporate $229,90/ay (3 eşzamanlı, 500 cihaz) | [TeamViewer teklif](https://teamviewer.com/de/pricing/buy-now/request-quote) |
| RustDesk Server Pro | Individual $9,90/ay | Basic ≈ $19,90/ay (10 kullanıcı, 100 cihaz) **[doğrulanmadı]** | [rustdesk.com/pricing](https://rustdesk.com/pricing) |
| Splashtop SOS | ≈ $22/ay (eşzamanlı teknisyen başına) | — | [Capterra](https://www.capterra.com/p/162972/Splashtop-Business-Access/pricing/) |
| ScreenConnect | One $30/ay | Standard ≈ $43–47, Premium ≈ $53–57 / teknisyen | [screenconnect.com/pricing](https://screenconnect.com/pricing), [SuperOps](https://superops.com/connectwise-pricing-guide) |
| Intune Remote Help | Eklenti ≈ $2–5/kullanıcı **[doğrulanmadı]** | Intune Suite $10/kullanıcı; M365 E3/E5'e taşınıyor (2026 Q3) | [Microsoft](https://www.microsoft.com/en-us/security/business/microsoft-intune-pricing) |

**Çıkarım:** 120 müşterili bir MSP için 2–3 eşzamanlı teknisyen ticari üründe yılda ≈ $1.000–2.800 tutar. FoxiDesk'in kendi işletim maliyeti (§6) bunun altında kalır. Asıl maliyet geliştirme zamanı ve **güvenlik sorumluluğudur**. Bu yüzden "kendi ürünümüz" kararı ancak güvenlik kapıları geçilirse mantıklıdır.

---

## 4. 120 müşterili bir MSP için olmazsa olmazlar

Kural: Aşağıdaki **kapıların hepsi** geçilmeden FoxiDesk, AnyDesk'in yerine müşteri bilgisayarına kurulmaz. Arkadaş testi (LAN) bu kapılara tabi değildir.

### 4.1 Güvenlik kapıları (G)

| # | Kapı | Neden | Kabul ölçütü |
|---|---|---|---|
| G1 | **B-1 kapanışı** (S3-7): viewer teknisyen sertifikası sunar, host `control-plane.md` §5'i birebir uygular | QuickSupport'ta neredeyse her bağlantı "ilk bağlantı"dır. Kötü relay kodu taklit edebilir. | Uçtan uca test: sahte relay + önceden üretilmiş anahtar havuzu saldırısı **rozetsiz** kalıyor; threat-model B-1 ✅ |
| G2 | **CA anahtarının korunması** (S3-8) | CA anahtarı = 120 müşteriye "doğrulanmış teknisyen" olma yetkisi (Kural 8) | Anahtar diskte şifreli, parola ayrı; tercihen ayrı imzalama süreci. TOTP sırları şifreli. Kurtarma kodları var. |
| G3 | **Relay yetkilendirmesi**: `connect` yalnızca geçerli teknisyen sertifikası + PoP ile (control-plane §7.2) | Onay penceresi spamı ve dolandırıcının bizim relay'imizi kullanması engellenir | Sertifikasız viewer müşteri host'una istek gönderemez. "Anonim" yalnızca host ayarıyla açılır. |
| G4 | **Firma sabitleme (GPO):** "Bu bilgisayara yalnızca `fm_…` firmasının teknisyenleri bağlanabilir" | Müşteri cihazına kurulu FoxiDesk, bir dolandırıcının aracı olamaz. CISA'nın tarif ettiği "taşınabilir RMM + saldırgan sunucusu" senaryosu ([AA23-025A](https://www.cisa.gov/ncas/alerts/aa23-025a)) bizim kurulumlarda kapanır. | GPO açıkken başka CA'dan veya firmadan gelen istek onay penceresi açılmadan reddedilir. Olay Günlüğüne yazılır. |
| G5 | **Sunucu sertleştirme**: SSH yalnızca anahtarla, yönetim erişimi 2FA'lı, yalnızca 443 açık, otomatik güvenlik güncellemesi, ayrı yönetici hesabı | AnyDesk 2024'te üretim sistemleri ele geçirildi ([AnyDesk açıklaması](https://anydesk.com/en/public-statement-2-2-2024)). ConnectWise 2025'te devlet destekli bir saldırıya uğradı ([BleepingComputer](https://www.bleepingcomputer.com/news/security/connectwise-breached-in-cyberattack-linked-to-nation-state-hackers/)). | `docs/ops.md` kontrol listesi, dış port taraması temiz |
| G6 | **İmzalı dağıtım**: Authenticode + imzalı manifest + indirilenin yayıncı kontrolü + geri dönüş koruması | Güncelleme kanalı ele geçirilirse tek hamlede 120 şirket düşer (tedarik zinciri). | Sahte imza, eski sürüm ve farklı yayıncı testleri; anahtar çevrimdışı (`docs/release.md`) |
| G7 | **Bağımsız güvenlik incelemesi** (kod + tasarım) | Tek geliştirici ve yapay zekâ ajanları kendi kör noktalarını göremez | Kritik/yüksek bulgu kalmadı |
| G8 | **Olay müdahale planı** | İmza anahtarı, CA anahtarı veya relay anahtarı sızarsa saat saat ne yapılacağı belli olmalı | `docs/incident-response.md` + bir kez tatbikat |

**Not (bugün geçerli):** CISA, uzaktan destek araçlarının meşru imzalı olduğu için güvenlik araçlarını atlattığını ve MSP'lerin özellikle hedef olduğunu vurguluyor ([CISA AA23-025A](https://www.cisa.gov/ncas/alerts/aa23-025a)). Saldırganlar Quick Assist + Teams ile "BT destek" taklidi yapıp fidye yazılımı bırakıyor ([Microsoft, Storm-1811](https://microsoft.com/en-us/security/blog/2024/05/15/threat-actors-misusing-quick-assist-in-social-engineering-attacks-leading-to-ransomware)). ScreenConnect'teki CVSS 10 kimlik doğrulama atlatması (CVE-2024-1709) fidye saldırılarında kullanıldı ([CISA KEV](https://www.cisa.gov/news-events/alerts/2024/02/22/cisa-adds-one-known-exploited-vulnerability-catalog), [NVD](https://nvd.nist.gov/vuln/detail/CVE-2024-1709)). **Ders:** Web konsolu ve relay internete açık en riskli yüzeydir. Bizim konsolun JavaScript'siz, CSP'li ve çok kiracılı matris testli olması (control-plane §2–3) doğru yön. Bağımsız inceleme (G7) yine de şart.

### 4.2 İşlevsel olmazsa olmazlar (F)

| # | Özellik | Neden | Durum |
|---|---|---|---|
| F1 | İmzalı MSI + GPO ile sessiz kurulum, `ENROLL=` ile firmaya kayıt | 120 domain'e elle kurulum yapılamaz | Y (S6-1/2), ENROLL istemcide yok |
| F2 | **Merkezi cihaz listesi müşteri bazında gruplu** (çevrimiçi/çevrimdışı, arama, not) | "ID ezberleme" 120 müşteride işlemez. AnyDesk adres defterinin karşılığı. | – |
| F3 | Firma logolu QuickSupport (kurulumsuz, tek seferlik) | Domain dışı cihazlar, ev kullanıcıları, ilk temas | – |
| F4 | Bilgisayar adıyla bağlanma + AD grubu yetkisi | Domain müşterileri için büyük kolaylık | Y (S6-3/4), §4.3'teki uyarıya bak |
| F5 | Merkezi oturum meta kaydı (kim, hangi cihaz, ne kadar; **içerik yok**) + müşteri bazında aylık rapor | Faturalama ve KVKK hesap verebilirliği | yerel CSV var, merkezi yok |
| F6 | Otomatik güncelleme (aşamalı, beta/kararlı) | 120 müşteride elle güncelleme imkânsız | bildirim var, kurulum yok |
| F7 | Çökme raporu (isteğe bağlı) + sürüm uyumluluk politikası | Sahada hatayı görmeden düzeltemezsiniz | – |

### 4.3 Önemli teknik uyarı: Kerberos / NTLM (S6-3)

Teknisyen bilgisayarı genelde müşterinin domain'inde değildir ve internetten bağlanırken müşterinin etki alanı denetleyicisine (DC) erişemez. Bu durumda Negotiate, **NTLM'e düşer**. Microsoft NTLM'i aşamalı olarak kapatıyor: "domain controller'a doğrudan erişimi olmayan istemci" senaryosu için IAKerb'i 2026'nın ikinci yarısında getiriyor. Güven ilişkisi olmayan etki alanları arası doğrulama ise bugün hâlâ NTLM gerektiriyor ([Microsoft: NTLM'i varsayılan olarak kapatma](https://techcommunity.microsoft.com/blog/Windows-ITPro-blog/advancing-windows-security-disabling-ntlm-by-default/4489526), [NTLM SSS](https://techcommunity.microsoft.com/blog/windows-itpro-blog/retiring-ntlm-frequently-asked-questions/4550522)).

**Öneri:** S6-3'ü şöyle sınırlayın: (a) Kerberos yalnızca viewer DC'ye erişebiliyorsa (VPN veya aynı LAN) kullanılsın. (b) NTLM'e düşmek GPO ile açıkça izin verilmedikçe reddedilsin. (c) İnternet senaryosunda asıl yol, **teknisyen sertifikası + GPO firma sabitlemesi** (G1 + G4) olsun. Bu, AD hesabı olmayan teknisyen için de çalışır.

### 4.4 Gizlilik modu (siyah ekran): dürüst değerlendirme

Rakiplerin hepsinde var ve MSP'ler bunu ister (örneğin müşteri ekranında şifre veya bordro görünmesin). PLAN §5 Kural 1 bunu kesin olarak yasaklıyor. Gerekçe sağlam: siyah ekran, dolandırıcıların banka hesabını boşaltırken kurbandan işlemi gizlemek için kullandığı ana tekniktir. **Kurala uyan alternatifler:**

1. **"Bu pencereyi teknisyenden gizle"** (host kullanıcısı seçer): Windows'un pencereyi ekran yakalamadan dışlama özelliğiyle (`SetWindowDisplayAffinity`, `WDA_EXCLUDEFROMCAPTURE`) parola yöneticisi gibi pencereleri teknisyene göstermemek. Bu, teknisyeni değil **kullanıcıyı** korur. Kurala uygun. **Önerilir.**
2. **Görünür girdi kilidi:** Teknisyen çalışırken kullanıcının fare/klavyesini geçici olarak durdurmak. Bant "Teknisyen çalışıyor — kilidi aç" düğmesini her zaman gösterir ve Ctrl+Alt+Del her zaman kilidi açar. Ekran karartılmaz. Kural 1'e aykırı değil, ama kötüye kullanım potansiyeli var. **Ürün sahibi kararı gerekli.**
3. **Ayrı oturumda çalışma** (Terminal Server oturum seçimi, S6-5): Konsoldaki kullanıcı yine bant/bildirim görmeli. Görmüyorsa Kural 1 ihlali olur.

Ekran karartma, "gizli mod" ve kullanıcı girdisini sessizce engelleme **önerilmez** (Kural 1 ve 12).

---

## 5. Yol haritası

Süreler kaba tahmindir. Mevcut tempoda (yapay zekâ ajanlarıyla sprint) **takvim haftası** olarak verildi. Asıl darboğaz kod değil, **ürün sahibinin gerçek makinede test etmesi** ve ücretli/hukuki adımlardır.

| Faz | Hedef | Teslimatlar | Kabul ölçütü | Süre | Bağımlılık / ADR | Risk |
|---|---|---|---|---|---|---|
| **R0 — Kapat ve yayınla** | Açık dalları toparlamak, v0.1.0 | Sprint 6 bitişi (S6-0…S6-4), açık dalların `main`'e birleştirilmesi, arkadaş LAN testi (S2-1/S2-2), `v0.1.0` etiketi, NEXT/CHANGELOG | Arkadaş testinde engelleyici hata yok, CI yeşil, `main` tek doğru kaynak | 2–3 hf | **WiX için ADR gerekli:** WiX kaynağı MS-RL lisanslıdır (ADR-006'nın izin listesinde değil) ve gelir elde eden kullanımda OSMF ücreti olabilir ([WiX OSMF](https://docs.firegiant.com/wix/)). Yalnızca derleme aracı olarak kullanıldığı ve ürüne gömülmediği ADR'de açıkça yazılmalı. | Özellik eklemeye devam etme isteği |
| **R1 — Güvenlik kapısı** | G1–G4 | S3-8 bitişi, S3-7 (B-1), relay `connect` yetkisi, GPO firma sabitleme, viewer giriş ekranı + sertifika yenileme | threat-model B-1 ✅, security-checklist'te ❌ yok, sahte relay saldırı testi | 3–5 hf | SQLite gerekiyorsa ADR-008. Öneri: v1'de JSON depo yeterli (yüzlerce firma ölçeği) | CA anahtar yönetiminin karmaşıklığı |
| **R2 — Üretim altyapısı** | Türkiye'de çalışan relay + kontrol düzlemi | 2 VPS (relay / kontrol düzlemi), TLS, izleme + telefona alarm, şifreli günlük yedek + **aylık geri yükleme testi**, `docs/ops.md`, `docs/incident-response.md`, relay→sunucu "çevrimiçi" bildirimi | 30 gün kesintisiz izleme, geri yükleme tatbikatı başarılı | 2–3 hf (R1 ile paralel) | İzleme aracı (ör. Uptime Kuma) sunucuya ayrı kurulan bir araçtır, koda bağımlılık değildir. Yine de ADR'de not düşülmeli. | Tek kişi riski (PLAN §7) |
| **R3 — İmzalı dağıtım** | G6 + F1, F3, F6 | Kod imzalama sertifikası, imzalı MSI (`ENROLL=`), Authenticode + yayıncı doğrulamalı otomatik kurulum, beta/kararlı kanal, %10 → %100 aşamalı yayın, logolu QuickSupport, SBOM | Temiz Windows'ta sessiz kurulum, v0.5.0 → v0.5.1 otomatik geçiş, SmartScreen'de yayıncı adı görünür | 3–4 hf + sertifika onay süresi | Şirket (sertifika şirket adına), ücretli sertifika | SmartScreen itibarı zamanla gelir; AV yanlış pozitifleri |
| **R4 — Pilot** | 3–5 dost müşteri, gerçek kullanım | Merkezi cihaz listesi (müşteri grupları), merkezi oturum meta kaydı + aylık CSV, çökme raporu (isteğe bağlı), bağımsız güvenlik incelemesi (G7), KVKK belgeleri (§7) | 4–6 hafta boyunca oturumların ≥ %99'u çökmeden biter (PLAN §1), kritik bulgu yok | 6–8 hf | Çökme toplama için kendi Go uç noktası (stdlib) **veya** GlitchTip (MIT, Sentry uyumlu; [kaynak](https://www.bugsink.com/blog/glitchtip-vs-sentry-vs-bugsink/)) → ADR | Pilot müşterinin AV/EDR'ı FoxiDesk'i engelleyebilir |
| **R5 — Yaygınlaştırma** | 120 müşteri | Dalgalar halinde (10 → 30 → 80) GPO dağıtımı, AnyDesk kaldırma rehberi, müşteri bilgilendirme metni, destek süreci | AnyDesk lisansı iptal edilebilir durumda | 2–3 ay | — | Eski Windows sürümleri, Terminal Server'lar |
| **R6 — Fark yaratanlar** | Rakip açığını kapatmak | Davet bağlantısı, "pencereyi gizle" (§4.4), oturum kaydı (isteğe bağlı, viewer tarafı, KVKK sonrası), ses, uzaktan yazdırma (araştırma), PSA/ticket web kancası, mobil izleyici (araştırma) | Her biri ayrı kabul ölçütüyle | sürekli | Her yeni paket için ADR | Kapsam kayması |
| **Hız hattı (paralel)** | Akıcılık ve gecikme | Ayrı "hız/akıcılık" Ar-Ge raporuna göre (donanım H.264 ölçümü, NV12/GPU yolu, doğrudan bağlantı/NAT delme) | O raporun ölçütleri (PLAN Faz 7: 10 Mbit'te 1080p ≥ 20 fps) | paralel | O rapor | — |
| **R7 — (İsteğe bağlı) Ticari ürün** | Başka BT firmalarına satış | Firma doğrulama akışı, ödeme, e-fatura, EULA/AUP, web sitesi, `security.txt`, kötüye kullanım masası | PLAN Faz 9–10 | 3–6 ay | Şirket, marka tescili | Dolandırıcılık ve itibar riski ciddi biçimde artar |

**NAT delme konusunda not:** Literatürde TCP delme başarısı ~%64–88, güncel büyük ölçekli bir ölçümde ~%70 civarında ve yalnızca koşullu bir oran ([Ford ve ark.](https://arxiv.org/abs/cs/0603074), [arXiv 2510.27500](https://arxiv.org/abs/2510.27500)). Yani her durumda relay şart. 120 müşteri ölçeğinde relay bant maliyeti çok düşük (§6). Bu yüzden internet üzerinden NAT delme **maliyet için değil, gecikme için** yapılmalı. Önceliği hız raporu belirlesin. Aynı LAN'da doğrudan bağlantı (YOL-HARITASI §7.3 adım 1) ucuz ve yüksek getirili.

---

## 6. Altyapı ve maliyet tahmini

### 6.1 Bant genişliği hesabı (varsayımlar açık)

- Varsayım: 3–5 teknisyen, aynı anda en fazla **10** oturum (120 müşteri için cömert bir tavan). Oturum başına ortalama **2 Mbit/sn** (H.264 ofis kullanımı; JPEG'de PLAN §7'ye göre 1–5 Mbit/sn).
- **Tepe trafik:** 10 × 2 = 20 Mbit/sn. Relay bunu bir taraftan alır, diğer tarafa verir: ≈ 20 Mbit/sn giriş + 20 Mbit/sn çıkış. 100 Mbit portta bile rahat sığar.
- **Aylık hacim:** Ayda 1.500 oturum × ortalama 30 dk × 2 Mbit/sn ≈ 1.500 × 450 MB ≈ **675 GB** çıkış (giriş de bu kadar). Hesap 5 kat yanlış çıksa bile ≈ 3,4 TB eder. Bu, sınırsız trafikli Türk VPS'lerine ya da Hetzner'in AB'de dahil ettiği 20 TB'a ([Hetzner trafik](https://docs.hetzner.com/cloud/billing/faq/)) rahatça sığar.
- **CPU:** Relay yalnızca bayt kopyalar (dış TLS çözme/şifreleme). 10 oturum 1–2 vCPU için önemsiz bir yüktür. **[genel bilgi]**

### 6.2 Aylık / yıllık maliyet

| Kalem | Seçenek | Tahmini maliyet | Not |
|---|---|---|---|
| Relay VPS (Türkiye) | 2–4 vCPU, 4–8 GB, sınırsız trafik | €10–40/ay | Türk VPS fiyatları $5–40/ay aralığında ([whtop/Turhost](https://www.whtop.com/plans/turhost.com/88337), [ishosting TR](https://ishosting.com/en/vps/tr)) **[doğrulanmadı; fiyatlar kampanyalı/KDV hariç olabilir]** |
| Kontrol düzlemi VPS (ayrı makine) | 2 vCPU, 4 GB | €10–30/ay | CA anahtarı relay ile aynı makinede **olmamalı** (ADR-003 ruhu) |
| Yedek relay / ikinci bölge (R5'te) | Aynı | €10–30/ay | Yüksek erişilebilirlik için DNS ile yedek |
| Şifreli yedek depolama | İkinci sağlayıcı veya ayrı VPS diski | €3–10/ay | Yedek, verinin bulunduğu sağlayıcıdan ayrı yerde tutulmalı |
| İzleme | Uptime Kuma (ayrı küçük VPS) veya ücretsiz harici ping | €0–5/ay | Alarm telefona gelmeli |
| Alan adı (.com.tr / .com) | — | ≈ €10–25/yıl | **[genel bilgi]** |
| Kod imzalama (OV, bulut HSM) | SSL.com eSigner, Sectigo vb. | ≈ $220–600/yıl (+ eSigner ek ücretleri) | [SSL.com eSigner](https://ssl.com/guide/esigner-pricing-for-code-signing/), [Sectigo](https://sectigo.com/products/signing-certificates/code-signing). 1 Mart 2026'dan beri sertifika ömrü en fazla **460 gün** ([CA/B Forum CSC-31](https://cabforum.org/2025/11/17/ballot-csc-31-maximum-validity-reduction)), yani her yıl yenileme. |
| Azure Artifact Signing | — | (≈ $10/ay) **Türkiye uygun değil** | Public Trust yalnızca ABD, Kanada, AB ve İngiltere'deki kuruluşlar için ([Microsoft Q&A](https://learn.microsoft.com/en-us/answers/questions/2243504/trusted-signing-for-other-countries), [DevClass](https://www.devclass.com/security/2026/01/14/code-signing-windows-apps-may-be-easier-and-more-secure-with-new-azure-artifact-service/4079554)) **[2026 sonu itibarıyla genişleme görülmedi]** |
| EV sertifikası | — | Önerilmez | EV artık SmartScreen'i atlatmıyor ([Microsoft Learn](https://learn.microsoft.com/windows/apps/package-and-deploy/smartscreen-reputation)) |
| WiX OSMF | Gelir eşiği üstündeyse sponsorluk | $0 – ? | İç kullanımda gelir yoksa muhtemelen muaf. **ADR'de netleştirilmeli.** |
| Bağımsız güvenlik incelemesi | Tek seferlik | ₺ cinsinden teklif alınmalı | Bütçe ayrılmalı (G7) |

**Toplam:** R2 aşamasında ≈ **€25–80/ay**, R5'te yedek relay ile ≈ **€45–110/ay**. Buna ek olarak kod imzası ≈ **€200–600/yıl**.
**Karşılaştırma:** 3 eşzamanlı teknisyen için TeamViewer Corporate ≈ $2.760/yıl ([TeamViewer](https://teamviewer.com/de/pricing/buy-now/request-quote)).

**Neden Hetzner değil de Türkiye?** Relay içerik görmez, ama **IP adresi ve oturum meta verisi kişisel veridir**. Yurt dışında barındırmak KVKK m.9 kapsamında aktarım sayılabilir ve standart sözleşme + 5 iş günü içinde Kuruma bildirim gerektirebilir ([KVKK duyurusu](https://www.kvkk.gov.tr/Icerik/8043/Standart-Sozlesme-Bildirim-Modulu-Hakkinda-Kamuoyu-Duyurusu)). Türkiye'de barındırmak bu yükü kaldırır ve ürünün konumlandırmasıyla (PLAN §1) uyumludur. Hetzner daha ucuz ve olgun, ama Türkiye'de veri merkezi yok **[genel bilgi]**.

---

## 7. Hukuki notlar (KVKK) — avukata sorulacaklar

> Bu bölüm hukuki görüş değildir. Avukatla görüşürken kontrol listesi olarak kullanın.

1. **Roller:** Müşteri şirket *veri sorumlusu*, siz (BT hizmet sağlayıcı) *veri işleyen* misiniz? Yalnızca kendi müşterilerinize hizmet verirken mevcut BT hizmet sözleşmeniz bunu kapsıyor mu, yoksa ek bir **veri işleme sözleşmesi** gerekir mi? (PLAN Faz 9 bunu öngörüyor.)
2. **Hangi veriler işleniyor:** Oturum meta verisi (kim, ne zaman, hangi cihaz, IP, süre, bayt), bilgisayar adı, AD kullanıcı adı (S6-3/S6-4), teknisyen hesap bilgisi. **İçerik (görüntü, tuş, dosya) sunucuya gelmiyor** (Kural 4). Bu, risk değerlendirmesinde güçlü bir argüman.
3. **Saklama süresi:** Merkezi meta kayıt ve Olay Günlüğü kaydı ne kadar saklanmalı? Öneri: 1–2 yıl ve otomatik silme. Avukat ve müşteri sözleşmesiyle netleştirilmeli.
4. **Aydınlatma:** Son kullanıcıya (müşteri çalışanına) kim bilgi veriyor? Öneri: Onay penceresinde ve bantta kısa bir metin, ayrıca müşteriye hazır **aydınlatma metni şablonu**. Katılımsız erişimde çalışanın önceden bilgilendirilmesi kritik. Kurul, çalışan izlemesinde önceden bilgilendirmeyi belirleyici sayıyor ve işçi–işveren ilişkisinde açık rızayı zayıf bir dayanak olarak görüyor ([ikincil kaynak özeti](https://www.cottgroup.com/tr/mevzuat/item/kurumsal-e-posta-hesaplarinin-ve-is-yeri-iletisim-kanallarinin-denetlenmesine-iliskin-kvkk-ilke-karari-isverenlerin-yukumlulukleri)) **[asıl karar metni okunmalı]**.
5. **Oturum kaydı (ileride):** Kayıt görüntü içerir, yani çalışanın ekranındaki her şey (e-posta, sağlık verisi vb.) kayda girebilir. Avukata sorulacaklar: hukuki dayanak (meşru menfaat mi, açık rıza mı), her kayıtta görünür "Kaydediliyor" uyarısı ve reddetme hakkı, kaydın nerede ve şifreli tutulacağı, saklama süresi, erişim yetkisi. Mimari öneri: Kayıt **teknisyen tarafında**, şifreli tutulsun ve sunucuya hiç gitmesin (Kural 4 korunur).
6. **Yurt dışı aktarım:** Sunucular, e-posta sağlayıcısı (parola sıfırlama için), çökme raporu sunucusu ve yedekler **Türkiye'de** mi? Değilse standart sözleşme ve 5 iş günü içinde bildirim ([KVKK standart sözleşmeler](https://kvkk.gov.tr/Icerik/7991/Standard-Contracts)).
7. **Veri ihlali bildirimi:** Relay veya kontrol düzlemi ele geçirilirse kim, kime, ne sürede bildirim yapar (Kurul uygulamasında 72 saat **[genel bilgi]**)? `incident-response.md`'ye yazılmalı. 2026 için veri güvenliği yükümlülüğü ihlalinde idari para cezası aralığı ≈ **256.357 – 17.092.242 TL** ([KVKK ceza tutarları](https://www.kvkk.gov.tr/Icerik/8145/6698-sayili-kisisel-verilerin-korunmasi-kanunu-kapsaminda-idari-para-cezasi-tutarlari), [Mondaq](https://www.mondaq.com/turkey/data-protection/1729106/2026-y%C4%B1l%C4%B1nda-kvkk-kapsam%C4%B1ndaki-%C4%B0dari-para-cezas%C4%B1-tutarlar%C4%B1-g%C3%BCncellendi)).
8. **VERBİS:** Sizin ve müşterilerin kayıt yükümlülüğü var mı? (PLAN da teyit edilmesini istiyor.)
9. **İş sözleşmesi ve marka:** PLAN §2'deki iki "ilk hafta" maddesi hâlâ açık: işveren sözleşmesinde fikri mülkiyet/rekabet yasağı maddeleri ve "FoxiGate"/"FoxiDesk" için TÜRKPATENT araştırması. Ürünü satmayı düşünüyorsanız bu ikisi en büyük hukuki risk.
10. **Kripto ihracatı (kısa not):** Yalnızca standart TLS kullanıyor ve yalnızca Türkiye'de dağıtıyorsunuz. Pratikte sorun beklenmez. Yurt dışına satışta ayrıca bakılmalı **[genel bilgi]**.
11. **AnyDesk lisansı (bugün):** Ücretsiz sürüm yalnızca kişisel ve ticari olmayan kullanım içindir ([AnyDesk](https://anydesk.com/en/commercial-use)). Geçiş süresince ticari kullanım bir sözleşme riskidir.

---

## 8. Kararlar (ürün sahibinden beklenenler)

| # | Karar | Seçenekler | **Öneri** |
|---|---|---|---|
| K1 | FoxiDesk ne olacak? | (a) Yalnızca kendi 120 müşterimiz için iç araç (b) Baştan satılacak ürün | **(a), 12 ay.** Satış kararını pilot (R4) sonrasına bırakın. İç araç olunca firma doğrulama, ödeme ve kötüye kullanım masası gibi büyük işler ertelenir. Güvenlik kapıları (G1–G8) **yine de** zorunlu. |
| K2 | Müşteri yapısı | 120 ayrı şirket mi, kaçı AD'li, kaç teknisyen, aynı anda kaç oturum? | **Bilgi gerekli.** Merkezi cihaz listesinin tasarımı ("firma içinde müşteri grubu") ve kapasite buna bağlı. |
| K3 | Köprü çözüm | (a) AnyDesk 5.5.3 ücretsizle devam (b) Kısa süreli ücretli lisans (AnyDesk Standard / Splashtop SOS / ScreenConnect One) | **(b)**, FoxiDesk R5'e kadar. Lisans uyumu sağlanır ve güncel, desteklenen bir araç kullanılır. |
| K4 | Sıradaki faz | (a) Yeni özellik (S5-5/S5-6) (b) R0 + R1 güvenlik kapısı | **(b).** Sprint 6 bitince özellik dondurulsun. |
| K5 | Sunucular nerede? | (a) Türkiye VPS (b) Hetzner AB (c) Müşteri başına kendi sunucusu | **(a).** KVKK basitliği ve konumlandırma. Relay ve kontrol düzlemi **ayrı** makinelerde. |
| K6 | Kod imzalama | (a) OV + bulut HSM (b) EV (c) Azure Artifact Signing | **(a).** EV artık SmartScreen avantajı vermiyor. Azure, Türk şirketleri için uygun değil. Sertifika için **şirket** gerekir (şahıs şirketi yeterli olabilir; mali müşavire sorulmalı). |
| K7 | WiX | ADR ile MS-RL + OSMF istisnası | **Onayla**, şu koşulla: yalnızca derleme aracı, ürüne gömülü DTF/çalışma zamanı yok. Gelir eşiği ADR'ye yazılsın. |
| K8 | Depolama | JSON dosya (bugün) / SQLite (ADR-008) | **JSON ile devam** (R1–R4). SQLite'a 120+ firmadan sonra veya ticari aşamada geçilsin. |
| K9 | Domain yetkisi (S6-3) | NTLM'e düşmeye izin ver / verme | **Varsayılan: verme** (yalnızca Kerberos). İnternette asıl yol teknisyen sertifikası + GPO firma sabitleme (§4.3). |
| K10 | GPO firma sabitleme | Varsayılan açık / kapalı | **MSI ile kurulan müşteri cihazlarında varsayılan açık.** QuickSupport'ta zaten tek firmaya bağlı. |
| K11 | Gizlilik alternatifi (§4.4) | "Pencereyi teknisyenden gizle" / görünür girdi kilidi | **Pencere gizleme: evet. Girdi kilidi: pilot geri bildirimine göre.** Siyah ekran: hayır (Kural 1). |
| K12 | Oturum kaydı | v1'de yok / isteğe bağlı viewer tarafı | **R6'da**, avukat görüşünden sonra; viewer tarafında, şifreli, görünür uyarılı. |
| K13 | Çökme raporu | Kendi Go uç noktası (stdlib) / GlitchTip (ADR) / yok | **Kendi minimal uç noktası.** İsteğe bağlı, kişisel veri yok, Türkiye'de. Gerekirse sonra GlitchTip. |
| K14 | Kod dışı işler | — | **Bu ay:** iş sözleşmesi kontrolü, TÜRKPATENT araştırması ("FoxiGate" adı!), mali müşavirle şirket görüşmesi (kod imzası ve fatura için ön koşul). |

---

### Ek A — Güvenilirlik ve kalite mühendisliği önerileri (kısa)

- **Sürüm uyumluluğu:** PLAN §6 kuralı ("yeni istemci en az bir önceki protokol sürümüyle konuşur") CI'da test edilmeli: önceki etiketin exe'si ile yeni exe arasında uçtan uca test. Bunun için önce `v0.1.0` etiketi gerekir.
- **Windows'ta uçtan uca test:** Mevcut Windows CI + ekran görüntüsü altyapısı iyi bir temel. Eksik olan ikinci gerçek makine. Öneri: haftada bir, iki Hyper-V VM'de (Win10 + Win11, TR-Q, %150 DPI) otomatik betik.
- **Aşamalı yayın:** Manifest'e "yüzde" alanı ekleyin (cihaz ID özetine göre %10 → %50 → %100). Geri alma yolu: geri dönüş koruması nedeniyle eski sürüme dönülemez, düzeltme **ileri sürüm** olarak yayınlanır (`docs/release.md`).
- **Telemetri:** Varsayılan kapalı. Açılırsa yalnızca sayılar (fps, RTT, kodek, bağlantı türü), PLAN Faz 7.4 ile uyumlu.
- **AV/EDR yanlış pozitifleri:** Pilot öncesi Microsoft WDSI'ya imzalı ikililer gönderilmeli. Müşterilerdeki EDR'larda (Defender for Business, ESET vb.) izin listesi rehberi hazırlanmalı. Uzaktan erişim araçları EDR'ların özel olarak izlediği yazılım sınıfıdır ([CISA AA23-025A](https://www.cisa.gov/ncas/alerts/aa23-025a)).

### Ek B — Açık kaynak ve lisans notu

- RustDesk AGPL'dir. Kodu, protokol ayrıntısı ve UI metinleri kopyalanmaz (Kural 5). Fikir düzeyinde ilham serbesttir.
- MeshCentral'ın lisansı bu araştırmada doğrulanamadı **[doğrulanmadı]**. Kod alınmayacağı için önemi yok.
- FoxiDesk'in kendisi: `LICENSE` "tüm hakları saklıdır". İç kullanım kararıyla (K1) uyumlu. Protokol ve güvenlik belgelerini yayınlamak (PLAN §9) güven açısından yine önerilir.

### Kaynaklar (seçme)

AnyDesk olayı: https://anydesk.com/en/public-statement-2-2-2024 · https://www.bleepingcomputer.com/news/security/anydesk-says-hackers-breached-its-production-servers-reset-passwords/
ConnectWise: https://nvd.nist.gov/vuln/detail/CVE-2024-1709 · https://www.cisa.gov/news-events/alerts/2024/02/22/cisa-adds-one-known-exploited-vulnerability-catalog · https://www.helpnetsecurity.com/2025/06/11/connectwise-is-rotating-code-signing-certificates-what-happened/
Kötüye kullanım: https://www.cisa.gov/ncas/alerts/aa23-025a · https://microsoft.com/en-us/security/blog/2024/05/15/threat-actors-misusing-quick-assist-in-social-engineering-attacks-leading-to-ransomware
İmzalama: https://cabforum.org/2025/11/17/ballot-csc-31-maximum-validity-reduction · https://learn.microsoft.com/windows/apps/package-and-deploy/smartscreen-reputation · https://learn.microsoft.com/en-us/answers/questions/2243504/trusted-signing-for-other-countries
NTLM: https://techcommunity.microsoft.com/blog/Windows-ITPro-blog/advancing-windows-security-disabling-ntlm-by-default/4489526
NAT: https://arxiv.org/abs/2510.27500 · https://arxiv.org/abs/cs/0603074
KVKK: https://www.kvkk.gov.tr/Icerik/2053/Yurtdisina-Aktarim · https://www.kvkk.gov.tr/Icerik/8145/6698-sayili-kisisel-verilerin-korunmasi-kanunu-kapsaminda-idari-para-cezasi-tutarlari
Fiyatlar: https://rustdesk.com/pricing · https://screenconnect.com/pricing · https://teamviewer.com/de/pricing/buy-now/request-quote · https://www.g2.com/products/anydesk/pricing
WiX: https://docs.firegiant.com/wix/
