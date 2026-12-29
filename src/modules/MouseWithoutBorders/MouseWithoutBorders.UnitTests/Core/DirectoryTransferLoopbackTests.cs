// Copyright (c) Microsoft Corporation
// The Microsoft Corporation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders.UnitTests.Core;

/// <summary>
/// FORK PATCH (P2-3): the directory-transfer layer has so far only been tested in memory. This
/// exercises it over a REAL loopback TCP connection -- manifest length prefix, manifest, then each
/// file's bytes in manifest order -- which is the exact shape it would take on the wire if the
/// protocol were wired up. Two hostile inputs are covered as well: a manifest that tries to escape
/// the destination directory, and a payload shorter than the manifest claims.
///
/// Nothing here touches the live MWB protocol: the framing layer stays dormant until P2-3 is wired.
/// </summary>
[TestClass]
public sealed class DirectoryTransferLoopbackTests
{
    private static string NewRoot(string label)
    {
        string root = Path.Combine(Path.GetTempPath(), "mwb-dirtx-" + label + "-" + Guid.NewGuid().ToString("N"));
        _ = Directory.CreateDirectory(root);
        return root;
    }

    private static void FillDeterministic(string path, int length, byte seed)
    {
        string? parent = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(parent))
        {
            _ = Directory.CreateDirectory(parent);
        }

        byte[] data = new byte[length];
        for (int i = 0; i < length; i++)
        {
            data[i] = (byte)((seed + i) % 251);
        }

