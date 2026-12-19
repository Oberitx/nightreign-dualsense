using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace NightreignDualSense.Telemetry;

internal sealed record TelemetryOptions(bool Fixture, bool CheckImage, string Image, uint? Pid, int RateHz,
    int DurationSeconds, int FixtureSamples, bool CalibrateMenu = false,
    bool WeaponClasses = false, bool ActionCandidates = false, bool DiagnoseFileType = false)
{
    public const int DefaultRate = 60;
    public const int DefaultDuration = 120;
    public const int DefaultSamples = 12;
    public bool HasExtensions => WeaponClasses || ActionCandidates;

    public static TelemetryOptions? Parse(string[] args)
    {
        bool diagnoseFileType = false, fixture = false, checkImage = false, calibrateMenu = false, weaponClasses = false, actionCandidates = false;
        uint? pid = null;
        string? exe = null;
        int? rate = null, seconds = null, samples = null;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < args.Length; i++)
        {
            string flag = args[i];
            if (!seen.Add(flag))
                return null;
            if (flag == "--fixture")
            {
                fixture = true;
                continue;
            }
            if (flag == "--check-image")
            {
                checkImage = true;
                continue;
            }
            if (flag == "--calibrate-menu")
            {
                calibrateMenu = true;
                continue;
            }
            if (flag == "--diagnose-file-type")
            {
                diagnoseFileType = true;
                continue;
            }
            if (flag == "--weapon-classes")
            {
                weaponClasses = true;
                continue;
            }
            if (flag == "--action-candidates")
            {
                actionCandidates = true;
                continue;
            }
            if (++i >= args.Length)
                return null;
            string value = args[i];
            switch (flag)
            {
                case "--exe" when TrustedPath(value) is string path: exe = path; break;
                case "--pid" when uint.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out uint id) && id > 0:
                    pid = id; break;
                case "--rate-hz" when Number(value, 5, 120) is int hz: rate = hz; break;
                case "--seconds" when Number(value, 1, 1800) is int duration: seconds = duration; break;
                case "--samples" when Number(value, 1, 1200) is int count: samples = count; break;
                default: return null;
            }
        }
        if ((diagnoseFileType && (!weaponClasses || checkImage))
            || (fixture && (checkImage || exe is not null || pid is not null || seconds is not null))
            || (!fixture && samples is not null) || (checkImage && (pid is not null || rate is not null || seconds is not null))
            || (calibrateMenu && (rate > 30 || seconds > 60 || samples > 180 || weaponClasses || actionCandidates)))
            return null;
        return new TelemetryOptions(fixture, checkImage, exe ?? NightreignBuild.DefaultImage, pid,
            rate ?? (calibrateMenu ? 20 : DefaultRate), seconds ?? (calibrateMenu ? 30 : DefaultDuration), samples ?? DefaultSamples,
            calibrateMenu, weaponClasses, actionCandidates, diagnoseFileType);
    }

    private static int? Number(string text, int min, int max) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int value) && value >= min && value <= max
            ? value : null;

    private static string? TrustedPath(string value)
    {
        try
        {
            return Path.IsPathFullyQualified(value) && ExecutableFile.SameName(Path.GetFileName(value), "nightreign.exe")
                ? Path.GetFullPath(value) : null;
        }
        catch (Exception error) when (error is ArgumentException or IOException or NotSupportedException)
        {
            return null;
        }
    }
}

internal static class TelemetryCommand
{
    internal const string Schema = "nightreign.telemetry.v1";
    internal const string ModuleAccessDenied =
        "Telemetry: process/moduleListFailed (windowsError=5, ERROR_ACCESS_DENIED)。Windows 拒绝访问游戏模块列表，采集尚未开始。" +
        "请核对 --exe 和当前游戏进程，确认游戏和工具均以同一用户的普通权限运行，且处于无 EAC 的离线原版环境。" +
        "无法确认时请停止采集。此错误不能单独确定拒绝原因。";
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    public static async Task<int> RunAsync(string[] args)
    {
        if (args is ["--help"])
        {
            Usage(Console.Out);
            return 0;
        }
        if (TelemetryOptions.Parse(args) is not TelemetryOptions options)
        {
            Usage(Console.Error);
            return 2;
        }
        using var stop = new CancellationTokenSource();
        ConsoleCancelEventHandler cancel = (_, e) =>
        {
            e.Cancel = true;
            stop.Cancel();
        };
        Console.CancelKeyPress += cancel;
        try
        {
            return options.Fixture
                ? await RunFixtureAsync(options, Console.Out, stop.Token)
                : await RunWindowsAsync(options, Console.Out, Console.Error, stop.Token);
        }
        finally
        {
            Console.CancelKeyPress -= cancel;
        }
    }

