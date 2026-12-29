// Copyright (c) Microsoft Corporation
// The Microsoft Corporation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using System.Collections.Generic;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass]
public sealed class TransferManifestTests
{
    [TestMethod]
    [DataRow("a.txt", "a.txt")]
    [DataRow("dir/a.txt", "dir\\a.txt")]
    [DataRow("dir/sub/deep.bin", "dir\\sub\\deep.bin")]
    [DataRow("  spaced/name  ", "spaced\\name")]
    public void SafePathsAreAcceptedAndNormalized(string input, string expected)
    {
        Assert.IsTrue(TransferManifest.TryNormalizeRelativePath(input, out string normalized, out string error), error);
        Assert.AreEqual(expected, normalized);
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("   ")]
    [DataRow("/etc/passwd")]
    [DataRow("\\windows\\system32")]
    [DataRow("\\\\server\\share\\x")]
    [DataRow("C:/windows/x")]
    [DataRow("..\\escape.txt")]
    [DataRow("a/../../b")]
    [DataRow("a/./b")]
    [DataRow("a\\\\b")]
    [DataRow("con.txt")]
    [DataRow("aux")]
    [DataRow("dir/lpt9.log")]
    [DataRow("bad<name>.txt")]
    public void UnsafePathsAreRejected(string input)
    {
        Assert.IsFalse(TransferManifest.TryNormalizeRelativePath(input, out _, out string error));
        Assert.IsFalse(string.IsNullOrEmpty(error));
    }

    [TestMethod]
    public void OverlongPathIsRejected()
    {
        string path = new string('a', TransferManifest.MaxRelativePathLength + 1);
        Assert.IsFalse(TransferManifest.TryNormalizeRelativePath(path, out _, out _));
    }

    [TestMethod]
    public void ManifestRoundTripsThroughParse()
    {
        var entries = new List<TransferEntry>
        {
            new("docs", true, 0),
            new("docs/a.txt", false, 12),
            new("docs/sub", true, 0),
            new("docs/sub/b.bin", false, 1048576),
        };

        Assert.IsTrue(TransferManifest.TrySerialize(entries, out string text, out string error), error);
        Assert.IsTrue(TransferManifest.TryParse(text, out List<TransferEntry> parsed, out error), error);

        Assert.AreEqual(entries.Count, parsed.Count);
        for (int i = 0; i < entries.Count; i++)
        {
            Assert.AreEqual(entries[i].RelativePath.Replace('/', '\\'), parsed[i].RelativePath);
            Assert.AreEqual(entries[i].IsDirectory, parsed[i].IsDirectory);
            Assert.AreEqual(entries[i].Length, parsed[i].Length);
        }
    }

    [TestMethod]
    public void SerializeRejectsUnsafeEntryInsteadOfSkippingIt()
    {
        var entries = new List<TransferEntry> { new("ok.txt", false, 1), new("../evil.txt", false, 1) };
        Assert.IsFalse(TransferManifest.TrySerialize(entries, out _, out string error));
        Assert.AreEqual("relative traversal", error);
    }

    [TestMethod]
    public void SerializeRejectsDuplicatePathsCaseInsensitively()
    {
        var entries = new List<TransferEntry> { new("A.txt", false, 1), new("a.txt", false, 2) };
        Assert.IsFalse(TransferManifest.TrySerialize(entries, out _, out string error));
        Assert.AreEqual("duplicate entry", error);
    }

    [TestMethod]
    public void SerializeRejectsDirectoryWithLength()
    {
        var entries = new List<TransferEntry> { new("dir", true, 5) };
        Assert.IsFalse(TransferManifest.TrySerialize(entries, out _, out string error));
        Assert.AreEqual("directory with length", error);
    }

    [TestMethod]
    public void SerializeRejectsEmptyManifest()
    {
        Assert.IsFalse(TransferManifest.TrySerialize(new List<TransferEntry>(), out _, out string error));
        Assert.AreEqual("nothing to transfer", error);
    }

    [TestMethod]
    [DataRow("", "empty manifest")]
    [DataRow("MWBMANIFEST\t1\n", "bad header")]
    [DataRow("MWBMANIFEST\t9\t1\nF\ta.txt\t1\n", "bad header")]
    [DataRow("MWBMANIFEST\t1\t2\nF\ta.txt\t1\n", "count mismatch")]
    [DataRow("MWBMANIFEST\t1\t1\nX\ta.txt\n", "unknown entry kind")]
    [DataRow("MWBMANIFEST\t1\t1\nF\t../evil\t1\n", "relative traversal")]
    [DataRow("MWBMANIFEST\t1\t1\nD\tdir\t7\n", "directory entry with extra fields")]
    [DataRow("MWBMANIFEST\t1\t1\nF\ta.txt\n", "invalid file length")]
    public void ParseRejectsMalformedManifests(string text, string expectedError)
    {
        Assert.IsFalse(TransferManifest.TryParse(text, out _, out string error));
        Assert.AreEqual(expectedError, error);
    }
}
