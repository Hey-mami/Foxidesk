# Güvenlik kontrol listesi (v0.1)

Her satır: kural/özellik → **nasıl doğrulandı** (test adı veya kod referansı) → durum.
Durum: ✅ doğrulandı · ⚠️ kısmen / elle doğrulanmalı / sonraki faz · ❌ açık bulgu.
Tehdit modeli ve bulgu ayrıntıları: [`threat-model.md`](threat-model.md). Son inceleme: S1-4.

Testleri çalıştırmak:
```bash
cd relay && go vet ./... && go test -race ./...
dotnet build FoxiDesk.sln
dotnet test app/FoxiDesk.Tests
dotnet list FoxiDesk.sln package --vulnerable --include-transitive
```

## A. PLAN.md §5 güvenlik kuralları

| # | Kural | Nasıl doğrulandı | Durum |
|---|---|---|---|
| 1 | Gizli mod yok; her zaman görünür gösterge | Kod incelemesi: `app/FoxiDesk.Desktop/Views/SessionBannerWindow.xaml(.cs)` (her zaman üstte, kapatılamaz, yeniden gösterilir), bildirim alanı balonu; elle: `docs/ELLE-TEST.md` §3. W-4 düzeltildi: her monitörde bant (`SessionBanners`), elle 3.7–3.9. | ✅ |
| 2 | Varsayılan: her bağlantıda onay | `HostSession.AskConsentAsync`; testler `Rejected_consent_closes_viewer_with_reason_and_audits`, `Consent_timeout_rejects`, `Input_clipboard_and_monitor_selection_before_consent_are_ignored`. S4-2 katılımsız erişim: varsayılan kapalı (`Default_config_is_disabled`), yalnızca servis modunda (`Unattended_denial_never_prompts_and_reports_one_reason` "no_service"), açmak yönetici ister (`--unattended-admin` yükseltilmiş değilse açılmaz; ayar dizini SYSTEM + Administrators), iki koşul (`Both_factors_are_required`), kilitleme (`Three_free_attempts_then_exponential_backoff`, `Ten_failures_lock_for_one_hour_and_survive_restart`), ajan yokken sessiz kabul yok (`Without_agent_consent_is_rejected_and_never_silently_granted`). | ✅ |
| 3 | Kendi kripto algoritması/protokolü yok | Kanal: `SslStream` (iç + dış TLS); imza: .NET/Go standart ECDSA; kod incelemesi (S1-4): elle birleştirilmiş şifreleme yok. | ✅ |
| 4 | Relay/kontrol düzlemi içerik görmez, loglamaz | İç TLS (`SecureChannel.cs`); testler `TestPairAndRelay1MiB` (yük logda yok), `TestUntrustedStringsAreNeverLogged`; `CoreLog` yalnızca istisna türü yazar. | ✅ |
| 5 | Başkasının kodu kopyalanmaz; bağımlılıklar ADR-006'ya uyar | `packages.lock.json` yalnızca ADR-006 listesindeki paketler; Go: yalnızca standart kütüphane (`relay/go.mod` require yok). Kaynak kökeni beyana dayalı. | ✅ |
| 6 | Sırlar repoya girmez | `git ls-files` + `git grep 'PRIVATE KEY'` + tüm geçmişte `*.pem/*.pfx/*.key/ids.json` araması: boş (S1-4). `.gitignore`: `*.pem *.pfx *.key ids.json relay/state/`. | ✅ |
| 7 | Her faz sonunda güvenlik özeti | Bu dosya + `threat-model.md` (S1-4). Her fazda tekrarlanmalı. | ⚠️ |
| 8 | İmza/güncelleme anahtarları donanımda/çevrimdışı | Henüz imza/güncelleme anahtarı yok (Faz 8). Relay anahtarı: 0600 zorunlu (`TestRejectsLooseKeyPermissions`). | ⚠️ |
| 9 | Ağdan gelen her girdi düşman | Boyut/biçim sınırları ve ayrıştırma testleri (`ProtocolTests`, `proto_test.go`), Go fuzz `FuzzHandshakeLine`, JPEG başlık denetimi (S1-4). C# ayrıştırıcıları için fuzz testi yok. | ⚠️ |
| 10 | Teknisyen hesaplarında 2FA | v0.1'de hesap yok (Faz 6). | ⚠️ |
| 11 | En az yetki; izinler ayrı; yalnızca izleme modu | Host tarafı zorlama: `Input_is_applied_only_with_control_permission`, `Clipboard_flows_both_ways_only_with_permission`; yalnızca izleme: `ViewOnly` testi. W-3 düzeltildi: onayda yalnızca görüntü varsayılan (elle 2.2b, 2.8b); W-1 düzeltildi: viewer panosu ayrı, varsayılan kapalı anahtar (elle 9.0–9.0e). | ✅ |
| 12 | Kötüye kullanıma sıfır tolerans; uyarı metni kaldırılamaz | `SecurityNotice.Text` sabit (`Views/Controls/Controls.cs`; bağlama/stil ile gizlenemez), onay penceresinde (`ConsentWindow.xaml`), ayarı yok; hesap kapatma Faz 6. | ✅ |

