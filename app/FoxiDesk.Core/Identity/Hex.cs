namespace FoxiDesk.Core.Identity;

/// <summary>Küçük harfli onaltılık (hex) kodlama.</summary>
public static class Hex
{
    public static string Lower(ReadOnlySpan<byte> b) => Convert.ToHexStringLower(b);
}
