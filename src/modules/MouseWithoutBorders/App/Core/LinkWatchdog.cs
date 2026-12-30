// Copyright (c) Microsoft Corporation
// The Microsoft Corporation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using System;
using System.Globalization;
using System.Text;
using System.Threading;

using MouseWithoutBorders.Class;

namespace MouseWithoutBorders.Core;

/// <summary>
/// FORK PATCH (P1-12): observability and self-healing for the message/clipboard links.
///
/// Why this exists: when the mouse lives on the physical peer, this machine is idle - it sends and
/// receives almost nothing. A link that dies in that state leaves no trace in the release log
/// (LogDebug is compiled out), and the user only sees "I had to bump the screen edge several times
/// before control came over". This watchdog turns that invisible state into a periodic Info line and
/// re-dials when no message link is established at all.
/// </summary>
internal static class LinkWatchdog
{
    // 30 s keeps the log readable while still bracketing a "bump a few times" episode.
    private const int SnapshotIntervalMilliseconds = 30_000;

    // Self-heal only after the link has demonstrably been down for a while, so ordinary reconnects
    // (the drop is noticed within ~100 ms and rebuilt in ~200 ms) never trigger an extra dial.
    private const long StaleLinkMilliseconds = 15_000;

    private static readonly Lock Gate = new();

    private static long lastReceivedTick = Common.GetTick();
    private static long lastSentTick = Common.GetTick();
    private static long lastEstablishedTick = Common.GetTick();
    private static long lastRecoveryTick;

    private static long receivedCount;
    private static long sentCount;
    private static long acceptCount;
    private static long dropCount;
    private static long recoveryCount;

    // FORK PATCH (P1-12b): per-package-type counters. "The peer's mouse cannot come over" needs a
    // hard split between "nothing arrives", "input arrives but is not for us" and "input arrives and
    // is injected" - the totals alone cannot tell those apart.
    private static long rxMouse;
    private static long rxKey;
    private static long rxNext;
    private static long rxHeartbeat;
    private static long injectedMouse;
    private static long injectedKey;
    private static long injectionFailed;

    private static string lastDropReason = "-";
    private static string lastDialResult = "-";

    private static System.Threading.Thread worker;
    private static int started;

    /// <summary>Starts the periodic snapshot thread once. Safe to call from any instance.</summary>
    internal static void Start()
    {
        if (Interlocked.CompareExchange(ref started, 1, 0) != 0)
        {
            return;
        }

        worker = new System.Threading.Thread(new System.Threading.ThreadStart(Run));
        worker.Name = "LinkWatchdog Thread";
        worker.Start();
    }

    internal static void NoteReceived(string machine)
    {
        Interlocked.Exchange(ref lastReceivedTick, Common.GetTick());
        Interlocked.Increment(ref receivedCount);
        _ = machine;
    }

    internal static void NoteSent()
    {
        Interlocked.Exchange(ref lastSentTick, Common.GetTick());
        Interlocked.Increment(ref sentCount);
    }

    internal static void NoteMouseReceived()
    {
        Interlocked.Increment(ref rxMouse);
    }

    internal static void NoteKeyReceived()
    {
        Interlocked.Increment(ref rxKey);
    }

    internal static void NoteNextMachineReceived()
    {
        Interlocked.Increment(ref rxNext);
    }

    internal static void NoteHeartbeatReceived()
    {
        Interlocked.Increment(ref rxHeartbeat);
    }

    internal static void NoteInjection(bool isMouse, bool succeeded)
    {
        if (succeeded)
        {
            if (isMouse)
            {
                Interlocked.Increment(ref injectedMouse);
            }
            else
            {
                Interlocked.Increment(ref injectedKey);
            }
        }
        else
        {
            Interlocked.Increment(ref injectionFailed);
        }
    }

    internal static void NoteAccept(string machine)
    {
        Interlocked.Increment(ref acceptCount);
        Interlocked.Exchange(ref lastReceivedTick, Common.GetTick());
        Logger.Log($"P1-12: inbound message link accepted from [{Logger.MaskName(machine)}] (accepts={Interlocked.Read(ref acceptCount)}, drops={Interlocked.Read(ref dropCount)}).");
    }

    internal static void NoteDrop(string reason)
    {
        Interlocked.Increment(ref dropCount);
        lastDropReason = reason;
        Logger.Log($"P1-12: link down ({reason}); drops={Interlocked.Read(ref dropCount)}, sockets={DescribeSockets()}.");
    }

    internal static void NoteDial(string result)
    {
        lastDialResult = result;
        Logger.Log($"P1-12: dial -> {result}; sockets={DescribeSockets()}.");
    }

    private static void Run()
    {
        try
        {
            while (true)
            {
                System.Threading.Thread.Sleep(SnapshotIntervalMilliseconds);
                Logger.Log("P1-12: " + Snapshot());
                TrySelfHeal();
            }
        }
        catch (ThreadAbortException)
        {
        }
        catch (Exception e)
        {
            Logger.Log("P1-12: watchdog stopped: " + e.Message);
        }
    }

