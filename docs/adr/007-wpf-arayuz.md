# ADR-007: Masaüstü arayüzü WPF ile yeniden yazılır
**Durum:** Kabul edildi (ürün sahibi kararı, 2026-12-01)

**Bağlam:** WinForms arayüzü işlevsel ama eski görünümlü; ürün sahibi "kullanıcı dostu ve modern" bir arayüz istiyor. Hedef kullanıcıların bir kısmı (destek alan son kullanıcı) teknik değil.

**Karar:** `FoxiDesk.App` (WinForms) yerine **WPF** tabanlı yeni bir masaüstü uygulaması yazılır. WPF .NET'in Windows masaüstü paketinde gelir, **yeni bağımlılık gerektirmez** (ADR-006 korunur). MVVM elle yazılır (dış MVVM kütüphanesi yok). `FoxiDesk.Core` ve `FoxiDesk.Windows` değişmez; yalnızca ekranlar yeniden yazılır. WinForms'taki tüm güvenlik davranışları (onay penceresi kuralları, her zaman görünen bant, izinler, varsayılan reddet) birebir taşınır.

**Sonuç:** Açık/koyu tema, yuvarlak köşeler, her DPI'da keskin vektör çizim. Yalnızca Windows (macOS/Linux viewer ileride ayrı karar). Arayüz CI'da otomatik ekran görüntüsüyle doğrulanır.

**Güncelleme (2026-12-06):** Geçiş tamamlandı. Eski WinForms arayüzü (`FoxiDesk.App`) kod tabanından ve CI paketlerinden kaldırıldı; yeni özellikler (sohbet, çizim, grup ilkesi, etki alanı kimliği, S7 hız işleri) yalnızca WPF'te vardı ve eski exe yönetici ilkelerini okumuyordu. Kod git geçmişinde durur.
