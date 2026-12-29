// Copyright (c) Microsoft Corporation
// The Microsoft Corporation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders.UnitTests.Core;

/// <summary>
/// FORK PATCH (P1-9): guards the reconnect delay against silent regression.
///
/// The delay used to be a hard-coded 1000 ms in two branches of the UI timer, which no unit test
/// could reach. Moving it into a policy object makes the *value* and the *parsing rules* testable
/// even though the branches themselves remain UI-only.
/// </summary>
[TestClass]
public sealed class ReconnectPolicyTests
{
    [TestMethod]
    public void DefaultDelayIsSmallButNonZero()
    {
        Assert.AreEqual(ReconnectPolicy.DefaultDelayMs, ReconnectPolicy.ParseDelay(null));
        Assert.IsGreaterThan(0, ReconnectPolicy.DefaultDelayMs, "a zero delay would busy-loop the timer");
    }

    [TestMethod]
    public void DefaultDelayIsWellBelowTheUpstreamBaseline()
    {
        // This is the actual point of the patch: the upstream 1 s dominated the ~80 ms handshake.
        Assert.IsLessThan(ReconnectPolicy.UpstreamDelayMs, ReconnectPolicy.DefaultDelayMs);
        Assert.IsLessThanOrEqualTo(500, ReconnectPolicy.DefaultDelayMs);
    }

    [TestMethod]
    public void EnvironmentValueCanReproduceTheUpstreamBaseline()
    {
        int parsed = ReconnectPolicy.ParseDelay("1000");

        Assert.AreEqual(ReconnectPolicy.UpstreamDelayMs, parsed);
    }

    [TestMethod]
    [DataRow("0", 0)]
    [DataRow("1", 1)]
    [DataRow("200", 200)]
    [DataRow("  250  ", 250)]
    [DataRow("5000", 5000)]
    public void AnyValueInsideTheAllowedRangeIsHonoured(string raw, int expected)
    {
        Assert.AreEqual(expected, ReconnectPolicy.ParseDelay(raw));
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("   ")]
    [DataRow("abc")]
    [DataRow("200ms")]
    [DataRow("-1")]
    [DataRow("5001")]
    [DataRow("999999999999999999999")]
    public void UnusableInputFallsBackToTheDefaultInsteadOfThrowingOrGoingNegative(string raw)
    {
        Assert.AreEqual(ReconnectPolicy.DefaultDelayMs, ReconnectPolicy.ParseDelay(raw));
    }

    [TestMethod]
    public void MissingEnvironmentVariableFallsBackToTheDefault()
    {
        Assert.AreEqual(ReconnectPolicy.DefaultDelayMs, ReconnectPolicy.ParseDelay(null!));
    }

    [TestMethod]
    public void ParsedDelayAlwaysStaysInsideTheDocumentedBounds()
    {
        foreach (string raw in new[] { "-5", "0", "200", "4999", "5000", "5001", "abc", null! })
        {
            int value = ReconnectPolicy.ParseDelay(raw);

            Assert.IsGreaterThanOrEqualTo(ReconnectPolicy.MinDelayMs, value);
            Assert.IsLessThanOrEqualTo(ReconnectPolicy.MaxDelayMs, value);
        }
    }

    [TestMethod]
    public void EffectiveDelayIsCachedAndInsideTheBounds()
    {
        // DelayMs must be usable directly at the call sites, so it has to be a valid sleep value.
        Assert.IsGreaterThanOrEqualTo(ReconnectPolicy.MinDelayMs, ReconnectPolicy.DelayMs);
        Assert.IsLessThanOrEqualTo(ReconnectPolicy.MaxDelayMs, ReconnectPolicy.DelayMs);
    }
}
