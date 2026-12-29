// Copyright (c) Microsoft Corporation
// The Microsoft Corporation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using System;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Class;

namespace MouseWithoutBorders.UnitTests.Core;

/// <summary>
/// FORK PATCH (P1-10): the port-retry budget inside TcpServer (6 x 500 ms) is the dominant term when
/// two MWB instances race for the same port, but only its FAILURE path was ever observable - a
/// successful retry was silent, so nobody could tell whether the budget earns its keep.
///
/// This test forces the success path: the port is held by a blocker, TcpServer starts retrying, the
/// blocker is released mid-budget, and the server must end up listening. That proves the budget can
/// actually win a handover instead of merely delaying the failure.
/// </summary>
[TestClass]
public sealed class TcpServerRetryTests
{
    // The blocker MUST use the same binding semantics as the code under test: TcpServer uses
    // TcpListener.Create(port), which binds the dual-mode IPv6 wildcard. A plain IPv4 blocker does not
    // conflict with that, so the first version of this test saw the constructor succeed immediately.
    private static int GetFreePort()
    {
        TcpListener probe = TcpListener.Create(0);
        probe.Start();
        int port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }

    private static TcpListener CreateBlocker(int port)
    {
        TcpListener blocker = TcpListener.Create(port);
        blocker.Start();
        return blocker;
    }

    [TestMethod]
    public void ServerTakesOverThePortWhenTheHolderReleasesItMidBudget()
    {
        int port = GetFreePort();

        // Hold the port so the first bind attempts fail.
        TcpListener blocker = CreateBlocker(port);

        TcpServer? server = null;

        try
        {
            // The retry loop runs SYNCHRONOUSLY inside the constructor, so the blocker must be released
            // from another thread while the constructor is blocked - sleeping here first would only run
            // after the constructor had already given up (that mistake made the first version of this
            // test report a failure the code did not have).
            using var releaseTimer = new Timer(
                _ =>
                {
                    try
                    {
                        blocker.Stop();
                    }
                    catch (ObjectDisposedException)
                    {
                    }
                },
                state: null,
                dueTime: 900,
                period: Timeout.Infinite);

            var started = System.Diagnostics.Stopwatch.StartNew();
            server = new TcpServer(port, _ => { });
            started.Stop();

            // The constructor only returns once listening succeeded, and it must have needed >= 1 retry.
            Assert.IsGreaterThan(300, started.ElapsedMilliseconds, "the server bound without ever retrying, so this did not exercise the retry path");

            // Prove it really is serving now.
            bool listening = false;
            for (int i = 0; i < 60 && !listening; i++)
            {
                try
                {
                    using var client = new TcpClient();
                    client.Connect(IPAddress.Loopback, port);
                    listening = true;
                }
                catch (SocketException)
                {
                    Thread.Sleep(100);
                }
            }

            Assert.IsTrue(listening, "the server never took the port back after the blocker released it");
        }
        finally
        {
            server?.Close();
            try
            {
                blocker?.Stop();
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }

    [TestMethod]
    public void ServerGivesUpWithinItsBudgetWhenThePortStaysBusy()
    {
        int port = GetFreePort();

        TcpListener blocker = CreateBlocker(port);

        try
        {
            var started = System.Diagnostics.Stopwatch.StartNew();
            bool threw = false;

            try
            {
                _ = new TcpServer(port, _ => { });
            }
            catch (SocketException)
            {
                // Upstream rethrows the original SocketException once the budget is exhausted.
                threw = true;
            }
            catch (Exception e)
            {
                // A wrapped exception is also acceptable: the point is that it did not hang forever.
                threw = e is SocketException || e.InnerException is SocketException || e.GetType().Name == "ExpectedSocketException";
            }

            started.Stop();

            Assert.IsTrue(threw, "expected the constructor to throw once the port stayed busy");
            Assert.IsLessThanOrEqualTo(12000, started.ElapsedMilliseconds, "give-up must happen within a bounded time");
        }
        finally
        {
            blocker.Stop();
        }
    }
}
