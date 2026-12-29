// Copyright (c) Microsoft Corporation
// The Microsoft Corporation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass]
public sealed class SecureDesktopPolicyTests
{
    [TestMethod]
    [DataRow(0, false, false, false, true)]
    [DataRow(1, false, false, false, false)]
    [DataRow(2, false, false, false, false)]
    public void NoServiceMeansNothingToHandOverSoConnectionsAreKept(
        int serviceProcesses,
        bool experimental,
        bool runOnLogon,
        bool runOnScrSaver,
        bool expected)
    {
        Assert.AreEqual(
            expected,
            SecureDesktopPolicy.Decide(experimental, sessionAllowed: true, runOnLogon, runOnScrSaver, serviceProcesses));
    }

    [TestMethod]
    public void ExperimentalSwitchKeepsConnectionsEvenWhenAServiceIsRunning()
    {
        Assert.IsTrue(SecureDesktopPolicy.Decide(
            experimentalSwitch: true,
            sessionAllowed: true,
            runOnLogonDesktop: false,
            runOnScrSaverDesktop: false,
            serviceProcessCount: 1));
    }

    [TestMethod]
    public void ExperimentalSwitchDoesNotOverrideSessionOrRoleRestrictions()
    {
        Assert.IsFalse(SecureDesktopPolicy.Decide(true, sessionAllowed: false, false, false, 0));
        Assert.IsFalse(SecureDesktopPolicy.Decide(true, sessionAllowed: true, runOnLogonDesktop: true, false, 0));
        Assert.IsFalse(SecureDesktopPolicy.Decide(true, sessionAllowed: true, false, runOnScrSaverDesktop: true, 0));
    }

    [TestMethod]
    public void ServingTheLogonOrScreensaverDesktopAlwaysTearsDown()
    {
        Assert.IsFalse(SecureDesktopPolicy.Decide(false, sessionAllowed: true, runOnLogonDesktop: true, false, 0));
        Assert.IsFalse(SecureDesktopPolicy.Decide(false, sessionAllowed: true, false, runOnScrSaverDesktop: true, 0));
        Assert.IsFalse(SecureDesktopPolicy.Decide(true, sessionAllowed: true, runOnLogonDesktop: true, false, 0));
    }

    [TestMethod]
    public void UnknownServiceCountFallsBackToUpstreamTearDown()
    {
        Assert.IsFalse(SecureDesktopPolicy.Decide(false, sessionAllowed: true, false, false, -1));
    }

    [TestMethod]
    public void ExecutorAvailableKeepsTheConnectionEvenWithAServiceRunning()
    {
        Assert.IsTrue(SecureDesktopPolicy.Decide(
            experimentalSwitch: false,
            sessionAllowed: true,
            runOnLogonDesktop: false,
            runOnScrSaverDesktop: false,
            serviceProcessCount: 1,
            executorAvailable: true));
    }

    [TestMethod]
    public void ExecutorAvailableDoesNotOverrideRoleOrSessionRestrictions()
    {
        Assert.IsFalse(SecureDesktopPolicy.Decide(false, sessionAllowed: false, runOnLogonDesktop: false, runOnScrSaverDesktop: false, 1, executorAvailable: true));
        Assert.IsFalse(SecureDesktopPolicy.Decide(false, sessionAllowed: true, runOnLogonDesktop: true, runOnScrSaverDesktop: false, 1, executorAvailable: true));
    }

    [TestMethod]
    public void ForceTearDownOverridesExecutorAvailable()
    {
        Assert.IsFalse(SecureDesktopPolicy.Decide(false, sessionAllowed: true, runOnLogonDesktop: false, runOnScrSaverDesktop: false, 1, forceTearDown: true, executorAvailable: true));
    }

    [TestMethod]
    public void NonConsoleSessionNeverKeepsConnections()
    {
        Assert.IsFalse(SecureDesktopPolicy.Decide(true, sessionAllowed: false, false, false, 1));
    }

    [TestMethod]
    public void ForceTearDownOverridesEveryKeepReason()
    {
        // experimental switch on + no service would normally keep the connection
        Assert.IsFalse(SecureDesktopPolicy.Decide(true, sessionAllowed: true, false, false, 0, forceTearDown: true));
        Assert.IsFalse(SecureDesktopPolicy.Decide(false, sessionAllowed: true, false, false, 0, forceTearDown: true));
    }

    [TestMethod]
    public void ForceTearDownDoesNotChangeTheUpstreamTearDownCases()
    {
        Assert.IsFalse(SecureDesktopPolicy.Decide(false, sessionAllowed: true, true, false, 1, forceTearDown: true));
        Assert.IsFalse(SecureDesktopPolicy.Decide(false, sessionAllowed: false, false, false, 1, forceTearDown: true));
    }

    [TestMethod]
    [DataRow(@"C:\Program Files (x86)\Microsoft Garage\Mouse without Borders\MouseWithoutBorders.exe"" ""winlogon", true)]
    [DataRow(@"C:\Program Files (x86)\Microsoft Garage\Mouse without Borders\MouseWithoutBorders.exe"" ""default", false)]
    [DataRow(@"...\PowerToys.MouseWithoutBorders.exe"" WINLOGON", true)]
    [DataRow("winlogon", true)]
    [DataRow("", false)]
    [DataRow("   ", false)]
    public void LogonDesktopInstancesAreRecognisedByTheirCommandLine(string commandLine, bool expected)
    {
        // FORK PATCH (P1-7c): the target machine was measured to run a "winlogon" instance even with the
        // service Stopped, which is why the old wording "no service means nothing to hand over to" was
        // wrong. This predicate is what a diagnostics script (and any future decision) can rely on.
        Assert.AreEqual(expected, SecureDesktopPolicy.LooksLikeLogonInstance(commandLine));
    }

    [TestMethod]
    public void NullCommandLineIsNotALogonInstance()
    {
        Assert.IsFalse(SecureDesktopPolicy.LooksLikeLogonInstance(null!));
    }
}
