using System.Collections.ObjectModel;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Devices.Enumeration;
using BluetoothDevice = BluetoothBatteryChecker.Models.BluetoothDevice;
using WinBluetoothDevice = Windows.Devices.Bluetooth.BluetoothDevice;

namespace BluetoothBatteryChecker.Services;

public class BluetoothService
{
    // GATT Battery Service UUID
    private static readonly Guid BatteryServiceUuid = new("0000180f-0000-1000-8000-00805f9b34fb");
    // GATT Battery Level Characteristic UUID
    private static readonly Guid BatteryLevelCharacteristicUuid = new("00002a19-0000-1000-8000-00805f9b34fb");

    // Properties to request for battery information
    private static readonly string[] BatteryProperties = new[]
    {
        "System.Devices.Aep.DeviceAddress",
        "System.Devices.Aep.IsConnected",
        "System.Devices.Aep.Bluetooth.Le.IsConnectable",
        "System.Devices.Aep.ContainerId",
        "System.Devices.ContainerId",
        "System.DeviceInterface.Bluetooth.DeviceAddress",
        "System.DeviceInterface.Bluetooth.Flags",
        "System.DeviceInterface.Bluetooth.LastConnectedTime",
        "System.DeviceInterface.Bluetooth.Manufacturer",
        "System.DeviceInterface.Bluetooth.ModelNumber",
    };

    // Container ID for looking up device containers with battery info
    private const string DeviceContainerAqsFilter = "System.Devices.ContainerId:=\"{0}\"";

    public async Task<ObservableCollection<BluetoothDevice>> DiscoverDevicesAsync()
    {
        var devices = new ObservableCollection<BluetoothDevice>();
        var seenAddresses = new HashSet<string>();
        var deviceBatteryMap = new Dictionary<string, int>();

        // First, try to get battery info from HID devices
        await CollectHidBatteryInfoAsync(deviceBatteryMap);

        // Discover paired Bluetooth devices using AssociationEndpoint (like Windows Settings)
        await DiscoverPairedDevicesViaAepAsync(devices, seenAddresses);

        // Discover Classic Bluetooth devices
        await DiscoverClassicBluetoothDevicesAsync(devices, seenAddresses, deviceBatteryMap);

        // Discover BLE devices
        await DiscoverBleDevicesAsync(devices, seenAddresses, deviceBatteryMap);

        return devices;
    }

