using NightreignDualSense.Telemetry;

namespace NightreignDualSense.Companion;

internal sealed class Nightfarer
{
    private const long Ms = Monotonic.Millisecond;
    private const ulong Ultimate = 1UL << 59;
    private byte? hero, charges;
    private ulong? previousMask, previousFlags;
    private int? previousSelector;
    private float? previousGauge;
    private long skillUntil, ultimateUntil, debounce, nextSegment, skillEnd, ultimateEnd;
    private bool holdingSkill, holdingUlt;

    private readonly List<(long Due, CueKind Cue)> delayed = [];
    private long ultStart, lastBeat;
    private long? totemStart, missingUlt, missingMode;
    private bool mode, transformed, mixing;
    private int? previousFp;
    public bool Executor => hero == 8;
    public bool HasHero => hero.HasValue;
    public bool UltimateActive { get; private set; }
    public PulseRequest? Envelope { get; private set; }

    private static bool Stable(bool active, bool present, ref long? missing, long now)
    {
        if (present) missing = null;
        else missing ??= now;
        return present || active && now - missing <= 100 * Ms;
    }

    private void Later(CueKind cue, long now, int ms) => delayed.Add((now + ms * Ms, cue));

    private void Skill(byte id, int? sel, float? held, ulong edges, int fp, long now, List<CueKind> cues)
    {
        if (now >= skillEnd) return;
        switch (id)
        {
            case 2:
            case 5:
                if ((id == 5 && sel == 904541010 && (edges & 0x1000) != 0) || (holdingSkill && held == 0))
                {
                    cues.Add(id == 5 ? CueKind.CounterBurst : CueKind.WindBurst);
                    if (id == 2) Later(CueKind.WindTail, now, 135);
                    skillEnd = 0;
                }
                else if (held > 0)
                {
                    holdingSkill = true;
                    if (id == 5) Sustain(CueKind.CounterHold, now, cues);
                    else if (held >= .15f)
                        Sustain(held < .55f ? CueKind.WindHoldLow : held < 1.1f ? CueKind.WindHoldMid : CueKind.WindHoldHigh, now, cues);
                }
                break;
            case 7 when mixing:
                if (sel is >= 500000000 and < 600000000 && sel % 100 == 10 && (held == 0 || (edges & 0x4000) != 0))
                {
                    cues.Add(CueKind.MixBurst);
                    skillEnd = 0;
                }
                else if (held == 0 || sel is < 500000000 or >= 600000000) skillEnd = 0;
                else if (held > .2f) Sustain(CueKind.MixHold, now, cues);
                break;
            case 7:
                if (fp > previousFp)
                {
                    cues.Add(CueKind.Crystal);
                    skillEnd = 0;
                }
                else if (sel.HasValue && sel / 100000 != 9065) skillEnd = 0;
                break;
            case 9:
                if (sel is 908581010 or 908581020)
                {
                    cues.Add(sel == 908581010 ? CueKind.AnalyzeEnemy : CueKind.AnalyzeSelf);
                    skillEnd = 0;
                }
                else if (mode)
                {
                    skillEnd = now + 500 * Ms;
                    Sustain(CueKind.Scan, now, cues, 250);
                }
                else if (missingMode.HasValue && now - missingMode > 100 * Ms && sel is not (908581000 or 908581001))
                    skillEnd = 0;
                break;
        }
    }

    private void Totem(int? selector, long now, List<CueKind> cues)
    {
        if (selector == 904640000 && !totemStart.HasValue)
        {
            totemStart = now;
            ultimateEnd = now + 4000 * Ms;
        }
        if (totemStart is long anchor && now - anchor < 1000 * Ms) cues.Clear();
        if (totemStart is not long start || now < nextSegment) return;
        int elapsed = (int)((now - start) / Ms);
        if (elapsed < 1000 || elapsed >= 4000) return;
        bool roar = elapsed < 3000;
        // Round remaining time down so a fractional sample never extends past the boundary.
        int remaining = (int)(((roar ? 3000 : 4000) * Ms - (now - start)) / Ms);
        int ms = Math.Min(160, remaining);
        if (ms < 20) return;
        var cue = roar ? CueKind.TotemRoar : CueKind.TotemRise;
        Envelope = CueTuning.Pulse(cue, 0) with { DurationMs = Math.Clamp(ms, 20, PulseRequest.MaxDurationMs) };
        Sustain(cue, now, cues, ms);
    }

