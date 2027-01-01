#region "copyright"

/*
    Copyright © 2026 Nico Trost <nico.trost57@gmail.com> and the PI.N.S. contributors

    This file is part of PI 'N' Stars.

    This Source Code Form is subject to the terms of the Mozilla Public
    License, v. 2.0. If a copy of the MPL was not distributed with this
    file, You can obtain one at http://mozilla.org/MPL/2.0/.
*/

#endregion "copyright"

using NINA.Equipment.Equipment.MyFlatDevice;
using NUnit.Framework;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using static Wanderer.WandererCoverSDK;

namespace NINA.Test.FlatDevice {

    /// <summary>
    /// WandererCover's open/close wait against scripted cover states (0 = closed, 1 = open, 2 = intermediate,
    /// 3 = moving): it succeeds only at the requested end, tolerates the old end within the start grace (before the motor
    /// starts and as a late status after it) and an intermediate state that does not last, and fails on a stop short of
    /// it, a cover that never arrives and a status read error the cover does not tolerate (it goes on after one it does).
    /// </summary>
    [TestFixture]
    public class WandererCoverTest {
        private const int Closed = 0;
        private const int Open = 1;
        private const int Intermediate = 2;
        private const int Moving = 3;

        private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(1);
        private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);
        private static readonly TimeSpan StartGrace = TimeSpan.FromSeconds(2);
        private static readonly TimeSpan StopConfirm = TimeSpan.FromMilliseconds(100);

        private const string SdkVersion = "1.6.1";

        [Test]
        public void Connect_OpensWithoutAScanWhenTheSdkKnowsTheDevice() {
            var result = WandererCover.OpenOrFind(
                0, SdkVersion,
                _ => WC_ERROR_TYPE.WC_SUCCESS,
                () => throw new AssertionException("Unexpected scan"),
                _ => throw new AssertionException("Unexpected port lookup"));

            Assert.That(result, Is.EqualTo((true, WC_ERROR_TYPE.WC_SUCCESS)));
        }

        [TestCase(WC_ERROR_TYPE.WC_ERROR_INVALID_ID)]
        [TestCase(WC_ERROR_TYPE.WC_ERROR_COMMUNICATION)]
        public void Connect_OpensTheDeviceAfterItMoves(WC_ERROR_TYPE firstError) {
            var opens = 0;
            var scanned = false;
            var result = WandererCover.OpenOrFind(
                3, SdkVersion,
                id => {
                    Assert.That(id, Is.EqualTo(3));
                    opens++;
                    return scanned ? WC_ERROR_TYPE.WC_SUCCESS : firstError;
                },
                () => {
                    scanned = true;
                    return (WC_ERROR_TYPE.WC_SUCCESS, [1, 3]);
                },
                _ => scanned ? "/dev/serial/by-path/new" : "/dev/serial/by-path/old");

            Assert.That(result, Is.EqualTo((true, WC_ERROR_TYPE.WC_SUCCESS)));
            Assert.That(opens, Is.EqualTo(2));
        }

        [TestCase("/dev/ttyUSB0", "/dev/ttyUSB0")]
        [TestCase(null, "/dev/ttyUSB0")]
        [TestCase("/dev/ttyUSB0", null)]
        public void Connect_DoesNotWaitTwiceUnlessThePortChanged(string? before, string? after) {
            var opens = 0;
            var scans = 0;
            var result = WandererCover.OpenOrFind(
                0, SdkVersion,
                _ => {
                    opens++;
                    return WC_ERROR_TYPE.WC_ERROR_COMMUNICATION;
                },
                () => {
                    scans++;
                    return (WC_ERROR_TYPE.WC_SUCCESS, [0]);
                },
                _ => (scans == 0 ? before : after)!);

            Assert.That(result, Is.EqualTo((true, WC_ERROR_TYPE.WC_ERROR_COMMUNICATION)));
            Assert.That(scans, Is.EqualTo(1));
            Assert.That(opens, Is.EqualTo(1));
        }

        [TestCase("1.6.0")]
        [TestCase("unknown")]
        public void Connect_OlderSdkScansBeforeOpening(string sdkVersion) {
            var scanned = false;
            var result = WandererCover.OpenOrFind(
                0, sdkVersion,
                _ => {
                    Assert.That(scanned, Is.True);
                    return WC_ERROR_TYPE.WC_SUCCESS;
                },
                () => {
                    scanned = true;
                    return (WC_ERROR_TYPE.WC_SUCCESS, [0]);
                },
                _ => throw new AssertionException("Older SDKs may not export GetPort"));

            Assert.That(result, Is.EqualTo((true, WC_ERROR_TYPE.WC_SUCCESS)));
        }

