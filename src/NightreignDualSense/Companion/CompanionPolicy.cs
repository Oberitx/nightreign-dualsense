using NightreignDualSense.Telemetry;

namespace NightreignDualSense.Companion;

internal enum GameplayState { Unknown, Active, Menu, Paused }
internal enum DecisionState { GameplayUnknown, Menu, Paused, FocusLost, TelemetryGap, Stale, VitalsUnknown, PlayerDead, Baseline, Active }
internal readonly record struct ControlState(GameplayState Gameplay, bool Foreground, int? LeftInput = null,
    int? RightInput = null, TriggerInputStamp? InputStamp = null, bool Triangle = false);
internal readonly record struct CompanionDecision(DecisionState State, TriggerPlan Triggers = default, CueKind[]? Cues = null,
    bool RequestsKnown = false, bool ResetEffects = false, PulseRequest? Envelope = null);

internal sealed class CompanionPolicy(Evidence evidence, bool requireRelease = false)
{
    private long? releasedSince;
    private TriggerInputStamp? previousInput;
    private bool armed;
    private Loadout? previousGear;
    private long? lastObservation;
    private long? lastEligible;
    private int epoch;
    private readonly CueDetector cues = new(evidence);

    public CompanionDecision Observe(SampleReading sample, ControlState control, long sampledAt, long now)
    {
        if (sampledAt < 0 || sampledAt > now || now - sampledAt >= Lease.MaxFrameAge || sampledAt <= lastObservation)
            return Suppress(DecisionState.Stale);
        lastObservation = sampledAt;
        if (sample is not { Issue: TelemetryIssue.None, Terminal: false, Values: GameReading game })
            return Suppress(DecisionState.TelemetryGap);
        if (!control.Foreground)
            return Suppress(DecisionState.FocusLost);
        if (control.Gameplay != GameplayState.Active)
            return Suppress(control.Gameplay switch
            {
                GameplayState.Menu => DecisionState.Menu,
                GameplayState.Paused => DecisionState.Paused,
                _ => DecisionState.GameplayUnknown
            });
        if (game.Vitals.Evidence != evidence || !ValidHealth(game.Vitals.Hp))
            return Suppress(DecisionState.VitalsUnknown);
        if (game.Vitals.Hp.Current == 0)
            return Suppress(DecisionState.PlayerDead);

        bool contiguous = lastEligible is long previous && sampledAt - previous < Lease.MaxFrameAge && epoch == sample.Epoch;
        lastEligible = sampledAt;
        epoch = sample.Epoch;
        var loadout = Loadout.Read(game.Equipment, evidence);
        var triggers = loadout.Plan(evidence, game.Vitals.Stamina, game.Equipment.WeaponClasses);
        if (!contiguous)
            ResetEpisode();
        bool changed = previousGear.HasValue && (previousGear != loadout || cues.WeaponChanged(game.Equipment));
        if (requireRelease && (loadout.Stance is null || changed && !cues.ExecutorStance(game) &&
            (control.LeftInput > TriggerScheduler.ReleasedMax || control.RightInput > TriggerScheduler.ReleasedMax)))
            ResetEpisode();
        bool ready = !requireRelease || InputReady(control, sampledAt, now);
        if (!ready || loadout.Stance is null)
        {
            previousGear = null;
            cues.Reset();
            return new(contiguous ? DecisionState.Active : DecisionState.Baseline,
                triggers with { Left = default, Right = default }, ResetEffects: true);
        }
        previousGear = loadout;
        var detected = cues.Observe(game, loadout, ref triggers, sampledAt, contiguous, control.Triangle, out bool requestsKnown);
        if (changed)
            triggers = triggers with { Left = default, Right = default };
        return new(contiguous ? DecisionState.Active : DecisionState.Baseline, triggers, detected, requestsKnown,
            changed || !contiguous || cues.ResetEffects, cues.Envelope);
    }

    private CompanionDecision Suppress(DecisionState state)
    {
        lastEligible = null;
        ResetEpisode();
        return new(state, ResetEffects: true);
    }

    private void ResetEpisode()
    {
        cues.Reset();
        previousGear = null;
        previousInput = null;
        releasedSince = null;
        armed = false;
    }

    // A normal press after arming is gameplay. The output scheduler still vetoes
    // every increase until that individual axis is freshly released again.
    private bool InputReady(ControlState control, long sampledAt, long now)
    {
        if (control.LeftInput is not (>= 0 and <= 255) || control.RightInput is not (>= 0 and <= 255)
            || control.InputStamp is { } input && (input.ValidUntil <= now || input.ObservedAt > now))
        {
            ResetEpisode();
            return false;
        }
        if (previousInput is { } prior && (control.InputStamp is not { } next || !armed && prior.Generation != next.Generation
            || next.ObservedAt < prior.ObservedAt || next.ObservedAt >= prior.ValidUntil))
            ResetEpisode();
        previousInput = control.InputStamp;
        if (armed)
            return true;
        if (control.LeftInput > TriggerScheduler.ReleasedMax || control.RightInput > TriggerScheduler.ReleasedMax)
        {
            releasedSince = null;
            return false;
        }
        long observed = control.InputStamp?.ObservedAt ?? sampledAt;
        releasedSince ??= observed;
        return armed = observed - releasedSince >= TriggerScheduler.ReleaseDebounce;
    }

    private static bool ValidHealth(ResourceReading hp) => hp.EffectiveMax is >= 1 and <= 524287
        && hp.Current >= 0 && hp.Current <= hp.EffectiveMax;

    internal static bool ValidStamina(ResourceReading stamina) => stamina.EffectiveMax is >= 1 and <= 0x100000
        && stamina.Current >= -100 && stamina.Current <= stamina.EffectiveMax;
}
