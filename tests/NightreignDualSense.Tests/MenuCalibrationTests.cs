using System.Text.Json;
using NightreignDualSense.Companion;
using NightreignDualSense.Telemetry;

namespace NightreignDualSense.Tests;

public sealed class MenuCalibrationTests
{
    [Fact]
    public void CalibrationIsBoundedAndIsUnavailableAsACompanionOption()
    {
        var options = Assert.IsType<TelemetryOptions>(TelemetryOptions.Parse(["--calibrate-menu"]));
        Assert.True(options.CalibrateMenu);
        Assert.Equal(20, options.RateHz);
        Assert.Equal(30, options.DurationSeconds);
        Assert.Null(TelemetryOptions.Parse(["--calibrate-menu", "--seconds", "61"]));
        Assert.Null(TelemetryOptions.Parse(["--calibrate-menu", "--rate-hz", "31"]));
        Assert.Null(TelemetryOptions.Parse(["--calibrate-menu", "--fixture", "--samples", "181"]));
        Assert.Null(CompanionOptions.Parse(["--calibrate-menu"]));
    }

    [Fact]
    public async Task FixtureRecordsDistinctIdleMenuPauseAndFocusPhasesWithRawValues()
    {
        var options = TelemetryOptions.Parse(["--calibrate-menu", "--fixture", "--samples", "6"])!;
        using var output = new StringWriter();
        Assert.Equal(0, await TelemetryCommand.RunFixtureAsync(options, output, CancellationToken.None));
        var lines = Lines(output);
        Assert.Equal(8, lines.Length);
        Assert.Equal(MenuCalibrationCapture.Schema, lines[0].GetProperty("schema").GetString());
        Assert.Equal("fixture", lines[0].GetProperty("evidence").GetString());
        Assert.False(lines[0].TryGetProperty("pause", out _));
        Assert.False(lines[0].TryGetProperty("menu", out _));
        long prior = -1;
        string session = lines[0].GetProperty("session").GetString()!;
        for (int i = 0; i < lines.Length; i++)
        {
            Assert.Equal(session, lines[i].GetProperty("session").GetString());
            Assert.Equal(i, lines[i].GetProperty("seq").GetInt32());
            long at = lines[i].GetProperty("elapsedUs").GetInt64();
            Assert.True(at >= prior);
            prior = at;
        }

        string[] phases = ["idle", "menuOpened", "menuClosed", "paused", "unfocused", "menuUnavailable"];
        for (int i = 0; i < phases.Length; i++)
            Assert.Equal(phases[i], lines[i + 1].GetProperty("fixturePhase").GetString());
        Assert.Equal(0u, lines[1].GetProperty("menu").GetProperty("flags48").GetUInt32());
        Assert.Equal(1u, lines[2].GetProperty("menu").GetProperty("byte42").GetByte());
        Assert.Equal(0x11u, lines[2].GetProperty("menu").GetProperty("flags48").GetUInt32());
        Assert.Equal(0u, lines[3].GetProperty("menu").GetProperty("flags48").GetUInt32());
        Assert.Equal(1, lines[4].GetProperty("pause").GetProperty("byte08").GetByte());
        Assert.Equal("unfocused", lines[5].GetProperty("focus").GetString());
        Assert.Equal("rootUnavailable", lines[6].GetProperty("menu").GetProperty("issue").GetString());
        Assert.Equal(JsonValueKind.Null, lines[6].GetProperty("menu").GetProperty("flags48").ValueKind);
        Assert.False(lines[6].GetProperty("menu").TryGetProperty("failures", out _));
        Assert.Equal(6, lines[^1].GetProperty("pauseSamples").GetInt32());
        Assert.Equal(5, lines[^1].GetProperty("menuSamples").GetInt32());
    }

