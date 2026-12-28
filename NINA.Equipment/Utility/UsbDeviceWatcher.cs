using NINA.Core.Utility;
using NINA.Equipment.Interfaces;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace NINA.Equipment.Utility {
    public class UsbDeviceWatcher : IUsbDeviceWatcher {
        private Dictionary<string, UsbDeviceInfo> _currentDevices;
        private CancellationTokenSource _cancellationTokenSource;
        private Task _monitoringTask;
        private const int POLL_INTERVAL_MS = 1000; // Check for device changes every second

        public event EventHandler<UsbDeviceEventArgs> DeviceInserted;
        public event EventHandler<UsbDeviceEventArgs> DeviceRemoved;

        public UsbDeviceWatcher() {
        }

        public void Start() {
            try {
                _currentDevices = GetUsbDevices();
                _cancellationTokenSource = new CancellationTokenSource();
                
                // Start monitoring task
                _monitoringTask = Task.Run(() => MonitorDeviceChanges(_cancellationTokenSource.Token));
                
                Logger.Info("USB Device Watcher started");
            } catch (Exception ex) {
                Logger.Error("An error occurred while starting USB Device Watcher", ex);
            }
        }

        public void Stop() {
            try {
                _cancellationTokenSource?.Cancel();
                _monitoringTask?.Wait(TimeSpan.FromSeconds(2));
                _cancellationTokenSource?.Dispose();
                Logger.Info("USB Device Watcher stopped");
            } catch (Exception ex) {
                Logger.Error("An error occurred while stopping USB Device Watcher", ex);
            }
        }

        private async Task MonitorDeviceChanges(CancellationToken cancellationToken) {
            while (!cancellationToken.IsCancellationRequested) {
                try {
                    await Task.Delay(POLL_INTERVAL_MS, cancellationToken);
                    
                    var newDevices = GetUsbDevices();
                    
                    // Check for inserted devices
                    foreach (var device in newDevices.Values) {
                        if (!_currentDevices.ContainsKey(device.DeviceId)) {
                            Logger.Info($"USB device inserted: {device.Name}");
                            DeviceInserted?.Invoke(this, new UsbDeviceEventArgs(device));
                        }
                    }
                    
                    // Check for removed devices
                    foreach (var device in _currentDevices.Values) {
                        if (!newDevices.ContainsKey(device.DeviceId)) {
                            Logger.Info($"USB device removed: {device.Name}");
                            DeviceRemoved?.Invoke(this, new UsbDeviceEventArgs(device));
                        }
                    }
                    
                    _currentDevices = newDevices;
                } catch (TaskCanceledException) {
                    // Expected when stopping
                    break;
                } catch (Exception ex) {
                    Logger.Error("Error monitoring USB devices", ex);
                }
            }
        }

        private Dictionary<string, UsbDeviceInfo> GetUsbDevices() {
            var devices = new Dictionary<string, UsbDeviceInfo>();
            try {
                var usbDevices = UsbSysfsReader.Read();

                if (usbDevices == null) {
                    Logger.Warning($"USB devices path not found: {UsbSysfsReader.DefaultPath}");
                    return devices;
                }

                foreach (var device in usbDevices) {
                    // Create a unique device ID similar to Windows format
                    var pnpDeviceId = $"USB\\VID_{device.VendorId}&PID_{device.ProductId}";
                    if (!string.IsNullOrEmpty(device.Serial)) {
                        pnpDeviceId += $"\\{device.Serial}";
                    }

                    var name = !string.IsNullOrEmpty(device.Product) ? device.Product : $"USB Device {device.VendorId}:{device.ProductId}";

                    devices[device.BusId] = new UsbDeviceInfo(
                        device.BusId,
                        pnpDeviceId,
                        name,
                        name,
                        device.Manufacturer,
                        "N/A", // service not applicable on Linux
                        "OK" // if the device exists in sysfs, it's working
                    );
                }
            } catch (Exception ex) {
                Logger.Error("An error occurred while retrieving USB device information", ex);
            }
            return devices;
        }

        public void Dispose() {
            Stop();
        }
    }
}
