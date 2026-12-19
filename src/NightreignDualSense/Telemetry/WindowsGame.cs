using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace NightreignDualSense.Telemetry;

internal sealed class ExecutableFile(string canonicalPath, FileStream stream) : IDisposable
{
    public string CanonicalPath { get; } = canonicalPath;
    public FileStream Stream { get; } = stream;

    public static ExecutableFile? Open(string path)
    {
        FileStream? file = null;
        try
        {
            if (!Path.IsPathFullyQualified(path) || !WindowsEndpointResolver.IsLocalExe(path))
                return null;
            file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            string? canonical = CanonicalName(file.SafeFileHandle);
            if (canonical is null)
                return null;
            var opened = new ExecutableFile(canonical, file);
            file = null;
            return opened;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
        finally
        {
            file?.Dispose();
        }
    }

    public Version? ReadVersion()
    {
        var info = FileVersionInfo.GetVersionInfo(CanonicalPath);
        var fixedVersion = new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart, info.FilePrivatePart);
        return Version.TryParse(info.FileVersion, out var version) && version == fixedVersion ? version : null;
    }

    public string? ShortName()
    {
        var path = new StringBuilder(32768);
        uint count = GetShortPathNameW(CanonicalPath, path, (uint)path.Capacity);
        return count > 0 && count < path.Capacity ? Path.GetFileName(path.ToString()) : null;
    }

