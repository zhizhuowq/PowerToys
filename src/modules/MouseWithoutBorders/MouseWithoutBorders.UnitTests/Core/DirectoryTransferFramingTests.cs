// Copyright (c) Microsoft Corporation
// The Microsoft Corporation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass]
public sealed class DirectoryTransferFramingTests
{
    private string root = string.Empty;

    [TestInitialize]
    public void Setup()
    {
        root = Path.Combine(Path.GetTempPath(), "mwb-frametest-" + Guid.NewGuid().ToString("N"));
        _ = Directory.CreateDirectory(root);
    }

    [TestCleanup]
    public void Cleanup()
    {
        try
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
        catch (IOException)
        {
        }
    }

    private string CreateSourceTree()
    {
        string source = Path.Combine(root, "source");
        _ = Directory.CreateDirectory(Path.Combine(source, "sub"));
        File.WriteAllBytes(Path.Combine(source, "a.bin"), new byte[] { 1, 2, 3, 4, 5 });
        File.WriteAllBytes(Path.Combine(source, "sub", "b.bin"), new byte[] { 9, 8, 7, 6, 5, 4, 3, 2, 1 });
        File.WriteAllBytes(Path.Combine(source, "sub", "empty.bin"), Array.Empty<byte>());
        return source;
    }

    private static MemoryStream Frame(string sourceDirectory)
    {
        Assert.IsTrue(DirectoryTransfer.TryBuildManifest(sourceDirectory, out List<TransferEntry> entries, out string buildError), buildError);
        var buffer = new MemoryStream();
        DirectoryTransferFraming.Write(buffer, entries, entry => File.OpenRead(Path.Combine(sourceDirectory, entry.RelativePath)));
        buffer.Position = 0;
        return buffer;
    }

    [TestMethod]
    public void RoundTripReproducesEveryFileByteForByte()
    {
        string source = CreateSourceTree();
        string destination = Path.Combine(root, "dest");

        using MemoryStream buffer = Frame(source);
        Assert.IsTrue(DirectoryTransferFraming.TryRead(buffer, destination, out string error), error);

        CollectionAssert.AreEqual(File.ReadAllBytes(Path.Combine(source, "a.bin")), File.ReadAllBytes(Path.Combine(destination, "a.bin")));
        CollectionAssert.AreEqual(File.ReadAllBytes(Path.Combine(source, "sub", "b.bin")), File.ReadAllBytes(Path.Combine(destination, "sub", "b.bin")));
        Assert.AreEqual(0, new FileInfo(Path.Combine(destination, "sub", "empty.bin")).Length);

        foreach (string partial in Directory.GetFiles(destination, "*.partial", SearchOption.AllDirectories))
        {
            Assert.Fail("staging file left behind: " + partial);
        }
    }

    [TestMethod]
    public void LargerPayloadRoundTrips()
    {
        string source = Path.Combine(root, "big");
        _ = Directory.CreateDirectory(source);
        byte[] payload = new byte[256 * 1024];
        new Random(1234).NextBytes(payload);
        File.WriteAllBytes(Path.Combine(source, "big.bin"), payload);

        string destination = Path.Combine(root, "bigdest");
        using MemoryStream buffer = Frame(source);
        Assert.IsTrue(DirectoryTransferFraming.TryRead(buffer, destination, out string error), error);

        CollectionAssert.AreEqual(payload, File.ReadAllBytes(Path.Combine(destination, "big.bin")));
    }

    [TestMethod]
    public void TruncatedPayloadFailsAndLeavesNoStagingFile()
    {
        string source = CreateSourceTree();
        string destination = Path.Combine(root, "dest-truncated");

        byte[] framed;
        using (MemoryStream buffer = Frame(source))
        {
            framed = buffer.ToArray();
        }

        byte[] truncated = new byte[framed.Length - 4];
        Array.Copy(framed, truncated, truncated.Length);

        using var input = new MemoryStream(truncated);
        Assert.IsFalse(DirectoryTransferFraming.TryRead(input, destination, out string error));
        Assert.IsFalse(string.IsNullOrEmpty(error));

        if (Directory.Exists(destination))
        {
            foreach (string partial in Directory.GetFiles(destination, "*.partial", SearchOption.AllDirectories))
            {
                Assert.Fail("staging file left behind after a truncated transfer: " + partial);
            }
        }
    }

    [TestMethod]
    public void ManifestLengthPrefixIsBounded()
    {
        foreach (int declared in new[] { 0, -1, DirectoryTransferFraming.MaxManifestBytes + 1 })
        {
            var input = new MemoryStream();
            input.Write(BitConverter.GetBytes(declared));
            input.Position = 0;

            Assert.IsFalse(DirectoryTransferFraming.TryRead(input, Path.Combine(root, "x"), out string error));
            Assert.AreEqual("manifest length out of range", error);
        }
    }

    [TestMethod]
    public void TruncatedManifestIsReported()
    {
        var input = new MemoryStream();
        input.Write(BitConverter.GetBytes(64));
        input.Write(Encoding.UTF8.GetBytes("MWBMANIFEST"));
        input.Position = 0;

        Assert.IsFalse(DirectoryTransferFraming.TryRead(input, Path.Combine(root, "y"), out string error));
        Assert.AreEqual("truncated manifest", error);
    }

    [TestMethod]
    public void TraversalManifestIsRejectedBeforeWriting()
    {
        string manifest = "MWBMANIFEST\t1\t1\nF\t..\\escape.bin\t4\n";
        byte[] manifestBytes = Encoding.UTF8.GetBytes(manifest);

        var input = new MemoryStream();
        input.Write(BitConverter.GetBytes(manifestBytes.Length));
        input.Write(manifestBytes);
        input.Write(new byte[] { 1, 2, 3, 4 });
        input.Position = 0;

        Assert.IsFalse(DirectoryTransferFraming.TryRead(input, Path.Combine(root, "z"), out string error));
        Assert.AreEqual("relative traversal", error);
        Assert.IsFalse(File.Exists(Path.Combine(root, "escape.bin")));
    }
}
