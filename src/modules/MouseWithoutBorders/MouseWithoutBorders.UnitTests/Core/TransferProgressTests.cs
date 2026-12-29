// Copyright (c) Microsoft Corporation
// The Microsoft Corporation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using System.Collections.Generic;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass]
public sealed class TransferProgressTests
{
    [TestMethod]
    [DataRow(100L, 10L)]
    [DataRow(1000L, 100L)]
    [DataRow(5L, 1L)]
    [DataRow(1L, 1L)]
    public void StepIsTenPercentRoundedDownButAtLeastOne(long total, long expectedStep)
    {
        Assert.AreEqual(expectedStep, TransferProgress.StepFor(total));
    }

    [TestMethod]
    [DataRow(0L)]
    [DataRow(-1L)]
    public void UnknownTotalDisablesReporting(long total)
    {
        Assert.AreEqual(long.MaxValue, TransferProgress.StepFor(total));

        var reported = new List<(long Done, long All)>();
        var progress = new TransferProgress(total, (done, all) => reported.Add((done, all)));

        progress.Add(1024);
        progress.Add(4096);

        Assert.AreEqual(0, reported.Count);
        Assert.AreEqual(5120, progress.TransferredBytes);
    }

    [TestMethod]
    public void ReportsAtEachTenPercentBoundary()
    {
        var reported = new List<(long Done, long All)>();
        var progress = new TransferProgress(100, (done, all) => reported.Add((done, all)));

        progress.Add(9);
        Assert.AreEqual(0, reported.Count, "9% must not report yet");

        progress.Add(1);
        Assert.AreEqual(1, reported.Count);
        Assert.AreEqual((10L, 100L), reported[0]);

        progress.Add(9);
        Assert.AreEqual(1, reported.Count, "19% must not report yet");

        progress.Add(1);
        Assert.AreEqual(2, reported.Count);
        Assert.AreEqual((20L, 100L), reported[1]);
    }

    [TestMethod]
    public void OneLargeWriteReportsOnceAndSkipsIntermediateThresholds()
    {
        var reported = new List<(long Done, long All)>();
        var progress = new TransferProgress(100, (done, all) => reported.Add((done, all)));

        progress.Add(55);

        Assert.AreEqual(1, reported.Count);
        Assert.AreEqual((55L, 100L), reported[0]);

        // next threshold is 55 + 10 = 65
        progress.Add(9);
        Assert.AreEqual(1, reported.Count);

        progress.Add(1);
        Assert.AreEqual(2, reported.Count);
        Assert.AreEqual((65L, 100L), reported[1]);
    }

    [TestMethod]
    public void NonPositiveWritesAreIgnored()
    {
        var reported = new List<(long Done, long All)>();
        var progress = new TransferProgress(100, (done, all) => reported.Add((done, all)));

        progress.Add(0);
        progress.Add(-50);

        Assert.AreEqual(0, progress.TransferredBytes);
        Assert.AreEqual(0, reported.Count);
    }
}
