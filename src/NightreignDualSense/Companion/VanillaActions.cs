using NightreignDualSense.Telemetry;

namespace NightreignDualSense.Companion;

// One instance per uninterrupted effective loadout. Times are monotonic ticks.
internal sealed class VanillaActions
{
    private const long Ms = Monotonic.Millisecond;
    private bool? rightBolt, leftBolt;
    private int? remaining;
    private VitalsReading? previous;
    private ulong? lastPrimary;
    private long? bowRequest, draw, released;
    private long lastDrawPhase;
    private int drawSelector;
    private const int ChargeDelayMs = 220, MaxChargeMs = 4000;
    private enum Phase { Idle, Spell, ReleasePending, Stance, Art, Parry }
    private Phase phase;
    private long start, nextSegment, releaseAt, lastGood, nextCast, nextArt, nextParry;
    private int? initialSelector, family, magicId, lastSelector, lastCost;
    private ulong button;
    private bool seenHeld, charged, staff, legacy;
    private CueKind finish;
    public bool ResetEffects { get; private set; }
    private long? artIdleSince;
    private bool artReleased;
    public int? Selector { get; private set; }
    public ulong? ActionBits { get; private set; }
    public bool? SwingActive { get; private set; }
    public bool SwordArtActive => phase is Phase.Art or Phase.Stance or Phase.Parry;
    private long? redCost;
    private long? block, counterRequest, swing;
    private bool guarding, wasDepleted;
    public bool CounterWindow => block.HasValue;

    public bool Observe(GameReading game, Loadout gear, ref TriggerPlan plan, ulong? primary, long now, List<CueKind> cues)
    {
        var a = game.ActionCandidates;
        var vitals = game.Vitals;
        var request = a?.Requests is { Evidence: Evidence.StaticCandidate, Reason: null, Gate158: 1 }
            && a.Failures is not { Count: > 0 } ? a.Requests : null;
        // Empty context tables invalidate the context mask, but the parent still
        // double-reads the selector. Never treat a selector alone as an action.
        int? selector = request?.Context switch
        {
            { Evidence: Evidence.StaticCandidate, Reason: null } context => context.Selector,
            { Evidence: Evidence.Unknown, Reason: "requestContextMissing" } context => context.Selector,
            _ => null
        };
        string? flags = a?.ActionFlags is { Evidence: Evidence.StaticCandidate, Reason: null }
            && a.Failures is not { Count: > 0 } ? a.ActionFlags.Mask58Hex : null;
        ulong? edge = primary != lastPrimary && lastPrimary.HasValue ? primary : null;
        lastPrimary = primary;

        var bolts = a?.BoltLoading;
        bool single = gear.Stance == HandStance.OneHanded;
        bool off = gear.Stance == HandStance.TwoHandedOff;
        var right = Bolt(plan.Weapon, off ? bolts?.OffHand : bolts?.MainHand, ref rightBolt);
        var left = Bolt(single ? plan.Guard : WeaponClass.Unknown, bolts?.OffHand, ref leftBolt);
        if (plan.StaminaKnown && vitals.Stamina.Current > 0)
        {
            if (right == true) plan = plan with { Right = TriggerSetting.Resistance(6, 5) };
            if (left.HasValue) plan = plan with { Left = TriggerSetting.Resistance(6, left.Value ? 5 : 1) };
        }
        bool? Bolt(WeaponClass weapon, BoltHandReading? hand, ref bool? before)
        {
            bool? loaded = weapon == WeaponClass.Crossbow && bolts?.Failures is not { Count: > 0 }
                && hand is { Evidence: Evidence.StaticCandidate, Reason: null } ? hand.Loaded : null;
            if (before.HasValue && loaded.HasValue && before != loaded)
                cues.Add(loaded.Value ? CueKind.BoltLatch : CueKind.BoltRecoil);
            return before = loaded;
        }

        int? count = a?.Flask is { Evidence: Evidence.StaticCandidate, GoodsId: 1001, Remaining: >= 0,
            Reason: null, Failures: null or { Count: 0 } } flask ? flask.Remaining : null;
        if (count.HasValue && remaining - count == 1)
            cues.Add(CueKind.FlaskRestore);
        remaining = count;

        if (plan.Weapon == WeaponClass.Bow && !plan.Right.IsNormal)
            plan = plan with { Right = Bow(plan.Right, edge, selector, flags, now, cues) };
        else
            draw = bowRequest = released = null;
        ResetEffects = false;
        Selector = selector;
        ActionBits = Bits(flags);
        SwingActive = ActionBits is ulong bits ? (bits & 0x1000) != 0 : null;
        var arts = a?.SwordArts is { Evidence: Evidence.StaticCandidate, Reason: null } sa ? sa : null;
        bool depleted = arts?.InsufficientFp == true || vitals.Stamina.Current <= 0;
        if (depleted)
        {
            if (vitals.Stamina.Current <= 0 || !(single && plan.Guard == WeaponClass.Shield))
                plan = plan with { Left = default };
            ResetEffects = !wasDepleted;
        }
        wasDepleted = depleted;
        bool spent = previous is { Fp: var fp } && fp.EffectiveMax == vitals.Fp.EffectiveMax
            && fp.Current <= fp.EffectiveMax && vitals.Fp.Current >= 0 && fp.Current > vitals.Fp.Current;
        int damage = (previous?.Hp.Current ?? vitals.Hp.Current) - vitals.Hp.Current;
        bool cost = damage == 50 && now - redCost <= 35 * Ms && selector == 482045110;
        if (cost) redCost = null;
        if (depleted || damage > 0 && !cost || (primary.GetValueOrDefault() & 0xC00B0010UL) != 0)
            Stop();
        else
            Advance(plan, single, edge, game.Actions.RawRequests.RawStatus, request, selector, flags, a?.MagicState, arts, spent, now, cues);
        if (selector.HasValue) lastSelector = selector;
        if (arts?.FpCost != null) lastCost = arts.FpCost;
        if (staff && charged) plan = plan with { StaffCharge = true };
        Shield(plan.Guard == WeaponClass.Shield, flags, request?.Mask30Hex, selector, vitals, now, cues);
        previous = vitals;
        return cost;
    }

