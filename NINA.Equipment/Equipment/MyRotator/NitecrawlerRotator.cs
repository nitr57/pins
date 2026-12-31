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


namespace NINA.Equipment.Equipment.MyRotator {
    public partial class NitecrawlerRotator : BaseINPC, IRotator {
        private readonly IProfileService _profileService;
        private readonly int _uniqueId;

        // Texts of this pins-only driver, kept here so that upstream's Locale.resx stays unchanged
        private const string NotAvailableError = "Selected Nitecrawler rotator is not available. Please check connection and rescan for devices.";
        private const string SyncPositionPrompt = "Set current position to sync position?";
        private const string SyncFailedError = "The Nitecrawler did not take over the new position";

        public NitecrawlerRotator(int id, uint serial, IProfileService profileService) {
            Id = $"{serial}";
            _profileService = profileService;
            _uniqueId = id;

            Name = $"Nitecrawler Rotator.{_uniqueId} ({serial})";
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

        public bool CanReverse => true;
        public bool Reverse {
            get {
                if (!Connected) {
                    return false;
                }
                var err = GetRotatorConfig(_uniqueId, out var config);
                if (err == NC_ERROR_TYPE.NC_SUCCESS) {
                    return config.reverseDirection != 0;
                } else {
                    Logger.Error($"Nitecrawler error to get reverse direction state {err}");
                    return false;
                }
            }
            set {
                NC_ROTATOR_CONFIG config = new() {
                    mask = (uint)MASK_ROTATOR_REVERSE_DIRECTION,
                    reverseDirection = value ? 1 : 0
                };
                var err = SetReverseDirection(config, out var positionLost);
                if (positionLost) {
                    LoseSync();
                }

                if (err != NC_ERROR_TYPE.NC_SUCCESS) {
                    // the getter reads the rotator again, so the change below shows the direction it kept
                    Logger.Error($"Nitecrawler failed to set the reverse direction to {value}: {err}");

                    if (err == NC_ERROR_TYPE.NC_ERROR_COMMUNICATION && Connected) {
                        HandleCommunicationError("set reverse direction");
                    }
                }

                RaisePropertyChanged(nameof(Position));
                RaisePropertyChanged(nameof(Reverse));
            }
        }

        private bool synced;

        public bool Synced {
            get => synced;
            private set {
                synced = value;
                RaisePropertyChanged();
            }
        }

        // Direction, offset and position belong together: whoever reads or changes more than one of them holds this lock.
        // Only calls into the SDK are made meanwhile, nothing that shows a message, raises an event or disconnects.
        // Halt never takes it.
        private readonly object positionLock = new();

        // Sky angle minus mechanical angle. RotatorVM turns a target that is a hair outside the configured range by 90° or
        // 180°, so no rest may come from rounding: all angles are multiples of AngleUnit, and a rotator that stands on the
        // motor step for a given angle stands at that angle (see AngleOf).
        private double offset = 0;

        // 0.00006°, less than a tenth of a motor step. RotatorVM calculates with float, which is exact for these angles.
        private const double AngleUnit = 1.0 / 16384;

        // The mechanical angle of the last move or sync
        private double givenPosition = 0;

        // Counts what gives the angle of a running move another meaning
        private int directionChanges = 0;

        // Counts the disconnects: a move from before must not start after connecting again
        private int disconnects = 0;

        // The last position read. For a read that fails it is only good if the rotator has not moved since: RotatorVM
        // calculates targets from the positions, and an outdated one would move the rotator to a wrong angle.
        private double lastMechanicalPosition = -1;
        private bool lastPositionIsCurrent = false;

        public float Position => ReadPosition("get Position", out _, out var sky) ? sky : -1;

        public float MechanicalPosition => ReadPosition("get Position", out var mechanical, out _) ? mechanical : -1;

        /// <summary>
        /// Reads both angles. If that fails, the last ones are returned as long as they still hold, otherwise it is tried
        /// again until it succeeds or the failures end the connection.
        /// </summary>
        private bool ReadPosition(string context, out float mechanical, out float sky) {
            for (var attempt = 0; attempt <= _maxConsecutiveCommErrors && Connected; attempt++) {
                var read = TryGetStatus(context, out _);
                lock (positionLock) {
                    if (Connected && (read || lastPositionIsCurrent)) {
                        mechanical = ToAngle(lastMechanicalPosition);
                        sky = ToAngle(lastMechanicalPosition + offset);
                        return true;
                    }
                }

                Thread.Sleep(100);
            }

            mechanical = sky = -1;
            return false;
        }

        /// <summary>
        /// Reads the status and remembers the position. The only place that does, so that both always match.
        /// </summary>
        private NC_ERROR_TYPE ReadStatus(out NC_ROTATOR_STATUS status) {
            lock (positionLock) {
                var err = GetRotatorStatus(_uniqueId, out status);
                if (err == NC_ERROR_TYPE.NC_SUCCESS) {
                    lastMechanicalPosition = AngleOf(status);
                    lastPositionIsCurrent = status.moving == 0;
                }
                return err;
            }
        }

        /// <summary>
        /// As <see cref="ReadStatus"/>, tried a few times, for where a failure has to wait until the lock is released.
        /// </summary>
        private bool TryReadStatusLocked(out NC_ROTATOR_STATUS status) {
            for (var attempt = 1; ; attempt++) {
                if (ReadStatus(out status) == NC_ERROR_TYPE.NC_SUCCESS) {
                    return true;
                }
                if (attempt == 2) {
                    return false;
                }
                Thread.Sleep(200);
            }
        }

        // The rotator stands on whole motor steps, for 30° at 29.99976°
        private double AngleOf(NC_ROTATOR_STATUS status) {
            var oneStep = status.stepsPerRevolution > 0 ? 360.0 / status.stepsPerRevolution : 0;
            return Math.Abs(Math.IEEERemainder(status.position - givenPosition, 360)) <= oneStep ? givenPosition : RoundAngle(status.position);
        }

        private static double RoundAngle(double value) => Math.Round(value / AngleUnit) * AngleUnit;

        private static double NormalizeOffset(double value) => Math.IEEERemainder(RoundAngle(value), 360);

        // To [0, 360)
        private static float ToAngle(double value) {
            value -= 360 * Math.Floor(value / 360);
            var angle = (float)value;
            return angle < 360 ? angle : 0; // just below 360 is rounded up to it
        }

        /// <summary>
        /// The position a move or sync starts from. Since a single failed read keeps the connection, the -1 of a failed
        /// read turned into a move by the wrong angle or a wrong sync offset, so a failed read is tried once more and then
        /// the move or sync is refused (as for the Wanderer).
        /// </summary>
        private void ReadPositionForMove() {
            if (Connected && TryGetStatus("get Position", out _)) {
                return;
            }

            Thread.Sleep(200);
            if (Connected && TryGetStatus("get Position", out _)) {
                return;
            }

            throw new InvalidOperationException("Could not read the position of the Nitecrawler rotator");
        }

        public void Sync(float skyAngle) {
            ReadPositionForMove();
            lock (positionLock) {
                offset = NormalizeOffset(skyAngle - lastMechanicalPosition);
                Logger.Debug($"Mechanical Position is {lastMechanicalPosition}° - Sync Position to Sky Angle {skyAngle}° using offset {offset}");
            }
            RaisePropertyChanged(nameof(Position));
            Synced = true;
        }

        /// <summary>
        /// Reversing turns the mechanical angle a into -a, but not the rotator: once synced, the sky angle stays what it is,
        /// so the offset takes up the difference. This also holds while the rotator turns, as it needs only one reading.
        /// </summary>
        private NC_ERROR_TYPE SetReverseDirection(NC_ROTATOR_CONFIG config, out bool positionLost) {
            positionLost = false;
            lock (positionLock) {
                var wasReversed = Reverse;
                var err = SetRotatorConfig(_uniqueId, config);
                if (err != NC_ERROR_TYPE.NC_SUCCESS || !Connected || (config.reverseDirection != 0) == wasReversed) {
                    return err;
                }

                directionChanges++;
                lastMechanicalPosition = -lastMechanicalPosition;
                givenPosition = -givenPosition;
                if (Synced) {
                    if (TryReadStatusLocked(out _) || lastPositionIsCurrent) {
                        offset = NormalizeOffset(offset - 2 * lastMechanicalPosition);
                    } else {
                        positionLost = true;
                    }
                }
                return err;
            }
        }

        /// <summary>
        /// Gives the angle the rotator stands at a new mechanical value. Once synced, the sky angle stays what it is, so
        /// the offset takes up the difference. This only works while the rotator stands still, otherwise nothing is changed.
        /// </summary>
        private NC_ERROR_TYPE SyncMechanicalPosition(float newPosition) {
            NC_ERROR_TYPE err;
            var positionLost = false;
            lock (positionLock) {
                if (startedMove != null) {
                    return NC_ERROR_TYPE.NC_ERROR_INVALID_STATE;
                }
                if (!TryReadStatusLocked(out var status)) {
                    return NC_ERROR_TYPE.NC_ERROR_COMMUNICATION;
                }
                if (status.moving != 0) {
                    return NC_ERROR_TYPE.NC_ERROR_INVALID_STATE;
                }

                var before = lastMechanicalPosition;
                lastPositionIsCurrent = false;
                givenPosition = RoundAngle(newPosition);
                err = RotatorSyncPosition(_uniqueId, newPosition);

                // The rotator takes the angle in whole steps, and after a communication error it may or may not have
                // taken it: what it reports now counts
                if (err == NC_ERROR_TYPE.NC_SUCCESS || err == NC_ERROR_TYPE.NC_ERROR_COMMUNICATION) {
                    var read = TryReadStatusLocked(out status) && status.moving == 0;
                    if (!read && err == NC_ERROR_TYPE.NC_SUCCESS) {
                        lastMechanicalPosition = givenPosition;
                        lastPositionIsCurrent = true;
                    }

                    if (Synced && lastPositionIsCurrent) {
                        offset = NormalizeOffset(offset + before - lastMechanicalPosition);
                    }
                    positionLost = Synced && !lastPositionIsCurrent;
                }
            }

            if (positionLost) {
                LoseSync();
            }
            return err;
        }

        private void LoseSync() {
            Logger.Warning("Nitecrawler rotator position not readable, the rotator has to be synced again");
            Synced = false;
        }

        private void DisconnectOnRemovedError() {
            try {
                Notification.ShowWarning(Loc.Instance["LblRotatorConnectionLost"]);
                Logger.Error($"Nitecrawler device was removed");
                Disconnect();
            } catch (Exception ex) {
                Logger.Error(ex);
            }
        }

        // A single transient serial glitch (e.g. a polled status read timing out under USB load)
        // must not tear down the whole connection. We only treat NC_ERROR_COMMUNICATION as a
        // removal once we can confirm it - either the device is no longer enumerated, or it has
        // failed this many consecutive times despite still being present (e.g. firmware hung).
        private const int _maxConsecutiveCommErrors = 3;
        private int _consecutiveCommErrors = 0;

        /// <summary>
        /// Reads the rotator status, tolerating transient communication errors instead of
        /// disconnecting on the first glitch. Returns true on success; on failure the caller
        /// should fall back to a safe value and the connection is only dropped on a confirmed removal.
        /// </summary>
        private bool TryGetStatus(string context, out NC_ROTATOR_STATUS status) {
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
            // Definitive check: is the device still physically enumerated? ScanRotators reports
            // already-open ports without re-handshaking, so it is safe to call while connected.
            int[] ids = new int[NC_MAX_NUM];
            var scanErr = ScanRotators(out var count, ids);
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

        public float StepSize {
            get {
                if (!Connected) {
                    return float.NaN;
                }
                if (!TryGetStatus("get step size", out var status)) {
                    return -1;
                }
                return status.stepSize;
            }
        }
        public string Id { get; }
        public string Name { get; }
        public string DisplayName => Name;

        public string Category => "Nitecrawler";

        [ObservableProperty]
        private bool connected = false;

        [RelayCommand]
        public void ResetPosition() {
            if (MyMessageBox.Show(Loc.Instance["LblZwoResetZeroPositionPrompt"], "", System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxResult.No) == System.Windows.MessageBoxResult.Yes) {
                if (MechanicalPosition > 0) {
                    var err = SyncMechanicalPosition(0);
                    if (err != NC_ERROR_TYPE.NC_SUCCESS) {
                        Logger.Error($"Nitecrawler failed to sync the rotator to 0: {err}");
                        Notification.ShowError(SyncFailedError);
                    }

                    RaisePropertyChanged(nameof(Position));
                }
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
                if (MechanicalPosition != SyncPosition) {
                    var err = SyncMechanicalPosition(SyncPosition);
                    if (err != NC_ERROR_TYPE.NC_SUCCESS) {
                        Logger.Error($"Nitecrawler failed to sync the rotator to {SyncPosition}: {err}");
                        Notification.ShowError(SyncFailedError);
                    }

                    RaisePropertyChanged(nameof(Position));
                }
            }
        }

        public string Description => "Native driver for Nitecrawler Rotators";

        public string DriverInfo { get; private set; } = string.Empty;

        public string DriverVersion => GetSDKVersion();

        public Task<bool> Connect(CancellationToken token) {
            return Task.Run(() => {
                try {
                    // Verify, the Rotator _uniqueId actually exists
                    int[] ids = new int[NC_MAX_NUM];
                    var scanErr = ScanRotators(out var count, ids);
                    if (scanErr != NC_ERROR_TYPE.NC_SUCCESS || !ids.Take(count).Contains(_uniqueId)) {
                        Notification.ShowError(NotAvailableError);
                        Logger.Error($"Selected Nitecrawler Rotator not available (disconnected?), scan result {scanErr}");
                        return false;
                    }

                    var openErr = RotatorOpen(_uniqueId);
                    if (openErr == NC_ERROR_TYPE.NC_SUCCESS) {
                        DriverInfo = $"SDK: {DriverVersion}; FW: {GetFwVersionString()}";

                        // Opening read the position, so this only fails if the connection broke right after
                        System.Threading.Interlocked.Exchange(ref _consecutiveCommErrors, 0);
                        var statusErr = ReadStatus(out _);
                        if (statusErr != NC_ERROR_TYPE.NC_SUCCESS) {
                            Logger.Error($"Failed to read the position of the Nitecrawler Rotator: {statusErr}");
                            RotatorClose(_uniqueId);
                            return false;
                        }

                        Connected = true;
                        return true;
                    } else {
                        Logger.Error($"Failed to connect to Nitecrawler Rotator: {openErr}");
                        return false;
                    }
                } catch (Exception ex) {
                    Logger.Error($"Nitecrawler Rotator Connect crashed: {ex}");
                    Notification.ShowError($"Nitecrawler Rotator connection error: {ex.Message}");
                    return false;
                }
            }, token);
        }

        private string GetFwVersionString() {
            NC_VERSION version = new();
            var err = GetVersion(_uniqueId, out version);
            if (err != NC_ERROR_TYPE.NC_SUCCESS) {
                Logger.Error($"Nitecrawler could not read the rotator firmware version: {err}");
                return "Unknown";
            }

            return version.FirmwareVersion;
        }

        public void Disconnect() {
            // first: a status read failing during the close must not start a removal check that disconnects again
            var wasConnected = Connected;
            Interlocked.Increment(ref disconnects);
            Connected = false;
            if (wasConnected) {
                // closing the connection does not stop the motor, and nobody could stop it any more
                Halt();
                lock (positionLock) {
                    if (latestMove is { Ended.Task.IsCompleted: false }) {
                        // the move may have started the motor just after that; from now on it does not
                        Halt();
                    }
                }
            }
            try {
                var err = RotatorClose(_uniqueId);
                if (err != NC_ERROR_TYPE.NC_SUCCESS) {
                    Logger.Error($"Nitecrawler failed to close the rotator: {err}");
                }
            } catch (Exception ex) {
                Logger.Error($"Nitecrawler Rotator Disconnect crashed: {ex}");
            }
        }

        // Also runs from RotatorVM's cancellation callback, where an exception would escape into Cancel(): only logged,
        // without the removal check (a scan) that would hold up the cancellation
        public void Halt() {
            lastPositionIsCurrent = false;
            try {
                var err = RotatorStopMove(_uniqueId);
                if (err != NC_ERROR_TYPE.NC_SUCCESS) {
                    Logger.Error($"Nitecrawler failed to stop the rotator: {err}");
                }
            } catch (Exception ex) {
                Logger.Error($"Nitecrawler Rotator Halt crashed: {ex}");
            }
        }

        // a rotator that keeps reporting a move without its position changing for this long is blocked
        private static readonly TimeSpan MoveStallTimeout = TimeSpan.FromMinutes(3);

        // how far from the target the rotator may stop, and how often it may stand still elsewhere before the move failed
        private const double MoveTolerance = 0.5;
        private const int MaxStopsOffTarget = 3;

        public Task<bool> Move(float angle, CancellationToken ct) {
            return MoveToMechanical(() => lastMechanicalPosition + angle, false, ct, isRelative: true);
        }

        public Task<bool> MoveAbsoluteMechanical(float targetPosition, CancellationToken ct) {
            return MoveToMechanical(() => targetPosition, false, ct);
        }

        public Task<bool> MoveAbsolute(float targetPosition, CancellationToken ct) {
            return MoveToMechanical(() => targetPosition - offset, true, ct);
        }

        private sealed class RotatorMove {
            public CancellationToken Token;
            public bool ToSkyAngle;
            public int Disconnects;
            public int DirectionChanges;
            public double Offset;
            public readonly TaskCompletionSource Ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        // The latest move that was called, and the one the rotator was started for. A move may be called before the one it
        // replaces has ended.
        private RotatorMove latestMove;
        private RotatorMove startedMove;

        // Held to start a move, and to stop the rotator for one. Halt itself does not take it.
        private readonly object moveLock = new();

        /// <summary>
        /// Moves to a mechanical angle and waits until the rotator stands there. Throws in every other case: RotatorVM does
        /// not look at the result and would wait for the target without end.
        /// </summary>
        private async Task<bool> MoveToMechanical(Func<double> getTarget, bool toSkyAngle, CancellationToken ct, bool isRelative = false) {
            var move = new RotatorMove { Token = ct, ToSkyAngle = toSkyAngle, Disconnects = Volatile.Read(ref disconnects) };
            var earlier = Interlocked.Exchange(ref latestMove, move);
            try {
                if (!Connected) {
                    throw new InvalidOperationException("The Nitecrawler rotator is not connected");
                }

                await WaitForEarlierMove(earlier, ct);

                if (isRelative) {
                    ReadPositionForMove();
                }
                var target = StartMove(move, getTarget);
                await WaitUntilAt(move, target, ct);
                return true;
            } catch (OperationCanceledException) {
                await StopMove(move);
                throw;
            } finally {
                Interlocked.CompareExchange(ref startedMove, null, move);
                move.Ended.SetResult();
            }
        }

        /// <summary>
        /// A cancelled move still stops the rotator, and one that has just arrived may yet be cancelled. That must not hit the
        /// next move, so it goes first. One that still turns is not waited for: the SDK refuses the next move then.
        /// </summary>
        private async Task WaitForEarlierMove(RotatorMove earlier, CancellationToken ct) {
            while (earlier is { Ended.Task.IsCompleted: false }) {
                if (!earlier.Token.IsCancellationRequested && ReadStatus(out var status) == NC_ERROR_TYPE.NC_SUCCESS && status.moving != 0) {
                    return;
                }
                await Task.WhenAny(earlier.Ended.Task, Task.Delay(100, ct));
                ct.ThrowIfCancellationRequested();
            }
        }

        private float StartMove(RotatorMove move, Func<double> getTarget) {
            lock (moveLock) {
                float target;
                lock (positionLock) {
                    if (!Connected || move.Disconnects != disconnects) {
                        throw new InvalidOperationException("The Nitecrawler rotator was disconnected");
                    }

                    var angle = RoundAngle(getTarget());
                    target = ToAngle(angle);
                    givenPosition = angle;
                    move.DirectionChanges = directionChanges;
                    move.Offset = offset;
                    lastPositionIsCurrent = false;
                    Logger.Debug($"Move to mechanical position {target}° - last mechanical position {lastMechanicalPosition}° and offset {offset}");

                    // RotatorVM calls Halt when the token is cancelled, but that may come before the move started, or not
                    // at all if this method returns first
                    move.Token.ThrowIfCancellationRequested();
                    var err = RotatorMoveTo(_uniqueId, target);
                    if (err == NC_ERROR_TYPE.NC_SUCCESS) {
                        startedMove = move;
                    }
                    move.Token.ThrowIfCancellationRequested();
                    if (err != NC_ERROR_TYPE.NC_SUCCESS) {
                        Logger.Error($"Nitecrawler failed to issue move command {err}");
                        throw new Exception($"Failed to move Rotator {err}");
                    }
                }
                return target;
            }
        }

        /// <summary>
        /// Stops the rotator for a move that ends early, unless it already turns for another one, and waits until it
        /// stands still: only then it takes the next move.
        /// </summary>
        private async Task StopMove(RotatorMove move) {
            lock (moveLock) {
                if (startedMove != move) {
                    return;
                }
                Halt();
            }

            for (var polls = 0; polls < 20 && startedMove == move; polls++) {
                if (ReadStatus(out var status) != NC_ERROR_TYPE.NC_SUCCESS || status.moving == 0) {
                    return;
                }
                await Task.Delay(100);
            }
        }

        private async Task WaitUntilAt(RotatorMove move, float target, CancellationToken ct) {
            for (var stops = 1; ; stops++) {
                await CoreUtil.Wait(TimeSpan.FromMilliseconds(100), ct);
                MoveWaitResult result;
                MoveStatus last;
                try {
                    (result, last) = await NativeMoveWait.WaitAsync(() => {
                        ThrowIfTargetMoved(move);
                        return ReadMoveStatus();
                    }, TimeSpan.FromMilliseconds(100), MoveStallTimeout, () => DateTime.UtcNow, ct);
                    ThrowIfTargetMoved(move);
                } catch (TargetMovedException) {
                    await StopMove(move);
                    throw;
                }

                if (result == MoveWaitResult.Stalled) {
                    await StopMove(move);
                    throw new Exception($"Nitecrawler rotator stopped: it reported moving for {MoveStallTimeout.TotalMinutes:F0} min without leaving {last.Position:F2}°");
                }

                ct.ThrowIfCancellationRequested();
                if (Math.Abs(Math.IEEERemainder(last.Position - target, 360)) <= MoveTolerance) {
                    return;
                }

                if (stops >= MaxStopsOffTarget) {
                    throw new Exception($"Nitecrawler rotator stopped at {last.Position:F2}° before it reached {target:F2}°");
                }

                // it may not have started yet
                await CoreUtil.Wait(TimeSpan.FromSeconds(1), ct);
            }
        }

        private sealed class TargetMovedException : Exception {
            public TargetMovedException() : base("The Nitecrawler rotator was synced or reversed during the move") { }
        }

        /// <summary>
        /// The motor goes where the target was when the move started. After a sync or Reverse that is another angle, which
        /// RotatorVM would wait for without end.
        /// </summary>
        private void ThrowIfTargetMoved(RotatorMove move) {
            lock (positionLock) {
                if (move.DirectionChanges != directionChanges ||
                    (move.ToSkyAngle && offset != move.Offset)) {
                    throw new TargetMovedException();
                }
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

            throw new Exception($"Rotator error {err}");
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
