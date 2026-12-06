# Devir notu (başka bir Claude oturumu/hesabı için)

Son güncelleme: 2026-12-06 (2. oturum). Bu dosya, işi başka bir oturumun kaldığı yerden sürdürmesi içindir.
Önce oku: `CLAUDE.md`, `PLAN.md` (§5 güvenlik kuralları pazarlık konusu değil), `docs/TEAM.md`, `docs/BACKLOG.md`.

## Ürün sahibi hakkında
- Türkçe konuşur, yazılıma yeni başlıyor: kısa, sade açıklama; kopyala-yapıştır komutlar.
- Telefondan takip ediyor olabilir.
- Commit yazarı `Claude <noreply@anthropic.com>`; her commit push edilir. Commit mesajlarında model adı geçmez.

## Kararlar
- Önce şirket içi kullanım. Yönetimi (teknik ekip) ikna etmek için istemci kusursuz olmalı.
- Sıra:
  1. Hız (Sprint 7).
  2. İkinci bağımsız hata avı.
  3. Görünüm cilası (ekran görüntüsü + düzen raporu).
  4. Arkadaş testi (yerel ağ exe).
  5. Teknik sunum + canlı demo senaryosu.
- Domain işleri (S6-1/2/3/4) sürüyor ama öncelik istemci kalitesinde.
- Kerberos-only: NTLM'e düşme varsayılan olarak kapalı. Domain grubu yalnızca müşteri ağı/VPN içindir; internetten erişim ileride teknisyen sertifikasıyla.
- WiX (MSI) onaylandı. ADR-008 yazılmalı; lisans (OSMF ücreti) ürün sahibine sorulmalı.
- Gizlilik/kara ekran modu YOK (Kural 1).

## Dallar
| Dal | Durum |
|---|---|
| `faz/3-urun` | Entegrasyon dalı. Sprint 5 + S6-0 + S6-1..S6-4 + **Sprint 7 hız (P1–P7)** + **ikinci hata avı (13 bulgu)** birleşti. Exe: Actions → son yeşil koşu → `FoxiDesk-Desktop-win-x64` |
| `faz/ci-s7-perf`, `faz/ci-s7-host`, `faz/ci-s7-viewer`, `faz/ci-hunt2`, `faz/ci-s6-msi`, `faz/ci-s6-ad` | faz/3-urun'a birleştirildi (artık kullanılmıyor) |
| `faz/ci-eski-arayuz` | Eski WinForms arayüzü (`FoxiDesk.App`) kaldırıldı; tek arayüz `FoxiDesk.Desktop`. CI yeşilse faz/3-urun'a birleşir |
| `faz/ci-s3-6`, `faz/ci-s3-8` | Sunucu tarafı, durduruldu (WIP). Ürün sahibi: şimdilik sunucu kurulmayacak, öncelik istemci exe'si |

## Sıradaki
1. Ürün sahibinin iki bilgisayarda denemesi (docs/HIZLI-TEST.md, docs/HIZ-TESTI.md). Donanım kodlayıcı, gerçek domain elle.
2. Duman testi (CI `duman (iki kopya)`, `.github/scripts/duman-iki-ornek.ps1`) hazır; exe yayını ona bağlı. İleride: ekranın
   gerçekten geldiğini piksel düzeyinde doğrula (fare tıklaması artık gönderiliyor, bkz. 5).
3. Görünüm cilası → arkadaş testi → teknik sunum (BACKLOG "Karar notu").
4. Kalan kararsız testler (yeniden koşturmada geçti): FileBrowseTests.Limits_busy_truncation_and_oversize,
   DomainAuthWindowsTests.Event_log_writes_metadata (EventLog Access denied), LanTests.Discovery_announce_is_seen_and_expires,
   SchannelInnerTlsTests.Cng_host… ve EndToEndTests.Select_monitor… (tanılama eklendi, neden henüz görülmedi).
   Windows CI artık test projelerini sırayla koşturuyor (-m:1).
5. Duman testi eklemeleri: Reddet yolu, izinli kabul, fare (hareket + Not Defteri'ne tıklama) ve dosya gönderme
   (SHA256) TAMAM (`faz/ci-duman2`). Kalan: klavye (aynı masaüstünde döngü yapar; ayrı makine/oturum gerekir),
   ekranın piksel düzeyinde geldiğini doğrulama, 10 dk uzun oturum, MSI/servis sürümüyle duman.
6. Ürün kararı bekleyen: S7 P5 kuyruk yaşı payı (50 ms) gerçek ağ titreşiminde pencereyi 2'de tutabilir — gerçek ağda ölç.

## Birleştirme notu (S6-msi + S6-ad)
- İlke değer adları tek yerde: `PolicyNames` (Core/Policy/HostPolicy.cs). Genel ilkeler `RegistryPolicySource` + `HostPolicy`;
  domain/Olay Günlüğü `ManagedPolicyRegistrySource` + `ManagedPolicy`. Ad yayını değeri: `AllowLanNameBroadcast`.
- `AllowUnattended=0` iken domain erişimi de verilmez (HostAgent).
- MSI `util:EventSource` ile Olay Günlüğü kaynağını kaydeder; CI duman testi denetler.

## Nasıl devam edilir
1. `git fetch origin`. Yarım dalların her birinde devir notunu oku, işi bitir.
2. CI'ı yeşile getir (`gh run list --branch <dal>`; iş logları `gh api repos/Hey-mami/foxidesk/actions/jobs/<id>/logs`).
3. İncele ve `faz/3-urun`'a birleştir. Önerilen sıra:
   1. s7-perf
   2. s6-msi
   3. s6-ad

   Birleştirmede çakışma beklenen yerler: `HostSession.cs`, `AppHost.cs`, `ScreenshotRunner.cs`, `CHANGELOG.md`, `docs/protocol.md`.
   Her birleştirmeden sonra:
   ```bash
   dotnet build FoxiDesk.sln -c Release -p:EnableWindowsTargeting=true
   dotnet test app/FoxiDesk.Tests -c Release
   ```
4. Sonra ikinci hata avı: bağımsız, salt okunur inceleme (Core + Windows + Desktop). Ardından bulguların düzeltilmesi.
5. İki hesap aynı anda aynı dala yazmasın: bir oturum çalışırken diğeri dursun.

## Ar-Ge raporları
- `docs/arge/hiz-akicilik.md`: darboğazlar ve Sprint 7 planı.
- `docs/arge/genel.md`: rakipler, MSP gereksinimleri, güvenlik kapısı (S3-8 CA anahtarı şifreleme → S3-7 B-1), altyapı/maliyet, KVKK, kararlar K1–K14.
