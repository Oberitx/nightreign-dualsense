using System.Diagnostics;
using NightreignDualSense.Companion;

namespace NightreignDualSense.Tests;

public sealed class CompanionPipeTimingTests
{
    private static ProducerFrame Frame() => new(1, Monotonic.Now, FrameKind.Release, default, default, null, null, null);

    [Fact]
    public async Task EncodingTimeDoesNotConsumeWriteBudget()
    {
        using var oldBudget = new CancellationTokenSource(TimeSpan.FromMilliseconds(40));
        Thread.Sleep(120);
        using var oldStream = new MemoryStream();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await oldStream.WriteAsync(LocalPipe.Encode(Frame()), oldBudget.Token));
        using var stream = new MemoryStream();
        var watch = Stopwatch.StartNew();
        await CompanionPipe.WriteFrameAsync(stream, Frame(), CancellationToken.None, frame =>
        {
            Thread.Sleep(120);
            return LocalPipe.Encode(frame);
        });
        Assert.True(watch.ElapsedMilliseconds >= 120);
        Assert.True(stream.Length > 4);
    }

    [Fact]
    public void GeneralMessagesRetainCauseButRedactDeviceAndFrames()
    {
        string message = Program.SafeMessage("transport failed for 12:34:56:78:9A:BC {\"raw\":42}");
        Assert.Contains("transport failed", message);
        Assert.DoesNotContain("12:34:56:78:9A:BC", message);
        Assert.DoesNotContain("raw", message);
    }

    [Fact]
    public async Task BlockedWriteReportsItsTimeoutAndPreservesCause()
    {
        using var stream = new BlockingStream();
        var error = await Assert.ThrowsAsync<CompanionPipeException>(async () =>
            await CompanionPipe.WriteFrameAsync(stream, Frame(), CancellationToken.None));
        Assert.Contains("write timed out", error.Message);
        Assert.IsAssignableFrom<OperationCanceledException>(error.InnerException);
    }

    [Fact]
    public async Task UserCancellationIsNotReportedAsWriteTimeout()
    {
        using var stream = new BlockingStream();
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await CompanionPipe.WriteFrameAsync(stream, Frame(), stop.Token));
    }

    [Fact]
    public void SlowConnectionResetsCadenceButRealGapStillFailsClosed()
    {
        var cadence = new CompanionCadence();
        Assert.False(cadence.Missed(0));
        cadence.Reset(); // Successful connection completed after a long handshake.
        Assert.False(cadence.Missed(200 * Monotonic.Millisecond));
        Assert.True(cadence.Missed(301 * Monotonic.Millisecond));
        Assert.False(cadence.Missed(320 * Monotonic.Millisecond));
    }

    private sealed class BlockingStream : MemoryStream
    {
        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) =>
            await Task.Delay(Timeout.Infinite, cancellationToken);
    }
}
