using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace FoxiDesk.Desktop.Views.Chat;

/// <summary>Sohbet paneli: Enter gönderir (Shift+Enter yeni satır), yeni mesajda en alta kayar, balondan kopyalama.</summary>
public partial class ChatPanel : UserControl
{
    private ChatViewModel? _vm;

    public ChatPanel()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Bind(DataContext as ChatViewModel);
        Input.PreviewKeyDown += OnInputKey;
        Loaded += (_, _) => ScrollToEnd();
    }

    /// <summary>Yazma kutusuna odaklanır (panel açılınca).</summary>
    public void FocusInput()
    {
        if (Input.IsEnabled)
            Input.Focus();
    }

    private void Bind(ChatViewModel? vm)
    {
        if (_vm != null)
            _vm.Messages.CollectionChanged -= OnMessagesChanged;
        _vm = vm;
        if (_vm != null)
            _vm.Messages.CollectionChanged += OnMessagesChanged;
        ScrollToEnd();
    }

    private void OnMessagesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Add)
            ScrollToEnd();
    }

    private void ScrollToEnd() =>
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => Scroll.ScrollToEnd()));

    private void OnInputKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || (Keyboard.Modifiers & ModifierKeys.Shift) != 0)
            return;
        e.Handled = true;
        var cmd = _vm?.SendCommand;
        if (cmd?.CanExecute(null) == true)
            cmd.Execute(null);
    }

    private void OnCopy(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ChatItem item })
        {
            try { Clipboard.SetText(item.Text); }
            catch (System.Runtime.InteropServices.ExternalException) { /* pano meşgul: sessizce geç */ }
        }
    }
}
