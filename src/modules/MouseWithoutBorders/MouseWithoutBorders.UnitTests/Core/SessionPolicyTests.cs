// Copyright (c) Microsoft Corporation
// The Microsoft Corporation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders.UnitTests.Core;

/// <summary>
/// FORK PATCH (P1-7e): the keep-connection decision is gated by SessionPolicy, whose upstream rule is
/// "am I the CONSOLE session?". On the target machine the user works over Remote Desktop (session 1,
/// rdp-tcp#0) while the console session is 8, so that rule answered "no" forever and the fix silently
/// degraded to the upstream teardown. A real lock on that machine logged
/// sessionAllowed=False / keepConnection=False - i.e. the exact symptom being fixed.
///
/// These cases pin the corrected rule, including the cases where a remote session must NOT be allowed.
/// </summary>
[TestClass]
public sealed class SessionPolicyTests
{
    private const uint Console = 8;
    private const int RdpSession = 1;

    [TestMethod]
    public void ConsoleSessionIsAlwaysAllowed()
    {
        SessionPolicy policy = SessionPolicy.FromConfiguration(flagValue: null, serviceMode: false, runningAsSystem: false, desktopName: "default");

        Assert.IsTrue(policy.IsSessionAllowed((int)Console, Console, remoteSession: false, runOnLogonDesktop: false, runOnScrSaverDesktop: false));
    }

    [TestMethod]
    public void NonConsoleSessionIsRefusedWithoutRemoteDesktopSupport()
    {
        SessionPolicy policy = SessionPolicy.FromConfiguration(null, false, false, "default");

        Assert.IsFalse(policy.IsSessionAllowed(RdpSession, Console, remoteSession: false, runOnLogonDesktop: false, runOnScrSaverDesktop: false));
    }

    [TestMethod]
    public void RemoteDesktopSessionIsAllowedEvenThoughItIsNotTheConsole()
    {
        SessionPolicy policy = SessionPolicy.FromConfiguration(null, false, false, "default");

        Assert.IsTrue(policy.IsSessionAllowed(RdpSession, Console, remoteSession: true, runOnLogonDesktop: false, runOnScrSaverDesktop: false));
    }

    [TestMethod]
    [DataRow(true, false)]
    [DataRow(false, true)]
    public void LogonAndScreenSaverInstancesAreNeverTreatedAsTheUsersSession(bool onLogon, bool onScrSaver)
    {
        SessionPolicy policy = SessionPolicy.FromConfiguration(null, false, false, "default");

        Assert.IsFalse(policy.IsSessionAllowed(RdpSession, Console, remoteSession: true, runOnLogonDesktop: onLogon, runOnScrSaverDesktop: onScrSaver));
    }

    [TestMethod]
    public void NegativeSessionIdIsAlwaysRefused()
    {
        SessionPolicy policy = SessionPolicy.FromConfiguration(null, false, false, "default");

        Assert.IsFalse(policy.IsSessionAllowed(-1, Console, remoteSession: true, runOnLogonDesktop: false, runOnScrSaverDesktop: false));
    }

    [TestMethod]
    public void TheTwoArgumentFormKeepsTheUpstreamBehaviour()
    {
        SessionPolicy policy = SessionPolicy.FromConfiguration(null, false, false, "default");

        // No remote support, no roles: identical to the upstream rule.
        Assert.IsTrue(policy.IsSessionAllowed((int)Console, Console));
        Assert.IsFalse(policy.IsSessionAllowed(RdpSession, Console));
    }
}
