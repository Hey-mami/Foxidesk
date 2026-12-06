using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using FoxiDesk.Core.Net;
using FoxiDesk.Core.Platform;
using FoxiDesk.Desktop.Viewer;
using FoxiDesk.Desktop.Views;
using FoxiDesk.Desktop.Views.Annotation;
using FoxiDesk.Desktop.Views.Chat;

namespace FoxiDesk.Desktop.Tests;

/// <summary>S5-1: sohbet modeli (gönderim sonuçları, okunmamış, geçmiş sınırı) ve sohbet/çizim arayüzünün yüklenmesi.</summary>
public class CollabUiTests
{
    private static void RunSta(Action body)
    {
        ExceptionDispatchInfo? error = null;
        var t = new Thread(() =>
        {
            try { body(); }
            catch (Exception e) { error = ExceptionDispatchInfo.Capture(e); }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        Assert.True(t.Join(TimeSpan.FromSeconds(60)), "STA iş parçacığı zaman aşımı");
        error?.Throw();
    }

    private static void Pump(TimeSpan time)
    {
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < time)
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, () => frame.Continue = false);
            Dispatcher.PushFrame(frame);
            Thread.Sleep(10);
        }
    }

    private static void RenderOffscreen(Window w)
    {
        w.WindowStartupLocation = WindowStartupLocation.Manual;
        w.Left = -20000;
        w.Top = -20000;
        w.ShowActivated = false;
        w.ShowInTaskbar = false;
        w.Show();
        Pump(TimeSpan.FromMilliseconds(200));
        Assert.True(w.ActualWidth > 0);
        var rtb = new RenderTargetBitmap((int)w.ActualWidth, (int)w.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(w);
    }

    [WindowsFact]
    public void Chat_send_adds_my_message_and_clears_draft() => RunSta(() =>
    {
        var chat = new ChatViewModel();
        string? sent = null;
        chat.SetSender(t => { sent = t; return Task.FromResult(ChatSendStatus.Sent); });
        chat.Draft = "  Merhaba\u202E  ";
        chat.SendAsync().GetAwaiter().GetResult();
        Assert.Equal("Merhaba", sent);
        Assert.Single(chat.Messages);
        Assert.True(chat.Messages[0].IsMine);
        Assert.Equal("", chat.Draft);
        Assert.False(chat.HasStatus);
    });

    [WindowsTheory]
    [InlineData(ChatSendStatus.RateLimited, ChatTexts.RateLimited)]
    [InlineData(ChatSendStatus.Unavailable, ChatTexts.NotSent)]
    public void Chat_failed_send_keeps_draft_and_shows_status(ChatSendStatus result, string status) => RunSta(() =>
    {
        var chat = new ChatViewModel();
        chat.SetSender(_ => Task.FromResult(result));
        chat.Draft = "selam";
        chat.SendAsync().GetAwaiter().GetResult();
        Assert.Empty(chat.Messages);
        Assert.Equal("selam", chat.Draft);
        Assert.Equal(status, chat.Status);
    });

    [WindowsFact]
    public void Chat_too_long_is_not_sent() => RunSta(() =>
    {
        var chat = new ChatViewModel();
        var calls = 0;
        chat.SetSender(_ => { calls++; return Task.FromResult(ChatSendStatus.Sent); });
        chat.Draft = new string('x', ChatText.MaxChars + 1);
        Assert.True(chat.IsOverLimit);
        Assert.True(chat.ShowCounter);
        chat.SendAsync().GetAwaiter().GetResult();
        Assert.Equal(0, calls);
        Assert.Equal(ChatTexts.TooLong, chat.Status);
    });

    [WindowsFact]
    public void Chat_without_sender_cannot_send() => RunSta(() =>
    {
        var chat = new ChatViewModel();
        chat.SetSender(null, ChatTexts.NotSupported);
        Assert.False(chat.CanSend);
        Assert.Equal(ChatTexts.NotSupported, chat.Status);
        chat.Draft = "selam";
        chat.SendAsync().GetAwaiter().GetResult();
        Assert.Empty(chat.Messages);
    });

    [WindowsFact]
    public void Chat_unread_counts_while_closed_and_history_is_capped() => RunSta(() =>
    {
        var chat = new ChatViewModel();
        var arrived = 0;
        chat.MessageArrived += _ => arrived++;
        for (var i = 0; i < 12; i++) chat.Receive("m" + i, DateTimeOffset.Now, "Ayşe");
        Assert.Equal(12, arrived);
        Assert.Equal(12, chat.Unread);
        Assert.Equal("9+", chat.UnreadText);
        Assert.True(chat.Messages[0].HasSender);
        Assert.Equal("Ayşe", chat.Messages[0].Sender);
        chat.IsOpen = true;
        Assert.Equal(0, chat.Unread);
        chat.Receive("açıkken", DateTimeOffset.Now);
        Assert.Equal(0, chat.Unread);
        chat.AddSystem("bilgi");
        for (var i = 0; i < ChatViewModel.MaxHistory + 20; i++) chat.Receive("x", DateTimeOffset.Now);
        Assert.Equal(ChatViewModel.MaxHistory, chat.Messages.Count);
    });

    [WindowsTheory]
    [InlineData("chat")]
    [InlineData("annotate")]
    public void Viewer_collab_samples_load_and_render(string state) => RunSta(() =>
    {
        var w = ViewerWindow.CreateSample(state);
        RenderOffscreen(w);
        var vm = w.ViewModel;
        Assert.True(vm.CanAnnotate);
        if (state == "chat")
        {
            Assert.True(vm.Chat.IsOpen);
            Assert.True(vm.Chat.HasMessages);
        }
        else
        {
            Assert.True(vm.AnnotateMode);
            Assert.True(vm.Chat.HasUnread);
            vm.AnnotateCloseCommand.Execute(null);
            Assert.False(vm.AnnotateMode);
        }
        w.Close();
    });

    [WindowsFact]
    public void Viewer_annotation_requires_connection() => RunSta(() =>
    {
        var w = ViewerWindow.CreateSample("connecting");
        Assert.False(w.ViewModel.CanAnnotate);
        w.ViewModel.AnnotateMode = true;
        Assert.False(w.ViewModel.AnnotateMode);
        Assert.False(w.ViewModel.Chat.CanSend);
        w.Close();
    });

    [WindowsFact]
    public void Host_chat_window_and_session_collab_state() => RunSta(() =>
    {
        var info = new SessionInfo("sid", "Ali Teknik", "ab", "123 456", new Permissions(true, true, false, false), DateTimeOffset.Now);
        var session = new SessionViewModel(info) { ChatEnabled = true, AnnotationEnabled = true, HasAnnotations = true };
        session.Chat.Receive("Merhaba", DateTimeOffset.Now, "Ali Teknik");
        // Bant uygulama kaynaklarına (App.xaml) bağlı: görünümü ekran görüntüsü senaryosunda (73-banner-collab) sınanır.

        var allowed = new List<bool>();
        session.AnnotationAllowedChanged += allowed.Add;
        session.AnnotationAllowed = false;
        Assert.Equal([false], allowed);
        var cleared = 0;
        session.ClearAnnotationsRequested += () => cleared++;
        session.ClearAnnotationsCommand.Execute(null);
        Assert.Equal(1, cleared);

        var chat = new HostChatWindow(session.Chat);
        RenderOffscreen(chat);
        chat.Close(); // kapatma = gizleme (geçmiş kalır)
        Assert.False(chat.IsVisible);
        Assert.False(session.Chat.IsOpen);
        chat.CloseForGood();
    });

    [WindowsFact]
    public void Renderer_draws_every_tool_without_fill() => RunSta(() =>
    {
        var board = new AnnotationBoard();
        uint id = 0;
        foreach (AnnotationTool tool in Enum.GetValues<AnnotationTool>())
        {
            id++;
            board.Apply(AnnotationCommand.Begin(id, tool, (byte)(id % 8), 4, new AnnotationPoint(1000, 1000)), 0);
            board.Apply(AnnotationCommand.AddPoints(id, [new AnnotationPoint(30000, 20000), new AnnotationPoint(60000, 50000)]), 0);
            board.Apply(AnnotationCommand.End(id), 0);
        }
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
            AnnotationRenderer.Draw(dc, board.Strokes, new Size(800, 450), 800.0 / 1920, 100);
        var drawing = visual.Drawing;
        Assert.NotNull(drawing);
        // Kapalı şekiller (dikdörtgen/elips) dolgusuz: kaplama ekranı örtemez.
        foreach (var gd in Flatten(drawing).OfType<GeometryDrawing>())
        {
            if (gd.Geometry is RectangleGeometry or EllipseGeometry && gd.Pen != null)
                Assert.Null(gd.Brush);
        }
        // S6-0: tek grup saydamlığı (≤ 0,5) tüm çizgileri kapsar.
        Assert.Contains(Flatten(drawing).OfType<DrawingGroup>(), g => g.Opacity <= AnnotationLimits.MaxOverlayOpacity);
        Assert.Equal(8, AnnotationRenderer.Palette.Length);
        Assert.Equal(AnnotationLimits.MaxColor + 1, AnnotationRenderer.Palette.Length);
    });

    [WindowsFact]
    public void Many_overlapping_black_strokes_never_darken_screen_beyond_group_opacity() => RunSta(() =>
    {
        // S6-0 (PLAN §5 kural 1, gizlilik perdesi yok): 200 siyah, en kalın çizgi aynı yere (ve tüm alana) üst üste
        // çizilse de beyaz ekran en fazla %50 kararır; çizgiler birbirinin üstünde yığılıp koyulaşmaz.
        const int W = 160, H = 120;
        var board = new AnnotationBoard();
        uint id = 0;
        for (int i = 0; i < AnnotationLimits.MaxStrokes; i++)
        {
            id++;
            var tool = (i % 5) switch { 0 => AnnotationTool.Laser, 1 => AnnotationTool.Rectangle, 2 => AnnotationTool.Ellipse, 3 => AnnotationTool.Arrow, _ => AnnotationTool.Pen };
            ushort y = (ushort)(i % 40 * 65535 / 40);
            board.Apply(AnnotationCommand.Begin(id, tool, 7, 32, new AnnotationPoint(0, y)), 0);
            var pts = Enumerable.Range(0, 64).Select(k => new AnnotationPoint((ushort)(k * 1024), (ushort)((y + k * 997) % 65536))).ToArray();
            board.Apply(AnnotationCommand.AddPoints(id, pts), 0);
            board.Apply(AnnotationCommand.AddPoints(id, [new AnnotationPoint(32768, 32768), new AnnotationPoint(65535, 65535)]), 0);
            board.Apply(AnnotationCommand.End(id), 0);
        }
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, W, H));
            AnnotationRenderer.Draw(dc, board.Strokes, new Size(W, H), 4.0, 100); // büyük ölçek: çizgiler alanı kaplar
        }
        var rtb = new RenderTargetBitmap(W, H, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(visual);
        var px = new byte[W * H * 4];
        rtb.CopyPixels(px, W * 4, 0);
        int min = 255, darkened = 0;
        for (int i = 0; i < px.Length; i += 4)
        {
            int v = Math.Min(px[i], Math.Min(px[i + 1], px[i + 2]));
            min = Math.Min(min, v);
            if (v < 250) darkened++;
        }
        Assert.True(darkened > W * H / 4, $"çizimler alanı kaplamadı ({darkened})");
        // Beyaz (255) üstünde %50 siyah ≈ 127; yuvarlama payı.
        Assert.True(min >= 120, $"en koyu piksel {min}: çizimler ekranı örtüyor");
    });

    [WindowsFact]
    public void View_only_viewer_cannot_annotate_and_sees_why() => RunSta(() =>
    {
        var w = ViewerWindow.CreateSample("viewonly");
        Assert.False(w.ViewModel.CanAnnotate);
        Assert.Equal(ViewerViewModel.AnnotateTipNoControl, w.ViewModel.AnnotateTip);
        w.ViewModel.AnnotateMode = true;
        Assert.False(w.ViewModel.AnnotateMode);
        w.Close();
    });

    private static IEnumerable<Drawing> Flatten(Drawing d)
    {
        yield return d;
        if (d is DrawingGroup g)
            foreach (var c in g.Children)
                foreach (var x in Flatten(c))
                    yield return x;
    }
}
