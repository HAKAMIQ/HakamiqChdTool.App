using Microsoft.Win32.SafeHandles;
using Serilog;
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace HakamiqChdTool.App.Services.ExternalTools;

/// <summary>
/// Ties external tools to the lifetime of this process. Windows does not end child processes with their parent, so
/// without this a crash or a forced close leaves chdman or 7-Zip running and writing into the work folder.
/// Windows closes the job handle when the app ends in any way, and that ends every tool still in the job.
/// </summary>
internal sealed class ChildProcessJob : IDisposable
{
    private const int ExtendedLimitInformationClass = 9;
    private const uint KillOnJobClose = 0x2000;

    private static readonly Lazy<ChildProcessJob?> Shared = new(TryCreate);

    private readonly SafeFileHandle _handle;

    private ChildProcessJob(SafeFileHandle handle)
    {
        _handle = handle;
    }

    /// <summary>Adds a started tool to the app's job. A failure is logged only: the tool still works without it.</summary>
    public static void Attach(Process process) => Shared.Value?.TryAssign(process);

    internal static ChildProcessJob? TryCreate()
    {
        SafeFileHandle handle = CreateJobObjectW(IntPtr.Zero, null);
        if (handle.IsInvalid)
        {
            Log.Warning("Could not create the job for external tools. Error={Error}", Marshal.GetLastPInvokeError());
            handle.Dispose();
            return null;
        }

        var limits = new ExtendedLimitInformation { LimitFlags = KillOnJobClose };
        if (!SetInformationJobObject(handle, ExtendedLimitInformationClass, ref limits, (uint)Marshal.SizeOf<ExtendedLimitInformation>()))
        {
            Log.Warning("Could not set up the job for external tools. Error={Error}", Marshal.GetLastPInvokeError());
            handle.Dispose();
            return null;
        }

        return new ChildProcessJob(handle);
    }

    internal bool TryAssign(Process process)
    {
        ArgumentNullException.ThrowIfNull(process);

        try
        {
            if (AssignProcessToJobObject(_handle, process.SafeHandle))
            {
                return true;
            }

            // A tool that has already finished cannot join a job; that is normal for very short runs.
            Log.Debug("External tool was not added to the job. Error={Error}", Marshal.GetLastPInvokeError());
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
        {
            Log.Debug(ex, "External tool was not added to the job.");
        }

        return false;
    }

    public void Dispose() => _handle.Dispose();

    // JOBOBJECT_EXTENDED_LIMIT_INFORMATION with its nested structures written out in order.
    [StructLayout(LayoutKind.Sequential)]
    private struct ExtendedLimitInformation
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize;
        public UIntPtr MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
        public UIntPtr ProcessMemoryLimit;
        public UIntPtr JobMemoryLimit;
        public UIntPtr PeakProcessMemoryUsed;
        public UIntPtr PeakJobMemoryUsed;
    }

#pragma warning disable SYSLIB1054
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateJobObjectW(IntPtr lpJobAttributes, string? lpName);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetInformationJobObject(SafeFileHandle hJob, int infoClass, ref ExtendedLimitInformation info, uint infoLength);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AssignProcessToJobObject(SafeFileHandle hJob, SafeProcessHandle hProcess);
#pragma warning restore SYSLIB1054
}
