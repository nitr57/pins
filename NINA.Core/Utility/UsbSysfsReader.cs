#region "copyright"

/*
    Copyright © 2026 Nico Trost <nico.trost57@gmail.com> and the PI.N.S. contributors

    This file is part of PI 'N' Stars.

    This Source Code Form is subject to the terms of the Mozilla Public
    License, v. 2.0. If a copy of the MPL was not distributed with this
    file, You can obtain one at http://mozilla.org/MPL/2.0/.
*/

#endregion "copyright"

using System;
using System.Collections.Generic;
using System.IO;

namespace NINA.Core.Utility {

    /// <summary>
    /// One USB device as Linux describes it in sysfs. The ids are four lower case hex digits; texts the device doesn't
    /// have are empty.
    /// </summary>
    /// <param name="BusId">The port path, e.g. "1-1.2".</param>
    public sealed record UsbSysfsDevice(string BusId, string VendorId, string ProductId, string Manufacturer, string Product, string Serial);

    /// <summary>
    /// Reads the USB devices plugged in from sysfs, without the root hubs. Used by the USB device watcher and the INDI
    /// driver catalogue.
    /// </summary>
    public static class UsbSysfsReader {
        public const string DefaultPath = "/sys/bus/usb/devices";

        /// <returns>The devices, or null when <paramref name="path"/> does not exist (not Linux, or no USB).</returns>
        public static IReadOnlyList<UsbSysfsDevice> Read(string path = DefaultPath) {
            if (!Directory.Exists(path)) {
                return null;
            }

            var devices = new List<UsbSysfsDevice>();

            foreach (string dir in Directory.GetDirectories(path)) {
                string busId = Path.GetFileName(dir);

                // "1-1.2" is a device, "usb1" a root hub and "1-1.2:1.0" an interface of a device
                if (!busId.Contains('-') || busId.Contains(':')) {
                    continue;
                }

                string vendorId = ReadText(dir, "idVendor");
                string productId = ReadText(dir, "idProduct");

                if (vendorId.Length == 0 || productId.Length == 0) {
                    continue;
                }

                devices.Add(new UsbSysfsDevice(
                    busId,
                    vendorId.ToLowerInvariant(),
                    productId.ToLowerInvariant(),
                    ReadText(dir, "manufacturer"),
                    ReadText(dir, "product"),
                    ReadText(dir, "serial")));
            }

            return devices;
        }

        private static string ReadText(string dir, string name) {
            try {
                string file = Path.Combine(dir, name);

                return File.Exists(file) ? File.ReadAllText(file).Trim() : string.Empty;
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                // unplugged meanwhile
                return string.Empty;
            }
        }
    }
}
