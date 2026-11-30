# ADR-002: Kalıcı cihaz kimliği
**Durum:** Kabul edildi

Her kurulum bir ECDSA P-256 anahtarı üretir. Windows'ta CNG'de **dışa aktarılamaz** kalıcı anahtar; test/Linux'ta yazılım anahtarı (PFX). Relay kaydı imzalı challenge ile yapılır; relay hiçbir sır görmez. ID = relay'in açık anahtara bağladığı 9 haneli rastgele sayı.
