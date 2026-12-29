// Copyright (c) Microsoft Corporation
// The Microsoft Corporation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using System;
using System.Globalization;
using System.Net.NetworkInformation;
using System.Security.Cryptography;
using System.Threading;

using Microsoft.Win32;
using MouseWithoutBorders.Class;
using Windows.UI.Input.Preview.Injection;

// <summary>
//     Initialization and clean up.
// </summary>
// <history>
//     2008 created by Truong Do (ductdo).
//     2009-... modified by Truong Do (TruongDo).
//     2023- Included in PowerToys.
// </history>
namespace MouseWithoutBorders.Core;

internal static class InitAndCleanup
{
    private static bool initDone;
    internal static int REOPEN_WHEN_WSAECONNRESET = -10054;
    internal static int REOPEN_WHEN_HOTKEY = -10055;
    internal static int PleaseReopenSocket;

    // FORK PATCH (P1-9): timestamp of the last "please reopen" request, so the reconnect path can
    // log how long it actually took on a real machine. 0 means no request is pending.
    internal static long ReopenRequestTick;
    internal static bool ReopenSocketDueToReadError;

    private static DateTime LastResumeSuspendTime { get; set; } = DateTime.UtcNow;

    internal static bool InitDone
    {
        get => InitAndCleanup.initDone;
        set => InitAndCleanup.initDone = value;
    }

    internal static void UpdateMachineTimeAndID()
    {
        Common.MachineName = Common.MachineName.Trim();
        _ = MachineStuff.MachinePool.TryUpdateMachineID(Common.MachineName, Common.MachineID, true);
    }

    private static void InitializeMachinePoolFromSettings()
    {
        try
        {
            MachineInf[] info = MachinePoolHelpers.LoadMachineInfoFromMachinePoolStringSetting(Setting.Values.MachinePoolString);
            for (int i = 0; i < info.Length; i++)
            {
                info[i].Name = info[i].Name.Trim();
            }

            MachineStuff.MachinePool.Initialize(info);
            MachineStuff.MachinePool.ResetIPAddressesForDeadMachines(true);
        }
        catch (Exception ex)
        {
            Logger.Log(ex);
            MachineStuff.MachinePool.Clear();
        }
    }

    private static void SetupMachineNameAndID()
    {
        try
        {
            Common.GetMachineName();
            Common.DesMachineID = MachineStuff.NewDesMachineID = Common.MachineID;

            // MessageBox.Show(machineID.ToString(CultureInfo.CurrentCulture)); // For test
            InitializeMachinePoolFromSettings();

            Common.MachineName = Common.MachineName.Trim();
            _ = MachineStuff.MachinePool.LearnMachine(Common.MachineName);
            _ = MachineStuff.MachinePool.TryUpdateMachineID(Common.MachineName, Common.MachineID, true);

            MachineStuff.UpdateMachinePoolStringSetting();
        }
        catch (Exception e)
        {
            Logger.Log(e);
        }
    }

