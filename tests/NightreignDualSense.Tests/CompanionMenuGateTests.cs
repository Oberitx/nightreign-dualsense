using NightreignDualSense;
using NightreignDualSense.Companion;
using NightreignDualSense.Telemetry;

namespace NightreignDualSense.Tests;

public sealed class CompanionMenuGateTests
{
    [Fact]
    public void ProductionSourceBindingVerifiesMenuProfileAndMappedImage()
    {
        var fixture = new FixtureGame(calibration: true, weaponClasses: true);
        string path = Path.Combine(Path.GetTempPath(), $"nightreign-source-{Guid.NewGuid():N}.exe");
        try
        {
            File.WriteAllBytes(path, fixture.DiskBytes);
            using var file = new ExecutableFile(path, File.OpenRead(path));
            var result = CompanionCommand.BindSource(file, () => fixture,
                selected => selected.MenuCalibration is null ? fixture.Profile with { MenuCalibration = null } : fixture.Profile,
                () => fixture.Profile.Version);
            Assert.Equal(TelemetryIssue.None, result.Disk.Issue);
            Assert.Equal(TelemetryIssue.None, result.Binding?.Issue);
            Assert.NotNull(result.Binding?.Sampler);
            Assert.NotNull(NightreignBuild.CompanionTrace.WeaponTrace);
            Assert.NotNull(NightreignBuild.CompanionTrace.ActionTrace);
            Assert.NotNull(NightreignBuild.CompanionTrace.FlaskTrace);
            Assert.NotNull(NightreignBuild.CompanionTrace.BoltTrace);
            Assert.NotNull(NightreignBuild.CompanionTrace.AnimationEndTrace);
            Assert.NotNull(result.Binding!.Sampler!.Sample().Values?.Equipment.WeaponClasses);
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData("version", "UnsupportedVersion")]
    [InlineData("disk", "FingerprintMismatch")]
    [InlineData("core", "MappedAnchorMismatch")]
    [InlineData("menu", "MappedAnchorMismatch")]
    [InlineData("pause", "None")]
    public void ProductionSourceBindingPreservesDiskAndMappedGates(string fault, string issue)
    {
        var expected = Enum.Parse<TelemetryIssue>(issue);
        var fixture = new FixtureGame(calibration: true, weaponClasses: true);
        string path = Path.Combine(Path.GetTempPath(), $"nightreign-source-{Guid.NewGuid():N}.exe");
        try
        {
            var bytes = fixture.DiskBytes.ToArray();
            if (fault == "disk") bytes[0x240] ^= 1;
            File.WriteAllBytes(path, bytes);
            if (fault == "core") fixture.AlterAnchor();
            if (fault == "menu") fixture.PutInt(fixture.ImageBase + fixture.Profile.MenuCalibration!.Menu.Anchors[0].Rva, 0);
            if (fault == "pause") fixture.PutInt(fixture.ImageBase + fixture.Profile.MenuCalibration!.Pause.Anchors[0].Rva, 0);
            using var file = new ExecutableFile(path, File.OpenRead(path));
            int opened = 0;
            var result = CompanionCommand.BindSource(file, () => { opened++; return fixture; },
                selected => selected.MenuCalibration is null ? fixture.Profile with { MenuCalibration = null } : fixture.Profile,
                () => fault == "version" ? new Version(0, 0, 0, 2) : fixture.Profile.Version);
            Assert.Equal(expected, result.Binding?.Issue ?? result.Disk.Issue);
            Assert.Equal(fault is "disk" or "version" ? 0 : 1, opened);
            Assert.Equal(expected == TelemetryIssue.None, result.Binding?.Sampler is not null);
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData(0x11u)] [InlineData(0x10u)] [InlineData(0x2010u)] [InlineData(0x200004u)]
    [InlineData(1u)] [InlineData(0x80000000u)] [InlineData(uint.MaxValue)]
    public void EveryNonzeroFlagClosesTheGate(uint flags)
    {
        Assert.Equal(GameplayState.Menu, WindowsControl.Classify(new(1, flags, TelemetryIssue.None), true).Gameplay);
    }

    [Fact]
    public void UnknownFieldsFocusAndFailuresNeverBecomeActive()
    {
        Assert.Equal(GameplayState.Active, WindowsControl.Classify(new(1, 0, TelemetryIssue.None), true).Gameplay);
        Assert.False(WindowsControl.Classify(new(1, 0, TelemetryIssue.None), false).Foreground);
        foreach (var menu in new MenuCandidates[] { new(0, 0, TelemetryIssue.None), new(2, 0, TelemetryIssue.None),
            new(null, 0, TelemetryIssue.None), new(1, null, TelemetryIssue.None), new(1, 0, TelemetryIssue.InconsistentRead) })
            Assert.Equal(GameplayState.Unknown, WindowsControl.Classify(menu, true).Gameplay);
    }

    [Fact]
    public void PauseMismatchIsIndependentAndMenuFailuresCloseAndRecover()
    {
        var game = new FixtureGame(calibration: true);
        var disk = game.VerifyDisk();
        var calibration = disk.Image!.MenuCalibration!;
        var pause = calibration.Pause.Evidence.Anchors.Single(x => x.Index == 41);
        game.PutInt(game.ImageBase + pause.Rva, 0);
        var sampler = Assert.IsType<GameSampler>(GameSampler.Bind(disk, game, Evidence.Fixture, requireMenu: true).Sampler);
        Assert.Equal(GameplayState.Active, WindowsControl.Classify(sampler.ReadCompanionMenu(), true).Gameplay);
        var anchor = calibration.Menu.Evidence.Anchors[0];
        game.PutInt(game.ImageBase + anchor.Rva, 0);
        Assert.Equal(TelemetryIssue.MappedAnchorMismatch, sampler.ReadCompanionMenu().Issue);
        Assert.Null(GameSampler.Bind(disk, game, Evidence.Fixture, requireMenu: true).Sampler);
        game.PutInt(game.ImageBase + anchor.Rva, 0x00c3c033);
        Assert.Equal(GameplayState.Active, WindowsControl.Classify(sampler.ReadCompanionMenu(), true).Gameplay);
        var table = calibration.Menu.Evidence.VtableEntries[0];
        game.PutPointer(game.ImageBase + table.Rva, 0);
        Assert.Equal(TelemetryIssue.MappedAnchorMismatch, sampler.ReadCompanionMenu().Issue);
        game.PutPointer(game.ImageBase + table.Rva, game.ImageBase + table.FunctionRva);
        game.PutPointer(FixtureGame.MenuInstance, 0);
        Assert.Equal(TelemetryIssue.ObjectTypeMismatch, sampler.ReadCompanionMenu().Issue);
        game.PutPointer(FixtureGame.MenuInstance, game.ImageBase + calibration.Menu.Layout.Type.Rva);
        game.PutPointer(game.ImageBase + FixtureGame.MenuRootRva, 0);
        Assert.Equal(TelemetryIssue.RootUnavailable, sampler.ReadCompanionMenu().Issue);
        game.PutPointer(game.ImageBase + FixtureGame.MenuRootRva, FixtureGame.MenuInstance);
        game.ShortAt = FixtureGame.MenuInstance + 0x48;
        Assert.Equal(TelemetryIssue.MemoryReadFailed, sampler.ReadCompanionMenu().Issue);
        game.ShortAt = null;
        int fields = 0;
        game.BeforeRead = address => { if (address == FixtureGame.MenuInstance + 0x48 && ++fields == 2) game.PutInt(address, 0x10); };
        Assert.Equal(TelemetryIssue.InconsistentRead, sampler.ReadCompanionMenu().Issue);
        game.BeforeRead = null;
        Assert.Equal(GameplayState.Menu, WindowsControl.Classify(sampler.ReadCompanionMenu(), true).Gameplay);
    }

    [Fact]
    public void InvalidAndChangingMenuRootsAreRejectedBeforeRecovery()
    {
        var game = new FixtureGame(calibration: true);
        var sampler = Assert.IsType<GameSampler>(GameSampler.Bind(game.VerifyDisk(), game, Evidence.Fixture, true).Sampler);
        ulong slot = game.ImageBase + FixtureGame.MenuRootRva;
        ulong spare = FixtureGame.FirstPlayer + 0x1b00;
        game.PutPointer(spare, game.ImageBase + game.Profile.MenuCalibration!.Menu.Type.Rva);
        Assert.Equal(TelemetryIssue.None, sampler.ReadCompanionMenu().Issue);
        game.PutPointer(slot, 0x00007ffffffffff8);
        Assert.Equal(TelemetryIssue.InvalidPointer, sampler.ReadCompanionMenu().Issue);
        game.PutPointer(slot, FixtureGame.MenuInstance);
        Assert.Equal(TelemetryIssue.None, sampler.ReadCompanionMenu().Issue);
        game.PutPointer(slot, spare);
        Assert.Equal(TelemetryIssue.RootChanged, sampler.ReadCompanionMenu().Issue);
        Assert.Equal(TelemetryIssue.None, sampler.ReadCompanionMenu().Issue);
        game.PutPointer(slot, FixtureGame.MenuInstance);
        int reads = 0;
        game.BeforeRead = address => { if (address == FixtureGame.MenuInstance + 0x48 && ++reads == 1) game.PutPointer(slot, spare); };
        Assert.Equal(TelemetryIssue.RootChanged, sampler.ReadCompanionMenu().Issue);
    }

    [Fact]
    public void IdentityFailureDuringMenuReadIsReportedAndCannotClassifyAsActive()
    {
        var game = new FixtureGame(calibration: true);
        var sampler = Assert.IsType<GameSampler>(GameSampler.Bind(game.VerifyDisk(), game, Evidence.Fixture, true).Sampler);
        game.BeforeRead = address =>
        {
            if (address == FixtureGame.MenuInstance + 0x48)
                game.Identity = TelemetryIssue.IdentityChanged;
        };
        var menu = sampler.ReadCompanionMenu();
        Assert.Equal(TelemetryIssue.IdentityChanged, menu.Issue);
        Assert.True(WindowsControl.IsIdentityFailure(menu.Issue));
        Assert.Equal(GameplayState.Unknown, WindowsControl.Classify(menu, true).Gameplay);
    }

    [Theory]
    [InlineData("anchor")] [InlineData("table")] [InlineData("objectType")] [InlineData("root")] [InlineData("read")]
    public void MenuFailuresSuppressImmediatelyAndRecoveryStartsWithBaseline(string fault)
    {
        var game = new FixtureGame(calibration: true);
        var disk = game.VerifyDisk();
        var layout = disk.Image!.MenuCalibration!.Menu;
        var sampler = Assert.IsType<GameSampler>(GameSampler.Bind(disk, game, Evidence.Fixture, true).Sampler);
        var policy = new CompanionPolicy(Evidence.Fixture);
        long time = 0;
        CompanionDecision Step()
        {
            time += 17 * Monotonic.Millisecond;
            return policy.Observe(sampler.Sample(), WindowsControl.Classify(sampler.ReadCompanionMenu(), true), time, time);
        }
        Assert.Equal(DecisionState.Baseline, Step().State);
        Assert.Equal(DecisionState.Active, Step().State);
        ulong anchor = game.ImageBase + layout.Evidence.Anchors[0].Rva;
        var table = layout.Evidence.VtableEntries[0];
        ulong root = game.ImageBase + FixtureGame.MenuRootRva;
        switch (fault)
        {
            case "anchor": game.PutInt(anchor, 0); break;
            case "table": game.PutPointer(game.ImageBase + table.Rva, 0); break;
            case "objectType": game.PutPointer(FixtureGame.MenuInstance, 0); break;
            case "root": game.PutPointer(root, 0); break;
            case "read": game.FailAt = FixtureGame.MenuInstance + 0x48; break;
        }
        var stopped = Step();
        Assert.Equal(DecisionState.GameplayUnknown, stopped.State);
        Assert.Null(stopped.Cues);
        game.PutInt(anchor, 0x00c3c033);
        game.PutPointer(game.ImageBase + table.Rva, game.ImageBase + table.FunctionRva);
        game.PutPointer(FixtureGame.MenuInstance, game.ImageBase + layout.Layout.Type.Rva);
        game.PutPointer(root, FixtureGame.MenuInstance);
        game.FailAt = null;
        Assert.Equal(DecisionState.Baseline, Step().State);
        Assert.Equal(DecisionState.Active, Step().State);
    }

    [Fact]
    public void LossAndRecoveryRequireNewBaselineAndReleasedSamples()
    {
        var game = new FixtureGame(calibration: true);
        var sampler = Assert.IsType<GameSampler>(GameSampler.Bind(game.VerifyDisk(), game, Evidence.Fixture, true).Sampler);
        var policy = new CompanionPolicy(Evidence.Fixture);
        long t = 0;
        CompanionDecision At(bool focused, int? pressure)
        {
            t += 17 * Monotonic.Millisecond;
            var c = WindowsControl.Classify(sampler.ReadCompanionMenu(), focused) with { LeftInput = pressure, RightInput = pressure };
            return policy.Observe(sampler.Sample(), c, t, t);
        }
        Assert.Equal(DecisionState.Baseline, At(true, 0).State);
        Assert.Equal(DecisionState.Active, At(true, 0).State);
        game.PutInt(FixtureGame.MenuInstance + 0x48, 0x11);
        Assert.Equal(DecisionState.Menu, At(true, 0).State);
        game.PutInt(FixtureGame.MenuInstance + 0x48, 0);
        Assert.Equal(DecisionState.Baseline, At(true, 250).State);
        Assert.Equal(DecisionState.Active, At(true, 250).State);
        Assert.Equal(DecisionState.FocusLost, At(false, 250).State);
        Assert.Equal(DecisionState.Baseline, At(true, 250).State);
        var scheduler = new TriggerScheduler();
        var setting = TriggerSetting.Resistance(5, 3);
        scheduler.Sample(setting, 250, t); scheduler.Sample(setting, 250, t + 40 * Monotonic.Millisecond);
        Assert.Null(scheduler.Pending(t + 40 * Monotonic.Millisecond));
        scheduler.Sample(setting, null, t + 50 * Monotonic.Millisecond);
        Assert.Null(scheduler.Pending(t + 80 * Monotonic.Millisecond));
        scheduler.Sample(setting, 0, t + 90 * Monotonic.Millisecond);
        scheduler.Sample(setting, 0, t + 121 * Monotonic.Millisecond);
        Assert.Equal(setting, scheduler.Pending(t + 121 * Monotonic.Millisecond));
    }

    [Fact]
    public void SyntheticMenuSequenceSeparatesVisibilityAndFocus()
    {
        var fixture = new FixtureGame(calibration: true);
        var sampler = GameSampler.Bind(fixture.VerifyDisk(), fixture, Evidence.Fixture, requireMenu: true).Sampler!;
        for (int frame = 0; frame < 10; frame++)
        {
            fixture.AdvanceCalibration(frame);
            var control = WindowsControl.Classify(sampler.ReadCompanionMenu(), FixtureGame.CalibrationForeground(frame) != 0);
            Assert.Equal(frame != 4, control.Foreground);
            if (frame == 4) continue;
            Assert.Equal(frame switch
            {
                0 or 2 or 9 => GameplayState.Active,
                5 => GameplayState.Unknown,
                _ => GameplayState.Menu
            }, control.Gameplay);
        }
    }
}
