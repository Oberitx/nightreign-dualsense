using System.Text.Json;
using NightreignDualSense.Telemetry;

namespace NightreignDualSense.Tests;

public sealed class TelemetryCliTests
{
    [Theory]
    [InlineData(MenuCalibrationCapture.Schema)]
    [InlineData(TelemetryCommand.Schema)]
    public async Task ProcessAccessDeniedKeepsDiagnosticAndExplainsFailureOnStderr(string schema)
    {
        using var output = new StringWriter();
        using var errors = new StringWriter();
        var image = new ImageMetadata("nightreign.exe", "1.3.3.0", 118835320,
            "9545E8732919BB6A63904CB73223641B3C4F9A67869BE5722612ACCA413E8B3A", 130405888);
        Assert.Equal(2, await TelemetryCommand.FailureAsync(output, errors, "process",
            TelemetryIssue.ModuleListFailed, image, 5, schema: schema));
        Assert.Equal($$"""{"kind":"diagnostic","schema":"{{schema}}","stage":"process","issue":"moduleListFailed","image":{"name":"nightreign.exe","version":"1.3.3.0","fileSize":118835320,"sha256":"{{image.Sha256}}","imageSize":130405888},"launcher":null,"windowsError":5}""",
            output.ToString().TrimEnd());
        Assert.Contains("windowsError=5", errors.ToString());
        Assert.Contains("moduleListFailed", errors.ToString());
        Assert.Contains("拒绝访问", errors.ToString());
        Assert.Contains("EAC", errors.ToString());
        string message = errors.ToString().TrimEnd();
        Assert.Equal(message, PreflightCommand.SafeError(message));
        Assert.Equal("[redacted]", PreflightCommand.SafeError(message + " SECRET_PATH"));
    }

    [Fact]
    public async Task OtherModuleErrorsDoNotSuggestAccessDenied()
    {
        using var errors = new StringWriter();
        Assert.Equal(2, await TelemetryCommand.FailureAsync(TextWriter.Null, errors, "process",
            TelemetryIssue.ModuleListFailed, windowsError: 24));
        Assert.DoesNotContain("拒绝访问", errors.ToString());
        Assert.DoesNotContain("EAC", errors.ToString());
    }

    [Fact]
    public void DefaultsAndTheLiveOptionsAreExplicitAndBounded()
    {
        var defaults = Assert.IsType<TelemetryOptions>(TelemetryOptions.Parse([]));
        Assert.Equal(60, defaults.RateHz);
        Assert.Equal(120, defaults.DurationSeconds);
        Assert.Equal(NightreignBuild.DefaultImage, defaults.Image);
        var selected = Assert.IsType<TelemetryOptions>(TelemetryOptions.Parse(
            ["--seconds", "90", "--rate-hz", "120", "--pid", "123", "--exe", Path.Combine(AppContext.BaseDirectory, "nightreign.exe")]));
        Assert.Equal(Path.Combine(AppContext.BaseDirectory, "nightreign.exe"), selected.Image);
        Assert.Null(TelemetryOptions.Parse(["--exe", Path.Combine(AppContext.BaseDirectory, "fake.exe")]));
        Assert.Equal(120, selected.RateHz);
        Assert.Equal(90, selected.DurationSeconds);
        Assert.Equal(123u, selected.Pid);
        Assert.True(Assert.IsType<TelemetryOptions>(TelemetryOptions.Parse(["--check-image"])).CheckImage);
    }

    [Theory]
    [InlineData("--rate-hz", "4")]
    [InlineData("--rate-hz", "121")]
    [InlineData("--rate-hz", "59.9")]
    [InlineData("--seconds", "1801")]
    [InlineData("--seconds", "0")]
    [InlineData("--pid", "0")]
    [InlineData("--exe", "nightreign.exe")]
    [InlineData("--fixture", "--check-image")]
    [InlineData("--check-image", "--fixture")]
    [InlineData("--samples", "12")]
    public void AmbiguousOrOutOfBoundsOptionsAreRejected(string key, string value) =>
        Assert.Null(TelemetryOptions.Parse([key, value]));

