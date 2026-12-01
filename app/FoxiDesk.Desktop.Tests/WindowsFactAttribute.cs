namespace FoxiDesk.Desktop.Tests;

/// <summary>Yalnızca Windows'ta çalışan test. Başka işletim sistemlerinde atlanır (Skip).</summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
public sealed class WindowsFactAttribute : FactAttribute
{
    public WindowsFactAttribute()
    {
        if (!OperatingSystem.IsWindows())
            Skip = "Yalnızca Windows'ta çalışır.";
    }
}

/// <summary>Yalnızca Windows'ta çalışan veri tabanlı test.</summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
public sealed class WindowsTheoryAttribute : TheoryAttribute
{
    public WindowsTheoryAttribute()
    {
        if (!OperatingSystem.IsWindows())
            Skip = "Yalnızca Windows'ta çalışır.";
    }
}
