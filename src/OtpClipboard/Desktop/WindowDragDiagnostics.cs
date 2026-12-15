using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace OtpClipboard.Desktop;

/// <summary>
/// 仅通过 --diagnose-window 开启。观察真实的系统移动/缩放消息，不注入输入、不改写窗口行为。
/// 拖动期间只记录内存数据，结束后在线程池写入统计，不采集通知、验证码或窗口内容。
/// </summary>
internal sealed class WindowDragDiagnostics : IDisposable
{
    private const uint EnterSizeMove = 0x231, ExitSizeMove = 0x232, NcDestroy = 0x82;
    private static readonly UIntPtr SubclassId = new(0x4F545044);
    private readonly SubclassProc _callback;
    private readonly Dictionary<uint, List<double>> _samples = [];
    private readonly List<double> _moveIntervals = [];
    private readonly string _directory;
    private IntPtr _window;
    private long _started, _lastMove;
    private uint _startDpi;
    private int _session;

    public WindowDragDiagnostics(IntPtr window, string directory)
    {
        _directory = directory;
        Directory.CreateDirectory(directory);
        _callback = WindowProc;
        if (!SetWindowSubclass(window, _callback, SubclassId, UIntPtr.Zero))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        _window = window;
    }

    private IntPtr WindowProc(IntPtr window, uint message, UIntPtr wParam, IntPtr lParam,
        UIntPtr subclassId, UIntPtr referenceData)
    {
        if (message == NcDestroy)
        {
            Dispose();
            return DefSubclassProc(window, message, wParam, lParam);
        }

        if (message == EnterSizeMove)
        {
            _samples.Clear();
            _moveIntervals.Clear();
            _lastMove = 0;
            _startDpi = DesktopNativeMethods.GetDpiForWindow(window);
            _started = Stopwatch.GetTimestamp();
        }

        long before = Stopwatch.GetTimestamp();
        // WM_MOVING 反映用户拖动时的输入分发间隔；不能把它当作屏幕呈现帧率。
        if (_started != 0 && message == 0x216)
        {
            if (_lastMove != 0 && _moveIntervals.Count < 16384)
                _moveIntervals.Add(Stopwatch.GetElapsedTime(_lastMove, before).TotalMilliseconds);
            _lastMove = before;
        }

        IntPtr result = DefSubclassProc(window, message, wParam, lParam);
        if (_started == 0) return result;

        if (message is 0x3 or 0x5 or 0x46 or 0x47 or 0x83 or 0x84 or 0x216 or 0x214 or 0x2E0)
        {
            double elapsed = Stopwatch.GetElapsedTime(before).TotalMilliseconds;
            if (!_samples.TryGetValue(message, out var samples))
                _samples.Add(message, samples = []);
            if (samples.Count < 16384) samples.Add(elapsed);
        }

        if (message == ExitSizeMove)
        {
            var report = new
            {
                ProcessId = Environment.ProcessId,
                DurationMs = Stopwatch.GetElapsedTime(_started).TotalMilliseconds,
                StartDpi = _startDpi,
                EndDpi = DesktopNativeMethods.GetDpiForWindow(window),
                Messages = _samples.ToDictionary(pair => $"0x{pair.Key:X4}", pair => Summarize(pair.Value)),
                MovingIntervals = Summarize(_moveIntervals),
            };
            _started = 0;
            string file = Path.Combine(_directory,
                $"drag-{Environment.ProcessId}-{++_session:D3}.json");
            _ = Task.Run(() =>
            {
                try
                {
                    File.WriteAllText(file, JsonSerializer.Serialize(report,
                        new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            });
        }
        return result;
    }

    private static object Summarize(List<double> values)
    {
        double[] sorted = values.Order().ToArray();
        return new
        {
            Count = sorted.Length,
            MeanMs = sorted.Length == 0 ? 0 : sorted.Average(),
            P95Ms = sorted.Length == 0 ? 0 : sorted[(int)Math.Ceiling(sorted.Length * 0.95) - 1],
            MaxMs = sorted.Length == 0 ? 0 : sorted[^1],
            Over16Ms = sorted.Count(value => value > 16.67),
        };
    }

    public void Dispose()
    {
        if (_window == IntPtr.Zero) return;
        RemoveWindowSubclass(_window, _callback, SubclassId);
        _window = IntPtr.Zero;
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate IntPtr SubclassProc(IntPtr window, uint message, UIntPtr wParam,
        IntPtr lParam, UIntPtr subclassId, UIntPtr referenceData);

    [DllImport("comctl32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowSubclass(IntPtr window, SubclassProc callback,
        UIntPtr subclassId, UIntPtr referenceData);

    [DllImport("comctl32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RemoveWindowSubclass(IntPtr window, SubclassProc callback, UIntPtr subclassId);

    [DllImport("comctl32.dll")]
    private static extern IntPtr DefSubclassProc(IntPtr window, uint message, UIntPtr wParam, IntPtr lParam);
}
