using System.Diagnostics;
using System.IO.Pipes;
using System.Reflection;

namespace NightreignDualSense;

internal static class ChildProcess
{
    public static Process StartSelf(bool captureOutput, params string[] args)
    {
        string executable = Environment.ProcessPath ?? throw new InvalidOperationException("No process image.");
        var settings = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = captureOutput
        };
        if (string.Equals(Path.GetFileName(executable), "dotnet.exe", StringComparison.OrdinalIgnoreCase))
            settings.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
        foreach (string arg in args)
            settings.ArgumentList.Add(arg);
        return Process.Start(settings) ?? throw new InvalidOperationException("The child process did not start.");
    }
}

internal sealed class Producer(NamedPipeClientStream pipe)
{
    public const int HeartbeatMs = 40;
    private long sequence;
    private long pulseId;

    public async Task<bool> ConnectAsync(CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        await pipe.ConnectAsync(deadline.Token);
        return await LocalPipe.WaitReadyAsync(pipe, deadline.Token);
    }

    public ValueTask WriteAsync(FrameKind kind, TriggerSetting left, TriggerSetting right, PulseRequest? pulse,
        CancellationToken token) =>
        LocalPipe.WriteAsync(pipe, new ProducerFrame(++sequence, Monotonic.Now, kind, left, right, 0, 0, pulse), token);

    public ValueTask StopAsync(CancellationToken token) =>
        WriteAsync(FrameKind.Stop, TriggerSetting.Normal, TriggerSetting.Normal, null, token);

    public async Task StageAsync(int durationMs, FrameKind kind, TriggerSetting left, TriggerSetting right,
        PulseRequest? pulse, CancellationToken token)
    {
        if (pulse is PulseRequest request)
            pulse = request with { Id = ++pulseId };
        long until = Monotonic.Now + durationMs * Monotonic.Millisecond;
        do
        {
            await WriteAsync(kind, left, right, pulse, token);
            pulse = null;
            long remaining = until - Monotonic.Now;
            if (remaining <= 0)
                break;
            await Task.Delay(TimeSpan.FromTicks(Math.Min(remaining, HeartbeatMs * Monotonic.Millisecond)), token);
        } while (Monotonic.Now < until);
    }
}

internal static class Bench
{
    public const int DefaultHoldMs = 220;
    public const int MinHoldMs = 100;
    public const int MaxHoldMs = 3000;
    public static readonly TriggerSetting LowResistance = TriggerSetting.Resistance(3, 2);
    public static readonly TriggerSetting LowBow = TriggerSetting.Bow(3, 6, 2, 2);

    public static async Task<int> RunAsync(CommandOptions options, CancellationToken token)
    {
        LocalPipe.Warmup();
        string name = LocalPipe.UniqueName();
        using var pipe = LocalPipe.Connect(name);
        using var host = ChildProcess.StartSelf(true, ["__output", name, .. options.OutputArguments()]);
        Task diagnosticOutput = RelayAsync(host.StandardOutput);
        var producer = new Producer(pipe);
        bool ready = false;
        bool failed = false;
        try
        {
            ready = await producer.ConnectAsync(token);
            if (ready)
            {
                Console.WriteLine("Keep both triggers released. Bench input is synthetic. Press Ctrl+C to exit.");
                await SamplesAsync(producer, options.RequestedBackend == Backend.Dsz, Console.WriteLine, token, options.HoldMs);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or OperationCanceledException)
        {
            failed = true;
            Console.Error.WriteLine("The bench pipe closed or timed out.");
        }
        finally
        {
            if (ready)
            {
                using var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));
                try
                {
                    await producer.StopAsync(stop.Token);
                }
                catch (Exception error) when (error is IOException or OperationCanceledException) { }
            }
        }

        using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await host.WaitForExitAsync(wait.Token);
        await diagnosticOutput.WaitAsync(wait.Token);
        return ready && !failed ? host.ExitCode : 2;
    }

    private static async Task RelayAsync(StreamReader stdout)
    {
        while (await stdout.ReadLineAsync() is string line)
            Console.WriteLine(line);
    }

    public static async Task SamplesAsync(Producer producer, bool feedback, Action<string>? announce,
        CancellationToken token, int holdMs = DefaultHoldMs)
    {
        var normal = TriggerSetting.Normal;
        announce?.Invoke("Normal, both triggers");
        await producer.StageAsync(140, FrameKind.Menu, normal, normal, null, token);
        announce?.Invoke("Resistance, left");
        await producer.StageAsync(holdMs, FrameKind.Active, LowResistance, normal, null, token);
        await producer.StageAsync(120, FrameKind.Menu, normal, normal, null, token);
        announce?.Invoke("Bow, right");
        await producer.StageAsync(holdMs, FrameKind.Active, normal, LowBow, null, token);
        await producer.StageAsync(120, FrameKind.Menu, normal, normal, null, token);

        if (feedback)
        {
            announce?.Invoke("Parry, heavy strike, bow release, heartbeat");
            await producer.StageAsync(140, FrameKind.Active, normal, normal,
                new PulseRequest(0, PulsePriority.Impact, 16, 24, 220, 24, 61, 45), token);
            await producer.StageAsync(220, FrameKind.Active, normal, normal,
                new PulseRequest(0, PulsePriority.Impact, 26, 20, 60, 66, 30, 150), token);
            await producer.StageAsync(160, FrameKind.Active, normal, normal,
                new PulseRequest(0, PulsePriority.Action, 4, 22, 140, 12, 55, 55), token);
            var heartbeat = new PulseRequest(0, PulsePriority.Background, 12, 12, 65, 31, 15, 45);
            await producer.StageAsync(110, FrameKind.Active, normal, normal, heartbeat, token);
            await producer.StageAsync(140, FrameKind.Active, normal, normal, heartbeat, token);
            await producer.StageAsync(100, FrameKind.Menu, normal, normal, null, token);
        }
    }
}
