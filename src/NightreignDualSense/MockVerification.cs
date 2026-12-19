using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using NightreignDualSense.Companion;
using NightreignDualSense.Telemetry;

namespace NightreignDualSense;

internal static class MockVerification
{
    private const string ArmedLine = "armed:";
    private const string ReportLine = "fixture:";
    private const int DszIndex = 1;

    private enum Flavor { Bluetooth, Usb, Idle, Legacy, Silent, Invalid, Replacement, Disconnect }
    private enum Finish { Kill, Stall, Clean, MenuRecovery }
    private sealed record Case(Flavor Flavor, Finish Finish, EndReason End, CleanupState Cleanup, int? PulseType = null,
        bool Companion = false);
    private readonly record struct Timing(double KillMs, double HeartbeatMs, double ReleaseMs = 0);
    private sealed record Receipt(long At, Instruction[] Instructions);
    private sealed record Transcript(HostReport Host, Receipt[] Packets, ProducerFrame[]? Frames = null);

    public static async Task<int> RunAsync(bool companion = false)
    {
        Case[] cases = companion ?
        [
            new(Flavor.Bluetooth, Finish.Kill, EndReason.PipeClosed, CleanupState.Sent, 100, true),
            new(Flavor.Legacy, Finish.Kill, EndReason.PipeClosed, CleanupState.Sent, Companion: true),
            new(Flavor.Usb, Finish.Stall, EndReason.LeaseExpired, CleanupState.Sent, 101, true),
            new(Flavor.Idle, Finish.Clean, EndReason.CleanStop, CleanupState.Sent, 101, true),
            new(Flavor.Bluetooth, Finish.MenuRecovery, EndReason.CleanStop, CleanupState.Sent, 100, true),
            new(Flavor.Legacy, Finish.MenuRecovery, EndReason.CleanStop, CleanupState.Sent, Companion: true),
            new(Flavor.Replacement, Finish.Clean, EndReason.OwnerLost, CleanupState.OwnerUnavailable, 100, true),
            new(Flavor.Disconnect, Finish.Clean, EndReason.DeviceLost, CleanupState.DeviceUnverified, 100, true)
        ] :
        [
            new(Flavor.Bluetooth, Finish.Kill, EndReason.PipeClosed, CleanupState.Sent, 100),
            new(Flavor.Legacy, Finish.Kill, EndReason.PipeClosed, CleanupState.Sent),
            new(Flavor.Usb, Finish.Stall, EndReason.LeaseExpired, CleanupState.Sent, 101),
            new(Flavor.Idle, Finish.Clean, EndReason.CleanStop, CleanupState.Sent, 101),
            new(Flavor.Silent, Finish.Clean, EndReason.StartupRejected, CleanupState.NotNeeded),
            new(Flavor.Invalid, Finish.Clean, EndReason.StartupRejected, CleanupState.NotNeeded),
            new(Flavor.Replacement, Finish.Clean, EndReason.OwnerLost, CleanupState.OwnerUnavailable, 100),
            new(Flavor.Disconnect, Finish.Clean, EndReason.DeviceLost, CleanupState.DeviceUnverified, 100)
        ];
        double maxKill = 0;
        double maxLastHeartbeat = 0;
        double maxRelease = 0;
        foreach (var test in cases)
        {
            try
            {
                var timings = await VerifyAsync(test);
                maxKill = Math.Max(maxKill, timings.KillMs);
                maxLastHeartbeat = Math.Max(maxLastHeartbeat, timings.HeartbeatMs);
                maxRelease = Math.Max(maxRelease, timings.ReleaseMs);
                string release = companion ? FormattableString.Invariant($", menuMs={timings.ReleaseMs:F1}") : "";
                Console.WriteLine(FormattableString.Invariant(
                    $"{test.Flavor}/{test.Finish}: {test.End}, {test.Cleanup}; killMs={timings.KillMs:F1}, lastHeartbeatMs={timings.HeartbeatMs:F1}{release}."));
            }
            catch (Exception error) when (error is InvalidOperationException or IOException or OperationCanceledException
                or System.ComponentModel.Win32Exception or JsonException)
            {
                Console.Error.WriteLine($"Mock {test.Flavor}/{test.Finish} failed: {error.Message}");
                return 2;
            }
        }
        Console.WriteLine(FormattableString.Invariant(
            $"{cases.Length} {(companion ? "companion " : "")}mock cases passed. Max kill-to-datagram={maxKill:F1} ms; max last-heartbeat-to-datagram={maxLastHeartbeat:F1} ms."));
        if (companion)
            Console.WriteLine(FormattableString.Invariant($"Max menu-to-release={maxRelease:F1} ms."));
        return 0;
    }

