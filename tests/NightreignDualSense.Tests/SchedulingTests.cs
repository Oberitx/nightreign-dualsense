namespace NightreignDualSense.Tests;

public sealed class SchedulingTests
{
    [Fact]
    public void HeldVibrationStopsBeforeSwitchingAndMenuAlwaysUnloads()
    {
        var vibration = TriggerSetting.Vibration(6, 5, 60);
        Assert.True(TriggerSetting.Vibration(6, 4, 60).SafeWhileHeld(vibration));
        Assert.False(TriggerSetting.Vibration(6, 5, 50).SafeWhileHeld(vibration));
        Assert.False(TriggerSetting.Vibration(6, 6, 60).SafeWhileHeld(vibration));
        Assert.False(vibration.SafeWhileHeld(TriggerSetting.Normal));
        var axis = new TriggerScheduler();
        axis.MarkSent(vibration, Ms(1));
        axis.Sample(Heavy, 200, Ms(2));
        Assert.Equal(TriggerSetting.Normal, axis.Pending(Ms(2)));
        axis.MarkSent(TriggerSetting.Normal, Ms(2));
        axis.Sample(Heavy, 200, Ms(50));
        Assert.Null(axis.Pending(Ms(50)));
        axis.Sample(Heavy, 0, Ms(60));
        axis.Sample(Heavy, 0, Ms(90));
        Assert.Equal(Heavy, axis.Pending(Ms(90)));

        var scheduler = new OutputScheduler(true);
        scheduler.Accept(new(1, Ms(1), FrameKind.Active, vibration, vibration, 0, 0, null));
        scheduler.Accept(new(2, Ms(32), FrameKind.Active, vibration, vibration, 0, 0, null));
        var armed = scheduler.Pending(Ms(32));
        Assert.Equal(vibration, armed.Right);
        scheduler.MarkSent(armed, Ms(32), null);
        scheduler.Accept(new(3, Ms(33), FrameKind.Menu, default, default, 255, 255, null));
        var release = scheduler.Pending(Ms(33));
        Assert.Equal(TriggerSetting.Normal, release.Left);
        Assert.Equal(TriggerSetting.Normal, release.Right);
    }

    [Fact]
    public void HeldWeaponOnlyAllowsSameSpanReliefOrNeutral()
    {
        var applied = TriggerSetting.Weapon(2, 5, 2);
        var weaker = TriggerSetting.Weapon(2, 5, 1);
        foreach (var next in new[] { TriggerSetting.Resistance(4, 4), TriggerSetting.Weapon(3, 6, 2),
            TriggerSetting.Weapon(2, 6, 1), TriggerSetting.Weapon(2, 5, 3) })
        {
            var trigger = new TriggerScheduler();
            trigger.MarkSent(applied, Ms(1));
            trigger.Sample(weaker, 80, Ms(40));
            trigger.Sample(weaker, 80, Ms(67));
            Assert.Equal(weaker, trigger.Pending(Ms(67)));
            trigger.Sample(next, 80, Ms(70));
            trigger.Sample(next, 80, Ms(100));
            Assert.Null(trigger.Pending(Ms(100)));
            trigger.Sample(next, 0, Ms(110));
            trigger.Sample(next, 0, Ms(130));
            Assert.Null(trigger.Pending(Ms(139)));
            Assert.Equal(next, trigger.Pending(Ms(140)));
            trigger.Sample(Normal, 80, Ms(141));
            Assert.Equal(Normal, trigger.Pending(Ms(141)));
        }
    }

    private static long Ms(int millis) => millis * Monotonic.Millisecond;
    private static readonly TriggerSetting Normal = TriggerSetting.Normal;
    private static readonly TriggerSetting Light = TriggerSetting.Resistance(3, 2);
    private static readonly TriggerSetting Heavy = TriggerSetting.Resistance(3, 6);

    [Fact]
    public void DesiredAndReleaseBothNeedStableSamplesAndSendOnlyChanges()
    {
        var trigger = new TriggerScheduler();
        trigger.Sample(Light, 0, Ms(10));
        Assert.Null(trigger.Pending(Ms(60))); // A single sample is never sufficient.
        trigger.Sample(Heavy, 0, Ms(50));
        trigger.Sample(Light, 0, Ms(52));
        trigger.Sample(Light, 0, Ms(68));
        Assert.Null(trigger.Pending(Ms(76)));
        Assert.Equal(Light, trigger.Pending(Ms(77)));
        trigger.MarkSent(Light, Ms(77));
        trigger.Sample(Light, 0, Ms(120));
        Assert.Null(trigger.Pending(Ms(125)));
    }

    [Fact]
    public void EachSideHasAnIndependentRateLimitAndNeutralBypassesIt()
    {
        var left = new TriggerScheduler();
        var right = new TriggerScheduler();
        left.MarkSent(Light, Ms(100));
        right.MarkSent(Light, Ms(75));
        foreach (var trigger in new[] { left, right })
        {
            trigger.Sample(Heavy, 0, Ms(102));
            trigger.Sample(Heavy, 0, Ms(121));
        }
        Assert.Null(left.Pending(Ms(132)));
        Assert.Equal(Heavy, right.Pending(Ms(132)));
        Assert.Equal(Heavy, left.Pending(Ms(134)));
        left.MarkSent(Heavy, Ms(134));
        left.Sample(Normal, 200, Ms(135));
        Assert.Equal(Normal, left.Pending(Ms(135)));
    }

