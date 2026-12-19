using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace NightreignDualSense;

internal enum TriggerSide { Left = 1, Right = 2 }
internal enum TriggerMode { Normal = 0, Resistance = 13, Bow = 14, Weapon = 16, Vibration = 17 }

internal readonly record struct TriggerSetting(TriggerMode Mode, int Start, int End, int Force, int Snap)
{
    public static TriggerSetting Normal => default;
    public static TriggerSetting Resistance(int start, int force) =>
        new TriggerSetting(TriggerMode.Resistance, start, 0, force, 0).Clipped();
    public static TriggerSetting Bow(int start, int end, int force, int snap) =>
        new TriggerSetting(TriggerMode.Bow, start, end, force, snap).Clipped();

    public static TriggerSetting Weapon(int start, int end, int force) =>
        new TriggerSetting(TriggerMode.Weapon, start, end, force, 0).Clipped();

    // Mode 17 uses Force for amplitude and Snap for frequency in Hz on the existing wire record.
    public static TriggerSetting Vibration(int start, int amplitude, int frequency) =>
        new TriggerSetting(TriggerMode.Vibration, start, 0, amplitude, frequency).Clipped();

    internal bool IsNormal => Mode == TriggerMode.Normal;
    internal bool IsValid => Mode is TriggerMode.Normal or TriggerMode.Resistance or TriggerMode.Bow or TriggerMode.Weapon or TriggerMode.Vibration;

    public TriggerSetting Clipped()
    {
        int force = Math.Clamp(Force, 0, 8);
        if (Mode == TriggerMode.Vibration && force > 0 && Snap > 0)
            return new(Mode, Math.Clamp(Start, 1, 9), 0, force, Math.Min(Snap, 255));
        if (Mode == TriggerMode.Resistance && force > 0)
            return new(Mode, Math.Clamp(Start, 0, 9), 0, force, 0);
        if (Mode == TriggerMode.Bow && force > 0 && Snap > 0)
        {
            int start = Math.Clamp(Start, 0, 7);
            return new(Mode, start, Math.Clamp(End, start + 1, 8), force, Math.Clamp(Snap, 1, 8));
        }
        if (Mode == TriggerMode.Weapon && force > 0)
        {
            int start = Math.Clamp(Start, 2, 7);
            return new(Mode, start, Math.Clamp(End, start + 1, 8), force, 0);
        }
        return Normal;
    }

    public bool SafeWhileHeld(TriggerSetting applied) => IsNormal ||
        (Mode == applied.Mode && Start == applied.Start && End == applied.End
         && Force <= applied.Force && (Mode == TriggerMode.Vibration ? Snap == applied.Snap : Snap <= applied.Snap));
}

internal readonly record struct Instruction(
    [property: JsonPropertyName("type")] int Type,
    [property: JsonPropertyName("parameters")] int[] Parameters);

internal static class Protocol
{
    public static byte[] Packet(params Instruction[] instructions) =>
        JsonSerializer.SerializeToUtf8Bytes(new { instructions });

    public static Instruction Status() => new(0, []);
    public static Instruction RestoreProfile(int index) => new(7, [Specific(index)]);

    public static Instruction Trigger(int index, TriggerSide side, TriggerSetting setting)
    {
        int controller = Specific(index);
        int trigger = side is TriggerSide.Left or TriggerSide.Right ? (int)side
            : throw new ArgumentOutOfRangeException(nameof(side));
        if (!setting.IsValid)
            throw new ArgumentOutOfRangeException(nameof(setting));
        setting = setting.Clipped();
        int mode = (int)setting.Mode;
        return new Instruction(1, setting.Mode switch
        {
            TriggerMode.Resistance => [controller, trigger, mode, setting.Start, setting.Force],
            TriggerMode.Bow => [controller, trigger, mode, setting.Start, setting.End, setting.Force, setting.Snap],
            TriggerMode.Vibration => [controller, trigger, mode, setting.Start, setting.Force, setting.Snap],
            TriggerMode.Weapon => [controller, trigger, mode, setting.Start, setting.End, setting.Force],
            _ => [controller, trigger, mode]
        });
    }

    public static Instruction[] NeutralPair(int index) =>
        [Trigger(index, TriggerSide.Left, TriggerSetting.Normal), Trigger(index, TriggerSide.Right, TriggerSetting.Normal)];

    public static Instruction Pcm(int index, int left, int right, int hertz, int durationMs) =>
        new(100, [Specific(index), Math.Clamp(left, 0, 100), Math.Clamp(right, 0, 100),
            Math.Clamp(hertz, 20, 1200), Math.Clamp(durationMs, 5, 5000)]);

