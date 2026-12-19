using System.Diagnostics;
using System.Text.Json.Serialization;

namespace NightreignDualSense;

internal static class Monotonic
{
    public const long Millisecond = TimeSpan.TicksPerMillisecond;
    public static long Now => Stopwatch.GetElapsedTime(0).Ticks;
}

internal enum FrameKind { Active = 1, Menu = 2, Stop = 3, Release = 4 }
internal enum PulsePriority { Background = 1, Action = 2, Impact = 3 }

internal readonly record struct PulseRequest(long Id, PulsePriority Priority, int Left, int Right, int Hertz,
    int Heavy, int Light, int DurationMs)
{
    public const int MaxDurationMs = 200;
    internal bool IsValid => Id > 0 && Priority is >= PulsePriority.Background and <= PulsePriority.Impact;

    public Instruction For(int device, PulseRoute route) => route == PulseRoute.Pcm
        ? Protocol.Pcm(device, Left, Right, Hertz, Math.Clamp(DurationMs, 5, MaxDurationMs))
        : Protocol.Rumble(device, Heavy, Light, Math.Clamp(DurationMs, 10, MaxDurationMs));
}

internal readonly record struct TriggerInputStamp(long Generation, long ObservedAt, long ValidUntil);

internal readonly record struct ProducerFrame(long Sequence, long Timestamp, FrameKind Kind, TriggerSetting Left,
    TriggerSetting Right, int? LeftInput, int? RightInput, PulseRequest? Pulse,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] PulseRequest[]? AdditionalPulses = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] TriggerInputStamp? InputStamp = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool ResetEffects = false)
{
    internal const int MaxPulses = 4;
    internal bool IsValid =>
        Kind is FrameKind.Active or FrameKind.Menu or FrameKind.Stop or FrameKind.Release && Left.IsValid && Right.IsValid
        && (LeftInput is null or >= 0 and <= 255) && (RightInput is null or >= 0 and <= 255)
        && (InputStamp is not TriggerInputStamp stamp || Kind == FrameKind.Active && LeftInput.HasValue && RightInput.HasValue
            && stamp.Generation > 0 && stamp.ObservedAt >= 0 && stamp.ObservedAt < stamp.ValidUntil
            && Timestamp < stamp.ValidUntil && stamp.ValidUntil - Timestamp <= Lease.MaxFrameAge)
        && (Pulse is null || (Kind == FrameKind.Active && Pulse.Value.IsValid))
        && (AdditionalPulses is null || Kind == FrameKind.Active && AdditionalPulses.Length < MaxPulses
            && AdditionalPulses.All(pulse => pulse.IsValid));
}

internal sealed class Lease(long started, bool companion = false)
{
    public const long Duration = 250 * Monotonic.Millisecond;
    public const long CompanionDuration = 135 * Monotonic.Millisecond;
    public const long MaxFrameAge = 100 * Monotonic.Millisecond;
    private long lastSequence;
    private long? lastCompanionFrame;
    private bool suspended;

    public long? LastHeartbeat { get; private set; }
    public long Deadline => suspended ? long.MaxValue : LastHeartbeat is long last
        ? last + (companion ? CompanionDuration : Duration) : started + 1_500 * Monotonic.Millisecond;
    public bool Expired(long now) => now >= Deadline;

    public bool Accept(ProducerFrame frame, long now)
    {
        if (Expired(now) || !frame.IsValid || frame.Sequence <= lastSequence
            || frame.Timestamp < now - MaxFrameAge || frame.Timestamp > now || frame.Timestamp < LastHeartbeat
            || frame.InputStamp is TriggerInputStamp stamp && stamp.ObservedAt > now
            || (companion ? frame.Kind == FrameKind.Menu || frame.Timestamp <= lastCompanionFrame : frame.Kind == FrameKind.Release))
            return false;

        lastSequence = frame.Sequence;
        if (companion)
        {
            lastCompanionFrame = frame.Timestamp;
            if (frame.Kind == FrameKind.Release)
                suspended = true;
            else if (frame.Kind == FrameKind.Active)
                suspended = false;
        }
        if (frame.Kind is FrameKind.Active or FrameKind.Menu)
            LastHeartbeat = frame.Timestamp;
        return true;
    }
}

