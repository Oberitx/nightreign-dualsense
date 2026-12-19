using System.Diagnostics;
using System.Text.Json.Serialization;

namespace NightreignDualSense.Telemetry;

internal sealed record CalibrationAnchor(int Index, string Name, uint Rva, int Size, string Sha256);
internal sealed record CalibrationGroup(uint RootRva, uint ObjectSize, VtableDefinition Type,
    IReadOnlyList<CalibrationAnchor> Anchors);
internal sealed record MenuCalibrationLayout(CalibrationGroup Pause, CalibrationGroup Menu);

internal sealed record PauseCandidates(byte? Byte08, byte? Byte09, TelemetryIssue Issue,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<MappedDetails>? Failures = null);
internal sealed record MenuCandidates(byte? Byte42, uint? Flags48, TelemetryIssue Issue,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<MappedDetails>? Failures = null);
internal enum CalibrationFocus { Focused, Unfocused, Changed, Unknown }

internal static class MenuCalibrationReader
{
    public static PauseCandidates ReadPause(MemoryView memory, CalibrationGroup layout)
    {
        var issue = ReadStable(memory, layout, 0x08, 2, null, out var pause, out _);
        return issue == TelemetryIssue.None ? new((byte)pause.Value, (byte)(pause.Value >> 8), issue) : new(null, null, issue);
    }

    public static MenuCandidates ReadMenu(MemoryView memory, CalibrationGroup layout) => ReadMenu(memory, layout, out _);

    public static MenuCandidates ReadMenu(MemoryView memory, CalibrationGroup layout, out ulong root)
    {
        var issue = ReadStable(memory, layout, 0x48, 4, 0x42, out var menu, out root);
        return issue == TelemetryIssue.None ? new(menu.Extra, menu.Value, issue) : new(null, null, issue);
    }

    private static TelemetryIssue ReadStable(MemoryView memory, CalibrationGroup definition, uint offset, int size,
        uint? extraOffset, out Observation result, out ulong verifiedRoot)
    {
        verifiedRoot = 0;
        result = default;
        var bound = Bind(memory, definition, out ulong initial);
        if (bound != TelemetryIssue.None)
            return bound;
        var first = ReadFields(memory, definition, initial, offset, size, extraOffset, out var before);
        if (first != TelemetryIssue.None)
            return first;
        var confirmed = Bind(memory, definition, out ulong repeated);
        if (confirmed != TelemetryIssue.None)
            return confirmed;
        if (initial != repeated)
            return TelemetryIssue.RootChanged;
        var second = ReadFields(memory, definition, repeated, offset, size, extraOffset, out var after);
        if (second != TelemetryIssue.None)
            return second;
        var check = Bind(memory, definition, out ulong root);
        if (check != TelemetryIssue.None)
            return check;
        if (initial != root)
            return TelemetryIssue.RootChanged;
        if (before != after)
            return TelemetryIssue.InconsistentRead;
        result = after;
        verifiedRoot = root;
        return TelemetryIssue.None;
    }

    private static TelemetryIssue ReadFields(MemoryView memory, CalibrationGroup definition, ulong root, uint offset, int size,
        uint? extraOffset, out Observation observation)
    {
        observation = default;
        Span<byte> bytes = stackalloc byte[4];
        var read = memory.CalibrationBytes(root, definition.ObjectSize, offset, bytes[..size]);
        if (read != TelemetryIssue.None)
            return read;
        uint scalar = size == 2 ? Le.U16(bytes, 0) : Le.U32(bytes, 0);

        byte extra = 0;
        if (extraOffset is uint location)
        {
            read = memory.CalibrationBytes(root, definition.ObjectSize, location, bytes[..1]);
            if (read != TelemetryIssue.None)
                return read;
            extra = bytes[0];
        }
        observation = new(scalar, extra);
        return TelemetryIssue.None;
    }

    private static TelemetryIssue Bind(MemoryView memory, CalibrationGroup definition, out ulong root)
    {
        root = 0;
        Span<byte> slot = stackalloc byte[8];
        if (!memory.ReadImage(definition.RootRva, slot).Complete)
            return TelemetryIssue.MemoryReadFailed;
        root = Le.U64(slot, 0);
        if (root == 0)
            return TelemetryIssue.RootUnavailable;
        return memory.BoundedObject(root, definition.ObjectSize)
            ? memory.ObjectType(root, definition.Type) : TelemetryIssue.InvalidPointer;
    }

    private readonly record struct Observation(uint Value, byte Extra);
}

internal static class MenuCalibrationCapture
{
    internal const string Schema = "nightreign.menu-calibration.v1";

