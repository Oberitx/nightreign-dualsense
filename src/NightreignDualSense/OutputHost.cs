using System.Threading.Channels;

namespace NightreignDualSense;

internal enum EndReason { CleanStop, PipeClosed, LeaseExpired, OwnerLost, StatusLost, DeviceLost, OutputError, StartupRejected }
internal enum CleanupState { NotNeeded, Sent, OwnerUnavailable, DeviceUnverified, TransportError }

internal sealed record HostReport(EndReason End, OwnerState Owner, StatusState Status, CleanupState Cleanup,
    long? LastHeartbeat, int TriggerPackets, int PcmPulses, int RumblePulses)
{
    public bool Completed => End is EndReason.CleanStop or EndReason.PipeClosed or EndReason.LeaseExpired
        && Cleanup is CleanupState.Sent or CleanupState.NotNeeded;
}

internal static class OutputHost
{
    private static readonly TimeSpan StartupStatusTimeout = TimeSpan.FromMilliseconds(150);
    private static readonly TimeSpan WatchdogStatusTimeout = TimeSpan.FromMilliseconds(60);
    private const long PollInterval = 34 * Monotonic.Millisecond;

    public static async Task<HostReport> RunAsync(string pipeName, int port, Backend expectedBackend,
        int? deviceIndex, IEndpointResolver resolver, Action<string>? ready = null, bool companion = false,
        ListenerStamp? expectedOwner = null, Action<ProducerFrame>? accepted = null)
    {
        LocalPipe.Warmup();
        GuardedUdp.Warmup();
        using var pipe = LocalPipe.Listen(pipeName);
        using var connectDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        try
        {
            await pipe.WaitForConnectionAsync(connectDeadline.Token);
        }
        catch (OperationCanceledException)
        {
            return Rejected(OwnerState.Unverifiable);
        }

        var observed = resolver.Resolve(port);
        if (observed.State != OwnerState.Verified || observed.Identity is not EndpointIdentity owner)
            return Rejected(observed.State);
        if (owner.Backend != expectedBackend)
            return Rejected(OwnerState.Verified);
        if (expectedOwner is ListenerStamp stamp && stamp != ListenerStamp.From(owner))
            return Rejected(OwnerState.Replaced);

        var endpoint = new BoundEndpoint(resolver, owner);
        using var udp = new GuardedUdp(endpoint, expectedOwner.HasValue ? LocalPipe.InputIdentityKey(pipeName) : null);
        DszDevice? selected = null;
        StatusState statusState = StatusState.NotApplicable;
        if (owner.Backend == Backend.Dsz)
        {
            var discovery = await udp.QueryAsync(StartupStatusTimeout);
            statusState = discovery.State;
            if (!endpoint.Revalidate())
                return Rejected(endpoint.State, statusState);
            selected = discovery.Status?.Select(deviceIndex);
            if (selected is null)
                return Rejected(endpoint.State, statusState);
        }

        ready?.Invoke(selected is null
            ? "legacy 1.4.9: trigger samples only; existing game rumble is untouched."
            : $"DSZ 0.4.28: index={selected.Index} connection={selected.Connection} feedback={selected.Route}.");
        try
        {
            await LocalPipe.ReadyAsync(pipe, connectDeadline.Token);
            if (expectedOwner.HasValue)
                await LocalPipe.WriteInputTargetAsync(pipe, selected, connectDeadline.Token);
        }
        catch (Exception error) when (error is IOException or OperationCanceledException)
        {
            return Rejected(endpoint.State, statusState);
        }

        using var io = new CancellationTokenSource();
        var inbox = Channel.CreateBounded<ProducerFrame>(LocalPipe.InboxCapacity);
        Task reader = LocalPipe.ReadFramesAsync(pipe, inbox.Writer, io.Token);
        var lease = new Lease(Monotonic.Now, companion);
        var scheduler = new OutputScheduler(selected is not null, requirePhysicalInput: expectedOwner.HasValue);
        var output = new HostSession(endpoint, udp, lease, scheduler, selected, accepted);
        return await output.RunAsync(inbox.Reader, reader, io, statusState);
    }

    private static HostReport Rejected(OwnerState owner, StatusState status = StatusState.NotApplicable) =>
        new(EndReason.StartupRejected, owner, status, CleanupState.NotNeeded, null, 0, 0, 0);

