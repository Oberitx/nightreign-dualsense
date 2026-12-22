using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using NightreignDualSense.Telemetry;

namespace NightreignDualSense.Tests;

public sealed class PreflightTests
{
    [Fact]
    public void IndexDiagnosticsRequireExactFields()
    {
        const string line = "INFO ParamIndex read failed (site=order, status=Failed, offset=65536, expected=72, actual=0, winErr=299, rows=8200, indexCount=8200, descSize=24, fileSize=5772896, indexOffset=5772896, fmt=133, flags=2).";
        Assert.Equal(line, PreflightCommand.SafeError(line));
        Assert.Equal("[redacted]", PreflightCommand.SafeError(line + " extra"));
        Assert.Equal("[redacted]", PreflightCommand.SafeError(line.Replace("order", "unknown")));
        Assert.Equal("[redacted]", PreflightCommand.SafeError(line.Replace("299", "0x1234")));
    }

    [Fact]
    public void OnlyExactDestructorNoticeIsSafe()
    {
        const string info = WeaponClassReader.DestructorInfo;
        Assert.Equal(info, PreflightCommand.SafeError(info));
        Assert.Equal("[redacted]", PreflightCommand.SafeError(info + " extra"));
    }

    private static IEnumerable<string> Data(string mode, int hz = 120)
    {
        const string session = "11223344556677889900112233445566";
        int n = hz * 5;
        yield return JsonSerializer.Serialize(new
        {
            kind = "start", seq = 0, elapsedUs = 0, session, schema = TelemetryCommand.Schema,
            startedUtc = "2026-01-01T00:00:00Z", rateHz = hz, source = "windowsReadOnly", evidence = "staticCandidate",
            extensions = new { weaponClasses = "diskVerified" }
        });
        var fixture = new FixtureGame(weaponClasses: true, actionCandidates: true);
        var sampler = GameSampler.Bind(fixture.VerifyDisk(), fixture, Evidence.StaticCandidate, diagnoseFileType: true).Sampler!;
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
        };
        JsonObject Row()
        {
            var v = sampler.Sample().Values!;
            return JsonSerializer.SerializeToNode(new
            {
                kind = "sample", session, epoch = 0, sampleWorkUs = 650, v.Equipment, v.ActionCandidates
            }, options)!.AsObject();
        }
        var good = Row();
        var bad = good.DeepClone().AsObject();
        var e = bad["equipment"]!.AsObject();
        var w = e["weaponClasses"]!.AsObject();
        int errors = n;
        switch (mode)
        {
            case "main95" or "mainBelow" or "off95" or "offBelow":
                errors = n / 20 + (mode.EndsWith("95", StringComparison.Ordinal) ? 0 : 1);
                string key = mode.StartsWith("main", StringComparison.Ordinal) ? "mainHand" : "offHand";
                w[key] = JsonNode.Parse("""{"state":"unknown","evidence":"unknown","reason":"weaponRowMissing"}""");
                break;
            case "empty":
                e["mainHandId"] = null;
                e["mainHandStatus"]!["state"] = "empty";
                w["mainHand"] = JsonNode.Parse("""{"state":"empty","evidence":"staticCandidate"}""");
                break;
            case "missing":
                w.Remove("offHand");
                break;
            case "invalidSlot":
                e["mainHandStatus"]!["selectedSlot"] = 3;
                break;
            case "wrongCategory":
                w["mainHand"]!["category"] = "hammer";
                break;
            case "unknownType":
                w["mainHand"]!["wepType"] = 65535;
                break;
            case "action":
                bad["actionCandidates"]!.AsObject().Remove("throwCounter");
                break;
            case "outside" or "transient":
                fixture.PutPointer(fixture.ImageBase + fixture.Profile.WeaponTrace!.Layout.FileType.Rva + 8, 0);
                bad = Row();
                if (mode == "transient")
                    errors = 1;
                break;
            case "slow":
                bad["sampleWorkUs"] = hz == 120 ? 4201 : 8401;
                break;
        }
        for (int i = 1; i <= n; i++)
        {
            var row = i <= errors ? bad : good;
            row["seq"] = i;
            row["elapsedUs"] = (long)i * 1_000_000 / hz;
            if (i == n && mode == "gap")
                row["kind"] = "discontinuity";
            yield return row.ToJsonString();
        }
        if (mode != "truncated")
            yield return JsonSerializer.Serialize(new
            {
                kind = "end", seq = n + 1, session, elapsedUs = 5000100, terminalIssue = "none", reason = "duration",
                validSamples = mode == "gap" ? n - 1 : n, discontinuities = mode == "gap" ? 1 : 0
            });
    }

    [Theory]
    [InlineData("ok", true, "mainHand 600/600")]
    [InlineData("main95", true, "mainHand 570/600")]
    [InlineData("off95", true, "offHand 570/600")]
    [InlineData("mainBelow", false, "mainHand 569/600")]
    [InlineData("offBelow", false, "offHand 569/600")]
    [InlineData("empty", false, "mainHand.class=empty count=600 seq=1..600")]
    [InlineData("missing", false, "offHand.class=missing count=600")]
    [InlineData("invalidSlot", false, "mainHand 0/600")]
    [InlineData("wrongCategory", false, "mainHand 0/600")]
    [InlineData("unknownType", false, "mainHand 0/600")]
    [InlineData("action", true, "throwCounter 0/600")]
    [InlineData("outside", false, "slotObservation=nullPointer count=600")]
    [InlineData("transient", true, "offHand 599/600")]
    [InlineData("gap", false, "gaps=1")]
    [InlineData("truncated", false, "end=missing")]
    [InlineData("slow", false, "Timing=FAIL")]
    [InlineData("exit", false, "exit=2")]
    [InlineData("unknown", false, "exit=Unknown")]
    public void GatesAreIndependent(string mode, bool allow, string evidence)
    {
        var result = PreflightAudit.Assess(Data(mode), mode == "unknown" ? null : mode == "exit" ? 2 : 0);
        Assert.Equal(allow, result.Allow);
        Assert.Contains(evidence, result.Report);
        if (mode == "outside")
        {
            Assert.Contains("Timing=PASS", result.Report);
            Assert.Contains("mainHand.equipment=present count=600", result.Report);
            Assert.DoesNotContain("Retest at 60", result.Report);
        }
    }

    [Theory]
    [InlineData("seq")]
    [InlineData("session")]
    [InlineData("counts")]
    [InlineData("work")]
    [InlineData("format")]
    [InlineData("afterEnd")]
    public void ContradictoryRecordsNeverPass(string mode)
    {
        var lines = Data("ok").ToList();
        int index = mode == "format" ? 0 : mode == "counts" ? lines.Count - 1 : 12;
        var row = JsonNode.Parse(lines[index])!;
        switch (mode)
        {
            case "seq": row["seq"] = 11; break;
            case "session": row["session"] = "other"; break;
            case "counts": row["validSamples"] = 599; break;
            case "work": row.AsObject().Remove("sampleWorkUs"); break;
            case "format": row["format"] = "nr.shortcheck.v1"; break;
            case "afterEnd": lines.Add(lines[^1]); break;
        }
        lines[index] = row.ToJsonString();
        Assert.False(PreflightAudit.Assess(lines, 0).Allow);
    }

    [Fact]
    public void LowerRateHasItsOwnLimits()
    {
        Assert.True(PreflightAudit.Assess(Data("main95", 60), 0).Allow);
        Assert.False(PreflightAudit.Assess(Data("slow", 60), 0).Allow);
    }

    [Theory]
    [InlineData("{")]
    [InlineData("{}")]
    [InlineData("""{"kind":"diagnostic","stage":"disk","issue":"imageUnavailable"}""")]
    public void MalformedOrRejectedInputStops(string row) =>
        Assert.False(PreflightAudit.Assess([row], 0).Allow);

    [Fact]
    public void LiveIsAlwaysFiveSecondsWithBothExtensions()
    {
        var options = TelemetryOptions.Parse(PreflightCommand.LiveArgs([])!)!;
        Assert.True(options.WeaponClasses && options.ActionCandidates && options.DiagnoseFileType);
        Assert.Equal(120, options.RateHz);
        Assert.Equal(5, options.DurationSeconds);
        Assert.Null(PreflightCommand.LiveArgs(["--seconds", "180"]));
        Assert.Null(PreflightCommand.LiveArgs(["--rate-hz", "90"]));
        Assert.Equal("[redacted]", PreflightCommand.SafeError("SECRET_PATH"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FixtureProcessPreservesExitAndNeverOverwrites(bool valid)
    {
        string prefix = Path.Combine(Path.GetTempPath(), $"nr-test-{Guid.NewGuid():N}");
        string[] flags = ["--fixture", "--samples", valid ? "1" : "0"];
        string exe = Path.Combine(AppContext.BaseDirectory, "NightreignDualSense.exe");
        try
        {
            var result = await PreflightCommand.CaptureAsync(prefix, flags, exe);
            Assert.False(result.Allow);
            string summary = File.ReadAllText(prefix + ".report.txt");
            Assert.Contains(valid ? "telemetryExit=0" : "telemetryExit=2", summary);
            Assert.Equal(valid, File.ReadAllText(prefix + ".stderr.txt").Length == 0);
            Assert.Equal(valid ? 3 : 0, File.ReadLines(prefix + ".jsonl").Count());
            await Assert.ThrowsAsync<IOException>(() => PreflightCommand.CaptureAsync(prefix, flags, exe));
            Assert.Equal(summary, File.ReadAllText(prefix + ".report.txt"));
        }
        finally
        {
            foreach (string suffix in new[] { ".jsonl", ".report.txt", ".stderr.txt" })
                File.Delete(prefix + suffix);
        }
    }
}
