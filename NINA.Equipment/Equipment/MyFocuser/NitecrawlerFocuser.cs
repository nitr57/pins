#region "copyright"

/*
    Copyright © 2025 Nico Trost <nico.trost57@gmail.com> and the PI.N.S. contributors

    This file is part of PI 'N' Stars.

    This Source Code Form is subject to the terms of the Mozilla Public
    License, v. 2.0. If a copy of the MPL was not distributed with this
    file, You can obtain one at http://mozilla.org/MPL/2.0/.
*/

#endregion "copyright"

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NINA.Core.Locale;
using NINA.Core.MyMessageBox;
using NINA.Core.Utility;
using NINA.Core.Utility.Notification;
using NINA.Equipment.Interfaces;
using NINA.Profile.Interfaces;
using static Nitecrawler.NitecrawlerSDK;


namespace NINA.Equipment.Equipment.MyFocuser {
    public partial class NitecrawlerFocuser : BaseINPC, IFocuser, IFocuserReportsMoveEnd {
        private readonly IProfileService _profileService;
        private readonly int _uniqueId;

        // Texts of this pins-only driver, kept here so that upstream's Locale.resx stays unchanged
        private const string NotAvailableError = "Selected Nitecrawler focuser is not available. Please check connection and rescan for devices.";
        private const string SyncPositionPrompt = "Set current position to sync position?";
        private const string SyncFailedError = "The Nitecrawler did not take over the new position";

        // a move that ends without progress is sent again for this long; also how long a move may report moving without
        // the position changing before it counts as blocked (the Nitecrawler moves slowly over long distances)
        private readonly static TimeSpan _sameFocuserPositionTimeout = TimeSpan.FromMinutes(3);

        public NitecrawlerFocuser(int id, uint serial, IProfileService profileService) {
            Id = $"{serial}";
            _profileService = profileService;
            _uniqueId = id;

            Name = $"Nitecrawler.Focuser.{_uniqueId} ({serial})";
        }

        public bool IsMoving {
            get {
                if (!Connected) {
                    return false;
                }
                if (!TryGetStatus("get moving state", out var status)) {
                    return false;
                }
                return status.moving != 0;
            }
        }

        public int MaxIncrement => MaxStep;

        public bool CanSetMaxStep => true;
        public int MaxStep {
            get {
                if (!Connected) {
                    return -1;
                }
                var err = GetFocuserConfig(_uniqueId, out var config);
                if (err == NC_ERROR_TYPE.NC_SUCCESS) {
                    return config.maxStep;
                } else {
                    Logger.Error($"Nitecrawler error to get MaxStep {err}");
                    return -1;
                }
            }
            set {
                NC_FOCUSER_CONFIG config = new() {
                    mask = (uint)MASK_FOCUSER_MAX_STEP,
                    maxStep = value
                };
                var err = SetFocuserConfig(_uniqueId, config);
                if (err != NC_ERROR_TYPE.NC_SUCCESS) {
                    Logger.Error($"Nitecrawler failed to set the max step to {value}: {err}");
                }

                RaisePropertyChanged(nameof(MaxStep));
                RaisePropertyChanged(nameof(MaxIncrement));
            }
        }

        public bool CanReverse => false;
        public bool Reverse { get => false; set { } }

        // The last position read. For a read that fails while the connection is kept it is only good if the focuser has not
        // moved since: FocuserVM calculates relative and temperature moves from Position, and an outdated one, or the -1 of
        // a failed read, would move the focuser to a wrong place.
        private int lastPosition = -1;
        private bool lastPositionIsCurrent = false;

        // Reads the status and remembers the position. Moves and syncs hold the lock as well, so that a status read before
        // them does not count as current after them. Nothing else than calls into the SDK is done with it.
        private readonly object positionLock = new();

        private NC_ERROR_TYPE ReadStatus(out NC_FOCUSER_STATUS status) {
            lock (positionLock) {
                var err = GetFocuserStatus(_uniqueId, out status);
                if (err == NC_ERROR_TYPE.NC_SUCCESS) {
                    lastPosition = status.position;
                    lastPositionIsCurrent = status.moving == 0;
                }
                return err;
            }
        }

        public int Position {
            get {
                // Without a position that still holds, it is tried again until it succeeds or the failures end the
                // connection
                for (var attempt = 0; attempt <= _maxConsecutiveCommErrors && Connected; attempt++) {
                    if (TryGetStatus("get Position", out var status)) {
                        return status.position;
                    }
                    lock (positionLock) {
                        if (Connected && lastPositionIsCurrent) {
                            return lastPosition;
                        }
                    }

                    Thread.Sleep(100);
                }

                return -1;
            }
        }