        [Test]
        public void Connect_IsNotAvailableWhenTheScanDoesNotFindTheDevice() {
            var opens = 0;
            var result = WandererCover.OpenOrFind(
                0, SdkVersion,
                _ => {
                    opens++;
                    return WC_ERROR_TYPE.WC_ERROR_COMMUNICATION;
                },
                () => (WC_ERROR_TYPE.WC_SUCCESS, [1]),
                _ => "/dev/ttyUSB0");

            Assert.That(result.Available, Is.False);
            Assert.That(opens, Is.EqualTo(1), "another device must not be opened");
        }

        [Test]
        public void Connect_IsNotAvailableWhenTheScanFails() {
            var result = WandererCover.OpenOrFind(
                0, SdkVersion,
                _ => WC_ERROR_TYPE.WC_ERROR_INVALID_ID,
                () => (WC_ERROR_TYPE.WC_ERROR_COMMUNICATION, []),
                _ => throw new AssertionException("Invalid ID has no port"));

            Assert.That(result, Is.EqualTo((false, WC_ERROR_TYPE.WC_ERROR_COMMUNICATION)));
        }

        [Test]
        public void Connect_ReportsTheErrorOfTheSecondOpen() {
            var opens = 0;
            var result = WandererCover.OpenOrFind(
                0, SdkVersion,
                _ => opens++ == 0 ? WC_ERROR_TYPE.WC_ERROR_INVALID_ID : WC_ERROR_TYPE.WC_ERROR_COMMUNICATION,
                () => (WC_ERROR_TYPE.WC_SUCCESS, [0]),
                _ => "/dev/ttyUSB0");

            Assert.That(result, Is.EqualTo((true, WC_ERROR_TYPE.WC_ERROR_COMMUNICATION)));
            Assert.That(opens, Is.EqualTo(2));
        }

        [Test]
        public async Task Open_SucceedsOnlyWhenTheCoverReportsOpen() {
            var (result, _, state) = await WaitAsync(Open, Closed, Moving, Moving, Open);

            Assert.That(result, Is.EqualTo(WandererCover.CoverMoveResult.Reached));
            Assert.That(state, Is.EqualTo(Open));
        }

        [Test]
        public async Task Close_SucceedsOnlyWhenTheCoverReportsClosed() {
            var (result, _, state) = await WaitAsync(Closed, Open, Moving, Closed);

            Assert.That(result, Is.EqualTo(WandererCover.CoverMoveResult.Reached));
            Assert.That(state, Is.EqualTo(Closed));
        }

        [Test]
        public async Task Open_WaitsWhileTheMotorHasNotStartedYet() {
            // The old end is reported a few times before the cover starts moving
            var (result, _, _) = await WaitAsync(Open, Closed, Closed, Closed, Moving, Open);

            Assert.That(result, Is.EqualTo(WandererCover.CoverMoveResult.Reached));
        }

        [Test]
        public async Task Open_FailsWhenTheCoverStopsHalfway() {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var (result, _, state) = await WaitAsync(Open, Moving, Moving, Intermediate);

            Assert.That(result, Is.EqualTo(WandererCover.CoverMoveResult.Stopped));
            Assert.That(state, Is.EqualTo(Intermediate));
            Assert.That(watch.Elapsed, Is.GreaterThanOrEqualTo(StopConfirm - TimeSpan.FromMilliseconds(10)), "an intermediate state has to last before it counts as a stop");
        }

        [Test]
        public async Task Close_SucceedsAfterABriefIntermediateStateAtTheEndOfTheMove() {
            // The first status after the move is still more than 1° off the closed angle, the next one is at it
            var (result, _, state) = await WaitAsync(Closed, StartGrace, (Moving, 150), (Intermediate, 40), (Closed, 0));

            Assert.That(result, Is.EqualTo(WandererCover.CoverMoveResult.Reached));
            Assert.That(state, Is.EqualTo(Closed));
        }