    private static string Snapshot()
    {
        long now = Common.GetTick();
        int total = 0;
        int established = 0;
        StringBuilder detail = new();

        SocketStuff sk = Common.Sk;
        if (sk != null)
        {
            lock (sk.TcpSocketsLock)
            {
                if (sk.TcpSockets != null)
                {
                    foreach (TcpSk t in sk.TcpSockets)
                    {
                        if (t == null)
                        {
                            continue;
                        }

                        total++;

                        if (t.Status == SocketStatus.Connected)
                        {
                            established++;
                            Interlocked.Exchange(ref lastEstablishedTick, now);
                        }

                        if (detail.Length > 0)
                        {
                            detail.Append(',');
                        }

                        detail.Append(Logger.MaskName(t.MachineName ?? "?"))
                            .Append('/')
                            .Append(t.IsClient ? "out" : "in")
                            .Append('/')
                            .Append(t.Status.ToString());
                    }
                }
            }
        }

        if (established > 0)
        {
            Interlocked.Exchange(ref lastEstablishedTick, now);
        }

        long silentFor = now - Math.Max(Interlocked.Read(ref lastReceivedTick), Interlocked.Read(ref lastEstablishedTick));

        return string.Format(
            CultureInfo.InvariantCulture,
            "state sockets={0} established={1} noLinkFor={2}s recvAgo={3}s sentAgo={4}s recv={5} sent={6} accepts={7} drops={8} recoveries={9} rxMouse={10} rxKey={11} rxNext={12} rxBeat={13} injMouse={14} injKey={15} injFail={16} dial='{17}' lastDrop='{18}' sk={19}",
            total,
            established,
            silentFor / 1000,
            (now - Interlocked.Read(ref lastReceivedTick)) / 1000,
            (now - Interlocked.Read(ref lastSentTick)) / 1000,
            Interlocked.Read(ref receivedCount),
            Interlocked.Read(ref sentCount),
            Interlocked.Read(ref acceptCount),
            Interlocked.Read(ref dropCount),
            Interlocked.Read(ref recoveryCount),
            Interlocked.Read(ref rxMouse),
            Interlocked.Read(ref rxKey),
            Interlocked.Read(ref rxNext),
            Interlocked.Read(ref rxHeartbeat),
            Interlocked.Read(ref injectedMouse),
            Interlocked.Read(ref injectedKey),
            Interlocked.Read(ref injectionFailed),
            lastDialResult,
            lastDropReason,
            detail.Length == 0 ? "-" : detail.ToString());
    }

    private static string DescribeSockets()
    {
        int total = 0;
        int established = 0;
        SocketStuff sk = Common.Sk;

        if (sk != null)
        {
            lock (sk.TcpSocketsLock)
            {
                if (sk.TcpSockets != null)
                {
                    foreach (TcpSk t in sk.TcpSockets)
                    {
                        if (t == null)
                        {
                            continue;
                        }

                        total++;

                        if (t.Status == SocketStatus.Connected)
                        {
                            established++;
                        }
                    }
                }
            }
        }

        return string.Format(CultureInfo.InvariantCulture, "{0}/{1}", established, total);
    }

    /// <summary>
    /// One-line link summary for the switch decision log: how many links exist, how many are
    /// established, and how long the machine has been without a usable message link.
    /// </summary>
    internal static string DescribeLink()
    {
        long now = Common.GetTick();
        bool fresh = now - Interlocked.Read(ref lastEstablishedTick) <= SnapshotIntervalMilliseconds;

        return string.Format(
            CultureInfo.InvariantCulture,
            "sockets={0}, link={1}, recvAgo={2}s, sentAgo={3}s, lastDrop='{4}'",
            DescribeSockets(),
            fresh ? "fresh" : "stale",
            (now - Interlocked.Read(ref lastReceivedTick)) / 1000,
            (now - Interlocked.Read(ref lastSentTick)) / 1000,
            lastDropReason);
    }

    /// <summary>
    /// When no message link has been established for longer than <see cref="StaleLinkMilliseconds"/>,
    /// dial the peers ourselves. Upstream only re-dials in reaction to local events, so a machine that
    /// is merely receiving input can sit link-less indefinitely waiting for the peer to come back.
    /// </summary>
    private static void TrySelfHeal()
    {
        long now = Common.GetTick();

        if (now - Interlocked.Read(ref lastEstablishedTick) < StaleLinkMilliseconds)
        {
            return;
        }

        if (now - Interlocked.Read(ref lastRecoveryTick) < StaleLinkMilliseconds)
        {
            return;
        }

        Interlocked.Exchange(ref lastRecoveryTick, now);
        Interlocked.Increment(ref recoveryCount);
        Logger.Log("P1-12: no message link for " + ((now - Interlocked.Read(ref lastEstablishedTick)) / 1000).ToString(CultureInfo.InvariantCulture) + "s, re-dialing peers.");

        try
        {
            MachineStuff.UpdateClientSockets("P1-12-watchdog");
        }
        catch (Exception e)
        {
            Logger.Log("P1-12: watchdog re-dial failed: " + e.Message);
        }
    }
}
