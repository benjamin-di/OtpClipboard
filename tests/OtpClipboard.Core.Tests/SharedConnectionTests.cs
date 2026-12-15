namespace OtpClipboard.Core.Tests;

public class SharedConnectionTests
{
    private sealed class Handle : IDisposable
    {
        public int Closed { get; private set; }
        public void Dispose() => Closed++;
    }

    [Fact]
    public async Task SharesOpeningAcrossServicesAndClosesOnlyAfterLastLease()
    {
        int opened = 0;
        var gate = new TaskCompletionSource<Handle>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var pool = new SharedConnectionPool<Handle>((_, _) => { opened++; return gate.Task; });
        using var stop = new CancellationTokenSource();
        var cancelled = pool.RentAsync("ble-x", stop.Token);
        var battery = pool.RentAsync("BLE-X", default);
        var media = pool.RentAsync("ble-x", default);
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled);
        Assert.Equal(1, opened);
        var h = new Handle();
        gate.SetResult(h);
        using var first = await battery;
        using var second = await media;
        Assert.Same(first.Value, second.Value);
        first.Dispose();
        first.Dispose();
        Assert.Equal(0, h.Closed);
        second.Dispose();
        Assert.Equal(1, h.Closed);
    }

    [Fact]
    public async Task OpeningFailureCanBeRetriedAndDevicesAreIsolated()
    {
        int calls = 0;
        using var pool = new SharedConnectionPool<Handle>((_, _) =>
            ++calls == 1 ? throw new IOException() : Task.FromResult(new Handle()));
        await Assert.ThrowsAsync<IOException>(() => pool.RentAsync("a", default));
        using var a = await pool.RentAsync("a", default);
        using var b = await pool.RentAsync("b", default);
        Assert.NotSame(a.Value, b.Value);
        a.Dispose();
        Assert.Equal(0, b.Value.Closed);
        pool.Dispose();
        Assert.Equal(1, b.Value.Closed);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => pool.RentAsync("a", default));
    }

    [Fact]
    public async Task LastCancelledWaiterCancelsUnderlyingOpen()
    {
        // 直接检查工厂收到的令牌，避免 Delay 的取消续体先释放另一个注册回调。
        CancellationToken opening = default;
        using var pool = new SharedConnectionPool<Handle>(async (_, token) =>
        {
            opening = token;
            await Task.Delay(Timeout.Infinite, token);
            return new Handle();
        });
        using var cts = new CancellationTokenSource();
        var task = pool.RentAsync("one", cts.Token);
        Assert.True(opening.CanBeCanceled);
        Assert.False(opening.IsCancellationRequested);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        Assert.True(opening.IsCancellationRequested);
    }
}