    private async Task DiscoverPairedDevicesViaAepAsync(ObservableCollection<BluetoothDevice> devices, HashSet<string> seenAddresses)
    {
        try
        {
            // Query for paired Bluetooth devices using AssociationEndpoint - this is how Windows Settings gets battery info
            var btProtocolId = "{e0cbf06c-cd8b-4647-bb8a-263b43f0f974}"; // Bluetooth Classic
            var bleProtocolId = "{bb7bb05e-5972-42b5-94fc-76eaa7084d49}"; // Bluetooth LE

            var selector = $"System.Devices.Aep.IsPaired:=System.StructuredQueryType.Boolean#True AND " +
                          $"(System.Devices.Aep.ProtocolId:=\"{btProtocolId}\" OR System.Devices.Aep.ProtocolId:=\"{bleProtocolId}\")";

            var requestedProperties = new[]
            {
                "System.Devices.Aep.DeviceAddress",
                "System.Devices.Aep.IsConnected",
                "System.Devices.Aep.Bluetooth.Le.IsConnectable",
                "System.Devices.Aep.Bluetooth.Le.Battery.Percentage",
                "System.Devices.Aep.ContainerId",
                "System.Devices.Aep.Category",
                "System.Devices.Aep.ProtocolId",
                "System.ItemNameDisplay"
            };

            var aepDevices = await DeviceInformation.FindAllAsync(selector, requestedProperties, DeviceInformationKind.AssociationEndpoint);

            foreach (var aepDevice in aepDevices)
            {
                try
                {
                    var address = "";
                    if (aepDevice.Properties.TryGetValue("System.Devices.Aep.DeviceAddress", out var addrObj) && addrObj != null)
                    {
                        address = addrObj.ToString() ?? "";
                    }

                    if (string.IsNullOrEmpty(address)) continue;

                    // Normalize address for deduplication
                    var normalizedAddress = address.Replace(":", "").Replace("-", "").ToUpperInvariant();
                    if (seenAddresses.Contains(normalizedAddress)) continue;
                    seenAddresses.Add(normalizedAddress);

                    var isConnected = false;
                    if (aepDevice.Properties.TryGetValue("System.Devices.Aep.IsConnected", out var connObj) && connObj is bool conn)
                    {
                        isConnected = conn;
                    }

                    var deviceType = "Bluetooth";
                    if (aepDevice.Properties.TryGetValue("System.Devices.Aep.ProtocolId", out var protoObj) && protoObj is Guid protoGuid)
                    {
                        deviceType = protoGuid.ToString().ToUpperInvariant().Contains("BB7BB05E") ? "BLE" : "Classic";
                    }

                    var device = new BluetoothDevice
                    {
                        Name = aepDevice.Name ?? "Unknown Device",
                        Address = FormatAddress(address),
                        DeviceType = deviceType,
                        IsConnected = isConnected,
                        DeviceId = aepDevice.Id,
                        Status = "Discovered"
                    };

                    // Check for battery percentage - this is what Windows Settings uses
                    if (aepDevice.Properties.TryGetValue("System.Devices.Aep.Bluetooth.Le.Battery.Percentage", out var batteryObj) && batteryObj != null)
                    {
                        int? batteryValue = batteryObj switch
                        {
                            byte b => b,
                            int i => i,
                            uint u => (int)u,
                            _ => null
                        };

                        if (batteryValue.HasValue && batteryValue.Value >= 0 && batteryValue.Value <= 100)
                        {
                            device.BatteryLevel = batteryValue.Value;
                            device.Status = "Battery Available";
                        }
                    }

                    devices.Add(device);
                }
                catch
                {
                    // Skip device
                }
            }
        }
        catch
        {
            // AEP discovery failed
        }
    }

    private static string FormatAddress(string address)
    {
        // Handle different address formats
        var clean = address.Replace(":", "").Replace("-", "").ToUpperInvariant();
        if (clean.Length == 12)
        {
            return $"{clean[0..2]}:{clean[2..4]}:{clean[4..6]}:{clean[6..8]}:{clean[8..10]}:{clean[10..12]}";
        }
        return address;
    }

    private async Task CollectHidBatteryInfoAsync(Dictionary<string, int> deviceBatteryMap)
    {
        try
        {
            // Query for HID devices with battery information
            // Selector for devices that might have battery info
            var selector = "System.Devices.InterfaceClassGuid:=\"{4D1E55B2-F16F-11CF-88CB-001111000030}\"";

            var requestedProperties = new[]
            {
                "System.DeviceInterface.Hid.UsagePage",
                "System.DeviceInterface.Hid.UsageId",
                "System.Devices.Parent",
                "System.ItemNameDisplay"
            };

            var hidDevices = await DeviceInformation.FindAllAsync(selector, requestedProperties);

            foreach (var hidDevice in hidDevices)
            {
                try
                {
                    // Store device name to battery mapping for later correlation
                    var name = hidDevice.Name?.ToLowerInvariant() ?? "";
                    if (!string.IsNullOrEmpty(name) && !deviceBatteryMap.ContainsKey(name))
                    {
                        // We'll try to match by name later
                    }
                }
                catch
                {
                    // Skip
                }
            }
        }
        catch
        {
            // HID enumeration failed
        }
    }