    internal static Task<int> RunFixtureAsync(TelemetryOptions options, TextWriter output, CancellationToken stop)
    {
        var fixture = new FixtureGame(calibration: options.CalibrateMenu,
            weaponClasses: options.WeaponClasses, actionCandidates: options.ActionCandidates);
        if (options.CalibrateMenu)
            return MenuCalibrationCapture.RunAsync(options, fixture.VerifyDisk(), fixture, output, TextWriter.Null, stop,
                foreground: FixtureGame.CalibrationForeground, beforeSample: fixture.AdvanceCalibration, fixturePhase: FixtureGame.CalibrationPhase);
        return RunMappedAsync(options, fixture.VerifyDisk(), fixture, output, TextWriter.Null, stop, beforeSample: fixture.Advance);
    }

    private static async Task<int> RunWindowsAsync(TelemetryOptions options, TextWriter output, TextWriter errors,
        CancellationToken stop)
    {
        string schema = options.CalibrateMenu ? MenuCalibrationCapture.Schema : Schema;
        using var file = ExecutableFile.Open(options.Image);
        if (file is null)
            return await FailureAsync(output, errors, "disk", TelemetryIssue.ImageUnavailable, schema: schema);

        var profile = options.CalibrateMenu ? NightreignBuild.MenuTrace
            : NightreignBuild.TelemetryTrace(options.WeaponClasses, options.ActionCandidates);
        var disk = ImageGate.VerifyInstalled(file, profile);
        if (disk.Issue != TelemetryIssue.None)
            return await FailureAsync(output, errors, "disk", disk.Issue,
                disk.Issue == TelemetryIssue.ImageUnavailable ? null : disk.Metadata, schema: schema);

        if (options.CheckImage)
        {
            await LineAsync(output, new ImageCheckLine("imageCheck", schema, true, disk.Metadata, null, Extensions(options, disk.Image)));
            return 0;
        }

        var opened = WindowsGame.Open(file, options.Pid);
        using var game = opened.Game;
        if (game is null)
            return await FailureAsync(output, errors, "process", opened.Issue, disk.Metadata, opened.WindowsError, schema: schema);
        if (options.CalibrateMenu)
            return await MenuCalibrationCapture.RunAsync(options, disk, game, output, errors, stop, game.Stamp,
                foreground: _ => WindowsGame.ForegroundWindow(game.Stamp));
        return await RunMappedAsync(options, disk, game, output, errors, stop, game.Stamp);
    }

    internal static Task<int> RunMappedAsync(TelemetryOptions options, ImageVerification disk, ITelemetryTarget target,
        TextWriter output, TextWriter errors, CancellationToken stop, ProcessStamp? process = null,
        Action<int>? beforeSample = null)
    {
        var binding = GameSampler.Bind(disk, target, options.Fixture ? Evidence.Fixture : Evidence.StaticCandidate,
            diagnoseFileType: options.DiagnoseFileType);
        if (binding.Sampler is not GameSampler sampler)
            return FailureAsync(output, errors, "mappedImage", binding.Issue, disk.Metadata,
                details: binding.Details, process: process);
        return CaptureAsync(options, output, errors, sampler, disk.Metadata, target.ImageSize, process,
            Extensions(options, disk.Image), beforeSample, stop);
    }

    internal static async Task<int> FailureAsync(TextWriter output, TextWriter errors, string stage, TelemetryIssue issue,
        ImageMetadata? image = null, int? windowsError = null, MappedDetails? details = null,
        ProcessStamp? process = null, string schema = Schema)
    {
        await LineAsync(output, new FailureLine("diagnostic", schema, stage, issue, image, null,
            details?.WindowsError ?? windowsError, details, process));
        await errors.WriteLineAsync(details is not null ? MappedMessage(issue, details) : issue switch
        {
            TelemetryIssue.ModuleListFailed when stage == "process" && windowsError == 5 => ModuleAccessDenied,
            TelemetryIssue.ProcessNotFound => "Telemetry: no running nightreign.exe matched the trusted image.",
            TelemetryIssue.AmbiguousProcess => "Telemetry: multiple processes matched the trusted image. Select the exact PID with --pid.",
            _ => $"Telemetry: {stage} gate stopped collection ({issue})."
        });
        return 2;
    }