    [Fact]
    public async Task FixtureWritesJsonLinesWithMonotonicSessionTimeAndExplicitGaps()
    {
        var options = Assert.IsType<TelemetryOptions>(TelemetryOptions.Parse(["--fixture"]));
        using var output = new StringWriter();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        Assert.Equal(0, await TelemetryCommand.RunFixtureAsync(options, output, stop.Token));
        var lines = output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(14, lines.Length);
        long last = -1;
        for (int i = 0; i < lines.Length; i++)
        {
            using var json = JsonDocument.Parse(lines[i]);
            var item = json.RootElement;
            Assert.Equal(i, item.GetProperty("seq").GetInt32());
            Assert.Equal("fixture-v1", item.GetProperty("session").GetString());
            long elapsed = item.GetProperty("elapsedUs").GetInt64();
            Assert.True(elapsed >= last);
            last = elapsed;
        }
        using var start = JsonDocument.Parse(lines[0]);
        Assert.Equal(TelemetryCommand.Schema, start.RootElement.GetProperty("schema").GetString());
        Assert.Equal(60, start.RootElement.GetProperty("rateHz").GetInt32());
        Assert.Equal(JsonValueKind.Null, start.RootElement.GetProperty("process").ValueKind);
        Assert.Equal(JsonValueKind.Null, start.RootElement.GetProperty("launcher").ValueKind);
        Assert.True(start.RootElement.GetProperty("startedUtc").TryGetDateTimeOffset(out _));
        using var gap = JsonDocument.Parse(lines[7]);
        Assert.Equal("discontinuity", gap.RootElement.GetProperty("kind").GetString());
        Assert.Equal("rootUnavailable", gap.RootElement.GetProperty("issue").GetString());
        Assert.False(gap.RootElement.TryGetProperty("vitals", out _));
        using var after = JsonDocument.Parse(lines[8]);
        Assert.Equal(0, after.RootElement.GetProperty("changes").GetArrayLength());
        using var end = JsonDocument.Parse(lines[^1]);
        Assert.Equal("end", end.RootElement.GetProperty("kind").GetString());
        Assert.Equal(10, end.RootElement.GetProperty("validSamples").GetInt32());
        Assert.Equal(2, end.RootElement.GetProperty("discontinuities").GetInt32());
    }

    [Fact]
    public async Task FixtureDistinguishesEmptyAndUnknownSlotsAndRecordsComparableEquipmentChanges()
    {
        var options = Assert.IsType<TelemetryOptions>(TelemetryOptions.Parse(["--fixture", "--samples", "12"]));
        using var output = new StringWriter();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        Assert.Equal(0, await TelemetryCommand.RunFixtureAsync(options, output, stop.Token));
        var lines = output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries);

        using var leftSwap = JsonDocument.Parse(lines[3]);
        var left = leftSwap.RootElement.GetProperty("equipment");
        Assert.Equal(2200, left.GetProperty("offHandId").GetInt32());
        Assert.Equal(1, left.GetProperty("offHandStatus").GetProperty("selectedSlot").GetInt32());
        Assert.Equal("present", left.GetProperty("offHandStatus").GetProperty("state").GetString());
        var leftChange = Assert.Single(EquipmentChanges(leftSwap));
        Assert.Equal("equipment.offHandId", leftChange.GetProperty("field").GetString());
        Assert.Equal(2100, leftChange.GetProperty("before").GetInt32());
        Assert.Equal(2200, leftChange.GetProperty("after").GetInt32());

        using var rightSwapAndGrip = JsonDocument.Parse(lines[4]);
        var changed = EquipmentChanges(rightSwapAndGrip).ToArray();
        Assert.Equal(["equipment.mainHandId", "equipment.stance"], changed.Select(item => item.GetProperty("field").GetString()));
        Assert.All(changed, item => Assert.Equal("fixture", item.GetProperty("evidence").GetString()));
        Assert.Equal(2401, changed[0].GetProperty("after").GetInt32());
        Assert.Equal("twoHandedMain", changed[1].GetProperty("after").GetString());

        using var empty = JsonDocument.Parse(lines[6]);
        var emptyGear = empty.RootElement.GetProperty("equipment");
        Assert.Equal(JsonValueKind.Null, emptyGear.GetProperty("offHandId").ValueKind);
        Assert.Equal("empty", emptyGear.GetProperty("offHandStatus").GetProperty("state").GetString());
        var emptyChange = Assert.Single(EquipmentChanges(empty));
        Assert.Equal("equipment.offHandId", emptyChange.GetProperty("field").GetString());
        Assert.Equal(JsonValueKind.Null, emptyChange.GetProperty("after").ValueKind);

        using var unknown = JsonDocument.Parse(lines[9]);
        var uncertainGear = unknown.RootElement.GetProperty("equipment");
        Assert.Equal(JsonValueKind.Null, uncertainGear.GetProperty("offHandId").ValueKind);
        Assert.Equal("unknown", uncertainGear.GetProperty("offHandStatus").GetProperty("state").GetString());
        Assert.Equal("selectorOutOfRange", uncertainGear.GetProperty("offHandStatus").GetProperty("reason").GetString());
        Assert.Equal(2401, uncertainGear.GetProperty("mainHandId").GetInt32());
        Assert.Empty(EquipmentChanges(unknown));

        using var baseline = JsonDocument.Parse(lines[11]);
        Assert.Empty(EquipmentChanges(baseline));

