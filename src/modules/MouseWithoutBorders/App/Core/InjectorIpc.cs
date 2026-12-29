// Copyright (c) Microsoft Corporation
// The Microsoft Corporation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.PowerToys.Settings.UI.Library.Utilities;

namespace MouseWithoutBorders.Core;

/// <summary>
/// FORK PATCH (P1-11): input-forwarding contract between the resident desktop instance (default,
/// regular user) and the logon-desktop instance (winlogon, SYSTEM). While the input desktop is
/// switched away from the application desktop the resident instance can no longer inject input
/// itself (SendInput is rejected with access denied), so it forwards events over a named pipe to
/// the SYSTEM instance which is already on the winlogon desktop and allowed to inject there.
/// </summary>
internal static class InjectorIpc
{
    private const string PipeNamePrefix = "PowerToys.MouseWithoutBorders.v2.Injector.Session.";
    private const int ConnectTimeoutMilliseconds = 5_000;
    private const int ExchangeTimeoutMilliseconds = 2_000;

    internal static string GetPipeName(int sessionId)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(sessionId);
        return PipeNamePrefix + sessionId.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Server side: verify that the connected client is the interactive user's own MWB instance in
    /// the same session. The winlogon instance runs as SYSTEM, so the intended user is resolved from
    /// the session token (WTSQueryUserToken), exactly like the clipboard helper does.
    /// </summary>
    internal static string VerifyClient(NamedPipeServerStream stream, SecurityIdentifier intendedUser, int sessionId)
    {
        return NamedPipePeerVerification.TryVerifyClient(
            stream,
            MouseWithoutBordersIpc.MouseWithoutBordersExecutableFileName,
            intendedUser.Value,
            sessionId,
            out var rejectionReason)
            ? string.Empty
            : rejectionReason;
    }

