namespace Rainy75.Core;

public interface IDeviceSession : IAsyncDisposable
{
    event Action<DeviceStatus>? StatusChanged;

    // Run until cancellation or a terminal failure. DisposeAsync is called after RunAsync ends.
    Task RunAsync(CancellationToken cancellationToken);
}
