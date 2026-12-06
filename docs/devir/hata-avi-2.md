# İkinci hata avı (2026-12-06) — bulgular ve durum

İnceleme: bağımsız, salt okunur (faz/3-urun @ 0d8f5f8). Kapsam dışı: video kodlama/çözme (S7 dalları).
Düzeltmeler: dal `faz/ci-hunt2` (geliştirici ajan), sonra faz/3-urun'a birleşir.

| # | Önem | Bulgu | Yer |
|---|---|---|---|
| 1 | Yüksek | Viewer, host'un gönderdiği SPN'i denetlemeden Kerberos bileti üretiyor (bilet aktarma riski) | Core/Net/ViewerSession.DomainAuth.cs |
| 2 | Orta | Uygulamada ad yayını ilke değişince güncellenmiyor (W-6) | Desktop/Services/AppHost.cs PollPolicy |
| 3 | Orta | Çoklu izleyicide çizim katmanları üst üste → %50 üstü kararma (Kural 1) | Desktop/Services/HostCollab.cs |
| 4 | Orta | İlke sohbet/çizimi kapatınca bantta düğmeler görünüyor | HostCollab.cs |
| 5 | Orta/düşük | İlke katılımsızı yasaklayınca yönetici penceresi kapatmaya da izin vermiyor | UnattendedAdminViewModel |
| 6 | Orta/düşük | Her denetim kaydında tam ilke okuma + ad→SID çevirisi (UI donması) | AppHost/HostService EventLogAuditLog |
| 7 | Düşük | Servis modunda "Dosya gönderebilir" sunuluyor ama her zaman reddediliyor | HostSession.cs / .Files.cs |
| 8 | Düşük | Meşgul/arayüz yok durumları "reddedildi" bildiriliyor | HostToolsUi, WindowsSessionTools |
| 9 | Düşük | Ana pencere ilkeye rağmen "Katılımsız AÇIK" diyor | AppHost.cs |
| 10 | Düşük | İlke DWORD yorumu iki okuyucuda farklı; görünüm (64 bit) farklı | HostPolicy / ManagedPolicyRegistrySource |
| 11 | Düşük | Host NTLM ilkesi açıkken yalnızca-Kerberos teknisyen bağlanamıyor | DomainUnattendedAccess |
| 12 | Düşük | DisableIncoming açıkken HELLO'da host adı sızıyor | HostSession.cs |
| 13 | Düşük | RestartHostAsync istisnası sessizce düşüyor, kart "Başlatılıyor"da kalır | AppHost.cs |

Temiz bulunanlar: ilke yaptırım sırası, DomainUnattendedAccess, EndpointBinding, Olay Günlüğü biçimi, adla bağlanma,
dosya yol güvenliği, girdi bırakma, çoklu oturum yarışları, servis bant bekçisi, async void kullanımları.
