// Copyright (c) Microsoft Corporation
// The Microsoft Corporation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using System;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

using MouseWithoutBorders.Core;

// <summary>
//     TCP Server implementation.
// </summary>
// <history>
//     2008 created by Truong Do (ductdo).
//     2009-... modified by Truong Do (TruongDo).
//     2023- Included in PowerToys.
// </history>
using MouseWithoutBorders.Exceptions;

using Thread = MouseWithoutBorders.Core.Thread;

[module: SuppressMessage("Microsoft.Design", "CA1031:DoNotCatchGeneralExceptionTypes", Scope = "member", Target = "MouseWithoutBorders.TcpServer.#Close()", Justification = "Dotnet port with style preservation")]

namespace MouseWithoutBorders.Class
{
    internal class TcpServer
    {
        private readonly TcpListener server;

        internal string Name { get; private set; }

        internal TcpServer(int port, ParameterizedThreadStart job)
        {
            Logger.Log($"TCP listening on port: {port}");
            Name = port.ToString(CultureInfo.CurrentCulture);
            server = TcpListener.Create(port);
            StartServer(job);
        }

        private void StartServer(ParameterizedThreadStart job)
        {
            int tryCount = 6;

            // FORK PATCH (P1-10, diagnostics only): how much of this retry budget is actually needed.
            // The budget is 6 x 500 ms = 3 s, and it is the dominant term when two MWB instances race
            // for the same port (measured: ~4.18 s per cycle, of which ~3 s is spent here). Nobody has
            // ever measured whether a real handover needs all of it, because the successful case was
            // silent. Logging costs nothing and turns that question into data: attempt number and
            // elapsed time on success-after-retry, and the total on give-up. Behaviour is unchanged.
            int attempt = 0;
            int attemptBudget = tryCount + 1;
            long retryStartedAt = Common.GetTick();

            do
            {
                attempt++;

                try
                {
                    server.Start();

                    if (attempt > 1)
                    {
                        Logger.Log($"P1-10: listening on port {Name} succeeded on attempt {attempt}/{attemptBudget} after {Common.GetTick() - retryStartedAt} ms of retrying (each retry waits 500 ms).");
                    }

                    break;
                }
                catch (SocketException e)
                {
                    // DHCP error, etc.
                    if (server.LocalEndpoint.ToString().StartsWith("169.254", StringComparison.InvariantCulture) || server.LocalEndpoint.ToString().StartsWith("0.0", StringComparison.InvariantCulture))
                    {
                        throw new ExpectedSocketException($"Error: The machine has limited connectivity on [{server.LocalEndpoint}]!");
                    }

                    if (e.ErrorCode == 10048 /*WSAEADDRINUSE*/)
                    {
                        if (--tryCount >= 0)
                        {
                            Thread.Sleep(500);
                            continue;
                        }

                        Logger.Log($"P1-10: gave up listening on port {Name} after {attempt} attempt(s) / {Common.GetTick() - retryStartedAt} ms; the port stayed busy for the whole budget.");

                        if (!WinAPI.IsMyDesktopActive())
                        {
                            // We can just throw the SocketException but to avoid a redundant log entry:
                            throw new ExpectedSocketException($"{nameof(StartServer)}: The desktop is no longer active.");
                        }
                        else
                        {
                            LogError($"WSAEADDRINUSE: {server.LocalEndpoint}: {e.Message}");
                            throw;
                        }
                    }
                    else
                    {
                        Logger.TelemetryLogTrace($"Error listening on: {Logger.MaskEndpoint((IPEndPoint)server.LocalEndpoint)}: {e.ErrorCode}/{e.SocketErrorCode}", SeverityLevel.Error);
                        throw;
                    }
                }
            }
            while (true);

            Thread t = new(job, Name = "Tcp Server: " + job.Method.Name + " " + Logger.MaskEndpoint((IPEndPoint)server.LocalEndpoint));
            t.SetApartmentState(ApartmentState.STA);
            t.Start(server);
        }

        internal void Close()
        {
            try
            {
                server?.Stop();
            }
            catch (Exception e)
            {
                Logger.Log(e);
            }
        }

        private static bool logged;
        internal static readonly string[] Separator = new[] { " " };

        private void LogError(string log)
        {
            if (!logged)
            {
                logged = true;

                _ = Task.Factory.StartNew(
                    () =>
                {
                    try
                    {
                        using Process proc = new();
                        ProcessStartInfo startInfo = new()
                        {
                            FileName = Environment.ExpandEnvironmentVariables(@"%windir%\System32\netstat.exe"),
                            Arguments = "-nao",
                            WindowStyle = ProcessWindowStyle.Hidden,
                            UseShellExecute = false,
                            RedirectStandardError = true,
                            RedirectStandardInput = true,
                            RedirectStandardOutput = true,
                        };

                        proc.StartInfo = startInfo;
                        _ = proc.Start();

                        string status = proc.StandardOutput.ReadToEnd() + Environment.NewLine;

                        if (proc.ExitCode == 0)
                        {
                            System.Collections.Generic.IEnumerable<string> portLog = status.Split(new[] { Environment.NewLine }, StringSplitOptions.RemoveEmptyEntries)
                                .Where(line => line.Contains("LISTENING") && (line.Contains(":15100 ") || line.Contains(":15101 ")));

                            foreach (string portLogLine in portLog)
                            {
                                int pid = 0;
                                Process process = null;

                                try
                                {
                                    // Assuming the format of netstat's output is fixed.
                                    pid = int.Parse(portLogLine.Split(Separator, StringSplitOptions.RemoveEmptyEntries).Last(), CultureInfo.CurrentCulture);
                                    process = Process.GetProcessById(pid);
                                }
                                catch (Exception)
                                {
                                    /* TODO: There was some telemetry here. Log instead? */
                                }

                                /* TODO: There was some telemetry here. Log instead? */
                            }
                        }
                        else
                        {
                            /* TODO: There was some telemetry here. Log instead? */
                        }
                    }
                    catch (Exception)
                    {
                        /* TODO: There was some telemetry here. Log instead? */
                    }
                },
                    System.Threading.CancellationToken.None,
                    TaskCreationOptions.None,
                    TaskScheduler.Default);
            }
        }
    }
}