        /// <summary>
        /// The status a move is based on: tried once more if the read fails, then the move is refused.
        /// </summary>
        private async Task<NC_FOCUSER_STATUS> ReadStatusForMove(CancellationToken ct) {
            if (Connected && TryGetStatus("get Position", out var status)) {
                return status;
            }

            await CoreUtil.Wait(TimeSpan.FromMilliseconds(200), ct);
            if (Connected && TryGetStatus("get Position", out status)) {
                return status;
            }

            throw new InvalidOperationException("Could not read the position of the Nitecrawler focuser");
        }

        private void DisconnectOnRemovedError() {
            try {
                Notification.ShowWarning(Loc.Instance["LblFocuserConnectionLost"]);
                Logger.Error($"Nitecrawler device was removed");
                Disconnect();
            } catch (Exception ex) {
                Logger.Error(ex);
            }
        }

        // A single transient serial glitch (e.g. a polled GP/GM/GT status read timing out under
        // USB load) must not tear down the whole connection. We only treat NC_ERROR_COMMUNICATION
        // as a removal once we can confirm it - either the device is no longer enumerated, or it
        // has failed this many consecutive times despite still being present (e.g. firmware hung).
        private const int _maxConsecutiveCommErrors = 3;
        private int _consecutiveCommErrors = 0;

        /// <summary>
        /// Reads the focuser status, tolerating transient communication errors instead of
        /// disconnecting on the first glitch. Returns true on success; on failure the caller
        /// should fall back to a safe value and the connection is only dropped on a confirmed removal.
        /// </summary>
        private bool TryGetStatus(string context, out NC_FOCUSER_STATUS status) {
            var err = ReadStatus(out status);
            if (err == NC_ERROR_TYPE.NC_SUCCESS) {
                System.Threading.Interlocked.Exchange(ref _consecutiveCommErrors, 0);
                return true;
            }

            if (err == NC_ERROR_TYPE.NC_ERROR_COMMUNICATION) {
                HandleCommunicationError(context);
            } else {
                Logger.Error($"Nitecrawler error during {context} {err}");
            }
            return false;
        }

        /// <summary>
        /// Decides whether an NC_ERROR_COMMUNICATION is transient or a genuine removal.
        /// Returns true if it was handled as transient (connection kept); false if the device
        /// was removed/disconnected.
        /// </summary>
        private bool HandleCommunicationError(string context) {
            // Definitive check: is the device still physically enumerated? ScanFocusers reports
            // already-open ports without re-handshaking, so it is safe to call while connected.
            int[] ids = new int[NC_MAX_NUM];
            var scanErr = ScanFocusers(out var count, ids);
            bool stillPresent = scanErr == NC_ERROR_TYPE.NC_SUCCESS && ids.Take(count).Contains(_uniqueId);

            if (!stillPresent) {
                Logger.Error($"Nitecrawler communication error during {context}; device no longer enumerated - treating as removed");
                DisconnectOnRemovedError();
                return false;
            }

            var consecutive = System.Threading.Interlocked.Increment(ref _consecutiveCommErrors);
            if (consecutive >= _maxConsecutiveCommErrors) {
                Logger.Error($"Nitecrawler communication error during {context}; {consecutive} consecutive failures while device still present - disconnecting");
                DisconnectOnRemovedError();
                return false;
            }

            Logger.Warning($"Nitecrawler transient communication error during {context} ({consecutive}/{_maxConsecutiveCommErrors}); device still present, keeping connection");
            return true;
        }

        public double StepSize {
            get {
                if (!Connected) {
                    return float.NaN;
                }
                if (!TryGetStatus("get step size", out var status)) {
                    return -1;
                }
                return status.micronsPerStep;
            }
        }

        public double Temperature {
            get {
                if (!Connected) {
                    return double.NaN;
                }
                if (!TryGetStatus("get Temperature", out var status)) {
                    return double.NaN;
                }
                if (status.temperatureDetection == 0 || (uint)status.temperatureExt == TEMPERATURE_INVALID) {
                    // Ambient probe not connected
                    return double.NaN;
                }
                return status.temperatureExt / 100.0;
            }
        }

        public string Id { get; }
        public string Name { get; }
        public string DisplayName => Name;

