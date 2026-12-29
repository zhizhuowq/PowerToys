// Copyright (c) Microsoft Corporation
// The Microsoft Corporation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using System;
using System.Diagnostics;

namespace MouseWithoutBorders.Core;

/// <summary>
/// FORK PATCH (P1-7b): decides whether the resident instance should keep its TCP connections
/// while the input desktop moves to the secure desktop (lock / logon UI) instead of tearing
/// everything down and letting a logon-desktop instance take over the listening ports.
/// </summary>
internal static class SecureDesktopPolicy
{
    private const string ForkServiceProcessName = "PowerToys.MouseWithoutBordersService";
    private const string LegacyServiceProcessName = "MouseWithoutBordersSvc";
    private const int ServiceProbeIntervalMs = 5000;
    private const string ForceTearDownVariable = "MWB_FORCE_TEARDOWN_ON_SECURE_DESKTOP";

    private static int cachedServiceProcessCount = -1;
    private static long nextProbeTick;

    /// <summary>
    /// Escape hatch: restores the upstream teardown unconditionally, for machines where the
    /// heuristic below guesses wrong (e.g. the service is running but its logon-desktop
    /// instance never came up). Read once per process.
    /// </summary>
    internal static bool ForceTearDownOnSecureDesktop { get; } =
        string.Equals(Environment.GetEnvironmentVariable(ForceTearDownVariable), "1", StringComparison.Ordinal);

    /// <summary>
    /// Pure decision function. Keeping the connection is only safe when this instance is the one
    /// allowed to inject (session still ours, not the logon/screensaver instance) AND there is
    /// either an explicit experimental opt-in or no logon-desktop instance to hand over to.
    /// </summary>
    internal static bool Decide(
        bool experimentalSwitch,
        bool sessionAllowed,
        bool runOnLogonDesktop,
        bool runOnScrSaverDesktop,
        int serviceProcessCount,
        bool forceTearDown = false,
        bool executorAvailable = false)
    {
        if (forceTearDown)
        {
            return false;
        }

        if (!sessionAllowed || runOnLogonDesktop || runOnScrSaverDesktop)
        {
            return false;
        }

        // FORK PATCH (P1-11): when the SYSTEM winlogon executor is confirmed reachable on the
        // injector pipe, keeping the TCP connection is safe: the resident instance forwards
        // locked-desktop input to the executor instead of injecting locally.
        return experimentalSwitch || serviceProcessCount == 0 || executorAvailable;
    }

    internal static int CountServiceProcesses()
    {
        try
        {
            return Process.GetProcessesByName(ForkServiceProcessName).Length
                 + Process.GetProcessesByName(LegacyServiceProcessName).Length;
        }
        catch (Exception e)
        {
            // Unknown state must not change behaviour: report -1 so Decide() keeps tearing down,
            // which is exactly what upstream did.
            Logger.LogDebug("CountServiceProcesses: " + e.Message);
            return -1;
        }
    }

    /// <summary>
    /// FORK PATCH (P1-7c): does this process command line look like MWB's ON-LOGON-DESKTOP instance?
    ///
    /// Why this exists: the heuristic above counts SERVICE processes, and the documentation used to say
    /// "no service means nothing to hand over to". That reasoning was falsified on the target machine:
    /// with the service Stopped it still had two instances in session 1, started one second apart with
    /// the command lines "winlogon" and "default". So a logon-desktop instance can exist independently of
    /// the service.
    ///
    /// This count is reported, NOT used by Decide(): keeping the connection is the intended fix, and a
    /// logon instance that loses the port race against a resident instance does no harm. But the user
    /// deserves to know that such an instance exists, because it means lock-screen input depends on
    /// P1-8 rather than on that instance taking over.
    /// </summary>
    internal static bool LooksLikeLogonInstance(string commandLine)
    {
        if (string.IsNullOrWhiteSpace(commandLine))
        {
            return false;
        }

        return commandLine.Contains("winlogon", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Counts OTHER MWB app instances on the machine (by process name), excluding this process. Reading
    /// command lines would need WMI, which this module does not reference, so the "which desktop" split is
    /// done by inspect-installed-mwb.ps1 (which has CIM) instead. This count is reported only - it does
    /// NOT feed Decide(), because peer instances losing the port race is the expected, harmless case once
    /// the connection is deliberately kept.
    /// </summary>
    internal static int CountPeerAppInstances()
    {
        try
        {
            int ownPid = Environment.ProcessId;
            int count = 0;

            foreach (string name in new[] { "MouseWithoutBorders", "PowerToys.MouseWithoutBorders" })
            {
                foreach (Process p in Process.GetProcessesByName(name))
                {
                    using (p)
                    {
                        if (p.Id != ownPid)
                        {
                            count++;
                        }
                    }
                }
            }

            return count;
        }
        catch (Exception e)
        {
            Logger.LogDebug("CountPeerAppInstances: " + e.Message);
            return -1;
        }
    }

    /// <summary>
    /// Cached variant used by the 100 ms UI timer: probing processes on every tick is wasteful.
    /// </summary>
    internal static bool DecideNow(
        bool experimentalSwitch,
        bool sessionAllowed,
        bool runOnLogonDesktop,
        bool runOnScrSaverDesktop)
    {
        long now = Common.GetTick();

        if (cachedServiceProcessCount < 0 || now >= nextProbeTick)
        {
            nextProbeTick = now + ServiceProbeIntervalMs;
            cachedServiceProcessCount = CountServiceProcesses();
        }

        return Decide(
            experimentalSwitch,
            sessionAllowed,
            runOnLogonDesktop,
            runOnScrSaverDesktop,
            cachedServiceProcessCount,
            ForceTearDownOnSecureDesktop,
            InjectorIpc.IsExecutorAvailable());
    }

    /// <summary>Test seam: reset the cached probe so a test starts from a known state.</summary>
    internal static void ResetCacheForTests()
    {
        cachedServiceProcessCount = -1;
        nextProbeTick = 0;
    }
}
