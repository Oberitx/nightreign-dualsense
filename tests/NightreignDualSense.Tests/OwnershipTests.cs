using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;

namespace NightreignDualSense.Tests;

public sealed class OwnershipTests
{
    [Theory]
    [InlineData("0.4.28", "0.4.28.0")]
    [InlineData("0.4.28.0", "0.4.28.0")]
    [InlineData("1.4.9", "1.4.9.0")]
    [InlineData("1.4.9.1", "1.4.9.1")]
    [InlineData("1.4.9-beta", null)]
    [InlineData("1.4", null)]
    public void OnlyMissingZeroRevisionIsNormalized(string raw, string? normalized) =>
        Assert.Equal(normalized, WindowsEndpointResolver.NormalizeVersion(raw)?.ToString());

    [Fact]
    public void WindowsOwnerPidTableFindsBothKindsOfIPv4BindAndAnUnopenedPort()
    {
        using var exact = Receiver(IPAddress.Loopback);
        using var any = Receiver(IPAddress.Any);
        var table = new WindowsUdpTable();
        Assert.Equal(new UdpRow((uint)Environment.ProcessId, false), Assert.Single(table.Read(Port(exact)).Matches));
        Assert.Equal(new UdpRow((uint)Environment.ProcessId, true), Assert.Single(table.Read(Port(any)).Matches));
        int oldPort = Port(exact);
        exact.Dispose();
        var now = table.Read(oldPort);
        Assert.True(now.Readable);
        Assert.Empty(now.Matches);
    }

    [Fact]
    public void UdpRowsHonorAddressAndNetworkByteOrderAndBoundTableSize()
    {
        byte[] table = new byte[40];
        BinaryPrimitives.WriteUInt32LittleEndian(table, 3);
        Row(4, 0x7f000001, 43221, 17);
        Row(16, 0, 43221, 18);
        Row(28, 0x7f000002, 43221, 19);
        Assert.Equal(new[] { new UdpRow(17, false), new UdpRow(18, true) }, WindowsUdpTable.Parse(table, 43221).Matches);
        Assert.Empty(WindowsUdpTable.Parse(table, 1234).Matches);
        Assert.False(WindowsUdpTable.Parse(table.AsSpan(0, 38), 43221).Readable);

        void Row(int offset, uint addr, ushort port, uint pid)
        {
            BinaryPrimitives.WriteUInt32BigEndian(table.AsSpan(offset), addr);
            BinaryPrimitives.WriteUInt16BigEndian(table.AsSpan(offset + 4), port);
            table[offset + 6] = 0xee; // The high word of the native port field is ignored.
            BinaryPrimitives.WriteUInt32LittleEndian(table.AsSpan(offset + 8), pid);
        }
    }

    [Theory]
    [InlineData((int)OwnerState.Closed)]
    [InlineData((int)OwnerState.Unknown)]
    [InlineData((int)OwnerState.Ambiguous)]
    [InlineData((int)OwnerState.Unverifiable)]
    public async Task InvalidatedDszOwnerGetsNeitherProbeNorActuationNorReset(int state)
    {
        using var receiver = Receiver(IPAddress.Loopback);
        var known = NewOwner(Port(receiver));
        var resolver = new MutableResolver(new((OwnerState)state));
        var binding = new BoundEndpoint(resolver, known);
        using var udp = new GuardedUdp(binding);
        Assert.Equal(StatusState.OwnerUnavailable, (await udp.QueryAsync(TimeSpan.FromMilliseconds(100))).State);
        Assert.Equal(SendResult.OwnerUnavailable, udp.Send(Protocol.NeutralPair(1)));
        Assert.Equal(SendResult.OwnerUnavailable, udp.Send([Protocol.RestoreProfile(1)]));
        await RemainsSilentAsync(receiver);
        Assert.Equal((OwnerState)state, binding.State);
    }

    [Fact]
    public async Task RealClosedPortIsRejectedBeforeAnUnopenedPortCanBeProbed()
    {
        using var priorReceiver = Receiver(IPAddress.Loopback);
        int port = Port(priorReceiver);
        priorReceiver.Dispose();
        using var resolver = new WindowsEndpointResolver(null, null);
        Assert.Equal(OwnerState.Closed, resolver.Resolve(port).State);
        var known = NewOwner(port);
        using var udp = new GuardedUdp(new BoundEndpoint(resolver, known));
        Assert.Equal(StatusState.OwnerUnavailable, (await udp.QueryAsync(TimeSpan.FromMilliseconds(100))).State);
        Assert.Equal(SendResult.OwnerUnavailable, udp.Send([Protocol.RestoreProfile(0)]));
    }

