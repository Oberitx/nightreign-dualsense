using System.Text.Json;
using System.Text.Json.Nodes;
using NightreignDualSense.Companion;
using NightreignDualSense.Telemetry;

namespace NightreignDualSense.Tests;

public sealed class CompanionReplayTests
{
    [Fact]
    public void ColossalReplayReleasesOnFocusLossAndMenu()
    {
        var setting = TriggerSetting.Vibration(6, 5, 60);
        var plan = new TriggerPlan(default, setting, WeaponClass.Colossal, WeaponClass.Empty, true, true);
        var control = new ControlState(GameplayState.Active, true, 0, 0);
        foreach (var backend in new[] { Backend.Dsz, Backend.Legacy })
        foreach (var state in new[] { DecisionState.Menu, DecisionState.FocusLost })
        {
            var output = new ReplayOutput(backend, PulseRoute.Pcm);
            foreach (int at in new[] { 100, 117, 134 })
                output.Observe(new(DecisionState.Active, plan), control, at * Monotonic.Millisecond);
            output.Observe(new(state), state == DecisionState.Menu ? control with { Gameplay = GameplayState.Menu }
                : control with { Foreground = false }, 135 * Monotonic.Millisecond);
            var report = output.Report();
            Assert.Contains(report.Examples, item => item.Parameters is [0, 2, 17, 6, 5, 60]);
            Assert.Equal(1, backend == Backend.Dsz ? report.Restores : report.NeutralPairs);
        }
    }

    [Fact]
    public async Task UnknownOwnerGuidanceMatchesTheCommandAndUsesOnlyStaticArguments()
    {
        foreach (var state in Enum.GetValues<OwnerState>().Where(s => s != OwnerState.Unknown))
            Assert.Null(Program.UnknownOwnerHint(state, null, false, false, true, false));
        string? Hint(Backend? backend, bool path, bool probe) =>
            Program.UnknownOwnerHint(OwnerState.Unknown, backend, path, false, !probe, probe);
        string? probeHint = Hint(null, false, true);
        Assert.Contains("--dsz-path", probeHint);
        Assert.DoesNotContain("--backend", probeHint);
        Assert.Contains("--legacy-path", probeHint);
        Assert.Equal("Hint: DSZ defaults to %ProgramFiles%\\DSZ\\dsz.exe. For another installation pass --backend dsz --dsz-path \"ABSOLUTE_PATH\\dsz.exe\".",
            Hint(null, false, false));
        Assert.DoesNotContain("--dsz-path", Hint(Backend.Legacy, false, false));
        Assert.DoesNotContain("--legacy-path", Hint(Backend.Legacy, false, false));
        Assert.Contains("did not match", Hint(Backend.Dsz, true, false));
        Assert.Contains("--legacy-path", Program.UnknownOwnerHint(OwnerState.Unknown, null, false, true, false, true));
        string path = Path.Combine(AppContext.BaseDirectory, "dsz.exe");
        Assert.Equal(path, CommandOptions.Parse(["--dsz-path", path])?.DszOverride);
        Assert.Equal(2, await Program.Main(["probe", "--backend", "dsz", "--dsz-path", path]));
    }

    [Fact]
    public void WeaponReplayRoutesAttackOnlyOnDszAndCleansBothBackends()
    {
        var plan = new TriggerPlan(default, TriggerSetting.Weapon(2, 5, 2), WeaponClass.VeryLight, WeaponClass.Empty, true, true);
        var control = new ControlState(GameplayState.Active, true, 0, 0);
        foreach (var (backend, route) in new[] { (Backend.Dsz, PulseRoute.Pcm), (Backend.Dsz, PulseRoute.UsbRumble),
            (Backend.Legacy, PulseRoute.Pcm) })
        {
            var output = new ReplayOutput(backend, route);
            output.Observe(new(DecisionState.Active, plan), control, 100 * Monotonic.Millisecond);
            output.Observe(new(DecisionState.Active, plan), control, 117 * Monotonic.Millisecond);
            output.Observe(new(DecisionState.Active, plan, [CueKind.LightAttackVeryLight]), control, 134 * Monotonic.Millisecond);
            output.End(165 * Monotonic.Millisecond);
            var audit = output.Report();
            Assert.True(audit.CleanTeardown);
            Assert.Contains(audit.Examples, item => item.Type == 1 && item.Parameters is [0, 2, 16, 2, 5, 2]);
            if (backend == Backend.Legacy)
            {
                Assert.Equal(1, audit.NeutralPairs);
                Assert.All(audit.Examples, item => Assert.Equal(1, item.Type));
            }
            else
            {
                Assert.Equal(1, audit.Restores);
                var pulse = Assert.Single(audit.Examples, item => item.Type is 100 or 101);
                Assert.Equal(route == PulseRoute.Pcm ? 100 : 101, pulse.Type);
                Assert.Equal(route == PulseRoute.Pcm ? new[] { 0, 6, 12, 185, 22 } : new[] { 0, 11, 28, 22 }, pulse.Parameters);
            }
        }
    }