    private void Ritual(byte id, bool spent, ulong edges, long now, List<CueKind> cues)
    {
        if (spent || id == 6 && (edges & 0x1000) != 0 || id == 7 && (edges & 0x20000) != 0)
        {
            ultimateEnd = 0;
            cues.Add(id switch { 6 => CueKind.SoulBurst, 7 => CueKind.BloodBurst, _ => CueKind.Communion });
            if (id == 6) Later(CueKind.SoulEcho, now, 160);
            if (id == 9) Later(CueKind.SilverEcho, now, 170);
            if (id == 7)
            {
                Later(CueKind.BloodWave, now, 180);
                Later(CueKind.BloodEcho, now, 330);
            }
            return;
        }
        if (!UltimateActive) { ultimateEnd = 0; return; }
        if (now < nextSegment) return;
        var (cue, length, peak, heavy, light) = id switch
        {
            6 => (CueKind.Gather, 1400, 18, 48, 42),
            7 => (CueKind.Chant, 3000, 20, 56, 42),
            _ => (CueKind.Pages, 2500, 16, 42, 52)
        };
        double progress = (now - ultStart) / (double)(length * Ms);
        if (progress >= 1 && id != 9) return;
        int Ramp(int from, int to) => from + (int)Math.Round((to - from) * Math.Min(1, progress));
        var p = CueTuning.Pulse(cue, 0);
        Envelope = p with { Left = Ramp(p.Left, peak), Right = Ramp(p.Right, peak),
            Heavy = Ramp(p.Heavy, heavy), Light = Ramp(p.Light, light) };
        Sustain(cue, now, cues, id == 6 ? 110 : 160);
    }

    private void Beast(float? gauge, bool wasMode, long now, List<CueKind> cues)
    {
        if (!transformed && (mode || previousGauge > 300 && gauge is > 0 and <= 301))
        {
            transformed = true;
            cues.Add(CueKind.Transform);
            lastBeat = now;
        }
        if (mode)
        {
            ultimateEnd = Math.Max(ultimateEnd, now + 1000 * Ms);
            if (now - lastBeat >= (gauge < 100 ? 600 : 900) * Ms)
            {
                cues.Add(CueKind.Heartbeat);
                Later(CueKind.HeartbeatEcho, now, 140);
                lastBeat = now;
            }
        }
        else if (wasMode)
        {
            delayed.Clear();
            cues.Add(CueKind.GoldDust);
            ultimateEnd = 0;
        }
    }

    public bool ResetEffects { get; private set; }

