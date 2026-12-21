using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using NightreignDualSense.Telemetry;

namespace NightreignDualSense.Companion;

internal static class CompanionReplay
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false) }
    };

    public static int Run(CompanionOptions options, TextWriter output, TextWriter errors)
    {
        try
        {
            string path = Path.GetFullPath(options.ReplayPath!);
            if (path.Length < 4 || path[1] != ':' || path[2] != '\\' || !Path.GetExtension(path).Equals(".jsonl", StringComparison.OrdinalIgnoreCase))
                throw new ReplayFault("expected a local .jsonl file");
            using var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (file.Length > 512 * 1024 * 1024)
                throw new ReplayFault("file exceeds the replay size limit");
            using var reader = new StreamReader(file, new UTF8Encoding(false, throwOnInvalidBytes: true));
            return Audit(reader, options, output, errors);
        }
        catch (ReplayFault error)
        {
            errors.WriteLine($"Companion replay: {error.Message}.");
            return 2;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            errors.WriteLine($"Companion replay: input unavailable ({error.GetType().Name}).");
            return 2;
        }
    }

    internal static int Audit(TextReader reader, CompanionOptions options, TextWriter output, TextWriter errors)
    {
        int line = 0;
        try
        {
            var lines = new ReplayLines(reader);
            string ReadLine()
            {
                line++;
                Require(line <= 250_000, "record limit exceeded");
                return lines.Read() ?? throw new ReplayFault("missing end record");
            }

            using var start = JsonDocument.Parse(ReadLine());
            var first = start.RootElement;
            Require(Text(first, "kind") == "start" && Text(first, "schema") == TelemetryCommand.Schema
                && Number(first, "seq") == 0 && Number(first, "elapsedUs") == 0, "invalid start record");
            string session = Text(first, "session");
            Require(session.Length is > 0 and <= 64, "invalid session identity");
            Evidence evidence = Text(first, "source") switch
            {
                "fixture" when Text(first, "evidence") == "fixture" => Evidence.Fixture,
                "windowsReadOnly" when Text(first, "evidence") == "staticCandidate" && SupportedImage(first.GetProperty("image"))
                    => Evidence.StaticCandidate,
                _ => throw new ReplayFault("unsupported source or image fingerprint")
            };

            var engine = new CompanionPolicy(evidence, requireRelease: true);
            var evidenceAudit = new CompanionPolicy(evidence);
            var backend = options.RequestedBackend ?? Backend.Dsz;
            var mock = new ReplayOutput(backend, options.MockRoute);
            var control = new ControlState(options.AssumeRoundtable ? GameplayState.Active : GameplayState.Unknown, true,
                options.MockReleased ? 0 : null, options.MockReleased ? 0 : null);
            var evidenceControl = new ControlState(GameplayState.Active, true);
            var gateFrames = new Dictionary<DecisionState, int>();
            var available = new Dictionary<CueKind, int>();
            var eligible = new Dictionary<CueKind, int>();
            var desired = new Dictionary<TriggerMode, int>();
            int samples = 0, gaps = 0, epoch = 0;
            int equipmentUnknown = 0, staminaUnknown = 0, requestsUnknown = 0;
            long previousUs = 0;
            bool bound = false, terminal = false;
            while (true)
            {
                using var page = JsonDocument.Parse(ReadLine());
                var row = page.RootElement;
                string kind = Text(row, "kind");
                long elapsedUs = Number(row, "elapsedUs");
                Require(Text(row, "session") == session && Number(row, "seq") == line - 1, "session or sequence mismatch");
                Require(elapsedUs <= 3_600_000_000 && (kind == "end" ? elapsedUs >= previousUs : elapsedUs > previousUs),
                    "invalid monotonic time");
                previousUs = elapsedUs;
                long at = checked(elapsedUs * 10);
                if (kind == "end")
                {
                    Require(Number(row, "validSamples") == samples && Number(row, "discontinuities") == gaps, "end counts differ");
                    Require(lines.Read() is null, "data after end record");
                    mock.End(at);
                    var gated = available.ToDictionary(pair => pair.Key, pair => pair.Value - eligible.GetValueOrDefault(pair.Key));
                    output.WriteLine(JsonSerializer.Serialize(new
                    {
                        kind = "companionReplay", schema = "nightreign.companion.audit.v1", mode = "isolatedMock",
                        gameplay = options.AssumeRoundtable ? "assumedRoundtable" : "unverified", press = options.MockReleased ? "mockReleased" : "unknown",
                        evidence, backend, route = backend == Backend.Dsz ? options.MockRoute : (PulseRoute?)null,
                        samples, discontinuities = gaps, elapsedUs, terminal, gateFrames, availableCues = available, eligibleCues = eligible,
                        gatedCues = gated, desiredTriggerModes = desired, equipmentUnknown, staminaUnknown, requestsUnknown,
                        output = mock.Report()
                    }, Json));
                    return 0;
                }
                Require(!terminal, "sample after terminal discontinuity");

                SampleReading sample;
                if (kind == "sample")
                {
                    Require(Number(row, "epoch") == epoch, "sample epoch mismatch");
                    sample = new(Game(row), [], TelemetryIssue.None, epoch, false);
                    bound = true;
                    samples++;
                }
                else if (kind == "discontinuity")
                {
                    if (bound)
                        epoch++;
                    Require(Number(row, "epoch") == epoch, "discontinuity epoch mismatch");
                    terminal = row.GetProperty("terminal").GetBoolean();
                    sample = new(null, [], TelemetryIssue.CadenceGap, epoch, terminal);
                    bound = false;
                    gaps++;
                }
                else
                    throw new ReplayFault("unexpected record kind");

                var possible = evidenceAudit.Observe(sample, evidenceControl, at, at);
                CountCues(available, possible.Cues);
                if (possible.State is DecisionState.Active or DecisionState.Baseline)
                {
                    equipmentUnknown += possible.Triggers.EquipmentKnown ? 0 : 1;
                    staminaUnknown += possible.Triggers.StaminaKnown ? 0 : 1;
                    requestsUnknown += possible.RequestsKnown ? 0 : 1;
                }
                // Logs have no HID report. Only explicit released-axis mocks approximate the modifier.
                control = control with { Triangle = options.MockReleased &&
                    sample.Values?.ActionCandidates?.Requests is
                        { Evidence: Evidence.StaticCandidate, Reason: null, Gate158: 1, HoldTriSec: > 0 } };
                var decision = engine.Observe(sample, control, at, at);
                Increment(gateFrames, decision.State);
                CountCues(eligible, decision.Cues);
                if (decision.State == DecisionState.Active)
                {
                    Increment(desired, decision.Triggers.Left.Mode);
                    Increment(desired, decision.Triggers.Right.Mode);
                }
                mock.Observe(decision, control, at);
            }
        }
        catch (ReplayFault error)
        {
            errors.WriteLine($"Companion replay line {line}: {error.Message}.");
            return 2;
        }
        catch (Exception error) when (error is JsonException or KeyNotFoundException or InvalidOperationException or FormatException or DecoderFallbackException)
        {
            errors.WriteLine($"Companion replay line {line}: malformed telemetry record.");
            return 2;
        }
    }

    internal static GameReading Game(JsonElement row)
    {
        var vitals = row.GetProperty("vitals");
        var grade = vitals.GetProperty("evidence").Deserialize<Evidence>(Json);
        var resources = new VitalsReading(grade, Resource(vitals, "hp"), Resource(vitals, "fp"), Resource(vitals, "stamina"));
        var equipment = row.GetProperty("equipment");
        foreach (string status in new[] { "mainHandStatus", "offHandStatus", "stanceStatus" })
        {
            var field = equipment.GetProperty(status);
            Require(field.GetProperty("state").ValueKind == JsonValueKind.String
                && field.GetProperty("evidence").ValueKind == JsonValueKind.String, "invalid equipment evidence");
        }
        var gear = equipment.Deserialize<EquipmentReading>(Json) ?? throw new ReplayFault("missing equipment");
        var action = row.GetProperty("actions").GetProperty("rawRequests");
        Require(action.GetProperty("evidence").ValueKind == JsonValueKind.String, "invalid request evidence");
        var request = action.Deserialize<RequestReading>(Json) ?? throw new ReplayFault("missing raw requests");
        var unavailable = new ActionReading(Evidence.Unknown, null, null, null);
        var candidates = row.TryGetProperty("actionCandidates", out var optional)
            ? optional.Deserialize<ActionCandidatesReading>(Json) : null;
        return new(resources, gear, new(request, unavailable, unavailable, unavailable, unavailable), candidates);
    }

    private static ResourceReading Resource(JsonElement vitals, string name)
    {
        var field = vitals.GetProperty(name);
        return new(field.GetProperty("current").GetInt32(), field.GetProperty("effectiveMax").GetInt32(),
            field.GetProperty("nativeReference").GetInt32());
    }

    private static bool SupportedImage(JsonElement image)
    {
        var expected = NightreignBuild.Supported;
        return Text(image, "name") == expected.Name && Text(image, "version") == expected.Version.ToString()
            && Number(image, "fileSize") == expected.FileSize && string.Equals(Text(image, "sha256"), expected.Sha256, StringComparison.OrdinalIgnoreCase);
    }

    private static string Text(JsonElement row, string field) => row.GetProperty(field).GetString()
        ?? throw new ReplayFault("missing text field");
    private static long Number(JsonElement row, string field) => row.GetProperty(field).GetInt64();

    private static void Require(bool valid, string reason)
    {
        if (!valid)
            throw new ReplayFault(reason);
    }

    private static void CountCues(Dictionary<CueKind, int> counts, CueKind[]? cues)
    {
        if (cues is not null)
            foreach (var cue in cues)
                Increment(counts, cue);
    }

    internal static void Increment<T>(Dictionary<T, int> counts, T key) where T : notnull => counts[key] = counts.GetValueOrDefault(key) + 1;

    private sealed class ReplayFault(string reason) : Exception(reason);

    private sealed class ReplayLines(TextReader reader)
    {
        private readonly char[] block = new char[4096];
        private int offset;
        private int count;

        public string? Read()
        {
            var prefix = new StringBuilder();
            while (true)
            {
                if (offset == count)
                {
                    count = reader.Read(block, 0, block.Length);
                    offset = 0;
                    if (count == 0)
                        return prefix.Length == 0 ? null : prefix.ToString().TrimEnd('\r');
                }
                int newline = Array.IndexOf(block, '\n', offset, count - offset);
                int length = (newline < 0 ? count : newline) - offset;
                Require(prefix.Length + length <= 16_384, "record exceeds the replay line limit");
                prefix.Append(block, offset, length);
                offset += length;
                if (newline >= 0)
                {
                    offset++;
                    return prefix.ToString().TrimEnd('\r');
                }
            }
        }
    }
}