    private static async Task<Timing> VerifyAsync(Case test)
    {
        string pipe = LocalPipe.UniqueName();
        string backend = test.Flavor == Flavor.Legacy ? "legacy" : "dsz";
        string[] hostArgs = ["__fixture-host", pipe, test.Flavor.ToString()];
        using var host = ChildProcess.StartSelf(true, test.Companion ? [.. hostArgs, "companion"] : hostArgs);
        var armed = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<Transcript> transcript = ReadTranscriptAsync(host, armed);
        Process? producer = null;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            producer = ChildProcess.StartSelf(test.Companion, test.Companion ? "__fixture-companion-producer" : "__fixture-producer",
                pipe, backend, test.Finish.ToString());
            Task<string>? producerOutput = test.Companion ? producer.StandardOutput.ReadToEndAsync() : null;
            long? killAt = null;
            if (test.Finish == Finish.Kill)
            {
                await armed.Task.WaitAsync(timeout.Token);
                killAt = Monotonic.Now;
                producer.Kill(entireProcessTree: false);
            }
            await host.WaitForExitAsync(timeout.Token);
            await producer.WaitForExitAsync(timeout.Token);
            var observed = await transcript.WaitAsync(timeout.Token);
            Check(host.ExitCode == 0, $"Fixture host exit={host.ExitCode}.");
            Check(test.Finish == Finish.Kill || producer.ExitCode == 0, $"Fixture producer exit={producer.ExitCode}.");
            return test.Companion ? VerifyCompanionTranscript(test, observed, armed.Task, killAt, await producerOutput!.WaitAsync(timeout.Token))
                : VerifyTranscript(test, observed, armed.Task, killAt);
        }
        finally
        {
            if (producer is not null)
            {
                await ReapAsync(producer);
                producer.Dispose();
            }
            await ReapAsync(host);
        }
    }

    private static Timing VerifyTranscript(Case test, Transcript transcript, Task<long> armed, long? killAt)
    {
        var report = transcript.Host;
        var packets = transcript.Packets;
        Check(report.End == test.End && report.Cleanup == test.Cleanup,
            $"Expected {test.End}/{test.Cleanup}, got {report.End}/{report.Cleanup}.");
        var instructions = packets.SelectMany(packet => packet.Instructions).ToArray();
        int index = test.Flavor == Flavor.Legacy ? 0 : DszIndex;
        Check(instructions.All(item => item.Type == 0 ? item.Parameters.Length == 0
            : item.Parameters.Length > 0 && item.Parameters[0] == index), "Wrong target index or status shape.");
        if (test.End == EndReason.StartupRejected)
        {
            Check(instructions.Length == 1 && instructions[0].Type == 0, "A failed status sent more than one status query.");
            Check(report.Status == (test.Flavor == Flavor.Silent ? StatusState.TimedOut : StatusState.Invalid),
                $"Unexpected failed status: {report.Status}.");
            return default;
        }

        Check(armed.IsCompletedSuccessfully, "The final non-neutral trigger pair was not observed.");
        Check(instructions.Any(x => x.Type == 1 && x.Parameters.SequenceEqual(new[] { index, 1, 13, 3, 2 })),
            "Resistance packet missing.");
        Check(instructions.Any(x => x.Type == 1 && x.Parameters.SequenceEqual(new[] { index, 2, 14, 3, 6, 2, 2 })),
            "Bow packet missing.");
        Check(packets.Any(packet => packet.At < armed.Result && NeutralPair(packet, index)), "Menu neutral pair missing.");
        if (test.Flavor == Flavor.Legacy)
            Check(instructions.All(item => item.Type == 1), "Legacy received a non-trigger command.");
        else
        {
            Check(instructions.Any(item => item.Type == 0), "DSZ did not receive a status query.");
            VerifyPulses(instructions, test.PulseType!.Value, index);
        }

        if (test.Cleanup != CleanupState.Sent)
        {
            Check(packets.Where(packet => packet.At > armed.Result).All(packet =>
                test.Flavor == Flavor.Disconnect && packet.Instructions.All(item => item.Type == 0)),
                "Output or old-session cleanup reached the endpoint after replacement/disconnect.");
            return default;
        }

        var terminal = packets.Where(packet => packet.At > armed.Result && (test.Flavor == Flavor.Legacy
            ? NeutralPair(packet, 0) : packet.Instructions is [{ Type: 7 }])).ToArray();
        Check(terminal.Length == 1, "Missing or duplicated terminal cleanup.");
        Check(packets.Last() == terminal[0], "Datagrams were sent after terminal cleanup.");
        Check(report.LastHeartbeat is not null, "The host did not record a valid heartbeat.");
        double heartbeatMs = ToMilliseconds(terminal[0].At - report.LastHeartbeat!.Value);
        Check(heartbeatMs is >= 0 and <= 350, $"Cleanup missed the heartbeat bound ({heartbeatMs:F1} ms).");
        if (test.Finish == Finish.Stall)
            Check(heartbeatMs >= 250, $"The active pipe was closed before its lease expired ({heartbeatMs:F1} ms).");
        double killMs = killAt is long killed ? ToMilliseconds(terminal[0].At - killed) : 0;
        Check(killMs is >= 0 and <= 350, $"Cleanup missed the kill bound ({killMs:F1} ms).");
        return new(killMs, heartbeatMs);
    }

    private static Timing VerifyCompanionTranscript(Case test, Transcript transcript, Task<long> armed, long? killAt, string producerOutput)
    {
        var report = transcript.Host;
        Check(report.End == test.End && report.Cleanup == test.Cleanup,
            $"Expected {test.End}/{test.Cleanup}, got {report.End}/{report.Cleanup}.");
        Check(armed.IsCompletedSuccessfully, "The companion did not establish a debounced trigger overlay.");

        bool legacy = test.Flavor == Flavor.Legacy;
        int index = legacy ? 0 : DszIndex;
        var instructions = transcript.Packets.SelectMany(packet => packet.Instructions).ToArray();
        Check(instructions.All(item => item.Type == 0 ? !legacy && item.Parameters.Length == 0
            : item.Parameters.Length != 0 && item.Parameters[0] == index), "Wrong companion target or status shape.");
        Check(instructions.Any(item => item.Type == 1 && item.Parameters.SequenceEqual(new[] { index, 1, 13, 4, 2 }))
            && instructions.Any(item => item.Type == 1 && item.Parameters.SequenceEqual(new[] { index, 2, 13, 5, 3 })),
            "The companion did not send the verified setpoints.");
        if (legacy)
            Check(instructions.All(item => item.Type == 1), "Legacy received a non-trigger command.");
        else
        {
            var pulses = instructions.Where(item => item.Type is 100 or 101).ToArray();
            Check(pulses.Length == (test.Finish == Finish.MenuRecovery ? 2 : 1) && pulses.All(item => item.Type == test.PulseType),
                "The companion did not route the expected mock pulses.");
        }

        var release = transcript.Packets.Where(packet => packet.At > armed.Result && (legacy ? NeutralPair(packet, 0)
            : packet.Instructions is [{ Type: 7 }])).ToArray();
        if (test.Cleanup != CleanupState.Sent)
        {
            Check(release.Length == 0 && transcript.Packets.Where(packet => packet.At > armed.Result).All(packet =>
                test.Flavor == Flavor.Disconnect && packet.Instructions.All(item => item.Type == 0)),
                "The companion wrote to a replaced owner or device.");
            return default;
        }

        bool menu = test.Finish == Finish.MenuRecovery;
        Check(release.Length == (menu ? 2 : 1) && transcript.Packets.Last() == release[^1],
            $"Expected {(menu ? 2 : 1)} final cleanup datagrams, got {release.Length} from {transcript.Packets.Length} datagrams and {report.TriggerPackets} trigger updates.");
        Check(report.LastHeartbeat is not null, "Missing companion heartbeat.");
        double heartbeatMs = ToMilliseconds(release[^1].At - report.LastHeartbeat!.Value);
        Check(heartbeatMs is >= 0 and <= 250, $"Companion heartbeat cleanup exceeded 250 ms ({heartbeatMs:F1} ms).");
        if (test.Finish == Finish.Stall)
            Check(heartbeatMs >= Lease.CompanionDuration / Monotonic.Millisecond, "Repeated stale data renewed or ended the lease incorrectly.");
        double killMs = killAt is long killed ? ToMilliseconds(release[^1].At - killed) : 0;
        Check(killMs is >= 0 and <= 250, $"Companion kill cleanup exceeded 250 ms ({killMs:F1} ms).");

        double releaseMs = 0;
        if (menu)
        {
            var marks = producerOutput.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            Check(marks.Length == 2, "Missing menu and recovery times.");
            long menuAt = long.Parse(marks[0], System.Globalization.CultureInfo.InvariantCulture);
            long recoveredAt = long.Parse(marks[1], System.Globalization.CultureInfo.InvariantCulture);
            releaseMs = ToMilliseconds(release[0].At - menuAt);
            Check(releaseMs is >= 0 and <= 250, $"Companion menu cleanup exceeded 250 ms ({releaseMs:F1} ms).");
            Check(release[0].At < recoveredAt && transcript.Packets
                .Where(packet => packet.At > release[0].At && packet.At < recoveredAt)
                .All(packet => packet.Instructions.All(item => item.Type == 0)), "Companion actuated while the gate was suspended.");
            Check(transcript.Packets.Any(packet => packet.At >= recoveredAt && packet.Instructions.Any(item => item is { Type: 1, Parameters.Length: >= 5 })),
                "Fresh cleared samples did not rearm the companion.");
        }
        return new(killMs, heartbeatMs, releaseMs);
    }

    private static void VerifyPulses(Instruction[] instructions, int type, int index)
    {
        var pulses = instructions.Where(item => item.Type is 100 or 101).ToArray();
        Check(pulses.Length == 5 && pulses.All(item => item.Type == type),
            $"Expected five type {type} samples, got {pulses.Length} pulses.");
        int[][] expected = type == 100
            ? [[index, 16, 24, 220, 45], [index, 26, 20, 60, 150], [index, 4, 22, 140, 55],
               [index, 12, 12, 65, 45], [index, 12, 12, 65, 45]]
            : [[index, 24, 61, 45], [index, 66, 30, 150], [index, 12, 55, 55],
               [index, 31, 15, 45], [index, 31, 15, 45]];
        Check(pulses.Select((pulse, i) => pulse.Parameters.SequenceEqual(expected[i])).All(matches => matches),
            "Wrong sample parameters or order.");
    }

    private static bool NeutralPair(Receipt packet, int index) =>
        packet.Instructions is [{ Type: 1 } left, { Type: 1 } right]
        && left.Parameters.SequenceEqual(new[] { index, 1, 0 }) && right.Parameters.SequenceEqual(new[] { index, 2, 0 });

    private static double ToMilliseconds(long elapsed) => (double)elapsed / Monotonic.Millisecond;

    private static void Check(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }

    private static async Task ReapAsync(Process process)
    {
        if (!process.HasExited)
        {
            try { process.Kill(entireProcessTree: false); }
            catch (InvalidOperationException) when (process.HasExited) { }
        }
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(2));
    }

    private static async Task<Transcript> ReadTranscriptAsync(Process host, TaskCompletionSource<long> armed)
    {
        Transcript? transcript = null;
        while (await host.StandardOutput.ReadLineAsync() is string line)
        {
            if (line.StartsWith(ArmedLine, StringComparison.Ordinal) && long.TryParse(line[ArmedLine.Length..], out long at))
                armed.TrySetResult(at);
            if (line.StartsWith(ReportLine, StringComparison.Ordinal))
                transcript = JsonSerializer.Deserialize<Transcript>(line[ReportLine.Length..]);
        }
        armed.TrySetCanceled();
        return transcript ?? throw new InvalidOperationException($"Fixture host did not report (exit={host.ExitCode}).");
    }

    public static async Task<int> RunHostAsync(string pipe, string flavorName, bool companion = false, bool isolatedCompanion = false)
    {
        if (!Enum.TryParse(flavorName, false, out Flavor flavor) || !Enum.IsDefined(flavor))
            return 2;

        // Mock output can only address the socket this process already owns. No address or port is accepted here.
        using var receiver = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp)
        {
            ExclusiveAddressUse = true
        };
        receiver.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        int port = ((IPEndPoint)receiver.LocalEndPoint!).Port;
        Check(port != CommandOptions.DefaultPort, "A fixture must use an isolated ephemeral port.");
        Backend backend = flavor == Flavor.Legacy ? Backend.Legacy : Backend.Dsz;
        var resolver = new FixtureResolver(port, backend);
        var received = new List<Receipt>();
        var frames = new List<ProducerFrame>();
        using var stop = new CancellationTokenSource();
        Task loop = ReceiveAsync(receiver, flavor, resolver, received, stop.Token);
        try
        {
            if (isolatedCompanion)
                await Task.Delay(200); // Exercise a slow child startup without contacting a real listener.
            ListenerStamp? stamp = isolatedCompanion ? ListenerStamp.From(resolver.Resolve(port).Identity!) : null;
            var report = await OutputHost.RunAsync(pipe, port, backend, backend == Backend.Dsz ? DszIndex : null, resolver,
                companion: companion, expectedOwner: stamp, accepted: isolatedCompanion ? frames.Add : null);
            await Task.Delay(35);
            stop.Cancel();
            await loop;
            Console.WriteLine(ReportLine + JsonSerializer.Serialize(new Transcript(report, [.. received], isolatedCompanion ? [.. frames] : null)));
            return 0;
        }
        finally
        {
            stop.Cancel();
            await loop;
        }
    }

    public static async Task<int> RunColdCompanionAsync()
    {
        // This is the same preparation as live ObserveAsync, in a fresh producer process.
        LocalPipe.Warmup();
        Task<string>? hostOutput = null;
        var options = CompanionOptions.Parse([])!;
        using var output = new CompanionPipe(options, name =>
        {
            var child = ChildProcess.StartSelf(true, "__companion-output", "--isolated-fixture", name);
            hostOutput = child.StandardOutput.ReadToEndAsync();
            return child;
        });
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var policy = new CompanionPolicy(Evidence.Fixture);
        var sample = FixtureEquipment();
        var cadence = new CompanionCadence();
        long before = Monotonic.Now;
        var staleControl = new ControlState(GameplayState.Active, true, 0, 0,
            new TriggerInputStamp(1, before, before + 90 * Monotonic.Millisecond));
        cadence.Missed(before - 20 * Monotonic.Millisecond);
        policy.Observe(sample, staleControl, before - 20 * Monotonic.Millisecond, before - 20 * Monotonic.Millisecond);
        Check(!cadence.Missed(before), "Initial cadence unexpectedly failed.");
        var active = policy.Observe(sample, staleControl, before, before);
        Check(active.State == DecisionState.Active, "Initial policy did not become active.");
        var watch = Stopwatch.StartNew();
        Check(!await output.ObserveAsync(active, staleControl, before, timeout.Token), "Connection replayed an old decision.");
        double handshakeMs = watch.Elapsed.TotalMilliseconds;
        long connectedAt = Monotonic.Now;
        Check(handshakeMs >= 100, "Slow-connection fixture did not exceed the frame age.");
        cadence.Reset(); // Same reset as the live loop after a successful connection.
        long baselineAt = Monotonic.Now;
        Check(!cadence.Missed(baselineAt), "Slow connection was treated as a sampling gap.");
        var baselineControl = new ControlState(GameplayState.Active, true, 0, 0,
            new TriggerInputStamp(1, baselineAt, baselineAt + 90 * Monotonic.Millisecond));
        var baseline = policy.Observe(sample, baselineControl, baselineAt, baselineAt);
        Check(baseline.State == DecisionState.Baseline, "A fresh baseline was not required after the slow connection.");
        Check(!await output.ObserveAsync(baseline, baselineControl, baselineAt, timeout.Token), "Baseline produced output.");
        await Task.Delay(20, timeout.Token);
        long last = baselineAt;
        for (int i = 0; i < 20; i++)
        {
            long now = Monotonic.Now;
            Check(!cadence.Missed(now), "Unexpected sampling gap in fixture.");
            var control = new ControlState(GameplayState.Active, true, 0, 0,
                new TriggerInputStamp(1, now, now + 90 * Monotonic.Millisecond));
            active = policy.Observe(sample, control, now, now);
            Check(active.State == DecisionState.Active, "Fresh fixture did not become active.");
            Check(await output.ObserveAsync(active, control, now, timeout.Token), "Active fixture frame was not sent.");
            last = now;
            await Task.Delay(20, timeout.Token);
        }
        Check(cadence.Missed(last + 101 * Monotonic.Millisecond), "A real sampling gap was not detected.");
        long gapAt = Monotonic.Now;
        var gap = policy.Observe(new SampleReading(null, [], TelemetryIssue.CadenceGap, 1, false),
            baselineControl, gapAt, gapAt);
        Check(gap.State == DecisionState.TelemetryGap, "The missed frame did not fail closed.");
        await output.ObserveAsync(gap, default, gapAt, timeout.Token);
        await Task.Delay(80, timeout.Token);
        int exit = await output.FinishAsync();
        string transcriptText = await hostOutput!.WaitAsync(timeout.Token);
        string? line = transcriptText.Split('\n').FirstOrDefault(x => x.StartsWith(ReportLine, StringComparison.Ordinal));
        var transcript = line is null ? null : JsonSerializer.Deserialize<Transcript>(line[ReportLine.Length..]);
        Check(exit == 0 && transcript is not null, "Cold host did not exit cleanly with a transcript.");
        var observed = transcript!;
        Check(observed.Host.End == EndReason.CleanStop && observed.Host.Cleanup == CleanupState.Sent,
            $"Cold host ended {observed.Host.End}/{observed.Host.Cleanup}.");
        Check(observed.Frames is [{ Sequence: 1, Kind: FrameKind.Active } first, ..]
            && first.Timestamp > before && first.InputStamp?.ObservedAt > before,
            "The first accepted frame was missing or reused the pre-connection sample.");
        ProducerFrame[] acceptedFrames = observed.Frames ?? [];
        Check(acceptedFrames.Any(f => f.Kind == FrameKind.Release) && acceptedFrames.Any(f => f.Kind == FrameKind.Stop),
            "Release or stop was not accepted.");
        Check(observed.Packets.Any(p => p.Instructions.Any(i => i.Type == 1 && i.Parameters.Length >= 5))
            && observed.Packets.Any(p => p.Instructions.Any(i => i.Type == 7)), "Mock resistance or restore missing.");
        var releasedFrame = acceptedFrames.First(f => f.Kind == FrameKind.Release);
        var restore = observed.Packets.First(p => p.Instructions.Any(i => i.Type == 7));
        double cleanupMs = ToMilliseconds(restore.At - releasedFrame.Timestamp);
        double firstDelayMs = ToMilliseconds(acceptedFrames[0].Timestamp - connectedAt);
        Check(cleanupMs is >= 0 and < 350, "Release to mock cleanup exceeded its bound.");
        Console.WriteLine(FormattableString.Invariant($"cold production pipe: handshakeMs={handshakeMs:F1}, firstDelayMs={firstDelayMs:F1}, first=Active/1, frames={acceptedFrames.Length}, cleanupMs={cleanupMs:F1}, end={observed.Host.End}, cleanup={observed.Host.Cleanup}."));
        return 0;
    }

    public static async Task<int> RunCompanionFaultAsync(string phase)
    {
        if (phase == "write")
        {
            using var blocked = new FixtureBlockedWrite();
            await CompanionPipe.WriteFrameAsync(blocked, new ProducerFrame(1, Monotonic.Now, FrameKind.Release,
                default, default, null, null, null), CancellationToken.None);
            return 0;
        }
        if (phase is not ("connect" or "ready" or "route" or "invalid-route" or "finish" or "cancel" or "early"))
            return 2;
        LocalPipe.Warmup();
        var options = CompanionOptions.Parse([])!;
        using var output = new CompanionPipe(options,
            name => ChildProcess.StartSelf(false, "__fixture-companion-fault-host", name, phase), TimeSpan.FromMilliseconds(800));
        using var stop = new CancellationTokenSource();
        if (phase == "cancel")
            stop.CancelAfter(TimeSpan.FromMilliseconds(400));
        int finish = 0;
        try
        {
            await output.ObserveAsync(new CompanionDecision(DecisionState.Active),
                new ControlState(GameplayState.Active, true), Monotonic.Now, stop.Token);
            if (phase == "early")
                await Task.Delay(300);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        finally { finish = await output.FinishAsync(); }
        return finish;
    }

    public static async Task<int> RunCompanionFaultHostAsync(string name, string phase)
    {
        if (phase == "connect")
        {
            await Task.Delay(3000);
            return 0;
        }
        using var server = LocalPipe.Listen(name);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        await server.WaitForConnectionAsync(deadline.Token);
        if (phase is "route" or "invalid-route" or "finish" or "early")
            await LocalPipe.ReadyAsync(server, deadline.Token);
        if (phase == "invalid-route")
        {
            await server.WriteAsync(new byte[] { 255 }, deadline.Token);
            return 0;
        }
        if (phase is "finish" or "early")
        {
            var target = new DszDevice(1, Connection.Usb, 0, true, false, null, null, null, null)
                { Identity = new string('1', 64) };
            await LocalPipe.WriteInputTargetAsync(server, target, deadline.Token);
        }
        if (phase == "early")
            return 0;
        if (phase == "cancel")
        {
            byte[] data = new byte[1024];
            await server.ReadAsync(data, deadline.Token);
            return 0;
        }
        await Task.Delay(3000);
        return 0;
    }

    private sealed class FixtureBlockedWrite : MemoryStream
    {
        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) =>
            await Task.Delay(Timeout.Infinite, cancellationToken);
    }

    private static async Task ReceiveAsync(Socket receiver, Flavor flavor, FixtureResolver resolver, List<Receipt> received,
        CancellationToken token)
    {
        byte[] bytes = new byte[4096];
        EndPoint any = new IPEndPoint(IPAddress.Loopback, 0);
        bool armed = false;
        try
        {
            while (true)
            {
                SocketReceiveFromResult packet;
                try { packet = await receiver.ReceiveFromAsync(bytes.AsMemory(), SocketFlags.None, any, token); }
                catch (SocketException error) when (error.SocketErrorCode == SocketError.ConnectionReset) { continue; }
                long at = Monotonic.Now;
                using var doc = JsonDocument.Parse(bytes.AsMemory(0, packet.ReceivedBytes));
                var instructions = doc.RootElement.GetProperty("instructions").Deserialize<Instruction[]>()!;
                received.Add(new Receipt(at, instructions));

                if (!armed && instructions.Count(item => item is { Type: 1, Parameters.Length: >= 5 }) == 2)
                {
                    armed = true;
                    if (flavor == Flavor.Replacement)
                        resolver.Replace();
                    Console.WriteLine(ArmedLine + at);
                }

                if (flavor is not (Flavor.Legacy or Flavor.Silent))
                {
                    byte[] response = DszReply(flavor, armed && flavor == Flavor.Disconnect);
                    await receiver.SendToAsync(response.AsMemory(), SocketFlags.None, packet.RemoteEndPoint, token);
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private static byte[] DszReply(Flavor flavor, bool disconnected)
    {
        if (flavor == Flavor.Invalid)
            return "{broken"u8.ToArray();
        if (disconnected)
            return """{"Status":"OK","isControllerConnected":false,"Devices":[]}"""u8.ToArray();
        var devices = Enumerable.Range(0, 2).Select(index => new
        {
            Index = index,
            MacAddress = $"02:00:00:00:00:0{index}",
            DeviceType = index,
            ConnectionType = flavor == Flavor.Usb ? 0 : 1,
            IsSupportAT = true,
            HapticsActive = flavor != Flavor.Idle,
            InputHz = 249,
            StreamHz = 333,
            StreamPackets = 18,
            BatteryLevel = 75
        });
        return JsonSerializer.SerializeToUtf8Bytes(new { Status = "OK", isControllerConnected = true, Devices = devices });
    }

    private sealed class FixtureResolver(int port, Backend backend) : IEndpointResolver
    {
        private readonly WindowsUdpTable table = new();
        private readonly EndpointIdentity owner = new(port, backend, (uint)Environment.ProcessId,
            1, "fixture-only", new Version(0, 0, 0, 0), false);
        private int replaced;

        public OwnerObservation Resolve(int requested)
        {
            if (requested != port)
                return new(OwnerState.Unknown);
            var rows = table.Read(port);
            if (!rows.Readable || rows.Matches is not [{ Wildcard: false } row] || row.Pid != owner.Pid)
                return new(OwnerState.Unverifiable);
            return new(OwnerState.Verified, Volatile.Read(ref replaced) == 0 ? owner : owner with { CreationTime = 2 });
        }

        public void Replace() => Volatile.Write(ref replaced, 1);
    }

    public static async Task<int> RunProducerAsync(string pipeName, string backendName, string finishName)
    {
        if (CommandOptions.ParseBackend(backendName) is not Backend backend
            || !Enum.TryParse(finishName, false, out Finish finish) || !Enum.IsDefined(finish))
            return 2;

        using var pipe = LocalPipe.Connect(pipeName);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var producer = new Producer(pipe);
        try
        {
            if (!await producer.ConnectAsync(deadline.Token))
                return 0;
            await Bench.SamplesAsync(producer, backend == Backend.Dsz, null, deadline.Token);
            await producer.StageAsync(finish == Finish.Kill ? 6_000 : 210, FrameKind.Active,
                Bench.LowResistance, Bench.LowBow, null, deadline.Token);
            if (finish == Finish.Clean)
                await producer.StopAsync(deadline.Token);
            if (finish == Finish.Stall)
                await pipe.WriteAsync(new byte[] { 10 }, deadline.Token); // Leave an incomplete length prefix in the pipe.
            await LocalPipe.WaitReadyAsync(pipe, deadline.Token);
            return 0;
        }
        catch (IOException)
        {
            return 0; // The watchdog closed the pipe, including the simulated disconnect/replacement.
        }
    }

    public static async Task<int> RunCompanionProducerAsync(string pipeName, string finishName)
    {
        if (!Enum.TryParse(finishName, false, out Finish finish) || !Enum.IsDefined(finish))
            return 2;
        using var pipe = LocalPipe.Connect(pipeName);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var producer = new Producer(pipe);
        var frames = new CompanionFrames();
        var policy = new CompanionPolicy(Evidence.Fixture);
        var sample = FixtureEquipment();
        var active = new ControlState(GameplayState.Active, true, 0, 0);

        // Warm policy and pipe serialization before measuring a lease in a fresh fixture process.
        var warmup = new CompanionPolicy(Evidence.Fixture);
        warmup.Observe(sample, active, 0, 0);
        var warmed = warmup.Observe(sample, active, Monotonic.Millisecond, Monotonic.Millisecond);
        await LocalPipe.WriteAsync(Stream.Null, new CompanionFrames().Active(
            warmed with { Cues = [CueKind.LightAttackHeavy] }, active, Monotonic.Millisecond), deadline.Token);

        async Task<ProducerFrame> StageAsync(int ms)
        {
            long until = Monotonic.Now + ms * Monotonic.Millisecond;
            ProducerFrame sent = default;
            do
            {
                long at = Monotonic.Now;
                var decision = policy.Observe(sample, active, at, at);
                if (decision.State == DecisionState.Active)
                {
                    if (sent.Sequence == 0)
                        decision = decision with { Cues = [CueKind.LightAttackHeavy] };
                    sent = frames.Active(decision, active, at);
                    await LocalPipe.WriteAsync(pipe, sent, deadline.Token);
                }
                await Task.Delay(17, deadline.Token);
            } while (Monotonic.Now < until);
            return sent;
        }

        try
        {
            if (!await producer.ConnectAsync(deadline.Token))
                return 0;
            var valid = await StageAsync(finish == Finish.Kill ? 6_000 : 360);
            if (finish == Finish.MenuRecovery)
            {
                long menuAt = Monotonic.Now;
                Console.WriteLine(menuAt);
                var menu = policy.Observe(sample, new(GameplayState.Menu, true), menuAt, menuAt);
                Check(menu.State == DecisionState.Menu, "Synthetic menu was not classified as a gate loss.");
                await LocalPipe.WriteAsync(pipe, frames.Release(menuAt), deadline.Token);
                await Task.Delay(190, deadline.Token);
                Console.WriteLine(Monotonic.Now);
                await StageAsync(360);
            }
            if (finish == Finish.Stall)
            {
                for (int i = 1; i <= 12; i++)
                {
                    await LocalPipe.WriteAsync(pipe, valid with { Sequence = valid.Sequence + i }, deadline.Token);
                    await Task.Delay(20, deadline.Token);
                }
            }
            else
                await LocalPipe.WriteAsync(pipe, frames.End(Monotonic.Now), deadline.Token);
            await LocalPipe.WaitReadyAsync(pipe, deadline.Token);
            return 0;
        }
        catch (IOException) { return 0; }
    }

    private static SampleReading FixtureEquipment()
    {
        const Evidence grade = Evidence.Fixture;
        var vitals = new VitalsReading(grade, new(600, 600, 600), new(90, 90, 90), new(66, 66, 66));
        var status = new EquipmentField(grade, EquipmentState.Present, null, 0);
        var gear = new EquipmentReading(grade, 10002, 10003, HandStance.OneHanded, null, status, status, status with { SelectedSlot = null });
        var unknown = new ActionReading(Evidence.Unknown, null, null, null);
        return new(new GameReading(vitals, gear, new(new(Evidence.Unknown, null, null, null), unknown, unknown, unknown, unknown)),
            [], TelemetryIssue.None, 0, false);
    }
}