    public static Instruction Rumble(int index, int heavy, int light, int durationMs) =>
        new(101, [Specific(index), Math.Clamp(heavy, 0, 255), Math.Clamp(light, 0, 255),
            Math.Clamp(durationMs, 10, 10000)]);

    private static int Specific(int index) => index >= 0 ? index : throw new ArgumentOutOfRangeException(nameof(index));
}

internal enum Connection { Usb, Bluetooth }
internal enum PulseRoute { Unavailable, Pcm, UsbRumble, UnconfirmedPcmRumble }

internal sealed record DszDevice(int Index, Connection Connection, int Model, bool SupportsTriggers,
    bool? HapticsActive, int? InputHz, int? StreamHz, long? StreamPackets, int? BatteryLevel)
{
    // The keyed digest is used only for equality within a process or its current companion session.
    internal string? Identity { get; init; }
    public PulseRoute Route => Connection == Connection.Usb ? PulseRoute.UsbRumble
        : HapticsActive == true ? PulseRoute.Pcm : PulseRoute.UnconfirmedPcmRumble;
}

internal sealed record DszStatus(IReadOnlyList<DszDevice> Devices)
{
    public DszDevice? Select(int? requestedIndex)
    {
        var device = requestedIndex is int index ? Devices.SingleOrDefault(item => item.Index == index)
            : Devices.Count == 1 ? Devices[0] : null;
        if (device is null || !device.SupportsTriggers || device.Identity is null)
            return null;
        return Devices.Count(item => SameDevice(item, device)) == 1 ? device : null;
    }

    public DszDevice? Confirm(DszDevice selected)
    {
        var device = Select(selected.Index);
        return device is not null && SameDevice(device, selected) ? device : null;
    }

    private static bool SameDevice(DszDevice a, DszDevice b) =>
        a.Identity == b.Identity && a.Connection == b.Connection && a.Model == b.Model;
}

internal static class DszStatusParser
{
    public const int MaxBytes = 16384;
    private const int MaxDevices = 32;
    private static readonly byte[] IdentitySalt = RandomNumberGenerator.GetBytes(32);

