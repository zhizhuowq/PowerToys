// Copyright (c) Microsoft Corporation
// The Microsoft Corporation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace MouseWithoutBorders.Core;

/// <summary>One item inside a transferred folder.</summary>
internal readonly record struct TransferEntry(string RelativePath, bool IsDirectory, long Length);

/// <summary>
/// FORK PATCH (P2-3): manifest for directory transfers, plus the security-critical validation.
/// The wire format is NOT changed here: this type only prepares and validates the list of items
/// that a future sender/receiver pair would exchange. Rejecting traversal and reserved names is
/// the part that must be right before any folder transfer is enabled.
/// </summary>
internal static class TransferManifest
{
    internal const int MaxEntries = 10000;
    internal const int MaxRelativePathLength = 1024;
    internal const int MaxFileLength = int.MaxValue;

    private const string Header = "MWBMANIFEST";
    private const int Version = 1;

    private static readonly string[] ReservedNames =
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    /// <summary>
    /// Validates a path that will be created under the destination folder. Rejects anything that
    /// could escape it: rooted paths, drive letters, UNC, '.'/'..' segments, empty segments,
    /// invalid file name characters, and Windows reserved device names.
    /// </summary>
    internal static bool TryNormalizeRelativePath(string path, out string normalized, out string error)
    {
        normalized = null;
        error = null;

        if (string.IsNullOrWhiteSpace(path))
        {
            error = "empty path";
            return false;
        }

        string trimmed = path.Trim();

        if (trimmed.Length > MaxRelativePathLength)
        {
            error = "path too long";
            return false;
        }

        if (trimmed[0] == '/' || trimmed[0] == '\\')
        {
            error = "rooted path";
            return false;
        }

        if (trimmed.Length >= 2 && trimmed[1] == ':')
        {
            error = "drive letter";
            return false;
        }

        string replaced = trimmed.Replace('/', '\\');
        string[] segments = replaced.Split('\\');
        StringBuilder builder = new();

        foreach (string segment in segments)
        {
            if (segment.Length == 0)
            {
                error = "empty segment";
                return false;
            }

            if (segment == "." || segment == "..")
            {
                error = "relative traversal";
                return false;
            }

            if (segment.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                error = "invalid character";
                return false;
            }

            if (IsReservedDeviceName(segment))
            {
                error = "reserved device name";
                return false;
            }

            if (builder.Length > 0)
            {
                _ = builder.Append('\\');
            }

            _ = builder.Append(segment);
        }

        normalized = builder.ToString();
        return true;
    }

    private static bool IsReservedDeviceName(string segment)
    {
        int dot = segment.IndexOf('.');
        string stem = dot < 0 ? segment : segment[..dot];

        foreach (string reserved in ReservedNames)
        {
            if (string.Equals(stem, reserved, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Serializes a manifest. Entries are validated first: an unsafe entry makes the whole
    /// transfer fail rather than silently skipping it.
    /// </summary>
    internal static bool TrySerialize(IReadOnlyList<TransferEntry> entries, out string text, out string error)
    {
        text = null;
        error = null;

        if (entries == null || entries.Count == 0)
        {
            error = "nothing to transfer";
            return false;
        }

        if (entries.Count > MaxEntries)
        {
            error = "too many entries";
            return false;
        }

        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        StringBuilder builder = new();
        _ = builder.Append(Header).Append('\t').Append(Version.ToString(CultureInfo.InvariantCulture)).Append('\t').Append(entries.Count.ToString(CultureInfo.InvariantCulture)).Append('\n');

        foreach (TransferEntry entry in entries)
        {
            if (!TryNormalizeRelativePath(entry.RelativePath, out string normalized, out error))
            {
                return false;
            }

            if (!seen.Add(normalized))
            {
                error = "duplicate entry";
                return false;
            }

            if (entry.IsDirectory)
            {
                if (entry.Length != 0)
                {
                    error = "directory with length";
                    return false;
                }

                _ = builder.Append('D').Append('\t').Append(normalized).Append('\n');
            }
            else
            {
                if (entry.Length < 0 || entry.Length > MaxFileLength)
                {
                    error = "invalid file length";
                    return false;
                }

                _ = builder.Append('F').Append('\t').Append(normalized).Append('\t').Append(entry.Length.ToString(CultureInfo.InvariantCulture)).Append('\n');
            }
        }

        text = builder.ToString();
        return true;
    }

    /// <summary>Parses and validates a manifest produced by <see cref="TrySerialize"/>.</summary>
    internal static bool TryParse(string text, out List<TransferEntry> entries, out string error)
    {
        entries = null;
        error = null;

        if (string.IsNullOrEmpty(text))
        {
            error = "empty manifest";
            return false;
        }

        string[] lines = text.Split('\n');
        if (lines.Length < 2)
        {
            error = "missing entries";
            return false;
        }

        string[] header = lines[0].Split('\t');
        if (header.Length != 3 || header[0] != Header ||
            !int.TryParse(header[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int version) ||
            version != Version ||
            !int.TryParse(header[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int declared))
        {
            error = "bad header";
            return false;
        }

        if (declared <= 0 || declared > MaxEntries)
        {
            error = "declared count out of range";
            return false;
        }

        List<TransferEntry> parsed = new(declared);
        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);

        for (int i = 1; i < lines.Length; i++)
        {
            string line = lines[i];
            if (line.Length == 0)
            {
                continue;
            }

            string[] parts = line.Split('\t');
            if (parts.Length < 2)
            {
                error = "bad entry";
                return false;
            }

            bool isDirectory = parts[0] switch
            {
                "D" => true,
                "F" => false,
                _ => false,
            };

            if (parts[0] != "D" && parts[0] != "F")
            {
                error = "unknown entry kind";
                return false;
            }

            if (!TryNormalizeRelativePath(parts[1], out string normalized, out error))
            {
                return false;
            }

            if (!seen.Add(normalized))
            {
                error = "duplicate entry";
                return false;
            }

            long length = 0;
            if (!isDirectory)
            {
                if (parts.Length != 3 ||
                    !long.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out length) ||
                    length < 0 || length > MaxFileLength)
                {
                    error = "invalid file length";
                    return false;
                }
            }
            else if (parts.Length != 2)
            {
                error = "directory entry with extra fields";
                return false;
            }

            parsed.Add(new TransferEntry(normalized, isDirectory, length));
        }

        if (parsed.Count != declared)
        {
            error = "count mismatch";
            return false;
        }

        entries = parsed;
        return true;
    }
}
