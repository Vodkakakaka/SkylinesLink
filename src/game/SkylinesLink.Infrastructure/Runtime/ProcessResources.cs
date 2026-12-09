using System;
using System.Runtime.InteropServices;
using SkylinesLink.Contracts;
using FileTime = System.Runtime.InteropServices.ComTypes.FILETIME;

namespace SkylinesLink.Infrastructure.Runtime
{
    public static class ProcessResources
    {
        public static SystemResourcesResultV2 Read(string instanceId, SystemResourcesResultV2Graphics? graphics = null)
        {
            var result = new SystemResourcesResultV2 {
                InstanceId = instanceId, SampledAtUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                Graphics = graphics
            };
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return result;

            var process = GetCurrentProcess();
            uint processors = GetActiveProcessorCount(ushort.MaxValue);
            if (processors > 0) result.SystemLogicalProcessors = processors;
            // GetProcessAffinityMask describes only one processor group on larger systems.
            if (GetActiveProcessorGroupCount() == 1 && GetProcessAffinityMask(process, out var affinity, out _))
            {
                int count = 0;
                for (ulong mask = affinity.ToUInt64(); mask != 0; mask &= mask - 1) count++;
                if (count > 0) result.ProcessAffinityLogicalProcessors = count;
            }

            var memory = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
            if (GlobalMemoryStatusEx(ref memory))
            {
                result.PhysicalTotalBytes = Bytes(memory.TotalPhysical);
                result.PhysicalAvailableBytes = Bytes(memory.AvailablePhysical);
                result.ProcessCommitAvailableBytes = Bytes(memory.AvailableCommit);
                result.ProcessVirtualAvailableBytes = Bytes(memory.AvailableVirtual);
            }

            uint size = (uint)Marshal.SizeOf<PerformanceInformation>();
            if (K32GetPerformanceInfo(out var performance, size))
            {
                ulong pageBytes = performance.PageSize.ToUInt64();
                ulong limit = performance.CommitLimit.ToUInt64();
                ulong committed = performance.CommitTotal.ToUInt64();
                result.SystemCommitLimitBytes = PageBytes(limit, pageBytes);
                result.SystemCommittedBytes = PageBytes(committed, pageBytes);
                result.SystemCommitAvailableBytes = PageBytes(limit > committed ? limit - committed : 0, pageBytes);
            }

            size = (uint)Marshal.SizeOf<ProcessMemoryCounters>();
            if (K32GetProcessMemoryInfo(process, out var counters, size))
            {
                result.ProcessPrivateCommitBytes = Bytes(counters.PrivateUsage.ToUInt64());
                result.ProcessWorkingSetBytes = Bytes(counters.WorkingSetSize.ToUInt64());
            }
            return result;
        }

        /// <summary>Cumulative game-process CPU time in 100 ns units.</summary>
        public static long? ReadCpuTimeTicks()
        {
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ||
                !GetProcessTimes(GetCurrentProcess(), out _, out _, out var kernel, out var user)) return null;
            ulong kernelTicks = Ticks(kernel), userTicks = Ticks(user);
            return kernelTicks <= long.MaxValue && userTicks <= (ulong)long.MaxValue - kernelTicks
                ? (long?)(kernelTicks + userTicks) : null;

            static ulong Ticks(FileTime time) => ((ulong)(uint)time.dwHighDateTime << 32) | (uint)time.dwLowDateTime;
        }

        private const ulong MaximumJsonInteger = 9_007_199_254_740_991;
        private static long? Bytes(ulong value) => value <= MaximumJsonInteger ? (long?)value : null;
        private static long? PageBytes(ulong pages, ulong size) =>
            size != 0 && pages <= MaximumJsonInteger / size ? (long?)(pages * size) : null;

        [StructLayout(LayoutKind.Sequential)]
        private struct MemoryStatus
        {
            internal uint Length, MemoryLoad;
            internal ulong TotalPhysical, AvailablePhysical, TotalCommit, AvailableCommit;
            internal ulong TotalVirtual, AvailableVirtual, Reserved;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PerformanceInformation
        {
            internal uint Length;
            internal UIntPtr CommitTotal, CommitLimit, CommitPeak, PhysicalTotal, PhysicalAvailable, SystemCache;
            internal UIntPtr KernelTotal, KernelPaged, KernelNonpaged, PageSize;
            internal uint HandleCount, ProcessCount, ThreadCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ProcessMemoryCounters
        {
            internal uint Length, PageFaultCount;
            internal UIntPtr PeakWorkingSetSize, WorkingSetSize, QuotaPeakPagedPoolUsage, QuotaPagedPoolUsage;
            internal UIntPtr QuotaPeakNonPagedPoolUsage, QuotaNonPagedPoolUsage, PagefileUsage, PeakPagefileUsage, PrivateUsage;
        }

        [DllImport("kernel32.dll", ExactSpelling = true)]
        private static extern IntPtr GetCurrentProcess();

        [DllImport("kernel32.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetProcessTimes(IntPtr process, out FileTime created, out FileTime exited,
            out FileTime kernel, out FileTime user);

        [DllImport("kernel32.dll", ExactSpelling = true)]
        private static extern uint GetActiveProcessorCount(ushort groupNumber);

        [DllImport("kernel32.dll", ExactSpelling = true)]
        private static extern ushort GetActiveProcessorGroupCount();

        [DllImport("kernel32.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetProcessAffinityMask(IntPtr process, out UIntPtr affinity, out UIntPtr systemAffinity);

        [DllImport("kernel32.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);

        [DllImport("kernel32.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool K32GetPerformanceInfo(out PerformanceInformation information, uint size);

        [DllImport("kernel32.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool K32GetProcessMemoryInfo(IntPtr process, out ProcessMemoryCounters counters, uint size);
    }
}