    private static async Task<int> CaptureAsync(TelemetryOptions options, TextWriter output, TextWriter errors, GameSampler sampler,
        ImageMetadata image, uint mappedModuleSize, ProcessStamp? process,
        ExtensionStatus? extensions, Action<int>? beforeSample, CancellationToken stop)
    {
        var startedUtc = DateTimeOffset.UtcNow;
        long started = Stopwatch.GetTimestamp();
        string session = options.Fixture ? "fixture-v1" : Guid.NewGuid().ToString("N");
        await LineAsync(output, new StartLine("start", Schema, session, 0, 0, startedUtc, options.RateHz,
            options.Fixture ? "fixture" : "windowsReadOnly", options.Fixture ? Evidence.Fixture : Evidence.StaticCandidate,
            image, mappedModuleSize, sampler.HeaderBase, process, null, extensions));

        long interval = TimeSpan.TicksPerSecond / options.RateHz;
        long duration = options.DurationSeconds * TimeSpan.TicksPerSecond;
        long gapThreshold = Math.Max(4 * interval, 150 * TimeSpan.TicksPerMillisecond);
        long? previousAttempt = null;
        using var pacer = new SamplePacer(stop);
        int count = 0, valid = 0, gaps = 0;
        string reason = options.Fixture ? "sampleLimit" : "duration";
        TelemetryIssue terminalIssue = TelemetryIssue.None;
        try
        {
            while (options.Fixture ? count < options.FixtureSamples : Stopwatch.GetElapsedTime(started).Ticks < duration)
            {
                stop.ThrowIfCancellationRequested();
                long began = Stopwatch.GetElapsedTime(started).Ticks;
                beforeSample?.Invoke(count);
                long workStarted = options.HasExtensions ? Stopwatch.GetTimestamp() : 0;
                SampleReading sample = !options.Fixture && previousAttempt is long previous && began - previous > gapThreshold
                    ? sampler.MissedWindow() : sampler.Sample();
                long? sampleWorkUs = options.HasExtensions ? Stopwatch.GetElapsedTime(workStarted).Ticks / 10 : null;
                previousAttempt = began;
                count++;
                long elapsedUs = Stopwatch.GetElapsedTime(started).Ticks / 10;
                if (sample.Values is GameReading readings)
                {
                    valid++;
                    await LineAsync(output, new SampleLine("sample", session, count, elapsedUs, sample.Epoch,
                        readings.Vitals, readings.Equipment, readings.Actions, sample.Changes,
                        readings.ActionCandidates, sampleWorkUs));
                }
                else
                {
                    gaps++;
                    await LineAsync(output, new DiscontinuityLine("discontinuity", session, count, elapsedUs, sample.Epoch,
                        sample.Issue, sample.Terminal, sample.Details?.WindowsError, sample.Details));
                    if (sample.Terminal)
                    {
                        if (sample.Details is MappedDetails details)
                            await errors.WriteLineAsync(MappedMessage(sample.Issue, details));
                        reason = "sourceInvalid";
                        terminalIssue = sample.Issue;
                        break;
                    }
                }
                if (options.Fixture && count == options.FixtureSamples)
                    break;
                long due = options.Fixture ? began + interval : Math.Min(began + interval, duration);
                await pacer.WaitUntilAsync(started, due, stop);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            reason = "cancelled";
        }
        if (valid == 0 && reason is not ("cancelled" or "sourceInvalid"))
            reason = "noValidSamples";
        await LineAsync(output, new
        {
            kind = "end", session, seq = count + 1, elapsedUs = Stopwatch.GetElapsedTime(started).Ticks / 10,
            reason, terminalIssue, validSamples = valid, discontinuities = gaps
        });
        return reason is "sourceInvalid" or "noValidSamples" ? 2 : 0;
    }

    internal static Task LineAsync(TextWriter output, object record) => output.WriteLineAsync(JsonSerializer.Serialize(record, Json));

    internal static string MappedMessage(TelemetryIssue issue, MappedDetails details)
    {
        var context = new List<string> { details.Reason };
        if (details.PauseFailures is { } pause && details.MenuFailures is { } menu)
            context.Add($"Pause failures {pause.Count}, Menu failures {menu.Count}");
        if (details.Anchor is string anchor)
            context.Add($"anchor {details.AnchorIndex} '{anchor}'");
        if (details.Rva is uint rva)
            context.Add($"RVA {PeFieldProblem.Hex(rva)}");
        if (details.VtableRva is uint table && details.SlotOffset is uint slot)
            context.Add($"vtable {PeFieldProblem.Hex(table)} + {PeFieldProblem.Hex(slot)}");
        if (details.SectionIndex is int index)
            context.Add($"section {index} '{details.SectionName}'");
        if (details.Field is string field)
            context.Add($"{field} expected {details.Expected}, observed {details.Observed}");
        if (details.ExpectedBytes is int bytes)
            context.Add($"{details.ReadStatus}, {details.ActualBytes}/{bytes} bytes read");
        if (details.WindowsError is int error)
            context.Add($"Win32 {error}");
        if (details.ExpectedTargetRva is uint expected && details.ReadStatus is null)
        {
            string observed = details.ObservedTargetRva is uint actual ? PeFieldProblem.Hex(actual) : "outside the verified image";
            context.Add($"target RVA expected {PeFieldProblem.Hex(expected)}, observed {observed}");
        }
        return $"Telemetry mappedImage gate stopped ({issue}, {string.Join(", ", context)}). Save the JSONL diagnostic for review.";
    }

    private static ExtensionStatus? Extensions(TelemetryOptions options, VerifiedImage? image) => options.HasExtensions
        ? new(
            options.WeaponClasses ? DiskEvidence(image?.WeaponTrace is not null) : null,
            options.ActionCandidates ? DiskEvidence(image?.ActionTrace is not null) : null,
            options.ActionCandidates ? DiskEvidence(image?.FlaskTrace is not null) : null,
            options.ActionCandidates ? DiskEvidence(image?.BoltTrace is not null) : null,
            options.ActionCandidates ? DiskEvidence(image?.AnimationEndTrace is not null) : null)
        : null;

    private static string DiskEvidence(bool accepted) => accepted ? "diskVerified" : "diskEvidenceMismatch";

    private sealed record ExtensionStatus(
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? WeaponClasses,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ActionCandidates,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Flask,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? BoltLoading,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? AnimationEnd);

    private sealed record ImageCheckLine(string Kind, string Schema, bool Supported, ImageMetadata Image,
        LauncherDiagnostic? Launcher, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ExtensionStatus? Extensions);

    private sealed record StartLine(string Kind, string Schema, string Session, int Seq, long ElapsedUs,
        DateTimeOffset StartedUtc, int RateHz, string Source, Evidence Evidence, ImageMetadata Image,
        uint MappedModuleSize, MappedHeaderBase MappedHeaderBase, ProcessStamp? Process, LauncherDiagnostic? Launcher,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ExtensionStatus? Extensions);

    private sealed record SampleLine(string Kind, string Session, int Seq, long ElapsedUs, int Epoch,
        VitalsReading Vitals, EquipmentReading Equipment, ActionsReading Actions, IReadOnlyList<ChangeReading> Changes,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ActionCandidatesReading? ActionCandidates,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? SampleWorkUs);

    private sealed record FailureLine(string Kind, string Schema, string Stage, TelemetryIssue Issue, ImageMetadata? Image,
        LauncherDiagnostic? Launcher, int? WindowsError,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] MappedDetails? Details,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ProcessStamp? Process);

