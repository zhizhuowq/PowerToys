// Copyright (c) Microsoft Corporation
// The Microsoft Corporation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

using MouseWithoutBorders.Class;

// <summary>
//     Screen/Desktop helper functions.
// </summary>
// <history>
//     2008 created by Truong Do (ductdo).
//     2009-... modified by Truong Do (TruongDo).
//     2023- Included in PowerToys.
// </history>
namespace MouseWithoutBorders.Core;

// Desktops, and GetScreenConfig routines
internal static class WinAPI
{
    private static MyRectangle newDesktopBounds;
    private static MyRectangle newPrimaryScreenBounds;
    private static string activeDesktop;

    private static string ActiveDesktop => WinAPI.activeDesktop;

    internal static void SystemEvents_DisplaySettingsChanged(object sender, EventArgs e)
    {
        GetScreenConfig();
    }

    internal static readonly List<Point> SensitivePoints = new();

    private static bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdcMonitor, ref NativeMethods.RECT lprcMonitor, IntPtr dwData)
    {
        // lprcMonitor is wrong!!! => using GetMonitorInfo(...)
        // Log(String.Format( CultureInfo.CurrentCulture,"MONITOR: l{0}, t{1}, r{2}, b{3}", lprcMonitor.Left, lprcMonitor.Top, lprcMonitor.Right, lprcMonitor.Bottom));
        NativeMethods.MonitorInfoEx mi = default;
        mi.cbSize = Marshal.SizeOf(mi);
        _ = NativeMethods.GetMonitorInfo(hMonitor, ref mi);

        try
        {
            // For logging only
            _ = NativeMethods.GetDpiForMonitor(hMonitor, 0, out uint dpiX, out uint dpiY);
            Logger.Log(string.Format(CultureInfo.CurrentCulture, "MONITOR: ({0}, {1}, {2}, {3}). DPI: ({4}, {5})", mi.rcMonitor.Left, mi.rcMonitor.Top, mi.rcMonitor.Right, mi.rcMonitor.Bottom, dpiX, dpiY));
        }
        catch (DllNotFoundException)
        {
            Logger.Log("GetDpiForMonitor is unsupported in Windows 7 and lower.");
        }
        catch (EntryPointNotFoundException)
        {
            Logger.Log("GetDpiForMonitor is unsupported in Windows 7 and lower.");
        }
        catch (Exception e)
        {
            Logger.Log(e);
        }

        if (mi.rcMonitor.Left == 0 && mi.rcMonitor.Top == 0 && mi.rcMonitor.Right != 0 && mi.rcMonitor.Bottom != 0)
        {
            // Primary screen
            _ = Interlocked.Exchange(ref Common.screenWidth, mi.rcMonitor.Right - mi.rcMonitor.Left);
            _ = Interlocked.Exchange(ref Common.screenHeight, mi.rcMonitor.Bottom - mi.rcMonitor.Top);

            newPrimaryScreenBounds.Left = mi.rcMonitor.Left;
            newPrimaryScreenBounds.Top = mi.rcMonitor.Top;
            newPrimaryScreenBounds.Right = mi.rcMonitor.Right;
            newPrimaryScreenBounds.Bottom = mi.rcMonitor.Bottom;
        }
        else
        {
            if (mi.rcMonitor.Left < newDesktopBounds.Left)
            {
                newDesktopBounds.Left = mi.rcMonitor.Left;
            }

            if (mi.rcMonitor.Top < newDesktopBounds.Top)
            {
                newDesktopBounds.Top = mi.rcMonitor.Top;
            }

            if (mi.rcMonitor.Right > newDesktopBounds.Right)
            {
                newDesktopBounds.Right = mi.rcMonitor.Right;
            }

            if (mi.rcMonitor.Bottom > newDesktopBounds.Bottom)
            {
                newDesktopBounds.Bottom = mi.rcMonitor.Bottom;
            }
        }

        lock (SensitivePoints)
        {
            SensitivePoints.Add(new Point(mi.rcMonitor.Left, mi.rcMonitor.Top));
            SensitivePoints.Add(new Point(mi.rcMonitor.Right, mi.rcMonitor.Top));
            SensitivePoints.Add(new Point(mi.rcMonitor.Right, mi.rcMonitor.Bottom));
            SensitivePoints.Add(new Point(mi.rcMonitor.Left, mi.rcMonitor.Bottom));
        }

        return true;
    }

    internal static void GetScreenConfig()
    {
        try
        {
            Logger.LogDebug("==================== GetScreenConfig started");
            newDesktopBounds = new MyRectangle();
            newPrimaryScreenBounds = new MyRectangle();
            newDesktopBounds.Left = newPrimaryScreenBounds.Left = Screen.PrimaryScreen.Bounds.Left;
            newDesktopBounds.Top = newPrimaryScreenBounds.Top = Screen.PrimaryScreen.Bounds.Top;
            newDesktopBounds.Right = newPrimaryScreenBounds.Right = Screen.PrimaryScreen.Bounds.Right;
            newDesktopBounds.Bottom = newPrimaryScreenBounds.Bottom = Screen.PrimaryScreen.Bounds.Bottom;

            Logger.Log(string.Format(
                CultureInfo.CurrentCulture,
                "logon = {0} PrimaryScreenBounds = {1},{2},{3},{4} desktopBounds = {5},{6},{7},{8}",
                Common.RunOnLogonDesktop,
                WinAPI.newPrimaryScreenBounds.Left,
                WinAPI.newPrimaryScreenBounds.Top,
                WinAPI.newPrimaryScreenBounds.Right,
                WinAPI.newPrimaryScreenBounds.Bottom,
                WinAPI.newDesktopBounds.Left,
                WinAPI.newDesktopBounds.Top,
                WinAPI.newDesktopBounds.Right,
                WinAPI.newDesktopBounds.Bottom));

#if USE_MANAGED_ROUTINES
            // Managed routines do not work well when running on secure desktop:(
            screenWidth = Screen.PrimaryScreen.Bounds.Width;
            screenHeight = Screen.PrimaryScreen.Bounds.Height;
            screenCount = Screen.AllScreens.Length;
            for (int i = 0; i < Screen.AllScreens.Length; i++)
            {
                if (Screen.AllScreens[i].Bounds.Left < desktopBounds.Left) desktopBounds.Left = Screen.AllScreens[i].Bounds.Left;
                if (Screen.AllScreens[i].Bounds.Top < desktopBounds.Top) desktopBounds.Top = Screen.AllScreens[i].Bounds.Top;
                if (Screen.AllScreens[i].Bounds.Right > desktopBounds.Right) desktopBounds.Right = Screen.AllScreens[i].Bounds.Right;
                if (Screen.AllScreens[i].Bounds.Bottom > desktopBounds.Bottom) desktopBounds.Bottom = Screen.AllScreens[i].Bounds.Bottom;
            }
#else
            lock (SensitivePoints)
            {
                SensitivePoints.Clear();
            }

            NativeMethods.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, MonitorEnumProc, IntPtr.Zero);

            // 1000 calls to EnumDisplayMonitors cost a dozen of milliseconds
#endif
            Interlocked.Exchange(ref MachineStuff.desktopBounds, newDesktopBounds);
            Interlocked.Exchange(ref MachineStuff.primaryScreenBounds, newPrimaryScreenBounds);

            Logger.Log(string.Format(
                CultureInfo.CurrentCulture,
                "logon = {0} PrimaryScreenBounds = {1},{2},{3},{4} desktopBounds = {5},{6},{7},{8}",
                Common.RunOnLogonDesktop,
                MachineStuff.PrimaryScreenBounds.Left,
                MachineStuff.PrimaryScreenBounds.Top,
                MachineStuff.PrimaryScreenBounds.Right,
                MachineStuff.PrimaryScreenBounds.Bottom,
                MachineStuff.DesktopBounds.Left,
                MachineStuff.DesktopBounds.Top,
                MachineStuff.DesktopBounds.Right,
                MachineStuff.DesktopBounds.Bottom));

            Logger.Log("==================== GetScreenConfig ended");
        }
        catch (Exception e)
        {
            Logger.Log(e);
        }
    }

