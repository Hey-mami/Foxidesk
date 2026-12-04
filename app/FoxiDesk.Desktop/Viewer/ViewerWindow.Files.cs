using FoxiDesk.Desktop.Viewer.FileManager;

namespace FoxiDesk.Desktop.Viewer;

// S5-2: dosya yöneticisi penceresi (viewer'a bağlı; viewer kapanınca kapanır).
public partial class ViewerWindow
{
    private FileManagerWindow? _fileWindow;

    private void ShowFileManager(FileManagerViewModel vm)
    {
        if (_fileWindow == null)
        {
            _fileWindow = new FileManagerWindow(vm) { Owner = this };
            _fileWindow.Closed += (_, _) => { _fileWindow = null; FocusRemote(); };
            _fileWindow.Show();
            return;
        }
        _fileWindow.SetViewModel(vm);
        if (_fileWindow.WindowState == System.Windows.WindowState.Minimized) _fileWindow.WindowState = System.Windows.WindowState.Normal;
        _fileWindow.Activate();
    }

    private void CloseFileManagerWindow() => _fileWindow?.ForceClose();
}
