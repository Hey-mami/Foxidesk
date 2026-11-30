// GEÇİCİ GÖVDELER — bkz. docs/core-api.md
#pragma warning disable CA1822, IDE0060
using FoxiDesk.Core.Platform;

namespace FoxiDesk.Core.Screen;

public sealed class TileDiffer
{
    public TileDiffer(int tileSize = 64) => throw new NotImplementedException();
    public IReadOnlyList<PixelRect> FindChanged(CapturedFrame frame) => throw new NotImplementedException();
}
