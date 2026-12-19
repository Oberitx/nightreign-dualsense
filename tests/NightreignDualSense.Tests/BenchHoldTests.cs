using System.Threading.Channels;

namespace NightreignDualSense.Tests;

public sealed class BenchHoldTests
{
    [Theory]
    [InlineData(null, 220)]
    [InlineData("100", 100)]
    [InlineData("1500", 1500)]
    [InlineData("3000", 3000)]
    public void BenchHoldIsOptionalAndBounded(string? value, int expected)
    {
        string[] args = ["--backend", "legacy", "--confirm-released", .. (value is null ? [] : new[] { "--hold-ms", value })];
        var options = Assert.IsType<CommandOptions>(CommandOptions.Parse(args));
        Assert.True(options.ConfirmReleased);
        Assert.Equal(expected, options.HoldMs);
        Assert.DoesNotContain("--hold-ms", options.OutputArguments());
    }

    [Theory]
    [InlineData("99")]
    [InlineData("3001")]
    [InlineData("-1")]
    [InlineData("1.5")]
    [InlineData("2147483648")]
    public void InvalidHoldValuesFailParsing(string invalid) =>
        Assert.Null(CommandOptions.Parse(["--backend", "dsz", "--confirm-released", "--hold-ms", invalid]));

    [Fact]
    public async Task AHoldOverrideDoesNotBypassTheConfirmationGate()
    {
        Assert.Equal(2, await Program.Main(["bench", "--backend", "dsz", "--hold-ms", "1500"]));
    }

    [Fact]
    public async Task LongHoldKeepsItsHeartbeatsMenuReleaseAndOriginalBoundedPulses()
    {
        string name = LocalPipe.UniqueName();
        using var input = LocalPipe.Listen(name);
        using var source = LocalPipe.Connect(name);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await Task.WhenAll(input.WaitForConnectionAsync(stop.Token), source.ConnectAsync(stop.Token));
        var inbox = Channel.CreateUnbounded<ProducerFrame>();
        Task reader = LocalPipe.ReadFramesAsync(input, inbox.Writer, stop.Token);
        try
        {
            var producer = new Producer(source);
            await Bench.SamplesAsync(producer, true, null, stop.Token, 1500);
            await producer.StopAsync(stop.Token);
        }
        finally
        {
            source.Dispose();
            await reader;
        }

        var frames = new List<ProducerFrame>();
        while (inbox.Reader.TryRead(out var frame))
            frames.Add(frame);
        var left = frames.Where(frame => frame.Left == Bench.LowResistance).ToArray();
        var right = frames.Where(frame => frame.Right == Bench.LowBow).ToArray();
        CheckStage(left);
        CheckStage(right);
        Assert.Equal(FrameKind.Menu, frames[0].Kind);
        Assert.Contains(frames, frame => frame.Kind == FrameKind.Menu
            && frame.Sequence > left[^1].Sequence && frame.Sequence < right[0].Sequence);
        Assert.Equal(FrameKind.Stop, frames[^1].Kind);
        var pulses = frames.Where(frame => frame.Pulse is not null).Select(frame => frame.Pulse!.Value).ToArray();
        Assert.Equal(new[] { 45, 150, 55, 45, 45 }, pulses.Select(pulse => pulse.DurationMs));
        Assert.All(pulses, pulse => Assert.True(pulse.DurationMs <= PulseRequest.MaxDurationMs));

        static void CheckStage(ProducerFrame[] frames)
        {
            Assert.True(frames.Length >= 20);
            Assert.InRange((frames[^1].Timestamp - frames[0].Timestamp) / Monotonic.Millisecond, 1350, 1600);
            Assert.All(frames.Zip(frames.Skip(1)), pair => Assert.True(pair.Second.Timestamp - pair.First.Timestamp < Lease.Duration));
        }
    }
}
