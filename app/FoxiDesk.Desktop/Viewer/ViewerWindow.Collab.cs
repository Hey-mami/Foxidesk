using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using FoxiDesk.Core.Net;
using FoxiDesk.Desktop.Services;
using FoxiDesk.Desktop.Views.Chat;

namespace FoxiDesk.Desktop.Viewer;

/// <summary>S5-1: sohbet yan paneli (sağda, 320 DIP) ve uzak görüntü üstünde çizim katmanı.</summary>
public partial class ViewerWindow
{
    public const double ChatPanelWidth = 320;

    private AnnotationLayer _annotationLayer = null!;
    private ChatPanel _chatPanel = null!;
    private Border _chatHost = null!;

    /// <summary>Kurucudan (InitializeComponent sonrası) çağrılır.</summary>
    private void InitCollab()
    {
        // Kök ızgaraya sohbet sütunu: araç çubuğu ve anahtar uyarısı iki sütunu kaplar; tuval ve dosya şeridi soldadır.
        Root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumnSpan(Toolbar, 2);
        Grid.SetColumnSpan(KeySheet, 2);

        _chatPanel = new ChatPanel { DataContext = _vm.Chat };
        _chatHost = new Border
        {
            Name = "ChatSide",
            Width = ChatPanelWidth,
            BorderThickness = new Thickness(1, 0, 0, 0),
            Child = _chatPanel,
            Visibility = Visibility.Collapsed,
        };
        _chatHost.SetResourceReference(Border.BorderBrushProperty, "Brush.Border");
        Grid.SetColumn(_chatHost, 1);
        Grid.SetRow(_chatHost, 1);
        Grid.SetRowSpan(_chatHost, 2);
        Root.Children.Add(_chatHost);
        _vm.Chat.PropertyChanged += OnChatPropertyChanged;
        _vm.Chat.MessageArrived += _ =>
        {
            // Pencere arkadaysa görev çubuğunda yanıp söner (mesaj içeriği bildirim merkezine yazılmaz).
            if (!IsActive && !_sample) NativeMethods.FlashUntilForeground(new WindowInteropHelper(this).Handle);
        };

        _annotationLayer = new AnnotationLayer(Surface) { NextStrokeId = _vm.NextStrokeId };
        _annotationLayer.Command += _vm.SendAnnotation;
        Surface.AddContentLayer(_annotationLayer);
        AnnotatePalette.ToolChanged += t =>
        {
            _annotationLayer.Tool = t;
            _annotationLayer.StrokeWidth = t == AnnotationTool.Laser ? (byte)6 : (byte)4;
        };
        AnnotatePalette.ColorChanged += c => _annotationLayer.ColorIndex = c;
        _vm.AnnotationEchoCleared += _annotationLayer.ClearEcho;
        _vm.PropertyChanged += OnCollabVmPropertyChanged;
    }

    private void OnChatPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(ChatViewModel.IsOpen)) return;
        var open = _vm.Chat.IsOpen;
        _chatHost.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        if (open) Dispatcher.BeginInvoke(_chatPanel.FocusInput, DispatcherPriority.Input);
        else if (_vm.IsConnected) FocusRemote();
    }

    private void OnCollabVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(ViewerViewModel.AnnotateMode)) return;
        var on = _vm.AnnotateMode;
        _annotationLayer.Active = on;
        Surface.MouseSuppressed = on;
        if (!on) _annotationLayer.ClearEcho();
    }

    /// <summary>Araç çubuğu yoğunluğu (bkz. <see cref="ApplyDensity"/>): en dar kademede "Ekranda çiz" menüye taşınır.</summary>
    private void ApplyCollabDensity(int level)
    {
        var overflow = level >= 7;
        AnnotateButton.Visibility = overflow ? Visibility.Collapsed : Visibility.Visible;
        MenuAnnotate.Visibility = overflow ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Örnek kip: "annotate" durumunda yerel katmanda örnek çizimler.</summary>
    private void ApplyCollabSample(string state)
    {
        if (state != "annotate") return;
        _annotationLayer.AddSampleStroke(AnnotationTool.Ellipse, 0, 4, new AnnotationPoint(30000, 26000), new AnnotationPoint(43000, 36000));
        _annotationLayer.AddSampleStroke(AnnotationTool.Arrow, 0, 4, new AnnotationPoint(20000, 45000), new AnnotationPoint(29500, 35000));
        _annotationLayer.AddSampleStroke(AnnotationTool.Pen, 4, 4,
            new AnnotationPoint(46000, 30000), new AnnotationPoint(48000, 28500), new AnnotationPoint(50500, 28000),
            new AnnotationPoint(53000, 29000), new AnnotationPoint(54500, 31000));
    }
}
