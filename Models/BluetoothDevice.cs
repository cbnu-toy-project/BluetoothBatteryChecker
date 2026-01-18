using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace BluetoothBatteryChecker.Models;

public class BluetoothDevice : INotifyPropertyChanged
{
    private string _name = string.Empty;
    private string _address = string.Empty;
    private int? _batteryLevel;
    private bool _isConnected;
    private string _deviceType = "Unknown";
    private string _status = "Unknown";

    public string Name
    {
        get => _name;
        set => SetProperty(ref _name, value);
    }

    public string Address
    {
        get => _address;
        set => SetProperty(ref _address, value);
    }

    public int? BatteryLevel
    {
        get => _batteryLevel;
        set => SetProperty(ref _batteryLevel, value);
    }

    public bool IsConnected
    {
        get => _isConnected;
        set
        {
            if (SetProperty(ref _isConnected, value))
            {
                OnPropertyChanged(nameof(ConnectionStatus));
            }
        }
    }

    public string DeviceType
    {
        get => _deviceType;
        set => SetProperty(ref _deviceType, value);
    }

    public string Status
    {
        get => _status;
        set => SetProperty(ref _status, value);
    }

    public string ConnectionStatus => IsConnected ? "Connected" : "Paired";

    public string BatteryDisplay => BatteryLevel.HasValue ? $"{BatteryLevel}%" : "N/A";

    public string DeviceId { get; set; } = string.Empty;

    public event PropertyChangedEventHandler? PropertyChanged;

    protected virtual void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    protected bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
            return false;

        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }
}
