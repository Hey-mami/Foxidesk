using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace FoxiDesk.Desktop.Views.Controls;

/// <summary>
/// Vektör simge: 24 birimlik ızgaradaki <see cref="Data"/> 1,5 çizgiyle, yuvarlak uçlarla çizilir; boyut Width/Height ile
/// (varsayılan 18). Renk <see cref="Control.Foreground"/>'dan (miras alınır). Şablon: Themes/Controls.xaml.
/// </summary>
public sealed class Icon : Control
{
    public static readonly DependencyProperty DataProperty =
        DependencyProperty.Register(nameof(Data), typeof(Geometry), typeof(Icon), new PropertyMetadata(null));

    public static readonly DependencyProperty StrokeThicknessProperty =
        DependencyProperty.Register(nameof(StrokeThickness), typeof(double), typeof(Icon), new PropertyMetadata(1.5));

    static Icon()
    {
        FocusableProperty.OverrideMetadata(typeof(Icon), new FrameworkPropertyMetadata(false));
        IsTabStopProperty.OverrideMetadata(typeof(Icon), new FrameworkPropertyMetadata(false));
    }

    public Geometry? Data
    {
        get => (Geometry?)GetValue(DataProperty);
        set => SetValue(DataProperty, value);
    }

    public double StrokeThickness
    {
        get => (double)GetValue(StrokeThicknessProperty);
        set => SetValue(StrokeThicknessProperty, value);
    }
}

/// <summary>Belirsiz ilerleme: dönen halka (§4.8). Şablon: Themes/Controls.xaml.</summary>
public sealed class Spinner : Control
{
    /// <summary>
    /// Dönme kodla başlatılır (şablondaki ad kapsamına bağlı Storyboard yerine): Loaded sırasında pencere geri çağrısı
    /// içinde istisna fırlatamaz. Windows "Animasyon efektleri" kapalıysa dönmez (§3.6).
    /// </summary>
    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        if (GetTemplateChild("PART_Rotor") is not UIElement rotor) return;
        var rotate = new RotateTransform();
        rotor.RenderTransform = rotate;
        if (!SystemParameters.ClientAreaAnimation || Animate == false) return;
        rotate.BeginAnimation(RotateTransform.AngleProperty,
            new System.Windows.Media.Animation.DoubleAnimation(0, 360, TimeSpan.FromSeconds(0.9))
            {
                RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever,
            });
    }

    /// <summary>false: dönme yok (ekran görüntüsü modu, deterministik çizim).</summary>
    public static bool? Animate { get; set; }

    static Spinner()
    {
        FocusableProperty.OverrideMetadata(typeof(Spinner), new FrameworkPropertyMetadata(false));
        IsTabStopProperty.OverrideMetadata(typeof(Spinner), new FrameworkPropertyMetadata(false));
    }
}

/// <summary>Metin alanları için ekli özellikler: yer tutucu ve hata kenarı (şablon bunlara bağlanır).</summary>
public static class Field
{
    public static readonly DependencyProperty PlaceholderProperty =
        DependencyProperty.RegisterAttached("Placeholder", typeof(string), typeof(Field), new PropertyMetadata(""));

    public static readonly DependencyProperty HasErrorProperty =
        DependencyProperty.RegisterAttached("HasError", typeof(bool), typeof(Field), new PropertyMetadata(false));

    /// <summary>Kenar çubuğu öğesinin sağındaki 8 px nokta (null = yok): kırmızı oturum/hata, vurgu istek/güncelleme.</summary>
    public static readonly DependencyProperty BadgeProperty =
        DependencyProperty.RegisterAttached("Badge", typeof(Brush), typeof(Field), new PropertyMetadata(null));

    public static Brush? GetBadge(DependencyObject o) => (Brush?)o.GetValue(BadgeProperty);
    public static void SetBadge(DependencyObject o, Brush? v) => o.SetValue(BadgeProperty, v);

    public static string GetPlaceholder(DependencyObject o) => (string)o.GetValue(PlaceholderProperty);
    public static void SetPlaceholder(DependencyObject o, string v) => o.SetValue(PlaceholderProperty, v);
    public static bool GetHasError(DependencyObject o) => (bool)o.GetValue(HasErrorProperty);
    public static void SetHasError(DependencyObject o, bool v) => o.SetValue(HasErrorProperty, v);
}

/// <summary>Durum rozeti türleri (§4.4). <see cref="Pill"/> şablonu türe göre renk seçer.</summary>
public enum PillKind { Neutral, Success, Accent, Danger, Warning, Info, Busy }

/// <summary>Durum rozeti: 24 px, nokta/simge + metin. Metin her zaman var (renk tek başına anlam taşımaz).</summary>
public sealed class Pill : Control
{
    public static readonly DependencyProperty KindProperty =
        DependencyProperty.Register(nameof(Kind), typeof(PillKind), typeof(Pill), new PropertyMetadata(PillKind.Neutral));

