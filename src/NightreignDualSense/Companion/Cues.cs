using System.Globalization;
using NightreignDualSense.Telemetry;

namespace NightreignDualSense.Companion;

internal enum CueKind { DamageLight, DamageMedium, DamageHeavy, Exhausted, ExhaustedEcho, Equipment,
    LightAttackVeryLight, LightAttackLight, LightAttackMedium, LightAttackHeavy, LightAttackColossal,
    HeavyAttackVeryLight, HeavyAttackLight, HeavyAttackMedium, HeavyAttackHeavy, HeavyAttackColossal,
    SpellChargeLow, SpellChargeMid, SpellChargeHigh, SwordArtStanceHold,
    SwordArtStart, SwordArtStartLight, SwordArtStartHeavy, SwordArtRelease, SwordArtReleaseLight, SwordArtReleaseHeavy,
    ShieldParrySwing, RollCue,
    BoltLatch, BoltRecoil, BowRelease, SealCast, SealCharged, StaffCast, StaffCharged, FlaskRestore, ShieldBlock, GuardCounter }

internal static class CueTuning
{
    // Bluetooth amplitudes are percentages. USB and inactive Bluetooth use the two motor levels.
    public static PulseRequest Pulse(CueKind cue, long id, bool staff = false) => cue switch
    {
        CueKind.DamageLight => new(id, PulsePriority.Impact, 17, 17, 95, 37, 33, 34),
        CueKind.DamageMedium => new(id, PulsePriority.Impact, 23, 23, 80, 59, 39, 49),
        CueKind.DamageHeavy => new(id, PulsePriority.Impact, 30, 30, 62, 81, 45, 78),
        CueKind.Exhausted => new(id, PulsePriority.Impact, 23, 17, 76, 58, 32, 34),
        CueKind.ExhaustedEcho => new(id, PulsePriority.Impact, 15, 22, 92, 37, 48, 31),
        CueKind.Equipment => new(id, PulsePriority.Background, 9, 10, 205, 14, 32, 22),
        CueKind.LightAttackVeryLight => new(id, PulsePriority.Action, 6, 12, 185, 11, 28, 22),
        CueKind.LightAttackLight => new(id, PulsePriority.Action, 8, 16, 155, 18, 42, 29),
        CueKind.LightAttackMedium => new(id, PulsePriority.Action, 11, 19, 122, 30, 44, 36),
        CueKind.LightAttackHeavy => new(id, PulsePriority.Action, 15, 22, 86, 48, 36, 46),
        CueKind.LightAttackColossal => new(id, PulsePriority.Action, 28, 32, 64, 96, 42, 96),
        CueKind.HeavyAttackVeryLight => new(id, PulsePriority.Action, 12, 18, 105, 34, 26, 44),
        CueKind.HeavyAttackLight => new(id, PulsePriority.Action, 15, 22, 82, 50, 30, 56),
        CueKind.HeavyAttackMedium => new(id, PulsePriority.Action, 18, 25, 67, 65, 32, 69),
        CueKind.HeavyAttackHeavy => new(id, PulsePriority.Action, 22, 29, 58, 82, 38, 86),
        CueKind.HeavyAttackColossal => new(id, PulsePriority.Action, 38, 42, 42, 136, 56, 128),
        CueKind.SpellChargeLow => new(id, PulsePriority.Background, staff ? 8 : 6, staff ? 6 : 9, staff ? 162 : 118, 16, 22, 85),
        CueKind.SpellChargeMid => new(id, PulsePriority.Background, staff ? 13 : 10, staff ? 9 : 14, staff ? 142 : 104, 26, 36, 85),
        CueKind.SpellChargeHigh => new(id, PulsePriority.Background, staff ? 18 : 14, staff ? 12 : 20, staff ? 126 : 90, 38, 48, 85),
        CueKind.SwordArtStanceHold => new(id, PulsePriority.Background, 7, 10, 132, 18, 22, 85),
        CueKind.SwordArtStart => new(id, PulsePriority.Action, 14, 16, 108, 36, 28, 60),
        CueKind.SwordArtStartLight => new(id, PulsePriority.Action, 14, 18, 120, 36, 28, 60),
        CueKind.SwordArtStartHeavy => new(id, PulsePriority.Action, 18, 22, 92, 46, 38, 60),
        CueKind.SwordArtRelease => new(id, PulsePriority.Impact, 32, 36, 58, 118, 86, 110),
        CueKind.SwordArtReleaseLight => new(id, PulsePriority.Impact, 28, 34, 76, 105, 92, 105),
        CueKind.SwordArtReleaseHeavy => new(id, PulsePriority.Impact, 38, 42, 48, 142, 118, 130),
        CueKind.ShieldParrySwing => new(id, PulsePriority.Action, 16, 12, 172, 32, 56, 45),
        CueKind.RollCue => new(id, PulsePriority.Action, 13, 12, 115, 33, 24, 35),
        CueKind.BoltLatch => new(id, PulsePriority.Action, 13, 10, 246, 9, 48, 19),
        CueKind.BoltRecoil => new(id, PulsePriority.Action, 27, 24, 104, 78, 62, 42),
        CueKind.BowRelease => new(id, PulsePriority.Action, 9, 24, 154, 23, 68, 48),
        CueKind.SealCast => new(id, PulsePriority.Action, 11, 19, 136, 32, 45, 45),
        CueKind.SealCharged => new(id, PulsePriority.Action, 20, 29, 82, 71, 40, 94),
        CueKind.StaffCast => new(id, PulsePriority.Action, 20, 9, 186, 19, 58, 37),
        CueKind.StaffCharged => new(id, PulsePriority.Action, 26, 16, 113, 55, 53, 78),
        CueKind.FlaskRestore => new(id, PulsePriority.Action, 13, 13, 74, 36, 12, 132),
        CueKind.ShieldBlock => new(id, PulsePriority.Impact, 32, 17, 178, 80, 89, 53),
        CueKind.GuardCounter => new(id, PulsePriority.Impact, 24, 34, 52, 102, 57, 108),
        _ => throw new ArgumentOutOfRangeException(nameof(cue))
    };
}

