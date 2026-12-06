# Devir notu: Sprint 7 performans (branch `faz/ci-s7-perf`)

Taban: `origin/faz/ci-s5-all`. `faz/3-urun`'a birleştirilmedi.

## Durum

| İş | Durum | Commit |
|---|---|---|
| Ölçüm temeli (1080p kodla/çöz profili, `PERF 1080p` satırları) | Bitti | e8cc991 |
| P1 VIDEO_STATS (0x19) + Ctrl+Shift+D ölçüm paneli + CSV | Bitti (CI: Desktop testlerinde 1 dengesiz hata, aşağıda) | aae16d2 |
| P2 `--latency-pattern` penceresi + `docs/HIZ-TESTI.md` | Bitti | 18deca6 |
| P3 Denetimde imleç yerel fare konumunda çizilir | Bitti (CI sonucu bekleniyordu) | de92cca |
| P4 Kodlayıcı: yalnızca istek üzerine anahtar kare, Sleep(1) yerine olay bekleme, timeBeginPeriod oturuma bağlı, düşük gecikme CODECAPI ayarları | Bitti (`faz/ci-s7-host`; donanım/asenkron yol CI'da sınanamaz — GPU yok) | 8153baa |
| P5 Uyarlanır uçuş penceresi clamp(bitrate×RTT/ortalama kare, 2, 8), varışta ACK, sınırlı kuyruklar | Bitti (`faz/ci-s7-host`; `FlightWindow`, ViewerSession'da VIDEO_FRAME ACK'ı işleyiciden önce) | 8153baa, 2050e90 |
| P6 Viewer: ayrı çözme iş parçacığı, yalnızca en yeni kare, tampon yeniden kullanımı | Başlanmadı |  |
| P7 60 fps (donanım) / 30 (yazılım/JPEG), kirli bölge NV12, ScreenFeed kilidi dışında kodlama | Bitti (`faz/ci-s7-host`; `IVideoEncoder.Stage/EncodeStaged`, `Nv12Frame`) | 8153baa |
| Faz sonu: CHANGELOG.md, docs/NEXT.md, güvenlik özeti | Yapılmadı |  |

## Bilinen CI durumu

- P1 çalıştırması (47628234927): Linux/Go yeşil; Windows'ta yalnızca
  `CollabUiTests.Viewer_collab_samples_load_and_render(state: "chat")` düştü —
  `AnnotationPalette.InitializeComponent` içinde `PackagePart.IsStreamClosed` NullReferenceException
  (WPF XAML kaynak yüklemesi, paralel STA test iş parçacıkları arasında yarış). Kodla ilgisiz görünüyor;
  tekrar olursa Desktop.Tests'te paralelliği kapatmak (`[assembly: CollectionBehavior(DisableTestParallelization = true)]`) önerilir.
- Taban (önce) ölçümleri, run 47627590188 (yazılım MS kodlayıcı, GPU yok):
  1080p kodlama ortanca 16,1 / p95 22,5 / en çok 25,3 ms; çözme ortanca 18,5 / p95 26,5 / en çok 28,5 ms;
  60 kare, 1 anahtar kare, 2070 KiB, Gen2 GC 21, ayrılan bellek 478 MiB.
- P4/P5/P7 sonrası, run 47631905406 (`faz/ci-s7-host`, tüm işler yeşil; yazılım MS kodlayıcı, GPU yok):
  tam kare kodlama (Stage(tümü)+Encode) ortanca 14,4 / p95 20,9 / en çok 28,4 ms; çözme 17,1 / 27,1 / 29,4 ms;
  60 kare, 1 anahtar kare, 2092 KiB. Artımlı yol (64 px bant): Stage (kilit altında) ortanca 0,3 / p95 0,3 ms,
  EncodeStaged (kilit dışında) ortanca 7,2 / p95 10,1 ms. Kodlayıcı ayarları: `scenario=ok vbv=ok gop=600s`.
  Donanım kodlayıcı ve asenkron MFT olay iş parçacığı CI'da sınanamaz (GPU yok) — gerçek makinede ölçülmeli.

## Kalan işler için notlar

- P4: `app/FoxiDesk.Windows/Encode/MfH264Encoder.cs` (satır ~100 GOP clamp 0.5–10 sn; ~296/308 `Thread.Sleep(1)`),
  `HostSession.Video.cs` ~152 `KeyframeAfterStall` koşulu kaldırılacak; yeni CsWin32 API'leri `NativeMethods.txt`'e eklenmeli
  (CODECAPI_AVEncCommonBufferSize, CODECAPI_AVScenarioInfo, timeBeginPeriod/timeEndPeriod). Reddedilen ayarlar tolere edilmeli.
- P5: `VideoEndToEndTests` uçuşta en çok 2 kare varsayıyor; pencere değişince güncellenmeli.
- P6: `MfH264Decoder.cs` her karede `new byte[w*h*4]` ayırıyor (~8 MB/kare); havuz gerekli.
- P7: ikili kodlayıcı arayüzü (Stage kilit altında, Encode kilit dışında); `Nv12Converter` bölge dönüşümü
  tam dönüşümle bayt-bayt eşit olmalı (Linux testi).

## Doğrulama

```bash
cd relay && go vet ./... && go test -race ./...
dotnet build FoxiDesk.sln
dotnet test app/FoxiDesk.Tests
gh run list --branch faz/ci-s7-perf
```
Windows'ta: viewer'da Ctrl+Shift+D → ölçüm paneli; `FoxiDesk.exe --latency-pattern`; adımlar `docs/HIZ-TESTI.md`.
