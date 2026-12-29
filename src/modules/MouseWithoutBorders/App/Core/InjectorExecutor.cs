// Copyright (c) Microsoft Corporation
// The Microsoft Corporation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using System;
using System.Collections.Generic;
using System.Security.Principal;
using System.Threading;

using MouseWithoutBorders.Class;

namespace MouseWithoutBorders.Core;

/// <summary>
/// FORK PATCH (P1-11): the SYSTEM-side counterpart of the default instance's input forwarding.
/// The winlogon-desktop instance (started by the service with the "winlogon" argument, running as
/// SYSTEM) starts this executor once at startup. It listens on the per-session injector pipe,
/// verifies the caller and injects mouse/keyboard events into its own (winlogon) desktop through
/// the raw SendInput API.
///
/// Why raw SendInput: the WinRT InputInjector used by the default instance is not reliable on the
/// secure winlogon desktop, and the whole point of this executor is that the SYSTEM process is
/// already ON that desktop, so SendInput is allowed there.
/// </summary>
internal static class InjectorExecutor
{
    private static CancellationTokenSource serverCts;

    /// <summary>
    /// Start the executor server if this process is the winlogon-desktop instance. Safe to call
    /// from any instance: the default instance is a no-op here.
    /// </summary>
    internal static void EnsureStarted()
    {
        if (!Common.RunOnLogonDesktop || Common.RunWithNoAdminRight)
        {
            return;
        }

        if (serverCts != null)
        {
            return;
        }

        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            SecurityIdentifier processUser = identity.User ?? throw new InvalidOperationException("The injector executor has no user SID.");
            int sessionId = Common.CurrentProcess?.SessionId ?? System.Diagnostics.Process.GetCurrentProcess().SessionId;

            // The pipe ACL and the client verification both use the interactive user of this
            // session (the default instance's account). When this process is SYSTEM we resolve it
            // from the session token; otherwise fall back to our own SID.
            SecurityIdentifier allowedUser = processUser.IsWellKnown(WellKnownSidType.LocalSystemSid)
                ? Program.GetInteractiveSessionUserSid(sessionId)
                : processUser;

            if (processUser.IsWellKnown(WellKnownSidType.LocalSystemSid))
            {
                Microsoft.PowerToys.Settings.UI.Library.Utilities.MouseWithoutBordersIpc.GrantCurrentProcessQueryAccess(allowedUser);
            }

            serverCts = new CancellationTokenSource();
            string pipeName = InjectorIpc.GetPipeName(sessionId);
            InjectorIpc.StartServer(
                pipeName,
                allowedUser,
                sessionId,
                InjectRequest,
                serverCts.Token);

            Logger.Log($"P1-11: injector executor listening on {pipeName} as SYSTEM={processUser.IsWellKnown(WellKnownSidType.LocalSystemSid)}.");
        }
        catch (Exception e)
        {
            Logger.Log("P1-11: injector executor failed to start: " + e.Message);
        }
    }

    private static bool InjectRequest(InjectorIpcClientRequest request)
    {
        try
        {
            switch (request.Kind)
            {
                case "M":
                    return InjectMouse(request.X, request.Y, request.WheelDelta, request.Flags);
                case "K":
                    return InjectKey(request.KeyCode, request.Flags);
                case "P":
                    return true;
                default:
                    return false;
            }
        }
        catch (Exception e)
        {
            Logger.LogDebug("P1-11: executor inject failed: " + e.Message);
            return false;
        }
    }

    /// <summary>
    /// Convert one forwarded mouse event (MOUSEDATA wire layout) into a raw SendInput call on this
    /// thread's desktop (the winlogon desktop the executor is attached to).
    /// </summary>
    private static bool InjectMouse(int x, int y, int wheelDelta, int dwFlags)
    {
        NativeMethods.INPUT64 input = default;
        input.type = 0;

        // Absolute coordinates are the 0..65535 range the default instance computed in SendMouse.
        input.mi.dx = x;
        input.mi.dy = y;
        input.mi.mouseData = wheelDelta;

        switch (dwFlags)
        {
            case WM.WM_MOUSEMOVE:
                input.mi.dwFlags |= (int)(NativeMethods.MOUSEEVENTF.MOVE | NativeMethods.MOUSEEVENTF.ABSOLUTE);
                break;
            case WM.WM_LBUTTONDOWN:
                input.mi.dwFlags |= (int)NativeMethods.MOUSEEVENTF.LEFTDOWN;
                break;
            case WM.WM_LBUTTONUP:
                input.mi.dwFlags |= (int)NativeMethods.MOUSEEVENTF.LEFTUP;
                break;
            case WM.WM_RBUTTONDOWN:
                input.mi.dwFlags |= (int)NativeMethods.MOUSEEVENTF.RIGHTDOWN;
                break;
            case WM.WM_RBUTTONUP:
                input.mi.dwFlags |= (int)NativeMethods.MOUSEEVENTF.RIGHTUP;
                break;
            case WM.WM_MBUTTONDOWN:
                input.mi.dwFlags |= (int)NativeMethods.MOUSEEVENTF.MIDDLEDOWN;
                break;
            case WM.WM_MBUTTONUP:
                input.mi.dwFlags |= (int)NativeMethods.MOUSEEVENTF.MIDDLEUP;
                break;
            case WM.WM_MOUSEWHEEL:
                input.mi.dwFlags |= (int)NativeMethods.MOUSEEVENTF.WHEEL;
                break;
            case WM.WM_MOUSEHWHEEL:
                input.mi.dwFlags |= (int)NativeMethods.MOUSEEVENTF.HWHEEL;
                break;
            case WM.WM_XBUTTONDOWN:
                input.mi.dwFlags |= (int)NativeMethods.MOUSEEVENTF.XDOWN;
                break;
            case WM.WM_XBUTTONUP:
                input.mi.dwFlags |= (int)NativeMethods.MOUSEEVENTF.XUP;
                break;
            default:
                return false;
        }

        NativeMethods.INPUT64[] inputs = { input };
        return NativeMethods.SendInput64(1, inputs, System.Runtime.InteropServices.Marshal.SizeOf(input)) == 1;
    }

    /// <summary>
    /// Convert one forwarded keyboard event (KEYBDDATA wire layout) into a raw SendInput call.
    /// </summary>
    private static bool InjectKey(int wVk, int dwFlags)
    {
        NativeMethods.KEYEVENTF flags = NativeMethods.KEYEVENTF.KEYDOWN;
        if ((dwFlags & (int)WM.LLKHF.UP) == (int)WM.LLKHF.UP)
        {
            flags = NativeMethods.KEYEVENTF.KEYUP;
        }

        if ((dwFlags & (int)WM.LLKHF.EXTENDED) == (int)WM.LLKHF.EXTENDED)
        {
            flags |= NativeMethods.KEYEVENTF.EXTENDEDKEY;
        }

        NativeMethods.INPUT64 input = default;
        input.type = 1;
        input.ki.wVk = (short)wVk;
        input.ki.wScan = (short)NativeMethods.MapVirtualKey((uint)wVk, 0);
        input.ki.dwFlags = (int)flags;
        input.ki.time = 0;

        NativeMethods.INPUT64[] inputs = { input };
        return NativeMethods.SendInput64(1, inputs, System.Runtime.InteropServices.Marshal.SizeOf(input)) == 1;
    }

    /// <summary>Test seam: stop the executor (used by unit tests only).</summary>
    internal static void StopForTests()
    {
        serverCts?.Cancel();
        serverCts?.Dispose();
        serverCts = null;
    }
}