        public string Category => "Nitecrawler";

        [ObservableProperty]
        private bool connected = false;

        [ObservableProperty]
        private int targetMaxStep;

        // Set while TargetMaxStep takes the value read from the focuser, which must not be written back
        private bool readingMaxStepFromFocuser;

        partial void OnTargetMaxStepChanged(int value) {
            if (readingMaxStepFromFocuser) {
                return;
            }

            NC_FOCUSER_CONFIG config = new NC_FOCUSER_CONFIG();
            config.mask = (uint)MASK_FOCUSER_MAX_STEP;
            config.maxStep = value;
            var err = SetFocuserConfig(_uniqueId, config);
            if (err != NC_ERROR_TYPE.NC_SUCCESS) {
                Logger.Error($"Nitecrawler failed to set the max step to {value}: {err}");
            }

            RaisePropertyChanged(nameof(MaxStep));
            RaisePropertyChanged(nameof(MaxIncrement));
        }

        [RelayCommand]
        public void ResetPosition() {
            if (MyMessageBox.Show(Loc.Instance["LblZwoResetZeroPositionPrompt"], "", System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxResult.No) == System.Windows.MessageBoxResult.Yes) {
                if (Position > 0) {
                    var err = Sync(0);
                    if (err != NC_ERROR_TYPE.NC_SUCCESS) {
                        Logger.Error($"Nitecrawler failed to sync the focuser to 0: {err}");
                        Notification.ShowError(SyncFailedError);
                    }

                    RaisePropertyChanged(nameof(Position));
                }
            }
        }

        /// <summary>
        /// Gives the position the focuser stands at a new value. Refused during a move, also when it is just about to end:
        /// the move would start again for its target, which is another place after the sync.
        /// </summary>
        private NC_ERROR_TYPE Sync(int position) {
            lock (positionLock) {
                if (movesRunning > 0) {
                    return NC_ERROR_TYPE.NC_ERROR_INVALID_STATE;
                }

                lastPositionIsCurrent = false; // after an error the focuser may have taken it over nevertheless
                var err = FocuserSyncPosition(_uniqueId, position);
                if (err == NC_ERROR_TYPE.NC_SUCCESS) {
                    lastPosition = position;
                    lastPositionIsCurrent = true;
                }
                return err;
            }
        }

        private int syncPosition;
        public int SyncPosition {
            get => syncPosition;
            set {
                if (syncPosition != value) {
                    syncPosition = value;
                    RaisePropertyChanged();
                }
            }
        }

        [RelayCommand]
        public void SyncToPosition() {
            if (MyMessageBox.Show(SyncPositionPrompt, "", System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxResult.No) == System.Windows.MessageBoxResult.Yes) {
                if (Position != SyncPosition) {
                    var err = Sync(SyncPosition);
                    if (err != NC_ERROR_TYPE.NC_SUCCESS) {
                        Logger.Error($"Nitecrawler failed to sync the focuser to {SyncPosition}: {err}");
                        Notification.ShowError(SyncFailedError);
                    }

                    RaisePropertyChanged(nameof(Position));
                }
            }
        }

        public string Description => "Native driver for Nitecrawler focusers";

        public string DriverInfo { get; private set; } = string.Empty;

        public string DriverVersion => GetSDKVersion();

        public Task<bool> Connect(CancellationToken token) {
            return Task.Run(() => {
                try {
                    return ConnectCore();
                } catch (Exception ex) {
                    Logger.Error($"Nitecrawler focuser Connect crashed: {ex}");
                    Notification.ShowError($"Nitecrawler focuser connection error: {ex.Message}");
                    return false;
                }
            }, token);
        }

