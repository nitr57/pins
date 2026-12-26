#region "copyright"

/*
    Copyright © 2025-2026 Nico Trost <nico.trost57@gmail.com> and the PI.N.S. contributors

    This file is part of PI 'N' Stars.

    This Source Code Form is subject to the terms of the Mozilla Public
    License, v. 2.0. If a copy of the MPL was not distributed with this
    file, You can obtain one at http://mozilla.org/MPL/2.0/.
*/

#endregion "copyright"

using NINA.Core.Utility;
using NINA.Core.Utility.Notification;
using NINA.INDI.Enums;
using NINA.INDI.Interfaces;
using NINA.INDI.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace NINA.INDI.Devices {

    public class INDIDome : INDIDevice, IINDIDome {

        public INDIDome(INDIDeviceInfo device) : base(device) {
        }

        /// <summary>
        /// Wait for the azimuth position property to arrive before completing Connect().
        /// </summary>
        protected override string[] GetRequiredConnectionProperties() {
            return ["ABS_DOME_POSITION"];
        }

        public override void OnTextPropertyUpdated(INDITextProperty p) {
            base.OnTextPropertyUpdated(p);
        }

        // OpenShutter/CloseShutter wait on _shutterState, which only a DOME_SHUTTER update advances
        protected override void OnConnectionLost() {
            _shutterState = ShutterState.ShutterNone;
        }

        public override void OnNumberPropertyUpdated(INDINumberProperty p) {
            base.OnNumberPropertyUpdated(p);
        }

        public override void OnSwitchPropertyUpdated(INDISwitchProperty p) {
            // Device-local state must be updated BEFORE base resolves pending async acks:
            // TCS continuations run asynchronously, so a waiter (OpenShutter/CloseShutter)
            // can resume the moment base calls TrySetResult — updating _shutterState after
            // base would let it observe the pre-update state and skip its wait loop.
            if (p.Name == "DOME_SHUTTER") {
                UpdateShutterState(p);
            }

            base.OnSwitchPropertyUpdated(p);
        }

        public override void OnBlobPropertyUpdated(INDIBlobProperty p) {
            base.OnBlobPropertyUpdated(p);
        }

        // ── Capabilities ──────────────────────────────────────────────────────────

        public bool CanSetShutter => GetSwitchProperty("DOME_SHUTTER") != null;
        public bool CanSetAzimuth => GetNumberProperty("ABS_DOME_POSITION") != null;
        // Keyed on DOME_PARK_OPTION (what SetPark actually writes), not DOME_PARK — a driver
        // exposing only the latter would advertise a set-park capability that is a silent no-op.
        public bool CanSetPark => GetSwitchProperty("DOME_PARK_OPTION") != null;
        public bool CanSyncAzimuth => GetNumberProperty("DOME_SYNC") != null;
        public bool CanPark => GetSwitchProperty("DOME_PARK") != null;
        public bool CanFindHome {
            get {
                var sw = GetSwitchProperty("FIND_HOME") ?? GetSwitchProperty("HOME_PARK");
                return sw != null;
            }
        }
        public bool DriverCanFollow => GetSwitchProperty("DOME_AUTOSYNC") != null;

        // ── State ─────────────────────────────────────────────────────────────────

        private ShutterState _shutterState = ShutterState.ShutterNone;

        public ShutterState ShutterStatus => _shutterState;

        private void UpdateShutterState(INDISwitchProperty p) {
            if (p.State == PropertyState.Busy) {
                var openSwitch = p.Switches.FirstOrDefault(s => s.Name == "SHUTTER_OPEN");
                _shutterState = (openSwitch?.Value == true) ? ShutterState.ShutterOpening : ShutterState.ShutterClosing;
            } else if (p.State == PropertyState.Ok) {
                var openSwitch = p.Switches.FirstOrDefault(s => s.Name == "SHUTTER_OPEN");
                _shutterState = (openSwitch?.Value == true) ? ShutterState.ShutterOpen : ShutterState.ShutterClosed;
            } else if (p.State == PropertyState.Alert) {
                _shutterState = ShutterState.ShutterError;
            } else if (p.State == PropertyState.Idle
                       && (_shutterState == ShutterState.ShutterOpening || _shutterState == ShutterState.ShutterClosing)) {
                // libindi reports Idle when the shutter's state is unknown; a move ending there didn't arrive, and
                // the dome info would read "opening" or "closing" from then on
                _shutterState = ShutterState.ShutterError;
            }
        }

        public double Azimuth => GetNumberPropertyValue("ABS_DOME_POSITION", "DOME_ABSOLUTE_POSITION") ?? double.NaN;

        // PARK=On alone is the TARGET, not the position: drivers publish it with state=Busy
        // while the park motion is still running (see INDITelescope.AtPark).
        public bool AtPark =>
            (GetSwitchPropertyValue("DOME_PARK", "PARK") ?? false)
            && GetProperty("DOME_PARK")?.State != PropertyState.Busy;

        public bool AtHome {
            get {
                // Some drivers expose AT_HOME, others HOME_PARK
                var val = GetSwitchPropertyValue("AT_HOME", "AT_HOME")
                       ?? GetSwitchPropertyValue("HOME_PARK", "AT_HOME");
                return val ?? false;
            }
        }

        public bool Slewing {
            get {
                var absProp = GetNumberProperty("ABS_DOME_POSITION");
                if (absProp?.State == PropertyState.Busy) return true;
                var motionProp = GetSwitchProperty("DOME_MOTION");
                return motionProp?.State == PropertyState.Busy;
            }
        }

        public bool DriverFollowing {
            get => GetSwitchPropertyValue("DOME_AUTOSYNC", "DOME_AUTOSYNC_ENABLE") ?? false;
            set {
                try {
                    if (value) {
                        SetSwitchValue("DOME_AUTOSYNC", "DOME_AUTOSYNC_ENABLE", true);
                    } else {
                        SetSwitchValue("DOME_AUTOSYNC", "DOME_AUTOSYNC_DISABLE", true);
                    }
                } catch (ArgumentException ex) {
                    Logger.Warning($"INDIDome: Cannot set DriverFollowing — {ex.Message}");
                }
            }
        }

        // ── Operations ────────────────────────────────────────────────────────────

        // Ceiling for the motion poll loops below (azimuth slew, shutter, park). All of
        // them are cleared only by driver updates, so a driver that stops replying
        // mid-motion would otherwise leave the caller polling forever with only its own
        // cancellation token as a way out.
        private static readonly TimeSpan MoveTimeout = TimeSpan.FromMinutes(5);

        // internal so tests can shorten it
        internal TimeSpan MoveCompletionTimeout { get; set; } = MoveTimeout;

        // How long a command may go without the driver's answer; internal so tests can shorten it
        internal TimeSpan CommandAckTimeout { get; set; } = TimeSpan.FromSeconds(10);

        public async Task SlewToAzimuth(double azimuth, CancellationToken ct) {
            if (!Connected || !CanSetAzimuth) return;
            var preSendTimestamp = GetProperty("ABS_DOME_POSITION")?.Timestamp;
            var acknowledged = await SetNumberValuesAsync("ABS_DOME_POSITION", CommandAckTimeout,
                ("DOME_ABSOLUTE_POSITION", azimuth));
            ThrowIfUnanswered("slew", "ABS_DOME_POSITION", acknowledged, preSendTimestamp);
            await WaitForMotionEndAsync("slew", "ABS_DOME_POSITION", _ => Slewing, ct);

            ThrowIfServerConnectionLost("Dome slew");
        }

        public async Task OpenShutter(CancellationToken ct) {
            if (!Connected || !CanSetShutter) return;
            var preSendTimestamp = GetProperty("DOME_SHUTTER")?.Timestamp;
            var acknowledged = await SetSwitchValueAsync("DOME_SHUTTER", "SHUTTER_OPEN", true, CommandAckTimeout);
            ThrowIfUnanswered("opening of the shutter", "DOME_SHUTTER", acknowledged, preSendTimestamp);

            // Gate on the property's own Busy state as well as the derived _shutterState:
            // if the ack timed out (a driver that flips to Busy late), _shutterState may
            // never have been set to Opening and the derived state alone would return while
            // the shutter is still moving (mirrors Park's state-based gating).
            await WaitForMotionEndAsync("opening of the shutter", "DOME_SHUTTER",
                p => _shutterState == ShutterState.ShutterOpening || p?.State == PropertyState.Busy, ct);

            ThrowIfServerConnectionLost("Opening the dome shutter");
        }

        public async Task CloseShutter(CancellationToken ct) {
            if (!Connected || !CanSetShutter) return;
            var preSendTimestamp = GetProperty("DOME_SHUTTER")?.Timestamp;
            var acknowledged = await SetSwitchValueAsync("DOME_SHUTTER", "SHUTTER_CLOSE", true, CommandAckTimeout);
            ThrowIfUnanswered("closing of the shutter", "DOME_SHUTTER", acknowledged, preSendTimestamp);

            // See OpenShutter for why this also watches the property's own Busy state.
            await WaitForMotionEndAsync("closing of the shutter", "DOME_SHUTTER",
                p => _shutterState == ShutterState.ShutterClosing || p?.State == PropertyState.Busy, ct);

            ThrowIfServerConnectionLost("Closing the dome shutter");

            // The motion also ends when the shutter was stopped on its way or is still open. Shown here as well: the
            // closing on unsafe conditions has nobody who sees the exception
            if (_shutterState != ShutterState.ShutterClosed) {
                var message = $"The dome shutter was ordered to close, but is not closed ({_shutterState})";
                Logger.Error($"INDIDome: {message}");
                Notification.ShowError(message);
                throw new InvalidOperationException(message);
            }
        }

        public async Task Park(CancellationToken ct) {
            if (!Connected || !CanPark) return;
            var preSendTimestamp = GetProperty("DOME_PARK")?.Timestamp;
            var acknowledged = await SetSwitchValueAsync("DOME_PARK", "PARK", true, CommandAckTimeout);
            ThrowIfUnanswered("park", "DOME_PARK", acknowledged, preSendTimestamp);

            // Wait for the park motion itself to finish, not just for the PARK switch value
            // to read true — libindi sets DOME_PARK's PARK switch ON with state=Busy as soon
            // as parking starts, so gating on the switch VALUE alone (AtPark) can return while
            // the dome is still moving. Mirrors INDITelescope.ParkAsync's state-based gating.
            await WaitForMotionEndAsync("park", "DOME_PARK", p => Slewing || p?.State == PropertyState.Busy, ct);

            ThrowIfServerConnectionLost("Dome park");
        }

        /// <summary>
        /// The command's Set...Async is false when the driver rejected it (a fresh Alert, which WaitForMotionEndAsync
        /// reports) or didn't answer within <see cref="CommandAckTimeout"/>. Without an answer the property still holds
        /// its state from before the command: an Ok read as an arrival, an Alert left from an earlier failure as this
        /// command's. Neither is, so a command without an answer fails as such.
        /// </summary>
        private void ThrowIfUnanswered(string what, string propertyName, bool acknowledged, string preSendTimestamp) {
            if (acknowledged) {
                return;
            }

            var prop = GetProperty(propertyName);
            if (prop == null || prop.Timestamp != preSendTimestamp || prop.State == PropertyState.Busy) {
                return;
            }

            Logger.Error($"INDIDome: the driver did not answer the {what} command within {CommandAckTimeout.TotalSeconds:F0} s ({propertyName} unchanged, {prop.State})");
            throw new TimeoutException($"The dome did not answer the {what} command within {CommandAckTimeout.TotalSeconds:F0} s");
        }

        /// <summary>
        /// Waits until <paramref name="moving"/> no longer holds for the command's property. None of the endings that are
        /// not an arrival counts as one: the property in Alert (the driver rejected the command or the motion failed) and
        /// no end within <see cref="MoveCompletionTimeout"/> throw, and a cancellation stops the dome first, so a cancelled
        /// sequence doesn't leave the shutter or the dome moving.
        /// </summary>
        private async Task WaitForMotionEndAsync(string what, string propertyName, Func<INDIProperty, bool> moving, CancellationToken ct) {
            var started = DateTime.UtcNow;
            try {
                while (true) {
                    var prop = GetProperty(propertyName);
                    if (prop?.State == PropertyState.Alert) {
                        throw new InvalidOperationException($"The dome reported a failure of the {what} ({propertyName} in Alert state)");
                    }
                    // libindi's shutter goes Idle when its state is unknown: no arrival, and no end to wait for
                    if (propertyName == "DOME_SHUTTER" && prop?.State == PropertyState.Idle) {
                        throw new InvalidOperationException($"The dome reported the shutter's state as unknown during the {what} (DOME_SHUTTER Idle)");
                    }
                    if (!moving(prop)) {
                        break;
                    }
                    if (DateTime.UtcNow - started > MoveCompletionTimeout) {
                        // The step fails and the sequence goes on, so a dome or shutter that still moves is stopped
                        Logger.Warning($"INDIDome: {what} timed out, aborting the dome's motion");
                        AbortQuietly();
                        throw new TimeoutException($"The dome did not report the end of the {what} within {MoveCompletionTimeout.TotalSeconds:F0} s");
                    }
                    await Task.Delay(500, ct);
                }

                ct.ThrowIfCancellationRequested();
            } catch (OperationCanceledException) {
                Logger.Info($"INDIDome: {what} cancelled, aborting the dome's motion");
                AbortQuietly();
                throw;
            }
        }

        // The timeout or cancellation goes on after a failure, so a stop that was not sent or not confirmed is shown here
        private void AbortQuietly() {
            try {
                Abort();
            } catch (INDICommandException ex) {
                Logger.Error($"INDIDome: could not abort the dome's motion: {ex.Message}");
                Notification.ShowError(ex.Message);
            } catch (Exception ex) {
                Logger.Warning($"INDIDome: could not abort the dome's motion: {ex.Message}");
            }
        }

        public void FindHome() {
            if (!Connected || !CanFindHome) return;
            try {
                var prop = GetSwitchProperty("FIND_HOME") ?? GetSwitchProperty("HOME_PARK");
                if (prop != null) {
                    SetSwitchValue(prop.Name, prop.Switches.First().Name, true);
                }
            } catch (ArgumentException ex) {
                Logger.Warning($"INDIDome: Cannot find home — {ex.Message}");
            }
        }

        public void SetPark() {
            if (!Connected) return;
            try {
                // libindi's dome park-option vector is DOME_PARK_OPTION with PARK_CURRENT /
                // PARK_DEFAULT / PARK_WRITE_DATA (mirroring TELESCOPE_PARK_OPTION). The
                // previous DOME_PARK.DOME_PARK_WRITE target exists in no driver, so this
                // silently never worked.
                SetSwitchValue("DOME_PARK_OPTION", "PARK_CURRENT", true);
            } catch (ArgumentException ex) {
                Logger.Warning($"INDIDome: Cannot set park position — {ex.Message}");
            }
        }

        public void SyncToAzimuth(double azimuth) {
            if (!Connected || !CanSyncAzimuth) return;
            try {
                SetNumberValue("DOME_SYNC", "DOME_SYNC_VALUE", azimuth);
            } catch (ArgumentException ex) {
                Logger.Warning($"INDIDome: Cannot sync azimuth — {ex.Message}");
            }
        }

        public void Abort() {
            const string what = "Stopping the dome";
            var prop = GetSwitchProperty("DOME_ABORT_MOTION");
            // Checked after the lookup: a lost connection removes the properties, which must not look like a dome without abort
            ThrowIfCommandLost(what);
            if (!Connected) {
                throw new INDICommandException($"{what} failed: the dome is not connected");
            }

            if (prop == null || prop.Switches.All(sw => sw.Name != "ABORT")) {
                Logger.Warning("INDIDome: Cannot abort — the driver has no DOME_ABORT_MOTION.ABORT");
                return;
            }

            // Drivers send DOME_ABORT_MOTION only as the answer to an abort
            SendStop(what, prop, sw => sw.Value = sw.Name == "ABORT", _ => true);
        }

        // Action/Command* are inherited from INDIDevice — the redeclarations that used to
        // live here hid the base virtuals (CS0114) without changing behavior.
    }
}
