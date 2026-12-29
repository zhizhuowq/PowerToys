// Copyright (c) Microsoft Corporation
// The Microsoft Corporation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using System;

namespace MouseWithoutBorders.Core;

internal sealed class SessionPolicy
{
    internal const string AllowNonConsoleEnvironmentVariable = "POWERTOYS_MWB_ALLOW_NONCONSOLE";

    private SessionPolicy(bool allowNonConsole)
    {
        AllowNonConsole = allowNonConsole;
    }

    internal static SessionPolicy Current { get; private set; } = new(false);

    internal bool AllowNonConsole { get; }

    internal static bool IsUiTestBuild
    {
        get
        {
#if MWB_UI_TEST
            return true;
#else
            return false;
#endif
        }
    }

    internal static void Initialize(bool serviceMode, bool runningAsSystem, string desktopName, bool allowNonConsoleSessions = false)
    {
        string flagValue = null;
#if DEBUG
        flagValue = Environment.GetEnvironmentVariable(AllowNonConsoleEnvironmentVariable);
#endif

        Current = FromConfiguration(
            flagValue,
            serviceMode,
            runningAsSystem,
            desktopName,
            allowNonConsoleSessions);
    }

    internal static SessionPolicy FromConfiguration(string flagValue, bool serviceMode, bool runningAsSystem, string desktopName, bool allowNonConsoleSessions = false)
    {
        var optedIn = false;
#if DEBUG || MWB_UI_TEST
        optedIn = allowNonConsoleSessions;
#endif
#if DEBUG
        optedIn |= string.Equals(flagValue, "1", StringComparison.Ordinal);
#endif

        var allowNonConsole = optedIn &&
            !serviceMode &&
            !runningAsSystem &&
            string.Equals(desktopName, "default", StringComparison.OrdinalIgnoreCase);

        return new SessionPolicy(allowNonConsole);
    }

    internal bool IsSessionAllowed(int sessionId, uint activeConsoleSessionId)
    {
        return IsSessionAllowed(sessionId, activeConsoleSessionId, remoteSession: false, runOnLogonDesktop: false, runOnScrSaverDesktop: false);
    }

    /// <summary>
    /// FORK PATCH (P1-7e): pure form of the session rule, so the Remote Desktop case can be tested.
    ///
    /// Upstream's rule is "am I the CONSOLE session?". Measured on the target machine that is false forever:
    /// the user works over RDP (rdp-tcp#0, session 1) while the console session is 8, so the answer was
    /// always no and the keep-connection decision always degraded to the upstream teardown. A lock captured
    /// on that machine logged sessionAllowed=False / keepConnection=False, which is exactly the bug the
    /// user complains about.
    ///
    /// A remote session we are running inside IS the user's interactive session, so it is allowed - except
    /// for the logon/screensaver instances, whose desktop is their whole purpose and must not be treated
    /// as the user's session.
    /// </summary>
    internal bool IsSessionAllowed(int sessionId, uint activeConsoleSessionId, bool remoteSession, bool runOnLogonDesktop, bool runOnScrSaverDesktop)
    {
        if (sessionId < 0)
        {
            return false;
        }

        if (sessionId == activeConsoleSessionId || AllowNonConsole)
        {
            return true;
        }

        return remoteSession && !runOnLogonDesktop && !runOnScrSaverDesktop;
    }
}
