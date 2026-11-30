# ADR-001: Uçtan uca kanal = iç TLS
**Durum:** Kabul edildi (kullanıcı onayı: pratiklik + güvenlik)

**Karar:** Relay eşleştirmesinden sonra aynı bayt akışı üzerinde ikinci bir TLS (`SslStream`) kurulur. Viewer istemci, host sunucudur; iki taraf da cihaz sertifikası sunar. Doğrulama SPKI SHA-256 ile (TOFU + güvenlik kodu).

**Neden:** ECDH+HKDF+AesGcm'yi elle birleştirmek kendi protokolümüzü yazmak demektir (nonce, yön anahtarları, replay, yeniden anahtarlama). TLS bunları denetlenmiş şekilde çözer ve .NET'te hazırdır (Kural 3).

**Sonuç:** Windows 10'da TLS 1.2, Windows 11'de TLS 1.3 (+ uygun güncellemelerle post-kuantum hibrit). Kod miktarı azalır.
