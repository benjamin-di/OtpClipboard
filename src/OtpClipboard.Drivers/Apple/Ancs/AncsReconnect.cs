namespace OtpClipboard.Drivers;

/// <summary>一次订阅结束后重试。只有成功订阅两个通知通道后才重置等待时间。</summary>
public static class AncsReconnect
{
    public static async Task RunAsync(Func<Action, CancellationToken, Task> listen,
        Action<bool, string> report, CancellationToken stop,
        Func<TimeSpan, CancellationToken, Task>? wait = null)
    {
        wait ??= Task.Delay;
        int delay = 5;
        while (!stop.IsCancellationRequested)
        {
            report(false, "正在连接，请在 iPhone 上允许共享系统通知。");
            string reason = "iPhone 已断开。";
            try
            {
                await listen(() =>
                {
                    if (stop.IsCancellationRequested) return;
                    delay = 5;
                    report(true, "已订阅 iPhone 的新通知。");
                }, stop);
            }
            catch (Exception ex)
            {
                reason = ex switch
                {
                    InvalidOperationException => ex.Message,
                    UnauthorizedAccessException => "请检查蓝牙权限和 iPhone 的“共享系统通知”。",
                    TimeoutException => "读取通知超时。",
                    InvalidDataException or System.Text.DecoderFallbackException => "通知数据不完整。",
                    _ => $"蓝牙连接中断（0x{ex.HResult:X8}）。",
                };
            }

            if (stop.IsCancellationRequested) return;
            report(false, $"{reason} {delay} 秒后重试。");
            try { await wait(TimeSpan.FromSeconds(delay), stop); }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
            delay = Math.Min(delay * 2, 60);
        }
    }
}
