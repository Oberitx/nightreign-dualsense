using System.Buffers.Binary;

namespace NightreignDualSense.Companion;

internal enum InputIssue
{
    None, Starting, BackendUnverified, LegacyHasNoIdentity, StatusUnavailable, TargetUnverified,
    DiscoveryFailed, UnverifiedTopology, NoPhysicalDevice, MultiplePhysicalDevices, AmbiguousCollection,
    AccessDenied, UnsupportedCollection, IdentityUnavailable, RouteMismatch, IdentityMismatch,
    NoReport, ReportTimedOut, ReadFailed, InvalidReport, StaleReport
}

internal sealed record InputTarget(int Index, Connection Connection, int Model, string Identity)
{
    public static InputTarget From(DszDevice device) => new(device.Index, device.Connection, device.Model, device.Identity!);
}

internal readonly record struct InputTargetResult(InputIssue Issue, InputTarget? Target = null);

internal readonly record struct TriggerAxes(byte Left, byte Right, bool Triangle = false)
{
    public static string State(byte position) => position <= TriggerScheduler.ReleasedMax ? "Released" : "Pressed";

    public bool PressedAfter(TriggerAxes previous) =>
        (previous.Left <= TriggerScheduler.ReleasedMax && Left > TriggerScheduler.ReleasedMax)
        || (previous.Right <= TriggerScheduler.ReleasedMax && Right > TriggerScheduler.ReleasedMax);
}

internal sealed record TriggerInputSnapshot(InputIssue Issue, InputTarget? Target = null, int? PhysicalDevices = null,
    int VirtualInterfaces = 0, bool Paired = false, TriggerAxes? Axes = null, TriggerInputStamp? Stamp = null)
{
    public TriggerInputSnapshot At(long now) =>
        Stamp is TriggerInputStamp stamp && (now < stamp.ObservedAt || now >= stamp.ValidUntil)
            ? this with { Issue = InputIssue.StaleReport, Axes = null, Stamp = null } : this;
}

internal static class DualSenseReports
{
    public const byte PairingId = 0x09;
    public const int PairingLength = 20;

    public static int InputLength(Connection transport) => transport == Connection.Usb ? 64 : 78;

    public static string? PairingIdentity(Connection transport, ReadOnlySpan<byte> capacity, byte[]? key)
    {
        // HIDP_CAPS gives the largest feature buffer, while report 0x09 has a 20-byte layout.
        if (capacity.Length < PairingLength || capacity[0] != PairingId)
            return null;
        var report = capacity[..PairingLength];
        if (transport == Connection.Bluetooth && !CheckCrc(report, 0xA3))
            return null;

        // Linux copies the controller address (not the paired host) from bytes 1..6.
        // DSZ 0.4.28 renders those bytes in reverse order for a canonical MAC string.
        Span<byte> address = stackalloc byte[6];
        report.Slice(1, address.Length).CopyTo(address);
        address.Reverse();
        return DszStatusParser.HashAddress(address, key);
    }

    public static TriggerAxes? Decode(Connection transport, ReadOnlySpan<byte> report)
    {
        if (report.Length != InputLength(transport))
            return null;
        if (transport == Connection.Usb)
            return report[0] == 0x01 ? new TriggerAxes(report[5], report[6], (report[8] & 0x80) != 0) : null;
        return report[0] == 0x31 && CheckCrc(report, 0xA1) ? new TriggerAxes(report[6], report[7], (report[9] & 0x80) != 0) : null;
    }

    private static bool CheckCrc(ReadOnlySpan<byte> report, byte seed)
    {
        uint crc = UpdateCrc(uint.MaxValue, seed);
        foreach (byte value in report[..^4])
            crc = UpdateCrc(crc, value);
        return ~crc == BinaryPrimitives.ReadUInt32LittleEndian(report[^4..]);
    }

    private static uint UpdateCrc(uint crc, byte value)
    {
        crc ^= value;
        for (int bit = 0; bit < 8; bit++)
            crc = (crc >> 1) ^ ((crc & 1) == 0 ? 0 : 0xEDB88320u);
        return crc;
    }
}

internal sealed record HidCollection(string Path, string PhysicalDevice, Connection Connection, int Model);
internal sealed record HidInventory(InputIssue Issue, IReadOnlyList<HidCollection> Collections, int VirtualInterfaces = 0);
internal readonly record struct HidOpen(InputIssue Issue, IHidReports? Reports = null, string? Identity = null);
internal readonly record struct HidReading(InputIssue Issue, TriggerAxes? Axes = null);

internal interface ITriggerHid
{
    HidInventory Discover();
    HidOpen Open(IReadOnlyList<HidCollection> collections, byte[]? key);
}

internal interface IHidReports : IDisposable
{
    ValueTask<HidReading> ReadAsync(CancellationToken token);
}

internal sealed class TriggerInputSession(ITriggerHid hid, byte[]? key = null, Func<long>? clock = null) : IDisposable
{
    // A stalled worker cannot publish or renew expired evidence.
    public const long ReportAge = 40 * Monotonic.Millisecond;
    public const long ProofAge = 100 * Monotonic.Millisecond;
    private long Now => clock?.Invoke() ?? Monotonic.Now;
    private IHidReports? reports;
    private HidCollection[] selection = [];
    private long proofUntil;
    private long generation;
    private TriggerInputSnapshot current = new(InputIssue.Starting);

    public TriggerInputSnapshot Current => Volatile.Read(ref current);
    public bool Paired => reports is not null;

