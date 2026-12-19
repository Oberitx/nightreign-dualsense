using System.Text;

namespace NightreignDualSense.Tests;

public sealed class ProtocolTests
{
    [Fact]
    public void VibrationUsesLegacyCompatibleZonesAndStopsOnZero()
    {
        Assert.Equal([0, 2, 17, 6, 5, 60], Protocol.Trigger(0, TriggerSide.Right, TriggerSetting.Vibration(6, 5, 60)).Parameters);
        Assert.Equal([1, 1, 17, 1, 8, 255], Protocol.Trigger(1, TriggerSide.Left, new(TriggerMode.Vibration, -1, 3, 10, 300)).Parameters);
        Assert.Equal(new TriggerSetting(TriggerMode.Vibration, 9, 0, 1, 1), TriggerSetting.Vibration(10, 1, 1));
        Assert.Equal(TriggerSetting.Normal, TriggerSetting.Vibration(6, 0, 60));
        Assert.Equal(TriggerSetting.Normal, TriggerSetting.Vibration(6, 5, 0));
    }

    [Fact]
    public void WeaponClipsToAnOrderedSpanAndZeroForceReleases()
    {
        Assert.Equal(new[] { 2, 2, 16, 2, 5, 2 },
            Protocol.Trigger(2, TriggerSide.Right, TriggerSetting.Weapon(2, 5, 2)).Parameters);
        Assert.Equal(new TriggerSetting(TriggerMode.Weapon, 2, 3, 1, 0), TriggerSetting.Weapon(-1, 0, 1));
        Assert.Equal(new TriggerSetting(TriggerMode.Weapon, 7, 8, 8, 0), TriggerSetting.Weapon(10, 99, 15));
        Assert.Equal(TriggerSetting.Normal, TriggerSetting.Weapon(2, 5, 0));
    }

