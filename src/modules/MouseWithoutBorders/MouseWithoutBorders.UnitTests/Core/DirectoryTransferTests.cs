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
public sealed class DirectoryTransferTests
{
    private string root = string.Empty;

    [TestInitialize]
    public void Setup()
    {
        root = Path.Combine(Path.GetTempPath(), "mwb-dirtest-" + Guid.NewGuid().ToString("N"));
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

        // No BOM, so the byte lengths match the assertions (Encoding.UTF8 would add 3 bytes).
        var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        File.WriteAllText(Path.Combine(source, "a.txt"), "alpha", utf8NoBom);
        File.WriteAllText(Path.Combine(source, "sub", "b.txt"), "beta-beta", utf8NoBom);
        return source;
    }

    [TestMethod]
    public void ManifestListsDirectoriesAndFilesWithNormalizedPaths()
    {
        string source = CreateSourceTree();

        Assert.IsTrue(DirectoryTransfer.TryBuildManifest(source, out List<TransferEntry> entries, out string error), error);

        Assert.AreEqual(3, entries.Count);
        Assert.IsTrue(entries.Exists(e => e.IsDirectory && e.RelativePath == "sub"));
        Assert.IsTrue(entries.Exists(e => !e.IsDirectory && e.RelativePath == "a.txt" && e.Length == 5));
        Assert.IsTrue(entries.Exists(e => !e.IsDirectory && e.RelativePath == "sub\\b.txt" && e.Length == 9));
    }

    [TestMethod]
    public void EmptyDirectoryIsRefused()
    {
        string source = Path.Combine(root, "empty");
        _ = Directory.CreateDirectory(source);

        Assert.IsFalse(DirectoryTransfer.TryBuildManifest(source, out _, out string error));
        Assert.AreEqual("directory is empty", error);
    }

    [TestMethod]
    public void MissingDirectoryIsRefused()
    {
        Assert.IsFalse(DirectoryTransfer.TryBuildManifest(Path.Combine(root, "nope"), out _, out string error));
        Assert.AreEqual("root directory not found", error);
    }

    [TestMethod]
    public void ExtractWritesFilesUnderDestinationAndLeavesNoPartials()
    {
        string destination = Path.Combine(root, "dest");
        var entries = new List<TransferEntry>
        {
            new("sub", true, 0),
            new("a.txt", false, 5),
            new("sub\\b.txt", false, 9),
        };

        byte[] Payload(TransferEntry entry) => Encoding.UTF8.GetBytes(entry.Length == 5 ? "alpha" : "beta-beta");
        Stream Open(TransferEntry entry) => new MemoryStream(Payload(entry));

        Assert.IsTrue(DirectoryTransfer.TryExtract(destination, entries, Open, out string error), error);

        Assert.AreEqual("alpha", File.ReadAllText(Path.Combine(destination, "a.txt"), Encoding.UTF8));
        Assert.AreEqual("beta-beta", File.ReadAllText(Path.Combine(destination, "sub", "b.txt"), Encoding.UTF8));
        Assert.IsFalse(File.Exists(Path.Combine(destination, "a.txt.partial")), "partial must be renamed away");
        Assert.IsFalse(File.Exists(Path.Combine(destination, "sub", "b.txt.partial")), "partial must be renamed away");
    }

    [TestMethod]
    public void ExtractRefusesTraversalEntriesAndWritesNothing()
    {
        string destination = Path.Combine(root, "dest2");
        var entries = new List<TransferEntry> { new("..\\escape.txt", false, 4) };

        Assert.IsFalse(DirectoryTransfer.TryExtract(destination, entries, _ => new MemoryStream("evil"u8.ToArray()), out string error));
        Assert.AreEqual("relative traversal", error);
        Assert.IsFalse(File.Exists(Path.Combine(root, "escape.txt")), "must not write outside the destination");
    }

    [TestMethod]
    public void FailureMidwayLeavesNoPartialForTheFailedEntry()
    {
        string destination = Path.Combine(root, "dest3");
        var entries = new List<TransferEntry>
        {
            new("ok.txt", false, 2),
            new("boom.txt", false, 2),
        };

        Stream Open(TransferEntry entry)
        {
            if (entry.RelativePath == "boom.txt")
            {
                throw new IOException("simulated source failure");
            }

            return new MemoryStream("ok"u8.ToArray());
        }

        Assert.IsFalse(DirectoryTransfer.TryExtract(destination, entries, Open, out string error));
        Assert.AreEqual("simulated source failure", error);
        Assert.IsTrue(File.Exists(Path.Combine(destination, "ok.txt")), "already committed entries stay");
        Assert.IsFalse(File.Exists(Path.Combine(destination, "boom.txt")), "failed entry must not appear");
        Assert.IsFalse(File.Exists(Path.Combine(destination, "boom.txt.partial")), "failed entry must not leave a partial");
    }

    [TestMethod]
    public void InvalidRequestIsRejected()
    {
        Assert.IsFalse(DirectoryTransfer.TryExtract(string.Empty, new List<TransferEntry> { new("a", false, 0) }, _ => null, out _));
        Assert.IsFalse(DirectoryTransfer.TryExtract(Path.Combine(root, "d"), new List<TransferEntry>(), _ => null, out _));
        Assert.IsFalse(DirectoryTransfer.TryExtract(Path.Combine(root, "d"), null, _ => null, out _));
    }
}
