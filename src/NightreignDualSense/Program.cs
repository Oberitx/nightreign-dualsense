using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using NightreignDualSense.Companion;
using NightreignDualSense.Telemetry;

namespace NightreignDualSense;

internal sealed record CommandOptions(int Port, Backend? RequestedBackend, int? DeviceIndex,
    string? DszOverride, string? LegacyOverride, bool ConfirmReleased, int? HoldOverride)
{
    public const int DefaultPort = 6969;
    public static readonly string DefaultDsz = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"DSZ\dsz.exe");
    private static readonly string LegacyDirectory = Path.Combine(
        Path.GetPathRoot(Environment.SystemDirectory)!, "Temp", "DualSenseX");
    public static readonly string LegacyLocationFile = Path.Combine(LegacyDirectory, "DualSenseXLocation.txt");
    public static readonly string LegacyPortFile = Path.Combine(LegacyDirectory, "DualSenseX_PortNumber.txt");
    public int HoldMs => HoldOverride ?? Bench.DefaultHoldMs;

    public static CommandOptions? Parse(string[] args)
    {
        int? port = null;
        int? deviceIndex = null;
        Backend? backend = null;
        string? dsz = null;
        string? legacy = null;
        int? hold = null;
        bool useLegacyPort = false;
        bool confirm = false;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < args.Length; i++)
        {
            string option = args[i];
            if (!seen.Add(option))
                return null;
            if (option == "--confirm-released")
            {
                confirm = true;
                continue;
            }
            if (option == "--legacy-port-file")
            {
                useLegacyPort = true;
                continue;
            }
            if (++i >= args.Length)
                return null;
            string value = args[i];
            switch (option)
            {
                case "--port" when TryPort(value, out int parsedPort): port = parsedPort; break;
                case "--device-index" when int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int index)
                    && index is >= 0 and < 32: deviceIndex = index; break;
                case "--hold-ms" when int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int millis)
                    && millis is >= Bench.MinHoldMs and <= Bench.MaxHoldMs: hold = millis; break;
                case "--backend" when ParseBackend(value) is Backend parsedBackend: backend = parsedBackend; break;
                case "--dsz-path" when FullPath(value) is string path: dsz = path; break;
                case "--legacy-path" when FullPath(value) is string path: legacy = path; break;
                default: return null;
            }
        }

        if (useLegacyPort)
        {
            if (port is not null || !TryPort(ReadSetting(LegacyPortFile), out int configuredPort))
                return null;
            port = configuredPort;
        }
        return new(port ?? DefaultPort, backend, deviceIndex, dsz, legacy, confirm, hold);
    }

    public static Backend? ParseBackend(string value) => value switch
    {
        "dsz" => Backend.Dsz,
        "legacy" => Backend.Legacy,
        _ => null
    };

    public WindowsEndpointResolver MakeResolver() => new(DszOverride ?? DefaultDsz, LegacyOverride ?? FindLegacy());

    public IEnumerable<string> OutputArguments()
    {
        yield return "--port";
        yield return Port.ToString(CultureInfo.InvariantCulture);
        yield return "--backend";
        yield return RequestedBackend == Backend.Dsz ? "dsz" : "legacy";
        if (DeviceIndex is int device)
        {
            yield return "--device-index";
            yield return device.ToString(CultureInfo.InvariantCulture);
        }
        if (DszOverride is not null)
        {
            yield return "--dsz-path";
            yield return DszOverride;
        }
        if (LegacyOverride is not null)
        {
            yield return "--legacy-path";
            yield return LegacyOverride;
        }
    }

    private static bool TryPort(string? value, out int port) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out port) && port is >= 1 and <= 65535;

    private static string? FindLegacy()
    {
        string? value = ReadSetting(LegacyLocationFile)?.Trim('"');
        if (value is null)
            return null;
        return FullPath(string.Equals(Path.GetExtension(value), ".exe", StringComparison.OrdinalIgnoreCase)
            ? value : Path.Combine(value, "DualSenseX.exe"));
    }

    internal static string? DszPath(string value) =>
        FullPath(value) is string path && string.Equals(Path.GetFileName(path), "dsz.exe", StringComparison.OrdinalIgnoreCase)
            ? path : null;

    private static string? FullPath(string path)
    {
        try
        {
            if (!Path.IsPathFullyQualified(path) || path.IndexOfAny(['\r', '\n', '\0']) >= 0)
                return null;
            string full = Path.GetFullPath(path);
            return WindowsEndpointResolver.IsLocalExe(full) ? full : null;
        }
        catch (ArgumentException) { return null; }
        catch (NotSupportedException) { return null; }
        catch (IOException) { return null; }
    }

    private static string? ReadSetting(string path)
    {
        try
        {
            using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length is 0 or > 4096)
                return null;
            using var reader = new StreamReader(stream);
            var chars = new char[4097];
            int length = reader.ReadBlock(chars, 0, chars.Length);
            return length >= chars.Length ? null : new string(chars, 0, length).Trim();
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }
}

internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        if (!OperatingSystem.IsWindows() || System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture
            != System.Runtime.InteropServices.Architecture.X64)
        {
            Console.Error.WriteLine("NightreignDualSense requires Windows x64.");
            return 2;
        }

        try
        {
            if (Portable.IsLaunch(args))
                return await Portable.RunAsync();
            if (args is ["--help"])
                return Usage(0);
            if (args[0] == "preflight")
                return await PreflightCommand.RunAsync(args[1..]);
            if (args[0] == "telemetry-log")
                return await TelemetryCommand.RunAsync(args[1..]);
            if (args[0] == "input-check")
                return await InputCheckCommand.RunAsync(args[1..]);
            if (args[0] == "companion")
                return await CompanionCommand.RunAsync(args[1..]);
            if (args[0] == "__companion-output")
                return await CompanionCommand.RunOutputAsync(args[1..]);
            if (args is ["verify-mock"])
                return await MockVerification.RunAsync();
            if (args is ["verify-companion-mock"])
                return await MockVerification.RunAsync(companion: true);
            if (args is ["__fixture-companion-cold"])
                return await MockVerification.RunColdCompanionAsync();
            if (args is ["__fixture-companion-fault", var phase])
                return await MockVerification.RunCompanionFaultAsync(phase);
            if (args is ["__fixture-companion-fault-host", var faultPipe, var faultPhase] && LocalPipe.IsSessionName(faultPipe))
                return await MockVerification.RunCompanionFaultHostAsync(faultPipe, faultPhase);
            if (args is ["__fixture-host", var hostPipe, var flavor] && LocalPipe.IsSessionName(hostPipe))
                return await MockVerification.RunHostAsync(hostPipe, flavor);
            if (args is ["__fixture-host", var companionPipe, var companionFlavor, "companion"] && LocalPipe.IsSessionName(companionPipe))
                return await MockVerification.RunHostAsync(companionPipe, companionFlavor, companion: true);
            if (args is ["__fixture-producer", var producerPipe, var backend, var end] && LocalPipe.IsSessionName(producerPipe))
                return await MockVerification.RunProducerAsync(producerPipe, backend, end);
            if (args is ["__fixture-companion-producer", var mockCompanionPipe, _, var companionEnd] && LocalPipe.IsSessionName(mockCompanionPipe))
                return await MockVerification.RunCompanionProducerAsync(mockCompanionPipe, companionEnd);

            if (args[0] == "__output" && args.Length >= 2 && LocalPipe.IsSessionName(args[1])
                && CommandOptions.Parse(args[2..]) is { RequestedBackend: Backend expected, HoldOverride: null } hostOptions)
                return await RunHostAsync(args[1], expected, hostOptions);
            if (CommandOptions.Parse(args[1..]) is not CommandOptions options)
                return Usage(2);
            return args[0] switch
            {
                "probe" when options.RequestedBackend is null && !options.ConfirmReleased && options.HoldOverride is null
                    => await ProbeAsync(options),
                "bench" when options.RequestedBackend is not null && options.ConfirmReleased
                    && (options.RequestedBackend == Backend.Dsz || options.DeviceIndex is null) => await BenchAsync(options),
                _ => Usage(2)
            };
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or OperationCanceledException
            or InvalidOperationException or System.ComponentModel.Win32Exception or System.Net.Sockets.SocketException)
        {
            Console.Error.WriteLine($"Operation ended ({error.GetType().Name}): {SafeMessage(error.Message)}");
            return 2;
        }
    }

    internal static string? UnknownOwnerHint(OwnerState state, Backend? requested, bool hasDszOverride,
        bool hasLegacyOverride, bool supportsBackendAutoOption, bool allowLegacyHint)
    {
        if (state != OwnerState.Unknown)
            return null;
        if (requested == Backend.Legacy || hasLegacyOverride && requested is null && !hasDszOverride)
            return allowLegacyHint
                ? "Hint: check the DualSenseX location file or pass --legacy-path \"ABSOLUTE_PATH\\DualSenseX.exe\"."
                : "Hint: check the DualSenseX location file and listener port.";
        if (hasDszOverride)
            return "Hint: --dsz-path did not match a verified local fixed-disk DSZ listener on this port.";
        string flags = supportsBackendAutoOption ? "--backend dsz --dsz-path" : "--dsz-path";
        string legacy = allowLegacyHint && requested is null ? " (or --legacy-path for DualSenseX)" : "";
        return $"Hint: DSZ defaults to %ProgramFiles%\\DSZ\\dsz.exe. For another installation pass {flags} \"ABSOLUTE_PATH\\dsz.exe\"{legacy}.";
    }

    internal static string SafeMessage(string message)
    {
        string safe = Regex.Replace(message, @"[\{\[].*", "[data]");
        safe = Regex.Replace(safe, @"(?i)(?<![0-9a-f])(?:[0-9a-f]{2}[:-]){5}[0-9a-f]{2}(?![0-9a-f])|(?<![0-9a-f])[0-9a-f]{12}(?![0-9a-f])", "[device]");
        safe = new string(safe.Select(c => char.IsControl(c) ? ' ' : c).Take(300).ToArray());
        return safe;
    }

    internal static async Task<int> RunHostAsync(string pipe, Backend backend, CommandOptions options, ListenerStamp? companionOwner = null)
    {
        using var oneWriter = LocalPipe.Listen($"NightreignDualSense-Port-{options.Port}");
        using var resolver = options.MakeResolver();
        var report = await OutputHost.RunAsync(pipe, options.Port, backend, options.DeviceIndex, resolver, Console.WriteLine,
            companion: companionOwner.HasValue, expectedOwner: companionOwner);
        Console.WriteLine($"Output: end={report.End} owner={report.Owner} status={report.Status} cleanup={report.Cleanup} "
            + $"triggerPackets={report.TriggerPackets} pcm={report.PcmPulses} rumble={report.RumblePulses}.");
        if (!companionOwner.HasValue && report.End == EndReason.StartupRejected &&
            UnknownOwnerHint(report.Owner, backend, options.DszOverride is not null, options.LegacyOverride is not null,
                supportsBackendAutoOption: true, allowLegacyHint: true) is string hint)
            Console.Error.WriteLine(hint);
        return report.Completed ? 0 : 2;
    }

    private static async Task<int> ProbeAsync(CommandOptions options)
    {
        using var resolver = options.MakeResolver();
        var observation = resolver.Resolve(options.Port);
        Console.WriteLine($"127.0.0.1:{options.Port} owner={observation.State}.");
        if (observation.Identity is not EndpointIdentity owner)
        {
            if (UnknownOwnerHint(observation.State, null, options.DszOverride is not null, options.LegacyOverride is not null,
                    supportsBackendAutoOption: false, allowLegacyHint: true) is string hint)
                Console.Error.WriteLine(hint);
            return 2;
        }

        Console.WriteLine($"backend={owner.Backend} version={owner.Version.ToString(3)} pid={owner.Pid} "
            + $"bind={(owner.Wildcard ? "0.0.0.0" : "127.0.0.1")}.");
        if (owner.Backend == Backend.Legacy)
        {
            Console.WriteLine("Legacy is send-only. No probe datagram was sent.");
            return 0;
        }

        var endpoint = new BoundEndpoint(resolver, owner);
        using var udp = new GuardedUdp(endpoint);
        var reply = await udp.QueryAsync(TimeSpan.FromMilliseconds(200));
        if (!endpoint.Revalidate())
        {
            Console.WriteLine($"owner={endpoint.State} after status query.");
            return 2;
        }
        Console.WriteLine($"DSZ status={reply.State}.");
        if (reply.Status is not DszStatus status)
            return 2;

        Console.WriteLine($"devices={status.Devices.Count} selected={status.Select(options.DeviceIndex)?.Index.ToString() ?? "none"}.");
        foreach (var device in status.Devices)
            Console.WriteLine($"index={device.Index} connection={device.Connection} inputHz={device.InputHz} "
                + $"streamHz={device.StreamHz} streamPackets={device.StreamPackets} feedback={device.Route}.");
        return 0;
    }

    private static async Task<int> BenchAsync(CommandOptions options)
    {
        using var stop = new CancellationTokenSource();
        ConsoleCancelEventHandler handler = (_, e) =>
        {
            e.Cancel = true;
            stop.Cancel();
        };
        Console.CancelKeyPress += handler;
        try { return await Bench.RunAsync(options, stop.Token); }
        finally { Console.CancelKeyPress -= handler; }
    }

    private static int Usage(int exitCode)
    {
        Console.WriteLine("NightreignDualSense probe [options]");
        Console.WriteLine(InputCheckCommand.Usage);
        Console.WriteLine("NightreignDualSense verify-mock");
        Console.WriteLine("NightreignDualSense verify-companion-mock");
        Console.WriteLine("NightreignDualSense bench --backend dsz|legacy --confirm-released [options]");
        Console.WriteLine("NightreignDualSense telemetry-log --help");
        Console.WriteLine("NightreignDualSense preflight --help");
        Console.WriteLine("NightreignDualSense companion --help");
        Console.WriteLine("Options: --port PORT | --legacy-port-file, --device-index N (DSZ),");
        Console.WriteLine("         --dsz-path FILE, --legacy-path FILE, --hold-ms 100..3000 (bench only)");
        return exitCode;
    }
}
