using System.Text.Json;
using NightreignDualSense.Companion;
using NightreignDualSense.Telemetry;

namespace NightreignDualSense.Tests;

public sealed class PhaseTwoTests
{
    private const long Ms = Monotonic.Millisecond;
    private static readonly ControlState Active = new(GameplayState.Active, true, 0, 0);

    private const string ReplayVariable = "NIGHTREIGN_REPLAY_CAPTURES";

    private sealed class CaptureFactAttribute : FactAttribute
    {
        public CaptureFactAttribute()
        {
            if (Environment.GetEnvironmentVariable(ReplayVariable) != "1")
                Skip = "Requires private captures and NIGHTREIGN_REPLAY_CAPTURES=1";
        }
    }

    private sealed class CaptureTheoryAttribute : TheoryAttribute
    {
        public CaptureTheoryAttribute()
        {
            if (Environment.GetEnvironmentVariable(ReplayVariable) != "1")
                Skip = "Requires private captures and NIGHTREIGN_REPLAY_CAPTURES=1";
        }
    }

    private static IEnumerable<(int Seq, long At, GameReading Game)> Samples()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "NightreignDualSense.sln")))
            root = root.Parent;
        string path = Path.Combine(root!.FullName, "captures", "roundtable-phase2-20261219-135738.jsonl");
        foreach (string line in File.ReadLines(path))
        {
            using var doc = JsonDocument.Parse(line);
            var row = doc.RootElement;
            if (row.GetProperty("kind").GetString() == "sample")
                yield return (row.GetProperty("seq").GetInt32(), row.GetProperty("elapsedUs").GetInt64() * 10,
                    CompanionReplay.Game(row));
        }
    }

    private static SampleReading Sample(GameReading game) => new(game, [], TelemetryIssue.None, 0, false);

    private sealed class MeleeSequence(ushort main, ushort off, HandStance stance = HandStance.OneHanded)
    {
        private readonly GameReading seed = CompanionPolicyTests.Reading().Values!;
        private readonly CompanionPolicy policy = new(Evidence.StaticCandidate);
        private long now;

        public CueKind[] Step(ulong mask = 0, bool? swing = false, int hp = 880, ushort? swap = null,
            HandStance? grip = null, int ms = 40, bool empty = false)
        {
            var e = seed.Equipment;
            var classes = e.WeaponClasses!;
            var left = swap ?? off;
            WeaponClassReading Row(ushort type) => classes.MainHand with
            {
                BaseWeaponId = type * 100000, WepType = type, Category = WeaponClassReader.WeaponCategoryName(type)
            };
            var a = seed.ActionCandidates!;
            var game = seed with
            {
                Equipment = e with
                {
                    MainHandId = main * 100000, OffHandId = empty ? null : left * 100000,
                    OffHandStatus = empty ? e.OffHandStatus with { State = EquipmentState.Empty } : e.OffHandStatus,
                    Stance = grip ?? stance, WeaponClasses = classes with { MainHand = Row(main), OffHand = Row(left) }
                },
                Vitals = seed.Vitals with { Hp = new(hp,880,880) },
                Actions = seed.Actions with { RawRequests = seed.Actions.RawRequests with { PrimaryMaskHex = $"0x{mask:x16}" } },
                ActionCandidates = a with
                {
                    SwordArts = new(Evidence.StaticCandidate, 16, false, null),
                    ActionFlags = a.ActionFlags with { Mask58Hex = swing is null ? null : $"0x{(swing.Value ? 4096 : 0):x16}" }
                }
            };
            now += ms * Ms;
            return policy.Observe(Sample(game), Active, now, now).Cues ?? [];
        }
    }

    [Theory]
    [InlineData(3,3,"HeavyAttackLight")]
    [InlineData(5,5,"HeavyAttackHeavy")]
    [InlineData(7,7,"HeavyAttackColossal")]
    [InlineData(1,1,"HeavyAttackVeryLight")]
    [InlineData(21,21,"HeavyAttackMedium")]
    [InlineData(5,1,"LightAttackVeryLight")]
    [InlineData(3,7,"LightAttackColossal")]
    [InlineData(5,33,"LightAttackVeryLight")]
    [InlineData(33,33,"LightAttackVeryLight")]
    [InlineData(87,87,"LightAttackVeryLight")]
    [InlineData(3,9,"LightAttackLight")]
    [InlineData(35,37,"LightAttackVeryLight")]
    [InlineData(5,39,"LightAttackHeavy")]
    public void L1UsesExactCategoryAndConsumesOnlyOnce(int main, int off, string expected)
    {
        var s = new MeleeSequence((ushort)main, (ushort)off);
        s.Step();
        for (int i = 0; i < 2; i++)
        {
            Assert.Empty(s.Step(4));
            Assert.Empty(s.Step(swing: null));
            var cue = Assert.Single(s.Step(swing: true));
            Assert.Equal(expected, cue.ToString());
            var pulse = CueTuning.Pulse(cue, 1);
            Assert.Equal(PulsePriority.Action, pulse.Priority);
            Assert.InRange(pulse.DurationMs, 1, PulseRequest.MaxDurationMs);
            Assert.Empty(s.Step());
            Assert.Empty(s.Step(swing: true));
        }
    }

    [Fact]
    public void AlternatingHandsReplacePendingAndUseTheirOwnTier()
    {
        var s = new MeleeSequence(5,1);
        s.Step();
        foreach (var (button, expected) in new[] { (1,CueKind.LightAttackHeavy), (4,CueKind.LightAttackVeryLight),
            (1,CueKind.LightAttackHeavy), (2,CueKind.HeavyAttackHeavy), (4,CueKind.LightAttackVeryLight) })
        {
            s.Step(button == 4 ? 1UL : 4UL);
            s.Step((ulong)button);
            Assert.Equal(expected, Assert.Single(s.Step(swing: true)));
        }
    }

    private static void NoAttack(CueKind[] cues) => Assert.DoesNotContain(cues, c => c.ToString().Contains("Attack"));

    [Fact]
    public void L1ExcludesGuardCastGripAndArts()
    {
        foreach (ushort type in new ushort[] { 0,65,67,69,57,61,50,51,53,55,56,81,999 })
        {
            var s = new MeleeSequence(3,type);
            s.Step();
            s.Step(4);
            NoAttack(s.Step(swing: true));
        }
        foreach (var stance in new[] { HandStance.TwoHandedMain, HandStance.TwoHandedOff })
        {
            var s = new MeleeSequence(3,3,stance);
            s.Step();
            s.Step(4);
            NoAttack(s.Step(swing: true));
        }
        var empty = new MeleeSequence(3,3);
        empty.Step(empty:true);
        empty.Step(4,empty:true);
        NoAttack(empty.Step(swing:true,empty:true));
        foreach (ulong mask in new ulong[] { 0x14,0x40000004,0x80000014,0x400004,0x80004 })
        {
            var s = new MeleeSequence(3,3);
            s.Step();
            s.Step(mask);
            NoAttack(s.Step(swing:true));
        }
        var art = new MeleeSequence(3,3);
        art.Step();
        Assert.Contains(CueKind.SwordArtStart, art.Step(8));
        art.Step(4);
        NoAttack(art.Step(swing:true));
        var fists = new MeleeSequence(33,33);
        fists.Step();
        Assert.Empty(fists.Step(8));
    }

    [Fact]
    public void PairedL1CancelsBeforeSwing()
    {
        foreach (var cause in new[] { "roll","hp","swap","shield","grip","timeout","gap","cast" })
        {
            var s = new MeleeSequence(3,3);
            s.Step();
            s.Step(4);
            switch (cause)
            {
                case "roll": s.Step(0x80000); break;
                case "hp": s.Step(hp:800); break;
                case "swap": s.Step(swap:5); break;
                case "shield": s.Step(swap:65); break;
                case "grip": s.Step(grip:HandStance.TwoHandedMain); break;
                case "timeout": for (int i = 0; i < 74; i++) s.Step(); break;
                case "gap": s.Step(swing:null,ms:60); break;
                case "cast": s.Step(0x400004); break;
            }
            NoAttack(s.Step(swing:true));
        }
    }

    [CaptureFact]
    public void RoundtableReleasesMatchEveryFpDebitAndOnlyThoseFrames()
    {
        var policy = new CompanionPolicy(Evidence.StaticCandidate);
        var events = new List<(int Seq, CueKind Cue)>();
        int fp = 140;
        int count = 0;
        foreach (var (seq, at, game) in Samples())
        {
            count++;
            var d = policy.Observe(Sample(game), Active, at, at);
            if (seq is 956 or 11626 or 10964) Assert.False(d.ResetEffects);
            if (seq is 11917 or 15280)
            {
                Assert.True(d.ResetEffects);
                Assert.Null(d.Cues);
            }
            var cues = d.Cues ?? [];
            bool release = cues.Any(k => k is CueKind.SealCast or CueKind.SealCharged or CueKind.StaffCharged
                or CueKind.StaffCast or CueKind.SwordArtRelease or CueKind.SwordArtReleaseLight or CueKind.SwordArtReleaseHeavy);
            Assert.Equal(game.Vitals.Fp.Current < fp, release);
            if (release) Assert.True(d.ResetEffects);
            fp = game.Vitals.Fp.Current;
            foreach (var cue in cues)
            {
                events.Add((seq, cue));
                if (cue == CueKind.ShieldParrySwing)
                    Assert.True((Convert.ToUInt64(game.ActionCandidates!.ActionFlags.Mask58Hex, 16) & 64) != 0);
            }
        }
        Assert.Equal(20608, count);
        int[] At(CueKind k) => events.Where(e => e.Cue == k).Select(e => e.Seq).ToArray();
        Assert.Equal([696, 773], At(CueKind.SealCast));
        Assert.Equal([1084, 1413], At(CueKind.SealCharged));
        Assert.Equal([1774, 1892, 2159, 2457, 3563, 3818], At(CueKind.StaffCharged));
        var charges = events.Where(e => e.Cue is CueKind.SpellChargeLow or CueKind.SpellChargeMid or CueKind.SpellChargeHigh);
        (int From, int To)[] windows = [(865,1084), (1186,1413), (1648,1774), (1797,1892),
            (1964,2159), (2245,2457), (3438,3563), (3620,3818)];
        foreach (var w in windows) Assert.Contains(charges, e => e.Seq > w.From && e.Seq < w.To);
        Assert.All(charges, e => Assert.Contains(windows, w => e.Seq > w.From && e.Seq < w.To));
        Assert.Equal([10536,10962,16164], At(CueKind.SwordArtStart));
        Assert.Equal([10678,11105,16306], At(CueKind.SwordArtRelease));
        Assert.Equal([12541], At(CueKind.SwordArtStartLight));
        Assert.Equal([12718], At(CueKind.SwordArtReleaseLight));
        Assert.Equal([13216], At(CueKind.SwordArtStartHeavy));
        Assert.Equal([13387], At(CueKind.SwordArtReleaseHeavy));
        Assert.Contains(At(CueKind.SwordArtStanceHold), i => i is > 11626 and < 11917);
        Assert.Contains(At(CueKind.SwordArtStanceHold), i => i is > 14970 and < 15280);
        Assert.Collection(At(CueKind.ShieldParrySwing), i => Assert.InRange(i,14470,14555), i => Assert.InRange(i,15821,15898));
        // First b12 edge per M1a..M7b, M1a (5603) and M7a1 (19910) span one sample, M6a (9566) spans nine.
        Assert.Equal([5603,5671,5744,6388], At(CueKind.LightAttackLight));
        Assert.Equal([5986,6684], At(CueKind.HeavyAttackLight));
        Assert.Equal([7149,7971], At(CueKind.LightAttackHeavy));
        Assert.Equal([7658,8278], At(CueKind.HeavyAttackHeavy));
        Assert.Equal([9000,9258], At(CueKind.LightAttackColossal));
        Assert.Equal([9566], At(CueKind.HeavyAttackColossal));
        Assert.Equal([19910,20002,20302,20397], At(CueKind.LightAttackMedium));
        Assert.Equal(17, events.Count(e => e.Cue.ToString().Contains("Attack")));
    }

    [CaptureTheory]
    [InlineData("roundtable-phase2-*", 17)]
    [InlineData("weapon-action-120-c98*", 1)]
    [InlineData("weapon-action-120-39dd*", 0)]
    [InlineData("weapon-action-120-e0e*", 1)]
    public void DefaultReplayIsIsolatedAndCountsOnlySwingAttacks(string pattern, int expected)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "NightreignDualSense.sln")))
            root = root.Parent;
        var file = Directory.GetFiles(Path.Combine(root!.FullName, "captures"), pattern).Single();
        using var output = new StringWriter();
        using var errors = new StringWriter();
        Assert.True(CompanionReplay.Run(CompanionOptions.Parse(["--replay", file])!, output, errors) == 0, errors.ToString());
        using var audit = JsonDocument.Parse(output.ToString());
        var row = audit.RootElement;
        Assert.Equal("isolatedMock", row.GetProperty("mode").GetString());
        Assert.Equal(expected, row.GetProperty("availableCues").EnumerateObject()
            .Where(p => p.Name.Contains("Attack")).Sum(p => p.Value.GetInt32()));
        Assert.Equal(0, row.GetProperty("output").GetProperty("triggerPackets").GetInt32());
    }

    private static GameReading Frame(ulong mask = 0, int selector = 0, int held = 0, int cost = 0,
        int fp = 90, int flags = 0, ushort off = 61, float? hold = null)
    {
        const Evidence grade = Evidence.StaticCandidate;
        var game = CompanionPolicyTests.Reading(mask: mask).Values!;
        var gear = game.Equipment;
        var rows = gear.WeaponClasses!;
        var a = game.ActionCandidates!;
        return game with
        {
            Equipment = gear with { WeaponClasses = rows with { OffHand = rows.OffHand with
                { WepType = off, Category = WeaponClassReader.WeaponCategoryName(off) } } },
            Vitals = game.Vitals with { Fp = new(fp, 90, 90) },
            ActionCandidates = a with
            {
                Requests = a.Requests with { Context = new(grade, selector, 0, null, null),
                    PrevHeldMaskHex = $"0x{held:x16}", HoldL1Sec = hold },
                MagicState = new(grade, 100, 100, null),
                SwordArts = new(grade, cost, false, null),
                ActionFlags = a.ActionFlags with { Mask58Hex = $"0x{flags:x16}" }
            }
        };
    }

    [Theory]
    [InlineData(0x40200010)]
    [InlineData(0x80400010)]
    public void GripChangeNeverStartsCharge(long mask)
    {
        var policy = new CompanionPolicy(Evidence.StaticCandidate);
        for (int ms = 0; ms <= 400; ms += 10)
        {
            var frame = Frame(ms == 10 ? (ulong)mask : 0, ms > 10 ? 1000 : 0, 4, fp: ms == 400 ? 80 : 90);
            Assert.Null(policy.Observe(Sample(frame), Active, ms * Ms, ms * Ms).Cues);
        }
    }

    [Theory]
    [InlineData(61)]
    [InlineData(57)]
    public void SpellLevelsAndDebitAreIndependentOfCaptures(int off)
    {
        var policy = new CompanionPolicy(Evidence.StaticCandidate);
        CueKind[] Step(int ms, ulong mask = 0, int fp = 90) =>
            policy.Observe(Sample(Frame(mask, ms > 10 ? 1000 : 0, 4, fp: fp, off: (ushort)off)),
                Active, ms * Ms, ms * Ms).Cues ?? [];
        Step(0);
        Step(10, 0x400004);
        var levels = new HashSet<CueKind>();
        for (int ms = 60; ms <= 1410; ms += 50) levels.UnionWith(Step(ms));
        Assert.True(levels.SetEquals([CueKind.SpellChargeLow, CueKind.SpellChargeMid, CueKind.SpellChargeHigh]));
        Assert.Equal(off == 61 ? CueKind.SealCharged : CueKind.StaffCharged, Assert.Single(Step(1420, fp: 80)));
        Assert.Empty(Step(1430, fp: 80));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(65)]
    public void ArtReleaseAndParryRequireTheirOwnEvidence(int branch)
    {
        var policy = new CompanionPolicy(Evidence.StaticCandidate);
        CueKind[] Step(int ms, ulong mask = 0, int cost = 0, int fp = 90, int flags = 0) =>
            policy.Observe(Sample(Frame(mask, ms > 10 ? 123 : 0, 8, cost, fp, flags,
                branch == 65 ? (ushort)65 : (ushort)3)), Active, ms * Ms, ms * Ms).Cues ?? [];
        Step(0);
        var start = Step(10, 8, branch == 0 ? 10 : 0);
        if (branch == 65)
        {
            Assert.Empty(Step(20, flags: 0x20));
            Assert.Contains(CueKind.ShieldParrySwing, Step(30, flags: 0x40));
            return;
        }
        if (branch == 0) Assert.Contains(CueKind.SwordArtStart, start);
        else
        {
            for (int ms = 60; ms < 260; ms += 50) Step(ms);
            Assert.Contains(CueKind.SwordArtStanceHold, Step(260));
            Assert.Contains(branch == 1 ? CueKind.SwordArtStartLight : CueKind.SwordArtStartHeavy,
                Step(270, (ulong)branch, 10));
        }
        Assert.Contains(branch switch { 1 => CueKind.SwordArtReleaseLight, 2 => CueKind.SwordArtReleaseHeavy,
            _ => CueKind.SwordArtRelease }, Step(branch == 0 ? 20 : 280, cost: 10, fp: 80));
    }

    [Fact]
    public void HeldSpellExpiresAndResourceOrControlLossResetsImmediately()
    {
        var game = Frame(selector: 1000, held: 4, hold: 0.8f);
        var policy = new CompanionPolicy(Evidence.StaticCandidate);
        CompanionDecision Step(int ms, GameReading g, ControlState? control = null) =>
            policy.Observe(Sample(g), control ?? Active, ms * Ms, ms * Ms);
        void Begin()
        {
            policy = new(Evidence.StaticCandidate);
            Step(0, Frame());
            Step(10, Frame(0x400004, held: 4));
            Step(60, game);
            Step(110, game);
            Step(160, game);
            Assert.Contains(CueKind.SpellChargeMid, Step(230, game).Cues ?? []);
        }
        Begin();
        for (int ms = 260; ms < 4010; ms += 50) Assert.False(Step(ms, game).ResetEffects);
        Assert.True(Step(4010, game).ResetEffects);
        Assert.Null(Step(4060, game).Cues);
        Begin();
        var missing = game with { ActionCandidates = null };
        Assert.False(Step(280, missing).ResetEffects);
        Assert.True(Step(330, missing).ResetEffects);
        foreach (var control in new[] { Active with { Foreground = false }, Active with { Gameplay = GameplayState.Menu } })
        {
            Begin();
            var d = Step(240, game, control);
            Assert.True(d.ResetEffects && d.Triggers.Left.IsNormal && d.Triggers.Right.IsNormal);
        }
        foreach (var g in new[] {
            game with { ActionCandidates = game.ActionCandidates! with { SwordArts = new(Evidence.StaticCandidate, 16, true, null) } },
            game with { Vitals = game.Vitals with { Stamina = new(0,88,88) } } })
        {
            Begin();
            var d = Step(240, g);
            Assert.True(d.ResetEffects && d.Triggers.Left.IsNormal);
        }
        foreach (var mask in new[] { "0x0000000000080000", "0x0000000040200010", "0x0000000080400010" })
        {
            Begin();
            var interrupted = game with { Actions = game.Actions with
                { RawRequests = game.Actions.RawRequests with { PrimaryMaskHex = mask } } };
            Assert.True(Step(240, interrupted).ResetEffects);
            Assert.Null(Step(290, game).Cues);
        }
        Begin();
        Assert.True(Step(240, game with { Vitals = game.Vitals with { Hp = new(520,600,600) } }).ResetEffects);
        var applied = TriggerSetting.Resistance(4, 2);
        Assert.True(TriggerSetting.Normal.SafeWhileHeld(applied));
        Assert.False(TriggerSetting.Resistance(4, 3).SafeWhileHeld(applied));
        Assert.False(TriggerSetting.Weapon(2, 5, 2).SafeWhileHeld(applied));
    }

    [Fact]
    public void ResetPreservesImpactDurationButCanInterruptAction()
    {
        var output = new OutputScheduler(true);
        var frames = new CompanionFrames();
        void Send(int ms, CueKind cue) => output.Accept(frames.Active(
            new(DecisionState.Active, Cues: [cue], ResetEffects: true), Active, ms * Ms));
        Send(1, CueKind.StaffCharged);
        output.MarkSent(output.Pending(Ms), Ms, 78);
        Send(2, CueKind.ShieldBlock);
        var impact = output.Pending(2 * Ms);
        Assert.Equal(PulsePriority.Impact, impact.Pulse?.Request.Priority);
        output.MarkSent(impact, 2 * Ms, 53);
        Send(50, CueKind.DamageHeavy);
        Assert.Null(output.Pending(54 * Ms).Pulse);
        Assert.NotNull(output.Pending(55 * Ms).Pulse);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ReleasePreemptsBackground(bool reset)
    {
        var output = new OutputScheduler(true);
        var frames = new CompanionFrames();
        void Send(int ms, CueKind cue, bool clear) => output.Accept(frames.Active(
            new(DecisionState.Active, Cues: [cue], ResetEffects: clear), Active, ms * Ms));
        Send(1, CueKind.SpellChargeLow, false);
        var batch = output.Pending(Ms);
        Assert.Equal(85, batch.Pulse?.Request.DurationMs);
        output.MarkSent(batch, Ms, 85);
        if (reset) Send(2, CueKind.SpellChargeMid, false);
        Send(3, CueKind.StaffCharged, reset);
        Assert.Equal(PulsePriority.Action, output.Pending(3 * Ms).Pulse?.Request.Priority);
        output.MarkSent(output.Pending(3 * Ms), 3 * Ms, 78);
        Assert.Null(output.Pending(82 * Ms).Pulse);
    }
}