    private async Task DiscoverClassicBluetoothDevicesAsync(
        ObservableCollection<BluetoothDevice> devices,
        HashSet<string> seenAddresses,
        Dictionary<string, int> deviceBatteryMap)
    {
        try
        {
            var deviceInfos = await DeviceInformation.FindAllAsync(
                WinBluetoothDevice.GetDeviceSelector(),
                BatteryProperties);

            foreach (var deviceInfo in deviceInfos)
            {
                try
                {
                    var btDevice = await WinBluetoothDevice.FromIdAsync(deviceInfo.Id);
                    if (btDevice == null) continue;

                    var address = btDevice.BluetoothAddress.ToString("X12");
                    if (seenAddresses.Contains(address)) continue;
                    seenAddresses.Add(address);

                    var device = new BluetoothDevice
                    {
                        Name = btDevice.Name ?? "Unknown Device",
                        Address = FormatBluetoothAddress(btDevice.BluetoothAddress),
                        DeviceType = "Classic",
                        IsConnected = btDevice.ConnectionStatus == BluetoothConnectionStatus.Connected,
                        DeviceId = deviceInfo.Id,
                        Status = "Discovered"
                    };

                    // Try to get battery level from multiple sources
                    await TryGetBatteryFromAllSourcesAsync(btDevice, deviceInfo, device, deviceBatteryMap);

                    devices.Add(device);
                }
                catch (Exception)
                {
                    // Skip devices that fail to enumerate
                }
            }
        }
        catch (Exception)
        {
            // Classic Bluetooth enumeration failed
        }
    }

    private async Task DiscoverBleDevicesAsync(
        ObservableCollection<BluetoothDevice> devices,
        HashSet<string> seenAddresses,
        Dictionary<string, int> deviceBatteryMap)
    {
        try
        {
            var deviceInfos = await DeviceInformation.FindAllAsync(
                BluetoothLEDevice.GetDeviceSelector(),
                BatteryProperties);

            foreach (var deviceInfo in deviceInfos)
            {
                try
                {
                    var bleDevice = await BluetoothLEDevice.FromIdAsync(deviceInfo.Id);
                    if (bleDevice == null) continue;

                    var address = bleDevice.BluetoothAddress.ToString("X12");
                    if (seenAddresses.Contains(address)) continue;
                    seenAddresses.Add(address);

                    var device = new BluetoothDevice
                    {
                        Name = bleDevice.Name ?? "Unknown BLE Device",
                        Address = FormatBluetoothAddress(bleDevice.BluetoothAddress),
                        DeviceType = "BLE",
                        IsConnected = bleDevice.ConnectionStatus == BluetoothConnectionStatus.Connected,
                        DeviceId = deviceInfo.Id,
                        Status = "Discovered"
                    };

                    // Try to get battery level from properties first
                    TryGetBatteryFromProperties(deviceInfo, device);

                    // If no battery from properties, try GATT
                    if (!device.BatteryLevel.HasValue)
                    {
                        await TryGetBatteryFromGattAsync(bleDevice, device);
                    }

                    // Try device container
                    if (!device.BatteryLevel.HasValue)
                    {
                        await TryGetBatteryFromContainerAsync(deviceInfo, device);
                    }

                    // Check the battery map by name
                    if (!device.BatteryLevel.HasValue)
                    {
                        var nameLower = device.Name.ToLowerInvariant();
                        if (deviceBatteryMap.TryGetValue(nameLower, out var battery))
                        {
                            device.BatteryLevel = battery;
                            device.Status = "Battery Available (HID)";
                        }
                    }

                    devices.Add(device);
                }
                catch (Exception)
                {
                    // Skip devices that fail to enumerate
                }
            }
        }
        catch (Exception)
        {
            // BLE enumeration failed
        }
    }

    private async Task TryGetBatteryFromAllSourcesAsync(
        WinBluetoothDevice btDevice,
        DeviceInformation deviceInfo,
        BluetoothDevice device,
        Dictionary<string, int> deviceBatteryMap)
    {
        // Try properties first
        TryGetBatteryFromProperties(deviceInfo, device);

        if (device.BatteryLevel.HasValue) return;

        // Try device container (most reliable for paired devices)
        await TryGetBatteryFromContainerAsync(deviceInfo, device);

        if (device.BatteryLevel.HasValue) return;

        // Try to find associated PnP device with battery info
        await TryGetBatteryFromPnpDeviceAsync(btDevice, device);

        if (device.BatteryLevel.HasValue) return;

        // Check the battery map by name
        var nameLower = device.Name.ToLowerInvariant();
        if (deviceBatteryMap.TryGetValue(nameLower, out var battery))
        {
            device.BatteryLevel = battery;
            device.Status = "Battery Available (HID)";
        }
    }