    private TriggerSetting Bow(TriggerSetting idle, ulong? edge, int? selector, string? flags, long now, List<CueKind> cues)
    {
        // The hardware owns the draw curve. Only a confirmed release changes the setting.
        if (now - released < 85 * Ms)
            return TriggerSetting.Normal;
        if (selector is null)
        {
            draw = bowRequest = released = null;
            return idle;
        }
        if (edge is 1 or 2)
        {
            bowRequest = now;
            drawSelector = edge == 2 ? 44032800 : 44032000;
            draw = released = null;
        }
        if (now - bowRequest > 600 * Ms)
            bowRequest = null;
        if (bowRequest.HasValue && selector == drawSelector)
        {
            lastDrawPhase = now;
            draw = bowRequest;
            bowRequest = null;
        }
        if (draw is long start)
        {
            if (now - start > 5000 * Ms)
                draw = null;
            else if (selector == 44032801 || flags == "0x0008000000000002")
            {
                draw = null;
            }
            else if (selector == 44032805 || selector == drawSelector &&
                flags is "0x0000400000004000" or "0x0000400000000000")
            {
                cues.Add(CueKind.BowRelease);
                released = now;
                draw = null;
            }
            // #4895 briefly changes selector for one sample during a confirmed draw.
            else if (selector == drawSelector)
                lastDrawPhase = now;
            else if (now - lastDrawPhase > 25 * Ms)
                draw = null;
        }
        return now - released < 85 * Ms ? TriggerSetting.Normal : idle;
    }

    private void Stop()
    {
        ResetEffects |= phase != Phase.Idle;
        phase = Phase.Idle;
        charged = false;
    }

    private static ulong? Bits(string? value) => value is { Length: 18 } &&
        ulong.TryParse(value.AsSpan(2), System.Globalization.NumberStyles.HexNumber, null, out var bits) ? bits : null;

