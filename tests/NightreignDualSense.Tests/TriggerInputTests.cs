using System.Net;
using System.Net.Sockets;
using System.Text;
using NightreignDualSense.Companion;
using NightreignDualSense.Telemetry;
using BusNode = NightreignDualSense.Companion.WindowsDualSense.BusNode;

namespace NightreignDualSense.Tests;

public sealed class TriggerInputTests
{
    private const string Address = "02:23:10:0b:0e:14";
    private const string DifferentAddress = "02:23:10:0B:0E:13";
    private static readonly HidCollection Usb = new("usb-gamepad", "usb-device-one", Connection.Usb, 0);
    private static readonly HidCollection Bluetooth = new("bt-gamepad", "bt-device-one", Connection.Bluetooth, 0);
    private static readonly TriggerSetting Resistance = TriggerSetting.Resistance(3, 2);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OnePhysicalCandidateUsesItsOwnAddressAndReportsBothAxes(bool bluetooth)
    {
        var collection = bluetooth ? Bluetooth : Usb;
        var hid = new FixtureHid(collection);
        long now = Ms(10);
        byte[] key = [1, 2, 3];
        using var session = new TriggerInputSession(hid, key, () => now);
        var target = Target(collection.Connection, Address.Replace(':', '-'), key);
        session.Refresh(target, now);
        Assert.Equal(InputIssue.NoReport, session.Current.Issue);
        Assert.True(session.Current.Paired);

        hid.Report = bluetooth ? BluetoothInput() : UsbInput(12, 13);
        await session.ReadAsync(CancellationToken.None);
        Assert.Equal(new TriggerAxes(12, 13), session.Current.Axes);
        Assert.Equal(InputIssue.None, session.Current.Issue);
        string summary = InputCheckCommand.Describe(session.Current);
        Assert.Contains("pairing=Matched L2=12(Released) R2=13(Pressed)", summary);
        Assert.DoesNotContain(target.Target!.Identity, summary);
        Assert.DoesNotContain(Address, summary, StringComparison.OrdinalIgnoreCase);
        long generation = session.Current.Stamp!.Value.Generation;
        hid.Report[bluetooth ? 9 : 8] = 0x80;
        if (bluetooth) new byte[] { 0x12, 0x3f, 0x50, 0xdf }.CopyTo(hid.Report, 74);
        await session.ReadAsync(CancellationToken.None);
        Assert.Equal(new TriggerAxes(12, 13, true), session.Current.Axes);
        Assert.Equal(generation, session.Current.Stamp!.Value.Generation);
        hid.Report = bluetooth ? BluetoothInput() : UsbInput(12, 13);
        await session.ReadAsync(CancellationToken.None);
        Assert.Equal(new TriggerAxes(12, 13), session.Current.Axes);
        Assert.Equal(generation, session.Current.Stamp!.Value.Generation);
        Assert.Equal(1, hid.Opened);
    }

    [Theory]
    [InlineData("absent", "NoPhysicalDevice", 0)]
    [InlineData("virtual-only", "NoPhysicalDevice", 0)]
    [InlineData("two-physical", "MultiplePhysicalDevices", 0)]
    [InlineData("untrusted", "UnverifiedTopology", 0)]
    [InlineData("access", "AccessDenied", 1)]
    [InlineData("two-game-collections", "AmbiguousCollection", 1)]
    [InlineData("wrong-transport", "RouteMismatch", 0)]
    [InlineData("wrong-model", "RouteMismatch", 0)]
    [InlineData("wrong-address", "IdentityMismatch", 1)]
    [InlineData("no-pairing-report", "IdentityUnavailable", 1)]
    [InlineData("missing-backend", "BackendUnverified", 0)]
    [InlineData("legacy", "LegacyHasNoIdentity", 0)]
    [InlineData("unselected", "TargetUnverified", 0)]
    public void RefusesMissingAmbiguousInaccessibleOrUnmatchedEvidence(string fault, string issue, int opened)
    {
        var hid = new FixtureHid(Usb);
        var target = Target(Connection.Usb);
        switch (fault)
        {
            case "absent": hid.Inventory = new(InputIssue.None, []); break;
            case "virtual-only": hid.Inventory = new(InputIssue.None, [], 2); break;
            case "two-physical":
                hid.Inventory = new(InputIssue.None, [Usb, Usb with { Path = "other", PhysicalDevice = "two" }]);
                break;
            case "untrusted": hid.Inventory = new(InputIssue.UnverifiedTopology, [Usb]); break;
            case "access": hid.OpenIssue = InputIssue.AccessDenied; break;
            case "two-game-collections":
                hid.Inventory = new(InputIssue.None, [Usb, Usb with { Path = "another-collection" }]);
                hid.OpenIssue = InputIssue.AmbiguousCollection;
                break;
            case "wrong-transport": target = Target(Connection.Bluetooth); break;
            case "wrong-model": target = target with { Target = target.Target! with { Model = 1 } }; break;
            case "wrong-address": target = Target(Connection.Usb, DifferentAddress); break;
            case "no-pairing-report": hid.Feature = [0x09, 0, 0]; break;
            case "missing-backend": target = new(InputIssue.BackendUnverified); break;
            case "legacy": target = new(InputIssue.LegacyHasNoIdentity); break;
            case "unselected": target = new(InputIssue.TargetUnverified); break;
        }

        using var session = new TriggerInputSession(hid, clock: () => Ms(5));
        session.Refresh(target, 0);
        Assert.Equal(Enum.Parse<InputIssue>(issue), session.Current.Issue);
        Assert.Equal(opened, hid.Opened);
        Assert.Null(session.Current.Axes);
        Assert.Null(session.Current.Stamp);
        Assert.False(session.Current.Paired);
    }

