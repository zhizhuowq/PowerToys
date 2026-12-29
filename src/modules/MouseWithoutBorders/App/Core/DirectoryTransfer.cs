// Copyright (c) Microsoft Corporation
// The Microsoft Corporation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using System;
using System.Collections.Generic;
using System.IO;

namespace MouseWithoutBorders.Core;

/// <summary>
/// FORK PATCH (P2-3): directory packing and extraction, kept independent of the wire protocol so
/// the risky half (writing attacker-controlled relative paths to disk) can be tested end to end
/// against a temp directory. A future sender/receiver wiring only has to feed this with a
/// manifest and per-entry streams.
/// </summary>
internal static class DirectoryTransfer
{
    /// <summary>
    /// Enumerates a directory into manifest entries. Reparse points (symlinks/junctions) are
    /// skipped rather than followed, so a link cannot pull files from outside the tree.
    /// </summary>
    internal static bool TryBuildManifest(string rootDirectory, out List<TransferEntry> entries, out string error)
    {
        entries = null;
        error = null;

        if (string.IsNullOrWhiteSpace(rootDirectory) || !Directory.Exists(rootDirectory))
        {
            error = "root directory not found";
            return false;
        }

        string rootFull = Path.GetFullPath(rootDirectory).TrimEnd('\\');
        List<TransferEntry> built = new();

        try
        {
            foreach (string path in Directory.EnumerateFileSystemEntries(rootFull, "*", SearchOption.AllDirectories))
            {
                FileAttributes attributes = File.GetAttributes(path);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                {
                    continue;
                }

                string relative = path[rootFull.Length..].TrimStart('\\');
                if (!TransferManifest.TryNormalizeRelativePath(relative, out string normalized, out error))
                {
                    return false;
                }

                if ((attributes & FileAttributes.Directory) != 0)
                {
                    built.Add(new TransferEntry(normalized, true, 0));
                }
                else
                {
                    long length = new FileInfo(path).Length;
                    if (length < 0 || length > TransferManifest.MaxFileLength)
                    {
                        error = "file too large for the manifest";
                        return false;
                    }

                    built.Add(new TransferEntry(normalized, false, length));
                }

                if (built.Count > TransferManifest.MaxEntries)
                {
                    error = "too many entries";
                    return false;
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            error = e.Message;
            return false;
        }

        if (built.Count == 0)
        {
            error = "directory is empty";
            return false;
        }

        entries = built;
        return true;
    }

    /// <summary>
    /// Extracts entries under <paramref name="destinationRoot"/>. Every destination path is
    /// re-validated and re-checked for containment after GetFullPath, files are written to a
    /// ".partial" sibling and moved into place only when complete, and an abort removes them.
    /// </summary>
    internal static bool TryExtract(
        string destinationRoot,
        IReadOnlyList<TransferEntry> entries,
        Func<TransferEntry, Stream> openSource,
        out string error)
    {
        error = null;

        if (string.IsNullOrWhiteSpace(destinationRoot) || entries == null || entries.Count == 0 || openSource == null)
        {
            error = "invalid extraction request";
            return false;
        }

        string rootFull;
        try
        {
            rootFull = Path.GetFullPath(destinationRoot);
        }
        catch (Exception e)
        {
            error = e.Message;
            return false;
        }

        List<string> staged = new();

        try
        {
            _ = Directory.CreateDirectory(rootFull);

            foreach (TransferEntry entry in entries)
            {
                if (!TransferManifest.TryNormalizeRelativePath(entry.RelativePath, out string normalized, out error))
                {
                    Cleanup(staged);
                    return false;
                }

                string destination = Path.GetFullPath(Path.Combine(rootFull, normalized));
                if (!IsUnder(rootFull, destination))
                {
                    error = "entry escapes the destination";
                    Cleanup(staged);
                    return false;
                }

                if (entry.IsDirectory)
                {
                    _ = Directory.CreateDirectory(destination);
                    continue;
                }

                string parent = Path.GetDirectoryName(destination);
                if (!string.IsNullOrEmpty(parent))
                {
                    _ = Directory.CreateDirectory(parent);
                }

                string partial = destination + ".partial";
                staged.Add(partial);

                using (Stream source = openSource(entry))
                {
                    if (source == null)
                    {
                        error = "source stream missing";
                        Cleanup(staged);
                        return false;
                    }

                    using FileStream target = new(partial, FileMode.Create, FileAccess.Write, FileShare.None);
                    source.CopyTo(target);
                    target.Flush(true);
                }

                File.Move(partial, destination, overwrite: true);
                _ = staged.Remove(partial);
            }

            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            error = e.Message;
            Cleanup(staged);
            return false;
        }
    }

    private static bool IsUnder(string rootFull, string candidate)
    {
        string root = rootFull.TrimEnd('\\') + "\\";
        return candidate.StartsWith(root, StringComparison.OrdinalIgnoreCase);
    }

    private static void Cleanup(List<string> staged)
    {
        foreach (string partial in staged)
        {
            try
            {
                if (File.Exists(partial))
                {
                    File.Delete(partial);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
        }

        staged.Clear();
    }
}