    public static bool SameName(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    public static string StripPrefix(string value) =>
        value.StartsWith(@"\\?\", StringComparison.Ordinal) ? value[4..] : value;

    private static string? CanonicalName(SafeFileHandle file)
    {
        var path = new StringBuilder(32768);
        uint count = GetFinalPathNameByHandleW(file, path, (uint)path.Capacity, 0);
        if (count == 0 || count >= path.Capacity)
            return null;
        string canonical = StripPrefix(path.ToString());
        return WindowsEndpointResolver.IsLocalExe(canonical) ? canonical : null;
    }

    public void Dispose() => Stream.Dispose();

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, StringBuilder path, uint capacity, uint flags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern uint GetShortPathNameW(string longPath, StringBuilder shortPath, uint capacity);
}

internal interface IReadMemory
{
    MemoryRead Read(ulong address, Span<byte> destination);
}

internal enum MemoryReadStatus { OutOfRange, Complete, Failed, ByteCountMismatch }

internal readonly record struct MemoryRead(MemoryReadStatus Status, ulong Count = 0, int? WindowsError = null)
{
    public bool Complete => Status == MemoryReadStatus.Complete;
}

internal interface ITelemetryTarget : IReadMemory
{
    ulong ImageBase { get; }
    uint ImageSize { get; }
    TelemetryIssue CheckIdentity();
}

internal sealed record ProcessStamp(uint Pid, DateTimeOffset CreationUtc);
internal sealed record ProcessOpen(TelemetryIssue Issue, WindowsGame? Game = null, int? WindowsError = null);

internal sealed class WindowsGame : ITelemetryTarget, IDisposable
{
    private const uint QueryLimited = 0x1000;
    private const uint VmRead = 0x0010;
    internal const uint ReaderAccess = QueryLimited | VmRead;
    private const uint SnapProcess = 0x2;
    private const uint SnapModule = 0x8;
    private const int NoMoreFiles = 18;
    private const int BadLength = 24;
    private const uint StillActive = 259;

    private readonly SafeProcessHandle handle;
    private readonly ProcessIdentity identity;
    private readonly StringBuilder pathBuffer = new(1024);
    private readonly byte[] scratch = new byte[PeImage.MaxHeaderSize];

    private WindowsGame(SafeProcessHandle handle, ProcessIdentity identity, ModuleLocation module)
    {
        this.handle = handle;
        this.identity = identity;
        ImageBase = module.Address;
        ImageSize = module.Size;
        Stamp = new ProcessStamp(identity.Pid, DateTimeOffset.FromFileTime(identity.CreationTime).ToUniversalTime());
    }

    public ulong ImageBase { get; }
    public uint ImageSize { get; }
    public ProcessStamp Stamp { get; }

    public static ProcessOpen Open(ExecutableFile image, uint? requestedPid)
    {
        var candidateNames = new ExecutableNames(Path.GetFileName(image.CanonicalPath), image.ShortName());
        var search = FindProcess(image.CanonicalPath, candidateNames, requestedPid);
        if (search.Identity is not ProcessIdentity expected)
            return new(search.Issue, WindowsError: search.Error);

        SafeProcessHandle? reader = OpenProcess(ReaderAccess, false, expected.Pid);
        try
        {
            if (reader.IsInvalid)
                return new(TelemetryIssue.ProcessAccessFailed, WindowsError: Marshal.GetLastWin32Error());
            var buffer = new StringBuilder(1024);
            var before = Verify(reader, expected, buffer);
            if (before != TelemetryIssue.None)
                return new(before);
            var modules = FindModule(expected.Pid, candidateNames, image.CanonicalPath);
            var after = Verify(reader, expected, buffer);
            if (after != TelemetryIssue.None)
                return new(after);
            if (modules.Location is not ModuleLocation location)
                return new(modules.Issue, WindowsError: modules.Error);
            var game = new WindowsGame(reader, expected, location);
            reader = null;
            return new(TelemetryIssue.None, game);
        }
        finally
        {
            reader?.Dispose();
        }
    }

    public TelemetryIssue CheckIdentity() => Verify(handle, identity, pathBuffer);

    public static nint ForegroundWindow(ProcessStamp game)
    {
        nint window = GetForegroundWindow();
        return window != nint.Zero && GetWindowThreadProcessId(window, out uint pid) != 0 && pid == game.Pid
            && GetForegroundWindow() == window ? window : nint.Zero;
    }

    public MemoryRead Read(ulong address, Span<byte> destination)
    {
        if (destination.IsEmpty || destination.Length > scratch.Length)
            return new(MemoryReadStatus.OutOfRange);
        bool ok = ReadProcessMemory(handle, (nuint)address, scratch, (nuint)destination.Length, out nuint read);
        int? error = ok ? null : Marshal.GetLastPInvokeError();
        if (!ok)
            return new(MemoryReadStatus.Failed, read, error);
        if (read != (nuint)destination.Length)
            return new(MemoryReadStatus.ByteCountMismatch, read);
        scratch.AsSpan(0, destination.Length).CopyTo(destination);
        return new(MemoryReadStatus.Complete, read);
    }

    private static (TelemetryIssue Issue, ProcessIdentity? Identity, int? Error) FindProcess(
        string canonical, ExecutableNames names, uint? requested)
    {
        using var snapshot = CreateToolhelp32Snapshot(SnapProcess, 0);
        if (snapshot.IsInvalid)
            return (TelemetryIssue.ProcessListFailed, null, Marshal.GetLastWin32Error());

        var entry = new ProcessEntry { Size = (uint)Marshal.SizeOf<ProcessEntry>() };
        var pids = new List<uint>();
        bool found = Process32FirstW(snapshot, ref entry);
        for (; found; found = Process32NextW(snapshot, ref entry))
        {
            if (requested is uint pid ? entry.Pid == pid : names.Matches(entry.Image))
                pids.Add(entry.Pid);
        }
        int end = Marshal.GetLastWin32Error();
        if (end != NoMoreFiles)
            return (TelemetryIssue.ProcessListFailed, null, end);

        ProcessIdentity? match = null;
        bool unverified = false;
        foreach (uint pid in pids)
        {
            using var process = OpenProcess(QueryLimited, false, pid);
            if (process.IsInvalid || ReadIdentity(process, pid, new StringBuilder(1024), out var id) != TelemetryIssue.None)
            {
                unverified = true;
                continue;
            }
            bool? same = PathMatches(id!.Image, canonical);
            if (same is null)
                unverified = true;
            if (same != true)
                continue;
            if (match is not null)
                return (TelemetryIssue.AmbiguousProcess, null, null);
            match = id;
        }
        if (unverified)
            return (TelemetryIssue.UnverifiableProcess, null, null);
        return match is null ? (TelemetryIssue.ProcessNotFound, null, null) : (TelemetryIssue.None, match, null);
    }

    private static (TelemetryIssue Issue, ModuleLocation? Location, int? Error) FindModule(uint pid,
        ExecutableNames names, string canonical)
    {
        SafeFileHandle? snapshot = null;
        int error = 0;
        for (int retry = 0; retry < 3; retry++)
        {
            snapshot = CreateToolhelp32Snapshot(SnapModule, pid);
            if (!snapshot.IsInvalid)
                break;
            error = Marshal.GetLastWin32Error();
            snapshot.Dispose();
            snapshot = null;
            if (error != BadLength)
                break;
        }
        if (snapshot is null)
            return (TelemetryIssue.ModuleListFailed, null, error);

        using (snapshot)
        {
            var entry = new ModuleEntry { Size = (uint)Marshal.SizeOf<ModuleEntry>() };
            ModuleLocation? location = null;
            bool found = Module32FirstW(snapshot, ref entry);
            for (; found; found = Module32NextW(snapshot, ref entry))
            {
                if (entry.Pid != pid || !names.Matches(entry.Name))
                    continue;
                if (PathMatches(entry.Path, canonical) != true)
                    continue;
                if (location is not null)
                    return (TelemetryIssue.ModuleAmbiguous, null, null);
                location = new ModuleLocation((ulong)entry.Base, entry.ImageSize);
            }
            error = Marshal.GetLastWin32Error();
            if (error != NoMoreFiles)
                return (TelemetryIssue.ModuleListFailed, null, error);
            return location is null ? (TelemetryIssue.ModuleMissing, null, null) : (TelemetryIssue.None, location, null);
        }
    }

    private static bool? PathMatches(string? path, string canonical)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;
        if (ExecutableFile.SameName(ExecutableFile.StripPrefix(path), canonical))
            return true;
        using var actual = ExecutableFile.Open(ExecutableFile.StripPrefix(path));
        return actual is null ? null : ExecutableFile.SameName(actual.CanonicalPath, canonical);
    }

    private static TelemetryIssue Verify(SafeProcessHandle process, ProcessIdentity expected, StringBuilder buffer)
    {
        var state = ReadIdentity(process, expected.Pid, buffer, out var current);
        if (state != TelemetryIssue.None)
            return state;
        return current!.CreationTime == expected.CreationTime && ExecutableFile.SameName(current.Image, expected.Image)
            ? TelemetryIssue.None : TelemetryIssue.IdentityChanged;
    }

    private static TelemetryIssue ReadIdentity(SafeProcessHandle process, uint pid, StringBuilder buffer, out ProcessIdentity? id)
    {
        id = null;
        if (!GetExitCodeProcess(process, out uint code))
            return TelemetryIssue.IdentityReadFailed;
        if (code != StillActive)
            return TelemetryIssue.ProcessExited;
        if (!GetProcessTimes(process, out long created, out _, out _, out _) || created <= 0)
            return TelemetryIssue.IdentityReadFailed;
        uint count = (uint)buffer.Capacity;
        if (!QueryFullProcessImageNameW(process, 0, buffer, ref count))
        {
            if (Marshal.GetLastWin32Error() != 122 || buffer.Capacity >= 32768)
                return TelemetryIssue.IdentityReadFailed;
            count = (uint)buffer.EnsureCapacity(32768);
            if (!QueryFullProcessImageNameW(process, 0, buffer, ref count))
                return TelemetryIssue.IdentityReadFailed;
        }
        id = new ProcessIdentity(pid, created, buffer.ToString());
        return TelemetryIssue.None;
    }

    public void Dispose() => handle.Dispose();

    private sealed record ProcessIdentity(uint Pid, long CreationTime, string Image);
    private sealed record ModuleLocation(ulong Address, uint Size);
    private sealed record ExecutableNames(string Long, string? Short)
    {
        public bool Matches(string? name) => name is not null
            && (ExecutableFile.SameName(name, Long) || (Short is not null && ExecutableFile.SameName(name, Short)));
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry
    {
        public uint Size, Usage, Pid;
        public nuint DefaultHeap;
        public uint ModuleId, ThreadCount, ParentPid;
        public int BasePriority;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Image;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ModuleEntry
    {
        public uint Size, ModuleId, Pid, GlobalUsage, ProcessUsage;
        public nuint Base;
        public uint ImageSize;
        public nint Module;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Path;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeFileHandle CreateToolhelp32Snapshot(uint flags, uint pid);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint GetWindowThreadProcessId(nint window, out uint processId);

    [DllImport("kernel32.dll", EntryPoint = "Process32FirstW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32FirstW(SafeFileHandle snapshot, ref ProcessEntry entry);

    [DllImport("kernel32.dll", EntryPoint = "Process32NextW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32NextW(SafeFileHandle snapshot, ref ProcessEntry entry);

    [DllImport("kernel32.dll", EntryPoint = "Module32FirstW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Module32FirstW(SafeFileHandle snapshot, ref ModuleEntry entry);

    [DllImport("kernel32.dll", EntryPoint = "Module32NextW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Module32NextW(SafeFileHandle snapshot, ref ModuleEntry entry);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint pid);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessTimes(SafeProcessHandle process, out long creation, out long exit, out long kernel, out long user);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetExitCodeProcess(SafeProcessHandle process, out uint code);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageNameW(SafeProcessHandle process, uint flags, StringBuilder path, ref uint length);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReadProcessMemory(SafeProcessHandle process, nuint address, [Out] byte[] buffer,
        nuint size, out nuint count);
}