        [Test]
        public async Task Open_SucceedsAfterABriefIntermediateStateAtTheEndOfTheMove() {
            var (result, _, state) = await WaitAsync(Open, StartGrace, (Moving, 150), (Intermediate, 40), (Open, 0));

            Assert.That(result, Is.EqualTo(WandererCover.CoverMoveResult.Reached));
            Assert.That(state, Is.EqualTo(Open));
        }

        [Test]
        public async Task Close_SucceedsAfterABriefIntermediateState_WhenTheStartGraceIsOver() {
            // A move that takes longer than the start grace: seen on a cover whose move took 18 s with a grace of 15 s
            var (result, _, _) = await WaitAsync(Closed, TimeSpan.FromMilliseconds(20), (Moving, 150), (Intermediate, 40), (Closed, 0));

            Assert.That(result, Is.EqualTo(WandererCover.CoverMoveResult.Reached));
        }

        [Test]
        public async Task Open_SucceedsAfterABriefIntermediateStateWithoutAMove_WhenTheStartGraceIsOver() {
            var (result, _, _) = await WaitAsync(Open, TimeSpan.FromMilliseconds(20), (Intermediate, 60), (Open, 0));

            Assert.That(result, Is.EqualTo(WandererCover.CoverMoveResult.Reached));
        }

        [Test]
        public async Task Open_GoesOnWhenTheCoverMovesAgainAfterAnIntermediateState() {
            // Each intermediate phase is shorter than the confirm time, the three together are longer. The moving phases
            // are long, so that a stalled test run still reads each of them
            var (result, _, _) = await WaitAsync(
                Open,
                StartGrace,
                (Moving, 150),
                (Intermediate, 40),
                (Moving, 150),
                (Intermediate, 40),
                (Moving, 150),
                (Intermediate, 40),
                (Open, 0));

            Assert.That(result, Is.EqualTo(WandererCover.CoverMoveResult.Reached));
        }

        [Test]
        public async Task Open_GoesOnWhenTheOldEndIsReportedBetweenTwoIntermediateStates() {
            // A late status of the old end within the start grace ends the intermediate phase as well
            var (result, _, _) = await WaitAsync(Open, StartGrace, (Moving, 150), (Intermediate, 60), (Closed, 150), (Intermediate, 60), (Open, 0));

            Assert.That(result, Is.EqualTo(WandererCover.CoverMoveResult.Reached));
        }

        [Test]
        public async Task Open_SucceedsWhenAToleratedReadErrorFallsIntoABriefIntermediateState() {
            var poll = 0;
            var result = await WandererCover.WaitForCoverStateAsync(
                () => poll++ switch {
                    0 => (WC_ERROR_TYPE.WC_SUCCESS, Moving),
                    1 => (WC_ERROR_TYPE.WC_SUCCESS, Intermediate),
                    2 or 3 => (WC_ERROR_TYPE.WC_ERROR_COMMUNICATION, Closed),
                    _ => (WC_ERROR_TYPE.WC_SUCCESS, Open)
                },
                Open,
                Poll,
                Timeout,
                StartGrace,
                StopConfirm,
                CancellationToken.None,
                _ => true);

            Assert.That(result.Result, Is.EqualTo(WandererCover.CoverMoveResult.Reached));
        }

        [Test]
        public async Task Open_FailsWhenAnIntermediateStateLastsOverToleratedReadErrors() {
            // The failed reads are no break: the intermediate state before and after them is one stop
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var poll = 0;
            var result = await WandererCover.WaitForCoverStateAsync(
                () => {
                    if (poll++ == 0) {
                        return (WC_ERROR_TYPE.WC_SUCCESS, Moving);
                    }

                    var failing = watch.ElapsedMilliseconds is > 30 and < 150;
                    return failing ? (WC_ERROR_TYPE.WC_ERROR_COMMUNICATION, Closed) : (WC_ERROR_TYPE.WC_SUCCESS, Intermediate);
                },
                Open,
                Poll,
                Timeout,
                StartGrace,
                StopConfirm,
                CancellationToken.None,
                _ => true);

            Assert.That(result.Result, Is.EqualTo(WandererCover.CoverMoveResult.Stopped));
            Assert.That(result.State, Is.EqualTo(Intermediate));
        }

        [Test]
        public async Task Open_FailsOnAnIntermediateStateWithoutAMove_OnlyOnceTheStartGraceIsOver() {
            var startGrace = TimeSpan.FromMilliseconds(250);
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var (result, _, state) = await WaitAsync(Open, startGrace, (Intermediate, 0));

            Assert.That(result, Is.EqualTo(WandererCover.CoverMoveResult.Stopped));
            Assert.That(state, Is.EqualTo(Intermediate));
            Assert.That(watch.Elapsed, Is.GreaterThanOrEqualTo(startGrace - TimeSpan.FromMilliseconds(10)), "the cover may still start moving within the grace");
        }

