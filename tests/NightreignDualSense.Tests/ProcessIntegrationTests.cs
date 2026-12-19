using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using Xunit.Abstractions;

namespace NightreignDualSense.Tests;

public sealed class ProcessIntegrationTests(ITestOutputHelper output)
{
    [Fact]
    public async Task ColdCompanionPipeReachesRealOutputEntryAndCleansUp()
    {
        var (exit, transcript, errors) = await RunAppAsync("__fixture-companion-cold");
        output.WriteLine(transcript);
        Assert.True(exit == 0, errors + Environment.NewLine + transcript);
        Assert.Contains("first=Active/1", transcript);
        Assert.Contains("end=CleanStop, cleanup=Sent", transcript);
    }

    [Theory]
    [InlineData("connect", "pipe connection timed out")]
    [InlineData("ready", "host ready handshake timed out")]
    [InlineData("route", "input route handshake timed out")]
    [InlineData("invalid-route", "input route handshake failed (InvalidDataException)")]
    [InlineData("finish", "finish timed out waiting for host")]
    [InlineData("write", "pipe write timed out")]
    [InlineData("early", "host ended before finish")]
    public async Task CompanionReportsFailureStageAndFails(string phase, string expected)
    {
        var (exit, _, errors) = await RunAppAsync("__fixture-companion-fault", phase);
        Assert.Equal(2, exit);
        Assert.Contains(expected, errors);
    }

    [Fact]
    public async Task CompanionStopIsNotReportedAsTimeout()
    {
        var (exit, _, errors) = await RunAppAsync("__fixture-companion-fault", "cancel");
        Assert.Equal(0, exit);
        Assert.DoesNotContain("timed out", errors);
    }

    [Fact]
    public async Task IndependentProcessRelievesBothBackendsAfterAForcedProducerKill()
    {
        var (exitCode, transcript, errors) = await RunAppAsync("verify-mock");
        output.WriteLine(transcript);
        Assert.True(exitCode == 0, errors + Environment.NewLine + transcript);
        Assert.Contains("Bluetooth/Kill: PipeClosed, Sent", transcript);
        Assert.Contains("Legacy/Kill: PipeClosed, Sent", transcript);
        Assert.Contains("Usb/Stall: LeaseExpired, Sent", transcript);
        Assert.Contains("Idle/Clean: CleanStop, Sent", transcript);
        Assert.Contains("Replacement/Clean: OwnerLost, OwnerUnavailable", transcript);
        Assert.Contains("Disconnect/Clean: DeviceLost, DeviceUnverified", transcript);
    }

    [Fact]
    public async Task CompanionHostCleansUpOnKillStaleMenuAndExitWithinMockBounds()
    {
        var (exitCode, transcript, errors) = await RunAppAsync("verify-companion-mock");
        output.WriteLine(transcript);
        Assert.True(exitCode == 0, errors + Environment.NewLine + transcript);
        Assert.Contains("Bluetooth/Kill: PipeClosed, Sent", transcript);
        Assert.Contains("Legacy/Kill: PipeClosed, Sent", transcript);
        Assert.Contains("Usb/Stall: LeaseExpired, Sent", transcript);
        Assert.Contains("Idle/Clean: CleanStop, Sent", transcript);
        Assert.Contains("Bluetooth/MenuRecovery: CleanStop, Sent", transcript);
        Assert.Contains("Legacy/MenuRecovery: CleanStop, Sent", transcript);
        Assert.Contains("Replacement/Clean: OwnerLost, OwnerUnavailable", transcript);
        Assert.Contains("Disconnect/Clean: DeviceLost, DeviceUnverified", transcript);
    }

    [Theory]
    [InlineData("dsz")]
    [InlineData("legacy")]
    public async Task BenchReportsItsIndependentHostsRefusalWithoutSendingToAnUnknownListener(string backend)
    {
        using var sink = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp)
        {
            ExclusiveAddressUse = true
        };
        sink.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        int port = ((IPEndPoint)sink.LocalEndPoint!).Port;
        Assert.NotEqual(CommandOptions.DefaultPort, port);
        var (exitCode, transcript, _) = await RunAppAsync("bench", "--backend", backend, "--confirm-released",
            "--port", port.ToString(CultureInfo.InvariantCulture));
        Assert.Equal(2, exitCode);
        Assert.Contains("end=StartupRejected owner=Unknown status=NotApplicable cleanup=NotNeeded", transcript);
        using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(80));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            async () => await sink.ReceiveAsync(new byte[1024], SocketFlags.None, timeout.Token));
    }

    private static async Task<(int ExitCode, string Output, string Errors)> RunAppAsync(params string[] args)
    {
        string app = Path.Combine(AppContext.BaseDirectory, "NightreignDualSense.exe");
        Assert.True(File.Exists(app), $"The x64 application host is missing from the test output: {app}");
        var start = new ProcessStartInfo(app)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (string arg in args)
            start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        Task<string> stdout = process.StandardOutput.ReadToEndAsync();
        Task<string> stderr = process.StandardError.ReadToEndAsync();
        try
        {
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(90));
            return (process.ExitCode, await stdout, await stderr);
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(3));
            }
        }
    }
}