    [Fact]
    public async Task AncillaryCollectionsBelongToOnePhysicalCandidate()
    {
        var hid = new FixtureHid(Usb) { Inventory = new(InputIssue.None, [Usb, Usb with { Path = "vendor-collection" }]) };
        using var session = new TriggerInputSession(hid, clock: () => Ms(5));
        session.Refresh(Target(Connection.Usb), 0);
        await session.ReadAsync(CancellationToken.None);
        Assert.Equal(1, session.Current.PhysicalDevices);
        Assert.Equal(2, hid.LastCollections);
        Assert.Equal(new TriggerAxes(0, 0), session.Current.Axes);

        var ancillary = Usb with { Path = "vendor-collection" };
        Assert.Equal((InputIssue.None, Usb), WindowsDualSense.ChooseCollection([ancillary, Usb], item => item == Usb));
        Assert.Equal((InputIssue.AmbiguousCollection, (HidCollection?)null),
            WindowsDualSense.ChooseCollection([ancillary, Usb], _ => true));
        Assert.Equal((InputIssue.AmbiguousCollection, (HidCollection?)null),
            WindowsDualSense.ChooseCollection([Usb, ancillary], item => item == Usb ? true : null));
    }

    [Fact]
    public void OnlyExpectedUsbAndBluetoothHardwareStacksAreTrusted()
    {
        BusNode[] usb = [
            new(@"HID\VID_054C&PID_0CE6&MI_03\collection", ""),
            new(@"USB\VID_054C&PID_0CE6&MI_03\function", "HidUsb"),
            new(@"USB\VID_054C&PID_0CE6\physical", "usbccgp"),
            new(@"USB\VID_05E3&PID_0610\hub", "USBHUB3"),
            new(@"USB\ROOT_HUB30\root", "USBHUB3"),
            new(@"PCI\VEN_8086&DEV_7A60\host", "USBXHCI")
        ];
        var physical = WindowsDualSense.Classify("first", 0, usb);
        Assert.Equal(Connection.Usb, physical.Collection?.Connection);
        Assert.Equal(physical.Collection?.PhysicalDevice, WindowsDualSense.Classify("other-collection", 0, usb).Collection?.PhysicalDevice);
        var usbIp = WindowsDualSense.Classify("emulated", 0, [.. usb[..^1], new BusNode(@"ROOT\USB\0", "usbip2_ude")]);
        Assert.Null(usbIp.Collection);
        Assert.True(usbIp.Virtual);
        var renamed = WindowsDualSense.Classify("emulated", 0, [.. usb[..2],
            new BusNode(@"USB\VID_054C&PID_0CE6\DSZV3", "usbccgp"), .. usb[3..]]);
        Assert.Null(renamed.Collection);
        Assert.True(renamed.Virtual);
        var vigem = WindowsDualSense.Classify("emulated", 0, [usb[0], new BusNode(@"ROOT\VIGEMBUS\0", "ViGEmBus")]);
        Assert.Null(vigem.Collection);
        Assert.True(vigem.Virtual);
        var unknown = WindowsDualSense.Classify("unknown", 0, [.. usb[..^1], new BusNode(@"ROOT\USB\0", "unknown")]);
        Assert.Null(unknown.Collection);
        Assert.False(unknown.Virtual);

        BusNode[] bt = [
            new(@"HID\{00001124-0000-1000-8000-00805F9B34FB}_VID&0002054C_PID&0CE6\col", ""),
            new(@"BTHENUM\{00001124-0000-1000-8000-00805F9B34FB}_VID&0002054C_PID&0CE6\device", "HidBth"),
            new(@"BTH\MS_BTHBRB\enumerator", "BthEnum"),
            new(@"USB\VID_8087&PID_0033\radio", "BTHUSB"),
            .. usb[^2..]
        ];
        Assert.Equal(Connection.Bluetooth, WindowsDualSense.Classify("bt", 0, bt).Collection?.Connection);
        Assert.Null(WindowsDualSense.Classify("bt-no-radio", 0, bt[..^2]).Collection);
    }