    private void TryGetBatteryFromProperties(DeviceInformation deviceInfo, BluetoothDevice device)
    {
        try
        {
            var properties = deviceInfo.Properties;

            // List of property keys to check for battery percentage
            var batteryPropertyKeys = new[]
            {
                "System.Devices.Aep.Bluetooth.Le.Battery.Percentage",
                "System.Devices.Power.BatteryLifePercent",
                "System.Battery.EstimatedChargeRemaining",
            };

            foreach (var key in batteryPropertyKeys)
            {
                if (properties.TryGetValue(key, out var batteryObj) && batteryObj != null)
                {
                    int? batteryValue = batteryObj switch
                    {
                        byte b => b,
                        int i => i,
                        uint u => (int)u,
                        double d => (int)d,
                        float f => (int)f,
                        _ => null
                    };

                    if (batteryValue.HasValue && batteryValue.Value >= 0 && batteryValue.Value <= 100)
                    {
                        device.BatteryLevel = batteryValue.Value;
                        device.Status = "Battery Available";
                        return;
                    }
                }
            }
        }
        catch (Exception)
        {
            // Battery property not available
        }
    }

    private async Task TryGetBatteryFromContainerAsync(DeviceInformation deviceInfo, BluetoothDevice device)
    {
        try
        {
            // Get the container ID from the device
            Guid? containerId = null;

            if (deviceInfo.Properties.TryGetValue("System.Devices.Aep.ContainerId", out var aepContainerId) && aepContainerId is Guid aepGuid)
            {
                containerId = aepGuid;
            }
            else if (deviceInfo.Properties.TryGetValue("System.Devices.ContainerId", out var devContainerId) && devContainerId is Guid devGuid)
            {
                containerId = devGuid;
            }

            if (!containerId.HasValue || containerId.Value == Guid.Empty) return;

            // Query for the device container to get battery info
            // Use AssociationEndpoint query which is how Windows Settings gets the data
            var containerSelector = $"System.Devices.Aep.ProtocolId:=\"{{e0cbf06c-cd8b-4647-bb8a-263b43f0f974}}\" OR System.Devices.Aep.ProtocolId:=\"{{bb7bb05e-5972-42b5-94fc-76eaa7084d49}}\"";

            var containerProps = new[]
            {
                "System.Devices.Aep.ContainerId",
                "System.Devices.Aep.DeviceAddress",
                "System.Devices.Aep.Bluetooth.Le.Battery.Percentage",
                "System.ItemNameDisplay"
            };

            var aepDevices = await DeviceInformation.FindAllAsync(containerSelector, containerProps, DeviceInformationKind.AssociationEndpoint);

            foreach (var aepDevice in aepDevices)
            {
                // Check if this AEP device matches our container
                if (aepDevice.Properties.TryGetValue("System.Devices.Aep.ContainerId", out var aepContId) && aepContId is Guid aepContGuid)
                {
                    if (aepContGuid == containerId.Value)
                    {
                        // Found matching device - check for battery
                        if (aepDevice.Properties.TryGetValue("System.Devices.Aep.Bluetooth.Le.Battery.Percentage", out var battery) && battery != null)
                        {
                            int? batteryValue = battery switch
                            {
                                byte b => b,
                                int i => i,
                                uint u => (int)u,
                                _ => null
                            };

                            if (batteryValue.HasValue && batteryValue.Value >= 0 && batteryValue.Value <= 100)
                            {
                                device.BatteryLevel = batteryValue.Value;
                                device.Status = "Battery Available";
                                return;
                            }
                        }
                    }
                }
            }
        }
        catch
        {
            // Container lookup failed
        }
    }

