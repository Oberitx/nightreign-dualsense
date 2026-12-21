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

    private static IEnumerable<(int Seq, long At, GameReading Game)> Samples(string file = "roundtable-phase2-20261219-135738.jsonl")
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "NightreignDualSense.sln")))
            root = root.Parent;
        string path = Path.Combine(root!.FullName, "captures", file);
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
        foreach (var cause in new[] { "roll","hp","swap","shield","grip","timeout","gap","cast","skill","ultimate" })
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
                case "skill": s.Step(0x10000); break;
                case "ultimate": s.Step(0x20000); break;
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

    [CaptureFact]
    public void NightfarerRoundtableConfirmsOnlySuccessfulRequests()
    {
        var policy = new CompanionPolicy(Evidence.StaticCandidate);
        var events = new List<(int Seq, CueKind Cue)>();
        var heroes = new HashSet<byte>();
        var segments = new List<(long Offset, CueKind Cue, int Duration)>();
        long anchorTime = 0;
        ulong previous = 0;
        int cold = 0, empty = 0, main = 0, off = 0, triangle = 0;
        foreach (var (seq, at, game) in Samples("p3-nightfarer-120-c81b74aa5ffb4052ab51ee0c75943b87.jsonl"))
        {
            var a = game.ActionCandidates!;
            if (a.Hero?.HeroId is byte hero) heroes.Add(hero);
            ulong mask = Convert.ToUInt64(game.Actions.RawRequests.PrimaryMaskHex, 16);
            ulong rising = mask & ~previous;
            previous = mask;
            if ((rising & 0x10000) != 0 && a.Skill?.SkillReady == false) cold++;
            if ((rising & 0x20000) != 0 && a.Skill?.UltReady == false) empty++;
            if (rising == 0x40000000) main++;
            if (rising == 0x80000000) off++;
            if (rising == 0x10) triangle++;
            var d = policy.Observe(Sample(game), Active, at, at);
            if (seq is 23441 or 24566) anchorTime = at;
            foreach (var cue in d.Cues ?? [])
            {
                if (cue is CueKind.TotemRoar or CueKind.TotemRise)
                    segments.Add((at - anchorTime, cue, d.Envelope!.Value.DurationMs));
                events.Add((seq, cue));
            }
        }

        Assert.Equal(new byte[] { 1, 2, 3, 4, 5, 7 }, heroes.Order());
        Assert.Equal((14, 10, 2, 6), (cold, empty, main, off));
        Assert.True(triangle > 0);
        int[] At(CueKind kind) => events.Where(e => e.Cue == kind).Select(e => e.Seq).ToArray();
        Assert.Equal([6671, 7178, 7720], At(CueKind.Grapple));
        Assert.Equal([11575], At(CueKind.Whirlwind));
        Assert.Equal([15176, 16071], At(CueKind.Mark));
        Assert.Equal([18519, 18963, 19993], At(CueKind.Restage));
        Assert.Equal([22255, 23112], At(CueKind.Retaliate));
        Assert.Equal([26284, 26734, 27226, 27543], At(CueKind.Cocktail));
        Assert.Equal([8996, 9712], At(CueKind.Onslaught));
        Assert.Equal([12399, 13327], At(CueKind.Wings));
        Assert.Equal([16355, 17056], At(CueKind.SingleShot));
        Assert.Equal([20286, 20828], At(CueKind.Finale));
        Assert.All(segments, segment =>
        {
            bool roar = segment.Cue == CueKind.TotemRoar;
            Assert.InRange(segment.Duration, 20, 160);
            Assert.InRange(segment.Offset, (roar ? 1000 : 3000) * Ms,
                ((roar ? 3000 : 4000) - segment.Duration) * Ms);
        });
        Assert.Equal([22413, 23249], At(CueKind.CounterBurst));
        foreach (int anchor in new[] { 23441, 24566 })
        {
            Assert.Equal(12, At(CueKind.TotemRoar).Count(seq => seq >= anchor + 110 && seq < anchor + 350));
            Assert.Equal(6, At(CueKind.TotemRise).Count(seq => seq >= anchor + 340 && seq < anchor + 470));
        }
        Assert.Empty(At(CueKind.NightSkill));
        Assert.Empty(At(CueKind.NightUltimate));
        Assert.DoesNotContain(events, e => e.Cue >= CueKind.Grapple &&
            (e.Seq < 6642 || e.Seq is >= 20718 and < 20826));
        Assert.Equal([174, 197, 232, 786, 809, 843, 1135, 1158, 1193],
            At(CueKind.HeavyAttackVeryLight).Where(seq => seq < 1197));
        Assert.Equal([3490, 3641, 3797, 4188], At(CueKind.LightAttackColossal));
        Assert.DoesNotContain(events, e => e.Cue is >= CueKind.LightAttackVeryLight and <= CueKind.HeavyAttackColossal
            && e.Seq > 4188 && e.Seq != 18462);
        Assert.Single(At(CueKind.StaffCast));
        Assert.Single(At(CueKind.NightTail));
        Assert.Contains(12796, At(CueKind.NightRelease));
        Assert.Contains(13727, At(CueKind.NightRelease));
        Assert.Equal(2, At(CueKind.CounterBurst).Length);
        Assert.Single(At(CueKind.WindBurst));
        Assert.Contains(1543, At(CueKind.HeavyAttackVeryLight));
        Assert.DoesNotContain(1300, At(CueKind.HeavyAttackVeryLight));
    }

    [Fact]
    public void TriangleOnlyPreloadsAndCooldownUnloadsEvenWhenHeld()
    {
        var policy = new CompanionPolicy(Evidence.StaticCandidate, requireRelease: true);
        var game = Frame();
        var a = game.ActionCandidates!;
        CompanionDecision Step(int ms, bool triangle, bool ready, int pressure = 0, byte hero = 1)
        {
            var next = game with { ActionCandidates = a with
            {
                Hero = new(Evidence.StaticCandidate, hero, null),
                Skill = new(Evidence.StaticCandidate, SkillReady: ready, UltReady: ready)
            } };
            return policy.Observe(Sample(next), Active with
                { Triangle = triangle, LeftInput = pressure, RightInput = pressure }, ms * Ms, ms * Ms);
        }
        for (int t = 0; t <= 100; t += 10) Step(t, false, true);
        var armed = Step(110, true, true);
        Assert.Null(armed.Cues);
        Assert.Equal(TriggerSetting.Weapon(2, 4, 6), armed.Triggers.Left);
        Assert.Equal(TriggerSetting.Weapon(3, 7, 4), armed.Triggers.Right);
        var cold = Step(120, true, false, 200);
        Assert.True(cold.Triggers.Left.IsNormal && cold.Triggers.Right.IsNormal);
        Assert.Null(cold.Cues);
        Assert.False(Step(130, false, true).ResetEffects);
        Assert.True(Step(140, true, true, hero: 3).ResetEffects);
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

    private const ulong Ult = 1UL << 59;
    private sealed class HeroRun(byte id)
    {
        private readonly Nightfarer detector = new();
        public TriggerPlan Plan;
        public PulseRequest? Envelope => detector.Envelope;

        public CueKind[] Step(int ms, ulong mask = 0, int sel = 0, ulong flags = 0, float held = 0,
            float gauge = 1000, int fp = 80, bool full = true)
        {
            var a = Frame().ActionCandidates!;
            a = a with
            {
                Hero = new(Evidence.StaticCandidate, id, null),
                Skill = new(Evidence.StaticCandidate, id == 4 ? 50310 : 49900 + id * 100,
                    UltCurrent: gauge, SkillReady: true, UltReady: full, Flags30Hex: "0x01"),
                Requests = a.Requests with { HoldSkillSec = held }
            };
            var result = new List<CueKind>();
            var resistance = TriggerSetting.Resistance(2, 2);
            Plan = new(resistance, resistance, default, default, true, true);
            detector.Observe(a, mask, sel, flags, true, ms * Ms, ref Plan, result, fp);
            return [.. result];
        }
    }

    private static HeroRun Hero(byte id)
    {
        var h = new HeroRun(id);
        Assert.Empty(h.Step(0));
        return h;
    }

    [Fact]
    public void GrappleWindAndRestage()
    {
        var h = Hero(1);
        Assert.Equal([CueKind.Grapple], h.Step(10, 65536, 900500000));
        Assert.Empty(h.Step(39));
        Assert.Equal([CueKind.GrappleKick], h.Step(40));
        Assert.Equal([CueKind.GrappleFollow], h.Step(145));
        h = Hero(2);
        var bow = TriggerSetting.Bow(2, 8, 6, 2);
        Assert.Equal(bow, h.Plan.Left);
        Assert.True(bow.SafeWhileHeld(bow));
        Assert.False(bow.SafeWhileHeld(TriggerSetting.Resistance(2, 2)));
        Assert.Equal([CueKind.Whirlwind], h.Step(10, 65536, 901510000));
        Assert.Equal([CueKind.WindHoldLow], h.Step(160, held: .15f));
        Assert.Equal([CueKind.WindHoldMid], h.Step(560, held: .55f));
        Assert.Equal([CueKind.WindHoldHigh], h.Step(1110, held: 1.1f));
        Assert.Equal(bow, h.Plan.Left);
        Assert.Equal([CueKind.WindBurst], h.Step(1200));
        Assert.Equal([CueKind.WindTail], h.Step(1335));
        Assert.Equal([CueKind.Restage], Hero(4).Step(10, 65536));
        Assert.Equal(14, CueTuning.Pulse(CueKind.Restage, 1).DurationMs);
    }

    [Fact]
    public void IronEyeReference()
    {
        var h = Hero(3);
        Assert.Equal(TriggerSetting.Resistance(2, 3), h.Plan.Left);
        Assert.Equal(TriggerSetting.Bow(3, 7, 5, 4), h.Plan.Right);
        Assert.Equal(new PulseRequest(1, PulsePriority.Action, 11, 21, 180, 22, 58, 39), CueTuning.Pulse(CueKind.Mark, 1));
        Assert.Equal(new PulseRequest(1, PulsePriority.Impact, 19, 32, 125, 60, 88, 79), CueTuning.Pulse(CueKind.SingleShot, 1));
        Assert.Equal(new PulseRequest(1, PulsePriority.Background, 8, 10, 112, 19, 26, 85), CueTuning.Pulse(CueKind.NightHold, 1));
        Assert.Equal(new PulseRequest(1, PulsePriority.Impact, 30, 34, 65, 101, 87, 96), CueTuning.Pulse(CueKind.NightRelease, 1));
    }

    [Fact]
    public void RaiderWaitsForAnimationAndTruncatesAtBothBoundaries()
    {
        var h = Hero(5);
        Assert.Equal([CueKind.Retaliate], h.Step(10, 65536, 904541000, held: .2f));
        Assert.Equal([CueKind.CounterBurst], h.Step(200, sel: 904541010, flags: 4096, held: 1.42f));
        Assert.Empty(h.Step(210));
        Assert.Empty(h.Step(300, 131072, flags: Ult));
        Assert.Empty(h.Step(1620));
        Assert.Empty(h.Step(1632, sel: 904640000, flags: Ult));
        Assert.Empty(h.Step(2631, gauge: 0));
        Assert.Equal([CueKind.TotemRoar], h.Step(2632));
        Assert.Equal(70, h.Envelope?.Left);
        Assert.Equal([CueKind.TotemRoar], h.Step(4552));
        Assert.Equal(80, h.Envelope?.DurationMs);
        Assert.Equal([CueKind.TotemRise], h.Step(4632));
        Assert.Equal(100, h.Envelope?.Left);
        Assert.Equal([CueKind.TotemRise], h.Step(5592));
        Assert.Equal(40, h.Envelope?.DurationMs);
        Assert.Empty(h.Step(5632));
    }

    [Fact]
    public void RitualsMixingAndCoSetBit()
    {
        var h = Hero(6);
        Assert.Equal([CueKind.Harp], h.Step(10, 65536, 905551000));
        Assert.Equal([CueKind.Summon], h.Step(170));
        Assert.Equal([CueKind.Gather], h.Step(300, 131072, flags: Ult));
        Assert.Empty(h.Step(310));
        Assert.Equal([CueKind.SoulBurst], h.Step(320, flags: Ult | 4096));
        Assert.Equal([CueKind.SoulEcho], h.Step(480, gauge: 0));
        h = Hero(7);
        Assert.Equal([CueKind.Cocktail], h.Step(10, 65536, 906560000));
        Assert.Equal([CueKind.Crystal], h.Step(50, sel: 906560005, fp: 90));
        Assert.Equal([CueKind.MixHold], h.Step(350, 65536, 526045000, held: .3f));
        Assert.Equal([CueKind.MixBurst], h.Step(500, sel: 526045010, flags: 16384, held: .4f));
        Assert.Equal([CueKind.Chant], h.Step(600, 0x800020000, flags: Ult));
        Assert.Equal([CueKind.BloodBurst], h.Step(650, flags: Ult | 131072));
        Assert.Equal([CueKind.BloodWave], h.Step(830));
        Assert.Equal([CueKind.BloodEcho], h.Step(980));
    }

    [Fact]
    public void SustainedModesIgnoreDropouts()
    {
        var h = Hero(8);
        const ulong beast = 1UL << 52;
        Assert.Equal([CueKind.Transform], h.Step(10, 131072, flags: Ult | beast));
        Assert.Empty(h.Step(900));
        Assert.Equal([CueKind.Heartbeat], h.Step(910, flags: beast));
        Assert.Equal([CueKind.HeartbeatEcho], h.Step(1050, flags: beast));
        Assert.Equal([CueKind.Heartbeat], h.Step(1510, flags: beast, gauge: 99));
        Assert.Empty(h.Step(1520));
        Assert.Empty(h.Step(1620));
        Assert.Equal([CueKind.GoldDust], h.Step(1621));
        h = Hero(9);
        Assert.Equal([CueKind.Lens], h.Step(10, 65536, 908581000));
        Assert.Equal([CueKind.Scan], h.Step(20, flags: 3UL << 60));
        Assert.Empty(h.Step(30));
        Assert.Equal([CueKind.AnalyzeSelf], h.Step(40, sel: 908581020, flags: 1UL << 60));
        Assert.Equal([CueKind.Pages], h.Step(500, 131072, flags: Ult));
        Assert.Equal([CueKind.Communion], h.Step(600, gauge: 0));
        Assert.Equal([CueKind.SilverEcho], h.Step(770));
        h = Hero(10);
        Assert.Equal([CueKind.Trance], h.Step(10, 65536, 909599005));
        Assert.Empty(h.Step(20, sel: 909599000));
        Assert.Equal([CueKind.Launch], h.Step(30, 131072, flags: Ult));
        Assert.Equal([CueKind.Dash], h.Step(40, flags: 1UL << 62));
        Assert.Empty(h.Step(50));
        Assert.Empty(h.Step(60, flags: 1UL << 62));
        h.Step(70);
        Assert.Equal([CueKind.Hammer], h.Step(171));
        Assert.Empty(Hero(10).Step(10, 131072, flags: Ult, full: false));
    }


    private static GameReading HeroGame(byte id, ulong mask = 0, int selector = 0, ulong flags = 0)
    {
        var game = Frame(mask, selector);
        var a = game.ActionCandidates!;
        return game with { ActionCandidates = a with
        {
            Hero = new(Evidence.StaticCandidate, id, null),
            Skill = new(Evidence.StaticCandidate, SkillReady: true, UltReady: true),
            ActionFlags = a.ActionFlags with { Mask58Hex = $"0x{flags:x16}" }
        } };
    }

    [Fact]
    public void ExecutorPreservesBothStanceTransitionsUnderPressure()
    {
        var policy = new CompanionPolicy(Evidence.StaticCandidate, true);
        CompanionDecision Step(int ms, HandStance stance, ulong mask = 0, int selector = 0)
        {
            var g = HeroGame(8, mask, selector);
            return policy.Observe(Sample(g with { Equipment = g.Equipment with { Stance = stance } }),
                Active with { LeftInput = ms >= 110 ? 200 : 0 }, ms * Ms, ms * Ms);
        }
        const HandStance one = HandStance.OneHanded, two = HandStance.TwoHandedMain;
        for (int t = 0; t <= 100; t += 10) Step(t, one);
        Step(110, one, 65536);
        Step(120, two);
        Assert.Contains(CueKind.DrawBlade, Step(130, two, selector: 907571000).Cues!);
        for (int t = 140; t < 400; t += 10) Step(t, two, selector: 907571000);
        Step(400, two, 65536, 907571000);
        Assert.Contains(CueKind.Sheathe, Step(410, one, selector: 907571010).Cues!);
    }

    [Theory]
    [InlineData("menu")]
    [InlineData("focus")]
    [InlineData("dead")]
    [InlineData("hero")]
    [InlineData("weapon")]
    [InlineData("gap")]
    public void TotemCancellation(string reason)
    {
        var policy = new CompanionPolicy(Evidence.StaticCandidate);
        CompanionDecision Step(int ms)
        {
            var g = HeroGame(5, ms == 10 ? 131072UL : 0, ms > 0 ? 904640000 : 0, ms > 0 ? Ult : 0);
            var control = Active;
            if (ms == 1020)
            {
                if (reason == "menu") control = Active with { Gameplay = GameplayState.Menu };
                if (reason == "focus") control = Active with { Foreground = false };
                if (reason == "dead") g = g with { Vitals = g.Vitals with { Hp = new(0, 600, 600) } };
                if (reason == "hero") g = HeroGame(1);
                if (reason == "weapon") g = g with { Equipment = g.Equipment with { MainHandId = 110000 } };
            }
            var sample = Sample(g);
            if (ms == 1020 && reason == "gap") sample = sample with { Values = null };
            return policy.Observe(sample, control, ms * Ms, ms * Ms);
        }
        for (int t = 0; t < 1010; t += 10) Assert.Null(Step(t).Cues);
        Assert.Contains(CueKind.TotemRoar, Step(1010).Cues!);
        Assert.True(Step(1020).ResetEffects);
        for (int t = 1030; t <= 4010; t += 10)
            Assert.DoesNotContain(Step(t).Cues ?? [], cue => cue is CueKind.TotemRoar or CueKind.TotemRise);
    }

    [CaptureFact]
    public void RemainingHeroesRequireConfirmedSkillAndReadyUltimate()
    {
        var policy = new CompanionPolicy(Evidence.StaticCandidate);
        var events = new List<(int Seq, CueKind Cue)>();
        var heroes = new HashSet<byte>();
        var rejected = new List<int>();
        ulong previous = 0;
        foreach (var (seq, at, game) in Samples("p3-rest4-120-cbceea435cf04c8e8067d55aa1f1af0b.jsonl"))
        {
            var a = game.ActionCandidates!;
            heroes.Add(a.Hero!.HeroId!.Value);
            ulong mask = Convert.ToUInt64(game.Actions.RawRequests.PrimaryMaskHex, 16);
            if ((mask & ~previous & 0x20000) != 0 && a.Skill?.UltReady == false) rejected.Add(seq);
            previous = mask;
            foreach (var cue in policy.Observe(Sample(game), Active, at, at).Cues ?? [])
                events.Add((seq, cue));
        }
        Assert.Equal(new byte[] { 6, 7, 8, 9, 10 }, heroes.Order());
        Assert.Equal([2171, 3943, 6468, 11336, 17650, 19177], rejected);
        foreach (int seq in rejected)
            Assert.DoesNotContain(events, e => e.Seq >= seq && e.Seq <= seq + 100 && e.Cue >= CueKind.Grapple);
        int[] At(CueKind kind) => events.Where(e => e.Cue == kind).Select(e => e.Seq).ToArray();
        Assert.Equal([810, 1418, 1798], At(CueKind.Harp));
        Assert.Equal(3, At(CueKind.Summon).Length);
        Assert.Single(At(CueKind.SoulBurst));
        Assert.Single(At(CueKind.SoulEcho));
        Assert.Equal([5715, 6098, 8225], At(CueKind.Cocktail));
        Assert.Equal([8628], At(CueKind.MixBurst));
        Assert.Single(At(CueKind.BloodBurst));
        Assert.Single(At(CueKind.BloodWave));
        Assert.Single(At(CueKind.BloodEcho));
        Assert.Equal([10443, 10884], At(CueKind.DrawBlade));
        Assert.Equal([10622, 11106], At(CueKind.Sheathe));
        Assert.Single(At(CueKind.Transform));
        Assert.Equal(6, At(CueKind.Heartbeat).Length);
        Assert.Equal(6, At(CueKind.HeartbeatEcho).Length);
        Assert.Single(At(CueKind.GoldDust));
        Assert.Equal([14147, 14707], At(CueKind.Lens));
        Assert.Equal([14451], At(CueKind.AnalyzeEnemy));
        Assert.Equal([14984], At(CueKind.AnalyzeSelf));
        Assert.Single(At(CueKind.Communion));
        Assert.Equal([17032, 19015], At(CueKind.Trance));
        Assert.Equal([18096], At(CueKind.Launch));
        Assert.Equal([18250], At(CueKind.Hammer));
        Assert.Equal([19726, 19847, 20129, 20347], events.Where(e =>
            e.Cue is >= CueKind.LightAttackVeryLight and <= CueKind.HeavyAttackColossal).Select(e => e.Seq));
    }

}