    [Fact]
    public void PairingAndInputCheckTheIdLengthCrcAndAddressOrder()
    {
        var usbFeature = UsbFeature();
        Assert.Equal(Target(Connection.Usb).Target!.Identity,
            DualSenseReports.PairingIdentity(Connection.Usb, usbFeature, null));
        Assert.NotEqual(Target(Connection.Usb, "14:0E:0B:10:23:02").Target!.Identity,
            DualSenseReports.PairingIdentity(Connection.Usb, usbFeature, null));
        Assert.Null(DualSenseReports.PairingIdentity(Connection.Usb, usbFeature.AsSpan(0, 19), null));
        usbFeature[0] = 0x20;
        Assert.Null(DualSenseReports.PairingIdentity(Connection.Usb, usbFeature, null));
        Assert.Null(DualSenseReports.PairingIdentity(Connection.Usb, [9, ..new byte[19]], null));
        Assert.Null(DualSenseReports.PairingIdentity(Connection.Usb, [9, 255, 255, 255, 255, 255, 255, ..new byte[13]], null));

        var btFeature = BluetoothFeature();
        Assert.Equal(Target(Connection.Bluetooth).Target!.Identity,
            DualSenseReports.PairingIdentity(Connection.Bluetooth, btFeature, null));
        btFeature[5] ^= 1;
        Assert.Null(DualSenseReports.PairingIdentity(Connection.Bluetooth, btFeature, null));
        var bt = BluetoothInput();
        Assert.Equal(new TriggerAxes(12, 13), DualSenseReports.Decode(Connection.Bluetooth, bt));
        bt[7] ^= 0x80;
        Assert.Null(DualSenseReports.Decode(Connection.Bluetooth, bt));
        bt[0] = 0x01;
        Assert.Null(DualSenseReports.Decode(Connection.Bluetooth, bt));
        Assert.Null(DualSenseReports.Decode(Connection.Bluetooth, bt.AsSpan(0, 10)));
        var usb = UsbInput(255, 0);
        Assert.Equal(new TriggerAxes(255, 0), DualSenseReports.Decode(Connection.Usb, usb));
        Assert.Null(DualSenseReports.Decode(Connection.Usb, usb.AsSpan(0, 63)));
        Assert.Null(DualSenseReports.Decode(Connection.Usb, [.. usb, 0]));
        usb[0] = 0x31;
        Assert.Null(DualSenseReports.Decode(Connection.Usb, usb));
    }

