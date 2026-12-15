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
        var stopped = new TaskCompletionSource();
        using var pool = new SharedConnectionPool<Handle>(async (_, token) =>
        {
            using var registration = token.Register(() => stopped.TrySetResult());
            await Task.Delay(Timeout.Infinite, token);
            return new Handle();
        });
        using var cts = new CancellationTokenSource();
        var task = pool.RentAsync("one", cts.Token);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        await stopped.Task.WaitAsync(TimeSpan.FromSeconds(3));
    }
}
