using System.Text.Json;

namespace FoxiDesk.Core;

/// <summary>brand/brand.json içeriği. Ürün adı kodda hiçbir yerde elle yazılmaz.</summary>
public static class Brand
{
    private static readonly Lazy<JsonElement> Root = new(() =>
    {
        using var s = typeof(Brand).Assembly.GetManifestResourceStream("brand.json")
            ?? throw new InvalidOperationException("brand.json gömülü kaynak olarak bulunamadı.");
        using var doc = JsonDocument.Parse(s);
        return doc.RootElement.Clone();
    });

    public static string ProductName => Root.Value.GetProperty("productName").GetString()!;
    public static string CompanyName => Root.Value.GetProperty("companyName").GetString()!;
    public static string Color(string name) => Root.Value.GetProperty("colors").GetProperty(name).GetString()!;
}
