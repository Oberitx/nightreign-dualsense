namespace NightreignDualSense.Companion;

internal sealed class CompanionFrames
{
    private long sequence;
    private long pulseId;

    public ProducerFrame Active(CompanionDecision decision, ControlState control, long sampledAt)
    {
        if (decision.State != DecisionState.Active || !control.Foreground || control.Gameplay != GameplayState.Active)
            throw new InvalidOperationException("An active frame requires a valid companion decision and control state.");
        var pulses = decision.Cues?.Select(cue =>
            cue is CueKind.TotemRoar or CueKind.TotemRise or CueKind.Gather or CueKind.Chant or CueKind.Pages
                && decision.Envelope is { } pulse ? pulse : CueTuning.Pulse(cue, 0, decision.Triggers.StaffCharge))
            .OrderByDescending(pulse => pulse.Priority).Take(ProducerFrame.MaxPulses)
            .Select(pulse => pulse with { Id = ++pulseId }).ToArray() ?? [];

        return new(++sequence, sampledAt, FrameKind.Active, decision.Triggers.Left, decision.Triggers.Right,
            control.LeftInput, control.RightInput, pulses.Length > 0 ? pulses[0] : null, pulses.Length > 1 ? pulses[1..] : null,
            control.InputStamp, decision.ResetEffects);
    }

    public ProducerFrame Release(long now) => new(++sequence, now, FrameKind.Release, default, default, null, null, null, ResetEffects: true);
    public ProducerFrame End(long now) => new(++sequence, now, FrameKind.Stop, default, default, null, null, null, ResetEffects: true);
}