    internal static void Init()
    {
        _ = Helper.GetUserName();
        Encryption.GeneratedKey = true;

        try
        {
            Encryption.MyKey = Setting.Values.MyKey;
            int tmp = Setting.Values.MyKeyDaysToExpire;
        }
        catch (Exception e) when (e is FormatException or CryptographicException or ArgumentException)
        {
            Encryption.KeyCorrupted = !Setting.Values.IsPairingKeyModeMismatch;
            Encryption.MyKey = string.Empty;
            Encryption.GeneratedKey = false;
            Logger.Log(e.Message);
        }

        try
        {
            InputSimulation.Injector = InputInjector.TryCreate();
            if (InputSimulation.Injector != null)
            {
                InputSimulation.MoveMouseRelative(0, 0);
                NativeMethods.InjectMouseInputAvailable = true;
            }
        }
        catch (EntryPointNotFoundException)
        {
            NativeMethods.InjectMouseInputAvailable = false;
            Logger.Log($"{nameof(NativeMethods.InjectMouseInputAvailable)} = false");
        }

        bool dummy = Setting.Values.DrawMouseEx;
        Common.Is64bitOS = IntPtr.Size == 8;
        Common.tcpPort = Setting.Values.TcpPort;
        WinAPI.GetScreenConfig();
        Package.PackageSent = new PackageMonitor(0);
        Package.PackageReceived = new PackageMonitor(0);
        SetupMachineNameAndID();
        CreateHelperThreads();

        SystemEvents.DisplaySettingsChanged += new EventHandler(WinAPI.SystemEvents_DisplaySettingsChanged);
        NetworkChange.NetworkAvailabilityChanged += new NetworkAvailabilityChangedEventHandler(NetworkChange_NetworkAvailabilityChanged);
        SystemEvents.PowerModeChanged += new PowerModeChangedEventHandler(SystemEvents_PowerModeChanged);
        PleaseReopenSocket = 9;

        // FORK PATCH (P1-9c): log the effective reconnect delay once at startup. Without this the
        // MWB_REOPEN_DELAY_MS override could only be observed by causing a real socket drop, which
        // made an A/B comparison on a live pair of machines impractical to verify. One line here
        // makes the configured policy visible on any machine, on every start.
        Logger.Log($"P1-9: reconnect delay policy = {ReconnectPolicy.DelayMs} ms (upstream was {ReconnectPolicy.UpstreamDelayMs} ms; override variable {ReconnectPolicy.DelayOverrideVariable}).");

        // FORK PATCH (P1-7b): report how the keep/tear-down decision WOULD go on this machine, at
        // startup. The decision itself only runs when the desktop becomes inactive, so without this
        // line the three-state matrix (service running vs not) could only be confirmed by locking
        // the screen. Read-only: it probes processes and evaluates the pure decision function for a
        // simulated lock (session still ours, not the logon/screensaver instance).
        int serviceProcessCount = SecureDesktopPolicy.CountServiceProcesses();
        int peerInstances = SecureDesktopPolicy.CountPeerAppInstances();
        bool wouldKeepOnLock = SecureDesktopPolicy.Decide(
            WinAPI.KeepConnectionExperimental,
            sessionAllowed: true,
            runOnLogonDesktop: false,
            runOnScrSaverDesktop: false,
            serviceProcessCount,
            SecureDesktopPolicy.ForceTearDownOnSecureDesktop);

        // P1-7e: the session fields are the ones that explain a surprising "keepConnection=False" on a
        // machine whose session is not the console session (e.g. driven over Remote Desktop).
        Logger.Log($"P1-7b: secure-desktop policy probe -> serviceProcesses={serviceProcessCount}, peerAppInstances={peerInstances}, sessionId={Common.CurrentProcess.SessionId}, activeConsoleSessionId={NativeMethods.WTSGetActiveConsoleSessionId()}, remoteSession={WinAPI.IsRemoteSession()}, sessionAllowedNow={WinAPI.IsCurrentSessionAllowed()}, experimental={WinAPI.KeepConnectionExperimental}, forceTearDown={SecureDesktopPolicy.ForceTearDownOnSecureDesktop}, wouldKeepConnectionOnLock={wouldKeepOnLock}.");

        // FORK PATCH (P1-7c): the honest side effect of keeping the connection.
        // Upstream hands the ports to the logon-desktop instance on lock, which is also how the lock
        // screen gets a working pointer. When we keep the connection, that instance cannot bind, so
        // lock-screen input depends entirely on P1-8 (secure-desktop injection), which is NOT verified.
        // Measured on the target machine: the service is Stopped yet a "winlogon" instance still runs.
        // This warning is the only place a user would learn why the lock screen may feel dead, and it
        // points at the tested escape hatch.
        if (wouldKeepOnLock && peerInstances > 0 && !SecureDesktopPolicy.ForceTearDownOnSecureDesktop)
        {
            Logger.Log($"P1-7c: keeping the connection while {peerInstances} other MWB instance(s) exist. If one of them is the logon-desktop instance it will NOT be able to take the ports, so lock-screen input depends on P1-8 (unverified). If the lock screen turns out to have no pointer, set MWB_FORCE_TEARDOWN_ON_SECURE_DESKTOP=1 to restore the upstream handover.");
        }

        // FORK PATCH (P1-8): separate the two questions that used to be bundled together.
        //   stage 1/2 (verifiable here): OpenInputDesktop + SetThreadDesktop work in this session.
        //   stage 3   (needs a lock):   the same calls succeed against the SECURE desktop.
        // Without this split, a failed real lock-screen test would be ambiguous: wrong machine
        // permissions, or broken code?
        bool probeAttached = WinAPI.TryProbeAttachOnDisposableThread(out string probeDesktop, out int probeError);
        Logger.Log($"P1-8: attach probe -> attachedOnThrowawayThread={probeAttached}, myDesktop='{WinAPI.GetMyDesktop()}', inputDesktop='{probeDesktop}', err={probeError}, experimental={WinAPI.KeepConnectionExperimental}.");

        /* TODO: Telemetry for the matrix? */
    }

