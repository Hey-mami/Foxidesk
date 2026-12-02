# ADR-004: Görüntü kodlama
**Durum:** Kabul edildi

Faz 2: 64×64 karo farkı + JPEG (`jpeg-tiles`). Faz 7: Media Foundation H.264. HELLO içinde `caps.codecs` ile pazarlık baştan vardır.

**Faz 7 (S4-1) uygulaması:** `h264` kodeği (VIDEO_CONFIG 0x16, VIDEO_FRAME 0x17, KEYFRAME_REQ 0x18; docs/protocol.md §4.3).
Host: Media Foundation H.264 MFT (önce donanım, olmazsa Windows yazılım kodlayıcı), düşük gecikme, CBR, GOP ≈ 2 sn, B-kare yok;
BGRA → NV12 CPU'da (Y düzlemi vektörlü). Viewer: MF H.264 çözücü (düşük gecikme, VT_UI4). Yazı netliği için hibrit mod
(durgun ekranda yüksek kaliteli JPEG karolar). `jpeg-tiles` her zaman yedek. Yeni bağımlılık yok (Media Foundation işletim
sistemi parçası; CsWin32 zaten onaylı). GPU'da sıfır kopya (`ID3D11VideoProcessor`) sonraya bırakıldı.