    public void Refresh(InputTargetResult result, long began)
    {
        if (result.Target is not InputTarget target || result.Issue != InputIssue.None)
        {
            Fail(new(result.Issue == InputIssue.None ? InputIssue.TargetUnverified : result.Issue));
            return;
        }

        var inventory = hid.Discover();
        var groups = inventory.Collections.GroupBy(item => item.PhysicalDevice, StringComparer.OrdinalIgnoreCase).ToArray();
        var report = new TriggerInputSnapshot(inventory.Issue, target, groups.Length, inventory.VirtualInterfaces);
        if (inventory.Issue != InputIssue.None)
        {
            Fail(report);
            return;
        }
        if (groups.Length != 1)
        {
            Fail(report with { Issue = groups.Length == 0 ? InputIssue.NoPhysicalDevice : InputIssue.MultiplePhysicalDevices });
            return;
        }
        var devices = groups[0].OrderBy(item => item.Path, StringComparer.OrdinalIgnoreCase).ToArray();
        if (devices.Any(item => item.Connection != target.Connection || item.Model != target.Model))
        {
            Fail(report with { Issue = InputIssue.RouteMismatch });
            return;
        }

        long nextProofUntil = began + ProofAge;
        var before = Current;
        if (reports is not null && (before.Target != target || !selection.SequenceEqual(devices) || Now >= proofUntil))
            Fail(report with { Issue = InputIssue.NoReport });

        if (reports is null)
        {
            var opened = hid.Open(devices, key);
            if (opened.Issue != InputIssue.None || opened.Reports is null || opened.Identity != target.Identity)
            {
                opened.Reports?.Dispose();
                var issue = opened.Issue != InputIssue.None ? opened.Issue
                    : opened.Identity is null || opened.Reports is null ? InputIssue.IdentityUnavailable : InputIssue.IdentityMismatch;
                Fail(report with { Issue = issue });
                return;
            }
            reports = opened.Reports;
            selection = devices;
            before = report with { Issue = InputIssue.NoReport, Paired = true };
        }
        if (Now >= nextProofUntil)
        {
            Fail(report with { Issue = InputIssue.StaleReport });
            return;
        }
        proofUntil = nextProofUntil;
        Publish(before with { VirtualInterfaces = inventory.VirtualInterfaces });
    }

    public async ValueTask ReadAsync(CancellationToken token)
    {
        if (reports is null)
            return;
        long began = Now;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromTicks(ReportAge));
        HidReading read;
        try { read = await reports.ReadAsync(deadline.Token); }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            read = new(InputIssue.ReportTimedOut);
        }
        token.ThrowIfCancellationRequested();

        var before = Current;
        long now = Now;
        long validUntil = Math.Min(proofUntil, began + ReportAge);
        if (read.Issue != InputIssue.None || read.Axes is not TriggerAxes axes || now >= validUntil)
        {
            var issue = read.Issue != InputIssue.None ? read.Issue
                : now >= validUntil ? InputIssue.StaleReport : InputIssue.InvalidReport;
            Fail(before with { Issue = issue });
            return;
        }
        if (before.Stamp is not TriggerInputStamp prior || began >= prior.ValidUntil || now >= prior.ValidUntil
            || before.Axes is TriggerAxes previous && axes.PressedAfter(previous))
            generation++;
        Publish(before with
        {
            Issue = InputIssue.None, Axes = axes, Stamp = new(generation, now, validUntil)
        });
    }

    private void Fail(TriggerInputSnapshot reason)
    {
        Publish(reason with { Paired = false, Axes = null, Stamp = null });
        reports?.Dispose();
        reports = null;
        selection = [];
    }

    public void Stop(InputIssue issue) => Fail(Current with { Issue = issue });

    private void Publish(TriggerInputSnapshot value) => Volatile.Write(ref current, value);

    public void Dispose() => reports?.Dispose();
}

internal sealed class TriggerInputMonitor : IDisposable
{
    private const int RefreshMs = 30;
    private readonly TriggerInputSession session;
    private readonly CancellationTokenSource stop = new();
    private readonly Task worker;

    public TriggerInputMonitor(Func<CancellationToken, ValueTask<InputTargetResult>> query, byte[]? key = null,
        IDisposable? queryResources = null)
    {
        session = new(new WindowsDualSense(), key);
        worker = Task.Run(async () =>
        {
            try
            {
                long nextRefresh = 0;
                while (!stop.IsCancellationRequested)
                {
                    long now = Monotonic.Now;
                    if (now >= nextRefresh || !session.Paired)
                    {
                        var target = await query(stop.Token);
                        stop.Token.ThrowIfCancellationRequested();
                        session.Refresh(target, now);
                        nextRefresh = now + RefreshMs * Monotonic.Millisecond;
                    }
                    if (session.Paired)
                        await session.ReadAsync(stop.Token);
                    else
                        await Task.Delay(RefreshMs, stop.Token);
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException
                or System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException)
            {
                session.Stop(InputIssue.ReadFailed);
            }
            finally
            {
                session.Dispose();
                queryResources?.Dispose();
            }
        });
    }

    public TriggerInputSnapshot Read(long now) => session.Current.At(now);

    public void Dispose()
    {
        // Setup/HidD can wait inside a driver. Never join that worker on the sampling or exit path.
        _ = FinishAsync();
    }

    private async Task FinishAsync()
    {
        await stop.CancelAsync();
        try { await worker; }
        finally { stop.Dispose(); }
    }
}
