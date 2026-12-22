using System.Text.Json;
using System.Text.Json.Serialization;
using NightreignDualSense.Companion;
using NightreignDualSense.Telemetry;

namespace NightreignDualSense.Tests;

public sealed class CompanionPolicyTests
{
    [Fact]
    public void ColossalAuditSerializesVibrationAndEnforcesAttackCooldowns()
    {
        var image = NightreignBuild.Supported;
        const string session = "synthetic";
        var json = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
        };
        var lines = new List<string>();
        void Write(object row) => lines.Add(JsonSerializer.Serialize(row, json));
        Write(new { kind = "start", session, seq = 0, elapsedUs = 0, schema = TelemetryCommand.Schema,
            source = "windowsReadOnly", evidence = "staticCandidate",
            image = new { image.Name, version = image.Version.ToString(), image.FileSize, image.Sha256 } });
        var gear = Equipped() with { WeaponClasses = new(
            new(Evidence.StaticCandidate, EquipmentState.Present, 3750000, 7, 10, "colossalSword", null),
            SyntheticRow(30750000)) };
        for (int ms = 10; ms <= 450; ms += 10)
        {
            ulong mask = ms switch { 100 or 190 or 210 => 1, 300 or 420 or 440 => 2, _ => 0 };
            var v = Reading(mask: mask, status: 0x400, equipment: gear, swing: mask != 0).Values!;
            Write(new { kind = "sample", session, seq = lines.Count, elapsedUs = ms * 1000, epoch = 0,
                v.Vitals, v.Equipment, v.Actions, v.ActionCandidates });
        }
        Write(new { kind = "end", session, seq = lines.Count, elapsedUs = 460000, validSamples = 45, discontinuities = 0 });
        using var input = new StringReader(string.Join(Environment.NewLine, lines));
        using var output = new StringWriter();
        using var errors = new StringWriter();
        var options = CompanionOptions.Parse(["--replay", "synthetic.jsonl", "--assume-roundtable", "--mock-released"])!;
        Assert.True(CompanionReplay.Audit(input, options, output, errors) == 0, errors.ToString());
        using var audit = JsonDocument.Parse(output.ToString());
        Assert.True(audit.RootElement.GetProperty("desiredTriggerModes").GetProperty("vibration").GetInt32() > 0);
        var cues = audit.RootElement.GetProperty("eligibleCues");
        Assert.Equal(2, cues.GetProperty("lightAttackColossal").GetInt32());
        Assert.Equal(2, cues.GetProperty("heavyAttackColossal").GetInt32());
    }

    [Theory]
    [InlineData(7)]
    [InlineData(41)]
    public void ColossalFollowsBothHandsAndReleasesOnSuppression(int type)
    {
        WeaponClassReading Row(int id) => new(Evidence.StaticCandidate, EquipmentState.Present, id,
            (ushort)type, 10, WeaponClassReader.WeaponCategoryName((ushort)type), null);
        var policy = new CompanionPolicy(Evidence.StaticCandidate);
        var vibration = TriggerSetting.Vibration(6, 5, 60);
        int ms = 0;
        SampleReading Gear(HandStance stance, int stamina = 66) => Reading(stamina: stamina,
            equipment: Equipped(stance: stance) with { WeaponClasses = new(Row(3750000), Row(30750000)) });
        foreach (var stance in new[] { HandStance.OneHanded, HandStance.TwoHandedMain, HandStance.TwoHandedOff })
        {
            var change = At(policy, ms += 17, Gear(stance), Active);
            Assert.True(change.Triggers.Left.IsNormal || change.State == DecisionState.Baseline);
            var plan = At(policy, ms += 17, Gear(stance), Active).Triggers;
            Assert.Equal(vibration, plan.Right);
            Assert.Equal(TriggerSetting.Resistance(4, 3), plan.Left);
        }
        var empty = At(policy, ms += 17, Gear(HandStance.OneHanded, 0), Active).Triggers;
        Assert.True(empty.Left.IsNormal && empty.Right.IsNormal);
        foreach (var control in new[] { new ControlState(GameplayState.Menu, true, 255, 255), Active with { Foreground = false } })
        {
            var sample = Gear(HandStance.OneHanded);
            At(policy, ms += 17, sample, Active);
            Assert.Equal(vibration, At(policy, ms += 17, sample, Active).Triggers.Right);
            var suppressed = At(policy, ms += 17, sample, control);
            Assert.True(suppressed.Triggers.Left.IsNormal && suppressed.Triggers.Right.IsNormal);
            Assert.Equal(control.Foreground ? DecisionState.Menu : DecisionState.FocusLost, suppressed.State);
        }
    }

    [Fact]
    public void EveryKnownWeaponTypeHasTheExpectedIdleProfile()
    {
        var overrides = new Dictionary<int, Loadout.Profile>();
        var checkedTypes = new HashSet<ushort>();
        void Check(WeaponClass kind, TriggerSetting setting, params ushort[] types)
        {
            foreach (ushort type in types)
            {
                Assert.True(checkedTypes.Add(type));
                string category = Assert.IsType<string>(WeaponClassReader.WeaponCategoryName(type));
                Assert.Equal(new Loadout.Profile(kind, setting), Loadout.Resolve(3750000, category, overrides));
            }
        }

        Check(WeaponClass.Unknown, default, 0, 81, 83, 85, 86);
        Check(WeaponClass.Unarmed, default, 33);
        Check(WeaponClass.VeryLight, default, 87);
        Check(WeaponClass.VeryLight, TriggerSetting.Weapon(2, 5, 2), 1, 15, 35, 37, 88, 92);
        Check(WeaponClass.VeryLight, TriggerSetting.Resistance(3, 1), 89);
        Check(WeaponClass.Light, TriggerSetting.Resistance(4, 1), 3, 9, 95);
        Check(WeaponClass.Light, TriggerSetting.Resistance(4, 2), 13, 14, 25);
        Check(WeaponClass.Medium, TriggerSetting.Resistance(3, 2), 16, 17, 21, 24, 90, 93);
        Check(WeaponClass.Heavy, TriggerSetting.Resistance(2, 1), 39);
        Check(WeaponClass.Heavy, TriggerSetting.Resistance(5, 3), 5, 11, 29, 31, 94);
        Check(WeaponClass.Heavy, TriggerSetting.Resistance(4, 3), 19, 23, 28);
        Check(WeaponClass.Colossal, TriggerSetting.Vibration(6, 5, 60), 7);
        Check(WeaponClass.Colossal, TriggerSetting.Vibration(6, 5, 60), 41);
        Check(WeaponClass.Bow, TriggerSetting.Bow(2, 6, 3, 2), 50);
        Check(WeaponClass.Bow, TriggerSetting.Bow(2, 7, 5, 4), 51);
        Check(WeaponClass.Bow, TriggerSetting.Bow(3, 8, 7, 6), 53);
        Check(WeaponClass.Crossbow, TriggerSetting.Resistance(6, 1), 55, 56);
        Check(WeaponClass.Staff, TriggerSetting.Resistance(2, 2), 57);
        Check(WeaponClass.Seal, TriggerSetting.Resistance(3, 1), 61);
        Check(WeaponClass.Shield, TriggerSetting.Resistance(4, 2), 65);
        Check(WeaponClass.Shield, TriggerSetting.Resistance(4, 3), 67);
        Check(WeaponClass.Shield, TriggerSetting.Resistance(4, 4), 69);
        Assert.Equal(47, checkedTypes.Count);
    }

    [Theory]
    [InlineData(1, "VeryLight")]
    [InlineData(33, "VeryLight")]
    [InlineData(87, "VeryLight")]
    [InlineData(3, "Light")]
    [InlineData(17, "Medium")]
    [InlineData(39, "Heavy")]
    [InlineData(41, "Colossal")]
    [InlineData(7, "Colossal")]
    [InlineData(51, null)]
    [InlineData(55, null)]
    [InlineData(57, null)]
    [InlineData(61, null)]
    [InlineData(65, null)]
    public void AttackRequestsUseTheTwoHandedOffhandTier(int type, string? tier)
    {
        var row = new WeaponClassReading(Evidence.StaticCandidate, EquipmentState.Present, 30750000,
            (ushort)type, 10, WeaponClassReader.WeaponCategoryName((ushort)type), null);
        var gear = Equipped(stance: HandStance.TwoHandedOff) with { WeaponClasses = new(SyntheticRow(3750000), row) };
        var policy = new CompanionPolicy(Evidence.StaticCandidate);
        At(policy, 10, Reading(equipment: gear), Active);
        At(policy, 27, Reading(equipment: gear), Active);
        var heavy = At(policy, 44, Reading(mask: 2, status: 0x400, equipment: gear, swing: true), Active);
        if (tier is null)
        {
            Assert.Null(heavy.Cues);
            return;
        }
        Assert.Equal([Enum.Parse<CueKind>("HeavyAttack" + tier)], heavy.Cues);
        At(policy, 61, Reading(equipment: gear), Active);
        var light = At(policy, 78, Reading(mask: 1, status: 0x400, equipment: gear, swing: true), Active);
        Assert.Equal([Enum.Parse<CueKind>("LightAttack" + tier)], light.Cues);
    }

    [Fact]
    public void AttackPulsesScaleWithinEachTierAndAcrossTiers()
    {
        static void Stronger(PulseRequest a, PulseRequest b)
        {
            Assert.True(b.Left > a.Left && b.Right > a.Right && b.Hertz < a.Hertz);
            Assert.True(b.Heavy > a.Heavy && b.DurationMs > a.DurationMs);
        }

        PulseRequest? previousLight = null, previousHeavy = null;
        foreach (string tier in new[] { "VeryLight", "Light", "Medium", "Heavy", "Colossal" })
        {
            var light = CueTuning.Pulse(Enum.Parse<CueKind>("LightAttack" + tier), 1);
            var heavy = CueTuning.Pulse(Enum.Parse<CueKind>("HeavyAttack" + tier), 2);
            foreach (var pulse in new[] { light, heavy })
            {
                Assert.Equal(PulsePriority.Action, pulse.Priority);
                Assert.True(pulse.Priority < PulsePriority.Impact);
                Assert.InRange(pulse.Left, 6, tier == "Colossal" ? 42 : 34);
                Assert.InRange(pulse.Right, 6, tier == "Colossal" ? 42 : 34);
                Assert.InRange(pulse.Heavy, 11, tier == "Colossal" ? 136 : 104);
                Assert.InRange(pulse.Light, 26, tier == "Colossal" ? 56 : 44);
                Assert.InRange(pulse.DurationMs, 22, Math.Min(tier == "Colossal" ? 128 : 114, PulseRequest.MaxDurationMs));
            }
            Stronger(light, heavy);
            if (previousLight.HasValue) Stronger(previousLight.Value, light);
            if (previousHeavy.HasValue) Stronger(previousHeavy.Value, heavy);
            previousLight = light;
            previousHeavy = heavy;
        }
    }

    private static readonly ControlState Active = new(GameplayState.Active, true);

    [Theory]
    [InlineData((int)GameplayState.Unknown, true, (int)DecisionState.GameplayUnknown)]
    [InlineData((int)GameplayState.Menu, true, (int)DecisionState.Menu)]
    [InlineData((int)GameplayState.Paused, true, (int)DecisionState.Paused)]
    [InlineData((int)GameplayState.Active, false, (int)DecisionState.FocusLost)]
    public void GateLossEndsAnEpisodeAndRequiresAFreshBaseline(int gameplay, bool focused, int expected)
    {
        var policy = new CompanionPolicy(Evidence.StaticCandidate);
        Assert.Equal(DecisionState.Baseline, At(policy, 10, Reading(), Active).State);
        Assert.Equal(DecisionState.Active, At(policy, 27, Reading(), Active).State);

        var stopped = At(policy, 44, Reading(hp: 540, stamina: -1, mask: 1), new((GameplayState)gameplay, focused));
        Assert.Equal((DecisionState)expected, stopped.State);
        Assert.Null(stopped.Cues);
        Assert.Equal(DecisionState.Baseline, At(policy, 61, Reading(hp: 530, mask: 1), Active).State);
        var resumed = At(policy, 78, Reading(hp: 530, mask: 1, status: 0x400), Active);
        Assert.Equal(DecisionState.Active, resumed.State);
        Assert.Null(resumed.Cues);
    }

    [Fact]
    public void EpochSwitchDuplicateAndDelayedSamplesCannotArmTheOutput()
    {
        var policy = new CompanionPolicy(Evidence.StaticCandidate);
        Assert.Equal(DecisionState.Baseline, At(policy, 10, Reading(), Active).State);
        Assert.Equal(DecisionState.Active, At(policy, 27, Reading(), Active).State);
        Assert.Equal(DecisionState.Stale, At(policy, 27, Reading(), Active).State);
        Assert.Equal(DecisionState.Baseline, At(policy, 44, Reading(epoch: 1), Active).State);
        Assert.Equal(DecisionState.Stale, At(policy, 61, Reading(epoch: 1), Active, now: 200).State);
        Assert.Equal(DecisionState.Baseline, At(policy, 201, Reading(epoch: 1), Active).State);
        Assert.Equal(DecisionState.Active, At(policy, 218, Reading(epoch: 1), Active).State);
        Assert.Equal(DecisionState.PlayerDead, At(policy, 235, Reading(hp: 0, epoch: 1), Active).State);
        Assert.Equal(DecisionState.TelemetryGap, At(policy, 252,
            new(null, [], TelemetryIssue.RootUnavailable, 2, false), Active).State);
        Assert.Equal(DecisionState.Baseline, At(policy, 269, Reading(epoch: 2), Active).State);
        Assert.Equal(DecisionState.Active, At(policy, 286, Reading(epoch: 2), Active).State);
    }

    [Fact]
    public void UsesOnlyTheEffectiveHandsAndReleasesResistanceOnExhaustion()
    {
        var policy = new CompanionPolicy(Evidence.StaticCandidate);
        At(policy, 10, Reading(), Active);
        var oneHand = At(policy, 27, Reading(), Active).Triggers;
        Assert.Equal(TriggerSetting.Resistance(4, 2), oneHand.Left);
        Assert.Equal(TriggerSetting.Resistance(5, 3), oneHand.Right);

        var change = At(policy, 40, Reading(equipment: Equipped(stance: HandStance.TwoHandedMain)), Active);
        Assert.True(change.ResetEffects && change.Triggers.Left.IsNormal && change.Triggers.Right.IsNormal);
        var swordOnly = At(policy, 44, Reading(equipment: Equipped(stance: HandStance.TwoHandedMain)), Active).Triggers;
        Assert.Equal(TriggerSetting.Resistance(4, 3), swordOnly.Left);
        Assert.Equal(TriggerMode.Resistance, swordOnly.Right.Mode);
        At(policy, 55, Reading(equipment: Equipped(stance: HandStance.TwoHandedOff)), Active);
        var shieldOnly = At(policy, 61, Reading(equipment: Equipped(stance: HandStance.TwoHandedOff)), Active).Triggers;
        Assert.Equal(TriggerMode.Resistance, shieldOnly.Left.Mode);
        Assert.Equal(TriggerSetting.Normal, shieldOnly.Right);

        var exhausted = At(policy, 78, Reading(stamina: -16), Active).Triggers;
        Assert.Equal(TriggerSetting.Normal, exhausted.Left);
        Assert.Equal(TriggerSetting.Normal, exhausted.Right);
    }

    [Fact]
    public void KeepsUnarmedAndUnknownFreeAndLimitsSyntheticBowToFixtureTwoHanded()
    {
        var game = new CompanionPolicy(Evidence.StaticCandidate);
        At(game, 10, Reading(), Active);
        var unarmed = At(game, 27, Reading(equipment: Equipped(110000, null)), Active).Triggers;
        Assert.Equal(WeaponClass.Unarmed, unarmed.Weapon);
        Assert.Equal(TriggerSetting.Normal, unarmed.Right);
        var unknown = At(game, 44, Reading(equipment: Equipped(10004, null, HandStance.TwoHandedMain)), Active).Triggers;
        Assert.Equal(WeaponClass.Unknown, unknown.Weapon);
        Assert.Equal(TriggerSetting.Normal, unknown.Right);

        var fixture = new CompanionPolicy(Evidence.Fixture);
        At(fixture, 10, Reading(evidence: Evidence.Fixture), Active);
        EquipmentReading FixtureGear(int id, HandStance stance) => Equipped(id, id, stance, evidence: Evidence.Fixture);
        var light = At(fixture, 27, Reading(equipment: FixtureGear(10001, HandStance.OneHanded), evidence: Evidence.Fixture), Active).Triggers;
        Assert.Equal(WeaponClass.Light, light.Weapon);
        Assert.Equal(TriggerSetting.Normal, light.Right);
        var oneHandBow = At(fixture, 44, Reading(equipment: FixtureGear(10004, HandStance.OneHanded), evidence: Evidence.Fixture), Active).Triggers;
        Assert.Equal(WeaponClass.Bow, oneHandBow.Weapon);
        Assert.Equal(TriggerSetting.Normal, oneHandBow.Right);
        At(fixture, 55, Reading(equipment: FixtureGear(10004, HandStance.TwoHandedOff), evidence: Evidence.Fixture), Active);
        var twoHandBow = At(fixture, 61, Reading(equipment: FixtureGear(10004, HandStance.TwoHandedOff), evidence: Evidence.Fixture), Active).Triggers;
        Assert.Equal(TriggerSetting.Bow(3, 6, 2, 2), twoHandBow.Right);
    }

    [Fact]
    public void EquipmentIdsCannotReplaceMissingInconsistentOrUntrustedEvidence()
    {
        var gear = Equipped();
        var rows = gear.WeaponClasses!;
        var row = rows.MainHand;
        var policy = new CompanionPolicy(Evidence.StaticCandidate);
        At(policy, 10, Reading(), Active);
        Assert.Equal(TriggerMode.Resistance, At(policy, 27, Reading(), Active).Triggers.Right.Mode);
        int ms = 27;
        foreach (var invalid in new WeaponClassesReading?[]
        {
            null,
            new(rows.OffHand, row),
            rows with { MainHand = row with { Evidence = Evidence.Fixture } },
            rows with { MainHand = row with { State = EquipmentState.Unknown } },
            rows with { MainHand = row with { Reason = "mappedAnchorMismatch" } },
            rows with { MainHand = row with { BaseWeaponId = 3750100 } },
            rows with { MainHand = row with { MotionCategory = null } },
            rows with { MainHand = row with { Category = "hammer" } },
            rows with { MainHand = row with { WepType = 999, Category = "unknown" } }
        })
        {
            var sample = Reading(equipment: gear with { WeaponClasses = invalid });
            var plan = At(policy, ms += 17, sample, Active).Triggers;
            Assert.Equal(WeaponClass.Unknown, plan.Weapon);
            Assert.Equal(TriggerSetting.Normal, plan.Right);
            if (invalid is null) Assert.Equal(TriggerSetting.Normal, plan.Left);
        }
    }

    [Fact]
    public void DamageIsGroupedByRelativeLossAndIgnoresSubThresholdNoise()
    {
        var policy = new CompanionPolicy(Evidence.StaticCandidate);
        int[] health = [600, 598, 598, 598, 598, 580, 564, 564, 564, 470, 470, 470, 470];
        var cues = new List<CueKind>();
        for (int i = 0; i < health.Length; i++)
            cues.AddRange(At(policy, 10 + i * 17, Reading(hp: health[i]), Active).Cues ?? []);
        Assert.Equal([CueKind.DamageMedium, CueKind.DamageHeavy], cues);
    }

    [Fact]
    public void ExhaustedWarnsOnceAndClearsTheSecondBeatOnPause()
    {
        var policy = new CompanionPolicy(Evidence.StaticCandidate);
        At(policy, 10, Reading(), Active);
        Assert.Equal([CueKind.Exhausted], At(policy, 27, Reading(stamina: -16), Active).Cues);
        foreach (int time in new[] { 44, 61, 78 })
            Assert.Null(At(policy, time, Reading(stamina: -16), Active).Cues);
        Assert.Equal([CueKind.ExhaustedEcho], At(policy, 95, Reading(stamina: -16), Active).Cues);
        Assert.Null(At(policy, 112, Reading(stamina: -16), Active).Cues);

        At(policy, 129, Reading(), Active);
        foreach (int time in Enumerable.Range(9, 24).Select(i => 10 + 17 * i))
            At(policy, time, Reading(), Active);
        Assert.Equal([CueKind.Exhausted], At(policy, 571, Reading(stamina: -6), Active).Cues);
        Assert.Null(At(policy, 588, Reading(stamina: -6), new(GameplayState.Paused, true)).Cues);
        Assert.Equal(DecisionState.Baseline, At(policy, 605, Reading(stamina: -6), Active).State);
        Assert.Null(At(policy, 639, Reading(stamina: -6), Active).Cues);
        Assert.Null(At(policy, 656, Reading(stamina: -6), Active).Cues);
    }

    [Fact]
    public void GearCueCoalescesObservedStanceAndSlotChangesAndIgnoresUntrustedRequests()
    {
        var policy = new CompanionPolicy(Evidence.StaticCandidate);
        At(policy, 10, Reading(), Active);
        At(policy, 27, Reading(), Active);
        var changed = Equipped(stance: HandStance.TwoHandedMain, mainSlot: 2, offSlot: 1);
        Assert.Null(At(policy, 44, Reading(equipment: changed, mask: 1UL << 31), Active).Cues);
        Assert.Equal([CueKind.Equipment], At(policy, 61, Reading(equipment: changed), Active).Cues);
        var inactiveOff = changed with { OffHandId = 110000 };
        Assert.Null(At(policy, 78, Reading(equipment: inactiveOff, mask: (1UL << 9) | (1UL << 10)), Active).Cues);
        Assert.Null(At(policy, 95, Reading(equipment: inactiveOff), Active).Cues);

        var unverified = changed with { MainHandStatus = EquipmentField.Unknown("unverified", 2) };
        var uncertain = At(policy, 112, Reading(equipment: unverified), Active);
        Assert.Equal(TriggerMode.Normal, uncertain.Triggers.Right.Mode);
        Assert.Null(uncertain.Cues);
        Assert.Null(At(policy, 129, Reading(equipment: Equipped()), Active).Cues);
        Assert.Null(At(policy, 146, Reading(equipment: Equipped()), Active).Cues);
    }

    [Fact]
    public void AttackEdgesRequireSwingAndHeavyRequiresMelee()
    {
        var policy = new CompanionPolicy(Evidence.StaticCandidate);
        At(policy, 10, Reading(), Active);
        Assert.Null(At(policy, 27, Reading(mask: 1), Active).Cues);
        Assert.Equal([CueKind.LightAttackHeavy], At(policy, 44, Reading(mask: 1, status: 0x0400, swing: true), Active).Cues);
        Assert.Null(At(policy, 61, Reading(mask: 1, status: 0x0400), Active).Cues);
        Assert.Equal([CueKind.HeavyAttackHeavy], At(policy, 78, Reading(mask: 2, status: 0x0400, swing: true), Active).Cues);
        Assert.Null(At(policy, 95, Reading(mask: 2, status: 0x0400, swing: true), Active).Cues);

        var shield = Equipped(30750000);
        At(policy, 112, Reading(equipment: shield), Active);
        At(policy, 129, Reading(equipment: shield), Active);
        At(policy, 146, Reading(equipment: shield), Active);
        At(policy, 163, Reading(equipment: shield), Active);
        At(policy, 180, Reading(equipment: shield), Active);
        At(policy, 197, Reading(equipment: shield), Active);
        At(policy, 214, Reading(equipment: shield), Active);
        Assert.Null(At(policy, 231, Reading(mask: 2, status: 0x0400, equipment: shield, swing: true), Active).Cues);
    }

    [Fact]
    public void DirectArtEndsOnlyAfterReleaseAndContinuousCostFreeIdle()
    {
        var policy = new CompanionPolicy(Evidence.StaticCandidate);
        CompanionDecision Step(int ms, ulong mask, bool held, int cost, uint status, bool swing = false)
        {
            var row = Reading(mask: mask, status: status, equipment: Equipped(stance: HandStance.TwoHandedMain), swing: swing);
            var game = row.Values!;
            var a = game.ActionCandidates!;
            a = a with
            {
                Requests = a.Requests with
                {
                    Context = new(Evidence.StaticCandidate, 123, 0, null, null),
                    PrevHeldMaskHex = held ? "0x0000000000000008" : "0x0000000000000000"
                },
                SwordArts = new(Evidence.StaticCandidate, cost, false, null)
            };
            return At(policy, ms, row with { Values = game with { ActionCandidates = a } }, Active);
        }
        Step(0, 0, false, 0, 0);
        Assert.Contains(CueKind.SwordArtStart, Step(10, 8, true, 10, 0).Cues ?? []);
        for (int ms = 20; ms < 650; ms += 10)
        {
            var d = Step(ms, ms == 30 ? 1UL : 0, false, ms < 260 ? 10 : 0, ms == 440 ? 0x400U : 0, ms == 40);
            Assert.False(d.ResetEffects);
            Assert.Null(d.Cues);
        }
        Assert.True(Step(650, 0, false, 0, 0).ResetEffects);
        Assert.Null(Step(660, 0, false, 0, 0, true).Cues);
        Step(670, 1, false, 0, 0);
        Assert.Equal([CueKind.LightAttackHeavy], Step(680, 0, false, 0, 0, true).Cues);
    }

    [Fact]
    public void InsufficientFpKeepsOffhandShieldResistanceOnly()
    {
        foreach (var stance in new[] { HandStance.OneHanded, HandStance.TwoHandedMain })
        {
            var row = Reading(equipment: Equipped(stance: stance));
            var game = row.Values!;
            var a = game.ActionCandidates! with { SwordArts = new(Evidence.StaticCandidate, 10, true, null) };
            var d = At(new(Evidence.StaticCandidate), 0, row with { Values = game with { ActionCandidates = a } }, Active);
            Assert.Equal(stance == HandStance.OneHanded ? TriggerSetting.Resistance(4, 2) : TriggerSetting.Normal,
                d.Triggers.Left);
        }
    }

    [Fact]
    public void SwingSurvivesOneMissingReadWithoutInventingAnEdge()
    {
        var policy = new CompanionPolicy(Evidence.StaticCandidate);
        At(policy, 0, Reading(), Active);
        Assert.Null(At(policy, 10, Reading(mask: 1, status: 0x400), Active).Cues);
        Assert.Null(At(policy, 20, Reading(swing: null), Active).Cues);
        Assert.Equal([CueKind.LightAttackHeavy], At(policy, 30, Reading(swing: true), Active).Cues);
        At(policy, 40, Reading(mask: 2, swing: true), Active);
        At(policy, 50, Reading(swing: null), Active);
        Assert.Null(At(policy, 60, Reading(swing: true), Active).Cues);
        At(policy, 70, Reading(), Active);
        Assert.Equal([CueKind.HeavyAttackHeavy], At(policy, 80, Reading(swing: true), Active).Cues);
    }

    [Fact]
    public void SwingIsCancelledByInterruptionsAndExpiredEvidence()
    {
        foreach (var sample in new[] { Reading(mask: 1UL << 19), Reading(hp: 590),
            Reading(equipment: Equipped(mainSlot: 1)), Reading(equipment: Equipped(stance: HandStance.TwoHandedMain)) })
        {
            var policy = new CompanionPolicy(Evidence.StaticCandidate);
            At(policy, 0, Reading(), Active);
            At(policy, 10, Reading(mask: 1), Active);
            At(policy, 20, sample, Active);
            Assert.DoesNotContain(CueKind.LightAttackHeavy, At(policy, 30, Reading(swing: true), Active).Cues ?? []);
        }
        foreach (bool missing in new[] { true, false })
        {
            var policy = new CompanionPolicy(Evidence.StaticCandidate);
            At(policy, 0, Reading(), Active);
            At(policy, 10, Reading(mask: 1), Active);
            int end = missing ? 110 : 3010;
            for (int ms = 20; ms < end; ms += 10)
                At(policy, ms, Reading(swing: missing ? null : false), Active);
            Assert.Null(At(policy, end, Reading(swing: true), Active).Cues);
        }
    }

    [Fact]
    public void BareOrExpiredRequestsAndFirstStageRollDoNotActuate()
    {
        const ulong finalRollRequest = 1UL << 19;
        var policy = new CompanionPolicy(Evidence.StaticCandidate);
        At(policy, 10, Reading(), Active);
        Assert.Null(At(policy, 27, Reading(mask: 3 | finalRollRequest), Active).Cues);
        Assert.Null(At(policy, 44, Reading(), Active).Cues);
        Assert.Null(At(policy, 61, Reading(), Active).Cues);
        Assert.Null(At(policy, 78, Reading(stamina: 54, mask: 1UL << 5, status: 0x0400, swing: true), Active).Cues);
        Assert.Null(At(policy, 95, Reading(stamina: 54), Active).Cues);
        Assert.Equal([CueKind.RollCue], At(policy, 112, Reading(stamina: 54, mask: finalRollRequest), Active).Cues);
        Assert.Null(At(policy, 129, Reading(stamina: 54, mask: finalRollRequest), Active).Cues);
    }

    [Fact]
    public void ActualSchedulerNeedsFreshReleasedSamplesAndUnloadsImmediatelyWhenHeld()
    {
        var policy = new CompanionPolicy(Evidence.StaticCandidate);
        var frames = new CompanionFrames();
        var scheduler = new OutputScheduler(true);
        At(policy, 10, Reading(), Active);
        ProducerFrame Make(int ms, int stamina = 66, int? pressure = null)
        {
            var control = Active with { LeftInput = pressure, RightInput = pressure };
            return frames.Active(At(policy, ms, Reading(stamina: stamina), control), control, ms * Monotonic.Millisecond);
        }
        scheduler.Accept(Make(27));
        scheduler.Accept(Make(44));
        scheduler.Accept(Make(61));
        Assert.True(scheduler.Pending(61 * Monotonic.Millisecond).IsEmpty);

        scheduler.Accept(Make(78, pressure: 0));
        scheduler.Accept(Make(95, pressure: 2));
        Assert.True(scheduler.Pending(95 * Monotonic.Millisecond).IsEmpty);
        scheduler.Accept(Make(112, pressure: 1));
        var armed = scheduler.Pending(112 * Monotonic.Millisecond);
        Assert.Equal(TriggerMode.Resistance, armed.Right?.Mode);
        scheduler.MarkSent(armed, 112 * Monotonic.Millisecond, null);

        scheduler.Accept(Make(122, stamina: 0, pressure: 250));
        var relief = scheduler.Pending(122 * Monotonic.Millisecond);
        Assert.Equal(TriggerSetting.Normal, relief.Right);
        Assert.Equal(TriggerSetting.Normal, relief.Left);
    }

    private static CompanionDecision At(CompanionPolicy policy, int ms, SampleReading sample, ControlState control, int? now = null)
        => policy.Observe(sample, control, ms * Monotonic.Millisecond, (now ?? ms) * Monotonic.Millisecond);

    internal static SampleReading Reading(int hp = 600, int stamina = 66, ulong mask = 0, uint status = 0,
        int epoch = 0, EquipmentReading? equipment = null, Evidence evidence = Evidence.StaticCandidate, bool? swing = false)
    {
        var unknown = new ActionReading(Evidence.Unknown, null, null, null);
        var vitals = new VitalsReading(evidence, new(hp, 600, 600), new(90, 90, 90), new(stamina, 66, 66));
        var actions = new ActionsReading(new(evidence, $"0x{mask:x16}", status, null), unknown, unknown, unknown, unknown);
        ActionCandidatesReading? candidates = swing is null ? null : new(
            new(evidence, null, 1, null, null), new(evidence, 17, swing.Value ? "0x0000000000001000" : "0x0000000000000000", null),
            new(evidence, 0, -1, null), new(evidence, 1001, 3, null),
            new(new(evidence, false, null), new(evidence, false, null)), new(Evidence.Unknown, null, null));
        return new(new(vitals, equipment ?? Equipped(evidence: evidence), actions, candidates), [], TelemetryIssue.None, epoch, false);
    }

    private static EquipmentReading Equipped(int? main = 3750000, int? off = 30750000, HandStance? stance = HandStance.OneHanded,
        int mainSlot = 0, int offSlot = 0, Evidence evidence = Evidence.StaticCandidate) => new(evidence, main, off, stance, null,
            new(evidence, main.HasValue ? EquipmentState.Present : EquipmentState.Empty, null, mainSlot),
            new(evidence, off.HasValue ? EquipmentState.Present : EquipmentState.Empty, null, offSlot),
            new(evidence, stance.HasValue ? EquipmentState.Present : EquipmentState.Unknown, null, null),
            new(SyntheticRow(main), SyntheticRow(off)));

    private static WeaponClassReading SyntheticRow(int? id) => id switch
    {
        110000 => new(Evidence.StaticCandidate, EquipmentState.Present, id, 33, 10, "unarmed", null),
        3750000 => new(Evidence.StaticCandidate, EquipmentState.Present, id, 5, 10, "greatsword", null),
        30750000 => new(Evidence.StaticCandidate, EquipmentState.Present, id, 65, 12, "smallShield", null),
        _ => WeaponClassReading.Unknown(id, "weaponRowMissing")
    };
}
