using System.Globalization;

namespace NightreignDualSense.Companion;

internal sealed record InputCheckOptions(Backend? RequestedBackend, int? Index, int Seconds, string? DszOverride = null)
{
    public static InputCheckOptions? Parse(string[] args)
    {
        Backend? backend = null;
        string? dsz = null;
        int? index = null;
        int seconds = 15;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < args.Length; i += 2)
        {
            if (i + 1 >= args.Length || !seen.Add(args[i]))
                return null;
            string value = args[i + 1];
            switch (args[i])
            {
                case "--backend" when value == "auto": break;
                case "--backend" when CommandOptions.ParseBackend(value) is Backend known: backend = known; break;
                case "--dsz-path" when CommandOptions.DszPath(value) is string path: dsz = path; break;
                case "--device-index" when CompanionOptions.Index(value) is int parsed: index = parsed; break;
                case "--seconds" when int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int duration)
                    && duration is >= 1 and <= 60:
                    seconds = duration;
                    break;
                default: return null;
            }
        }

        if (dsz is not null && backend != Backend.Dsz)
            return null;
        return backend == Backend.Legacy && index.HasValue ? null : new(backend, index, seconds, dsz);
    }
}

internal static class InputCheckCommand
{
    internal const string Usage = "NightreignDualSense input-check [--backend auto|dsz|legacy] [--device-index N] [--seconds 1..60] [--dsz-path FILE]";

    public static async Task<int> RunAsync(string[] args)
    {
        if (args is ["--help"])
        {
            Console.WriteLine(Usage);
            return 0;
        }
        if (InputCheckOptions.Parse(args) is not InputCheckOptions options)
        {
            Console.Error.WriteLine(Usage);
            return 2;
        }

        var target = new StatusReader(options);
        using var input = new TriggerInputMonitor(target.QueryAsync, queryResources: target);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(options.Seconds));
        ConsoleCancelEventHandler cancel = (_, e) => { e.Cancel = true; stop.Cancel(); };
        Console.CancelKeyPress += cancel;
        string? last = null;
        bool hinted = false;
        int reports = 0;
        long? lastReport = null;
        try
        {
            Console.WriteLine("Read-only input check. Press and release L2 and R2 separately. Ctrl+C stops.");
            while (!stop.IsCancellationRequested)
            {
                var sample = input.Read(Monotonic.Now);
                if (sample.Stamp is TriggerInputStamp stamp && lastReport != stamp.ObservedAt)
                {
                    reports++;
                    lastReport = stamp.ObservedAt;
                }
                if (!hinted && sample.Issue == InputIssue.BackendUnverified &&
                    Program.UnknownOwnerHint(target.LastOwnerState, options.RequestedBackend, options.DszOverride is not null,
                        hasLegacyOverride: false, supportsBackendAutoOption: true, allowLegacyHint: false) is string hint)
                {
                    Console.Error.WriteLine(hint);
                    hinted = true;
                }
                string line = Describe(sample);
                if (!string.Equals(last, line, StringComparison.Ordinal))
                {
                    Console.WriteLine(line);
                    last = line;
                }
                await Task.Delay(20, stop.Token);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        finally { Console.CancelKeyPress -= cancel; }

        var final = input.Read(Monotonic.Now);
        string finalLine = Describe(final);
        if (!string.Equals(last, finalLine, StringComparison.Ordinal))
            Console.WriteLine(finalLine);
        Console.WriteLine($"Observed paired reports={reports}.");
        return reports > 0 && final.Axes.HasValue ? 0 : 2;
    }

    internal static string Describe(TriggerInputSnapshot sample)
    {
        string target = sample.Target is InputTarget selected
            ? $"backend=Dsz index={selected.Index} connection={selected.Connection}"
            : sample.Issue == InputIssue.LegacyHasNoIdentity ? "backend=Legacy" : "target=Unknown";
        string summary = $"{target} physical={sample.PhysicalDevices?.ToString() ?? "unknown"} "
            + $"virtualExcluded={sample.VirtualInterfaces} pairing={(sample.Paired ? "Matched" : "Unconfirmed")}";
        if (sample is not { Issue: InputIssue.None, Paired: true, Axes: TriggerAxes axes })
            return $"{summary} state=Unknown reason={sample.Issue} L2=null R2=null";
        return $"{summary} L2={axes.Left}({TriggerAxes.State(axes.Left)}) R2={axes.Right}({TriggerAxes.State(axes.Right)})";
    }

    internal static async ValueTask<InputTargetResult> QueryTargetAsync(IEndpointResolver resolver, int port,
        Backend? requested, int? index, CancellationToken token, Action<OwnerState>? observeOwner = null)
    {
        var observation = resolver.Resolve(port);
        observeOwner?.Invoke(observation.State);
        if (observation is not { State: OwnerState.Verified, Identity: EndpointIdentity owner }
            || owner.Port != port || requested is Backend backend && backend != owner.Backend)
            return new(InputIssue.BackendUnverified);
        if (owner.Backend != Backend.Dsz)
            return new(InputIssue.LegacyHasNoIdentity);
        var endpoint = new BoundEndpoint(resolver, owner);
        using var udp = new GuardedUdp(endpoint);
        var reply = await udp.QueryAsync(TimeSpan.FromMilliseconds(60), token);
        if (!endpoint.Revalidate())
            return new(InputIssue.BackendUnverified);
        if (reply.Status is not DszStatus status)
            return new(InputIssue.StatusUnavailable);
        return status.Select(index) is DszDevice device
            ? new(InputIssue.None, InputTarget.From(device)) : new(InputIssue.TargetUnverified);
    }

    private sealed class StatusReader(InputCheckOptions options) : IDisposable
    {
        private WindowsEndpointResolver? resolver;
        private int lastOwnerState = -1;
        public OwnerState LastOwnerState => (OwnerState)Volatile.Read(ref lastOwnerState);

        public ValueTask<InputTargetResult> QueryAsync(CancellationToken token)
        {
            resolver ??= new CommandOptions(CommandOptions.DefaultPort, options.RequestedBackend, options.Index, options.DszOverride, null, false, null)
                .MakeResolver();
            return QueryTargetAsync(resolver, CommandOptions.DefaultPort, options.RequestedBackend, options.Index, token,
                state => Volatile.Write(ref lastOwnerState, (int)state));
        }

        public void Dispose() => resolver?.Dispose();
    }
}
