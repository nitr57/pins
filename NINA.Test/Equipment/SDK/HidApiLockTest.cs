using Astroasis.AstroasisSDK;
using FluentAssertions;
using NINA.Equipment.SDK;

namespace NINA.Test.Equipment.SDK {

    [TestFixture]
    public class HidApiLockTest {

        // Runs without the native libraries: a scan that ignores the lock ends at once, with a result or an exception.
        [TestCase(true)]
        [TestCase(false)]
        public void OasisScan_WaitsForTheSharedHidApiLock(bool focuser) {
            using var entered = new ManualResetEventSlim();
            Task scan;

            lock (HidApiLock.SyncRoot) {
                scan = Task.Factory.StartNew(() => {
                    entered.Set();
                    if (focuser) {
                        AOFocus.FocuserScan(out _, new int[AOFocus.AO_FOCUSER_MAX_NUM]);
                    } else {
                        AOFilterWheel.FilterWheelScan(out _, new int[AOFilterWheel.OFW_MAX_NUM]);
                    }
                }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

                entered.Wait(TimeSpan.FromSeconds(10)).Should().BeTrue();
                Task.WaitAny(new[] { scan }, TimeSpan.FromSeconds(2)).Should().Be(-1, "the scan must wait while another hidapi user holds the lock");
            }

            Task.WaitAny(new[] { scan }, TimeSpan.FromSeconds(30)).Should().Be(0, "the scan must go on once the lock is free");
            _ = scan.Exception;
        }
    }
}