internal sealed record ReplayReport(int Leases, int StaleExpiries, int TriggerPackets, int PcmPulses, int RumblePulses,
    int Restores, int NeutralPairs, bool CleanTeardown, IReadOnlyList<Instruction> Examples);

internal sealed class ReplayOutput(Backend backend, PulseRoute route)
{
    private readonly CompanionFrames frames = new();
    private readonly OutputScheduler scheduler = new(backend == Backend.Dsz);
    private readonly List<Instruction> examples = new(16);
    private Lease? lease;
    private bool wroteOverlay;
    private bool released = true;
    private int leases, expiries, triggerPackets, pcm, rumble, restores, neutralPairs;

    public void Observe(CompanionDecision decision, ControlState control, long at)
    {
        CheckExpiry(at);
        if (decision.State != DecisionState.Active)
        {
            if (lease is not null && !released && lease.Accept(frames.Release(at), at))
                Release();
            return;
        }

        lease ??= new Lease(at, companion: true);
        var frame = frames.Active(decision, control, at);
        if (!lease.Accept(frame, at))
            return;
        if (released)
            leases++;
        released = false;
        scheduler.Accept(frame);
        var batch = scheduler.Pending(at);
        if (batch.IsEmpty)
            return;

        var instructions = batch.Instructions(0, backend == Backend.Dsz ? route : null, out var pulse);
        foreach (var instruction in instructions)
            Example(instruction);
        if (batch.Left is not null || batch.Right is not null)
            triggerPackets++;
        if (pulse?.Type == 100)
            pcm++;
        if (pulse?.Type == 101)
            rumble++;
        wroteOverlay = true;
        scheduler.MarkSent(batch, at, pulse?.Parameters[^1]);
    }

    private void CheckExpiry(long at)
    {
        if (lease?.Expired(at) != true)
            return;
        expiries++;
        End(at);
    }

    private void Release()
    {
        scheduler.ReleaseOverlay();
        released = true;
        if (!wroteOverlay)
            return;
        if (backend == Backend.Dsz)
        {
            restores++;
            Example(Protocol.RestoreProfile(0));
        }
        else
        {
            neutralPairs++;
            foreach (var item in Protocol.NeutralPair(0))
                Example(item);
        }
        wroteOverlay = false;
    }

    public void End(long at)
    {
        lease?.Accept(frames.End(at), at);
        Release();
        lease = null;
    }

    public ReplayReport Report() => new(leases, expiries, triggerPackets, pcm, rumble, restores, neutralPairs,
        lease is null && !wroteOverlay, examples);

    private void Example(Instruction item)
    {
        if (examples.Count < 16 && examples.All(example => example.Type != item.Type || !example.Parameters.SequenceEqual(item.Parameters)))
            examples.Add(item);
    }
}
