# ADR-006: Bağımlılık politikası
**Durum:** Kabul edildi

Varsayılan standart kütüphane. Go: yalnızca stdlib (geliştirici araçları hariç). .NET onaylı paketler: `Microsoft.Windows.CsWin32`, `Microsoft.Extensions.Hosting.WindowsServices`, `Microsoft.NET.Test.Sdk`, `xunit`, `xunit.runner.visualstudio`. İzinli lisanslar: MIT, BSD, Apache-2.0, ISC. Yasak: GPL, AGPL, SSPL ve ticari kullanımda ücret isteyen lisanslar (ör. ImageSharp). Yeni paket = yeni ADR.

**Ek (ADR-008):** Derleme aracı olarak WiX Toolset 5.0.2 (`WixToolset.Sdk`, `WixToolset.Firewall.wixext`, `WixToolset.Util.wixext`; MS-RL) onaylıdır. WiX 6+ (ücretli OSMF sözleşmesi) bu onaya dahil değildir.