## B. Protokol ve uygulama güvenlik özellikleri

| Özellik | Nasıl doğrulandı | Durum |
|---|---|---|
| Relay SPKI pini (sabit zamanlı) | `RelayConnection.cs:72`; test `Wrong_relay_pin_is_rejected` | ✅ |
| Kayıt imzası relay pinine bağlı (tekrar oynatmaya karşı) | `host.go:132`, `RelayClient.cs:32`; test `TestWrongSignatureRejected` | ✅ |
| Kayıtta yalnızca kanonik P-256 SPKI | `host.go:114-118`; test `TestRegisterRejectsBadKeys` | ✅ |
| ID: 9 hane, `crypto/rand`; sid: 128 bit, tek kullanımlık | `idstore.go:122`, `session.go:191`; testler `TestAssignStableAndPersistent`, `TestSidIsSingleUse` | ✅ |
| TOFU: değişen host anahtarı reddedilir; kayıt yalnızca başarılı el sıkışmasından sonra; bozuk dosya "boş" sayılmaz | `SecureChannel.cs:52-91`, `FileKnownHosts.cs`; testler `Tofu_trusts_first_use_and_detects_changed_host_key`, `KnownHosts_corrupt_file_throws_instead_of_trusting_everything` | ✅ |
| Güvenlik kodu gerçek TLS sertifikalarından hesaplanır | Geri çağırmadaki değer el sıkışmasından sonra `RemoteCertificate` ile yeniden doğrulanır (`SecureChannel.cs:84,130,143`); testler `SecurityCode_matches_known_vectors`, `Accepted_session_streams_screen_with_matching_security_codes` | ✅ |
| Güvenlik kodunun kötü niyetli relay'e (ilk bağlantı MITM) direnci | 6 hane, taahhütsüz → önceden üretilmiş anahtar havuzuyla öğütülebilir (B-1) | ❌ |
| Karşılıklı TLS: host istemci sertifikası zorunlu | `SecureChannel.cs:106`; testler `Host_requires_a_client_certificate`, `Viewer_without_certificate_never_reaches_consent` (HELLO/onay/oturum yok, bağlantı kapanır), `Host_sees_only_identities_proven_in_the_handshake` — Linux/OpenSSL ve Windows/SChannel CI'da geçer (2026-12-01). TLS 1.3'te sertifikasız istemcinin el sıkışması kendi tarafında başarılı görünebilir; ret host'ta olur ve istemcinin ilk okuması düşer. Not: SChannel istemcisi `AllowTlsResume=true` iken aynı TargetHost için daha önce kullandığı sertifikayı kendiliğinden yeniden gönderir (tam el sıkışması + CertificateVerify, devam değil); host'un gördüğü kimlik yine o bağlantıda kanıtlanmıştır (`threat-model.md` §4.3). | ✅ |
| Yalnızca tam ECDSA P-256 kabul (brainpool/secp256k1/P-384/RSA ret) | `Spki.cs:54`; testler `Spki_check_accepts_only_exact_p256`, `Host_rejects_non_p256_client_even_if_tls_would_negotiate`, `Non_p256_peer_curve_is_rejected` | ✅ |
| Sertifika doğrulaması sırasında ağ isteği yok (AIA/CRL/OCSP) | `TlsPolicy.cs`; testler `Peer_certificate_aia_url_is_never_fetched_by_host`, `..._by_viewer`, `Relay_certificate_aia_url_is_never_fetched` — Linux ve Windows CI'da 0 istek (2026-12-01). Saldırgan ucu Go süreci (`TestSupport/evilpeer`): Windows'ta saldırganı .NET/SChannel ile oynatınca saldırganın KENDİ zincirini göndermek için lsass'ın yaptığı AIA isteği ölçümü kirletiyordu (kurban davranışı değil; kanıt `threat-model.md` §4.3). | ✅ |
| TLS yeniden anlaşma ve oturum devamı kapalı | `TlsPolicy.cs`; test `Inner_and_outer_tls_options_are_hardened` | ✅ |
| TLS sürümü ≥ 1.2 | Relay `server.go:59`; iç TLS işletim sistemi varsayılanı (.NET 10: TLS 1.2/1.3) | ✅ |
| Boyut sınırları (çerçeve 8 MiB, JSON 64 KiB, metin 4 KiB, pano 1 MiB, imleç 256², relay satırı 4 KB) | `FrameStream.cs:35`, `JsonModels.cs:113`, `Messages.cs`; testler `FrameStream_rejects_invalid_lengths`, `Oversized_json_is_rejected`, `Text_is_strict_utf8_and_bounded`, `Cursor_round_trips_and_validates`, `TestReadLineLimits`, `TestOversizedLineCloses` | ✅ |
| Viewer'da JPEG boyut bombası engeli | `JpegHeader.cs`, `ViewerSession.cs:148`; testler `Tiles_with_jpeg_size_different_from_rect_are_a_protocol_violation`, `Jpeg_header_rejects_malformed_and_unsupported` | ✅ |
| Host'ta izin zorlaması (onaydan önce ve izin dışı mesaj yok sayılır) | `HostSession.cs:281-320`; testler `Input_clipboard_and_monitor_selection_before_consent_are_ignored`, `Input_is_applied_only_with_control_permission`, `Clipboard_flows_both_ways_only_with_permission` | ✅ |
| Monitör indeksi sınırı | `Messages.DecodeSelectMonitor` (negatif ret), `HostSession.cs:365` (yalnızca listedeki) ; test `Select_monitor_switches_capture_and_resends_screen_info` | ✅ |
| Onay: varsayılan ret (Enter/Esc/kapatma = ret), 30 sn zaman aşımı, Kabul 1,5 sn gecikmeli | `ConsentWindow.xaml(.cs)` (IsDefault/IsCancel yalnızca Reddet'te), `ConsentViewModel.AcceptDelay`, `HostSession.cs`; Core zaman aşımı testi `Consent_timeout_rejects`; pencere davranışı elle (`ELLE-TEST.md`) ve CI duman testi | ✅ |
| Spam koruması: engelleme listesi, 3 ret → 10 dk | `ConsentPromptAdapter.cs:14-15,53,87`; elle test. Not: aynı mekanizma meşru desteği de 10 dk engelleyebilir (tasarım gereği). | ⚠️ |
| Her zaman görünen oturum bandı | `SessionBannerWindow.xaml.cs`: her `Screen.AllScreens` için bir bant açar, `DisplaySettingsChanged`'de yeniden oluşturur; hepsi her zaman üstte, odak çalmaz, kapatılamaz, "Bağlantıyı kes" içerir (W-4). Elle: `ELLE-TEST.md` 3.1–3.9 | ✅ |
| Onay penceresindeki ad temizlenir (RTL, sıfır genişlik, görünmez dolgu, aksan yığma, boşluk dolgusu) | `TextSanitizer.cs`; testler `Display_name_strips_spoofing_characters`, `Display_name_limits_stacked_marks_and_length`, `Sanitizer_rules`. W-5 düzeltildi: karşı tarafın metnini gösteren `Label`'larda `UseMnemonic = false`, ToolStrip durum metninde `Ui.EscapeMnemonic`; elle `TESTING.md` 2.14. | ✅ |
| İçerik loglanmaz (relay, Core, App) | Relay testleri (yukarıda); `CoreLog.cs` yalnızca tür adı; `AppLog`/denetim logu kod incelemesi | ✅ |
| Relay DoS sınırları (IP/64 başına hız + eşzamanlılık, toplam bağlantı tavanı, hedef ID başına, yeni ID oluşturma) | testler `TestConnectionRateLimit`, `TestConcurrentConnectionCap`, `TestGlobalConnectionCap`, `TestConnectRateLimits`, `TestBusy`, `TestNewIDRateLimitPerIP`, `TestNewIDRateLimitGlobal`, `TestKeyForAddr`, `TestHandshakeTimeout`, `TestSessionIdleTimeout` | ✅ |
| Relay anahtar dosyası 0600, durum dizini 0700, `ids.json` 0600 ve atomik | `certs.go:48,114,135`, `idstore.go:137-171`; testler `TestRejectsLooseKeyPermissions`, `TestOpenRejectsCorruptFiles`, `TestPersistFailureRollsBack` | ✅ |
| Cihaz anahtarı dışa aktarılamaz (CNG) | `CngDeviceIdentity.cs:65` kod incelemesi; Windows CI testi S1-2'de | ⚠️ |
| Test/Linux PFX dosyası 0600, bozuk dosyanın üzerine yazılmaz | `SoftwareDeviceIdentity.cs`; testler `LoadOrCreate_persists_the_same_key`, `LoadOrCreate_does_not_overwrite_corrupt_file` | ✅ |
| Viewer panosu teknisyenin açık rızasıyla paylaşılır | `Viewer/ViewerViewModel.cs`: `ClipboardShared` her oturumda kapalı başlar, host izni yoksa açılamaz; kapalıyken pano dinleyicisi yok, gelen metin uygulanmaz; host izni yoksa pasif (W-1). Elle: `ELLE-TEST.md` 9.0–9.0e | ✅ |
| Host adı onaydan önce sızmaz (varsayılan) | `AppSettings.DisplayName` varsayılanı boş (eski ayarlarda Windows kullanıcı adıyla aynıysa bir kez temizlenir); boş ad gönderilir (Core "?" yapar), viewer ad yerine ID gösterir. Ayarlar etiketi "Görünen ad (karşı tarafa gösterilir)" (W-6). Elle: `TESTING.md` 1.7, 2.15, 2.16 | ✅ |
| Denetim logu bütünlüğü / dosya izinleri | `JsonLinesAuditLog.cs`; W-7 ara çözüm: `%LocalAppData%\<Ürün>\audit.log` (kullanıcıya özel, başka yerel kullanıcı önceden oluşturamaz), `AppPaths.AuditFile`. Elle: `TESTING.md` 10.3. Makine geneli log + ACL Faz 8 | ✅ |
| Bağımlılık açıkları | `dotnet list package --vulnerable --include-transitive`: açık yok (S1-4, 2026-11-30). Go: bağımlılık yok; `govulncheck` CI'a S1-1 ile ekleniyor. | ✅ |

## Özet (S1-4)

| | ✅ | ⚠️ | ❌ |
|---|---|---|---|
| A. PLAN §5 kuralları (12) | 8 | 4 | 0 |
| B. Protokol/uygulama özellikleri (29) | 26 | 2 | 1 |
| **Toplam (41)** | **34** | **6** | **1** |

Açık ❌ satır: **B-1** (güvenlik kodu, protokol kararı gerekiyor). W-1, W-3, W-4, W-5, W-6, W-7 App tarafında düzeltildi; Windows'ta elle doğrulama `TESTING.md` adımlarıyla.

## S4-2 — Servis modu ve katılımsız erişim

| Özellik | Nasıl doğrulandı | Durum |
|---|---|---|
| Parola PBKDF2-SHA256 600 000, 16 bayt salt, 32 bayt | `Production_hash_is_pbkdf2_sha256_600k_with_16_byte_salt` (bağımsız PBKDF2 ile karşılaştırma) | ✅ |
| Sabit zamanlı karşılaştırma | Kod: `CryptographicOperations.FixedTimeEquals` (`UnattendedAccess.VerifyPassword`, `IsAllowed`); iki koşul her zaman hesaplanır | ✅ |
| Parola ≥ 12 karakter, loglanmaz/saklanmaz | `New_password_rules`, `Config_never_contains_the_password`, `Unattended_grant_skips_prompt_but_session_is_announced_and_audited` (denetimde parola yok), `Admin_view_model_enforces_password_and_both_factors` | ✅ |
| Kilit kalıcı | `Ten_failures_lock_for_one_hour_and_survive_restart` | ✅ |
| Katılımsız oturumda da bant | `SessionInfo.Unattended` → ajan bandı (`Service_proxy_runs_a_full_session_through_the_agent`: bant gösterilir/gizlenir); elle `docs/SERVIS-TEST.md` §4 | ⚠️ elle |
| SAS yalnızca kontrol izniyle ve host desteğiyle | `Sas_requires_host_capability_and_control_permission` | ✅ |
| UNATTENDED_AUTH yalnızca HELLO'da duyurulduysa | `Unattended_auth_without_announcing_it_is_a_protocol_violation` | ✅ |
| Kanal ACL'i yalnızca SYSTEM; SYSTEM olmayan istemci reddedilir | `Agent_pipe_acl_allows_only_system` (Windows CI) | ✅ |
| Ajan kimlik doğrulaması (pid/oturum) | `Agent_with_wrong_identity_is_dropped`; Windows: `AgentManager` `GetNamedPipeClientProcessId` | ✅ / ⚠️ elle |
| Makine kapsamlı CNG anahtarı, kullanıcı anahtarından ayrı ad, dışa aktarılamaz | `Machine_scope_cng_key_is_created_persisted_and_deleted`, `Machine_key_name_is_separate_from_user_key` | ✅ |
| Servis kur/başlat/durum/durdur/kaldır | `Service_install_start_status_stop_uninstall_smoke` (Windows CI, `FOXIDESK_SERVICE_SMOKE=1`) | ✅ |
| Veri dizini ACL'i | `Secure_directory_grants_only_system_and_admins`, duman testinde Users kuralı yok | ✅ |
| Oturum açma ekranı / UAC güvenli masaüstü görülebilir ve kontrol edilebilir | CI'da test edilemez → `docs/SERVIS-TEST.md` §3 | ⚠️ elle |
| UAC kapatılmaz | Kod incelemesi: `EnableLUA`/`ConsentPromptBehavior*` değerlerine dokunan kod yok; yalnızca `SoftwareSASGeneration` (kullanıcı onayıyla) | ✅ |

## S4-4 — Servis modunda en az yetki, H.264, kilitleme DoS'u

| Özellik | Nasıl doğrulandı | Durum |
|---|---|---|
| SYSTEM'de arayüz yok: onay paneli, bant, bildirim alanı, pano kullanıcı belirteciyle (`WTSQueryUserToken` + `CreateProcessAsUser`) çalışan `FoxiDesk.exe --session-ui` sürecinde | Kod: `SessionAgentLauncher.LaunchAsUser`, `AgentManager`; `--session-ui` SYSTEM olarak başlarsa reddeder; duman testi çalışan arayüz sürecinin sahibinin SYSTEM olmadığını denetler (konsol oturumu varsa) | ✅ / ⚠️ elle (`SERVIS-TEST.md` §0) |
| SYSTEM yakalama ajanı WPF'siz ve pencere açmaz (`FoxiDesk.Service.exe --session-capture`) | `Capture_agent_assemblies_do_not_reference_wpf` (meta veri: Service/Core/Windows derlemeleri WPF'e başvurmaz); duman testi çalışan yakalama sürecinin modüllerinde WPF yok ve sahibi SYSTEM (konsol oturumu varsa) | ✅ |
| Arayüz kanalı ACL'i: SYSTEM + yalnızca o kullanıcının SID'i, yalnızca okuma/yazma; izinsiz SID bağlanamaz; geniş gruplar reddedilir | `Ui_pipe_acl_grants_only_system_and_the_session_user` (Windows CI) | ✅ |
| Arayüz kanalında istemci pid + oturum doğrulaması | `AgentManager` (`GetNamedPipeClientProcessId/SessionId`), HELLO rol/pid/oturum: `Agent_with_wrong_identity_is_dropped`, `Ui_agent_on_capture_pipe_is_dropped_and_vice_versa` | ✅ / ⚠️ elle |
| Rol ayrımı: arayüz süreci yakalama/girdi isteyemez ve büyük kare gönderemez; SYSTEM yakalama süreci onay veremez/oturum kesemez | `Roles_have_disjoint_message_sets`, `Ui_link_rejects_frames_and_capture_link_rejects_ui_notifications`, `Ui_agent_rejects_capture_and_input_messages_from_service`, `Capture_agent_rejects_ui_messages_from_service`, `Capture_agent_alone_cannot_grant_consent` | ✅ |
| Onay varsayılan ret; kullanıcı yoksa ret (oturum açma ekranı) | `No_interactive_user_means_reject_without_prompt`, `Without_agent_consent_is_rejected_and_never_silently_granted`, `Capture_agent_alone_cannot_grant_consent` | ✅ |
| Bant hiç gizlenmez: kullanıcı oturum açınca hemen görünür; kullanıcı varken arayüz süreci 30 sn yoksa oturum kesilir | `Unattended_session_at_logon_screen_shows_banner_as_soon_as_ui_agent_connects`, `Session_ends_when_banner_process_is_gone_while_a_user_is_logged_on`; elle `SERVIS-TEST.md` §0 | ✅ / ⚠️ elle |
| Servis modunda H.264 (kodlama servis sürecinde; hata → JPEG) | Kod: `ProxyHostPlatform.Video` = `MfVideoEncoderFactory.Shared`; düşme yolu S4-1 testleri (`VideoEndToEndTests`); elle `SERVIS-TEST.md` §0.5 | ⚠️ elle |
| İzin listesinde olmayan cihaz kilidi tetikleyemez, PBKDF2 çalıştırmaz, diske yazdırmaz; cihaz başına tablo sınırlı | `Device_not_on_allowlist_cannot_lock_out_the_owner`, `Device_not_on_allowlist_is_rejected_without_running_pbkdf2`, `Per_device_failure_table_is_bounded_lru`, `Ten_failures_lock_for_one_hour_and_survive_restart` (izinli cihaz) | ✅ |
| Viewer'a tek neden kodu (`unattended_denied`) | `Unattended_denial_never_prompts_and_reports_one_reason` | ✅ |
| Kurulum yalnızca `.deps.json`'da listelenen uydu kaynaklarını kopyalar (`tr\…resources.dll`); `SatelliteResourceLanguages=en;tr` | `Installer_copies_only_files_listed_in_deps_json` | ✅ |
