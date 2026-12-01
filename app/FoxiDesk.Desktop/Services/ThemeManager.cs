using System.ComponentModel;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace FoxiDesk.Desktop.Services;

/// <summary>
/// Tema ve vurgu rengini çalışma anında uygular (design.md v2 §3, §9). App.xaml'daki birleştirilmiş sözlük yuvaları:
/// [0] renk belirteçleri (Tokens.Light / Tokens.Dark / yüksek karşıtlık), [1] vurgu fırçaları, [2] Controls.xaml.
/// "Sistem" seçiliyse Windows'un <c>AppsUseLightTheme</c> değerini izler; yüksek karşıtlıkta SystemColors kullanılır.
/// Vurgu yalnızca etkileşim renklerini değiştirir; tehlike/uyarı/güvenlik kutusu renkleri sabittir (§8 kural 16).
/// </summary>
public static class ThemeManager
{
    private const int ColorsSlot = 0;
    private const int AccentSlot = 1;
    private static Application? _app;
    private static bool _watching;

    public static ThemeChoice Theme { get; private set; } = ThemeChoice.System;
    public static AccentChoice Accent { get; private set; } = AppSettings.DefaultAccent;
    public static bool IsDark { get; private set; }
    public static bool IsHighContrast { get; private set; }

    /// <summary>Tema/vurgu/yüksek karşıtlık değişince (UI iş parçacığında).</summary>
    public static event Action? Changed;

    /// <param name="watchSystem">Windows tema/karşıtlık değişikliklerini izle (ekran görüntüsü modunda kapalı).</param>
    public static void Initialize(Application app, ThemeChoice theme, AccentChoice accent, bool watchSystem)
    {
        _app = app;
        if (watchSystem && !_watching)
        {
            _watching = true;
            SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
            SystemParameters.StaticPropertyChanged += OnSystemParameterChanged;
            app.Exit += (_, _) =>
            {
                SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged; // statik olay: abonelik kalırsa sızar
                SystemParameters.StaticPropertyChanged -= OnSystemParameterChanged;
            };
        }
        Apply(theme, accent, watchSystem && SystemParameters.HighContrast);
    }

    public static void Apply(ThemeChoice theme, AccentChoice accent) => Apply(theme, accent, _watching && SystemParameters.HighContrast);

    private static void Apply(ThemeChoice theme, AccentChoice accent, bool highContrast)
    {
        if (_app == null) return;
        Theme = theme;
        Accent = accent;
        IsHighContrast = highContrast;
        IsDark = theme switch
        {
            ThemeChoice.Dark => true,
            ThemeChoice.Light => false,
            _ => SystemPrefersDark(),
        };

        var merged = _app.Resources.MergedDictionaries;
        ResourceDictionary colors;
        ResourceDictionary accentBrushes;
        if (highContrast)
        {
            colors = HighContrastColors();
            accentBrushes = new ResourceDictionary();
        }
        else
        {
            colors = Load(IsDark ? "Themes/Tokens.Dark.xaml" : "Themes/Tokens.Light.xaml");
            accentBrushes = AccentBrushes(accent, IsDark);
        }
        merged[ColorsSlot] = colors;
        merged[AccentSlot] = accentBrushes;
        Changed?.Invoke();
    }

    private static ResourceDictionary Load(string path) =>
        new() { Source = new Uri($"/FoxiDesk;component/{path}", UriKind.Relative) };

    /// <summary>Seçilen vurgunun Light/Dark alt kümesinden Brush.Accent* fırçaları.</summary>
    public static ResourceDictionary AccentBrushes(AccentChoice accent, bool dark)
    {
        var raw = Load($"Themes/Accents/{accent}.xaml");
        var t = dark ? "Dark" : "Light";
        Color C(string n) => (Color)raw[$"Accent.{t}.{n}"];
        SolidColorBrush B(Color c)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }
        var fill = C("Fill");
        var text = C("Text");
        var mark = C("Mark");
        return new ResourceDictionary
        {
            ["Brush.Accent"] = B(mark),
            ["Brush.AccentFill"] = B(fill),
            ["Brush.AccentFillHover"] = B(C("FillHover")),
            ["Brush.OnAccent"] = B(Colors.White), // birincil düğme metni her iki temada beyaz (§3.3)
            ["Brush.AccentText"] = B(text),
            ["Brush.AccentSubtle"] = B(C("Subtle")),
            ["Brush.AccentSubtleText"] = B(C("SubtleText")),
            ["Brush.Focus"] = B(dark ? text : fill), // odak: açıkta fill, koyuda text (§3.3)
            ["Brush.AccentGlow"] = B(Color.FromArgb(0x4D, mark.R, mark.G, mark.B)),
        };
    }

    /// <summary>Yüksek karşıtlık: aynı anahtarlar → SystemColors (§7). Gölge, saydamlık ve vurgu kapanır.</summary>
    private static ResourceDictionary HighContrastColors()
    {
        var d = Load("Themes/Tokens.Light.xaml"); // ölçüler ve yazı tipi anahtarları için taban
        void Set(Brush b, params string[] keys)
        {
            foreach (var k in keys) d[k] = b;
        }
        Set(SystemColors.WindowBrush, "Brush.Bg", "Brush.Surface", "Brush.Surface2", "Brush.Pane", "Brush.Sidebar", "Brush.SidebarMaterial", "Brush.ToolbarMaterial",
            "Brush.Field", "Brush.ButtonBg", "Brush.SegBg", "Brush.NoticeBg", "Brush.InfoBg", "Brush.SuccessBg", "Brush.WarningBg",
            "Brush.DangerBg", "Brush.HudBg");
        Set(SystemColors.WindowTextBrush, "Brush.Text", "Brush.Text2", "Brush.Border", "Brush.Separator", "Brush.BorderStrong",
            "Brush.ButtonEdge", "Brush.NoticeEdge", "Brush.NoticeIcon", "Brush.NoticeText", "Brush.Success", "Brush.Warning",
            "Brush.WarningText", "Brush.Info", "Brush.DangerText", "Brush.DangerBgText", "Brush.HudText", "Brush.HudText2");
        Set(SystemColors.GrayTextBrush, "Brush.Text3");
        Set(SystemColors.HighlightBrush, "Brush.Accent", "Brush.AccentFill", "Brush.AccentFillHover", "Brush.Focus", "Brush.Danger",
            "Brush.DangerHover", "Brush.SegOn", "Brush.AccentSubtle", "Brush.AccentGlow");
        Set(SystemColors.HighlightTextBrush, "Brush.OnAccent", "Brush.OnDanger", "Brush.AccentText", "Brush.AccentSubtleText");
        Set(Brushes.Transparent, "Brush.Hover", "Brush.Pressed", "Brush.ButtonShade", "Brush.Scrim");
        d["Shadow.Opacity"] = 0.0;
        return d;
    }

    /// <summary>HKCU\…\Themes\Personalize\AppsUseLightTheme = 0 ise koyu.</summary>
    public static bool SystemPrefersDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int v && v == 0;
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or System.IO.IOException)
        {
            return false;
        }
    }

    /// <summary>Saydamlık efektleri açık mı (EnableTransparency; yoksa açık sayılır).</summary>
    public static bool TransparencyEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("EnableTransparency") is not int v || v != 0;
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or System.IO.IOException)
        {
            return true;
        }
    }

    private static void OnUserPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is not (UserPreferenceCategory.General or UserPreferenceCategory.Color or UserPreferenceCategory.VisualStyle)) return;
        _app?.Dispatcher.BeginInvoke(() => Apply(Theme, Accent));
    }

    private static void OnSystemParameterChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SystemParameters.HighContrast))
            _app?.Dispatcher.BeginInvoke(() => Apply(Theme, Accent));
    }
}

