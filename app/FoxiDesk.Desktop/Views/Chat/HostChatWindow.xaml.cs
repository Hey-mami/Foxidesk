using System.ComponentModel;
using System.Windows;
using System.Windows.Interop;
using FoxiDesk.Desktop.Services;

namespace FoxiDesk.Desktop.Views.Chat;

/// <summary>
/// S5-1: host sohbet penceresi. Kapatma düğmesi pencereyi gizler (geçmiş oturum boyunca bellekte kalır); oturum bitince
/// <see cref="CloseForGood"/> kapatır. Yeni mesajda odak çalmadan gösterilir ve görev çubuğunda yanıp söner — mesaj içeriği
/// Windows bildirimlerine yazılmaz (bildirim merkezinde kalırdı).
/// </summary>
public partial class HostChatWindow : Window
{
    private readonly ChatViewModel _chat;
    private bool _allowClose;

    public HostChatWindow(ChatViewModel chat)
    {
        InitializeComponent();
        _chat = chat;
        DataContext = chat;
        Panel.DataContext = chat;
        Title = $"{chat.Title} – {UiText.Product}";
        chat.PropertyChanged += OnChatChanged;
        Activated += (_, _) => _chat.IsOpen = true;
        PlaceBottomRight();
    }

    private void OnChatChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(ChatViewModel.Title):
                Title = $"{_chat.Title} – {UiText.Product}";
                break;
            case nameof(ChatViewModel.IsOpen) when !_chat.IsOpen && IsVisible:
                Hide();
                break;
        }
    }

    private void PlaceBottomRight()
    {
        var area = SystemParameters.WorkArea;
        Left = area.Right - Width - 16;
        Top = area.Bottom - Height - 16;
    }

    /// <summary>Kullanıcı açtı (bant düğmesi): öne getirir ve yazma kutusuna odaklanır.</summary>
    public void OpenActive()
    {
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        _chat.IsOpen = true;
        Panel.FocusInput();
    }

    /// <summary>Yeni mesaj: pencere kapalıysa odak çalmadan gösterir; ön planda değilse görev çubuğunda yanıp söner.</summary>
    public void Notify()
    {
        if (!IsVisible)
        {
            ShowActivated = false;
            Show();
        }
        if (!IsActive) NativeMethods.FlashUntilForeground(new WindowInteropHelper(this).Handle);
    }

    /// <summary>Oturum bitti: pencereyi gerçekten kapatır.</summary>
    public void CloseForGood()
    {
        _allowClose = true;
        _chat.PropertyChanged -= OnChatChanged;
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_allowClose && !Dispatcher.HasShutdownStarted)
        {
            e.Cancel = true; // gizle: geçmiş oturum boyunca kalsın
            _chat.IsOpen = false;
            Hide();
            return;
        }
        base.OnClosing(e);
    }
}