    [Theory]
    [InlineData("failed", "ReadFailed")]
    [InlineData("invalid", "InvalidReport")]
    [InlineData("timeout", "ReportTimedOut")]
    [InlineData("late", "StaleReport")]
    [InlineData("disconnect", "NoPhysicalDevice")]
    [InlineData("new-target", "IdentityMismatch")]
    [InlineData("status-lost", "StatusUnavailable")]
    public async Task LossClearsBothAxesAndCannotReuseReleaseEvidence(string fault, string issue)
    {
        var hid = new FixtureHid(Usb);
        long time = Ms(5);
        var target = Target(Connection.Usb);
        using var session = new TriggerInputSession(hid, clock: () => time);
        session.Refresh(target, time);
        await session.ReadAsync(CancellationToken.None);
        long original = session.Current.Stamp!.Value.Generation;
        Assert.Equal(new TriggerAxes(0, 0), session.Current.Axes);
        var stale = session.Current.At(Ms(45));
        Assert.Equal(InputIssue.StaleReport, stale.Issue);
        Assert.Null(stale.Axes);
        Assert.Null(stale.Stamp);

        time = Ms(15);
        switch (fault)
        {
            case "failed": hid.ReadIssue = InputIssue.ReadFailed; break;
            case "invalid": hid.Report[0] = 0xa5; break;
            case "timeout": hid.Timeout = true; break;
            case "late": hid.BeforeRead = () => time += TriggerInputSession.ReportAge; break;
            case "disconnect": hid.Inventory = new(InputIssue.None, []); session.Refresh(target, time); break;
            case "new-target": session.Refresh(Target(Connection.Usb, DifferentAddress), time); break;
            case "status-lost": session.Refresh(new(InputIssue.StatusUnavailable), time); break;
        }
        await session.ReadAsync(CancellationToken.None);
        Assert.Equal(Enum.Parse<InputIssue>(issue), session.Current.Issue);
        Assert.Null(session.Current.Axes);
        Assert.Null(session.Current.Stamp);
        Assert.True(hid.Closed > 0);

        hid.Inventory = new(InputIssue.None, [Usb]);
        hid.Report = UsbInput(2, 3);
        hid.BeforeRead = null;
        hid.Timeout = false;
        hid.ReadIssue = InputIssue.None;
        time += Ms(5);
        session.Refresh(target, time);
        await session.ReadAsync(CancellationToken.None);
        Assert.Equal(new TriggerAxes(2, 3), session.Current.Axes);
        Assert.True(session.Current.Stamp?.Generation > original);
    }

    [Fact]
    public async Task APressBetweenConsumerFramesChangesTheReleaseGeneration()
    {
        var hid = new FixtureHid(Usb);
        long time = Ms(10);
        using var session = new TriggerInputSession(hid, clock: () => time);
        session.Refresh(Target(Connection.Usb), 0);
        await session.ReadAsync(CancellationToken.None);
        long first = session.Current.Stamp!.Value.Generation;
        time += Ms(4);
        hid.Report = UsbInput(13, 0);
        await session.ReadAsync(CancellationToken.None);
        time += Ms(4);
        hid.Report = UsbInput(12, 0);
        await session.ReadAsync(CancellationToken.None);
        Assert.True(session.Current.Stamp?.Generation > first);
    }

    [Fact]
    public void OnlyThirtyMillisecondsOfFreshReleasedReportsCanEscalateTheTrigger()
    {
        var output = new OutputScheduler(true, requirePhysicalInput: true);
        var frames = new CompanionFrames();
        var lease = new Lease(0, companion: true);
        var game = WindowsControl.Classify(new(1, 0, TelemetryIssue.None), true);
        Accept(0, game, Unknown(), TriggerSetting.Normal);
        output.MarkSent(output.Pending(0), 0, null);

        Accept(40, game, Released(40, 1), Resistance);
        Accept(65, game, Released(40, 1), Resistance);
        Assert.Null(output.Pending(Ms(68)).Left); // A repeated read is still one report.
        Accept(69, game, Released(69, 1), Resistance);
        Assert.Null(output.Pending(Ms(70)).Left); // Pending time does not add unobserved release time.
        Accept(70, game, Released(70, 1), Resistance);
        var change = output.Pending(Ms(70));
        Assert.Equal(Resistance, change.Left);
        Assert.Null(change.Right); // R2=13 throughout.
        Assert.Equal(Ms(110), change.FreshUntil);
        Assert.Null(output.Pending(Ms(110)).Left); // No escalation after the actual report expired.

        Accept(111, game, Unknown(), Resistance);
        Assert.Null(output.Pending(Ms(111)).Left);
        Accept(120, game, Released(120, 2), Resistance);
        Accept(149, game, Released(149, 2), Resistance);
        Assert.Null(output.Pending(Ms(149)).Left);
        // A press or failed read in the HID worker can occur between accepted frames.
        Accept(150, game, Released(150, 3), Resistance);
        Accept(179, game, Released(179, 3), Resistance);
        Assert.Null(output.Pending(Ms(179)).Left);
        Accept(180, game, Released(180, 3), Resistance);
        Assert.Equal(Resistance, output.Pending(Ms(180)).Left);

        Assert.Null(WindowsControl.WithInput(WindowsControl.Classify(new(1, 1, TelemetryIssue.None), true),
            Released(180, 3), Ms(180), Ms(180)).LeftInput);
        Assert.Null(WindowsControl.WithInput(WindowsControl.Classify(new(1, 0, TelemetryIssue.None), false),
            Released(180, 3), Ms(180), Ms(180)).LeftInput);
        Assert.Null(WindowsControl.WithInput(game, Released(180, 3), Ms(220), Ms(220)).LeftInput);

        void Accept(int ms, ControlState state, TriggerInputSnapshot reading, TriggerSetting desired)
        {
            var control = WindowsControl.WithInput(state, reading, Ms(ms), Ms(ms));
            var decision = new CompanionDecision(DecisionState.Active, new(desired, desired, default, default, true, true));
            var frame = frames.Active(decision, control, Ms(ms));
            Assert.True(lease.Accept(frame, Ms(ms)));
            output.Accept(frame);
        }

        static TriggerInputSnapshot Released(int ms, long generation) => new(InputIssue.None, Paired: true,
            Axes: new TriggerAxes(12, 13), Stamp: new(generation, Ms(ms), Ms(ms + 40)));
        static TriggerInputSnapshot Unknown() => new(InputIssue.AccessDenied);
    }

