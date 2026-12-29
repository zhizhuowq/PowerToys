// Copyright (c) Microsoft Corporation
// The Microsoft Corporation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders.UnitTests.Core;

/// <summary>
/// FORK PATCH (measurement): the peer-visible cost of losing and rebuilding a connection, measured
/// over a REAL loopback TCP socket (not an in-memory pipe) and including the authenticated
/// handshake. No desktop, service, port probe or second machine involved, so the number is
/// repeatable and can be regression-tracked.
/// </summary>
[TestClass]
public sealed class LoopbackReconnectTests
{
    private const string PairingKey = "SYNTHETIC-LOOPBACK-TEST";

    private static async Task<long> OneSession(TcpListener listener)
    {
        var stopwatch = Stopwatch.StartNew();

        using var client = new TcpClient();
        Task<TcpClient> accept = listener.AcceptTcpClientAsync();
        await client.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
        using TcpClient server = await accept;

        var sessions = await Task.WhenAll(
            Task.Run(() => AuthenticatedStream.Open(new NetworkStream(client.Client, ownsSocket: false), true, false, PairingKey)),
            Task.Run(() => AuthenticatedStream.Open(new NetworkStream(server.Client, ownsSocket: false), false, false, PairingKey)));

        using var a = sessions[0];
        using var b = sessions[1];

        a.Write("ping"u8);
        a.CompleteWriting();

        byte[] buffer = new byte[4];
        int read = 0;
        while (read < buffer.Length)
        {
            int got = b.Read(buffer, read, buffer.Length - read);
            if (got <= 0)
            {
                break;
            }

            read += got;
        }

        Assert.AreEqual(4, read);
        stopwatch.Stop();
        return stopwatch.ElapsedMilliseconds;
    }

    [TestMethod]
    public async Task ConnectHandshakeAndReconnectOverLoopbackTcpAreBounded()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();

        try
        {
            long first = await OneSession(listener);
            long reconnect = await OneSession(listener);

            string line = $"MWB-LOOPBACK connect+handshake+payload={first}ms reconnect+handshake+payload={reconnect}ms";
            Console.WriteLine(line);

            try
            {
                File.AppendAllText(Path.Combine(Path.GetTempPath(), "mwb-loopback-timing.txt"), line + Environment.NewLine);
            }
            catch (IOException)
            {
            }

            // Generous bounds: this only guards against pathological regressions.
            Assert.IsTrue(first < 10_000, $"first session took {first} ms");
            Assert.IsTrue(reconnect < 10_000, $"reconnect took {reconnect} ms");
        }
        finally
        {
            listener.Stop();
        }
    }
}
