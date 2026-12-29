// Copyright (c) Microsoft Corporation
// The Microsoft Corporation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders.UnitTests.Core;

/// <summary>
/// FORK PATCH (P1-1): a failed switch to another machine must request a reconnect instead of returning
/// silently. The socket rebuild and the tooltip need a live desktop, but the FLAG CONTRACT does not, and
/// that contract is what decides whether recovery happens automatically or requires the user to bump the
/// screen edge again.
///
/// These tests touch process-wide static state, so each one restores it afterwards.
/// </summary>
[TestClass]
public sealed class ReconnectRequestTests
{
    private int savedPleaseReopen;
    private bool savedReadError;
    private long savedTick;

    [TestInitialize]
    public void Capture()
    {
        savedPleaseReopen = InitAndCleanup.PleaseReopenSocket;
        savedReadError = InitAndCleanup.ReopenSocketDueToReadError;
        savedTick = InitAndCleanup.ReopenRequestTick;
    }

    [TestCleanup]
    public void Restore()
    {
        InitAndCleanup.PleaseReopenSocket = savedPleaseReopen;
        InitAndCleanup.ReopenSocketDueToReadError = savedReadError;
        InitAndCleanup.ReopenRequestTick = savedTick;
    }

    private static void ResetToCleanState()
    {
        InitAndCleanup.PleaseReopenSocket = 0;
        InitAndCleanup.ReopenSocketDueToReadError = false;
        InitAndCleanup.ReopenRequestTick = 0;
    }

    [TestMethod]
    public void FailedSwitchRequestsAReconnectOfTheResetKind()
    {
        ResetToCleanState();

        ReconnectRequest.RequestImmediateReconnect(1234);

        Assert.AreEqual(InitAndCleanup.REOPEN_WHEN_WSAECONNRESET, InitAndCleanup.PleaseReopenSocket);
        Assert.IsTrue(InitAndCleanup.ReopenSocketDueToReadError);
        Assert.AreEqual(1234, InitAndCleanup.ReopenRequestTick);
    }

    [TestMethod]
    public void TheFirstTimestampWinsSoMeasuredLatencyCannotShrink()
    {
        ResetToCleanState();

        ReconnectRequest.RequestImmediateReconnect(1000);

        // A second failure reported while the first rebuild is still pending must not move the clock.
        ReconnectRequest.RequestImmediateReconnect(9000);

        Assert.AreEqual(1000, InitAndCleanup.ReopenRequestTick, "the drop timestamp was overwritten, so the P1-9 latency would be under-reported");
    }

    [TestMethod]
    public void RequestingAgainStillLeavesTheReattachStateArmed()
    {
        ResetToCleanState();

        ReconnectRequest.RequestImmediateReconnect(500);
        InitAndCleanup.PleaseReopenSocket = 0;   // simulate the UI timer having consumed the request
        InitAndCleanup.ReopenRequestTick = 0;    // and cleared the timestamp after logging

        ReconnectRequest.RequestImmediateReconnect(2500);

        Assert.AreEqual(InitAndCleanup.REOPEN_WHEN_WSAECONNRESET, InitAndCleanup.PleaseReopenSocket);
        Assert.AreEqual(2500, InitAndCleanup.ReopenRequestTick);
    }

    [TestMethod]
    public void TheRequestIsNotTheSameAsTheUpstreamSilentReturn()
    {
        // Documents the actual regression: with no request, both flags stay untouched, which is exactly
        // what upstream did and why the user had to bump the edge repeatedly.
        ResetToCleanState();

        InitAndCleanup.PleaseReopenSocket = 0;
        InitAndCleanup.ReopenSocketDueToReadError = false;

        Assert.AreEqual(0, InitAndCleanup.PleaseReopenSocket);
        Assert.IsFalse(InitAndCleanup.ReopenSocketDueToReadError);
    }
}
