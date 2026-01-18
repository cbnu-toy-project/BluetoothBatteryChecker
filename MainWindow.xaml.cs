using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Threading;
using BluetoothBatteryChecker.Models;
using BluetoothBatteryChecker.Services;

namespace BluetoothBatteryChecker;

public partial class MainWindow : Window
{
    private readonly BluetoothService _bluetoothService;
    private readonly DispatcherTimer _autoRefreshTimer;
    private ObservableCollection<BluetoothDevice> _devices;

    public MainWindow()
    {
        InitializeComponent();

        _bluetoothService = new BluetoothService();
        _devices = new ObservableCollection<BluetoothDevice>();

        _autoRefreshTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(30)
        };
        _autoRefreshTimer.Tick += AutoRefreshTimer_Tick;

        DeviceListView.ItemsSource = _devices;

        Loaded += MainWindow_Loaded;
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        await RefreshDevicesAsync();
    }

    private async void RefreshButton_Click(object sender, RoutedEventArgs e)
    {
        await RefreshDevicesAsync();
    }

    private async Task RefreshDevicesAsync()
    {
        RefreshButton.IsEnabled = false;
        StatusText.Text = "Scanning for Bluetooth devices...";

        try
        {
            var devices = await _bluetoothService.DiscoverDevicesAsync();

            _devices.Clear();
            foreach (var device in devices)
            {
                _devices.Add(device);
            }

            UpdateDeviceCount();
            StatusText.Text = "Scan complete";
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Error: {ex.Message}";
        }
        finally
        {
            RefreshButton.IsEnabled = true;
        }
    }

    private void UpdateDeviceCount()
    {
        var total = _devices.Count;
        var withBattery = _devices.Count(d => d.BatteryLevel.HasValue);
        DeviceCountText.Text = $"Found {total} device(s), {withBattery} with battery info";
    }

    private async void AutoRefreshTimer_Tick(object? sender, EventArgs e)
    {
        await RefreshDevicesAsync();
    }

    private void AutoRefreshCheckBox_Checked(object sender, RoutedEventArgs e)
    {
        _autoRefreshTimer.Start();
        StatusText.Text = "Auto-refresh enabled";
    }

    private void AutoRefreshCheckBox_Unchecked(object sender, RoutedEventArgs e)
    {
        _autoRefreshTimer.Stop();
        StatusText.Text = "Auto-refresh disabled";
    }
}