    public static readonly DependencyProperty TextProperty =
        DependencyProperty.Register(nameof(Text), typeof(string), typeof(Pill), new PropertyMetadata(""));

    static Pill()
    {
        FocusableProperty.OverrideMetadata(typeof(Pill), new FrameworkPropertyMetadata(false));
        IsTabStopProperty.OverrideMetadata(typeof(Pill), new FrameworkPropertyMetadata(false));
    }

    public PillKind Kind
    {
        get => (PillKind)GetValue(KindProperty);
        set => SetValue(KindProperty, value);
    }

    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }
}

/// <summary>Bilgi kutusu türleri (§4.5).</summary>
public enum CalloutKind { Info, Success, Warning, Danger }

/// <summary>Bilgi kutusu: simge + içerik. Güvenlik notu için <see cref="SecurityNotice"/> kullanılır (metni sabittir).</summary>
public sealed class Callout : ContentControl
{
    public static readonly DependencyProperty KindProperty =
        DependencyProperty.Register(nameof(Kind), typeof(CalloutKind), typeof(Callout), new PropertyMetadata(CalloutKind.Info));

    static Callout()
    {
        FocusableProperty.OverrideMetadata(typeof(Callout), new FrameworkPropertyMetadata(false));
        IsTabStopProperty.OverrideMetadata(typeof(Callout), new FrameworkPropertyMetadata(false));
    }

    public CalloutKind Kind
    {
        get => (CalloutKind)GetValue(KindProperty);
        set => SetValue(KindProperty, value);
    }
}

/// <summary>
/// Güvenlik bilgi kutusu (dolandırıcılık uyarısı, §4.10, PLAN §5 kural 12). Metin sabittir ve dışarıdan verilemez;
/// görünürlüğü her zaman <see cref="Visibility.Visible"/>'a zorlanır (bağlama/tema/stil ile gizlenemez).
/// </summary>
public sealed class SecurityNotice : Control
{
    /// <summary>Sabit metin (design.md v2 §2). Test bu metni birebir doğrular.</summary>
    public const string Text =
        "Sizi arayıp bu programı açmanızı isteyen birini tanımıyorsanız bağlantıyı reddedin. Bankalar ve devlet kurumları böyle bir şey istemez.";

    public static readonly DependencyProperty MessageProperty =
        DependencyProperty.Register(nameof(Message), typeof(string), typeof(SecurityNotice),
            new PropertyMetadata(Text, null, (_, _) => Text));

    static SecurityNotice()
    {
        FocusableProperty.OverrideMetadata(typeof(SecurityNotice), new FrameworkPropertyMetadata(false));
        IsTabStopProperty.OverrideMetadata(typeof(SecurityNotice), new FrameworkPropertyMetadata(false));
        VisibilityProperty.OverrideMetadata(typeof(SecurityNotice),
            new FrameworkPropertyMetadata(Visibility.Visible, null, (_, _) => Visibility.Visible));
        OpacityProperty.OverrideMetadata(typeof(SecurityNotice), new FrameworkPropertyMetadata(1.0, null, (_, _) => 1.0));
    }

    public SecurityNotice()
    {
        System.Windows.Automation.AutomationProperties.SetName(this, "Güvenlik notu: " + Text);
        System.Windows.Automation.AutomationProperties.SetLiveSetting(this, System.Windows.Automation.AutomationLiveSetting.Assertive);
    }

    /// <summary>Şablonun bağlandığı değer: her zaman <see cref="Text"/> (zorlama geri çağrısı).</summary>
    public string Message => (string)GetValue(MessageProperty);
}

/// <summary>
/// "⋯" menü düğmesi (§4.9): tıklanınca kendi <see cref="FrameworkElement.ContextMenu"/>'sünü düğmenin altında açar.
/// Menü görsel ağaçta olmadığından komutlar <c>PlacementTarget.Tag</c> üzerinden bağlanır.
/// </summary>
public static class MenuButton
{
    public static readonly DependencyProperty OpensMenuProperty =
        DependencyProperty.RegisterAttached("OpensMenu", typeof(bool), typeof(MenuButton), new PropertyMetadata(false, OnChanged));

    public static bool GetOpensMenu(DependencyObject o) => (bool)o.GetValue(OpensMenuProperty);
    public static void SetOpensMenu(DependencyObject o, bool v) => o.SetValue(OpensMenuProperty, v);

    private static void OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not System.Windows.Controls.Primitives.ButtonBase b) return;
        if ((bool)e.NewValue) b.Click += OnClick;
        else b.Click -= OnClick;
    }

    private static void OnClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement b || b.ContextMenu is not { } menu) return;
        menu.PlacementTarget = b;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
        e.Handled = true;
    }
}
