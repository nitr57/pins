#region "copyright"

/*
    Copyright © 2026 Nico Trost <nico.trost57@gmail.com> and the PI.N.S. contributors

    This file is part of PI 'N' Stars.

    This Source Code Form is subject to the terms of the Mozilla Public
    License, v. 2.0. If a copy of the MPL was not distributed with this
    file, You can obtain one at http://mozilla.org/MPL/2.0/.
*/

#endregion "copyright"

using NINA.Equipment.Equipment;
using NINA.Equipment.Equipment.MyRotator;
using NUnit.Framework;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace NINA.Test.Equipment.MyRotator {

    /// <summary>
    /// The wait before a Wanderer rotator move that follows a halt: the position is only that of the stopped rotator once
    /// the SDK no longer reports it as moving.
    /// </summary>
    [TestFixture]
    public class WandererRotatorStopWaitTest {
        private static readonly DateTime Start = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        private static Task<bool> Wait(Func<int, MoveStatus> status, Action onPoll = null, CancellationToken ct = default) {
            int polls = 0;
            return WandererRotator.WaitUntilStoppedAsync(
                () => { onPoll?.Invoke(); return status(polls++); },
                Start.AddSeconds(15), TimeSpan.Zero, () => Start.AddSeconds(polls), ct);
        }

        [Test]
        public async Task StoppedAtOnce_DoesNotWait() {
            int polls = 0;
            Assert.That(await Wait(_ => new MoveStatus(true, false, 90), () => polls++), Is.True);
            Assert.That(polls, Is.EqualTo(1));
        }

        [Test]
        public async Task PositionChangeWhileMoving_IsNotTheStop() {
            int polls = 0;
            Assert.That(await Wait(n => new MoveStatus(true, n < 5, 90 + n), () => polls++), Is.True);
            Assert.That(polls, Is.EqualTo(6));
        }

        [Test]
        public async Task FailedRead_IsNotTheStop() {
            Assert.That(await Wait(n => n < 3 ? MoveStatus.Unread : new MoveStatus(true, false, 90)), Is.True);
        }

        [Test]
        public async Task StillMovingAtTheDeadline_ReturnsFalse() {
            Assert.That(await Wait(_ => new MoveStatus(true, true, 90)), Is.False);
        }

        [Test]
        public void Cancelled_Throws() {
            using var cts = new CancellationTokenSource();
            Assert.That(async () => await Wait(_ => { cts.Cancel(); return new MoveStatus(true, true, 90); }, ct: cts.Token), Throws.InstanceOf<OperationCanceledException>());
        }
    }
}