        private bool ConnectCore() {
            // Verify, the focuser _uniqueId actually exists
            int[] ids = new int[NC_MAX_NUM];
            var scanErr = ScanFocusers(out var count, ids);
            if (scanErr != NC_ERROR_TYPE.NC_SUCCESS || !ids.Take(count).Contains(_uniqueId)) {
                Notification.ShowError(NotAvailableError);
                Logger.Error($"Selected Nitecrawler focuser not available (disconnected?), scan result {scanErr}");
                return false;
            }

            var openErr = FocuserOpen(_uniqueId);
            if (openErr == NC_ERROR_TYPE.NC_SUCCESS) {
                DriverInfo = $"SDK: {DriverVersion}; FW: {GetFwVersionString()}";

                // A failed read leaves maxStep 0, which written back would set the focuser's max step to 0
                var configErr = GetFocuserConfig(_uniqueId, out var config);
                if (configErr == NC_ERROR_TYPE.NC_SUCCESS) {
                    readingMaxStepFromFocuser = true;
                    try {
                        TargetMaxStep = config.maxStep;
                    } finally {
                        readingMaxStepFromFocuser = false;
                    }
                } else {
                    Logger.Error($"Nitecrawler could not read the focuser configuration: {configErr}; leaving its max step as it is");
                }

                RaisePropertyChanged(nameof(MaxStep));

                // Position needs a first value, and a focuser that does not answer is not connected
                System.Threading.Interlocked.Exchange(ref _consecutiveCommErrors, 0);
                var statusErr = ReadStatus(out _);
                if (statusErr != NC_ERROR_TYPE.NC_SUCCESS) {
                    Logger.Error($"Failed to read the position of the Nitecrawler focuser: {statusErr}");
                    FocuserClose(_uniqueId);
                    return false;
                }

                Connected = true;
                return true;
            } else {
                Logger.Error($"Failed to connect to Nitecrawler focuser: {openErr}");
                return false;
            }
        }

        private string GetFwVersionString() {
            NC_VERSION version = new();
            var err = GetVersion(_uniqueId, out version);
            if (err != NC_ERROR_TYPE.NC_SUCCESS) {
                Logger.Error($"Nitecrawler could not read the focuser firmware version: {err}");
                return "Unknown";
            }

            return version.FirmwareVersion;
        }

        public void Disconnect() {
            // first: a status read failing during the close must not start a removal check that disconnects again
            var wasConnected = Connected;
            Connected = false;
            if (wasConnected) {
                // closing the connection does not stop the motor, and nobody could stop it any more
                Halt();
                lock (positionLock) {
                    if (movesRunning > 0) {
                        // the move may have started the motor just after that; from now on it does not
                        Halt();
                    }
                }
            }
            try {
                var err = FocuserClose(_uniqueId);
                if (err != NC_ERROR_TYPE.NC_SUCCESS) {
                    Logger.Error($"Nitecrawler failed to close the focuser: {err}");
                }
            } catch (Exception ex) {
                Logger.Error($"Nitecrawler focuser Disconnect crashed: {ex}");
            }
        }

        // Also runs from FocuserVM's cancellation callback, where an exception would escape into Cancel(): only logged,
        // without the removal check (a scan) that would hold up the cancellation
        public void Halt() {
            Interlocked.Increment(ref haltsRunning);
            Interlocked.Increment(ref haltCount);
            lastPositionIsCurrent = false;
            try {
                var err = FocuserStopMove(_uniqueId);
                if (err != NC_ERROR_TYPE.NC_SUCCESS) {
                    Logger.Error($"Nitecrawler failed to stop the focuser: {err}");
                }
            } catch (Exception ex) {
                Logger.Error($"Nitecrawler focuser Halt crashed: {ex}");
            } finally {
                Interlocked.Decrement(ref haltsRunning);
            }
        }

        // A move ends once Halt was called after it: it must not start the motor again. Disconnect calls Halt as well, so
        // that a move from before does not go on after connecting again.
        private int haltCount = 0;
        private int haltsRunning = 0;

        /// <summary>
        /// Ends a move after a Halt. FocuserVM calls Halt from the callback of its token, a moment before the token given to
        /// the move is cancelled: that is waited for, as only a cancelled move is no error.
        /// </summary>
        private async Task ThrowIfHalted(int haltsBefore, CancellationToken ct) {
            if (Volatile.Read(ref haltCount) == haltsBefore) {
                return;
            }

            while (Volatile.Read(ref haltsRunning) > 0) {
                await CoreUtil.Wait(TimeSpan.FromMilliseconds(50), ct);
            }
            await CoreUtil.Wait(TimeSpan.FromMilliseconds(500), ct);
            throw new Exception("The Nitecrawler focuser was stopped during the move");
        }

        // guarded by positionLock
        private int movesRunning = 0;

        public async Task Move(int position, CancellationToken ct, int waitInMs = 1000) {
            var haltsBefore = Volatile.Read(ref haltCount);
            lock (positionLock) {
                movesRunning++;
            }
            try {
                await MoveCore(position, haltsBefore, ct);
            } catch (OperationCanceledException) when (Volatile.Read(ref haltCount) == haltsBefore) {
                // FocuserVM does not call Halt when a move takes longer than its limit of 10 minutes
                Halt();
                throw;
            } finally {
                lock (positionLock) {
                    movesRunning--;
                }
            }
        }

