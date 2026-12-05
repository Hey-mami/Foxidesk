using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using FoxiDesk.Core.Net;
using FoxiDesk.Desktop.Mvvm;

namespace FoxiDesk.Desktop.Views.Chat;

public enum ChatAuthor { Me, Peer, System }

/// <summary>Sohbetteki tek satır. Metin karşı taraftan geliyorsa Core'da temizlenmiştir ve YALNIZCA TextBlock'ta gösterilir (W-5).</summary>
public sealed class ChatItem(ChatAuthor author, string text, DateTimeOffset at, string? sender = null)
{
    /// <summary>Karşı tarafın görünen adı (Core'da temizlenmiş; çoklu viewer'da kimin yazdığı). Yoksa null.</summary>
    public string? Sender { get; } = string.IsNullOrWhiteSpace(sender) ? null : sender;
    public bool HasSender => Sender != null && Author == ChatAuthor.Peer;
    public ChatAuthor Author { get; } = author;
    public string Text { get; } = text;
    public DateTimeOffset At { get; } = at;
    public string Time => At.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture);
    public bool IsMine => Author == ChatAuthor.Me;
    public bool IsPeer => Author == ChatAuthor.Peer;
    public bool IsSystem => Author == ChatAuthor.System;
}

/// <summary>Sohbet metinleri (Türkçe, kısa).</summary>
public static class ChatTexts
{
    public const string Empty = "Henüz mesaj yok. Yazdığınız mesajı karşı taraf hemen görür.";
    public const string Placeholder = "Mesaj yazın…";
    public const string TooLong = "Mesaj çok uzun (en fazla 4000 karakter).";
    public const string RateLimited = "Çok hızlı gönderiyorsunuz. Birkaç saniye bekleyin.";
    public const string NotSent = "Mesaj gönderilemedi: bağlantı yok.";
    public const string NotSupported = "Karşı taraftaki uygulama sohbeti desteklemiyor (eski sürüm olabilir).";
    public const string NotConnected = "Sohbet için bağlı olmalısınız.";
    public const string Ended = "Bağlantı bitti. Mesajlar yalnızca bu pencere açıkken saklanır.";
    public const string Started = "Bağlantı kuruldu.";
    public const string Privacy = "Mesajlar diske kaydedilmez.";
    public const string SendTip = "Gönder (Enter). Yeni satır: Shift+Enter";

    public static string Title(string? peer) => string.IsNullOrWhiteSpace(peer) ? "Sohbet" : $"Sohbet · {peer}";
}

/// <summary>
/// Oturum içi sohbet (S5-1) — viewer yan paneli ve host sohbet penceresi aynı modeli kullanır. Geçmiş yalnızca bellekte
/// (en fazla <see cref="MaxHistory"/> satır); diske yazılmaz, loglanmaz. UI iş parçacığında kullanılır.
/// </summary>
public sealed class ChatViewModel : ObservableObject
{
    /// <summary>Bellekte tutulan en fazla satır (eskiler silinir).</summary>
    public const int MaxHistory = 500;
    /// <summary>Karakter sayacı bu uzunluktan sonra görünür.</summary>
    public const int CounterFrom = 3500;

    private Func<string, Task<ChatSendStatus>>? _sender;
    private string _draft = "";
    private string _status = "";
    private string _peer = "";
    private bool _isOpen;
    private int _unread;
    private bool _sending;

    public ChatViewModel()
    {
        SendCommand = new AsyncRelayCommand(SendAsync, () => CanSend && !_sending && Draft.Trim().Length > 0);
        CloseCommand = new RelayCommand(() => IsOpen = false);
    }

    public ObservableCollection<ChatItem> Messages { get; } = [];

    public ICommand SendCommand { get; }

    public ICommand CloseCommand { get; }

    /// <summary>Karşı tarafın görünen adı (başlıkta); boşsa yalnızca "Sohbet".</summary>
    public string PeerName
    {
        get => _peer;
        set
        {
            if (Set(ref _peer, value ?? "")) OnPropertyChanged(nameof(Title));
        }
    }

    public string Title => ChatTexts.Title(PeerName);

    public bool HasMessages => Messages.Count > 0;

    /// <summary>Gönderilebilir mi (bağlı ve karşı taraf destekliyor).</summary>
    public bool CanSend => _sender != null;

