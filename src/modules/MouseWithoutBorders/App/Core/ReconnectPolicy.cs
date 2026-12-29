// Copyright (c) Microsoft Corporation
// The Microsoft Corporation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using System;
using System.Globalization;

namespace MouseWithoutBorders.Core;

/// <summary>
/// FORK PATCH (P1-9): how long to wait before rebuilding client sockets.
///
/// Upstream hard-coded Thread.Sleep(1000) in two places on the reconnect path: the socket-reset
/// branch and the counter-driven branch entered after a network-availability change / resume.
/// The measured connect+handshake is ~80 ms, so those sleeps dominated the recovery time the user
/// perceives ("it takes a moment to come back, and sometimes I have to bump the edge").
///
/// Kept as a policy object rather than a constant so that:
///   1) both call sites provably use the same number (a regression test asserts the bounds), and
///   2) the delay can be A/B compared on a real pair of machines WITHOUT rebuilding, by setting
///      MWB_REOPEN_DELAY_MS=1000 (the upstream value) or any value in 0..5000.
/// </summary>
internal static class ReconnectPolicy
{
    /// <summary>The upstream hard-coded delay, kept as the documented baseline for A/B runs.</summary>
    internal const int UpstreamDelayMs = 1000;

    /// <summary>Default delay used by the fork: small, but non-zero so the old socket unwinds.</summary>
    internal const int DefaultDelayMs = 200;

    internal const int MinDelayMs = 0;
    internal const int MaxDelayMs = 5000;

    internal const string DelayOverrideVariable = "MWB_REOPEN_DELAY_MS";

    private static readonly Lazy<int> EffectiveDelay = new(ReadDelay);

    /// <summary>
    /// Delay in milliseconds before the reconnect attempt. Always inside [MinDelayMs, MaxDelayMs];
    /// an unparsable or out-of-range override falls back to <see cref="DefaultDelayMs"/> rather
    /// than silently using a nonsense value.
    /// </summary>
    internal static int DelayMs => EffectiveDelay.Value;

    /// <summary>
    /// Parses an override value. Exposed for unit tests so the parsing rules can be asserted
    /// without touching process-wide environment state.
    /// </summary>
    internal static int ParseDelay(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return DefaultDelayMs;
        }

        if (!int.TryParse(raw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
        {
            return DefaultDelayMs;
        }

        if (parsed < MinDelayMs || parsed > MaxDelayMs)
        {
            return DefaultDelayMs;
        }

        return parsed;
    }

    private static int ReadDelay()
    {
        return ParseDelay(Environment.GetEnvironmentVariable(DelayOverrideVariable));
    }
}