    [Fact]
    public void HeldOrUnknownInputBlocksStrongerAndAbruptModeChanges()
    {
        var trigger = new TriggerScheduler();
        trigger.MarkSent(Light, Ms(1));
        trigger.Sample(Heavy, 80, Ms(40));
        trigger.Sample(Heavy, 78, Ms(75));
        Assert.Null(trigger.Pending(Ms(80)));

        var weaker = TriggerSetting.Resistance(3, 1);
        trigger.Sample(weaker, 80, Ms(86));
        trigger.Sample(weaker, 81, Ms(111));
        Assert.Equal(weaker, trigger.Pending(Ms(112)));
        trigger.MarkSent(weaker, Ms(112));

        var bow = TriggerSetting.Bow(3, 6, 1, 1);
        trigger.Sample(bow, null, Ms(130));
        trigger.Sample(bow, 40, Ms(155));
        Assert.Null(trigger.Pending(Ms(159)));
        trigger.Sample(bow, 2, Ms(160));
        trigger.Sample(bow, 13, Ms(199));
        Assert.Null(trigger.Pending(Ms(200))); // A new reading above the release threshold cancels that release.
        trigger.Sample(bow, 1, Ms(210));
        trigger.Sample(bow, 0, Ms(230));
        Assert.Null(trigger.Pending(Ms(239)));
        Assert.Equal(bow, trigger.Pending(Ms(240)));
    }

    [Fact]
    public void PriorityEvictionExpiryAndMonotoneIdsPreventDuplicatePulseScheduling()
    {
        var queue = new PulseQueue();
        for (int i = 1; i <= PulseQueue.Capacity; i++)
            queue.Add(Pulse(i, PulsePriority.Background), Ms(i));
        queue.Add(Pulse(9, PulsePriority.Impact), Ms(10));
        queue.Add(Pulse(10, PulsePriority.Action), Ms(11));
        Assert.Equal(9, queue.Peek(Ms(12))?.Request.Id);
        queue.Remove(9);
        queue.Add(Pulse(9, PulsePriority.Impact), Ms(13));
        Assert.Equal(10, queue.Peek(Ms(13))?.Request.Id);
        queue.Remove(10);
        Assert.Equal(3, queue.Peek(Ms(14))?.Request.Id);
        Assert.Null(queue.Peek(Ms(142)));
        queue.Add(Pulse(11, PulsePriority.Action), Ms(143));
        queue.Clear();
        queue.Add(Pulse(11, PulsePriority.Impact), Ms(144));
        Assert.Null(queue.Peek(Ms(145)));
        // A new session has its own sequence space and no copy of the old queue.
        var next = new PulseQueue();
        Assert.Null(next.Peek(Ms(146)));
        next.Add(Pulse(1, PulsePriority.Action), Ms(147));
        Assert.Equal(1, next.Peek(Ms(148))?.Request.Id);
    }

    [Fact]
    public void MenuSupersedesPendingOutputAndPreservesThePulseWatermark()
    {
        var scheduler = new OutputScheduler(true);
        scheduler.Accept(Frame(1, 20, FrameKind.Active, Pulse(1, PulsePriority.Action)));
        var first = scheduler.Pending(Ms(20));
        Assert.Equal(1, first.Pulse?.Request.Id);
        scheduler.MarkSent(first, Ms(20), 55);
        scheduler.Accept(Frame(2, 40, FrameKind.Active, Pulse(2, PulsePriority.Impact)));
        Assert.Null(scheduler.Pending(Ms(50)).Pulse);
        scheduler.Accept(Frame(3, 60, FrameKind.Menu));
        var menu = scheduler.Pending(Ms(61));
        Assert.True(menu.MenuRelease);
        Assert.Equal(Normal, menu.Left);
        Assert.Equal(Normal, menu.Right);
        scheduler.MarkSent(menu, Ms(62), null);
        scheduler.Accept(Frame(4, 72, FrameKind.Menu));
        Assert.True(scheduler.Pending(Ms(73)).IsEmpty);
        scheduler.Accept(Frame(5, 79, FrameKind.Active, Pulse(2, PulsePriority.Impact)));
        Assert.Null(scheduler.Pending(Ms(80)).Pulse);
        scheduler.Accept(Frame(6, 91, FrameKind.Active, Pulse(3, PulsePriority.Impact)));
        Assert.Equal(3, scheduler.Pending(Ms(92)).Pulse?.Request.Id);
    }

    [Fact]
    public void InvalidStaleReplayAndFutureFramesDoNotExtendTheLease()
    {
        var lease = new Lease(Ms(100));
        Assert.True(lease.Accept(Frame(1, 120, FrameKind.Active), Ms(123)));
        Assert.False(lease.Accept(Frame(1, 124, FrameKind.Active), Ms(124)));
        Assert.False(lease.Accept(Frame(2, 126, FrameKind.Active), Ms(125)));
        Assert.False(lease.Accept(Frame(2, 121, FrameKind.Active), Ms(222)));
        Assert.False(lease.Accept(Frame(2, 242, FrameKind.Active) with { RightInput = 310 }, Ms(244)));
        Assert.Equal(Ms(370), lease.Deadline);
        Assert.True(lease.Accept(Frame(3, 365, FrameKind.Stop), Ms(366)));
        Assert.Equal(Ms(370), lease.Deadline);
        Assert.True(lease.Expired(Ms(370)));
        Assert.False(lease.Accept(Frame(4, 370, FrameKind.Active), Ms(370)));
    }

    private static ProducerFrame Frame(long sequence, int time, FrameKind kind, PulseRequest? pulse = null) =>
        new(sequence, Ms(time), kind, Normal, Normal, 0, 0, pulse);

    private static PulseRequest Pulse(long id, PulsePriority priority) => new(id, priority, 10, 20, 300, 40, 50, 55);
}
