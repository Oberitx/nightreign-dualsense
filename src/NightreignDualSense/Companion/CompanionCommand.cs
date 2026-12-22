using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using NightreignDualSense.Telemetry;

namespace NightreignDualSense.Companion;

internal static class CompanionCommand
{
    public static async Task<int> RunAsync(string[] args)
    {
        if (args is ["--help"])
        {
            Usage(Console.Out);
            return 0;
        }
        if (CompanionOptions.Parse(args) is not CompanionOptions options)
        {
            Usage(Console.Error);
            return 2;
        }
        if (options.ReplayPath is not null)
            return CompanionReplay.Run(options, Console.Out, Console.Error);

        using var stop = new CancellationTokenSource();
        ConsoleCancelEventHandler cancel = (_, e) => { e.Cancel = true; stop.Cancel(); };
        Console.CancelKeyPress += cancel;
        try { return await ObserveAsync(options, stop.Token); }
        finally { Console.CancelKeyPress -= cancel; }
    }

    internal static long DurationTicks(int seconds, bool portable) =>
        portable ? long.MaxValue : seconds * TimeSpan.TicksPerSecond;

    internal static async Task<int> ObserveAsync(CompanionOptions options, CancellationToken stop, bool portable = false)
    {
        LocalPipe.Warmup();
        using var file = ExecutableFile.Open(options.Telemetry.Image);
        if (file is null)
            return Unavailable("disk", TelemetryIssue.ImageUnavailable);
        ProcessOpen? opened = null;
        (ImageVerification Disk, SamplerBinding? Binding) source;
        try { source = BindSource(file, () => (opened = WindowsGame.Open(file, options.Telemetry.Pid)).Game); }
        catch { opened?.Game?.Dispose(); throw; }
        using var game = opened?.Game;
        if (source.Disk.Issue != TelemetryIssue.None)
            return Unavailable("disk", source.Disk.Issue);
        if (game is null)
            return Unavailable("process", opened?.Issue ?? TelemetryIssue.ProcessNotFound);
        var bound = source.Binding!;
        if (bound.Sampler is not GameSampler sampler)
        {
            if (bound.Details is MappedDetails details)
                Console.Error.WriteLine(TelemetryCommand.MappedMessage(bound.Issue, details));
            return Unavailable("mappedImage", bound.Issue);
        }

        Console.WriteLine("Companion: exact build, process and Menu mapping verified. Roundtable control gate enabled.");
        var policy = new CompanionPolicy(Evidence.StaticCandidate, requireRelease: true);
        using var output = new CompanionPipe(options);
        using var pacer = new SamplePacer(stop);
        long started = Stopwatch.GetTimestamp();
        long duration = DurationTicks(options.Telemetry.DurationSeconds, portable);
        // Match the aligned recording. Short request pulses can fall between 60 Hz samples.
        long interval = TimeSpan.TicksPerSecond / 120;
        var cadence = new CompanionCadence();
        int samples = 0;
        int armedFrames = 0;
        bool terminal = false;
        int outputExit = 0;
        (DecisionState, TriggerPlan, bool, TelemetryIssue, InputIssue)? trace = null;

        try
        {
            while (Stopwatch.GetElapsedTime(started).Ticks < duration)
            {
                stop.ThrowIfCancellationRequested();
                long began = Stopwatch.GetElapsedTime(started).Ticks;
                long sampledAt = Monotonic.Now;
                nint focused = WindowsGame.ForegroundWindow(game.Stamp);
                var sample = cadence.Missed(began)
                    ? sampler.MissedWindow() : sampler.Sample();
                var input = output.ReadInput(Monotonic.Now);
                var control = WindowsControl.Observe(game.Stamp, focused, sampler, input, sampledAt, out var menuIssue);
                var decision = policy.Observe(sample, control, sampledAt, Monotonic.Now);
                if (sample.Values is not null)
                    samples++;

                bool wasStarted = output.Started;
                if (await output.ObserveAsync(decision, control, sampledAt, stop))
                    armedFrames++;
                if (!wasStarted && output.Started)
                    cadence.Reset();
                if (WindowsControl.IsIdentityFailure(menuIssue))
                {
                    Console.Error.WriteLine($"Companion: menu source identity failed ({menuIssue}).");
                    terminal = true;
                    break;
                }
                var current = (decision.State, decision.Triggers, decision.RequestsKnown, sample.Issue, input.Issue);
                if (!portable && current != trace)
                {
                    Console.WriteLine($"Companion: state={decision.State} telemetry={sample.Issue} "
                        + $"weapon={decision.Triggers.Weapon} guard={decision.Triggers.Guard} equipmentKnown={decision.Triggers.EquipmentKnown} "
                        + $"staminaKnown={decision.Triggers.StaminaKnown} requestsKnown={decision.RequestsKnown} input={input.Issue}.");
                    trace = current;
                }
                if (sample.Terminal)
                {
                    if (sample.Details is MappedDetails details)
                        Console.Error.WriteLine(TelemetryCommand.MappedMessage(sample.Issue, details));
                    else
                        Console.Error.WriteLine($"Companion: telemetry source failed ({sample.Issue}).");
                    terminal = true;
                    break;
                }
                await pacer.WaitUntilAsync(started, Math.Min(began + interval, duration), stop);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        finally { outputExit = await output.FinishAsync(); }

        Console.WriteLine($"Companion: validSamples={samples} armedFrames={armedFrames} outputStarted={output.Started}.");
        if (armedFrames == 0)
            Console.Error.WriteLine("Companion stayed unarmed. A positively verified in-game control state is required before output can start.");
        return terminal || outputExit != 0 || (armedFrames == 0 && !stop.IsCancellationRequested) ? 2 : 0;
    }

    internal static (ImageVerification Disk, SamplerBinding? Binding) BindSource(ExecutableFile file,
        Func<ITelemetryTarget?> openTarget, Func<BuildProfile, BuildProfile>? fixtureProfile = null,
        Func<Version?>? readVersion = null)
    {
        var profile = NightreignBuild.CompanionTrace;
        var disk = ImageGate.VerifyInstalled(file, fixtureProfile?.Invoke(profile) ?? profile, readVersion);
        if (disk.Issue != TelemetryIssue.None || openTarget() is not ITelemetryTarget target)
            return (disk, null);
        return (disk, GameSampler.Bind(disk, target, Evidence.StaticCandidate, requireMenu: true));
    }

    private static int Unavailable(string stage, TelemetryIssue issue)
    {
        Console.Error.WriteLine($"Companion: {stage} gate refused the source ({issue}). No output lease was opened.");
        return 2;
    }

    public static Task<int> RunOutputAsync(string[] args)
    {
        // This fixture creates and owns an exclusive ephemeral loopback socket in the child.
        if (args is ["--isolated-fixture", var fixturePipe] && LocalPipe.IsSessionName(fixturePipe))
            return MockVerification.RunHostAsync(fixturePipe, "Usb", companion: true, isolatedCompanion: true);
        string? dsz = null;
        if (args is [_, "dsz", .., "--dsz-path", var value])
        {
            dsz = CommandOptions.DszPath(value);
            if (dsz is null)
                return Task.FromResult(2);
            args = args[..^2];
        }
        if (args.Length is not (5 or 6) || !LocalPipe.IsSessionName(args[0]) || CommandOptions.ParseBackend(args[1]) is not Backend backend
            || !uint.TryParse(args[2], NumberStyles.None, CultureInfo.InvariantCulture, out uint pid) || pid == 0
            || !long.TryParse(args[3], NumberStyles.None, CultureInfo.InvariantCulture, out long creation) || creation <= 0
            || args[4] is not ("0" or "1"))
            return Task.FromResult(2);
        int? device = args.Length == 6 ? CompanionOptions.Index(args[5]) : null;
        if (args.Length == 6 && (!device.HasValue || backend != Backend.Dsz))
            return Task.FromResult(2);
        var options = new CommandOptions(CommandOptions.DefaultPort, backend, device, dsz, null, false, null);
        return Program.RunHostAsync(args[0], backend, options, new ListenerStamp(pid, creation, args[4] == "1"));
    }

    private static void Usage(TextWriter output)
    {
        output.WriteLine("NightreignDualSense companion [--backend auto|dsz|legacy] [--seconds 1..1800] [--exe ABSOLUTE_EXE] [--pid PID] [--device-index N] [--dsz-path FILE]");
        output.WriteLine("NightreignDualSense companion --replay JSONL [--backend auto|dsz|legacy] [--mock-route bt|usb|bt-inactive] [--assume-roundtable [--mock-released]]");
        output.WriteLine("Live gameplay is calibrated only for roundtable. Use input-check before enabling controller effects.");
    }
}

internal sealed class CompanionCadence
{
    private long? previous;
    internal bool Missed(long began)
    {
        bool missed = previous is long prior && began - prior >= Lease.MaxFrameAge;
        previous = began;
        return missed;
    }
    internal void Reset() => previous = null;
}

internal static class WindowsControl
{
    public static ControlState Observe(ProcessStamp game, nint before, GameSampler sampler,
        TriggerInputSnapshot input, long sampledAt, out TelemetryIssue menuIssue)
    {
        var menu = sampler.ReadCompanionMenu();
        menuIssue = menu.Issue;
        nint after = WindowsGame.ForegroundWindow(game);
        var state = Classify(menu, before != nint.Zero && before == after);
        return WithInput(state, input, sampledAt, Monotonic.Now);
    }

    internal static bool IsIdentityFailure(TelemetryIssue issue) => issue is
        TelemetryIssue.IdentityChanged or TelemetryIssue.IdentityReadFailed or TelemetryIssue.ProcessExited;

    internal static ControlState WithInput(ControlState state, TriggerInputSnapshot input, long sampledAt, long now)
    {
        if (state is not { Gameplay: GameplayState.Active, Foreground: true }
            || input.At(now) is not { Issue: InputIssue.None, Paired: true, Axes: TriggerAxes axes, Stamp: TriggerInputStamp stamp })
            return state;
        long validUntil = Math.Min(stamp.ValidUntil, sampledAt + Lease.MaxFrameAge);
        if (now >= validUntil)
            return state;
        return state with { LeftInput = axes.Left, RightInput = axes.Right, Triangle = axes.Triangle, InputStamp = stamp with { ValidUntil = validUntil } };
    }

    internal static ControlState Classify(MenuCandidates menu, bool focused)
    {
        if (!focused)
            return new(GameplayState.Unknown, false);
        if (menu.Issue != TelemetryIssue.None || menu.Byte42 != 1 || menu.Flags48 is null)
            return new(GameplayState.Unknown, true);
        return new(menu.Flags48 == 0 ? GameplayState.Active : GameplayState.Menu, true);
    }
}

internal sealed class CompanionPipe(CompanionOptions options, Func<string, Process>? isolatedHost = null,
    TimeSpan? testDeadline = null) : IDisposable
{
    private readonly CompanionFrames frames = new();
    private NamedPipeClientStream? pipe;
    private Process? host;
    private Task? outputRelay;
    private TriggerInputMonitor? input;
    private InputIssue inputUnavailable = InputIssue.Starting;
    // Nothing has been sent at startup; a pre-output baseline must not manufacture a release.
    private bool released = true;

    public bool Started => host is not null;
    internal Exception? FinishFailure { get; private set; }

    public TriggerInputSnapshot ReadInput(long now) => input?.Read(now) ?? new(inputUnavailable);

    public async Task<bool> ObserveAsync(CompanionDecision decision, ControlState control, long sampledAt, CancellationToken stop)
    {
        if (host?.HasExited == true)
            throw new IOException("The verified output host ended. Start a new companion after confirming the backend.");
        if (decision.State != DecisionState.Active)
        {
            if (pipe is not null && !released)
            {
                await SendAsync(frames.Release(Monotonic.Now), stop);
                released = true;
            }
            return false;
        }
        if (pipe is null)
        {
            await ConnectAsync(stop);
            // Startup and backend verification can take longer than a sample window. Do not replay this decision.
            return false;
        }

        await SendAsync(frames.Active(decision, control, sampledAt), stop);
        released = false;
        return true;
    }

    private async Task ConnectAsync(CancellationToken stop)
    {
        string stage = "backend admission";
        try
        {
            if (isolatedHost is not null)
            {
                string fixtureName = LocalPipe.UniqueName();
                pipe = LocalPipe.Connect(fixtureName);
                host = isolatedHost(fixtureName);
                await CompleteHandshakeAsync(Backend.Dsz, fixtureName, stop, s => stage = s, fixture: true);
                return;
            }
            var defaults = new CommandOptions(CommandOptions.DefaultPort, options.RequestedBackend, options.DeviceIndex, options.DszOverride, null, false, null);
            using var resolver = defaults.MakeResolver();
            var observation = resolver.Resolve(CommandOptions.DefaultPort);
            if (CompanionOptions.SelectOwner(observation, options.RequestedBackend, options.DeviceIndex) is not EndpointIdentity owner)
            {
                Console.Error.WriteLine($"Companion: port {CommandOptions.DefaultPort} backend admission failed ({observation.State}).");
                if (Program.UnknownOwnerHint(observation.State, options.RequestedBackend, options.DszOverride is not null,
                        hasLegacyOverride: false, supportsBackendAutoOption: true, allowLegacyHint: false) is string hint)
                    Console.Error.WriteLine(hint);
                throw new IOException("No verified backend matched this companion request.");
            }

            string name = LocalPipe.UniqueName();
            pipe = LocalPipe.Connect(name);
            string[] args = ["__companion-output", name, owner.Backend == Backend.Dsz ? "dsz" : "legacy",
                owner.Pid.ToString(CultureInfo.InvariantCulture), owner.CreationTime.ToString(CultureInfo.InvariantCulture), owner.Wildcard ? "1" : "0"];
            if (options.DeviceIndex is int index)
                args = [.. args, index.ToString(CultureInfo.InvariantCulture)];
            if (options.DszOverride is string path)
                args = [.. args, "--dsz-path", path];
            host = ChildProcess.StartSelf(true, args);
            outputRelay = RelayAsync(host.StandardOutput, Console.Out);
            await CompleteHandshakeAsync(owner.Backend, name, stop, s => stage = s, fixture: false);
        }
        catch (OperationCanceledException error) when (!stop.IsCancellationRequested)
        {
            throw new CompanionPipeException($"Companion output {stage} timed out ({error.GetType().Name}).", error);
        }
        catch (Exception error) when (error is InvalidDataException || error is IOException and not CompanionPipeException)
        {
            throw new CompanionPipeException($"Companion output {stage} failed ({error.GetType().Name}).", error);
        }
    }

    internal static async Task RelayAsync(TextReader source, TextWriter output)
    {
        try
        {
            while (await source.ReadLineAsync() is string line)
                await output.WriteLineAsync(line);
            await output.FlushAsync();
        }
        catch (Exception error) when (error is IOException or ObjectDisposedException) { }
    }

    private async Task CompleteHandshakeAsync(Backend backend, string name, CancellationToken stop,
        Action<string> setStage, bool fixture)
    {
        using var startup = CancellationTokenSource.CreateLinkedTokenSource(stop);
        startup.CancelAfter(testDeadline ?? TimeSpan.FromSeconds(5));
        setStage("pipe connection");
        await pipe!.ConnectAsync(startup.Token);
        setStage("host ready handshake");
        if (!await LocalPipe.WaitReadyAsync(pipe, startup.Token))
            throw new IOException("The verified output host rejected the session.");
        setStage("input route handshake");
        var target = await LocalPipe.ReadInputTargetAsync(pipe, backend, startup.Token);
        if (target is null)
        {
            inputUnavailable = InputIssue.LegacyHasNoIdentity;
            return;
        }
        if (!fixture)
            input = new(_ => ValueTask.FromResult(new InputTargetResult(InputIssue.None, target)), LocalPipe.InputIdentityKey(name));
    }

    private async ValueTask SendAsync(ProducerFrame frame, CancellationToken stop)
    {
        await WriteFrameAsync(pipe!, frame, stop);
    }

    internal static async ValueTask WriteFrameAsync(Stream destination, ProducerFrame frame, CancellationToken stop,
        Func<ProducerFrame, byte[]>? encode = null)
    {
        byte[] message = (encode ?? LocalPipe.Encode)(frame);
        using var write = CancellationTokenSource.CreateLinkedTokenSource(stop);
        write.CancelAfter(TimeSpan.FromMilliseconds(40));
        try { await destination.WriteAsync(message, write.Token); }
        catch (OperationCanceledException error) when (!stop.IsCancellationRequested)
        {
            throw new CompanionPipeException($"Companion output pipe write timed out (40 ms; {error.GetType().Name}).", error);
        }
        catch (IOException error)
        {
            throw new CompanionPipeException($"Companion output pipe write failed ({error.GetType().Name}).", error);
        }
    }

    public async Task<int> FinishAsync()
    {
        if (host is null)
            return 0;
        bool failed = false;
        if (host.HasExited)
        {
            Console.Error.WriteLine("Companion output host ended before finish.");
            failed = true;
        }
        if (pipe?.IsConnected == true && !host.HasExited)
        {
            try { await SendAsync(frames.End(Monotonic.Now), CancellationToken.None); }
            catch (Exception error) when (error is IOException or OperationCanceledException)
            {
                FinishFailure = new CompanionPipeException("Companion output finish write failed.", error);
                Console.Error.WriteLine($"Companion output finish failed: {Program.SafeMessage(error.Message)}");
                pipe.Dispose();
                failed = true;
            }
        }
        else
            pipe?.Dispose();
        using var deadline = new CancellationTokenSource(testDeadline ?? TimeSpan.FromSeconds(5));
        try { await host.WaitForExitAsync(deadline.Token); }
        catch (OperationCanceledException error)
        {
            FinishFailure = new CompanionPipeException("Companion output finish wait timed out.", error);
            Console.Error.WriteLine($"Companion output finish timed out waiting for host ({error.GetType().Name}).");
            pipe?.Dispose();
            try
            {
                if (!host.HasExited)
                    host.Kill(entireProcessTree: false);
                await host.WaitForExitAsync();
            }
            catch (InvalidOperationException) when (host.HasExited) { }
            return 2;
        }
        if (outputRelay is not null)
        {
            try { await outputRelay.WaitAsync(deadline.Token); }
            catch (OperationCanceledException) { Console.Error.WriteLine("Companion output summary timed out."); }
        }
        return failed ? 2 : host.ExitCode;
    }

    public void Dispose()
    {
        input?.Dispose();
        pipe?.Dispose();
        host?.Dispose();
    }
}

internal sealed class CompanionPipeException(string message, Exception inner) : IOException(message, inner);