        [Test]
        public async Task Open_SucceedsFromAnIntermediateStateWithoutAMove_WithinTheStartGrace() {
            // Longer than the confirm time, but the cover was not seen moving and the grace is not over
            var (result, _, _) = await WaitAsync(Open, StartGrace, (Intermediate, 150), (Open, 0));

            Assert.That(result, Is.EqualTo(WandererCover.CoverMoveResult.Reached));
        }

        [Test]
        public async Task Open_TimesOutInAnIntermediateStateBeforeItIsConfirmedAsAStop() {
            var poll = 0;
            var result = await WandererCover.WaitForCoverStateAsync(
                () => (WC_ERROR_TYPE.WC_SUCCESS, poll++ == 0 ? Moving : Intermediate),
                Open,
                Poll,
                TimeSpan.FromMilliseconds(50),
                StartGrace,
                TimeSpan.FromSeconds(5),
                CancellationToken.None);

            Assert.That(result.Result, Is.EqualTo(WandererCover.CoverMoveResult.TimedOut));
            Assert.That(result.State, Is.EqualTo(Intermediate));
        }

        [Test]
        public async Task Open_FailsWhenTheCoverReturnsToWhereItStarted_OnceTheStartGraceIsOver() {
            var sequence = new[] { Moving, Closed };
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var (result, _, _) = await WaitAsync(
                poll => (WC_ERROR_TYPE.WC_SUCCESS, sequence[Math.Min(poll, sequence.Length - 1)]),
                Open,
                Timeout,
                TimeSpan.FromMilliseconds(200));

            Assert.That(result, Is.EqualTo(WandererCover.CoverMoveResult.Stopped));
            Assert.That(watch.Elapsed, Is.GreaterThanOrEqualTo(TimeSpan.FromMilliseconds(190)), "the old end counts as a late status until the grace is over");
        }

        [Test]
        public async Task Open_WaitsThroughALateStatusOfTheOldEnd_AfterTheMoveStarted() {
            // The SDK reports moving at once; a status sent before the move arrives after the first poll and the old end
            // stays reported until the cover arrives
            var (result, _, state) = await WaitAsync(Open, Moving, Closed, Closed, Closed, Open);

            Assert.That(result, Is.EqualTo(WandererCover.CoverMoveResult.Reached));
            Assert.That(state, Is.EqualTo(Open));
        }

        [Test]
        public async Task Close_WaitsThroughALateStatusOfTheOldEnd_AfterTheMoveStarted() {
            var (result, _, _) = await WaitAsync(Closed, Moving, Open, Open, Closed);

            Assert.That(result, Is.EqualTo(WandererCover.CoverMoveResult.Reached));
        }

        [Test]
        public async Task Open_FailsWhenTheCoverNeverStartsMoving() {
            var result = await WaitAsync(_ => (WC_ERROR_TYPE.WC_SUCCESS, Closed), Open, timeout: Timeout, startGrace: TimeSpan.FromMilliseconds(50));

            Assert.That(result.Result, Is.EqualTo(WandererCover.CoverMoveResult.Stopped));
        }

        [Test]
        public async Task Open_TimesOutWhenTheCoverKeepsMoving() {
            var result = await WaitAsync(_ => (WC_ERROR_TYPE.WC_SUCCESS, Moving), Open, timeout: TimeSpan.FromMilliseconds(100), startGrace: StartGrace);

            Assert.That(result.Result, Is.EqualTo(WandererCover.CoverMoveResult.TimedOut));
        }

        [Test]
        public async Task Open_FailsOnAStatusReadError() {
            var result = await WaitAsync(
                poll => poll < 2 ? (WC_ERROR_TYPE.WC_SUCCESS, Moving) : (WC_ERROR_TYPE.WC_ERROR_COMMUNICATION, Closed),
                Open,
                Timeout,
                StartGrace);

            Assert.That(result.Result, Is.EqualTo(WandererCover.CoverMoveResult.StatusError));
            Assert.That(result.Error, Is.EqualTo(WC_ERROR_TYPE.WC_ERROR_COMMUNICATION));
        }