    private sealed class HostSession(BoundEndpoint endpoint, GuardedUdp udp, Lease lease, OutputScheduler scheduler,
        DszDevice? selected, Action<ProducerFrame>? accepted)
    {
        private Task<StatusResult>? query;
        private long nextPoll;
        private int triggerPackets;
        private int pcmPulses;
        private int rumblePulses;
        private bool wroteOutput;
        private StatusState lastStatus;
        private CleanupState released;

        public async Task<HostReport> RunAsync(ChannelReader<ProducerFrame> inbox, Task reader,
            CancellationTokenSource io, StatusState initialStatus)
        {
            lastStatus = initialStatus;
            EndReason reason = EndReason.OutputError;
            CleanupState cleanup;
            try
            {
                reason = await RunLeaseAsync(inbox, reader, io.Token);
            }
            finally
            {
                io.Cancel();
                scheduler.Clear();
                cleanup = wroteOutput ? await CleanupAsync(reason) : released;
                await reader;
                if (query is not null)
                    await query;
            }
            return new HostReport(reason, endpoint.State, lastStatus, cleanup, lease.LastHeartbeat,
                triggerPackets, pcmPulses, rumblePulses);
        }

        private async Task<EndReason> RunLeaseAsync(ChannelReader<ProducerFrame> inbox, Task reader, CancellationToken token)
        {
            while (true)
            {
                if (reader.IsCompleted)
                    return EndReason.PipeClosed;
                if (lease.Expired(Monotonic.Now))
                    return EndReason.LeaseExpired;

                for (int i = 0; i < LocalPipe.InboxCapacity && inbox.TryRead(out var frame); i++)
                {
                    if (!lease.Accept(frame, Monotonic.Now))
                        continue;
                    accepted?.Invoke(frame);
                    if (frame.Kind == FrameKind.Stop)
                        return EndReason.CleanStop;
                    if (frame.Kind == FrameKind.Release)
                    {
                        scheduler.ReleaseOverlay();
                        if (wroteOutput)
                        {
                            released = await CleanupAsync(EndReason.CleanStop);
                            wroteOutput = false;
                            if (released != CleanupState.Sent)
                                return released switch
                                {
                                    CleanupState.OwnerUnavailable => EndReason.OwnerLost,
                                    CleanupState.DeviceUnverified => EndReason.DeviceLost,
                                    _ => EndReason.OutputError
                                };
                        }
                        if (query is not null)
                        {
                            await query;
                            query = null;
                            nextPoll = 0;
                        }
                        continue;
                    }
                    scheduler.Accept(frame);
                }

                long now = Monotonic.Now;
                if (now >= nextPoll && query is null)
                {
                    nextPoll = now + PollInterval;
                    if (!endpoint.Revalidate())
                        return EndReason.OwnerLost;
                    if (selected is not null)
                        query = udp.QueryAsync(WatchdogStatusTimeout, token);
                }

                DszDevice? freshDevice = null;
                if (query is { IsCompleted: true })
                {
                    var result = await query;
                    query = null;
                    lastStatus = result.State;
                    if (!endpoint.Revalidate())
                        return EndReason.OwnerLost;
                    if (result.Status is null)
                        return EndReason.StatusLost;
                    freshDevice = result.Status.Confirm(selected!);
                    if (freshDevice is null)
                        return EndReason.DeviceLost;
                }

                // The receive task is never awaited while pending. The lease and pipe close stay live.
                if (selected is null || freshDevice is not null)
                {
                    var batch = scheduler.Pending(Monotonic.Now);
                    if (!batch.IsEmpty)
                    {
                        var sent = SendBatch(batch, freshDevice);
                        if (sent == SendResult.OwnerUnavailable)
                            return EndReason.OwnerLost;
                        if (sent == SendResult.LeaseExpired)
                            return EndReason.LeaseExpired;
                        if (sent is not (SendResult.Sent or SendResult.StaleOutput))
                            return EndReason.OutputError;
                    }
                }
                await Task.Delay(5);
            }
        }

        private SendResult SendBatch(OutputBatch batch, DszDevice? device)
        {
            var instructions = batch.Instructions(device?.Index ?? 0, device?.Route, out var pulse);
            var sent = udp.Send(instructions, lease.Deadline, batch.FreshUntil);
            if (sent == SendResult.Sent)
            {
                wroteOutput = true;
                if (batch.Left is not null || batch.Right is not null)
                    triggerPackets++;
                if (pulse?.Type == 100)
                    pcmPulses++;
                if (pulse?.Type == 101)
                    rumblePulses++;
                scheduler.MarkSent(batch, Monotonic.Now, pulse?.Parameters[^1]);
            }
            return sent;
        }

        private async Task<CleanupState> CleanupAsync(EndReason reason)
        {
            if (!wroteOutput)
                return CleanupState.NotNeeded;
            if (!endpoint.Revalidate())
                return CleanupState.OwnerUnavailable;
            if (reason == EndReason.DeviceLost)
                return CleanupState.DeviceUnverified;

            if (selected is null)
                return CleanupResult(udp.Send(Protocol.NeutralPair(0)));

            var status = await udp.QueryAsync(WatchdogStatusTimeout);
            if (!endpoint.Revalidate())
                return CleanupState.OwnerUnavailable;
            return status.Status?.Confirm(selected) is DszDevice device
                ? CleanupResult(udp.Send([Protocol.RestoreProfile(device.Index)]))
                : CleanupState.DeviceUnverified;
        }

        private static CleanupState CleanupResult(SendResult sent) => sent switch
        {
            SendResult.Sent => CleanupState.Sent,
            SendResult.OwnerUnavailable => CleanupState.OwnerUnavailable,
            _ => CleanupState.TransportError
        };
    }
}
