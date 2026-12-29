// Copyright (c) Microsoft Corporation
// The Microsoft Corporation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

namespace MouseWithoutBorders.Core;

/// <summary>
/// FORK PATCH (P1-1): the flag contract behind "a failed switch must not fail silently".
///
/// Upstream, when the switch target had no live connection, <c>PrepareToSwitchToMachine</c> simply
/// returned. The only thing that ever rebuilt the connection afterwards was the user bumping the screen
/// edge again, which is the second complaint this work started from.
///
/// The three statements that fix it are pulled out here so a unit test can pin them: the real method
/// still performs the socket rebuild (<c>MachineStuff.UpdateClientSockets</c>) and shows the tooltip,
/// and both of those need a live desktop. This type does nothing else: no IO, no logging, no windows.
/// </summary>
internal static class ReconnectRequest
{
    /// <summary>
    /// Marks the client sockets for a rebuild and records when the drop was first noticed, so the
    /// P1-9 log line can report the real recovery latency. The first call wins: a later call must not
    /// move the timestamp, otherwise the measured latency would shrink every time another failure is
    /// reported while the same rebuild is still pending.
    /// </summary>
    internal static void RequestImmediateReconnect(long nowTick)
    {
        InitAndCleanup.ReopenSocketDueToReadError = true;
        InitAndCleanup.PleaseReopenSocket = InitAndCleanup.REOPEN_WHEN_WSAECONNRESET;

        if (InitAndCleanup.ReopenRequestTick == 0)
        {
            InitAndCleanup.ReopenRequestTick = nowTick;
        }
    }
}