        private async Task MoveCore(int position, int haltsBefore, CancellationToken ct) {
            var previousPosition = int.MinValue;
            var lastMovementTime = DateTime.Now;
            while (!ct.IsCancellationRequested) {
                // At the target only when it stands still there, it may just be passing
                var current = await ReadStatusForMove(ct);
                await ThrowIfHalted(haltsBefore, ct);
                if (current.position == position && current.moving == 0) {
                    return;
                }

                // Issue move command. FocuserVM calls Halt when the token is cancelled. If that happened before the move
                // started, it stopped nothing.
                ct.ThrowIfCancellationRequested();
                NC_ERROR_TYPE err;
                bool halted;
                lock (positionLock) {
                    if (!Connected) {
                        throw new Exception("The Nitecrawler focuser is not connected");
                    }
                    if (Volatile.Read(ref haltCount) != haltsBefore) {
                        continue; // ends above
                    }

                    lastPositionIsCurrent = false;
                    err = FocuserMoveTo(_uniqueId, position);
                    halted = Volatile.Read(ref haltCount) != haltsBefore;
                    if (halted || ct.IsCancellationRequested) {
                        Halt(); // the one before may have come too early
                    }
                }
                ct.ThrowIfCancellationRequested();
                if (halted) {
                    await ThrowIfHalted(haltsBefore, ct);
                }
                if (err != NC_ERROR_TYPE.NC_SUCCESS) {
                    Logger.Error($"Nitecrawler failed to issue move command {err}");
                    throw new Exception($"Failed to move focuser {err}");
                }

                await CoreUtil.Wait(TimeSpan.FromMilliseconds(100), ct);
                var (result, last) = await NativeMoveWait.WaitAsync(ReadMoveStatus, TimeSpan.FromMilliseconds(100), _sameFocuserPositionTimeout, () => DateTime.UtcNow, ct);
                if (result == MoveWaitResult.Stalled) {
                    Halt();
                    throw new Exception($"Focuser stopped: it reported moving for {_sameFocuserPositionTimeout.TotalMinutes:F0} min without leaving position {last.Position}");
                }

                await CoreUtil.Wait(TimeSpan.FromMilliseconds(100), ct);

                if (previousPosition == Position) {
                    var samePositionTime = DateTime.Now - lastMovementTime;
                    if (samePositionTime >= _sameFocuserPositionTimeout) {
                        throw new Exception($"Focuser stuck at position {previousPosition} beyond {_sameFocuserPositionTimeout} timeout");
                    }

                    // Make sure we wait in between Move requests when no progress is being made
                    // to avoid spamming the driver and spiking the CPU
                    await CoreUtil.Wait(TimeSpan.FromSeconds(1), ct);
                } else {
                    lastMovementTime = DateTime.Now;
                }

                previousPosition = (int)last.Position;
            }
        }

        private MoveStatus ReadMoveStatus() {
            var err = ReadStatus(out var status);
            if (err == NC_ERROR_TYPE.NC_SUCCESS) {
                System.Threading.Interlocked.Exchange(ref _consecutiveCommErrors, 0);
                return new MoveStatus(true, status.moving != 0, status.position);
            }

            if (err == NC_ERROR_TYPE.NC_ERROR_COMMUNICATION && HandleCommunicationError("move status poll")) {
                // Transient glitch and the device is still present - keep polling rather than aborting the move
                return MoveStatus.Unread;
            }

            if (err != NC_ERROR_TYPE.NC_ERROR_COMMUNICATION) {
                Logger.Error($"Nitecrawler error to get moving state {err}");
            }

            throw new Exception($"Focuser error {err}");
        }

        #region Unsupported
        public bool TempCompAvailable => false;
        public bool TempComp { get; set; }
        public bool HasSetupDialog => false;

        public IList<string> SupportedActions => new List<string>();
        public void SetupDialog() {
        }

        public string Action(string actionName, string actionParameters) {
            throw new NotImplementedException();
        }
        public void SendCommandBlind(string command, bool raw = true) {
            throw new NotImplementedException();
        }

        public bool SendCommandBool(string command, bool raw = true) {
            throw new NotImplementedException();
        }

        public string SendCommandString(string command, bool raw = true) {
            throw new NotImplementedException();
        }
        #endregion
    }
}
