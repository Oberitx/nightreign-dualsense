using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace NightreignDualSense.Telemetry;

internal sealed class SamplePacer : IDisposable
{
    private const uint HighResolution = 0x2;
    private const uint SynchronizeAndModify = 0x00100000 | 0x0002;
    private readonly TimerSignal? timer;
    private readonly WaitHandle[]? waits;

    public SamplePacer(CancellationToken stop)
    {
        var handle = CreateWaitableTimerExW(nint.Zero, null, HighResolution, SynchronizeAndModify);
        if (handle.IsInvalid)
            handle.Dispose();
        else
        {
            timer = new TimerSignal(handle);
            waits = [timer, stop.WaitHandle];
        }
    }

    public async ValueTask WaitUntilAsync(long started, long due, CancellationToken stop)
    {
        long remaining;
        while ((remaining = due - Stopwatch.GetElapsedTime(started).Ticks) > 0)
        {
            stop.ThrowIfCancellationRequested();
            long relative = -remaining;
            if (timer is not null && SetWaitableTimer(timer.SafeWaitHandle, ref relative, 0, nint.Zero, nint.Zero, false))
            {
                if (WaitHandle.WaitAny(waits!) == 1)
                    stop.ThrowIfCancellationRequested();
            }
            else
                await Task.Delay(TimeSpan.FromTicks(Math.Max(remaining, TimeSpan.TicksPerMillisecond)), stop);
        }
    }

    public void Dispose() => timer?.Dispose();

    private sealed class TimerSignal : WaitHandle
    {
        public TimerSignal(SafeWaitHandle handle) => SafeWaitHandle = handle;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeWaitHandle CreateWaitableTimerExW(nint attributes, string? name, uint flags, uint access);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWaitableTimer(SafeWaitHandle timer, ref long dueTime, int period, nint callback,
        nint argument, [MarshalAs(UnmanagedType.Bool)] bool resume);
}