    public string Draft
    {
        get => _draft;
        set
        {
            if (!Set(ref _draft, value ?? "")) return;
            OnPropertyChanged(nameof(CounterText));
            OnPropertyChanged(nameof(ShowCounter));
            OnPropertyChanged(nameof(IsOverLimit));
            if (_status is ChatTexts.TooLong or ChatTexts.RateLimited) Status = "";
            CommandManager.InvalidateRequerySuggested();
        }
    }

    public bool IsOverLimit => Draft.Length > ChatText.MaxChars;
    public bool ShowCounter => Draft.Length >= CounterFrom;
    public string CounterText => $"{Draft.Length} / {ChatText.MaxChars}";

    /// <summary>Alt satırdaki kısa durum/hata metni (boş = yok).</summary>
    public string Status
    {
        get => _status;
        private set
        {
            if (Set(ref _status, value)) OnPropertyChanged(nameof(HasStatus));
        }
    }

    public bool HasStatus => Status.Length > 0;

    /// <summary>Panel/pencere açık: açılınca okunmamışlar sıfırlanır.</summary>
    public bool IsOpen
    {
        get => _isOpen;
        set
        {
            if (!Set(ref _isOpen, value)) return;
            if (value) Unread = 0;
        }
    }

    public int Unread
    {
        get => _unread;
        private set
        {
            if (!Set(ref _unread, value)) return;
            OnPropertyChanged(nameof(HasUnread));
            OnPropertyChanged(nameof(UnreadText));
        }
    }

    public bool HasUnread => Unread > 0;
    public string UnreadText => Unread > 9 ? "9+" : Unread.ToString(CultureInfo.InvariantCulture);

    /// <summary>Karşıdan mesaj geldi (panel kapalıyken de): pencere yanıp sönme / açma için.</summary>
    public event Action<ChatItem>? MessageArrived;

    /// <summary>
    /// Gönderim yolu: null = gönderilemez (<paramref name="reason"/> durum satırında gösterilir). Bağlantı kurulunca/bitince çağrılır.
    /// </summary>
    public void SetSender(Func<string, Task<ChatSendStatus>>? sender, string? reason = null)
    {
        _sender = sender;
        Status = sender == null ? reason ?? "" : "";
        OnPropertyChanged(nameof(CanSend));
        CommandManager.InvalidateRequerySuggested();
    }

    /// <summary>Karşı taraftan gelen (Core'da temizlenmiş) mesaj; <paramref name="sender"/> balonun üstünde gösterilir.</summary>
    public void Receive(string text, DateTimeOffset at, string? sender = null)
    {
        if (string.IsNullOrEmpty(text)) return;
        var item = new ChatItem(ChatAuthor.Peer, text, at, sender);
        Add(item);
        if (!IsOpen) Unread++;
        MessageArrived?.Invoke(item);
    }

    /// <summary>Bilgi satırı ("Bağlantı kuruldu." gibi; okunmamış sayılmaz).</summary>
    public void AddSystem(string text, DateTimeOffset? at = null) => Add(new ChatItem(ChatAuthor.System, text, at ?? DateTimeOffset.Now));

    /// <summary>Test/örnek: kendi mesajını doğrudan ekler (ağ yok).</summary>
    internal void AddMine(string text, DateTimeOffset at) => Add(new ChatItem(ChatAuthor.Me, text, at));

    private void Add(ChatItem item)
    {
        Messages.Add(item);
        while (Messages.Count > MaxHistory) Messages.RemoveAt(0);
        OnPropertyChanged(nameof(HasMessages));
    }

    internal async Task SendAsync()
    {
        var sender = _sender;
        if (sender == null || _sending) return;
        var check = ChatText.Check(Draft, out var clean);
        if (check == ChatSendStatus.Empty) return;
        if (check == ChatSendStatus.TooLong)
        {
            Status = ChatTexts.TooLong;
            return;
        }
        _sending = true;
        try
        {
            var result = await sender(clean).ConfigureAwait(true);
            switch (result)
            {
                case ChatSendStatus.Sent:
                    Add(new ChatItem(ChatAuthor.Me, clean, DateTimeOffset.Now));
                    Draft = "";
                    Status = "";
                    break;
                case ChatSendStatus.RateLimited:
                    Status = ChatTexts.RateLimited;
                    break;
                case ChatSendStatus.TooLong:
                    Status = ChatTexts.TooLong;
                    break;
                case ChatSendStatus.Empty:
                    break;
                default:
                    Status = ChatTexts.NotSent;
                    break;
            }
        }
        finally
        {
            _sending = false;
            CommandManager.InvalidateRequerySuggested();
        }
    }
}