    public static DszStatus? Parse(ReadOnlyMemory<byte> bytes, byte[]? identityKey = null)
    {
        if (bytes.Length is 0 or > MaxBytes)
            return null;
        try
        {
            using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 12 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || Text(root, "Status") != "OK"
                || !root.TryGetProperty("Devices", out var items) || items.ValueKind != JsonValueKind.Array
                || items.GetArrayLength() > MaxDevices || Flag(root, "isControllerConnected") != (items.GetArrayLength() > 0))
                return null;

            var devices = new List<DszDevice>(items.GetArrayLength());
            var indices = new HashSet<int>();
            foreach (var item in items.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object
                    || Integer(item, "Index", MaxDevices - 1) is not int index || !indices.Add(index)
                    || Integer(item, "ConnectionType", 1) is not int connection
                    || Integer(item, "DeviceType", 1) is not int model)
                    return null;

                devices.Add(new DszDevice(index, (Connection)connection, model, Flag(item, "IsSupportAT") == true,
                    Flag(item, "HapticsActive"), Integer(item, "InputHz"), Integer(item, "StreamHz"),
                    Counter(item, "StreamPackets"), Integer(item, "BatteryLevel", 100))
                {
                    Identity = MakeIdentity(Text(item, "MacAddress"), identityKey)
                });
            }
            return new DszStatus(devices);
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    private static string? Text(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool? Flag(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? value.GetBoolean() : null;

    private static long? Counter(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number
        && value.TryGetInt64(out long counter) && counter >= 0 ? counter : null;

    private static int? Integer(JsonElement item, string name, int max = int.MaxValue) =>
        Counter(item, name) is long number && number <= max ? (int)number : null;

    private static string? MakeIdentity(string? mac, byte[]? identityKey)
    {
        if (mac is null || mac.Length is not (12 or 17))
            return null;
        Span<byte> digits = stackalloc byte[12];
        char separator = mac.Length == 17 ? mac[2] : '\0';
        if (mac.Length == 17 && separator is not (':' or '-'))
            return null;
        for (int i = 0; i < digits.Length; i++)
        {
            int offset = i + (separator == '\0' ? 0 : i / 2);
            if (!char.IsAsciiHexDigit(mac[offset])
                || (separator != '\0' && i > 0 && i % 2 == 0 && mac[offset - 1] != separator))
                return null;
            digits[i] = (byte)char.ToUpperInvariant(mac[offset]);
        }
        return HashAddressDigits(digits, identityKey);
    }

    internal static string? HashAddress(ReadOnlySpan<byte> address, byte[]? identityKey)
    {
        if (address.Length != 6)
            return null;
        Span<byte> digits = stackalloc byte[12];
        ReadOnlySpan<byte> hex = "0123456789ABCDEF"u8;
        for (int i = 0; i < address.Length; i++)
        {
            digits[i * 2] = hex[address[i] >> 4];
            digits[i * 2 + 1] = hex[address[i] & 0xf];
        }
        return HashAddressDigits(digits, identityKey);
    }

    private static string? HashAddressDigits(ReadOnlySpan<byte> digits, byte[]? identityKey) =>
        digits.IndexOfAnyExcept((byte)'0') < 0 || digits.IndexOfAnyExcept((byte)'F') < 0 ? null
            : Convert.ToHexString(HMACSHA256.HashData(identityKey ?? IdentitySalt, digits));
}

internal enum SendResult { Sent, OwnerUnavailable, TransportError, UnsupportedInstruction, LeaseExpired, StaleOutput }
internal enum StatusState { Replied, TimedOut, Invalid, OwnerUnavailable, TransportError, NotApplicable }
internal readonly record struct StatusResult(StatusState State, DszStatus? Status = null);

internal sealed class GuardedUdp(BoundEndpoint endpoint, byte[]? identityKey = null) : IDisposable
{
    private static readonly byte[] StatusRequest = Protocol.Packet(Protocol.Status());
    internal static void Warmup()
    {
        _ = StatusRequest.Length;
        _ = Protocol.Packet(Protocol.NeutralPair(0));
        _ = DszStatusParser.Parse("""{"Status":"OK","isControllerConnected":true,"Devices":[{"Index":0,"MacAddress":"02:00:00:00:00:01","DeviceType":0,"ConnectionType":0,"IsSupportAT":true}]}"""u8.ToArray());
    }
    private readonly IPEndPoint destination = new(IPAddress.Loopback, endpoint.Owner.Port);
    private Socket? output;

    public SendResult Send(Instruction[] instructions, long deadline = long.MaxValue, long freshUntil = long.MaxValue)
    {
        if (instructions.Length == 0 || instructions.Any(instruction =>
            instruction.Type != 1 && (endpoint.Owner.Backend != Backend.Dsz || instruction.Type is not (7 or 100 or 101))))
            return SendResult.UnsupportedInstruction;
        byte[] packet = Protocol.Packet(instructions);
        try
        {
            output ??= OpenSocket();
            return SendVerified(output, packet, deadline, freshUntil);
        }
        catch (SocketException)
        {
            return SendResult.TransportError;
        }
    }

    public async Task<StatusResult> QueryAsync(TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        if (endpoint.Owner.Backend != Backend.Dsz)
            return new(StatusState.NotApplicable);
        try
        {
            // DSZ replies to every packet. A new connected socket keeps earlier effect replies out of this query.
            using var socket = OpenSocket();
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(timeout);
            if (deadline.IsCancellationRequested)
                return new(StatusState.TimedOut);

            var sent = SendVerified(socket, StatusRequest);
            if (sent != SendResult.Sent)
                return new(sent == SendResult.OwnerUnavailable ? StatusState.OwnerUnavailable : StatusState.TransportError);

            byte[] bytes = new byte[DszStatusParser.MaxBytes + 1];
            int count = await socket.ReceiveAsync(bytes.AsMemory(), SocketFlags.None, deadline.Token);
            var status = DszStatusParser.Parse(bytes.AsMemory(0, count), identityKey);
            return status is null ? new(StatusState.Invalid) : new(StatusState.Replied, status);
        }
        catch (OperationCanceledException)
        {
            return new(StatusState.TimedOut);
        }
        catch (SocketException error)
        {
            return new(error.SocketErrorCode == SocketError.MessageSize ? StatusState.Invalid : StatusState.TransportError);
        }
    }

    private SendResult SendVerified(Socket socket, byte[] packet, long deadline = long.MaxValue, long freshUntil = long.MaxValue)
    {
        if (!endpoint.Revalidate())
            return SendResult.OwnerUnavailable;
        long now = Monotonic.Now;
        if (now >= deadline)
            return SendResult.LeaseExpired;
        if (now >= freshUntil)
            return SendResult.StaleOutput;
        return socket.Send(packet) == packet.Length ? SendResult.Sent : SendResult.TransportError;
    }

    private Socket OpenSocket()
    {
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp) { Blocking = false };
        try
        {
            socket.Connect(destination);
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    public void Dispose() => output?.Dispose();
}