    [Fact]
    public void LiveSchedulerRejectsSyntheticAndLegacyReleaseInputs()
    {
        var dsz = new OutputScheduler(true, requirePhysicalInput: true);
        var legacy = new OutputScheduler(false, requirePhysicalInput: true);
        foreach (int ms in new[] { 10, 41, 72 })
        {
            dsz.Accept(new(ms, Ms(ms), FrameKind.Active, Resistance, Resistance, 0, 0, null));
            legacy.Accept(new(ms, Ms(ms), FrameKind.Active, Resistance, Resistance, 0, 0, null,
                InputStamp: new(1, Ms(ms), Ms(ms + 40))));
        }
        Assert.True(dsz.Pending(Ms(72)).IsEmpty);
        Assert.True(legacy.Pending(Ms(72)).IsEmpty);
    }

    [Fact]
    public async Task ZeroForceTargetQueryUsesOnlyStatusAndLegacySendsNothing()
    {
        using var receiver = EphemeralReceiver(out int port);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var dsz = new FixtureResolver(port, Backend.Dsz);
        var reply = AnswerStatusAsync(receiver, Wire(Connection.Usb, Address), deadline.Token);
        var result = await InputCheckCommand.QueryTargetAsync(dsz, port, Backend.Dsz, 3, deadline.Token);
        await reply;
        Assert.Equal(Target(Connection.Usb), result);
        var legacy = new FixtureResolver(port, Backend.Legacy);
        Assert.Equal(InputIssue.LegacyHasNoIdentity,
            (await InputCheckCommand.QueryTargetAsync(legacy, port, Backend.Legacy, null, deadline.Token)).Issue);
        Assert.Equal(InputIssue.BackendUnverified,
            (await InputCheckCommand.QueryTargetAsync(legacy, port, Backend.Dsz, 3, deadline.Token)).Issue);
        Assert.False(receiver.Poll(20_000, SelectMode.SelectRead));
    }

    [Fact]
    public async Task LiveHostAttestsTheExactDszTargetOnThePipeWithoutOutputBeforeAnActiveFrame()
    {
        using var receiver = EphemeralReceiver(out int port);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        string pipeName = LocalPipe.UniqueName();
        var resolver = new FixtureResolver(port, Backend.Dsz);
        var reply = AnswerStatusAsync(receiver, Wire(Connection.Usb, Address), deadline.Token);
        var run = OutputHost.RunAsync(pipeName, port, Backend.Dsz, 3, resolver,
            companion: true, expectedOwner: ListenerStamp.From(resolver.Owner));
        using var pipe = LocalPipe.Connect(pipeName);
        await pipe.ConnectAsync(deadline.Token);
        Assert.True(await LocalPipe.WaitReadyAsync(pipe, deadline.Token));
        var bound = await LocalPipe.ReadInputTargetAsync(pipe, Backend.Dsz, deadline.Token);
        var key = LocalPipe.InputIdentityKey(pipeName);
        Assert.Equal(Target(Connection.Usb, key: key).Target, bound);
        Assert.NotEqual(Target(Connection.Usb).Target!.Identity, bound!.Identity);
        Assert.Equal(DualSenseReports.PairingIdentity(Connection.Usb, UsbFeature(), key), bound.Identity);
        await reply;
        await LocalPipe.WriteAsync(pipe, new(1, Monotonic.Now, FrameKind.Stop, default, default, null, null, null), deadline.Token);
        var host = await run.WaitAsync(deadline.Token);
        Assert.Equal(CleanupState.NotNeeded, host.Cleanup);
        Assert.Equal(0, host.TriggerPackets + host.PcmPulses + host.RumblePulses);
    }

