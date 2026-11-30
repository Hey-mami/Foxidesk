# FoxiDesk

Uçtan uca şifreli, kendi relay sunucumuzdan geçen uzaktan destek yazılımı.

- Plan: [PLAN.md](PLAN.md) · Uygulama rehberi: [docs/YOL-HARITASI.md](docs/YOL-HARITASI.md)
- Protokol: [docs/protocol.md](docs/protocol.md) · Durum: [docs/NEXT.md](docs/NEXT.md)

## Derleme
```bash
cd relay && go build -o foxidesk-relay . && cd ..
dotnet build FoxiDesk.sln
```