    private async Task TryGetBatteryFromPnpDeviceAsync(WinBluetoothDevice btDevice, BluetoothDevice device)
    {
        try
        {
            // Try to find the device in the PnP tree with battery info
            // Look for Bluetooth devices with battery information
            var selector = $"System.Devices.DeviceInstanceId:~\"BTHENUM\" AND System.ItemNameDisplay:=\"{btDevice.Name}\"";

            var requestedProperties = new[]
            {
                "System.Devices.Power.BatteryLifePercent",
                "System.Battery.EstimatedChargeRemaining",
                "System.ItemNameDisplay"
            };

            try
            {
                var pnpDevices = await DeviceInformation.FindAllAsync(selector, requestedProperties);

                foreach (var pnpDevice in pnpDevices)
                {
                    if (pnpDevice.Properties.TryGetValue("System.Devices.Power.BatteryLifePercent", out var batteryObj) && batteryObj != null)
                    {
                        if (batteryObj is int batteryInt && batteryInt >= 0 && batteryInt <= 100)
                        {
                            device.BatteryLevel = batteryInt;
                            device.Status = "Battery Available (PnP)";
                            return;
                        }
                    }
                }
            }
            catch
            {
                // Selector query failed
            }

            // Alternative: Look for HID devices matching this Bluetooth device
            await TryGetBatteryFromHidAsync(btDevice.Name, device);
        }
        catch (Exception)
        {
            // PnP lookup failed
        }
    }

    private async Task TryGetBatteryFromHidAsync(string deviceName, BluetoothDevice device)
    {
        if (string.IsNullOrEmpty(deviceName)) return;

        try
        {
            // Find HID devices and look for ones with matching names
            var hidSelector = "System.Devices.InterfaceClassGuid:=\"{4D1E55B2-F16F-11CF-88CB-001111000030}\"";
            var hidDevices = await DeviceInformation.FindAllAsync(hidSelector, new[]
            {
                "System.ItemNameDisplay",
                "System.Devices.Parent"
            });

            foreach (var hidDevice in hidDevices)
            {
                if (hidDevice.Name?.Contains(deviceName, StringComparison.OrdinalIgnoreCase) == true ||
                    deviceName.Contains(hidDevice.Name ?? "", StringComparison.OrdinalIgnoreCase))
                {
                    // Found a potential match - the battery info might be on the parent device
                    if (hidDevice.Properties.TryGetValue("System.Devices.Parent", out var parentId) && parentId is string parentIdStr)
                    {
                        try
                        {
                            var parentDevice = await DeviceInformation.CreateFromIdAsync(parentIdStr, new[]
                            {
                                "System.Devices.Power.BatteryLifePercent",
                                "System.Battery.EstimatedChargeRemaining"
                            });

                            if (parentDevice?.Properties.TryGetValue("System.Devices.Power.BatteryLifePercent", out var battery) == true && battery != null)
                            {
                                if (battery is int b && b >= 0 && b <= 100)
                                {
                                    device.BatteryLevel = b;
                                    device.Status = "Battery Available (HID)";
                                    return;
                                }
                            }
                        }
                        catch
                        {
                            // Parent lookup failed
                        }
                    }
                }
            }

            // Try Battery device class - Windows exposes peripheral batteries here
            await TryGetBatteryFromBatteryDeviceClassAsync(deviceName, device);
        }
        catch
        {
            // HID lookup failed
        }
    }