    private void Advance(TriggerPlan plan, bool single, ulong? edge, uint? status, ExtendedRequestsReading? request,
        int? selector, string? flags, MagicStateReading? magic, SwordArtsReading? arts, bool spent,
        long now, List<CueKind> cues)
    {
        ulong? held = Bits(request?.PrevHeldMaskHex);
        ulong rising = edge.GetValueOrDefault();
        int? id = magic is { Evidence: Evidence.StaticCandidate, Reason: null, RequestedMagicId: > 0 }
            && magic.ActiveMagicId == magic.RequestedMagicId ? magic.RequestedMagicId : null;
        if (phase is Phase.Spell or Phase.ReleasePending && (rising & 15) != 0)
            Stop();

        if (phase == Phase.Idle && (rising & 15) != 0)
        {
            button = rising switch
            {
                0x200001 => 1, 0x800000002 => 2, 0x400004 => 4, 0x1000000008 => 8, _ => 0
            };
            var catalyst = button <= 2 ? plan.Weapon : single ? plan.Guard : WeaponClass.Unknown;
            legacy = magic == null && held == null && arts == null;
            if (button != 0 && catalyst is WeaponClass.Staff or WeaponClass.Seal && (legacy || id.HasValue) && now >= nextCast)
            {
                phase = Phase.Spell;
                staff = catalyst == WeaponClass.Staff;
                magicId = id;
            }
            else if (rising == 8 && arts?.FpCost >= 0 && !plan.Left.IsNormal && now >= nextArt
                && !(single && plan.Guard is WeaponClass.Staff or WeaponClass.Seal))
            {
                button = 8;
                if (single && plan.Guard == WeaponClass.Shield)
                    phase = Phase.Parry;
                else if (arts.FpCost == 0)
                    phase = Phase.Stance;
                else
                {
                    phase = Phase.Art;
                    artIdleSince = null;
                    artReleased = false;
                    nextArt = now + 200 * Ms;
                    finish = CueKind.SwordArtRelease;
                    cues.Add(CueKind.SwordArtStart);
                }
            }
            else return;
            start = lastGood = nextSegment = now;
            initialSelector = selector ?? lastSelector;
            family = null;
            seenHeld = charged = false;
        }
        if (phase == Phase.Idle) return;

        bool spell = phase is Phase.Spell or Phase.ReleasePending;
        long elapsed = now - start;
        bool valid = selector.HasValue && (legacy || held.HasValue &&
            (spell ? id.HasValue : arts?.FpCost != null));
        if (elapsed >= (spell ? MaxChargeMs : 5000) * Ms || !valid && now - lastGood >= 100 * Ms
            || phase == Phase.ReleasePending && now - releaseAt > 650 * Ms)
        {
            Stop();
            return;
        }
        if (valid) lastGood = now;
        bool down = (held.GetValueOrDefault() & button) != 0;
        bool up = (Bits(request?.ReleaseMaskHex).GetValueOrDefault() & button) != 0
            || seenHeld && held.HasValue && !down;
        seenHeld |= down;

        if (spell)
        {
            // Ignore locomotion selectors while a buffered cast is waiting for its own animation.
            // Old logs have no hold evidence. Allow the buffered selector to settle
            // during the pending window, but never synthesize a held pulse for them.
            if ((family == null || legacy && elapsed <= 600 * Ms) && selector > 0
                && selector != initialSelector && (legacy || selector == lastSelector))
                family = selector / 100;
            if (id.HasValue && magicId != id || family.HasValue && selector.HasValue && selector / 100 != family && !(legacy && elapsed <= 600 * Ms)
                || family == null && elapsed > 600 * Ms)
            {
                Stop();
                return;
            }
            if (spent)
            {
                if (family.HasValue && (selector == null || selector / 100 == family))
                {
                    bool strong = charged || elapsed >= (legacy ? 1400 : 900) * Ms;
                    cues.Add(staff ? strong ? CueKind.StaffCharged : CueKind.StaffCast
                        : strong ? CueKind.SealCharged : CueKind.SealCast);
                    if (staff && selector == 482045110) redCost = now;
                    nextCast = now + 120 * Ms;
                }
                Stop();
                return;
            }
            if (up && phase == Phase.Spell)
            {
                ResetEffects = true;
                releaseAt = now;
                phase = Phase.ReleasePending;
            }
            if (phase != Phase.Spell || !down || !family.HasValue || now < nextSegment || elapsed < ChargeDelayMs * Ms) return;
            float? seconds = button switch
            {
                1 => request?.HoldR1Sec, 2 => request?.HoldR2Sec, 4 => request?.HoldL1Sec, _ => request?.HoldL2Sec
            };
            double duration = seconds * 1000 ?? (float)elapsed / Ms;
            if (duration >= MaxChargeMs)
            {
                Stop();
                return;
            }
            charged = true;
            cues.Add(duration < 750 ? CueKind.SpellChargeLow : duration < 1350 ? CueKind.SpellChargeMid : CueKind.SpellChargeHigh);
            nextSegment = now + 85 * Ms;
            return;
        }

        if (phase == Phase.Parry)
        {
            if (down && (Bits(flags).GetValueOrDefault() & 0x40) != 0 && now >= nextParry)
            {
                cues.Add(CueKind.ShieldParrySwing);
                nextParry = now + 220 * Ms;
                Stop();
            }
            else if (up) Stop();
            return;
        }
        if (phase == Phase.Stance)
        {
            if (down && rising is 1 or 2 && lastCost == 0 && arts?.FpCost > 0)
            {
                ResetEffects = true;
                phase = Phase.Art;
                finish = rising == 1 ? CueKind.SwordArtReleaseLight : CueKind.SwordArtReleaseHeavy;
                cues.Add(rising == 1 ? CueKind.SwordArtStartLight : CueKind.SwordArtStartHeavy);
            }
            else if (up) Stop();
            else if (down && arts?.FpCost == 0 && selector > 0 && selector != initialSelector
                && elapsed >= 250 * Ms && now >= nextSegment)
            {
                cues.Add(CueKind.SwordArtStanceHold);
                nextSegment = now + 85 * Ms;
            }
        }
        if (phase == Phase.Art && spent)
        {
            cues.Add(finish);
            Stop();
        }
        else if (phase == Phase.Art && finish == CueKind.SwordArtRelease)
        {
            // Only direct arts can end on idle. A stance follow-up may outlive L2.
            artReleased |= up;
            if (!valid || !artReleased || down || arts?.FpCost != 0 || status is null || (status & 0x400) != 0)
                artIdleSince = null;
            else
            {
                artIdleSince ??= now;
                if (now - artIdleSince >= 200 * Ms) Stop();
            }
        }
    }