internal sealed class CueDetector(Evidence evidence)
{
    public bool ResetEffects => vanilla.ResetEffects;
    private VanillaActions vanilla = new();
    private const long Corroboration = 50 * Monotonic.Millisecond;
    private const long DamageWindow = 45 * Monotonic.Millisecond;
    private const long EchoDelay = 65 * Monotonic.Millisecond;
    private (CueKind Cue, bool Heavy, bool OffHand, long At)? pendingMelee;
    private bool? lastSwing;
    private long lastFlagsAt, nextLight, nextHeavy;
    private readonly RequestCue roll = new(150);
    private ResourceReading? lastHp;
    private ResourceReading? lastStamina;
    private ulong? lastMask;
    private long? staminaLoss;
    private (HandStance? Stance, SelectedHand? Hand)? lastAttackHand;
    private Loadout? precedingGear;
    private Loadout? stableGear;
    private long nextEquipment;
    private long nextExhausted;
    private long? echoDue;
    private long? damageDue;
    private int damagePoints;

    public void Reset()
    {
        vanilla = new();
        lastHp = null;
        lastStamina = null;
        lastMask = null;
        lastAttackHand = null;
        pendingMelee = null;
        lastSwing = null;
        lastFlagsAt = nextLight = nextHeavy = 0;
        staminaLoss = null;
        precedingGear = null;
        stableGear = null;
        nextEquipment = 0;
        nextExhausted = 0;
        echoDue = null;
        damageDue = null;
        damagePoints = 0;
        roll.Reset();
    }

