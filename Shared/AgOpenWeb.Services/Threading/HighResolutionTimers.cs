// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace AgOpenWeb.Services.Threading;

/// <summary>
/// Asks the OS for its finest timer resolution while something needs it, so a 10 ms timer really
/// fires every 10 ms.
///
/// <para>
/// Windows' default timer granularity is ~15.6 ms (64 ticks a second). A
/// <see cref="System.Threading.PeriodicTimer"/> with a 10 ms period cannot be woken more often than
/// that: it delivers ~65 ticks a second, not the 100 asked for. That matters here because the
/// control loop's period is not only a steering cadence — section phases are configured in seconds
/// and counted in ticks at the loop's requested 100 Hz, so every phase runs ~1.55× long on Windows
/// (a 2 s turn-off delay takes ~3.1 s). Linux and macOS already deliver high-resolution timers.
/// </para>
///
/// <para>
/// Windows 11 additionally lowers the resolution again for a process that owns a window while it
/// is minimized, occluded or invisible — the headless daemon and a backgrounded launcher are
/// exactly that — so the process also opts out of timer-resolution power throttling.
/// </para>
///
/// <para>
/// Held for as long as a caller needs it (<see cref="Acquire"/> returns a scope to dispose); the
/// OS call is reference counted per process, so overlapping holders are fine. Raising the
/// resolution costs power, which is why it is not raised for the life of the process.
/// </para>
/// </summary>
public static class HighResolutionTimers
{
    private static readonly object Gate = new();
    private static int _holders;

    /// <summary>
    /// Raises the process's timer resolution to 1 ms until the returned scope is disposed. No-op
    /// on platforms that already have high-resolution timers, and safe to dispose twice.
    /// </summary>
    public static IDisposable Acquire()
    {
        lock (Gate)
        {
            if (_holders++ == 0 && OperatingSystem.IsWindows())
                WindowsTimerResolution.Raise();
        }
        return new Hold();
    }

    private sealed class Hold : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            lock (Gate)
            {
                if (_disposed) return;
                _disposed = true;
                // Balanced even off Windows, so a holder that was acquired on one platform and
                // released on another (or in a test) never drives the count negative.
                if (--_holders == 0 && OperatingSystem.IsWindows())
                    WindowsTimerResolution.Lower();
            }
        }
    }

    /// <summary>
    /// The Win32 half. <c>timeBeginPeriod</c> is documented per process since Windows 10 2004;
    /// the power-throttling opt-out is what keeps it there when the process has no visible window.
    /// Every call is best-effort: a failure only leaves the old ~15.6 ms granularity, which the
    /// control loop's delivered-rate readout (the dev overlay's TICK, the bug report's
    /// "Control loop:" line) then reports.
    /// </summary>
    [SupportedOSPlatform("windows")]
    private static class WindowsTimerResolution
    {
        private const uint PeriodMs = 1;

        internal static void Raise()
        {
            try { TimeBeginPeriod(PeriodMs); }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }

            // Windows 11 grants itself the right to ignore a window-owning process's timer
            // resolution once that window is occluded, minimized or invisible — a service, and a
            // launcher left in the background — and to opt out is to turn that throttling off.
            // The flag does not exist before build 22000 (there, the call fails with
            // ERROR_INVALID_PARAMETER and there is no such throttling to opt out of anyway).
            if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) return;
            try { HonorTimerResolutionRequests(); }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }
        }

        internal static void Lower()
        {
            try { TimeEndPeriod(PeriodMs); }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }
        }

        // PROCESS_INFORMATION_CLASS.ProcessPowerThrottling and
        // PROCESS_POWER_THROTTLING_IGNORE_TIMER_RESOLUTION, from processthreadsapi.h.
        private const int ProcessPowerThrottling = 4;
        private const uint ProcessPowerThrottlingVersion = 1;
        private const uint ProcessPowerThrottlingIgnoreTimerResolution = 0x4;

        [StructLayout(LayoutKind.Sequential)]
        private struct ProcessPowerThrottlingState
        {
            public uint Version;
            public uint ControlMask;
            public uint StateMask;
        }

        /// <summary>
        /// Turns the "ignore timer resolution requests" throttling off. The masks are the pair
        /// Microsoft documents for exactly this (SetProcessInformation, "Always honor Timer
        /// Resolution Requests"): the control mask names the mechanism, and the state mask is
        /// ZERO because the mechanism is to be off. Setting the flag in the state mask turns the
        /// throttling on — the opposite — and leaves the process at the default granularity
        /// however early it asks for 1 ms.
        /// </summary>
        private static void HonorTimerResolutionRequests()
        {
            var state = new ProcessPowerThrottlingState
            {
                Version = ProcessPowerThrottlingVersion,
                ControlMask = ProcessPowerThrottlingIgnoreTimerResolution,
                StateMask = 0,
            };
            SetProcessInformation(GetCurrentProcess(), ProcessPowerThrottling, ref state,
                (uint)Marshal.SizeOf<ProcessPowerThrottlingState>());
        }

        [DllImport("winmm.dll", EntryPoint = "timeBeginPeriod")]
        private static extern uint TimeBeginPeriod(uint period);

        [DllImport("winmm.dll", EntryPoint = "timeEndPeriod")]
        private static extern uint TimeEndPeriod(uint period);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetProcessInformation(IntPtr process, int informationClass,
            ref ProcessPowerThrottlingState information, uint informationSize);

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentProcess();
    }
}