    [Fact]
    public async Task PauseInvocationMismatchStillAllowsMenuSamples()
    {
        var fixture = new FixtureGame(calibration: true);
        var disk = fixture.VerifyDisk();
        Assert.Equal(TelemetryIssue.None, disk.Issue);
        var anchor = Assert.Single(disk.Image!.MenuCalibration!.Pause.Evidence.Anchors, anchor => anchor.Index == 41);
        Assert.Equal("Pause update invocation", anchor.Name);
        fixture.PutInt(fixture.ImageBase + anchor.Rva, 0);
        fixture.AdvanceCalibration(1);
        fixture.BeforeRead = address => Assert.NotEqual(fixture.ImageBase + FixtureGame.PauseRootRva, address);

        using var output = new StringWriter();
        int exit = await Trace(fixture, output);
        Assert.True(exit == 0, $"Expected a Menu sample when only Pause anchor 41 differs. Exit {exit}. JSONL:{Environment.NewLine}{output}");
        var sample = Lines(output)[1];
        Assert.Equal(0x11u, sample.GetProperty("menu").GetProperty("flags48").GetUInt32());
        Assert.Equal("changed", sample.GetProperty("focus").GetString());
        Assert.Equal("mappedAnchorMismatch", sample.GetProperty("pause").GetProperty("issue").GetString());
        Assert.Equal(JsonValueKind.Null, sample.GetProperty("pause").GetProperty("byte08").ValueKind);
    }

