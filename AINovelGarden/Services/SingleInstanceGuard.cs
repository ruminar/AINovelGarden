using System.IO;
using System.IO.Pipes;
using System.Text;

namespace AINovelGarden.Services;

/// <summary>
/// Enforces single-instance execution of the application via a per-user named Mutex,
/// and forwards an activation signal over a local named pipe when a second launch is attempted.
/// </summary>
public sealed class SingleInstanceGuard : IDisposable
{
    private const string ActivateSignal = "ACTIVATE";

    private readonly Mutex _mutex;
    private readonly string _pipeName;
    private CancellationTokenSource? _listenerCts;
    private Task? _listenerTask;
    private bool _disposed;

    public bool IsPrimaryInstance { get; }

    private SingleInstanceGuard(Mutex mutex, bool isPrimaryInstance, string pipeName)
    {
        _mutex = mutex;
        IsPrimaryInstance = isPrimaryInstance;
        _pipeName = pipeName;
    }

    public static SingleInstanceGuard TryAcquire(string instanceKey = "AINovelGarden_v1")
    {
        var safeKey = string.IsNullOrWhiteSpace(instanceKey) ? "AINovelGarden_v1" : instanceKey.Trim();
        var mutexName = $@"Local\{safeKey}_SingleInstanceMutex";
        var pipeName = $"{safeKey}_SingleInstancePipe";

        var mutex = new Mutex(initiallyOwned: true, name: mutexName, out var createdNew);
        if (!createdNew)
        {
            // Also guard against abandoned mutex if a previous instance crashed hard
            var acquiredAbandoned = false;
            try
            {
                if (mutex.WaitOne(0, exitContext: false))
                {
                    acquiredAbandoned = true;
                }
            }
            catch (AbandonedMutexException)
            {
                acquiredAbandoned = true;
            }

            if (acquiredAbandoned)
            {
                return new SingleInstanceGuard(mutex, isPrimaryInstance: true, pipeName);
            }
        }

        return new SingleInstanceGuard(mutex, createdNew, pipeName);
    }

    public void StartActivationListener(Action onActivationRequested)
    {
        if (!IsPrimaryInstance || _disposed || _listenerCts is not null)
        {
            return;
        }

        _listenerCts = new CancellationTokenSource();
        var ct = _listenerCts.Token;
        _listenerTask = Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    await using var server = new NamedPipeServerStream(
                        _pipeName,
                        PipeDirection.In,
                        maxNumberOfServerInstances: 1,
                        PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous);

                    await server.WaitForConnectionAsync(ct).ConfigureAwait(false);
                    using var reader = new StreamReader(server, Encoding.UTF8, leaveOpen: true);
                    var msg = await reader.ReadLineAsync(ct).ConfigureAwait(false);
                    if (string.Equals(msg?.Trim(), ActivateSignal, StringComparison.Ordinal))
                    {
                        try
                        {
                            onActivationRequested();
                        }
                        catch
                        {
                            // Never terminate listener on callback error
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch
                {
                    try
                    {
                        await Task.Delay(150, ct).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                }
            }
        }, ct);
    }

    public bool TrySignalPrimaryInstance(int timeoutMs = 600)
    {
        if (IsPrimaryInstance || _disposed)
        {
            return false;
        }

        try
        {
            using var client = new NamedPipeClientStream(".", _pipeName, PipeDirection.Out, PipeOptions.None);
            client.Connect(timeoutMs);
            using var writer = new StreamWriter(client, new UTF8Encoding(false), leaveOpen: true);
            writer.WriteLine(ActivateSignal);
            writer.Flush();
            return true;
        }
        catch
        {
            return false;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;

        try
        {
            _listenerCts?.Cancel();
        }
        catch
        {
            // Ignore cancellation errors
        }

        try
        {
            _listenerTask?.Wait(200);
        }
        catch
        {
            // Ignore shutdown wait errors
        }

        _listenerCts?.Dispose();
        _listenerCts = null;

        if (IsPrimaryInstance)
        {
            try
            {
                _mutex.ReleaseMutex();
            }
            catch
            {
                // Ignore if released from a different thread or already released
            }
        }

        _mutex.Dispose();
    }
}