    public void Observe(ActionCandidatesReading? a, ulong? mask, int? selector, ulong? flags,
        bool triangle, long now, ref TriggerPlan plan, List<CueKind> cues, int fp)
    {
        Envelope = null;
        ResetEffects = false;
        if (a?.Hero is not { Evidence: Evidence.StaticCandidate, Reason: null, HeroId: byte id and >= 1 and <= 10 }
            || a.Failures is { Count: > 0 })
        {
            if (hero.HasValue) Reset();
            hero = null;
            if (triangle || ResetEffects) plan = plan with { Left = default, Right = default };
            return;
        }
        if (hero != id)
        {
            if (hero.HasValue) Reset();
            hero = id;
        }

        var skill = a.Skill is { Evidence: Evidence.StaticCandidate, Reason: null } verified ? verified : null;
        bool ready = skill?.SkillReady == true;
        bool full = skill?.UltReady == true;
        if (ResetEffects)
            plan = plan with { Left = default, Right = default };
        else if (triangle)
        {
            // Scheduling rechecks physical release at dispatch, independently for each axis.
            plan = plan with
            {
                Left = ready && !plan.Left.IsNormal ? Left(id) : default,
                Right = full && !plan.Right.IsNormal ? Right(id) : default
            };
        }

        ulong rising = (mask & ~previousMask) ?? 0;
        ulong edges = flags & ~previousFlags ?? 0;
        bool activation = !UltimateActive && (edges & Ultimate) != 0;
        UltimateActive = Stable(UltimateActive, (flags.GetValueOrDefault() & Ultimate) != 0, ref missingUlt, now);
        bool wasMode = mode;
        ulong modeMask = id switch { 8 => 1UL << 52, 9 => 3UL << 60, 10 => 1UL << 62, _ => 0 };
        mode = Stable(mode, (flags.GetValueOrDefault() & modeMask) != 0, ref missingMode, now);
        previousMask = mask;
        if (flags.HasValue) previousFlags = flags;
        var request = a.Requests is { Evidence: Evidence.StaticCandidate, Reason: null, Gate158: 1 } ? a.Requests : null;
        if ((rising & 0x10000) != 0)
        {
            skillUntil = ready && now >= debounce ? now + 600 * Ms : 0;
            if (id is 2 or 5) holdingSkill = request?.HoldSkillSec > 0;
        }
        if ((rising & 0x20000) != 0)
            ultimateUntil = full ? now + 200 * Ms : 0;

        int family = 9005 + (id - 1) * 10;
        bool newSkill = selector / 100000 == family && previousSelector / 100000 != family;
        bool replay = id == 4 && skill?.ParamId == 50310 && Bit(skill.Flags30Hex, 1);
        bool mix = id == 7 && selector is >= 500000000 and < 600000000;
        bool confirm = id switch
        {
            7 => newSkill || mix && previousSelector != selector,
            8 => selector is 907571000 or 907571010 && selector != previousSelector,
            9 => selector == 908581000 && newSkill,
            10 => selector == 909599005 && selector != previousSelector,
            _ => skill?.SkillChargesCur < charges || newSkill || replay
        };
        if (now < skillUntil && skill != null && confirm)
        {
            skillUntil = 0;
            debounce = now + 250 * Ms;
            mixing = mix;
            if (!mix) cues.Add(id switch
            {
                1 => CueKind.Grapple, 2 => CueKind.Whirlwind, 3 => CueKind.Mark,
                4 => CueKind.Restage, 5 => CueKind.Retaliate, 6 => CueKind.Harp,
                7 => CueKind.Cocktail, 8 => selector == 907571000 ? CueKind.DrawBlade : CueKind.Sheathe,
                9 => CueKind.Lens, _ => CueKind.Trance
            });
            if (id == 1)
            {
                Later(CueKind.GrappleKick, now, 30);
                Later(CueKind.GrappleFollow, now, 135);
            }
            if (id == 6) Later(CueKind.Summon, now, 160);
            if (id == 8 && selector == 907571000) Later(CueKind.BladeRing, now, 35);
            skillEnd = id is 2 or 5 or 7 or 9 ? now + 5000 * Ms : 0;
            if (id != 3) nextSegment = id == 5 ? now + 110 * Ms : now;
            holdingSkill |= request?.HoldSkillSec > 0;
        }

        // Spend may be delayed, absent or continuous. Consume one request only on b59.
        if (activation && now < ultimateUntil)
        {
            ultimateUntil = skillUntil = skillEnd = 0;
            ultimateEnd = now + 6000 * Ms;
            holdingUlt = transformed = false;
            ultStart = now;
            if (id != 3) nextSegment = now;
            totemStart = null;
            delayed.Clear();
            if (id <= 4 || id == 10) cues.Add(id switch
            {
                1 => CueKind.Onslaught, 2 => CueKind.Wings, 3 => CueKind.SingleShot,
                4 => CueKind.Finale, _ => CueKind.Launch
            });
        }

        Skill(id, selector, request?.HoldSkillSec, edges, fp, now, cues);
        if (now < ultimateEnd)
        {
            // Guardian can remain airborne after the button is up. Wait for the landing phase.
            if (id == 2 && selector == 901610010)
            {
                cues.Add(CueKind.NightRelease);
                ultimateEnd = 0;
            }
            else if (id is 1 or 2 or 3 && request?.HoldUltSec is float heldUlt)
            {
                if (heldUlt > .2f || id == 2 && selector == 901610000)
                {
                    holdingUlt = true;
                    Sustain(CueKind.NightHold, now, cues);
                }
                else if (holdingUlt && id != 2)
                {
                    cues.Add(CueKind.NightRelease);
                    ultimateEnd = 0;
                }
            }
            bool spent = previousGauge > 0 && skill?.UltCurrent == 0;
            if (id == 5) Totem(selector, now, cues);
            if (id is 6 or 7 or 9) Ritual(id, spent, edges, now, cues);
            if (id == 8) Beast(skill?.UltCurrent, wasMode, now, cues);
            if (id == 10)
            {
                if (selector == 909690001 || wasMode && !mode)
                {
                    cues.Add(CueKind.Hammer);
                    ultimateEnd = 0;
                }
                else if (mode) Sustain(CueKind.Dash, now, cues, 90);
            }
            if (id == 4 && spent)
            {
                cues.Add(CueKind.NightTail);
                ultimateEnd = 0;
            }
        }
        while (delayed.Count > 0 && delayed[0].Due <= now)
        {
            cues.Add(delayed[0].Cue);
            delayed.RemoveAt(0);
        }
        previousFp = fp;
        if (selector.HasValue) previousSelector = selector;
        if (skill != null)
        {
            charges = skill.SkillChargesCur;
            previousGauge = skill.UltCurrent;
        }
    }

