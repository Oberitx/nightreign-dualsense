using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace NightreignDualSense;

internal enum Backend { Dsz, Legacy }
internal enum OwnerState { Verified, Closed, Unknown, Ambiguous, Unverifiable, Replaced }

internal sealed record EndpointIdentity(
    int Port, Backend Backend, uint Pid, long CreationTime, string Image, Version Version, bool Wildcard);

internal readonly record struct ListenerStamp(uint Pid, long CreationTime, bool Wildcard)
{
    public static ListenerStamp From(EndpointIdentity owner) => new(owner.Pid, owner.CreationTime, owner.Wildcard);
}

internal readonly record struct OwnerObservation(OwnerState State, EndpointIdentity? Identity = null);

internal interface IEndpointResolver
{
    OwnerObservation Resolve(int port);
}

internal sealed class BoundEndpoint(IEndpointResolver resolver, EndpointIdentity owner)
{
    public EndpointIdentity Owner { get; } = owner;
    public OwnerState State { get; private set; } = OwnerState.Verified;

    public bool Revalidate()
    {
        if (State != OwnerState.Verified)
            return false;

        var current = resolver.Resolve(Owner.Port);
        if (current.State != OwnerState.Verified)
            State = current.State;
        else if (current.Identity != Owner)
            State = OwnerState.Replaced;

        return State == OwnerState.Verified;
    }
}

internal readonly record struct UdpRow(uint Pid, bool Wildcard);
internal sealed record UdpRows(bool Readable, IReadOnlyList<UdpRow> Matches);

internal sealed class WindowsUdpTable
{
    private const uint AfInet = 2;
    private const uint OwnerPid = 1;
    private const uint InsufficientBuffer = 122;
    private const uint MaxTableBytes = 1024 * 1024;

    private byte[] buffer = new byte[4096];

    public UdpRows Read(int port)
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            uint length = (uint)buffer.Length;
            uint result = GetExtendedUdpTable(buffer, ref length, false, AfInet, OwnerPid, 0);
            if (result == 0)
                return Parse(buffer, port);
            if (result != InsufficientBuffer || length <= buffer.Length || length > MaxTableBytes)
                break;
            buffer = new byte[(int)length];
        }

        return new(false, []);
    }

    internal static UdpRows Parse(ReadOnlySpan<byte> bytes, int port)
    {
        const int headerLength = 4;
        const int rowLength = 12;
        if (bytes.Length < headerLength)
            return new(false, []);
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(bytes);
        if (count > (bytes.Length - headerLength) / rowLength)
            return new(false, []);

        var rows = new List<UdpRow>();
        for (int i = 0; i < count; i++)
        {
            var row = bytes.Slice(headerLength + rowLength * i, rowLength);
            uint address = BinaryPrimitives.ReadUInt32BigEndian(row);
            if (address != 0 && address != 0x7f000001)
                continue;
            // Only the low word of dwLocalPort contains the port in network byte order.
            if (BinaryPrimitives.ReadUInt16BigEndian(row[4..]) == port)
                rows.Add(new(BinaryPrimitives.ReadUInt32LittleEndian(row[8..]), address == 0));
        }
        return new(true, rows);
    }

    [DllImport("iphlpapi.dll")]
    private static extern uint GetExtendedUdpTable([Out] byte[] buffer, ref uint size,
        [MarshalAs(UnmanagedType.Bool)] bool order, uint family, uint tableClass, uint reserved);
}

internal sealed class WindowsEndpointResolver : IEndpointResolver, IDisposable
{
    private const uint QueryAndSynchronize = 0x1000 | 0x00100000;
    private const uint WaitTimeout = 258;
    private readonly WindowsUdpTable table = new();
    private readonly StringBuilder imagePath = new(1024);
    private readonly List<TrustedImage> images = [];

    public WindowsEndpointResolver(string? dszPath, string? legacyPath)
    {
        AddImage(Backend.Dsz, dszPath, new Version(0, 4, 28, 0));
        AddImage(Backend.Legacy, legacyPath, new Version(1, 4, 9, 0));
    }

