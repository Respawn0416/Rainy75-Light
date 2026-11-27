namespace Rainy75.Core;

public enum DeviceState
{
    Disabled,
    Disconnected,
    Connected,
    Faulted,
    Stopped
}

public sealed record DeviceStatus(DeviceState State, Exception? Error = null);