    private static long Ms(int value) => value * Monotonic.Millisecond;
    private static byte[] UsbInput(byte left, byte right) => [1, 0, 0, 0, 0, left, right, ..new byte[57]];
    private static byte[] UsbFeature() => [9, 0x14, 0x0e, 0x0b, 0x10, 0x23, 0x02, ..new byte[57]];

    // Independently generated CRC32 using an A1 input/A3 feature prefix and little-endian storage.
    private static byte[] BluetoothInput() => [0x31, 0, 0, 0, 0, 77, 12, 13, ..new byte[66], 0xf8, 0x2a, 0x72, 0x75];
    private static byte[] BluetoothFeature() =>
        [.. Convert.FromHexString("09140E0B1023020000009012345678FE5D5A238B"), ..new byte[44]];

    private static InputTargetResult Target(Connection connection, string mac = Address, byte[]? key = null) =>
        new(InputIssue.None, InputTarget.From(DszStatusParser.Parse(Wire(connection, mac), key)!.Select(3)!));

    private static byte[] Wire(Connection connection, string mac) =>
        Encoding.UTF8.GetBytes($$"""{"Status":"OK","isControllerConnected":true,"Devices":[{"Index":3,"ConnectionType":{{(int)connection}},"DeviceType":0,"MacAddress":"{{mac}}","IsSupportAT":true}]}""");

    private static Socket EphemeralReceiver(out int port)
    {
        var receiver = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp) { ExclusiveAddressUse = true };
        receiver.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        port = ((IPEndPoint)receiver.LocalEndPoint!).Port;
        Assert.NotEqual(CommandOptions.DefaultPort, port);
        return receiver;
    }

    private static async Task AnswerStatusAsync(Socket receiver, byte[] status, CancellationToken token)
    {
        byte[] packet = new byte[1024];
        var request = await receiver.ReceiveFromAsync(packet.AsMemory(), SocketFlags.None, new IPEndPoint(IPAddress.Any, 0), token);
        Assert.Equal(Protocol.Packet(Protocol.Status()), packet[..request.ReceivedBytes]);
        await receiver.SendToAsync(status, SocketFlags.None, request.RemoteEndPoint, token);
    }

    private sealed class FixtureResolver(int port, Backend backend) : IEndpointResolver
    {
        public EndpointIdentity Owner { get; } = new(port, backend, 1, 1, "fixture", new(0, 4, 28), false);
        public OwnerObservation Resolve(int queriedPort) => queriedPort == port ? new(OwnerState.Verified, Owner) : new(OwnerState.Closed);
    }

    private sealed class FixtureHid(HidCollection collection) : ITriggerHid
    {
        public HidInventory Inventory { get; set; } = new(InputIssue.None, [collection]);
        public InputIssue OpenIssue { get; set; }
        public InputIssue ReadIssue { get; set; }
        public byte[]? Feature { get; set; }
        public byte[] Report { get; set; } = UsbInput(0, 0);
        public bool Timeout { get; set; }
        public Action? BeforeRead { get; set; }
        public int Opened { get; private set; }
        public int Closed { get; private set; }
        public int LastCollections { get; private set; }

        public HidInventory Discover() => Inventory;

        public HidOpen Open(IReadOnlyList<HidCollection> collections, byte[]? key)
        {
            Opened++;
            LastCollections = collections.Count;
            if (OpenIssue != InputIssue.None)
                return new(OpenIssue);
            var transport = collections[0].Connection;
            var feature = Feature ?? (transport == Connection.Usb ? UsbFeature() : BluetoothFeature());
            return new(InputIssue.None, new FixtureReports(this, transport), DualSenseReports.PairingIdentity(transport, feature, key));
        }

        private sealed class FixtureReports(FixtureHid source, Connection transport) : IHidReports
        {
            public ValueTask<HidReading> ReadAsync(CancellationToken token)
            {
                source.BeforeRead?.Invoke();
                if (source.Timeout)
                    return WaitWithoutReport(token);
                var axes = DualSenseReports.Decode(transport, source.Report);
                if (source.ReadIssue != InputIssue.None)
                    return ValueTask.FromResult(new HidReading(source.ReadIssue));
                return ValueTask.FromResult(axes.HasValue ? new HidReading(InputIssue.None, axes) : new(InputIssue.InvalidReport));
            }

            private static async ValueTask<HidReading> WaitWithoutReport(CancellationToken token)
            {
                await Task.Delay(System.Threading.Timeout.InfiniteTimeSpan, token);
                return new(InputIssue.NoReport);
            }

            public void Dispose() => source.Closed++;
        }
    }
}