internal readonly record struct OutputBatch(bool MenuRelease, TriggerSetting? Left, TriggerSetting? Right,
    ScheduledPulse? Pulse, long FreshUntil)
{
    internal bool IsEmpty => !MenuRelease && Left is null && Right is null && Pulse is null;

    public Instruction[] Instructions(int index, PulseRoute? route, out Instruction? emittedPulse)
    {
        var instructions = new List<Instruction>(3);
        if (Left is TriggerSetting left)
            instructions.Add(Protocol.Trigger(index, TriggerSide.Left, left));
        if (Right is TriggerSetting right)
            instructions.Add(Protocol.Trigger(index, TriggerSide.Right, right));
        emittedPulse = Pulse is ScheduledPulse scheduled && route is PulseRoute mode
            ? scheduled.Request.For(index, mode) : null;
        if (emittedPulse is Instruction pulse)
            instructions.Add(pulse);
        return [.. instructions];
    }
}

internal sealed class OutputScheduler(bool supportsFeedback, bool requirePhysicalInput = false)
{
    private readonly TriggerScheduler left = new();
    private readonly TriggerScheduler right = new();
    private readonly PulseQueue pulses = new();
    private bool inMenu;
    private bool neutralPending;
    private long latestFrame;
    private long nextPulse;
    private PulsePriority playing;

    public void Accept(ProducerFrame frame)
    {
        latestFrame = frame.Timestamp;
        if (frame.ResetEffects || frame.Kind != FrameKind.Active)
        {
            pulses.Clear();
            if (playing != PulsePriority.Impact) nextPulse = 0;
        }
        if (frame.Kind == FrameKind.Menu)
        {
            left.ResetInput();
            right.ResetInput();
            neutralPending |= !inMenu;
            inMenu = true;
            return;
        }

        inMenu = false;
        bool inputAdmitted = !requirePhysicalInput || supportsFeedback && frame.InputStamp.HasValue;
        var stamp = inputAdmitted ? frame.InputStamp : null;
        left.Sample(frame.Left.Clipped(), inputAdmitted ? frame.LeftInput : null, frame.Timestamp, stamp);
        right.Sample(frame.Right.Clipped(), inputAdmitted ? frame.RightInput : null, frame.Timestamp, stamp);
        if (supportsFeedback)
        {
            if (frame.Pulse is PulseRequest pulse)
                pulses.Add(pulse, frame.Timestamp);
            if (frame.AdditionalPulses is not null)
                foreach (var additional in frame.AdditionalPulses)
                    pulses.Add(additional, frame.Timestamp);
        }
    }

    public OutputBatch Pending(long now)
    {
        if (neutralPending)
            return new(true, TriggerSetting.Normal, TriggerSetting.Normal, null, long.MaxValue);
        long frameExpiry = latestFrame + Lease.MaxFrameAge;
        if (inMenu || now >= frameExpiry)
            return default;
        var pulse = pulses.Peek(now);
        if (now < nextPulse && !(playing == PulsePriority.Background && pulse?.Request.Priority > PulsePriority.Background))
            pulse = null;
        var leftChange = left.Pending(now);
        var rightChange = right.Pending(now);
        long triggersExpire = Math.Min(left.FreshUntil(leftChange), right.FreshUntil(rightChange));
        return new(false, leftChange, rightChange, pulse, Math.Min(frameExpiry, Math.Min(triggersExpire, pulse?.Expires ?? long.MaxValue)));
    }

    public void MarkSent(OutputBatch batch, long now, int? emittedDurationMs)
    {
        if (batch.MenuRelease)
            neutralPending = false;
        if (batch.Left is TriggerSetting leftSetting)
            left.MarkSent(leftSetting, now);
        if (batch.Right is TriggerSetting rightSetting)
            right.MarkSent(rightSetting, now);
        if (batch.Pulse is ScheduledPulse pulse && emittedDurationMs is int duration)
        {
            pulses.Remove(pulse.Request.Id);
            playing = pulse.Request.Priority;
            nextPulse = now + duration * Monotonic.Millisecond;
        }
    }

    public void Clear()
    {
        pulses.Clear();
        nextPulse = 0;
        left.ResetInput();
        right.ResetInput();
        neutralPending = false;
    }

    public void ReleaseOverlay()
    {
        Clear();
        inMenu = true;
        left.ForgetApplied();
        right.ForgetApplied();
    }
}