    private static void SystemEvents_PowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        Helper.WndProcCounter++;

        if (e.Mode is PowerModes.Resume or PowerModes.Suspend)
        {
            Logger.TelemetryLogTrace($"{nameof(SystemEvents_PowerModeChanged)}: {e.Mode}", SeverityLevel.Information);
            LastResumeSuspendTime = DateTime.UtcNow;
            MachineStuff.SwitchToMultipleMode(false, true);
        }
    }

    private static void CreateHelperThreads()
    {
        // NOTE(@yuyoyuppe): service crashes while trying to obtain this info, disabling.
        /*
        Thread watchDogThread = new(new ThreadStart(WatchDogThread), nameof(WatchDogThread));
        watchDogThread.Priority = ThreadPriority.Highest;
        watchDogThread.Start();
        */

        Common.helper = new Thread(new ThreadStart(Helper.HelperThread), "Helper Thread");
        Common.helper.SetApartmentState(ApartmentState.STA);
        Common.helper.Start();

        // FORK PATCH (P1-12): periodic link snapshot plus a re-dial when no message link is up.
        LinkWatchdog.Start();
    }

    private static void AskHelperThreadsToExit(int waitTime)
    {
        Helper.signalHelperToExit = true;
        Helper.signalWatchDogToExit = true;
        _ = Common.EvSwitch.Set();

        int c = 0;
        if (Common.helper != null && c < waitTime)
        {
            while (Helper.signalHelperToExit)
            {
                Thread.Sleep(1);
            }

            Common.helper = null;
        }
    }

    internal static void Cleanup()
    {
        try
        {
            Common.SendByeBye();

            // UnhookClipboard();
            AskHelperThreadsToExit(500);
            Common.MainForm.NotifyIcon.Visible = false;
            Common.MainForm.NotifyIcon.Dispose();
            Common.CloseAllFormsAndHooks();

            Common.DoSomethingInUIThread(() =>
            {
                Common.Sk?.Close(true);
            });
        }
        catch (Exception e)
        {
            Logger.Log(e);
        }
    }

    private static long lastReleaseAllKeysCall;

    internal static void ReleaseAllKeys()
    {
        if (Math.Abs(Common.GetTick() - lastReleaseAllKeysCall) < 2000)
        {
            return;
        }

        lastReleaseAllKeysCall = Common.GetTick();

        KEYBDDATA kd;
        kd.dwFlags = (int)WM.LLKHF.UP;

        VK[] keys = new VK[]
        {
            VK.LSHIFT, VK.LCONTROL, VK.LMENU, VK.LWIN, VK.RSHIFT,
            VK.RCONTROL, VK.RMENU, VK.RWIN, VK.SHIFT, VK.MENU, VK.CONTROL,
        };

        Logger.LogDebug("***** ReleaseAllKeys has been called! *****:");

        foreach (VK vk in keys)
        {
            if ((NativeMethods.GetAsyncKeyState((IntPtr)vk) & 0x8000) != 0)
            {
                Logger.LogDebug(vk.ToString() + " is down, release it...");
                Common.Hook?.ResetLastSwitchKeys(); // Sticky key can turn ALL PC mode on (CtrlCtrlCtrl)
                kd.wVk = (int)vk;
                InputSimulation.SendKey(kd);
                Common.Hook?.ResetLastSwitchKeys();
            }
        }
    }

    private static void NetworkChange_NetworkAvailabilityChanged(object sender, NetworkAvailabilityEventArgs e)
    {
        Logger.LogDebug("NetworkAvailabilityEventArgs.IsAvailable: " + e.IsAvailable.ToString(CultureInfo.InvariantCulture));
        Helper.WndProcCounter++;
        ScheduleReopenSocketsDueToNetworkChanges(!e.IsAvailable);
    }

    private static void ScheduleReopenSocketsDueToNetworkChanges(bool closeSockets = true)
    {
        if (closeSockets)
        {
            // Slept/hibernated machine may still have the sockets' status as Connected:( (unchanged) so it would not re-connect after a timeout when waking up.
            // Closing the sockets when it is going to sleep/hibernate will trigger the reconnection faster when it wakes up.
            Common.DoSomethingInUIThread(
                () =>
            {
                SocketStuff s = Common.Sk;
                Common.Sk = null;
                s?.Close(false);
            },
                true);
        }

        if (!WinAPI.IsMyDesktopActive())
        {
            PleaseReopenSocket = 0;
        }
        else if (PleaseReopenSocket != 10)
        {
            PleaseReopenSocket = 10;
        }
    }
}
