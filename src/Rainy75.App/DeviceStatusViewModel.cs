using System.ComponentModel;
using Rainy75.Core;

namespace Rainy75.App;

internal sealed class DeviceStatusViewModel : INotifyPropertyChanged
{
    private DeviceState _state = DeviceState.Disabled;

    public event PropertyChangedEventHandler? PropertyChanged;

    public string StatusText => _state switch
    {
        DeviceState.Disabled => "正在搜索 Rainy75",
        DeviceState.Disconnected => "设备未连接",
        DeviceState.Connected => "设备已连接",
        DeviceState.Faulted => "设备通信发生错误",
        DeviceState.Stopped => "设备会话已停止",
        _ => "设备状态未知"
    };

    public void Update(DeviceState state)
    {
        if (_state == state)
        {
            return;
        }

        _state = state;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(StatusText)));
    }
}