/// <summary>
/// Pencere başına malzeme (Mica) ve DWM ayarları (§3.2, §9): Windows 11 22H2+ ise Mica + yuvarlak köşe + koyu başlık;
/// Windows 10'da, saydamlık kapalıyken, yüksek karşıtlıkta veya uzak masaüstünde düz yedek renk. Karar tek yerde.
/// </summary>
public static class Backdrop
{
    /// <summary>Pencerede Mica etkin mi (kenar çubuğu yarı saydam tonunu seçmek için bağlanır).</summary>
    public static readonly DependencyProperty IsMicaActiveProperty =
        DependencyProperty.RegisterAttached("IsMicaActive", typeof(bool), typeof(Backdrop),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits));

    public static bool GetIsMicaActive(DependencyObject o) => (bool)o.GetValue(IsMicaActiveProperty);
    public static void SetIsMicaActive(DependencyObject o, bool v) => o.SetValue(IsMicaActiveProperty, v);

    /// <param name="mica">Bu pencere Mica isteyebilir mi (oturum bandı asla — §8 kural 7).</param>
    /// <param name="round">Pencere köşeleri yuvarlansın mı (bant: hayır, kendi alt köşeleri var).</param>
    /// <summary>false: DWM/Mica çağrısı yapılmaz (ekran görüntüsü modu; düz yedek renkler).</summary>
    public static bool Enabled { get; set; } = true;

    public static void Attach(Window w, bool mica = true, bool round = true)
    {
        if (!Enabled) return;
        void Apply() => ApplyTo(w, mica, round);
        void OnChanged() => w.Dispatcher.BeginInvoke(Apply);
        w.SourceInitialized += (_, _) => Apply();
        ThemeManager.Changed += OnChanged;
        w.Closed += (_, _) => ThemeManager.Changed -= OnChanged;
    }

    private static void ApplyTo(Window w, bool allowMica, bool round)
    {
        var hwnd = new WindowInteropHelper(w).Handle;
        if (hwnd == 0) return;
        var build = Environment.OSVersion.Version.Build;
        try
        {
            NativeMethods.SetDwm(hwnd, NativeMethods.DWMWA_USE_IMMERSIVE_DARK_MODE, ThemeManager.IsDark && !ThemeManager.IsHighContrast ? 1 : 0);
            if (build >= 22000)
                NativeMethods.SetDwm(hwnd, NativeMethods.DWMWA_WINDOW_CORNER_PREFERENCE, round ? NativeMethods.DWMWCP_ROUND : NativeMethods.DWMWCP_DONOTROUND);

            var mica = allowMica && build >= 22621 && !ThemeManager.IsHighContrast && ThemeManager.TransparencyEnabled()
                       && !SystemParameters.IsRemoteSession;
            if (build >= 22621)
            {
                var hr = NativeMethods.SetDwm(hwnd, NativeMethods.DWMWA_SYSTEMBACKDROP_TYPE,
                    mica ? NativeMethods.DWMSBT_MAINWINDOW : NativeMethods.DWMSBT_NONE);
                if (hr < 0) mica = false;
            }
            var src = HwndSource.FromHwnd(hwnd);
            if (mica && src?.CompositionTarget != null)
            {
                src.CompositionTarget.BackgroundColor = Colors.Transparent;
                var m = new NativeMethods.MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
                if (NativeMethods.DwmExtendFrameIntoClientArea(hwnd, ref m) < 0) mica = false;
            }
            SetIsMicaActive(w, mica);
        }
        catch (Exception e)
        {
            // Pencere geri çağrısından (SourceInitialized) istisna asla kaçmamalı: düz yedeğe dön.
            AppLog.Error("Malzeme (Mica) uygulanamadı", e);
            SetIsMicaActive(w, false);
        }
    }
}