    public OwnerObservation Resolve(int port)
    {
        var rows = table.Read(port);
        if (!rows.Readable)
            return new(OwnerState.Unverifiable);
        if (rows.Matches.Count == 0)
            return new(OwnerState.Closed);
        if (rows.Matches.Count != 1)
            return new(OwnerState.Ambiguous);

        var row = rows.Matches[0];
        if (row.Pid == 0)
            return new(OwnerState.Unverifiable);

        using var process = OpenProcess(QueryAndSynchronize, false, row.Pid);
        if (process.IsInvalid || !IsAlive(process)
            || !GetProcessTimes(process, out long creation, out _, out _, out _)
            || creation <= 0)
            return new(OwnerState.Unverifiable);

        uint length = (uint)imagePath.Capacity;
        if (!QueryFullProcessImageNameW(process, 0, imagePath, ref length))
        {
            if (Marshal.GetLastWin32Error() != 122 || imagePath.Capacity >= 32768)
                return new(OwnerState.Unverifiable);
            length = (uint)imagePath.EnsureCapacity(32768);
            if (!QueryFullProcessImageNameW(process, 0, imagePath, ref length))
                return new(OwnerState.Unverifiable);
        }

        var image = images.SingleOrDefault(candidate => string.Equals(
            candidate.Path, StripFilePrefix(imagePath.ToString()), StringComparison.OrdinalIgnoreCase));
        if (image is null)
            return new(OwnerState.Unknown);

        var confirm = table.Read(port);
        if (!confirm.Readable || !IsAlive(process))
            return new(OwnerState.Unverifiable);
        if (confirm.Matches.Count != 1)
            return new(confirm.Matches.Count == 0 ? OwnerState.Closed : OwnerState.Ambiguous);
        if (confirm.Matches[0] != row)
            return new(OwnerState.Replaced);

        return new(OwnerState.Verified,
            new EndpointIdentity(port, image.Backend, row.Pid, creation, image.Path, image.Version, row.Wildcard));
    }

    internal static Version? NormalizeVersion(string? value)
    {
        if (!Version.TryParse(value?.Trim(), out var version) || version.Build < 0)
            return null;
        return new Version(version.Major, version.Minor, version.Build, Math.Max(0, version.Revision));
    }

    private void AddImage(Backend backend, string? path, Version version)
    {
        if (path is null)
            return;

        SafeFileHandle? file = null;
        try
        {
            if (!IsLocalExe(path))
                return;

            // Hold read-only access while using this allowlist entry to guard against replacement.
            file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var target = new StringBuilder(32768);
            uint length = GetFinalPathNameByHandleW(file, target, (uint)target.Capacity, 0);
            if (length == 0 || length >= target.Capacity)
                return;
            string finalPath = StripFilePrefix(target.ToString());
            if (!IsLocalExe(finalPath) || images.Any(x => string.Equals(
                x.Path, finalPath, StringComparison.OrdinalIgnoreCase)))
                return;

            var metadata = FileVersionInfo.GetVersionInfo(finalPath);
            if (NormalizeVersion(metadata.FileVersion) != version
                || new Version(metadata.FileMajorPart, metadata.FileMinorPart,
                    metadata.FileBuildPart, metadata.FilePrivatePart) != version)
                return;

            images.Add(new TrustedImage(backend, finalPath, version, file));
            file = null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException
            or ArgumentException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            // The entry stays untrusted. Do not print paths or version resource text from the file.
        }
        finally
        {
            file?.Dispose();
        }
    }

    internal static bool IsLocalExe(string path) =>
        path.Length > 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] == '\\'
        && string.Equals(Path.GetExtension(path), ".exe", StringComparison.OrdinalIgnoreCase)
        && GetDriveTypeW(path[..3]) == 3; // DRIVE_FIXED

    private static bool IsAlive(SafeProcessHandle process) => WaitForSingleObject(process, 0) == WaitTimeout;

    private static string StripFilePrefix(string path) =>
        path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path[4..] : path;

    public void Dispose()
    {
        foreach (var image in images)
            image.File.Dispose();
    }

    private sealed record TrustedImage(Backend Backend, string Path, Version Version, SafeFileHandle File);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint pid);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(SafeProcessHandle handle, uint milliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessTimes(SafeProcessHandle process, out long creation, out long exit,
        out long kernel, out long user);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageNameW(SafeProcessHandle process, uint flags,
        StringBuilder path, ref uint length);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, StringBuilder path, uint length, uint flags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint GetDriveTypeW(string root);
}
