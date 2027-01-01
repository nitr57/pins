// SPDX-License-Identifier: MPL-2.0

using Moq;
using NINA.Core.Model;
using NINA.Equipment.Equipment.MyCamera;
using NINA.Equipment.Exceptions;
using NINA.Equipment.Interfaces;
using NINA.Equipment.Interfaces.Mediator;
using NINA.Equipment.Interfaces.ViewModel;
using NINA.Equipment.Model;
using NINA.Profile.Interfaces;
using NINA.WPF.Base.Interfaces.Mediator;
using NINA.WPF.Base.ViewModel.Equipment.Camera;
using NUnit.Framework;
using System.Windows;
using System.Windows.Media;

namespace NINA.Test.ViewModel;

[TestFixture, NonParallelizable]
public class CameraCaptureTests
{
    private Mock<ICamera> camera = null!;
    private Mock<ICameraMediator> mediator = null!;
    private CameraVM vm = null!;

    [SetUp]
    public void SetUp()
    {
        var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources["PuzzlePieceSVG"] = new GeometryGroup();
        app.Resources["CameraSVG"] = new GeometryGroup();

        var profiles = new Mock<IProfileService>();
        profiles.SetupGet(p => p.ActiveProfile.ApplicationSettings.DevicePollingInterval).Returns(2);
        profiles.SetupGet(p => p.ActiveProfile.CameraSettings.Timeout).Returns(30);
        var chooser = new Mock<IDeviceChooserVM>();
        chooser.SetupGet(c => c.Devices).Returns(new List<IDevice>());
        chooser.Setup(c => c.GetEquipment()).Returns(Task.CompletedTask);
        mediator = new Mock<ICameraMediator>();
        camera = new Mock<ICamera>();
        camera.Setup(c => c.WaitUntilExposureIsReady(It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        vm = new CameraVM(profiles.Object, mediator.Object, null, Mock.Of<IApplicationStatusMediator>(), chooser.Object);

        // Start with an already connected test camera, without discovery or background polling.
        typeof(CameraVM).GetProperty(nameof(CameraVM.Cam))!.SetValue(vm, camera.Object);
        vm.CameraInfo = new CameraInfo { Connected = true, ReadoutModes = Array.Empty<string>() };
    }

    [TestCase(0.5, 0.1, 0.5)]
    [TestCase(0.5, 2.0, 2.0)]
    [TestCase(1.0, 0.1, 1.0)]
    [TestCase(2.0, 0.1, 2.0)]
    public async Task Silent_capture_waits_for_the_camera_and_reports_the_effective_end_time(
        double requested, double minimum, double expected)
    {
        camera.SetupGet(c => c.ExposureMin).Returns(minimum);
        var ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        camera.Setup(c => c.WaitUntilExposureIsReady(It.IsAny<CancellationToken>())).Returns(ready.Task);
        DateTime publishedEnd = default;
        mediator.Setup(m => m.Broadcast(It.IsAny<CameraInfo>())).Callback<CameraInfo>(info =>
        {
            if (info.IsExposing) publishedEnd = info.ExposureEndTime;
        });

        var sequence = new CaptureSequence { ExposureTime = requested };
        var before = DateTime.Now;
        var capture = vm.Capture(sequence, CancellationToken.None, null);
        var after = DateTime.Now;
        bool waited = !capture.IsCompleted;
        ready.SetResult(true);
        await capture;

        Assert.That(waited, Is.True);
        Assert.That(publishedEnd, Is.InRange(before.AddSeconds(expected), after.AddSeconds(expected)));
        Assert.That(vm.CameraInfo.IsExposing, Is.False);
        camera.VerifyGet(c => c.ExposureMin, Times.Once);
        camera.Verify(c => c.StartExposure(It.Is<CaptureSequence>(s => s.ExposureTime == expected)), Times.Once);
        camera.Verify(c => c.WaitUntilExposureIsReady(It.IsAny<CancellationToken>()), Times.Once);
    }

    [TestCase(0.5)]
    [TestCase(2.0)]
    public async Task Capture_with_a_listener_still_reports_progress(double seconds)
    {
        var progress = new Mock<IProgress<ApplicationStatus>>();
        await vm.Capture(new CaptureSequence { ExposureTime = seconds }, CancellationToken.None, progress.Object);
        progress.Verify(p => p.Report(It.IsAny<ApplicationStatus>()), Times.AtLeast(2));
        if (seconds >= 1)
            progress.Verify(p => p.Report(It.Is<ApplicationStatus>(s => s.MaxProgress == 2)), Times.Once);
    }

    [Test]
    public void Silent_capture_preserves_caller_cancellation()
    {
        using var stop = new CancellationTokenSource();
        camera.Setup(c => c.WaitUntilExposureIsReady(It.IsAny<CancellationToken>()))
            .Returns((CancellationToken token) =>
            {
                stop.Cancel();
                return Task.FromCanceled(token);
            });
        Assert.CatchAsync<OperationCanceledException>(() => vm.Capture(new CaptureSequence(), stop.Token, null));
    }

    [Test]
    public void Silent_capture_maps_camera_cancellation_to_timeout_when_caller_is_active()
    {
        camera.Setup(c => c.WaitUntilExposureIsReady(It.IsAny<CancellationToken>()))
            .Returns(Task.FromCanceled(new CancellationToken(canceled: true)));
        Assert.ThrowsAsync<CameraDownloadFailedException>(() => vm.Capture(new CaptureSequence(), CancellationToken.None, null));
    }
}
