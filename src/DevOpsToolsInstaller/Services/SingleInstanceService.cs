using System;
using System.IO;
using System.IO.Pipes;
using System.Threading;
using System.Threading.Tasks;

namespace DevOpsToolsInstaller.Services;

/// <summary>
/// Enforces single-instance GUI execution via a named Mutex and activates the
/// already-running window over a local named pipe on subsequent launches.
/// </summary>
public static class SingleInstanceService
{
    private const string MutexName = @"Local\DevOpsToolsInstaller_SingleInstance_v1";
    private const string PipeName = "DevOpsToolsInstaller_Activate_v1";

    private static Mutex? _mutex;
    private static CancellationTokenSource? _cts;
    private static bool _ownsMutex;

    /// <summary>
    /// Attempts to become the primary GUI instance. Returns <c>true</c> if this
    /// process owns the single-instance lock; <c>false</c> if another GUI instance
    /// is running (and was signaled to activate).
    /// </summary>
    public static bool TryAcquireOrActivateExisting(Action onActivate)
    {
        try
        {
            _mutex = new Mutex(initiallyOwned: true, MutexName, out bool createdNew);
            if (createdNew)
            {
                _ownsMutex = true;
                StartPipeServer(onActivate);
                return true;
            }

            // Secondary GUI launch: ask primary instance to show & focus its window
            _mutex.Dispose();
            _mutex = null;
            SignalExistingInstance();
            return false;
        }
        catch
        {
            // Never block app launch if synchronization primitives fail
            return true;
        }
    }

    private static void SignalExistingInstance()
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
            client.Connect(1500);
            using var writer = new StreamWriter(client) { AutoFlush = true };
            writer.WriteLine("ACTIVATE");
        }
        catch
        {
            // Primary instance may have closed mid-handoff
        }
    }

    private static void StartPipeServer(Action onActivate)
    {
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;

        _ = Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    using var server = new NamedPipeServerStream(
                        PipeName,
                        PipeDirection.In,
                        1,
                        PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous);

                    await server.WaitForConnectionAsync(ct);
                    using var reader = new StreamReader(server);
                    var msg = await reader.ReadLineAsync(ct);
                    if (string.Equals(msg, "ACTIVATE", StringComparison.OrdinalIgnoreCase))
                    {
                        UiDispatcher.Run(onActivate);
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch
                {
                    await Task.Delay(250, CancellationToken.None);
                }
            }
        }, ct);
    }

    public static void Shutdown()
    {
        try
        {
            _cts?.Cancel();
            _cts?.Dispose();
            _cts = null;

            if (_ownsMutex && _mutex is not null)
            {
                _mutex.ReleaseMutex();
                _ownsMutex = false;
            }
            _mutex?.Dispose();
            _mutex = null;
        }
        catch
        {
            // Best-effort cleanup
        }
    }
}