        File.WriteAllBytes(path, data);
    }

    private static Dictionary<string, string> HashTree(string root)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string file in Directory.GetFiles(root, "*", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(root, file);
            using FileStream stream = File.OpenRead(file);
            map[rel] = Convert.ToHexString(SHA256.HashData(stream));
        }

        return map;
    }

    private static void RecordTiming(string line)
    {
        string path = Path.Combine(Path.GetTempPath(), "mwb-dirtransfer-timing.txt");
        try
        {
            File.AppendAllText(path, line + Environment.NewLine);
        }
        catch (IOException)
        {
            // Timing output is diagnostic only; never fail a test because it could not be written.
        }
    }

    [TestMethod]
    public async Task DirectoryTreeSurvivesATransferOverRealLoopbackTcp()
    {
        string source = NewRoot("src");
        string destination = Path.Combine(NewRoot("dst"), "restored");

        try
        {
            File.WriteAllText(Path.Combine(source, "plain.txt"), "hello");
            FillDeterministic(Path.Combine(source, "sub", "nested.bin"), 4 * 1024 * 1024, 7);
            FillDeterministic(Path.Combine(source, "sub", "deep", "empty.dat"), 0, 0);
            _ = Directory.CreateDirectory(Path.Combine(source, "子目录"));
            File.WriteAllText(Path.Combine(source, "子目录", "中文名.txt"), "unicode path");

            Assert.IsTrue(
                DirectoryTransfer.TryBuildManifest(source, out List<TransferEntry> entries, out string buildError),
                "manifest build failed: " + buildError);

            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();

            try
            {
                var stopwatch = Stopwatch.StartNew();

                Task writer = Task.Run(async () =>
                {
                    using var client = new TcpClient();
                    await client.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
                    NetworkStream stream = client.GetStream();

                    DirectoryTransferFraming.Write(
                        stream,
                        entries,
                        entry => File.OpenRead(Path.Combine(source, entry.RelativePath)));

                    client.Client.Shutdown(SocketShutdown.Send);
                });

                using TcpClient accepted = await listener.AcceptTcpClientAsync();
                NetworkStream reader = accepted.GetStream();

                bool ok = DirectoryTransferFraming.TryRead(reader, destination, out string readError);
                stopwatch.Stop();

                await writer;

                Assert.IsTrue(ok, "extraction failed: " + readError);

                Dictionary<string, string> expected = HashTree(source);
                Dictionary<string, string> actual = HashTree(destination);

                Assert.AreEqual(expected.Count, actual.Count, "file count differs");
                foreach (KeyValuePair<string, string> pair in expected)
                {
                    Assert.IsTrue(actual.ContainsKey(pair.Key), "missing: " + pair.Key);
                    Assert.AreEqual(pair.Value, actual[pair.Key], "content differs: " + pair.Key);
                }

                long bytes = 0;
                foreach (TransferEntry entry in entries)
                {
                    bytes += entry.Length;
                }

                RecordTiming($"MWB-DIRTRANSFER loopback bytes={bytes} entries={entries.Count} elapsed={stopwatch.ElapsedMilliseconds}ms");
            }
            finally
            {
                listener.Stop();
            }
        }
        finally
        {
            TryDelete(source);
            TryDelete(Path.GetDirectoryName(destination));
        }
    }

    [TestMethod]
    public async Task ManifestThatEscapesTheDestinationIsRejectedOverTheWire()
    {
        string destination = Path.Combine(NewRoot("esc"), "restored");
        string outside = Path.Combine(Path.GetDirectoryName(destination)!, "escaped.txt");

        try
        {
            // Build a legitimate single-file manifest, then splice a traversal path into it. This is
            // what a malicious or older peer could put on the wire; TrySerialize would refuse to
            // produce it, so the bytes are crafted directly.
            Assert.IsTrue(
                TransferManifest.TrySerialize(
                    new[] { new TransferEntry("innocent.txt", false, 4) },
                    out string manifest,
                    out string serializeError),
                "serialize failed: " + serializeError);

            string hostile = manifest.Replace("innocent.txt", @"..\escaped.txt", StringComparison.Ordinal);

            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();

            try
            {
                Task writer = Task.Run(async () =>
                {
                    using var client = new TcpClient();
                    await client.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
                    NetworkStream stream = client.GetStream();

                    byte[] manifestBytes = Encoding.UTF8.GetBytes(hostile);
                    stream.Write(BitConverter.GetBytes(manifestBytes.Length));
                    stream.Write(manifestBytes);
                    stream.Write("EVIL"u8);
                    stream.Flush();

                    client.Client.Shutdown(SocketShutdown.Send);
                });

                using TcpClient accepted = await listener.AcceptTcpClientAsync();
                NetworkStream reader = accepted.GetStream();

                bool ok = DirectoryTransferFraming.TryRead(reader, destination, out string readError);

                await writer;

                Assert.IsFalse(ok, "a traversal manifest must not be accepted");
                Assert.IsFalse(string.IsNullOrWhiteSpace(readError), "an error description is required");
                Assert.IsFalse(File.Exists(outside), "the traversal wrote outside the destination root");
            }
            finally
            {
                listener.Stop();
            }
        }
        finally
        {
            TryDelete(Path.GetDirectoryName(destination));
        }
    }

    [TestMethod]
    public async Task PayloadShorterThanTheManifestClaimsIsRejectedAndLeavesNothingBehind()
    {
        string destination = Path.Combine(NewRoot("trunc"), "restored");

        try
        {
            // The manifest promises 64 bytes; only 10 arrive before the peer half-closes.
            Assert.IsTrue(
                TransferManifest.TrySerialize(
                    new[] { new TransferEntry("claimed.bin", false, 64) },
                    out string manifest,
                    out string serializeError),
                "serialize failed: " + serializeError);

            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();

            try
            {
                Task writer = Task.Run(async () =>
                {
                    using var client = new TcpClient();
                    await client.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
                    NetworkStream stream = client.GetStream();

                    byte[] manifestBytes = Encoding.UTF8.GetBytes(manifest);
                    stream.Write(BitConverter.GetBytes(manifestBytes.Length));
                    stream.Write(manifestBytes);
                    stream.Write(new byte[10]);
                    stream.Flush();

                    client.Client.Shutdown(SocketShutdown.Send);
                });

                using TcpClient accepted = await listener.AcceptTcpClientAsync();
                NetworkStream reader = accepted.GetStream();

                bool ok = DirectoryTransferFraming.TryRead(reader, destination, out string readError);

                await writer;

                Assert.IsFalse(ok, "a truncated payload must not be accepted");
                Assert.IsFalse(string.IsNullOrWhiteSpace(readError), "an error description is required");

                if (Directory.Exists(destination))
                {
                    string[] leftovers = Directory.GetFiles(destination, "*", SearchOption.AllDirectories);
                    Assert.AreEqual(0, leftovers.Length, "a failed extraction must not leave files behind");
                }
            }
            finally
            {
                listener.Stop();
            }
        }
        finally
        {
            TryDelete(Path.GetDirectoryName(destination));
        }
    }

    private static void TryDelete(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return;
        }

        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