internal sealed class TriggerScheduler
{
    public const long SendInterval = 34 * Monotonic.Millisecond;
    public const long DesiredDebounce = 25 * Monotonic.Millisecond;
    public const long ReleaseDebounce = 30 * Monotonic.Millisecond;
    public const int ReleasedMax = 12;

    private TriggerSetting? desired;
    private long desiredSince;
    private int desiredSamples;
    private long releasedSince;
    private int releasedSamples;
    private TriggerInputStamp? lastInput;
    private TriggerSetting? applied;
    private long lastSend;

    public void Sample(TriggerSetting setting, int? input, long now, TriggerInputStamp? stamp = null)
    {
        if (desired != setting)
        {
            desired = setting;
            desiredSince = now;
            desiredSamples = 0;
        }
        desiredSamples = Math.Min(desiredSamples + 1, 2);
        if (input is null or > ReleasedMax)
        {
            releasedSamples = 0;
        }
        else
        {
            if (stamp is TriggerInputStamp physical)
            {
                if (lastInput is not TriggerInputStamp previous || previous.Generation != physical.Generation
                    || physical.ObservedAt < previous.ObservedAt || physical.ObservedAt >= previous.ValidUntil)
                    releasedSamples = 0;
                else if (physical.ObservedAt == previous.ObservedAt)
                    return; // Reusing the latest report does not prove another released sample.
            }
            else if (lastInput.HasValue)
                releasedSamples = 0;
            if (releasedSamples == 0)
                releasedSince = stamp?.ObservedAt ?? now;
            releasedSamples = Math.Min(releasedSamples + 1, 2);
        }
        lastInput = stamp;
    }

    public TriggerSetting? Pending(long now)
    {
        if (desired is not TriggerSetting target || target == applied)
            return null;
        if (target.IsNormal)
            return target;
        // Stop a running vibration immediately. The replacement still needs a fresh release.
        if (applied is { Mode: TriggerMode.Vibration } vibrating && !target.SafeWhileHeld(vibrating))
            return TriggerSetting.Normal;
        if (applied is not null && now - lastSend < SendInterval)
            return null;
        // Spend edges can soften the existing detent immediately, even under pressure.
        if (applied is TriggerSetting current && target.SafeWhileHeld(current))
            return target;
        if (desiredSamples < 2 || now - desiredSince < DesiredDebounce)
            return null;

        bool released = releasedSamples >= 2 && (lastInput is TriggerInputStamp physical
            ? now < physical.ValidUntil && physical.ObservedAt - releasedSince >= ReleaseDebounce
            : now - releasedSince >= ReleaseDebounce);
        return released ? target : null;
    }

    public long FreshUntil(TriggerSetting? change) =>
        change is TriggerSetting pending && !pending.SafeWhileHeld(applied ?? TriggerSetting.Normal)
            ? lastInput?.ValidUntil ?? long.MaxValue : long.MaxValue;

    public void MarkSent(TriggerSetting setting, long now)
    {
        applied = setting;
        lastSend = now;
    }

    public void ResetInput()
    {
        desired = null;
        desiredSamples = 0;
        releasedSamples = 0;
        lastInput = null;
    }

    public void ForgetApplied() => applied = null;
}

internal readonly record struct ScheduledPulse(PulseRequest Request, long Expires);

internal sealed class PulseQueue
{
    public const int Capacity = 8;
    public const long MaxAge = 130 * Monotonic.Millisecond;

    private readonly List<ScheduledPulse> items = new(Capacity);
    private long lastId;

    public void Add(PulseRequest pulse, long now)
    {
        if (!pulse.IsValid || pulse.Id <= lastId)
            return;
        lastId = pulse.Id;
        Expire(now);
        if (items.Count == Capacity)
        {
            var lowest = items.MinBy(item => ((int)item.Request.Priority, item.Request.Id));
            if (lowest.Request.Priority >= pulse.Priority)
                return;
            items.Remove(lowest);
        }
        items.Add(new ScheduledPulse(pulse, now + MaxAge));
    }

    public ScheduledPulse? Peek(long now)
    {
        Expire(now);
        return items.Count == 0 ? null : items.MaxBy(item => ((int)item.Request.Priority, -item.Request.Id));
    }

    public void Remove(long id) => items.RemoveAll(item => item.Request.Id == id);
    public void Clear() => items.Clear();
    private void Expire(long now) => items.RemoveAll(item => item.Expires <= now);
}
