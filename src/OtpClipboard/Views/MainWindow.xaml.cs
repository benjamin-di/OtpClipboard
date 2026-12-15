using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using OtpClipboard.Desktop;

namespace OtpClipboard.Views;

/// <summary>按需创建的主窗口；关闭后由 App 退出当前 UI 进程。</summary>
public sealed partial class MainWindow : Window
{
    private readonly AppController _controller;
    private readonly WindowDragDiagnostics? _dragDiagnostics;

    public MainWindow(AppController controller)
    {
        ArgumentNullException.ThrowIfNull(controller);
        _controller = controller;
        InitializeComponent();

        double scale = DesktopNativeMethods.GetDpiForWindow(
            WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96.0;
        var work = DisplayArea.GetFromWindowId(
            AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        AppWindow.Resize(new Windows.Graphics.SizeInt32(
            Math.Min((int)(760 * scale), work.Width - 40),
            Math.Min((int)(720 * scale), work.Height - 40)));
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico"));

        RootFrame.Navigate(typeof(MainPage), _controller);
        if (Environment.GetCommandLineArgs().Contains("--diagnose-window", StringComparer.OrdinalIgnoreCase))
        {
            _dragDiagnostics = new WindowDragDiagnostics(
                WinRT.Interop.WindowNative.GetWindowHandle(this),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "OtpClipboard", "WindowDiagnostics"));
            Title = "验证码剪贴板 · 拖动诊断";
        }
        Activated += (sender, args) =>
        {
            // 从 Windows“启动应用”设置返回后重新读取系统状态。
            if (args.WindowActivationState != WindowActivationState.Deactivated && RootFrame.Content is MainPage page)
                _ = page.RefreshStartupAsync();
        };
        Closed += (_, _) =>
        {
            _dragDiagnostics?.Dispose();
            RootFrame.Content = null;
        };
    }
}