    private sealed record DiscontinuityLine(string Kind, string Session, int Seq, long ElapsedUs, int Epoch,
        TelemetryIssue Issue, bool Terminal, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? WindowsError,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] MappedDetails? Details);

    private static void Usage(TextWriter output)
    {
        output.WriteLine("NightreignDualSense telemetry-log [--rate-hz 5..120] [--seconds 1..1800] [--exe ABSOLUTE_EXE] [--pid PID]");
        output.WriteLine("NightreignDualSense telemetry-log --fixture [--rate-hz 5..120] [--samples 1..1200]");
        output.WriteLine("NightreignDualSense telemetry-log --check-image [--exe ABSOLUTE_EXE]");
        output.WriteLine("NightreignDualSense telemetry-log --calibrate-menu [--rate-hz 5..30] [--seconds 1..60] [--exe ABSOLUTE_EXE] [--pid PID]");
        output.WriteLine("Optional --diagnose-file-type requires --weapon-classes in live or fixture runs.");
        output.WriteLine("Add --weapon-classes and/or --action-candidates to ordinary live, fixture, or image-check runs.");
        output.WriteLine("Menu calibration also accepts --check-image or --fixture [--samples 1..180]. It records raw candidates only.");
        output.WriteLine("Telemetry is JSONL on standard output. Defaults: 60 Hz, 120 seconds live, 12 samples in the fixture.");
    }
}