    [Fact]
    public void DszWireFormatUsesNumericFieldsAndSpecificIndex()
    {
        Check(Protocol.Status(), """{"instructions":[{"type":0,"parameters":[]}]}""");
        Check(Protocol.Trigger(2, TriggerSide.Left, TriggerSetting.Normal),
            """{"instructions":[{"type":1,"parameters":[2,1,0]}]}""");
        Check(Protocol.Trigger(2, TriggerSide.Right, TriggerSetting.Resistance(4, 6)),
            """{"instructions":[{"type":1,"parameters":[2,2,13,4,6]}]}""");
        Check(Protocol.Trigger(2, TriggerSide.Left, TriggerSetting.Bow(3, 7, 5, 6)),
            """{"instructions":[{"type":1,"parameters":[2,1,14,3,7,5,6]}]}""");
        Check(Protocol.Pcm(2, 22, 30, 200, 45), """{"instructions":[{"type":100,"parameters":[2,22,30,200,45]}]}""");
        Check(Protocol.Rumble(2, 86, 152, 63), """{"instructions":[{"type":101,"parameters":[2,86,152,63]}]}""");
        Check(Protocol.RestoreProfile(2), """{"instructions":[{"type":7,"parameters":[2]}]}""");
        Assert.Throws<ArgumentOutOfRangeException>(() => Protocol.RestoreProfile(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => Protocol.Trigger(1, (TriggerSide)0, TriggerSetting.Normal));
    }

    [Fact]
    public void WireClippingAndBenchDurationAreSeparate()
    {
        Assert.Equal(new[] { 1, 1, 13, 9, 8 },
            Protocol.Trigger(1, TriggerSide.Left, TriggerSetting.Resistance(40, 19)).Parameters);
        Assert.Equal(new[] { 1, 2, 14, 7, 8, 8, 8 },
            Protocol.Trigger(1, TriggerSide.Right, TriggerSetting.Bow(90, -20, 45, 55)).Parameters);
        Assert.Equal(TriggerSetting.Normal, TriggerSetting.Bow(1, 6, 5, 0));
        Assert.Equal(TriggerSetting.Normal, TriggerSetting.Resistance(3, -5));
        Assert.Equal(new[] { 1, 0, 100, 20, 5000 }, Protocol.Pcm(1, -10, 111, -10, 9000).Parameters);
        Assert.Equal(new[] { 1, 100, 0, 1200, 5 }, Protocol.Pcm(1, 111, -10, 1300, 1).Parameters);
        Assert.Equal(new[] { 1, 0, 255, 10000 }, Protocol.Rumble(1, -20, 901, 20000).Parameters);
        Assert.Equal(new[] { 1, 255, 0, 10 }, Protocol.Rumble(1, 400, -1, 0).Parameters);
        var unbounded = new PulseRequest(1, PulsePriority.Impact, 110, -3, 1300, 400, -5, 5000);
        Assert.Equal(new[] { 1, 100, 0, 1200, 200 }, unbounded.For(1, PulseRoute.Pcm).Parameters);
        Assert.Equal(new[] { 1, 255, 0, 200 }, unbounded.For(1, PulseRoute.UsbRumble).Parameters);
    }

    [Fact]
    public void LegacyNeutralUsesBothSidesInOnePacket()
    {
        const string expected = """{"instructions":[{"type":1,"parameters":[0,1,0]},{"type":1,"parameters":[0,2,0]}]}""";
        Assert.Equal(expected, Encoding.UTF8.GetString(Protocol.Packet(Protocol.NeutralPair(0))));
    }

    [Theory]
    [InlineData(0, true, (int)PulseRoute.UsbRumble)]
    [InlineData(1, true, (int)PulseRoute.Pcm)]
    [InlineData(1, false, (int)PulseRoute.UnconfirmedPcmRumble)]
    [InlineData(1, null, (int)PulseRoute.UnconfirmedPcmRumble)]
    public void DeviceStatusSelectsRumbleWithoutConfirmedBluetoothPcm(int link, bool? active, int expected)
    {
        var status = Status(Device(0, link, active));
        var selected = Assert.IsType<DszDevice>(status.Select(null));
        Assert.Equal((PulseRoute)expected, selected.Route);
        Assert.Equal(249, selected.InputHz);
        Assert.Equal(333, selected.StreamHz);
        Assert.Equal(91, selected.StreamPackets);
        Assert.Equal(68, selected.BatteryLevel);
    }

    [Fact]
    public void DeviceSelectionFailsClosedOnAmbiguityDisconnectAndIndexReplacement()
    {
        string left = Device(0, 1, true, "02:00:00:00:00:01");
        string right = Device(1, 1, true, "02:00:00:00:00:02");
        var both = Status(left, right);
        Assert.Null(both.Select(null));
        var prior = Assert.IsType<DszDevice>(both.Select(1));
        Assert.Null(Status().Confirm(prior));
        Assert.Null(Status(left).Confirm(prior));
        Assert.Null(Status(Device(0, 1, true, "02:00:00:00:00:02"),
            Device(1, 1, true, "02:00:00:00:00:01")).Confirm(prior));
        Assert.Null(Status(Device(1, 0, true, "02:00:00:00:00:02")).Confirm(prior));
        Assert.Null(Status(Device(0, 1, true, "02:00:00:00:00:02"), right).Select(1));
        Assert.NotNull(Status(Device(1, 1, false, "02-00-00-00-00-02")).Confirm(prior));
        Assert.NotNull(Status(Device(1, 0, true, "02:00:00:00:00:01")).Select(1)); // A fresh selection can reconnect.
        Assert.Null(Status(Device(1, 1, true, "00:00:00:00:00:00")).Select(1));
    }

    [Theory]
    [InlineData("")]
    [InlineData("{unparseable")]
    [InlineData("""{"Status":"OK","isControllerConnected":true,"Devices":[]}""")]
    [InlineData("""{"Status":"OK","isControllerConnected":false,"Devices":{}}""")]
    [InlineData("""{"Status":"OK","isControllerConnected":true,"Devices":[{"Index":0,"ConnectionType":3,"DeviceType":0}]}""")]
    [InlineData("""{"Status":"OK","isControllerConnected":true,"Devices":[{"Index":0,"ConnectionType":1,"DeviceType":0},{"Index":0,"ConnectionType":1,"DeviceType":0}]}""")]
    public void InvalidStatusCannotSelectADevice(string raw)
    {
        Assert.Null(DszStatusParser.Parse(Encoding.UTF8.GetBytes(raw)));
    }

    private static void Check(Instruction instruction, string expected) =>
        Assert.Equal(expected, Encoding.UTF8.GetString(Protocol.Packet(instruction)));

    private static DszStatus Status(params string[] devices)
    {
        string connected = devices.Length > 0 ? "true" : "false";
        return Assert.IsType<DszStatus>(DszStatusParser.Parse(Encoding.UTF8.GetBytes(
            $$"""{"Status":"OK","TimeReceived":"2026-12-09T00:00:00Z","isControllerConnected":{{connected}},"Devices":[{{string.Join(",", devices)}}]}""")));
    }

    private static string Device(int index, int link, bool? active, string id = "02:00:00:00:00:03")
    {
        string haptics = active is bool on ? (on ? "true" : "false") : "null";
        return $$"""{"Index":{{index}},"MacAddress":"{{id}}","DeviceType":0,"ConnectionType":{{link}},"IsSupportAT":true,"HapticsActive":{{haptics}},"InputHz":249,"StreamHz":333,"StreamPackets":91,"BatteryLevel":68}""";
    }
}