#if USING_SCREEN_SAVER_ROUTINES
            [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern int PostMessage(IntPtr hWnd, int wMsg, int wParam, int lParam);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern IntPtr OpenDesktop(string hDesktop, int Flags, bool Inherit, UInt32 DesiredAccess);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern bool CloseDesktop(IntPtr hDesktop);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern bool EnumDesktopWindows( IntPtr hDesktop, EnumDesktopWindowsProc callback, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern bool SystemParametersInfo(int uAction, int uParam, ref int pvParam, int flags);

    private delegate bool EnumDesktopWindowsProc(IntPtr hDesktop, IntPtr lParam);
    private const int WM_CLOSE = 16;
    private const int SPI_GETSCREENSAVERRUNNING = 114;

    internal static bool IsScreenSaverRunning()
    {
        int isRunning = 0;
        SystemParametersInfo(SPI_GETSCREENSAVERRUNNING, 0,ref isRunning, 0);
        return (isRunning != 0);
    }

    internal static void CloseScreenSaver()
    {
        IntPtr hDesktop = OpenDesktop("Screen-saver", 0, false, DESKTOP_READOBJECTS | DESKTOP_WRITEOBJECTS);
        if (hDesktop != IntPtr.Zero)
        {
            LogDebug("Closing screen saver...");
            EnumDesktopWindows(hDesktop, new EnumDesktopWindowsProc(CloseScreenSaverFunc), IntPtr.Zero);
            CloseDesktop(hDesktop);
        }
    }

    private static bool CloseScreenSaverFunc(IntPtr hWnd, IntPtr lParam)
    {
        if (IsWindowVisible(hWnd))
        {
            LogDebug("Posting WM_CLOSE to " + hWnd.ToString(CultureInfo.InvariantCulture));
            PostMessage(hWnd, WM_CLOSE, 0, 0);
        }
        return true;
    }
#endif

    internal static string GetMyDesktop()
    {
        byte[] arThreadDesktop = new byte[256];
        IntPtr hD = NativeMethods.GetThreadDesktop(NativeMethods.GetCurrentThreadId());
        if (hD != IntPtr.Zero)
        {
            _ = NativeMethods.GetUserObjectInformation(hD, NativeMethods.UOI_NAME, arThreadDesktop, arThreadDesktop.Length, out _);
            return Common.GetString(arThreadDesktop).Replace("\0", string.Empty);
        }

        return string.Empty;
    }

    internal static string GetInputDesktop()
    {
        byte[] arInputDesktop = new byte[256];
        IntPtr hD = NativeMethods.OpenInputDesktop(0, false, NativeMethods.DESKTOP_READOBJECTS);
        if (hD != IntPtr.Zero)
        {
            _ = NativeMethods.GetUserObjectInformation(hD, NativeMethods.UOI_NAME, arInputDesktop, arInputDesktop.Length, out _);
            return Common.GetString(arInputDesktop).Replace("\0", string.Empty);
        }

        return string.Empty;
    }

    private static void StartMMService(string desktopToRunMouseWithoutBordersOn)
    {
        if (!Common.RunWithNoAdminRight)
        {
            Logger.LogDebug("*** Starting on active Desktop: " + desktopToRunMouseWithoutBordersOn);
            Service.StartMouseWithoutBordersService(desktopToRunMouseWithoutBordersOn);
        }
    }

    internal static void CheckForDesktopSwitchEvent(bool cleanupIfExit)
    {
        try
        {
            if (!IsMyDesktopActive() || !IsCurrentSessionAllowed())
            {
                Helper.RunDDHelper(true);
                int waitCount = 20;

                while (NativeMethods.WTSGetActiveConsoleSessionId() == 0xFFFFFFFF && waitCount > 0)
                {
                    waitCount--;
                    Logger.LogDebug("The session is detached/attached.");
                    Thread.Sleep(500);
                }

                string myDesktop = GetMyDesktop();
                activeDesktop = GetInputDesktop();

                Logger.LogDebug("*** Active Desktop = " + activeDesktop);
                Logger.LogDebug("*** My Desktop = " + myDesktop);

                if (myDesktop.Equals(activeDesktop, StringComparison.OrdinalIgnoreCase))
                {
                    Logger.LogDebug("*** Active Desktop == My Desktop (TS session)");
                }

                if (!activeDesktop.Equals("winlogon", StringComparison.OrdinalIgnoreCase) &&
                    !activeDesktop.Equals("default", StringComparison.OrdinalIgnoreCase) &&
                    !activeDesktop.Equals("disconnect", StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        StartMMService(activeDesktop);
                    }
                    catch (Exception e)
                    {
                        Logger.Log($"{nameof(CheckForDesktopSwitchEvent)}: {e}");
                    }
                }
                else
                {
                    if (!myDesktop.Equals(activeDesktop, StringComparison.OrdinalIgnoreCase))
                    {
                        Logger.Log("*** Active Desktop <> My Desktop");
                    }

                    uint sid = NativeMethods.WTSGetActiveConsoleSessionId();

                    if (Process.GetProcessesByName(Common.BinaryName).Any(p => (uint)p.SessionId == sid))
                    {
                        Logger.Log("Found MouseWithoutBorders on the active session!");
                    }
                    else
                    {
                        Logger.Log("MouseWithoutBorders not found on the active session!");
                        StartMMService(null);
                    }
                }

                if (!myDesktop.Equals("winlogon", StringComparison.OrdinalIgnoreCase) &&
                    !myDesktop.Equals("default", StringComparison.OrdinalIgnoreCase))
                {
                    Logger.LogDebug("*** Desktop inactive, exiting: " + myDesktop);
                    Setting.Values.LastX = Common.JUST_GOT_BACK_FROM_SCREEN_SAVER;
                    if (cleanupIfExit)
                    {
                        InitAndCleanup.Cleanup();
                    }

                    Process.GetCurrentProcess().KillProcess();
                }
            }
        }
        catch (Exception e)
        {
            Logger.Log(e);
        }
    }

    private static Point p;

    internal static bool IsCurrentSessionAllowed()
    {
        // FORK PATCH (P1-7e): the Remote Desktop case is part of the rule now, so it is testable
        // (SessionPolicyTests) instead of living in this Win32 wrapper.
        return SessionPolicy.Current.IsSessionAllowed(
            Common.CurrentProcess.SessionId,
            NativeMethods.WTSGetActiveConsoleSessionId(),
            remoteSession: IsRemoteSession(),
            runOnLogonDesktop: Common.RunOnLogonDesktop,
            runOnScrSaverDesktop: Common.RunOnScrSaverDesktop);
    }

    /// <summary>True when this process is running inside a Remote Desktop session.</summary>
    internal static bool IsRemoteSession()
    {
        try
        {
            return NativeMethods.GetSystemMetrics(NativeMethods.SM_REMOTESESSION) != 0;
        }
        catch (Exception e)
        {
            Logger.LogDebug("IsRemoteSession: " + e.Message);
            return false;
        }
    }

    internal static bool IsMyDesktopActive()
    {
        return NativeMethods.GetCursorPos(ref p);
    }

    // FORK PATCH (P1-8, experimental): when the input desktop is the secure desktop, try to move
    // the calling thread onto it so SendInput can reach the logon UI. Only attempted when the
    // experimental switch is on AND we are demonstrably not on the input desktop, so normal
    // operation is untouched; on any failure we fall back to the previous behaviour.
    internal static bool KeepConnectionExperimental { get; } =
        string.Equals(Environment.GetEnvironmentVariable("MWB_KEEP_CONNECTION_ON_SECURE_DESKTOP"), "1", StringComparison.Ordinal);

    private static IntPtr inputDesktopForInjection;

    private static bool attachOutcomeLogged;

    [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetThreadDesktop(IntPtr hDesktop);

    [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
    private static extern bool CloseDesktop(IntPtr hDesktop);

    internal static bool TryAttachToInputDesktop()
    {
        if (IsMyDesktopActive())
        {
            return true;
        }

        try
        {
            if (inputDesktopForInjection != IntPtr.Zero)
            {
                return true;
            }

            // DESKTOP_READOBJECTS | DESKTOP_ENUMERATE | DESKTOP_WRITEOBJECTS
            IntPtr h = NativeMethods.OpenInputDesktop(0, false, 0x0001 | 0x0040 | 0x0080);
            if (h == IntPtr.Zero)
            {
                LogAttachOutcomeOnce(false, System.Runtime.InteropServices.Marshal.GetLastWin32Error(), "OpenInputDesktop");
                return false;
            }

            if (!SetThreadDesktop(h))
            {
                LogAttachOutcomeOnce(false, System.Runtime.InteropServices.Marshal.GetLastWin32Error(), "SetThreadDesktop");
                CloseDesktop(h);
                return false;
            }

            inputDesktopForInjection = h;
            LogAttachOutcomeOnce(true, 0, null);
            return true;
        }
        catch (Exception e)
        {
            Logger.Log(e);
            return false;
        }
    }

    // FORK PATCH (P1-8): log the outcome ONCE per process at a severity that survives normal
    // logging, so a real lock-screen test leaves an unambiguous trace of whether injection
    // into the secure desktop is actually possible on the target machine.
    private static void LogAttachOutcomeOnce(bool success, int error, string stage)
    {
        if (attachOutcomeLogged)
        {
            return;
        }

        attachOutcomeLogged = true;
        if (success)
        {
            Logger.Log("P1-8: attached the injection thread to the input desktop; secure-desktop input is active.");
        }
        else
        {
            Logger.Log($"P1-8: could not attach to the input desktop ({stage} failed, err={error}); secure-desktop input will not work.");
        }
    }

    /// <summary>
    /// FORK PATCH (P1-8): a probe that answers "do the two Win32 calls work in THIS session?"
    /// separately from "will they work against the secure desktop?", which still needs a real lock.
    ///
    /// It runs on a throwaway thread because SetThreadDesktop permanently rebinds the calling thread;
    /// doing it on the UI thread would be reckless. Nothing is shared with the production path: this
    /// does not set <c>inputDesktopForInjection</c> and does not consume the once-only log flag, so a
    /// later real lock-screen attempt still reports its own outcome.
    /// </summary>
    internal static bool TryProbeAttachOnDisposableThread(out string inputDesktopName, out int error)
    {
        bool attached = false;
        int setDesktopError = 0;
        string name = string.Empty;

        // Fully qualified on purpose: "Thread" in this file binds to the project's own
        // MouseWithoutBorders.Core.Thread wrapper, which has no disposable-thread API.
        System.Threading.Thread probe = new(() =>
        {
            IntPtr h = NativeMethods.OpenInputDesktop(0, false, 0x0001 | 0x0040 | 0x0080);
            if (h == IntPtr.Zero)
            {
                setDesktopError = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
                return;
            }

            try
            {
                byte[] buffer = new byte[256];
                if (NativeMethods.GetUserObjectInformation(h, NativeMethods.UOI_NAME, buffer, buffer.Length, out _))
                {
                    name = Common.GetString(buffer).Replace("\0", string.Empty);
                }

                attached = SetThreadDesktop(h);
                if (!attached)
                {
                    setDesktopError = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
                }
            }
            finally
            {
                _ = CloseDesktop(h);
            }
        })
        {
            IsBackground = true,
            Name = "MWB P1-8 probe",
        };

        try
        {
            probe.Start();
            if (!probe.Join(3000))
            {
                // A hung probe must never hold up start-up; report it as a failed stage.
                attached = false;
                setDesktopError = -1;
            }
        }
        catch (Exception e)
        {
            Logger.Log(e);
            attached = false;
            setDesktopError = -1;
        }

        inputDesktopName = name;
        error = setDesktopError;
        return attached;
    }
}