    private async Task TryGetBatteryFromBatteryDeviceClassAsync(string deviceName, BluetoothDevice device)
    {
        try
        {
            // Query battery devices - Windows exposes Bluetooth peripheral batteries here
            // Battery device interface GUID
            var batterySelector = "System.Devices.InterfaceClassGuid:=\"{72631E54-78A4-11D0-BCF7-00AA00B7B32A}\"";

            var batteryDevices = await DeviceInformation.FindAllAsync(batterySelector, new[]
            {
                "System.ItemNameDisplay",
                "System.Devices.Parent",
                "System.Devices.DeviceInstanceId"
            });

            foreach (var batteryDevice in batteryDevices)
            {
                // Check if this battery device is related to our Bluetooth device
                var batteryName = batteryDevice.Name ?? "";
                var instanceId = batteryDevice.Properties.TryGetValue("System.Devices.DeviceInstanceId", out var instId)
                    ? instId?.ToString() ?? ""
                    : "";

                // Match by name or by instance ID containing Bluetooth address
                if (batteryName.Contains(deviceName, StringComparison.OrdinalIgnoreCase) ||
                    deviceName.Contains(batteryName, StringComparison.OrdinalIgnoreCase) ||
                    instanceId.Contains("BTHENUM", StringComparison.OrdinalIgnoreCase))
                {
                    // Try to get the parent device which might have the battery percentage
                    if (batteryDevice.Properties.TryGetValue("System.Devices.Parent", out var parentId) && parentId is string parentIdStr)
                    {
                        try
                        {
                            var parentDevice = await DeviceInformation.CreateFromIdAsync(parentIdStr, new[]
                            {
                                "System.Devices.Power.BatteryLifePercent",
                                "System.ItemNameDisplay"
                            });

                            if (parentDevice != null &&
                                (parentDevice.Name?.Contains(deviceName, StringComparison.OrdinalIgnoreCase) == true ||
                                 deviceName.Contains(parentDevice.Name ?? "", StringComparison.OrdinalIgnoreCase)))
                            {
                                if (parentDevice.Properties.TryGetValue("System.Devices.Power.BatteryLifePercent", out var battery) && battery != null)
                                {
                                    if (battery is int b && b >= 0 && b <= 100)
                                    {
                                        device.BatteryLevel = b;
                                        device.Status = "Battery Available";
                                        return;
                                    }
                                }
                            }
                        }
                        catch
                        {
                            // Parent lookup failed
                        }
                    }
                }
            }
        }
        catch
        {
            // Battery device class lookup failed
        }
    }

    private async Task TryGetBatteryFromGattAsync(BluetoothLEDevice bleDevice, BluetoothDevice device)
    {
        try
        {
            var gattServicesResult = await bleDevice.GetGattServicesForUuidAsync(BatteryServiceUuid);

            if (gattServicesResult.Status == GattCommunicationStatus.Success && gattServicesResult.Services.Count > 0)
            {
                var batteryService = gattServicesResult.Services[0];
                var characteristicsResult = await batteryService.GetCharacteristicsForUuidAsync(BatteryLevelCharacteristicUuid);

                if (characteristicsResult.Status == GattCommunicationStatus.Success && characteristicsResult.Characteristics.Count > 0)
                {
                    var batteryCharacteristic = characteristicsResult.Characteristics[0];
                    var readResult = await batteryCharacteristic.ReadValueAsync();

                    if (readResult.Status == GattCommunicationStatus.Success)
                    {
                        var reader = Windows.Storage.Streams.DataReader.FromBuffer(readResult.Value);
                        var batteryLevel = reader.ReadByte();
                        device.BatteryLevel = batteryLevel;
                        device.Status = "Battery Available (GATT)";
                    }
                }

                // Dispose GATT services
                foreach (var service in gattServicesResult.Services)
                {
                    service.Dispose();
                }
            }
        }
        catch (Exception)
        {
            device.Status = "Battery Unavailable";
        }
    }

    public async Task RefreshBatteryLevelAsync(BluetoothDevice device)
    {
        if (device.DeviceType == "BLE")
        {
            try
            {
                var bleDevice = await BluetoothLEDevice.FromIdAsync(device.DeviceId);
                if (bleDevice != null)
                {
                    await TryGetBatteryFromGattAsync(bleDevice, device);
                }
            }
            catch (Exception)
            {
                device.Status = "Refresh Failed";
            }
        }
        else
        {
            try
            {
                var btDevice = await WinBluetoothDevice.FromIdAsync(device.DeviceId);
                var deviceInfo = await DeviceInformation.CreateFromIdAsync(device.DeviceId, BatteryProperties);
                if (btDevice != null && deviceInfo != null)
                {
                    await TryGetBatteryFromAllSourcesAsync(btDevice, deviceInfo, device, new Dictionary<string, int>());
                }
            }
            catch (Exception)
            {
                device.Status = "Refresh Failed";
            }
        }
    }

    private static string FormatBluetoothAddress(ulong address)
    {
        var bytes = BitConverter.GetBytes(address);
        return $"{bytes[5]:X2}:{bytes[4]:X2}:{bytes[3]:X2}:{bytes[2]:X2}:{bytes[1]:X2}:{bytes[0]:X2}";
    }
}
