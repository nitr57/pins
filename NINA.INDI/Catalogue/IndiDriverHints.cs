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
using System.Linq;

namespace NINA.INDI.Catalogue {

    /// <summary>
    /// What INDI does not tell before a driver has run. Only hints: a driver without an entry is still listed and can be
    /// chosen, and its types are learned from DRIVER_INTERFACE on its first start.
    /// </summary>
    internal static class IndiDriverHints {

        // Drivers per type that the devGroup files elsewhere: under "Auxiliary", under the other type of a device with
        // two, or nowhere since the program has no driver file entry.
        private static readonly Dictionary<string, string[]> DriversByType = new() {
            [IndiDeviceTypes.Camera] = [
                "indi_asi_single_ccd", "indi_mi_ccd"
            ],
            [IndiDeviceTypes.FilterWheel] = [
                "indi_mi_sfw"
            ],
            [IndiDeviceTypes.FlatPanel] = [
                "indi_deepskydad_fp", "indi_Excalibur", "indi_flipflat", "indi_gemini_flatpanel", "indi_giotto",
                "indi_pegasus_flatmaster", "indi_pegasus_flatmaster_neo", "indi_pegasus_flatmaster_wifi",
                "indi_simulator_dustcover", "indi_simulator_lightpanel", "indi_snapcap", "indi_wanderer_cover",
                "indi_wanderercover_v4_ec", "indi_wanderercover_v4_pro_ec"
            ],
            [IndiDeviceTypes.Focuser] = [
                "indi_alluna_tcs2", "indi_astrolink4mini2", "indi_celestron_gps", "indi_dreamfocuser_focus",
                "indi_gemini_focus", "indi_iafscaa_focus", "indi_ioptronHC8406", "indi_lx200_16", "indi_lx200_OnStep",
                "indi_lx200_OpenAstroTech", "indi_lx200_proxisky", "indi_lx200autostar", "indi_lx200classic",
                "indi_lx200generic", "indi_lx200gotonova", "indi_lx200gps", "indi_myfocuserpro2_focus",
                "indi_nightcrawler_focus", "indi_pegasus_ppba", "indi_pegasus_upb", "indi_pegasus_upb3"
            ],
            [IndiDeviceTypes.Rotator] = [
                "indi_deepskydad_fr1", "indi_esattoarco_focus", "indi_integra_focus", "indi_lx200_OnStep",
                "indi_lx200_proxisky", "indi_nightcrawler_focus"
            ],
            [IndiDeviceTypes.SafetyMonitor] = [
                "indi_safetymonitor", "indi_ups_safety", "indi_weather_safety_alpaca", "indi_weather_safety_proxy"
            ],
            [IndiDeviceTypes.Switches] = [
                "indi_asi_power", "indi_astrolink4", "indi_astrolink4mini2", "indi_dragon_light", "indi_dragonfly",
                "indi_duino", "indi_duino_powerbox", "indi_gpio", "indi_ipx800v4", "indi_mydcp4esp32",
                "indi_myDewControllerPro", "indi_planewave_deltat", "indi_rpi_gpio", "indi_simulator_io",
                "indi_startech_hub", "indi_usbdewpoint", "indi_watchdog", "indi_wavesharemodbus_relay"
            ],
            [IndiDeviceTypes.Telescope] = [
                "indi_alluna_tcs2", "indi_lx200generic"
            ],
            [IndiDeviceTypes.Weather] = [
                "indi_celestron_dewpower", "indi_lx200_OnStep", "indi_lx200_proxisky", "indi_myDewControllerPro",
                "indi_pegasus_flatmaster_neo", "indi_pegasus_ppb", "indi_pegasus_ppba", "indi_pegasus_spb",
                "indi_pegasus_upb", "indi_pegasus_upb3", "indi_planewave_deltat", "indi_safetymonitor",
                "indi_terrans_powerboxpro_v2", "indi_ups_safety", "indi_usbdewpoint", "indi_wandererbox_plus_v3",
                "indi_wandererbox_pro_v3"
            ]
        };

        private static readonly ILookup<string, string> TypesByDriver = DriversByType
            .SelectMany(pair => pair.Value, (pair, driver) => (Driver: driver, Type: pair.Key))
            .ToLookup(hint => hint.Driver, hint => hint.Type, StringComparer.Ordinal);

        // Vendor ids that belong to one astronomy maker, and the drivers for its devices. Deliberately missing: USB
        // serial converters (FTDI 0403, CH340 1a86, CP210x 10c4, Prolific 067b), which say nothing about the device behind
        // them, and the shared Cypress/Anchor ids 04b4 and 0547 many camera makers use.
        private static readonly Dictionary<string, string[]> DriversByUsbVendor = new() {
            ["03c3"] = ["indi_asi_ccd", "indi_asi_focuser", "indi_asi_rotator", "indi_asi_st4", "indi_asi_wheel"],
            ["04a9"] = ["indi_canon_ccd", "indi_gphoto_ccd"],
            ["04b0"] = ["indi_nikon_ccd", "indi_gphoto_ccd"],
            ["0d97"] = ["indi_sbig_ccd"],
            ["0f18"] = ["indi_fli_ccd", "indi_fli_focus", "indi_fli_wheel"],
            ["1278"] = ["indi_sx_ccd", "indi_sx_wheel", "indi_sx_ao"],
            ["1347"] = ["indi_mi_ccd_usb", "indi_mi_sfw_usb"],
            ["1618"] = ["indi_qhy_ccd", "indi_qhy_focuser"],
            ["20e7"] = ["indi_atik_ccd", "indi_atik_wheel"],
            ["a0a0"] = ["indi_playerone_ccd", "indi_playerone_single_ccd", "indi_playerone_wheel"],
            ["f266"] = ["indi_svbony_ccd"]
        };

        public static IEnumerable<string> TypesOf(string driver) {
            return TypesByDriver[driver];
        }

        public static IReadOnlyList<string> DriversForUsbVendor(string vendorId) {
            return DriversByUsbVendor.TryGetValue(vendorId, out string[] drivers) ? drivers : [];
        }
    }
}
