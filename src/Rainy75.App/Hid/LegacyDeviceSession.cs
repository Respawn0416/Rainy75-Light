using System.Diagnostics;
using System.IO;
using System.Threading.Channels;
using Rainy75.Core;

namespace Rainy75.App.Hid;

internal sealed class LegacyDeviceSession : IDeviceSession
{
    private static readonly TimeSpan SearchInterval = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan StatusInterval = TimeSpan.FromSeconds(12);
    private readonly Channel<Request> _requests = Channel.CreateBounded<Request>(new BoundedChannelOptions(16)
    {
        SingleReader = true,
        AllowSynchronousContinuations = false
    });
    private readonly Lock _gate = new();
    private DeviceStatus? _status;
    private Connection? _connection;
    private long _nextConnectionId;
    private bool _refreshQueued;

    private sealed record Connection(ushort Revision, long Id);

    private sealed record Request(
        Connection? Target,
        Func<LegacyKeyboardProtocol, LegacyKeyboardSnapshot, CancellationToken, Task<LegacyKeyboardSnapshot>>? Execute,
        TaskCompletionSource<LegacyKeyboardSnapshot>? Completion);

    public event Action<DeviceStatus>? StatusChanged;
    public event Action<LegacyKeyboardSnapshot?>? SnapshotChanged;

    public void RequestRefresh()
    {
        lock (_gate)
        {
            if (!_refreshQueued)
            {
                _refreshQueued = _requests.Writer.TryWrite(new(null, null, null));
            }
        }
    }

    public Task<LegacyKeyboardSnapshot> ApplyAsync(
        ushort revision,
        Func<LegacyKeyboardProtocol, LegacyKeyboardSnapshot, CancellationToken, Task<LegacyKeyboardSnapshot>> action)
    {
        lock (_gate)
        {
            if (_connection is not { } connection || connection.Revision != revision)
            {
                return Task.FromException<LegacyKeyboardSnapshot>(
                    new InvalidOperationException("需要连接匹配当前配置的 Rainy75。"));
            }

            var result = new TaskCompletionSource<LegacyKeyboardSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!_requests.Writer.TryWrite(new(connection, action, result)))
            {
                result.SetException(new InvalidOperationException("键盘正在处理其他操作，请稍后再试。"));
            }
            return result.Task;
        }
    }

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Exception? lastError = null;
                RainyHidDevice[] candidates;
                try
                {
                    candidates = RainyHidDevice.Find()
                        .Where(device => device is { UsagePage: 0xff1c, Usage: 0x92, InputLength: 64, OutputLength: 64 })
                        .OrderBy(device => device.ProductId).ToArray();
                }
                catch (Exception error) when (IsDeviceError(error))
                {
                    lastError = error;
                    candidates = [];
                }

                foreach (var device in candidates)
                {
                    try
                    {
                        using var stream = device.OpenReports();
                        await RunConnectionAsync(new(stream, () => RainyHidDevice.FlushInput(stream)), device, cancellationToken)
                            .ConfigureAwait(false);
                    }
                    catch (Exception error) when (IsDeviceError(error))
                    {
                        lastError = error;
                    }
                    finally
                    {
                        lock (_gate)
                        {
                            _connection = null;
                        }
                    }
                }

                SnapshotChanged?.Invoke(null);
                SetStatus(lastError is null ? new(DeviceState.Disconnected) : new(DeviceState.Faulted, lastError));
                var request = await ReadRequestAsync(SearchInterval, cancellationToken).ConfigureAwait(false);
                RejectDisconnected(request);
            }
        }
        finally
        {
            _requests.Writer.TryComplete();
            while (_requests.Reader.TryRead(out var pending))
            {
                pending.Completion?.TrySetCanceled(cancellationToken);
            }
        }
    }

    private async Task RunConnectionAsync(
        LegacyKeyboardProtocol protocol, RainyHidDevice device, CancellationToken cancellationToken)
    {
        var connection = new Connection(device.Revision, ++_nextConnectionId);
        var snapshot = (await protocol.ReadSnapshotAsync(
            device.Connection, device.Revision, cancellationToken).ConfigureAwait(false)) with { ConnectionId = connection.Id };
        lock (_gate)
        {
            _connection = connection;
        }
        SnapshotChanged?.Invoke(snapshot);
        SetStatus(new(DeviceState.Connected));

        var lastBatteryCheck = Stopwatch.GetTimestamp();
        while (true)
        {
            var remaining = StatusInterval - Stopwatch.GetElapsedTime(lastBatteryCheck);
            if (remaining <= TimeSpan.Zero)
            {
                lastBatteryCheck = Stopwatch.GetTimestamp();
                var battery = await protocol.ReadBatteryAsync(cancellationToken).ConfigureAwait(false);
                if (snapshot.BatteryPercent != battery)
                {
                    snapshot = snapshot with { BatteryPercent = battery };
                    SnapshotChanged?.Invoke(snapshot);
                }
                continue;
            }
            var request = await ReadRequestAsync(remaining, cancellationToken).ConfigureAwait(false);
            if (request is null)
            {
                continue;
            }

            var previous = snapshot;
            if (request.Execute is null)
            {
                snapshot = (await protocol.ReadSnapshotAsync(
                    device.Connection, device.Revision, cancellationToken).ConfigureAwait(false)) with { ConnectionId = connection.Id };
                lastBatteryCheck = Stopwatch.GetTimestamp();
            }
            else if (!ReferenceEquals(request.Target, connection))
            {
                RejectDisconnected(request);
                continue;
            }
            else
            {
                try
                {
                    snapshot = await request.Execute(protocol, snapshot, cancellationToken).ConfigureAwait(false);
                    request.Completion!.TrySetResult(snapshot);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    request.Completion!.TrySetCanceled(cancellationToken);
                    throw;
                }
                catch (Exception error) when (error is ArgumentException or InvalidOperationException)
                {
                    request.Completion!.TrySetException(error);
                    continue;
                }
                catch (Exception error)
                {
                    request.Completion!.TrySetException(error);
                    throw;
                }
            }
            if (!ReferenceEquals(previous, snapshot))
            {
                SnapshotChanged?.Invoke(snapshot);
            }
        }
    }

    private async Task<Request?> ReadRequestAsync(TimeSpan interval, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(interval);
        try
        {
            var request = await _requests.Reader.ReadAsync(timeout.Token).ConfigureAwait(false);
            if (request.Execute is null)
            {
                lock (_gate)
                {
                    _refreshQueued = false;
                }
            }
            return request;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    private static void RejectDisconnected(Request? request) =>
        request?.Completion?.TrySetException(new IOException("操作前键盘已断开，请重新连接后再试。"));

    private static bool IsDeviceError(Exception error) =>
        error is IOException or UnauthorizedAccessException or InvalidDataException or TimeoutException;

    private void SetStatus(DeviceStatus status)
    {
        if (_status?.State == status.State && _status.Error?.Message == status.Error?.Message)
        {
            return;
        }
        _status = status;
        StatusChanged?.Invoke(status);
    }

    public ValueTask DisposeAsync()
    {
        _requests.Writer.TryComplete();
        return ValueTask.CompletedTask;
    }
}