    [Fact]
    public async Task PidReuseAndReconnectNeverReviveAnOldLease()
    {
        using var receiver = Receiver(IPAddress.Loopback);
        var previous = NewOwner(Port(receiver));
        var resolver = new MutableResolver(new(OwnerState.Verified, previous));
        using var old = new GuardedUdp(new BoundEndpoint(resolver, previous));
        Assert.Equal(SendResult.Sent, old.Send(Protocol.NeutralPair(1)));
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        Assert.True(await receiver.ReceiveAsync(new byte[1024], SocketFlags.None, deadline.Token) > 0);
        var replacement = previous with { CreationTime = previous.CreationTime + 1 };
        resolver.State = new(OwnerState.Verified, replacement);
        Assert.Equal(SendResult.OwnerUnavailable, old.Send([Protocol.RestoreProfile(1)]));
        resolver.State = new(OwnerState.Verified, previous);
        Assert.Equal(SendResult.OwnerUnavailable, old.Send(Protocol.NeutralPair(1)));

        await RemainsSilentAsync(receiver);
        resolver.State = new(OwnerState.Verified, replacement);
        using var fresh = new GuardedUdp(new BoundEndpoint(resolver, replacement));
        Assert.Equal(SendResult.Sent, fresh.Send(Protocol.NeutralPair(1)));
        Assert.True(await receiver.ReceiveAsync(new byte[1024], SocketFlags.None, deadline.Token) > 0);
    }

    [Fact]
    public async Task LegacyTransportRejectsDszInstructionsWithoutWaitingOnTheReceiver()
    {
        using var receiver = Receiver(IPAddress.Loopback);
        var legacy = NewOwner(Port(receiver)) with { Backend = Backend.Legacy };
        using var udp = new GuardedUdp(new BoundEndpoint(new MutableResolver(new(OwnerState.Verified, legacy)), legacy));
        Assert.Equal(StatusState.NotApplicable, (await udp.QueryAsync(TimeSpan.FromSeconds(10))).State);
        foreach (var command in new[] { Protocol.Status(), Protocol.RestoreProfile(0), Protocol.Pcm(0, 1, 1, 30, 50),
            Protocol.Rumble(0, 1, 1, 50) })
            Assert.Equal(SendResult.UnsupportedInstruction, udp.Send([command]));
        await RemainsSilentAsync(receiver);
    }

    [Fact]
    public async Task FreshnessAndLeaseAreCheckedAtTheDatagramBoundary()
    {
        using var receiver = Receiver(IPAddress.Loopback);
        var owner = NewOwner(Port(receiver));
        using var udp = new GuardedUdp(new BoundEndpoint(new MutableResolver(new(OwnerState.Verified, owner)), owner));
        long past = Monotonic.Now - Monotonic.Millisecond;
        Assert.Equal(SendResult.LeaseExpired, udp.Send(Protocol.NeutralPair(1), deadline: past));
        Assert.Equal(SendResult.StaleOutput, udp.Send([Protocol.Pcm(1, 10, 20, 80, 50)], freshUntil: past));
        await RemainsSilentAsync(receiver);
    }

    private static Socket Receiver(IPAddress address)
    {
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp) { ExclusiveAddressUse = true };
        socket.Bind(new IPEndPoint(address, 0));
        Assert.NotEqual(CommandOptions.DefaultPort, Port(socket));
        return socket;
    }

    private static int Port(Socket socket) => ((IPEndPoint)socket.LocalEndPoint!).Port;

    private static EndpointIdentity NewOwner(int port) =>
        new(port, Backend.Dsz, 9, 100, "unit-test-fixture", new Version(0, 4, 28, 0), false);

    private static async Task RemainsSilentAsync(Socket receiver)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(80));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            async () => await receiver.ReceiveAsync(new byte[1024], SocketFlags.None, timeout.Token));
    }

    private sealed class MutableResolver(OwnerObservation state) : IEndpointResolver
    {
        public OwnerObservation State { get; set; } = state;
        public OwnerObservation Resolve(int port) => State;
    }
}
