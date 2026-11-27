namespace Rainy75.Core;

public sealed class DeviceSessionController(IDeviceSession session)
{
    private readonly Lock _gate = new();
    private readonly CancellationTokenSource _shutdown = new();
    private Task? _runTask;
    private Task? _stopTask;

    // Notifications are serialized on the calling thread. Subscribers should dispatch their work
    // without waiting for the UI thread or a lifecycle operation.
    public event Action<DeviceStatus>? StatusChanged;

    public void Start()
    {
        lock (_gate)
        {
            if (_runTask is not null || _stopTask is not null)
            {
                throw new InvalidOperationException("A device session controller can only start once.");
            }

            session.StatusChanged += OnSessionStatusChanged;
            _runTask = Task.Run(RunSessionAsync);
        }
    }

    public Task StopAsync()
    {
        lock (_gate)
        {
            if (_stopTask is null)
            {
                session.StatusChanged -= OnSessionStatusChanged;
                var runTask = _runTask;
                _stopTask = Task.Run(() => StopSessionAsync(runTask));
            }

            return _stopTask;
        }
    }

    private async Task RunSessionAsync()
    {
        try
        {
            await session.RunAsync(_shutdown.Token).ConfigureAwait(false);
            OnSessionStatusChanged(new(DeviceState.Disconnected));
        }
        catch (OperationCanceledException) when (_shutdown.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            OnSessionStatusChanged(new(DeviceState.Faulted, exception));
        }
    }

    private async Task StopSessionAsync(Task? runTask)
    {
        try
        {
            try
            {
                await _shutdown.CancelAsync().ConfigureAwait(false);
            }
            finally
            {
                if (runTask is not null)
                {
                    await runTask.ConfigureAwait(false);
                }
            }
        }
        finally
        {
            try
            {
                await session.DisposeAsync().ConfigureAwait(false);
            }
            finally
            {
                _shutdown.Dispose();
                lock (_gate)
                {
                    StatusChanged?.Invoke(new(DeviceState.Stopped));
                }
            }
        }
    }

    private void OnSessionStatusChanged(DeviceStatus status)
    {
        lock (_gate)
        {
            if (_stopTask is null)
            {
                StatusChanged?.Invoke(status);
            }
        }
    }
}