    public static async Task<int> RunAsync(TelemetryOptions options, ImageVerification disk, ITelemetryTarget target,
        TextWriter output, TextWriter errors, CancellationToken stop, ProcessStamp? process = null, Func<int, nint>? foreground = null,
        Action<int>? beforeSample = null, Func<int, string>? fixturePhase = null)
    {
        if (disk.Issue != TelemetryIssue.None || disk.Image?.MenuCalibration is not VerifiedMenuCalibration calibration)
        {
            var issue = disk.Issue != TelemetryIssue.None ? disk.Issue : TelemetryIssue.CalibrationUnsupported;
            return await TelemetryCommand.FailureAsync(output, errors, "disk", issue, disk.Metadata, schema: Schema);
        }
        var mapped = new MappedGame(disk.Image, target);
        if (mapped.VerifyCalibration(calibration, out var startupPauseFailures, out var startupMenuFailures) is MappedFailure blocked)
            return await TelemetryCommand.FailureAsync(output, errors, "mappedImage", blocked.Issue, disk.Metadata,
                details: blocked.Details, process: process, schema: Schema);

        string session = options.Fixture ? "menu-calibration-fixture-v1" : Guid.NewGuid().ToString("N");
        var startedUtc = DateTimeOffset.UtcNow;
        long started = Stopwatch.GetTimestamp();
        await TelemetryCommand.LineAsync(output, new StartLine("start", Schema, session, 0, 0, startedUtc, options.RateHz,
            options.Fixture ? "fixture" : "windowsReadOnly", options.Fixture ? Evidence.Fixture : Evidence.StaticCandidate,
            disk.Metadata, target.ImageSize, mapped.HeaderBase, process, RejectedPause(startupPauseFailures), RejectedMenu(startupMenuFailures)));

        using var pacer = new SamplePacer(stop);
        long interval = TimeSpan.TicksPerSecond / options.RateHz;
        long duration = options.DurationSeconds * TimeSpan.TicksPerSecond;
        int count = 0, pauseSamples = 0, menuSamples = 0;
        string reason = options.Fixture ? "sampleLimit" : "duration";
        TelemetryIssue terminalIssue = TelemetryIssue.None;
        try
        {
            while (options.Fixture ? count < options.FixtureSamples : Stopwatch.GetElapsedTime(started).Ticks < duration)
            {
                stop.ThrowIfCancellationRequested();
                long began = Stopwatch.GetElapsedTime(started).Ticks;
                beforeSample?.Invoke(count);
                nint? before = foreground?.Invoke(count);
                var failure = mapped.VerifyCalibration(calibration, out var pauseFailures, out var menuFailures);
                if (failure is null)
                {
                    var pause = RejectedPause(pauseFailures) ?? MenuCalibrationReader.ReadPause(mapped.Memory, calibration.Pause.Layout);
                    var menu = RejectedMenu(menuFailures) ?? MenuCalibrationReader.ReadMenu(mapped.Memory, calibration.Menu.Layout);
                    nint? after = foreground?.Invoke(count);
                    var identity = mapped.CheckIdentity();
                    if (identity == TelemetryIssue.None)
                    {
                        pauseSamples += pause.Issue == TelemetryIssue.None ? 1 : 0;
                        menuSamples += menu.Issue == TelemetryIssue.None ? 1 : 0;
                        var phase = options.Fixture ? fixturePhase?.Invoke(count) : null;
                        await TelemetryCommand.LineAsync(output, new SampleLine("sample", session, ++count,
                            Stopwatch.GetElapsedTime(started).Ticks / 10, process?.Pid, Focus(before, after), pause, menu, phase));
                        if (options.Fixture && count == options.FixtureSamples)
                            break;
                        await pacer.WaitUntilAsync(started, options.Fixture ? began + interval : Math.Min(began + interval, duration), stop);
                        continue;
                    }
                    failure = new(identity);
                }

                terminalIssue = failure.Issue;
                reason = "sourceInvalid";
                await TelemetryCommand.LineAsync(output, new
                {
                    kind = "discontinuity", session, seq = ++count, elapsedUs = Stopwatch.GetElapsedTime(started).Ticks / 10,
                    pid = process?.Pid, issue = terminalIssue, terminal = true, details = failure.Details
                });
                await errors.WriteLineAsync(failure.Details is MappedDetails details
                    ? TelemetryCommand.MappedMessage(terminalIssue, details) : $"Menu calibration source changed ({terminalIssue}).");
                break;
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { reason = "cancelled"; }
        if (pauseSamples == 0 && menuSamples == 0 && reason is ("duration" or "sampleLimit"))
        {
            reason = "noCandidateSamples";
            await errors.WriteLineAsync("Menu calibration: neither singleton produced stable candidate values. Save the JSONL and note the visible scene.");
        }
        await TelemetryCommand.LineAsync(output, new
        {
            kind = "end", session, seq = count + 1, elapsedUs = Stopwatch.GetElapsedTime(started).Ticks / 10,
            reason, terminalIssue, pauseSamples, menuSamples
        });
        return reason is "sourceInvalid" or "noCandidateSamples" ? 2 : 0;
    }

    private static PauseCandidates? RejectedPause(IReadOnlyList<MappedDetails>? failures) => failures is null ? null
        : new(null, null, TelemetryIssue.MappedAnchorMismatch, failures);

    private static MenuCandidates? RejectedMenu(IReadOnlyList<MappedDetails>? failures) => failures is null ? null
        : new(null, null, TelemetryIssue.MappedAnchorMismatch, failures);

    private static CalibrationFocus Focus(nint? before, nint? after) => (before, after) switch
    {
        (null, _) or (_, null) => CalibrationFocus.Unknown,
        _ when before != after => CalibrationFocus.Changed,
        _ when before == 0 => CalibrationFocus.Unfocused,
        _ => CalibrationFocus.Focused
    };

    private sealed record StartLine(string Kind, string Schema, string Session, int Seq, long ElapsedUs, DateTimeOffset StartedUtc,
        int RateHz, string Source, Evidence Evidence, ImageMetadata Image, uint MappedModuleSize, MappedHeaderBase MappedHeaderBase,
        ProcessStamp? Process,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] PauseCandidates? Pause,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] MenuCandidates? Menu);

    private sealed record SampleLine(string Kind, string Session, int Seq, long ElapsedUs, uint? Pid,
        CalibrationFocus Focus, PauseCandidates Pause, MenuCandidates Menu,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? FixturePhase);
}