    [Fact]
    public async Task P1FixtureReplaysAsUnverifiedWithoutOpeningAnyOutputLease()
    {
        string capture = await FixtureAsync();
        var (exit, summary, errors) = Audit(capture, "--replay", "fixture.jsonl");
        Assert.Equal(0, exit);
        Assert.Empty(errors);
        using var audit = JsonDocument.Parse(summary);
        var root = audit.RootElement;
        Assert.Equal("isolatedMock", root.GetProperty("mode").GetString());
        Assert.Equal("unverified", root.GetProperty("gameplay").GetString());
        Assert.Equal(10, root.GetProperty("samples").GetInt32());
        Assert.Equal(2, root.GetProperty("discontinuities").GetInt32());
        var gate = root.GetProperty("gateFrames");
        Assert.Equal(10, gate.GetProperty("gameplayUnknown").GetInt32());
        Assert.Equal(2, gate.GetProperty("telemetryGap").GetInt32());
        Assert.Empty(root.GetProperty("eligibleCues").EnumerateObject());
        Assert.Equal(0, root.GetProperty("output").GetProperty("leases").GetInt32());
        Assert.Empty(root.GetProperty("output").GetProperty("examples").EnumerateArray());
    }

    [Fact]
    public async Task OptionalTelemetryFieldsDoNotChangeReplayPolicy()
    {
        using var capture = new StringWriter();
        var options = TelemetryOptions.Parse([
            "--fixture", "--rate-hz", "120", "--samples", "12", "--weapon-classes", "--action-candidates"])!;
        Assert.Equal(0, await TelemetryCommand.RunFixtureAsync(options, capture, CancellationToken.None));

        string extended = capture.ToString();
        var legacyShape = extended.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries).Select(line =>
        {
            var record = JsonNode.Parse(line)!.AsObject();
            record.Remove("extensions");
            record.Remove("actionCandidates");
            record.Remove("sampleWorkUs");
            record["equipment"]?.AsObject().Remove("weaponClasses");
            return record.ToJsonString();
        });
        string[] arguments = ["--replay", "fixture.jsonl", "--assume-roundtable", "--mock-released", "--backend", "dsz"];
        var current = Audit(extended, arguments);
        Assert.Equal(0, current.Exit);
        Assert.Equal(Audit(string.Join(Environment.NewLine, legacyShape), arguments), current);
    }

    [Theory]
    [InlineData("session", "session or sequence")]
    [InlineData("seq", "session or sequence")]
    [InlineData("epoch", "sample epoch")]
    [InlineData("elapsedUs", "monotonic time")]
    [InlineData("health", "malformed telemetry")]
    [InlineData("end", "missing end")]
    public async Task ReplayRejectsCorruptionWithoutEmittingRawInput(string field, string diagnostic)
    {
        string[] lines = (await FixtureAsync()).Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        var record = JsonNode.Parse(lines[1])!.AsObject();
        switch (field)
        {
            case "session": record[field] = "private foreign session"; break;
            case "health": record["vitals"]!["hp"]!.AsObject().Remove("current"); break;
            case "end": lines = lines[..^1]; break;
            default: record[field] = -1; break;
        }
        lines[1] = record.ToJsonString();
        var (exit, summary, errors) = Audit(string.Join(Environment.NewLine, lines), "--replay", "fixture.jsonl", "--assume-roundtable");
        Assert.Equal(2, exit);
        Assert.Empty(summary);
        Assert.Contains(diagnostic, errors);
        Assert.DoesNotContain("private foreign session", errors);
    }

    [Theory]
    [InlineData("--assume-roundtable")]
    [InlineData("--mock-released")]
    [InlineData("--mock-route", "bt")]
    [InlineData("--backend", "anything")]
    [InlineData("--replay", "fixture.jsonl", "--pid", "1")]
    [InlineData("--replay", "fixture.jsonl", "--backend", "legacy", "--mock-route", "bt")]
    public void LiveOrInvalidOptionsCannotInjectTestEvidence(params string[] arguments) =>
        Assert.Null(CompanionOptions.Parse(arguments));

    [Fact]
    public void DszOverrideIsAnExplicitLocalChoiceOnly()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "synthetic folder", "dsz.exe");
        string[] args = ["--backend", "dsz", "--dsz-path", path, "--device-index", "1"];
        Assert.Equal(path, CompanionOptions.Parse(args)?.DszOverride);
        Assert.Equal(path, InputCheckOptions.Parse(args)?.DszOverride);
        Assert.Null(CompanionOptions.Parse([.. args, "--replay", "fixture.jsonl"]));
        foreach (string[] invalid in new string[][]
        {
            ["--dsz-path", path],
            ["--backend", "legacy", "--dsz-path", path],
            ["--backend", "dsz", "--dsz-path", "dsz.exe"],
            ["--backend", "dsz", "--dsz-path", Path.ChangeExtension(path, "txt")],
            [.. args, "--dsz-path", path]
        })
        {
            Assert.Null(CompanionOptions.Parse(invalid));
            Assert.Null(InputCheckOptions.Parse(invalid));
        }
    }

    [Fact]
    public void AutoAndExplicitChoicesRequireTheSameVerifiedListener()
    {
        var dsz = new EndpointIdentity(6969, Backend.Dsz, 17, 23, "test", new Version(0, 4, 28), false);
        var legacy = dsz with { Backend = Backend.Legacy, Version = new Version(1, 4, 9) };
        Assert.Equal(dsz, CompanionOptions.SelectOwner(new(OwnerState.Verified, dsz), null, null));
        Assert.Equal(legacy, CompanionOptions.SelectOwner(new(OwnerState.Verified, legacy), null, null));
        Assert.Null(CompanionOptions.SelectOwner(new(OwnerState.Verified, legacy), Backend.Dsz, null));
        Assert.Null(CompanionOptions.SelectOwner(new(OwnerState.Verified, legacy), null, 0));
        Assert.Null(CompanionOptions.SelectOwner(new(OwnerState.Verified, dsz with { Port = 6970 }), null, null));
        foreach (var unresolved in new[] { OwnerState.Closed, OwnerState.Unknown, OwnerState.Ambiguous, OwnerState.Replaced })
            Assert.Null(CompanionOptions.SelectOwner(new(unresolved, dsz), null, null));
    }

    [Fact]
    public void SameFramesRouteOnlyToTheMockBackendsAndEndWithTheirOwnCleanup()
    {
        foreach (var route in new[] { PulseRoute.Pcm, PulseRoute.UsbRumble, PulseRoute.UnconfirmedPcmRumble })
        {
            var output = new ReplayOutput(Backend.Dsz, route);
            var active = new CompanionDecision(DecisionState.Active, Cues: [CueKind.Equipment, CueKind.DamageHeavy]);
            output.Observe(active, new(GameplayState.Active, true), 100 * Monotonic.Millisecond);
            output.Observe(new(DecisionState.Menu), new(GameplayState.Menu, true), 110 * Monotonic.Millisecond);
            output.Observe(new(DecisionState.Active), new(GameplayState.Active, true), 195 * Monotonic.Millisecond);
            output.End(250 * Monotonic.Millisecond);
            var audit = output.Report();
            Assert.True(audit.CleanTeardown);
            Assert.Equal(2, audit.Restores);
            Assert.Equal(route == PulseRoute.Pcm ? 1 : 0, audit.PcmPulses);
            Assert.Equal(route == PulseRoute.Pcm ? 0 : 1, audit.RumblePulses);
            Assert.Equal(7, audit.Examples[^1].Type);
            var impact = Assert.Single(audit.Examples, item => item.Type is 100 or 101);
            Assert.Equal(78, impact.Parameters[^1]);
        }

        var legacy = new ReplayOutput(Backend.Legacy, PulseRoute.Pcm);
        legacy.Observe(new(DecisionState.Active, Cues: [CueKind.Exhausted]), new(GameplayState.Active, true), 100 * Monotonic.Millisecond);
        legacy.End(120 * Monotonic.Millisecond);
        Assert.Equal(1, legacy.Report().NeutralPairs);
        Assert.All(legacy.Report().Examples, item => Assert.Equal(1, item.Type));
    }

    private static async Task<string> FixtureAsync()
    {
        using var capture = new StringWriter();
        var options = TelemetryOptions.Parse(["--fixture", "--rate-hz", "120", "--samples", "12"])!;
        Assert.Equal(0, await TelemetryCommand.RunFixtureAsync(options, capture, CancellationToken.None));
        return capture.ToString();
    }

    private static (int Exit, string Summary, string Errors) Audit(string capture, params string[] arguments)
    {
        using var input = new StringReader(capture);
        using var summary = new StringWriter();
        using var errors = new StringWriter();
        int code = CompanionReplay.Audit(input, CompanionOptions.Parse(arguments)!, summary, errors);
        return (code, summary.ToString(), errors.ToString());
    }
}