    public CueKind[]? Observe(GameReading game, Loadout gear, ref TriggerPlan triggers, long now, bool contiguous,
        out bool requestsKnown)
    {
        var request = game.Actions.RawRequests;
        ulong? mask = Mask(request);
        requestsKnown = mask.HasValue;
        var stamina = triggers.StaminaKnown ? game.Vitals.Stamina : null;
        var hand = (gear.Stance, gear.AttackHand);
        var cues = new List<CueKind>(4);
        if (contiguous && (gear != precedingGear || !gear.Comparable))
        {
            var stable = stableGear;
            var cooldown = nextEquipment;
            Reset();
            stableGear = stable;
            nextEquipment = cooldown;
        }
        bool blocked = vanilla.SwordArtActive || vanilla.CounterWindow;
        bool selfCost = evidence == Evidence.StaticCandidate && gear.Comparable &&
            vanilla.Observe(game, gear, ref triggers, mask, now, cues);
        bool swingEdge = ObserveSwing(now);
        if (contiguous)
        {
            if (!selfCost)
                ObserveDamage(game.Vitals.Hp, now, cues);
            ObserveStamina(stamina, now, cues);
            ObserveEquipment(gear, now, cues);
            bool sameHand = hand == lastAttackHand;
            ObserveRequests(mask, stamina, triggers, gear.Stance, game.Equipment.WeaponClasses, sameHand && !blocked &&
                lastHp?.Current <= game.Vitals.Hp.Current, swingEdge, now, cues);
        }
        lastHp = game.Vitals.Hp;
        lastStamina = stamina;
        lastMask = mask;
        lastAttackHand = hand;
        precedingGear = gear.Comparable ? gear : null;
        return cues.Count != 0 ? [.. cues] : null;
    }

    private void ObserveDamage(ResourceReading hp, long now, List<CueKind> cues)
    {
        if (lastHp is not { } previous || previous.EffectiveMax != hp.EffectiveMax)
        {
            damageDue = null;
            damagePoints = 0;
            return;
        }
        if (now >= damageDue)
        {
            long basisPoints = damagePoints * 10_000L / hp.EffectiveMax;
            if (basisPoints >= 100)
                cues.Add(basisPoints >= 1200 ? CueKind.DamageHeavy : basisPoints >= 500 ? CueKind.DamageMedium : CueKind.DamageLight);
            damageDue = null;
            damagePoints = 0;
        }
        if (previous.Current > hp.Current)
        {
            damageDue ??= now + DamageWindow;
            damagePoints = Math.Min(hp.EffectiveMax, damagePoints + previous.Current - hp.Current);
        }
    }

    private void ObserveStamina(ResourceReading? stamina, long now, List<CueKind> cues)
    {
        if (lastStamina is not { } previous || stamina is null || previous.EffectiveMax != stamina.EffectiveMax)
        {
            staminaLoss = null;
            echoDue = null;
            return;
        }
        if (now >= echoDue)
        {
            if (now - echoDue <= Corroboration)
                cues.Add(CueKind.ExhaustedEcho);
            echoDue = null;
        }
        if (previous.Current <= 0)
            return;
        if (previous.Current - stamina.Current >= 6)
            staminaLoss = now;
        if (stamina.Current <= 0 && now >= nextExhausted)
        {
            cues.Add(CueKind.Exhausted);
            echoDue = now + EchoDelay;
            nextExhausted = now + 500 * Monotonic.Millisecond;
        }
    }

    private void ObserveEquipment(Loadout gear, long now, List<CueKind> cues)
    {
        if (!gear.Comparable)
            stableGear = null;
        else if (gear == precedingGear && gear != stableGear)
        {
            if (stableGear.HasValue && now >= nextEquipment)
            {
                cues.Add(CueKind.Equipment);
                nextEquipment = now + 85 * Monotonic.Millisecond;
            }
            stableGear = gear;
        }
    }

    private static CueKind AttackCue(WeaponClass weapon, bool heavy) => (weapon, heavy) switch
    {
        (WeaponClass.Colossal, true) => CueKind.HeavyAttackColossal,
        (WeaponClass.Colossal, false) => CueKind.LightAttackColossal,
        (WeaponClass.Heavy, true) => CueKind.HeavyAttackHeavy,
        (WeaponClass.Heavy, false) => CueKind.LightAttackHeavy,
        (WeaponClass.Medium, true) => CueKind.HeavyAttackMedium,
        (WeaponClass.Medium, false) => CueKind.LightAttackMedium,
        (WeaponClass.Light, true) => CueKind.HeavyAttackLight,
        (WeaponClass.Light, false) => CueKind.LightAttackLight,
        (_, true) => CueKind.HeavyAttackVeryLight,
        (_, false) => CueKind.LightAttackVeryLight
    };

