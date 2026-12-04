using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace FoxiDesk.Desktop.Viewer.FileManager;

/// <summary>
/// S5-2 dosya yöneticisi penceresi. Çift tıklama yalnızca klasör açar; dosyalar hiçbir zaman açılmaz/çalıştırılmaz.
/// Pencereye bırakılan dosya/klasörler karşı tarafa gönderilir.
/// </summary>
public partial class FileManagerWindow : Window
{
    private FileManagerViewModel _vm;
    private bool _force;

    public FileManagerWindow(FileManagerViewModel vm)
        : this(vm, initialize: true)
    {
    }

    internal FileManagerWindow(FileManagerViewModel vm, bool initialize)
    {
        _vm = vm;
        DataContext = vm;
        InitializeComponent();
        DragEnter += OnDragOver;
        DragOver += OnDragOver;
        Drop += OnDrop;
        if (initialize) Loaded += (_, _) => Run(vm.InitializeAsync);
    }

    public FileManagerViewModel ViewModel => _vm;

    /// <summary>Yeniden bağlanınca yeni oturumun görünüm modeli.</summary>
    internal void SetViewModel(FileManagerViewModel vm)
    {
        if (ReferenceEquals(vm, _vm)) return;
        _vm = vm;
        DataContext = vm;
        Run(vm.InitializeAsync);
    }

    /// <summary>Viewer kapanırken: sormadan kapat (aktarımları viewer iptal eder).</summary>
    internal void ForceClose()
    {
        _force = true;
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel || _force || !_vm.HasActiveTransfers) return;
        var r = MessageBox.Show(this, "Süren aktarımlar iptal edilsin mi?", Title, MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (r != MessageBoxResult.Yes) e.Cancel = true;
        else _vm.CancelAll();
    }

    private static async void Run(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            ViewerLog.Error("Dosya yöneticisi", ex);
        }
    }

    private void OnLocalRefresh(object sender, RoutedEventArgs e) => Run(_vm.RefreshLocalAsync);
    private void OnLocalUp(object sender, RoutedEventArgs e) => Run(_vm.UpLocalAsync);
    private void OnRemoteRefresh(object sender, RoutedEventArgs e) => Run(_vm.RefreshRemoteAsync);
    private void OnRemoteUp(object sender, RoutedEventArgs e) => Run(_vm.UpRemoteAsync);

    private void OnLocalDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (RowAt(e) is { } row) Run(() => _vm.OpenRowAsync(row, remote: false));
    }

    private void OnRemoteDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (RowAt(e) is { } row) Run(() => _vm.OpenRowAsync(row, remote: true));
    }

    private static FileRow? RowAt(MouseButtonEventArgs e) =>
        (e.OriginalSource as FrameworkElement)?.DataContext as FileRow;

    private void OnLocalKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && LocalList.SelectedItem is FileRow row) { Run(() => _vm.OpenRowAsync(row, remote: false)); e.Handled = true; }
        else if (e.Key == Key.Back) { Run(_vm.UpLocalAsync); e.Handled = true; }
    }

    private void OnRemoteKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && RemoteList.SelectedItem is FileRow row) { Run(() => _vm.OpenRowAsync(row, remote: true)); e.Handled = true; }
        else if (e.Key == Key.Back) { Run(_vm.UpRemoteAsync); e.Handled = true; }
    }

    private void OnDownload(object sender, RoutedEventArgs e) =>
        _vm.EnqueueDownloads(RemoteList.SelectedItems.OfType<FileRow>().ToList());

    private void OnUpload(object sender, RoutedEventArgs e) =>
        _vm.EnqueueUploads(LocalList.SelectedItems.OfType<FileRow>().Select(r => r.Path).ToList());

    private static string[]? DroppedFiles(DragEventArgs e) =>
        e.Data?.GetDataPresent(DataFormats.FileDrop) == true ? e.Data.GetData(DataFormats.FileDrop) as string[] : null;

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = _vm.CanUpload && DroppedFiles(e) is { Length: > 0 } ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (DroppedFiles(e) is { Length: > 0 } files) _vm.EnqueueUploads(files);
        e.Handled = true;
    }
}
