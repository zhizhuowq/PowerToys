// Copyright (c) Microsoft Corporation
// The Microsoft Corporation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using System;

namespace MouseWithoutBorders.Core;

/// <summary>
/// FORK PATCH (P2-2): progress reporting for clipboard file transfers. The wire format is left
/// untouched on purpose, so an old peer keeps working; this only drives local logging/telemetry.
/// </summary>
internal sealed class TransferProgress
{
    private readonly long totalBytes;
    private readonly Action<long, long> onThreshold;
    private readonly long step;
    private long transferredBytes;
    private long nextThreshold;

    internal TransferProgress(long totalBytes, Action<long, long> onThreshold)
    {
        this.totalBytes = totalBytes;
        this.onThreshold = onThreshold;
        step = StepFor(totalBytes);
        nextThreshold = step;
        transferredBytes = 0;
    }

    internal long TransferredBytes => transferredBytes;

    internal long TotalBytes => totalBytes;

    /// <summary>
    /// Reports at most ten times over the whole transfer. A non-positive total disables reporting
    /// (non-seekable or unknown length), which is the safe default for the existing call sites.
    /// </summary>
    internal static long StepFor(long totalBytes)
    {
        return totalBytes <= 0 ? long.MaxValue : Math.Max(1, totalBytes / 10);
    }

    internal void Add(int bytes)
    {
        if (bytes <= 0)
        {
            return;
        }

        transferredBytes += bytes;

        if (onThreshold == null || nextThreshold == long.MaxValue)
        {
            return;
        }

        if (transferredBytes >= nextThreshold)
        {
            onThreshold(transferredBytes, totalBytes);

            // Skip the thresholds we already blew past so one big write does not spam the log.
            nextThreshold = transferredBytes + step;
        }
    }
}