    private bool ObserveSwing(long now)
    {
        // A missing double-read is neither a falling edge nor a new baseline.
        if (now - lastFlagsAt >= 100 * Monotonic.Millisecond)
        {
            lastSwing = null;
            pendingMelee = null;
        }
        if (vanilla.SwingActive is not bool active) return false;
        bool rising = active && lastSwing == false;
        lastSwing = active;
        lastFlagsAt = now;
        return rising;
    }

    private static bool Melee(WeaponClass kind) => kind is WeaponClass.Unarmed or WeaponClass.VeryLight
        or WeaponClass.Light or WeaponClass.Medium or WeaponClass.Heavy or WeaponClass.Colossal;

    // Plan validates both rows against the selected IDs and wepType. Equal pulse tiers alone
    // do not imply a paired moveset. Add verified cross-category exceptions here.
    private static bool Paired(TriggerPlan plan, WeaponClassesReading? classes) =>
        Melee(plan.Weapon) && plan.Weapon != WeaponClass.Unarmed && plan.Guard != WeaponClass.Unarmed &&
        classes?.MainHand?.Category is string category && category != "torch" && category == classes.OffHand?.Category;

    private void ObserveRequests(ulong? mask, ResourceReading? stamina, TriggerPlan plan,
        HandStance? stance, WeaponClassesReading? classes, bool allowed,
        bool swingEdge, long now, List<CueKind> cues)
    {
        if (!mask.HasValue || !lastMask.HasValue)
        {
            pendingMelee = null;
            roll.Reset();
            staminaLoss = null;
            return;
        }

        ulong rising = mask.Value & ~lastMask.Value;
        var weapon = plan.Weapon;
        bool melee = Melee(weapon);
        bool left = stance == HandStance.OneHanded && Melee(plan.Guard);
        // Older recordings lack valid class anchors. Keep their light-only fallback behind b12.
        bool unknown = weapon == WeaponClass.Unknown;
        if (!allowed || vanilla.SwordArtActive || vanilla.CounterWindow ||
            (mask.Value & 0xC0480010UL) != 0 || lastSwing is null)
            pendingMelee = null;
        else
        {
            if (pendingMelee is { } old && (now - old.At >= 3000 * Monotonic.Millisecond ||
                (old.OffHand ? !left : !(melee || unknown))))
                pendingMelee = null;
            // Only plain requests. Snapshot the selected hand's pulse until the first b12 edge.
            if (stamina is { Current: > 0 } && rising != 0)
            {
                if (mask.Value == 4 && left)
                {
                    bool paired = Paired(plan, classes);
                    pendingMelee = (AttackCue(plan.Guard, paired), paired, true, now);
                }
                else if (mask.Value == 1 && (melee || unknown) || mask.Value == 2 && melee)
                    pendingMelee = (AttackCue(weapon, mask.Value == 2), mask.Value == 2, false, now);
            }
            if (swingEdge && pendingMelee is { } attack)
            {
                pendingMelee = null;
                ref long next = ref (attack.Heavy ? ref nextHeavy : ref nextLight);
                if (now >= next)
                {
                    cues.Add(attack.Cue);
                    next = now + (attack.Heavy ? 140 : 110) * Monotonic.Millisecond;
                }
            }
        }
        if (roll.Check((rising & (1UL << 19)) != 0, stamina is not null, staminaLoss, now))
        {
            cues.Add(CueKind.RollCue);
            staminaLoss = null;
        }
    }

    private ulong? Mask(RequestReading request) => request.Evidence == evidence && request.Reason is null && request.RawStatus.HasValue
        && request.PrimaryMaskHex is { Length: 18 } value && value.StartsWith("0x", StringComparison.Ordinal)
        && ulong.TryParse(value.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out ulong mask) ? mask : null;

    private sealed class RequestCue(int cooldownMs)
    {
        private long? pending;
        private long next;

        public bool Check(bool rising, bool eligible, long? corroboratedAt, long now, long window = Corroboration)
        {
            if (!eligible || now - pending > window)
                pending = null;
            if (!eligible)
                return false;
            if (rising && now >= next)
                pending = now;
            if (pending is not long edge || corroboratedAt is not long confirmation || confirmation - edge > window || edge - confirmation > Corroboration)
                return false;
            pending = null;
            next = now + cooldownMs * Monotonic.Millisecond;
            return true;
        }

        public void Reset()
        {
            pending = null;
            next = 0;
        }
    }
}