    [Fact]
    public async Task PauseReportsAllFailuresWhileMenuAndFocusContinue()
    {
        var fixture = new FixtureGame(calibration: true);
        var disk = fixture.VerifyDisk();
        var calibration = disk.Image!.MenuCalibration!;
        var pause = calibration.Pause;
        var invoke = pause.Evidence.Anchors.Single(anchor => anchor.Index == 41);
        var later = pause.Evidence.Anchors[^1];
        var table = Assert.Single(pause.Evidence.VtableEntries);
        fixture.PutInt(fixture.ImageBase + invoke.Rva, 0);
        fixture.ShortAt = fixture.ImageBase + later.Rva;
        fixture.FailAt = fixture.ImageBase + table.Rva;
        fixture.FailureRead = new(MemoryReadStatus.Failed, 2, 299);

        int tick = -1;
        var reads = new List<(int Tick, ulong Address)>();
        fixture.BeforeRead = address => reads.Add((tick, address));
        using var output = new StringWriter();
        Assert.Equal(0, await Trace(fixture, output, samples: 2, beforeSample: frame =>
        {
            tick = frame;
            fixture.AdvanceCalibration(frame + 1);
        }, disk: disk));

        var lines = Lines(output);
        Assert.Equal(4, lines.Length);
        Assert.Equal("start", lines[0].GetProperty("kind").GetString());
        Assert.False(lines[0].TryGetProperty("menu", out _));
        foreach (var line in lines[..3])
        {
            var candidate = line.GetProperty("pause");
            Assert.Equal("mappedAnchorMismatch", candidate.GetProperty("issue").GetString());
            Assert.Equal(JsonValueKind.Null, candidate.GetProperty("byte08").ValueKind);
            Assert.Equal(JsonValueKind.Null, candidate.GetProperty("byte09").ValueKind);
            Assert.Collection(candidate.GetProperty("failures").EnumerateArray(),
                failure => AssertAnchorFailure(failure, invoke, "anchorByteMismatch"),
                failure =>
                {
                    AssertAnchorFailure(failure, later, "anchorReadFailed");
                    Assert.Equal("byteCountMismatch", failure.GetProperty("readStatus").GetString());
                    Assert.Equal(later.Bytes.Length, failure.GetProperty("expectedBytes").GetInt32());
                    Assert.Equal(later.Bytes.Length - 1, failure.GetProperty("actualBytes").GetInt32());
                },
                failure =>
                {
                    AssertVtableFailure(failure, table, "vtableReadFailed");
                    Assert.Equal("failed", failure.GetProperty("readStatus").GetString());
                    Assert.Equal(8, failure.GetProperty("expectedBytes").GetInt32());
                    Assert.Equal(2, failure.GetProperty("actualBytes").GetInt32());
                    Assert.Equal(299, failure.GetProperty("windowsError").GetInt32());
                });
        }

        Assert.Equal("changed", lines[1].GetProperty("focus").GetString());
        Assert.Equal("unfocused", lines[2].GetProperty("focus").GetString());
        Assert.Equal(0x11u, lines[1].GetProperty("menu").GetProperty("flags48").GetUInt32());
        Assert.Equal(0u, lines[2].GetProperty("menu").GetProperty("flags48").GetUInt32());
        Assert.Equal("sampleLimit", lines[^1].GetProperty("reason").GetString());
        Assert.Equal("none", lines[^1].GetProperty("terminalIssue").GetString());
        Assert.Equal(0, lines[^1].GetProperty("pauseSamples").GetInt32());
        Assert.Equal(2, lines[^1].GetProperty("menuSamples").GetInt32());

        ulong[] gate = GateAddresses(disk.Image, fixture.ImageBase);
        Assert.Equal(gate, reads.Where(read => read.Tick == -1).Select(read => read.Address));
        foreach (int frame in new[] { 0, 1 })
        {
            var addresses = reads.Where(read => read.Tick == frame).Select(read => read.Address).ToArray();
            Assert.Equal(gate, addresses[..gate.Length]);
            Assert.DoesNotContain(addresses, address => IsCandidate(fixture, address, pause.Layout, FixtureGame.PauseInstance));
            Assert.Equal(10, addresses.Count(address => IsCandidate(fixture, address, calibration.Menu.Layout, FixtureGame.MenuInstance)));
            Assert.Equal(gate.Length + 10, addresses.Length);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BothGroupsRejectedReportEveryMismatchOnceAndStop(bool afterFirstSample)
    {
        var fixture = new FixtureGame(calibration: true);
        var disk = fixture.VerifyDisk();
        var calibration = disk.Image!.MenuCalibration!;
        var pauseAnchors = calibration.Pause.Evidence.Anchors;
        var menuAnchors = calibration.Menu.Evidence.Anchors;
        var pauseTable = Assert.Single(calibration.Pause.Evidence.VtableEntries);
        var menuTable = Assert.Single(calibration.Menu.Evidence.VtableEntries);
        const uint wrongTarget = 0x1000;
        void RejectGroups()
        {
            fixture.PutInt(fixture.ImageBase + pauseAnchors[4].Rva, 0);
            fixture.PutInt(fixture.ImageBase + pauseAnchors[^1].Rva, 0);
            fixture.PutPointer(fixture.ImageBase + pauseTable.Rva, 0);
            fixture.PutInt(fixture.ImageBase + menuAnchors[0].Rva, 0);
            fixture.PutInt(fixture.ImageBase + menuAnchors[^1].Rva, 0);
            fixture.PutPointer(fixture.ImageBase + menuTable.Rva, fixture.ImageBase + wrongTarget);
        }

        int tick = -1;
        var reads = new List<(int Tick, ulong Address)>();
        fixture.BeforeRead = address => reads.Add((tick, address));
        if (!afterFirstSample)
            RejectGroups();
        using var output = new StringWriter();
        using var errors = new StringWriter();
        Assert.Equal(2, await Trace(fixture, output, samples: 3, beforeSample: frame =>
        {
            tick = frame;
            if (frame == 1)
                RejectGroups();
        }, disk: disk, errors: errors));

        var lines = Lines(output);
        var terminal = Assert.Single(lines, line => line.TryGetProperty("details", out _));
        Assert.Equal("mappedAnchorMismatch", terminal.GetProperty("issue").GetString());
        Assert.False(terminal.TryGetProperty("pause", out _));
        Assert.False(terminal.TryGetProperty("menu", out _));
        var details = terminal.GetProperty("details");
        Assert.Equal("calibrationGroupsRejected", details.GetProperty("reason").GetString());
        Assert.Equal(fixture.ImageSize, details.GetProperty("reportedModuleSize").GetUInt32());
        Assert.Collection(details.GetProperty("pauseFailures").EnumerateArray(),
            failure => AssertAnchorFailure(failure, pauseAnchors[4], "anchorByteMismatch"),
            failure => AssertAnchorFailure(failure, pauseAnchors[^1], "anchorByteMismatch"),
            failure => AssertVtableFailure(failure, pauseTable, "vtableTargetOutsideImage"));
        Assert.Collection(details.GetProperty("menuFailures").EnumerateArray(),
            failure => AssertAnchorFailure(failure, menuAnchors[0], "anchorByteMismatch"),
            failure => AssertAnchorFailure(failure, menuAnchors[^1], "anchorByteMismatch"),
            failure =>
            {
                AssertVtableFailure(failure, menuTable, "vtableTargetMismatch");
                Assert.Equal(wrongTarget, failure.GetProperty("observedTargetRva").GetUInt32());
            });
        Assert.Equal(GateAddresses(disk.Image, fixture.ImageBase),
            reads.Where(read => read.Tick == (afterFirstSample ? 1 : -1)).Select(read => read.Address));
        Assert.Contains("Pause failures 3, Menu failures 3", errors.ToString());

        if (afterFirstSample)
        {
            Assert.Equal(new[] { "start", "sample", "discontinuity", "end" }, lines.Select(line => line.GetProperty("kind").GetString()));
            Assert.True(terminal.GetProperty("terminal").GetBoolean());
            Assert.Equal(2, terminal.GetProperty("seq").GetInt32());
            Assert.Equal("sourceInvalid", lines[^1].GetProperty("reason").GetString());
            Assert.Equal("mappedAnchorMismatch", lines[^1].GetProperty("terminalIssue").GetString());
            Assert.Equal(1, lines[^1].GetProperty("pauseSamples").GetInt32());
            Assert.Equal(1, lines[^1].GetProperty("menuSamples").GetInt32());
            Assert.Equal(1, tick);
        }
        else
        {
            Assert.Single(lines);
            Assert.Equal("diagnostic", terminal.GetProperty("kind").GetString());
            Assert.Equal("mappedImage", terminal.GetProperty("stage").GetString());
            Assert.Equal(-1, tick);
        }
    }

    [Fact]
    public async Task EachTickUsesOnlyTheGroupsThatPassedThatTick()
    {
        var fixture = new FixtureGame(calibration: true);
        var calibration = fixture.Profile.MenuCalibration!;
        int tick = -1;
        var reads = new List<(int Tick, ulong Address)>();
        fixture.BeforeRead = address => reads.Add((tick, address));
        using var output = new StringWriter();
        Assert.Equal(0, await Trace(fixture, output, samples: 4, beforeSample: frame =>
        {
            tick = frame;
            fixture.AdvanceCalibration(frame);
            fixture.ShortAt = frame switch
            {
                1 => fixture.ImageBase + calibration.Pause.Anchors[^1].Rva,
                2 => fixture.ImageBase + calibration.Menu.Type.Rva,
                _ => null
            };
        }));

        var lines = Lines(output);
        for (int frame = 0; frame < 4; frame++)
        {
            var sample = lines[frame + 1];
            var pause = sample.GetProperty("pause");
            var menu = sample.GetProperty("menu");
            Assert.Equal(frame == 1 ? "mappedAnchorMismatch" : "none", pause.GetProperty("issue").GetString());
            Assert.Equal(frame == 2 ? "mappedAnchorMismatch" : "none", menu.GetProperty("issue").GetString());
            Assert.Equal(frame == 1 ? JsonValueKind.Null : JsonValueKind.Number, pause.GetProperty("byte08").ValueKind);
            Assert.Equal(frame == 2 ? JsonValueKind.Null : JsonValueKind.Number, menu.GetProperty("flags48").ValueKind);
            var addresses = reads.Where(read => read.Tick == frame).Select(read => read.Address).ToArray();
            Assert.Equal(frame == 1 ? 0 : 8,
                addresses.Count(address => IsCandidate(fixture, address, calibration.Pause, FixtureGame.PauseInstance)));
            Assert.Equal(frame == 2 ? 0 : 10,
                addresses.Count(address => IsCandidate(fixture, address, calibration.Menu, FixtureGame.MenuInstance)));
        }
        Assert.Equal(1, lines[4].GetProperty("pause").GetProperty("byte08").GetByte());
        Assert.Equal(0x2010u, lines[4].GetProperty("menu").GetProperty("flags48").GetUInt32());
        Assert.Equal(3, lines[^1].GetProperty("pauseSamples").GetInt32());
        Assert.Equal(3, lines[^1].GetProperty("menuSamples").GetInt32());
    }

    [Fact]
    public async Task AProfileWithoutCalibrationCannotReachTheMappedImage()
    {
        var ordinary = new FixtureGame();
        using var unsupportedOutput = new StringWriter();
        Assert.Equal(2, await Trace(ordinary, unsupportedOutput));
        Assert.Equal(0, ordinary.ReadCount);
        Assert.Equal("calibrationUnsupported", Assert.Single(Lines(unsupportedOutput)).GetProperty("issue").GetString());
    }

    [Theory]
    [InlineData("anchor", "mappedAnchorMismatch", "anchorByteMismatch")]
    [InlineData("vtable", "mappedAnchorMismatch", "vtableTargetOutsideImage")]
    [InlineData("header", "mappedHeaderMismatch", "headerFieldMismatch")]
    [InlineData("range", "mappedRangeInvalid", "moduleExtentMismatch")]
    [InlineData("identity", "identityChanged", null)]
    public async Task CoreRejectionBlocksCandidatesAndGroupEvidence(string problem, string issue, string? reason)
    {
        var fixture = new FixtureGame(calibration: true);
        var disk = fixture.VerifyDisk();
        var core = disk.Image!.Core;
        var calibration = disk.Image.MenuCalibration!;
        switch (problem)
        {
            case "anchor": fixture.PutInt(fixture.ImageBase + core.Anchors[^1].Rva, 1); break;
            case "vtable": fixture.PutPointer(fixture.ImageBase + core.VtableEntries[^1].Rva, 0); break;
            case "header": fixture.PutInt(fixture.ImageBase + 0x88, 101); break;
            case "range": fixture.ImageSize = 0x4100; break;
            case "identity": fixture.Identity = TelemetryIssue.IdentityChanged; break;
        }
        var reads = new List<ulong>();
        fixture.BeforeRead = reads.Add;
        using var output = new StringWriter();
        Assert.Equal(2, await Trace(fixture, output, disk: disk));
        var diagnostic = Assert.Single(Lines(output));
        Assert.Equal("mappedImage", diagnostic.GetProperty("stage").GetString());
        Assert.Equal(issue, diagnostic.GetProperty("issue").GetString());
        if (reason is not null)
        {
            var details = diagnostic.GetProperty("details");
            Assert.Equal(reason, details.GetProperty("reason").GetString());
            Assert.False(details.TryGetProperty("pauseFailures", out _));
            Assert.False(details.TryGetProperty("menuFailures", out _));
        }

        var gate = GateAddresses(disk.Image, fixture.ImageBase);
        int expectedReads = problem switch
        {
            "anchor" => 1 + core.Anchors.Count,
            "vtable" => 1 + core.Anchors.Count + core.VtableEntries.Count,
            "header" => 1,
            _ => 0
        };
        Assert.Equal(expectedReads, reads.Count);
        Assert.Equal(gate[..reads.Count], reads);
        Assert.DoesNotContain(reads, address => IsCandidate(fixture, address, calibration.Pause.Layout, FixtureGame.PauseInstance)
            || IsCandidate(fixture, address, calibration.Menu.Layout, FixtureGame.MenuInstance));
    }

    [Theory]
    [InlineData(true, "hash")]
    [InlineData(false, "hash")]
    [InlineData(true, "root")]
    [InlineData(false, "vtable")]
    public async Task DiskRejectionOfEitherGroupStopsBeforeAllMappedReads(bool pause, string problem)
    {
        var fixture = new FixtureGame(calibration: true);
        var calibration = fixture.Profile.MenuCalibration!;
        var selected = pause ? calibration.Pause : calibration.Menu;
        var invalid = problem switch
        {
            "hash" => selected with { Anchors = [selected.Anchors[0] with { Sha256 = new string('0', 64) }] },
            "root" => selected with { RootRva = 0x1000 },
            "vtable" => selected with { Type = selected.Type with { FirstFunction = 0x1000 } },
            _ => throw new ArgumentOutOfRangeException(nameof(problem))
        };
        var altered = fixture.Profile with
        {
            MenuCalibration = pause ? calibration with { Pause = invalid } : calibration with { Menu = invalid }
        };
        using var stream = new MemoryStream(fixture.DiskBytes);
        var disk = ImageGate.Verify(stream, altered.Version, altered);
        Assert.Equal(TelemetryIssue.DiskEvidenceMismatch, disk.Issue);
        using var output = new StringWriter();
        Assert.Equal(2, await Trace(fixture, output, disk: disk));
        var diagnostic = Assert.Single(Lines(output));
        Assert.Equal("disk", diagnostic.GetProperty("stage").GetString());
        Assert.Equal("diskEvidenceMismatch", diagnostic.GetProperty("issue").GetString());
        Assert.Equal(0, fixture.ReadCount);
        Assert.Equal(0, fixture.IdentityCount);
    }

    [Fact]
    public async Task ATrustedGroupWithNoStableObjectStillEndsWithoutCandidateSamples()
    {
        var fixture = new FixtureGame(calibration: true);
        var calibration = fixture.Profile.MenuCalibration!;
        fixture.PutInt(fixture.ImageBase + calibration.Pause.Anchors[4].Rva, 0);
        fixture.PutPointer(fixture.ImageBase + FixtureGame.MenuRootRva, 0);
        using var output = new StringWriter();
        Assert.Equal(2, await Trace(fixture, output));
        var lines = Lines(output);
        Assert.Equal("sample", lines[1].GetProperty("kind").GetString());
        Assert.Equal("mappedAnchorMismatch", lines[1].GetProperty("pause").GetProperty("issue").GetString());
        Assert.Equal("rootUnavailable", lines[1].GetProperty("menu").GetProperty("issue").GetString());
        Assert.False(lines[1].GetProperty("menu").TryGetProperty("failures", out _));
        Assert.Equal("noCandidateSamples", lines[^1].GetProperty("reason").GetString());
    }

    [Theory]
    [InlineData("type", "objectTypeMismatch")]
    [InlineData("range", "invalidPointer")]
    [InlineData("short", "memoryReadFailed")]
    [InlineData("rootChanged", "rootChanged")]
    [InlineData("valueChanged", "inconsistentRead")]
    public async Task CalibrationSuppressesOnlyTheUnstableOrInvalidObject(string setup, string expected)
    {
        var fixture = new FixtureGame(calibration: true);
        ulong slot = fixture.ImageBase + FixtureGame.PauseRootRva;
        const ulong scalar = FixtureGame.PauseInstance + 0x08;
        ulong spare = FixtureGame.FirstPlayer + 0x1b00;
        int fieldReads = 0;
        switch (setup)
        {
            case "type":
                fixture.PutPointer(FixtureGame.PauseInstance, 0);
                break;
            case "range":
                fixture.PutPointer(slot, 0x00007ffffffffff8);
                break;
            case "short":
                fixture.ShortAt = scalar;
                break;
            case "rootChanged":
                fixture.PutPointer(spare, fixture.ImageBase + fixture.Profile.MenuCalibration!.Pause.Type.Rva);
                break;
        }
        fixture.BeforeRead = address =>
        {
            Assert.NotEqual(spare + 0x08, address);
            if (address != scalar)
                return;
            fieldReads++;
            if (setup == "rootChanged")
                fixture.PutPointer(slot, spare);
            if (setup == "valueChanged" && fieldReads == 2)
                fixture.PutInt(scalar, 1);
        };

        using var output = new StringWriter();
        Assert.Equal(0, await Trace(fixture, output));
        var sample = Lines(output)[1];
        Assert.Equal(expected, sample.GetProperty("pause").GetProperty("issue").GetString());
        Assert.Equal(JsonValueKind.Null, sample.GetProperty("pause").GetProperty("byte08").ValueKind);
        Assert.False(sample.GetProperty("pause").TryGetProperty("failures", out _));
        Assert.Equal(0u, sample.GetProperty("menu").GetProperty("flags48").GetUInt32());
        Assert.Equal(123u, sample.GetProperty("pid").GetUInt32());
        Assert.Equal("changed", sample.GetProperty("focus").GetString());
        Assert.False(sample.TryGetProperty("fixturePhase", out _));
        if (setup is "type" or "range")
            Assert.Equal(0, fieldReads);
    }

    [Fact]
    public async Task AnIdentityChangeDiscardsInFlightCandidateValues()
    {
        var fixture = new FixtureGame(calibration: true);
        fixture.BeforeRead = address =>
        {
            if (address == FixtureGame.MenuInstance + 0x48)
                fixture.Identity = TelemetryIssue.IdentityChanged;
        };
        using var output = new StringWriter();
        Assert.Equal(2, await Trace(fixture, output));
        var lines = Lines(output);
        Assert.Equal("discontinuity", lines[1].GetProperty("kind").GetString());
        Assert.Equal("identityChanged", lines[1].GetProperty("issue").GetString());
        Assert.False(lines[1].TryGetProperty("menu", out _));
        Assert.Equal(0, lines[^1].GetProperty("menuSamples").GetInt32());
    }

    private static Task<int> Trace(FixtureGame fixture, TextWriter output, int samples = 1, Action<int>? beforeSample = null,
        ImageVerification? disk = null, TextWriter? errors = null)
    {
        var options = TelemetryOptions.Parse(["--calibrate-menu", "--fixture", "--samples", samples.ToString()])!;
        int snapshots = 0;
        return MenuCalibrationCapture.RunAsync(options, disk ?? fixture.VerifyDisk(), fixture, output, errors ?? TextWriter.Null,
            CancellationToken.None, process: new ProcessStamp(123, DateTimeOffset.UnixEpoch), foreground: _ => snapshots++ == 0 ? 1 : 0,
            beforeSample: beforeSample);
    }

    private static ulong[] GateAddresses(VerifiedImage image, ulong imageBase)
    {
        var calibration = image.MenuCalibration!;
        var addresses = new List<ulong> { imageBase };
        foreach (var group in new[] { image.Core, calibration.Pause.Evidence, calibration.Menu.Evidence })
        {
            addresses.AddRange(group.Anchors.Select(anchor => imageBase + anchor.Rva));
            addresses.AddRange(group.VtableEntries.Select(entry => imageBase + entry.Rva));
        }
        return addresses.ToArray();
    }

    private static bool IsCandidate(FixtureGame fixture, ulong address, CalibrationGroup layout, ulong instance) =>
        address == fixture.ImageBase + layout.RootRva || (address >= instance && address - instance < layout.ObjectSize);

    private static void AssertAnchorFailure(JsonElement failure, MappedAnchor anchor, string reason)
    {
        Assert.Equal(reason, failure.GetProperty("reason").GetString());
        Assert.Equal(anchor.Index, failure.GetProperty("anchorIndex").GetInt32());
        Assert.Equal(anchor.Name, failure.GetProperty("anchor").GetString());
        Assert.Equal(anchor.Rva, failure.GetProperty("rva").GetUInt32());
    }

    private static void AssertVtableFailure(JsonElement failure, ImageFunctionPointer entry, string reason)
    {
        Assert.Equal(reason, failure.GetProperty("reason").GetString());
        Assert.Equal(entry.Rva, failure.GetProperty("rva").GetUInt32());
        Assert.Equal(entry.TableRva, failure.GetProperty("vtableRva").GetUInt32());
        Assert.Equal(entry.SlotOffset, failure.GetProperty("slotOffset").GetUInt32());
        Assert.Equal(entry.FunctionRva, failure.GetProperty("expectedTargetRva").GetUInt32());
    }

    private static JsonElement[] Lines(StringWriter output) =>
        output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line =>
        {
            using var doc = JsonDocument.Parse(line);
            return doc.RootElement.Clone();
        }).ToArray();
}
