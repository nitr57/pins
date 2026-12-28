#region "copyright"

/*
    Copyright © 2026 Nico Trost <nico.trost57@gmail.com> and the PI.N.S. contributors

    This file is part of PI 'N' Stars.

    This Source Code Form is subject to the terms of the Mozilla Public
    License, v. 2.0. If a copy of the MPL was not distributed with this
    file, You can obtain one at http://mozilla.org/MPL/2.0/.
*/

#endregion "copyright"

using NINA.INDI.Enums;
using System;
using System.Collections.Generic;

namespace NINA.INDI.Catalogue {

    /// <summary>
    /// The device types a driver is offered for. The names are those of the Touch-N-Stars endpoints /api/indi/{type}.
    /// </summary>
    public static class IndiDeviceTypes {
        public const string Camera = "camera";
        public const string Dome = "dome";
        public const string FilterWheel = "filterwheel";
        public const string FlatPanel = "flatpanel";
        public const string Focuser = "focuser";
        public const string Rotator = "rotator";
        public const string SafetyMonitor = "safetymonitor";
        public const string Switches = "switches";
        public const string Telescope = "telescope";
        public const string Weather = "weather";

        public static IReadOnlyList<string> All { get; } = [
            Camera, Dome, FilterWheel, FlatPanel, Focuser, Rotator, SafetyMonitor, Switches, Telescope, Weather
        ];

        /// <summary>
        /// The type of a devGroup of INDI's driver files, or null when the group mixes types ("Auxiliary" holds flat
        /// panels, dew controllers, safety monitors, joysticks, ...) or has no counterpart in NINA.
        /// </summary>
        public static string FromGroup(string group) {
            return group?.Trim().ToLowerInvariant() switch {
                "ccds" => Camera,
                "domes" => Dome,
                "filter wheels" => FilterWheel,
                "focusers" => Focuser,
                "power" => Switches,
                "rotators" => Rotator,
                "telescopes" => Telescope,
                "weather" => Weather,
                _ => null
            };
        }

        /// <summary>
        /// The types of a DRIVER_INTERFACE bit mask, matching the interfaces INDIInteraction asks for. A safety monitor
        /// reports WEATHER like a weather station, so the mask never yields <see cref="SafetyMonitor"/>. A flat panel that
        /// also reports AUX is no switch to the user.
        /// </summary>
        public static IReadOnlyList<string> FromInterface(DeviceInterface mask) {
            var types = new List<string>();

            void Add(DeviceInterface bits, string type) {
                if ((mask & bits) != 0) {
                    types.Add(type);
                }
            }

            Add(DeviceInterface.CCD_INTERFACE, Camera);
            Add(DeviceInterface.DOME_INTERFACE, Dome);
            Add(DeviceInterface.FILTER_INTERFACE, FilterWheel);
            Add(DeviceInterface.LIGHTBOX_INTERFACE | DeviceInterface.DUSTCAP_INTERFACE, FlatPanel);
            Add(DeviceInterface.FOCUSER_INTERFACE, Focuser);
            Add(DeviceInterface.ROTATOR_INTERFACE, Rotator);
            Add(DeviceInterface.TELESCOPE_INTERFACE, Telescope);
            Add(DeviceInterface.WEATHER_INTERFACE, Weather);

            if (!types.Contains(FlatPanel)) {
                Add(DeviceInterface.AUX_INTERFACE, Switches);
            }

            return types;
        }
    }
}