        static IEnumerable<JsonElement> EquipmentChanges(JsonDocument line) => line.RootElement.GetProperty("changes")
            .EnumerateArray().Where(item => item.GetProperty("field").GetString()!.StartsWith("equipment.", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StartupMappedReadFailureWritesOneCompatibleJsonDiagnosticAndOneStderrLine(bool nativeFailure)
    {
        var options = Assert.IsType<TelemetryOptions>(TelemetryOptions.Parse(["--seconds", "5"]));
        var target = new FixtureGame();
        if (nativeFailure)
        {
            target.FailAt = target.ImageBase;
            target.FailureRead = new(MemoryReadStatus.Failed, 16, 299);
        }
        else
            target.ShortAt = target.ImageBase;

        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        int exit = await TelemetryCommand.RunMappedAsync(options, target.VerifyDisk(), target, stdout, stderr, CancellationToken.None,
            process: new ProcessStamp(42, DateTimeOffset.UnixEpoch));

        Assert.Equal(2, exit);
        using var json = JsonDocument.Parse(Assert.Single(stdout.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries)));
        var root = json.RootElement;
        Assert.Equal("diagnostic", root.GetProperty("kind").GetString());
        Assert.Equal(TelemetryCommand.Schema, root.GetProperty("schema").GetString());
        Assert.Equal("mappedImage", root.GetProperty("stage").GetString());
        Assert.Equal("mappedHeaderMismatch", root.GetProperty("issue").GetString());
        Assert.Equal(0x4000u, root.GetProperty("image").GetProperty("imageSize").GetUInt32());
        Assert.Equal(42u, root.GetProperty("process").GetProperty("pid").GetUInt32());
        var details = root.GetProperty("details");
        Assert.Equal("headerReadFailed", details.GetProperty("reason").GetString());
        Assert.Equal(0x4000u, details.GetProperty("reportedModuleSize").GetUInt32());
        Assert.Equal(0, details.GetProperty("rva").GetInt32());
        Assert.Equal(nativeFailure ? "failed" : "byteCountMismatch", details.GetProperty("readStatus").GetString());
        Assert.Equal(384, details.GetProperty("expectedBytes").GetInt32());
        Assert.Equal(nativeFailure ? 16 : 383, details.GetProperty("actualBytes").GetInt32());
        var message = Assert.Single(stderr.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries));
        Assert.Contains("headerReadFailed", message);
        Assert.Contains("Save the JSONL diagnostic", message);
        if (nativeFailure)
        {
            Assert.Equal(299, root.GetProperty("windowsError").GetInt32());
            Assert.Equal(299, details.GetProperty("windowsError").GetInt32());
            Assert.Contains("Win32 299", message);
        }
        else
        {
            Assert.Equal(JsonValueKind.Null, root.GetProperty("windowsError").ValueKind);
            Assert.False(details.TryGetProperty("windowsError", out _));
            Assert.DoesNotContain("Win32", message);
        }
    }

    [Fact]
    public async Task ChangedAnchorDuringSamplingWritesOneTerminalExplanationAndEndsTheSession()
    {
        var options = Assert.IsType<TelemetryOptions>(TelemetryOptions.Parse(["--fixture", "--samples", "4"]));
        var target = new FixtureGame();
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        int exit = await TelemetryCommand.RunMappedAsync(options, target.VerifyDisk(), target, stdout, stderr, CancellationToken.None,
            beforeSample: frame => { if (frame == 1) target.AlterEquipmentAnchor(); });

        Assert.Equal(2, exit);
        var lines = stdout.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(4, lines.Length);
        using var start = JsonDocument.Parse(lines[0]);
        Assert.Equal(0x4000u, start.RootElement.GetProperty("mappedModuleSize").GetUInt32());
        Assert.Equal("diskPreferred", start.RootElement.GetProperty("mappedHeaderBase").GetString());
        using var gap = JsonDocument.Parse(lines[2]);
        Assert.Equal("discontinuity", gap.RootElement.GetProperty("kind").GetString());
        Assert.Equal("mappedAnchorMismatch", gap.RootElement.GetProperty("issue").GetString());
        Assert.True(gap.RootElement.GetProperty("terminal").GetBoolean());
        var details = gap.RootElement.GetProperty("details");
        Assert.Equal("anchorByteMismatch", details.GetProperty("reason").GetString());
        Assert.Equal("fixture equipment marker", details.GetProperty("anchor").GetString());
        Assert.Equal(1, details.GetProperty("anchorIndex").GetInt32());
        Assert.Equal(0x1080u, details.GetProperty("rva").GetUInt32());
        using var end = JsonDocument.Parse(lines[3]);
        Assert.Equal("sourceInvalid", end.RootElement.GetProperty("reason").GetString());
        Assert.Equal(1, end.RootElement.GetProperty("validSamples").GetInt32());
        Assert.Equal(1, end.RootElement.GetProperty("discontinuities").GetInt32());
        var message = Assert.Single(stderr.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries));
        Assert.Contains("fixture equipment marker", message);
        Assert.Contains("RVA 0x1080", message);
    }
}