        [Test]
        public async Task Open_GoesOnAfterAStatusReadErrorTheCoverTolerates() {
            var errors = new List<WC_ERROR_TYPE>();
            var poll = 0;
            var result = await WandererCover.WaitForCoverStateAsync(
                () => poll++ switch {
                    0 => (WC_ERROR_TYPE.WC_SUCCESS, Moving),
                    1 => (WC_ERROR_TYPE.WC_ERROR_COMMUNICATION, Closed),
                    2 => (WC_ERROR_TYPE.WC_SUCCESS, Moving),
                    _ => (WC_ERROR_TYPE.WC_SUCCESS, Open)
                },
                Open,
                Poll,
                Timeout,
                StartGrace,
                StopConfirm,
                CancellationToken.None,
                error => {
                    errors.Add(error);
                    return true;
                });

            Assert.That(result.Result, Is.EqualTo(WandererCover.CoverMoveResult.Reached));
            Assert.That(errors, Is.EqualTo(new[] { WC_ERROR_TYPE.WC_ERROR_COMMUNICATION }));
        }

        [Test]
        public async Task Open_TimesOutWhenEveryReadFailsAndTheErrorsAreTolerated() {
            var poll = 0;
            var result = await WandererCover.WaitForCoverStateAsync(
                () => poll++ == 0 ? (WC_ERROR_TYPE.WC_SUCCESS, Moving) : (WC_ERROR_TYPE.WC_ERROR_COMMUNICATION, Closed),
                Open,
                Poll,
                TimeSpan.FromMilliseconds(100),
                StartGrace,
                StopConfirm,
                CancellationToken.None,
                _ => true);

            Assert.That(result.Result, Is.EqualTo(WandererCover.CoverMoveResult.TimedOut), "the polling ends at the timeout");
            Assert.That(result.State, Is.EqualTo(Moving), "the last state read, not the failed read's");
        }

        [Test]
        public async Task Open_FailsOnAStatusReadErrorOnceTheCoverCountsAsLost() {
            var poll = 0;
            var result = await WandererCover.WaitForCoverStateAsync(
                () => poll++ == 0 ? (WC_ERROR_TYPE.WC_SUCCESS, Moving) : (WC_ERROR_TYPE.WC_ERROR_COMMUNICATION, Closed),
                Open,
                Poll,
                Timeout,
                StartGrace,
                StopConfirm,
                CancellationToken.None,
                _ => poll < 4);

            Assert.That(result.Result, Is.EqualTo(WandererCover.CoverMoveResult.StatusError));
            Assert.That(poll, Is.EqualTo(4));
        }

        // The states are reported in this order; the last one repeats
        private static Task<(WandererCover.CoverMoveResult Result, WC_ERROR_TYPE Error, int State)> WaitAsync(int target, params int[] states) {
            var sequence = new List<int>(states);
            return WaitAsync(poll => (WC_ERROR_TYPE.WC_SUCCESS, sequence[Math.Min(poll, sequence.Count - 1)]), target, Timeout, StartGrace);
        }

        private static Task<(WandererCover.CoverMoveResult Result, WC_ERROR_TYPE Error, int State)> WaitAsync(
            Func<int, (WC_ERROR_TYPE, int)> status,
            int target,
            TimeSpan timeout,
            TimeSpan startGrace) {
            var poll = 0;
            return WandererCover.WaitForCoverStateAsync(() => status(poll++), target, Poll, timeout, startGrace, StopConfirm, CancellationToken.None);
        }

        // Each state is reported for its time in milliseconds, one after the other from the start of the wait; the last
        // one stays
        private static Task<(WandererCover.CoverMoveResult Result, WC_ERROR_TYPE Error, int State)> WaitAsync(
            int target,
            TimeSpan startGrace,
            params (int State, int Milliseconds)[] phases) {
            var watch = System.Diagnostics.Stopwatch.StartNew();

            return WaitAsync(
                _ => {
                    var elapsed = watch.ElapsedMilliseconds;
                    var end = 0L;

                    for (var i = 0; i < phases.Length - 1; i++) {
                        end += phases[i].Milliseconds;

                        if (elapsed < end) {
                            return (WC_ERROR_TYPE.WC_SUCCESS, phases[i].State);
                        }
                    }

                    return (WC_ERROR_TYPE.WC_SUCCESS, phases[^1].State);
                },
                target,
                Timeout,
                startGrace);
        }
    }
}