    private void Reset()
    {
        ResetEffects = true;
        delayed.Clear();
        previousFp = null;
        UltimateActive = transformed = mixing = mode = false;
        missingMode = missingUlt = totemStart = null;
        charges = null;
        previousGauge = null;
        previousSelector = null;
        previousMask = previousFlags = null;
        skillUntil = ultimateUntil = debounce = nextSegment = skillEnd = ultimateEnd = 0;
        holdingSkill = holdingUlt = false;
    }

    private void Sustain(CueKind kind, long now, List<CueKind> cues, int ms = 100)
    {
        if (now < nextSegment) return;
        cues.Add(kind);
        nextSegment = now + ms * Ms;
    }

    private static bool Bit(string? hex, byte bit) => hex is { Length: 4 } && hex.StartsWith("0x", StringComparison.Ordinal)
        && byte.TryParse(hex.AsSpan(2), System.Globalization.NumberStyles.HexNumber, null, out var value) && (value & bit) != 0;

    private static TriggerSetting Left(byte id) => id switch
    {
        1 => TriggerSetting.Weapon(2, 4, 6),
        2 => TriggerSetting.Bow(2, 8, 6, 2),
        3 => TriggerSetting.Resistance(2, 3),
        4 => TriggerSetting.Weapon(2, 3, 4),
        5 => TriggerSetting.Resistance(4, 5),
        6 => TriggerSetting.Resistance(2, 2),
        7 => TriggerSetting.Weapon(2, 5, 2),
        8 => TriggerSetting.Weapon(2, 4, 3),
        9 => TriggerSetting.Weapon(2, 4, 2),
        _ => TriggerSetting.Resistance(3, 4)
    };

    private static TriggerSetting Right(byte id) => id switch
    {
        1 => TriggerSetting.Weapon(3, 7, 4),
        2 => TriggerSetting.Resistance(4, 4),
        3 => TriggerSetting.Bow(3, 7, 5, 4),
        5 or 10 => TriggerSetting.Weapon(4, 7, 5),
        8 => TriggerSetting.Resistance(4, 5),
        _ => TriggerSetting.Resistance(3, 3)
    };
}