    /// <summary>
    /// Client side: connect to the SYSTEM executor pipe in this session. The server must be a
    /// SYSTEM process running the same executable (allowLocalSystem: true), because the pipe is
    /// owned by the winlogon-desktop instance rather than a regular user process.
    /// </summary>
    internal static NamedPipeClientStream Connect(string pipeName)
    {
        using var process = Process.GetCurrentProcess();
        using var identity = WindowsIdentity.GetCurrent();
        var user = identity.User ?? throw new InvalidOperationException("The current process has no user SID.");

        var stream = new NamedPipeClientStream(
            ".",
            pipeName,
            PipeDirection.InOut,
            PipeOptions.Asynchronous,
            TokenImpersonationLevel.Identification);

        try
        {
            stream.Connect(ConnectTimeoutMilliseconds);

            // FORK PATCH (P1-11c): do NOT set WriteTimeout on a NamedPipeClientStream. The pipe
            // stream throws InvalidOperationException ("Timeouts are not supported on this stream.")
            // so setting it made every forward fail before a single byte was sent. The read side is
            // bounded by TrySend's own Wait(ExchangeTimeoutMilliseconds); a write that cannot be
            // buffered cannot block for long on a 4 KB pipe because the server drains it promptly,
            // and a dead server shows up as a read timeout which drops the session and retries.
            if (!NamedPipePeerVerification.TryVerifyServer(
                    stream,
                    MouseWithoutBordersIpc.MouseWithoutBordersExecutableFileName,
                    user.Value,
                    process.SessionId,
                    allowLocalSystem: true,
                    out var rejectionReason))
            {
                throw new UnauthorizedAccessException($"Injector connection rejected: {rejectionReason}");
            }

            return stream;
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Runs the supplied injector for every verified client connection. The server is the
    /// winlogon-desktop (SYSTEM) instance; it stays resident on the winlogon desktop and injects
    /// the forwarded events into that same desktop.
    /// </summary>
    internal static void StartServer(
        string pipeName,
        SecurityIdentifier allowedUser,
        int sessionId,
        Func<InjectorIpcClientRequest, bool> injector,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(injector);

        _ = Task.Run(
            async () =>
            {
                while (!cancellationToken.IsCancellationRequested)
                {
                    try
                    {
                        using NamedPipeServerStream server = RestrictedNamedPipeServer.Create(pipeName, allowedUser);
                        await server.WaitForConnectionAsync(cancellationToken);

                        string rejection = VerifyClient(server, allowedUser, sessionId);
                        if (rejection.Length != 0)
                        {
                            Logger.Log("P1-11: rejected injector client: " + rejection);
                            continue;
                        }

                        Logger.Log("P1-11: injector client accepted.");
                        await HandleClientAsync(server, injector, cancellationToken);
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        break;
                    }
                    catch (Exception e)
                    {
                        Logger.Log("P1-11: injector server error: " + e.Message);
                        await Task.Delay(250, cancellationToken);
                    }
                }
            },
            cancellationToken);
    }

    private static async Task HandleClientAsync(
        NamedPipeServerStream server,
        Func<InjectorIpcClientRequest, bool> injector,
        CancellationToken cancellationToken)
    {
        try
        {
            using var reader = new StreamReader(server, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, 1024, leaveOpen: true);
            using var writer = new StreamWriter(server, new UTF8Encoding(false), 1024, leaveOpen: true) { AutoFlush = true };

            // FORK PATCH (P1-11b): serve the whole lifetime of one verified client connection instead of
            // exactly one request. A fresh connect + peer verification + dispose per mouse move costs
            // milliseconds each, which is what made the pointer lag behind on the credential screen.
            // The client now keeps a single connection open while locked; this loop answers every line
            // on it. An idle connection is closed after ExchangeTimeoutMilliseconds so a dead or
            // abandoned client can never pin the single pipe instance forever.
            while (!cancellationToken.IsCancellationRequested)
            {
                ValueTask<string> readTask = reader.ReadLineAsync(CancellationToken.None);
                Task<string> read = readTask.AsTask();
                if (await Task.WhenAny(read, Task.Delay(ExchangeTimeoutMilliseconds, cancellationToken)) != read)
                {
                    return;
                }

                string line = await read;
                if (string.IsNullOrEmpty(line))
                {
                    return;
                }

                var request = InjectorIpcClientRequest.Parse(line);
                if (request == null)
                {
                    return;
                }

                bool ok = injector(request);
                await writer.WriteLineAsync(ok ? "OK" : "ERR");
            }
        }
        catch (Exception e)
        {
            Logger.Log("P1-11: injector client error: " + e.Message);
        }
    }

    /// <summary>
    /// Client helper: forward one request to the executor and return true when it acknowledged the
    /// injection. Any failure (no executor, rejected peer, timeout) returns false so the caller can
    /// fall back to its previous local behaviour.
    /// </summary>
    /// <summary>
    /// Cheap availability probe used by the secure-desktop policy: is the SYSTEM executor pipe for
    /// this session currently present? Does not connect, so it never disturbs the executor's single
    /// pending accept.
    /// </summary>
    internal static bool IsExecutorAvailable()
    {
        try
        {
            using var process = Process.GetCurrentProcess();
            string pipeName = GetPipeName(process.SessionId);
            foreach (string name in System.IO.Directory.EnumerateFiles(@"\\.\pipe\"))
            {
                if (string.Equals(name, @"\\.\pipe\" + pipeName, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }
        catch (Exception e)
        {
            Logger.Log("P1-11: injector availability probe failed: " + e.Message);
            return false;
        }
    }

    private sealed class ForwardSession : IDisposable
    {
        internal NamedPipeClientStream Stream { get; }

        internal StreamWriter Writer { get; }

        internal StreamReader Reader { get; }

        internal ForwardSession(NamedPipeClientStream stream)
        {
            Stream = stream;
            Writer = new StreamWriter(stream, new UTF8Encoding(false), 1024, leaveOpen: true) { AutoFlush = true };
            Reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, 1024, leaveOpen: true);
        }

        public void Dispose()
        {
            Reader.Dispose();
            Writer.Dispose();
            Stream.Dispose();
        }
    }

    private static readonly Lock ForwardLock = new();

    private static ForwardSession forwardedSession;

    private static ForwardSession GetForwardSession()
    {
        if (forwardedSession != null && forwardedSession.Stream.IsConnected)
        {
            return forwardedSession;
        }

        forwardedSession?.Dispose();
        forwardedSession = null;

        using var process = Process.GetCurrentProcess();
        NamedPipeClientStream stream = Connect(GetPipeName(process.SessionId));
        forwardedSession = new ForwardSession(stream);
        Logger.Log("P1-11: injector forward connection established.");
        return forwardedSession;
    }

    private static void DropForwardSession()
    {
        try
        {
            forwardedSession?.Dispose();
        }
        catch (Exception e)
        {
            Logger.Log("P1-11: injector forward close failed: " + e.Message);
        }

        forwardedSession = null;
    }

    /// <summary>
    /// FORK PATCH (P1-11b): send one request over the cached forward connection and read its reply.
    /// The executed request/response round trip is still strictly serialised (one line out, one line
    /// in) so acknowledgement always refers to this request; what is amortised is the connect +
    /// peer-verification + dispose cost that used to happen once per packet.
    /// </summary>
    internal static bool TrySend(InjectorIpcClientRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        lock (ForwardLock)
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    ForwardSession session = GetForwardSession();
                    session.Writer.WriteLine(request.Encode());
                    Task<string> read = session.Reader.ReadLineAsync();
                    if (!read.Wait(ExchangeTimeoutMilliseconds))
                    {
                        DropForwardSession();
                        Logger.Log("P1-11: injector forward timed out waiting for the executor reply.");
                        return false;
                    }

                    if (string.Equals(read.Result, "OK", StringComparison.Ordinal))
                    {
                        return true;
                    }

                    // ERR / null: the executor refused or went away. The reply is complete, so keep the
                    // connection; a null (closed pipe) will be rebuilt on the next call.
                    return false;
                }
                catch (Exception e)
                {
                    DropForwardSession();
                    Logger.Log("P1-11: injector forward failed: " + e.Message);
                    if (attempt == 0)
                    {
                        continue;
                    }

                    return false;
                }
            }

            return false;
        }
    }
}

/// <summary>
/// FORK PATCH (P1-11): one encoded injector request (mouse, key or ping). Serialized as a tiny
/// line-based text protocol so the wire format has no dependency on JSON/RPC serializers.
/// </summary>
internal sealed class InjectorIpcClientRequest
{
    internal string Kind { get; private set; } = string.Empty;

    internal int X { get; private set; }

    internal int Y { get; private set; }

    internal int WheelDelta { get; private set; }

    internal int Flags { get; private set; }

    internal int KeyCode { get; private set; }

    internal static InjectorIpcClientRequest Mouse(int x, int y, int wheelDelta, int dwFlags)
    {
        return new InjectorIpcClientRequest
        {
            Kind = "M",
            X = x,
            Y = y,
            WheelDelta = wheelDelta,
            Flags = dwFlags,
        };
    }

    internal static InjectorIpcClientRequest Key(int wVk, int dwFlags)
    {
        return new InjectorIpcClientRequest
        {
            Kind = "K",
            KeyCode = wVk,
            Flags = dwFlags,
        };
    }

    internal static InjectorIpcClientRequest Ping()
    {
        return new InjectorIpcClientRequest { Kind = "P" };
    }

    internal string Encode()
    {
        return Kind switch
        {
            "M" => string.Format(CultureInfo.InvariantCulture, "M|{0}|{1}|{2}|{3}", X, Y, WheelDelta, Flags),
            "K" => string.Format(CultureInfo.InvariantCulture, "K|{0}|{1}", KeyCode, Flags),
            "P" => "P",
            _ => string.Empty,
        };
    }

    internal static InjectorIpcClientRequest Parse(string line)
    {
        string[] parts = line.Split('|');
        if (parts.Length == 0)
        {
            return null;
        }

        try
        {
            return parts[0] switch
            {
                "M" when parts.Length == 5 => Mouse(
                    int.Parse(parts[1], CultureInfo.InvariantCulture),
                    int.Parse(parts[2], CultureInfo.InvariantCulture),
                    int.Parse(parts[3], CultureInfo.InvariantCulture),
                    int.Parse(parts[4], CultureInfo.InvariantCulture)),
                "K" when parts.Length == 3 => Key(
                    int.Parse(parts[1], CultureInfo.InvariantCulture),
                    int.Parse(parts[2], CultureInfo.InvariantCulture)),
                "P" when parts.Length == 1 => Ping(),
                _ => null,
            };
        }
        catch (FormatException)
        {
            return null;
        }
    }
}
