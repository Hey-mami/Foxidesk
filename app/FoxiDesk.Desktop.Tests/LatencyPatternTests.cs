using System.Windows.Media;
using FoxiDesk.Desktop.Measure;

namespace FoxiDesk.Desktop.Tests;

/// <summary>S7 (P2): gecikme deseninin sayaç ve kare rengi kuralları.</summary>
public class LatencyPatternTests
{
    [Theory]
    [InlineData(0, "000000")]
    [InlineData(1, "000001")]
    [InlineData(52_310, "052310")]
    [InlineData(1_000_001, "000001")]
    public void Counter_is_six_digit_milliseconds(long ms, string text) => Assert.Equal(text, LatencyPatternWindow.FormatCounter(ms));

    [Fact]
    public void Box_flashes_every_500ms_and_turns_red_after_click()
    {
        Assert.Equal(Colors.White, LatencyPatternWindow.BoxColor(0, -1));
        Assert.Equal(Colors.White, LatencyPatternWindow.BoxColor(499, -1));
        Assert.Equal(Colors.Black, LatencyPatternWindow.BoxColor(500, -1));
        Assert.Equal(Colors.White, LatencyPatternWindow.BoxColor(1000, -1));
        Assert.Equal(Colors.Red, LatencyPatternWindow.BoxColor(600, 800));
        Assert.Equal(Colors.Black, LatencyPatternWindow.BoxColor(800, 800));
    }
}