    private void Shield(bool shield, string? flags, string? request, int? selector,
        VitalsReading current, long now, List<CueKind> cues)
    {
        // The parry series also carries bit 0x20, but has 0x40 set.
        bool guard = flags is "0x0000000000000020" or "0x0000080000000020";
        if (!shield || previous is null || previous.Hp.Current > current.Hp.Current
            || previous.Hp.EffectiveMax != current.Hp.EffectiveMax || flags is null)
        {
            guarding = false;
            block = counterRequest = swing = null;
            return;
        }
        if (now - block > 1400 * Ms)
            block = counterRequest = swing = null;
        if ((guard || guarding && flags == "0x0000000000004020")
            && CompanionPolicy.ValidStamina(previous.Stamina) && CompanionPolicy.ValidStamina(current.Stamina)
            && previous.Stamina.EffectiveMax == current.Stamina.EffectiveMax
            && previous.Stamina.Current > current.Stamina.Current)
        {
            cues.Add(CueKind.ShieldBlock);
            block = now;
            counterRequest = swing = null;
        }
        guarding = guard;
        if (now - block <= 450 * Ms && request == "0x0000000000000002")
            counterRequest = now;
        if (now - counterRequest <= 400 * Ms && selector == 270030700)
            swing ??= now;
        if (now - swing <= 900 * Ms && selector == 270030700 &&
            flags is "0x0000000000004100" or "0x0000000000005100" or "0x0000000000005000")
        {
            cues.Add(CueKind.GuardCounter);
            block = counterRequest = swing = null;
        }
    }
}
