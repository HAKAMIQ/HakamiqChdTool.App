using Microsoft.Win32.SafeHandles;
using Serilog;
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace HakamiqChdTool.App.Services;

/// <summary>When a chdman verify counts as stuck.</summary>
/// <param name="CpuBudget">
/// Processor time it may use without reading a byte and without any output. Processor time is the measure, not the clock:
/// a slow disk, a busy or sleeping computer and a low priority use none of it, so they never add up to this. chdman reports
/// its progress twice a second while it moves, and the slowest healthy file measured needed under one second between two signs.
/// </param>
/// <param name="SampleInterval">Time between two looks at the process.</param>
public sealed record VerifyStallPolicy(TimeSpan CpuBudget, TimeSpan SampleInterval)
{
    public static VerifyStallPolicy Default { get; } = new(TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(1));

    /// <summary>Lets tests with the real queue use a short budget.</summary>
    internal static VerifyStallPolicy? ForTests { get; set; }

    internal static VerifyStallPolicy Current => ForTests ?? Default;
}

/// <summary>What was measured when a verify was found to be stuck.</summary>
public sealed record VerifyStall(TimeSpan IdleProcessorTime, TimeSpan IdleTime, TimeSpan TotalProcessorTime, ulong TotalTransferred)
{
    public override string ToString() => FormattableString.Invariant(
        $"chdman used {IdleProcessorTime.TotalSeconds:0.0} s of processor time in {IdleTime.TotalSeconds:0.0} s without reading data or reporting progress (total processor time {TotalProcessorTime.TotalSeconds:0.0} s, {TotalTransferred} bytes read or written).");
}

/// <summary>The decision alone: is this process still doing work?</summary>
internal sealed class VerifyStallDetector(TimeSpan cpuBudget)
{
    private bool _started;
    private ulong _transferred;
    private long _output;
    private TimeSpan _cpuAtWork;
    private TimeSpan _timeAtWork;

    /// <summary>Takes one look. Returns the measurements when the process is stuck, otherwise null.</summary>
    /// <param name="processorTime">Processor time of the process so far.</param>
    /// <param name="transferred">Bytes and operations of all its reads and writes so far.</param>
    /// <param name="output">Bytes of output received from it so far.</param>
    /// <param name="elapsed">Clock time since the watch began.</param>
    public VerifyStall? Observe(TimeSpan processorTime, ulong transferred, long output, TimeSpan elapsed)
    {
        if (!_started || transferred != _transferred || output != _output)
        {
            _started = true;
            _transferred = transferred;
            _output = output;
            _cpuAtWork = processorTime;
            _timeAtWork = elapsed;
            return null;
        }

        TimeSpan idleCpu = processorTime - _cpuAtWork;
        TimeSpan idle = elapsed - _timeAtWork;

        // Several threads can use the budget in a fraction of the time; that alone is not a reason to stop.
        return idleCpu >= cpuBudget && idle >= cpuBudget
            ? new VerifyStall(idleCpu, idle, processorTime, transferred)
            : null;
    }
}

/// <summary>
/// Watches one chdman verify. chdman 0.289 can turn in an endless loop inside its FLAC decoder when a CHD is damaged:
/// it uses a whole processor core, reads nothing, reports nothing and never ends. The watch only measures; the runner stops the process.
/// </summary>
internal sealed class ChdmanStallWatch(VerifyStallPolicy policy)
{
    private readonly TaskCompletionSource _stalled = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private long _output;

    /// <summary>Completes only when the process is stuck.</summary>
    public Task Stalled => _stalled.Task;

    public VerifyStall? Stall { get; private set; }

    public void AddOutput(int bytes) => Interlocked.Add(ref _output, bytes);

    public async Task WatchAsync(Process process, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(process);
        var detector = new VerifyStallDetector(policy.CpuBudget);
        var clock = Stopwatch.StartNew();
        try
        {
            using var timer = new PeriodicTimer(policy.SampleInterval);
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                if (process.HasExited)
                {
                    return;
                }

                if (!GetProcessIoCounters(process.SafeHandle, out IoCounters io))
                {
                    throw new Win32Exception(Marshal.GetLastPInvokeError());
                }

                ulong transferred = unchecked(io.ReadOperations + io.WriteOperations + io.OtherOperations
                    + io.ReadBytes + io.WriteBytes + io.OtherBytes);
                if (detector.Observe(process.TotalProcessorTime, transferred, Interlocked.Read(ref _output), clock.Elapsed) is { } stall)
                {
                    Stall = stall with { TotalTransferred = unchecked(io.ReadBytes + io.WriteBytes) };
                    _stalled.TrySetResult();
                    return;
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException or ObjectDisposedException)
        {
            // Without measurements nothing is known, so nothing is stopped: the verify goes on without the watch.
            Log.Debug(ex, "The watch on chdman verify ended because the process could not be measured.");
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoCounters
    {
        public ulong ReadOperations;
        public ulong WriteOperations;
        public ulong OtherOperations;
        public ulong ReadBytes;
        public ulong WriteBytes;
        public ulong OtherBytes;
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessIoCounters(SafeProcessHandle process, out IoCounters counters);
}
