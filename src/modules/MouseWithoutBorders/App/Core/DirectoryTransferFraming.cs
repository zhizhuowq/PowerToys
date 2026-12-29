// Copyright (c) Microsoft Corporation
// The Microsoft Corporation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace MouseWithoutBorders.Core;

/// <summary>
/// FORK PATCH (P2-3): a self-describing stream format for directory transfers:
///   int32 little-endian manifest length, UTF-8 manifest, then each file's bytes in manifest order.
/// File sizes come from the manifest, so the reader never has to trust a length prefix it cannot
/// bound. This layer is transport agnostic and is NOT yet wired into the live socket path, so the
/// existing clipboard protocol keeps working unchanged.
/// </summary>
internal static class DirectoryTransferFraming
{
    internal const int MaxManifestBytes = 1024 * 1024;

    internal static void Write(Stream destination, IReadOnlyList<TransferEntry> entries, Func<TransferEntry, Stream> openSource)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(openSource);

        if (!TransferManifest.TrySerialize(entries, out string manifest, out string error))
        {
            throw new InvalidOperationException("Cannot serialize the transfer manifest: " + error);
        }

        byte[] manifestBytes = Encoding.UTF8.GetBytes(manifest);
        if (manifestBytes.Length > MaxManifestBytes)
        {
            throw new InvalidOperationException("Transfer manifest is too large.");
        }

        Span<byte> lengthPrefix = stackalloc byte[4];
        BitConverter.TryWriteBytes(lengthPrefix, manifestBytes.Length);
        destination.Write(lengthPrefix);
        destination.Write(manifestBytes);

        foreach (TransferEntry entry in entries)
        {
            if (entry.IsDirectory)
            {
                continue;
            }

            using Stream source = openSource(entry) ?? throw new InvalidOperationException("Missing source for " + entry.RelativePath);
            source.CopyTo(destination);
        }

        destination.Flush();
    }

    internal static bool TryRead(Stream source, string destinationRoot, out string error)
    {
        error = null;

        if (source == null)
        {
            error = "no source stream";
            return false;
        }

        byte[] prefix = new byte[4];
        if (!TryReadExactly(source, prefix, prefix.Length))
        {
            error = "truncated manifest length";
            return false;
        }

        int manifestLength = BitConverter.ToInt32(prefix);
        if (manifestLength <= 0 || manifestLength > MaxManifestBytes)
        {
            error = "manifest length out of range";
            return false;
        }

        byte[] manifestBytes = new byte[manifestLength];
        if (!TryReadExactly(source, manifestBytes, manifestLength))
        {
            error = "truncated manifest";
            return false;
        }

        if (!TransferManifest.TryParse(Encoding.UTF8.GetString(manifestBytes), out List<TransferEntry> entries, out error))
        {
            return false;
        }

        // Streams are handed out in manifest order; TryExtract consumes each one fully before
        // asking for the next, so a single sequential reader is sufficient.
        Stream Open(TransferEntry entry) => new BoundedReadStream(source, entry.Length);

        return DirectoryTransfer.TryExtract(destinationRoot, entries, Open, out error);
    }

    private static bool TryReadExactly(Stream source, byte[] buffer, int count)
    {
        int offset = 0;
        while (offset < count)
        {
            int read = source.Read(buffer, offset, count - offset);
            if (read <= 0)
            {
                return false;
            }

            offset += read;
        }

        return true;
    }

    /// <summary>Reads at most <paramref name="length"/> bytes from the shared transport.</summary>
    private sealed class BoundedReadStream(Stream inner, long length) : Stream
    {
        private long remaining = length;

        // CanRead describes capability, not availability: an exhausted bounded stream must still
        // report true and simply return 0, otherwise Stream.CopyTo rejects it (this bit an empty
        // file in the first version of the round-trip test).
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (remaining <= 0 || count <= 0)
            {
                return 0;
            }

            int want = (int)Math.Min(count, remaining);
            int read = inner.Read(buffer, offset, want);
            if (read <= 0)
            {
                throw new EndOfStreamException("Transfer ended before the declared file length.");
            }

            remaining -= read;
            return read;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
